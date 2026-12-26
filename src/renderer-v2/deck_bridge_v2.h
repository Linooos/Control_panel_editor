#pragma once
// Renderer v2 proto2 bridge client (PLAN-v2 DRAFT-2 sections 0.4, 0.6, 0.8).
//
// Self-contained Winsock2 + C++20 module. It does not include or touch the v1
// Hook/XAML code. One background I/O thread owns the socket, the receive
// buffer and the outbox drain; the UI thread talks to it through
// V2BridgeMailbox (latest validated snapshot), callbacks, EnqueueEvent().
//
// Protocol (must match src/deckhub2/bridge.py and src/deckhub2/state.py):
//   loopback TCP, newline-delimited compact JSON, frame <= 262144 bytes.
//   client -> hub, once per connection:
//     {"proto":2,"op":"hello","hubInstanceId":<cfg>,"token":<cfg>,"contract":2,
//      "schemaVersion":2,"catalogVersion":<local>,"catalogHash":<local>}
//   hub -> client: the FIRST frame must be a snapshot carrying
//     proto=2, schemaVersion=2, catalogVersion/catalogHash/hubInstanceId equal
//     to the local identity + bridge.json. Only after that check passes does
//     the client enter Authenticated, raise mailbox->linkUp, call
//     onAuthenticated/onSnapshot and open the outbox gate.
//   hub -> client: {"proto":2,"op":"reject","code":...,"hubCatalogHash"?}
//     or an identity mismatch on ANY snapshot frame => terminal Rejected state:
//     link/mailbox snapshot/identity + queued outbox are cleared, onRejected is
//     called exactly once, linkUp stays false and the I/O thread exits (no
//     automatic retry; explicit Start() may be called again).
//   Any other frame (invalid JSON, unexpected op, missing seq) fails closed the
//   same way. Frames longer than 262144 bytes are discarded up to and including
//   their newline; blank lines are ignored.
//   After authentication there is NO idle timeout: a quiet hub keeps the link
//   up indefinitely (idle > 2 s is explicitly supported).
//
// Events are queued only through the outbox (deck_outbox_v2.h): sliders
// (change/commit, hasValue=true) keep one latest-wins slot per
// (provider,row,item); click/more (hasValue=false, valueMilli=0) keep a bounded
// per-slot FIFO. EnqueueEvent refuses events unless the link is Authenticated
// for the same hubInstanceId and the epoch is still current.
//
// V2Event -> wire field mapping (see state.py HubState._parse_event_frame):
//   row events:   ev.row = "<rowId>", ev.item = "<slot>", ev.type = "change" |
//                 "commit" | "click".  Wire: "row":rowId,"slot":item,"type":type
//                 and "value":<milli/1000> ONLY for change/commit.
//   tile events:  ev.row = "@tile:<tileId>" (namespace reserved; row ids cannot
//                 start with '@'), ev.type = "click" | "more", ev.item = "click"
//                 or "more" for the split arrow ("main" is accepted as an alias
//                 for a click and normalized to the wire slot "click"; "more"
//                 must be paired with type "more"). MakeV2TileEvent() fills
//                 this in. Wire: "tile":<tileId> (never "row"), "slot":"click"
//                 or "more", "type" equal to the slot, and NO "value" key.
//   ev.valueMilli is in milli-units: 57500 -> "value":57.5, 60000 -> 60.
//   Frames that would be invalid on the wire (wrong shape, type "more" on a
//   provider row, unknown "@..." namespace, bad tile id/slot pairing, value
//   outside +-1000000000 milli, oversize) are refused at EnqueueEvent and
//   never enter the outbox.
//
// Threading: onAuthenticated/onSnapshot/onRejected run on the I/O thread.
// They must not block; calling EnqueueEvent is allowed, and calling Stop()
// from inside a callback is supported (it only requests the stop). Exceptions
// thrown by callbacks are swallowed. Never destroy the client from a callback.
//
// Epoch self-stop: pass a reference to the renderer's global epoch atomic and
// the value this instance was created for. When the atomic differs (or Stop
// is requested) the I/O thread closes the socket, clears mailbox snapshot /
// identity / linkUp and the outbox (generation++), records stopReason and
// exits without retrying.
//
// Config: the production default path is resolved by the CALLER and passed in;
// tests pass an explicit temporary file. LoadV2BridgeConfig accepts only
// host=="127.0.0.1", port 1..65535, hubInstanceId [A-Za-z0-9._-]{1,64},
// printable ASCII bridgeToken without quote/backslash (1..256 bytes) and a raw
// file <= 4096 bytes. Extra flat fields written by the Hub (proto, api,
// schemaVersion, catalogVersion, catalogHash, catalogAvailable, ...) are
// ignored. The client re-reads bridge.json on every (re)connect attempt so a
// restarted Hub with a new port/token/instance is picked up.
//
// Reconnect: on TCP failure or a lost link the thread retries with exponential
// backoff (200 ms doubling to 2000 ms, reset to 200 ms after an authenticated
// connection). Stop() sets a flag and joins; select/connect/sleep slices are
// <= 25 ms, so Stop is bounded and idempotent (`IsRunning()` goes false when
// the thread has exited, including after epoch self-stop or a terminal reject).

