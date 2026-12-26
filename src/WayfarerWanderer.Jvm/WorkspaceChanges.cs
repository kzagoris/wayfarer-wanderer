namespace WayfarerWanderer.Jvm;

/// <summary>What of a module, a source set or a compilation is another than it was.</summary>
[Flags]
public enum WorkspaceChangeKinds
{
    None = 0,

    /// <summary>Where its sources are, or are written to.</summary>
    Roots = 1,

    /// <summary>What it is compiled with, or the order of it.</summary>
    CompileDependencies = 2,

    /// <summary>What it runs with, or the order of it.</summary>
    RuntimeDependencies = 4,

    /// <summary>How it is compiled, run or chosen.</summary>
    Settings = 8,

    /// <summary>Where its classes are written to.</summary>
    Outputs = 16,

    /// <summary>What could not be read of it, or why.</summary>
    Health = 32,

    /// <summary>What it is called.</summary>
    Labels = 64,

    All = Roots | CompileDependencies | RuntimeDependencies | Settings | Outputs | Health | Labels,
}

/// <summary>What of an owner itself is another than it was.</summary>
[Flags]
public enum WorkspaceOwnerChanges
{
    None = 0,
    Root = 1,
    BuildSystem = 2,
    BuildFile = 4,

    /// <summary>The JDK its build tool runs on.</summary>
    Tooling = 8,

    /// <summary>The Android variant and settings the import went by.</summary>
    Variant = 16,
    OutputRoot = 32,
    Builds = 64,

    /// <summary>Which files the evaluation read, which is what is watched; never that one was written.</summary>
    Inputs = 128,

    /// <summary>Whether a part is an earlier import's, and which.</summary>
    Health = 256,
    Labels = 512,

    All = Root | BuildSystem | BuildFile | Tooling | Variant | OutputRoot | Builds | Inputs | Health | Labels,
}

/// <summary>A part that both revisions have, and what of it changed.</summary>
public sealed record WorkspaceChanged<TKey>(TKey Key, WorkspaceChangeKinds Kinds) where TKey : notnull;

/// <summary>The parts of one sort that changed, by their keys: one whose key changed is removed and added.</summary>
public sealed record WorkspacePartChanges<TKey> where TKey : notnull
{
    private readonly Dictionary<TKey, WorkspaceChangeKinds> kinds = [];

    internal WorkspacePartChanges(IReadOnlyList<TKey> added, IReadOnlyList<TKey> removed, IReadOnlyList<WorkspaceChanged<TKey>> changed, IReadOnlyList<TKey> reordered)
    {
        (Added, Removed, Changed, Reordered) = (added, removed, changed, reordered);
        foreach (WorkspaceChanged<TKey> one in changed) kinds[one.Key] = one.Kinds;
        foreach (TKey key in added.Concat(removed)) kinds[key] = WorkspaceChangeKinds.All;
    }

    public IReadOnlyList<TKey> Added { get; }

    public IReadOnlyList<TKey> Removed { get; }

    public IReadOnlyList<WorkspaceChanged<TKey>> Changed { get; }

    /// <summary>Those that both have and that stand at another place among those both have.</summary>
    public IReadOnlyList<TKey> Reordered { get; }

    public bool IsNone => Added.Count + Removed.Count + Changed.Count + Reordered.Count == 0;

    /// <summary>What changed of one: all of it where it was added or removed, nothing where it is not here. Its place is no part of it.</summary>
    public WorkspaceChangeKinds KindsOf(TKey key) => kinds.GetValueOrDefault(key);

    public override string ToString() => $"+{Added.Count} -{Removed.Count} ~{Changed.Count} ^{Reordered.Count}";
}

/// <summary>
/// What is another in one revision of an owner's model than in an earlier one of the same owner: which parts, and what of each. Made of the two
/// alone, field by field as <see cref="WorkspaceFields"/> decides, with no look at the disk. It says keys and kinds and never a value, as an option
/// or an argument may be a secret.
/// <para>What <see cref="JvmModule.Platforms"/> has is told apart from Java's view of the module, as only the Kotlin server goes by it, and one key
/// may be in both.</para>
/// <para>What uses a changed part is worked out when asked for (<see cref="DependentsOf"/>, <see cref="AffectedSets"/>). That makes the indexes of both
/// revisions where they are not made yet, so it is not for the window's thread. This holds both revisions, so it is not to be kept.</para>
/// </summary>
public sealed record WorkspaceChanges
{
    private readonly Lazy<Users>? before;
    private readonly Lazy<Users> after;

    private WorkspaceChanges(WorkspaceSnapshot? before, WorkspaceSnapshot after)
    {
        this.before = before is null ? null : new(() => new Users(before));
        this.after = new(() => new Users(after));
    }

    /// <summary>Nothing can be said of what stayed (no earlier revision, one of another owner, or two parts of one key), so every part of both counts as
    /// changed in every way.</summary>
    public bool IsWhole { get; private init; }

    /// <summary>What changed of the owner itself.</summary>
    public WorkspaceOwnerChanges Owner { get; private init; }

    public required WorkspacePartChanges<JvmModuleKey> Modules { get; init; }

    /// <summary>The sets of <see cref="JvmModule.SourceSets"/>. How one that has a compilation is compiled is that compilation's change.</summary>
    public required WorkspacePartChanges<JvmSourceSetKey> SourceSets { get; init; }

    public required WorkspacePartChanges<JvmCompilationKey> Compilations { get; init; }

    /// <summary>The modules whose <see cref="JvmModule.Platforms"/> came, went or changed, apart from the sets and compilations there.</summary>
    public required WorkspacePartChanges<JvmModuleKey> Platforms { get; init; }

    public required WorkspacePartChanges<JvmSourceSetKey> PlatformSourceSets { get; init; }

    public required WorkspacePartChanges<JvmCompilationKey> PlatformCompilations { get; init; }

    /// <summary>The models are equal but for stamps.</summary>
    public bool IsNone => !IsWhole && Owner == WorkspaceOwnerChanges.None && Modules.IsNone && SourceSets.IsNone && Compilations.IsNone
        && Platforms.IsNone && PlatformSourceSets.IsNone && PlatformCompilations.IsNone;

