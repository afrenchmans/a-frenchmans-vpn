using VpnClient.Core.Checking;
using VpnClient.Core.Models;

namespace VpnClient.Tests.Checking;

public sealed class ServerCheckerTests
{
    private static readonly IReadOnlyList<Uri> SingleTarget = [new Uri("https://check.test/generate_204")];

    [Fact]
    public async Task SuccessfulCheckRequiresTcpAndRealHttp204AndReturnsMeasurements()
    {
        var tcp = new FakeTcpChecker { Result = new TcpCheckResult { Connected = true, LatencyMs = 25 } };
        var proxy = new FakeProxyChecker
        {
            Result = new ProxyHttpCheckResult
            {
                IsHttp204 = true,
                LatencyMs = 120,
                FirstByteMs = 100,
                HttpStatus = 204,
            },
            DownloadResult = new SpeedCheckResult { Success = true, SpeedKbps = 25_000 },
            UploadResult = new SpeedCheckResult { Success = true, SpeedKbps = 10_000 },
        };
        var checker = new ServerChecker(tcp, proxy, new ServerCheckOptions
        {
            CheckSpeed = true,
            CheckUpload = true,
            StabilityProbes = 1,
            VerificationUrls = SingleTarget,
            DownloadSpeedUrl = new Uri("https://example.com/download"),
            UploadSpeedUrl = new Uri("https://example.com/upload"),
            OverallTimeout = TimeSpan.FromSeconds(10),
        });

        var result = await checker.CheckAsync(CreateServer("a"));

        Assert.True(result.Success);
        Assert.True(result.TcpConnected);
        Assert.True(result.ProxyHttp204Connected);
        Assert.Equal(25, result.TcpLatencyMs);
        Assert.Equal(120, result.ProxyLatencyMs);
        Assert.Equal(120, result.LatencyMs);
        Assert.Equal(25, result.ConnectMs);
        Assert.Equal(100, result.FirstByteMs);
        Assert.Equal(25_000, result.DownloadKbps);
        Assert.Equal(10_000, result.UploadKbps);
        Assert.NotNull(result.SpeedMeasuredAt);
        Assert.Equal(1, result.ProbeCount);
        Assert.Equal(1, result.ProbeSuccessCount);
        Assert.Null(result.JitterMs);
        Assert.Equal(204, result.HttpStatus);
        Assert.Equal(CheckFailureKind.None, result.FailureKind);
        Assert.Equal(1, proxy.VerificationCalls);
        Assert.Equal(1, proxy.DownloadCalls);
        Assert.Equal(1, proxy.UploadCalls);
    }

    [Fact]
    public async Task RepeatedProbesMeasureJitterMedianLatencyAndAcceptStrictMajority()
    {
        var tcp = new FakeTcpChecker { Result = new TcpCheckResult { Connected = true, LatencyMs = 20 } };
        var proxy = new FakeProxyChecker();
        proxy.Results.Enqueue(Probe(100, firstByteMs: 100, connectMs: 20));
        proxy.Results.Enqueue(Probe(140, firstByteMs: 130, connectMs: 22));
        proxy.Results.Enqueue(Probe(120, firstByteMs: 115, connectMs: 21));
        var checker = new ServerChecker(tcp, proxy, new ServerCheckOptions { CheckSpeed = false, StabilityProbes = 3, VerificationUrls = SingleTarget });

        var result = await checker.CheckAsync(CreateServer("a"));

        Assert.True(result.Success);
        Assert.True(result.ProxyHttp204Connected);
        Assert.Equal(3, proxy.VerificationCalls);
        Assert.Equal(3, result.ProbeCount);
        Assert.Equal(3, result.ProbeSuccessCount);
        Assert.Equal(120, result.LatencyMs);
        Assert.Equal(120, result.ProxyLatencyMs);
        Assert.Equal(30, result.JitterMs);
        Assert.Equal(20, result.ConnectMs);
        Assert.Equal(100, result.FirstByteMs);
        Assert.Equal(204, result.HttpStatus);
        Assert.Equal(CheckFailureKind.None, result.FailureKind);
    }

