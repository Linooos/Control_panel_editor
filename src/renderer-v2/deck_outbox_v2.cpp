#include "deck_outbox_v2.h"
#include <algorithm>
#include <utility>

V2EventShape ClassifyV2Event(const V2Event& ev) {
    if (ev.hubInstanceId.empty() || ev.provider.empty() || ev.row.empty() || ev.item.empty()) return V2EventShape::Invalid;
    if (ev.type == "change" || ev.type == "commit") return ev.hasValue ? V2EventShape::Slider : V2EventShape::Invalid;
    if (ev.type == "click" || ev.type == "more") return (!ev.hasValue && ev.valueMilli == 0) ? V2EventShape::Discrete : V2EventShape::Invalid;
    return V2EventShape::Invalid;
}

bool OutboxV2::Enqueue(const V2Event& ev) {
    std::lock_guard<std::mutex> lk(m_mu);
    return EnqueueLocked(V2Event(ev));
}

bool OutboxV2::Enqueue(V2Event&& ev) {
    std::lock_guard<std::mutex> lk(m_mu);
    return EnqueueLocked(std::move(ev));
}

bool OutboxV2::EnqueueLocked(V2Event&& ev) {
    const V2EventShape shape = ClassifyV2Event(ev);
    if (shape == V2EventShape::Invalid) {
        ++m_rejectedInvalid;
        return false;
    }
    ChannelKey key;
    key.lane = (shape == V2EventShape::Slider) ? uint8_t(0) : uint8_t(1);
    // The channel key is only an index; the queued event must keep its own
    // routing fields so the I/O thread can serialize a complete frame.
    key.provider = ev.provider;
    key.row = ev.row;
    key.item = ev.item;
    auto it = m_channels.find(key);

    if (shape == V2EventShape::Slider) {
        if (it == m_channels.end()) {
            if (m_sliderChannels >= kOutboxV2MaxSliderSlots) {
                ++m_rejectedCapacity;
                return false;
            }
            Channel ch;
            ch.fifo.push_back(std::move(ev));
            m_channels.emplace(std::move(key), std::move(ch));
            ++m_sliderChannels;
            return true;
        }
        // Latest-wins: replace the single pending event of this slider slot.
        Channel& ch = it->second;
        if (!ch.fifo.empty()) ++m_superseded;
        if (ch.fifo.empty()) ch.fifo.push_back(std::move(ev));
        else ch.fifo.back() = std::move(ev);
        return true;
    }

    // Discrete lane.
    if (it == m_channels.end()) {
        if (m_discreteChannels >= kOutboxV2MaxDiscreteSlots) {
            ++m_rejectedCapacity;
            return false;
        }
        if (m_discretePending >= kOutboxV2MaxDiscretePending) {
            // The 256 global pending budget is exhausted. Evicting anything
            // would cross a slot boundary, so refuse this new-slot event.
            ++m_rejectedGlobalFull;
            return false;
        }
        Channel ch;
        ch.fifo.push_back(std::move(ev));
        m_channels.emplace(std::move(key), std::move(ch));
        ++m_discreteChannels;
        ++m_discretePending;
        return true;
    }

    Channel& ch = it->second; // existing non-empty FIFO of this same slot
    const bool slotFull = ch.fifo.size() >= kOutboxV2MaxDiscretePerSlot;
    const bool globalFull = m_discretePending >= kOutboxV2MaxDiscretePending;
    if (slotFull || globalFull) {
        // Overflow drops the OLDEST event of this slot only; other slots are
        // never touched and the incoming event is kept.
        ch.fifo.pop_front();
        --m_discretePending;
        ++m_droppedOldest;
    }
    ch.fifo.push_back(std::move(ev));
    ++m_discretePending;
    return true;
}

bool OutboxV2::PopNextLocked(V2Event& out) {
    if (m_channels.empty()) {
        m_cursor.reset();
        return false;
    }
    auto it = m_channels.end();
    if (m_cursor.has_value()) it = m_channels.upper_bound(*m_cursor);
    if (it == m_channels.end()) it = m_channels.begin();
    ChannelKey key = it->first;
    Channel& ch = it->second;
    out = std::move(ch.fifo.front());
    ch.fifo.pop_front();
    if (key.lane == 0) {
        --m_sliderChannels;
    } else {
        --m_discretePending;
    }
    if (ch.fifo.empty()) {
        if (key.lane == 1) --m_discreteChannels;
        m_channels.erase(it);
    }
    m_cursor = std::move(key);
    return true;
}

std::vector<V2Event> OutboxV2::PollBatch(size_t maxCount) {
    std::vector<V2Event> out;
    std::lock_guard<std::mutex> lk(m_mu);
    const size_t pending = m_sliderChannels + m_discretePending;
    out.reserve((std::min)(maxCount, pending));
    while (out.size() < maxCount) {
        V2Event ev;
        if (!PopNextLocked(ev)) break;
        out.push_back(std::move(ev));
    }
    return out;
}

size_t OutboxV2::PopBatch(std::vector<V2Event>& out, size_t maxCount) {
    std::vector<V2Event> batch = PollBatch(maxCount);
    const size_t n = batch.size();
    if (n == 0) return 0;
    if (out.capacity() - out.size() < n) out.reserve(out.size() + n);
    for (auto& ev : batch) out.push_back(std::move(ev));
    return n;
}

bool OutboxV2::PopNext(V2Event& out) {
    std::lock_guard<std::mutex> lk(m_mu);
    V2Event tmp;
    if (!PopNextLocked(tmp)) return false;
    out = std::move(tmp);
    return true;
}

void OutboxV2::ClearAll() {
    std::lock_guard<std::mutex> lk(m_mu);
    m_channels.clear();
    m_cursor.reset();
    m_sliderChannels = 0;
    m_discreteChannels = 0;
    m_discretePending = 0;
    ++m_generation;
}

void OutboxV2::Disconnect() { ClearAll(); }

uint64_t OutboxV2::Generation() const {
    std::lock_guard<std::mutex> lk(m_mu);
    return m_generation;
}

size_t OutboxV2::PendingCount() const {
    std::lock_guard<std::mutex> lk(m_mu);
    return m_sliderChannels + m_discretePending;
}

OutboxV2Stats OutboxV2::Stats() const {
    std::lock_guard<std::mutex> lk(m_mu);
    OutboxV2Stats st;
    st.generation = m_generation;
    st.sliderPending = m_sliderChannels;
    st.discreteSlots = m_discreteChannels;
    st.discretePending = m_discretePending;
    st.droppedOldest = m_droppedOldest;
    st.rejectedGlobalFull = m_rejectedGlobalFull;
    st.rejectedCapacity = m_rejectedCapacity;
    st.superseded = m_superseded;
    st.rejectedInvalid = m_rejectedInvalid;
    return st;
}