#include <atomic>
#include <cstddef>
#include <cstdint>
#include <functional>
#include <memory>
#include <mutex>
#include <string>
#include <thread>

#include "deck_outbox_v2.h"

inline constexpr uint32_t kV2BridgeProto = 2;
inline constexpr uint32_t kV2BridgeContract = 2;
inline constexpr uint32_t kV2BridgeSchemaVersion = 2;
inline constexpr size_t kV2BridgeMaxFrameBytes = 262144;
inline constexpr size_t kV2BridgeMaxConfigBytes = 4096;
inline constexpr size_t kV2BridgeMaxOutgoingBatch = 16;
inline constexpr char kV2BridgeTileRowPrefix[] = "@tile:";
inline constexpr int64_t kV2BridgeMaxAbsValueMilli = 1000000000;

// ---------------------------------------------------------------------------
// bridge.json
// ---------------------------------------------------------------------------
struct V2BridgeConfig {
    std::string host = "127.0.0.1";
    uint16_t port = 0;
    std::string hubInstanceId;
    std::string bridgeToken;
};

// Parse raw config bytes (<= 4096). `error` receives one of:
//   config_too_large, config_bom, config_invalid_json, config_duplicate_key,
//   config_missing_field:<name>, config_bad_type:<name>,
//   config_non_loopback_host, config_invalid_port, config_invalid_hub_id,
//   config_invalid_token
bool ParseV2BridgeConfig(const std::string& bytes, V2BridgeConfig& out, std::string* error = nullptr);
// Read `path` once (Win32 CreateFileW/ReadFile, wide path safe). `error` may
// also be config_open_failed. On failure `out` is untouched.
bool LoadV2BridgeConfig(const std::wstring& path, V2BridgeConfig& out, std::string* error = nullptr);

// ---------------------------------------------------------------------------
// Local immutable identity (startup catalog snapshot)
// ---------------------------------------------------------------------------
struct V2BridgeIdentity {
    uint32_t schemaVersion = kV2BridgeSchemaVersion;
    std::string catalogVersion;
    std::string catalogHash; // lowercase SHA-256 hex of the raw catalog bytes
    uint32_t contract = kV2BridgeContract;
};
// schemaVersion==2, contract==2, catalogVersion ^[A-Za-z0-9][A-Za-z0-9._-]{0,31}$,
// catalogHash ^[0-9a-f]{64}$.
bool V2BridgeIdentityValid(const V2BridgeIdentity& identity);

