#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#ifndef NOMINMAX
#define NOMINMAX
#endif

#include <winsock2.h>
#include <ws2tcpip.h>
#include <windows.h>
#include <iphlpapi.h>
#include <netioapi.h>

#include <algorithm>
#include <atomic>
#include <cctype>
#include <chrono>
#include <cstdint>
#include <cstdlib>
#include <cstring>
#include <cwctype>
#include <memory>
#include <mutex>
#include <string>
#include <unordered_map>
#include <vector>

#include <openvpn/client/dns_options.hpp>
#include "ovpn_config.hpp"
#include "qobear_core.h"

namespace api = openvpn::ClientAPI;

namespace {

std::once_flag g_wsaOnce;

void ensure_wsa() {
    std::call_once(g_wsaOnce, []() {
        WSADATA wsa{};
        WSAStartup(MAKEWORD(2, 2), &wsa);
    });
}

void write_cstr(char* buf, int32_t cap, const std::string& val) {
    if (!buf || cap <= 0) return;
    size_t n = std::min(val.size(), static_cast<size_t>(cap - 1));
    if (n > 0) std::memcpy(buf, val.data(), n);
    buf[n] = '\0';
}

bool contains_sensitive_token(const std::string& line) {
    std::string lower = line;
    std::transform(lower.begin(), lower.end(), lower.begin(),
                   [](unsigned char c) { return static_cast<char>(std::tolower(c)); });
    for (const char* secret : {
             "password", "passwd", "auth-user-pass", "-----", "<ca>",
             "<cert>", "<key>", "<tls", "private", "username",
             "session-id", "token"
         }) {
        if (lower.find(secret) != std::string::npos) return true;
    }
    return false;
}

struct PhysicalRouteInfo {
    bool valid = false;
    NET_LUID luid{};
    DWORD ifIndex = 0;
    SOCKADDR_INET nextHop{};
    IN_ADDR localIp{};
};

PhysicalRouteInfo capture_physical_route() {
    PhysicalRouteInfo info{};
    SOCKADDR_INET dst{};
    dst.Ipv4.sin_family = AF_INET;
    dst.Ipv4.sin_addr.S_un.S_addr = htonl(0x01010101);  // 1.1.1.1

    MIB_IPFORWARD_ROW2 bestRoute{};
    SOCKADDR_INET bestSrc{};
    DWORD status = GetBestRoute2(nullptr, 0, nullptr, &dst, 0, &bestRoute, &bestSrc);
    if (status != NO_ERROR) return info;

    info.valid = true;
    info.luid = bestRoute.InterfaceLuid;
    info.ifIndex = bestRoute.InterfaceIndex;
    if (info.ifIndex == 0) {
        NET_IFINDEX idx = 0;
        if (ConvertInterfaceLuidToIndex(&bestRoute.InterfaceLuid, &idx) == NO_ERROR) {
            info.ifIndex = idx;
        }
    }
    info.nextHop = bestRoute.NextHop;
    if (bestSrc.si_family == AF_INET) {
        info.localIp = bestSrc.Ipv4.sin_addr;
    }
    return info;
}

struct TunnelAdapterInfo {
    bool found = false;
    NET_LUID luid{};
    DWORD ifIndex = 0;
    IN_ADDR localIp{};
};

TunnelAdapterInfo find_wintun_adapter(
    DWORD physIfIndex,
    const std::string& expectedIp4,
    const std::string& expectedTunName) {
    TunnelAdapterInfo res{};
    IN_ADDR targetAddr{};
    bool hasExpectedIp = !expectedIp4.empty() && InetPtonA(AF_INET, expectedIp4.c_str(), &targetAddr) == 1;

    std::wstring wExpectedName;
    if (!expectedTunName.empty()) {
        int wlen = MultiByteToWideChar(CP_UTF8, 0, expectedTunName.c_str(), -1, nullptr, 0);
        if (wlen > 1) {
            wExpectedName.resize(static_cast<size_t>(wlen - 1));
            MultiByteToWideChar(CP_UTF8, 0, expectedTunName.c_str(), -1, wExpectedName.data(), wlen);
            std::transform(wExpectedName.begin(), wExpectedName.end(), wExpectedName.begin(), ::towlower);
        }
    }

    ULONG bufLen = 16 * 1024;
    std::vector<uint8_t> buf(bufLen);
    ULONG flags = GAA_FLAG_INCLUDE_PREFIX | GAA_FLAG_SKIP_ANYCAST | GAA_FLAG_SKIP_MULTICAST;
    ULONG rc = GetAdaptersAddresses(AF_INET, flags, nullptr,
                                    reinterpret_cast<PIP_ADAPTER_ADDRESSES>(buf.data()), &bufLen);
    if (rc == ERROR_BUFFER_OVERFLOW) {
        buf.resize(bufLen);
        rc = GetAdaptersAddresses(AF_INET, flags, nullptr,
                                  reinterpret_cast<PIP_ADAPTER_ADDRESSES>(buf.data()), &bufLen);
    }
    if (rc != NO_ERROR) return res;

    auto to_lower = [](const wchar_t* s) -> std::wstring {
        if (!s) return {};
        std::wstring out(s);
        std::transform(out.begin(), out.end(), out.begin(), ::towlower);
        return out;
    };

    for (auto* a = reinterpret_cast<PIP_ADAPTER_ADDRESSES>(buf.data()); a != nullptr; a = a->Next) {
        if (a->OperStatus != IfOperStatusUp || a->IfType == IF_TYPE_SOFTWARE_LOOPBACK) continue;
        if (physIfIndex != 0 && a->IfIndex == physIfIndex) continue;

        IN_ADDR foundIp{};
        bool hasIp = false;
        bool matchedByIp = false;
        for (auto* ua = a->FirstUnicastAddress; ua != nullptr; ua = ua->Next) {
            if (ua->Address.lpSockaddr && ua->Address.lpSockaddr->sa_family == AF_INET) {
                auto* sin = reinterpret_cast<sockaddr_in*>(ua->Address.lpSockaddr);
                if (!hasIp) {
                    foundIp = sin->sin_addr;
                    hasIp = true;
                }
                if (hasExpectedIp && sin->sin_addr.S_un.S_addr == targetAddr.S_un.S_addr) {
                    foundIp = sin->sin_addr;
                    matchedByIp = true;
                    break;
                }
            }
        }

        if (matchedByIp) {
            res.found = true;
            res.luid = a->Luid;
            res.ifIndex = a->IfIndex;
            res.localIp = foundIp;
            return res;
        }

        std::wstring desc = to_lower(a->Description);
        std::wstring friendly = to_lower(a->FriendlyName);
        bool matchedByTunName = !wExpectedName.empty() &&
            (friendly == wExpectedName || desc.find(wExpectedName) != std::wstring::npos);
        bool matchedByWintun = desc.find(L"wintun") != std::wstring::npos ||
            friendly.find(L"qobear") != std::wstring::npos ||
            friendly.find(L"openvpn") != std::wstring::npos;

        if ((matchedByTunName || matchedByWintun) && hasIp && !res.found) {
            res.found = true;
            res.luid = a->Luid;
            res.ifIndex = a->IfIndex;
            res.localIp = foundIp;
        }
    }
    return res;
}

class Client final : public api::OpenVPNClient {
public:
    std::mutex cbMutex;
    qobear_callbacks callbacks{};

