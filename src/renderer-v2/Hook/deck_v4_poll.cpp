#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <winhttp.h>

#include <algorithm>
#include <chrono>
#include <cstdint>
#include <cstdio>
#include <fstream>
#include <mutex>
#include <string>
#include <thread>
#include <utility>

#include "config.h"
#include "deck_snapshot_v4.h"
#include "deck_v4_model.h"
#include "deck_v4_poll.h"

#pragma comment(lib, "winhttp.lib")

namespace wcbv4 {
namespace {

constexpr DWORD kMaxConfigBytes = 16u * 1024u;
constexpr DWORD kMaxSnapshotBytes = 320u * 1024u; // parser enforces 256 KiB
constexpr DWORD kMaxEventResponseBytes = 16u * 1024u;
constexpr std::uint64_t kPollIntervalMs = 350;
constexpr std::uint64_t kConfigRefreshMs = 2000;

std::uint64_t SteadyMs() {
    using namespace std::chrono;
    return static_cast<std::uint64_t>(duration_cast<milliseconds>(steady_clock::now().time_since_epoch()).count());
}

struct HttpResponse {
    bool ok = false; // HTTP exchange completed (any status)
    int status = 0;
    std::string body;
    std::string error;
};

struct WinHandle {
    HINTERNET h = nullptr;
    WinHandle() = default;
    explicit WinHandle(HINTERNET handle) : h(handle) {}
    WinHandle(const WinHandle&) = delete;
    WinHandle& operator=(const WinHandle&) = delete;
    ~WinHandle() { if (h) WinHttpCloseHandle(h); }
    HINTERNET get() const { return h; }
    explicit operator bool() const { return h != nullptr; }
};

class HttpClient {
public:
    ~HttpClient() {
        if (session_) WinHttpCloseHandle(session_);
    }

    HttpResponse Request(const wchar_t* method_wide, int port, const std::string& path,
                         const std::string& headers, const std::string& body,
                         DWORD max_response) {
        HttpResponse out;
        if (!EnsureSession()) {
            out.error = "winhttp_open";
            return out;
        }
        if (port <= 0 || port > 65535) {
            out.error = "invalid_port";
            return out;
        }
        WinHandle conn(WinHttpConnect(session_, L"127.0.0.1", static_cast<INTERNET_PORT>(port), 0));
        if (!conn) {
            out.error = "winhttp_connect";
            return out;
        }
        const std::wstring wpath = Utf8ToWide(path);
        WinHandle req(WinHttpOpenRequest(conn.get(), method_wide, wpath.c_str(), nullptr,
                                         WINHTTP_NO_REFERER, WINHTTP_DEFAULT_ACCEPT_TYPES, 0));
        if (!req) {
            out.error = "winhttp_open_request";
            return out;
        }
        if (!headers.empty()) {
            const std::wstring wh = Utf8ToWide(headers);
            if (!WinHttpAddRequestHeaders(req.get(), wh.c_str(), static_cast<DWORD>(-1),
                                          WINHTTP_ADDREQ_FLAG_ADD | WINHTTP_ADDREQ_FLAG_REPLACE)) {
                out.error = "winhttp_add_headers";
                return out;
            }
        }
        LPVOID body_ptr = body.empty() ? WINHTTP_NO_REQUEST_DATA
                                       : const_cast<char*>(body.data());
        const DWORD body_len = static_cast<DWORD>(body.size());
        if (!WinHttpSendRequest(req.get(), WINHTTP_NO_ADDITIONAL_HEADERS, 0,
                                body_ptr, body_len, body_len, 0)) {
            out.error = "winhttp_send";
            return out;
        }
        if (!WinHttpReceiveResponse(req.get(), nullptr)) {
            out.error = "winhttp_receive";
            return out;
        }
        DWORD status = 0;
        DWORD status_size = sizeof(status);
        if (!WinHttpQueryHeaders(req.get(),
                                 WINHTTP_QUERY_STATUS_CODE | WINHTTP_QUERY_FLAG_NUMBER,
                                 WINHTTP_HEADER_NAME_BY_INDEX, &status, &status_size,
                                 WINHTTP_NO_HEADER_INDEX)) {
            out.error = "winhttp_status";
            return out;
        }
        out.status = static_cast<int>(status);
        for (;;) {
            DWORD avail = 0;
            if (!WinHttpQueryDataAvailable(req.get(), &avail)) {
                out.error = "winhttp_available";
                return out;
            }
            if (avail == 0) break;
            if (out.body.size() + avail > max_response) {
                out.error = "response_too_large";
                return out;
            }
            const std::size_t old = out.body.size();
            out.body.resize(old + avail);
            DWORD got = 0;
            if (!WinHttpReadData(req.get(), out.body.data() + old, avail, &got)) {
                out.body.resize(old);
                out.error = "winhttp_read";
                return out;
            }
            out.body.resize(old + got);
            if (got == 0) break;
        }
        out.ok = true;
        return out;
    }

private:
    HINTERNET session_ = nullptr;

