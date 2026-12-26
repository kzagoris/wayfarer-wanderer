using Passenger.Core;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App.Shell.Explorer;

/// <summary>What the import says of a folder: what it is, the words its row shows, and the module where it is one's.</summary>
internal sealed record ExplorerMark(JvmFolder Kind, string Detail, JvmModuleKey? Module = null);

/// <summary>What the Explorer marks of a snapshot, made once and never changed: its modules' folders, the source folders of every set, and what the build
/// writes. Of two modules of one folder, or two sets, the first by one order is shown, whichever order the build gave them in.</summary>
internal sealed class ExplorerMarks
{
    public static ExplorerMarks None { get; } = new(new Dictionary<string, ExplorerMark>(), []);

    /// <summary>The folders the build writes, dimmed with all they hold.</summary>
    private readonly IReadOnlyCollection<string> output;

    /// <summary>The marks of each linked build by its folder, the innermost first.</summary>
    private readonly IReadOnlyList<(string Root, ExplorerMarks Marks)> links;

    private ExplorerMarks(IReadOnlyDictionary<string, ExplorerMark> folders, IReadOnlyCollection<string> output, IReadOnlyList<(string Root, ExplorerMarks Marks)>? links = null)
    {
        Folders = folders;
        this.output = output;
        this.links = links ?? [];
    }

    /// <summary>The marks of the opened folder's own model and of those linked in it: what is in a linked build's folder is as that build says, whatever another says of it.</summary>
    public static ExplorerMarks Of(WorkspaceSnapshot? own, IReadOnlyList<WorkspaceSnapshot> links, CancellationToken cancel = default)
    {
        ExplorerMarks first = Of(own, cancel);
        if (links.Count == 0)
        {
            return first;
        }
        (string Root, ExplorerMarks Marks)[] linked = [.. links.Select(link => (Root: PathNames.Canonical(link.Root), Marks: Of(link, cancel))).OrderByDescending(link => link.Root.Length)];
        Dictionary<string, ExplorerMark> marked = new(PathNames.Comparer);
        foreach ((string root, ExplorerMarks marks) in linked)
        {
            Add(marks, folder => PathNames.Within(folder, root));
        }
        Add(first, folder => !linked.Any(link => PathNames.Within(folder, link.Root)));
        foreach ((_, ExplorerMarks marks) in linked)
        {
            Add(marks, folder => !linked.Any(link => PathNames.Within(folder, link.Root)));
        }
        return new(marked, first.output, linked);

        void Add(ExplorerMarks of, Func<string, bool> has)
        {
            foreach ((string folder, ExplorerMark mark) in of.Folders)
            {
                if (has(folder)) marked.TryAdd(folder, mark);
            }
        }
    }

    /// <summary>The folders the build of the opened folder writes, for tests.</summary>
    internal IReadOnlyCollection<string> Output => output;

    /// <summary>Whether the marks of the opened folder's own model, the first, and of those linked in it are surely the same after as before: nothing is another but what no mark is of,
    /// as what a module is compiled with. It compares whole models: not for the window's thread.</summary>
    public static bool IsSame(IReadOnlyList<WorkspaceSnapshot?> before, IReadOnlyList<WorkspaceSnapshot?> after) =>
        before.Count == after.Count && before.Zip(after).All(pair => ReferenceEquals(pair.First, pair.Second) || pair is ({ } was, { } now) && IsSame(was, now));

    private static bool IsSame(WorkspaceSnapshot before, WorkspaceSnapshot after)
    {
        const WorkspaceChangeKinds Unmarked = WorkspaceChangeKinds.CompileDependencies | WorkspaceChangeKinds.RuntimeDependencies | WorkspaceChangeKinds.Settings;
        WorkspaceChanges changes = WorkspaceChanges.Between(before, after);
        if (changes.IsNone) return true;
        return !changes.ConcernsAll && (changes.Owner & (WorkspaceOwnerChanges.Health | WorkspaceOwnerChanges.Labels)) == 0
            && Are(changes.Modules) && Are(changes.SourceSets) && Are(changes.Compilations) && Are(changes.Platforms) && Are(changes.PlatformSourceSets) && Are(changes.PlatformCompilations)
            // Marks are of a few settings and classpaths too. No module or set came, went or moved, so they stand side by side.
            && before.Modules.Zip(after.Modules).All(pair => Rest(pair.First, after.BuildSystem).SequenceEqual(Rest(pair.Second, after.BuildSystem)));

        static bool Are<TKey>(WorkspacePartChanges<TKey> parts) where TKey : notnull =>
            parts.Added.Count + parts.Removed.Count + parts.Reordered.Count == 0 && parts.Changed.All(part => (part.Kinds & ~Unmarked) == 0);

        static IEnumerable<string> Rest(JvmModule module, JvmBuildSystem system) => module.SourceSets.Count == 0 ? module.Classpath.Runtime.Take(system == JvmBuildSystem.Idea ? 1 : 0)
            : module.SourceSets.SelectMany(set => JvmFileOwners.GeneratedFolders(module, set).Prepend(set.IsTest ? "test" : "main"));
    }

    /// <summary>The import's folders, by canonical path.</summary>
    public IReadOnlyDictionary<string, ExplorerMark> Folders { get; }