// ---------------------------------------------------------------------------
// Wire encoders (pure; exported for tests and for renderer-side previews)
// ---------------------------------------------------------------------------
// Newline-terminated hello frame.
std::string V2BridgeHelloFrame(const V2BridgeConfig& cfg, const V2BridgeIdentity& identity);
// Encode one outbox event as a complete newline-terminated proto2 event frame.
// Returns false and (if non-null) sets a fixed ASCII error on invalid shape /
// invalid tile targeting / value out of range / frame too large. See the
// mapping table at the top of this file.
bool V2BridgeEncodeEventFrame(const V2Event& ev, std::string& outFrame, std::string* error = nullptr);
// Build a discrete tile event in the canonical V2Event encoding:
// row="@tile:<tileId>", item=type ("click" or "more"), hasValue=false.
V2Event MakeV2TileEvent(const std::string& hubInstanceId, const std::string& provider,
                        const std::string& tileId, const std::string& type,
                        int64_t layoutRev, int64_t leaseEpoch);

// ---------------------------------------------------------------------------
// Mailbox: single-producer (I/O thread) / single-consumer (UI thread) state
// ---------------------------------------------------------------------------
struct V2BridgeMailbox {
    mutable std::mutex mu;
    std::string latestJson;      // newest validated snapshot line, without '\n'
    uint64_t seq = 0;            // its seq field
    bool hasSnapshot = false;    // false until first snapshot / after link down
    uint64_t generation = 0;     // ++ on every published snapshot and every clear
    bool dirty = false;          // UI may clear after consuming; set on update/clear
    std::string hubInstanceId;   // authenticated hub id; empty when unlinked
    std::atomic<bool> linkUp{ false }; // true only while Authenticated
};

// ---------------------------------------------------------------------------
// Structured status
// ---------------------------------------------------------------------------
enum class V2BridgeState : uint8_t { Stopped = 0, Connecting = 1, Handshaking = 2, Authenticated = 3, Rejected = 4 };
enum class V2BridgeStopReason : uint8_t { None = 0, Requested = 1, EpochChanged = 2, Rejected = 3 };
enum class V2BridgeRejectCode : uint8_t { None = 0, CatalogMismatch = 1, UnsupportedProto = 2, CatalogUnavailable = 3, Other = 4 };

// "none" | "catalog_mismatch" | "unsupported_proto" | "catalog_unavailable" | "other"
const char* V2BridgeRejectCodeName(V2BridgeRejectCode code);

struct V2BridgeReject {
    V2BridgeRejectCode code = V2BridgeRejectCode::None;
    std::string rawCode;    // Hub-provided "code" verbatim (bounded 128 bytes); empty if detected locally
    std::string detail;     // fixed ASCII diagnostic, see list below
    std::string hubCatalogHash; // from reject frame when it carried a string
    bool hasHubCatalogHash = false;
    bool retryable = false; // always false: a reject stops the I/O thread; call Start() again to retry explicitly
    bool IsReject() const { return code != V2BridgeRejectCode::None; }
};

// `detail` values:
//   hub_reject                       Hub sent {op:"reject",code:...}
//   invalid_local_identity           identity failed V2BridgeIdentityValid
//   invalid_json / not_an_object     frame is not a JSON object
//   unexpected_op                    "op" present but neither absent nor "reject"
//   missing_field:<name>             proto/schemaVersion/seq absent
//   proto_mismatch                   proto present but not integer 2  -> UnsupportedProto
//   schema_version_mismatch          schemaVersion not integer 2       -> CatalogMismatch
//   catalog_version_mismatch         catalogVersion absent/not string/different -> CatalogMismatch
//   catalog_hash_mismatch            catalogHash absent/not string/different    -> CatalogMismatch
//   hub_instance_mismatch            hubInstanceId absent/not string/different -> Other
//   invalid_seq                      seq not a non-negative integer
// Hub reject codes: catalog_mismatch -> CatalogMismatch, unsupported_proto ->
// UnsupportedProto, catalog_unavailable -> CatalogUnavailable, anything else
// (including missing/non-string) -> Other with rawCode as received.