    bool EnsureSession() {
        if (session_) return true;
        session_ = WinHttpOpen(L"WinControlBarV4Hook/4.0", WINHTTP_ACCESS_TYPE_NO_PROXY,
                               WINHTTP_NO_PROXY_NAME, WINHTTP_NO_PROXY_BYPASS, 0);
        if (!session_) return false;
        WinHttpSetTimeouts(session_, 250, 250, 750, 1500);
        return true;
    }
};

bool ReadFileLimited(const std::wstring& path, DWORD max_bytes, std::string* out) {
    std::ifstream ifs(path, std::ios::binary);
    if (!ifs) return false;
    std::string data;
    char buf[4096];
    while (ifs) {
        ifs.read(buf, sizeof(buf));
        const std::streamsize got = ifs.gcount();
        if (got <= 0) break;
        if (data.size() + static_cast<std::size_t>(got) > max_bytes) return false;
        data.append(buf, static_cast<std::size_t>(got));
    }
    if (!ifs.eof() && ifs.fail()) return false;
    *out = std::move(data);
    return true;
}

bool FindJsonValue(const std::string& raw, const char* key, std::size_t* value_pos) {
    const std::string pattern = std::string("\"") + key + "\"";
    const std::size_t pos = raw.find(pattern);
    if (pos == std::string::npos) return false;
    std::size_t i = pos + pattern.size();
    auto skip = [&]() {
        while (i < raw.size() && (raw[i] == ' ' || raw[i] == '\t' || raw[i] == '\r' || raw[i] == '\n')) ++i;
    };
    skip();
    if (i >= raw.size() || raw[i] != ':') return false;
    ++i;
    skip();
    if (i >= raw.size()) return false;
    *value_pos = i;
    return true;
}

bool JsonFindString(const std::string& raw, const char* key, std::string* out) {
    std::size_t i = 0;
    if (!FindJsonValue(raw, key, &i) || raw[i] != '"') return false;
    ++i;
    std::string value;
    while (i < raw.size()) {
        const unsigned char c = static_cast<unsigned char>(raw[i++]);
        if (c == '"') { *out = std::move(value); return true; }
        if (c < 0x20u) return false;
        if (c != '\\') { value.push_back(static_cast<char>(c)); continue; }
        if (i >= raw.size()) return false;
        const char esc = raw[i++];
        switch (esc) {
            case '"': value.push_back('"'); break;
            case '\\': value.push_back('\\'); break;
            case '/': value.push_back('/'); break;
            case 'n': value.push_back('\n'); break;
            case 'r': value.push_back('\r'); break;
            case 't': value.push_back('\t'); break;
            default: return false; // tokens never need other escapes
        }
    }
    return false;
}

bool JsonFindInt(const std::string& raw, const char* key, int* out) {
    std::size_t i = 0;
    if (!FindJsonValue(raw, key, &i)) return false;
    bool neg = false;
    if (raw[i] == '-') { neg = true; ++i; }
    if (i >= raw.size() || raw[i] < '0' || raw[i] > '9') return false;
    long long value = 0;
    while (i < raw.size() && raw[i] >= '0' && raw[i] <= '9') {
        value = value * 10 + (raw[i] - '0');
        if (value > 1000000000LL) return false;
        ++i;
    }
    *out = static_cast<int>(neg ? -value : value);
    return true;
}

bool IsHexToken(const std::string& s, std::size_t min_len, std::size_t max_len) {
    if (s.size() < min_len || s.size() > max_len) return false;
    for (char c : s) {
        const bool ok = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f');
        if (!ok) return false;
    }
    return true;
}

bool IsSafeIdentity(const std::string& s) {
    if (s.empty() || s.size() > 128) return false;
    for (char c : s) {
        const bool ok = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'z') ||
                        (c >= 'A' && c <= 'Z') || c == '_' || c == '-' || c == '.';
        if (!ok) return false;
    }
    return true;
}

struct HubDiscovery {
    bool ok = false;
    int port = 0;
    std::string read_token;
    std::string bridge_token;
    std::string hub_instance;
    bool events_ok = false;
    std::string error;
};

HubDiscovery LoadDiscovery(const std::wstring& hub_path, const std::wstring& bridge_path) {
    HubDiscovery d;
    std::string hub;
    if (!ReadFileLimited(hub_path, kMaxConfigBytes, &hub)) {
        d.error = "hub_json_unavailable";
        return d;
    }
    int port = 0;
    std::string read_token, hub_instance;
    if (!JsonFindInt(hub, "port", &port) || port <= 0 || port > 65535) {
        d.error = "hub_json_invalid_port";
        return d;
    }
    if (!JsonFindString(hub, "readToken", &read_token) || !IsHexToken(read_token, 32, 128)) {
        d.error = "hub_json_invalid_read_token";
        return d;
    }
    if (!JsonFindString(hub, "hubInstanceId", &hub_instance) || !IsSafeIdentity(hub_instance)) {
        d.error = "hub_json_invalid_instance";
        return d;
    }
    d.port = port;
    d.read_token = std::move(read_token);
    d.hub_instance = std::move(hub_instance);
    d.ok = true;

    // bridge.json is optional for read-only snapshots; without a valid token
    // events are dropped (never escalate to hub.json's provider write token).
    std::string bridge;
    if (ReadFileLimited(bridge_path, kMaxConfigBytes, &bridge)) {
        std::string bridge_token;
        if (JsonFindString(bridge, "bridgeToken", &bridge_token) &&
            IsHexToken(bridge_token, 32, 128)) {
            d.bridge_token = std::move(bridge_token);
            d.events_ok = true;
        }
    }
    return d;
}

std::string ErrorCodeFromBody(const std::string& body) {
    std::string code;
    if (!JsonFindString(body, "code", &code) || !IsSafeIdentity(code) || code.size() > 48) {
        return std::string();
    }
    return code;
}

} // namespace

