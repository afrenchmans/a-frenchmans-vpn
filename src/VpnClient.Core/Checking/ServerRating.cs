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

    /// <summary>Weight multiplier for each older check when calculating reliability (1 = equal weight).</summary>
    public double RecencyDecay { get; init; } = 0.8;

    /// <summary>Latency jitter (ms) at which the stability consistency factor halves.</summary>
    public double JitterToleranceMs { get; init; } = 200;

    /// <summary>Stability multiplier applied for each consecutive failure at the newest end of history.</summary>
    public double ConsecutiveFailureMultiplier { get; init; } = 0.5;

    /// <summary>Minimum score multiplier for a server with very few samples; 1 means confidence is ignored.</summary>
    public double ConfidenceFloor { get; init; } = 0.5;

    /// <summary>Minimum score multiplier applied to old checks; 1 means freshness is ignored.</summary>
    public double FreshnessFloor { get; init; } = 0.5;

    /// <summary>Age at which freshness falls to 0.5. Older checks still count, but rank lower.</summary>
    public TimeSpan FreshnessHalfLife { get; init; } = TimeSpan.FromHours(6);

    /// <summary>Checks older than this are flagged stale and rank behind fresh reachable servers.</summary>
    public TimeSpan MaxCheckAge { get; init; } = TimeSpan.FromMinutes(90);

    /// <summary>
    /// Bounds how many candidates a checked best-server lookup probes. The full candidate
    /// list is still ranked and kept for failover; only the live check pass is capped so
    /// "connect best" cannot spend minutes probing hundreds of public servers.
    /// </summary>
    public int MaxServersToCheck { get; init; } = 16;

    /// <summary>
    /// Upper bound for the live probe pass of "Connect best". When it elapses the selector
    /// falls back to cached history instead of keeping the connect request open for minutes.
    /// </summary>
    public TimeSpan LiveCheckBudget { get; init; } = TimeSpan.FromSeconds(90);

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

        if (RecencyDecay is <= 0 or > 1)
        {
            throw new ArgumentOutOfRangeException(nameof(RecencyDecay));
        }

        if (JitterToleranceMs <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(JitterToleranceMs));
        }

        if (ConsecutiveFailureMultiplier is <= 0 or > 1)
        {
            throw new ArgumentOutOfRangeException(nameof(ConsecutiveFailureMultiplier));
        }

        if (ConfidenceFloor is < 0 or > 1)
        {
            throw new ArgumentOutOfRangeException(nameof(ConfidenceFloor));
        }

        if (FreshnessFloor is < 0 or > 1)
        {
            throw new ArgumentOutOfRangeException(nameof(FreshnessFloor));
        }

        if (FreshnessHalfLife <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(FreshnessHalfLife));
        }

        if (MaxCheckAge <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(MaxCheckAge));
        }

        if (MaxServersToCheck <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(MaxServersToCheck));
        }

        if (LiveCheckBudget <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(LiveCheckBudget));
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

    /// <summary>Recency factor in [0, 1]; 1 means the newest check was just recorded.</summary>
    public double Freshness { get; init; } = 1.0;

    /// <summary>True when the newest check is older than the configured maximum age (or missing).</summary>
    public bool IsStale { get; init; }

    public double? P50LatencyMs { get; init; }

    public double? P90LatencyMs { get; init; }

    public double? JitterMs { get; init; }

    public double? DownloadKbps { get; init; }

    public double? UploadKbps { get; init; }

    public DateTimeOffset? LastCheckedAt { get; init; }

    public DateTimeOffset? LastSuccessAt { get; init; }

    /// <summary>True when the newest recorded check succeeded.</summary>
    public bool LatestCheckSucceeded { get; init; }

    /// <summary>Average probe success ratio across checks that recorded stability probes (1 when not measured).</summary>
    public double ProbeSuccessRate { get; init; } = 1.0;

    /// <summary>A server is reachable only when its newest check passed and it has at least one recent success.</summary>
    public bool IsReachable => RecentSuccesses > 0 && LatestCheckSucceeded;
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
        var latestCheckSucceeded = attempts > 0 && recent[0].Success;
        var consecutiveFailures = 0;
        foreach (var result in recent)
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
        var intraCheckJitters = recent
            .Where(static result => result.Success && result.JitterMs is >= 0)
            .Select(static result => result.JitterMs!.Value)
            .ToList();
        var jitter = intraCheckJitters.Count > 0
            ? Median(intraCheckJitters)
            : Jitter(chronologicalLatencySamples);
        var latencyScore = p50 is null ? 0 : Clamp(100.0 - p50.Value / settings.MaxLatencyMs * 100.0, 0, 100);

        // Recency-weighted success probability with Bayesian smoothing; recent failures
        // and repeated consecutive failures heavily demote quality.
        var weightedSuccessTotal = 0.0;
        var weightTotal = 0.0;
        var probeWeightTotal = 0.0;
        var probeSuccessWeight = 0.0;
        for (var index = 0; index < recent.Count; index++)
        {
            var weight = Math.Pow(settings.RecencyDecay, index);
            var result = recent[index];
            weightTotal += weight;
            if (result.Success)
            {
                weightedSuccessTotal += weight;
            }

            if (result.ProbeCount is > 0 && result.ProbeSuccessCount is { } probeSuccesses)
            {
                var probeRate = Clamp(probeSuccesses / (double)result.ProbeCount.Value, 0, 1);
                probeWeightTotal += weight;
                probeSuccessWeight += weight * probeRate;
            }
        }

        var probeSuccessRate = probeWeightTotal > 0 ? probeSuccessWeight / probeWeightTotal : 1.0;
        var jitterConsistency = jitter is null ? 1.0 : 1.0 / (1.0 + jitter.Value / settings.JitterToleranceMs);
        var stabilityScore = attempts == 0
            ? 0
            : Clamp(
                100.0
                    * ((weightedSuccessTotal + 0.5) / (weightTotal + 1.0))
                    * Math.Pow(settings.ConsecutiveFailureMultiplier, consecutiveFailures)
                    * probeSuccessRate
                    * jitterConsistency,
                0,
                100);

        // Background reachability checks copy the still-fresh speed sample into each result, so
        // several history rows can refer to one measurement. Count each measurement once by its
        // SpeedMeasuredAt timestamp (legacy rows without it fall back to CheckedAt) so a newly
        // measured speed is not diluted by duplicated cached copies.
        var downloadSamples = recent
            .Where(static result => result.Success && result.DownloadKbps is > 0)
            .GroupBy(static result => result.SpeedMeasuredAt ?? result.CheckedAt)
            .Select(static group => group.First().DownloadKbps!.Value)
            .ToList();
        var uploadSamples = recent
            .Where(static result => result.Success && result.UploadKbps is > 0)
            .GroupBy(static result => result.SpeedMeasuredAt ?? result.CheckedAt)
            .Select(static group => group.First().UploadKbps!.Value)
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
        var hasSpeed = downloadScore is not null || uploadScore is not null;

        // Redistribute the speed weight when speed was not measured so that an
        // unmeasured speed cannot cap an otherwise verified server's score.
        var totalWeight = settings.Weights.Latency + settings.Weights.Stability + (hasSpeed ? settings.Weights.Speed : 0);
        var weightedScore = latencyScore * settings.Weights.Latency
            + stabilityScore * settings.Weights.Stability
            + (hasSpeed ? speedScore * settings.Weights.Speed : 0);
        var rawScore = totalWeight > 0 ? weightedScore / totalWeight : 0;

        var riskPenalty = RiskPenalty(server);
        var lastCheckedAt = recent.FirstOrDefault()?.CheckedAt;
        var age = lastCheckedAt is null ? TimeSpan.MaxValue : DateTimeOffset.UtcNow - lastCheckedAt.Value;
        var freshness = lastCheckedAt is null
            ? 0
            : Math.Pow(0.5, Math.Max(0, age.TotalHours) / settings.FreshnessHalfLife.TotalHours);
        var isStale = lastCheckedAt is null || age > settings.MaxCheckAge;
        var confidenceFactor = settings.ConfidenceFloor + ((1.0 - settings.ConfidenceFloor) * confidence);
        var freshnessFactor = settings.FreshnessFloor + ((1.0 - settings.FreshnessFloor) * freshness);
        // Failed/no-check servers cannot outrank verified servers merely because components are zero.
        // Confidence and freshness keep one lucky or old sample from outranking consistent fresh data.
        var score = attempts == 0 || successes == 0
            ? 0
            : Clamp((rawScore * confidenceFactor * freshnessFactor) - riskPenalty, 0, 100);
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
            Freshness = freshness,
            IsStale = isStale,
            P50LatencyMs = p50,
            P90LatencyMs = p90,
            JitterMs = jitter,
            DownloadKbps = Median(downloadSamples),
            UploadKbps = Median(uploadSamples),
            LastCheckedAt = lastCheckedAt,
            LastSuccessAt = lastSuccess,
            LatestCheckSucceeded = latestCheckSucceeded,
            ProbeSuccessRate = probeSuccessRate,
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
