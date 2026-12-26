// Native tests for the renderer v2 proto2 bridge client.
// Build (Zig portable c++ driver, from the repository root):
//   .runtime\pytools\ziglang\zig.exe c++ -std=c++20 -O2 tests/native/v2_bridge_tests.cpp ^
//       src/renderer-v2/deck_bridge_v2.cpp src/renderer-v2/deck_outbox_v2.cpp ^
//       -lws2_32 -lshell32 -lole32 -o .runtime\v2_bridge.exe
// A real deckhub2 smoke server is exercised by tests/test_v2_bridge_integration.py
// which launches the executable built from this file (run mode only).
#include <winsock2.h>
#include <ws2tcpip.h>
#include <windows.h>

#include <algorithm>
#include <atomic>
#include <chrono>
#include <cstdint>
#include <cstdio>
#include <cstring>
#include <memory>
#include <mutex>
#include <string>
#include <thread>
#include <vector>

#include "../../src/renderer-v2/deck_bridge_v2.h"
#include "../../src/renderer-v2/deck_outbox_v2.h"

static int fails = 0;
static long long checks = 0;
#define CHECK(x) do { ++checks; if (!(x)) { std::printf("FAIL %s:%d: %s\n", __FILE__, __LINE__, #x); ++fails; } } while (0)
#define CHECK_MSG(x, msg) do { ++checks; if (!(x)) { std::printf("FAIL %s:%d: %s [%s]\n", __FILE__, __LINE__, #x, std::string(msg).c_str()); ++fails; } } while (0)

using Clock = std::chrono::steady_clock;

static void SleepMs(int ms) { std::this_thread::sleep_for(std::chrono::milliseconds(ms)); }

template <typename Pred>
static bool WaitUntil(Pred&& pred, int timeoutMs, int stepMs = 5) {
    const auto deadline = Clock::now() + std::chrono::milliseconds(timeoutMs);
    for (;;) {
        if (pred()) return true;
        if (Clock::now() >= deadline) return false;
        SleepMs(stepMs);
    }
}

static long long ElapsedMs(Clock::time_point start) {
    return std::chrono::duration_cast<std::chrono::milliseconds>(Clock::now() - start).count();
}

// ---------------------------------------------------------------------------
// Fixed identities / frames
// ---------------------------------------------------------------------------
static const std::string kHub(32, 'a');
static const std::string kHub2(32, 'c');
static const std::string kTok(64, 'b');
static const std::string kVer = "2026.12.26.2";
static const std::string kHash = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
static const std::string kHashOther = "fedcba9876543210fedcba9876543210fedcba9876543210fedcba9876543210";

static V2BridgeIdentity GoodIdentity() {
    V2BridgeIdentity id;
    id.schemaVersion = 2;
    id.catalogVersion = kVer;
    id.catalogHash = kHash;
    id.contract = 2;
    return id;
}

static std::string ConfigJson(int port, const std::string& hub = kHub, const std::string& token = kTok, bool extras = true) {
    std::string s = "{\"proto\":2,\"api\":2,\"hubInstanceId\":\"" + hub + "\",\"host\":\"127.0.0.1\",\"port\":" + std::to_string(port) +
                    ",\"bridgeToken\":\"" + token + "\"";
    if (extras) {
        s += ",\"schemaVersion\":2,\"catalogVersion\":\"" + kVer + "\",\"catalogHash\":\"" + kHash + "\",\"catalogAvailable\":true";
    }
    s += "}";
    return s;
}

static std::string Snap(uint64_t seq, const std::string& hub = kHub, const std::string& ver = kVer, const std::string& hash = kHash) {
    return "{\"proto\":2,\"schemaVersion\":2,\"catalogVersion\":\"" + ver + "\",\"catalogHash\":\"" + hash +
           "\",\"hubInstanceId\":\"" + hub + "\",\"seq\":" + std::to_string(seq) +
           ",\"connected\":true,\"rows\":[{\"provider\":\"local.fan\",\"id\":\"duty\",\"template\":\"inline-slider\",\"items\":["
           "{\"slot\":\"main\",\"kernel\":\"slider\",\"props\":{\"min\":0,\"max\":100,\"step\":5},\"state\":{\"value\":40,\"enabled\":true}}]}],"
           "\"tiles\":[{\"provider\":\"local.fan\",\"id\":\"power\",\"kind\":\"toggle\",\"active\":false}]}";
}

static std::string ReplaceFirst(std::string s, const std::string& from, const std::string& to) {
    const size_t p = s.find(from);
    if (p != std::string::npos) s.replace(p, from.size(), to);
    return s;
}

static std::string PaddedSnap(uint64_t seq, size_t targetLen) {
    std::string base = "{\"proto\":2,\"schemaVersion\":2,\"catalogVersion\":\"" + kVer + "\",\"catalogHash\":\"" + kHash +
                       "\",\"hubInstanceId\":\"" + kHub + "\",\"seq\":" + std::to_string(seq) +
                       ",\"connected\":true,\"rows\":[],\"tiles\":[],\"pad\":\"\"}";
    if (base.size() > targetLen) return std::string();
    const size_t padLen = targetLen - base.size();
    const size_t pos = base.rfind("\"\"");
    base.replace(pos, 2, std::string(1, '"') + std::string(padLen, 'a') + std::string(1, '"'));
    return base;
}

static V2Event RowEvent(const std::string& row, const std::string& item, const std::string& type, bool hasValue, int64_t valueMilli,
                        int64_t layoutRev = 1, int64_t leaseEpoch = 1, const std::string& hub = kHub, const std::string& provider = "local.fan") {
    V2Event e;
    e.hubInstanceId = hub;
    e.provider = provider;
    e.row = row;
    e.item = item;
    e.type = type;
    e.valueMilli = valueMilli;
    e.layoutRev = layoutRev;
    e.leaseEpoch = leaseEpoch;
    e.hasValue = hasValue;
    return e;
}

static V2Event RowClick(const std::string& row, const std::string& slot, int64_t layoutRev = 1, int64_t leaseEpoch = 1) {
    return RowEvent(row, slot, "click", false, 0, layoutRev, leaseEpoch);
}

// ---------------------------------------------------------------------------
// Temp bridge.json helpers (wide Win32 paths)
// ---------------------------------------------------------------------------
static std::wstring TempConfigPath() {
    static std::atomic<int> counter{0};
    wchar_t dir[MAX_PATH];
    DWORD n = GetTempPathW(MAX_PATH, dir);
    std::wstring base = (n > 0 && n < MAX_PATH) ? std::wstring(dir, n) : std::wstring(L".\\");
    return base + L"wcb_v2_bridge_" + std::to_wstring(GetCurrentProcessId()) + L"_" + std::to_wstring(counter.fetch_add(1)) + L".json";
}

