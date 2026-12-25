using Passenger.Core;

namespace WayfarerWanderer.Jvm;

/// <summary>
/// Decides which folders may be linked as builds of their own. Every path is made canonical before it is compared, and nothing is read
/// in a folder before it is known to be inside the opened one and trusted. A decision holds for the moment it is made: whoever evaluates
/// or runs a link asks again first.
/// </summary>
internal static class LinkAdmission
{
    /// <summary>The longest path kept, in characters.</summary>
    public const int LongestPath = 4096;

    /// <summary>Whether a folder may be linked after the links there are.</summary>
    /// <param name="scope">What it is judged by.</param>
    /// <param name="folder">The folder, by a full path or one from the opened folder.</param>
    /// <param name="stated">The build system it is said to have; null to take the one it has.</param>
    /// <param name="existing">The links there are, those refused at present among them: each holds its folder.</param>
    public static LinkDecision Admit(LinkScope scope, string folder, JvmBuildSystem? stated, IReadOnlyList<LinkedBuild> existing) =>
        Admit(scope, folder, stated, existing, null, new Holders(scope.Accepted()));

    /// <summary>The kept links judged anew, in their order. One whose path leads to another folder than the one linked is refused, not
    /// followed. Between two that claim one folder the one linked first has it, so a model of a later link covers no earlier one.</summary>
    public static IReadOnlyList<RestoredLink> Restore(LinkScope scope, IReadOnlyList<KeptLink> kept)
    {
        Holders accepted = new(scope.Accepted());
        List<RestoredLink> restored = [];
        List<LinkedBuild> earlier = [];
        for (int at = 0; at < kept.Count; at++)
        {
            KeptLink link = kept[at];
            if (link.Build is not { } build)
            {
                restored.Add(new(link, null, new(LinkRefusalKind.BadEntry, $"The linked build {link.Name} {link.Problem ?? "does not read"}.")));
                continue;
            }
            Holders before = accepted.Without([.. kept.Skip(at + 1).Select(later => later.Build?.Root).OfType<string>()]);
            LinkDecision decision = Admit(scope, build.Path, build.System, earlier, build.Root, before);
            restored.Add(new(link, decision.Link, decision.Refusal));
            earlier.Add(build);
        }
        return restored;
    }

    /// <summary>What a folder is of a model that has it as a build or module: Gradle's included builds, buildSrc and projects, Maven's
    /// and IntelliJ's modules. Told by canonical folders alone, never by a name. Null for one that is none of them, though it may lie
    /// below the model's folder.</summary>
    /// <param name="model">An accepted model.</param>
    /// <param name="root">A canonical folder.</param>
    public static LinkHolder? HolderIn(WorkspaceSnapshot model, string root) => new Holders([model]).Of(root);