    std::atomic<bool> cancelled{false};
    bool probeMode = false;
    bool verifyMode = false;
    bool proxyMode = false;
    bool isTcpProbe = false;
    bool usingRelay = false;
    std::atomic<bool> timerStarted{false};
    std::atomic<bool> connectingSeen{false};
    std::atomic<bool> waitSeen{false};
    std::chrono::steady_clock::time_point connectStartedAt{};
    std::chrono::steady_clock::time_point connectingStartedAt{};
    std::chrono::steady_clock::time_point waitStartedAt{};
    std::atomic<long long> measuredRttMs{-1};
    std::atomic<bool> handshakeOk{false};
    std::atomic<bool> authVerified{false};
    std::atomic<bool> authRejected{false};
    std::atomic<bool> tcpConnected{false};
    std::string failureEvent;

    DWORD physIfIndex = 0;
    std::atomic<bool> tunnelReadyNotified{false};

    void markRttIfUnset() {
        if (!timerStarted.load()) return;
        const auto now = std::chrono::steady_clock::now();
        const long long totalElapsed = std::max<long long>(
            1LL,
            std::chrono::duration_cast<std::chrono::milliseconds>(now - connectStartedAt).count()
        );
        const long long handshakeElapsed = waitSeen.load()
            ? std::max<long long>(
                1LL,
                std::chrono::duration_cast<std::chrono::milliseconds>(now - waitStartedAt).count()
            )
            : totalElapsed;

        long long rtt;
        if (isTcpProbe) {
            const long long tcpConnectElapsed = (connectingSeen.load() && waitSeen.load())
                ? std::chrono::duration_cast<std::chrono::milliseconds>(
                    waitStartedAt - connectingStartedAt
                ).count()
                : -1LL;
            if (!usingRelay && tcpConnectElapsed >= 12LL) {
                const long long serverEst = std::max<long long>(1LL, handshakeElapsed / 4LL);
                rtt = std::min(tcpConnectElapsed, serverEst);
            } else {
                const long long adj = (usingRelay && handshakeElapsed > 120LL)
                    ? (handshakeElapsed - 50LL)
                    : handshakeElapsed;
                rtt = std::max<long long>(1LL, adj / 4LL);
            }
        } else {
            rtt = std::max<long long>(1LL, handshakeElapsed / 4LL);
        }
        long long expected = -1;
        measuredRttMs.compare_exchange_strong(expected, rtt);
    }

