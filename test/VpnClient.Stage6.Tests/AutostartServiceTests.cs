using VpnClient.UI.Services;

namespace VpnClient.Stage6.Tests;

public sealed class AutostartServiceTests
{
    [Fact]
    public void StartupCommandQuotesFullPathAndAddsMinimizedArgument()
    {
        var command = WindowsAutostartService.BuildStartupCommand(@"C:\Program Files\VpnClient\FrenchmansVpn.exe");

        Assert.Equal(@"""C:\Program Files\VpnClient\FrenchmansVpn.exe"" --minimized", command);
    }

    [Fact]
    public void StartupCommandExpandsRelativePathWithoutAllowingEmbeddedQuotes()
    {
        var rooted = Path.GetFullPath("FrenchmansVpn.exe");
        var command = WindowsAutostartService.BuildStartupCommand("FrenchmansVpn.exe");

        Assert.Equal("\"" + rooted + "\" --minimized", command);
        Assert.DoesNotContain("\"\"", command, StringComparison.Ordinal);
    }

    [Fact]
    public void AutostartUsesCurrentUserRunKeyNotMachineKey()
    {
        Assert.Equal("VpnClient", WindowsAutostartService.ValueName);
        Assert.Equal(@"Software\Microsoft\Windows\CurrentVersion\Run", WindowsAutostartService.RunKeyPath);
        Assert.Equal("--minimized", WindowsAutostartService.MinimizedArgument);
    }
}
