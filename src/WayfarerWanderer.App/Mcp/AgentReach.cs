// From Passenger 91ab762a src/Passenger.App/Mcp/AgentReach.cs, MIT (notices/Passenger/LICENSE): reduced to the open
// folder, and to read only, the JDK and library sources Go to Declaration opens; the solutions and AppHosts reached beside
// the folder, the packages' and the SDK's files and the C# server's stubs cut.
using Passenger.Core;
using WayfarerWanderer.App.Shell.State;

namespace WayfarerWanderer.App.Mcp;

/// <summary>What of the disk an agent's tools reach, every path a tool takes asked here: the folder open in the window, to
/// read and change; and only to read, what Go to Declaration leads to outside it, read-only in the editor: a JDK's or a
/// library's class as JDT LS gives its source or decompiles it, written in the state's own folder of them
/// (<see cref="EditorWindow.JdtSources"/>), never where that is not the user's alone. Nothing else outside the folder, the
/// Maven local repository's jars and files included, which no declaration opens. A path is canonical
/// (<see cref="PathNames.Canonical"/>), so one through a link out of the folder is where it leads.</summary>
public static class AgentReach
{
    /// <summary>Whether an agent may change a file or folder (a canonical path): only the open folder's, and never what keeps
    /// the person's answers, where the folder holds that.</summary>
    public static bool Changes(string path, string? folder) => folder is not null && PathNames.Within(path, folder) && !KeepsAnswers(path);

    /// <summary>Whether a file (a canonical path) keeps what the person allowed: the settings, with the folders agents join and
    /// the tools they use unasked, or the folders trusted. A file tool that wrote it would allow itself the rest.</summary>
    public static bool KeepsAnswers(string path) => Answers.Value.Any(kept => PathNames.Same(path, kept));

    private static readonly Lazy<string[]> Answers = new(() =>
        [.. new[] { StateStore.SettingsFile, StateStore.TrustFile }.Select(name => PathNames.Canonical(Path.GetFullPath(Path.Combine(StateStore.DefaultRoot, name))))]);

    /// <summary>Whether an agent may read a file or folder (a canonical path): those of the folder it may change, and the
    /// classes' sources Go to Declaration wrote to be read.</summary>
    public static bool Reads(string path, string? folder) => Changes(path, folder)
        || Sources.Value is { } sources && PathNames.IsUnder(path, sources) && PathNames.HasExtension(path, [".java"]);

    /// <summary>The folder Go to Declaration writes the classes' sources in, canonical, made the user's own; null where it
    /// cannot be (a link, another user's), which then reaches nothing.</summary>
    private static readonly Lazy<string?> Sources = new(() =>
    {
        try
        {
            return EditorWindow.OwnJdtSources();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    });
}
