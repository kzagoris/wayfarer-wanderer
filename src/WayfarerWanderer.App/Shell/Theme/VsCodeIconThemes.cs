// After Passenger 72f86ac4 Theme/VsCodeIconThemes.cs (MIT, notices/Passenger/LICENSE): a VS Code file icon
// theme (an extension's iconThemes) as data: its icons' SVGs by id and what it draws under Dark and Light.
// Nothing of an extension runs; the JSON is held to ThemeFiles.MostBytes, a theme to MostIcons icons and
// MostNamed names of each kind, an SVG to ThemeFiles.MostIconBytes. English literals.
using System.Text.Json;
using Passenger.Core;

namespace WayfarerWanderer.App.Shell;

/// <summary>A file icon theme an extension contributes: its id, its label and its file's path inside the extension.</summary>
public sealed record VsCodeIconContribution(string Id, string Label, string Path);

/// <summary>What a VS Code file icon theme draws under one variant, each by its icon's id: a file, a folder and an open
/// folder it names nothing else for, and its icons by a file's name, extension and language and by a folder's name, closed
/// and open, each name and extension matched in any letter case.</summary>
public sealed record VsCodeIconAssociations(string? File, string? Folder, string? FolderExpanded, IReadOnlyDictionary<string, string> FileNames,
    IReadOnlyDictionary<string, string> FileExtensions, IReadOnlyDictionary<string, string> LanguageIds, IReadOnlyDictionary<string, string> FolderNames,
    IReadOnlyDictionary<string, string> FolderNamesExpanded);

/// <summary>The icon a VS Code file icon theme gives a file or folder: its id, null for none, and whether the theme names
/// the file or folder (by its name, an extension or its language) rather than drawing it as any other.</summary>
public readonly record struct VsCodeIconMatch(string? Icon, bool Named);

/// <summary>A VS Code file icon theme as read: its name, each icon's SVG by the icon's id (its path inside the extension),
/// and what it draws under Dark and under Light, the second its <c>light</c> section laid over the first.</summary>
public sealed record VsCodeIconTheme(string Name, IReadOnlyDictionary<string, string> Icons, VsCodeIconAssociations Dark, VsCodeIconAssociations Light)
{
    /// <summary>A file's icon by its name and the name of the folder it is in, as VS Code finds one: its whole name, then each
    /// extension it ends in, the longest first (<c>d.ts</c> before <c>ts</c>, a leading dot's too), each first under its
    /// folder's name (<c>workflows/yml</c>), then its language's id; the theme's file icon where it names none of them.</summary>
    public VsCodeIconMatch FileIcon(string name, string? folder, bool dark, Func<string?> language)
    {
        VsCodeIconAssociations given = dark ? Dark : Light;
        if (Find(given.FileNames, name, folder) is { } named)
        {
            return new VsCodeIconMatch(named, true);
        }
        for (int dot = name.IndexOf('.', StringComparison.Ordinal); dot >= 0 && dot < name.Length - 1; dot = name.IndexOf('.', dot + 1))
        {
            if (Find(given.FileExtensions, name[(dot + 1)..], folder) is { } extended)
            {
                return new VsCodeIconMatch(extended, true);
            }
        }
        return language() is { } id && given.LanguageIds.TryGetValue(id, out string? spoken) ? new VsCodeIconMatch(spoken, true) : new VsCodeIconMatch(given.File, false);
    }

    /// <summary>A folder's icon by its name, open or closed: an open one's by its name where the theme gives one, else its
    /// closed one's; the theme's folder icon where it names none, open or closed.</summary>
    public VsCodeIconMatch FolderIcon(string name, bool open, bool dark)
    {
        VsCodeIconAssociations given = dark ? Dark : Light;
        if ((open && given.FolderNamesExpanded.TryGetValue(name, out string? named)) || given.FolderNames.TryGetValue(name, out named))
        {
            return new VsCodeIconMatch(named, true);
        }
        return new VsCodeIconMatch(open ? given.FolderExpanded ?? given.Folder : given.Folder, false);
    }

    private static string? Find(IReadOnlyDictionary<string, string> associated, string key, string? folder) =>
        (folder is { Length: > 0 } && associated.TryGetValue($"{folder}/{key}", out string? under)) || associated.TryGetValue(key, out under) ? under : null;
}

