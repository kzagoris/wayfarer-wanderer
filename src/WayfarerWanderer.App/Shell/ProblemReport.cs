// From Passenger ebfb2ddc src/Passenger.App/ProblemReport.cs, MIT (notices/Passenger/LICENSE): Help's report alone, for
// Wayfarer's own repository. Left out: an error's report (IDE Internal Errors' Report…, a crash's title, its stack cut to
// fit the address), the language fact (Wayfarer is in English), and upstream's one secrets rule (ContainerSecrets):
// a report's secrets are the URL passwords, lone tokens and query values Wayfarer masks wherever it shows a URL.
using System.Runtime.InteropServices;
using System.Text;
using Passenger.Core;
using Passenger.Text;
using WayfarerWanderer.App.Shell.Vcs;

namespace WayfarerWanderer.App.Shell;

/// <summary>A problem reported on GitHub's new issue page for Wayfarer's repository, filled in for the person to read,
/// change and submit in their browser; Wayfarer sends nothing itself. It holds the repository's form (Now, The aim, Done
/// when) with the person's own words to write, and what this Wayfarer is and runs on, and nothing private
/// (<see cref="ReportPrivacy"/>).</summary>
public static class ProblemReport
{
    /// <summary>GitHub's page for a new issue of Wayfarer's repository, which takes the issue's title and body in its address.</summary>
    public static readonly Uri NewIssue = new("https://github.com/kzagoris/wayfarer-wanderer/issues/new");

    /// <summary>The address of Help's report, its words masked by <paramref name="privacy"/>.</summary>
    public static Uri Address(ReportFacts facts, ReportPrivacy privacy) =>
        new($"{NewIssue.AbsoluteUri}?body={Uri.EscapeDataString(Body(facts.Masked(privacy)))}");

    /// <summary>The body: a note that nothing is sent, the repository's form with the person's words asked for in comments
    /// GitHub shows no one, and the facts.</summary>
    public static string Body(ReportFacts facts)
    {
        StringBuilder body = new();
        body.Append($"<!-- {Product.Name} filled this in. Read it, change or take out anything, then submit it: nothing is sent until you do. -->\n\n");
        body.Append("**Now:** <!-- What happens, as steps someone else can follow. -->\n\n");
        body.Append($"**The aim:** <!-- What you expected {Product.Name} to do instead. -->\n\n");
        body.Append("**Done when:** <!-- What shows it fixed. -->\n\n");
        return body.Append($"**This {Product.Name}:**\n\n").Append(facts.Said).ToString();
    }
}

/// <summary>What this Wayfarer is and runs on, as a report lists it, and the log that keeps its errors.</summary>
public sealed record ReportFacts(string Version, string System, string Processor, string Runtime, string Theme, string Log)
{
    /// <summary>Each fact by its name, in the order a report lists them.</summary>
    public IReadOnlyList<(string Name, string Value)> Listed =>
        [("Version", Version), ("System", System), ("Processor", Processor), ("Runtime", Runtime), ("Theme", Theme), ("Log", Log)];

    /// <summary>The facts as a report's list says them, a line each ("- Version: 0.9.0 (5039509c5a1b)").</summary>
    public string Said => string.Concat(Listed.Select(fact => $"- {fact.Name}: {fact.Value}\n"));

    /// <summary>This Wayfarer's facts, the theme as the window has it (<see cref="ThemeOf"/>); read off the window's thread,
    /// as Linux's names its distribution in a file.</summary>
    public static ReportFacts Of(string theme) => new(
        OwnVersion.Commit is { } commit ? $"{OwnVersion.Shown} ({commit[..Math.Min(12, commit.Length)]})" : $"{OwnVersion.Shown} (built outside Git)",
        SystemNamed(), ProcessorNamed(), Product.Runtime, theme, LogShown(IdeErrors.LogPath, State.StateStore.Named));

    /// <summary>The log's path, inside a state folder WAYFARER_SETTINGS names (anywhere, so no mask knows it) by its place
    /// there alone; else whole, for the masks to take the home folder out of.</summary>
    public static string LogShown(string log, string? named) =>
        named is not null && Path.GetRelativePath(Path.GetFullPath(named), Path.GetFullPath(log)) is { } inside
        && !Path.IsPathRooted(inside) && !inside.StartsWith("..", StringComparison.Ordinal)
            ? $"<{State.StateStore.Variable}>/{inside.Replace('\\', '/')}"
            : log;

