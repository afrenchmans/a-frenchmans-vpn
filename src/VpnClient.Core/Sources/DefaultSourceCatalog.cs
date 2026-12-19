namespace VpnClient.Core.Sources;

public sealed record DefaultSourceDefinition
{
    public required string Id { get; init; }

    public required string Name { get; init; }

    public required string Url { get; init; }

    public int UpdateIntervalMinutes { get; init; } = 120;
}

/// <summary>
/// Built-in public subscription lists that are seeded once for new installations.
/// The lists are maintained by third parties and auto-updated by the source scheduler.
/// </summary>
public static class DefaultSourceCatalog
{
    /// <summary>
    /// Original built-in IDs seeded before the marker file started recording source IDs.
    /// Installations upgraded from those versions must not re-add these if the user removed them.
    /// </summary>
    public static IReadOnlyList<string> LegacyFreePublicSourceIds { get; } =
    [
        "builtin-free-pawdroid",
        "builtin-free-ripaojiedian",
        "builtin-free-mahdibland",
    ];

    public static IReadOnlyList<DefaultSourceDefinition> FreePublicSources { get; } =
    [
        new()
        {
            Id = "builtin-free-igareck-ru-vless",
            Name = "Free public · igareck RU VLESS",
            Url = "https://raw.githubusercontent.com/igareck/vpn-configs-for-russia/main/BLACK_VLESS_RUS.txt",
        },
        new()
        {
            Id = "builtin-free-igareck-ru-all",
            Name = "Free public · igareck RU ALL",
            Url = "https://raw.githubusercontent.com/igareck/vpn-configs-for-russia/main/BLACK_SS+All_RUS.txt",
        },
        new()
        {
            Id = "builtin-free-pawdroid",
            Name = "Free public · Pawdroid",
            Url = "https://raw.githubusercontent.com/Pawdroid/Free-servers/main/sub",
        },
        new()
        {
            Id = "builtin-free-ripaojiedian",
            Name = "Free public · ripaojiedian",
            Url = "https://raw.githubusercontent.com/ripaojiedian/freenode/main/sub",
        },
        new()
        {
            Id = "builtin-free-mahdibland",
            Name = "Free public · mahdibland",
            Url = "https://raw.githubusercontent.com/mahdibland/ShadowsocksAggregator/master/Eternity",
        },
        new()
        {
            Id = "builtin-free-0xradikal",
            Name = "Free public · 0xRadikal",
            Url = "https://raw.githubusercontent.com/0xRadikal/Free-v2ray-Configs/main/all/configs.txt",
        },
        new()
        {
            Id = "builtin-free-barabama",
            Name = "Free public · Barabama",
            Url = "https://raw.githubusercontent.com/Barabama/FreeNodes/main/nodes/merged.txt",
        },
        new()
        {
            Id = "builtin-free-au1rxx",
            Name = "Free public · Au1rxx",
            Url = "https://raw.githubusercontent.com/Au1rxx/free-vpn-subscriptions/main/output/all-verified/v2ray-base64-0001.txt",
        },
        new()
        {
            Id = "builtin-free-topproxy",
            Name = "Free public · TopFreeProxy",
            Url = "https://raw.githubusercontent.com/VPN-Subcription-Links/ClashX-V2Ray-TopFreeProxy/main/combine/v2ray.config.txt",
        },
        new()
        {
            Id = "builtin-free-ermaozi",
            Name = "Free public · ermaozi",
            Url = "https://raw.githubusercontent.com/ermaozi/get_subscribe/main/subscribe/v2ray.txt",
        },
        new()
        {
            Id = "builtin-free-nomorewalls",
            Name = "Free public · NoMoreWalls",
            Url = "https://raw.githubusercontent.com/peasoft/NoMoreWalls/master/list.txt",
        },
        new()
        {
            Id = "builtin-free-free18",
            Name = "Free public · free18",
            Url = "https://raw.githubusercontent.com/free18/v2ray/main/v.txt",
        },
        new()
        {
            Id = "builtin-free-pojiezhiyuanjun",
            Name = "Free public · pojiezhiyuanjun",
            Url = "https://raw.githubusercontent.com/pojiezhiyuanjun/freev2/master/1225.txt",
        },
        new()
        {
            Id = "builtin-free-roosterkid",
            Name = "Free public · roosterkid",
            Url = "https://raw.githubusercontent.com/roosterkid/openproxylist/main/V2RAY_RAW.txt",
        },
        new()
        {
            Id = "builtin-free-snakem982",
            Name = "Free public · snakem982",
            Url = "https://raw.githubusercontent.com/snakem982/proxypool/main/source/v2ray-2.txt",
        },
        new()
        {
            Id = "builtin-free-v2rayfree",
            Name = "Free public · v2rayfree",
            Url = "https://raw.githubusercontent.com/free-nodes/v2rayfree/main/sub",
        },
        new()
        {
            Id = "builtin-free-mfuu",
            Name = "Free public · mfuu",
            Url = "https://raw.githubusercontent.com/mfuu/FreeProxies/master/sub",
        },
        new()
        {
            Id = "builtin-free-xrayvip",
            Name = "Free public · xrayvip",
            Url = "https://www.xrayvip.com/free.txt",
        },
        new()
        {
            Id = "builtin-free-v2rayshare",
            Name = "Free public · v2rayshare",
            Url = "https://raw.githubusercontent.com/firefoxmmx2/v2rayshare_subcription/main/subscription/vray_sub.txt",
        },
        new()
        {
            Id = "builtin-free-freefq",
            Name = "Free public · freefq",
            Url = "https://raw.githubusercontent.com/freefq/free/master/v2",
        },
        new()
        {
            Id = "builtin-free-vxiaov",
            Name = "Free public · vxiaov",
            Url = "https://raw.githubusercontent.com/vxiaov/free_proxies/main/links.txt",
        },
        new()
        {
            Id = "builtin-free-learnhard",
            Name = "Free public · learnhard",
            Url = "https://raw.githubusercontent.com/learnhard-cn/free_proxy_ss/main/free",
        },
        new()
        {
            Id = "builtin-free-zhuhaiuk",
            Name = "Free public · zhuhaiuk",
            Url = "https://raw.githubusercontent.com/zhuhaiuk/free-nodes/main/nodes.txt",
        },
    ];
}
