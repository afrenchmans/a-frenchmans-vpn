using VpnClient.Core.Checking;
using VpnClient.Core.Models;

namespace VpnClient.Tests.Checking;

public sealed class ServerCheckerTests
{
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
        Assert.Equal(204, result.HttpStatus);
        Assert.Equal(CheckFailureKind.None, result.FailureKind);
        Assert.Equal(1, proxy.VerificationCalls);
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
        var checker = new ServerChecker(tcp, proxy, new ServerCheckOptions { CheckSpeed = true });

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
    public async Task TcpFailureIsReportedAndVerificationFailureCannotCreateSuccess()
    {
        var tcp = new FakeTcpChecker { Result = new TcpCheckResult { Connected = false, FailureKind = CheckFailureKind.Dns } };
        var proxy = new FakeProxyChecker { Result = new ProxyHttpCheckResult { IsHttp204 = false, FailureKind = CheckFailureKind.ProxyUnavailable } };
        var checker = new ServerChecker(tcp, proxy, new ServerCheckOptions { CheckSpeed = false });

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
        var checker = new ServerChecker(tcp, new FakeProxyChecker(), new ServerCheckOptions { CheckSpeed = false });
        var results = await checker.CheckManyAsync([CreateServer("a"), CreateServer("b")]);
        Assert.Equal(2, results.Count);
        Assert.All(results, static result => Assert.False(result.Success));
    }

    [Fact]
    public async Task ExternalCancellationStopsBatch()
    {
        var checker = new ServerChecker(new FakeTcpChecker { Delay = TimeSpan.FromSeconds(1) }, new FakeProxyChecker(), new ServerCheckOptions { CheckSpeed = false });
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

    private sealed class FakeTcpChecker : ITcpHandshakeChecker
    {
        private int _active;
        private int _maxActive;

        public TcpCheckResult Result { get; set; } = new() { Connected = true };

        public TimeSpan Delay { get; set; }

        public bool Throw { get; set; }

        public int MaxActive => Volatile.Read(ref _maxActive);

        public TaskCompletionSource ConcurrencyObserved { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<TcpCheckResult> CheckAsync(string host, int port, TimeSpan timeout, CancellationToken cancellationToken = default)
        {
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

        public SpeedCheckResult DownloadResult { get; set; } = new() { Success = true };

        public SpeedCheckResult UploadResult { get; set; } = new() { Success = true };

        public TimeSpan NoProxyDelay { get; set; }

        public int VerificationCalls { get; private set; }

        public int DownloadCalls { get; private set; }

        public int UploadCalls { get; private set; }

        public async Task<ProxyHttpCheckResult> CheckHttp204Async(Uri verificationUrl, Uri? proxyUri, TimeSpan timeout, CancellationToken cancellationToken = default)
        {
            VerificationCalls++;
            if (NoProxyDelay > TimeSpan.Zero)
            {
                await Task.Delay(NoProxyDelay, cancellationToken);
            }

            return Result;
        }

        public Task<ProxyHttpCheckResult> CheckDirectHttp204Async(Uri verificationUrl, TimeSpan timeout, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(Result);
        }

        public Task<SpeedCheckResult> CheckDownloadSpeedAsync(Uri downloadUrl, Uri? proxyUri, int maxBytes, TimeSpan timeout, CancellationToken cancellationToken = default)
        {
            DownloadCalls++;
            return Task.FromResult(DownloadResult);
        }

        public Task<SpeedCheckResult> CheckUploadSpeedAsync(Uri uploadUrl, Uri? proxyUri, int bytes, TimeSpan timeout, CancellationToken cancellationToken = default)
        {
            UploadCalls++;
            return Task.FromResult(UploadResult);
        }
    }
}
