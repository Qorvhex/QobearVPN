using QobearVPN.Core.Models;

namespace QobearVPN.Core.Localization;

public sealed class QobearStrings
{
    public bool Fa { get; }

    public QobearStrings(bool fa)
    {
        Fa = fa;
    }

    public static QobearStrings Of(AppLanguage lang) => new(lang == AppLanguage.Fa);

    public string AppTitle => "QOBEAR";
    public string TelegramHandle => "@Qorvhex_Channel";

    // Navigation (Desktop Sidebar)
    public string NavConnect => Fa ? "اتصال" : "Connect";
    public string NavServers => Fa ? "سرورها" : "Servers";
    public string NavSplit => Fa ? "اسپلیت تانل" : "Split Tunnel";
    public string NavSettings => Fa ? "تنظیمات" : "Settings";
    public string NavLogs => Fa ? "گزارش زنده" : "Engine Logs";

    // Onboarding
    public string OnboardWelcomeTitle => Fa ? "به QobearVPN ویندوز خوش آمدید" : "Welcome to QobearVPN for Windows";
    public string OnboardWelcomeSub => Fa
        ? "کلاینت بومی OpenVPN 3 و Wintun برای ویندوز با هسته ضدسانسور، برای TunnelBear، Proton VPN و سرورهای شخصی"
        : "Native Windows OpenVPN 3 & Wintun client for TunnelBear, Proton VPN, and custom profiles with DPI bypass.";
    public string ChooseBypassTitle => Fa ? "منطقه بایپس را انتخاب کنید" : "Choose Geo-Bypass Region";
    public string ChooseBypassSub => Fa
        ? "آی‌پی‌های داخلی کشور انتخاب‌شده بدون فیلترشکن مستقیم عبور می‌کنند و ترافیک بین‌الملل از VPN می‌گذرد."
        : "Domestic IP blocks route directly while international traffic goes through VPN.";
    public string Next => Fa ? "ادامه و ورود به برنامه" : "Continue to Dashboard";
    public string Back => Fa ? "بازگشت" : "Back";

    // Accounts
    public string EnterCredentialsTitle => Fa ? "اطلاعات اکانت TunnelBear" : "TunnelBear Credentials";
    public string UsernameLabel => Fa ? "نام کاربری / ایمیل TunnelBear" : "TunnelBear Email / Username";
    public string PasswordLabel => Fa ? "رمز عبور" : "Password";
    public string EnterProtonCredentialsTitle => Fa ? "اطلاعات OpenVPN پروتون" : "Proton OpenVPN Credentials";
    public string ProtonUsernameLabel => Fa ? "نام کاربری OpenVPN / IKEv2 پروتون" : "Proton OpenVPN / IKEv2 Username";
    public string ProtonPasswordLabel => Fa ? "رمز عبور OpenVPN / IKEv2 پروتون" : "Proton OpenVPN / IKEv2 Password";
    public string VerifyingAccount => Fa ? "در حال بررسی واقعی اکانت..." : "Verifying credentials...";
    public string AccountVerifyInvalid => Fa
        ? "نام کاربری یا رمز عبور اشتباه است و توسط سرور رد شد."
        : "Invalid username or password (rejected by server).";
    public string AccountVerifyNetworkErr(string reason) => Fa
        ? $"ارتباط با سرور برای بررسی اکانت برقرار نشد ({reason}). اینترنت یا گزینه DPI Bypass را بررسی کنید."
        : $"Could not reach server to verify account ({reason}). Check connection or DPI Bypass.";
    public string SaveWithoutVerify => Fa ? "ثبت بدون تایید آنلاین" : "Save Unverified";
    public string VerifyAndSave => Fa ? "بررسی و ثبت" : "Verify & Save";
    public string SaveAccount => Fa ? "ذخیره اکانت" : "Save Account";
    public string AccountWrongCredentials => Fa ? "نام کاربری یا رمز عبور اشتباه است." : "Incorrect username or password.";
    public string AccountVerifiedBadge => Fa ? "تایید شده" : "Verified";

    // Bypass regions
    public string RegionTitle(BypassRegion r) => r switch
    {
        BypassRegion.Iran => Fa ? "بایپس ایران" : "Bypass Iran",
        BypassRegion.China => Fa ? "بایپس چین" : "Bypass China",
        BypassRegion.Russia => Fa ? "بایپس روسیه" : "Bypass Russia",
        _ => Fa ? "حالت جهانی" : "Global Tunnel",
    };