    internal static LinkDecision Admit(LinkScope scope, string folder, JvmBuildSystem? stated, IReadOnlyList<LinkedBuild> existing, string? kept, Holders accepted)
    {
        if (string.IsNullOrWhiteSpace(folder) || folder.Contains('\0', StringComparison.Ordinal) || folder.Length > LongestPath)
        {
            return Refused(LinkRefusalKind.BadPath, "That is not the path of a folder that can be linked.");
        }
        string opened = Folder(scope.Opened), asked = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder, opened));
        // Refused by its name: to ask where it leads would connect to the machine or device it names.
        if (OperatingSystem.IsWindows() && asked.StartsWith(@"\\", StringComparison.Ordinal)
            && !new[] { opened, Path.GetFullPath(scope.Opened) }.Any(open => PathNames.Same(Path.GetPathRoot(open)!, Path.GetPathRoot(asked)!)))
        {
            return Outside(folder);
        }
        string root = Folder(asked);
        if (PathNames.Same(root, opened))
        {
            return Refused(LinkRefusalKind.Duplicate, $"{Shown(folder)} is the folder that is open.");
        }
        if (!PathNames.IsUnder(root, opened))
        {
            return Outside(folder);
        }
        string path = Relative(scope.Opened, opened, asked, root), shown = Shown(path);
        if (root.Length > LongestPath || path.Length > LongestPath)
        {
            return Refused(LinkRefusalKind.BadPath, $"The path of {shown} is too long to be kept.");
        }
        // A path that still has a link in it leads nowhere: what is there, if anything, has no canonical path.
        if (!Directory.Exists(root) || HasLink(root, opened))
        {
            return Refused(LinkRefusalKind.Missing, $"There is no folder {shown}.");
        }
        if (kept is not null && !PathNames.Same(root, kept))
        {
            return Refused(LinkRefusalKind.Moved, $"{shown} leads to another folder than the one that was linked. Remove the link and add it again to use the folder it leads to now.");
        }
        if (existing.FirstOrDefault(link => PathNames.Same(link.Root, root)) is { } same)
        {
            return Refused(LinkRefusalKind.Duplicate, PathNames.Same(same.Path, path) ? $"{shown} is linked already." : $"{shown} is linked already, as {Shown(same.Path)}.");
        }
        if (!scope.Trusts(opened) || !scope.Trusts(root) || kept is null && scope.Refuses(root))
        {
            return Refused(LinkRefusalKind.Untrusted, $"{shown} is not trusted, so its build is not read.");
        }
        scope.Stop.ThrowIfCancellationRequested();
        if (!Reads(root))
        {
            return Refused(LinkRefusalKind.Unreadable, $"The folder {shown} cannot be read.");
        }
        FolderBuild build = FolderBuild.Until(root, scope.Stop);
        if (scope.Shown is { } seen && !(seen.Root is { } was && PathNames.Same(was, root) && seen.System == build.System && seen.EntryFile == build.EntryFile))
        {
            return Refused(LinkRefusalKind.Changed, LinkCandidate.Changed);
        }
        if (build.Problem is { } problem)
        {
            return Refused(LinkRefusalKind.Unreadable, $"{shown} {problem}.");
        }
        if (build is not { System: { } system, EntryFile: { } entry })
        {
            return Refused(LinkRefusalKind.NoBuild, $"{shown} has no Maven build (pom.xml), no Gradle build (settings.gradle or build.gradle) and no IntelliJ module file (.iml).");
        }
        if (stated is { } other && other != system)
        {
            return Refused(LinkRefusalKind.OtherSystem, $"{shown} is taken as {Said(system)}, by its {Shown(entry)}, not as {Said(other)}.");
        }
        scope.Stop.ThrowIfCancellationRequested();
        if (Wrapper(root, system).FirstOrDefault(file => Folder(file) is var at && (!PathNames.IsUnder(at, opened) || !scope.Trusts(at))) is { } escaping)
        {
            return Refused(LinkRefusalKind.WrapperOutside, $"{Shown(PathNames.Route(escaping, root))} of {shown} leads outside the trusted folder, so its build is not run.");
        }
        if (accepted.Of(root) is { } holder)
        {
            return new(null, new(LinkRefusalKind.Covered, Covered(shown, holder, opened)) { By = holder });
        }
        return new(new(root, path, system, entry), null);
    }

    /// <summary>Whose a folder is already, as a sentence.</summary>
    /// <param name="shown">The folder, as a person is shown it.</param>
    /// <param name="holder">What of an accepted model it is.</param>
    /// <param name="opened">The canonical opened folder.</param>
    internal static string Covered(string shown, LinkHolder holder, string opened)
    {
        string whose = PathNames.Same(holder.Build.Owner.Root, opened) ? "the opened folder" : Route(holder.Build.Owner.Root, opened);
        string what = holder.Module is { } module ? $"module {Shown(module.Path)} of {Said(holder.Build.Owner.System)}" : $"a build that belongs to {Said(holder.Build.Owner.System)}";
        return $"{shown} is imported already: it is {what} in {whose}.";
    }

    /// <summary>Where a canonical folder lies in the opened one, as a person is shown it.</summary>
    internal static string Route(string root, string opened) => Shown(PathNames.Route(root, opened));

    /// <summary>A folder's canonical path, as a model's keys have it.</summary>
    internal static string Folder(string path) => Path.TrimEndingDirectorySeparator(PathNames.Canonical(path));

    /// <summary>A path of a person's or a file's as a sentence has it: bounded, and on one line.</summary>
    internal static string Shown(string path)
    {
        const int longest = 200;
        string line = string.Concat(path.Select(letter => char.IsControl(letter) ? '?' : letter));
        return line.Length <= longest ? line : line[..longest] + "…";
    }

    /// <summary>Where a folder lies in the opened one: by its canonical path, or as it was asked for where a symlink or junction inside the
    /// opened folder led there.</summary>
    private static string Relative(string given, string opened, string asked, string root)
    {
        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(given));
        string? walked = PathNames.IsUnder(asked, opened) ? Path.GetRelativePath(opened, asked) : PathNames.IsUnder(asked, full) ? Path.GetRelativePath(full, asked) : null;
        return walked is null || PathNames.Same(Path.Join(opened, walked), root) ? PathNames.Route(root, opened) : PathNames.Slashed(walked);
    }

    private static bool HasLink(string root, string opened)
    {
        for (string? at = root; at is not null && !PathNames.Same(at, opened); at = Path.GetDirectoryName(at))
        {
            if (new DirectoryInfo(at).LinkTarget is not null)
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>The files there are of the wrapper a build is run by, which are code and what names it: a symlink or junction may lead any of them elsewhere.</summary>
    private static IEnumerable<string> Wrapper(string root, JvmBuildSystem system) => (system switch
    {
        JvmBuildSystem.Maven => (string[])["mvnw", "mvnw.cmd", ".mvn/wrapper/maven-wrapper.properties", ".mvn/wrapper/maven-wrapper.jar"],
        JvmBuildSystem.Gradle => ["gradlew", "gradlew.bat", "gradle/wrapper/gradle-wrapper.properties", "gradle/wrapper/gradle-wrapper.jar"],
        _ => [],
    }).Select(file => Path.GetFullPath(file, root)).Where(File.Exists);

    private static bool Reads(string folder)
    {
        try
        {
            _ = Directory.EnumerateFileSystemEntries(folder).Any();
            return true;
        }
        catch (Exception unreadable) when (unreadable is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static string Said(JvmBuildSystem system) => system switch
    {
        JvmBuildSystem.Maven => "the Maven build",
        JvmBuildSystem.Gradle => "the Gradle build",
        _ => "the IntelliJ project",
    };

    private static LinkDecision Outside(string folder) => Refused(LinkRefusalKind.Outside, $"{Shown(folder)} is not inside the opened folder. Only a build inside it can be linked.");

    private static LinkDecision Refused(LinkRefusalKind kind, string reason) => new(null, new(kind, reason));

    /// <summary>The folders that accepted models have, each model's found once it is asked for.</summary>
    internal sealed class Holders
    {
        private readonly IReadOnlyList<(string Root, Lazy<Dictionary<string, LinkHolder>> Folders)> models;

        public Holders(IReadOnlyList<WorkspaceSnapshot> accepted) => models = [.. accepted.Select(model => (Folder(model.Root), new Lazy<Dictionary<string, LinkHolder>>(() => FoldersOf(model))))];

        private Holders(IReadOnlyList<(string, Lazy<Dictionary<string, LinkHolder>>)> models) => this.models = models;

        /// <summary>These without the models of some folders.</summary>
        public Holders Without(IReadOnlyList<string> roots) => new([.. models.Where(model => !roots.Any(root => PathNames.Same(root, model.Root)))]);

        /// <summary>A folder that these models and those of an owner after them both have, and whose it is here; null where they have none in common. Builds come before modules.</summary>
        public (string Folder, LinkHolder Holder)? SharedWith(Holders later)
        {
            foreach (string folder in later.models.SelectMany(model => model.Folders.Value.Keys))
            {
                if (models.Select(model => model.Folders.Value.GetValueOrDefault(folder)).FirstOrDefault(holder => holder is not null) is { } holder)
                {
                    return (folder, holder);
                }
            }
            return null;
        }

        /// <summary>Has the folders found, which the disk is asked for, before a lock is taken to compare them.</summary>
        public void Find()
        {
            foreach ((_, Lazy<Dictionary<string, LinkHolder>> folders) in models) _ = folders.Value;
        }

        /// <summary>Whose a folder is; a model imported from the folder itself holds nothing against it.</summary>
        public LinkHolder? Of(string root) => models.Where(model => !PathNames.Same(model.Root, root)).Select(model => model.Folders.Value.GetValueOrDefault(root)).FirstOrDefault(holder => holder is not null);

        private static Dictionary<string, LinkHolder> FoldersOf(WorkspaceSnapshot model)
        {
            Dictionary<string, LinkHolder> folders = new(PathNames.Comparer);
            foreach (JvmWorkspaceBuild build in model.Builds)
            {
                folders.TryAdd(build.Key.Root, new(build.Key, null));
            }
            foreach (JvmModule module in model.Modules)
            {
                folders.TryAdd(Folder(module.Root), new(module.Key.Build, module.Key));
            }
            return folders;
        }
    }
}