    /// <summary>Everything of the owner is concerned, whatever its parts say: which files are watched, its health and its labels are not of that sort.</summary>
    public bool ConcernsAll => IsWhole || (Owner & ~(WorkspaceOwnerChanges.Inputs | WorkspaceOwnerChanges.Health | WorkspaceOwnerChanges.Labels)) != 0;

    /// <summary>What changed from <paramref name="before"/> to <paramref name="after"/>.</summary>
    public static WorkspaceChanges Between(WorkspaceSnapshot? before, WorkspaceSnapshot after)
    {
        ArgumentNullException.ThrowIfNull(after);
        Comparison made = new();
        bool isWhole = before is null || !IsSameOwner(before, after) || HasTwoOfOneKey(before) || HasTwoOfOneKey(after);
        if (isWhole) made.TakeAll(before, after);
        else made.Compare(before!, after);
        return new(before, after)
        {
            IsWhole = isWhole, Owner = made.Owner, Modules = made.Modules.Seal(), SourceSets = made.Sets.Seal(), Compilations = made.Compilations.Seal(),
            Platforms = made.Platforms.Seal(), PlatformSourceSets = made.PlatformSets.Seal(), PlatformCompilations = made.PlatformCompilations.Seal(),
        };
    }

    /// <summary>The sets that what changed of <paramref name="set"/> reaches, itself not among them, as either revision has them: for one that came
    /// or went, or whose outputs changed, those that have it in turn; for its sources, those compiled with it; for its settings, the Kotlin sets that
    /// refine it or are its friends; for anything else none.</summary>
    public IReadOnlyList<JvmSourceSetKey> DependentsOf(JvmSourceSetKey set)
    {
        ArgumentNullException.ThrowIfNull(set);
        if (ConcernsAll) return [.. AllSets().Where(one => one != set)];
        HashSet<JvmSourceSetKey> found = [];
        WorkspaceChangeKinds kinds = KindsOf(set);
        foreach (Users users in Revisions()) users.Reached(set, kinds, found);
        found.Remove(set);
        return [.. found];
    }

    /// <summary>Every set that is concerned: those that changed, by themselves, by a compilation of theirs or by their module, and
    /// <see cref="DependentsOf"/> each. A change of health, labels or place alone concerns the set itself.</summary>
    public IReadOnlySet<JvmSourceSetKey> AffectedSets()
    {
        if (ConcernsAll) return AllSets();
        HashSet<JvmSourceSetKey> found = [.. SourceSets.Reordered, .. PlatformSourceSets.Reordered];
        foreach (JvmSourceSetKey set in AllSets())
        {
            if (KindsOf(set) is WorkspaceChangeKinds.None) continue;
            found.Add(set);
            found.UnionWith(DependentsOf(set));
        }
        return found;
    }

    /// <summary>What changed of a set, by itself, by what compiles it, or by its module.</summary>
    private WorkspaceChangeKinds KindsOf(JvmSourceSetKey set)
    {
        WorkspaceChangeKinds kinds = SourceSets.KindsOf(set) | PlatformSourceSets.KindsOf(set) | OfModule(Modules.KindsOf(set.Module)) | OfModule(Platforms.KindsOf(set.Module));
        foreach (Users users in Revisions())
            foreach (JvmCompilationKey compilation in users.CompilationsOf(set)) kinds |= Compilations.KindsOf(compilation) | PlatformCompilations.KindsOf(compilation);
        return kinds;
    }

    /// <summary>What a module's own change is to its sets: a set that came or went with it says so itself.</summary>
    private static WorkspaceChangeKinds OfModule(WorkspaceChangeKinds kinds) => kinds == WorkspaceChangeKinds.All ? WorkspaceChangeKinds.Settings : kinds;

    private HashSet<JvmSourceSetKey> AllSets() => [.. Revisions().SelectMany(users => users.Sets)];

    private IEnumerable<Users> Revisions() => before is null ? [after.Value] : [before.Value, after.Value];

    /// <summary>How many parts of each sort were added (+), removed (-), changed (~) and moved (^), and nothing that a build says.</summary>
    public override string ToString() => $"{nameof(WorkspaceChanges)} {{ IsWhole = {IsWhole}, Owner = {Owner}, Modules = {Modules}, SourceSets = {SourceSets}, Compilations = {Compilations}, "
        + $"Platforms = {Platforms}, PlatformSourceSets = {PlatformSourceSets}, PlatformCompilations = {PlatformCompilations} }}";

    /// <summary>By the owner their parts are of; one that has no part to tell it by, by the folder and the build system.</summary>
    private static bool IsSameOwner(WorkspaceSnapshot before, WorkspaceSnapshot after) => OwnerOf(before) is { } was && OwnerOf(after) is { } now
        ? SelectionOwners.Same(was, now) : before.BuildSystem == after.BuildSystem && Passenger.Core.PathNames.Same(before.Root, after.Root);

    private static JvmOwnerKey? OwnerOf(WorkspaceSnapshot snapshot) => snapshot.Builds is [var build, ..] ? build.Key.Owner : snapshot.Modules is [var module, ..] ? module.Key.Build.Owner : null;

    private static bool HasTwoOfOneKey(WorkspaceSnapshot snapshot)
    {
        HashSet<JvmModuleKey> modules = [];
        HashSet<JvmSourceSetKey> sets = [], platformSets = [];
        HashSet<JvmCompilationKey> compilations = [], platformCompilations = [];
        return snapshot.Modules.Any(module => !modules.Add(module.Key) || module.SourceSets.Any(set => !sets.Add(set.Key)) || module.Compilations.Any(one => !compilations.Add(one.Key))
            || module.Platforms is { } platforms && (platforms.SourceSets.Any(set => !platformSets.Add(set.Key)) || platforms.Compilations.Any(one => !platformCompilations.Add(one.Key))));
    }

    /// <summary>What uses each set in one revision: what <see cref="WorkspaceQueries.DependentsOf(JvmSourceSetKey, bool)"/> says, and what it does not, which is
    /// what <see cref="JvmPlatforms"/> and Kotlin's friends have.</summary>
    private sealed class Users
    {
        private enum By
        {
            Compile,
            Runtime,