    void notifyTunnelReady() {
        if (tunnelReadyNotified.exchange(true) || cancelled.load()) return;
        const auto info = connection_info();
        TunnelAdapterInfo tun = find_wintun_adapter(physIfIndex, info.vpnIp4, info.tunName);
        int mtu = 1500;
        if (!info.vpnMtu.empty()) {
            int parsed = std::atoi(info.vpnMtu.c_str());
            if (parsed >= 576 && parsed <= 9000) mtu = parsed;
        }
        std::string ip4 = info.vpnIp4;
        if (ip4.empty() && tun.found && tun.localIp.S_un.S_addr != 0) {
            char buf[INET_ADDRSTRLEN] = {};
            if (InetNtopA(AF_INET, &tun.localIp, buf, sizeof(buf))) {
                ip4 = buf;
            }
        }
        std::lock_guard<std::mutex> lk(cbMutex);
        if (callbacks.on_tunnel_ready) {
            callbacks.on_tunnel_ready(
                callbacks.ctx,
                static_cast<uint32_t>(tun.found ? tun.ifIndex : 0),
                static_cast<uint64_t>(tun.found ? tun.luid.Value : 0),
                ip4.c_str(),
                info.vpnIp6.c_str(),
                mtu);
        }
    }

    void emitEvent(const std::string& name, bool isError) {
        std::lock_guard<std::mutex> lk(cbMutex);
        if (callbacks.on_event) {
            callbacks.on_event(callbacks.ctx, name.c_str(), isError ? 1 : 0);
        }
    }

    void emitLog(const std::string& line) {
        std::lock_guard<std::mutex> lk(cbMutex);
        if (callbacks.on_log) {
            callbacks.on_log(callbacks.ctx, line.c_str());
        }
    }

    bool tun_builder_new() override {
        if (probeMode || verifyMode) {
            markRttIfUnset();
            handshakeOk = true;
            authVerified = true;
            cancelled = true;
            stop();
            return false;
        }
        return true;
    }

    int tun_builder_establish() override { return -1; }

    bool socket_protect(openvpn_io::detail::socket_type fd, std::string, bool ipv6) override {
        if (physIfIndex != 0) {
            SOCKET s = static_cast<SOCKET>(fd);
            if (ipv6) {
                DWORD opt6 = physIfIndex;
                setsockopt(s, IPPROTO_IPV6, IPV6_UNICAST_IF, reinterpret_cast<const char*>(&opt6), sizeof(opt6));
            } else {
                DWORD opt4 = htonl(physIfIndex);
                setsockopt(s, IPPROTO_IP, IP_UNICAST_IF, reinterpret_cast<const char*>(&opt4), sizeof(opt4));
            }
        }
        return true;
    }