struct V4Poller::Impl {
    std::wstring hub_path;
    std::wstring bridge_path;
    std::shared_ptr<V4PollMailbox> box;
    LogFn log;

    std::mutex ctrl_mu;
    std::thread thread;
    bool started = false;

    std::mutex wake_mu;
    std::condition_variable wake_cv;
    bool stop = false;

    bool HasOutgoing() {
        std::lock_guard<std::mutex> lk(box->mu);
        return !box->outgoing.empty();
    }

    void Log(const std::string& msg) {
        if (log) {
            try { log(msg); } catch (...) {}
        }
    }

    void Loop() {
        HttpClient http;
        HubDiscovery disc;
        std::uint64_t cfg_serial = 0;
        std::uint64_t cfg_serial_applied = 0;
        std::uint64_t link_gen = 0;
        std::string last_error;
        std::uint64_t last_error_log_ms = 0;
        std::int64_t logged_seq = -1;
        std::uint64_t now = SteadyMs();
        std::uint64_t next_cfg = 0;
        std::uint64_t next_poll = 0;

        auto mark_down = [&](const std::string& error, std::uint64_t at_ms) {
            bool was_up = false;
            {
                std::lock_guard<std::mutex> lk(box->mu);
                was_up = box->link_up;
                box->link_up = false;
                box->last_error = error;
                box->outgoing.clear();
            }
            if (was_up) {
                Log("v4_poll_lost code=" + error);
                last_error = error;
                last_error_log_ms = at_ms;
            } else if (error != last_error || at_ms - last_error_log_ms > 2000) {
                Log("v4_poll_error code=" + error);
                last_error = error;
                last_error_log_ms = at_ms;
            }
        };

        auto reload_config = [&](std::uint64_t at_ms) {
            HubDiscovery fresh = LoadDiscovery(hub_path, bridge_path);
            bool changed = false;
            if (fresh.ok) {
                if (!disc.ok || fresh.port != disc.port || fresh.read_token != disc.read_token ||
                    fresh.hub_instance != disc.hub_instance) {
                    changed = true;
                }
                if (fresh.bridge_token != disc.bridge_token) changed = true;
                disc = fresh;
                if (changed) ++cfg_serial;
            } else {
                disc = fresh;
            }
            next_cfg = at_ms + kConfigRefreshMs;
        };

        for (;;) {
            {
                std::lock_guard<std::mutex> lk(wake_mu);
                if (stop) break;
            }
            now = SteadyMs();
            if (now >= next_cfg) reload_config(now);

            const bool disc_usable = disc.ok;
            // ---------------- outgoing renderer events ----------------
            for (;;) {
                V4EventPost post;
                {
                    std::lock_guard<std::mutex> lk(box->mu);
                    if (box->outgoing.empty()) break;
                    post = std::move(box->outgoing.front());
                    box->outgoing.pop_front();
                }
                V4EventResult res;
                res.provider = post.provider;
                res.group_id = post.group_id;
                res.item_id = post.item_id;
                res.op_id = post.op_id;
                res.type = post.type;
                if (disc_usable && disc.events_ok) {
                    const std::string path = "/v4/bridge/events?provider=" + post.provider;
                    const std::string headers =
                        "Content-Type: application/json\r\n"
                        "Accept: application/json\r\n"
                        "X-WCB-Bridge-Token: " + disc.bridge_token + "\r\n";
                    HttpResponse r = http.Request(L"POST", disc.port, path, headers, post.body,
                                                  kMaxEventResponseBytes);
                    res.status = r.status;
                    res.accepted = r.ok && r.status == 200 &&
                                   r.body.find("\"ok\":true") != std::string::npos;
                    if (!res.accepted) {
                        const std::string code = ErrorCodeFromBody(r.body);
                        Log("v4_event_rejected type=" + post.type + " status=" + std::to_string(r.status) +
                            (code.empty() ? std::string() : (" code=" + code)));
                    }
                } else {
                    res.status = 0;
                    res.accepted = false;
                    Log(std::string("v4_event_rejected type=") + post.type +
                        " code=bridge_unavailable");
                }
                {
                    std::lock_guard<std::mutex> lk(box->mu);
                    box->results.push_back(std::move(res));
                }
                // Give the UI a chance to stop before the next post.
                {
                    std::lock_guard<std::mutex> lk(wake_mu);
                    if (stop) break;
                }
            }
            {
                std::lock_guard<std::mutex> lk(wake_mu);
                if (stop) break;
            }

            now = SteadyMs();
            if (now >= next_poll) {
                if (!disc.ok) {
                    mark_down(disc.error.empty() ? "config_unavailable" : disc.error, now);
                    next_poll = now + kPollIntervalMs;
                    next_cfg = now + kPollIntervalMs;
                } else {
                    const std::string headers =
                        "Authorization: Bearer " + disc.read_token + "\r\n"
                        "Accept: application/json\r\n";
                    HttpResponse r = http.Request(L"GET", disc.port, "/v4/snapshot", headers, std::string(),
                                                  kMaxSnapshotBytes);
                    if (!r.ok) {
                        mark_down(r.error.empty() ? "http_error" : r.error, now);
                        next_cfg = 0;
                        next_poll = now + kPollIntervalMs;
                    } else if (r.status != 200) {
                        mark_down("http_" + std::to_string(r.status), now);
                        next_cfg = 0;
                        next_poll = now + kPollIntervalMs;
                    } else {
                        SnapshotV4 snap;
                        std::string perr;
                        UiModelV4 model;
                        std::string merr;
                        bool parsed = parse_snapshot_v4(r.body, &snap, &perr);
                        bool built = parsed && BuildUiModelV4(snap, &model, &merr);
                        if (!built) {
                            std::string err = parsed ? ("ui_model:" + merr) : ("snapshot:" + perr);
                            if (err.size() > 160) err.resize(160);
                            mark_down(err, now);
                            next_cfg = 0;
                            next_poll = now + kPollIntervalMs;
                        } else {
                            const std::int64_t seq = model.seq;
                            std::size_t groups = 0, items = 0, pending = 0;
                            for (const auto& p : model.providers) {
                                groups += p.groups.size();
                                for (const auto& g : p.groups) {
                                    items += g.items.size();
                                    for (const auto& it : g.items) if (it.has_pending) ++pending;
                                }
                            }
                            bool connected_now = false;
                            bool accepted_seq = true;
                            std::uint64_t gen_now = link_gen;
                            {
                                std::lock_guard<std::mutex> lk(box->mu);
                                const bool was_up = box->link_up;
                                const bool identity_changed = (cfg_serial != cfg_serial_applied);
                                const bool should_accept = !was_up || identity_changed ||
                                                           !box->has_model || seq >= box->last_seq;
                                if (!was_up || identity_changed) {
                                    ++link_gen;
                                    gen_now = link_gen;
                                    connected_now = true;
                                }
                                if (should_accept) {
                                    box->model = std::move(model);
                                    box->has_model = true;
                                    box->last_seq = seq;
                                } else {
                                    accepted_seq = false;
                                }
                                box->link_up = true;
                                box->link_generation = link_gen;
                                box->last_error.clear();
                            }
                            if (accepted_seq) {
                                if (connected_now) {
                                    cfg_serial_applied = cfg_serial;
                                    Log("v4_poll_connected seq=" + std::to_string(seq) +
                                        " providers=" + std::to_string(snap.providers.size()) +
                                        " groups=" + std::to_string(groups) +
                                        " items=" + std::to_string(items) +
                                        " pending=" + std::to_string(pending) +
                                        " linkGen=" + std::to_string(gen_now) +
                                        " truncated=" + (snap.truncated ? "1" : "0"));
                                    logged_seq = seq;
                                    last_error.clear();
                                } else if (seq != logged_seq) {
                                    Log("v4_snapshot_seq seq=" + std::to_string(seq) +
                                        " groups=" + std::to_string(groups) +
                                        " items=" + std::to_string(items) +
                                        " pending=" + std::to_string(pending) +
                                        " truncated=" + (snap.truncated ? "1" : "0"));
                                    logged_seq = seq;
                                }
                            }
                            next_poll = now + kPollIntervalMs;
                        }
                    }
                }
            }

            {
                std::unique_lock<std::mutex> lk(wake_mu);
                if (stop) break;
                wake_cv.wait_for(lk, std::chrono::milliseconds(50), [this]() {
                    if (stop) return true;
                    std::lock_guard<std::mutex> blk(box->mu);
                    return !box->outgoing.empty();
                });
            }
        }

        {
            std::lock_guard<std::mutex> lk(box->mu);
            box->link_up = false;
            box->outgoing.clear();
        }
    }
};

