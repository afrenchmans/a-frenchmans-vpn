using System.Text.Json.Serialization;
using VpnClient.Contracts;

namespace VpnClient.Core.SplitTunneling;

public sealed record ServiceRoutingOptions
{
    public ServiceRoutingMode Ai { get; init; }

    public ServiceRoutingMode YouTube { get; init; }

    public ServiceRoutingMode Telegram { get; init; }

    [JsonIgnore]
    public bool HasOverrides =>
        Ai != ServiceRoutingMode.Default
        || YouTube != ServiceRoutingMode.Default
        || Telegram != ServiceRoutingMode.Default;
}

public enum ServiceCategory
{
    Ai,
    YouTube,
    Telegram,
}

public sealed record ServiceRouteDefinition
{
    public required ServiceCategory Category { get; init; }

    public IReadOnlyList<string> ProcessNames { get; init; } = [];

    public IReadOnlyList<string> Domains { get; init; } = [];
}

public static class ServiceRoutingCatalog
{
    public static ServiceRouteDefinition Ai { get; } = new()
    {
        Category = ServiceCategory.Ai,
        ProcessNames = ["ChatGPT.exe", "Claude.exe", "Copilot.exe", "Perplexity.exe"],
        Domains =
        [
            "openai.com",
            "chatgpt.com",
            "oaistatic.com",
            "oaiusercontent.com",
            "anthropic.com",
            "claude.ai",
            "claude.com",
            "claudeusercontent.com",
            "gemini.google.com",
            "aistudio.google.com",
            "generativelanguage.googleapis.com",
            "makersuite.google.com",
            "bard.google.com",
            "copilot.microsoft.com",
            "copilot.github.com",
            "githubcopilot.com",
            "api.githubcopilot.com",
            "x.ai",
            "grok.com",
            "perplexity.ai",
            "perplexity.com",
            "poe.com",
            "character.ai",
            "huggingface.co",
            "hf.co",
            "mistral.ai",
            "deepseek.com",
            "groq.com",
            "together.ai",
            "together.xyz",
            "stability.ai",
            "midjourney.com",
            "elevenlabs.io",
            "suno.ai",
            "suno.com",
            "udio.com",
            "runwayml.com",
            "klingai.com",
            "blackbox.ai",
            "you.com",
            "phind.com",
            "meta.ai",
            "llama.com",
            "openrouter.ai",
            "replicate.com",
            "cohere.com",
            "lmarena.ai",
            "lmsys.org",
            "ideogram.ai",
            "leonardo.ai",
        ],
    };

    public static ServiceRouteDefinition YouTube { get; } = new()
    {
        Category = ServiceCategory.YouTube,
        Domains =
        [
            "youtube.com",
            "youtu.be",
            "yt.be",
            "youtube-nocookie.com",
            "youtubekids.com",
            "googlevideo.com",
            "ytimg.com",
            "yt3.ggpht.com",
            "yt4.ggpht.com",
            "youtubei.googleapis.com",
            "youtube.googleapis.com",
            "youtube-ui.l.google.com",
            "yt3.googleusercontent.com",
            "yt4.googleusercontent.com",
        ],
    };

    public static ServiceRouteDefinition Telegram { get; } = new()
    {
        Category = ServiceCategory.Telegram,
        ProcessNames = ["Telegram.exe"],
        Domains =
        [
            "telegram.org",
            "telegram.me",
            "t.me",
            "telegram-cdn.org",
            "cdn-telegram.org",
            "telegramcdn.org",
            "tdesktop.com",
            "telesco.pe",
            "telegra.ph",
            "tg.dev",
            "telegram.dog",
        ],
    };

    public static IReadOnlyList<ServiceRouteDefinition> All { get; } = [Ai, YouTube, Telegram];

    public static ServiceRoutingMode GetMode(ServiceRoutingOptions options, ServiceCategory category)
    {
        ArgumentNullException.ThrowIfNull(options);
        return category switch
        {
            ServiceCategory.Ai => options.Ai,
            ServiceCategory.YouTube => options.YouTube,
            ServiceCategory.Telegram => options.Telegram,
            _ => throw new ArgumentOutOfRangeException(nameof(category)),
        };
    }

    public static IReadOnlyList<(ServiceRouteDefinition Definition, ServiceRoutingMode Mode)> Resolve(ServiceRoutingOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        Validate(options);
        var result = new List<(ServiceRouteDefinition Definition, ServiceRoutingMode Mode)>();
        foreach (var definition in All)
        {
            var mode = GetMode(options, definition.Category);
            if (mode != ServiceRoutingMode.Default)
            {
                result.Add((definition, mode));
            }
        }

        return result;
    }

    public static void Validate(ServiceRoutingOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (!Enum.IsDefined(options.Ai) || !Enum.IsDefined(options.YouTube) || !Enum.IsDefined(options.Telegram))
        {
            throw new ArgumentOutOfRangeException(nameof(options), "Unknown service routing mode.");
        }
    }
}
