#include <winsock2.h>
#include <ws2tcpip.h>
#include <windows.h>
#include <atomic>
#include <chrono>
#include <cstdio>
#include <fstream>
#include <memory>
#include <string>
#include <thread>
#include <vector>
#include "../../src/WinControlBar/src/WinControlBar.Hook/deck_bridge.h"

#pragma comment(lib, "ws2_32.lib")
#pragma comment(lib, "shell32.lib")
#pragma comment(lib, "ole32.lib")

static int fails = 0;
#define CHECK(x) do { if (!(x)) { std::printf("FAIL line %d: %s\n", __LINE__, #x); ++fails; } } while (0)

static bool SendAllSock(SOCKET s, const std::string& d) {
    size_t off = 0;
    while (off < d.size()) { int n = send(s, d.data() + off, (int)(d.size() - off), 0); if (n <= 0) return false; off += (size_t)n; }
    return true;
}
static std::string ReadLineSock(SOCKET s) {
    std::string out;
    char c;
    while (out.size() < 300000) { int n = recv(s, &c, 1, 0); if (n <= 0) break; if (c == '\n') break; out.push_back(c); }
    return out;
}
static const std::string kHub(32, 'a');
static const std::string kTok(64, 'b');
static std::string Snap(unsigned long long seq, double value) {
    return "{\"proto\":1,\"hubInstanceId\":\"" + kHub + "\",\"seq\":" + std::to_string(seq) +
        ",\"connected\":true,\"widgets\":[{\"key\":\"local.fan/duty\",\"provider\":\"local.fan\",\"title\":\"Fan\",\"order\":20,"
        "\"online\":true,\"id\":\"duty\",\"type\":\"slider\",\"label\":\"Fan\",\"glyph\":\"\\ue9ca\",\"min\":20,\"max\":100,"
        "\"step\":5,\"value\":" + DeckFormatMilliJson((int64_t)(value * 1000)) + ",\"unit\":\"%\",\"detail\":\"2400 RPM\","
        "\"detailAuto\":false,\"enabled\":true,\"layoutRev\":1,\"leaseEpoch\":1}]}\n";
}

