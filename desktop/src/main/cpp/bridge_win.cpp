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
#include <wincrypt.h>
#include <wininet.h>
#include <shellapi.h>
#include <shlobj.h>

#include <jni.h>

#include <algorithm>
#include <atomic>
#include <cctype>
#include <chrono>
#include <cstdint>
#include <cstring>
#include <cwctype>
#include <memory>
#include <mutex>
#include <stdexcept>
#include <string>
#include <unordered_map>
#include <vector>

#include <openvpn/client/dns_options.hpp>
#include "ovpn_config.hpp"

namespace api = openvpn::ClientAPI;

namespace {

JavaVM* g_jvm = nullptr;
std::once_flag g_wsaOnce;

void ensure_wsa() {
    std::call_once(g_wsaOnce, []() {
        WSADATA wsa{};
        WSAStartup(MAKEWORD(2, 2), &wsa);
    });
}

class JniEnvScope {
public:
    explicit JniEnvScope(JNIEnv* fallbackEnv = nullptr) : env_(fallbackEnv) {
        if (env_) return;
        if (!g_jvm) return;
        jint rc = g_jvm->GetEnv(reinterpret_cast<void**>(&env_), JNI_VERSION_1_8);
        if (rc == JNI_EDETACHED) {
            if (g_jvm->AttachCurrentThread(reinterpret_cast<void**>(&env_), nullptr) == JNI_OK) {
                attached_ = true;
            } else {
                env_ = nullptr;
            }
        }
    }

    ~JniEnvScope() {
        if (attached_ && g_jvm) {
            g_jvm->DetachCurrentThread();
        }
    }

