using VpnClient.UI.Services;

namespace VpnClient.Stage6.Tests;

public sealed class AppVersionTests
{
    [Theory]
    [InlineData("1.0.12", "1.0.12")]
    [InlineData("1.0.12+abcdef0123", "1.0.12")]
    [InlineData(" 2.3.4 ", "2.3.4")]
    public void ResolveUsesInformationalVersionWithoutBuildMetadata(string informational, string expected)
    {
        Assert.Equal(expected, AppVersion.Resolve(informational, new Version(9, 9, 9, 0)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("+onlymetadata")]
    public void ResolveFallsBackToAssemblyVersion(string? informational)
    {
        Assert.Equal("1.2.3", AppVersion.Resolve(informational, new Version(1, 2, 3, 4)));
    }

    [Fact]
    public void DisplayExposesCurrentAssemblyRelease()
    {
        Assert.Matches(@"^\d+\.\d+\.\d+", AppVersion.Release);
        Assert.Equal("v" + AppVersion.Release, AppVersion.Display);
    }
}
