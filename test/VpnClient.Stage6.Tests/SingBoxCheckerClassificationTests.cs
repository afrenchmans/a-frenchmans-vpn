using System.ComponentModel;
using System.Reflection;
using VpnClient.Core.Checking;
using VpnClient.Service.Checking;

namespace VpnClient.Stage6.Tests;

public sealed class SingBoxCheckerClassificationTests
{
    private static readonly MethodInfo ClassifyExceptionMethod = typeof(SingBoxServerChecker).GetMethod(
        "ClassifyException",
        BindingFlags.NonPublic | BindingFlags.Static)
        ?? throw new InvalidOperationException("ClassifyException method missing.");

    [Fact]
    public void UnsupportedTransportIsReportedAsUnsupported()
    {
        var (kind, error) = Classify(new NotSupportedException("Unsupported sing-box V2Ray transport: xhttp."));

        Assert.Equal(CheckFailureKind.Unsupported, kind);
        Assert.Contains("xhttp", error, StringComparison.Ordinal);
        Assert.StartsWith("Unsupported sing-box V2Ray transport:", error, StringComparison.Ordinal);
    }

    [Fact]
    public void InvalidServerParameterIsReportedAsUnsupportedWithParameterName()
    {
        var (kind, error) = Classify(new ArgumentException("Missing required server parameter: public_key.", "server"));

        Assert.Equal(CheckFailureKind.Unsupported, kind);
        Assert.Contains("Invalid server configuration", error, StringComparison.Ordinal);
        Assert.Contains("public_key", error, StringComparison.Ordinal);
    }

    [Fact]
    public void CoreRejectionIsSanitizedAndTruncated()
    {
        var (kind, error) = Classify(new InvalidOperationException(
            "\u001b[31mFATAL[0000]\u001b[0m decode config at C:\\ProgramData\\VpnClient\\runtime\\probes\\abc\\sing-box-runtime.json: "
            + "unknown uTLS fingerprint: unsafe\n password=secret123 "
            + new string('z', 400)));

        Assert.Equal(CheckFailureKind.RequestFailed, kind);
        Assert.Contains("decode config:", error, StringComparison.Ordinal);
        Assert.Contains("unknown uTLS fingerprint", error, StringComparison.Ordinal);
        Assert.DoesNotContain("probes\\abc", error, StringComparison.Ordinal);
        Assert.DoesNotContain("secret123", error, StringComparison.Ordinal);
        Assert.DoesNotContain("\u001b", error, StringComparison.Ordinal);
        Assert.DoesNotContain("\n", error, StringComparison.Ordinal);
        Assert.True(error.Length <= 300, $"Length={error.Length}");
    }

    [Fact]
    public void ProcessAndIoErrorsHaveConcreteSafeKinds()
    {
        Assert.Equal(CheckFailureKind.Timeout, Classify(new TimeoutException("timed out")).Kind);
        Assert.Equal(CheckFailureKind.ProxyUnavailable, Classify(new Win32Exception("no access")).Kind);
        Assert.Equal(CheckFailureKind.ProxyUnavailable, Classify(new FileNotFoundException("missing")).Kind);
        Assert.Equal(CheckFailureKind.RequestFailed, Classify(new IOException("disk")).Kind);
    }

    private static (CheckFailureKind Kind, string Error) Classify(Exception exception)
    {
        var result = ClassifyExceptionMethod.Invoke(null, [exception])!;
        var resultType = result.GetType();
        var kind = (CheckFailureKind)resultType.GetField("Item1")!.GetValue(result)!;
        var error = (string)resultType.GetField("Item2")!.GetValue(result)!;
        return (kind, error);
    }
}
