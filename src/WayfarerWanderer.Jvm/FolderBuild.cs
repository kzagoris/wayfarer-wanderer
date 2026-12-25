using System.Xml;
using Passenger.Core;

namespace WayfarerWanderer.Jvm;

/// <summary>The build a folder holds as the project host would take it, found by looking at its files alone.</summary>
/// <param name="System">The build system; null where the folder has none, or which it has is not known.</param>
/// <param name="EntryFile">The file it starts at, as the owner of an import of the folder has it (<see cref="JvmOwnerKey.EntryFile"/>).</param>
/// <param name="Problem">Why neither can be told without an evaluation, as the end of a sentence about the folder.</param>
internal sealed record FolderBuild(JvmBuildSystem? System, string? EntryFile, string? Problem)
{
    /// <summary>The folder has no build.</summary>
    public static FolderBuild None { get; } = new(null, null, null);

    /// <summary>Whether what is there could not be looked at, with the <see cref="Problem"/> that says so: it is neither a build nor none, and an
    /// import would find no more.</summary>
    public bool IsUnreadable { get; init; }

    /// <summary>The folder as a whole cannot be read, or is not there to be.</summary>
    public static FolderBuild Unreadable { get; } = Unread("cannot be read");

    private static FolderBuild Unread(string problem) => new(null, null, problem) { IsUnreadable = true };

    /// <summary>The files of Maven and Gradle in the order <c>Workspaces.java</c> looks for them. Its evaluators answer with the very
    /// one found: Maven's reads the folder's pom.xml, and Gradle's names its build file in this same order.</summary>
    internal static IReadOnlyList<(string Name, JvmBuildSystem System)> Files { get; } =
    [
        ("pom.xml", JvmBuildSystem.Maven),
        ("settings.gradle.kts", JvmBuildSystem.Gradle),
        ("settings.gradle", JvmBuildSystem.Gradle),
        ("build.gradle.kts", JvmBuildSystem.Gradle),
        ("build.gradle", JvmBuildSystem.Gradle),
    ];

    /// <summary>The longest modules.xml read, the host's own limit (<c>IdeaEvaluator.LONGEST_XML</c>).</summary>
    private const int LongestXml = 8 * 1024 * 1024;

    private const string ModulesFile = ".idea/modules.xml";

    /// <summary>What a folder's build is: Maven's, else Gradle's, else IntelliJ's. Reads the disk, and an IntelliJ project's list of
    /// modules, so it is for a trusted folder only.</summary>
    public static FolderBuild Of(string folder) => Until(folder, CancellationToken.None);

    /// <summary><see cref="Of"/> for a look that may be given up.</summary>
    /// <param name="folder">The folder.</param>
    /// <param name="stop">Ends it between two entries read; one read that has begun is waited for.</param>
    internal static FolderBuild Until(string folder, CancellationToken stop)
    {
        foreach ((string name, JvmBuildSystem system) in Files)
        {
            stop.ThrowIfCancellationRequested();
            if (HasFile(Path.Combine(folder, name)) is var has && has != false)
            {
                return has is null ? Unread($"has a {name} that cannot be read") : new(system, name, null);
            }
        }
        // As IdeaEvaluator.owns and evaluate: the project's list where it lists a module that is there, else the folder's one .iml.
        return Listed(folder, stop) ?? OfModuleFile(folder, stop);
    }