    public string RegionDesc(BypassRegion r) => r switch
    {
        BypassRegion.Iran => Fa ? "عبور مستقیم آی‌پی‌های ایران و سایت‌های داخلی" : "Direct IR domestic routes",
        BypassRegion.China => Fa ? "عبور مستقیم آی‌پی‌های چین" : "Direct CN domestic routes",
        BypassRegion.Russia => Fa ? "عبور مستقیم آی‌پی‌های روسیه" : "Direct RU domestic routes",
        _ => Fa ? "تونل کامل ۱۰۰٪ تمام ترافیک بدون بایپس کشوری" : "100% tunneled traffic without country bypass",
    };

    // Home / Connect Dashboard
    public string TapToConnect => Fa ? "برای اتصال کلیک کنید" : "CLICK TO CONNECT";
    public string TapToCancel => Fa ? "در حال اتصال... (کلیک برای لغو)" : "CONNECTING... (CLICK TO CANCEL)";
    public string TapToDisconnect => Fa ? "متصل و ایمن" : "PROTECTED";
    public string Disconnecting => Fa ? "در حال قطع اتصال..." : "DISCONNECTING...";
    public string VerifyingTunnel => Fa ? "در حال تایید عبور ترافیک..." : "VERIFYING TUNNEL...";
    public string ActiveServer => Fa ? "سرور انتخابی" : "ACTIVE NODE";
    public string ChangeServer => Fa ? "انتخاب سرور" : "Servers";
    public string TapToPing => Fa ? "پینگ" : "Ping";
    public string DownloadLabel => Fa ? "دانلود" : "DOWN";
    public string UploadLabel => Fa ? "آپلود" : "UP";
    public string TotalTraffic => Fa ? "حجم کل" : "TOTAL";
    public string ExitIpLabel => Fa ? "آی‌پی خروجی" : "EXIT IP";
    public string QuickStatusTitle => Fa ? "پیکربندی فعال شبکه" : "Active Network Profile";

    // Servers
    public string ServersTitle => Fa ? "سرورها" : "Servers";
    public string PingAll => Fa ? "پینگ همه" : "Ping All";
    public string StopPing => Fa ? "توقف پینگ" : "Stop";
    public string AutoConnectCardTitle => Fa ? "سریع‌ترین سرور (خودکار)" : "Fastest Server (Auto)";
    public string AutoConnectCardSub => Fa
        ? "در هر اتصال از سرورها پینگ واقعی می‌گیرد و از بین ۵ سرور اولی که پاسخ دهند، سریع‌ترین را متصل می‌کند"
        : "Probes servers on connect, stops once 5 respond, and connects to the fastest node";
    public string AutoFastestActiveBadge => Fa ? "انتخاب‌شده · پینگ خودکار هنگام اتصال" : "Selected · Probes on every connect";
    public string SearchServersHint => Fa ? "جستجوی کشور، نام سرور یا کد ISO..." : "Search country, node, or ISO...";
    public string FilterAll => Fa ? "همه" : "All";
    public string FilterFav => Fa ? "برگزیده‌ها" : "Favorites";
    public string FilterTunnelBear => Fa ? "تانل‌بر" : "TunnelBear";
    public string FilterProton => Fa ? "پروتون" : "Proton";
    public string FilterCustom => Fa ? "شخصی" : "Custom";
    public string FilterReachable => Fa ? "فقط سالم‌ها" : "Reachable";
    public string SortPing => Fa ? "مرتب‌سازی پینگ" : "Sort Fastest";
    public string PingSingleHint => Fa ? "پینگ تکی" : "Ping";
    public string DeleteCustomHint => Fa ? "حذف سرور" : "Delete";
    public string BatchSelectAction => Fa ? "انتخاب دسته‌ای" : "Batch Select";
    public string BatchSelectAll => Fa ? "انتخاب همه" : "Select All";
    public string BatchDeleteAction => Fa ? "حذف انتخابی‌ها" : "Delete Selected";
    public string ImportOvpn => Fa ? "افزودن .ovpn / .zip" : "Import .ovpn / .zip";
    public string DragDropHint => Fa ? "فایل‌های .ovpn یا .zip را این‌جا رها کنید" : "Drop .ovpn or .zip files anywhere to import";
    public string NotTested => Fa ? "تست نشده" : "Untested";
    public string BlockedOrTimeout => Fa ? "بدون پاسخ" : "Unreachable";
    public string FakePingBlocked => Fa ? "پینگ فیک / مسدود" : "Fake Ping · Blocked";
    public string ControlAuthUnprobeable => Fa ? "پروفایل رمزدار (تست بومی)" : "Auth Key Profile";
    public string ProbingNow => Fa ? "در حال پینگ..." : "Probing...";
    public string SelectedText => Fa ? "انتخاب‌شده" : "Selected";

