namespace VpnClient.UI.Services;

public enum LogLineLevel
{
    Info,
    Error,
    Warning,
    Debug,
}

/// <summary>
/// Определяет уровень строки лога: сначала по структурированным маркерам
/// (sing-box: level=info / "level":"error"), затем по ключевым словам для обычного текста.
/// </summary>
public static class LogLineClassifier
{
    public static LogLineLevel Classify(string? line)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return LogLineLevel.Info;
        }

        var lower = line.ToLowerInvariant();

        if (ContainsAny(lower, "level=debug", "level=trace", "level=\"debug\"", "level=\"trace\"", "\"level\":\"debug\"", "\"level\":\"trace\"", "[dbg]", "[debug]"))
        {
            return LogLineLevel.Debug;
        }

        if (ContainsAny(lower, "level=info", "level=\"info\"", "\"level\":\"info\"", "[inf]", "[info]"))
        {
            return LogLineLevel.Info;
        }

        if (ContainsAny(lower, "level=error", "level=fatal", "level=panic", "level=\"error\"", "level=\"fatal\"", "level=\"panic\"", "\"level\":\"error\"", "\"level\":\"fatal\"", "\"level\":\"panic\"", "[err]", "[error]", "[ftl]", "[panic]"))
        {
            return LogLineLevel.Error;
        }

        if (ContainsAny(lower, "level=warn", "level=\"warn", "\"level\":\"warn", "[wrn]", "[warn]"))
        {
            return LogLineLevel.Warning;
        }

        if (ContainsAny(lower, "error", "failed", "failure", "exception", "fatal", "panic", "critical", "traceback", "ошибк", "сбой"))
        {
            return LogLineLevel.Error;
        }

        if (ContainsAny(lower, "warn", "предупрежд"))
        {
            return LogLineLevel.Warning;
        }

        if (ContainsAny(lower, "debug", "trace"))
        {
            return LogLineLevel.Debug;
        }

        return LogLineLevel.Info;
    }

    private static bool ContainsAny(string text, params string[] tokens)
    {
        foreach (var token in tokens)
        {
            if (text.Contains(token, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }
}