            /// <summary>Refines it, or sees its internal declarations: by its sources, and by how they are read.</summary>
            Kotlin,
        }

        private readonly WorkspaceSnapshot snapshot;
        private readonly Dictionary<JvmSourceSetKey, HashSet<(JvmSourceSetKey User, By By)>> users = [];
        private readonly Dictionary<JvmSourceSetKey, List<JvmCompilationKey>> compilations = [];
        private readonly HashSet<JvmSourceSetKey> sets = [];

        public Users(WorkspaceSnapshot snapshot)
        {
            this.snapshot = snapshot;
            Dictionary<JvmModuleKey, List<JvmSourceSetKey>> ofModules = [];
            Dictionary<JvmCompilationKey, IReadOnlyList<JvmSourceSetKey>> made = [];
            foreach (JvmModule module in snapshot.Modules)
            {
                foreach (JvmSourceSet set in module.SourceSets.Concat(module.Platforms?.SourceSets ?? []))
                {
                    if (!sets.Add(set.Key)) continue;
                    if (!ofModules.TryGetValue(module.Key, out List<JvmSourceSetKey>? own)) ofModules[module.Key] = own = [];
                    own.Add(set.Key);
                }
                foreach (JvmCompilation one in module.Platforms?.Compilations ?? []) made[one.Key] = one.Sets;
                foreach (JvmCompilation one in module.Compilations.Concat(module.Platforms?.Compilations ?? []))
                {
                    foreach (JvmSourceSetKey set in one.Sets)
                    {
                        if (!compilations.TryGetValue(set, out List<JvmCompilationKey>? of)) compilations[set] = of = [];
                        of.Add(one.Key);
                        foreach (JvmSourceSetKey friend in (one.Kotlin?.Friends ?? []).SelectMany(friend => friend.Sets)) Add(friend, set, By.Kotlin);
                    }
                }
            }
            void Entries(JvmSourceSetKey user, IReadOnlyList<JvmClasspathEntry> entries, By by, bool isTargetToo)
            {
                foreach (JvmClasspathEntry entry in entries)
                {
                    if (isTargetToo && entry.Target is { } target) Add(target, user, by);
                    // One that no compilation here is may be of any set of its module, as one is that names the module alone.
                    IReadOnlyList<JvmSourceSetKey> of = entry.MadeBy is { } by1 ? made.GetValueOrDefault(by1) ?? ofModules.GetValueOrDefault(by1.Module) ?? []
                        : entry.Module is { } whole ? ofModules.GetValueOrDefault(whole) ?? [] : [];
                    foreach (JvmSourceSetKey set in of) Add(set, user, by);
                }
            }
            foreach (JvmModule module in snapshot.Modules)
            {
                foreach (JvmSourceSet set in module.SourceSets)
                {
                    Entries(set.Key, set.CompileClasspath, By.Compile, isTargetToo: false);
                    Entries(set.Key, set.RuntimeClasspath, By.Runtime, isTargetToo: false);
                }
                foreach (JvmSourceSet set in module.Platforms?.SourceSets ?? [])
                {
                    Entries(set.Key, set.CompileClasspath, By.Compile, isTargetToo: true);
                    Entries(set.Key, set.RuntimeClasspath, By.Runtime, isTargetToo: true);
                    foreach (JvmSourceSetKey refined in set.Kotlin?.DependsOn ?? []) Add(refined, set.Key, By.Kotlin);
                    foreach (JvmUsedSet friend in set.Kotlin?.Friends ?? []) if (friend.Target is { } seen) Add(seen, set.Key, By.Kotlin);
                    foreach (JvmUsedSet used in set.Kotlin?.Uses ?? []) if (used.Target is { } other) Add(other, set.Key, By.Compile);
                    foreach (JvmSourceSetKey friend in (set.Kotlin?.Settings?.Friends ?? []).SelectMany(friend => friend.Sets)) Add(friend, set.Key, By.Kotlin);
                }
            }
        }

        /// <summary>Every set of the revision, those of platforms among them.</summary>
        public IReadOnlyCollection<JvmSourceSetKey> Sets => sets;

        public IReadOnlyList<JvmCompilationKey> CompilationsOf(JvmSourceSetKey set) => compilations.GetValueOrDefault(set) ?? [];

        public void Reached(JvmSourceSetKey set, WorkspaceChangeKinds kinds, HashSet<JvmSourceSetKey> found)
        {
            // All of an added or removed one is changed, and so its outputs.
            if (kinds.HasFlag(WorkspaceChangeKinds.Outputs)) InTurn(set, _ => true, found);
            if (kinds.HasFlag(WorkspaceChangeKinds.Roots)) found.UnionWith(Of(set).Where(user => user.By == By.Compile).Select(user => user.User));
            if ((kinds & (WorkspaceChangeKinds.Roots | WorkspaceChangeKinds.Settings)) != 0) InTurn(set, by => by == By.Kotlin, found);
        }

        private void InTurn(JvmSourceSetKey set, Func<By, bool> which, HashSet<JvmSourceSetKey> found)
        {
            HashSet<JvmSourceSetKey> seen = [set];
            Queue<JvmSourceSetKey> next = new([set]);
            while (next.TryDequeue(out JvmSourceSetKey? at))
                foreach ((JvmSourceSetKey user, By by) in Of(at))
                    if (which(by) && seen.Add(user)) next.Enqueue(user);
            found.UnionWith(seen);
        }

        private IEnumerable<(JvmSourceSetKey User, By By)> Of(JvmSourceSetKey set) => snapshot.Queries.DependentsOf(set)
            .SelectMany(dependent => dependent.Scopes.Select(scope => (dependent.Set, scope == "runtime" ? By.Runtime : By.Compile)))
            .Concat(users.GetValueOrDefault(set) ?? []);

        private void Add(JvmSourceSetKey set, JvmSourceSetKey user, By by)
        {
            if (set == user) return;
            if (!users.TryGetValue(set, out HashSet<(JvmSourceSetKey, By)>? of)) users[set] = of = [];
            of.Add((user, by));
        }
    }

    private sealed class Found<TKey> where TKey : notnull
    {
        public List<TKey> Added { get; } = [];

        public List<TKey> Removed { get; } = [];