    /// <summary>Whether a path leads to a file, by its links; null where that cannot be told, as nobody may look.</summary>
    private static bool? HasFile(string path)
    {
        const int invalidName = unchecked((int)0x8007007B), badPath = unchecked((int)0x800700A1);
        if (FileLinks.LeadsToFile(path))
        {
            return true;
        }
        try
        {
            // It is not there, or is a folder, or a link to neither; or it is there and nobody may look at it.
            return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0 && FileLinks.End(path) is { } end && !PathNames.Same(end, path) ? HasFile(end) : false;
        }
        catch (Exception none) when (none is FileNotFoundException or DirectoryNotFoundException or PathTooLongException or IOException { HResult: invalidName or badPath })
        {
            return false;
        }
        catch (Exception unreadable) when (unreadable is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>The build of the folder's .iml, where it has exactly one.</summary>
    private static FolderBuild OfModuleFile(string folder, CancellationToken stop)
    {
        // Java's glob tells case apart everywhere but on Windows, and takes entries of any kind.
        StringComparison comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        try
        {
            string[] found = [.. Directory.EnumerateFileSystemEntries(folder).Where(path =>
            {
                stop.ThrowIfCancellationRequested();
                return path.EndsWith(".iml", comparison);
            }).Take(2)];
            return found.Length == 1 ? new(JvmBuildSystem.Idea, Path.GetFileName(found[0]), null) : None;
        }
        catch (DirectoryNotFoundException)
        {
            return None;
        }
        catch (Exception unreadable) when (unreadable is IOException or UnauthorizedAccessException)
        {
            return Unreadable;
        }
    }

    /// <summary>The build of the folder's .idea/modules.xml where it lists a module whose .iml is there, as <c>IdeaEvaluator.listedModules</c>
    /// reads it, or the problem where that cannot be told here; null where it lists none. Where the host's own home folder and Maven repository
    /// are is known to the host alone, so a module named by either is not looked for.</summary>
    private static FolderBuild? Listed(string folder, CancellationToken stop)
    {
        const string unread = $"has an {ModulesFile} that does not read";
        string file = Path.Combine(folder, ".idea", "modules.xml");
        if (HasFile(file) is var has && has != true)
        {
            return has is null ? Unread(unread) : null;
        }
        bool untold = false, hidden = false;
        try
        {
            using FileStream stream = new(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length > LongestXml)
            {
                return new(null, null, $"has an {ModulesFile} that is too long to read");
            }
            using XmlReader reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = LongestXml });
            bool lists = false;
            // To the end, though one is enough: the host refuses a file that is damaged further on.
            while (reader.Read())
            {
                stop.ThrowIfCancellationRequested();
                if (lists || reader.NodeType != XmlNodeType.Element || reader.Name != "module")
                {
                    continue;
                }
                string named = reader.GetAttribute("filepath") is { Length: > 0 } path ? path : reader.GetAttribute("fileurl") ?? string.Empty;
                if (named.Length == 0)
                {
                    continue;
                }
                if (named.Contains("$USER_HOME$", StringComparison.Ordinal) || named.Contains("$MAVEN_REPOSITORY$", StringComparison.Ordinal))
                {
                    untold = true;
                    continue;
                }
                bool? there = HasFile(Expanded(named, folder));
                lists = there == true;
                hidden |= there is null;
            }
            return lists ? new(JvmBuildSystem.Idea, ModulesFile, null)
                : hidden ? Unread($"has an {ModulesFile} with a module that cannot be read")
                : untold ? new(null, null, $"has an {ModulesFile} whose modules lie outside the project, in a folder only an import can find") : null;
        }
        catch (Exception unreadable) when (unreadable is IOException or UnauthorizedAccessException)
        {
            return Unread(unread);
        }
        catch (Exception damaged) when (damaged is XmlException or ArgumentException or NotSupportedException)
        {
            // Its message may have what the file holds.
            return new(null, null, unread);
        }
    }

    /// <summary>A path of modules.xml as <c>IdeaEvaluator.Macros.expand</c> makes it.</summary>
    private static string Expanded(string url, string folder)
    {
        string path = url.Trim();
        foreach (string scheme in new[] { "jar://", "file://" })
        {
            if (path.StartsWith(scheme, StringComparison.OrdinalIgnoreCase))
            {
                path = path[scheme.Length..];
                break;
            }
        }
        if (path.IndexOf("!/", StringComparison.Ordinal) is >= 0 and int bang)
        {
            path = path[..bang];
        }
        path = Uri.UnescapeDataString(path.Replace("$MODULE_DIR$", folder, StringComparison.Ordinal).Replace("$PROJECT_DIR$", folder, StringComparison.Ordinal));
        if (OperatingSystem.IsWindows() && path.Length >= 3 && path[0] == '/' && path[2] == ':')
        {
            path = path[1..];
        }
        return Path.GetFullPath(path, folder);
    }
}
