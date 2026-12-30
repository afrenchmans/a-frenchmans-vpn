using System.Text.Json;
using System.Text.Json.Serialization;

namespace VpnClient.UI.Services;

/// <summary>
/// Per-user настройки UI в %LocalAppData%\VpnClient\ui-settings.json.
/// Пишем атомарно; любые ошибки чтения не ломают запуск.
/// </summary>
public sealed class SettingsService
{
    private static readonly JsonSerializerOptions JsonOptions = CreateOptions();

    private readonly string _settingsPath;

    public SettingsService()
        : this(Path.Combine(
            string.IsNullOrEmpty(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData))
                ? AppContext.BaseDirectory
                : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "VpnClient",
            "ui-settings.json"))
    {
    }

    public SettingsService(string settingsPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(settingsPath);
        _settingsPath = Path.GetFullPath(settingsPath);
    }

    public UiSettings Current { get; private set; } = new();

    public string SettingsPath => _settingsPath;

    private static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true };
        options.Converters.Add(new JsonStringEnumConverter());
        return options;
    }

    public async Task LoadAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            if (!File.Exists(_settingsPath))
            {
                return;
            }

            await using var stream = File.OpenRead(_settingsPath);
            var loaded = await JsonSerializer.DeserializeAsync<UiSettings>(stream, JsonOptions, cancellationToken).ConfigureAwait(false);
            if (loaded is not null)
            {
                Current = loaded;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            Current = new UiSettings();
        }
    }

    public async Task SaveAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var directory = Path.GetDirectoryName(_settingsPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var temporary = _settingsPath + ".tmp";
            await using (var stream = File.Create(temporary))
            {
                await JsonSerializer.SerializeAsync(stream, Current, JsonOptions, cancellationToken).ConfigureAwait(false);
            }

            File.Move(temporary, _settingsPath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            // Локальные настройки не должны ломать VPN.
        }
    }

    public async Task ResetAsync(CancellationToken cancellationToken = default)
    {
        Current = new UiSettings();
        try
        {
            if (File.Exists(_settingsPath))
            {
                File.Delete(_settingsPath);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // ignore
        }

        await SaveAsync(cancellationToken).ConfigureAwait(false);
    }
}