        public List<WorkspaceChanged<TKey>> Changed { get; } = [];

        public List<TKey> Reordered { get; } = [];

        public void Add(TKey key, WorkspaceChangeKinds kinds)
        {
            if (kinds != WorkspaceChangeKinds.None) Changed.Add(new(key, kinds));
        }

        public void TakeAll(IEnumerable<TKey> before, IEnumerable<TKey> after)
        {
            HashSet<TKey> was = [.. before], now = [.. after];
            Added.AddRange(now.Where(key => !was.Contains(key)));
            Removed.AddRange(was.Where(key => !now.Contains(key)));
            Changed.AddRange(now.Where(was.Contains).Select(key => new WorkspaceChanged<TKey>(key, WorkspaceChangeKinds.All)));
        }

        public WorkspacePartChanges<TKey> Seal() => new(Added, Removed, Changed, Reordered);
    }

    /// <summary>The comparison, written out for each record beside the table that decides its fields (<see cref="WorkspaceFields"/>): the tests change each field of
    /// it, one at a time, so one that is forgotten here is found.</summary>
    private sealed class Comparison
    {
        private const WorkspaceChangeKinds None = WorkspaceChangeKinds.None, Roots = WorkspaceChangeKinds.Roots, Compiled = WorkspaceChangeKinds.CompileDependencies,
            Run = WorkspaceChangeKinds.RuntimeDependencies, Settings = WorkspaceChangeKinds.Settings, Outputs = WorkspaceChangeKinds.Outputs, Health = WorkspaceChangeKinds.Health,
            Labels = WorkspaceChangeKinds.Labels;

        public WorkspaceOwnerChanges Owner { get; private set; }

        public Found<JvmModuleKey> Modules { get; } = new();

        public Found<JvmSourceSetKey> Sets { get; } = new();

        public Found<JvmCompilationKey> Compilations { get; } = new();

        public Found<JvmModuleKey> Platforms { get; } = new();

        public Found<JvmSourceSetKey> PlatformSets { get; } = new();

        public Found<JvmCompilationKey> PlatformCompilations { get; } = new();

        public void TakeAll(WorkspaceSnapshot? before, WorkspaceSnapshot after)
        {
            Owner = WorkspaceOwnerChanges.All;
            IReadOnlyList<JvmModule> was = before?.Modules ?? [], now = after.Modules;
            void Take<TKey>(Found<TKey> found, Func<JvmModule, IEnumerable<TKey>> of) where TKey : notnull => found.TakeAll(was.SelectMany(of), now.SelectMany(of));
            Take(Modules, module => [module.Key]);
            Take(Sets, module => module.SourceSets.Select(set => set.Key));
            Take(Compilations, module => module.Compilations.Select(one => one.Key));
            Take(Platforms, module => module.Platforms is null ? [] : [module.Key]);
            Take(PlatformSets, module => module.Platforms?.SourceSets.Select(set => set.Key) ?? []);
            Take(PlatformCompilations, module => module.Platforms?.Compilations.Select(one => one.Key) ?? []);
        }

        public void Compare(WorkspaceSnapshot a, WorkspaceSnapshot b)
        {
            void Say(bool isSame, WorkspaceOwnerChanges what) => Owner |= isSame ? 0 : what;
            Say(a.Root == b.Root, WorkspaceOwnerChanges.Root);
            Say(a.BuildSystem == b.BuildSystem, WorkspaceOwnerChanges.BuildSystem);
            Say(a.BuildFile == b.BuildFile, WorkspaceOwnerChanges.BuildFile);
            WorkspaceChangeKinds tooling = Of(a.ToolingToolchain, b.ToolingToolchain);
            Say(!tooling.HasFlag(Settings), WorkspaceOwnerChanges.Tooling);
            Say(!tooling.HasFlag(Labels), WorkspaceOwnerChanges.Labels);
            Say(a.OutputRoot == b.OutputRoot, WorkspaceOwnerChanges.OutputRoot);
            Say(a.AndroidVariant == b.AndroidVariant && a.AndroidSettings == b.AndroidSettings, WorkspaceOwnerChanges.Variant);
            Say(IsSameSet(a.Builds, b.Builds, build => build), WorkspaceOwnerChanges.Builds);
            Say(IsSameSet(a.BuildInputs, b.BuildInputs, input => (input.Path, input.IsPlatforms)), WorkspaceOwnerChanges.Inputs);
            Say(a.IsPartlyOld == b.IsPartlyOld && (ReferenceEquals(a.Retained, b.Retained) || a.Retained.SetEquals(b.Retained)), WorkspaceOwnerChanges.Health);
            Pair(a.Modules, b.Modules, module => module.Key, Modules, Of, Inside);
        }

        /// <summary>The parts of a module; one of the two is null where it was added or removed.</summary>
        private void Inside(JvmModule? a, JvmModule? b)
        {
            if (ReferenceEquals(a, b)) return;
            Pair(a?.SourceSets ?? [], b?.SourceSets ?? [], set => set.Key, Sets, (was, now) => Of(was, now, isPlatforms: false));
            Pair(a?.Compilations ?? [], b?.Compilations ?? [], one => one.Key, Compilations, Of);
            JvmPlatforms? before = a?.Platforms, after = b?.Platforms;
            if (ReferenceEquals(before, after)) return;
            if (before is null) Platforms.Added.Add(b!.Key);
            else if (after is null) Platforms.Removed.Add(a!.Key);
            else Platforms.Add(b!.Key, Of(before, after));
            Pair(before?.SourceSets ?? [], after?.SourceSets ?? [], set => set.Key, PlatformSets, (was, now) => Of(was, now, isPlatforms: true));
            Pair(before?.Compilations ?? [], after?.Compilations ?? [], one => one.Key, PlatformCompilations, Of);
        }

