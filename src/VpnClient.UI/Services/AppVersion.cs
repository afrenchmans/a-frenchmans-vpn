using System.Reflection;

namespace VpnClient.UI.Services;

public static class AppVersion
{
    public static string Release { get; } = Resolve(
        typeof(AppVersion).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion,
        typeof(AppVersion).Assembly.GetName().Version);

    public static string Display => "v" + Release;

    public static string Resolve(string? informationalVersion, Version? assemblyVersion)
    {
        if (!string.IsNullOrWhiteSpace(informationalVersion))
        {
            var value = informationalVersion.Trim();
            var metadataIndex = value.IndexOf('+', StringComparison.Ordinal);
            if (metadataIndex >= 0)
            {
                value = value[..metadataIndex];
            }

            value = value.Trim();
            if (value.Length > 0)
            {
                return value;
            }
        }

        if (assemblyVersion is not null)
        {
            var build = Math.Max(assemblyVersion.Build, 0);
            return FormattableString.Invariant($"{assemblyVersion.Major}.{assemblyVersion.Minor}.{build}");
        }

        return "0.0.0";
    }
}