    // Split Tunneling
    public string SplitTitle => Fa ? "اسپلیت تانلینگ ویندوز" : "Windows Split Tunneling";
    public string SplitAll => Fa ? "همه ترافیک" : "All Traffic";
    public string SplitInclude => Fa ? "فقط انتخابی‌ها" : "Allow Only";
    public string SplitExclude => Fa ? "بایپس انتخابی‌ها" : "Bypass Selected";
    public string SplitSave => Fa ? "ذخیره قوانین" : "Save Rules";
    public string SplitSaveReconnect => Fa ? "ذخیره و اتصال مجدد" : "Save & Reconnect";

    // Settings
    public string SettingsTitle => Fa ? "تنظیمات" : "Settings";
    public string SectionAccount => Fa ? "حساب کاربری TunnelBear" : "TunnelBear Account";
    public string SectionProtonAccount => Fa ? "حساب OpenVPN پروتون (Proton VPN)" : "Proton VPN OpenVPN Account";
    public string AddAccount => Fa ? "افزودن اکانت تانل‌بر" : "Add TunnelBear Account";
    public string AddProtonAccount => Fa ? "افزودن اکانت پروتون" : "Add Proton Account";
    public string SectionNetwork => Fa ? "شبکه، حالت اتصال و ضدسانسور" : "Network, Mode & Bypass";
    public string SectionWindows => Fa ? "یکپارچه‌سازی و سرویس ویندوز" : "Windows Integration & Service";
    public string ConnectionModeLabel => Fa ? "حالت اتصال" : "Connection Mode";
    public string ModeVpnLabel => Fa ? "VPN (تمام ویندوز · Wintun)" : "VPN (System-Wide · Wintun)";
    public string ModeProxyLabel => Fa ? "پروکسی (SOCKS5 + HTTP)" : "Proxy (SOCKS5 + HTTP)";
    public string ProxyPortLabel => Fa ? "پورت پروکسی محلی" : "Local Proxy Port";
    public string ProxyEndpointHint(int port) => Fa
        ? $"آدرس محلی: 127.0.0.1:{port} (پشتیبانی هم‌زمان از SOCKS5 و HTTP)"
        : $"Endpoint: 127.0.0.1:{port} (Simultaneous SOCKS5 & HTTP)";
    public string ProxyActiveBadge => Fa ? "پروکسی محلی فعال" : "Local Proxy Active";
    public string AdBlockLabel => Fa ? "مسدودساز تبلیغات (AdBlock)" : "AdBlock Filtering";
    public string AdBlockSub => Fa
        ? "مسدودسازی تبلیغات و ردیاب‌ها (AdGuard DNS در VPN و فیلتر دامنه در پروکسی)"
        : "Blocks ad & tracker domains (AdGuard DNS in VPN mode, domain filter in Proxy mode)";
    public string DnsLabel => Fa ? "سرویس‌دهنده DNS" : "DNS Resolver";
    public string LanBypassLabel => Fa ? "بایپس شبکه محلی (LAN)" : "Bypass Local Network (LAN)";
    public string AutoReconnectLabel => Fa ? "اتصال خودکار هنگام تغییر شبکه (Wi-Fi/Ethernet)" : "Auto-Reconnect on Network Switch";
    public string DpiBypassLabel => Fa ? "ضدسانسور قوی (DPI Bypass)" : "DPI Anti-Censorship (Strong Bypass)";
    public string DpiBypassSub => Fa ? "در صورت فیلتر یا وصل‌نشدن مستقیم سرور فعال کنید" : "Enable if normal connection is blocked by DPI";
    public string VpnConnectedLockedHint => Fa
        ? "برای تغییر حالت اتصال، پورت پروکسی، بایپس، DNS، LAN و ضدسانسور DPI ابتدا اتصال را قطع کنید."
        : "Disconnect first to modify Connection Mode, Proxy Port, Bypass, DNS, LAN, or DPI settings.";
    public string SectionAppearance => Fa ? "ظاهر و زبان" : "Appearance & Language";
    public string ThemeLabel => Fa ? "تم برنامه" : "Theme";
    public string LanguageLabel => Fa ? "زبان رابط" : "Language";
    public string ViewLogs => Fa ? "مشاهده گزارش زنده هسته (Logs)" : "Live Engine Logs";
    public string ClearLogs => Fa ? "پاک کردن" : "Clear";