static bool WriteBytes(const std::wstring& path, const std::string& bytes) {
    HANDLE h = CreateFileW(path.c_str(), GENERIC_WRITE, 0, nullptr, CREATE_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (h == INVALID_HANDLE_VALUE) return false;
    DWORD wrote = 0;
    const BOOL ok = WriteFile(h, bytes.data(), static_cast<DWORD>(bytes.size()), &wrote, nullptr);
    CloseHandle(h);
    return ok && wrote == bytes.size();
}

static std::wstring WriteConfigFile(int port, const std::string& hub = kHub, const std::string& token = kTok) {
    const std::wstring path = TempConfigPath();
    return WriteBytes(path, ConfigJson(port, hub, token)) ? path : std::wstring();
}

// ---------------------------------------------------------------------------
// Loopback fake Hub transport
// ---------------------------------------------------------------------------
struct Listener {
    SOCKET s = INVALID_SOCKET;
    int port = 0;
    bool Open() {
        s = socket(AF_INET, SOCK_STREAM, IPPROTO_TCP);
        if (s == INVALID_SOCKET) return false;
        sockaddr_in a{};
        a.sin_family = AF_INET;
        a.sin_addr.s_addr = htonl(INADDR_LOOPBACK);
        a.sin_port = 0;
        if (bind(s, reinterpret_cast<sockaddr*>(&a), static_cast<int>(sizeof(a))) != 0) return false;
        int al = static_cast<int>(sizeof(a));
        if (getsockname(s, reinterpret_cast<sockaddr*>(&a), &al) != 0) return false;
        port = ntohs(a.sin_port);
        return listen(s, 8) == 0;
    }
    SOCKET Accept(int timeoutMs) {
        const auto deadline = Clock::now() + std::chrono::milliseconds(timeoutMs);
        for (;;) {
            const auto now = Clock::now();
            if (now >= deadline) return INVALID_SOCKET;
            const long long rem = std::chrono::duration_cast<std::chrono::milliseconds>(deadline - now).count();
            fd_set rf;
            FD_ZERO(&rf);
            FD_SET(s, &rf);
            timeval tv{};
            tv.tv_sec = static_cast<long>(rem / 1000);
            tv.tv_usec = static_cast<long>((rem % 1000) * 1000);
            const int sr = select(0, &rf, nullptr, nullptr, &tv);
            if (sr > 0 && FD_ISSET(s, &rf)) return accept(s, nullptr, nullptr);
            if (sr == SOCKET_ERROR) return INVALID_SOCKET;
        }
    }
    // True when a new connection is waiting to be accepted within ms.
    bool HasPending(int ms) {
        fd_set rf;
        FD_ZERO(&rf);
        FD_SET(s, &rf);
        timeval tv{};
        tv.tv_sec = ms / 1000;
        tv.tv_usec = (ms % 1000) * 1000;
        const int sr = select(0, &rf, nullptr, nullptr, &tv);
        return sr > 0 && FD_ISSET(s, &rf);
    }
    void Close() {
        if (s != INVALID_SOCKET) closesocket(s);
        s = INVALID_SOCKET;
    }
    ~Listener() { Close(); }
};

struct Conn {
    enum class Result { Line, Timeout, Closed, Error };
    SOCKET s = INVALID_SOCKET;
    std::string buf;
    bool closed = false;
    void Attach(SOCKET x) { s = x; buf.clear(); closed = false; }
    bool Send(const std::string& data) {
        size_t off = 0;
        while (off < data.size()) {
            const int n = send(s, data.data() + off, static_cast<int>((std::min)(data.size() - off, static_cast<size_t>(65536))), 0);
            if (n <= 0) return false;
            off += static_cast<size_t>(n);
        }
        return true;
    }
    bool SendLine(const std::string& line) { return Send(line + "\n"); }
    Result ReadLine(std::string& out, int timeoutMs) {
        const auto deadline = Clock::now() + std::chrono::milliseconds(timeoutMs);
        for (;;) {
            const size_t nl = buf.find('\n');
            if (nl != std::string::npos) {
                out = buf.substr(0, nl);
                buf.erase(0, nl + 1);
                if (!out.empty() && out.back() == '\r') out.pop_back();
                return Result::Line;
            }
            if (closed) return Result::Closed;
            const auto now = Clock::now();
            if (now >= deadline) return Result::Timeout;
            const long long rem = std::chrono::duration_cast<std::chrono::milliseconds>(deadline - now).count();
            fd_set rf;
            FD_ZERO(&rf);
            FD_SET(s, &rf);
            timeval tv{};
            tv.tv_sec = static_cast<long>(rem / 1000);
            tv.tv_usec = static_cast<long>((rem % 1000) * 1000);
            const int sr = select(0, &rf, nullptr, nullptr, &tv);
            if (sr == 0) continue;
            if (sr == SOCKET_ERROR) return Result::Error;
            char tmp[8192];
            const int n = recv(s, tmp, static_cast<int>(sizeof(tmp)), 0);
            if (n > 0) {
                buf.append(tmp, static_cast<size_t>(n));
                continue;
            }
            if (n == 0) {
                closed = true;
                return Result::Closed;
            }
            const int e = WSAGetLastError();
            if (e == WSAEWOULDBLOCK || e == WSAEINTR) continue;
            closed = true;
            return Result::Error;
        }
    }
    bool ReadLineWithin(std::string& out, int timeoutMs) { return ReadLine(out, timeoutMs) == Result::Line; }
    bool WaitClosed(int timeoutMs) {
        const auto deadline = Clock::now() + std::chrono::milliseconds(timeoutMs);
        while (!closed && Clock::now() < deadline) {
            fd_set rf;
            FD_ZERO(&rf);
            FD_SET(s, &rf);
            timeval tv{};
            tv.tv_sec = 0;
            tv.tv_usec = 25 * 1000;
            const int sr = select(0, &rf, nullptr, nullptr, &tv);
            if (sr <= 0) continue;
            char tmp[4096];
            const int n = recv(s, tmp, static_cast<int>(sizeof(tmp)), 0);
            if (n > 0) {
                buf.append(tmp, static_cast<size_t>(n));
                continue;
            }
            if (n == 0) {
                closed = true;
                break;
            }
            const int e = WSAGetLastError();
            if (e == WSAEWOULDBLOCK || e == WSAEINTR) continue;
            closed = true;
            break;
        }
        return closed;
    }
    void Close() {
        if (s != INVALID_SOCKET) closesocket(s);
        s = INVALID_SOCKET;
    }
    ~Conn() { Close(); }
};

static bool ReadHelloAsExpected(Conn& c, int port, const std::string& hub = kHub, const std::string& token = kTok) {
    std::string hello;
    if (!c.ReadLineWithin(hello, 2500)) return false;
    V2BridgeConfig cfg;
    cfg.host = "127.0.0.1";
    cfg.port = static_cast<uint16_t>(port);
    cfg.hubInstanceId = hub;
    cfg.bridgeToken = token;
    return hello + "\n" == V2BridgeHelloFrame(cfg, GoodIdentity());
}

// ---------------------------------------------------------------------------
// A. Config, identity and pure event encoding
// ---------------------------------------------------------------------------
static void TestConfigParsing() {
    V2BridgeConfig cfg;
    std::string err;
    CHECK(ParseV2BridgeConfig(ConfigJson(51234), cfg, &err));
    CHECK(cfg.host == "127.0.0.1");
    CHECK(cfg.port == 51234);
    CHECK(cfg.hubInstanceId == kHub);
    CHECK(cfg.bridgeToken == kTok);
    CHECK(err.empty());

    // Only the four required fields, boundary ports.
    CHECK(ParseV2BridgeConfig("{\"host\":\"127.0.0.1\",\"port\":1,\"hubInstanceId\":\"hub-1\",\"bridgeToken\":\"tok\"}", cfg, &err));
    CHECK(cfg.port == 1 && cfg.bridgeToken == "tok");
    CHECK(ParseV2BridgeConfig("{ \"bridgeToken\" : \"tok\" , \"hubInstanceId\" : \"H_1.x\" , \"port\" : 65535 , \"host\" : \"127.0.0.1\" }", cfg, &err));
    CHECK(cfg.port == 65535 && cfg.hubInstanceId == "H_1.x");

    auto rejected = [&](const std::string& bytes, const std::string& expected) {
        V2BridgeConfig untouched;
        untouched.port = 4242;
        untouched.hubInstanceId = "keep";
        const bool ok = ParseV2BridgeConfig(bytes, untouched, &err);
        CHECK_MSG(!ok, expected);
        CHECK_MSG(!ok && err == expected, err + " expected " + expected);
        CHECK(untouched.port == 4242 && untouched.hubInstanceId == "keep");
    };
    // Loopback only.
    rejected(ReplaceFirst(ConfigJson(5000), "\"host\":\"127.0.0.1\"", "\"host\":\"localhost\""), "config_non_loopback_host");
    rejected(ReplaceFirst(ConfigJson(5000), "\"host\":\"127.0.0.1\"", "\"host\":\"0.0.0.0\""), "config_non_loopback_host");
    rejected(ReplaceFirst(ConfigJson(5000), "\"host\":\"127.0.0.1\"", "\"host\":\"192.168.1.9\""), "config_non_loopback_host");
    rejected(ReplaceFirst(ConfigJson(5000), "\"host\":\"127.0.0.1\"", "\"host\":\"127.0.0.2\""), "config_non_loopback_host");
    rejected(ReplaceFirst(ConfigJson(5000), "\"host\":\"127.0.0.1\"", "\"host\":\"::1\""), "config_non_loopback_host");
    rejected(ReplaceFirst(ConfigJson(5000), ",\"host\":\"127.0.0.1\"", ""), "config_missing_field:host");
    rejected(ReplaceFirst(ConfigJson(5000), "\"host\":\"127.0.0.1\"", "\"host\":127"), "config_bad_type:host");
    // Ports.
    rejected("{\"host\":\"127.0.0.1\",\"port\":0,\"hubInstanceId\":\"h\",\"bridgeToken\":\"t\"}", "config_invalid_port");
    rejected("{\"host\":\"127.0.0.1\",\"port\":65536,\"hubInstanceId\":\"h\",\"bridgeToken\":\"t\"}", "config_invalid_port");
    rejected("{\"host\":\"127.0.0.1\",\"port\":-1,\"hubInstanceId\":\"h\",\"bridgeToken\":\"t\"}", "config_invalid_port");
    rejected("{\"host\":\"127.0.0.1\",\"port\":12.5,\"hubInstanceId\":\"h\",\"bridgeToken\":\"t\"}", "config_invalid_port");
    rejected("{\"host\":\"127.0.0.1\",\"port\":1e3,\"hubInstanceId\":\"h\",\"bridgeToken\":\"t\"}", "config_invalid_port");
    rejected("{\"host\":\"127.0.0.1\",\"port\":\"5000\",\"hubInstanceId\":\"h\",\"bridgeToken\":\"t\"}", "config_bad_type:port");
    rejected("{\"host\":\"127.0.0.1\",\"hubInstanceId\":\"h\",\"bridgeToken\":\"t\"}", "config_missing_field:port");
    // Hub id / token.
    rejected("{\"host\":\"127.0.0.1\",\"port\":1,\"hubInstanceId\":\"\",\"bridgeToken\":\"t\"}", "config_invalid_hub_id");
    rejected("{\"host\":\"127.0.0.1\",\"port\":1,\"hubInstanceId\":\"a b\",\"bridgeToken\":\"t\"}", "config_invalid_hub_id");
    rejected("{\"host\":\"127.0.0.1\",\"port\":1,\"hubInstanceId\":\"" + std::string(65, 'a') + "\",\"bridgeToken\":\"t\"}", "config_invalid_hub_id");
    rejected("{\"host\":\"127.0.0.1\",\"port\":1,\"hubInstanceId\":\"h\"}", "config_missing_field:bridgeToken");
    rejected("{\"host\":\"127.0.0.1\",\"port\":1,\"hubInstanceId\":\"h\",\"bridgeToken\":\"\"}", "config_invalid_token");
    rejected("{\"host\":\"127.0.0.1\",\"port\":1,\"hubInstanceId\":\"h\",\"bridgeToken\":\"a\\\"b\"}", "config_invalid_token");
    rejected("{\"host\":\"127.0.0.1\",\"port\":1,\"hubInstanceId\":\"h\",\"bridgeToken\":\"a\\\\b\"}", "config_invalid_token");
    rejected("{\"host\":\"127.0.0.1\",\"port\":1,\"hubInstanceId\":\"h\",\"bridgeToken\":\"a\\nb\"}", "config_invalid_token");
    rejected("{\"host\":\"127.0.0.1\",\"port\":1,\"hubInstanceId\":\"h\",\"bridgeToken\":5}", "config_bad_type:bridgeToken");
    rejected("{\"host\":\"127.0.0.1\",\"port\":1,\"hubInstanceId\":\"h\",\"bridgeToken\":\"t\",\"bridgeToken\":\"u\"}", "config_duplicate_key");
    rejected("{\"host\":\"127.0.0.1\",\"port\":1,\"hubInstanceId\":\"h\",\"bridgeToken\":\"t\",}", "config_invalid_json");
    rejected("{\"host\":\"127.0.0.1\",\"port\":1,\"hubInstanceId\":\"h\",\"bridgeToken\":\"t\"} trail", "config_invalid_json");
    rejected("", "config_invalid_json");
    rejected("[]", "config_invalid_json");
    rejected("\xEF\xBB\xBF" "{\"host\":\"127.0.0.1\",\"port\":1,\"hubInstanceId\":\"h\",\"bridgeToken\":\"t\"}", "config_bom");

    // 4096-byte raw limit is inclusive; 4097 is rejected before parsing.
    const std::string prefix = "{\"host\":\"127.0.0.1\",\"port\":9,\"hubInstanceId\":\"h\",\"bridgeToken\":\"t\",\"pad\":\"";
    const std::string suffix = "\"}";
    std::string exact = prefix + std::string(4096 - prefix.size() - suffix.size(), 'x') + suffix;
    CHECK(exact.size() == 4096);
    CHECK(ParseV2BridgeConfig(exact, cfg, &err));
    CHECK(cfg.port == 9);
    std::string over = prefix + std::string(4096 + 1 - prefix.size() - suffix.size(), 'x') + suffix;
    CHECK(over.size() == 4097);
    CHECK(!ParseV2BridgeConfig(over, cfg, &err));
    CHECK(err == "config_too_large");

    // File loader: missing file, valid file, oversize file, untouched on failure.
    const std::wstring missing = TempConfigPath();
    V2BridgeConfig keep;
    keep.port = 77;
    CHECK(!LoadV2BridgeConfig(missing, keep, &err));
    CHECK(err == "config_open_failed" && keep.port == 77);
    const std::wstring good = TempConfigPath();
    CHECK(WriteBytes(good, ConfigJson(40123)));
    CHECK(LoadV2BridgeConfig(good, keep, &err));
    CHECK(keep.port == 40123 && keep.hubInstanceId == kHub && keep.bridgeToken == kTok);
    DeleteFileW(good.c_str());
    const std::wstring big = TempConfigPath();
    CHECK(WriteBytes(big, over));
    CHECK(!LoadV2BridgeConfig(big, keep, &err));
    CHECK(err == "config_too_large" && keep.port == 40123);
    DeleteFileW(big.c_str());
}

static void TestIdentityAndHello() {
    CHECK(V2BridgeIdentityValid(GoodIdentity()));
    V2BridgeIdentity id = GoodIdentity();
    id.schemaVersion = 1; CHECK(!V2BridgeIdentityValid(id));
    id = GoodIdentity(); id.schemaVersion = 3; CHECK(!V2BridgeIdentityValid(id));
    id = GoodIdentity(); id.contract = 1; CHECK(!V2BridgeIdentityValid(id));
    id = GoodIdentity(); id.contract = 3; CHECK(!V2BridgeIdentityValid(id));
    id = GoodIdentity(); id.catalogVersion.clear(); CHECK(!V2BridgeIdentityValid(id));
    id = GoodIdentity(); id.catalogVersion = ".bad"; CHECK(!V2BridgeIdentityValid(id));
    id = GoodIdentity(); id.catalogVersion = "bad version"; CHECK(!V2BridgeIdentityValid(id));
    id = GoodIdentity(); id.catalogVersion = std::string(33, 'v'); CHECK(!V2BridgeIdentityValid(id));
    id = GoodIdentity(); id.catalogVersion = std::string(32, 'v'); CHECK(V2BridgeIdentityValid(id));
    id = GoodIdentity(); id.catalogHash = kHashOther; id.catalogHash[0] = 'A'; CHECK(!V2BridgeIdentityValid(id));
    id = GoodIdentity(); id.catalogHash.pop_back(); CHECK(!V2BridgeIdentityValid(id));
    id = GoodIdentity(); id.catalogHash[63] = 'g'; CHECK(!V2BridgeIdentityValid(id));

    V2BridgeConfig cfg;
    cfg.port = 45678;
    cfg.hubInstanceId = kHub;
    cfg.bridgeToken = kTok;
    const std::string hello = V2BridgeHelloFrame(cfg, GoodIdentity());
    const std::string expected = "{\"proto\":2,\"op\":\"hello\",\"hubInstanceId\":\"" + kHub + "\",\"token\":\"" + kTok +
                                 "\",\"contract\":2,\"schemaVersion\":2,\"catalogVersion\":\"" + kVer + "\",\"catalogHash\":\"" + kHash + "\"}\n";
    CHECK(hello == expected);
    CHECK(hello.find("\"proto\":1") == std::string::npos);
    CHECK(hello.rfind("{\"proto\":2,\"op\":\"hello\"", 0) == 0);
}

static void TestEventEncoding() {
    std::string out, err;
    // Slider commit: milli -> exact decimal JSON number.
    CHECK(V2BridgeEncodeEventFrame(RowEvent("duty", "main", "commit", true, 57500), out, &err));
    CHECK(out == "{\"proto\":2,\"op\":\"event\",\"hubInstanceId\":\"" + kHub + "\",\"provider\":\"local.fan\",\"row\":\"duty\",\"slot\":\"main\",\"type\":\"commit\",\"value\":57.5,\"layoutRev\":1,\"leaseEpoch\":1}\n");
    CHECK(V2BridgeEncodeEventFrame(RowEvent("duty", "main", "change", true, 60000), out, &err));
    CHECK(out.find("\"value\":60,") != std::string::npos);
    CHECK(V2BridgeEncodeEventFrame(RowEvent("duty", "main", "change", true, 0), out, &err));
    CHECK(out.find("\"value\":0,") != std::string::npos);
    CHECK(V2BridgeEncodeEventFrame(RowEvent("duty", "main", "change", true, 1), out, &err));
    CHECK(out.find("\"value\":0.001,") != std::string::npos);
    CHECK(V2BridgeEncodeEventFrame(RowEvent("duty", "main", "change", true, -500), out, &err));
    CHECK(out.find("\"value\":-0.5,") != std::string::npos);
    CHECK(V2BridgeEncodeEventFrame(RowEvent("duty", "main", "commit", true, 1000000000), out, &err));
    CHECK(out.find("\"value\":1000000,") != std::string::npos);
    CHECK(V2BridgeEncodeEventFrame(RowEvent("duty", "main", "commit", true, -1000000000), out, &err));
    CHECK(out.find("\"value\":-1000000,") != std::string::npos);
    CHECK(V2BridgeEncodeEventFrame(RowEvent("duty", "main", "commit", true, 999999999), out, &err));
    CHECK(out.find("\"value\":999999.999,") != std::string::npos);

    // Row click: no value key at all.
    CHECK(V2BridgeEncodeEventFrame(RowClick("ctl", "boost", 4, 3), out, &err));
    CHECK(out == "{\"proto\":2,\"op\":\"event\",\"hubInstanceId\":\"" + kHub + "\",\"provider\":\"local.fan\",\"row\":\"ctl\",\"slot\":\"boost\",\"type\":\"click\",\"layoutRev\":4,\"leaseEpoch\":3}\n");
    CHECK(out.find("value") == std::string::npos);

    // Tile events: wire uses "tile" (never "row"), slot == type, no value.
    V2Event tc = MakeV2TileEvent(kHub, "local.fan", "power", "click", 7, 2);
    CHECK(tc.row == "@tile:power" && tc.item == "click" && tc.type == "click" && !tc.hasValue && tc.valueMilli == 0);
    CHECK(V2BridgeEncodeEventFrame(tc, out, &err));
    CHECK(out == "{\"proto\":2,\"op\":\"event\",\"hubInstanceId\":\"" + kHub + "\",\"provider\":\"local.fan\",\"tile\":\"power\",\"slot\":\"click\",\"type\":\"click\",\"layoutRev\":7,\"leaseEpoch\":2}\n");
    CHECK(out.find("\"row\"") == std::string::npos && out.find("value") == std::string::npos);
    V2Event tm = MakeV2TileEvent(kHub, "local.fan", "mode", "more", 1, 1);
    CHECK(V2BridgeEncodeEventFrame(tm, out, &err));
    CHECK(out == "{\"proto\":2,\"op\":\"event\",\"hubInstanceId\":\"" + kHub + "\",\"provider\":\"local.fan\",\"tile\":\"mode\",\"slot\":\"more\",\"type\":\"more\",\"layoutRev\":1,\"leaseEpoch\":1}\n");
    // PLAN-style "main" alias for a tile click is normalized to wire slot "click".
    V2Event alias = RowEvent("@tile:sync", "main", "click", false, 0);
    CHECK(V2BridgeEncodeEventFrame(alias, out, &err));
    CHECK(out.find("\"tile\":\"sync\",\"slot\":\"click\",\"type\":\"click\"") != std::string::npos && out.find("value") == std::string::npos);

    // Invalid shapes / targets / values are refused, with fixed error codes.
    auto bad = [&](const V2Event& e, const std::string& code) {
        std::string frame;
        std::string er;
        const bool ok = V2BridgeEncodeEventFrame(e, frame, &er);
        CHECK_MSG(!ok, code);
        CHECK_MSG(er == code, er + " expected " + code);
    };
    bad(RowEvent("duty", "main", "click", true, 500), "invalid_event_shape");      // discrete carrying value
    bad(RowEvent("duty", "main", "commit", false, 0), "invalid_event_shape");     // slider without value
    bad(RowEvent("duty", "main", "click", false, 5), "invalid_event_shape");      // discrete valueMilli must be 0
    bad(RowEvent("duty", "main", "commit", true, 1000000001), "value_out_of_range");
    bad(RowEvent("duty", "main", "commit", true, -1000000001), "value_out_of_range");
    bad(RowEvent("ctl", "boost", "more", false, 0), "invalid_row_event_type");
    bad(RowEvent("@other", "click", "click", false, 0), "invalid_row_namespace");
    bad(RowEvent("@tile:", "click", "click", false, 0), "invalid_tile_id");
    bad(RowEvent("@tile:Bad Id", "click", "click", false, 0), "invalid_tile_id");
    bad(RowEvent("@tile:power", "click", "more", false, 0), "invalid_tile_slot");
    bad(RowEvent("@tile:power", "main", "more", false, 0), "invalid_tile_slot");
    bad(RowEvent("@tile:power", "more", "click", false, 0), "invalid_tile_slot");
    bad(RowEvent("@tile:power", "click", "change", true, 500), "invalid_tile_event_type");
    bad(RowEvent("@tile:power", "main", "commit", true, 500), "invalid_tile_event_type");
    bad(RowEvent("duty", "main", "click", false, 0, 1, 1, ""), "invalid_event_shape");
    bad(RowEvent("", "main", "commit", true, 500), "invalid_event_shape");
    V2Event huge = RowClick(std::string(300000, 'r'), "boost");
    bad(huge, "frame_too_large");
    // Escaping is well-formed even for awkward but non-empty identifiers; Hub will reject unknown ids itself.
    V2Event quoted = RowClick("ctl\"x", "boost");
    CHECK(V2BridgeEncodeEventFrame(quoted, out, &err));
    CHECK(out.find("\\\"x\"") != std::string::npos);
}

// ---------------------------------------------------------------------------
// B. First frame is the confirmation: reject / identity mismatch cases
// ---------------------------------------------------------------------------
struct RejectProbe {
    std::atomic<int> auth{ 0 };
    std::atomic<int> snap{ 0 };
    std::atomic<int> rejected{ 0 };
    V2BridgeReject last;
};

static V2BridgeCallbacks MakeCallbacks(RejectProbe& probe) {
    V2BridgeCallbacks cb;
    cb.onAuthenticated = [&probe]() { probe.auth.fetch_add(1); };
    cb.onSnapshot = [&probe](const std::string&, uint64_t) { probe.snap.fetch_add(1); };
    cb.onRejected = [&probe](const V2BridgeReject& r) {
        probe.last = r;
        probe.rejected.fetch_add(1);
    };
    return cb;
}

static void RunFirstFrameCase(const char* name, const std::string& frameBytes, V2BridgeRejectCode code,
                              const std::string& rawCode, const std::string& detail,
                              bool hasHash = false, const std::string& hash = "") {
    Listener lis;
    CHECK_MSG(lis.Open(), name);
    const std::wstring cfgPath = WriteConfigFile(lis.port);
    CHECK_MSG(!cfgPath.empty(), name);
    auto box = std::make_shared<V2BridgeMailbox>();
    std::atomic<uint64_t> epoch{ 3 };
    RejectProbe probe;
    bool ok = true;
    {
        V2BridgeClient client(box, epoch, 3, GoodIdentity(), cfgPath, MakeCallbacks(probe));
        client.Start();
        Conn c;
        SOCKET accepted = lis.Accept(3000);
        CHECK_MSG(accepted != INVALID_SOCKET, name);
        if (accepted == INVALID_SOCKET) return;
        c.Attach(accepted);
        CHECK_MSG(ReadHelloAsExpected(c, lis.port), name);
        CHECK_MSG(WaitUntil([&] { return client.State() == V2BridgeState::Handshaking; }, 500), name);
        CHECK_MSG(!box->linkUp.load(), name);
        CHECK_MSG(!client.EnqueueEvent(RowClick("ctl", "boost")), name);
        CHECK_MSG(client.OutboxGeneration() == 0 && client.OutboxPending() == 0, name);
        if (!c.Send(frameBytes + "\n")) ok = false;
        CHECK_MSG(ok, name);
        {
            CHECK_MSG(WaitUntil([&] { return !client.IsRunning(); }, 2500), name);
            const V2BridgeStatus st = client.Status();
            CHECK_MSG(st.state == V2BridgeState::Rejected, name);
            CHECK_MSG(st.stopReason == V2BridgeStopReason::Rejected, name);
            CHECK_MSG(st.linkUp == false, name);
            CHECK_MSG(st.reject.code == code, name);
            CHECK_MSG(st.reject.rawCode == rawCode, name);
            CHECK_MSG(st.reject.detail == detail, name);
            CHECK_MSG(st.reject.hasHubCatalogHash == hasHash, name);
            if (hasHash) CHECK_MSG(st.reject.hubCatalogHash == hash, name);
            CHECK_MSG(st.reject.retryable == false, name);
            CHECK_MSG(st.lastError == detail, name);
            CHECK_MSG(st.authenticatedCount == 0 && st.snapshotsReceived == 0, name);
            CHECK_MSG(st.connectAttempts == 1, name);
            CHECK_MSG(probe.rejected.load() == 1, name);
            CHECK_MSG(probe.auth.load() == 0 && probe.snap.load() == 0, name);
            CHECK_MSG(probe.last.code == code && probe.last.rawCode == rawCode && probe.last.detail == detail && probe.last.retryable == false, name);
            CHECK_MSG(probe.last.hasHubCatalogHash == hasHash, name);
            {
                std::lock_guard<std::mutex> lk(box->mu);
                CHECK_MSG(!box->hasSnapshot && box->latestJson.empty() && box->hubInstanceId.empty() && box->seq == 0 && box->generation == 0, name);
            }
            CHECK_MSG(!client.EnqueueEvent(RowClick("ctl", "boost")), name);
            CHECK_MSG(client.OutboxGeneration() == 0 && client.OutboxPending() == 0, name);
            CHECK_MSG(c.WaitClosed(1500), name);
            CHECK_MSG(!lis.HasPending(300), name); // terminal: no automatic retry
            CHECK_MSG(client.State() == V2BridgeState::Rejected, name);
            CHECK_MSG(probe.rejected.load() == 1, name);
            client.Stop();
            client.Stop();
            CHECK_MSG(!client.IsRunning(), name);
        }
    }
    DeleteFileW(cfgPath.c_str());
}

static void TestFirstFrameRejects() {
    const std::string base = Snap(5);
    // Hub reject frames.
    RunFirstFrameCase("reject_catalog_mismatch", "{\"proto\":2,\"op\":\"reject\",\"code\":\"catalog_mismatch\",\"hubCatalogHash\":\"" + kHashOther + "\"}", V2BridgeRejectCode::CatalogMismatch, "catalog_mismatch", "hub_reject", true, kHashOther);
    RunFirstFrameCase("reject_unsupported_proto", "{\"proto\":2,\"op\":\"reject\",\"code\":\"unsupported_proto\"}", V2BridgeRejectCode::UnsupportedProto, "unsupported_proto", "hub_reject");
    RunFirstFrameCase("reject_catalog_unavailable", "{\"proto\":2,\"op\":\"reject\",\"code\":\"catalog_unavailable\"}", V2BridgeRejectCode::CatalogUnavailable, "catalog_unavailable", "hub_reject");
    RunFirstFrameCase("reject_unknown_code", "{\"proto\":2,\"op\":\"reject\",\"code\":\"rate_limited\"}", V2BridgeRejectCode::Other, "rate_limited", "hub_reject");
    RunFirstFrameCase("reject_missing_code", "{\"proto\":2,\"op\":\"reject\"}", V2BridgeRejectCode::Other, "", "hub_reject");
    RunFirstFrameCase("reject_nonstring_code", "{\"proto\":2,\"op\":\"reject\",\"code\":7}", V2BridgeRejectCode::Other, "", "hub_reject");
    // First snapshot identity mismatches (fail-closed before linkUp).
    RunFirstFrameCase("proto1", ReplaceFirst(base, "\"proto\":2", "\"proto\":1"), V2BridgeRejectCode::UnsupportedProto, "", "proto_mismatch");
    RunFirstFrameCase("proto_string", ReplaceFirst(base, "\"proto\":2", "\"proto\":\"2\""), V2BridgeRejectCode::UnsupportedProto, "", "proto_mismatch");
    RunFirstFrameCase("proto_missing", ReplaceFirst(base, "\"proto\":2,", ""), V2BridgeRejectCode::Other, "", "missing_field:proto");
    RunFirstFrameCase("schema_1", ReplaceFirst(base, "\"schemaVersion\":2", "\"schemaVersion\":1"), V2BridgeRejectCode::CatalogMismatch, "", "schema_version_mismatch");
    RunFirstFrameCase("schema_string", ReplaceFirst(base, "\"schemaVersion\":2", "\"schemaVersion\":\"2\""), V2BridgeRejectCode::CatalogMismatch, "", "schema_version_mismatch");
    RunFirstFrameCase("schema_missing", ReplaceFirst(base, "\"schemaVersion\":2,", ""), V2BridgeRejectCode::Other, "", "missing_field:schemaVersion");
    RunFirstFrameCase("version_wrong", Snap(5, kHub, "2026.12.26.3"), V2BridgeRejectCode::CatalogMismatch, "", "catalog_version_mismatch");
    RunFirstFrameCase("version_missing", ReplaceFirst(base, "\"catalogVersion\":\"" + kVer + "\",", ""), V2BridgeRejectCode::CatalogMismatch, "", "catalog_version_mismatch");
    RunFirstFrameCase("version_null", Snap(5, kHub, ""), V2BridgeRejectCode::CatalogMismatch, "", "catalog_version_mismatch");
    RunFirstFrameCase("hash_wrong", Snap(5, kHub, kVer, kHashOther), V2BridgeRejectCode::CatalogMismatch, "", "catalog_hash_mismatch");
    RunFirstFrameCase("hash_missing", ReplaceFirst(base, ",\"catalogHash\":\"" + kHash + "\"", ""), V2BridgeRejectCode::CatalogMismatch, "", "catalog_hash_mismatch");
    RunFirstFrameCase("hash_uppercase", Snap(5, kHub, kVer, "0123456789ABCDEF0123456789abcdef0123456789abcdef0123456789abcdef"), V2BridgeRejectCode::CatalogMismatch, "", "catalog_hash_mismatch");
    RunFirstFrameCase("hub_wrong", Snap(5, kHub2), V2BridgeRejectCode::Other, "", "hub_instance_mismatch");
    RunFirstFrameCase("hub_missing", ReplaceFirst(base, "\"hubInstanceId\":\"" + kHub + "\",", ""), V2BridgeRejectCode::Other, "", "hub_instance_mismatch");
    RunFirstFrameCase("seq_missing", ReplaceFirst(base, ",\"seq\":5", ""), V2BridgeRejectCode::Other, "", "missing_field:seq");
    RunFirstFrameCase("seq_string", ReplaceFirst(base, "\"seq\":5", "\"seq\":\"5\""), V2BridgeRejectCode::Other, "", "invalid_seq");
    RunFirstFrameCase("seq_negative", ReplaceFirst(base, "\"seq\":5", "\"seq\":-1"), V2BridgeRejectCode::Other, "", "invalid_seq");
    RunFirstFrameCase("invalid_json", "this is not json", V2BridgeRejectCode::Other, "", "invalid_json");
    RunFirstFrameCase("truncated_json", "{\"proto\":2,\"op\":\"reject\"", V2BridgeRejectCode::Other, "", "invalid_json");
    RunFirstFrameCase("not_object", "[1,2,3]", V2BridgeRejectCode::Other, "", "invalid_json");
    RunFirstFrameCase("unexpected_op", ReplaceFirst(base, "{\"proto\":2,", "{\"proto\":2,\"op\":\"event\","), V2BridgeRejectCode::Other, "", "unexpected_op");
    // Garbage first frame is terminal even if a valid snapshot follows immediately.
    RunFirstFrameCase("garbage_then_valid", "garbage\n" + Snap(6), V2BridgeRejectCode::Other, "", "invalid_json");
}

static void TestInvalidLocalIdentity() {
    Listener lis;
    CHECK(lis.Open());
    const std::wstring cfgPath = WriteConfigFile(lis.port);
    auto box = std::make_shared<V2BridgeMailbox>();
    std::atomic<uint64_t> epoch{ 1 };
    V2BridgeIdentity bad = GoodIdentity();
    bad.catalogHash = "NOT-A-HASH";
    RejectProbe probe;
    V2BridgeClient client(box, epoch, 1, bad, cfgPath, MakeCallbacks(probe));
    client.Start();
    CHECK(WaitUntil([&] { return !client.IsRunning(); }, 1500));
    const V2BridgeStatus st = client.Status();
    CHECK(st.state == V2BridgeState::Rejected);
    CHECK(st.stopReason == V2BridgeStopReason::Rejected);
    CHECK(st.reject.code == V2BridgeRejectCode::Other);
    CHECK(st.reject.detail == "invalid_local_identity");
    CHECK(st.reject.retryable == false);
    CHECK(probe.rejected.load() == 1 && probe.last.detail == "invalid_local_identity");
    CHECK(probe.auth.load() == 0);
    CHECK(!box->linkUp.load());
    CHECK(!lis.HasPending(300)); // never dialled
    CHECK(!client.EnqueueEvent(RowClick("ctl", "boost")));
    client.Stop();
    client.Stop();
    DeleteFileW(cfgPath.c_str());
}

// ---------------------------------------------------------------------------
// C. Happy path: hello, first snapshot confirmation, event serialization,
//    snapshot updates, 262144 boundary, idle > 2 s on one connection.
// ---------------------------------------------------------------------------
static void TestHappyPathFramingIdle() {
    Listener lis;
    CHECK(lis.Open());
    const std::wstring cfgPath = WriteConfigFile(lis.port);
    auto box = std::make_shared<V2BridgeMailbox>();
    std::atomic<uint64_t> epoch{ 7 };
    RejectProbe probe;
    {
        V2BridgeClient client(box, epoch, 7, GoodIdentity(), cfgPath, MakeCallbacks(probe));
        const auto t0 = Clock::now();
        client.Start();
        CHECK(client.IsRunning());
        Conn c;
        SOCKET accepted = lis.Accept(3000);
        CHECK(accepted != INVALID_SOCKET);
        if (accepted == INVALID_SOCKET) return;
        c.Attach(accepted);
        CHECK(ReadHelloAsExpected(c, lis.port));
        CHECK(WaitUntil([&] { return client.State() == V2BridgeState::Handshaking; }, 800));
        // First snapshot is the only confirmation: before it there is no link,
        // no callback and the outbox refuses events.
        SleepMs(160);
        CHECK(client.State() == V2BridgeState::Handshaking);
        CHECK(!box->linkUp.load());
        CHECK(probe.auth.load() == 0 && probe.snap.load() == 0);
        CHECK(!client.EnqueueEvent(RowClick("ctl", "boost")));
        CHECK(client.OutboxPending() == 0 && client.OutboxGeneration() == 0);

        const std::string s1 = Snap(1);
        CHECK(c.SendLine(s1));
        CHECK(WaitUntil([&] { return box->linkUp.load(); }, 2500));
        CHECK(client.State() == V2BridgeState::Authenticated);
        CHECK(client.IsAuthenticated());
        CHECK(probe.auth.load() == 1 && probe.snap.load() == 1);
        uint64_t mailGen = 0;
        {
            std::lock_guard<std::mutex> lk(box->mu);
            CHECK(box->hasSnapshot && box->latestJson == s1 && box->seq == 1 && box->hubInstanceId == kHub && box->dirty);
            mailGen = box->generation;
            CHECK(mailGen >= 1);
        }
        V2BridgeStatus st = client.Status();
        CHECK(st.state == V2BridgeState::Authenticated && st.linkUp && st.stopReason == V2BridgeStopReason::None);
        CHECK(st.connectAttempts == 1 && st.authenticatedCount == 1 && st.snapshotsReceived == 1);
        CHECK(st.hubInstanceId == kHub && st.lastError.empty() && !st.reject.IsReject());

        // Wrong-hub event is refused at the gate; valid events from both lanes are queued.
        CHECK(!client.EnqueueEvent(RowEvent("ctl", "wronghub", "click", false, 0, 1, 1, kHub2)));
        V2Event badValue = RowEvent("duty", "main", "commit", true, 1000000001);
        CHECK(!client.EnqueueEvent(badValue));
        CHECK(client.EnqueueEvent(RowEvent("duty", "main", "commit", true, 57500, 1, 1)));
        CHECK(client.EnqueueEvent(RowClick("ctl", "boost", 1, 1)));
        CHECK(client.EnqueueEvent(RowClick("ctl", "boost", 1, 1)));
        V2Event tileClick = MakeV2TileEvent(kHub, "local.fan", "power", "click", 1, 1);
        V2Event tileMore = MakeV2TileEvent(kHub, "local.fan", "mode", "more", 1, 1);
        CHECK(client.EnqueueEvent(tileClick));
        CHECK(client.EnqueueEvent(tileMore));
        const std::vector<std::string> expectedFrames = {
            "{\"proto\":2,\"op\":\"event\",\"hubInstanceId\":\"" + kHub + "\",\"provider\":\"local.fan\",\"row\":\"duty\",\"slot\":\"main\",\"type\":\"commit\",\"value\":57.5,\"layoutRev\":1,\"leaseEpoch\":1}\n",
            "{\"proto\":2,\"op\":\"event\",\"hubInstanceId\":\"" + kHub + "\",\"provider\":\"local.fan\",\"row\":\"ctl\",\"slot\":\"boost\",\"type\":\"click\",\"layoutRev\":1,\"leaseEpoch\":1}\n",
            "{\"proto\":2,\"op\":\"event\",\"hubInstanceId\":\"" + kHub + "\",\"provider\":\"local.fan\",\"row\":\"ctl\",\"slot\":\"boost\",\"type\":\"click\",\"layoutRev\":1,\"leaseEpoch\":1}\n",
            "{\"proto\":2,\"op\":\"event\",\"hubInstanceId\":\"" + kHub + "\",\"provider\":\"local.fan\",\"tile\":\"power\",\"slot\":\"click\",\"type\":\"click\",\"layoutRev\":1,\"leaseEpoch\":1}\n",
            "{\"proto\":2,\"op\":\"event\",\"hubInstanceId\":\"" + kHub + "\",\"provider\":\"local.fan\",\"tile\":\"mode\",\"slot\":\"more\",\"type\":\"more\",\"layoutRev\":1,\"leaseEpoch\":1}\n",
        };
        std::vector<std::string> got;
        for (int k = 0; k < 5; ++k) {
            std::string line;
            CHECK_MSG(c.ReadLineWithin(line, 2500), "missing event frame " + std::to_string(k));
            got.push_back(line);
        }
        std::vector<bool> used(expectedFrames.size(), false);
        int clickCount = 0;
        for (const std::string& line : got) {
            bool found = false;
            for (size_t k = 0; k < expectedFrames.size(); ++k) {
                if (!used[k] && line + "\n" == expectedFrames[k]) {
                    used[k] = true;
                    found = true;
                    if (k == 1 || k == 2) ++clickCount;
                    break;
                }
            }
            CHECK_MSG(found, line);
        }
        CHECK(clickCount == 2); // two fast clicks are two frames, never coalesced
        CHECK(used[0] && used[1] && used[2] && used[3] && used[4]);
        for (const std::string& line : got) {
            if (line.find("\"type\":\"click\"") != std::string::npos || line.find("\"type\":\"more\"") != std::string::npos) {
                CHECK_MSG(line.find("value") == std::string::npos, line);
            }
        }
        std::string extra;
        CHECK(c.ReadLine(extra, 150) == Conn::Result::Timeout);

        // Authoritative update: same link, mailbox replaced, generation advances.
        const std::string s2 = Snap(2);
        CHECK(c.SendLine(s2));
        CHECK(WaitUntil([&] { return box->seq == 2; }, 2500));
        CHECK(box->linkUp.load());
        CHECK(client.State() == V2BridgeState::Authenticated);
        CHECK(probe.auth.load() == 1 && probe.snap.load() == 2);
        {
            std::lock_guard<std::mutex> lk(box->mu);
            CHECK(box->latestJson == s2 && box->hasSnapshot && box->generation > mailGen && box->dirty && box->hubInstanceId == kHub);
            mailGen = box->generation;
        }
        CHECK(client.Status().connectAttempts == 1 && client.Status().authenticatedCount == 1 && client.Status().snapshotsReceived == 2);

        // Frame size boundary: exactly 262144 bytes is accepted...
        const std::string maxFrame = PaddedSnap(3, kV2BridgeMaxFrameBytes);
        CHECK(maxFrame.size() == kV2BridgeMaxFrameBytes);
        CHECK(c.Send(maxFrame + "\n"));
        CHECK(WaitUntil([&] { return box->seq == 3; }, 3000));
        CHECK(client.State() == V2BridgeState::Authenticated);
        CHECK(client.Status().snapshotsReceived == 3);
        CHECK(client.Status().framesDroppedOversize == 0);
        {
            std::lock_guard<std::mutex> lk(box->mu);
            CHECK(box->latestJson == maxFrame && box->generation > mailGen);
            mailGen = box->generation;
        }
        // ...262145 bytes is discarded through its newline; the next frame is processed normally.
        const std::string overFrame = PaddedSnap(98, kV2BridgeMaxFrameBytes + 1);
        const std::string s4 = Snap(4);
        CHECK(overFrame.size() == kV2BridgeMaxFrameBytes + 1);
        CHECK(c.Send(overFrame + "\n" + s4 + "\n"));
        CHECK(WaitUntil([&] { return box->seq == 4; }, 3000));
        CHECK(client.State() == V2BridgeState::Authenticated);
        CHECK(client.Status().snapshotsReceived == 4);
        CHECK(client.Status().framesDroppedOversize == 1);
        CHECK(probe.auth.load() == 1 && probe.snap.load() == 4);
        {
            std::lock_guard<std::mutex> lk(box->mu);
            CHECK(box->latestJson == s4 && box->generation > mailGen);
        }

        // Idle > 2 s with the hub sending nothing: the link stays up and the outbox still works.
        SleepMs(2300);
        CHECK(box->linkUp.load());
        CHECK(client.State() == V2BridgeState::Authenticated);
        st = client.Status();
        CHECK(st.connectAttempts == 1 && st.authenticatedCount == 1 && st.linkUp);
        CHECK(probe.auth.load() == 1);
        CHECK(client.EnqueueEvent(RowClick("ctl", "afteridle", 2, 1)));
        std::string idleLine;
        CHECK(c.ReadLineWithin(idleLine, 2500));
        CHECK(idleLine + "\n" == "{\"proto\":2,\"op\":\"event\",\"hubInstanceId\":\"" + kHub + "\",\"provider\":\"local.fan\",\"row\":\"ctl\",\"slot\":\"afteridle\",\"type\":\"click\",\"layoutRev\":2,\"leaseEpoch\":1}\n");
        CHECK(client.Status().connectAttempts == 1 && probe.auth.load() == 1);
        (void)t0;
        client.Stop();
        client.Stop();
        CHECK(!client.IsRunning());
        CHECK(!box->linkUp.load());
    }
    DeleteFileW(cfgPath.c_str());
}

// ---------------------------------------------------------------------------
// D. Disconnect clears mailbox/identity/outbox; reconnect waits for a fresh
//    confirmed snapshot; old events are never replayed; Stop is bounded.
// ---------------------------------------------------------------------------
static void TestDisconnectReconnectClears() {
    Listener lis;
    CHECK(lis.Open());
    const std::wstring cfgPath = WriteConfigFile(lis.port);
    auto box = std::make_shared<V2BridgeMailbox>();
    std::atomic<uint64_t> epoch{ 11 };
    RejectProbe probe;
    {
        V2BridgeClient client(box, epoch, 11, GoodIdentity(), cfgPath, MakeCallbacks(probe));
        client.Start();
        Conn c1;
        SOCKET a1 = lis.Accept(3000);
        CHECK(a1 != INVALID_SOCKET);
        if (a1 == INVALID_SOCKET) return;
        c1.Attach(a1);
        CHECK(ReadHelloAsExpected(c1, lis.port));
        CHECK(c1.SendLine(Snap(1)));
        CHECK(WaitUntil([&] { return box->linkUp.load(); }, 2500));
        CHECK(client.EnqueueEvent(RowClick("ctl", "before", 1, 1)));
        std::string line;
        CHECK(c1.ReadLineWithin(line, 2000));
        CHECK(line.find("\"slot\":\"before\"") != std::string::npos);
        uint64_t mailGen = 0;
        {
            std::lock_guard<std::mutex> lk(box->mu);
            mailGen = box->generation;
        }
        const uint64_t outGen = client.OutboxGeneration();

        // Server drops the link.
        c1.Close();
        CHECK(WaitUntil([&] { return !box->linkUp.load() && client.State() != V2BridgeState::Authenticated; }, 2500));
        CHECK(probe.auth.load() == 1 && probe.snap.load() == 1);
        CHECK(client.OutboxGeneration() > outGen);
        CHECK(client.OutboxPending() == 0);
        {
            std::lock_guard<std::mutex> lk(box->mu);
            CHECK(!box->hasSnapshot && box->latestJson.empty() && box->hubInstanceId.empty() && box->seq == 0);
            CHECK(box->generation > mailGen && box->dirty);
            mailGen = box->generation;
        }
        CHECK(client.Status().linkUp == false && client.Status().hubInstanceId.empty());
        CHECK(client.Status().lastError == "disconnected");
        CHECK(!client.EnqueueEvent(RowClick("ctl", "whiledown", 1, 1)));
        CHECK(client.OutboxPending() == 0);
        const uint64_t outGenDown = client.OutboxGeneration();

        // Second connection: hello again, but no snapshot => still Handshaking,
        // no old events retransmitted, outbox closed.
        Conn c2;
        SOCKET a2 = lis.Accept(3000);
        CHECK(a2 != INVALID_SOCKET);
        if (a2 == INVALID_SOCKET) return;
        c2.Attach(a2);
        CHECK(ReadHelloAsExpected(c2, lis.port));
        CHECK(WaitUntil([&] { return client.State() == V2BridgeState::Handshaking; }, 800));
        std::string stale;
        CHECK(c2.ReadLine(stale, 260) == Conn::Result::Timeout);
        CHECK(!box->linkUp.load());
        CHECK(!client.EnqueueEvent(RowClick("ctl", "handshake", 1, 1)));
        CHECK(client.OutboxGeneration() == outGenDown);
        CHECK(probe.auth.load() == 1);
        const std::string s10 = Snap(10);
        CHECK(c2.SendLine(s10));
        CHECK(WaitUntil([&] { return box->linkUp.load(); }, 2500));
        CHECK(client.State() == V2BridgeState::Authenticated);
        CHECK(probe.auth.load() == 2 && probe.snap.load() == 2);
        CHECK(client.Status().authenticatedCount == 2 && client.Status().snapshotsReceived == 2);
        {
            std::lock_guard<std::mutex> lk(box->mu);
            CHECK(box->latestJson == s10 && box->seq == 10 && box->hubInstanceId == kHub && box->generation > mailGen && box->dirty);
            mailGen = box->generation;
        }
        CHECK(client.EnqueueEvent(RowClick("ctl", "fresh", 1, 1)));
        CHECK(c2.ReadLineWithin(line, 2000));
        CHECK(line.find("\"slot\":\"fresh\"") != std::string::npos);
        CHECK(line.find("before") == std::string::npos && line.find("whiledown") == std::string::npos);
        const uint64_t outGenAuth2 = client.OutboxGeneration();

        // Bounded, idempotent Stop clears the live link state as well.
        const auto tStop = Clock::now();
        client.Stop();
        const long long stopMs = ElapsedMs(tStop);
        CHECK_MSG(stopMs < 1000, std::to_string(stopMs));
        CHECK(!client.IsRunning());
        const V2BridgeStatus st = client.Status();
        CHECK(st.state == V2BridgeState::Stopped && st.stopReason == V2BridgeStopReason::Requested);
        CHECK(st.linkUp == false && st.hubInstanceId.empty());
        CHECK(!box->linkUp.load());
        CHECK(client.OutboxGeneration() > outGenAuth2);
        CHECK(client.OutboxPending() == 0);
        {
            std::lock_guard<std::mutex> lk(box->mu);
            CHECK(!box->hasSnapshot && box->latestJson.empty() && box->hubInstanceId.empty() && box->seq == 0);
            CHECK(box->generation > mailGen && box->dirty);
        }
        const uint64_t genAfterStop = client.OutboxGeneration();
        const auto tStop2 = Clock::now();
        client.Stop();
        client.Stop();
        CHECK_MSG(ElapsedMs(tStop2) < 500, std::to_string(ElapsedMs(tStop2)));
        CHECK(client.OutboxGeneration() == genAfterStop); // idempotent: no extra clear
        CHECK(!client.EnqueueEvent(RowClick("ctl", "afterstop", 1, 1)));
        CHECK(c2.WaitClosed(1500));
        CHECK(!lis.HasPending(250));
    }
    DeleteFileW(cfgPath.c_str());
}

// ---------------------------------------------------------------------------
// E. Epoch self-stop
// ---------------------------------------------------------------------------
static void TestEpochAutoStop() {
    Listener lis;
    CHECK(lis.Open());
    const std::wstring cfgPath = WriteConfigFile(lis.port);
    auto box = std::make_shared<V2BridgeMailbox>();
    std::atomic<uint64_t> epoch{ 5 };
    RejectProbe probe;
    {
        V2BridgeClient client(box, epoch, 5, GoodIdentity(), cfgPath, MakeCallbacks(probe));
        client.Start();
        Conn c;
        SOCKET a = lis.Accept(3000);
        CHECK(a != INVALID_SOCKET);
        if (a == INVALID_SOCKET) return;
        c.Attach(a);
        CHECK(ReadHelloAsExpected(c, lis.port));
        CHECK(c.SendLine(Snap(1)));
        CHECK(WaitUntil([&] { return box->linkUp.load(); }, 2500));
        CHECK(client.EnqueueEvent(RowClick("ctl", "preepoch", 1, 1)));
        std::string line;
        CHECK(c.ReadLineWithin(line, 2000));
        uint64_t mailGen = 0;
        {
            std::lock_guard<std::mutex> lk(box->mu);
            mailGen = box->generation;
        }
        const uint64_t outGen = client.OutboxGeneration();
        epoch.store(6); // global epoch advances; no UI timer or Stop() call
        const auto t = Clock::now();
        CHECK(WaitUntil([&] { return !client.IsRunning(); }, 2500));
        CHECK(ElapsedMs(t) < 2000);
        const V2BridgeStatus st = client.Status();
        CHECK(st.state == V2BridgeState::Stopped);
        CHECK(st.stopReason == V2BridgeStopReason::EpochChanged);
        CHECK(st.linkUp == false && st.hubInstanceId.empty());
        CHECK(st.lastError == "epoch_changed");
        CHECK(!box->linkUp.load());
        CHECK(client.OutboxGeneration() > outGen);
        CHECK(client.OutboxPending() == 0);
        {
            std::lock_guard<std::mutex> lk(box->mu);
            CHECK(!box->hasSnapshot && box->latestJson.empty() && box->hubInstanceId.empty() && box->seq == 0);
            CHECK(box->generation > mailGen && box->dirty);
        }
        CHECK(!client.EnqueueEvent(RowClick("ctl", "postepoch", 1, 1)));
        CHECK(probe.auth.load() == 1 && probe.snap.load() == 1);
        CHECK(probe.rejected.load() == 0);
        CHECK(c.WaitClosed(1500));
        CHECK(!lis.HasPending(300));
        const auto ts = Clock::now();
        client.Stop();
        client.Stop();
        CHECK_MSG(ElapsedMs(ts) < 500, std::to_string(ElapsedMs(ts)));
        CHECK(client.State() == V2BridgeState::Stopped && client.Status().stopReason == V2BridgeStopReason::EpochChanged);
        // Explicit restart with a stale epoch fails closed with no dial.
        client.Start();
        CHECK(!client.IsRunning());
        CHECK(client.State() == V2BridgeState::Stopped && client.Status().stopReason == V2BridgeStopReason::EpochChanged);
        CHECK(!lis.HasPending(280));
        CHECK(client.Status().authenticatedCount == 0);
    }
    DeleteFileW(cfgPath.c_str());
}

// ---------------------------------------------------------------------------
// F. Reject / identity mismatch after authentication also tears the link down.
// ---------------------------------------------------------------------------
static void RunPostAuthRejectCase(const char* name, const std::string& secondFrame, V2BridgeRejectCode code,
                                  const std::string& rawCode, const std::string& detail, bool hasHash = false, const std::string& hash = "") {
    Listener lis;
    CHECK_MSG(lis.Open(), name);
    const std::wstring cfgPath = WriteConfigFile(lis.port);
    auto box = std::make_shared<V2BridgeMailbox>();
    std::atomic<uint64_t> epoch{ 21 };
    RejectProbe probe;
    {
        V2BridgeClient client(box, epoch, 21, GoodIdentity(), cfgPath, MakeCallbacks(probe));
        client.Start();
        Conn c;
        SOCKET a = lis.Accept(3000);
        CHECK_MSG(a != INVALID_SOCKET, name);
        if (a == INVALID_SOCKET) return;
        c.Attach(a);
        CHECK_MSG(ReadHelloAsExpected(c, lis.port), name);
        CHECK_MSG(c.SendLine(Snap(1)), name);
        CHECK_MSG(WaitUntil([&] { return box->linkUp.load(); }, 2500), name);
        CHECK_MSG(client.EnqueueEvent(RowClick("ctl", "boost", 1, 1)), name);
        std::string line;
        CHECK_MSG(c.ReadLineWithin(line, 2000), name);
        uint64_t mailGen = 0;
        {
            std::lock_guard<std::mutex> lk(box->mu);
            mailGen = box->generation;
        }
        const uint64_t outGen = client.OutboxGeneration();
        CHECK_MSG(c.SendLine(secondFrame), name);
        CHECK_MSG(WaitUntil([&] { return !client.IsRunning() && client.State() == V2BridgeState::Rejected; }, 2500), name);
        const V2BridgeStatus st = client.Status();
        CHECK_MSG(st.state == V2BridgeState::Rejected && st.stopReason == V2BridgeStopReason::Rejected, name);
        CHECK_MSG(st.linkUp == false && st.hubInstanceId.empty(), name);
        CHECK_MSG(st.reject.code == code && st.reject.rawCode == rawCode && st.reject.detail == detail, name);
        CHECK_MSG(st.reject.hasHubCatalogHash == hasHash, name);
        if (hasHash) CHECK_MSG(st.reject.hubCatalogHash == hash, name);
        CHECK_MSG(st.reject.retryable == false, name);
        CHECK_MSG(st.lastError == detail, name);
        CHECK_MSG(st.authenticatedCount == 1 && st.snapshotsReceived == 1 && st.connectAttempts == 1, name);
        CHECK_MSG(probe.auth.load() == 1 && probe.snap.load() == 1 && probe.rejected.load() == 1, name);
        CHECK_MSG(probe.last.code == code && probe.last.detail == detail, name);
        CHECK_MSG(!box->linkUp.load(), name);
        CHECK_MSG(client.OutboxGeneration() > outGen && client.OutboxPending() == 0, name);
        {
            std::lock_guard<std::mutex> lk(box->mu);
            CHECK_MSG(!box->hasSnapshot && box->latestJson.empty() && box->hubInstanceId.empty() && box->seq == 0 && box->generation > mailGen && box->dirty, name);
        }
        CHECK_MSG(!client.EnqueueEvent(RowClick("ctl", "late", 1, 1)), name);
        CHECK_MSG(c.WaitClosed(1500), name);
        CHECK_MSG(!lis.HasPending(300), name);
        CHECK_MSG(probe.rejected.load() == 1, name);
        client.Stop();
        client.Stop();
        CHECK_MSG(!client.IsRunning(), name);
    }
    DeleteFileW(cfgPath.c_str());
}

static void TestPostAuthRejectClears() {
    RunPostAuthRejectCase("postauth_hub_catalog_unavailable", "{\"proto\":2,\"op\":\"reject\",\"code\":\"catalog_unavailable\"}", V2BridgeRejectCode::CatalogUnavailable, "catalog_unavailable", "hub_reject");
    RunPostAuthRejectCase("postauth_hub_unsupported_proto", "{\"proto\":2,\"op\":\"reject\",\"code\":\"unsupported_proto\"}", V2BridgeRejectCode::UnsupportedProto, "unsupported_proto", "hub_reject");
    RunPostAuthRejectCase("postauth_snapshot_hash_mismatch", Snap(2, kHub, kVer, kHashOther), V2BridgeRejectCode::CatalogMismatch, "", "catalog_hash_mismatch");
    RunPostAuthRejectCase("postauth_snapshot_proto1", ReplaceFirst(Snap(2), "\"proto\":2", "\"proto\":1"), V2BridgeRejectCode::UnsupportedProto, "", "proto_mismatch");
    RunPostAuthRejectCase("postauth_snapshot_hub_mismatch", Snap(2, kHub2), V2BridgeRejectCode::Other, "", "hub_instance_mismatch");
    RunPostAuthRejectCase("postauth_snapshot_garbage", "garbage", V2BridgeRejectCode::Other, "", "invalid_json");
}

// ---------------------------------------------------------------------------
// G. Stop before authentication, never-started client, Stop from onRejected.
// ---------------------------------------------------------------------------
static void TestStopBeforeAuthAndNeverStarted() {
    Listener lis;
    CHECK(lis.Open());
    const std::wstring cfgPath = WriteConfigFile(lis.port);
    auto box = std::make_shared<V2BridgeMailbox>();
    std::atomic<uint64_t> epoch{ 2 };
    RejectProbe probe;
    {
        // Never started: Stop is a harmless no-op and can be repeated.
        V2BridgeClient idle(box, epoch, 2, GoodIdentity(), cfgPath, MakeCallbacks(probe));
        const auto t = Clock::now();
        idle.Stop();
        idle.Stop();
        CHECK(ElapsedMs(t) < 300);
        CHECK(!idle.IsRunning());
        CHECK(idle.State() == V2BridgeState::Stopped);
        CHECK(!box->linkUp.load());
    }
    {
        V2BridgeClient client(box, epoch, 2, GoodIdentity(), cfgPath, MakeCallbacks(probe));
        client.Start();
        Conn c;
        SOCKET a = lis.Accept(3000);
        CHECK(a != INVALID_SOCKET);
        if (a == INVALID_SOCKET) return;
        c.Attach(a);
        CHECK(ReadHelloAsExpected(c, lis.port));
        CHECK(WaitUntil([&] { return client.State() == V2BridgeState::Handshaking; }, 800));
        SleepMs(260); // hub accepted hello but sends nothing: remains Handshaking, no timeout/retry
        CHECK(client.State() == V2BridgeState::Handshaking && client.IsRunning());
        CHECK(client.Status().connectAttempts == 1);
        CHECK(!box->linkUp.load());
        CHECK(!client.EnqueueEvent(RowClick("ctl", "boost")));
        const auto t = Clock::now();
        client.Stop();
        const long long ms = ElapsedMs(t);
        CHECK_MSG(ms < 1000, std::to_string(ms));
        CHECK(!client.IsRunning());
        const V2BridgeStatus st = client.Status();
        CHECK(st.state == V2BridgeState::Stopped && st.stopReason == V2BridgeStopReason::Requested);
        CHECK(st.linkUp == false && st.authenticatedCount == 0);
        CHECK(client.OutboxGeneration() == 0 && client.OutboxPending() == 0);
        CHECK(c.WaitClosed(1500));
        CHECK(!lis.HasPending(250));
        const auto t2 = Clock::now();
        client.Stop();
        client.Stop();
        CHECK_MSG(ElapsedMs(t2) < 400, std::to_string(ElapsedMs(t2)));
        CHECK(!client.EnqueueEvent(RowClick("ctl", "boost")));
    }
    DeleteFileW(cfgPath.c_str());

    // Stop() called from inside onRejected (I/O thread) must not self-join/deadlock.
    {
        Listener lis2;
        CHECK(lis2.Open());
        const std::wstring cfg2 = WriteConfigFile(lis2.port);
        auto box2 = std::make_shared<V2BridgeMailbox>();
        std::atomic<uint64_t> ep{ 9 };
        std::atomic<int> rejected{ 0 };
        std::unique_ptr<V2BridgeClient> holder;
        V2BridgeCallbacks cb;
        cb.onRejected = [&](const V2BridgeReject&) {
            rejected.fetch_add(1);
            if (holder) holder->Stop();
        };
        holder = std::make_unique<V2BridgeClient>(box2, ep, 9, GoodIdentity(), cfg2, cb);
        holder->Start();
        Conn c;
        SOCKET a = lis2.Accept(3000);
        CHECK(a != INVALID_SOCKET);
        if (a != INVALID_SOCKET) {
            c.Attach(a);
            CHECK(ReadHelloAsExpected(c, lis2.port));
            CHECK(c.SendLine("{\"proto\":2,\"op\":\"reject\",\"code\":\"catalog_mismatch\"}"));
            CHECK(WaitUntil([&] { return !holder->IsRunning(); }, 2500));
            CHECK(rejected.load() == 1);
            CHECK(holder->State() == V2BridgeState::Rejected && holder->LastReject().code == V2BridgeRejectCode::CatalogMismatch);
            const auto t = Clock::now();
            holder->Stop();
            CHECK_MSG(ElapsedMs(t) < 500, std::to_string(ElapsedMs(t)));
            holder.reset();
        }
        DeleteFileW(cfg2.c_str());
    }
}

// ---------------------------------------------------------------------------
// Optional live smoke against a real deckhub2 (tests/test_v2_bridge_integration.py).
// Usage: v2_bridge.exe --live <bridge.json> <catalogVersion> <catalogHash>
// Prints one JSON-ish result line per step and exits 0 only when every step passed.
// ---------------------------------------------------------------------------
static int RunLiveSmoke(const std::wstring& cfgPath, const std::string& ver, const std::string& hash) {
    WSADATA wsa{};
    WSAStartup(MAKEWORD(2, 2), &wsa);
    int localFails = 0;
    auto require = [&](bool cond, const char* what) {
        if (!cond) {
            ++localFails;
            std::printf("LIVE-FAIL %s\n", what);
            std::fflush(stdout);
        } else {
            std::printf("LIVE-OK %s\n", what);
            std::fflush(stdout);
        }
        return cond;
    };
    V2BridgeIdentity id;
    id.schemaVersion = 2;
    id.catalogVersion = ver;
    id.catalogHash = hash;
    id.contract = 2;
    if (!require(V2BridgeIdentityValid(id), "identity_valid")) return 2;
    V2BridgeConfig cfg;
    std::string cfgErr;
    if (!require(LoadV2BridgeConfig(cfgPath, cfg, &cfgErr), "config_load")) return 2;
    auto box = std::make_shared<V2BridgeMailbox>();
    std::atomic<uint64_t> epoch{ 1 };
    std::atomic<int> authCount{ 0 }, snapCount{ 0 }, rejectCount{ 0 };
    std::mutex rejMu;
    V2BridgeReject lastReject;
    V2BridgeCallbacks cb;
    cb.onAuthenticated = [&]() { authCount.fetch_add(1); };
    cb.onSnapshot = [&](const std::string&, uint64_t) { snapCount.fetch_add(1); };
    cb.onRejected = [&](const V2BridgeReject& r) {
        std::lock_guard<std::mutex> lk(rejMu);
        lastReject = r;
        rejectCount.fetch_add(1);
    };
    V2BridgeClient client(box, epoch, 1, id, cfgPath, cb);
    client.Start();
    if (!require(WaitUntil([&] { return box->linkUp.load() || client.State() == V2BridgeState::Rejected; }, 6000), "link_or_reject")) return 1;
    if (!require(client.State() == V2BridgeState::Authenticated && box->linkUp.load() && authCount.load() == 1, "authenticated_first_snapshot")) return 1;
    if (!require(client.EnqueueEvent(RowEvent("fan", "main", "commit", true, 57500, 1, 1, cfg.hubInstanceId, "local.smoke")), "enqueue_slider_commit")) return 1;
    if (!require(client.EnqueueEvent(RowEvent("ctl", "boost", "click", false, 0, 1, 1, cfg.hubInstanceId, "local.smoke")), "enqueue_button_click")) return 1;
    if (!require(client.EnqueueEvent(MakeV2TileEvent(cfg.hubInstanceId, "local.smoke", "power", "click", 1, 1)), "enqueue_tile_click")) return 1;
    if (!require(client.EnqueueEvent(MakeV2TileEvent(cfg.hubInstanceId, "local.smoke", "mode", "more", 1, 1)), "enqueue_tile_more")) return 1;
    // Wait until the Hub's authoritative snapshot reflects the patched tile (the integration script patches it).
    if (!require(WaitUntil([&] {
            std::lock_guard<std::mutex> lk(box->mu);
            return snapCount.load() >= 2 && box->hasSnapshot;
        }, 8000), "authoritative_update_received")) return 1;
    if (!require(client.OutboxPending() == 0, "outbox_drained")) return 1;
    // Idle > 2 s on the live link.
    const uint64_t snapsBefore = snapCount.load();
    SleepMs(2300);
    if (!require(client.State() == V2BridgeState::Authenticated && box->linkUp.load() && authCount.load() == 1 && snapCount.load() == snapsBefore, "idle_2300ms_same_link")) return 1;
    if (!require(client.EnqueueEvent(RowEvent("fan", "main", "change", true, 45000, 1, 1, cfg.hubInstanceId, "local.smoke")), "enqueue_after_idle")) return 1;
    // Epoch self-stop while the real link is up.
    epoch.store(2);
    if (!require(WaitUntil([&] { return !client.IsRunning(); }, 3000), "epoch_self_stop")) return 1;
    const V2BridgeStatus st = client.Status();
    if (!require(st.state == V2BridgeState::Stopped && st.stopReason == V2BridgeStopReason::EpochChanged, "epoch_stop_status")) return 1;
    if (!require(!box->linkUp.load() && client.OutboxGeneration() >= 1 && !client.EnqueueEvent(RowEvent("fan", "main", "change", true, 45000, 1, 1, cfg.hubInstanceId, "local.smoke")), "epoch_stop_cleared")) return 1;
    client.Stop();
    client.Stop();
    WSACleanup();
    std::printf("LIVE-RESULT %s fails=%d\n", localFails == 0 ? "PASS" : "FAIL", localFails);
    std::fflush(stdout);
    return localFails == 0 ? 0 : 1;
}

int main(int argc, char** argv) {
    WSADATA wsa{};
    if (WSAStartup(MAKEWORD(2, 2), &wsa) != 0) {
        std::printf("v2_bridge_tests: WSAStartup failed\n");
        return 2;
    }
    if (argc >= 5 && std::strcmp(argv[1], "--live") == 0) {
        // argv[2] is a UTF-8 path; convert to wide for CreateFileW.
        std::string pathUtf8 = argv[2];
        int wlen = MultiByteToWideChar(CP_UTF8, 0, pathUtf8.c_str(), -1, nullptr, 0);
        if (wlen <= 1) {
            std::printf("LIVE-FAIL bad_path\n");
            WSACleanup();
            return 2;
        }
        std::vector<wchar_t> wbuf(static_cast<size_t>(wlen));
        MultiByteToWideChar(CP_UTF8, 0, pathUtf8.c_str(), -1, wbuf.data(), wlen);
        std::wstring wpath(wbuf.data());
        const int rc = RunLiveSmoke(wpath, argv[3], argv[4]);
        WSACleanup();
        return rc;
    }
    std::printf("v2_bridge_tests: config parsing + limit\n");
    TestConfigParsing();
    std::printf("v2_bridge_tests: identity + hello frame\n");
    TestIdentityAndHello();
    std::printf("v2_bridge_tests: event serialization\n");
    TestEventEncoding();
    std::printf("v2_bridge_tests: first-frame rejects / identity mismatches\n");
    TestFirstFrameRejects();
    std::printf("v2_bridge_tests: invalid local identity\n");
    TestInvalidLocalIdentity();
    std::printf("v2_bridge_tests: happy path, framing boundary, idle >2s, events\n");
    TestHappyPathFramingIdle();
    std::printf("v2_bridge_tests: disconnect/reconnect clears outbox + identity, bounded Stop\n");
    TestDisconnectReconnectClears();
    std::printf("v2_bridge_tests: epoch self-stop\n");
    TestEpochAutoStop();
    std::printf("v2_bridge_tests: post-auth reject clears link\n");
    TestPostAuthRejectClears();
    std::printf("v2_bridge_tests: Stop before auth / never started / Stop from callback\n");
    TestStopBeforeAuthAndNeverStarted();
    WSACleanup();
    if (fails == 0) std::printf("v2_bridge_tests: PASS (%lld checks)\n", checks);
    else std::printf("v2_bridge_tests: FAIL count=%d (%lld checks)\n", fails, checks);
    return fails ? 1 : 0;
}
