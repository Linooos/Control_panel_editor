#include <winsock2.h>
#include <ws2tcpip.h>
#include <windows.h>
#include <shlobj.h>
#include <algorithm>
#include <chrono>
#include <fstream>
#include <memory>
#include <sstream>
#include "deck_bridge.h"
#include "config.h"

#pragma comment(lib, "ws2_32.lib")
#pragma comment(lib, "shell32.lib")

namespace {
bool HexRun(const std::string& s, size_t pos, size_t n, std::string& out) {
    if (pos + n > s.size()) return false;
    for (size_t i = 0; i < n; ++i) {
        char c = s[pos + i];
        if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f'))) return false;
    }
    out = s.substr(pos, n);
    return true;
}
std::wstring LocalAppDataForLog() {
    wchar_t buf[2048];
    DWORD n = GetEnvironmentVariableW(L"LOCALAPPDATA", buf, 2048);
    if (n > 0 && n < 2048) return std::wstring(buf, n);
    return L"";
}
void BridgeDiag(const std::string& msg) {
    try {
        std::wstring base = LocalAppDataForLog();
        if (base.empty()) return;
        std::wstring dir = base + L"\\WinControlBar";
        CreateDirectoryW(dir.c_str(), nullptr);
        std::ofstream f(dir + L"\\deck_bridge.log", std::ios::app | std::ios::binary);
        if (f) f << GetTickCount64() << " " << msg << "\n";
    } catch (...) {}
}
}

DeckBridgeClient::DeckBridgeClient(std::shared_ptr<DeckMailbox> box,
                                   const std::atomic<uint64_t>& globalEpoch,
                                   uint64_t myEpoch,
                                   std::wstring bridgeFileOverride)
    : m_box(std::move(box)), m_globalEpoch(globalEpoch), m_myEpoch(myEpoch),
      m_fileOverride(std::move(bridgeFileOverride)) {}

DeckBridgeClient::~DeckBridgeClient() { Stop(); }

std::wstring DeckBridgeClient::DefaultBridgeFile() {
    std::wstring base;
    PWSTR p = nullptr;
    if (SUCCEEDED(SHGetKnownFolderPath(FOLDERID_LocalAppData, 0, nullptr, &p)) && p) {
        base = p;
        CoTaskMemFree(p);
    }
    if (base.empty()) base = LocalAppDataForLog();
    if (base.empty()) return L"";
    return base + L"\\WinControlBarDeck\\hub\\bridge.json";
}

bool DeckBridgeClient::LoadConfig() {
    m_hasCfg = false;
    std::wstring path = m_fileOverride.empty() ? DefaultBridgeFile() : m_fileOverride;
    if (path.empty()) return false;
    std::ifstream ifs(path, std::ios::binary);
    if (!ifs) { BridgeDiag("loadcfg open_failed path=" + WideToUtf8(path)); return false; }
    std::ostringstream oss;
    char tmp[1024];
    size_t total = 0;
    while (ifs && total < 4096) {
        ifs.read(tmp, sizeof(tmp));
        std::streamsize n = ifs.gcount();
        if (n <= 0) break;
        total += (size_t)n;
        if (total > 4096) return false;
        oss.write(tmp, n);
    }
    std::string s = oss.str();
    if (s.size() > 4096) return false;
    Config cfg;
    size_t p = s.find("\"port\":");
    if (p == std::string::npos) return false;
    p += 7;
    while (p < s.size() && (s[p] == ' ' || s[p] == '\t')) ++p;
    size_t e = p;
    while (e < s.size() && s[e] >= '0' && s[e] <= '9') ++e;
    if (e == p || e - p > 5) return false;
    cfg.port = std::atoi(s.substr(p, e - p).c_str());
    if (cfg.port <= 0 || cfg.port > 65535) { BridgeDiag("loadcfg bad_port"); return false; }
    p = s.find("\"hubInstanceId\":\"");
    if (p == std::string::npos) return false;
    if (!HexRun(s, p + 17, 32, cfg.hubId)) { BridgeDiag("loadcfg bad_hubid"); return false; }
    p = s.find("\"bridgeToken\":\"");
    if (p == std::string::npos) return false;
    if (!HexRun(s, p + 15, 64, cfg.token)) { BridgeDiag("loadcfg bad_token"); return false; }
    cfg.hubIdW = Utf8ToWide(cfg.hubId);
    m_cfg = std::move(cfg);
    m_hasCfg = true;
    return true;
}

