// After Passenger 72f86ac4 Theme/VsCodeIconSets.cs (MIT, notices/Passenger/LICENSE): the VS Code file icon
// themes a theme draws its files and folders with (iconTheme): one fetched from Open VSX by its extension's
// id (at a pinned version, else the newest) and read from its .vsix, or read beside the theme's file; each
// kept beside its theme under Folder with every SVG it draws, so it draws offline, and read from there as the
// theme is laid. Called on any thread. English literals.
using Passenger.Core;

namespace WayfarerWanderer.App.Shell;

/// <summary>The VS Code file icon themes Wayfarer themes draw their files and folders with (<c>iconTheme</c>).</summary>
public static class VsCodeIconSets
{
    /// <summary>The folder a theme's icon themes are kept in beside its file: one of an extension under its id (with the
    /// version it is pinned to, so a dark and a light theme pinned to two versions of one keep both), at their paths in the
    /// extension, and one beside the theme's file under <see cref="BesideFolder"/>, at their paths there.</summary>
    public const string Folder = "iconTheme";

    /// <summary>Where an icon theme named as a file beside its theme is kept under <see cref="Folder"/>, never an id.</summary>
    private const string BesideFolder = "beside";

    /// <summary>Where an icon theme was kept beside its theme: one of an extension under its id (with the version pinned
    /// where one is), beside the theme's file where it is named as a file.</summary>
    public static string KeptUnder(VsCodeBase wanted) =>
        wanted is { Id: { } id, Version: { } pinned } ? $"{Folder}/{id}@{pinned}"
        : wanted.File is not null ? $"{Folder}/{BesideFolder}"
        : $"{Folder}/{wanted.Id ?? BesideFolder}";

    /// <summary>Where a pinned icon theme was kept before its version named its folder: under its id alone.</summary>
    private static string KeptUnderId(VsCodeBase wanted) => $"{Folder}/{wanted.Id}";

    /// <summary>An icon theme fetched from Open VSX: its extension at the version pinned (else its newest), its <c>.vsix</c>
    /// and the theme in it with its SVGs; why not, saying which.</summary>
    public static async Task<(VsCodeIconTaken? Taken, string? Why)> FetchAsync(VsCodeBase wanted, CancellationToken cancel)
    {
        if (wanted is not { Id: { } id, Theme: { } label })
        {
            return (null, $"{wanted.File} is a file beside its theme's, fetched with it rather than from Open VSX");
        }
        (OpenVsxEntry? entry, string? missing) = await OpenVsx.ExtensionAsync(id, wanted.Version, cancel);
        if (entry is null)
        {
            return (null, $"{wanted.Id} could not be had from Open VSX: {missing}");
        }
        (byte[]? vsix, string? why) = await OpenVsx.VsixAsync(entry, cancel);
        if (vsix is null)
        {
            return (null, $"{wanted.Id} could not be had from Open VSX: {why}");
        }
        (VsCodeIconTaken? taken, string? refused) = VsCodeIconThemes.FromVsix(vsix, label);
        return taken is null ? (null, $"{wanted.Id} {entry.Version}'s {wanted.Theme} is refused: {refused}") : (taken, null);
    }

    /// <summary>The files of each icon theme a theme names as a file beside it, its JSON and every SVG it draws, each read by
    /// its path there through <paramref name="read"/> and named by where it is kept beside the theme's file (an SVG that
    /// cannot be read passed over, its files keeping Wayfarer's icons); why not where a JSON cannot be read or is refused.</summary>
    public static async Task<(Dictionary<string, byte[]> Files, string? Why)> BesideAsync(ThemeFile theme, Func<string, Task<(byte[]? Bytes, string? Why)>> read)
    {
        Dictionary<string, byte[]> files = new(StringComparer.Ordinal);
        foreach (VsCodeBase wanted in theme.IconThemes.Where(t => t.File is not null))
        {
            string json = wanted.File!;
            (byte[]? bytes, string? why) = await read(json);
            if (bytes is null)
            {
                return (files, $"{theme.Name}'s file icon theme {json} could not be read: {why}");
            }
            ThemeRead<VsCodeIconTheme> whole = VsCodeIconThemes.ReadTheme(json, NameOf(json), bytes);
            if (whole.Read is not { } icons)
            {
                return (files, $"{theme.Name}'s file icon theme {json} is refused: {whole.Refused}");
            }
            files[$"{KeptUnder(wanted)}/{json}"] = bytes;
            long retained = files.Values.Sum(f => (long)f.Length);
            foreach (string svg in icons.Icons.Values.Distinct(StringComparer.Ordinal))
            {
                (byte[]? drawn, string? unread) = await read(svg);
                if (drawn is not null && ThemeImages.IconWhyNot(svg, drawn) is null)
                {
                    // A theme's SVGs together are held to their budget, each file to its own already.
                    if (retained + drawn.Length > ThemeFiles.MostThemeIconBytes)
                    {
                        IdeErrors.Write($"Themes: {theme.Name}'s icons together are more than the {Sizes.Said(ThemeFiles.MostThemeIconBytes)} Wayfarer keeps for one theme, so the rest are passed over and keep Wayfarer's icons");
                        break;
                    }
                    retained += drawn.Length;
                    files[$"{KeptUnder(wanted)}/{svg}"] = drawn;
                }
                else
                {
                    IdeErrors.Write($"Themes: {theme.Name}'s icon {svg} is passed over, so the files it stands for keep Wayfarer's icons: {unread ?? ThemeImages.IconWhyNot(svg, drawn!)}");
                }
            }
        }
        return (files, null);
    }

