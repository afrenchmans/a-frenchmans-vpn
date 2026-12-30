namespace VpnClient.Core.Checking;

public sealed record ServerProbeQualitySummary
{
    public int ProbeCount { get; init; }

    public int ProbeSuccessCount { get; init; }

    public bool Passed { get; init; }

    public int? MedianLatencyMs { get; init; }

    public double? JitterMs { get; init; }

    public int? HttpStatus { get; init; }

    public CheckFailureKind FailureKind { get; init; } = CheckFailureKind.None;

    public string? ErrorSanitized { get; init; }
}

/// <summary>
/// Probes collected for one verification target URL.
/// </summary>
public sealed record ServerProbeTarget(Uri Target, IReadOnlyList<ProxyHttpCheckResult> Probes);

/// <summary>
/// Aggregates repeated HTTP verification probes from one server check. A server
/// passes when every verification target reaches a strict majority of successful
/// 204 responses; latency is the median of successful probes and jitter is the
/// mean absolute difference between consecutive successful probes of one target.
/// </summary>
public static class ServerProbeQuality
{
    public static int RequiredSuccesses(int probeCount)
    {
        return probeCount <= 0 ? 0 : (probeCount / 2) + 1;
    }

    /// <summary>
    /// Returns false once even perfect results on all remaining probes cannot reach
    /// the strict-majority quorum. Used to stop probing a clearly dead server early
    /// without changing the quorum outcome.
    /// </summary>
    public static bool CanStillPass(int probeCount, int attempted, int successes)
    {
        if (probeCount <= 0 || attempted < 0 || successes < 0 || successes > attempted)
        {
            return false;
        }

        var remaining = Math.Max(0, probeCount - attempted);
        return successes + remaining >= RequiredSuccesses(probeCount);
    }

    public static ServerProbeQualitySummary Summarize(IReadOnlyList<ProxyHttpCheckResult> probes)
    {
        ArgumentNullException.ThrowIfNull(probes);
        if (probes.Count == 0)
        {
            return new ServerProbeQualitySummary
            {
                FailureKind = CheckFailureKind.Timeout,
                ErrorSanitized = "Server verification produced no probe results.",
            };
        }

        var successes = probes.Where(static probe => probe.IsHttp204).ToList();
        var passed = successes.Count >= RequiredSuccesses(probes.Count);
        var latencies = successes
            .Where(static probe => probe.LatencyMs is >= 0)
            .Select(static probe => (double)probe.LatencyMs!.Value)
            .ToList();
        var sortedLatencies = latencies.OrderBy(static value => value).ToList();

        if (passed)
        {
            return new ServerProbeQualitySummary
            {
                ProbeCount = probes.Count,
                ProbeSuccessCount = successes.Count,
                Passed = true,
                MedianLatencyMs = Median(sortedLatencies),
                JitterMs = Jitter(latencies),
                HttpStatus = 204,
                FailureKind = CheckFailureKind.None,
            };
        }

        var lastFailure = probes.LastOrDefault(static probe => !probe.IsHttp204);
        var failureKind = lastFailure?.FailureKind is { } kind && kind != CheckFailureKind.None
            ? kind
            : CheckFailureKind.UnexpectedStatus;
        return new ServerProbeQualitySummary
        {
            ProbeCount = probes.Count,
            ProbeSuccessCount = successes.Count,
            Passed = false,
            MedianLatencyMs = Median(sortedLatencies),
            JitterMs = Jitter(latencies),
            HttpStatus = lastFailure?.HttpStatus ?? probes[^1].HttpStatus,
            FailureKind = failureKind,
            ErrorSanitized = string.IsNullOrWhiteSpace(lastFailure?.ErrorSanitized)
                ? "Server failed verification probes."
                : lastFailure!.ErrorSanitized,
        };
    }