bool DeckBridgeClient::ShouldStop() {
    if (m_stopEvent && WaitForSingleObject(m_stopEvent, 0) == WAIT_OBJECT_0) return true;
    if (m_globalEpoch.load() != m_myEpoch) return true;
    return false;
}

bool DeckBridgeClient::Connect() {
    SOCKET s = socket(AF_INET, SOCK_STREAM, IPPROTO_TCP);
    if (s == INVALID_SOCKET) { BridgeDiag("connect socket_failed"); return false; }
    u_long nb = 1;
    ioctlsocket(s, FIONBIO, &nb);
    sockaddr_in addr{};
    addr.sin_family = AF_INET;
    addr.sin_port = htons((u_short)m_cfg.port);
    inet_pton(AF_INET, "127.0.0.1", &addr.sin_addr);
    int r = connect(s, (sockaddr*)&addr, sizeof(addr));
    if (r == SOCKET_ERROR && WSAGetLastError() != WSAEWOULDBLOCK) {
        BridgeDiag("connect failed err=" + std::to_string(WSAGetLastError()) + " port=" + std::to_string(m_cfg.port));
        closesocket(s); return false;
    }
    if (r == SOCKET_ERROR) {
        auto deadline = std::chrono::steady_clock::now() + std::chrono::milliseconds(300);
        while (std::chrono::steady_clock::now() < deadline) {
            if (ShouldStop()) { closesocket(s); return false; }
            fd_set wf, ef;
            FD_ZERO(&wf); FD_ZERO(&ef);
            FD_SET(s, &wf); FD_SET(s, &ef);
            timeval tv{ 0, 20000 };
            int sr = select(0, nullptr, &wf, &ef, &tv);
            if (sr > 0) {
                int err = 0; int len = sizeof(err);
                getsockopt(s, SOL_SOCKET, SO_ERROR, (char*)&err, &len);
                if (err != 0) { BridgeDiag("connect so_error=" + std::to_string(err)); closesocket(s); return false; }
                break;
            }
            if (sr == SOCKET_ERROR) { closesocket(s); return false; }
        }
    }
    int one = 1;
    setsockopt(s, IPPROTO_TCP, TCP_NODELAY, (char*)&one, sizeof(one));
    m_sock = (uintptr_t)s;
    m_buf.clear(); m_discard = false; m_linkFrameSeen = false;
    {
        std::lock_guard<std::mutex> lk(m_outMu);
        ++m_connGen;
        m_acceptEvents = false;
        m_out.clear();
    }
    m_box->linkUp.store(false);
    BridgeDiag("connected port=" + std::to_string(m_cfg.port));
    return true;
}

void DeckBridgeClient::Disconnect(bool clearQueue) {
    if (m_sock != ~uintptr_t(0)) {
        closesocket((SOCKET)m_sock);
        m_sock = ~uintptr_t(0);
    }
    m_buf.clear(); m_discard = false; m_linkFrameSeen = false;
    m_box->linkUp.store(false);
    if (clearQueue) {
        std::lock_guard<std::mutex> lk(m_outMu);
        m_acceptEvents = false;
        m_out.clear();
        ++m_connGen;
    }
}