        private static void Pair<T, TKey>(IReadOnlyList<T> a, IReadOnlyList<T> b, Func<T, TKey> keyOf, Found<TKey> found, Func<T, T, WorkspaceChangeKinds> compare, Action<T?, T?>? inside = null)
            where T : class where TKey : notnull
        {
            if (ReferenceEquals(a, b)) return;
            void Both(TKey key, T was, T now)
            {
                found.Add(key, compare(was, now));
                inside?.Invoke(was, now);
            }
            bool isAligned = a.Count == b.Count;
            for (int at = 0; isAligned && at < a.Count; at++) isAligned = keyOf(a[at]).Equals(keyOf(b[at]));
            if (isAligned)
            {
                for (int at = 0; at < a.Count; at++) Both(keyOf(b[at]), a[at], b[at]);
                return;
            }
            Dictionary<TKey, T> before = a.ToDictionary(keyOf);
            HashSet<TKey> after = [.. b.Select(keyOf)];
            TKey[] stayed = [.. a.Select(keyOf).Where(after.Contains)];
            int place = 0;
            foreach (T now in b)
            {
                TKey key = keyOf(now);
                if (before.TryGetValue(key, out T? was))
                {
                    if (!stayed[place++].Equals(key)) found.Reordered.Add(key);
                    Both(key, was, now);
                }
                else
                {
                    found.Added.Add(key);
                    inside?.Invoke(null, now);
                }
            }
            foreach (T was in a)
            {
                if (after.Contains(keyOf(was))) continue;
                found.Removed.Add(keyOf(was));
                inside?.Invoke(was, null);
            }
        }

        private static WorkspaceChangeKinds Of(JvmModule a, JvmModule b)
        {
            if (ReferenceEquals(a, b)) return None;
            bool hasNoSets = a.SourceSets.Count == 0 && b.SourceSets.Count == 0;
            return (a.Id == b.Id ? None : Settings | Labels) | If(a.Name == b.Name, Labels) | If(a.Root == b.Root, Roots)
                | Of(a.ImportToolchain, b.ImportToolchain) | Of(a.CompileToolchain, b.CompileToolchain) | Of(a.RuntimeToolchain, b.RuntimeToolchain)
                | Strings(a.Tasks, b.Tasks, Settings) | List(a.MainClasses, b.MainClasses, Settings, static (was, now) => was == now)
                | Strings(a.AbsentLibraries, b.AbsentLibraries, Compiled | Run) | Strings(a.ActiveProfiles, b.ActiveProfiles, Settings)
                | If(a.Problem == b.Problem && a.Failed == b.Failed, Health)
                | List(a.Siblings, b.Siblings, Compiled | Run, static (was, now) => was.Module == now.Module && was.Type == now.Type && was.Classifier == now.Classifier
                    && was.Scope == now.Scope && was.Target == now.Target, static one => one.Unresolved)
                | (hasNoSets ? List(a.SourceRoots, b.SourceRoots, Roots, static (was, now) => was == now) | Of(a.Classpath, b.Classpath) : None);
        }

        private static WorkspaceChangeKinds Of(JvmClasspath a, JvmClasspath b) =>
            Strings(a.Compile, b.Compile, Compiled) | Strings(a.Test, b.Test, Run) | Strings(a.Runtime, b.Runtime, Run);

        private static WorkspaceChangeKinds Of(JvmToolchain? a, JvmToolchain? b)
        {
            if (ReferenceEquals(a, b)) return None;
            if (a is null || b is null) return Settings;
            JdkRequirement? was = a.Requirement, now = b.Requirement;
            return If(a.Home == b.Home && a.LanguageVersion == b.LanguageVersion && a.Vendor == b.Vendor && was is null == now is null
                    && was?.Name == now?.Name && was?.Feature == now?.Feature && was?.Vendor == now?.Vendor, Settings)
                | If(was is null || now is null || was.Source == now.Source, Labels);
        }

        private static WorkspaceChangeKinds Of(JvmSourceSet a, JvmSourceSet b, bool isPlatforms)
        {
            if (ReferenceEquals(a, b)) return None;
            // A module's set that has a compilation is compiled as that one is, which is compared as itself.
            bool isOwn = isPlatforms || a.Compile is null && b.Compile is null;
            return If(a.Id == b.Id, Labels) | If(a.Name == b.Name && a.IsTest == b.IsTest && a.Compile == b.Compile, Settings)
                | List(a.Roots, b.Roots, Roots, static (was, now) => was == now) | Strings(a.Outputs, b.Outputs, Outputs)
                | Entries(a.CompileClasspath, b.CompileClasspath, Compiled) | Entries(a.RuntimeClasspath, b.RuntimeClasspath, Run)
                | List(a.Unresolved, b.Unresolved, Health, static (was, now) => was == now)
                | (isOwn ? Of(a.Compiler, b.Compiler) | Of(a.Jdk, b.Jdk) : None)
                | List(a.Languages, b.Languages, Roots | Outputs, static (was, now) => was.Language == now.Language && was.Task == now.Task && IsSame(was.Folders, now.Folders))
                | Generators(a.Generators, b.Generators, Roots | Outputs) | Of(a.Kotlin, b.Kotlin);
        }

        private static WorkspaceChangeKinds Entries(IReadOnlyList<JvmClasspathEntry> a, IReadOnlyList<JvmClasspathEntry> b, WorkspaceChangeKinds kind) =>
            List(a, b, kind, static (was, now) => was.Path == now.Path && was.Coordinates == now.Coordinates && was.Target == now.Target && was.MadeBy == now.MadeBy && was.Module == now.Module,
                static entry => entry.Unresolved, static entry => entry.MadeByUnknown, static entry => entry.ModuleRef);

        private static WorkspaceChangeKinds Generators(IReadOnlyList<JvmGenerator> a, IReadOnlyList<JvmGenerator> b, WorkspaceChangeKinds kind) =>
            List(a, b, kind, static (was, now) => was.Path == now.Path && IsSame(was.Producers, now.Producers));

        private static WorkspaceChangeKinds Of(JvmCompilation a, JvmCompilation b) => ReferenceEquals(a, b) ? None
            : If(a.Language == b.Language && a.Target == b.Target && a.IsTest == b.IsTest && a.Selector == b.Selector && a.Observed == b.Observed, Settings)
                | List(a.Sets, b.Sets, Roots, static (was, now) => was == now) | Strings(a.Outputs, b.Outputs, Outputs)
                | Of(a.Options, b.Options) | Of(a.Kotlin, b.Kotlin) | Of(a.Jdk, b.Jdk) | If(a.Unknown == b.Unknown && a.Unplaced == b.Unplaced, Health);

