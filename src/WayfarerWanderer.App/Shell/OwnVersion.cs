using System.Reflection;

namespace WayfarerWanderer.App.Shell;

/// <summary>Wayfarer's own version, as Directory.Build.props declares it, without the build's source revision: what its
/// windows show. Passenger.Core's <c>Product.Version</c> is the vendored libraries' version, not Wayfarer's.</summary>
public static class OwnVersion
{
    private static readonly string Informational =
        typeof(OwnVersion).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0";

    public static string Shown { get; } = Informational.Split('+')[0];

    /// <summary>The full hash of the commit Wayfarer was built from (the SDK adds it to the informational version), or null
    /// for a build from source outside Git.</summary>
    public static string? Commit { get; } = Informational.Split('+') is [_, { Length: > 0 } commit, ..] ? commit : null;
}