    [Fact]
    public async Task ProbeQuorumAllowsFlakyServerButRecordsFailuresAndJitter()
    {
        var tcp = new FakeTcpChecker { Result = new TcpCheckResult { Connected = true, LatencyMs = 20 } };
        var proxy = new FakeProxyChecker();
        proxy.Results.Enqueue(Probe(100));
        proxy.Results.Enqueue(new ProxyHttpCheckResult
        {
            IsHttp204 = false,
            FailureKind = CheckFailureKind.Timeout,
            ErrorSanitized = "probe timed out",
        });
        proxy.Results.Enqueue(Probe(120));
        var checker = new ServerChecker(tcp, proxy, new ServerCheckOptions { CheckSpeed = false, StabilityProbes = 3, VerificationUrls = SingleTarget });

        var result = await checker.CheckAsync(CreateServer("a"));

        Assert.True(result.Success);
        Assert.True(result.ProxyHttp204Connected);
        Assert.Equal(3, result.ProbeCount);
        Assert.Equal(2, result.ProbeSuccessCount);
        Assert.Equal(110, result.LatencyMs);
        Assert.Equal(20, result.JitterMs);
        Assert.Equal(204, result.HttpStatus);
        Assert.Equal(CheckFailureKind.None, result.FailureKind);
        Assert.Null(result.ErrorSanitized);
    }

    [Fact]
    public async Task FirstProbeFailureStillAllowsQuorumWhenLaterProbesSucceed()
    {
        var tcp = new FakeTcpChecker { Result = new TcpCheckResult { Connected = true, LatencyMs = 20 } };
        var proxy = new FakeProxyChecker();
        proxy.Results.Enqueue(new ProxyHttpCheckResult
        {
            IsHttp204 = false,
            FailureKind = CheckFailureKind.Timeout,
            ErrorSanitized = "probe timed out",
        });
        proxy.Results.Enqueue(Probe(100));
        proxy.Results.Enqueue(Probe(120));
        var checker = new ServerChecker(tcp, proxy, new ServerCheckOptions { CheckSpeed = false, StabilityProbes = 3, VerificationUrls = SingleTarget });

        var result = await checker.CheckAsync(CreateServer("a"));

        Assert.True(result.Success);
        Assert.True(result.ProxyHttp204Connected);
        Assert.Equal(3, proxy.VerificationCalls);
        Assert.Equal(3, result.ProbeCount);
        Assert.Equal(2, result.ProbeSuccessCount);
        Assert.Equal(110, result.LatencyMs);
        Assert.Equal(20, result.JitterMs);
        Assert.Equal(204, result.HttpStatus);
    }

