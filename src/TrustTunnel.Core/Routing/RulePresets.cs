using TrustTunnel.Core.Models;

namespace TrustTunnel.Core.Routing;

public sealed record RoutingPreset(string Id, string Name, string Description, IReadOnlyList<RoutingRule> Rules,
    RuleAction? FinalAction = null, bool ReplaceAll = false);

public static class RulePresets
{
    public static IReadOnlyList<RoutingPreset> All { get; } =
    [
        new("all-vpn", "Everything via VPN",
            "All traffic goes through the tunnel. The local network stays direct.",
            [], RuleAction.Proxy, ReplaceAll: true),
        new("only-selected", "Selected sites only",
            "Everything direct except rules with the VPN action. Add the domains you need.",
            [], RuleAction.Direct, ReplaceAll: true),
        new("ru-direct", "Russian sites direct",
            "Domains in .ru/.рф and popular Russian services bypass the VPN. Reduces load and speeds up access.",
            [
                Rule(RuleTargetType.DomainSuffix, "ru, рф, su, yandex.ru, ya.ru, vk.com, ok.ru, mail.ru, avito.ru, ozon.ru, wildberries.ru, gosuslugi.ru, sber.ru, tinkoff.ru, kinopoisk.ru, rutube.ru, ria.ru, lenta.ru, rbc.ru, habr.com, dzen.ru", RuleAction.Direct, "Russian sites"),
                Rule(RuleTargetType.IpCidr, "geoip:ru", RuleAction.Direct, "Russian IPs"),
            ]),
        new("vpn-social", "Social networks and messengers via VPN",
            "Popular services that are often restricted go through the tunnel when the final action is Direct.",
            [
                Rule(RuleTargetType.DomainSuffix, "instagram.com, facebook.com, x.com, twitter.com, youtube.com, youtu.be, discord.com, discord.gg, telegram.org, t.me, whatsapp.com, linkedin.com, medium.com, reddit.com, soundcloud.com, spotify.com, netflix.com, github.com", RuleAction.Proxy, "Social networks via VPN"),
            ]),
        new("block-ads", "Block ads and trackers",
            "Known advertising and analytics domains are blocked at the proxy router level.",
            [Rule(RuleTargetType.DomainSuffix, AdsDomains, RuleAction.Block, "Ads and trackers")]),
        new("block-quic", "Block QUIC (UDP/443)",
            "Forces browsers to switch to TCP so traffic goes through the proxy correctly.",
            [Rule(RuleTargetType.Port, "443", RuleAction.Block, "QUIC", RuleProtocol.Udp)]),
        new("lan-direct", "Local network direct",
            "Local and private addresses are not sent through the tunnel.",
            [Rule(RuleTargetType.IpCidr, "10.0.0.0/8, 172.16.0.0/12, 192.168.0.0/16, 127.0.0.0/8, 169.254.0.0/16, 100.64.0.0/10, ::1/128, fc00::/7, fe80::/10", RuleAction.Direct, "Local network")]),
        new("bypass-torrents", "Torrents direct",
            "qBittorrent, Transmission, uTorrent and Deluge clients are excluded from the proxy.",
            [Rule(RuleTargetType.ProcessName, "qbittorrent, transmission, utorrent, deluge, bittorrent", RuleAction.Direct, "Torrent clients")]),
        new("telegram-direct", "Telegram direct",
            "The Telegram client bypasses the VPN (useful when Telegram itself uses a local proxy).",
            [Rule(RuleTargetType.ProcessName, "telegram", RuleAction.Direct, "Telegram")]),
    ];

    private static RoutingRule Rule(RuleTargetType target, string value, RuleAction action, string name,
        RuleProtocol protocol = RuleProtocol.Any) => new()
    {
        Target = target,
        Value = value,
        Action = action,
        Name = name,
        Protocol = protocol,
        IsPreset = true,
    };

    private const string AdsDomains =
        "doubleclick.net, googlesyndication.com, googleadservices.com, google-analytics.com, googletagmanager.com, " +
        "adservice.google.com, pagead2.googlesyndication.com, scorecardresearch.com, quantserve.com, " +
        "ads.yahoo.com, adtech.yahooinc.com, rubiconproject.com, pubmatic.com, openx.net, criteo.com, criteo.net, " +
        "taboola.com, outbrain.com, adnxs.com, adsrvr.org, bidswitch.net, casalemedia.com, contextweb.com, " +
        "smartadserver.com, 33across.com, sharethrough.com, teads.tv, spotxchange.com, tremorhub.com, " +
        "amazon-adsystem.com, media.net, moatads.com, adcolony.com, applovin.com, unityads.unity3d.com, " +
        "vungle.com, ironsrc.com, chartboost.com, inmobi.com, startapp.com, tapjoy.com, adjust.com, appsflyer.com, " +
        "branch.io, kochava.com, mixpanel.com, segment.com, amplitude.com, hotjar.com, fullstory.com, " +
        "mouseflow.com, crazyegg.com, inspectlet.com, awaps.yandex.net, " +
        "mc.yandex.ru, top-fwz1.mail.ru, ad.mail.ru, r.mail.ru, target.my.com, ads.vk.com, " +
        "an.facebook.com, connect.facebook.net, analytics.tiktok.com, ads.tiktok.com, " +
        "ads.linkedin.com, ads.pinterest.com, ads.reddit.com, ads.twitter.com, ads.youtube.com, " +
        "imasdk.googleapis.com, securepubads.g.doubleclick.net, stats.g.doubleclick.net, " +
        "ad.doubleclick.net, cm.everesttech.net, everesttech.net, demdex.net, omtrdc.net, " +
        "2mdn.net, adform.net, adsafeprotected.com, adition.com, adroll.com, adsymptotic.com, " +
        "advertising.com, agkn.com, bluekai.com, bounceexchange.com, chartbeat.com, " +
        "clicktale.net, conversionlogic.com, dotomi.com, exelator.com, exponential.com, " +
        "eyeota.net, flashtalking.com, gumgum.com, indexww.com, innovid.com, intentiq.com, " +
        "krxd.net, lijit.com, mathtag.com, ml314.com, nativesd.com, nexage.com, " +
        "owneriq.net, parrable.com, permission.io, pixel.ad, ppjol.net, rlcdn.com, " +
        "serving-sys.com, simplified.com, sizmek.com, sovrn.com, spotx.tv, steelhouse.com, " +
        "supersonicads.com, tribalfusion.com, turned.com, undertone.com, yieldmo.com, " +
        "zeotap.com, zergnet.com, zedo.com, adap.tv, adblade.com, adbooth.com, adbrite.com, " +
        "adsupply.com, adcash.com, propellerads.com, popads.net, popcash.net, " +
        "clickadu.com, hilltopads.net, juicyads.com, exoclick.com, trafficjunky.net, " +
        "trafficfactory.biz, plugrush.com, ero-advertising.com";
}
