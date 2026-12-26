using VpnClient.UI.Services;

namespace VpnClient.Stage6.Tests;

public sealed class CountryFlagsTests
{
    [Fact]
    public void ParseSupportsIsoCodesFlagEmojiNamesAndCombinedForm()
    {
        Assert.Equal("DE", CountryFlags.GetCountryCode("de"));
        Assert.Equal("NL", CountryFlags.GetCountryCode("Netherlands"));
        Assert.Equal("FR", CountryFlags.GetCountryCode("🇫🇷 France"));
        Assert.Equal("JP", CountryFlags.GetCountryCode("JP - Japan"));
        Assert.Equal(string.Empty, CountryFlags.GetCountryCode("Atlantis"));
        Assert.Equal(CountryFlags.Globe, CountryFlags.GetFlag(string.Empty));
        Assert.Equal("🇩🇪", CountryFlags.GetFlag("Germany"));
        Assert.Equal("🇮🇹", CountryFlags.GetFlag("IT"));
    }

    [Fact]
    public void ResolveCountryCodeUsesCountryFirstThenDisplayName()
    {
        Assert.Equal("NL", CountryFlags.ResolveCountryCode(null, "🇳🇱 Amsterdam-01"));
        Assert.Equal("DE", CountryFlags.ResolveCountryCode(string.Empty, "Германия | Frankfurt"));
        Assert.Equal("US", CountryFlags.ResolveCountryCode(null, "美国 洛杉矶"));
        Assert.Equal("FR", CountryFlags.ResolveCountryCode(null, "France Paris"));
        Assert.Equal("GB", CountryFlags.ResolveCountryCode(null, "UK-London"));
        Assert.Equal("IT", CountryFlags.ResolveCountryCode("IT", "Germany"));
        Assert.Equal(string.Empty, CountryFlags.ResolveCountryCode(null, null));
    }

    [Theory]
    [InlineData("Amsterdam-01")]
    [InlineData("Node-01")]
    [InlineData("Usable node")]
    [InlineData("Berlin")]
    [InlineData("Best server")]
    public void ResolveCountryCodeDoesNotMatchCodeInsideOrdinaryWords(string displayName)
    {
        Assert.Equal(string.Empty, CountryFlags.ResolveCountryCode(null, displayName));
    }

    [Fact]
    public void GetDisplayTextAndFormatFallBackForUnknownCountries()
    {
        Assert.Equal("DE", CountryFlags.GetDisplayText("Germany", null));
        Assert.Equal("NL", CountryFlags.GetDisplayText(null, "🇳🇱 Amsterdam-01"));
        Assert.Equal("—", CountryFlags.GetDisplayText(null, null));
        Assert.Equal("Atlantis", CountryFlags.GetDisplayText("Atlantis", null));

        Assert.Equal("🌐 —", CountryFlags.Format(null));
        Assert.Equal("🇩🇪 Germany", CountryFlags.Format("Germany"));
        Assert.Equal("🇩🇪 DE", CountryFlags.Format("DE"));
        Assert.Equal("🇩🇪 Germany", CountryFlags.Format("🇩🇪 Germany"));
        Assert.Equal("🌐 Atlantis", CountryFlags.Format("Atlantis"));
    }
}