    bool pause_on_connection_timeout() override { return false; }

    void event(const api::Event& ev) override {
        if (probeMode || verifyMode) {
            if (ev.name == "CONNECTING") {
                if (!timerStarted.exchange(true)) connectStartedAt = std::chrono::steady_clock::now();
                if (!connectingSeen.exchange(true)) connectingStartedAt = std::chrono::steady_clock::now();
            } else if (ev.name == "WAIT") {
                if (!timerStarted.exchange(true)) connectStartedAt = std::chrono::steady_clock::now();
                if (!waitSeen.exchange(true)) waitStartedAt = std::chrono::steady_clock::now();
                if (isTcpProbe) tcpConnected = true;
            } else if (ev.name == "GET_CONFIG" || ev.name == "ASSIGN_IP" || ev.name == "CONNECTED") {
                markRttIfUnset();
                handshakeOk = true;
                authVerified = true;
                cancelled = true;
                stop();
            } else if (ev.name == "AUTH_FAILED") {
                markRttIfUnset();
                handshakeOk = true;
                authRejected = true;
                cancelled = true;
                stop();
            } else if (ev.name == "CERT_VERIFY_FAIL" ||
                       ev.name == "TLS_VERSION_MIN" ||
                       ev.name == "CONNECTION_TIMEOUT" ||
                       ev.name == "NETWORK_UNREACHABLE" ||
                       ev.name == "TRANSPORT_ERROR" ||
                       ev.fatal) {
                if (failureEvent.empty()) failureEvent = ev.name;
                cancelled = true;
                stop();
            }
            return;
        }

        if (ev.name == "CONNECTED") {
            notifyTunnelReady();
        } else if (ev.name == "DISCONNECTED" || ev.name == "RECONNECTING") {
            tunnelReadyNotified = false;
        }
        emitEvent(ev.name, ev.error || ev.fatal);
    }

    void acc_event(const api::AppCustomControlMessageEvent&) override {}

    void log(const api::LogInfo& info) override {
        if (probeMode || verifyMode) return;
        std::string line = info.text;
        while (!line.empty() && (line.back() == '\n' || line.back() == '\r')) line.pop_back();
        if (line.empty() || line.size() > 400 || contains_sensitive_token(line)) return;
        emitLog(line);
    }

    void external_pki_cert_request(api::ExternalPKICertRequest& r) override { r.error = true; }
    void external_pki_sign_request(api::ExternalPKISignRequest& r) override { r.error = true; }

    void connect_pre_run() override {
        if (cancelled) stop();
    }

