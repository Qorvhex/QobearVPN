package com.qorvhex.qobearvpn.core

import java.util.Locale

/**
 * Lightweight domain and subdomain matcher used by LocalProxyServer when AdBlock is enabled.
 * In VPN mode, AdBlock additionally enforces AdGuard DNS filtering across all tunnel traffic.
 */
object AdBlockFilter {
    private val BLOCKED_DOMAINS: Set<String> = hashSetOf(
        // Google / DoubleClick / AdMob
        "doubleclick.net",
        "googleadservices.com",
        "googlesyndication.com",
        "googletagservices.com",
        "googletagmanager.com",
        "google-analytics.com",
        "adservice.google.com",
        "pagead2.googlesyndication.com",
        "app-measurement.com",
        "crashlytics.com",
        "firebase-settings.crashlytics.com",

        // Social & Mobile Ad Networks
        "ads.facebook.com",
        "an.facebook.com",
        "pixel.facebook.com",
        "graph.instagram.com",
        "ads.twitter.com",
        "ads-api.twitter.com",
        "analytics.twitter.com",
        "ads.tiktok.com",
        "analytics.tiktok.com",
        "business-api.tiktok.com",
        "ads.linkedin.com",
        "ads.pinterest.com",
        "ads.reddit.com",
        "events.redditmedia.com",
        "tr.snapchat.com",
        "sc-static.net",

        // Mobile SDKs / Mediation / Attribution
        "unityads.unity3d.com",
        "config.unityads.unity3d.com",
        "applovin.com",
        "d.applovin.com",
        "rt.applovin.com",
        "ironsrc.com",
        "is.com",
        "vungle.com",
        "api.vungle.com",
        "chartboost.com",
        "tapjoy.com",
        "tapjoyads.com",
        "inmobi.com",
        "inmobi.cn",
        "startappservice.com",
        "mopub.com",
        "pangleglobal.com",
        "pangle.io",
        "appsflyer.com",
        "launches.appsflyer.com",
        "adjust.com",
        "app.adjust.com",
        "branch.io",
        "api2.branch.io",
        "kochava.com",
        "singular.net",

        // Programmatic / Trackers / Native Ads
        "adnxs.com",
        "ib.adnxs.com",
        "criteo.com",
        "criteo.net",
        "taboola.com",
        "outbrain.com",
        "pubmatic.com",
        "rubiconproject.com",
        "openx.net",
        "casalemedia.com",
        "smartadserver.com",
        "adroll.com",
        "adsrvr.org",
        "quantserve.com",
        "scorecardresearch.com",
        "imrworldwide.com",
        "demdex.net",
        "omtrdc.net",
        "2mdn.net",
        "adform.net",
        "adcolony.com",
        "smaato.net",
        "amazon-adsystem.com",
        "aax.amazon-adsystem.com",
        "fls-na.amazon-adsystem.com",
        "yandexadexchange.net",
        "an.yandex.ru",
        "mc.yandex.ru",
        "appmetrica.yandex.com",
        "mixpanel.com",
        "api.mixpanel.com",
        "amplitude.com",
        "api.amplitude.com",
        "segment.io",
        "api.segment.io",
        "flurry.com",
        "data.flurry.com",
        "sentry.io",
        "bugsnag.com",
        "hotjar.com",
        "clarity.ms",
        "bat.bing.com",
        "popads.net",
        "popcash.net",
        "propellerads.com",
        "exoclick.com",
        "trafficjunky.net",
        "mgid.com",
        "revcontent.com",
        "teads.tv",
        "sharethrough.com",
        "spotxchange.com",
        "yieldmo.com",
        "mediavine.com",
        "adthrive.com",

        // Persian / Regional Ad Networks
        "yektanet.com",
        "mediaad.org",
        "sabavision.com",
        "tapsell.ir",
        "adivery.com",
        "magnetadservices.com",
        "najva.com",
        "pushe.co",
        "metrix.ir",
        "chabok.io",
        "adtrace.io",
        "sanapayamak.com",
        "clickyab.com",
        "anetwork.ir",
    )

    fun isBlocked(host: String): Boolean {
        val normalized = host.trim()
            .trim('[', ']')
            .trimEnd('.')
            .lowercase(Locale.ROOT)
        if (normalized.isEmpty()) return false
        var current = normalized
        while (true) {
            if (current in BLOCKED_DOMAINS) return true
            val dot = current.indexOf('.')
            if (dot < 0 || dot + 1 >= current.length) return false
            current = current.substring(dot + 1)
        }
    }
}
