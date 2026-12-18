using System.Security.Cryptography;

namespace VpnClient.Core.Security;

public static class CoreArtifactVerifier
{
    public static void VerifySha256(string path, string expectedSha256)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentException.ThrowIfNullOrWhiteSpace(expectedSha256);

        var expected = expectedSha256.Trim();
        if (expected.Length != 64 || expected.Any(static c => !Uri.IsHexDigit(c)))
        {
            throw new ArgumentException("Expected SHA-256 must be 64 hexadecimal characters.", nameof(expectedSha256));
        }

        using var stream = File.OpenRead(path);
        var actual = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
        if (!CryptographicOperations.FixedTimeEquals(
                Convert.FromHexString(actual),
                Convert.FromHexString(expected.ToLowerInvariant())))
        {
            throw new InvalidOperationException("Core artifact SHA-256 mismatch.");
        }
    }
}