    /// <summary>The marks of a snapshot. It makes each folder canonical, which asks the disk: a snapshot of any size is not for the window's
    /// thread.</summary>
    public static ExplorerMarks Of(WorkspaceSnapshot? snapshot, CancellationToken cancel = default)
    {
        if (snapshot is null)
        {
            return None;
        }
        Dictionary<string, ExplorerMark> marked = new(PathNames.Comparer);
        HashSet<string> output = new(PathNames.Comparer), written = new(PathNames.Comparer), kept = new(PathNames.Comparer);
        JvmModule[] modules = [.. snapshot.Modules.OrderBy(module => module.Key.Build.Root, StringComparer.Ordinal).ThenBy(module => module.Key.Path, StringComparer.Ordinal)];
        foreach (JvmModule module in modules)
        {
            cancel.ThrowIfCancellationRequested();
            string root = PathNames.Canonical(module.Root);
            string name = Path.GetFileName(Path.TrimEndingDirectorySeparator(root));
            marked.TryAdd(root, new(JvmFolder.Module, string.Equals(name, module.Name, StringComparison.Ordinal) ? "module" : module.Name, module.Key));
            kept.Add(root);
            if (snapshot.BuildSystem == JvmBuildSystem.Idea)
            {
                if (!string.IsNullOrEmpty(snapshot.OutputRoot))
                {
                    output.Add(snapshot.OutputRoot);
                }
                // A module made by hand may have no sets to say where it is compiled to.
                if (module.SourceSets.Count == 0 && module.Classpath.Runtime.FirstOrDefault() is { } classes)
                {
                    output.Add(classes);
                }
            }
            else
            {
                output.Add(Path.Combine(root, snapshot.BuildSystem == JvmBuildSystem.Maven ? "target" : "build"));
                if (snapshot.BuildSystem == JvmBuildSystem.Gradle)
                {
                    output.Add(Path.Combine(root, ".gradle"));
                }
            }
        }
        // A folder is what it is to a production main first, then to the other sets; one of sources before one of resources or generated ones.
        IEnumerable<(JvmModule Module, JvmSourceSet? Set)> sets = modules.SelectMany(module => module.SourceSets.Count == 0 ? [(module, (JvmSourceSet?)null)]
            : module.SourceSets.OrderBy(set => set.IsTest ? 2 : set.Key.Name == "main" ? 0 : 1).ThenBy(set => set.Key.Name, StringComparer.Ordinal).Select(set => (module, (JvmSourceSet?)set)));
        foreach (((JvmModule module, JvmSourceSet? set), JvmSourceRoot source) in sets.SelectMany(of => (of.Set?.Roots ?? of.Module.SourceRoots).Select(root => (of, root)))
            .OrderBy(one => one.of.Set is { IsTest: true }).ThenBy(one => one.root.Kind switch { JvmSourceKind.Generated => 2, JvmSourceKind.MainResources or JvmSourceKind.TestResources => 1, _ => 0 }).ToArray())
        {
            cancel.ThrowIfCancellationRequested();
            string folder = PathNames.Canonical(source.Path);
            marked.TryAdd(folder, new(JvmFolder.SourceRoot, Words(source.Kind)));
            if (source.Kind != JvmSourceKind.Generated)
            {
                kept.Add(folder);
            }
        }
        foreach ((JvmModule module, JvmSourceSet? set) in sets)
        {
            cancel.ThrowIfCancellationRequested();
            foreach (string generated in set is null ? [] : JvmFileOwners.GeneratedFolders(module, set))
            {
                marked.TryAdd(PathNames.Canonical(generated), new(JvmFolder.SourceRoot, Words(JvmSourceKind.Generated)));
            }
            written.UnionWith(set?.Outputs ?? []);
        }
        foreach (string folder in written.Select(PathNames.Canonical).Order(PathNames.Comparer))
        {
            cancel.ThrowIfCancellationRequested();
            // Most are in the build's own folder, had already. One that holds a module or its sources is not dimmed: a build may write beside them.
            if (!output.Any(had => PathNames.Within(folder, had)) && !kept.Any(inside => PathNames.Within(inside, folder)))
            {
                output.Add(folder);
            }
        }
        return new(marked, output);
    }

    /// <summary>What a source root's row says it holds.</summary>
    internal static string Words(JvmSourceKind kind) => kind switch
    {
        JvmSourceKind.MainJava or JvmSourceKind.MainKotlin => "sources",
        JvmSourceKind.TestJava or JvmSourceKind.TestKotlin => "tests",
        JvmSourceKind.MainResources => "resources",
        JvmSourceKind.TestResources => "test resources",
        JvmSourceKind.Generated => "generated",
        _ => string.Empty,
    };

    /// <summary>Whether the build writes a folder, or it is inside one.</summary>
    public bool IsOutput(string path)
    {
        foreach ((string root, ExplorerMarks marks) in links)
        {
            if (PathNames.Within(path, root)) return marks.IsOutput(path);
        }
        if (links.Any(link => link.Marks.IsOutput(path))) return true;
        foreach (string folder in output)
        {
            if (PathNames.Within(path, folder))
            {
                return true;
            }
        }
        return false;
    }
}
