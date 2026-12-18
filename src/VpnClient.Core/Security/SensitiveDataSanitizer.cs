using System.Text.RegularExpressions;

namespace VpnClient.Core.Security;

public static partial class SensitiveDataSanitizer
{
    private const string Mask = "***";

    [GeneratedRegex(@"(?i)\b(?:vless|vmess|trojan|ss|wireguard|wg)://\S+")]
    private static partial Regex ShareLinkRegex();

    [GeneratedRegex(@"(?i)\b(privatekey|private_key|presharedkey|pre_shared_key|publickey|public_key|password|passwd|token|secret|uuid|id|pbk|sid|shortid|short_id|servername|sni)=([^&\s]+)")]
    private static partial Regex SensitiveQueryRegex();

    [GeneratedRegex(@"\b[A-Za-z0-9+/_-]{24,}={0,2}\b")]
    private static partial Regex LongBase64Regex();

    [GeneratedRegex(@"\b[0-9A-Fa-f]{8}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{12}\b")]
    private static partial Regex UuidRegex();

    public static string Sanitize(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        var sanitized = ShareLinkRegex().Replace(value, Mask);
        sanitized = SensitiveQueryRegex().Replace(sanitized, match => $"{match.Groups[1].Value}={Mask}");
        sanitized = UuidRegex().Replace(sanitized, Mask);
        sanitized = LongBase64Regex().Replace(sanitized, Mask);
        return sanitized.Length <= 4096 ? sanitized : sanitized[..4096];
    }
}