V4Poller::V4Poller(std::wstring bridge_config_path, std::shared_ptr<V4PollMailbox> mailbox, LogFn log)
    : impl_(std::make_unique<Impl>()) {
    impl_->bridge_path = std::move(bridge_config_path);
    impl_->hub_path = HubConfigPathFor(impl_->bridge_path);
    impl_->box = std::move(mailbox);
    impl_->log = std::move(log);
}

V4Poller::~V4Poller() {
    Stop();
}

std::wstring V4Poller::HubConfigPathFor(const std::wstring& bridge_config_path) {
    const std::size_t slash = bridge_config_path.find_last_of(L"\\/");
    if (slash == std::wstring::npos) return L"hub.json";
    return bridge_config_path.substr(0, slash + 1) + L"hub.json";
}

void V4Poller::Start() {
    std::lock_guard<std::mutex> lk(impl_->ctrl_mu);
    if (impl_->started) return;
    {
        std::lock_guard<std::mutex> wlk(impl_->wake_mu);
        impl_->stop = false;
    }
    impl_->started = true;
    impl_->thread = std::thread([impl = impl_.get()]() { impl->Loop(); });
}

void V4Poller::Stop() {
    std::thread to_join;
    {
        std::lock_guard<std::mutex> lk(impl_->ctrl_mu);
        if (!impl_->started) return;
        {
            std::lock_guard<std::mutex> wlk(impl_->wake_mu);
            impl_->stop = true;
        }
        impl_->wake_cv.notify_all();
        to_join = std::move(impl_->thread);
        impl_->started = false;
    }
    if (to_join.joinable()) to_join.join();
}

bool V4Poller::Enqueue(V4EventPost post) {
    if (post.provider.empty() || post.body.empty()) return false;
    {
        std::lock_guard<std::mutex> lk(impl_->box->mu);
        impl_->box->outgoing.push_back(std::move(post));
    }
    impl_->wake_cv.notify_all();
    return true;
}

void V4Poller::ClearOutgoing() {
    {
        std::lock_guard<std::mutex> lk(impl_->box->mu);
        impl_->box->outgoing.clear();
    }
    impl_->wake_cv.notify_all();
}

} // namespace wcbv4
