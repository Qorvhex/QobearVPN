package com.qorvhex.qobearvpn.ui.theme

import com.qorvhex.qobearvpn.model.AppLanguage
import com.qorvhex.qobearvpn.model.BypassRegion

class QobearStrings(val fa: Boolean) {
    val appTitle = "QOBEAR"
    val telegramHandle = "@Qorvhex_Channel"

    // Navigation
    val navConnect = if (fa) "اتصال" else "Connect"
    val navServers = if (fa) "سرورها" else "Servers"
    val navSplit = if (fa) "اسپلیت" else "Split"
    val navSettings = if (fa) "تنظیمات" else "Settings"

    // Onboarding
    val onboardWelcomeTitle = if (fa) "به QobearVPN خوش آمدید" else "Welcome to QobearVPN"
    val onboardWelcomeSub = if (fa) {
        "کلاینت اختصاصی OpenVPN 3 با هسته ضدسانسور برای TunnelBear، Proton VPN و سرورهای شخصی"
    } else {
        "Purpose-built OpenVPN 3 client for TunnelBear, Proton VPN, and custom profiles with DPI bypass."
    }
    val chooseBypassTitle = if (fa) "منطقه بایپس را انتخاب کنید" else "Choose Geo-Bypass Region"
    val chooseBypassSub = if (fa) {
        "آی‌پی‌های داخلی کشور انتخاب‌شده بدون فیلترشکن مستقیم عبور می‌کنند و ترافیک بین‌الملل از VPN می‌گذرد."
    } else {
        "Domestic IP blocks route directly while international traffic goes through VPN."
    }
    val next = if (fa) "ادامه" else "Continue"
    val back = if (fa) "بازگشت" else "Back"
    val enterCredentialsTitle = if (fa) "اطلاعات اکانت TunnelBear" else "TunnelBear Credentials"
    val enterCredentialsSub = if (fa) {
        "نام کاربری (ایمیل) و رمز عبور تانل‌بر خود را وارد کنید یا برای استفاده از سرورهای شخصی این مرحله را رد کنید."
    } else {
        "Enter your TunnelBear email and password, or skip to use custom profiles directly."
    }
    val usernameLabel = if (fa) "نام کاربری / ایمیل TunnelBear" else "TunnelBear Email / Username"
    val passwordLabel = if (fa) "رمز عبور" else "Password"
    val createAccountHint = if (fa) "اکانت ندارید؟ ساخت حساب رایگان TunnelBear" else "Need an account? Sign up at TunnelBear"
    val createAccountAppNote = if (fa) {
        "اگر سایت اجازه ساخت اکانت جدید نداد، مستقیماً از داخل خود برنامه TunnelBear اکانت بسازید:"
    } else {
        "If the website blocks sign-up, create an account directly inside the official TunnelBear app:"
    }
    val openTunnelBearPlay = if (fa) "نصب / باز کردن TunnelBear در گوگل‌پلی" else "Open TunnelBear on Google Play"
    val finishAndEnter = if (fa) "ذخیره و ورود به برنامه" else "Save & Start"
    val skipAndEnter = if (fa) "رد کردن و ورود به برنامه" else "Skip & Enter"
    val credentialValidationError = if (fa) "لطفاً نام کاربری و رمز عبور معتبر وارد کنید." else "Enter a valid username and password."
    val credentialHalfFilledError = if (fa) {
        "برای ثبت حساب تانل‌بر، هر دو فیلد نام کاربری و رمز عبور را کامل کنید یا هر دو را خالی بگذارید."
    } else {
        "Enter both username and password, or leave both blank to skip."
    }

    // Bypass regions
    fun regionTitle(r: BypassRegion): String = when (r) {
        BypassRegion.IRAN -> if (fa) "بایپس ایران" else "Bypass Iran"
        BypassRegion.CHINA -> if (fa) "بایپس چین" else "Bypass China"
        BypassRegion.RUSSIA -> if (fa) "بایپس روسیه" else "Bypass Russia"
        BypassRegion.GLOBAL -> if (fa) "حالت جهانی" else "Global Tunnel"
    }

