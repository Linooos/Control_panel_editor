#pragma once
// v4 Hub snapshot polling and renderer event POST transport.
//
// Worker thread only:
//   * reads <bridge-dir>/hub.json for 127.0.0.1 port + readToken and
//     <bridge-dir>/bridge.json for bridgeToken (never the provider write token);
//   * GET /v4/snapshot with the read token, parse_snapshot_v4 -> UiModelV4;
//   * POST /v4/bridge/events?provider=<id> with X-WCB-Bridge-Token.
//
// Tokens are held in memory only, never logged. No network target is accepted
// from configuration: connections are always 127.0.0.1:<port from hub.json>.

#include <condition_variable>
#include <cstdint>
#include <deque>
#include <functional>
#include <memory>
#include <mutex>
#include <optional>
#include <string>

#include "deck_v4_model.h"

namespace wcbv4 {

struct V4EventPost {
    std::string provider;
    std::string body;      // standard event JSON built by BuildEventJsonV4
    std::string op_id;
    std::string group_id;
    std::string item_id;
    std::string type;
};

struct V4EventResult {
    std::string provider;
    std::string group_id;
    std::string item_id;
    std::string op_id;
    std::string type;
    bool accepted = false;
    int status = 0;
};

struct V4PollMailbox {
    std::mutex mu;
    bool link_up = false;
    std::uint64_t link_generation = 0;
    bool has_model = false;
    UiModelV4 model;
    std::int64_t last_seq = -1;
    std::string last_error;
    std::deque<V4EventPost> outgoing;
    std::deque<V4EventResult> results;
};

class V4Poller {
public:
    using LogFn = std::function<void(const std::string&)>;

    V4Poller(std::wstring bridge_config_path, std::shared_ptr<V4PollMailbox> mailbox, LogFn log);
    ~V4Poller();
    V4Poller(const V4Poller&) = delete;
    V4Poller& operator=(const V4Poller&) = delete;

    void Start();
    void Stop();
    bool Enqueue(V4EventPost post);
    // Drop queued-but-unsent renderer events (UI unmount / legacy takeover).
    // An HTTP POST already in flight is not cancelled; its result is ignored
    // once the item no longer exists in the rebuilt UI.
    void ClearOutgoing();
    static std::wstring HubConfigPathFor(const std::wstring& bridge_config_path);

private:
    struct Impl;
    std::unique_ptr<Impl> impl_;
};

} // namespace wcbv4
