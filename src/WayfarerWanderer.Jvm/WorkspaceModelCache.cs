using System.Text.Json;
using Passenger.Core;

namespace WayfarerWanderer.Jvm;

/// <summary>A workspace model read back from the cache, whether an evaluation now would find the same, and what was kept.</summary>
public sealed record CachedWorkspaceModel(WorkspaceSnapshot Snapshot, bool Current, WorkspaceModelPayload Payload);

/// <summary>
/// The last accepted model of a workspace, kept in the IDE's state (never in the repository) for a warm reopen: the host's
/// own result with the stamps of the files its evaluation read. Read back after trust only. It is current, and no import
/// need run, when it is whole and everything it was evaluated by is as it was: every file by its stamp, what was chosen for it
/// (<see cref="IWorkspaceImporter.SettingsOf"/>) and the JDKs it had, by home and version; otherwise it is shown stale while a new import runs.
/// A file written by another version of the cache, for another folder, longer than any model or that does not read is no cache at all.
/// </summary>
public static class WorkspaceModelCache
{
    public const int Version = 13;

    public const string FileName = "workspace-model.json";

    /// <summary>The longest file read or written, in bytes: twice the largest model known (<see cref="HostProtocol.LongestAnswer"/>).</summary>
    public const long Longest = HostProtocol.LongestAnswer;

    /// <summary>What a file being written is called after a name of its own, so that this cache's are told from others beside it.</summary>
    private const string Temporary = ".workspace-model.tmp";

    /// <summary>After how long a temporary file is one whose writer died. A write takes seconds, whichever process does it, so one
    /// written to within a day may be another process's still and is left.</summary>
    private static readonly TimeSpan Abandoned = TimeSpan.FromDays(1);

