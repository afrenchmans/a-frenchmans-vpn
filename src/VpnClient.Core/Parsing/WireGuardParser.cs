using VpnClient.Core.Models;

namespace VpnClient.Core.Parsing;

public static class WireGuardParser
{
    public static bool LooksLikeWireGuard(string content)
    {
        var hasInterface = false;
        var hasPeer = false;
        foreach (var rawLine in content.Replace("\r\n", "\n").Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Equals("[Interface]", StringComparison.OrdinalIgnoreCase))
            {
                hasInterface = true;
            }
            else if (line.Equals("[Peer]", StringComparison.OrdinalIgnoreCase))
            {
                hasPeer = true;
            }
        }

        return hasInterface && hasPeer;
    }

    public static IReadOnlyList<ServerConfig> Parse(
        string content,
        string? displayName = null,
        string? source = null,
        string? sourceId = null)
    {
        var interfaceValues = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var peers = new List<Dictionary<string, string>>();
        Dictionary<string, string>? currentPeer = null;
        var inInterface = false;

        foreach (var rawLine in content.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('#') || line.StartsWith(';'))
            {
                continue;
            }

            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                var section = line[1..^1].Trim();
                if (section.Equals("Interface", StringComparison.OrdinalIgnoreCase))
                {
                    inInterface = true;
                    currentPeer = null;
                }
                else if (section.Equals("Peer", StringComparison.OrdinalIgnoreCase))
                {
                    inInterface = false;
                    currentPeer = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    peers.Add(currentPeer);
                }
                else
                {
                    inInterface = false;
                    currentPeer = null;
                }

                continue;
            }

            var equals = line.IndexOf('=');
            if (equals <= 0)
            {
                continue;
            }

            var key = line[..equals].Trim();
            var value = StripInlineComment(line[(equals + 1)..].Trim());
            if (value.Length == 0)
            {
                continue;
            }

            if (inInterface)
            {
                interfaceValues[key] = value;
            }
            else if (currentPeer is not null)
            {
                currentPeer[key] = value;
            }
        }

        if (!interfaceValues.TryGetValue("PrivateKey", out var privateKey) || !IsWireGuardKey(privateKey))
        {
            throw new FormatException("Missing or invalid WireGuard PrivateKey.");
        }

        var localAddresses = SplitList(Get(interfaceValues, "Address", "Addresses") ?? string.Empty);
        if (localAddresses.Count == 0)
        {
            throw new FormatException("WireGuard Address is required.");
        }

        var dnsServers = SplitList(Get(interfaceValues, "DNS", "Dns") ?? string.Empty);
        var mtu = Get(interfaceValues, "MTU", "Mtu");
        var baseName = string.IsNullOrWhiteSpace(displayName) ? "WireGuard" : displayName.Trim();
        var servers = new List<ServerConfig>();

        for (var index = 0; index < peers.Count; index++)
        {
            var peer = peers[index];
            if (!peer.TryGetValue("PublicKey", out var publicKey) || !IsWireGuardKey(publicKey))
            {
                throw new FormatException("Missing or invalid WireGuard PublicKey.");
            }

            if (!peer.TryGetValue("Endpoint", out var endpoint) || !TryParseEndpoint(endpoint, out var host, out var port))
            {
                throw new FormatException("Missing or invalid WireGuard Endpoint.");
            }

            var parameters = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["private_key"] = privateKey,
                ["public_key"] = publicKey,
                ["local_address"] = string.Join(",", localAddresses),
            };

            if (peer.TryGetValue("PresharedKey", out var presharedKey) || peer.TryGetValue("PreSharedKey", out presharedKey))
            {
                if (!IsWireGuardKey(presharedKey))
                {
                    throw new FormatException("Invalid WireGuard PreSharedKey.");
                }

                parameters["pre_shared_key"] = presharedKey;
            }

            if (dnsServers.Count > 0)
            {
                parameters["dns"] = string.Join(",", dnsServers);
            }

            if (!string.IsNullOrWhiteSpace(mtu))
            {
                if (!int.TryParse(mtu, out var mtuValue) || mtuValue <= 0)
                {
                    throw new FormatException("Invalid WireGuard MTU.");
                }

                parameters["mtu"] = mtuValue.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }

            var allowedIps = SplitList(Get(peer, "AllowedIPs", "AllowedIps", "AllowedIp") ?? string.Empty);
            if (allowedIps.Count > 0)
            {
                parameters["allowed_ips"] = string.Join(",", allowedIps);
            }

            var keepalive = Get(peer, "PersistentKeepalive", "PersistentKeepaliveSeconds", "Keepalive");
            if (!string.IsNullOrWhiteSpace(keepalive))
            {
                if (!int.TryParse(keepalive, out var keepaliveValue) || keepaliveValue < 0)
                {
                    throw new FormatException("Invalid WireGuard PersistentKeepalive.");
                }

                parameters["keepalive"] = keepaliveValue.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }

            if (peer.TryGetValue("Reserved", out var reserved) && !string.IsNullOrWhiteSpace(reserved))
            {
                parameters["reserved"] = reserved.Replace(" ", string.Empty);
            }

            var display = peers.Count == 1 ? baseName : $"{baseName} peer {index + 1}";
            var now = DateTimeOffset.UtcNow;
            servers.Add(new ServerConfig
            {
                Id = ServerIdentity.CreateId(ServerProtocol.WireGuard, host, port, parameters),
                Protocol = ServerProtocol.WireGuard,
                Host = ServerIdentity.NormalizeHost(host),
                Port = port,
                DisplayName = display,
                Source = source,
                SourceId = sourceId,
                RawLink = content,
                Parameters = parameters,
                Country = TryCountry(display),
                CountryName = TryCountry(display),
                AddedAt = now,
                FirstSeenAt = now,
                LastSeenAt = now,
                Sources = source is null ? [] : [source],
            });
        }

        if (servers.Count == 0)
        {
            throw new FormatException("No WireGuard peers found.");
        }

        return servers;
    }

    public static ServerConfig ParseSingle(string content, string? displayName = null, string? source = null, string? sourceId = null)
    {
        var servers = Parse(content, displayName, source, sourceId);
        return servers[0];
    }

    private static bool IsWireGuardKey(string value)
    {
        try
        {
            var normalized = value.Trim();
            return Convert.FromBase64String(normalized).Length == 32;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static bool TryParseEndpoint(string endpoint, out string host, out int port)
    {
        host = string.Empty;
        port = 0;
        endpoint = endpoint.Trim();

        string portText;
        if (endpoint[0] == '[')
        {
            var close = endpoint.IndexOf(']');
            if (close <= 1 || close + 1 >= endpoint.Length || endpoint[close + 1] != ':')
            {
                return false;
            }

            host = endpoint[1..close];
            portText = endpoint[(close + 2)..];
        }
        else
        {
            var colon = endpoint.LastIndexOf(':');
            if (colon <= 0 || colon == endpoint.Length - 1)
            {
                return false;
            }

            host = endpoint[..colon].Trim();
            portText = endpoint[(colon + 1)..].Trim();
        }

        return ServerIdentity.IsValidHost(host)
            && int.TryParse(portText, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out port)
            && ServerIdentity.IsValidPort(port);
    }

    private static List<string> SplitList(string value)
    {
        return value
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(static item => !string.IsNullOrWhiteSpace(item))
            .ToList();
    }

    private static string? Get(Dictionary<string, string> values, params string[] keys)
    {
        foreach (var key in keys)
        {
            if (values.TryGetValue(key, out var value))
            {
                return value;
            }
        }

        return null;
    }

    private static string StripInlineComment(string value)
    {
        var hash = value.IndexOf('#');
        var semicolon = value.IndexOf(';');
        var comment = hash < 0 ? semicolon : semicolon < 0 ? hash : Math.Min(hash, semicolon);
        return comment < 0 ? value.Trim() : value[..comment].Trim();
    }

    private static string? TryCountry(string name)
    {
        if (name.Length >= 4
            && name[0] == '['
            && name[3] == ']'
            && char.IsLetter(name[1])
            && char.IsLetter(name[2]))
        {
            return name[1..3].ToUpperInvariant();
        }

        var runes = name.EnumerateRunes().Take(2).ToList();
        if (runes.Count == 2
            && runes[0].Value is >= 0x1F1E6 and <= 0x1F1FF
            && runes[1].Value is >= 0x1F1E6 and <= 0x1F1FF)
        {
            var a = (char)('A' + runes[0].Value - 0x1F1E6);
            var b = (char)('A' + runes[1].Value - 0x1F1E6);
            return string.Concat(a, b);
        }

        return null;
    }
}