        private static WorkspaceChangeKinds Of(JvmCompilerSettings? a, JvmCompilerSettings? b)
        {
            if (ReferenceEquals(a, b)) return None;
            if (a is null || b is null) return Settings | If(a?.GeneratedSources == b?.GeneratedSources && a?.SourceOutput == b?.SourceOutput, Roots);
            return If(a.Source == b.Source && a.Target == b.Target && a.Release == b.Release && a.Preview == b.Preview && a.Parameters == b.Parameters && a.Encoding == b.Encoding
                    && a.Processing == b.Processing && IsSame(a.Includes, b.Includes) && IsSame(a.Excludes, b.Excludes) && IsSame(a.AddExports, b.AddExports)
                    && IsSame(a.AddReads, b.AddReads) && IsSame(a.AddModules, b.AddModules) && IsSame(a.ModulePath, b.ModulePath) && IsSame(a.ProcessorPath, b.ProcessorPath)
                    && IsSame(a.Processors, b.Processors) && IsSame(a.ProcessorOptions, b.ProcessorOptions) && IsSame(a.Arguments, b.Arguments)
                    && IsSame(a.OtherArguments, b.OtherArguments) && a.HasOriginsOf(b), Settings)
                | If(a.GeneratedSources == b.GeneratedSources && a.SourceOutput == b.SourceOutput, Settings | Roots);
        }

        private static WorkspaceChangeKinds Of(JvmKotlinSettings? a, JvmKotlinSettings? b)
        {
            if (ReferenceEquals(a, b)) return None;
            if (a is null || b is null) return Settings | Strings(a?.Generated, b?.Generated, Roots) | Strings(a?.JavaOutputs, b?.JavaOutputs, Outputs);
            return If(a.PluginVersion == b.PluginVersion && a.LanguageVersion == b.LanguageVersion && a.ApiVersion == b.ApiVersion && a.JvmTarget == b.JvmTarget
                    && a.ModuleName == b.ModuleName && a.JdkHome == b.JdkHome && a.JdkRelease == b.JdkRelease && a.NoJdk == b.NoJdk && a.NoStdlib == b.NoStdlib
                    && a.NoReflect == b.NoReflect && a.JavaParameters == b.JavaParameters && a.Progressive == b.Progressive && a.JvmDefault == b.JvmDefault
                    && a.AllWarningsAsErrors == b.AllWarningsAsErrors && IsSame(a.OptIn, b.OptIn) && IsSame(a.Arguments, b.Arguments)
                    && IsSame(a.OtherArguments, b.OtherArguments) && IsSame(a.PluginClasspath, b.PluginClasspath) && a.HasSourcesOf(b), Settings)
                | List(a.PluginOptions, b.PluginOptions, Settings, static (was, now) => was == now)
                | List(a.Friends, b.Friends, Settings, static (was, now) => was.Path == now.Path && List(was.Sets, now.Sets, Settings, static (one, other) => one == other) == None)
                | Strings(a.Generated, b.Generated, Settings | Roots) | Strings(a.JavaOutputs, b.JavaOutputs, Settings | Outputs);
        }

        private static WorkspaceChangeKinds Of(JvmPlatforms a, JvmPlatforms b) =>
            List(a.Targets, b.Targets, Settings, static (was, now) => was == now) | Strings(a.Problems, b.Problems, Health) | If(a.IsRetained == b.IsRetained, Health) | Of(a.Android, b.Android);

        private static WorkspaceChangeKinds Of(JvmAndroid? a, JvmAndroid? b)
        {
            if (ReferenceEquals(a, b)) return None;
            if (a is null || b is null) return Settings | Compiled | Health;
            return If(a.PluginVersion == b.PluginVersion && a.Selected == b.Selected && a.Asked == b.Asked && a.SelectedBy == b.SelectedBy && a.IsAbsent == b.IsAbsent && a.Sdk == b.Sdk, Settings)
                | Strings(a.Variants, b.Variants, Settings) | Strings(a.BootClasspath, b.BootClasspath, Compiled)
                | If(a.Unselected == b.Unselected && a.Unknown == b.Unknown && IsSame(a.Unread, b.Unread), Health);
        }

        private static WorkspaceChangeKinds Of(JvmKotlinSet? a, JvmKotlinSet? b)
        {
            if (ReferenceEquals(a, b)) return None;
            if (a is null || b is null) return Settings | Compiled | Outputs | Health;
            return List(a.DependsOn, b.DependsOn, Compiled, static (was, now) => was == now) | Used(a.Friends, b.Friends) | Used(a.Uses, b.Uses)
                | List(a.Owners, b.Owners, Settings, static (was, now) => was == now) | Of(a.Settings, b.Settings) | Generators(a.Made, b.Made, Outputs)
                | If(a.Unknown == b.Unknown && IsSame(a.Unread, b.Unread), Health);
        }

        private static WorkspaceChangeKinds Used(IReadOnlyList<JvmUsedSet> a, IReadOnlyList<JvmUsedSet> b) =>
            List(a, b, Compiled, static (was, now) => was.Target == now.Target, static used => used.Unresolved);

        private static WorkspaceChangeKinds If(bool isSame, WorkspaceChangeKinds otherwise) => isSame ? None : otherwise;

        /// <summary>Two lists in order; null is another than empty. What is said of health, or a label, is compared place by place, and where the lists are not
        /// as long, health by what is said in all.</summary>
        private static WorkspaceChangeKinds List<T>(IReadOnlyList<T>? a, IReadOnlyList<T>? b, WorkspaceChangeKinds kind, Func<T, T, bool> isSame, Func<T, string?>? health = null,
            Func<T, string?>? alsoHealth = null, Func<T, string?>? label = null)
        {
            if (ReferenceEquals(a, b)) return None;
            if (a is null || b is null) return kind;
            WorkspaceChangeKinds found = None;
            if (a.Count != b.Count)
            {
                bool IsSaid(Func<T, string?>? of) => of is null || a.Select(of).Where(one => one is not null).SequenceEqual(b.Select(of).Where(one => one is not null));
                return kind | If(IsSaid(health) && IsSaid(alsoHealth), Health);
            }
            for (int at = 0; at < a.Count; at++)
            {
                T was = a[at], now = b[at];
                if (ReferenceEquals(was, now)) continue;
                if (!isSame(was, now)) found |= kind;
                if (health is not null && health(was) != health(now) || alsoHealth is not null && alsoHealth(was) != alsoHealth(now)) found |= Health;
                if (label is not null && label(was) != label(now)) found |= Labels;
            }
            return found;
        }