    void clock_tick() override {
        if (cancelled) {
            stop();
            return;
        }
        if (probeMode || verifyMode) return;
        auto stats = tun_stats();
        long long outBytes = stats.bytesOut;
        long long inBytes = stats.bytesIn;
        if (outBytes <= 0 && inBytes <= 0) {
            auto tr = transport_stats();
            outBytes = tr.bytesOut;
            inBytes = tr.bytesIn;
        }
        std::lock_guard<std::mutex> lk(cbMutex);
        if (callbacks.on_traffic) {
            callbacks.on_traffic(callbacks.ctx, static_cast<int64_t>(outBytes), static_cast<int64_t>(inBytes));
        }
    }
};

std::mutex g_clientsMutex;
std::unordered_map<int64_t, std::shared_ptr<Client>> g_clients;
std::atomic<int64_t> g_sequence{1};

std::mutex g_routesMutex;
std::vector<MIB_IPFORWARD_ROW2> g_managedRoutes;

bool parse_ipv4_cidr(const std::string& cidr, uint32_t& outNetHost, int& outPrefix) {
    auto slash = cidr.find('/');
    if (slash == std::string::npos || slash == 0) return false;
    std::string ipStr = cidr.substr(0, slash);
    std::string pfxStr = cidr.substr(slash + 1);
    int prefix = 0;
    try {
        size_t pos = 0;
        prefix = std::stoi(pfxStr, &pos);
        if (pos != pfxStr.size()) return false;
    } catch (...) {
        return false;
    }
    if (prefix < 0 || prefix > 32) return false;
    IN_ADDR addr{};
    if (InetPtonA(AF_INET, ipStr.c_str(), &addr) != 1) return false;
    uint32_t host = ntohl(addr.S_un.S_addr);
    uint32_t mask = (prefix == 0) ? 0U : (0xFFFFFFFFU << (32 - prefix));
    outNetHost = host & mask;
    outPrefix = prefix;
    return true;
}

void add_managed_route_v4(NET_LUID luid, const SOCKADDR_INET& nextHop, uint32_t netHost, int prefix, uint32_t metric) {
    MIB_IPFORWARD_ROW2 row{};
    InitializeIpForwardEntry(&row);
    row.InterfaceLuid = luid;
    row.DestinationPrefix.Prefix.si_family = AF_INET;
    row.DestinationPrefix.Prefix.Ipv4.sin_family = AF_INET;
    row.DestinationPrefix.Prefix.Ipv4.sin_addr.S_un.S_addr = htonl(netHost);
    row.DestinationPrefix.PrefixLength = static_cast<UINT8>(prefix);
    row.NextHop = nextHop;
    row.Metric = metric;
    row.Protocol = MIB_IPPROTO_NETMGMT;
    if (CreateIpForwardEntry2(&row) == NO_ERROR) {
        std::lock_guard<std::mutex> lk(g_routesMutex);
        g_managedRoutes.push_back(row);
    }
}

std::shared_ptr<Client> find_client(int64_t id) {
    std::lock_guard<std::mutex> lk(g_clientsMutex);
    auto it = g_clients.find(id);
    return it == g_clients.end() ? nullptr : it->second;
}

}  // namespace

BOOL APIENTRY DllMain(HMODULE hModule, DWORD reason, LPVOID) {
    if (reason == DLL_PROCESS_ATTACH) {
        ensure_wsa();
        wchar_t dllPath[MAX_PATH] = {};
        if (GetModuleFileNameW(hModule, dllPath, MAX_PATH) > 0) {
            std::wstring dir(dllPath);
            auto pos = dir.find_last_of(L"\\/");
            if (pos != std::wstring::npos) {
                dir.resize(pos);
                SetDllDirectoryW(dir.c_str());
            }
        }
    }
    return TRUE;
}

