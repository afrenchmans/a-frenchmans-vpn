using VpnClient.Core.Models;

namespace VpnClient.Core.Checking;

public sealed record ServerCheckOptions
{
    /// <summary>
    /// Every HTTP 204 verification target that must pass for a successful check.
    /// </summary>
    public IReadOnlyList<Uri> VerificationUrls { get; init; } = VerificationDefaults.Urls;

    public Uri? ProxyUri { get; init; }

    public Func<ServerConfig, Uri?>? ProxyResolver { get; init; }

    public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(3);

    public TimeSpan RequestTimeout { get; init; } = TimeSpan.FromSeconds(8);

    public TimeSpan SpeedTimeout { get; init; } = TimeSpan.FromSeconds(15);

    public TimeSpan OverallTimeout { get; init; } = TimeSpan.FromSeconds(45);

    public int MaxConcurrency { get; init; } = 8;

    /// <summary>
    /// Total HTTP verification probes per successful check (the first verification
    /// plus follow-up probes). More than one probe measures stability and jitter.
    /// </summary>
    public int StabilityProbes { get; init; } = 3;

    public bool CheckSpeed { get; init; } = true;

    public bool CheckUpload { get; init; }

    public Uri? DownloadSpeedUrl { get; init; }

    public Uri? UploadSpeedUrl { get; init; }

    public int SpeedSampleBytes { get; init; } = 512 * 1024;

    /// <summary>
    /// How long a stored download/upload sample is reused before the next check measures
    /// speed again. Applies to both automatic background checks of working servers and
    /// interactive L2 checks.
    /// </summary>
    public TimeSpan SpeedRefreshInterval { get; init; } = TimeSpan.FromHours(12);

    public string? SourceName { get; init; }

    public void Validate()
    {
        if (ConnectTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(ConnectTimeout));
        }

        if (RequestTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(RequestTimeout));
        }

        if (SpeedTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(SpeedTimeout));
        }

        if (OverallTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(OverallTimeout));
        }

        if (MaxConcurrency <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(MaxConcurrency));
        }

        if (StabilityProbes is <= 0 or > 10)
        {
            throw new ArgumentOutOfRangeException(nameof(StabilityProbes));
        }

        if (SpeedSampleBytes <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(SpeedSampleBytes));
        }

        if (SpeedRefreshInterval <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(SpeedRefreshInterval));
        }

        if (VerificationUrls is null || VerificationUrls.Count == 0)
        {
            throw new ArgumentException("At least one verification URL is required.", nameof(VerificationUrls));
        }

        foreach (var verificationUrl in VerificationUrls)
        {
            if (verificationUrl is null)
            {
                throw new ArgumentException("Verification URL cannot be null.", nameof(VerificationUrls));
            }

            ValidateHttpUri(verificationUrl, nameof(VerificationUrls));
        }

        if (DownloadSpeedUrl is not null)
        {
            ValidateHttpUri(DownloadSpeedUrl, nameof(DownloadSpeedUrl));
        }

        if (UploadSpeedUrl is not null)
        {
            ValidateHttpUri(UploadSpeedUrl, nameof(UploadSpeedUrl));
        }
    }

    private static void ValidateHttpUri(Uri uri, string name)
    {
        if (!uri.IsAbsoluteUri || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new ArgumentException("Only HTTP/HTTPS check URLs are supported.", name);
        }
    }
}