        private static WorkspaceChangeKinds Strings(IReadOnlyList<string>? a, IReadOnlyList<string>? b, WorkspaceChangeKinds kind) => If(IsSame(a, b), kind);

        private static bool IsSame(IReadOnlyList<string>? a, IReadOnlyList<string>? b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a is null || b is null || a.Count != b.Count) return false;
            for (int at = 0; at < a.Count; at++) if (a[at] != b[at]) return false;
            return true;
        }

        private static bool IsSame(IReadOnlyDictionary<string, string> a, IReadOnlyDictionary<string, string> b) => ReferenceEquals(a, b)
            || a.Count == b.Count && a.All(one => b.TryGetValue(one.Key, out string? other) && other == one.Value);

        private static bool IsSameSet<T, TKey>(IReadOnlyList<T> a, IReadOnlyList<T> b, Func<T, TKey> of) => ReferenceEquals(a, b) || a.Select(of).ToHashSet().SetEquals(b.Select(of));
    }
}

/// <summary>What a field of the model is to a comparison of two revisions.</summary>
internal enum WorkspaceFieldRole
{
    /// <summary>What the model says.</summary>
    Meaning,

    /// <summary>What a part is called, or where a fact was read.</summary>
    Label,

    /// <summary>What could not be had, and why.</summary>
    Health,

    /// <summary>When, never what: no change of the model.</summary>
    Stamp,

    /// <summary>Made of other fields, which are compared.</summary>
    Derived,
}

/// <summary>What was decided of one field.</summary>
/// <param name="Of">The record that has it.</param>
/// <param name="Name">Its property, or its private field.</param>
/// <param name="Role">What it is to a comparison.</param>
/// <param name="Kind">What a change of it is, a <see cref="WorkspaceChangeKinds"/> or a <see cref="WorkspaceOwnerChanges"/>. Null for that of the field its record is in; where none has any,
/// the part is another one, and is removed and added.</param>
/// <param name="IsUnordered">For a list: its order says nothing.</param>
/// <param name="From">For a derived one, the fields it is made of.</param>
internal sealed record WorkspaceField(Type Of, string Name, WorkspaceFieldRole Role, Enum? Kind, bool IsUnordered, IReadOnlyList<string> From);

/// <summary>What each field of <see cref="WorkspaceSnapshot"/>, and of every record reached from it, is to <see cref="WorkspaceChanges"/>. The tests compare it with the records, and
/// the comparison with it: a new field has a line here and one there.</summary>
internal static class WorkspaceFields
{
    private const WorkspaceChangeKinds Roots = WorkspaceChangeKinds.Roots, Compiled = WorkspaceChangeKinds.CompileDependencies, Run = WorkspaceChangeKinds.RuntimeDependencies,
        Settings = WorkspaceChangeKinds.Settings, Outputs = WorkspaceChangeKinds.Outputs;