    fun regionDesc(r: BypassRegion): String = when (r) {
        BypassRegion.IRAN -> if (fa) {
            "عبور مستقیم آی‌پی‌های ایران و سایت‌های داخلی"
        } else {
            "Direct IR domestic routes"
        }
        BypassRegion.CHINA -> if (fa) {
            "عبور مستقیم آی‌پی‌های چین"
        } else {
            "Direct CN domestic routes"
        }
        BypassRegion.RUSSIA -> if (fa) {
            "عبور مستقیم آی‌پی‌های روسیه"
        } else {
            "Direct RU domestic routes"
        }
        BypassRegion.GLOBAL -> if (fa) {
            "تونل کامل ۱۰۰٪ تمام ترافیک بدون بایپس کشوری"
        } else {
            "100% tunneled traffic without country bypass"
        }
    }

    // Home
    val tapToConnect = if (fa) "برای اتصال ضربه بزنید" else "TAP TO CONNECT"
    val tapToCancel = if (fa) "در حال اتصال... (ضربه برای لغو)" else "CONNECTING... (TAP TO CANCEL)"
    val tapToDisconnect = if (fa) "متصل و ایمن" else "PROTECTED"
    val disconnecting = if (fa) "در حال قطع اتصال..." else "DISCONNECTING..."
    val verifyingTunnel = if (fa) "در حال تایید عبور ترافیک..." else "VERIFYING TUNNEL..."
    val activeServer = if (fa) "سرور انتخابی" else "ACTIVE NODE"
    val autoFastest = if (fa) "انتخاب خودکار بهترین" else "Auto Fastest"
    val changeServer = if (fa) "تغییر سرور" else "Switch"
    val bypassModeChip = if (fa) "بایپس" else "Bypass"
    val dpiBypassChip = if (fa) "ضدسانسور DPI" else "DPI Bypass"
    val tapToPing = if (fa) "پینگ" else "Ping"
    val downloadLabel = if (fa) "دانلود" else "DOWN"
    val uploadLabel = if (fa) "آپلود" else "UP"
    val totalTraffic = if (fa) "حجم کل" else "TOTAL"
    val exitIpLabel = if (fa) "آی‌پی خروجی" else "EXIT IP"

    // Servers
    val serversTitle = if (fa) "سرورها" else "Servers"
    val pingAll = if (fa) "پینگ همه" else "Ping All"
    val stopPing = if (fa) "توقف پینگ" else "Stop"
    val autoConnectCardTitle = if (fa) "سریع‌ترین سرور (خودکار)" else "Fastest Server (Auto)"
    val autoConnectCardSub = if (fa) {
        "با انتخاب این گزینه، در هر بار اتصال از سرورها پینگ گرفته و به محض پاسخ ۵ سرور، کم‌تأخیرترین را وصل می‌کند"
    } else {
        "Probes servers on connect, stops once 5 respond, and connects to the fastest of the 5"
    }
    val autoFastestActiveBadge = if (fa) "انتخاب‌شده · پینگ خودکار هنگام اتصال" else "Selected · Probes on every connect"
    val searchServersHint = if (fa) "جستجوی کشور..." else "Search country..."
    val filterAll = if (fa) "همه" else "All"
    val filterFav = if (fa) "برگزیده‌ها" else "Favorites"
    val filterTunnelBear = if (fa) "تانل‌بر" else "TunnelBear"
    val filterProton = if (fa) "پروتون" else "Proton"
    val filterCustom = if (fa) "شخصی" else "Custom"
    val filterReachable = if (fa) "سالم‌ها" else "Reachable"
    val sortPing = if (fa) "سریع‌ترین" else "Fastest"
    val pingSingleHint = if (fa) "پینگ تکی" else "Ping"
    val deleteCustomHint = if (fa) "حذف سرور" else "Delete"
    val batchSelectAction = if (fa) "انتخاب دسته‌ای" else "Select"
    val batchSelectAll = if (fa) "انتخاب همه" else "Select All"
    val batchDeleteAction = if (fa) "حذف انتخابی‌ها" else "Delete Selected"
    val importOvpn = if (fa) "افزودن .ovpn" else "Import .ovpn"
    val notTested = if (fa) "تست نشده" else "Untested"
    val blockedOrTimeout = if (fa) "بدون پاسخ" else "Unreachable"
    val fakePingBlocked = if (fa) "پینگ فیک / مسدود" else "Fake Ping · Blocked"
    val controlAuthUnprobeable = if (fa) "پروفایل رمزدار (تست مستقیم)" else "Auth Key Profile"
    val probingNow = if (fa) "در حال پینگ..." else "Probing..."
    val selectedText = if (fa) "انتخاب‌شده" else "Selected"

