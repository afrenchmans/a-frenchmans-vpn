using VpnClient.Core.Models;

namespace VpnClient.Core.Checking;

public sealed record RatingWeights
{
    public double Latency { get; init; } = 0.4;

    public double Speed { get; init; } = 0.25;

    public double Stability { get; init; } = 0.35;

    public void Validate()
    {
        if (Latency < 0 || Speed < 0 || Stability < 0 || Math.Abs(Latency + Speed + Stability - 1.0) > 0.0001)
        {
            throw new ArgumentException("Rating weights must be non-negative and sum to 1.");
        }
    }
}

public sealed record ServerRatingOptions
{
    public int HistoryWindow { get; init; } = 20;

    public int MinimumSamplesForConfidence { get; init; } = 5;

    public double MaxLatencyMs { get; init; } = 1000;

    public double DownloadSpeedTargetKbps { get; init; } = 10_000;

    public double UploadSpeedTargetKbps { get; init; } = 5_000;

    /// <summary>
    /// Bounds how many candidates a checked best-server lookup probes. The full candidate
    /// list is still ranked and kept for failover; only the live check pass is capped so
    /// "connect best" cannot spend minutes probing hundreds of public servers.
    /// </summary>
    public int MaxServersToCheck { get; init; } = 16;

    public RatingWeights Weights { get; init; } = new();

    public void Validate()
    {
        if (HistoryWindow <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(HistoryWindow));
        }

        if (MinimumSamplesForConfidence <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(MinimumSamplesForConfidence));
        }

        if (MaxServersToCheck <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(MaxServersToCheck));
        }

        if (MaxLatencyMs <= 0 || DownloadSpeedTargetKbps <= 0 || UploadSpeedTargetKbps <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(MaxLatencyMs));
        }

        Weights.Validate();
    }
}

public sealed record ServerRating
{
    public required string ServerId { get; init; }

    public double Score { get; init; }

    public double LatencyScore { get; init; }

    public double SpeedScore { get; init; }

    public double StabilityScore { get; init; }

    public double RiskPenalty { get; init; }

    public int SampleCount { get; init; }

    public int RecentSuccesses { get; init; }

    public int RecentFailures { get; init; }

    public int ConsecutiveFailures { get; init; }

    public double SuccessRate { get; init; }

    public double Confidence { get; init; }

    public double? P50LatencyMs { get; init; }

    public double? P90LatencyMs { get; init; }

    public double? JitterMs { get; init; }

    public double? DownloadKbps { get; init; }

    public double? UploadKbps { get; init; }

    public DateTimeOffset? LastCheckedAt { get; init; }

    public DateTimeOffset? LastSuccessAt { get; init; }

    public bool IsReachable => RecentSuccesses > 0;
}

public static class ServerRatingCalculator
{
    public static ServerRating Calculate(ServerConfig server, IEnumerable<CheckResult> history, ServerRatingOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(server);
        ArgumentNullException.ThrowIfNull(history);
        var settings = options ?? new ServerRatingOptions();
        settings.Validate();

        var recent = history
            .Where(result => result.ServerId == server.Id)
            .OrderByDescending(static result => result.CheckedAt)
            .Take(settings.HistoryWindow)
            .ToList();

        var successes = recent.Count(static result => result.Success);
        var failures = recent.Count - successes;
        var attempts = recent.Count;
        var successRate = attempts == 0 ? 0 : successes / (double)attempts;
        var confidence = attempts == 0 ? 0 : Math.Min(1.0, attempts / (double)settings.MinimumSamplesForConfidence);
        var consecutiveFailures = 0;
        foreach (var result in recent.OrderByDescending(static result => result.CheckedAt))
        {
            if (result.Success)
            {
                break;
            }

            consecutiveFailures++;
        }

        var latencySamples = recent
            .Where(static result => result.Success && result.LatencyMs is > 0)
            .Select(static result => (double)result.LatencyMs!.Value)
            .OrderBy(static value => value)
            .ToList();

        var p50 = Percentile(latencySamples, 0.50);
        var p90 = Percentile(latencySamples, 0.90);
        var chronologicalLatencySamples = recent
            .Where(static result => result.Success && result.LatencyMs is > 0)
            .OrderBy(static result => result.CheckedAt)
            .Select(static result => (double)result.LatencyMs!.Value)
            .ToList();
        var jitter = Jitter(chronologicalLatencySamples);
        var latencyScore = p50 is null ? 0 : Clamp(100.0 - p50.Value / settings.MaxLatencyMs * 100.0, 0, 100);

        // Bayesian smoothing prevents one lucky check from outranking stable history.
        var stabilityScore = attempts == 0 ? 0 : (successes + 1.0) / (attempts + 2.0) * 100.0;

        var downloadSamples = recent
            .Where(static result => result.Success && result.DownloadKbps is > 0)
            .Select(static result => result.DownloadKbps!.Value)
            .ToList();
        var uploadSamples = recent
            .Where(static result => result.Success && result.UploadKbps is > 0)
            .Select(static result => result.UploadKbps!.Value)
            .ToList();

        var downloadScore = downloadSamples.Count == 0
            ? (double?)null
            : Clamp(Median(downloadSamples)!.Value / settings.DownloadSpeedTargetKbps * 100.0, 0, 100);
        var uploadScore = uploadSamples.Count == 0
            ? (double?)null
            : Clamp(Median(uploadSamples)!.Value / settings.UploadSpeedTargetKbps * 100.0, 0, 100);
        var speedScore = (downloadScore, uploadScore) switch
        {
            (null, null) => 0,
            ({ } download, null) => download,
            (null, { } upload) => upload,
            ({ } download, { } upload) => (download + upload) / 2.0,
        };

        var riskPenalty = RiskPenalty(server);
        var rawScore = latencyScore * settings.Weights.Latency
            + speedScore * settings.Weights.Speed
            + stabilityScore * settings.Weights.Stability
            - riskPenalty;

        // Failed/no-check servers cannot outrank verified servers merely because components are zero.
        var score = attempts == 0 || successes == 0 ? 0 : Clamp(rawScore, 0, 100);
        var lastSuccess = recent.FirstOrDefault(static result => result.Success)?.CheckedAt;

        return new ServerRating
        {
            ServerId = server.Id,
            Score = score,
            LatencyScore = latencyScore,
            SpeedScore = speedScore,
            StabilityScore = stabilityScore,
            RiskPenalty = riskPenalty,
            SampleCount = attempts,
            RecentSuccesses = successes,
            RecentFailures = failures,
            ConsecutiveFailures = consecutiveFailures,
            SuccessRate = successRate,
            Confidence = confidence,
            P50LatencyMs = p50,
            P90LatencyMs = p90,
            JitterMs = jitter,
            DownloadKbps = Median(downloadSamples),
            UploadKbps = Median(uploadSamples),
            LastCheckedAt = recent.FirstOrDefault()?.CheckedAt,
            LastSuccessAt = lastSuccess,
        };
    }

