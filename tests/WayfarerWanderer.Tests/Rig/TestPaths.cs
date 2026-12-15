namespace WayfarerWanderer.Tests;

/// <summary>Made-up absolute paths, written once as Linux writes them and read as this system writes them:
/// <c>/work/Main.java</c> is <c>C:\work\Main.java</c> on Windows (on the drive the tests run from).</summary>
internal static class TestPaths
{
    public static string Of(string path) => Path.GetFullPath(path);

    /// <summary>The path's <c>file:</c> address, as a language server gives it.</summary>
    public static string AddressOf(string path) => new Uri(Of(path)).AbsoluteUri;
}