    // Split Tunneling
    val splitTitle = if (fa) "اسپلیت تانلینگ" else "Split Tunneling"
    val splitAll = if (fa) "همه برنامه‌ها" else "All Apps"
    val splitInclude = if (fa) "فقط انتخابی‌ها" else "Allow Only"
    val splitExclude = if (fa) "بایپس انتخابی‌ها" else "Bypass Selected"
    val splitAllSub = if (fa) "تمام برنامه‌های گوشی از تانل VPN عبور می‌کنند." else "All apps use the VPN tunnel."
    val splitIncludeSub = if (fa) "تنها برنامه‌های تیک‌خورده از VPN استفاده می‌کنند." else "Only checked apps route through VPN."
    val splitExcludeSub = if (fa) "برنامه‌های تیک‌خورده مستقیم (بدون VPN) متصل می‌شوند." else "Checked apps bypass the VPN directly."
    val searchAppsHint = if (fa) "جستجوی برنامه..." else "Search apps..."
    val showSystemApps = if (fa) "نمایش برنامه‌های سیستمی" else "Show system apps"
    val splitSave = if (fa) "ذخیره تنظیمات" else "Save Settings"
    val splitSaveReconnect = if (fa) "ذخیره و اتصال مجدد" else "Save & Reconnect"

    // Settings
    val settingsTitle = if (fa) "تنظیمات" else "Settings"
    val sectionAccount = if (fa) "حساب کاربری TunnelBear" else "TunnelBear Account"
    val sectionProtonAccount = if (fa) "حساب OpenVPN پروتون (Proton VPN)" else "Proton VPN OpenVPN Account"
    val addAccount = if (fa) "افزودن اکانت" else "Add Account"
    val addProtonAccount = if (fa) "افزودن اکانت پروتون" else "Add Proton Account"
    val enterProtonCredentialsTitle = if (fa) "اطلاعات OpenVPN پروتون" else "Proton OpenVPN Credentials"
    val protonUsernameLabel = if (fa) "نام کاربری OpenVPN / IKEv2 پروتون" else "Proton OpenVPN / IKEv2 Username"
    val protonPasswordLabel = if (fa) "رمز عبور OpenVPN / IKEv2 پروتون" else "Proton OpenVPN / IKEv2 Password"
    val verifyingAccount = if (fa) "در حال بررسی واقعی اکانت..." else "Verifying credentials..."
    val accountVerifyInvalid = if (fa) {
        "نام کاربری یا رمز عبور اشتباه است و توسط سرور رد شد."
    } else {
        "Invalid username or password (rejected by server)."
    }
    fun accountVerifyNetworkErr(reason: String): String = if (fa) {
        "ارتباط با سرور برای بررسی اکانت برقرار نشد ($reason). اینترنت یا گزینه DPI Bypass را بررسی کنید."
    } else {
        "Could not reach server to verify account ($reason). Check connection or DPI Bypass."
    }
    val saveWithoutVerify = if (fa) "ثبت موقت بدون تایید آنلاین" else "Save Unverified"
    val verifyAndSave = if (fa) "بررسی و ثبت" else "Verify & Save"
    val saveAccount = if (fa) "ذخیره اکانت" else "Save Account"
    val accountWrongCredentials = if (fa) "نام کاربری یا رمز عبور اشتباه است." else "Incorrect username or password."
    val accountVerifiedBadge = if (fa) "تایید شده" else "Verified"