    public static IReadOnlyList<WorkspaceField> All { get; } =
    [
        .. Stamps<WorkspaceSnapshot>("Generation"),
        .. Meaning<WorkspaceSnapshot>("Root", WorkspaceOwnerChanges.Root),
        .. Meaning<WorkspaceSnapshot>("BuildSystem", WorkspaceOwnerChanges.BuildSystem),
        .. Meaning<WorkspaceSnapshot>("BuildFile", WorkspaceOwnerChanges.BuildFile),
        .. Meaning<WorkspaceSnapshot>("ToolingToolchain", WorkspaceOwnerChanges.Tooling),
        .. Meaning<WorkspaceSnapshot>("OutputRoot", WorkspaceOwnerChanges.OutputRoot),
        .. Meaning<WorkspaceSnapshot>("AndroidVariant AndroidSettings", WorkspaceOwnerChanges.Variant),
        .. Meaning<WorkspaceSnapshot>("Builds", WorkspaceOwnerChanges.Builds, isUnordered: true),
        .. Meaning<WorkspaceSnapshot>("BuildInputs", WorkspaceOwnerChanges.Inputs, isUnordered: true),
        .. Meaning<WorkspaceSnapshot>("Modules"),
        .. Health<WorkspaceSnapshot>("IsPartlyOld"),
        .. Health<WorkspaceSnapshot>("Retained", isUnordered: true),
        .. Derived<WorkspaceSnapshot>("MainClasses Tasks Queries ReadyQueries Holder indexed", "Modules"),

        .. Meaning<JvmBuildInput>("Path IsPlatforms"),
        .. Stamps<JvmBuildInput>("Modified Length"),
        .. Meaning<JvmWorkspaceBuild>("Key Path"),

        .. Meaning<JvmOwnerKey>("System Root EntryFile"),
        .. Meaning<JvmBuildKey>("Owner Root"),
        .. Meaning<JvmModuleKey>("Build Path"),
        .. Meaning<JvmSourceSetKey>("Module Name"),
        .. Meaning<JvmCompilationKey>("Module Name Target Variant"),

        .. Meaning<JvmModule>("Key SourceSets Compilations Platforms"),
        // Shown too, but command lines and saved configurations name the module by it.
        .. Meaning<JvmModule>("Id", Settings | WorkspaceChangeKinds.Labels),
        .. Labels<JvmModule>("Name"),
        .. Meaning<JvmModule>("Root", Roots),
        .. Meaning<JvmModule>("ImportToolchain CompileToolchain RuntimeToolchain Tasks MainClasses ActiveProfiles", Settings),
        .. Meaning<JvmModule>("AbsentLibraries Siblings", Compiled | Run),
        .. Health<JvmModule>("Problem"),
        // Compared for a module that has no sets; derived of the sets for any other.
        .. Meaning<JvmModule>("SourceRoots", Roots),
        .. Meaning<JvmModule>("Classpath", Compiled | Run),
        // Said as health where it changes, as the sets alone may make it so.
        .. Derived<JvmModule>("Failed", "Problem SourceSets"),
        .. Derived<JvmModule>("sets compilations made Of", "SourceSets Compilations"),
        .. Derived<JvmModule>("roots", "SourceRoots"),
        .. Derived<JvmModule>("classpath", "Classpath"),
        .. Meaning<JvmSourceRoot>("Path Kind"),
        .. Meaning<JvmClasspath>("Compile", Compiled),
        .. Meaning<JvmClasspath>("Test Runtime", Run),
        .. Meaning<JvmToolchain>("Home LanguageVersion Vendor Requirement"),
        .. Derived<JvmToolchain>("Missing", "Home Requirement"),
        .. Meaning<JdkRequirement>("Name Feature Vendor"),
        .. Labels<JdkRequirement>("Source"),
        .. Meaning<JvmMainClass>("ClassName SourcePath Configured SourceSet"),
        .. Meaning<JvmSibling>("Module Type Classifier Scope Target"),
        .. Health<JvmSibling>("Unresolved"),

        .. Meaning<JvmSourceSet>("Key"),
        .. Labels<JvmSourceSet>("Id"),
        // Compiler and Jdk are compared where the set has no compilation of its module; else they are that one's.
        .. Meaning<JvmSourceSet>("Name IsTest Compile Compiler Jdk Kotlin", Settings),
        .. Meaning<JvmSourceSet>("Roots", Roots),
        .. Meaning<JvmSourceSet>("Outputs", Outputs),
        .. Meaning<JvmSourceSet>("CompileClasspath", Compiled),
        .. Meaning<JvmSourceSet>("RuntimeClasspath", Run),
        .. Meaning<JvmSourceSet>("Languages Generators", Roots | Outputs),
        .. Health<JvmSourceSet>("Unresolved"),
        .. Derived<JvmSourceSet>("compiled", "Compile"),
        .. Meaning<JvmClasspathEntry>("Path Coordinates Target MadeBy Module"),
        .. Labels<JvmClasspathEntry>("ModuleRef"),
        .. Health<JvmClasspathEntry>("Unresolved MadeByUnknown"),
        .. Health<JvmUnresolvedEntry>("Scope Coordinates Why"),
        .. Meaning<JvmGenerator>("Path Producers"),
        .. Meaning<JvmLanguageSources>("Language Folders Task"),

        .. Meaning<JvmCompilation>("Key"),
        .. Meaning<JvmCompilation>("Language Target IsTest Selector Options Kotlin Jdk Observed", Settings),
        .. Meaning<JvmCompilation>("Sets", Roots),
        .. Meaning<JvmCompilation>("Outputs", Outputs),
        .. Health<JvmCompilation>("Unknown Unplaced"),
        .. Derived<JvmCompilation>("Variant", "Key"),
        .. Meaning<JvmCompilerSettings>("Source Target Release Preview Parameters Encoding Includes Excludes AddExports AddReads AddModules ModulePath Processing ProcessorPath Processors "
            + "ProcessorOptions Arguments OtherArguments Origins", Settings),
        .. Meaning<JvmCompilerSettings>("GeneratedSources SourceOutput", Settings | Roots),
        .. Derived<JvmCompilerSettings>("Level", "Release Source Target"),
        .. Meaning<JvmOptionSource>("Origin Overrides"),
        .. Meaning<JvmKotlinSettings>("PluginVersion LanguageVersion ApiVersion JvmTarget ModuleName JdkHome JdkRelease NoJdk NoStdlib NoReflect JavaParameters Progressive JvmDefault "
            + "AllWarningsAsErrors OptIn Arguments OtherArguments PluginClasspath PluginOptions Friends Sources", Settings),
        .. Meaning<JvmKotlinSettings>("Generated", Settings | Roots),
        .. Meaning<JvmKotlinSettings>("JavaOutputs", Settings | Outputs),
        .. Meaning<JvmKotlinPluginOption>("Plugin Key Value"),
        .. Meaning<JvmKotlinFriend>("Path Sets"),

        .. Meaning<JvmPlatforms>("SourceSets Compilations"),
        .. Meaning<JvmPlatforms>("Targets Android", Settings),
        .. Health<JvmPlatforms>("Problems IsRetained"),
        .. Meaning<JvmKotlinTarget>("Name Platform Wasm"),
        .. Meaning<JvmKotlinSet>("DependsOn Friends Uses", Compiled),
        .. Meaning<JvmKotlinSet>("Owners Settings", Settings),
        .. Meaning<JvmKotlinSet>("Made", Outputs),
        .. Health<JvmKotlinSet>("Unknown Unread"),
        .. Derived<JvmKotlinSet>("Compile", "Owners"),
        .. Meaning<JvmUsedSet>("Target"),
        .. Health<JvmUsedSet>("Unresolved"),
        .. Meaning<JvmAndroid>("Variants PluginVersion Selected Asked SelectedBy IsAbsent Sdk", Settings),
        .. Meaning<JvmAndroid>("BootClasspath", Compiled),
        .. Health<JvmAndroid>("Unselected Unknown Unread"),
    ];

    private static IEnumerable<WorkspaceField> Meaning<T>(string names, Enum? kind = null, bool isUnordered = false) => Fields<T>(names, WorkspaceFieldRole.Meaning, kind, isUnordered);

    private static IEnumerable<WorkspaceField> Labels<T>(string names) => Fields<T>(names, WorkspaceFieldRole.Label);

    private static IEnumerable<WorkspaceField> Health<T>(string names, bool isUnordered = false) => Fields<T>(names, WorkspaceFieldRole.Health, isUnordered: isUnordered);

    private static IEnumerable<WorkspaceField> Stamps<T>(string names) => Fields<T>(names, WorkspaceFieldRole.Stamp);

    private static IEnumerable<WorkspaceField> Derived<T>(string names, string from) => Fields<T>(names, WorkspaceFieldRole.Derived, from: from);

    private static IEnumerable<WorkspaceField> Fields<T>(string names, WorkspaceFieldRole role, Enum? kind = null, bool isUnordered = false, string? from = null) =>
        names.Split(' ').Select(name => new WorkspaceField(typeof(T), name, role, kind, isUnordered, from?.Split(' ') ?? []));
}
