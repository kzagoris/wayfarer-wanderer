namespace WayfarerWanderer.Jvm;

/// <summary>A JVM home as its <c>release</c> file describes it (<see cref="JdkRelease.At"/>): the JVM that runs
/// Wayfarer's own tools (the project host, the debug adapter) or any JDK a project names. Never the project's JDK
/// choice itself, which the snapshot records separately.</summary>
public sealed record ToolingJvm(string Home, int Feature, string? Version, string? Vendor)
{
    public string Java => Path.Combine(Home, "bin", OperatingSystem.IsWindows() ? "java.exe" : "java");
}

/// <summary>No JVM new enough to run a tool was found, with the homes that were looked at.</summary>
public sealed class ToolingJvmMissingException(string message, IReadOnlyList<string> found) : Exception(message)
{
    public IReadOnlyList<string> Found { get; } = found;
}
