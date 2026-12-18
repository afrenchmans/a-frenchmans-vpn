using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;

namespace VpnClient.Core.Security;

[SupportedOSPlatform("windows")]
public sealed class WindowsDpapiSecretProtector : ISecretProtector
{
    private const string Prefix = "dpapi:v1:";

    public string Protect(string plaintext)
    {
        ArgumentNullException.ThrowIfNull(plaintext);

        var plainBytes = Encoding.UTF8.GetBytes(plaintext);
        var protectedBytes = ProtectedData.Protect(plainBytes, optionalEntropy: null, scope: DataProtectionScope.LocalMachine);
        return Prefix + Convert.ToBase64String(protectedBytes);
    }

    public string Unprotect(string protectedText)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(protectedText);

        if (!protectedText.StartsWith(Prefix, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Unsupported protected-data format.");
        }

        try
        {
            var protectedBytes = Convert.FromBase64String(protectedText[Prefix.Length..]);
            var plainBytes = ProtectedData.Unprotect(protectedBytes, optionalEntropy: null, scope: DataProtectionScope.LocalMachine);
            return Encoding.UTF8.GetString(plainBytes);
        }
        catch (CryptographicException)
        {
            throw new InvalidOperationException("Stored secret cannot be decrypted.");
        }
        catch (FormatException)
        {
            throw new InvalidOperationException("Stored secret has invalid protected encoding.");
        }
    }
}