    // Windows Guides
    public string TbGuideButton => Fa ? "آموزش ساخت اکانت و دریافت یوزر/پس TunnelBear" : "Step-by-Step TunnelBear Account Guide";
    public string ProtonGuideButton => Fa ? "آموزش دریافت یوزر/پس OpenVPN پروتون" : "Step-by-Step Proton OpenVPN Guide";
    public string TbGuideTitle => Fa ? "آموزش صفر تا صد اکانت TunnelBear" : "TunnelBear Account & OpenVPN Guide";
    public string ProtonGuideTitle => Fa ? "آموزش صفر تا صد اکانت Proton VPN" : "Proton VPN Account & OpenVPN Guide";
    public string OpenTunnelBearWeb => Fa ? "باز کردن سایت TunnelBear" : "Open TunnelBear Sign-Up";
    public string OpenProtonDashboard => Fa ? "باز کردن داشبورد Proton VPN" : "Open account.protonvpn.com";

    public IReadOnlyList<(string Title, string Body)> TbGuideSteps => Fa
        ? new[]
        {
            ("۱. ساخت اکانت رسمی", "وارد سایت tunnelbear.com/account/signup شوید و با یک ایمیل معتبر و رمز عبور ثبت‌نام کنید. (اگر با گوگل یا اپل وارد شده‌اید، از بخش Reset Password یک رمز مستقیم بسازید.)"),
            ("۲. تایید ایمیل", "به صندوق ایمیل خود بروید و روی لینک تایید ارسال‌شده از طرف TunnelBear کلیک کنید تا حساب شما فعال شود."),
            ("۳. نکته مهم درباره احراز هویت دومرحله‌ای (2FA)", "برای اتصال OpenVPN در ویندوز، احراز هویت دومرحله‌ای نباید مانع ورود دستی شود."),
            ("۴. یوزرنیم و پسوورد OpenVPN", "نام کاربری OpenVPN همان آدرس ایمیل ثبت‌نامی شما و رمز عبور همان رمز عبور اصلی اکانت TunnelBear است."),
            ("۵. ثبت و بررسی", "ایمیل و رمز را وارد کرده و دکمه «بررسی و ثبت» را بزنید تا اتصال مستقیم یا با DPI Bypass تست شود.")
        }
        : new[]
        {
            ("1. Create an Official Account", "Sign up at tunnelbear.com/account/signup using a valid email and password (or set a direct password via Reset Password)."),
            ("2. Verify Your Email", "Click the verification link sent to your inbox to activate your account."),
            ("3. Two-Factor Authentication", "Manual OpenVPN login does not prompt for 2FA codes."),
            ("4. Your OpenVPN Credentials", "Your OpenVPN username is your TunnelBear email address, and the password is your TunnelBear password."),
            ("5. Verify & Save", "Enter your credentials and click Verify & Save.")
        };

