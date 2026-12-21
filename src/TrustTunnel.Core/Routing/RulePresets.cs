using TrustTunnel.Core.Models;

namespace TrustTunnel.Core.Routing;

public sealed record RoutingPreset(string Id, string Name, string Description, IReadOnlyList<RoutingRule> Rules,
    RuleAction? FinalAction = null, bool ReplaceAll = false);

public static class RulePresets
{
    public static IReadOnlyList<RoutingPreset> All { get; } =
    [
        new("all-vpn", "Всё через VPN",
            "Весь трафик идёт через туннель. Локальная сеть остаётся напрямую.",
            [], RuleAction.Proxy, ReplaceAll: true),
        new("only-selected", "Только выбранные сайты",
            "Напрямую всё, кроме правил со значением VPN. Добавьте нужные домены.",
            [], RuleAction.Direct, ReplaceAll: true),
        new("ru-direct", "Российские сайты напрямую",
            "Домены .ru/.рф и популярные российские сервисы не идут через VPN. Снижает нагрузку и ускоряет доступ.",
            [
                Rule(RuleTargetType.DomainSuffix, "ru, рф, su, yandex.ru, ya.ru, vk.com, ok.ru, mail.ru, avito.ru, ozon.ru, wildberries.ru, gosuslugi.ru, sber.ru, tinkoff.ru, kinopoisk.ru, rutube.ru, ria.ru, lenta.ru, rbc.ru, habr.com, dzen.ru", RuleAction.Direct, "Российские сайты"),
                Rule(RuleTargetType.IpCidr, "geoip:ru", RuleAction.Direct, "Российские IP"),
            ]),
        new("vpn-social", "Соцсети и мессенджеры через VPN",
            "Популярные сервисы, доступ к которым часто ограничен, идут через туннель при итоговом действии «Напрямую».",
            [
                Rule(RuleTargetType.DomainSuffix, "instagram.com, facebook.com, x.com, twitter.com, youtube.com, youtu.be, discord.com, discord.gg, telegram.org, t.me, whatsapp.com, linkedin.com, medium.com, reddit.com, soundcloud.com, spotify.com, netflix.com, github.com", RuleAction.Proxy, "Соцсети через VPN"),
            ]),
        new("block-ads", "Блокировать рекламу и трекеры",
            "Известные рекламные и аналитические домены блокируются на уровне прокси-маршрутизатора.",
            [Rule(RuleTargetType.DomainSuffix, AdsDomains, RuleAction.Block, "Реклама и трекеры")]),
        new("block-quic", "Блокировать QUIC (UDP/443)",
            "Заставляет браузеры переключиться на TCP, чтобы трафик корректно шёл через прокси.",
            [Rule(RuleTargetType.Port, "443", RuleAction.Block, "QUIC", RuleProtocol.Udp)]),
        new("lan-direct", "Локальная сеть напрямую",
            "Локальные и частные адреса не отправляются в туннель.",
            [Rule(RuleTargetType.IpCidr, "10.0.0.0/8, 172.16.0.0/12, 192.168.0.0/16, 127.0.0.0/8, 169.254.0.0/16, 100.64.0.0/10, ::1/128, fc00::/7, fe80::/10", RuleAction.Direct, "Локальная сеть")]),
        new("bypass-torrents", "Торренты напрямую",
            "Клиенты qBittorrent, Transmission, uTorrent и Deluge исключаются из прокси.",
            [Rule(RuleTargetType.ProcessName, "qbittorrent, transmission, utorrent, deluge, bittorrent", RuleAction.Direct, "Торрент-клиенты")]),
        new("telegram-direct", "Telegram напрямую",
            "Telegram-клиент не идёт через VPN (полезно при локальном прокси в самом Telegram).",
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