    // Step-by-step Account & OpenVPN Guides
    val tbGuideButton = if (fa) "آموزش ساخت اکانت و دریافت یوزر/پس OpenVPN تانل‌بر" else "Step-by-Step TunnelBear Account & OpenVPN Guide"
    val protonGuideButton = if (fa) "آموزش ساخت اکانت و دریافت یوزر/پس OpenVPN پروتون" else "Step-by-Step Proton Account & OpenVPN Guide"
    val tbGuideTitle = if (fa) "آموزش صفر تا صد اکانت TunnelBear" else "TunnelBear Account & OpenVPN Guide"
    val protonGuideTitle = if (fa) "آموزش صفر تا صد اکانت Proton VPN" else "Proton VPN Account & OpenVPN Guide"
    val tbGuideSteps: List<Pair<String, String>> = if (fa) {
        listOf(
            "۱. ساخت اکانت رسمی" to "وارد سایت tunnelbear.com/account/signup شوید یا برنامه رسمی TunnelBear را از Google Play نصب کنید و با یک ایمیل معتبر و رمز عبور ثبت‌نام کنید. (اگر از ورود با گوگل یا اپل استفاده کرده‌اید، حتماً از بخش تنظیمات حساب یا بازیابی رمز، یک رمز عبور مستقیم بسازید.)",
            "۲. تایید ایمیل" to "به صندوق ایمیل خود بروید و روی لینک تایید ارسال‌شده از طرف TunnelBear کلیک کنید تا حساب شما فعال شود.",
            "۳. نکته مهم درباره احراز هویت دومرحله‌ای (2FA)" to "برای اتصال OpenVPN در این کلاینت، احراز هویت دومرحله‌ای باید غیرفعال باشد یا تنظیمات دستی بدون کد یک‌بارمصرف مجاز باشد.",
            "۴. دریافت یوزرنیم و پسوورد OpenVPN" to "طبق مستندات رسمی TunnelBear، این سرویس یوزرنیم و پسوورد جداگانه‌ای برای OpenVPN نمی‌دهد؛ نام کاربری OpenVPN همان آدرس ایمیل ثبت‌نامی شما و رمز عبور همان رمز عبور اصلی اکانت TunnelBear است.",
            "۵. ذخیره در برنامه" to "ایمیل و رمز عبور خود را در فرم ثبت اکانت وارد کرده و دکمه «ذخیره اکانت» را بزنید. در صورت نادرست بودن اطلاعات، هنگام اتصال خطای اکانت زیر حساب نمایش داده می‌شود."
        )
    } else {
        listOf(
            "1. Create an Official Account" to "Sign up at tunnelbear.com/account/signup or inside the official TunnelBear app using a valid email and password. (If you used Google/Apple Sign-In, set a direct password via Reset Password on tunnelbear.com.)",
            "2. Verify Your Email" to "Open your inbox and click the verification link sent by TunnelBear to activate your account.",
            "3. Two-Factor Authentication Note" to "Manual OpenVPN login does not prompt for 2FA codes; disable 2FA if OpenVPN authentication is rejected.",
            "4. Your OpenVPN Credentials" to "Per TunnelBear's official documentation, there are no separate OpenVPN credentials: your OpenVPN Username is your TunnelBear account email address, and your OpenVPN Password is your TunnelBear account password.",
            "5. Save in QobearVPN" to "Enter your email and password and tap Save Account. Any authentication error will be flagged beneath the account if rejected during connection."
        )
    }
    val protonGuideSteps: List<Pair<String, String>> = if (fa) {
        listOf(
            "۱. ساخت اکانت رایگان پروتون" to "به نشانی protonvpn.com/free-vpn یا account.protonvpn.com بروید، گزینه Get Proton VPN Free را بزنید و با یک ایمیل (یا ساخت ایمیل @proton.me) و تایید هویت ثبت‌نام را کامل کنید.",
            "۲. ورود به داشبورد وب پروتون" to "با ایمیل و رمز عبور اصلی پروتون وارد سایت account.protonvpn.com شوید. (توجه: رمز ورود به سایت برای OpenVPN کار نمی‌کند!)",
            "۳. پیدا کردن بخش OpenVPN / IKEv2" to "در منوی سمت چپ داشبورد روی بخش Account کلیک کنید و صفحه را به پایین اسکرول کنید تا به قسمت «OpenVPN / IKEv2 username» برسید.",
            "۴. کپی کردن یوزرنیم و پسوورد اختصاصی" to "در این بخش دو مقدار تصادفی و اختصاصی برای اتصال دستی می‌بینید: OpenVPN / IKEv2 Username و OpenVPN / IKEv2 Password (روی Show کلیک کنید و هر دو را کپی کنید). این مشخصات در پلن رایگان هم فعال هستند.",
            "۵. ثبت در برنامه و نکته AdBlock" to "یوزرنیم و پسوورد OpenVPN/IKEv2 را در کادر بالا وارد کرده و دکمه «ذخیره اکانت» را بزنید. نیازی به اضافه کردن پسوند +f2 نیست؛ گزینه AdBlock داخل تنظیمات به‌صورت خودکار تبلیغات را مسدود می‌کند."
        )
    } else {
        listOf(
            "1. Create a Free Proton Account" to "Visit protonvpn.com/free-vpn or account.protonvpn.com, choose Get Proton VPN Free, and complete email/human verification.",
            "2. Sign In to the Web Dashboard" to "Log in at account.protonvpn.com with your regular Proton account email and password. (Note: your main login password will NOT work for OpenVPN.)",
            "3. Open Account -> OpenVPN / IKEv2" to "From the dashboard menu, go to the Account tab and scroll down to the 'OpenVPN / IKEv2 username' section.",
            "4. Copy Your Dedicated OpenVPN Credentials" to "Reveal and copy the auto-generated OpenVPN / IKEv2 Username and OpenVPN / IKEv2 Password. These work on both Free and paid Proton VPN tiers.",
            "5. Save in QobearVPN" to "Paste the OpenVPN/IKEv2 username and password above and tap Save Account. Leave AdBlock toggling to QobearVPN Settings."
        )
    }
    val openTunnelBearWeb = if (fa) "باز کردن سایت ثبت‌نام TunnelBear" else "Open TunnelBear Sign-Up"
    val openProtonDashboard = if (fa) "باز کردن داشبورد Proton VPN" else "Open account.protonvpn.com"