    /// <summary>
    /// Summarizes probes from multiple verification targets. Every target must pass its
    /// own strict-majority quorum; the first failing target supplies the error details.
    /// </summary>
    public static ServerProbeQualitySummary SummarizeTargets(IReadOnlyList<ServerProbeTarget> targets)
    {
        ArgumentNullException.ThrowIfNull(targets);
        if (targets.Count == 0)
        {
            return Summarize([]);
        }

        var allProbes = new List<ProxyHttpCheckResult>();
        var summaries = new List<(ServerProbeTarget Target, ServerProbeQualitySummary Summary)>(targets.Count);
        foreach (var target in targets)
        {
            ArgumentNullException.ThrowIfNull(target);
            var probes = target.Probes ?? [];
            allProbes.AddRange(probes);
            summaries.Add((target, Summarize(probes)));
        }

        var successes = allProbes.Where(static probe => probe.IsHttp204).ToList();
        var latencies = successes
            .Where(static probe => probe.LatencyMs is >= 0)
            .Select(static probe => (double)probe.LatencyMs!.Value)
            .ToList();
        var sortedLatencies = latencies.OrderBy(static value => value).ToList();
        var jitter = TargetJitter(targets);
        var failedIndex = summaries.FindIndex(static item => !item.Summary.Passed);
        if (failedIndex < 0)
        {
            return new ServerProbeQualitySummary
            {
                ProbeCount = allProbes.Count,
                ProbeSuccessCount = successes.Count,
                Passed = true,
                MedianLatencyMs = Median(sortedLatencies),
                JitterMs = jitter,
                HttpStatus = 204,
                FailureKind = CheckFailureKind.None,
            };
        }

        var failedTarget = summaries[failedIndex].Target;
        var failedSummary = summaries[failedIndex].Summary;
        var error = string.IsNullOrWhiteSpace(failedSummary.ErrorSanitized)
            ? "Server failed verification probes."
            : failedSummary.ErrorSanitized!;
        var targetHost = failedTarget.Target.Host;
        var message = string.IsNullOrEmpty(targetHost) ? error : targetHost + ": " + error;
        return new ServerProbeQualitySummary
        {
            ProbeCount = allProbes.Count,
            ProbeSuccessCount = successes.Count,
            Passed = false,
            MedianLatencyMs = Median(sortedLatencies),
            JitterMs = jitter,
            HttpStatus = failedSummary.HttpStatus,
            FailureKind = failedSummary.FailureKind,
            ErrorSanitized = message,
        };
    }

    private static int? Median(List<double> sortedValues)
    {
        if (sortedValues.Count == 0)
        {
            return null;
        }

        var middle = sortedValues.Count / 2;
        var value = sortedValues.Count % 2 == 0
            ? (sortedValues[middle - 1] + sortedValues[middle]) / 2.0
            : sortedValues[middle];
        return (int)Math.Round(value, MidpointRounding.AwayFromZero);
    }

    private static double? TargetJitter(IReadOnlyList<ServerProbeTarget> targets)
    {
        // Do not measure differences between distinct hosts: they reflect target choice,
        // not tunnel stability.
        var totalDifference = 0.0;
        var transitions = 0;
        foreach (var target in targets)
        {
            var latencies = (target.Probes ?? [])
                .Where(static probe => probe.IsHttp204 && probe.LatencyMs is >= 0)
                .Select(static probe => (double)probe.LatencyMs!.Value)
                .ToList();
            for (var index = 1; index < latencies.Count; index++)
            {
                totalDifference += Math.Abs(latencies[index] - latencies[index - 1]);
                transitions++;
            }
        }

        return transitions == 0 ? null : totalDifference / transitions;
    }

    private static double? Jitter(List<double> chronologicalLatencies)
    {
        if (chronologicalLatencies.Count < 2)
        {
            return null;
        }

        var totalDifference = 0.0;
        for (var index = 1; index < chronologicalLatencies.Count; index++)
        {
            totalDifference += Math.Abs(chronologicalLatencies[index] - chronologicalLatencies[index - 1]);
        }

        return totalDifference / (chronologicalLatencies.Count - 1);
    }
}
