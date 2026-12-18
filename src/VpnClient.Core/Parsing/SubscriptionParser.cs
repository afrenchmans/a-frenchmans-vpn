using System.Text;
using System.Text.Json;
using VpnClient.Core.Models;

namespace VpnClient.Core.Parsing;

public static class SubscriptionParser
{
    private const int MaxDepth = 4;
    private const int MaxServers = 5000;
    private const int MaxContentLength = 10 * 1024 * 1024;
    private const int MaxErrors = 100;

    public static SubscriptionParseResult Parse(string content, string? source = null, string? sourceId = null)
    {
        var servers = new Dictionary<string, ServerConfig>(StringComparer.OrdinalIgnoreCase);
        var errors = new List<SubscriptionParseError>();
        var format = SubscriptionFormat.Empty;

        if (string.IsNullOrWhiteSpace(content))
        {
            return new SubscriptionParseResult { Format = format };
        }

        if (content.Length > MaxContentLength)
        {
            errors.Add(new SubscriptionParseError { Message = "Subscription content exceeds size limit." });
            return new SubscriptionParseResult { Errors = errors, Format = SubscriptionFormat.Mixed };
        }

        ParseContent(content, source, sourceId, servers, errors, depth: 0, ref format);
        return new SubscriptionParseResult
        {
            Servers = servers.Values.ToList(),
            Errors = errors,
            Format = format,
        };
    }

    private static void ParseContent(
        string rawContent,
        string? source,
        string? sourceId,
        Dictionary<string, ServerConfig> servers,
        List<SubscriptionParseError> errors,
        int depth,
        ref SubscriptionFormat format)
    {
        if (servers.Count >= MaxServers || depth > MaxDepth)
        {
            return;
        }

        var content = rawContent.Trim().TrimStart('\uFEFF').Trim();
        if (content.Length == 0)
        {
            return;
        }

        if (WireGuardParser.LooksLikeWireGuard(content))
        {
            format = Combine(format, SubscriptionFormat.WireGuard);
            var displayName = source;
            foreach (var server in WireGuardParser.Parse(content, displayName, source, sourceId))
            {
                Add(servers, ApplySource(server, source, sourceId));
            }

            return;
        }

        if (content[0] == '{' || content[0] == '[')
        {
            if (TryParseJsonLinks(content, source, sourceId, servers, errors, format: ref format))
            {
                format = Combine(format, SubscriptionFormat.JsonLinks);
                return;
            }

            AddError(errors, "JSON subscription does not contain supported server links.");
            return;
        }

        if (!ContainsSupportedLink(content))
        {
            if (ShareLinkParser.TryDecodeBase64(content, out var decoded))
            {
                var decodedFormat = SubscriptionFormat.Empty;
                ParseContent(decoded, source, sourceId, servers, errors, depth + 1, ref decodedFormat);
                format = Combine(format, SubscriptionFormat.Base64ShareLinks);
                return;
            }

            // Some subscriptions put one independently Base64-encoded link on each line.
            if (TryParseBase64Lines(content, source, sourceId, servers, errors, ref format))
            {
                return;
            }
        }

        format = Combine(format, SubscriptionFormat.ShareLinks);
        ParsePlain(content, source, sourceId, servers, errors);
    }

    private static void ParsePlain(
        string content,
        string? source,
        string? sourceId,
        Dictionary<string, ServerConfig> servers,
        List<SubscriptionParseError> errors)
    {
        var lines = content.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        for (var lineNumber = 0; lineNumber < lines.Length; lineNumber++)
        {
            var line = lines[lineNumber].Trim().TrimStart('\uFEFF');
            if (line.Length == 0 || line.StartsWith('#') || line.StartsWith(';'))
            {
                continue;
            }

            if (!ContainsSupportedLink(line))
            {
                AddError(errors, "Unsupported or malformed subscription line.", lineNumber + 1);
                continue;
            }

            var links = ExtractLinksFromLine(line);
            foreach (var link in links)
            {
                var parsed = ShareLinkParser.Parse(link, source, sourceId);
                if (parsed.Server is null)
                {
                    AddError(errors, parsed.Error ?? "Malformed server.", lineNumber + 1);
                    continue;
                }

                Add(servers, ApplySource(parsed.Server, source, sourceId));
                if (servers.Count >= MaxServers)
                {
                    return;
                }
            }
        }
    }

    private static bool TryParseJsonLinks(
        string content,
        string? source,
        string? sourceId,
        Dictionary<string, ServerConfig> servers,
        List<SubscriptionParseError> errors,
        ref SubscriptionFormat format)
    {
        try
        {
            using var document = JsonDocument.Parse(content);
            var links = new List<string>();
            CollectJsonLinks(document.RootElement, links, depth: 0);
            if (links.Count == 0)
            {
                return false;
            }

            foreach (var link in links.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var parsed = ShareLinkParser.Parse(link, source, sourceId);
                if (parsed.Server is null)
                {
                    AddError(errors, parsed.Error ?? "Malformed server in JSON subscription.");
                    continue;
                }

                Add(servers, ApplySource(parsed.Server, source, sourceId));
            }

            _ = format;
            return true;
        }
        catch (JsonException)
        {
            AddError(errors, "Malformed JSON subscription.");
            return false;
        }
    }