bool DeckBridgeClient::SendAll(const std::string& data, int timeoutMs) {
    if (m_sock == ~uintptr_t(0)) return false;
    SOCKET s = (SOCKET)m_sock;
    size_t off = 0;
    auto deadline = std::chrono::steady_clock::now() + std::chrono::milliseconds(timeoutMs);
    while (off < data.size()) {
        if (ShouldStop()) return false;
        int n = send(s, data.data() + off, (int)std::min<size_t>(data.size() - off, 8192), 0);
        if (n > 0) { off += (size_t)n; continue; }
        int e = WSAGetLastError();
        if (e != WSAEWOULDBLOCK) return false;
        if (std::chrono::steady_clock::now() >= deadline) return false;
        fd_set wf; FD_ZERO(&wf); FD_SET(s, &wf);
        timeval tv{ 0, 20000 };
        if (select(0, nullptr, &wf, nullptr, &tv) == SOCKET_ERROR) return false;
    }
    return true;
}

void DeckBridgeClient::ProcessInput() {
    while (true) {
        size_t nl = m_buf.find('\n');
        if (nl == std::string::npos) {
            if (m_buf.size() > 262144) { m_discard = true; m_buf.clear(); }
            return;
        }
        std::string line = m_buf.substr(0, nl);
        m_buf.erase(0, nl + 1);
        if (m_discard) { m_discard = false; continue; }
        if (line.size() > 262144 || line.empty()) continue;
        DeckSnapshot snap;
        if (!ParseDeckSnapshotUtf8(line, snap)) continue;
        if (snap.hubInstanceId != m_cfg.hubIdW) continue;
        {
            std::lock_guard<std::mutex> lk(m_box->mu);
            m_box->latest = snap;
            m_box->generation++;
            m_box->dirty = true;
            m_box->hubInstanceId = snap.hubInstanceId;
        }
        {
            std::lock_guard<std::mutex> lk(m_outMu);
            if (!m_acceptEvents) { m_out.clear(); m_acceptEvents = true; }
        }
        m_linkFrameSeen = true;
        static ULONGLONG lastValidLog = 0;
        ULONGLONG now = GetTickCount64();
        if (now - lastValidLog > 2000) { lastValidLog = now; BridgeDiag("valid_snapshot seq=" + std::to_string((unsigned long long)snap.seq) + " widgets=" + std::to_string(snap.widgets.size())); }
        m_box->linkUp.store(true);
    }
}

bool DeckBridgeClient::SendPendingOne() {
    DeckEvent ev;
    bool have = false;
    {
        std::lock_guard<std::mutex> lk(m_outMu);
        if (!m_acceptEvents || m_out.empty()) return true;
        ev = m_out.front();
        m_out.pop_front();
        have = true;
    }
    if (!have) return true;
    std::string body;
    body.reserve(256);
    body += "{\"proto\":1,\"op\":\"event\",\"hubInstanceId\":\"";
    body += m_cfg.hubId;
    body += "\",\"provider\":\"";
    body += WideToUtf8(ev.provider);
    body += "\",\"widget\":\"";
    body += WideToUtf8(ev.widget);
    body += "\",\"type\":\"";
    body += WideToUtf8(ev.type);
    body += "\",\"value\":";
    body += DeckFormatMilliJson(ev.valueMilli);
    body += ",\"layoutRev\":" + std::to_string(ev.layoutRev);
    body += ",\"leaseEpoch\":" + std::to_string(ev.leaseEpoch);
    body += "}\n";
    return SendAll(body, 250);
}

