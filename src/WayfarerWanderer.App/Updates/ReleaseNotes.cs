// From Passenger 914d39e52 src/Passenger.App/Updates/ReleaseNotes.cs, MIT (notices/Passenger/LICENSE): Wayfarer's notes
// (docs/releases/X.Y.Z.md, carried as release-notes/X.Y.Z.md), English alone, by Wayfarer's own version; the notes of a
// version the build does not carry asked of Wayfarer's GitHub releases (Releases.NotesAsync).
using Passenger.Core;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Previews;

namespace WayfarerWanderer.App.Updates;

/// <summary>The release notes a build carries beside it: a Markdown file a version, the repository's
/// <c>docs/releases/X.Y.Z.md</c> as <c>release-notes/X.Y.Z.md</c>, which the release's own notes on GitHub are too. A patch
/// release's What's New shows its minor version's earlier notes beneath its own (<see cref="Earlier"/>). Notes carrying
/// <see cref="SecurityMarker"/> are a security release's (<see cref="SecurityOf"/>).</summary>
public sealed record ReleaseNotes(string Folder, string Version)
{
    /// <summary>The line, a comment no reader of the notes shows, that makes notes a security release's.</summary>
    public const string SecurityMarker = "<!-- Security release -->";

    /// <summary>The folder beside the app that holds them.</summary>
    public static string CarriedFolder { get; } = Path.Combine(AppContext.BaseDirectory, "release-notes");

    /// <summary>This build's: the notes of the version it is.</summary>
    public static ReleaseNotes Carried { get; } = new(CarriedFolder, OwnVersion.Shown);

    /// <summary>The version's file.</summary>
    public string File => Path.Combine(Folder, Version + ".md");

    /// <summary>Whether the build carries notes of this version.</summary>
    public bool Exists => System.IO.File.Exists(File);

    /// <summary>The notes the folder carries of this version's minor version before it, newest first: those a patch release's
    /// What's New shows beneath its own (0.4.0's under 0.4.1's), none for a minor release's.</summary>
    public IReadOnlyList<ReleaseNotes> Earlier()
    {
        try
        {
            return [.. VersionOrder.NewestFirst(Directory.EnumerateFiles(Folder, "*.md").Select(Path.GetFileNameWithoutExtension).OfType<string>())
                .Where(version => !VersionOrder.IsPrerelease(version) && VersionOrder.SameMinor(version, Version) && VersionOrder.Instance.Compare(version, Version) < 0)
                .Select(version => this with { Version = version })];
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>The notes as written, or null where their file can no longer be read.</summary>
    public string? Read()
    {
        try
        {
            return System.IO.File.ReadAllText(File);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>What a security release's notes say it fixes, the first line of their Security section in plain words with no
    /// full stop, empty where they have none; null for notes not marked a security release's (<see cref="SecurityMarker"/>).</summary>
    public static string? SecurityOf(string notes)
    {
        if (!notes.ReplaceLineEndings("\n").Split('\n').Any(line => line.Trim() == SecurityMarker))
        {
            return null;
        }
        IReadOnlyList<Markdown.Block> blocks = Markdown.Parse(notes);
        int heading = blocks.ToList().FindIndex(b => b is Markdown.Heading { Text: var text } && text.Trim().Equals("Security", StringComparison.OrdinalIgnoreCase));
        Markdown.Block? first = heading < 0 || heading + 1 >= blocks.Count ? null : blocks[heading + 1];
        string said = first switch
        {
            Markdown.Paragraph paragraph => paragraph.Text,
            Markdown.Listing { Items: [[Markdown.Paragraph item, ..], ..] } => item.Text,
            _ => string.Empty,
        };
        return Markdown.Plain(Markdown.Inlines(said.Split('\n')[0].Trim())).TrimEnd().TrimEnd('.');
    }

    /// <summary>The heading a version's notes are shown under, at the page's head and above each earlier version's beneath.</summary>
    public static string HeadingOf(string version) => $"What's New in {Product.Name} {version}";
}