    public static IReadOnlyList<ServerConfig> OrderByScore(IEnumerable<ServerConfig> servers, IReadOnlyDictionary<string, ServerRating> ratings)
    {
        ArgumentNullException.ThrowIfNull(servers);
        ArgumentNullException.ThrowIfNull(ratings);
        return servers
            .OrderByDescending(server => ratings.TryGetValue(server.Id, out var rating) ? rating.Score : 0)
            .ThenBy(server => ratings.TryGetValue(server.Id, out var rating) ? rating.P50LatencyMs ?? double.MaxValue : double.MaxValue)
            .ThenBy(static server => server.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static double RiskPenalty(ServerConfig server)
    {
        var penalty = 0.0;
        if (server.RiskFlags.Contains(ServerRisk.NoTls) || server.RiskFlags.Contains(ServerRisk.Unencrypted))
        {
            penalty += 20;
        }

        if (server.RiskFlags.Contains(ServerRisk.InsecureCertificate))
        {
            penalty += 15;
        }

        if (server.RiskFlags.Contains(ServerRisk.WeakCipher))
        {
            penalty += 10;
        }

        if (server.RiskFlags.Contains(ServerRisk.UnsupportedPlugin))
        {
            penalty += 8;
        }

        if (server.RiskFlags.Contains(ServerRisk.UnknownSource))
        {
            penalty += 5;
        }

        if (server.RiskFlags.Contains(ServerRisk.PublicServer))
        {
            penalty += 3;
        }

        return penalty;
    }

    private static double? Percentile(List<double> sortedValues, double percentile)
    {
        if (sortedValues.Count == 0)
        {
            return null;
        }

        if (sortedValues.Count == 1)
        {
            return sortedValues[0];
        }

        var position = (sortedValues.Count - 1) * percentile;
        var lower = (int)Math.Floor(position);
        var upper = (int)Math.Ceiling(position);
        if (lower == upper)
        {
            return sortedValues[lower];
        }

        var fraction = position - lower;
        return sortedValues[lower] + (sortedValues[upper] - sortedValues[lower]) * fraction;
    }

    private static double? Median(List<double> values)
    {
        if (values.Count == 0)
        {
            return null;
        }

        var sorted = values.OrderBy(static value => value).ToList();
        return Percentile(sorted, 0.5);
    }

    private static double? Jitter(List<double> chronologicalValues)
    {
        if (chronologicalValues.Count < 2)
        {
            return null;
        }

        var totalDifference = 0.0;
        for (var index = 1; index < chronologicalValues.Count; index++)
        {
            totalDifference += Math.Abs(chronologicalValues[index] - chronologicalValues[index - 1]);
        }

        return totalDifference / (chronologicalValues.Count - 1);
    }

    private static double Clamp(double value, double min, double max) => Math.Min(max, Math.Max(min, value));
}
