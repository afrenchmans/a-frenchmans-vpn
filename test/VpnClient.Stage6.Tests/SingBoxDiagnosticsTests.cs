using VpnClient.Service.CoreProcess;

namespace VpnClient.Stage6.Tests;

public sealed class SingBoxDiagnosticsTests
{
    [Fact]
    public void CleanDiagnosticTextStripsAnsiConfigPathsSecretsAndWhitespace()
    {
        const string raw = "\u001b[31mFATAL[0000]\u001b[0m decode config at C:\\ProgramData\\VpnClient\\runtime\\probes\\abc\\sing-box-runtime.json: "
            + "initialize outbound[0]: password=supersecret uuid=11111111-1111-4111-8111-111111111111 chrome\n  next   line";

        var cleaned = SingBoxProcess.CleanDiagnosticText(raw);

        Assert.DoesNotContain("\u001b", cleaned, StringComparison.Ordinal);
        Assert.DoesNotContain("probes\\abc", cleaned, StringComparison.Ordinal);
        Assert.DoesNotContain("supersecret", cleaned, StringComparison.Ordinal);
        Assert.DoesNotContain("11111111-1111", cleaned, StringComparison.Ordinal);
        Assert.DoesNotContain("\n", cleaned, StringComparison.Ordinal);
        Assert.Contains("decode config:", cleaned);
        Assert.Contains("FATAL[0000]", cleaned);
        Assert.Contains("next line", cleaned);
    }

    [Fact]
    public void CleanDiagnosticTextTruncatesToLimit()
    {
        var cleaned = SingBoxProcess.CleanDiagnosticText(string.Concat(Enumerable.Repeat("ab ", 200)), maxLength: 40);

        Assert.Equal(40, cleaned.Length);
        Assert.EndsWith("…", cleaned, StringComparison.Ordinal);
    }

    [Fact]
    public void CleanDiagnosticTextHandlesEmptyValues()
    {
        Assert.Equal(string.Empty, SingBoxProcess.CleanDiagnosticText(null));
        Assert.Equal(string.Empty, SingBoxProcess.CleanDiagnosticText(" \r\n\t "));
    }
}
