using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace WayfarerWanderer.Jvm;

/// <summary>
/// The one place a JDK home is read: its <c>bin/java</c> checked and its <c>release</c> file parsed into a
/// <see cref="ToolingJvm"/> (feature, version and vendor). The JDK table, the tooling JVM's search, launch resolution
/// and the build settings all read a home through here, so a JDK is described the same way wherever it is met.
/// </summary>
public static partial class JdkRelease
{
    /// <summary>The JVM at a home, read from its <c>release</c> file; null where there is no java to run or no release
    /// file naming a version.</summary>
    public static ToolingJvm? At(string home)
    {
        if (string.IsNullOrWhiteSpace(home))
        {
            return null;
        }
        string full;
        try
        {
            full = Path.GetFullPath(home);
        }
        catch (Exception unusable) when (unusable is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
        string java = Path.Combine(full, "bin", OperatingSystem.IsWindows() ? "java.exe" : "java");
        if (!File.Exists(java))
        {
            return null;
        }
        string? version;
        string? vendor;
        try
        {
            if (ReadRelease(Path.Combine(full, "release")) is not { } release)
            {
                return null;
            }
            version = ReleaseValue(release, "JAVA_VERSION");
            vendor = ReleaseValue(release, "IMPLEMENTOR");
        }
        catch (Exception missing) when (missing is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
        return version is null ? null : new ToolingJvm(full, Feature(version), version, vendor);
    }

    /// <summary>The longest <c>release</c> file read: a JDK's is a few lines, and the folder it is in may be a project's to name.</summary>
    internal const int LongestRelease = 64 * 1024;

    private static string? ReadRelease(string path)
    {
        using FileStream file = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (file.Length > LongestRelease)
        {
            return null;
        }
        byte[] read = new byte[(int)file.Length];
        return Encoding.UTF8.GetString(read, 0, file.ReadAtLeast(read, read.Length, throwOnEndOfStream: false)).TrimStart('\uFEFF');
    }

    /// <summary>The feature release a version names: 8 for <c>1.8.0_402</c>, 22 for <c>22.0.1</c>.</summary>
    public static int Feature(string version)
    {
        string rest = version.StartsWith("1.", StringComparison.Ordinal) ? version[2..] : version;
        Match digits = LeadingDigits().Match(rest);
        return digits.Success ? int.Parse(digits.Value, CultureInfo.InvariantCulture) : 0;
    }

    /// <summary>The feature release a home holds; null where it holds no JDK.</summary>
    public static int? FeatureAt(string home) => At(home)?.Feature;

    private static string? ReleaseValue(string release, string key)
    {
        foreach (string line in release.Split('\n'))
        {
            string trimmed = line.Trim();
            if (trimmed.StartsWith(key + "=", StringComparison.Ordinal))
            {
                return trimmed[(key.Length + 1)..].Trim('"');
            }
        }
        return null;
    }

    [GeneratedRegex(@"^\d+")]
    private static partial Regex LeadingDigits();
}
