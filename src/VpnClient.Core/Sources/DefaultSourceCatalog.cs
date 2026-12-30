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
            Id = "builtin-free-splate-only-vless",
            Name = "Free public · Splate only VLESS",
            Url = "https://raw.githubusercontent.com/splatedk-web/vless-splate-configs-country/main/subscriptions/only_vless.txt",
            UpdateIntervalMinutes = 180,
        },
        new()
        {
            Id = "builtin-free-splate-ai",
            Name = "Free public · Splate AI",
            Url = "https://raw.githubusercontent.com/splatedk-web/vless-splate-configs-country/main/subscriptions/ai.txt",
            UpdateIntervalMinutes = 180,
        },
        new()
        {
            Id = "builtin-free-splate-vless",
            Name = "Free public · Splate VLESS",
            Url = "https://raw.githubusercontent.com/splatedk-web/vless-splate-configs-country/main/subscriptions/vless.txt",
            UpdateIntervalMinutes = 180,
        },
    ];
}
