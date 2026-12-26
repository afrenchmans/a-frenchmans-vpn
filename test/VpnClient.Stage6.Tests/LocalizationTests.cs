using System.Reflection;
using VpnClient.UI.Services;

namespace VpnClient.Stage6.Tests;

public sealed class LocalizationTests
{
    [Fact]
    public void AllLocalizationDictionariesHaveIdenticalKeys()
    {
        var ru = ReadDictionary("Ru");
        var en = ReadDictionary("En");
        var fr = ReadDictionary("Fr");
        var de = ReadDictionary("De");
        var keys = ru.Keys.Intersect(en.Keys).ToHashSet(StringComparer.OrdinalIgnoreCase);

        Assert.Contains("Autostart", keys);
        Assert.Contains("KillSwitchDescription", keys);
        Assert.Contains("DisconnectPending", keys);
        Assert.Contains("QuickServerHint", keys);
        Assert.Contains("OperationTimedOut", keys);
        Assert.Contains("CheckingServer", keys);
        Assert.Contains("CheckingServers", keys);
        Assert.Equal(404, keys.Count);

        var expected = ru.Keys.Order(StringComparer.OrdinalIgnoreCase).ToArray();
        Assert.Equal(expected, en.Keys.Order(StringComparer.OrdinalIgnoreCase));
        Assert.Equal(expected, fr.Keys.Order(StringComparer.OrdinalIgnoreCase));
        Assert.Equal(expected, de.Keys.Order(StringComparer.OrdinalIgnoreCase));
        Assert.All(new[] { ru, en, fr, de }, dictionary =>
            Assert.All(dictionary.Values, value => Assert.False(string.IsNullOrWhiteSpace(value))));
    }

    [Fact]
    public void SetLanguageSupportsRussianEnglishFrenchAndGerman()
    {
        var service = LocalizationService.Instance;
        var original = service.Language;
        try
        {
            Assert.Equal(
                [LocalizationService.Russian, LocalizationService.English, LocalizationService.French, LocalizationService.German],
                LocalizationService.SupportedLanguages);

            service.SetLanguage(LocalizationService.French);
            Assert.Equal(LocalizationService.French, service.Language);
            Assert.Equal("Tableau de bord", service.T("Dashboard"));

            service.SetLanguage(LocalizationService.German);
            Assert.Equal(LocalizationService.German, service.Language);
            Assert.Equal("Übersicht", service.T("Dashboard"));

            service.SetLanguage("EN");
            Assert.Equal(LocalizationService.English, service.Language);
            Assert.Equal("Dashboard", service.T("Dashboard"));

            service.SetLanguage("fr");
            Assert.Equal(LocalizationService.French, service.Language);

            service.SetLanguage("xx");
            Assert.Equal(LocalizationService.Russian, service.Language);
        }
        finally
        {
            service.SetLanguage(original);
        }
    }

    private static Dictionary<string, string> ReadDictionary(string fieldName)
    {
        var field = typeof(LocalizationService).GetField(fieldName, BindingFlags.NonPublic | BindingFlags.Static)
            ?? throw new InvalidOperationException(fieldName + " dictionary missing.");
        return (Dictionary<string, string>)field.GetValue(null)!;
    }
}
