using VpnClient.Core.Security;

namespace VpnClient.Tests.Security;

public sealed class WindowsDpapiSecretProtectorTests
{
    [Fact]
    public void ProtectedSecretRoundTripsAndCiphertextDoesNotContainPlaintext()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var protector = new WindowsDpapiSecretProtector();
        const string secret = "vless://11111111-1111-4111-8111-111111111111@example.com:443";

        var protectedValue = protector.Protect(secret);

        Assert.StartsWith("dpapi:v1:", protectedValue);
        Assert.DoesNotContain(secret, protectedValue, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(secret, protector.Unprotect(protectedValue));
    }
}