/// <summary>A VS Code file icon theme's files taken from its extension, by their paths there (the manifest, the theme's
/// JSON and every icon's SVG it draws), its extension's version, and the theme as read.</summary>
public sealed record VsCodeIconTaken(IReadOnlyDictionary<string, byte[]> Files, string Version, VsCodeIconTheme Theme, IReadOnlyList<string> Problems);

/// <summary>Reads VS Code file icon themes (an extension's <c>iconThemes</c>) as data.</summary>
public static class VsCodeIconThemes
{
    /// <summary>The most icons one theme may define.</summary>
    public const int MostIcons = 5000;

    /// <summary>The most file names, extensions, languages or folder names one theme may give icons for, of each kind.</summary>
    public const int MostNamed = 20_000;

    private const int LongestName = 260;
    private const int MostContributed = 100;
    private const int LongestLabel = 128;

    private static readonly string[] Members = ["iconDefinitions", "file", "folder", "folderExpanded", "rootFolder", "rootFolderExpanded", "rootFolderNames",
        "rootFolderNamesExpanded", "fileExtensions", "fileNames", "folderNames", "folderNamesExpanded", "languageIds", "light", "highContrast", "fonts",
        "hidesExplorerArrows", "showLanguageModeIcons"];

    /// <summary>The file icon themes a manifest's <c>contributes.iconThemes</c> names, each with an id, a label and a JSON
    /// file inside the extension; another is passed over and named.</summary>
    public static IReadOnlyList<VsCodeIconContribution> Contributed(string file, JsonElement manifest, List<string> problems)
    {
        IReadOnlyList<JsonElement> contributed = JsonMembers.Items(JsonMembers.Value(manifest, "contributes"), "iconThemes");
        if (contributed.Count > MostContributed)
        {
            throw new FormatException($"contributes {Numbers.Said(contributed.Count)} file icon themes, more than the {MostContributed} Wayfarer reads of one extension");
        }
        List<VsCodeIconContribution> themes = [];
        foreach (JsonElement theme in contributed)
        {
            string? id = JsonMembers.Text(theme, "id");
            string? label = JsonMembers.Text(theme, "label") ?? id;
            string? path = JsonMembers.Text(theme, "path");
            if (id is not { Length: > 0 and <= LongestLabel } || id.Any(char.IsControl) || label is not { Length: > 0 and <= LongestLabel }
                || label.Any(char.IsControl) || path is null || VsCodeThemes.Inside(path, ".") is not { } inside)
            {
                problems.Add($"{file}: a file icon theme it contributes ({ThemeJson.Shown(theme)}) names no id, label or path inside the extension Wayfarer reads, so it was passed over");
                continue;
            }
            themes.Add(new VsCodeIconContribution(id, label, inside));
        }
        return themes;
    }

    /// <summary>A file icon theme from its JSON at <paramref name="path"/> inside its extension, named
    /// <paramref name="name"/>; its icons' SVGs are not read here.</summary>
    public static ThemeRead<VsCodeIconTheme> ReadTheme(string path, string name, ReadOnlyMemory<byte> bytes) =>
        ThemeJson.Read(path, bytes, LenientJson.Document, "VS Code", null, (root, problems) =>
        {
            foreach (JsonProperty member in root.EnumerateObject().Where(m => !Members.Contains(m.Name, StringComparer.Ordinal)))
            {
                problems.Add($"{path}: an iconTheme member \"{member.Name}\" Wayfarer does not read, so it was passed over");
            }
            Dictionary<string, string> icons = Icons(path, root, problems);
            VsCodeIconAssociations dark = Associations(path, root, null, icons, problems);
            VsCodeIconAssociations light = JsonMembers.Object(root, "light") is { } over ? Associations(path, over, dark, icons, problems) : dark;
            if (icons.Count == 0)
            {
                throw new FormatException("draws no icon: it defines no SVG iconDefinitions");
            }
            return new VsCodeIconTheme(name, icons, dark, light);
        });

    /// <summary>A file icon theme of a <c>.vsix</c> by its label or id, with its manifest, its JSON and every SVG it draws
    /// (an SVG that is missing or no SVG passed over and named, so its files and folders keep Wayfarer's icons); why not
    /// where the <c>.vsix</c>, its manifest or the theme cannot be read, or it contributes no such theme.</summary>
    public static (VsCodeIconTaken? Taken, string? Why) FromVsix(byte[] vsix, string named)
    {
        if (VsCodeThemes.Vsix(vsix, out string? unzipped) is not { } files)
        {
            return (null, unzipped);
        }
        return FromFiles(files, named);
    }