void DeckBridgeClient::IoLoop() {
    WSADATA wsa{};
    int wr = WSAStartup(MAKEWORD(2, 2), &wsa);
    BridgeDiag("ioloop WSAStartup=" + std::to_string(wr));
    if (wr != 0) return;
    int backoffMs = 200;
    while (!ShouldStop()) {
        if (m_sock == ~uintptr_t(0)) {
            if (!m_hasCfg && !LoadConfig()) {
                DWORD r = WaitForSingleObject(m_stopEvent, 200);
                if (r == WAIT_OBJECT_0 || ShouldStop()) break;
                continue;
            }
            if (!Connect()) {
                m_box->linkUp.store(false);
                DWORD r = WaitForSingleObject(m_stopEvent, 200);
                if (r == WAIT_OBJECT_0 || ShouldStop()) break;
                continue;
            }
            std::string hello = "{\"proto\":1,\"op\":\"hello\",\"hubInstanceId\":\"" + m_cfg.hubId +
                                "\",\"token\":\"" + m_cfg.token + "\"}\n";
            if (!SendAll(hello, 1200)) {
                BridgeDiag("hello_send_failed");
                Disconnect(true);
                m_hasCfg = false;
                WaitForSingleObject(m_stopEvent, 200);
                continue;
            }
            backoffMs = 200;
        }
        SOCKET s = (SOCKET)m_sock;
        fd_set rf; FD_ZERO(&rf); FD_SET(s, &rf);
        timeval tv{ 0, 20000 };
        int sr = select(0, &rf, nullptr, nullptr, &tv);
        if (sr == SOCKET_ERROR) {
            Disconnect(true); m_hasCfg = false; continue;
        }
        if (sr > 0 && FD_ISSET(s, &rf)) {
            char buf[4096];
            int n = recv(s, buf, sizeof(buf), 0);
            if (n == 0) {
                Disconnect(true); m_hasCfg = false;
                DWORD r = WaitForSingleObject(m_stopEvent, (DWORD)backoffMs);
                if (r == WAIT_OBJECT_0 || ShouldStop()) break;
                backoffMs = (std::min)(1000, backoffMs + 100);
                continue;
            }
            if (n < 0) {
                int e = WSAGetLastError();
                if (e != WSAEWOULDBLOCK) {
                    Disconnect(true); m_hasCfg = false;
                    DWORD r = WaitForSingleObject(m_stopEvent, (DWORD)backoffMs);
                    if (r == WAIT_OBJECT_0 || ShouldStop()) break;
                    backoffMs = (std::min)(1000, backoffMs + 100);
                    continue;
                }
            } else if (n > 0) {
                m_buf.append(buf, (size_t)n);
                ProcessInput();
            }
        }
        if (!SendPendingOne()) {
            Disconnect(true); m_hasCfg = false;
            DWORD r = WaitForSingleObject(m_stopEvent, (DWORD)backoffMs);
            if (r == WAIT_OBJECT_0 || ShouldStop()) break;
            backoffMs = (std::min)(1000, backoffMs + 100);
        }
    }
    Disconnect(true);
    WSACleanup();
}

void DeckBridgeClient::Start() {
    if (m_running.exchange(true)) return;
    if (m_fileOverride.empty()) m_fileOverride = DefaultBridgeFile();
    BridgeDiag("start path=" + WideToUtf8(m_fileOverride));
    m_stopEvent = CreateEventW(nullptr, TRUE, FALSE, nullptr);
    m_thread = std::thread([this]() {
        try { IoLoop(); } catch (...) {}
        m_running.store(false);
    });
}

void DeckBridgeClient::Stop() {
    if (!m_running.load() && !m_thread.joinable()) return;
    if (m_stopEvent) SetEvent(m_stopEvent);
    if (m_thread.joinable()) m_thread.join();
    if (m_stopEvent) { CloseHandle(m_stopEvent); m_stopEvent = nullptr; }
    m_box->linkUp.store(false);
}

bool DeckBridgeClient::EnqueueEvent(const DeckEvent& ev) {
    if (ShouldStop()) return false;
    std::lock_guard<std::mutex> lk(m_outMu);
    if (!m_acceptEvents) return false;
    if (m_out.size() >= 64) {
        auto it = std::find_if(m_out.begin(), m_out.end(), [](const DeckEvent& e) { return e.type == L"change"; });
        if (it != m_out.end()) m_out.erase(it);
        else m_out.pop_front();
    }
    m_out.push_back(ev);
    return true;
}