int main() {
    WSADATA wsa{}; WSAStartup(MAKEWORD(2, 2), &wsa);
    SOCKET ls = socket(AF_INET, SOCK_STREAM, IPPROTO_TCP);
    sockaddr_in a{}; a.sin_family = AF_INET; a.sin_addr.s_addr = htonl(INADDR_LOOPBACK); a.sin_port = 0;
    CHECK(bind(ls, (sockaddr*)&a, sizeof(a)) == 0);
    int al = sizeof(a); getsockname(ls, (sockaddr*)&a, &al);
    CHECK(listen(ls, 4) == 0);
    int port = ntohs(a.sin_port);
    wchar_t tmp[MAX_PATH]; GetTempPathW(MAX_PATH, tmp);
    std::wstring cf = std::wstring(tmp) + L"wcb_native_bridge_test.json";
    {
        std::ofstream f(cf, std::ios::binary | std::ios::trunc);
        f << "{\"proto\":1,\"hubInstanceId\":\"" << kHub << "\",\"host\":\"127.0.0.1\",\"port\":" << port
          << ",\"bridgeToken\":\"" << kTok << "\"}";
    }
    std::atomic<bool> hello1{ false }, hello2{ false }, oldLeaked{ false }, cleanIdle{ false }, secondReady{ false };
    std::thread server([&]() {
        for (int round = 1; round <= 2; ++round) {
            SOCKET c = accept(ls, nullptr, nullptr);
            if (c == INVALID_SOCKET) break;
            std::string hello = ReadLineSock(c);
            bool okHello = hello.find("\"op\":\"hello\"") != std::string::npos && hello.find(kTok) != std::string::npos && hello.find(kHub) != std::string::npos;
            if (round == 1) hello1.store(okHello); else hello2.store(okHello);
            Sleep(round == 1 ? 350 : 0); // idle socket > timeout window must stay connected
            SendAllSock(c, Snap(round == 1 ? 1 : 2, round == 1 ? 60.0 : 50.0));
            if (round == 1) {
                std::string ev = ReadLineSock(c);
                bool good = ev.find("\"op\":\"event\"") != std::string::npos && ev.find("\"type\":\"commit\"") != std::string::npos &&
                            ev.find("\"value\":60") != std::string::npos && ev.find("\"layoutRev\":1") != std::string::npos;
                cleanIdle.store(good);
                closesocket(c); // force disconnect; client clears outbox before reconnect
            } else {
                // Ensure no old event is retransmitted on the new connection (only snapshot arrives).
                u_long nb = 1; ioctlsocket(c, FIONBIO, &nb);
                Sleep(260);
                char buf[4096]; int n;
                std::string extra;
                while ((n = recv(c, buf, sizeof(buf), 0)) > 0) extra.append(buf, (size_t)n);
                oldLeaked.store(extra.find("\"op\":\"event\"") != std::string::npos);
                nb = 0; ioctlsocket(c, FIONBIO, &nb);
                secondReady.store(true);
                int one = 1; setsockopt(c, IPPROTO_TCP, TCP_NODELAY, (char*)&one, sizeof(one));
                std::string ev = ReadLineSock(c);
                bool good = ev.find("\"type\":\"change\"") != std::string::npos && ev.find("\"value\":45") != std::string::npos;
                if (!good) oldLeaked.store(true);
                closesocket(c);
            }
        }
        closesocket(ls);
    });
    std::atomic<uint64_t> globalEpoch{ 1 };
    auto box = std::make_shared<DeckMailbox>();
    {
        DeckBridgeClient client(box, globalEpoch, 1, cf);
        client.Start();
        auto deadline = std::chrono::steady_clock::now() + std::chrono::seconds(4);
        while (!box->linkUp.load() && std::chrono::steady_clock::now() < deadline) Sleep(10);
        CHECK(box->linkUp.load()); CHECK(hello1.load());
        DeckEvent ev; ev.provider = L"local.fan"; ev.widget = L"duty"; ev.type = L"commit"; ev.valueMilli = 60000; ev.layoutRev = 1; ev.leaseEpoch = 1;
        CHECK(client.EnqueueEvent(ev));
        for (int i = 0; i < 200 && !cleanIdle.load(); ++i) Sleep(10);
        CHECK(cleanIdle.load());
        for (int i = 0; i < 400 && box->linkUp.load(); ++i) Sleep(10);
        CHECK(!box->linkUp.load()); CHECK(!client.EnqueueEvent(ev)); // old event cannot be queued into disconnected generation
        for (int i = 0; i < 600 && !box->linkUp.load(); ++i) Sleep(10);
        CHECK(box->linkUp.load()); CHECK(hello2.load());
        for (int i = 0; i < 300 && !secondReady.load(); ++i) Sleep(10);
        CHECK(secondReady.load());
        DeckEvent ev2 = ev; ev2.type = L"change"; ev2.valueMilli = 45000;
        CHECK(client.EnqueueEvent(ev2));
        for (int i = 0; i < 300 && box->linkUp.load(); ++i) Sleep(10);
        CHECK(!oldLeaked.load());
        // Epoch advance while the client has no UI timer: I/O owner self-stops.
        globalEpoch.store(2);
        auto end = std::chrono::steady_clock::now() + std::chrono::seconds(3);
        while (client.IsRunning() && std::chrono::steady_clock::now() < end) Sleep(10);
        CHECK(!client.IsRunning()); CHECK(!box->linkUp.load());
        client.Stop(); client.Stop(); // idempotent, bounded
    }
    server.join();
    DeleteFileW(cf.c_str());
    WSACleanup();
    if (fails == 0) std::printf("deck_bridge_tests: PASS (hello/auth shape, >2s idle, snapshot/event, disconnect clears, reconnect no stale, epoch self-stop, idempotent stop)\n");
    else std::printf("deck_bridge_tests: FAIL count=%d\n", fails);
    return fails ? 1 : 0;
}