    /// <summary>A file icon theme of an extension's files by its label or id, as <see cref="FromVsix"/> takes it.</summary>
    public static (VsCodeIconTaken? Taken, string? Why) FromFiles(VsCodeThemes.ExtensionFile files, string named)
    {
        (byte[]? manifest, string? unread) = files(VsCodeThemes.Manifest);
        if (manifest is null)
        {
            return (null, unread);
        }
        ThemeRead<VsCodeExtension> extension = VsCodeThemes.ReadManifest(VsCodeThemes.Manifest, manifest);
        if (extension.Read is not { } read)
        {
            return (null, extension.Refused);
        }
        if ((read.IconThemes.FirstOrDefault(t => t.Label == named) ?? read.IconThemes.FirstOrDefault(t => t.Id == named)) is not { } contributed)
        {
            return (null, read.IconThemes.Count == 0
                ? $"{read.Id} {read.Version} contributes no file icon theme"
                : $"{read.Id} {read.Version} contributes no file icon theme named {named}: it contributes {string.Join(", ", read.IconThemes.Select(t => t.Label))}");
        }
        (byte[]? json, string? missing) = files(contributed.Path);
        if (json is null)
        {
            return (null, missing);
        }
        ThemeRead<VsCodeIconTheme> theme = ReadTheme(contributed.Path, contributed.Label, json);
        if (theme.Read is not { } whole)
        {
            return (null, theme.Refused);
        }
        Dictionary<string, byte[]> taken = new(StringComparer.Ordinal) { [VsCodeThemes.Manifest] = manifest, [contributed.Path] = json };
        List<string> problems = [.. extension.Problems, .. theme.Problems];
        (Dictionary<string, byte[]> svgs, IReadOnlyList<string> passed) = Svgs(whole, files);
        foreach ((string path, byte[] bytes) in svgs)
        {
            taken[path] = bytes;
        }
        problems.AddRange(passed);
        return (new VsCodeIconTaken(taken, read.Version, whole, problems), null);
    }

    /// <summary>Every SVG a theme draws, each read once through <paramref name="files"/> and checked as a theme's own icon is
    /// (<see cref="ThemeImages.IconWhyNot"/>); one that cannot be is passed over and named.</summary>
    public static (Dictionary<string, byte[]> Svgs, IReadOnlyList<string> Passed) Svgs(VsCodeIconTheme theme, VsCodeThemes.ExtensionFile files)
    {
        Dictionary<string, byte[]> svgs = new(StringComparer.Ordinal);
        List<string> passed = [];
        long retained = 0;
        foreach (string path in theme.Icons.Values.Distinct(StringComparer.Ordinal))
        {
            (byte[]? bytes, string? why) = files(path);
            string? refused = bytes is null ? why : ThemeImages.IconWhyNot($"{theme.Name}'s icon {path}", bytes);
            if (refused is not null)
            {
                passed.Add($"{refused}, so the files it stands for keep Wayfarer's icons");
                continue;
            }
            // All of a theme's SVGs are retained together, so their total is held to its own budget (each is
            // already held to a file's): past it, no more are read in at all.
            if (retained + bytes!.Length > ThemeFiles.MostThemeIconBytes)
            {
                passed.Add($"{theme.Name}'s icons together are more than the {Sizes.Said(ThemeFiles.MostThemeIconBytes)} Wayfarer keeps for one theme, so the rest were passed over and the files they stand for keep Wayfarer's icons");
                break;
            }
            retained += bytes.Length;
            svgs[path] = bytes;
        }
        return (svgs, passed);
    }

    /// <summary>Each icon a theme defines as an SVG's path inside the extension, beside the theme's file; a font's character
    /// or another kind of picture is passed over, named once for all.</summary>
    private static Dictionary<string, string> Icons(string path, JsonElement root, List<string> problems)
    {
        IReadOnlyList<JsonProperty> defined = JsonMembers.Properties(root, "iconDefinitions");
        if (defined.Count > MostIcons)
        {
            throw new FormatException($"defines {Numbers.Said(defined.Count)} icons, more than the {MostIcons} Wayfarer reads of one file icon theme");
        }
        Dictionary<string, string> icons = new(StringComparer.Ordinal);
        List<string> undrawn = [];
        string folder = Folder(path);
        foreach (JsonProperty icon in defined)
        {
            if (JsonMembers.Text(icon.Value, "iconPath") is { } file && InsideSvg(file, folder) is { } svg)
            {
                icons[icon.Name] = svg;
            }
            else
            {
                undrawn.Add(icon.Name);
            }
        }
        if (undrawn.Count > 0)
        {
            problems.Add($"{path}: {(undrawn.Count == 1 ? "an icon it defines" : $"{Numbers.Said(undrawn.Count)} icons it defines")} ({string.Join(", ", undrawn.Take(5))}{(undrawn.Count > 5 ? ", …" : string.Empty)}) {(undrawn.Count == 1 ? "is" : "are")} no SVG inside the extension, so {(undrawn.Count == 1 ? "it is" : "they are")} passed over");
        }
        return icons;
    }