    val sectionNetwork = if (fa) "شبکه، حالت اتصال و ضدسانسور" else "Network, Mode & Bypass"
    val connectionModeLabel = if (fa) "حالت اتصال" else "Connection Mode"
    val modeVpnLabel = if (fa) "VPN (تمام گوشی)" else "VPN (System-Wide)"
    val modeProxyLabel = if (fa) "پروکسی (SOCKS5 + HTTP)" else "Proxy (SOCKS5 + HTTP)"
    val proxyPortLabel = if (fa) "پورت پروکسی محلی" else "Local Proxy Port"
    fun proxyEndpointHint(port: Int) = if (fa) {
        "آدرس محلی: 127.0.0.1:$port (پشتیبانی هم‌زمان از SOCKS5 و HTTP)"
    } else {
        "Endpoint: 127.0.0.1:$port (Simultaneous SOCKS5 & HTTP)"
    }
    val proxyActiveBadge = if (fa) "پروکسی محلی فعال" else "Local Proxy Active"
    val adBlockLabel = if (fa) "مسدودساز تبلیغات (AdBlock)" else "AdBlock Filtering"
    val adBlockSub = if (fa) {
        "مسدودسازی دامنه‌های تبلیغاتی و ردیاب‌ها (AdGuard DNS در VPN و فیلتر دامنه در پروکسی)"
    } else {
        "Blocks ad & tracker domains (AdGuard DNS in VPN mode, domain filter in Proxy mode)"
    }
    val dnsLabel = if (fa) "سرویس‌دهنده DNS" else "DNS Resolver"
    val lanBypassLabel = if (fa) "بایپس شبکه محلی (LAN)" else "Bypass Local Network (LAN)"
    val autoReconnectLabel = if (fa) "اتصال خودکار هنگام تغییر شبکه" else "Auto-Reconnect on Network Switch"
    val dpiBypassLabel = if (fa) "ضدسانسور قوی (DPI Bypass)" else "DPI Anti-Censorship (Strong Bypass)"
    val dpiBypassSub = if (fa) "تنها در صورت فیلتر بودن یا وصل‌نشدن سرور فعال کنید" else "Enable if normal connection is blocked by DPI"
    val alwaysOnSystem = if (fa) "تنظیمات Always-On و Kill Switch اندروید" else "Android Always-On & Kill Switch"