    /// <summary>The theme in force by its name and where it comes from, never a folder's or an address's own words; the
    /// system's High Contrast in its place; dark or light; the code's colours where a scheme gives them.</summary>
    public static string ThemeOf(SourcedTheme? look, SourcedTheme? scheme, bool dark, bool highContrast)
    {
        string theme = highContrast ? $"{ThemeSource.HighContrast} (as the system asks)" : look is null ? "the carried theme" : Named(look);
        return $"{theme}, {(dark ? "dark" : "light")}{(scheme is null ? string.Empty : $"; code colours {Named(scheme)}")}";

        static string Named(SourcedTheme theme) => $"{theme.Name} ({theme.From switch
        {
            null => "from a source this build doesn't read",
            { Kind: ThemeSourceKind.BuiltIn } => "carried",
            { Kind: ThemeSourceKind.Added } => "added from a file",
            { Kind: ThemeSourceKind.OpenVsx } => "Open VSX",
            { Kind: ThemeSourceKind.Folder } => "from a folder",
            { Kind: ThemeSourceKind.Web } => "from a web address",
            _ => "from a GitHub repository",
        }})";
    }

    /// <summary>The system as .NET names it, on Linux after the distribution's own name.</summary>
    private static string SystemNamed() => OperatingSystem.IsLinux() && Distribution() is { Length: > 0 } distribution
        ? $"{distribution}, {RuntimeInformation.OSDescription}"
        : RuntimeInformation.OSDescription;

    /// <summary>A Linux distribution's name as its os-release file gives it (PRETTY_NAME); null where none does.</summary>
    private static string? Distribution()
    {
        try
        {
            return ((string[])["/etc/os-release", "/usr/lib/os-release"]).FirstOrDefault(File.Exists) is { } file
                && File.ReadLines(file).FirstOrDefault(line => line.StartsWith(PrettyName, StringComparison.Ordinal)) is { } named
                ? named[PrettyName.Length..].Trim().Trim('"', '\'') : null;
        }
        catch (Exception unread) when (unread is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private const string PrettyName = "PRETTY_NAME=";

    /// <summary>The system's processor, the one Wayfarer runs as where it differs (x64 under Rosetta), and how many the
    /// system has.</summary>
    private static string ProcessorNamed()
    {
        Architecture system = RuntimeInformation.OSArchitecture;
        Architecture own = RuntimeInformation.ProcessArchitecture;
        return $"{Named(system)}{(own == system ? string.Empty : $", running as {Named(own)}")}, {Environment.ProcessorCount} logical processors";

        static string Named(Architecture architecture) => architecture.ToString().ToLowerInvariant();
    }

    /// <summary>The facts with nothing private in them (<see cref="ReportPrivacy.Masked(string)"/>): a theme's name from a person's
    /// folder, the log's path in their home.</summary>
    public ReportFacts Masked(ReportPrivacy privacy) => new(privacy.Masked(Version), privacy.Masked(System), privacy.Masked(Processor),
        privacy.Masked(Runtime), privacy.Masked(Theme), privacy.Masked(Log));
}

/// <summary>What a report never says, as its words are put in: a URL's password, a lone token and a query's values
/// (<see cref="VcsController.UrlsShownIn"/>); an open folder's path, as <see cref="FolderShown"/>; the home folder, as
/// <c>~</c>; the person's user name and the computer's name (which often holds the person's), each as a word.</summary>
public sealed record ReportPrivacy(string Home, string User, string Computer, IReadOnlyList<string> Folders)
{
    public const string FolderShown = "<open folder>";

    public const string UserShown = "<user>";

    public const string ComputerShown = "<computer>";

    /// <summary>This machine's home folder, user and name, and the folders given (the windows' open ones).</summary>
    public static ReportPrivacy OfThisMachine(IReadOnlyList<string> folders) =>
        new(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), Environment.UserName, Environment.MachineName, folders);

    /// <summary>Words with what is private in them masked: secrets first, then the open folders' paths (the longest first,
    /// so a folder inside another is masked whole), the home folder's, and the names.</summary>
    public string Masked(string said) => Masked(said, OperatingSystem.IsMacOS(), PathNames.Canonical);

    /// <summary><see cref="Masked(string)"/> for macOS asked or not, its canonical paths asked of <paramref name="canonical"/>:
    /// macOS asked on any system, so its spellings are held here and not only where Wayfarer runs on it.</summary>
    internal string Masked(string said, bool onMacOS, Func<string, string> canonical)
    {
        string masked = VcsController.UrlsShownIn(said);
        foreach (string folder in LongestFirst(Folders.SelectMany(folder => Spellings(folder, onMacOS, canonical))))
        {
            masked = PathMasked(masked, folder, FolderShown);
        }
        foreach (string home in LongestFirst(Spellings(Home, onMacOS, canonical)))
        {
            masked = PathMasked(masked, home, "~");
        }
        return NameMasked(NameMasked(masked, Computer, ComputerShown), User, UserShown);

        // A spelling that ends another (/tmp/shop of /private/tmp/shop) would leave what stands before it.
        static IEnumerable<string> LongestFirst(IEnumerable<string> spellings) => spellings.Distinct(StringComparer.Ordinal).OrderByDescending(s => s.Length);
    }

    /// <summary>The ways words may write a folder: as given, by its canonical path and as macOS's own link to it
    /// (<see cref="Linked"/>), its separators either way on Windows; none for a disk's root, which every path starts with.</summary>
    private static IEnumerable<string> Spellings(string folder, bool onMacOS, Func<string, string> canonical)
    {
        string given = folder.TrimEnd('/', '\\');
        if (given.Length == 0 || Path.GetPathRoot(folder) is { } root && root.TrimEnd('/', '\\') == given)
        {
            yield break;
        }
        string canonicalized = canonical(given).TrimEnd('/', '\\');
        foreach (string spelled in (string[])[given, canonicalized, Linked(canonicalized, onMacOS, canonical)])
        {
            yield return spelled;
            if (OperatingSystem.IsWindows())
            {
                yield return spelled.Replace('\\', '/');
            }
        }
    }

    /// <summary>A folder under /private as macOS's links to it name it (/tmp/shop of /private/tmp/shop, /var's too), which
    /// many programs write; any other as it is.</summary>
    private static string Linked(string canonicalized, bool onMacOS, Func<string, string> canonical) =>
        onMacOS && canonicalized.StartsWith(MacPrivate + "/", StringComparison.Ordinal)
            && canonicalized[MacPrivate.Length..] is var linked && PathNames.Same(canonical(linked), canonicalized) ? linked : canonicalized;

    private const string MacPrivate = "/private";

    /// <summary>Each place a path is written, in any letter case, as <paramref name="shown"/>, with what follows it: a path
    /// whose name only begins the same (<c>/home/ann</c> of <c>/home/anna</c>) is another's, left as it is.</summary>
    private static string PathMasked(string said, string path, string shown) => Replaced(said, path, shown, (text, end) =>
        end == text.Length || text[end] is '/' or '\\' || !(WordCharacters.IsWord(text[end]) || WordCharacters.Extends(text[end]) || text[end] is '.' or '-'));

    /// <summary>Each place a name is written as a word, in any letter case, as <paramref name="shown"/>; a name shorter
    /// than two characters is left, as it would mask words that are no one's.</summary>
    private static string NameMasked(string said, string name, string shown) => name.Length < 2 ? said : Replaced(said, name, shown, (text, end) =>
        (end == text.Length || !(WordCharacters.IsWord(text[end]) || WordCharacters.Extends(text[end])))
        && (end - name.Length == 0 || !WordCharacters.IsWord(text[end - name.Length - 1])));

    /// <summary>Each place <paramref name="written"/> stands in the words, in any letter case, where <paramref name="ends"/>
    /// says (given the words and where it ends) it stands whole, as <paramref name="shown"/>.</summary>
    private static string Replaced(string said, string written, string shown, Func<string, int, bool> ends)
    {
        StringBuilder? masked = null;
        int from = 0;
        int at = 0;
        while ((at = said.IndexOf(written, at, StringComparison.OrdinalIgnoreCase)) >= 0)
        {
            int end = at + written.Length;
            if (!ends(said, end))
            {
                at++;
                continue;
            }
            (masked ??= new StringBuilder(said.Length)).Append(said, from, at - from).Append(shown);
            from = at = end;
        }
        return masked is null ? said : masked.Append(said, from, said.Length - from).ToString();
    }
}
