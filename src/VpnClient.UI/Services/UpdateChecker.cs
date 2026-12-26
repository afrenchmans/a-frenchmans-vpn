using System.Globalization;
using System.Net.Http;
using System.Text.Json;

namespace VpnClient.UI.Services;

public sealed record UpdateCheckResult(
    bool Succeeded,
    bool IsUpdateAvailable,
    string CurrentVersion,
    string? LatestVersion,
    string? ReleaseUrl,
    string? Error);

public interface IUpdateChecker
{
    Task<UpdateCheckResult> CheckAsync(string currentVersion, CancellationToken cancellationToken = default);
}

/// <summary>
/// Проверка обновлений через GitHub Releases API (последний опубликованный релиз).
/// Сетевые ошибки не выбрасываются наружу: возвращается результат с Succeeded=false.
/// </summary>
public sealed class UpdateChecker : IUpdateChecker
{
    public const string RepositoryUrl = "https://github.com/afrenchmans/a-frenchmans-vpn";
    public const string ReleasesUrl = RepositoryUrl + "/releases";
    public const string LatestReleasePageUrl = ReleasesUrl + "/latest";
    public const string LatestReleaseApiUrl = "https://api.github.com/repos/afrenchmans/a-frenchmans-vpn/releases/latest";

    private static readonly HttpClient SharedHttpClient = CreateHttpClient();

    private readonly HttpClient _httpClient;
    private readonly Uri _latestReleaseApi;

    public UpdateChecker()
        : this(SharedHttpClient, new Uri(LatestReleaseApiUrl))
    {
    }

    public UpdateChecker(HttpClient httpClient, Uri latestReleaseApi)
    {
        _httpClient = httpClient;
        _latestReleaseApi = latestReleaseApi;
    }

    public async Task<UpdateCheckResult> CheckAsync(string currentVersion, CancellationToken cancellationToken = default)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, _latestReleaseApi);
            request.Headers.UserAgent.ParseAdd("FrenchmansVpn/" + AppVersion.Release);
            request.Headers.Accept.ParseAdd("application/vnd.github+json");
            using var response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return Failed(currentVersion, "HTTP " + ((int)response.StatusCode).ToString(CultureInfo.InvariantCulture));
            }

            var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            return Parse(json, currentVersion);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return Failed(currentVersion, string.Empty);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or JsonException or InvalidOperationException)
        {
            return Failed(currentVersion, IpcService.Sanitize(ex.Message) ?? string.Empty);
        }
    }

    /// <summary>Разбор JSON ответа GitHub releases/latest и вычисление доступности обновления.</summary>
    public static UpdateCheckResult Parse(string json, string currentVersion)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return Failed(currentVersion, "Empty response.");
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            var tag = root.TryGetProperty("tag_name", out var tagProperty) && tagProperty.ValueKind == JsonValueKind.String
                ? tagProperty.GetString()
                : root.TryGetProperty("name", out var nameProperty) && nameProperty.ValueKind == JsonValueKind.String
                    ? nameProperty.GetString()
                    : null;
            var releaseUrl = root.TryGetProperty("html_url", out var urlProperty) && urlProperty.ValueKind == JsonValueKind.String
                ? urlProperty.GetString()
                : null;
            if (string.IsNullOrWhiteSpace(tag))
            {
                return Failed(currentVersion, "Release tag is missing.");
            }

            return Evaluate(currentVersion, tag, releaseUrl);
        }
        catch (JsonException ex)
        {
            return Failed(currentVersion, IpcService.Sanitize(ex.Message) ?? "Invalid JSON.");
        }
    }

    public static UpdateCheckResult Evaluate(string currentVersion, string? latestTag, string? releaseUrl)
    {
        var current = NormalizeVersion(currentVersion);
        var latest = NormalizeVersion(latestTag);
        if (current.Length == 0 || !TryParseVersion(current, out _))
        {
            return Failed(currentVersion, "Invalid current version.");
        }

        if (latest.Length == 0 || !TryParseVersion(latest, out _))
        {
            return Failed(currentVersion, "Invalid release tag.");
        }

        var available = CompareReleaseVersions(latest, current) > 0;
        var url = string.IsNullOrWhiteSpace(releaseUrl) ? ReleasesUrl : releaseUrl.Trim();
        return new UpdateCheckResult(true, available, current, latest, url, null);
    }

    /// <summary>Сравнивает версии в формате X.Y.Z (ведущая «v» и суффикс отбрасываются).</summary>
    public static int CompareReleaseVersions(string? left, string? right)
    {
        if (!TryParseVersion(NormalizeVersion(left), out var leftVersion) || !TryParseVersion(NormalizeVersion(right), out var rightVersion))
        {
            return 0;
        }

        return leftVersion.CompareTo(rightVersion);
    }

    public static string NormalizeVersion(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var normalized = value.Trim();
        if (normalized.StartsWith('v') || normalized.StartsWith('V'))
        {
            normalized = normalized[1..].Trim();
        }

        var suffix = normalized.IndexOfAny(['-', '+', ' ']);
        if (suffix >= 0)
        {
            normalized = normalized[..suffix];
        }

        return normalized;
    }

    private static bool TryParseVersion(string normalized, out Version version)
    {
        version = new Version(0, 0, 0, 0);
        if (normalized.Length == 0 || !char.IsAsciiDigit(normalized[0]))
        {
            return false;
        }

        if (!Version.TryParse(normalized, out var parsed))
        {
            return false;
        }

        version = new Version(
            Math.Max(parsed.Major, 0),
            Math.Max(parsed.Minor, 0),
            Math.Max(parsed.Build, 0),
            Math.Max(parsed.Revision, 0));
        return true;
    }

    private static UpdateCheckResult Failed(string currentVersion, string error) =>
        new(false, false, NormalizeVersion(currentVersion), null, null, error);

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        return client;
    }
}