    [Fact]
    public async Task EarlyProbeFailuresStopOnceStrictMajorityIsImpossible()
    {
        var tcp = new FakeTcpChecker { Result = new TcpCheckResult { Connected = true, LatencyMs = 20 } };
        var proxy = new FakeProxyChecker();
        proxy.Results.Enqueue(new ProxyHttpCheckResult { IsHttp204 = false, FailureKind = CheckFailureKind.Timeout, ErrorSanitized = "probe 1 timed out" });
        proxy.Results.Enqueue(new ProxyHttpCheckResult { IsHttp204 = false, FailureKind = CheckFailureKind.Timeout, ErrorSanitized = "probe 2 timed out" });
        proxy.Results.Enqueue(Probe(120));
        var checker = new ServerChecker(tcp, proxy, new ServerCheckOptions { CheckSpeed = false, StabilityProbes = 3, VerificationUrls = SingleTarget });

        var result = await checker.CheckAsync(CreateServer("a"));

        Assert.False(result.Success);
        Assert.Equal(2, proxy.VerificationCalls);
        Assert.Equal(2, result.ProbeCount);
        Assert.Equal(0, result.ProbeSuccessCount);
        Assert.Equal(CheckFailureKind.Timeout, result.FailureKind);
        Assert.Contains("probe 2 timed out", result.ErrorSanitized, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task FailingProbeMajorityFailsVerificationAndSkipsSpeed()
    {
        var tcp = new FakeTcpChecker { Result = new TcpCheckResult { Connected = true, LatencyMs = 20 } };
        var proxy = new FakeProxyChecker();
        proxy.Results.Enqueue(Probe(100));
        proxy.Results.Enqueue(new ProxyHttpCheckResult { IsHttp204 = false, FailureKind = CheckFailureKind.Timeout, ErrorSanitized = "probe timed out" });
        proxy.Results.Enqueue(new ProxyHttpCheckResult { IsHttp204 = false, FailureKind = CheckFailureKind.Timeout, ErrorSanitized = "probe timed out" });
        var checker = new ServerChecker(tcp, proxy, new ServerCheckOptions
        {
            CheckSpeed = true,
            DownloadSpeedUrl = new Uri("https://example.com/download"),
            StabilityProbes = 3,
            VerificationUrls = SingleTarget,
        });

        var result = await checker.CheckAsync(CreateServer("a"));

        Assert.False(result.Success);
        Assert.False(result.ProxyHttp204Connected);
        Assert.Equal(3, result.ProbeCount);
        Assert.Equal(1, result.ProbeSuccessCount);
        Assert.Equal(CheckFailureKind.Timeout, result.FailureKind);
        Assert.Contains("probe timed out", result.ErrorSanitized, StringComparison.OrdinalIgnoreCase);
        Assert.Null(result.LatencyMs);
        Assert.Null(result.JitterMs);
        Assert.Equal(100, result.ProxyLatencyMs);
        Assert.Equal(0, proxy.DownloadCalls);
        Assert.Null(result.DownloadKbps);
    }

    [Fact]
    public async Task AllVerificationTargetsAreProbedAndMustReturn204()
    {
        var tcp = new FakeTcpChecker { Result = new TcpCheckResult { Connected = true, LatencyMs = 20 } };
        var proxy = new FakeProxyChecker { Result = Probe(110) };
        var targets = new[]
        {
            new Uri("https://first.test/generate_204"),
            new Uri("https://second.test/generate_204"),
            new Uri("https://third.test/generate_204"),
        };
        var checker = new ServerChecker(tcp, proxy, new ServerCheckOptions
        {
            CheckSpeed = false,
            StabilityProbes = 1,
            VerificationUrls = targets,
        });

        var result = await checker.CheckAsync(CreateServer("a"));

        Assert.True(result.Success);
        Assert.True(result.ProxyHttp204Connected);
        Assert.Equal(3, proxy.VerificationCalls);
        Assert.Equal(targets, proxy.VerificationUrlsRequested);
        Assert.Equal(3, result.ProbeCount);
        Assert.Equal(3, result.ProbeSuccessCount);
        Assert.Equal(110, result.ProxyLatencyMs);
        Assert.Equal(CheckFailureKind.None, result.FailureKind);
    }

    [Fact]
    public async Task ServerPassingOneTargetButFailingAnotherFailsVerification()
    {
        var tcp = new FakeTcpChecker { Result = new TcpCheckResult { Connected = true, LatencyMs = 20 } };
        var proxy = new FakeProxyChecker();
        proxy.Results.Enqueue(Probe(100));
        proxy.Results.Enqueue(new ProxyHttpCheckResult
        {
            IsHttp204 = false,
            FailureKind = CheckFailureKind.Tls,
            ErrorSanitized = "TLS negotiation failed.",
        });
        var targets = new[]
        {
            new Uri("https://allowed.test/generate_204"),
            new Uri("https://blocked.test/generate_204"),
        };
        var checker = new ServerChecker(tcp, proxy, new ServerCheckOptions
        {
            CheckSpeed = true,
            DownloadSpeedUrl = new Uri("https://example.com/download"),
            StabilityProbes = 1,
            VerificationUrls = targets,
        });

        var result = await checker.CheckAsync(CreateServer("a"));

        Assert.False(result.Success);
        Assert.False(result.ProxyHttp204Connected);
        Assert.Equal(CheckFailureKind.Tls, result.FailureKind);
        Assert.Contains("blocked.test", result.ErrorSanitized, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("TLS negotiation failed", result.ErrorSanitized, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(2, proxy.VerificationCalls);
        Assert.Equal(targets, proxy.VerificationUrlsRequested);
        Assert.Equal(0, proxy.DownloadCalls);
        Assert.Null(result.DownloadKbps);
    }

    [Fact]
    public async Task EveryVerificationTargetNeedsItsOwnMajorityAcrossRounds()
    {
        var tcp = new FakeTcpChecker { Result = new TcpCheckResult { Connected = true, LatencyMs = 20 } };
        var proxy = new FakeProxyChecker();
        // Round 1: first target passes, second fails. Round 2: same result makes
        // the second target's 2/3 majority impossible, so probing stops early.
        proxy.Results.Enqueue(Probe(100));
        proxy.Results.Enqueue(new ProxyHttpCheckResult
        {
            IsHttp204 = false,
            FailureKind = CheckFailureKind.Tls,
            ErrorSanitized = "TLS negotiation failed.",
        });
        proxy.Results.Enqueue(Probe(110));
        proxy.Results.Enqueue(new ProxyHttpCheckResult
        {
            IsHttp204 = false,
            FailureKind = CheckFailureKind.Tls,
            ErrorSanitized = "TLS negotiation failed.",
        });
        var targets = new[]
        {
            new Uri("https://allowed.test/generate_204"),
            new Uri("https://blocked.test/generate_204"),
        };
        var checker = new ServerChecker(tcp, proxy, new ServerCheckOptions
        {
            CheckSpeed = false,
            StabilityProbes = 3,
            VerificationUrls = targets,
        });

        var result = await checker.CheckAsync(CreateServer("a"));

        Assert.False(result.Success);
        Assert.Equal(CheckFailureKind.Tls, result.FailureKind);
        Assert.Contains("blocked.test", result.ErrorSanitized, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(4, proxy.VerificationCalls);
        Assert.Equal(4, result.ProbeCount);
        Assert.Equal(2, result.ProbeSuccessCount);
        Assert.Equal(
            new[] { targets[0], targets[1], targets[0], targets[1] },
            proxy.VerificationUrlsRequested);
    }

    [Fact]
    public void CheckOptionsRequireNonEmptyValidVerificationTargets()
    {
        Assert.Throws<ArgumentException>(() => new ServerCheckOptions { VerificationUrls = [] }.Validate());
        Assert.Throws<ArgumentException>(() => new ServerCheckOptions { VerificationUrls = [new Uri("ftp://example.com/check")] }.Validate());
        Assert.Throws<ArgumentException>(() => new ServerCheckOptions { VerificationUrls = [new Uri("not-relative", UriKind.Relative)] }.Validate());
        Assert.True(new ServerCheckOptions().VerificationUrls.Count >= 2);
    }

    [Fact]
    public async Task FailedRealVerificationNeverExposesTcpOrProxyLatencyAsPing()
    {
        var tcp = new FakeTcpChecker { Result = new TcpCheckResult { Connected = true, LatencyMs = 25 } };
        var proxy = new FakeProxyChecker
        {
            Result = new ProxyHttpCheckResult
            {
                IsHttp204 = false,
                LatencyMs = 120,
                ConnectMs = 15,
                FirstByteMs = 110,
                HttpStatus = 200,
                FailureKind = CheckFailureKind.UnexpectedStatus,
                ErrorSanitized = "unexpected status 200",
            },
        };
        var checker = new ServerChecker(tcp, proxy, new ServerCheckOptions { CheckSpeed = false, StabilityProbes = 1, VerificationUrls = SingleTarget });

        var result = await checker.CheckAsync(CreateServer("a"));

        Assert.False(result.Success);
        Assert.True(result.TcpConnected);
        Assert.False(result.ProxyHttp204Connected);
        Assert.Null(result.LatencyMs);
        Assert.Null(result.ConnectMs);
        Assert.Null(result.FirstByteMs);
        Assert.Null(result.JitterMs);
        Assert.Equal(25, result.TcpLatencyMs);
        Assert.Equal(120, result.ProxyLatencyMs);
        Assert.Equal(CheckFailureKind.UnexpectedStatus, result.FailureKind);
    }

    [Fact]
    public async Task SpeedCheckIsSkippedWithoutExplicitSpeedUrlAndFailureDoesNotFailServer()
    {
        var tcp = new FakeTcpChecker { Result = new TcpCheckResult { Connected = true, LatencyMs = 10 } };
        var proxy = new FakeProxyChecker
        {
            Result = new ProxyHttpCheckResult { IsHttp204 = true, LatencyMs = 60, HttpStatus = 204 },
        };
        var checkerWithoutUrl = new ServerChecker(tcp, proxy, new ServerCheckOptions
        {
            CheckSpeed = true,
            StabilityProbes = 1,
            VerificationUrls = SingleTarget,
        });

        var skipped = await checkerWithoutUrl.CheckAsync(CreateServer("a"));

        Assert.True(skipped.Success);
        Assert.Equal(0, proxy.DownloadCalls);
        Assert.Null(skipped.DownloadKbps);

        proxy.DownloadResult = SpeedCheckResult.Failed(CheckFailureKind.Timeout, "download timed out");
        proxy.UploadResult = SpeedCheckResult.Failed(CheckFailureKind.RequestFailed, "upload failed");
        var checkerWithUrls = new ServerChecker(tcp, proxy, new ServerCheckOptions
        {
            CheckSpeed = true,
            CheckUpload = true,
            StabilityProbes = 1,
            VerificationUrls = SingleTarget,
            DownloadSpeedUrl = new Uri("https://example.com/download"),
            UploadSpeedUrl = new Uri("https://example.com/upload"),
        });

        var measured = await checkerWithUrls.CheckAsync(CreateServer("a"));

        Assert.True(measured.Success);
        Assert.Null(measured.DownloadKbps);
        Assert.Null(measured.UploadKbps);
        Assert.Equal(1, proxy.DownloadCalls);
        Assert.Equal(1, proxy.UploadCalls);
    }

    [Fact]
    public async Task UnexpectedSpeedFailuresCannotInvalidateVerifiedServer()
    {
        var tcp = new FakeTcpChecker { Result = new TcpCheckResult { Connected = true, LatencyMs = 10 } };
        var proxy = new FakeProxyChecker
        {
            Result = Probe(60),
            SpeedException = new InvalidOperationException("speed probe exploded"),
        };
        var checker = new ServerChecker(tcp, proxy, new ServerCheckOptions
        {
            CheckSpeed = true,
            CheckUpload = true,
            StabilityProbes = 1,
            VerificationUrls = SingleTarget,
            DownloadSpeedUrl = new Uri("https://example.com/download"),
            UploadSpeedUrl = new Uri("https://example.com/upload"),
        });

        var result = await checker.CheckAsync(CreateServer("a"));

        Assert.True(result.Success);
        Assert.Null(result.DownloadKbps);
        Assert.Null(result.UploadKbps);
        Assert.Equal(1, proxy.DownloadCalls);
        Assert.Equal(1, proxy.UploadCalls);
    }

    [Fact]
    public async Task Non204IsFailureAndDoesNotRequireSpeedSampleToFailVerification()
    {
        var tcp = new FakeTcpChecker { Result = new TcpCheckResult { Connected = true, LatencyMs = 10 } };
        var proxy = new FakeProxyChecker
        {
            Result = new ProxyHttpCheckResult { IsHttp204 = false, HttpStatus = 200, FailureKind = CheckFailureKind.UnexpectedStatus },
        };
        var checker = new ServerChecker(tcp, proxy, new ServerCheckOptions { CheckSpeed = true, VerificationUrls = SingleTarget });

        var result = await checker.CheckAsync(CreateServer("a"));

        Assert.False(result.Success);
        Assert.True(result.TcpConnected);
        Assert.False(result.ProxyHttp204Connected);
        Assert.Equal(200, result.HttpStatus);
        Assert.Equal(CheckFailureKind.UnexpectedStatus, result.FailureKind);
        Assert.Null(result.DownloadKbps);
        Assert.Equal(0, proxy.DownloadCalls);
    }

    [Fact]
    public async Task WireGuardServerSucceedsWithoutTcpHandshake()
    {
        var tcp = new FakeTcpChecker { Result = new TcpCheckResult { Connected = false, FailureKind = CheckFailureKind.TcpConnect } };
        var proxy = new FakeProxyChecker
        {
            Result = Probe(80),
        };
        var checker = new ServerChecker(tcp, proxy, new ServerCheckOptions { CheckSpeed = false, StabilityProbes = 1, VerificationUrls = SingleTarget });
        var server = CreateServer("wg") with { Protocol = ServerProtocol.WireGuard, Port = 51820 };

        var result = await checker.CheckAsync(server);

        Assert.True(result.Success);
        Assert.False(result.TcpConnected);
        Assert.True(result.ProxyHttp204Connected);
        Assert.Equal(CheckFailureKind.None, result.FailureKind);
        Assert.Null(result.ErrorSanitized);
        Assert.Equal(0, tcp.Calls);
    }

    [Fact]
    public async Task TcpFailureIsDiagnosticWhenProxyVerificationSucceeds()
    {
        var tcp = new FakeTcpChecker { Result = new TcpCheckResult { Connected = false, FailureKind = CheckFailureKind.TcpConnect } };
        var proxy = new FakeProxyChecker { Result = Probe(90) };
        var checker = new ServerChecker(tcp, proxy, new ServerCheckOptions { CheckSpeed = false, StabilityProbes = 1, VerificationUrls = SingleTarget });

        var result = await checker.CheckAsync(CreateServer("a"));

        Assert.True(result.Success);
        Assert.False(result.TcpConnected);
        Assert.True(result.ProxyHttp204Connected);
        Assert.Equal(CheckFailureKind.None, result.FailureKind);
        Assert.Equal(1, tcp.Calls);
    }

    [Fact]
    public async Task SpeedIsMeasuredEvenWhenTcpDiagnosticFails()
    {
        var tcp = new FakeTcpChecker { Result = new TcpCheckResult { Connected = false, FailureKind = CheckFailureKind.TcpConnect } };
        var proxy = new FakeProxyChecker
        {
            Result = Probe(80),
            DownloadResult = new SpeedCheckResult { Success = true, SpeedKbps = 20_000 },
        };
        var checker = new ServerChecker(tcp, proxy, new ServerCheckOptions
        {
            CheckSpeed = true,
            StabilityProbes = 1,
            VerificationUrls = SingleTarget,
            DownloadSpeedUrl = new Uri("https://example.com/download"),
        });

        var result = await checker.CheckAsync(CreateServer("a"));

        Assert.True(result.Success);
        Assert.False(result.TcpConnected);
        Assert.Equal(20_000, result.DownloadKbps);
        Assert.Equal(1, proxy.DownloadCalls);
    }

    [Fact]
    public void CheckOptionsRejectNonPositiveSpeedRefreshInterval()
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new ServerCheckOptions { SpeedRefreshInterval = TimeSpan.Zero }.Validate());
        new ServerCheckOptions().Validate();
    }

    [Fact]
    public async Task TcpFailureIsReportedAndVerificationFailureCannotCreateSuccess()
    {
        var tcp = new FakeTcpChecker { Result = new TcpCheckResult { Connected = false, FailureKind = CheckFailureKind.Dns } };
        var proxy = new FakeProxyChecker { Result = new ProxyHttpCheckResult { IsHttp204 = false, FailureKind = CheckFailureKind.ProxyUnavailable } };
        var checker = new ServerChecker(tcp, proxy, new ServerCheckOptions { CheckSpeed = false, VerificationUrls = SingleTarget });

        var result = await checker.CheckAsync(CreateServer("a"));

        Assert.False(result.Success);
        Assert.Equal(CheckFailureKind.Dns, result.FailureKind);
    }

    [Fact]
    public async Task CheckManyIsBoundedDeduplicatedAndPreservesResults()
    {
        var tcp = new FakeTcpChecker { Result = new TcpCheckResult { Connected = true, LatencyMs = 1 }, Delay = TimeSpan.FromMilliseconds(30) };
        var proxy = new FakeProxyChecker { Result = new ProxyHttpCheckResult { IsHttp204 = false }, NoProxyDelay = TimeSpan.FromMilliseconds(10) };
        var checker = new ServerChecker(tcp, proxy, new ServerCheckOptions
        {
            MaxConcurrency = 2,
            CheckSpeed = false,
            VerificationUrls = SingleTarget,
            OverallTimeout = TimeSpan.FromSeconds(5),
            RequestTimeout = TimeSpan.FromSeconds(5),
        });

        var servers = Enumerable.Range(0, 12).Select(index => CreateServer("server-" + index)).Append(CreateServer("server-0")).ToList();
        var resultsTask = checker.CheckManyAsync(servers);
        var observedConcurrency = await Task.WhenAny(tcp.ConcurrencyObserved.Task, Task.Delay(TimeSpan.FromSeconds(3)));
        Assert.Same(tcp.ConcurrencyObserved.Task, observedConcurrency);
        var results = await resultsTask;

        Assert.Equal(12, results.Count);
        Assert.True(tcp.MaxActive <= 2, $"MaxActive={tcp.MaxActive}");
        Assert.True(tcp.MaxActive > 1, $"MaxActive={tcp.MaxActive}");
        Assert.Equal(12, results.Select(static result => result.ServerId).Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact]
    public async Task PerServerCheckFailuresDoNotFailWholeBatch()
    {
        var tcp = new FakeTcpChecker { Throw = true };
        var checker = new ServerChecker(tcp, new FakeProxyChecker(), new ServerCheckOptions { CheckSpeed = false, VerificationUrls = SingleTarget });
        var results = await checker.CheckManyAsync([CreateServer("a"), CreateServer("b")]);
        Assert.Equal(2, results.Count);
        Assert.All(results, static result => Assert.False(result.Success));
    }

    [Fact]
    public async Task ExternalCancellationStopsBatch()
    {
        var checker = new ServerChecker(new FakeTcpChecker { Delay = TimeSpan.FromSeconds(1) }, new FakeProxyChecker(), new ServerCheckOptions { CheckSpeed = false, VerificationUrls = SingleTarget });
        using var cancellation = new CancellationTokenSource(50);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => checker.CheckManyAsync([CreateServer("a")], cancellation.Token));
    }

    private static ServerConfig CreateServer(string id) => new()
    {
        Id = id,
        Protocol = ServerProtocol.VLess,
        Host = id + ".example.com",
        Port = 443,
        DisplayName = id,
        Parameters = [],
    };

    private static ProxyHttpCheckResult Probe(int latencyMs, int? firstByteMs = null, int? connectMs = null) => new()
    {
        IsHttp204 = true,
        LatencyMs = latencyMs,
        FirstByteMs = firstByteMs,
        ConnectMs = connectMs,
        HttpStatus = 204,
        FailureKind = CheckFailureKind.None,
    };

    private sealed class FakeTcpChecker : ITcpHandshakeChecker
    {
        private int _active;
        private int _maxActive;

        public TcpCheckResult Result { get; set; } = new() { Connected = true };

        public TimeSpan Delay { get; set; }

        public bool Throw { get; set; }

        public int Calls { get; private set; }

        public int MaxActive => Volatile.Read(ref _maxActive);

        public TaskCompletionSource ConcurrencyObserved { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<TcpCheckResult> CheckAsync(string host, int port, TimeSpan timeout, CancellationToken cancellationToken = default)
        {
            Calls++;
            var active = Interlocked.Increment(ref _active);
            var observed = Volatile.Read(ref _maxActive);
            while (active > observed)
            {
                var previous = Interlocked.CompareExchange(ref _maxActive, active, observed);
                if (previous == observed)
                {
                    break;
                }

                observed = previous;
            }

            if (active > 1)
            {
                ConcurrencyObserved.TrySetResult();
            }

            try
            {
                if (Throw)
                {
                    throw new InvalidOperationException("secret value must not leak");
                }

                if (Delay > TimeSpan.Zero)
                {
                    await Task.Delay(Delay, cancellationToken);
                }

                return Result;
            }
            finally
            {
                Interlocked.Decrement(ref _active);
            }
        }
    }

    private sealed class FakeProxyChecker : IProxyHttpChecker
    {
        public ProxyHttpCheckResult Result { get; set; } = new();

        public Queue<ProxyHttpCheckResult> Results { get; } = new();

        public SpeedCheckResult DownloadResult { get; set; } = new() { Success = true };

        public SpeedCheckResult UploadResult { get; set; } = new() { Success = true };

        public Exception? SpeedException { get; set; }

        public TimeSpan NoProxyDelay { get; set; }

        public int VerificationCalls { get; private set; }

        public List<Uri> VerificationUrlsRequested { get; } = [];

        public int DownloadCalls { get; private set; }

        public int UploadCalls { get; private set; }

        public async Task<ProxyHttpCheckResult> CheckHttp204Async(Uri verificationUrl, Uri? proxyUri, TimeSpan timeout, CancellationToken cancellationToken = default)
        {
            VerificationCalls++;
            VerificationUrlsRequested.Add(verificationUrl);
            if (NoProxyDelay > TimeSpan.Zero)
            {
                await Task.Delay(NoProxyDelay, cancellationToken);
            }

            return Results.Count > 0 ? Results.Dequeue() : Result;
        }

        public Task<ProxyHttpCheckResult> CheckDirectHttp204Async(Uri verificationUrl, TimeSpan timeout, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(Result);
        }

        public Task<SpeedCheckResult> CheckDownloadSpeedAsync(Uri downloadUrl, Uri? proxyUri, int maxBytes, TimeSpan timeout, CancellationToken cancellationToken = default)
        {
            DownloadCalls++;
            return SpeedException is not null
                ? Task.FromException<SpeedCheckResult>(SpeedException)
                : Task.FromResult(DownloadResult);
        }

        public Task<SpeedCheckResult> CheckUploadSpeedAsync(Uri uploadUrl, Uri? proxyUri, int bytes, TimeSpan timeout, CancellationToken cancellationToken = default)
        {
            UploadCalls++;
            return SpeedException is not null
                ? Task.FromException<SpeedCheckResult>(SpeedException)
                : Task.FromResult(UploadResult);
        }
    }
}
