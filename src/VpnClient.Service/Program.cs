using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Serilog;
using VpnClient.Contracts;
using VpnClient.Core.Checking;
using VpnClient.Core.DependencyInjection;
using VpnClient.Core.SingBox;
using VpnClient.Core.Sources;
using VpnClient.Core.SplitTunneling;
using VpnClient.Service;
using VpnClient.Service.Apps;
using VpnClient.Service.Checking;
using VpnClient.Service.Connection;
using VpnClient.Service.CoreProcess;
using VpnClient.Service.Ipc;
using VpnClient.Service.Security;
using VpnClient.Service.System;

if (args.Any(static arg =>
        string.Equals(arg, "uninstall-cleanup", StringComparison.OrdinalIgnoreCase)
        || string.Equals(arg, "--uninstall-cleanup", StringComparison.OrdinalIgnoreCase)))
{
    if (OperatingSystem.IsWindows())
    {
        var killSwitch = new WfpKillSwitch();
        try
        {
            await killSwitch.SetEnabledAsync(enabled: false, new KillSwitchContext()).ConfigureAwait(false);
        }
        finally
        {
            killSwitch.Dispose();
        }

        var recoveryRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "VpnClient",
            "recovery");
        if (Directory.Exists(recoveryRoot))
        {
            var recovery = new RecoveryManager(recoveryRoot);
            try
            {
                await recovery.RecoverAsync().ConfigureAwait(false);
            }
            finally
            {
                recovery.Dispose();
            }
        }
    }

    return;
}

var programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
var appDataDirectory = Path.Combine(string.IsNullOrEmpty(programData) ? AppContext.BaseDirectory : programData, "VpnClient");
Directory.CreateDirectory(appDataDirectory);

var logDirectory = Path.Combine(appDataDirectory, "logs");
Directory.CreateDirectory(logDirectory);
var runtimeDirectory = Path.Combine(appDataDirectory, "runtime");
Directory.CreateDirectory(runtimeDirectory);
var recoveryDirectory = Path.Combine(appDataDirectory, "recovery");
Directory.CreateDirectory(recoveryDirectory);
var databasePath = Path.Combine(appDataDirectory, "vpnclient.db");

if (OperatingSystem.IsWindows())
{
    RestrictedDirectory.CreateRestricted(appDataDirectory);
    RestrictedDirectory.CreateRestricted(logDirectory);
    RestrictedDirectory.CreateRestricted(runtimeDirectory);
    RestrictedDirectory.CreateRestricted(recoveryDirectory);
}

