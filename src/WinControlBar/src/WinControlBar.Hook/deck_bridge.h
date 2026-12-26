#pragma once
#include <atomic>
#include <cstdint>
#include <deque>
#include <memory>
#include <mutex>
#include <optional>
#include <string>
#include <thread>
#include <vector>
#include "deck_protocol.h"

struct DeckMailbox {
    std::mutex mu;
    std::optional<DeckSnapshot> latest;
    uint64_t generation = 0;
    bool dirty = false;
    std::wstring hubInstanceId;
    std::atomic<bool> linkUp{ false };
};

struct DeckEvent {
    std::wstring hubInstanceId, provider, widget, type;
    int64_t valueMilli = 0;
    int layoutRev = 0;
    int leaseEpoch = 0;
};

class DeckBridgeClient {
public:
    DeckBridgeClient(std::shared_ptr<DeckMailbox> box,
                     const std::atomic<uint64_t>& globalEpoch,
                     uint64_t myEpoch,
                     std::wstring bridgeFileOverride = L"");
    ~DeckBridgeClient();
    DeckBridgeClient(const DeckBridgeClient&) = delete;
    DeckBridgeClient& operator=(const DeckBridgeClient&) = delete;

    void Start();
    void Stop();
    bool EnqueueEvent(const DeckEvent& ev);
    bool IsRunning() const { return m_running.load(); }

private:
    void IoLoop();
    bool ShouldStop();
    bool LoadConfig();
    bool Connect();
    void Disconnect(bool clearQueue);
    bool SendAll(const std::string& data, int timeoutMs);
    void ProcessInput();
    bool SendPendingOne();
    std::wstring DefaultBridgeFile();

    std::shared_ptr<DeckMailbox> m_box;
    const std::atomic<uint64_t>& m_globalEpoch;
    uint64_t m_myEpoch;
    std::wstring m_fileOverride;
    std::thread m_thread;
    HANDLE m_stopEvent = nullptr;
    std::atomic<bool> m_running{ false };
    std::mutex m_outMu;
    std::deque<DeckEvent> m_out;
    bool m_acceptEvents = false;
    uint64_t m_connGen = 0;
    struct Config { std::string token, hubId; int port = 0; std::wstring hubIdW; } m_cfg;
    bool m_hasCfg = false;
    uintptr_t m_sock = ~uintptr_t(0); // INVALID_SOCKET
    std::string m_buf;
    bool m_discard = false;
    bool m_linkFrameSeen = false;
};