    /// <summary>An SVG's path inside an extension from one a file names beside <paramref name="folder"/>, or null where it
    /// leaves the extension or is no SVG.</summary>
    private static string? InsideSvg(string path, string folder)
    {
        if (path.Length is 0 or > 260 || path.Any(char.IsControl) || path.Contains(':') || path.StartsWith('/') || path.StartsWith('\\'))
        {
            return null;
        }
        List<string> parts = [.. folder.Split('/', StringSplitOptions.RemoveEmptyEntries).Where(p => p != ".")];
        foreach (string part in path.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (part == "..")
            {
                if (parts.Count == 0)
                {
                    return null;
                }
                parts.RemoveAt(parts.Count - 1);
            }
            else if (part != ".")
            {
                parts.Add(part);
            }
        }
        return parts.Count > 0 && parts[^1].EndsWith(".svg", StringComparison.OrdinalIgnoreCase) ? string.Join('/', parts) : null;
    }

    private static string Folder(string file) => file.LastIndexOf('/') is >= 0 and var slash ? file[..slash] : string.Empty;

    /// <summary>What a section of a theme draws, each name, extension, language and icon an icon it defines, laid over
    /// <paramref name="under"/> where it is the <c>light</c> section.</summary>
    private static VsCodeIconAssociations Associations(string path, JsonElement section, VsCodeIconAssociations? under, Dictionary<string, string> icons,
        List<string> problems)
    {
        int unknown = 0;
        string? Single(string member)
        {
            if (JsonMembers.Text(section, member) is not { } id)
            {
                return null;
            }
            if (icons.ContainsKey(id))
            {
                return id;
            }
            unknown++;
            return null;
        }
        Dictionary<string, string> Named(string member, IReadOnlyDictionary<string, string>? beneath)
        {
            Dictionary<string, string> named = beneath is null ? new(StringComparer.OrdinalIgnoreCase) : new(beneath, StringComparer.OrdinalIgnoreCase);
            IReadOnlyList<JsonProperty> given = JsonMembers.Properties(section, member);
            if (given.Count > MostNamed)
            {
                throw new FormatException(under is null
                    ? $"gives {Numbers.Said(given.Count)} {member}, more than the {MostNamed} Wayfarer reads of one kind"
                    : $"gives light {member} {Numbers.Said(given.Count)}, more than the {MostNamed} Wayfarer reads of one kind");
            }
            foreach (JsonProperty entry in given)
            {
                if (entry.Name.Length is 0 or > LongestName || entry.Value.ValueKind != JsonValueKind.String || !icons.ContainsKey(entry.Value.GetString()!))
                {
                    unknown++;
                    continue;
                }
                named[entry.Name] = entry.Value.GetString()!;
            }
            return named;
        }
        VsCodeIconAssociations read = new(Single("file") ?? under?.File, Single("folder") ?? under?.Folder, Single("folderExpanded") ?? under?.FolderExpanded,
            Named("fileNames", under?.FileNames), Named("fileExtensions", under?.FileExtensions), Named("languageIds", under?.LanguageIds),
            Named("folderNames", under?.FolderNames), Named("folderNamesExpanded", under?.FolderNamesExpanded));
        if (unknown > 0)
        {
            problems.Add(under is null
                ? $"{path}: {(unknown == 1 ? "an icon it names" : $"{Numbers.Said(unknown)} icons it names")} {(unknown == 1 ? "is" : "are")} not among its iconDefinitions, so {(unknown == 1 ? "it was" : "they were")} passed over"
                : $"{path}: {(unknown == 1 ? "a light icon it names" : $"{Numbers.Said(unknown)} light icons it names")} {(unknown == 1 ? "is" : "are")} not among its iconDefinitions, so {(unknown == 1 ? "it was" : "they were")} passed over");
        }
        return read;
    }
}
