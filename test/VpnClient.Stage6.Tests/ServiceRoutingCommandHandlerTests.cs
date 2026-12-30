using VpnClient.Contracts;
using VpnClient.Core.SplitTunneling;
using VpnClient.Service.Connection;

namespace VpnClient.Stage6.Tests;

public sealed class ServiceRoutingCommandHandlerTests
{
    [Fact]
    public async Task EmptyRequestReturnsPersistedStateWithoutReload()
    {
        var repository = new StubRepository
        {
            Options = new ServiceRoutingOptions { Ai = ServiceRoutingMode.Direct, Telegram = ServiceRoutingMode.ThroughVpn },
        };
        using var handler = new ServiceRoutingCommandHandler(repository);
        var reloadCalls = 0;

        var state = await handler.ApplyAsync(new ServiceRoutingRequest(), _ =>
        {
            reloadCalls++;
            return Task.FromResult(new SplitTunnelUpdateResult { Outcome = SplitTunnelUpdateOutcome.NotConnected });
        });

        Assert.Equal(ServiceRoutingMode.Direct, state.Ai);
        Assert.Equal(ServiceRoutingMode.Default, state.YouTube);
        Assert.Equal(ServiceRoutingMode.ThroughVpn, state.Telegram);
        Assert.Null(state.Update);
        Assert.True(repository.Initialized);
        Assert.Equal(0, repository.SetCalls);
        Assert.Equal(0, reloadCalls);
    }

    [Fact]
    public async Task PartialRequestPreservesOmittedCategoriesAndReloadsOnce()
    {
        var repository = new StubRepository
        {
            Options = new ServiceRoutingOptions
            {
                Ai = ServiceRoutingMode.ThroughVpn,
                YouTube = ServiceRoutingMode.Direct,
                Telegram = ServiceRoutingMode.Default,
            },
        };
        using var handler = new ServiceRoutingCommandHandler(repository);
        var reloadCalls = 0;

        var state = await handler.ApplyAsync(
            new ServiceRoutingRequest { YouTube = ServiceRoutingMode.ThroughVpn },
            _ =>
            {
                reloadCalls++;
                return Task.FromResult(new SplitTunnelUpdateResult { Outcome = SplitTunnelUpdateOutcome.RuleSetOnlyNoRestart });
            });

        Assert.Equal(ServiceRoutingMode.ThroughVpn, state.Ai);
        Assert.Equal(ServiceRoutingMode.ThroughVpn, state.YouTube);
        Assert.Equal(ServiceRoutingMode.Default, state.Telegram);
        Assert.NotNull(state.Update);
        Assert.Equal(SplitTunnelUpdateOutcome.RuleSetOnlyNoRestart, state.Update!.Outcome);
        Assert.Equal(1, repository.SetCalls);
        Assert.Equal(ServiceRoutingMode.ThroughVpn, repository.Options.YouTube);
        Assert.Equal(ServiceRoutingMode.ThroughVpn, repository.Options.Ai);
        Assert.Equal(ServiceRoutingMode.Default, repository.Options.Telegram);
        Assert.Equal(1, reloadCalls);
    }

    [Theory]
    [InlineData(99)]
    [InlineData(-1)]
    public async Task UnknownRoutingModeIsRejectedBeforePersisting(int rawMode)
    {
        var repository = new StubRepository
        {
            Options = new ServiceRoutingOptions { Ai = ServiceRoutingMode.Direct },
        };
        using var handler = new ServiceRoutingCommandHandler(repository);
        var reloadCalls = 0;

        await Assert.ThrowsAsync<FormatException>(() => handler.ApplyAsync(
            new ServiceRoutingRequest { Ai = (ServiceRoutingMode)rawMode, YouTube = ServiceRoutingMode.Direct },
            _ =>
            {
                reloadCalls++;
                return Task.FromResult<SplitTunnelUpdateResult>(new SplitTunnelUpdateResult());
            }));

        Assert.Equal(0, repository.SetCalls);
        Assert.Equal(ServiceRoutingMode.Direct, repository.Options.Ai);
        Assert.Equal(0, reloadCalls);
    }

    [Fact]
    public async Task ReloadFailurePropagatesAfterPersistingRequestedModes()
    {
        var repository = new StubRepository();
        using var handler = new ServiceRoutingCommandHandler(repository);

        await Assert.ThrowsAsync<InvalidOperationException>(() => handler.ApplyAsync(
            new ServiceRoutingRequest { Telegram = ServiceRoutingMode.Direct },
            _ => throw new InvalidOperationException("reload failed")));

        Assert.Equal(ServiceRoutingMode.Direct, repository.Options.Telegram);
        Assert.Equal(1, repository.SetCalls);
    }

    private sealed class StubRepository : ISplitTunnelRepository
    {
        public ServiceRoutingOptions Options { get; set; } = new();

        public bool Initialized { get; private set; }

        public int SetCalls { get; private set; }

        public Task InitializeAsync(CancellationToken cancellationToken = default)
        {
            Initialized = true;
            return Task.CompletedTask;
        }

        public Task<ServiceRoutingOptions> GetServiceRoutingAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(Options);

        public Task SetServiceRoutingAsync(ServiceRoutingOptions options, CancellationToken cancellationToken = default)
        {
            SetCalls++;
            Options = options;
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<SplitTunnelProfile>> ListProfilesAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<SplitTunnelProfile?> GetProfileAsync(string id, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<SplitTunnelProfile> SaveProfileAsync(SplitTunnelProfile profile, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<bool> DeleteProfileAsync(string id, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<SplitTunnelProfile> CloneProfileAsync(string sourceId, string newName, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<SplitTunnelProfile> GetActiveProfileAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task SetActiveProfileAsync(string profileId, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<bool> GetSplitTunnelingEnabledAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task SetSplitTunnelingEnabledAsync(bool enabled, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<SplitTunnelProfile> SetProfileEnabledAsync(string profileId, bool enabled, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