    JNIEnv* get() const { return env_; }

private:
    JNIEnv* env_ = nullptr;
    bool attached_ = false;
};

std::string jstring_to_utf8(JNIEnv* env, jstring value) {
    if (!value || !env) return {};
    const jsize len = env->GetStringLength(value);
    if (len <= 0) return {};
    const jchar* chars = env->GetStringChars(value, nullptr);
    if (!chars) throw std::runtime_error("GetStringChars failed");

    std::string out;
    out.reserve(static_cast<size_t>(len));
    for (jsize i = 0; i < len; ++i) {
        uint32_t cp = chars[i];
        if (cp >= 0xD800 && cp <= 0xDBFF && i + 1 < len) {
            uint32_t low = chars[i + 1];
            if (low >= 0xDC00 && low <= 0xDFFF) {
                cp = 0x10000 + (((cp - 0xD800) << 10) | (low - 0xDC00));
                ++i;
            }
        }
        if (cp == 0) {
            env->ReleaseStringChars(value, chars);
            throw std::runtime_error("NUL byte in string");
        } else if (cp <= 0x7F) {
            out.push_back(static_cast<char>(cp));
        } else if (cp <= 0x7FF) {
            out.push_back(static_cast<char>(0xC0 | (cp >> 6)));
            out.push_back(static_cast<char>(0x80 | (cp & 0x3F)));
        } else if (cp <= 0xFFFF) {
            out.push_back(static_cast<char>(0xE0 | (cp >> 12)));
            out.push_back(static_cast<char>(0x80 | ((cp >> 6) & 0x3F)));
            out.push_back(static_cast<char>(0x80 | (cp & 0x3F)));
        } else {
            out.push_back(static_cast<char>(0xF0 | (cp >> 18)));
            out.push_back(static_cast<char>(0x80 | ((cp >> 12) & 0x3F)));
            out.push_back(static_cast<char>(0x80 | ((cp >> 6) & 0x3F)));
            out.push_back(static_cast<char>(0x80 | (cp & 0x3F)));
        }
    }
    env->ReleaseStringChars(value, chars);
    return out;
}

jstring utf8_to_jstring(JNIEnv* env, const std::string& input) {
    if (!env) return nullptr;
    std::vector<jchar> utf16;
    utf16.reserve(input.size());
    size_t i = 0;
    while (i < input.size()) {
        uint8_t c = static_cast<uint8_t>(input[i]);
        uint32_t cp = 0xFFFD;
        if (c <= 0x7F) {
            cp = c;
            i += 1;
        } else if ((c & 0xE0) == 0xC0 && i + 1 < input.size()) {
            uint8_t c1 = static_cast<uint8_t>(input[i + 1]);
            if ((c1 & 0xC0) == 0x80) {
                cp = ((c & 0x1F) << 6) | (c1 & 0x3F);
                if (cp < 0x80) cp = 0xFFFD;
                i += 2;
            } else {
                i += 1;
            }
        } else if ((c & 0xF0) == 0xE0 && i + 2 < input.size()) {
            uint8_t c1 = static_cast<uint8_t>(input[i + 1]);
            uint8_t c2 = static_cast<uint8_t>(input[i + 2]);
            if ((c1 & 0xC0) == 0x80 && (c2 & 0xC0) == 0x80) {
                cp = ((c & 0x0F) << 12) | ((c1 & 0x3F) << 6) | (c2 & 0x3F);
                if (cp < 0x800 || (cp >= 0xD800 && cp <= 0xDFFF)) cp = 0xFFFD;
                i += 3;
            } else {
                i += 1;
            }
        } else if ((c & 0xF8) == 0xF0 && i + 3 < input.size()) {
            uint8_t c1 = static_cast<uint8_t>(input[i + 1]);
            uint8_t c2 = static_cast<uint8_t>(input[i + 2]);
            uint8_t c3 = static_cast<uint8_t>(input[i + 3]);
            if ((c1 & 0xC0) == 0x80 && (c2 & 0xC0) == 0x80 && (c3 & 0xC0) == 0x80) {
                cp = ((c & 0x07) << 18) | ((c1 & 0x3F) << 12) | ((c2 & 0x3F) << 6) | (c3 & 0x3F);
                if (cp < 0x10000 || cp > 0x10FFFF) cp = 0xFFFD;
                i += 4;
            } else {
                i += 1;
            }
        } else {
            i += 1;
        }

        if (cp <= 0xFFFF) {
            utf16.push_back(static_cast<jchar>(cp));
        } else {
            cp -= 0x10000;
            utf16.push_back(static_cast<jchar>(0xD800 + (cp >> 10)));
            utf16.push_back(static_cast<jchar>(0xDC00 + (cp & 0x3FF)));
        }
    }
    static constexpr jchar kEmptyChar = 0;
    return env->NewString(utf16.empty() ? &kEmptyChar : utf16.data(), static_cast<jsize>(utf16.size()));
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

TunnelAdapterInfo find_wintun_adapter(DWORD physIfIndex, const std::string& expectedIp4) {
    TunnelAdapterInfo res{};
    IN_ADDR targetAddr{};
    bool hasExpectedIp = !expectedIp4.empty() && InetPtonA(AF_INET, expectedIp4.c_str(), &targetAddr) == 1;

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

    for (auto* a = reinterpret_cast<PIP_ADAPTER_ADDRESSES>(buf.data()); a != nullptr; a = a->Next) {
        if (a->OperStatus != IfOperStatusUp || a->IfType == IF_TYPE_SOFTWARE_LOOPBACK) continue;
        if (a->IfIndex == physIfIndex) continue;

        auto contains_ci = [](const wchar_t* hay, const wchar_t* needle) -> bool {
            if (!hay) return false;
            std::wstring h(hay);
            std::wstring n(needle);
            std::transform(h.begin(), h.end(), h.begin(), ::towlower);
            std::transform(n.begin(), n.end(), n.begin(), ::towlower);
            return h.find(n) != std::wstring::npos;
        };

        bool matchedByName = contains_ci(a->Description, L"wintun") ||
            contains_ci(a->Description, L"qobear") ||
            contains_ci(a->FriendlyName, L"wintun") ||
            contains_ci(a->FriendlyName, L"qobear") ||
            contains_ci(a->FriendlyName, L"openvpn");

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

        if (matchedByIp || (matchedByName && hasIp)) {
            res.found = true;
            res.luid = a->Luid;
            res.ifIndex = a->IfIndex;
            res.localIp = foundIp;
            if (matchedByIp) return res;
        }
    }
    return res;
}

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

class Client final : public api::OpenVPNClient {
public:
    std::mutex cbMutex;
    jobject globalCallback = nullptr;
    jclass globalCls = nullptr;
    DWORD connectThreadId = 0;
    JNIEnv* connectThreadEnv = nullptr;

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

    PhysicalRouteInfo physRoute{};
    std::vector<std::string> bypassCidrs;
    std::mutex routeMutex;
    std::vector<MIB_IPFORWARD_ROW2> addedRoutes;
    std::atomic<bool> routesInstalled{false};
    std::atomic<uint32_t> tunIfIndex{0};
    std::atomic<uint32_t> tunLocalIpNetOrder{0};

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

    JNIEnv* resolveEnv(JniEnvScope& scopeHolder) const {
        if (connectThreadEnv && GetCurrentThreadId() == connectThreadId) {
            return connectThreadEnv;
        }
        return scopeHolder.get();
    }

    void addManagedRoute(NET_LUID ifLuid, const SOCKADDR_INET& nextHop, uint32_t netHostOrder, int prefixLen, uint32_t metric) {
        MIB_IPFORWARD_ROW2 row{};
        InitializeIpForwardEntry(&row);
        row.InterfaceLuid = ifLuid;
        row.DestinationPrefix.Prefix.si_family = AF_INET;
        row.DestinationPrefix.Prefix.Ipv4.sin_family = AF_INET;
        row.DestinationPrefix.Prefix.Ipv4.sin_addr.S_un.S_addr = htonl(netHostOrder);
        row.DestinationPrefix.PrefixLength = static_cast<UINT8>(prefixLen);
        row.NextHop = nextHop;
        row.Metric = metric;
        row.Protocol = MIB_IPPROTO_NETMGMT;
        DWORD rc = CreateIpForwardEntry2(&row);
        if (rc == NO_ERROR) {
            std::lock_guard<std::mutex> lk(routeMutex);
            addedRoutes.push_back(row);
        }
    }

    void installWindowsRoutesOnConnect() {
        if (routesInstalled.exchange(true)) return;
        if (cancelled.load()) return;

        // Discover Wintun adapter index and local IP
        std::string expectedVpnIp;
        TunnelAdapterInfo tun = find_wintun_adapter(physRoute.ifIndex, expectedVpnIp);
        if (tun.found) {
            tunIfIndex.store(static_cast<uint32_t>(tun.ifIndex));
            tunLocalIpNetOrder.store(static_cast<uint32_t>(tun.localIp.S_un.S_addr));
            sendTunnelReady(static_cast<int>(tun.ifIndex), tun.localIp);
        }

        if (proxyMode) {
            if (tun.found) {
                SOCKADDR_INET zeroHop{};
                zeroHop.Ipv4.sin_family = AF_INET;
                zeroHop.Ipv4.sin_addr.S_un.S_addr = 0;
                // High-metric default route on Wintun allows IP_UNICAST_IF proxy sockets
                // to route through VPN while leaving normal Windows apps on physical gateway.
                addManagedRoute(tun.luid, zeroHop, 0U, 0, 9999U);
            }
            return;
        }

        if (!physRoute.valid || bypassCidrs.empty()) return;
        for (const auto& cidr : bypassCidrs) {
            if (cancelled.load()) break;
            uint32_t netHost = 0;
            int prefix = 0;
            if (!parse_ipv4_cidr(cidr, netHost, prefix)) continue;
            if (prefix <= 1) continue;  // Never override default /0 or /1 tunnel routes
            addManagedRoute(physRoute.luid, physRoute.nextHop, netHost, prefix, 1U);
        }
    }

    void cleanupRoutes() {
        std::lock_guard<std::mutex> lk(routeMutex);
        for (auto& row : addedRoutes) {
            DeleteIpForwardEntry2(&row);
        }
        addedRoutes.clear();
        routesInstalled.store(false);
        tunIfIndex.store(0);
        tunLocalIpNetOrder.store(0);
    }

    void sendTunnelReady(int ifIndex, IN_ADDR localIp) {
        std::lock_guard<std::mutex> lk(cbMutex);
        if (!globalCallback || !globalCls) return;
        JniEnvScope scope(connectThreadEnv && GetCurrentThreadId() == connectThreadId ? connectThreadEnv : nullptr);
        JNIEnv* env = scope.get();
        if (!env) return;
        jmethodID mid = env->GetMethodID(globalCls, "onTunnelReady", "(ILjava/lang/String;)V");
        if (!mid) {
            if (env->ExceptionCheck()) env->ExceptionClear();
            return;
        }
        char ipBuf[INET_ADDRSTRLEN] = {};
        InetNtopA(AF_INET, &localIp, ipBuf, sizeof(ipBuf));
        jstring ipStr = utf8_to_jstring(env, ipBuf);
        if (ipStr) {
            env->CallVoidMethod(globalCallback, mid, static_cast<jint>(ifIndex), ipStr);
            env->DeleteLocalRef(ipStr);
        }
        if (env->ExceptionCheck()) env->ExceptionClear();
    }

    void sendEvent(const std::string& name, bool error) {
        std::lock_guard<std::mutex> lk(cbMutex);
        if (!globalCallback || !globalCls) return;
        JniEnvScope scope(connectThreadEnv && GetCurrentThreadId() == connectThreadId ? connectThreadEnv : nullptr);
        JNIEnv* env = scope.get();
        if (!env) return;
        jmethodID mid = env->GetMethodID(globalCls, "onCoreEvent", "(Ljava/lang/String;Z)V");
        if (!mid) {
            if (env->ExceptionCheck()) env->ExceptionClear();
            return;
        }
        jstring text = utf8_to_jstring(env, name);
        if (!text || env->ExceptionCheck()) {
            if (env->ExceptionCheck()) env->ExceptionClear();
            if (text) env->DeleteLocalRef(text);
            return;
        }
        env->CallVoidMethod(globalCallback, mid, text, static_cast<jboolean>(error));
        env->DeleteLocalRef(text);
        if (env->ExceptionCheck()) {
            env->ExceptionClear();
            cancelled = true;
            stop();
        }
    }

    void sendLog(const std::string& line) {
        std::lock_guard<std::mutex> lk(cbMutex);
        if (!globalCallback || !globalCls) return;
        JniEnvScope scope(connectThreadEnv && GetCurrentThreadId() == connectThreadId ? connectThreadEnv : nullptr);
        JNIEnv* env = scope.get();
        if (!env) return;
        jmethodID mid = env->GetMethodID(globalCls, "onCoreLog", "(Ljava/lang/String;)V");
        if (!mid) {
            if (env->ExceptionCheck()) env->ExceptionClear();
            return;
        }
        jstring text = utf8_to_jstring(env, line);
        if (!text || env->ExceptionCheck()) {
            if (env->ExceptionCheck()) env->ExceptionClear();
            if (text) env->DeleteLocalRef(text);
            return;
        }
        env->CallVoidMethod(globalCallback, mid, text);
        env->DeleteLocalRef(text);
        if (env->ExceptionCheck()) env->ExceptionClear();
    }

    bool tun_builder_new() override { return true; }
    int tun_builder_establish() override { return -1; }

    bool socket_protect(openvpn_io::detail::socket_type fd, std::string, bool) override {
        if (physRoute.valid && physRoute.ifIndex != 0) {
            SOCKET s = static_cast<SOCKET>(fd);
            DWORD opt = htonl(physRoute.ifIndex);
            setsockopt(s, IPPROTO_IP, IP_UNICAST_IF, reinterpret_cast<const char*>(&opt), sizeof(opt));
        }
        return true;
    }

    bool pause_on_connection_timeout() override { return false; }

    void event(const api::Event& ev) override {
        if (probeMode || verifyMode) {
            if (ev.name == "CONNECTING") {
                if (!timerStarted.exchange(true)) {
                    connectStartedAt = std::chrono::steady_clock::now();
                }
                if (!connectingSeen.exchange(true)) {
                    connectingStartedAt = std::chrono::steady_clock::now();
                }
            } else if (ev.name == "WAIT") {
                if (!timerStarted.exchange(true)) {
                    connectStartedAt = std::chrono::steady_clock::now();
                }
                if (!waitSeen.exchange(true)) {
                    waitStartedAt = std::chrono::steady_clock::now();
                }
                if (isTcpProbe) {
                    tcpConnected = true;
                }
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
            installWindowsRoutesOnConnect();
        } else if (ev.name == "DISCONNECTED") {
            cleanupRoutes();
        }
        sendEvent(ev.name, ev.error || ev.fatal);
    }

    void acc_event(const api::AppCustomControlMessageEvent&) override {}

    void log(const api::LogInfo& info) override {
        if (probeMode || verifyMode) return;
        std::string line = info.text;
        while (!line.empty() && (line.back() == '\n' || line.back() == '\r')) line.pop_back();
        if (line.empty() || line.size() > 400 || contains_sensitive_token(line)) return;
        sendLog(line);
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

        std::lock_guard<std::mutex> lk(cbMutex);
        if (!globalCallback || !globalCls) return;
        JniEnvScope scope(connectThreadEnv && GetCurrentThreadId() == connectThreadId ? connectThreadEnv : nullptr);
        JNIEnv* env = scope.get();
        if (!env) return;
        jmethodID mid = env->GetMethodID(globalCls, "onCoreTraffic", "(JJ)V");
        if (!mid) {
            if (env->ExceptionCheck()) env->ExceptionClear();
            return;
        }
        auto stats = tun_stats();
        env->CallVoidMethod(globalCallback, mid,
                            static_cast<jlong>(stats.bytesOut),
                            static_cast<jlong>(stats.bytesIn));
        if (env->ExceptionCheck()) {
            env->ExceptionClear();
            cancelled = true;
            stop();
        }
    }
};

std::mutex clientsMutex;
std::unordered_map<jlong, std::shared_ptr<Client>> clients;
std::atomic<jlong> sequence{1};

std::shared_ptr<Client> find(jlong id) {
    std::lock_guard<std::mutex> lock(clientsMutex);
    const auto it = clients.find(id);
    return it == clients.end() ? nullptr : it->second;
}

void setup_callback(Client& c, JNIEnv* env, jobject callback) {
    std::lock_guard<std::mutex> lk(c.cbMutex);
    c.connectThreadId = GetCurrentThreadId();
    c.connectThreadEnv = env;
    if (callback) {
        c.globalCallback = env->NewGlobalRef(callback);
        jclass localCls = env->GetObjectClass(callback);
        if (localCls) {
            c.globalCls = static_cast<jclass>(env->NewGlobalRef(localCls));
            env->DeleteLocalRef(localCls);
        }
    }
}

void clear_callback(Client& c, JNIEnv* env) {
    std::lock_guard<std::mutex> lk(c.cbMutex);
    if (c.globalCls && env) env->DeleteGlobalRef(c.globalCls);
    if (c.globalCallback && env) env->DeleteGlobalRef(c.globalCallback);
    c.globalCls = nullptr;
    c.globalCallback = nullptr;
    c.connectThreadEnv = nullptr;
    c.connectThreadId = 0;
}

}  // namespace

extern "C" JNIEXPORT jint JNICALL JNI_OnLoad(JavaVM* vm, void*) {
    g_jvm = vm;
    ensure_wsa();
    HMODULE selfMod = nullptr;
    if (GetModuleHandleExW(
            GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,
            reinterpret_cast<LPCWSTR>(&JNI_OnLoad),
            &selfMod) && selfMod) {
        wchar_t dllPath[MAX_PATH] = {};
        if (GetModuleFileNameW(selfMod, dllPath, MAX_PATH) > 0) {
            std::wstring dir(dllPath);
            auto pos = dir.find_last_of(L"\\/");
            if (pos != std::wstring::npos) {
                dir.resize(pos);
                SetDllDirectoryW(dir.c_str());
            }
        }
    }
    return JNI_VERSION_1_8;
}

#define JNI_METHOD(name) Java_com_qorvhex_qobearvpn_core_OpenVpnNative_##name

extern "C" JNIEXPORT jint JNICALL JNI_METHOD(apiVersion)(JNIEnv*, jobject) {
    return 1;
}

extern "C" JNIEXPORT jstring JNICALL JNI_METHOD(evaluate)(JNIEnv* env, jobject, jstring text) {
    try {
        Client client;
        auto config = qobear::make_openvpn_config(jstring_to_utf8(env, text));
        auto result = client.eval_config(config);
        return utf8_to_jstring(env, result.error ? "PROFILE_UNSUPPORTED" : "");
    } catch (...) {
        if (env->ExceptionCheck()) env->ExceptionClear();
        return utf8_to_jstring(env, "PROFILE_INVALID");
    }
}

extern "C" JNIEXPORT jlong JNICALL JNI_METHOD(create)(JNIEnv*, jobject) {
    try {
        auto client = std::make_shared<Client>();
        auto id = sequence++;
        std::lock_guard<std::mutex> lock(clientsMutex);
        clients.emplace(id, std::move(client));
        return id;
    } catch (...) {
        return 0;
    }
}

extern "C" JNIEXPORT void JNICALL JNI_METHOD(stop)(JNIEnv*, jobject, jlong id) {
    if (auto client = find(id)) {
        client->cancelled = true;
        client->stop();
    }
}

extern "C" JNIEXPORT void JNICALL JNI_METHOD(release)(JNIEnv*, jobject, jlong id) {
    std::shared_ptr<Client> client;
    {
        std::lock_guard<std::mutex> lock(clientsMutex);
        auto it = clients.find(id);
        if (it != clients.end()) {
            client = std::move(it->second);
            clients.erase(it);
        }
    }
    if (client) {
        client->cleanupRoutes();
    }
}

extern "C" JNIEXPORT jstring JNICALL JNI_METHOD(runWindows)(
    JNIEnv* env, jobject, jlong id, jstring text,
    jstring user, jstring password, jboolean proxyMode,
    jobjectArray bypassCidrArray, jobject callback) {
    auto client = find(id);
    if (!client) return utf8_to_jstring(env, "CORE_UNAVAILABLE");
    if (!callback) return utf8_to_jstring(env, "CORE_ERROR");

    client->probeMode = false;
    client->verifyMode = false;
    client->proxyMode = (proxyMode == JNI_TRUE);
    client->usingRelay = false;
    client->cancelled = false;
    client->connectingSeen = false;
    client->waitSeen = false;
    client->timerStarted = false;
    client->measuredRttMs = -1;
    client->routesInstalled = false;
    client->tunIfIndex = 0;
    client->tunLocalIpNetOrder = 0;
    client->bypassCidrs.clear();

    if (bypassCidrArray) {
        jsize count = env->GetArrayLength(bypassCidrArray);
        client->bypassCidrs.reserve(static_cast<size_t>(count));
        for (jsize i = 0; i < count; ++i) {
            auto elem = static_cast<jstring>(env->GetObjectArrayElement(bypassCidrArray, i));
            if (elem) {
                client->bypassCidrs.push_back(jstring_to_utf8(env, elem));
                env->DeleteLocalRef(elem);
            }
        }
    }

    client->physRoute = capture_physical_route();
    setup_callback(*client, env, callback);
    if (!client->globalCls || !client->globalCallback) {
        clear_callback(*client, env);
        return utf8_to_jstring(env, "CORE_ERROR");
    }

    std::string error;
    try {
        auto config = qobear::make_openvpn_config(jstring_to_utf8(env, text));
        config.wintun = true;
        config.allowLocalDnsResolvers = client->proxyMode;
        auto evaluation = client->eval_config(config);
        if (evaluation.error) {
            error = "PROFILE_UNSUPPORTED";
        } else if (!client->cancelled) {
            api::ProvideCreds creds;
            creds.username = jstring_to_utf8(env, user);
            creds.password = jstring_to_utf8(env, password);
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
        if (env->ExceptionCheck()) env->ExceptionClear();
        error = "CORE_ERROR";
    }

    client->cleanupRoutes();
    clear_callback(*client, env);
    return utf8_to_jstring(env, error);
}

extern "C" JNIEXPORT jstring JNICALL JNI_METHOD(probeHandshake)(
    JNIEnv* env, jobject, jlong id, jstring text, jint timeoutSec, jobject callback) {
    auto client = find(id);
    if (!client) return utf8_to_jstring(env, "CORE_UNAVAILABLE");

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
    client->physRoute = capture_physical_route();
    setup_callback(*client, env, callback);

    std::string outcome;
    try {
        const std::string rawCfg = jstring_to_utf8(env, text);
        client->isTcpProbe = rawCfg.find("tcp") != std::string::npos;
        client->usingRelay = rawCfg.find("127.0.0.1") != std::string::npos;
        auto config = qobear::make_openvpn_config(rawCfg);
        config.connTimeout = std::max(2, std::min(6, static_cast<int>(timeoutSec)));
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
        if (env->ExceptionCheck()) env->ExceptionClear();
        outcome = "NO_RESPONSE";
    }

    clear_callback(*client, env);
    return utf8_to_jstring(env, outcome);
}

extern "C" JNIEXPORT jstring JNICALL JNI_METHOD(verifyCredentials)(
    JNIEnv* env, jobject, jlong id, jstring text,
    jstring user, jstring password, jint timeoutSec, jobject callback) {
    auto client = find(id);
    if (!client) return utf8_to_jstring(env, "NETWORK_ERROR:CORE_UNAVAILABLE");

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
    client->physRoute = capture_physical_route();
    setup_callback(*client, env, callback);

    std::string outcome;
    try {
        auto config = qobear::make_openvpn_config(jstring_to_utf8(env, text));
        config.connTimeout = std::max(4, std::min(20, static_cast<int>(timeoutSec)));
        config.retryOnAuthFailed = false;
        auto evaluation = client->eval_config(config);
        if (evaluation.error) {
            outcome = "NETWORK_ERROR:PROFILE_UNSUPPORTED";
        } else if (!client->cancelled) {
            api::ProvideCreds creds;
            creds.username = jstring_to_utf8(env, user);
            creds.password = jstring_to_utf8(env, password);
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
        if (env->ExceptionCheck()) env->ExceptionClear();
        outcome = "NETWORK_ERROR:CORE_ERROR";
    }

    clear_callback(*client, env);
    return utf8_to_jstring(env, outcome);
}

// --- Windows OS Utilities (DPAPI, UAC, System Proxy, Physical/Tunnel Socket Routing) ---

extern "C" JNIEXPORT jbyteArray JNICALL JNI_METHOD(dpapiProtect)(JNIEnv* env, jobject, jbyteArray plainArr) {
    if (!plainArr) return nullptr;
    jsize len = env->GetArrayLength(plainArr);
    std::vector<BYTE> plain(static_cast<size_t>(len));
    if (len > 0) env->GetByteArrayRegion(plainArr, 0, len, reinterpret_cast<jbyte*>(plain.data()));

    DATA_BLOB inBlob{static_cast<DWORD>(plain.size()), plain.empty() ? nullptr : plain.data()};
    DATA_BLOB outBlob{};
    if (!CryptProtectData(&inBlob, L"QobearVPN", nullptr, nullptr, nullptr, CRYPTPROTECT_UI_FORBIDDEN, &outBlob)) {
        return nullptr;
    }
    jbyteArray out = env->NewByteArray(static_cast<jsize>(outBlob.cbData));
    if (out && outBlob.cbData > 0) {
        env->SetByteArrayRegion(out, 0, static_cast<jsize>(outBlob.cbData),
                                reinterpret_cast<const jbyte*>(outBlob.pbData));
    }
    LocalFree(outBlob.pbData);
    return out;
}

extern "C" JNIEXPORT jbyteArray JNICALL JNI_METHOD(dpapiUnprotect)(JNIEnv* env, jobject, jbyteArray cipherArr) {
    if (!cipherArr) return nullptr;
    jsize len = env->GetArrayLength(cipherArr);
    if (len <= 0) return nullptr;
    std::vector<BYTE> cipher(static_cast<size_t>(len));
    env->GetByteArrayRegion(cipherArr, 0, len, reinterpret_cast<jbyte*>(cipher.data()));

    DATA_BLOB inBlob{static_cast<DWORD>(cipher.size()), cipher.data()};
    DATA_BLOB outBlob{};
    if (!CryptUnprotectData(&inBlob, nullptr, nullptr, nullptr, nullptr, CRYPTPROTECT_UI_FORBIDDEN, &outBlob)) {
        return nullptr;
    }
    jbyteArray out = env->NewByteArray(static_cast<jsize>(outBlob.cbData));
    if (out && outBlob.cbData > 0) {
        env->SetByteArrayRegion(out, 0, static_cast<jsize>(outBlob.cbData),
                                reinterpret_cast<const jbyte*>(outBlob.pbData));
    }
    SecureZeroMemory(outBlob.pbData, outBlob.cbData);
    LocalFree(outBlob.pbData);
    return out;
}

extern "C" JNIEXPORT jboolean JNICALL JNI_METHOD(isElevated)(JNIEnv*, jobject) {
    return IsUserAnAdmin() ? JNI_TRUE : JNI_FALSE;
}

extern "C" JNIEXPORT jboolean JNICALL JNI_METHOD(relaunchElevated)(JNIEnv*, jobject) {
    wchar_t exePath[MAX_PATH] = {};
    if (GetModuleFileNameW(nullptr, exePath, MAX_PATH) == 0) return JNI_FALSE;
    std::wstring pathStr(exePath);
    auto lower = pathStr;
    std::transform(lower.begin(), lower.end(), lower.begin(), ::towlower);
    // Avoid spawning an orphaned java.exe when running under Gradle dev launcher
    if (lower.ends_with(L"\\java.exe") || lower.ends_with(L"\\javaw.exe")) {
        return JNI_FALSE;
    }
    HINSTANCE res = ShellExecuteW(nullptr, L"runas", exePath, nullptr, nullptr, SW_SHOWNORMAL);
    return (reinterpret_cast<INT_PTR>(res) > 32) ? JNI_TRUE : JNI_FALSE;
}

extern "C" JNIEXPORT jboolean JNICALL JNI_METHOD(setWindowsSystemProxy)(
    JNIEnv* env, jobject, jboolean enabled, jstring hostPort) {
    HKEY hKey = nullptr;
    constexpr const wchar_t* kRegPath = L"Software\\Microsoft\\Windows\\CurrentVersion\\Internet Settings";
    if (RegOpenKeyExW(HKEY_CURRENT_USER, kRegPath, 0, KEY_SET_VALUE | KEY_QUERY_VALUE, &hKey) != ERROR_SUCCESS) {
        return JNI_FALSE;
    }
    DWORD val = (enabled == JNI_TRUE) ? 1 : 0;
    RegSetValueExW(hKey, L"ProxyEnable", 0, REG_DWORD, reinterpret_cast<const BYTE*>(&val), sizeof(val));
    if (enabled == JNI_TRUE && hostPort) {
        std::string utf8 = jstring_to_utf8(env, hostPort);
        int wlen = MultiByteToWideChar(CP_UTF8, 0, utf8.c_str(), -1, nullptr, 0);
        if (wlen > 0) {
            std::wstring whost(static_cast<size_t>(wlen), L'\0');
            MultiByteToWideChar(CP_UTF8, 0, utf8.c_str(), -1, whost.data(), wlen);
            RegSetValueExW(hKey, L"ProxyServer", 0, REG_SZ,
                           reinterpret_cast<const BYTE*>(whost.c_str()),
                           static_cast<DWORD>(whost.size() * sizeof(wchar_t)));
        }
        const wchar_t* overrideList = L"localhost;127.*;10.*;172.16.*;192.168.*;<local>";
        RegSetValueExW(hKey, L"ProxyOverride", 0, REG_SZ,
                       reinterpret_cast<const BYTE*>(overrideList),
                       static_cast<DWORD>((wcslen(overrideList) + 1) * sizeof(wchar_t)));
    }
    RegCloseKey(hKey);
    InternetSetOptionW(nullptr, INTERNET_OPTION_SETTINGS_CHANGED, nullptr, 0);
    InternetSetOptionW(nullptr, INTERNET_OPTION_REFRESH, nullptr, 0);
    return JNI_TRUE;
}

extern "C" JNIEXPORT jint JNICALL JNI_METHOD(getPhysicalInterfaceIndex)(JNIEnv*, jobject) {
    auto info = capture_physical_route();
    return info.valid ? static_cast<jint>(info.ifIndex) : 0;
}

extern "C" JNIEXPORT jlong JNICALL JNI_METHOD(nativeTcpConnect)(
    JNIEnv* env, jobject, jbyteArray dstIpArr, jint port,
    jint ifIndex, jbyteArray localIpArr, jint timeoutMs) {
    ensure_wsa();
    if (!dstIpArr || env->GetArrayLength(dstIpArr) != 4) return -1;
    uint8_t dstBytes[4]{};
    env->GetByteArrayRegion(dstIpArr, 0, 4, reinterpret_cast<jbyte*>(dstBytes));

    SOCKET s = socket(AF_INET, SOCK_STREAM, IPPROTO_TCP);
    if (s == INVALID_SOCKET) return -1;

    BOOL nodelay = TRUE;
    setsockopt(s, IPPROTO_TCP, TCP_NODELAY, reinterpret_cast<const char*>(&nodelay), sizeof(nodelay));

    if (ifIndex > 0) {
        DWORD opt = htonl(static_cast<DWORD>(ifIndex));
        setsockopt(s, IPPROTO_IP, IP_UNICAST_IF, reinterpret_cast<const char*>(&opt), sizeof(opt));
    }

    if (localIpArr && env->GetArrayLength(localIpArr) == 4) {
        uint8_t locBytes[4]{};
        env->GetByteArrayRegion(localIpArr, 0, 4, reinterpret_cast<jbyte*>(locBytes));
        sockaddr_in loc{};
        loc.sin_family = AF_INET;
        std::memcpy(&loc.sin_addr, locBytes, 4);
        loc.sin_port = 0;
        bind(s, reinterpret_cast<sockaddr*>(&loc), sizeof(loc));
    }

    u_long nonblock = 1;
    ioctlsocket(s, FIONBIO, &nonblock);

    sockaddr_in dst{};
    dst.sin_family = AF_INET;
    std::memcpy(&dst.sin_addr, dstBytes, 4);
    dst.sin_port = htons(static_cast<u_short>(port));

    int rc = connect(s, reinterpret_cast<sockaddr*>(&dst), sizeof(dst));
    if (rc == SOCKET_ERROR) {
        int err = WSAGetLastError();
        if (err != WSAEWOULDBLOCK) {
            closesocket(s);
            return -1;
        }
        fd_set wfds, efds;
        FD_ZERO(&wfds);
        FD_ZERO(&efds);
        FD_SET(s, &wfds);
        FD_SET(s, &efds);
        timeval tv{};
        int clamped = std::max(500, std::min(30000, static_cast<int>(timeoutMs)));
        tv.tv_sec = clamped / 1000;
        tv.tv_usec = (clamped % 1000) * 1000;
        int sel = select(0, nullptr, &wfds, &efds, &tv);
        if (sel <= 0 || FD_ISSET(s, &efds)) {
            closesocket(s);
            return -1;
        }
        int soErr = 0;
        int soLen = sizeof(soErr);
        if (getsockopt(s, SOL_SOCKET, SO_ERROR, reinterpret_cast<char*>(&soErr), &soLen) != 0 || soErr != 0) {
            closesocket(s);
            return -1;
        }
    }

    nonblock = 0;
    ioctlsocket(s, FIONBIO, &nonblock);
    return static_cast<jlong>(s);
}

extern "C" JNIEXPORT jint JNICALL JNI_METHOD(nativeTcpRead)(
    JNIEnv* env, jobject, jlong handle, jbyteArray bufArr, jint offset, jint length) {
    if (handle <= 0 || !bufArr || length <= 0) return -1;
    SOCKET s = static_cast<SOCKET>(handle);
    std::vector<char> tmp(static_cast<size_t>(std::min(length, 65536)));
    int n = recv(s, tmp.data(), static_cast<int>(tmp.size()), 0);
    if (n > 0) {
        env->SetByteArrayRegion(bufArr, offset, n, reinterpret_cast<const jbyte*>(tmp.data()));
        return n;
    }
    return (n == 0) ? -1 : -2;
}

extern "C" JNIEXPORT jint JNICALL JNI_METHOD(nativeTcpWrite)(
    JNIEnv* env, jobject, jlong handle, jbyteArray bufArr, jint offset, jint length) {
    if (handle <= 0 || !bufArr || length <= 0) return -1;
    SOCKET s = static_cast<SOCKET>(handle);
    std::vector<char> tmp(static_cast<size_t>(length));
    env->GetByteArrayRegion(bufArr, offset, length, reinterpret_cast<jbyte*>(tmp.data()));
    int sent = 0;
    while (sent < length) {
        int n = send(s, tmp.data() + sent, length - sent, 0);
        if (n <= 0) return -1;
        sent += n;
    }
    return sent;
}

extern "C" JNIEXPORT void JNICALL JNI_METHOD(nativeTcpShutdownOutput)(JNIEnv*, jobject, jlong handle) {
    if (handle > 0) shutdown(static_cast<SOCKET>(handle), SD_SEND);
}

extern "C" JNIEXPORT void JNICALL JNI_METHOD(nativeTcpClose)(JNIEnv*, jobject, jlong handle) {
    if (handle > 0) closesocket(static_cast<SOCKET>(handle));
}

extern "C" JNIEXPORT jbyteArray JNICALL JNI_METHOD(nativeUdpExchange)(
    JNIEnv* env, jobject, jbyteArray dstIpArr, jint port,
    jbyteArray queryArr, jint ifIndex, jbyteArray localIpArr, jint timeoutMs) {
    ensure_wsa();
    if (!dstIpArr || env->GetArrayLength(dstIpArr) != 4 || !queryArr) return nullptr;
    uint8_t dstBytes[4]{};
    env->GetByteArrayRegion(dstIpArr, 0, 4, reinterpret_cast<jbyte*>(dstBytes));
    jsize qLen = env->GetArrayLength(queryArr);
    if (qLen <= 0 || qLen > 4096) return nullptr;
    std::vector<char> qBuf(static_cast<size_t>(qLen));
    env->GetByteArrayRegion(queryArr, 0, qLen, reinterpret_cast<jbyte*>(qBuf.data()));

    SOCKET s = socket(AF_INET, SOCK_DGRAM, IPPROTO_UDP);
    if (s == INVALID_SOCKET) return nullptr;

    if (ifIndex > 0) {
        DWORD opt = htonl(static_cast<DWORD>(ifIndex));
        setsockopt(s, IPPROTO_IP, IP_UNICAST_IF, reinterpret_cast<const char*>(&opt), sizeof(opt));
    }
    if (localIpArr && env->GetArrayLength(localIpArr) == 4) {
        uint8_t locBytes[4]{};
        env->GetByteArrayRegion(localIpArr, 0, 4, reinterpret_cast<jbyte*>(locBytes));
        sockaddr_in loc{};
        loc.sin_family = AF_INET;
        std::memcpy(&loc.sin_addr, locBytes, 4);
        loc.sin_port = 0;
        bind(s, reinterpret_cast<sockaddr*>(&loc), sizeof(loc));
    }

    DWORD rcvTimeout = static_cast<DWORD>(std::max(300, std::min(15000, static_cast<int>(timeoutMs))));
    setsockopt(s, SOL_SOCKET, SO_RCVTIMEO, reinterpret_cast<const char*>(&rcvTimeout), sizeof(rcvTimeout));

    sockaddr_in dst{};
    dst.sin_family = AF_INET;
    std::memcpy(&dst.sin_addr, dstBytes, 4);
    dst.sin_port = htons(static_cast<u_short>(port));

    jbyteArray result = nullptr;
    if (sendto(s, qBuf.data(), qLen, 0, reinterpret_cast<sockaddr*>(&dst), sizeof(dst)) == qLen) {
        std::vector<char> resp(4096);
        sockaddr_in from{};
        int fromLen = sizeof(from);
        int n = recvfrom(s, resp.data(), static_cast<int>(resp.size()), 0,
                         reinterpret_cast<sockaddr*>(&from), &fromLen);
        if (n > 0) {
            result = env->NewByteArray(n);
            if (result) {
                env->SetByteArrayRegion(result, 0, n, reinterpret_cast<const jbyte*>(resp.data()));
            }
        }
    }
    closesocket(s);
    return result;
}

extern "C" JNIEXPORT jlong JNICALL JNI_METHOD(nativeUdpOpen)(
    JNIEnv* env, jobject, jint ifIndex, jbyteArray localIpArr) {
    ensure_wsa();
    SOCKET s = socket(AF_INET, SOCK_DGRAM, IPPROTO_UDP);
    if (s == INVALID_SOCKET) return -1;
    if (ifIndex > 0) {
        DWORD opt = htonl(static_cast<DWORD>(ifIndex));
        setsockopt(s, IPPROTO_IP, IP_UNICAST_IF, reinterpret_cast<const char*>(&opt), sizeof(opt));
    }
    if (localIpArr && env->GetArrayLength(localIpArr) == 4) {
        uint8_t locBytes[4]{};
        env->GetByteArrayRegion(localIpArr, 0, 4, reinterpret_cast<jbyte*>(locBytes));
        sockaddr_in loc{};
        loc.sin_family = AF_INET;
        std::memcpy(&loc.sin_addr, locBytes, 4);
        loc.sin_port = 0;
        bind(s, reinterpret_cast<sockaddr*>(&loc), sizeof(loc));
    }
    return static_cast<jlong>(s);
}

extern "C" JNIEXPORT jboolean JNICALL JNI_METHOD(nativeUdpSend)(
    JNIEnv* env, jobject, jlong handle, jbyteArray dstIpArr, jint port, jbyteArray dataArr, jint length) {
    if (handle <= 0 || !dstIpArr || env->GetArrayLength(dstIpArr) != 4 || !dataArr || length < 0) {
        return JNI_FALSE;
    }
    SOCKET s = static_cast<SOCKET>(handle);
    uint8_t dstBytes[4]{};
    env->GetByteArrayRegion(dstIpArr, 0, 4, reinterpret_cast<jbyte*>(dstBytes));
    std::vector<char> buf(static_cast<size_t>(length));
    if (length > 0) env->GetByteArrayRegion(dataArr, 0, length, reinterpret_cast<jbyte*>(buf.data()));
    sockaddr_in dst{};
    dst.sin_family = AF_INET;
    std::memcpy(&dst.sin_addr, dstBytes, 4);
    dst.sin_port = htons(static_cast<u_short>(port));
    int sent = sendto(s, buf.data(), length, 0, reinterpret_cast<sockaddr*>(&dst), sizeof(dst));
    return (sent == length) ? JNI_TRUE : JNI_FALSE;
}

extern "C" JNIEXPORT jbyteArray JNICALL JNI_METHOD(nativeUdpRecv)(
    JNIEnv* env, jobject, jlong handle, jint timeoutMs) {
    if (handle <= 0) return nullptr;
    SOCKET s = static_cast<SOCKET>(handle);
    DWORD rcvTimeout = static_cast<DWORD>(std::max(100, std::min(60000, static_cast<int>(timeoutMs))));
    setsockopt(s, SOL_SOCKET, SO_RCVTIMEO, reinterpret_cast<const char*>(&rcvTimeout), sizeof(rcvTimeout));
    std::vector<char> buf(6 + 65535);
    sockaddr_in from{};
    int fromLen = sizeof(from);
    int n = recvfrom(s, buf.data() + 6, 65535, 0, reinterpret_cast<sockaddr*>(&from), &fromLen);
    if (n <= 0) return nullptr;
    // Pack 4-byte IPv4 + 2-byte big-endian port header before payload
    std::memcpy(buf.data(), &from.sin_addr, 4);
    uint16_t netPort = from.sin_port;
    std::memcpy(buf.data() + 4, &netPort, 2);
    jbyteArray out = env->NewByteArray(6 + n);
    if (out) {
        env->SetByteArrayRegion(out, 0, 6 + n, reinterpret_cast<const jbyte*>(buf.data()));
    }
    return out;
}

extern "C" JNIEXPORT void JNICALL JNI_METHOD(nativeUdpClose)(JNIEnv*, jobject, jlong handle) {
    if (handle > 0) closesocket(static_cast<SOCKET>(handle));
}