    private static void CollectJsonLinks(JsonElement element, List<string> links, int depth)
    {
        if (depth > MaxDepth || links.Count >= MaxServers)
        {
            return;
        }

        switch (element.ValueKind)
        {
            case JsonValueKind.String:
                var value = element.GetString();
                if (value is not null && ContainsSupportedLink(value.Trim()))
                {
                    links.Add(value.Trim());
                }

                break;

            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                {
                    CollectJsonLinks(item, links, depth + 1);
                }

                break;

            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    CollectJsonLinks(property.Value, links, depth + 1);
                }

                break;
        }
    }

    private static bool TryParseBase64Lines(
        string content,
        string? source,
        string? sourceId,
        Dictionary<string, ServerConfig> servers,
        List<SubscriptionParseError> errors,
        ref SubscriptionFormat format)
    {
        var lines = content.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n', StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length == 0)
        {
            return false;
        }

        var any = false;
        var candidate = new Dictionary<string, ServerConfig>(servers, StringComparer.OrdinalIgnoreCase);
        var lineErrors = new List<SubscriptionParseError>();
        for (var lineNumber = 0; lineNumber < lines.Length; lineNumber++)
        {
            var line = lines[lineNumber].Trim();
            if (line.Length == 0 || line.StartsWith('#'))
            {
                continue;
            }

            if (!ShareLinkParser.TryDecodeBase64(line, out var decoded) || !ContainsSupportedLink(decoded))
            {
                return false;
            }

            any = true;
            var nestedFormat = SubscriptionFormat.Base64ShareLinks;
            ParseContent(decoded, source, sourceId, candidate, lineErrors, depth: 1, ref nestedFormat);
        }

        if (!any)
        {
            return false;
        }

        servers.Clear();
        foreach (var (key, value) in candidate)
        {
            servers[key] = value;
        }

        errors.AddRange(lineErrors.Take(Math.Max(0, MaxErrors - errors.Count)));
        format = Combine(format, SubscriptionFormat.Base64ShareLinks);
        return true;
    }

    private static bool ContainsSupportedLink(string value)
    {
        return ShareLinkParser.IsSupportedLink(value.Trim()) || ExtractLinksFromLine(value).Count > 0;
    }

    private static List<string> ExtractLinksFromLine(string line)
    {
        var result = new List<string>();
        var schemes = new[] { "vless://", "vmess://", "trojan://", "ss://" };
        var current = 0;
        while (current < line.Length)
        {
            var next = schemes
                .Select(scheme => (Scheme: scheme, Index: line.IndexOf(scheme, current, StringComparison.OrdinalIgnoreCase)))
                .Where(static match => match.Index >= 0)
                .OrderBy(static match => match.Index)
                .FirstOrDefault();

            if (next.Scheme is null)
            {
                break;
            }

            var start = next.Index;
            var end = line.IndexOfAny([' ', '\t', '\r', '\n', '"', '\'', '<', '>'], start + next.Scheme.Length);
            if (end < 0)
            {
                end = line.Length;
            }

            var link = line[start..end].Trim().TrimEnd(',', ';', ')', ']', '}');
            if (link.Length > 0)
            {
                result.Add(link);
            }

            current = Math.Max(start + next.Scheme.Length, end);
        }

        return result;
    }

    private static ServerConfig ApplySource(ServerConfig server, string? source, string? sourceId)
    {
        var sources = server.Sources.ToList();
        if (!string.IsNullOrWhiteSpace(source) && !sources.Contains(source, StringComparer.OrdinalIgnoreCase))
        {
            sources.Add(source);
        }

        return server with
        {
            Source = source ?? server.Source,
            SourceId = sourceId ?? server.SourceId,
            Sources = sources,
        };
    }

    private static void Add(Dictionary<string, ServerConfig> servers, ServerConfig incoming)
    {
        if (!servers.TryGetValue(incoming.Id, out var existing))
        {
            servers[incoming.Id] = incoming;
            return;
        }

        var sources = existing.Sources.Concat(incoming.Sources).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var risks = existing.RiskFlags.Concat(incoming.RiskFlags).Distinct().ToList();
        servers[incoming.Id] = existing with
        {
            DisplayName = string.IsNullOrWhiteSpace(existing.DisplayName) ? incoming.DisplayName : existing.DisplayName,
            Country = existing.Country ?? incoming.Country,
            CountryName = existing.CountryName ?? incoming.CountryName,
            Source = existing.Source ?? incoming.Source,
            SourceId = existing.SourceId ?? incoming.SourceId,
            RawLink = existing.RawLink ?? incoming.RawLink,
            Sources = sources,
            RiskFlags = risks,
        };
    }

    private static void AddError(List<SubscriptionParseError> errors, string message, int? lineNumber = null)
    {
        if (errors.Count >= MaxErrors)
        {
            return;
        }

        errors.Add(new SubscriptionParseError { Message = message, LineNumber = lineNumber });
    }

    private static SubscriptionFormat Combine(SubscriptionFormat current, SubscriptionFormat added)
    {
        if (current == SubscriptionFormat.Empty)
        {
            return added;
        }

        return current == added ? current : SubscriptionFormat.Mixed;
    }
}