    // Custom Server Authentication Dialog
    val customAuthTitle = if (fa) "احراز هویت سرور شخصی" else "Server Authentication"
    val customAuthSub = if (fa) {
        "این سرور برای اتصال به نام کاربری و رمز عبور نیاز دارد."
    } else {
        "Enter the username and password required by this server."
    }
    val customUsernameLabel = if (fa) "نام کاربری" else "Username"
    val savePasswordLabel = if (fa) "ذخیره رمز عبور برای دفعات بعدی" else "Save password"
    val connectAction = if (fa) "اتصال" else "Connect"
    val cancelAction = if (fa) "انصراف" else "Cancel"
    val batteryOpt = if (fa) "مستثنی کردن از محدودیت باتری" else "Disable Battery Optimization"
    val batteryExemptActive = if (fa) "معاف از محدودیت باتری (فعال)" else "Battery Exemption Active"
    val vpnConnectedLockedHint = if (fa) {
        "برای تغییر حالت اتصال، پورت پروکسی، بایپس، DNS، LAN و ضدسانسور DPI ابتدا اتصال را قطع کنید."
    } else {
        "Disconnect first to modify Connection Mode, Proxy Port, Bypass, DNS, LAN, or DPI settings."
    }
    val sectionAppearance = if (fa) "ظاهر و زبان" else "Appearance & Language"
    val themeLabel = if (fa) "تم برنامه" else "Theme"
    val languageLabel = if (fa) "زبان رابط" else "Language"
    val viewLogs = if (fa) "مشاهده گزارش زنده هسته (Logs)" else "Live Engine Logs"
    val clearLogs = if (fa) "پاک کردن" else "Clear"

    // Storage Recovery
    val storageErrorTitle = if (fa) "خطای بازگشایی حافظه امن" else "Secure Storage Unavailable"
    val storageErrorSub = if (fa) {
        "کلید رمزنگاری حافظه امن باز نشد (ممکن است پس از بازیابی نسخه پشتیبان رخ دهد). برای ادامه، حافظه امن را بازنشانی کنید."
    } else {
        "The encrypted vault could not be opened. Reset secure storage to continue."
    }
    val resetVaultAction = if (fa) "بازنشانی حافظه امن" else "Reset Secure Storage"

    fun bannerText(code: String?): String {
        if (code.isNullOrBlank()) return ""
        return when {
            code.startsWith("IMPORTED:") -> {
                val n = code.removePrefix("IMPORTED:")
                if (fa) "$n پروفایل با موفقیت اضافه شد." else "$n profile(s) imported."
            }
            code.startsWith("IMPORT_DUPLICATE:") -> {
                if (fa) "این پروفایل قبلاً در لیست وجود دارد." else "Profile already exists."
            }
            code.startsWith("IMPORT_ERROR:") -> {
                val err = code.removePrefix("IMPORT_ERROR:")
                if (fa) "خطا در خواندن فایل: $err" else "Import failed: $err"
            }
            code.startsWith("DELETED_CUSTOM:") -> {
                val n = code.removePrefix("DELETED_CUSTOM:")
                if (fa) "$n سرور شخصی با موفقیت حذف شد." else "$n custom profile(s) deleted."
            }
            code == "ACCOUNT_SAVED" -> {
                if (fa) "اکانت با موفقیت ذخیره شد." else "Account saved."
            }
            code == "ACCOUNT_VERIFIED" -> {
                if (fa) "اکانت توسط سرور تایید و با موفقیت ثبت شد." else "Account verified and saved."
            }
            code == "ACCOUNT_SAVED_UNVERIFIED" -> {
                if (fa) "اکانت بدون بررسی آنلاین ذخیره شد." else "Account saved (unverified)."
            }
            code == "SPLIT_SAVED" -> {
                if (fa) "تنظیمات اسپلیت تانلینگ ذخیره شد." else "Split tunnel settings saved."
            }
            code == "SPLIT_SAVED_RECONNECTED" -> {
                if (fa) "تنظیمات ذخیره شد و اتصال با قوانین جدید برقرار گردید." else "Saved and reconnecting with new split rules."
            }
            code == "COPIED" -> {
                if (fa) "گزارش اتصال در حافظه کپی شد." else "Logs copied to clipboard."
            }
            code == "BATTERY_ALREADY_EXEMPT" -> {
                if (fa) "برنامه هم‌اکنون از محدودیت باتری معاف است." else "App is already exempt from battery optimization."
            }
            code == "AUTO_PROBE_FAILED" -> {
                if (fa) "هیچ سروری به تست پینگ پاسخ نداد. حالت بایپس یا شبکه را بررسی کنید." else "No server responded to probe. Check network or bypass mode."
            }
            code == "SAVE_FAILED" -> {
                if (fa) "ذخیره اطلاعات در حافظه امن ناموفق بود." else "Failed to save in secure vault."
            }
            code == "NO_INTENT_APP" -> {
                if (fa) "برنامه‌ای برای باز کردن این بخش روی دستگاه یافت نشد." else "No compatible app found to open this link."
            }
            code == "NO_PROFILES" -> {
                if (fa) "هیچ پروفایل سروری یافت نشد." else "No server profiles available."
            }
            else -> errorMessage(code).ifEmpty { code }
        }
    }

