using Microsoft.Extensions.DependencyInjection;
using VpnClient.Core.Checking;
using VpnClient.Core.Persistence;
using VpnClient.Core.Security;

namespace VpnClient.Core.DependencyInjection;

public static class VpnClientCoreServiceCollectionExtensions
{
    public static IServiceCollection AddVpnClientCore(this IServiceCollection services, string databasePath)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);

        if (OperatingSystem.IsWindows())
        {
            services.AddSingleton<ISecretProtector, WindowsDpapiSecretProtector>();
        }
        else
        {
            throw new PlatformNotSupportedException("VpnClient.Core secret storage requires Windows DPAPI.");
        }

        services.AddSingleton<IServerRepository>(serviceProvider =>
            new SqliteServerRepository(databasePath, serviceProvider.GetRequiredService<ISecretProtector>()));
        services.AddSingleton<IServerCheckRepository>(_ => new SqliteServerCheckRepository(databasePath));
        services.AddSingleton<ITcpHandshakeChecker, SocketsTcpHandshakeChecker>();
        services.AddSingleton<IProxyHttpChecker, HttpProxyChecker>();
        services.AddSingleton(new ServerCheckOptions());
        services.AddSingleton<IServerChecker, ServerChecker>();
        services.AddSingleton(new ServerRatingOptions());
        services.AddSingleton<ConnectBestSelector>();
        return services;
    }
}