    public IReadOnlyList<(string Title, string Body)> ProtonGuideSteps => Fa
        ? new[]
        {
            ("۱. ساخت اکانت رایگان پروتون", "به account.protonvpn.com یا protonvpn.com/free-vpn بروید و حساب رایگان بسازید."),
            ("۲. ورود به داشبورد وب پروتون", "با ایمیل و رمز اصلی وارد شوید. (توجه: رمز ورود به سایت برای OpenVPN کار نمی‌کند!)"),
            ("۳. بخش OpenVPN / IKEv2", "در منوی داشبورد به بخش Account بروید و به پایین اسکرول کنید تا به «OpenVPN / IKEv2 username» برسید."),
            ("۴. کپی یوزرنیم و پسوورد اختصاصی", "یوزرنیم و پسوورد تصادفی تولیدشده در این بخش را کپی کنید. این مشخصات در پلن رایگان هم فعال هستند."),
            ("۵. ثبت در برنامه", "مشخصات کپی‌شده را وارد کنید. برای مسدودسازی تبلیغات می‌توانید از سوییچ AdBlock داخل تنظیمات استفاده کنید.")
        }
        : new[]
        {
            ("1. Create a Free Proton Account", "Sign up at account.protonvpn.com or protonvpn.com/free-vpn."),
            ("2. Sign In to Web Dashboard", "Log in at account.protonvpn.com (note: your website login password does NOT work for OpenVPN)."),
            ("3. Open Account -> OpenVPN / IKEv2", "Go to Account and scroll to the 'OpenVPN / IKEv2 username' section."),
            ("4. Copy Dedicated Credentials", "Reveal and copy the dedicated OpenVPN / IKEv2 Username and Password."),
            ("5. Verify & Save", "Paste them above and click Verify & Save.")
        };

    // Custom Auth
    public string CustomAuthTitle => Fa ? "احراز هویت سرور شخصی" : "Server Authentication";
    public string CustomAuthSub => Fa
        ? "این سرور برای اتصال به نام کاربری و رمز عبور نیاز دارد."
        : "Enter the username and password required by this server.";
    public string CustomUsernameLabel => Fa ? "نام کاربری" : "Username";
    public string SavePasswordLabel => Fa ? "ذخیره امن رمز عبور (Windows DPAPI)" : "Save password securely (Windows DPAPI)";
    public string ConnectAction => Fa ? "اتصال" : "Connect";
    public string SaveAction => Fa ? "ذخیره" : "Save";
    public string CancelAction => Fa ? "انصراف" : "Cancel";

    // Storage Recovery
    public string StorageErrorTitle => Fa ? "خطای بازگشایی حافظه امن" : "Secure Storage Unavailable";
    public string StorageErrorSub => Fa
        ? "کلید رمزنگاری DPAPI ویندوز باز نشد. برای ادامه، حافظه امن را بازنشانی کنید."
        : "The DPAPI encrypted vault could not be opened. Reset secure storage to continue.";
    public string ResetVaultAction => Fa ? "بازنشانی حافظه امن" : "Reset Secure Storage";

    public string BannerText(string? code)
    {
        if (string.IsNullOrWhiteSpace(code)) return string.Empty;
        if (code.StartsWith("IMPORTED:", StringComparison.Ordinal))
        {
            var n = code["IMPORTED:".Length..];
            return Fa ? $"{n} پروفایل با موفقیت اضافه شد." : $"{n} profile(s) imported.";
        }
        if (code.StartsWith("IMPORT_DUPLICATE:", StringComparison.Ordinal))
            return Fa ? "این پروفایل قبلاً در لیست وجود دارد." : "Profile already exists.";
        if (code.StartsWith("IMPORT_ERROR:", StringComparison.Ordinal))
        {
            var err = code["IMPORT_ERROR:".Length..];
            return Fa ? $"خطا در خواندن فایل: {err}" : $"Import failed: {err}";
        }
        if (code.StartsWith("DELETED_CUSTOM:", StringComparison.Ordinal))
        {
            var n = code["DELETED_CUSTOM:".Length..];
            return Fa ? $"{n} سرور شخصی با موفقیت حذف شد." : $"{n} custom profile(s) deleted.";
        }
        return code switch
        {
            "ACCOUNT_SAVED" => Fa ? "اکانت با موفقیت ذخیره شد." : "Account saved.",
            "ACCOUNT_VERIFIED" => Fa ? "اکانت توسط سرور تایید و با موفقیت ثبت شد." : "Account verified and saved.",
            "ACCOUNT_SAVED_UNVERIFIED" => Fa ? "اکانت بدون بررسی آنلاین ذخیره شد." : "Account saved (unverified).",
            "SPLIT_SAVED" => Fa ? "تنظیمات اسپلیت تانلینگ ذخیره شد." : "Split tunnel settings saved.",
            "SPLIT_SAVED_RECONNECTED" => Fa ? "تنظیمات ذخیره شد و اتصال با قوانین جدید برقرار گردید." : "Saved and reconnecting with new split rules.",
            "COPIED" => Fa ? "گزارش اتصال در کلیپ‌بورد کپی شد." : "Logs copied to clipboard.",
            "AUTO_PROBE_FAILED" => Fa ? "هیچ سروری به تست پینگ پاسخ نداد. حالت بایپس یا شبکه را بررسی کنید." : "No server responded to probe. Check network or bypass mode.",
            "SAVE_FAILED" => Fa ? "ذخیره اطلاعات در حافظه امن ناموفق بود." : "Failed to save in secure vault.",
            "NO_PROFILES" => Fa ? "هیچ پروفایل سروری یافت نشد." : "No server profiles available.",
            "NETWORK_RESET_OK" => Fa ? "پروکسی، مسیرها و کش DNS ویندوز با موفقیت بازنشانی شدند." : "Windows proxy, routes, and DNS cache reset.",
            "SERVICE_INSTALLED" => Fa ? "سرویس پس‌زمینه QobearVPN با موفقیت نصب و فعال شد." : "QobearVPN Windows Service installed and started.",
            "SERVICE_INSTALL_FAILED" => Fa ? "نصب سرویس انجام نشد (نیاز به تایید UAC)." : "Service installation failed or UAC cancelled.",
            _ => ErrorMessage(code) is { Length: > 0 } err ? err : code,
        };
    }