extern "C" {

QOBEAR_API int32_t __stdcall qobear_api_version(void) {
    return 2;
}

QOBEAR_API int32_t __stdcall qobear_evaluate_config(
    const char* ovpn_utf8,
    char* err_buf,
    int32_t err_cap) {
    write_cstr(err_buf, err_cap, "");
    if (!ovpn_utf8) {
        write_cstr(err_buf, err_cap, "PROFILE_INVALID");
        return 1;
    }
    try {
        Client client;
        auto config = qobear::make_openvpn_config(ovpn_utf8);
        auto res = client.eval_config(config);
        if (res.error) {
            write_cstr(err_buf, err_cap, "PROFILE_UNSUPPORTED");
            return 1;
        }
        return 0;
    } catch (...) {
        write_cstr(err_buf, err_cap, "PROFILE_INVALID");
        return 1;
    }
}

QOBEAR_API int64_t __stdcall qobear_client_create(void) {
    try {
        auto client = std::make_shared<Client>();
        int64_t id = g_sequence++;
        std::lock_guard<std::mutex> lk(g_clientsMutex);
        g_clients.emplace(id, std::move(client));
        return id;
    } catch (...) {
        return 0;
    }
}

QOBEAR_API void __stdcall qobear_client_stop(int64_t handle) {
    if (auto client = find_client(handle)) {
        client->cancelled = true;
        client->stop();
    }
}

QOBEAR_API void __stdcall qobear_client_release(int64_t handle) {
    std::lock_guard<std::mutex> lk(g_clientsMutex);
    g_clients.erase(handle);
}

QOBEAR_API int32_t __stdcall qobear_client_connect(
    int64_t handle,
    const char* ovpn_utf8,
    const char* username_utf8,
    const char* password_utf8,
    int32_t proxy_mode,
    uint32_t phys_if_index,
    const qobear_callbacks* callbacks,
    char* err_buf,
    int32_t err_cap) {
    write_cstr(err_buf, err_cap, "");
    auto client = find_client(handle);
    if (!client) {
        write_cstr(err_buf, err_cap, "CORE_UNAVAILABLE");
        return 1;
    }
    if (!ovpn_utf8 || !callbacks) {
        write_cstr(err_buf, err_cap, "CORE_ERROR");
        return 1;
    }

    client->probeMode = false;
    client->verifyMode = false;
    client->proxyMode = (proxy_mode != 0);
    client->usingRelay = false;
    client->cancelled = false;
    client->connectingSeen = false;
    client->waitSeen = false;
    client->timerStarted = false;
    client->measuredRttMs = -1;
    client->tunnelReadyNotified = false;
    client->physIfIndex = phys_if_index != 0 ? static_cast<DWORD>(phys_if_index) : capture_physical_route().ifIndex;
    {
        std::lock_guard<std::mutex> lk(client->cbMutex);
        client->callbacks = *callbacks;
    }

    std::string error;
    try {
        auto config = qobear::make_openvpn_config(ovpn_utf8);
        config.wintun = true;
        config.clockTickMS = 1000;
        config.allowLocalDnsResolvers = client->proxyMode;
        auto evaluation = client->eval_config(config);
        if (evaluation.error) {
            error = "PROFILE_UNSUPPORTED";
        } else if (!client->cancelled) {
            api::ProvideCreds creds;
            creds.username = username_utf8 ? username_utf8 : "";
            creds.password = password_utf8 ? password_utf8 : "";
            auto status = client->provide_creds(creds);
            if (status.error) {
                error = "CREDENTIALS_REJECTED";
            } else if (!client->cancelled) {
                auto result = client->connect();
                if (result.error && !client->cancelled) {
                    error = "CONNECTION_FAILED";
                }
            }
        }
    } catch (...) {
        error = "CORE_ERROR";
    }

    {
        std::lock_guard<std::mutex> lk(client->cbMutex);
        client->callbacks = {};
    }

    if (!error.empty()) {
        write_cstr(err_buf, err_cap, error);
        return 1;
    }
    return 0;
}

QOBEAR_API int32_t __stdcall qobear_client_probe_handshake(
    int64_t handle,
    const char* ovpn_utf8,
    int32_t timeout_sec,
    char* out_buf,
    int32_t out_cap) {
    auto client = find_client(handle);
    if (!client) {
        write_cstr(out_buf, out_cap, "CORE_UNAVAILABLE");
        return 1;
    }

    client->probeMode = true;
    client->verifyMode = false;
    client->proxyMode = false;
    client->usingRelay = false;
    client->cancelled = false;
    client->connectingSeen = false;
    client->waitSeen = false;
    client->timerStarted = false;
    client->measuredRttMs = -1;
    client->handshakeOk = false;
    client->tcpConnected = false;
    client->authVerified = false;
    client->authRejected = false;
    client->failureEvent.clear();
    client->physIfIndex = capture_physical_route().ifIndex;
    {
        std::lock_guard<std::mutex> lk(client->cbMutex);
        client->callbacks = {};
    }

    std::string outcome;
    try {
        std::string rawCfg = ovpn_utf8 ? ovpn_utf8 : "";
        client->isTcpProbe = rawCfg.find("tcp") != std::string::npos;
        client->usingRelay = rawCfg.find("127.0.0.1") != std::string::npos;
        auto config = qobear::make_openvpn_config(rawCfg);
        config.connTimeout = std::max(2, std::min(6, static_cast<int>(timeout_sec)));
        config.retryOnAuthFailed = false;
        auto evaluation = client->eval_config(config);
        if (evaluation.error) {
            outcome = "PROFILE_UNSUPPORTED";
        } else if (!client->cancelled) {
            api::ProvideCreds creds;
            creds.username = "probe";
            creds.password = "probe";
            client->provide_creds(creds);
            if (!client->timerStarted.exchange(true)) {
                client->connectStartedAt = std::chrono::steady_clock::now();
            }
            client->connect();
            if (client->handshakeOk.load()) {
                long long rtt = client->measuredRttMs.load();
                if (rtt < 1) rtt = 1;
                outcome = "OK:" + std::to_string(rtt);
            } else if (client->failureEvent == "CERT_VERIFY_FAIL" || client->failureEvent == "TLS_VERSION_MIN") {
                outcome = client->failureEvent;
            } else if (client->tcpConnected.load()) {
                outcome = "TLS_BLOCKED";
            } else {
                outcome = "NO_RESPONSE";
            }
        } else {
            outcome = "CANCELLED";
        }
    } catch (...) {
        outcome = "NO_RESPONSE";
    }

    write_cstr(out_buf, out_cap, outcome);
    return 0;
}

QOBEAR_API int32_t __stdcall qobear_client_verify_creds(
    int64_t handle,
    const char* ovpn_utf8,
    const char* username_utf8,
    const char* password_utf8,
    int32_t timeout_sec,
    char* out_buf,
    int32_t out_cap) {
    auto client = find_client(handle);
    if (!client) {
        write_cstr(out_buf, out_cap, "NETWORK_ERROR:CORE_UNAVAILABLE");
        return 1;
    }

    client->probeMode = false;
    client->verifyMode = true;
    client->proxyMode = false;
    client->usingRelay = false;
    client->cancelled = false;
    client->connectingSeen = false;
    client->waitSeen = false;
    client->timerStarted = false;
    client->measuredRttMs = -1;
    client->handshakeOk = false;
    client->authVerified = false;
    client->authRejected = false;
    client->isTcpProbe = false;
    client->failureEvent.clear();
    client->physIfIndex = capture_physical_route().ifIndex;
    {
        std::lock_guard<std::mutex> lk(client->cbMutex);
        client->callbacks = {};
    }

    std::string outcome;
    try {
        auto config = qobear::make_openvpn_config(ovpn_utf8 ? ovpn_utf8 : "");
        config.connTimeout = std::max(4, std::min(20, static_cast<int>(timeout_sec)));
        config.retryOnAuthFailed = false;
        auto evaluation = client->eval_config(config);
        if (evaluation.error) {
            outcome = "NETWORK_ERROR:PROFILE_UNSUPPORTED";
        } else if (!client->cancelled) {
            api::ProvideCreds creds;
            creds.username = username_utf8 ? username_utf8 : "";
            creds.password = password_utf8 ? password_utf8 : "";
            auto status = client->provide_creds(creds);
            if (status.error) {
                outcome = "NETWORK_ERROR:CREDENTIALS_REJECTED";
            } else if (!client->cancelled) {
                if (!client->timerStarted.exchange(true)) {
                    client->connectStartedAt = std::chrono::steady_clock::now();
                }
                client->connect();
                if (client->authVerified.load()) {
                    outcome = "VERIFIED";
                } else if (client->authRejected.load()) {
                    outcome = "AUTH_FAILED";
                } else {
                    const std::string& reason = client->failureEvent.empty() ? std::string("TIMEOUT") : client->failureEvent;
                    outcome = "NETWORK_ERROR:" + reason;
                }
            } else {
                outcome = "NETWORK_ERROR:CANCELLED";
            }
        } else {
            outcome = "NETWORK_ERROR:CANCELLED";
        }
    } catch (...) {
        outcome = "NETWORK_ERROR:CORE_ERROR";
    }

    write_cstr(out_buf, out_cap, outcome);
    return 0;
}

QOBEAR_API int32_t __stdcall qobear_get_physical_route(
    uint32_t* out_if_index,
    uint64_t* out_if_luid,
    char* out_next_hop_v4,
    int32_t hop_cap,
    char* out_local_ip_v4,
    int32_t ip_cap) {
    ensure_wsa();
    auto info = capture_physical_route();
    if (!info.valid) return 1;
    if (out_if_index) *out_if_index = static_cast<uint32_t>(info.ifIndex);
    if (out_if_luid) *out_if_luid = static_cast<uint64_t>(info.luid.Value);

    char hopBuf[INET_ADDRSTRLEN] = {};
    if (info.nextHop.si_family == AF_INET) {
        InetNtopA(AF_INET, &info.nextHop.Ipv4.sin_addr, hopBuf, sizeof(hopBuf));
    }
    write_cstr(out_next_hop_v4, hop_cap, hopBuf);

    char ipBuf[INET_ADDRSTRLEN] = {};
    if (info.localIp.S_un.S_addr != 0) {
        InetNtopA(AF_INET, &info.localIp, ipBuf, sizeof(ipBuf));
    }
    write_cstr(out_local_ip_v4, ip_cap, ipBuf);
    return 0;
}

QOBEAR_API int32_t __stdcall qobear_net_configure_tunnel(
    uint64_t tun_luid,
    uint32_t metric,
    int32_t proxy_mode) {
    if (tun_luid == 0) return 1;
    NET_LUID luid{};
    luid.Value = tun_luid;

    MIB_IPINTERFACE_ROW ifRow{};
    InitializeIpInterfaceEntry(&ifRow);
    ifRow.Family = AF_INET;
    ifRow.InterfaceLuid = luid;
    if (GetIpInterfaceEntry(&ifRow) == NO_ERROR) {
        ifRow.UseAutomaticMetric = FALSE;
        ifRow.Metric = proxy_mode ? 9999U : (metric > 0 ? metric : 3U);
        ifRow.SitePrefixLength = 0;
        SetIpInterfaceEntry(&ifRow);
    }

    if (proxy_mode) {
        SOCKADDR_INET zeroHop{};
        zeroHop.Ipv4.sin_family = AF_INET;
        zeroHop.Ipv4.sin_addr.S_un.S_addr = 0;
        add_managed_route_v4(luid, zeroHop, 0U, 0, 9999U);
    }
    return 0;
}

QOBEAR_API int32_t __stdcall qobear_net_install_bypass_routes(
    uint64_t phys_luid,
    const char* next_hop_v4,
    const char* newline_separated_cidrs) {
    if (phys_luid == 0 || !newline_separated_cidrs) return 1;
    NET_LUID luid{};
    luid.Value = phys_luid;

    SOCKADDR_INET hop{};
    hop.Ipv4.sin_family = AF_INET;
    if (next_hop_v4 && *next_hop_v4) {
        InetPtonA(AF_INET, next_hop_v4, &hop.Ipv4.sin_addr);
    }

    std::string raw(newline_separated_cidrs);
    size_t pos = 0;
    int32_t installed = 0;
    while (pos < raw.size()) {
        size_t end = raw.find('\n', pos);
        if (end == std::string::npos) end = raw.size();
        std::string line = raw.substr(pos, end - pos);
        while (!line.empty() && (line.back() == '\r' || line.back() == ' ')) line.pop_back();
        if (!line.empty()) {
            uint32_t netHost = 0;
            int prefix = 0;
            if (parse_ipv4_cidr(line, netHost, prefix) && prefix > 1) {
                add_managed_route_v4(luid, hop, netHost, prefix, 1U);
                installed++;
            }
        }
        pos = end + 1;
    }
    return installed;
}

QOBEAR_API void __stdcall qobear_net_clear_routes(void) {
    std::lock_guard<std::mutex> lk(g_routesMutex);
    for (auto& row : g_managedRoutes) {
        DeleteIpForwardEntry2(&row);
    }
    g_managedRoutes.clear();
}

QOBEAR_API void __stdcall qobear_net_flush_dns(void) {
    HMODULE dnsapi = LoadLibraryW(L"dnsapi.dll");
    if (!dnsapi) return;
    using FlushFn = BOOL(WINAPI*)(void);
    auto fn = reinterpret_cast<FlushFn>(GetProcAddress(dnsapi, "DnsFlushResolverCache"));
    if (fn) fn();
    FreeLibrary(dnsapi);
}

}  // extern "C"