    /// <summary>Keeps a model whole or not at all. One that cannot be kept only makes the next open colder, so nothing is thrown.</summary>
    /// <param name="file">The cache's file.</param>
    /// <param name="payload">What is to be kept.</param>
    /// <param name="replacing">Given what puts the written file in the cache's place, runs it or does not; it is run when null.</param>
    /// <param name="isCurrent">Whether the model is of the files as they are stamped; one that is not is read back as an older one, whatever the stamps say.</param>
    public static void Write(string file, WorkspaceModelPayload payload, Action<Action>? replacing = null, bool isCurrent = true)
    {
        ArgumentNullException.ThrowIfNull(payload);
        try
        {
            string folder = Path.GetDirectoryName(Path.GetFullPath(file))!;
            Directory.CreateDirectory(folder);
            RemoveAbandoned(folder);
            (HostWorkspaceResult result, bool withheld) = WithoutSecrets(payload.Result);
            Kept kept = new(Version, payload.Settings, isCurrent && !withheld && payload.Retained.Count == 0 && payload.RetainedPlatforms.Count == 0 && result.Targets.All(target => target.Problem is null),
                payload.Jdks, payload.Retained, result, payload.ToolingJvm, payload.RetainedPlatforms, payload.AndroidSettings);
            // Not AtomicFile.Write, which writes into a file that has another name too, without asking whether it may.
            string temporary = Path.Combine(folder, Guid.NewGuid().ToString("N") + Temporary);
            try
            {
                using (FileStream stream = new(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    JsonSerializer.Serialize(stream, kept, HostProtocol.Json);
                    if (stream.Position > Longest)
                    {
                        return;
                    }
                    stream.Flush(flushToDisk: true);
                }
                (replacing ?? (put => put()))(() => AtomicFile.Move(temporary, file));
            }
            finally
            {
                // Still there where it was not put in place.
                File.Delete(temporary);
            }
        }
        catch (Exception)
        {
            // Whatever it is, the model it is of is the workspace's all the same.
        }
    }

    /// <summary>The cached model of <paramref name="root"/>, or null where none is kept, the folder is not trusted, or
    /// what is kept is not a model of it.</summary>
    /// <param name="file">The cache's file.</param>
    /// <param name="root">The folder opened.</param>
    /// <param name="settings">What an evaluation by a build system would go by now; as an importer that goes by files alone when null.</param>
    /// <param name="longest">The longest file read.</param>
    public static CachedWorkspaceModel? Read(string file, string root, Func<JvmBuildSystem, string>? settings = null, long longest = Longest)
    {
        if (!WorkspaceTrust.Trusts(root) || Load(file, root, longest) is not { } kept)
        {
            return null;
        }
        try
        {
            WorkspaceModelPayload payload = new(kept.Result!, kept.ToolingJvm!, kept.Settings ?? string.Empty, kept.Jdks!) { Retained = kept.Retained ?? [], RetainedPlatforms = kept.RetainedPlatforms ?? [], AndroidSettings = kept.AndroidSettings };
            // The number it was given is another session's, whose imports this one does not count on from: by it, the next would be the older.
            WorkspaceSnapshot snapshot = HostModel.ToSnapshot(payload.Result, payload.ToolingJvm) with { Generation = 0, AndroidSettings = payload.AndroidSettings };
            if (payload.Retained.Count > 0 || payload.RetainedPlatforms.Count > 0)
            {
                HashSet<int> old = [.. payload.RetainedPlatforms];
                snapshot = snapshot with
                {
                    Retained = payload.Retained.Select(at => snapshot.Modules[at].Key).ToHashSet(), IsPartlyOld = true,
                    Modules = [.. snapshot.Modules.Select((module, at) => old.Contains(at) && module.Platforms is { } platforms ? module with { Platforms = platforms with { IsRetained = true } } : module)],
                };
            }
            if (!HasPaths(snapshot))
            {
                return null;
            }
            bool stand = snapshot.BuildInputs.Count > 0 && snapshot.BuildInputs.All(Stands);
            return new CachedWorkspaceModel(snapshot, stand && kept.Whole && payload.Settings == (settings?.Invoke(snapshot.BuildSystem) ?? string.Empty)
                && (settings is null || payload.AndroidSettings is not { } android || !snapshot.Modules.Any(module => module.Platforms?.Android is not null) || android == ProjectJdk.AndroidSettings(root))
                && payload.Jdks.All(jdk => jdk.Version is { } version && JdkRelease.At(jdk.Home)?.Version == version) && !IsJdkFound(snapshot), payload);
        }
        catch (Exception)
        {
            // JSON of the right shape with something missing inside: written wrong or changed since, and no model either way.
            return null;
        }
    }

    /// <summary>Whether a file read by the evaluation is as it was: the same last write and length, or still absent.</summary>
    public static bool Stands(JvmBuildInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        FileInfo file = new(input.Path);
        if (!file.Exists)
        {
            return input.Length < 0;
        }
        return input.Length >= 0 && file.Length == input.Length &&
               new DateTimeOffset(file.LastWriteTimeUtc).ToUnixTimeMilliseconds() == input.Modified;
    }

    private static Kept? Load(string file, string root, long longest)
    {
        try
        {
            if (!File.Exists(file))
            {
                return null;
            }
            using FileStream stream = new(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            return stream.Length <= longest && JsonSerializer.Deserialize<Kept>(stream, HostProtocol.Json) is { Version: Version, Jdks: not null, Result: { } result, ToolingJvm: not null } kept
                && PathNames.Same(Path.GetFullPath(result.Root), Path.GetFullPath(root)) ? kept : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>Whether a JDK the model lacked is on this machine now. The machine's JDKs are looked for only where it lacks one.</summary>
    private static bool IsJdkFound(WorkspaceSnapshot snapshot)
    {
        // Loops, as HasPaths is written.
        List<JdkRequirement> missing = [];
        void Add(JvmToolchain? jdk) { if (jdk is { Missing: true }) missing.Add(jdk.Requirement!); }
        foreach (JvmModule module in snapshot.Modules)
        {
            Add(module.CompileToolchain);
            Add(module.RuntimeToolchain);
            foreach (JvmSourceSet set in module.SourceSets) Add(set.Jdk);
            foreach (JvmCompilation one in module.Compilations) Add(one.Jdk);
            foreach (JvmCompilation one in module.Platforms?.Compilations ?? []) Add(one.Jdk);
        }
        return missing.Count > 0 && JdkEnvironment.Current.All() is var all && missing.Any(jdk => JdkResolution.Choose(jdk, all) is not null);
    }

    /// <summary>The JDKs an answer has, the one it was imported with and the host's, with the versions they had when it was asked for:
    /// those of the JDKs it was given to choose from (<paramref name="given"/>), and of any other as it is now.</summary>
    internal static IReadOnlyList<HostJvm> JdksOf(HostWorkspaceResult result, HostJvm toolingJvm, IReadOnlyList<HostJdk> given) =>
        [.. result.Targets.SelectMany(target => (target.SourceSets ?? []).Select(set => set.Jdk).Concat((target.Compilations ?? []).Concat(target.Platforms?.Compilations ?? []).Select(one => one.Jdk)).Append(target.JvmBuildTarget).Append(target.RunEnvironment))
            .Select(jdk => jdk?.JavaHome).Append(result.ImportJvm?.Home).Append(toolingJvm.Home).OfType<string>().Distinct(PathNames.Comparer)
            .Select(home => new HostJvm(home, given.FirstOrDefault(jdk => PathNames.Same(jdk.Home, home))?.Version ?? JdkRelease.At(home)?.Version, null, null))];

    /// <summary>What is kept of a model some of whose modules are the one's before (<paramref name="last"/>): those as it has them,
    /// each with its problem now. A module says which build it is of, and which another is of, by the build's path: where a path is another build's now, what
    /// was kept of a module that says it, or of one that uses such a module, would be taken for that build's, and is left out.</summary>
    public static WorkspaceModelPayload Retaining(WorkspaceModelPayload payload, WorkspaceSnapshot accepted, WorkspaceModelPayload? last)
    {
        if (last is null || accepted.Retained.Count == 0 && !accepted.Modules.Any(module => module.Platforms is { IsRetained: true }))
        {
            return payload;
        }
        Dictionary<string, string> builds = payload.Result.Builds.DistinctBy(build => build.Path).ToDictionary(build => build.Path, build => build.Root);
        HashSet<HostBuildTarget> lost = Misplaced(last.Result, [.. last.Result.Builds.Where(build => builds.TryGetValue(build.Path, out string? root) && !PathNames.Same(root, build.Root))]);
        Dictionary<JvmModuleKey, HostBuildTarget> had = HostModel.ToSnapshot(last.Result, last.ToolingJvm).Modules.Select(module => module.Key).Zip(last.Result.Targets).ToDictionary();
        List<HostBuildTarget> targets = [];
        List<int> retained = [], platforms = [];
        // The modules of a model are its answer's in order, and those no longer listed follow them.
        for (int at = 0; at < accepted.Modules.Count; at++)
        {
            JvmModule module = accepted.Modules[at];
            HostBuildTarget? now = at < payload.Result.Targets.Count ? payload.Result.Targets[at] : null, before = had.GetValueOrDefault(module.Key);
            if (before is not null && lost.Contains(before))
            {
                if (now is not null) targets.Add(now);
                continue;
            }
            // Of one read in another variant than before there are none of either import's.
            HostPlatforms? of = module.Platforms is not { } read ? null : read.IsRetained ? before?.Platforms : now?.Platforms;
            if (of is not null && module.Platforms!.IsRetained) platforms.Add(targets.Count);
            if (accepted.Retained.Contains(module.Key) && before is { } kept && builds.ContainsKey(kept.Build))
            {
                retained.Add(targets.Count);
                targets.Add(kept with { Problem = module.Problem, Platforms = of });
            }
            else if (now is not null)
            {
                targets.Add(now with { Platforms = of });
            }
        }
        return payload with { Result = payload.Result with { Targets = targets }, Retained = retained, RetainedPlatforms = platforms };
    }

    /// <summary>The modules of an answer that cannot stand beside another where these builds' paths are other folders': those that say the path of one, wherever they do, or a
    /// file in its folder, and those that use one of these modules. They are looked through as they are written, so that no place where a build may be said is left out.</summary>
    private static HashSet<HostBuildTarget> Misplaced(HostWorkspaceResult last, IReadOnlyList<HostBuild> moved)
    {
        HashSet<HostBuildTarget> lost = new(ReferenceEqualityComparer.Instance);
        if (moved.Count == 0) return lost;
        HashSet<string> paths = [.. moved.Select(build => build.Path)];
        HashSet<(string Build, string Module)> gone = [];
        (HostBuildTarget Target, JsonElement Written)[] all = [.. last.Targets.Select(target => (target, JsonSerializer.SerializeToElement(target, HostProtocol.Json)))];
        // Once more after each round that found one, for those that use it.
        for (int before = -1; before != lost.Count;)
        {
            before = lost.Count;
            foreach ((HostBuildTarget target, JsonElement written) in all)
                if (!lost.Contains(target) && Says(written) && lost.Add(target)) gone.Add((target.Build, target.Path));
        }
        return lost;

        bool Says(JsonElement at) => at.ValueKind switch
        {
            JsonValueKind.Object => Word(at, "build") is { } build && (paths.Contains(build) || Word(at, "module") is { } module && gone.Contains((build, module)))
                || at.EnumerateObject().Any(one => Says(one.Value)),
            JsonValueKind.Array => at.EnumerateArray().Any(Says),
            JsonValueKind.String => at.GetString() is { Length: > 0 } text && !text.Contains('\0') && Path.GetFullPath(text, last.Root) is var full
                && moved.Any(build => PathNames.Same(full, build.Root) || PathNames.IsUnder(full, build.Root)),
            _ => false,
        };
        static string? Word(JsonElement of, string name) => of.TryGetProperty(name, out JsonElement word) && word.ValueKind == JsonValueKind.String ? word.GetString() : null;
    }

    /// <summary>An answer without the secrets it may have (<see cref="Secrets"/>), and whether a compiler's argument went: a model that
    /// lacks one is not whole.</summary>
    private static (HostWorkspaceResult Result, bool Withheld) WithoutSecrets(HostWorkspaceResult result)
    {
        bool withheld = false;
        HostCompiler? Compiler(HostCompiler? compiler)
        {
            if (compiler is not { Arguments: { } arguments } || Secrets.WithoutJavacs(arguments) is var left && left.Count == arguments.Count) return compiler;
            withheld = true;
            return compiler with { Arguments = left };
        }
        // A Kotlin compile's option that has one is not kept at all, and said to be so: what is left of it would be taken for the whole.
        (HostKotlinCompiler?, string?) Settings(HostKotlinCompiler? given, string? unknown)
        {
            if (given is not { } kotlin) return (given, unknown);
            HashSet<JvmKotlinOption> lost = [.. Enum.GetValues<JvmKotlinOption>().Where(option => kotlin.ValueOf(option) switch
            {
                IReadOnlyList<string> arguments when option == JvmKotlinOption.Arguments => Secrets.HoldsKotlincs(arguments),
                IReadOnlyList<HostPluginOption> options => options.Any(each => Secrets.IsSecret(each.Key, each.Value)),
                IReadOnlyList<HostKotlinFriend> friends => friends.Any(friend => Secrets.HasUser(friend.Path)),
                IReadOnlyList<string> list => list.Any(Secrets.HasUser),
                string word => Secrets.HasUser(word),
                _ => false,
            })];
            if (lost.Count == 0) return (kotlin, unknown);
            withheld = true;
            string why = string.Join("; ", lost.Select(option => $"its {JvmKotlinSettings.Name(option)} withheld from the saved model"));
            return (kotlin.Without(lost), string.IsNullOrWhiteSpace(unknown) ? why : $"{unknown}; {why}");
        }
        string? Words(string? said) => said is null ? null : Secrets.WithoutUsers(said);
        IReadOnlyDictionary<string, string>? Reasons(IReadOnlyDictionary<string, string>? unread) => unread?.ToDictionary(one => one.Key, one => Secrets.Redacted(one.Value));
        HostCompilation Compilation(HostCompilation one)
        {
            (HostKotlinCompiler? kotlin, string? unknown) = Settings(one.Kotlin, one.Unknown);
            return one with { Kotlin = kotlin, Compiler = Compiler(one.Compiler), Unknown = Words(unknown), Unplaced = Words(one.Unplaced) };
        }
        HostReference Reference(HostReference one) => one.Unresolved is null && one.CompilationUnknown is null ? one
            : one with { Unresolved = one.Unresolved is { } why ? Secrets.Redacted(why) : null, CompilationUnknown = one.CompilationUnknown is { } unmade ? Secrets.Redacted(unmade) : null };
        HostSourceSet Set(HostSourceSet set)
        {
            HostSourceSet kept = set with
            {
                Compiler = Compiler(set.Compiler),
                DependencyModules = set.DependencyModules?.ToDictionary(scope => scope.Key,
                    scope => (IReadOnlyList<HostDependencyModule>)[.. scope.Value.Select(entry => entry.Target is { } why ? entry with { Target = Reference(why) } : entry)]),
            };
            if (set.Kotlin is not { } kotlin) return kept;
            (HostKotlinCompiler? settings, string? unknown) = Settings(kotlin.Settings, kotlin.Unknown);
            return kept with { Kotlin = kotlin with { Settings = settings, Unknown = unknown is null ? null : Secrets.Redacted(unknown), Friends = kotlin.Friends is { } friends ? [.. friends.Select(Reference)] : null, Uses = kotlin.Uses is { } uses ? [.. uses.Select(Reference)] : null, Unread = Reasons(kotlin.Unread) } };
        }
        IReadOnlyList<HostBuildTarget> targets = [.. result.Targets.Select(target => target with
        {
            // Every place a compiler's arguments travel in: a set has them where no compilation of it is known.
            SourceSets = target.SourceSets is { } sets ? [.. sets.Select(Set)] : null,
            Compilations = target.Compilations is { } compilations ? [.. compilations.Select(Compilation)] : null,
            Platforms = target.Platforms is { } platforms ? platforms with
            {
                SourceSets = [.. platforms.SourceSets.Select(Set)], Compilations = [.. platforms.Compilations.Select(Compilation).Select(one => one with { Unknown = one.Unknown is { } why ? Secrets.Redacted(why) : null, Unplaced = one.Unplaced is { } none ? Secrets.Redacted(none) : null })],
                Problems = [.. platforms.Problems.Select(Secrets.Redacted)],
                Android = platforms.Android is { } android ? android with
                {
                    Unselected = android.Unselected is { } none ? Secrets.Redacted(none) : null, Unknown = android.Unknown is { } unknown ? Secrets.Redacted(unknown) : null, Unread = Reasons(android.Unread),
                } : null,
            } : null,
            Problem = Words(target.Problem),
        })];
        // A name that no variant could have is not one, whoever wrote it here.
        return (result with { Targets = targets, AndroidVariant = result.AndroidVariant is { } asked && ProjectJdk.IsVariantName(asked) ? asked : null }, withheld);
    }

    /// <summary>Whether every path of a model parses that is read as one later, by whoever asks whose a file is or compiles by it.
    /// Written out in loops: it is in the way of each open, and the first run of queries as many takes as long as reading the file.</summary>
    private static bool HasPaths(WorkspaceSnapshot snapshot)
    {
        if (!IsPath(snapshot.BuildFile) || snapshot.OutputRoot is { } output && !IsPath(output)) return false;
        foreach (JvmBuildInput input in snapshot.BuildInputs)
            if (!IsPath(input.Path)) return false;
        foreach (JvmModule module in snapshot.Modules)
        {
            if (!IsPath(module.Root)) return false;
            if (!HavePaths(module.SourceSets, module.Compilations)) return false;
            if (module.Platforms is not { } platforms) continue;
            if (!HavePaths(platforms.SourceSets, platforms.Compilations) || !ArePaths(platforms.Android?.BootClasspath) || platforms.Android?.Sdk is { } sdk && !IsPath(sdk)) return false;
            foreach (JvmSourceSet set in platforms.SourceSets)
                if (!HasPaths(set.Kotlin?.Settings)) return false;
        }
        return true;
    }

    private static bool HavePaths(IReadOnlyList<JvmSourceSet> sets, IReadOnlyList<JvmCompilation> compilations)
    {
        foreach (JvmSourceSet set in sets)
        {
            foreach (JvmSourceRoot root in set.Roots)
                if (!IsPath(root.Path)) return false;
            foreach (JvmClasspathEntry entry in set.CompileClasspath)
                if (!IsPath(entry.Path)) return false;
            foreach (JvmClasspathEntry entry in set.RuntimeClasspath)
                if (!IsPath(entry.Path)) return false;
            foreach (JvmLanguageSources language in set.Languages)
                if (!ArePaths(language.Folders)) return false;
            if (!ArePaths(set.Outputs)) return false;
            if (!HasPaths(set.Compiler)) return false;
        }
        foreach (JvmCompilation one in compilations)
            if (!ArePaths(one.Outputs) || !HasPaths(one.Options) || !HasPaths(one.Kotlin)) return false;
        return true;
    }

    private static bool HasPaths(JvmCompilerSettings? compiler) => compiler is null
        || (compiler.GeneratedSources is not { } generated || IsPath(generated)) && (compiler.SourceOutput is not { } written || IsPath(written))
        && ArePaths(compiler.ProcessorPath) && ArePaths(compiler.ModulePath);

    /// <summary>One that is set to nothing (<c>-jdk-home=</c>) is a setting of the compiler's and no path, and stands.</summary>
    private static bool HasPaths(JvmKotlinSettings? kotlin)
    {
        if (kotlin is null) return true;
        foreach (JvmKotlinFriend friend in kotlin.Friends ?? [])
            if (friend.Path.Length > 0 && !IsPath(friend.Path)) return false;
        return Are(kotlin.PluginClasspath) && Are(kotlin.Generated) && Are(kotlin.JavaOutputs) && (kotlin.JdkHome is not { Length: > 0 } home || IsPath(home));

        static bool Are(IReadOnlyList<string>? paths)
        {
            foreach (string path in paths ?? [])
                if (path.Length > 0 && !IsPath(path)) return false;
            return true;
        }
    }

    private static bool ArePaths(IReadOnlyList<string>? paths)
    {
        foreach (string path in paths ?? [])
            if (!IsPath(path)) return false;
        return true;
    }

    /// <summary>Whether a path parses, which is all that is asked: it need not be there.</summary>
    private static bool IsPath(string? path) => !string.IsNullOrEmpty(path) && !path.Contains('\0') && path.Length < short.MaxValue;

    private static void RemoveAbandoned(string folder)
    {
        // The second is what the versions before this wrote to.
        foreach (string pattern in new[] { "*" + Temporary, FileName + ".tmp" })
        {
            // A link is nothing a write makes.
            foreach (FileInfo left in new DirectoryInfo(folder).EnumerateFiles(pattern).Where(left => !left.Attributes.HasFlag(FileAttributes.ReparsePoint)
                && left.LinkTarget is null && DateTime.UtcNow - left.LastWriteTimeUtc > Abandoned))
            {
                try
                {
                    left.Delete();
                }
                catch (Exception held) when (held is IOException or UnauthorizedAccessException)
                {
                    // For the next write to take away.
                }
            }
        }
    }

    /// <summary>The file: what the evaluation went by, whether the model is all there (no module with a problem, nothing withheld),
    /// the JDKs it had, which modules are an earlier model's, and the answer.</summary>
    private sealed record Kept(int Version, string? Settings, bool Whole, IReadOnlyList<HostJvm>? Jdks, IReadOnlyList<int>? Retained, HostWorkspaceResult? Result, HostJvm? ToolingJvm,
        IReadOnlyList<int>? RetainedPlatforms = null, string? AndroidSettings = null);
}