    fun errorMessage(code: String?): String = when (code) {
        null -> ""
        "AUTH_FAILED" -> if (fa) "نام کاربری یا رمز عبور TunnelBear نادرست است." else "TunnelBear authentication failed."
        "PROTON_AUTH_FAILED" -> if (fa) "نام کاربری یا رمز عبور OpenVPN پروتون نادرست است." else "Proton VPN OpenVPN authentication failed."
        "CUSTOM_AUTH_FAILED" -> if (fa) "نام کاربری یا رمز عبور سرور شخصی نادرست است." else "Custom server authentication failed."
        "ACCOUNT_REQUIRED" -> if (fa) "لطفاً ابتدا نام کاربری و رمز عبور TunnelBear را وارد کنید." else "Please configure your TunnelBear credentials first."
        "PROTON_ACCOUNT_REQUIRED" -> if (fa) "لطفاً ابتدا نام کاربری و رمز عبور OpenVPN پروتون را در تنظیمات وارد کنید." else "Please configure your Proton VPN OpenVPN credentials in Settings first."
        "PROXY_BIND_FAILED" -> if (fa) "راه‌اندازی پورت پروکسی ناموفق بود. پورت دیگری انتخاب کنید." else "Failed binding local proxy port. Choose another port."
        "CONNECT_DEADLINE", "CONNECTION_TIMEOUT" -> if (fa) {
            "زمان اتصال به پایان رسید. ابتدا پینگ بگیرید یا سرور دیگری انتخاب کنید."
        } else {
            "Connection timed out. Ping servers or switch to another node."
        }
        "NO_DATA" -> if (fa) {
            "تونل برقرار شد اما دیتای اینترنت عبور نکرد (DPI). سرور دیگری تست کنید."
        } else {
            "Tunnel opened but traffic was blocked. Try another server."
        }
        "CORE_UNAVAILABLE" -> if (fa) "کتابخانه بومی OpenVPN بارگذاری نشد." else "Native OpenVPN library unavailable."
        "VPN_DENIED" -> if (fa) "مجوز ساخت شبکه VPN توسط سیستم صادر نشد." else "Android VPN permission denied."
        "ELEVATION_REQUIRED" -> if (fa) {
            "برای ساخت تانل ویندوز (Wintun)، برنامه را با دسترسی Administrator اجرا کنید."
        } else {
            "Administrator privileges are required to open the Wintun adapter."
        }
        else -> if (fa) "خطای اتصال ($code)" else "Connection error ($code)"
    }

    companion object {
        fun of(lang: AppLanguage) = QobearStrings(lang == AppLanguage.FA)
    }
}
