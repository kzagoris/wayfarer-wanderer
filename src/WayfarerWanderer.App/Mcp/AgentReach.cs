// From Passenger 91ab762a src/Passenger.App/Mcp/AgentReach.cs, MIT (notices/Passenger/LICENSE): reduced to the open
// folder, and to read only, the JDK and library sources Go to Declaration opens; the solutions and AppHosts reached beside
// the folder, the packages' and the SDK's files and the C# server's stubs cut.
using Passenger.Core;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App.Mcp;

/// <summary>What of the disk an agent's tools reach, every path a tool takes asked here: the folder open in the window, to
/// read and change; and only to read, what Go to Declaration leads to outside it, each read-only in the editor: a JDK's or a
/// library's class as JDT LS gives its source or decompiles it (<see cref="EditorWindow.JdtSources"/>), and the Maven local
/// repository's files (a library's sources jar unpacked beside it). A path is canonical (<see cref="PathNames.Canonical"/>),
/// so one through a link out of the folder is where it leads.</summary>
public static class AgentReach
{
    /// <summary>Whether an agent may change a file or folder (a canonical path): only the open folder's.</summary>
    public static bool Changes(string path, string? folder) => folder is not null && PathNames.Within(path, folder);

    /// <summary>Whether an agent may read a file or folder (a canonical path): those of the folder it may change, and the
    /// files outside it made or kept to be read.</summary>
    public static bool Reads(string path, string? folder) => Changes(path, folder)
        || PathNames.IsUnder(path, Canonical(EditorWindow.JdtSources))
        || PathNames.IsUnder(path, Canonical(MavenCentral.LocalRepository()));

    private static string Canonical(string folder)
    {
        try
        {
            return PathNames.Canonical(folder);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return folder;
        }
    }
}
