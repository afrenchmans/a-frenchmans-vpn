using System.Text.Json;
using VpnClient.Core.Models;
using VpnClient.Core.SingBox;
using VpnClient.Core.SplitTunneling;

namespace VpnClient.Tests.SplitTunneling;

internal static class SplitTunnelingTestHelpers
{
    public static JsonElement RenderServer(SplitTunnelingOptions splitTunneling, bool blockIpv6 = true)
    {
        var server = new ServerConfig
        {
            Id = "a",
            Protocol = ServerProtocol.VLess,
            Host = "example.com",
            Port = 443,
            DisplayName = "a",
            Parameters = new() { ["uuid"] = "11111111-1111-4111-8111-111111111111", ["encryption"] = "none" },
        };
        var json = SingBoxConfigRenderer.Render(server, new SingBoxRenderOptions
        {
            BlockIpv6 = blockIpv6,
            SplitTunneling = splitTunneling,
        });
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    public static bool IsPrivateRule(JsonElement rule) =>
        rule.TryGetProperty("ip_is_private", out var value) && value.GetBoolean();

    public static bool HasRuleSet(JsonElement rule, string tag)
    {
        if (!rule.TryGetProperty("rule_set", out var value))
        {
            return false;
        }

        return value.ValueKind == JsonValueKind.String
            ? value.GetString() == tag
            : value.EnumerateArray().Any(item => item.GetString() == tag);
    }

    public static int FindRuleIndex(List<JsonElement> rules, string property, string value) =>
        rules.FindIndex(rule => rule.TryGetProperty(property, out var array)
            && array.ValueKind == JsonValueKind.Array
            && array.EnumerateArray().Any(item => item.GetString() == value));

    public static int FindRuleSetIndex(List<JsonElement> rules, string tag) =>
        rules.FindIndex(rule => HasRuleSet(rule, tag));

    public static int FindPrivateRuleIndex(List<JsonElement> rules) =>
        rules.FindIndex(static rule => IsPrivateRule(rule));
}
