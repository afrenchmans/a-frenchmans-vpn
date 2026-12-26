using System.Reflection;
using VpnClient.Contracts;
using VpnClient.Service.Connection;

namespace VpnClient.Stage6.Tests;

public sealed class FailoverPolicyTests
{
    private static readonly MethodInfo ShouldFailOverMethod = typeof(ConnectionManager).GetMethod(
        "ShouldFailOver",
        BindingFlags.NonPublic | BindingFlags.Static)
        ?? throw new InvalidOperationException("ShouldFailOver method missing.");

    private static readonly MethodInfo ConvertExceptionMethod = typeof(ConnectionManager).GetMethod(
        "ConvertException",
        BindingFlags.NonPublic | BindingFlags.Static)
        ?? throw new InvalidOperationException("ConvertException method missing.");

    [Theory]
    [InlineData(nameof(TunnelFailureKind.VerificationFailed), true)]
    [InlineData(nameof(TunnelFailureKind.ServerCheckFailed), true)]
    [InlineData(nameof(TunnelFailureKind.CoreStartFailed), true)]
    [InlineData(nameof(TunnelFailureKind.RouteOrDnsFailed), true)]
    [InlineData(nameof(TunnelFailureKind.InvalidConfig), true)]
    [InlineData(nameof(TunnelFailureKind.AdminRequired), false)]
    [InlineData(nameof(TunnelFailureKind.CoreMissing), false)]
    [InlineData(nameof(TunnelFailureKind.WintunMissing), false)]
    [InlineData(nameof(TunnelFailureKind.Unauthorized), false)]
    [InlineData(nameof(TunnelFailureKind.Canceled), false)]
    public void ServerLevelFailuresFailOverButGlobalInfrastructureFailuresDoNot(string code, bool expected)
    {
        var exception = new VpnConnectionException(code, "safe test");
        var result = (bool)ShouldFailOverMethod.Invoke(obj: null, parameters: [exception])!;

        Assert.Equal(expected, result);
    }

    [Fact]
    public void CancellationAndNonVpnFailuresFollowSafePolicy()
    {
        Assert.False((bool)ShouldFailOverMethod.Invoke(null, [new OperationCanceledException()])!);
        Assert.True((bool)ShouldFailOverMethod.Invoke(null, [new InvalidOperationException("safe test")])!);
    }

    [Fact]
    public void ConvertExceptionMapsSafeSanitizedDiagnostics()
    {
        var notSupported = Convert(new NotSupportedException("Unsupported sing-box V2Ray transport: xhttp."));
        Assert.Equal(nameof(TunnelFailureKind.Unsupported), notSupported.Code);
        Assert.Contains("xhttp", notSupported.Message);

        var invalidOperation = Convert(new InvalidOperationException(
            "sing-box rejected generated configuration: decode config at C:\\ProgramData\\VpnClient\\runtime\\probes\\abc\\sing-box-runtime.json: "
            + "FATAL[0000] unknown uTLS fingerprint: unsafe\n password=secret123"));
        Assert.Equal(nameof(TunnelFailureKind.CoreStartFailed), invalidOperation.Code);
        Assert.DoesNotContain("probes\\abc", invalidOperation.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("secret123", invalidOperation.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("\n", invalidOperation.Message, StringComparison.Ordinal);
        Assert.Contains("unknown uTLS fingerprint", invalidOperation.Message);

        var argument = Convert(new ArgumentException("Missing required server parameter: public_key."));
        Assert.Equal(nameof(TunnelFailureKind.InvalidConfig), argument.Code);
        Assert.Contains("public_key", argument.Message);

        var missing = Convert(new FileNotFoundException("secret path"));
        Assert.Equal(nameof(TunnelFailureKind.CoreMissing), missing.Code);
        Assert.DoesNotContain("secret path", missing.Message);
    }

    private static VpnConnectionException Convert(Exception exception)
    {
        return (VpnConnectionException)ConvertExceptionMethod.Invoke(null, [exception])!;
    }
}