    public string ErrorMessage(string? code) => code switch
    {
        null => string.Empty,
        "AUTH_FAILED" => Fa ? "نام کاربری یا رمز عبور TunnelBear نادرست است." : "TunnelBear authentication failed.",
        "PROTON_AUTH_FAILED" => Fa ? "نام کاربری یا رمز عبور OpenVPN پروتون نادرست است." : "Proton VPN OpenVPN authentication failed.",
        "CUSTOM_AUTH_FAILED" => Fa ? "نام کاربری یا رمز عبور سرور شخصی نادرست است." : "Custom server authentication failed.",
        "ACCOUNT_REQUIRED" => Fa ? "لطفاً ابتدا نام کاربری و رمز عبور TunnelBear را در تنظیمات وارد کنید." : "Please configure your TunnelBear credentials in Settings first.",
        "PROTON_ACCOUNT_REQUIRED" => Fa ? "لطفاً ابتدا نام کاربری و رمز عبور OpenVPN پروتون را در تنظیمات وارد کنید." : "Please configure your Proton VPN OpenVPN credentials in Settings first.",
        "PROXY_BIND_FAILED" => Fa ? "راه‌اندازی پورت پروکسی محلی ناموفق بود. پورت دیگری انتخاب کنید." : "Failed binding local proxy port. Choose another port.",
        "CONNECT_DEADLINE" or "CONNECTION_TIMEOUT" => Fa
            ? "زمان اتصال به پایان رسید. ابتدا پینگ بگیرید یا سرور دیگری انتخاب کنید."
            : "Connection timed out. Ping servers or switch to another node.",
        "NO_DATA" => Fa
            ? "تونل برقرار شد اما دیتای اینترنت عبور نکرد (DPI). گزینه DPI Bypass را روشن کنید یا سرور دیگری تست کنید."
            : "Tunnel opened but traffic was blocked. Enable DPI Bypass or try another server.",
        "CORE_UNAVAILABLE" => Fa ? "فایل بومی QobearCore.dll یا wintun.dll بارگذاری نشد." : "Native QobearCore.dll or wintun.dll unavailable.",
        "ELEVATION_REQUIRED" => Fa
            ? "برای ایجاد آداپتور Wintun، سرویس ویندوز نصب نیست یا تایید دسترسی Administrator (UAC) رد شد."
            : "Service unavailable and Administrator elevation (UAC) was declined for Wintun.",
        "SERVICE_TIMEOUT" => Fa ? "سرویس پس‌زمینه پاسخ نداد. دوباره تلاش کنید." : "Background service did not respond in time.",
        _ => Fa ? $"خطای اتصال ({code})" : $"Connection error ({code})",
    };
}
