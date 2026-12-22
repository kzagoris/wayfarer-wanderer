namespace WayfarerWanderer.Jvm;

/// <summary>The files language servers name by address (<c>file:</c> URIs) in their answers.</summary>
public static class ServerAddress
{
    /// <summary>The path of the file an address names; null for any other address (<c>jdt:</c>, <c>jar:</c>, <c>jrt:</c>).</summary>
    public static string? PathOf(string? address) => Uri.TryCreate(address, UriKind.Absolute, out Uri? uri) ? PathOf(uri) : null;

    /// <inheritdoc cref="PathOf(string?)"/>
    public static string? PathOf(Uri address)
    {
        if (!address.IsFile)
        {
            return null;
        }
        string path = address.LocalPath;
        // kotlin-lsp escapes a drive's colon (file:///c%3A/x), as JDT LS does not (file:///C:/x). .NET takes only the
        // unescaped one for a drive, and gives /c:/x of the other, which names no file.
        return OperatingSystem.IsWindows() && path is ['/', (>= 'a' and <= 'z') or (>= 'A' and <= 'Z'), ':', ..]
            ? $"{char.ToUpperInvariant(path[1])}{path[2..].Replace('/', '\\')}" : path;
    }
}
