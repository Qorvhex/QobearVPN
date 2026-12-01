![QobearVPN Banner](docs/banner.jpg)

# QobearVPN

<p align="center">
  <strong>Android OpenVPN 3 client with native DPI bypass, mixed SOCKS5/HTTP proxy mode, AdBlock, TunnelBear, Proton VPN, and custom profile management</strong>
</p>

<p align="center">
  <a href="README.md">نسخه فارسی</a> ·
  <a href="https://t.me/Qorvhex_Channel">Telegram (@Qorvhex_Channel)</a> ·
  <a href="LICENSE">Apache 2.0 License</a>
</p>

---

> [!TIP]
> **Need a TunnelBear or Proton VPN Account?**
> The app launches directly to the main Connect screen without an onboarding wall. Inside **Settings**, both **TunnelBear** and **Proton VPN** account dialogs include live credential verification and step-by-step setup guides.

---

## Features

### 🚀 Native OpenVPN 3 Core, Proxy Mode & Anti-Censorship
- **Full OpenVPN 3 Engine (`libovpn3.so`)**: Native C++ core integrated with Android `VpnService` via JNI for responsive, low-overhead tunneling.
- **Mixed Local Proxy Mode (`SOCKS5 + HTTP`)**: Switch between **VPN** and **Proxy** mode in Settings (default `127.0.0.1:10808`, customizable port) serving simultaneous SOCKS5 and HTTP/HTTPS CONNECT on one port.
- **AdBlock Filtering**: Optional toggle enforcing AdGuard DNS in VPN mode and domain/subdomain filtering inside the local proxy.
- **Split-Bypass Local TCP Relay (DPI Bypass)**: Optional client-side TCP segmentation and TLS ClientHello timing relay (`SplitBypassRelay`) designed to circumvent strict deep-packet inspection (configurable in Settings).
- **DNS & IPv6 Leak Protection**: Custom resolver selection (`Cloudflare`, `Quad9`, `AdGuard`, server-pushed DNS, or custom IPv4) and IPv6 capture while active.

### 🌍 Server Discovery, Fake-Ping Detection & Custom Profiles
- **47 TunnelBear + 118 Proton VPN Free (TCP) Profiles**: Pre-packaged out of the box with strict per-provider credential isolation.
- **Fake-Ping Detection**: Eliminates spoofed TCP SYN-ACK / TLS-Alert pings by requiring full TLS / `tls-crypt` OpenVPN control-channel handshakes; fake-ping nodes are marked unreachable.
- **Batch `.ovpn` / `.zip` Import & Batch Delete**: Multi-file / `.zip` import with X.509 validation, weak cipher rejection, plus multi-select batch deletion for custom servers.
- **Remembered Category Filters & Selectable Fastest Server**: Filter by **All**, **Favorites**, **TunnelBear**, **Proton**, or **Custom** (persisted across visits), sort/filter by **Reachable** and **Fastest**, and select **Fastest Server (Auto)** to probe fresh latencies on every connect.

### 🔀 Geo-Bypass & Per-App Split Tunneling
- **Regional Route Exclusions**: Direct domestic routing for **Iran (IR)**, **China (CN)**, and **Russia (RU)** (1,200 verified IPv4 CIDRs per region) alongside **100% Global Tunnel** mode.
- **Per-App Split Tunneling**: Supports `All Apps`, `Allow Only` (whitelist), and `Bypass Selected` (blacklist), including system app visibility toggle and one-tap **Save & Reconnect**.
- **Dedicated LAN Bypass**: Independent Settings toggle for local network subnet bypass.

### 🔐 Security, Persistence & UI
- **Hardware-Backed Vault (`AndroidKeyStore AES-256-GCM`)**: Encrypts TunnelBear accounts and saved custom server credentials (`QobearVault`). Strict isolation guarantees TunnelBear credentials are never sent to third-party servers.
- **Seamless Network-Switch Auto-Reconnect**: Automatically re-establishes the tunnel when switching between Wi-Fi and mobile data.
- **System Integration**: Android Quick Settings Tile (`QobearTileService`), in-app battery optimization exemption request, and real-time OpenVPN engine log viewer.
- **Bilingual Nothing OS-Inspired UI**: Full Dark/Light themes with Dot-Matrix & Space Mono display typography alongside English and RTL Persian (`Vazirmatn`).

---

## Quick Start

1. **Add Credentials or Import Profiles**: Enter TunnelBear or Proton VPN OpenVPN credentials in Settings (verified live against servers, with step-by-step guides) or import custom `.ovpn` / `.zip` configs in Servers.
2. **Choose VPN or Proxy Mode**: Select system-wide **VPN** or local **Proxy (`127.0.0.1:10808` SOCKS5 + HTTP)** and optionally toggle **AdBlock** in Settings.
3. **Connect & Monitor**: Tap the dial on the Home screen, verify live exit IP and speeds, or choose **Fastest Server (Auto)** from the Servers list.

---

## Building from Source

Native C++ dependencies (`OpenVPN 3`, `Asio`, `mbedTLS`, `LZ4`, `LZO`, `fmt`) are pinned in [`third_party/openvpn3/source-lock.json`](third_party/openvpn3/source-lock.json).

```bash
# 1. Fetch pinned native C++ dependencies
python scripts/fetch_openvpn_deps.py

# 2. Run JVM unit tests & build APKs
./gradlew testDebugUnitTest assembleDebug
./gradlew assembleRelease
```

GitHub Actions builds and signs three separate APK artifacts (`arm64-v8a`, `armeabi-v7a`, and `universal`) via `.pk8` / `.x509.pem` signing secrets (`QOBEAR_PK8_BASE64`, `QOBEAR_X509_BASE64`).

---

## Privacy & License

All credentials and routing profiles stay on-device encrypted under `AndroidKeyStore`. No telemetry or third-party tracking SDKs are included.

Licensed under the [Apache License 2.0](LICENSE).
Official Telegram Channel: [@Qorvhex_Channel](https://t.me/Qorvhex_Channel)
