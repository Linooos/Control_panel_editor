#pragma once
// Renderer v2 outbox (PLAN-v2 DRAFT-2 sections 0.6 / 0.7).
//
// Pure C++20 / standard library, no Win32 and no renderer dependencies so the
// same translation unit can be linked by the Hook and by native tests.
//
// Event routing model
// -------------------
//   * slider lane:    type "change" | "commit", hasValue == true.
//                     One latest-wins slot per (provider,row,item). The slot
//                     holds at most one event; enqueueing a newer slider event
//                     replaces the pending one. A commit therefore overwrites
//                     an unconsumed change (and a new change supersedes an
//                     unconsumed commit: strictly newest-wins). Replacing a
//                     pending event is counted as `superseded`, not as a drop.
//   * discrete lane:  type "click" | "more", hasValue == false, valueMilli == 0.
//                     One independent bounded FIFO (depth 16) per
//                     (provider,row,item), click and more share that slot's
//                     FIFO in arrival order. Two clicks are never coalesced.
//                     Overflow evicts the OLDEST event of the same slot only
//                     and increments `droppedOldest`.
//   * global limits:  at most 256 pending discrete events, at most 128 discrete
//                     slot channels, at most 128 slider slot channels.
//                     If the 256 global pending budget is exhausted and an
//                     event arrives for an EMPTY discrete slot, the incoming
//                     event is rejected (`rejectedGlobalFull`) because the
//                     no-cross-slot-eviction rule forbids removing another
//                     slot's event. For a non-empty slot the oldest event of
//                     that same slot is evicted instead, so a slot that is
//                     already tracked never gets rejected for global fullness.
//   * ordering:       PollBatch / PopNext / PopBatch serve channels round-robin
//                     in one global rotation (slider lane first, then discrete
//                     lane; byte-wise key order inside a lane) and yield at
//                     most one event per channel per turn. Same-slot FIFO is
//                     preserved; no order is promised between different slots.
//   * ClearAll / Disconnect: drop every queued event without sending anything
//                     and increment `generation`. Diagnostic counters are
//                     cumulative for the lifetime of the object and are NOT
//                     reset by ClearAll. Epoch / stop policy lives outside this
//                     module: the I/O thread decides when to call these.
//
// Thread safety: every public member locks an internal mutex. Events are
// copied/moved in under the lock; no callback runs under the lock.

#include <cstddef>
#include <cstdint>
#include <deque>
#include <map>
#include <mutex>
#include <optional>
#include <string>
#include <vector>

inline constexpr size_t kOutboxV2MaxDiscretePerSlot = 16;
inline constexpr size_t kOutboxV2MaxDiscretePending = 256;
inline constexpr size_t kOutboxV2MaxDiscreteSlots = 128;
inline constexpr size_t kOutboxV2MaxSliderSlots = 128;

// UTF-8 strings on the wire. `hasValue` distinguishes slider events (value
// present, valueMilli meaningful) from discrete events (no value at all; the
// outbox never fabricates 0 as a slider reading for click/more).
struct V2Event {
    std::string hubInstanceId;
    std::string provider;
    std::string row;
    std::string item;
    std::string type; // "change" | "commit" | "click" | "more"
    int64_t valueMilli = 0;
    int64_t layoutRev = 0;
    int64_t leaseEpoch = 0;
    bool hasValue = false;
};

enum class V2EventShape : uint8_t { Invalid = 0, Slider = 1, Discrete = 2 };

// Type-intrinsic shape check. change/commit require hasValue; click/more
// require !hasValue and valueMilli == 0. Identifiers and type must be non-empty
// and type must be one of the four known strings. Revisions are opaque here.
V2EventShape ClassifyV2Event(const V2Event& ev);

struct OutboxV2Stats {
    uint64_t generation = 0;
    size_t sliderPending = 0;      // occupied slider slots (0..128)
    size_t discreteSlots = 0;      // non-empty discrete FIFOs (0..128)
    size_t discretePending = 0;    // discrete events queued (0..256)
    uint64_t droppedOldest = 0;    // per-slot FIFO overflow evictions (same slot only)
    uint64_t rejectedGlobalFull = 0; // incoming new-slot discrete rejected at 256 pending
    uint64_t rejectedCapacity = 0; // new channel rejected at the per-lane slot cap
    uint64_t superseded = 0;       // pending slider events replaced by a newer one
    uint64_t rejectedInvalid = 0;  // malformed events
};

class OutboxV2 {
public:
    OutboxV2() = default;
    ~OutboxV2() = default;
    OutboxV2(const OutboxV2&) = delete;
    OutboxV2& operator=(const OutboxV2&) = delete;

    // Returns true when the event was stored. Returns false for a malformed
    // event (rejectedInvalid) or when a NEW channel cannot be admitted
    // (rejectedCapacity / rejectedGlobalFull). An event that overflows its own
    // non-empty discrete FIFO is stored after that FIFO's oldest is evicted.
    bool Enqueue(const V2Event& ev);
    bool Enqueue(V2Event&& ev);

    // Round-robin removal of at most maxCount events, in delivery order.
    std::vector<V2Event> PollBatch(size_t maxCount);
    // Appends at most maxCount events to `out`; returns how many were appended.
    size_t PopBatch(std::vector<V2Event>& out, size_t maxCount);
    // Pops the next event in round-robin order. On false `out` is untouched.
    bool PopNext(V2Event& out);

    // Drops every queued event and increments generation.
    void ClearAll();
    void Disconnect(); // same as ClearAll(); kept as the link-down verb

    uint64_t Generation() const;
    size_t PendingCount() const; // sliderPending + discretePending
    OutboxV2Stats Stats() const;

private:
    struct ChannelKey {
        uint8_t lane = 0; // 0 = slider latest-wins, 1 = discrete FIFO
        std::string provider;
        std::string row;
        std::string item;
        bool operator<(const ChannelKey& other) const {
            if (lane != other.lane) return lane < other.lane;
            if (provider != other.provider) return provider < other.provider;
            if (row != other.row) return row < other.row;
            return item < other.item;
        }
    };
    struct Channel {
        std::deque<V2Event> fifo; // slider lane: exactly one element
    };

    bool EnqueueLocked(V2Event&& ev);
    bool PopNextLocked(V2Event& out);

    mutable std::mutex m_mu;
    std::map<ChannelKey, Channel> m_channels;
    std::optional<ChannelKey> m_cursor; // last channel served
    size_t m_sliderChannels = 0;
    size_t m_discreteChannels = 0;
    size_t m_discretePending = 0;
    uint64_t m_generation = 0;
    uint64_t m_droppedOldest = 0;
    uint64_t m_rejectedGlobalFull = 0;
    uint64_t m_rejectedCapacity = 0;
    uint64_t m_superseded = 0;
    uint64_t m_rejectedInvalid = 0;
};