    /// <summary>The files of each icon theme a theme names by its extension's id, fetched where it is not kept as named and
    /// merged into <paramref name="into"/> under where each is kept; why not where one cannot be fetched, which the caller
    /// passes over with the theme kept without its icons.</summary>
    public static async Task<string?> KeepByIdAsync(ThemeSource source, bool code, string name, ThemeFile theme,
        Dictionary<string, byte[]> into, CancellationToken cancel)
    {
        foreach (VsCodeBase wanted in theme.IconThemes.Where(t => t.Id is not null))
        {
            if (Kept(source, code, name, wanted, out _) is not null)
            {
                continue;
            }
            (VsCodeIconTaken? taken, string? why) = await FetchAsync(wanted, cancel);
            if (taken is null)
            {
                return why;
            }
            foreach ((string path, byte[] bytes) in taken.Files)
            {
                into[$"{KeptUnder(wanted)}/{path}"] = bytes;
            }
        }
        return null;
    }

    /// <summary>Each icon theme a theme names by its extension's id fetched and kept beside it where it is not kept as
    /// named; why not.</summary>
    public static async Task<string?> KeepAsync(ThemeSource source, bool code, string name, ThemeFile theme, CancellationToken cancel)
    {
        Dictionary<string, byte[]> files = [];
        string? why = await KeepByIdAsync(source, code, name, theme, files, cancel);
        if (why is not null || files.Count == 0)
        {
            return why;
        }
        byte[]? bytes = source.Kind == ThemeSourceKind.BuiltIn ? BuiltInThemes.Bytes(code, name) : KeptThemes.Bytes(source, code, name);
        return bytes is null ? $"{name} is not kept, so its file icon themes cannot be kept beside it"
            : KeptThemes.Keep(source, code, name, bytes, files);
    }

    /// <summary>An icon theme's kept manifest and the folder it is kept in: its own, else for one pinned the one under its id
    /// alone where that holds the version pinned.</summary>
    private static (byte[] Bytes, string Under)? Manifest(VsCodeBase wanted, Func<string, byte[]?> beside)
    {
        string under = KeptUnder(wanted);
        if (beside($"{under}/{VsCodeThemes.Manifest}") is { } own)
        {
            return (own, under);
        }
        return wanted is { Id: not null, Version: { } pinned } && beside($"{KeptUnderId(wanted)}/{VsCodeThemes.Manifest}") is { } earlier
            && VsCodeThemes.ReadManifest(VsCodeThemes.Manifest, earlier).Read?.Version == pinned ? (earlier, KeptUnderId(wanted)) : null;
    }

    /// <summary>The version of an icon theme kept beside its theme by its extension's id, or null where none is kept.</summary>
    public static string? KeptVersion(ThemeSource source, bool code, string name, VsCodeBase wanted) =>
        Manifest(wanted, path => KeptThemes.Beside(source, code, name, path)) is { } manifest
            ? VsCodeThemes.ReadManifest(VsCodeThemes.Manifest, manifest.Bytes).Read?.Version : null;

    /// <summary>An icon theme as kept beside its theme, its files read through <paramref name="beside"/> by their paths beside
    /// the theme's file, and what reads each SVG it draws by its path in the extension: null with no why where none is kept
    /// as named (another extension, label or version), and with why where what is kept does not read.</summary>
    public static (VsCodeIconTheme Theme, Func<string, byte[]?> Svg)? Kept(VsCodeBase wanted, Func<string, byte[]?> beside, out string? why)
    {
        why = null;
        string under = KeptUnder(wanted);
        string? json = wanted.File;
        string name = json is null ? wanted.Theme! : NameOf(json);
        if (json is null)
        {
            if (Manifest(wanted, beside) is not { } manifest
                || VsCodeThemes.ReadManifest(VsCodeThemes.Manifest, manifest.Bytes).Read is not { } extension || extension.Id != wanted.Id
                || (wanted.Version is { } pinned && extension.Version != pinned)
                || (extension.IconThemes.FirstOrDefault(t => t.Label == wanted.Theme) ?? extension.IconThemes.FirstOrDefault(t => t.Id == wanted.Theme)) is not { } contributed)
            {
                return null;
            }
            (json, name, under) = (contributed.Path, contributed.Label, manifest.Under);
        }
        if (beside($"{under}/{json}") is not { } bytes)
        {
            return null;
        }
        ThemeRead<VsCodeIconTheme> read = VsCodeIconThemes.ReadTheme(json, name, bytes);
        why = read.Refused;
        return read.Read is { } theme ? (theme, svg => beside($"{under}/{svg}")) : null;
    }

    /// <summary>An icon theme as kept beside a theme in a source, under the theme's name.</summary>
    public static (VsCodeIconTheme Theme, Func<string, byte[]?> Svg)? Kept(ThemeSource source, bool code, string name, VsCodeBase wanted, out string? why) =>
        Kept(wanted, path => KeptThemes.Beside(source, code, name, path), out why);

    /// <summary>An icon theme's name where it is a file beside its theme: the file's name without its extension.</summary>
    private static string NameOf(string json) => Path.GetFileNameWithoutExtension(json);
}