struct V2BridgeStatus {
    V2BridgeState state = V2BridgeState::Stopped;
    V2BridgeStopReason stopReason = V2BridgeStopReason::None;
    bool linkUp = false;
    uint32_t connectAttempts = 0;   // TCP connect attempts started
    uint32_t authenticatedCount = 0; // successful first-frame confirmations over the client lifetime
    uint64_t snapshotsReceived = 0; // validated snapshot frames (including the first)
    uint64_t framesDroppedOversize = 0;
    std::string hubInstanceId;      // authenticated hub id; empty when unlinked
    std::string lastError;          // fixed diagnostic; never contains the token
    V2BridgeReject reject;          // meaningful when state == Rejected
};

// Optional callbacks. All run on the I/O thread; keep them short.
struct V2BridgeCallbacks {
    std::function<void()> onAuthenticated; // first snapshot validated; gate already open, mailbox linkUp true
    std::function<void(const std::string& snapshotJson, uint64_t seq)> onSnapshot; // every validated snapshot (after onAuthenticated on the first)
    std::function<void(const V2BridgeReject& reject)> onRejected; // terminal rejection, exactly once
};

// ---------------------------------------------------------------------------
// Client
// ---------------------------------------------------------------------------
class V2BridgeClient {
public:
    V2BridgeClient(std::shared_ptr<V2BridgeMailbox> box,
                   const std::atomic<uint64_t>& globalEpoch,
                   uint64_t myEpoch,
                   V2BridgeIdentity identity,
                   std::wstring bridgeConfigPath,
                   V2BridgeCallbacks callbacks = {});
    ~V2BridgeClient();
    V2BridgeClient(const V2BridgeClient&) = delete;
    V2BridgeClient& operator=(const V2BridgeClient&) = delete;

    // Idempotent while running. May be called again after the thread exited
    // (Stop, epoch self-stop, or terminal reject) to begin a fresh attempt;
    // a Rejected state is reset. Fails closed immediately (Stopped) if the
    // global epoch is already different from myEpoch.
    void Start();
    // Idempotent, bounded (<= ~25 ms slice + wake latency). Clears link state,
    // mailbox snapshot/identity and queued outbox if a link was authenticated.
    void Stop();
    bool IsRunning() const { return m_running.load(std::memory_order_acquire); }

    // Thread-safe; accepted only while Authenticated, epoch current, not
    // stopping, and ev.hubInstanceId equals the authenticated hub id.
    bool EnqueueEvent(const V2Event& ev);
    bool EnqueueEvent(V2Event&& ev);

    V2BridgeStatus Status() const;
    V2BridgeState State() const;
    V2BridgeReject LastReject() const;
    bool IsAuthenticated() const;
    // Outbox diagnostics (generation increments on every disconnect/clear).
    uint64_t OutboxGeneration() const { return m_outbox.Generation(); }
    size_t OutboxPending() const { return m_outbox.PendingCount(); }
    OutboxV2Stats OutboxStats() const { return m_outbox.Stats(); }

private:
    void IoThreadMain();
    bool ShouldStop() const;
    void DropAuthenticatedLink();
    void PublishSnapshot(const std::string& json, uint64_t seq, const std::string& hubId);
    bool EnqueueImpl(V2Event&& ev);

    std::shared_ptr<V2BridgeMailbox> m_box;
    V2BridgeCallbacks m_cb;
    V2BridgeIdentity m_identity;
    std::wstring m_configPath;
    const std::atomic<uint64_t>& m_globalEpoch;
    uint64_t m_myEpoch;

    mutable std::mutex m_lifeMu;
    std::thread m_thread;
    std::atomic<bool> m_running{ false };
    std::atomic<bool> m_stopRequested{ false };

    mutable std::mutex m_statusMu;
    V2BridgeStatus m_status;

    // Lock order: m_gateMu -> OutboxV2 internal mutex. Never call callbacks or
    // touch the socket while holding m_gateMu.
    mutable std::mutex m_gateMu;
    bool m_acceptEvents = false;
    std::string m_activeHubId;
    OutboxV2 m_outbox;
};