Log.Logger = new LoggerConfiguration()
    .MinimumLevel.Information()
    .Enrich.FromLogContext()
    .WriteTo.Console(formatProvider: CultureInfo.InvariantCulture)
    .WriteTo.File(
        Path.Combine(logDirectory, "service-.log"),
        formatProvider: CultureInfo.InvariantCulture,
        rollingInterval: RollingInterval.Day,
        retainedFileCountLimit: 14,
        outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {SourceContext} {Message:lj}{NewLine}")
    .CreateLogger();

try
{
    var configuration = new ConfigurationBuilder()
        .SetBasePath(AppContext.BaseDirectory)
        .AddJsonFile("appsettings.json", optional: true, reloadOnChange: false)
        .AddJsonFile("appsettings.Development.json", optional: true, reloadOnChange: false)
        .AddEnvironmentVariables()
        .Build();

    var builder = Host.CreateDefaultBuilder(args);
    builder.UseSerilog();

    var allowedUserSids = ReadAllowedUserSids(configuration);
    var architecture = RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "win-arm64" : "win-x64";
    var executableName = "sing-box.exe";
    var baseDirectory = AppContext.BaseDirectory;
    var bundledCorePath = Path.Combine(baseDirectory, "tools", "sing-box", architecture, executableName);
    var rootCorePath = Path.Combine(baseDirectory, executableName);
    var executablePath = File.Exists(bundledCorePath) ? bundledCorePath : rootCorePath;
    var expectedSha256 = architecture == "win-arm64" ? SingBoxRelease.WindowsArm64Sha256 : SingBoxRelease.WindowsX64Sha256;

    var singBoxOptions = new SingBoxOptions
    {
        ExecutablePath = executablePath,
        WorkingDirectory = Path.Combine(runtimeDirectory, "core-work"),
        RuntimeDirectory = runtimeDirectory,
        RequireWintun = true,
        RequiredSha256 = expectedSha256,
        CheckTimeout = TimeSpan.FromSeconds(10),
        StopTimeout = TimeSpan.FromSeconds(5),
    };
    Directory.CreateDirectory(singBoxOptions.WorkingDirectory);

    var renderOptions = new SingBoxRenderOptions
    {
        Mode = VpnConnectionMode.Tunnel,
        AdapterName = configuration["Vpn:AdapterName"] ?? "VpnClient",
        BlockIpv6 = ReadBoolean(configuration["Vpn:BlockIpv6"], fallback: true),
        StrictRoute = ReadBoolean(configuration["Vpn:StrictRoute"], fallback: true),
        LanBypass = ReadBoolean(configuration["Vpn:LanBypass"], fallback: true),
        DnsLeakProtection = ReadBoolean(configuration["Vpn:DnsLeakProtection"], fallback: true),
        SplitTunneling = new SplitTunnelingOptions
        {
            RuleSetDirectory = Path.Combine(runtimeDirectory, "split-tunneling"),
            PreferExternalRuleSets = true,
        },
    };

    var runtimeHealthOptions = new RuntimeHealthOptions
    {
        Enabled = RuntimeHealthStateStore.ReadEnabled(
            fallback: ReadBoolean(configuration["Vpn:RuntimeHealth:Enabled"], fallback: true)),
        ProbeInterval = TimeSpan.FromSeconds(ReadInt(configuration["Vpn:RuntimeHealth:ProbeIntervalSeconds"], fallback: 15, minimum: 2)),
        ProbeTimeout = TimeSpan.FromSeconds(ReadInt(configuration["Vpn:RuntimeHealth:ProbeTimeoutSeconds"], fallback: 5, minimum: 1)),
        FailureThreshold = ReadInt(configuration["Vpn:RuntimeHealth:FailureThreshold"], fallback: 3, minimum: 1),
        MaxFailoverAttempts = ReadInt(configuration["Vpn:RuntimeHealth:MaxFailoverAttempts"], fallback: 5, minimum: 1),
    };
    runtimeHealthOptions.Validate();

    var serverAutoCheckOptions = new ServerAutoCheckOptions
    {
        Enabled = ReadBoolean(configuration["Vpn:AutoCheck:Enabled"], fallback: true),
        RemoveFailedServers = ReadBoolean(configuration["Vpn:AutoCheck:RemoveFailedServers"], fallback: true),
        KeepFavorites = ReadBoolean(configuration["Vpn:AutoCheck:KeepFavorites"], fallback: true),
        KeepManual = ReadBoolean(configuration["Vpn:AutoCheck:KeepManual"], fallback: true),
        StartupDelay = TimeSpan.FromSeconds(ReadInt(configuration["Vpn:AutoCheck:StartupDelaySeconds"], fallback: 15, minimum: 0)),
        PollInterval = TimeSpan.FromSeconds(ReadInt(configuration["Vpn:AutoCheck:PollIntervalSeconds"], fallback: 60, minimum: 5)),
        SuccessRecheckInterval = TimeSpan.FromMinutes(ReadInt(configuration["Vpn:AutoCheck:SuccessRecheckMinutes"], fallback: 30, minimum: 1)),
        FailureRecheckInterval = TimeSpan.FromMinutes(ReadInt(configuration["Vpn:AutoCheck:FailureRecheckMinutes"], fallback: 120, minimum: 1)),
        BatchSize = ReadInt(configuration["Vpn:AutoCheck:BatchSize"], fallback: 8, minimum: 1),
        BatchDelay = TimeSpan.FromSeconds(ReadInt(configuration["Vpn:AutoCheck:BatchDelaySeconds"], fallback: 2, minimum: 0)),
        MaxChecksPerCycle = ReadInt(configuration["Vpn:AutoCheck:MaxChecksPerCycle"], fallback: 128, minimum: 1),
    };
    serverAutoCheckOptions.Validate();

    var checkOptions = new ServerCheckOptions
    {
        VerificationUrls = ReadVerificationUrls(configuration),
        StabilityProbes = ReadInt(configuration["Vpn:Checks:StabilityProbes"], fallback: 3, minimum: 1, maximum: 10),
        CheckSpeed = ReadBoolean(configuration["Vpn:Checks:CheckSpeed"], fallback: true),
        CheckUpload = ReadBoolean(configuration["Vpn:Checks:CheckUpload"], fallback: false),
        DownloadSpeedUrl = ReadHttpUri(
            configuration["Vpn:Checks:DownloadSpeedUrl"],
            fallback: "https://speed.cloudflare.com/__down?bytes=524288"),
        UploadSpeedUrl = ReadHttpUri(
            configuration["Vpn:Checks:UploadSpeedUrl"],
            fallback: "https://speed.cloudflare.com/__up"),
        SpeedSampleBytes = ReadInt(configuration["Vpn:Checks:SpeedSampleBytes"], fallback: 512 * 1024, minimum: 1024, maximum: 16 * 1024 * 1024),
        SpeedTimeout = TimeSpan.FromSeconds(ReadInt(configuration["Vpn:Checks:SpeedTimeoutSeconds"], fallback: 15, minimum: 1)),
        SpeedRefreshInterval = TimeSpan.FromHours(ReadInt(configuration["Vpn:Checks:SpeedRefreshHours"], fallback: 12, minimum: 1, maximum: 168)),
    };
    checkOptions.Validate();

    var serverMaintenanceOptions = new ServerMaintenanceOptions
    {
        Enabled = ReadBoolean(configuration["Vpn:Maintenance:Enabled"], fallback: true),
        StartupDelay = TimeSpan.FromMinutes(ReadInt(configuration["Vpn:Maintenance:StartupDelayMinutes"], fallback: 5, minimum: 0)),
        Interval = TimeSpan.FromHours(ReadInt(configuration["Vpn:Maintenance:IntervalHours"], fallback: 24, minimum: 1)),
        CheckHistoryRetention = TimeSpan.FromDays(ReadInt(configuration["Vpn:Maintenance:CheckHistoryRetentionDays"], fallback: 30, minimum: 1)),
        ServerRetention = TimeSpan.FromDays(ReadInt(configuration["Vpn:Maintenance:ServerRetentionDays"], fallback: 14, minimum: 1)),
        KeepFavorites = ReadBoolean(configuration["Vpn:Maintenance:KeepFavorites"], fallback: true),
        KeepManual = ReadBoolean(configuration["Vpn:Maintenance:KeepManual"], fallback: true),
    };
    serverMaintenanceOptions.Validate();

    builder.ConfigureServices(services =>
    {
        if (OperatingSystem.IsWindows())
        {
            services.AddWindowsService(options => options.ServiceName = "VpnClient.Service");
        }

        services.AddVpnClientCore(databasePath);
        services.RemoveAll<ServerCheckOptions>();
        services.AddSingleton(checkOptions);
        services.AddSingleton(serviceProvider => new DefaultSourceSeeder(
            serviceProvider.GetRequiredService<VpnClient.Core.Persistence.IServerRepository>(),
            markerPath: Path.Combine(appDataDirectory, "default-sources-seeded")));
        services.AddSingleton<ISplitTunnelRepository>(_ => new VpnClient.Core.Persistence.SqliteSplitTunnelRepository(databasePath));
        services.AddSingleton<IApplicationDiscoveryService, WindowsApplicationDiscoveryService>();
        services.AddHttpClient<SourceSyncService>();

        // Connect Best uses real per-server temporary sing-box probes instead of testing one shared proxy.
        // The interactive checker is L2: reachability probes plus throttled speed samples.
        services.RemoveAll<IServerChecker>();
        services.AddSingleton(singBoxOptions);
        services.AddSingleton<IServerChecker>(serviceProvider => new SingBoxServerChecker(
            serviceProvider.GetRequiredService<SingBoxOptions>(),
            checkOptions,
            serviceProvider.GetRequiredService<ITcpHandshakeChecker>(),
            serviceProvider.GetRequiredService<IProxyHttpChecker>(),
            serviceProvider.GetRequiredService<VpnClient.Core.Persistence.IServerCheckRepository>()));
        services.AddSingleton<ServerCheckGate>();
        services.AddSingleton(serverAutoCheckOptions);
        services.AddSingleton(serverMaintenanceOptions);
        services.AddSingleton<ServerMaintenanceService>();
        services.AddSingleton<ServerAutoCheckService>(serviceProvider => new ServerAutoCheckService(
            serviceProvider.GetRequiredService<VpnClient.Core.Persistence.IServerRepository>(),
            serviceProvider.GetRequiredService<VpnClient.Core.Persistence.IServerCheckRepository>(),
            CreateAutoCheckChecker(serviceProvider, checkOptions),
            serviceProvider.GetRequiredService<ServerCheckGate>(),
            serverAutoCheckOptions,
            serviceProvider.GetRequiredService<ConnectionManager>().HandleAutoRemovedServersAsync));

        services.AddSingleton(renderOptions);
        services.AddSingleton(runtimeHealthOptions);
        services.AddSingleton(_ => new SingBoxProcess(singBoxOptions));
        services.AddSingleton(_ => new RecoveryManager(recoveryDirectory));
        services.AddSingleton<IKillSwitchManager, WfpKillSwitch>();
        services.AddSingleton<ConnectionManager>(serviceProvider => new ConnectionManager(
            serviceProvider.GetRequiredService<VpnClient.Core.Persistence.IServerRepository>(),
            serviceProvider.GetRequiredService<VpnClient.Core.Persistence.IServerCheckRepository>(),
            serviceProvider.GetRequiredService<ISplitTunnelRepository>(),
            serviceProvider.GetRequiredService<IServerChecker>(),
            serviceProvider.GetRequiredService<ConnectBestSelector>(),
            serviceProvider.GetRequiredService<SourceSyncService>(),
            serviceProvider.GetRequiredService<IApplicationDiscoveryService>(),
            serviceProvider.GetRequiredService<SingBoxProcess>(),
            serviceProvider.GetRequiredService<RecoveryManager>(),
            serviceProvider.GetRequiredService<IProxyHttpChecker>(),
            renderOptions,
            verificationUrls: checkOptions.VerificationUrls,
            verificationTimeout: TimeSpan.FromSeconds(15),
            killSwitch: serviceProvider.GetRequiredService<IKillSwitchManager>(),
            runtimeHealthOptions: runtimeHealthOptions,
            serverCheckGate: serviceProvider.GetRequiredService<ServerCheckGate>(),
            bulkServerChecker: CreateReachabilityChecker(serviceProvider, checkOptions),
            logger: serviceProvider.GetRequiredService<ILogger<ConnectionManager>>()));
        services.AddSingleton(new PipeSecurityOptions { AllowedUserSids = allowedUserSids });
        services.AddHostedService<IpcServer>();
        services.AddHostedService<EventPipeServer>();
        services.AddHostedService<SourceSyncScheduler>();
        services.AddHostedService<ServerAutoCheckScheduler>();
        services.AddHostedService<ServerMaintenanceScheduler>();
        services.AddHostedService<ConnectionHealthMonitor>();
    });

    var host = builder.Build();
    Log.Information("VpnClient.Service starting.");

    try
    {
        var seeded = await host.Services.GetRequiredService<DefaultSourceSeeder>().SeedAsync().ConfigureAwait(false);
        if (seeded > 0)
        {
            Log.Information("Seeded {Count} built-in free public source(s).", seeded);
        }
    }
    catch (Exception ex)
    {
        Log.Warning("Built-in source seeding failed. ErrorType={ErrorType}", ex.GetType().Name);
    }

    if (OperatingSystem.IsWindows())
    {
        await host.Services.GetRequiredService<RecoveryManager>().RecoverAsync().ConfigureAwait(false);
        host.Services.GetRequiredService<SingBoxProcess>().CleanupStaleRuntimeFiles();
        await host.Services.GetRequiredService<ConnectionManager>().RestoreKillSwitchAsync().ConfigureAwait(false);
    }

    await host.RunAsync().ConfigureAwait(false);
}
catch (Exception ex)
{
    Log.Fatal("VpnClient.Service terminated. ErrorType={ErrorType}", ex.GetType().Name);
}
finally
{
    await Log.CloseAndFlushAsync().ConfigureAwait(false);
}

static SingBoxServerChecker CreateAutoCheckChecker(IServiceProvider serviceProvider, ServerCheckOptions checkOptions)
{
    // Background auto-check keeps the strict L1 reachability gate (two HTTP 204 probes per
    // target, strict 2/2 quorum) while also refreshing speed samples: fresh measurements from
    // history are reused, and stale or missing samples are measured during the regular check
    // (as controlled by Vpn:Checks:CheckSpeed/CheckUpload and SpeedRefreshHours).
    return new SingBoxServerChecker(
        serviceProvider.GetRequiredService<SingBoxOptions>(),
        checkOptions with
        {
            MaxConcurrency = 4,
            StabilityProbes = 2,
        },
        serviceProvider.GetRequiredService<ITcpHandshakeChecker>(),
        serviceProvider.GetRequiredService<IProxyHttpChecker>(),
        serviceProvider.GetRequiredService<VpnClient.Core.Persistence.IServerCheckRepository>());
}

static SingBoxServerChecker CreateReachabilityChecker(IServiceProvider serviceProvider, ServerCheckOptions checkOptions)
{
    // Bulk and failover L1 probes answer "which servers are reachable" and skip the expensive
    // speed measurement: two HTTP 204 probes per verification target with a strict 2/2 quorum,
    // so flaky servers fail. Speed belongs to interactive checks and the automatic background
    // speed refresh.
    return new SingBoxServerChecker(
        serviceProvider.GetRequiredService<SingBoxOptions>(),
        checkOptions with
        {
            MaxConcurrency = 4,
            StabilityProbes = 2,
            CheckSpeed = false,
            CheckUpload = false,
        },
        serviceProvider.GetRequiredService<ITcpHandshakeChecker>(),
        serviceProvider.GetRequiredService<IProxyHttpChecker>());
}

static string[] ReadAllowedUserSids(IConfiguration configuration)
{
    var raw = Environment.GetEnvironmentVariable("VPNCLIENT_ALLOWED_USER_SIDS")
        ?? configuration["Pipe:AllowedUserSids"]
        ?? string.Empty;
    return raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}

static bool ReadBoolean(string? value, bool fallback)
{
    return bool.TryParse(value, out var parsed) ? parsed : fallback;
}

static int ReadInt(string? value, int fallback, int minimum, int maximum = int.MaxValue)
{
    return int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
        && parsed >= minimum
        && parsed <= maximum
            ? parsed
            : fallback;
}

static IReadOnlyList<Uri> ReadVerificationUrls(IConfiguration configuration)
{
    var configured = configuration.GetSection("Vpn:VerificationUrls")
        .GetChildren()
        .Select(static child => child.Value?.Trim())
        .Where(static value => !string.IsNullOrEmpty(value))
        .Select(static value => ParseHttpUri(value!))
        .ToList();
    if (configured.Count > 0)
    {
        return configured;
    }

    var legacy = configuration["Vpn:VerificationUrl"]?.Trim();
    if (!string.IsNullOrEmpty(legacy))
    {
        // Keep a custom primary target first, but still require the default targets so a
        // server that only passes one host cannot mask blocked destinations.
        var primary = ParseHttpUri(legacy);
        var urls = new List<Uri> { primary };
        urls.AddRange(VerificationDefaults.Urls.Where(url =>
            !string.Equals(url.AbsoluteUri, primary.AbsoluteUri, StringComparison.OrdinalIgnoreCase)));
        return urls;
    }

    return VerificationDefaults.Urls;
}

static Uri ParseHttpUri(string value)
{
    if (!Uri.TryCreate(value, UriKind.Absolute, out var uri)
        || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
    {
        throw new InvalidOperationException("Check URL must be an absolute HTTP/HTTPS URI.");
    }

    return uri;
}

static Uri? ReadHttpUri(string? value, string fallback)
{
    var raw = value is null ? fallback : value.Trim();
    if (raw.Length == 0)
    {
        return null;
    }

    if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri)
        || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
    {
        throw new InvalidOperationException("Check URL must be an absolute HTTP/HTTPS URI.");
    }

    return uri;
}
