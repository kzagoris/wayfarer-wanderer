using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Threading.Channels;
using Passenger.Core;
using WayfarerWanderer.App.Shell.Explorer;
using WayfarerWanderer.Jvm;
using Asked = WayfarerWanderer.Tests.LinkedWorkspaceTests.Asked;

namespace WayfarerWanderer.Tests;

// The builds the oracle steers: what they say, what each step does to them, and what a workspace made anew of them is.
public sealed partial class WorkspaceChangeTests
{
    /// <summary>One thing done. Which owner and which part it is of are numbers taken as far as there are any, so that a sequence that lost a step is one still.</summary>
    internal sealed record Step(string Kind, int Owner = 0, int Pick = 0)
    {
        public override string ToString() => $"{Kind} {(Owner == 0 ? "opened" : ((char)('a' + Owner - 1)).ToString())}/{Pick}";
    }

    /// <summary>What a module's build file says. <see cref="Uses"/> has <c>lib:</c> and <c>mod:</c> names in the build's order.</summary>
    private sealed record Mod(int Id, string Name, string Label, ImmutableArray<string> Uses, int Release = 17, string Root = "src", string Output = "classes", bool IsBroken = false, Multi? Multi = null);

    /// <summary>What a module has for Kotlin's targets, or as an Android one, whose <see cref="Variant"/> is the one selected; null for a multiplatform one.</summary>
    private sealed record Multi(ImmutableArray<string> Targets, bool HasMiddle = false, string Root = "", int Release = 17, string? Variant = null);

    /// <summary>What a build says, whole. Never changed, so that what was imported once can be imported again elsewhere.</summary>
    private sealed record Said(ImmutableArray<Mod> Modules, bool HasA = false);

    /// <summary>An owner as the files have it (<see cref="Files"/>) and as it was last imported.</summary>
    private sealed class Owner(string folder, Said files)
    {
        public string Folder => folder;
        public Said Files { get; set; } = files;
        public bool IsLinked { get; set; }

        /// <summary>What was imported last; null for nothing since it was linked or trusted.</summary>
        public Said? Now { get; private set; }

        /// <summary>What has to be imported before <see cref="Now"/> for the modules that fail in it to be the earlier ones; null for nothing.</summary>
        public Said? Before { get; private set; }

        /// <summary>Why the last import gave nothing.</summary>
        public string? Failure { get; set; }

        /// <summary>It was asked for while the opened folder's build had its folder, so it is imported once that lets go.</summary>
        public bool IsAwaited { get; set; }

        /// <summary>Its build file was written since it was imported last.</summary>
        public bool IsWritten { get; set; }

        private Dictionary<string, Mod> good = [];

        public void Take(Said said)
        {
            // Which variant a failed Android module would have now is not known once a script or another module's choice is another: it keeps none.
            if (IsWritten || said.Modules.Any(module => !module.IsBroken && module.Multi?.Variant is { } now && good.GetValueOrDefault(module.Name)?.Multi?.Variant is { } then && now != then))
                foreach (Mod module in said.Modules.Where(module => module.IsBroken && good.GetValueOrDefault(module.Name)?.Multi?.Variant is not null)) good[module.Name] = good[module.Name] with { Multi = null };
            IsWritten = false;
            Before = Now is not null && said.Modules.Any(module => module.IsBroken)
                ? said with { Modules = [.. said.Modules.Select(module => module.IsBroken && good.TryGetValue(module.Name, out Mod? had) ? had : module)] } : null;
            good = said.Modules.Select(module => module.IsBroken ? good.GetValueOrDefault(module.Name) : module).OfType<Mod>().ToDictionary(module => module.Name);
            (Now, Failure) = (said, null);
        }

        public void Forget() => (Now, Before, Failure, IsAwaited, IsWritten, good) = (null, null, null, false, false, []);
    }

    /// <summary>Evaluates by what the builds say now, counts, and lets a test hold an evaluation.</summary>
    private sealed class Builds(Func<string, Said> says) : IWorkspaceImporter
    {
        private readonly ConcurrentDictionary<string, int> asked = new(PathNames.Comparer);

        /// <summary>Where evaluations go that a test answers itself; null for none.</summary>
        public Channel<Asked>? Held { get; set; }

        /// <summary>Whether nothing is kept of what is imported, as by a window that is not opened again.</summary>
        public bool KeepsNothing { get; init; }

        /// <summary>What an evaluation fails with; null for none.</summary>
        public string? Failure { get; set; }

        public int Of(string folder) => asked.GetValueOrDefault(folder);

        public Task<WorkspaceCandidate> EvaluateAsync(string workspaceRoot, long generation, CancellationToken cancellationToken)
        {
            string folder = LinkAdmission.Folder(workspaceRoot);
            asked.AddOrUpdate(folder, 1, (_, before) => before + 1);
            Asked one = new(workspaceRoot, generation, cancellationToken);
            if (Held is { } held)
            {
                held.Writer.TryWrite(one);
                return one.Given;
            }
            return Failure is { } why ? Task.FromException<WorkspaceCandidate>(new InvalidDataException(why)) : Task.FromResult(KeepsNothing ? Candidate(one, says(folder)) with { Payload = null } : Candidate(one, says(folder)));
        }
    }

    /// <summary>The model of what a build says, each part of it made anew, and what is kept of it to open again.</summary>
    private static WorkspaceCandidate Candidate(Asked asked, Said said)
    {
        string folder = LinkAdmission.Folder(asked.Root);
        WorkspaceModelPayload shell = LinkedWorkspaceTests.Answer(asked, builds: said.HasA ? [Path.Combine(folder, "a")] : null).Payload!;
        HostWorkspaceResult result = shell.Result with { Targets = [.. said.Modules.Select(module => Target(folder, module))] };
        return new(HostModel.ToSnapshot(result, shell.ToolingJvm), shell with { Result = result });
    }

    private static HostBuildTarget Target(string folder, Mod by)
    {
        string home = Path.Combine(folder, by.Name), output = Path.Combine(home, by.Output);
        HostBuildTarget shell = new(by.Name, ":", by.Name + "/pom.xml", by.Label, home, null, null, null, null, ["one"], [], null, null, by.IsBroken ? "It does not read" : null);
        if (by.IsBroken) return shell;
        HostDependencyModule Of(string module, string path) => new(path, null, module + ":main", new(":", module + "/pom.xml", "main", null));
        HostDependencyModule[] uses = [.. by.Uses.Select(use => use.StartsWith("lib:", StringComparison.Ordinal)
            ? new HostDependencyModule(Path.Combine(folder, "libs", use[4..] + ".jar"), $"g:{use[4..]}:1", null, null) : Of(use[4..], Path.Combine(folder, use[4..], "classes")))];
        // A library that is not there is given to no server: an archive with nothing in it.
        foreach (string library in uses.Where(use => use.Target is null).Select(use => use.Path!).Append(Path.Combine(folder, "libs", "android.jar")).Where(path => !File.Exists(path)))
            File.WriteAllBytes(library, [0x50, 0x4b, 5, 6, .. new byte[18]]);
        HostSourceSet Set(string name, string root, string[] outputs, HostDependencyModule[] classpath, bool isTest = false, string? compile = null, HostKotlinSet? kotlin = null)
        {
            string sources = Directory.CreateDirectory(Path.Combine(home, root)).FullName;
            Dictionary<string, IReadOnlyList<HostDependencyModule>> on = new() { ["compile"] = classpath };
            if (kotlin is null) on["runtime"] = classpath;
            return new($"{by.Label}:{name}", name, name, isTest, [new(sources, kotlin is null ? "java" : "kotlin", false)], outputs, on, Compile: compile, Kotlin: kotlin);
        }
        static HostKotlinCompiler Kotlin(int? release) => new(PluginVersion: "2.4.20", JvmTarget: release?.ToString(System.Globalization.CultureInfo.InvariantCulture), Origin: "declared");
        HostCompilation Java(string name, string set, string[] outputs) => new(name, "java", "jvm", set == "test", [set], Outputs: outputs, Compiler: new(Release: $"{by.Release}", Origin: "declared"));
        shell = shell with
        {
            SourceSets = [Set("main", by.Root, [output], uses, compile: "compileJava"), Set("test", "test", [output + "-test"], [Of(by.Name, output), .. uses], isTest: true, compile: "compileTestJava")],
            Compilations = [Java("compileJava", "main", [output]), new("compilemain", "kotlin", "jvm", false, ["main"], Kotlin: Kotlin(by.Release)), Java("compileTestJava", "test", [output + "-test"])],
        };
        if (by.Multi is not { } multi) return shell;
        // Each target's own set refines the shared one, by one between where there is that.
        string shared = multi.HasMiddle ? "middleMain" : "commonMain", compilation = multi.Variant ?? "main";
        HostSourceSet Platform(string name, string[] refines, string? target) =>
            Set(name, name + multi.Root, target is null ? [] : [Path.Combine(home, "out", target, compilation)], uses, kotlin: new(refines, [], [], target is null ? [] : [new(compilation, target, multi.Variant)], target is null ? Kotlin(null) : null, Made: []));
        return shell with
        {
            Platforms = new([.. multi.Targets.Select(target => target switch
                {
                    "jvm" => new HostTarget(target, "jvm"), "android" => new(target, "androidJvm"), "js" => new(target, "js"), "wasmJs" => new(target, "wasm", "js"), _ => new(target, "native"),
                })],
                [Platform("commonMain", [], null), .. multi.HasMiddle ? [Platform("middleMain", ["commonMain"], null)] : Array.Empty<HostSourceSet>(), .. multi.Targets.Select(target => Platform((multi.Variant ?? target) + "Main", [shared], target))],
                [.. multi.Targets.Select(target => new HostCompilation(compilation, "kotlin", target, false, [(multi.Variant ?? target) + "Main", shared, .. multi.HasMiddle ? ["commonMain"] : Array.Empty<string>()],
                    Outputs: [Path.Combine(home, "out", target, compilation)], Kotlin: Kotlin(target is "jvm" or "android" ? multi.Release : null), Variant: multi.Variant))],
                multi.Variant is null ? null : new("9.0.0", ["debug", "release"], multi.Variant, "inferred", null, null, false, folder, [Path.Combine(folder, "libs", "android.jar")], null), []),
        };
    }

    /// <summary>An opened folder with the links a and b, or none, and what is known of each step done there.</summary>
    private sealed class World : IAsyncDisposable
    {
        private static readonly TimeSpan Soon = TimeSpan.FromSeconds(30) * TestRun.TimeScale;
        /// <summary>No watcher asks for an import of itself: each step says which it wants.</summary>
        private static readonly TimeSpan Never = TimeSpan.FromHours(1);

        private readonly string root = TestFolders.Create("workspace-change-");
        private readonly string state = TestFolders.Create("workspace-change-state-");
        private readonly Func<WorkspaceSnapshot, WorkspaceSnapshot, bool>? equal;
        private readonly Owner[] owners;
        private readonly List<Owner> links = [];
        private readonly Builds builds;
        private LinkedImports imports;
        private readonly KotlinWorkspaceExport export;
        private LinkedJavaServerTests.Server java;
        private readonly KotlinStandIn stand = new();
        private KotlinOfSession kotlin;
        private JvmLanguageClient? kotlinClient;
        private int kotlinReads;
        /// <summary>The whole file the Kotlin server read last.</summary>
        private string? kotlinHas;
        private int made, cleans;
        private Action<ImportEnding>? ending;

        public World(Func<WorkspaceSnapshot, WorkspaceSnapshot, bool>? equal = null)
        {
            this.equal = equal;
            owners = [.. new[] { root, Path.Combine(root, "a"), Path.Combine(root, "b") }.Select(folder =>
            {
                Directory.CreateDirectory(Path.Combine(folder, "libs"));
                File.WriteAllText(Path.Combine(folder, "pom.xml"), "<project/>");
                return new Owner(LinkAdmission.Folder(folder), new([New("core"), New("app", "mod:core", "lib:one", "lib:two")]));
            })];
            WorkspaceTrust.Trust(root);
            builds = new(folder => By(folder).Files);
            export = new(root, Path.Combine(state, "exports"));
            (imports, java, kotlin) = Window();
            stand.Read = _ => (kotlinHas, kotlinReads) = (File.ReadAllText(Path.Combine(kotlin.Session.KotlinModel.Folder, KotlinWorkspaceExport.FileName)), kotlinReads + 1);
        }

        private int windows;

        /// <summary>What a window has as it opens, by what the last one kept, if there was any: the builds, a Java server and what starts a Kotlin one.</summary>
        private (LinkedImports, LinkedJavaServerTests.Server, KotlinOfSession) Window()
        {
            LinkedImports made = Imports(builds, "held");
            made.Own.IsEqual = Equal(made.Own);
            made.Own.Ending = one => ending?.Invoke(one);
            made.Made += session =>
            {
                session.IsEqual = Equal(session);
                session.Ending = one => ending?.Invoke(one);
            };
            return (made, new(root), new(root, made.Own, stand.Install, new(Parent: Path.Combine(state, $"server{++windows}")) { Patience = TimeSpan.FromSeconds(1) }, made));
        }

        private async Task CloseAsync()
        {
            await java.DisposeAsync();
            if (kotlinClient is not null) await kotlinClient.DisposeAsync();
            kotlinClient = null;
            await kotlin.DisposeAsync();
            await imports.DisposeAsync();
        }

        /// <summary>How often the Java server was asked to read its projects after the last step.</summary>
        public int JavaAsked { get; private set; }

        /// <summary>Tells the Java server of the workspace as a window does, which may leave it alone: what it was given last is what one started now would be.</summary>
        private async Task GiveJavaAsync(WorkspaceHold held, WorkspaceHold other)
        {
            int before = java.Times;
            if (held.IsAlone) await java.Client.ReloadModelAsync(held.Owners[0].Snapshot, Cancel);
            else await java.Client.ReloadModelAsync(new JavaModels(held), Cancel);
            JavaAsked = java.Times - before;
            Dictionary<string, string> clean = ProjectionOf(other).Projects.ToDictionary(project => project.Name, project => System.Text.Json.JsonSerializer.Serialize(project, System.Text.Json.JsonSerializerOptions.Web));
            Assert.Equal(clean.Keys.Order(StringComparer.Ordinal), java.Names);
            foreach ((string name, string project) in clean) Assert.Equal(project, java.Project(name));
            Assert.Equal(held.IsAlone, !java.Client.HasLinked);
            Assert.Empty(java.Client.JavaImportProblems);
        }

        /// <summary>How often a Kotlin server read its file since the check before, a new one's first reading among them.</summary>
        public int KotlinAsked { get; private set; }

        /// <summary>The same with the Kotlin server, in whose place comes another where it may be given nothing more.</summary>
        private async Task GiveKotlinAsync(string clean)
        {
            if (kotlinClient is null || await kotlin.Session.ReloadKotlinAsync(kotlinClient, imports.Snapshot, Cancel).WaitAsync(Soon, Cancel))
            {
                if (kotlinClient is not null) await kotlinClient.DisposeAsync();
                kotlinClient = await kotlin.StartAsync(null, Cancel).WaitAsync(Soon, Cancel);
            }
            await Wait.UntilAsync(() => kotlin.Session.KotlinState is { IsWorking: false }, "the Kotlin server to have its model");
            (KotlinAsked, kotlinReads) = (kotlinReads, 0);
            Assert.Equal(clean, kotlinHas);
            KotlinModelState now = kotlin.Session.KotlinState!;
            Assert.Equal((now.Asked, false), (now.InForce, now.NeedsRestart));
            Assert.False(kotlin.Session.KotlinIsBehind(kotlinClient));
        }

        private static CancellationToken Cancel => TestContext.Current.CancellationToken;

        /// <summary>What a consumer put under the oracle hears of, and is held to after each step (<see cref="Checked"/>).</summary>
        public LinkedImports Held => imports;

        /// <summary>Run after each step with the hold there is and that of a window opened anew: a consumer's own check.</summary>
        public Func<WorkspaceHold, WorkspaceHold, Task>? Checked { get; init; }

        /// <summary>How often each owner was evaluated in the last step, the opened folder's first.</summary>
        public int[] Evaluated { get; private set; } = [0, 0, 0];

        /// <summary>Which owners had the very model after the last step that they had before it.</summary>
        public bool[] Kept { get; private set; } = [false, false, false];

        private Func<WorkspaceSnapshot, WorkspaceSnapshot, bool> Equal(WorkspaceImportSession session) => equal ?? session.IsEqual;

        private Mod New(string name, params string[] uses) => new(++made, name, name, [.. uses]);

        private Owner By(string folder) => owners.Single(owner => PathNames.Same(owner.Folder, folder));

        private LinkedImports Imports(IWorkspaceImporter importer, string name)
        {
            LinkedImports made = new(root, () => importer, Path.Combine(Directory.CreateDirectory(Path.Combine(state, name)).FullName, WorkspaceModelCache.FileName), Never);
            Follow(made.Own);
            made.Made = Follow;
            return made;

            // Heard after the imports themselves: what they show of an end stands by then.
            void Follow(WorkspaceImportSession session)
            {
                session.Started += _ => under.AddOrUpdate(made, 1, (_, now) => now + 1);
                session.Ended += _ => under.AddOrUpdate(made, 0, (_, now) => now - 1);
            }
        }

        /// <summary>How many imports are under way, of each window's.</summary>
        private readonly ConcurrentDictionary<LinkedImports, int> under = [];

        public async Task OpenAsync(bool several)
        {
            Assert.NotNull(await imports.OpenAsync(Cancel).WaitAsync(Soon, Cancel));
            owners[0].Take(owners[0].Files);
            if (several) foreach (Owner owner in owners[1..]) await LinkAsync(owner);
            await SettledAsync(imports);
            await CheckAsync();
        }

        private async Task LinkAsync(Owner owner)
        {
            Assert.Null((await imports.LinkAsync(owner.Folder, null, Cancel)).Refusal?.Reason);
            links.Add(owner);
            owner.IsLinked = true;
            owner.Take(owner.Files);
        }

        private static KeptLink Link(LinkedImports of, Owner owner) => of.Links.Single(link => PathNames.Same(link.Build!.Root, owner.Folder));

        private Task ReloadAsync(LinkedImports of, Owner owner) => owner == owners[0] ? of.ImportAsync(Cancel) : of.ReloadAsync(Link(of, owner), Cancel);

        /// <summary>Until each owner has a model or a reason for none, and nothing is imported: what a link is imported by begins a moment after it was asked for.</summary>
        private async Task SettledAsync(LinkedImports of)
        {
            await Wait.UntilAsync(() => links.Prepend(owners[0]).All(owner => Slice(of, owner)?.Health.State is not (null or SliceState.Untrusted)));
            await of.SettleAsync(Cancel).WaitAsync(Soon, Cancel);
            // That waits for none that has a model kept from before.
            await Wait.UntilAsync(() => under.GetValueOrDefault(of) == 0);
        }

        private static async Task EndAsync(Task import)
        {
            try
            {
                await import.WaitAsync(Soon, Cancel);
            }
            catch (Exception ended) when (ended is InvalidDataException or OperationCanceledException && !Cancel.IsCancellationRequested)
            {
                // As the step had it end.
            }
        }

        /// <summary>What a build outside the IDE leaves: a library, a generated source, none of those any more, or a class.</summary>
        private void Build(Owner owner, int pick)
        {
            string home = Path.Combine(owner.Folder, owner.Files.Modules[0].Name), generated = Path.Combine(home, "generated-sources", "annotations");
            string text = $"{++built}";
            switch (pick % 4)
            {
                case 0:
                    File.WriteAllText(Path.Combine(owner.Folder, "libs", "one.jar"), text);
                    break;
                case 1:
                    Directory.CreateDirectory(generated);
                    File.WriteAllText(Path.Combine(generated, "Made.java"), $"class Made {{ int of{text}; }}");
                    break;
                case 2:
                    if (Directory.Exists(generated)) Directory.Delete(generated, true);
                    break;
                default:
                    string classes = Path.Combine(home, owner.Files.Modules[0].Output);
                    Directory.CreateDirectory(classes);
                    File.WriteAllText(Path.Combine(classes, "Of.class"), text);
                    break;
            }
        }

        private int built;

        /// <summary>Does a step, and holds what there is then to a workspace made anew. One that cannot be done there does nothing.</summary>
        public async Task DoAsync(Step step)
        {
            Owner owner = owners[step.Owner % owners.Length];
            int[] before = [.. owners.Select(one => builds.Of(one.Folder))], more = [0, 0, 0];
            WorkspaceHold? held = imports.Hold();
            LinkedWorkspace view = imports.View;
            WorkspaceSnapshot?[] had = [.. owners.Select(Snapshot)];
            HashSet<Owner> anew = [];
            bool isHidden = owner == owners[1] && owners[0].Now!.HasA;
            void Expect(Owner of, int times = 1) => more[Array.IndexOf(owners, of)] += times;
            switch (step.Kind)
            {
                case "unlink" when owner != owners[0] && owner.IsLinked && !isHidden:
                    Assert.Null(await imports.UnlinkAsync(Link(imports, owner), Cancel).WaitAsync(Soon, Cancel));
                    links.Remove(owner);
                    owner.IsLinked = false;
                    owner.Forget();
                    break;
                case "link" or "unlink" when owner != owners[0] && !owner.IsLinked && !isHidden:
                    await LinkAsync(owner);
                    anew.Add(owner);
                    Expect(owner);
                    break;
                case "trust" when !owners[0].Now!.HasA && (owner == owners[0] || owner.IsLinked):
                    await imports.WhenWrittenAsync().WaitAsync(Soon, Cancel);
                    Owner[] lost = owner == owners[0] ? [owner, .. links] : [owner];
                    if (owner == owners[0]) WorkspaceTrust.TakeBack(root);
                    else WorkspaceTrust.Decline(owner.Folder);
                    await Wait.UntilAsync(() => lost.All(one => Slice(imports, one)?.Health.State == SliceState.Untrusted));
                    Assert.All(lost, one => Assert.Null(Snapshot(one)));
                    Assert.Equal(owners.Where(one => one.Now is not null && !lost.Contains(one)).Select(one => one.Folder), Shown(imports.Hold()), PathNames.Comparer);
                    WorkspaceTrust.Trust(owner.Folder);
                    if (owner == owners[0]) await EndAsync(imports.ImportAsync(Cancel));
                    foreach (Owner one in lost)
                    {
                        // The opened folder's session is the same one, and is asked for an import. A link's is another, which opens as one of a new window does.
                        anew.Add(one);
                        if (one != owners[0] && IsWhole(one)) continue;
                        one.Take(one.Files);
                        Expect(one);
                    }
                    break;
                // An odd one finds a build file written while no window was open.
                case "reopen" when !owners[0].Now!.HasA:
                    await imports.WhenWrittenAsync().WaitAsync(Soon, Cancel);
                    await CloseAsync();
                    if (step.Pick % 2 == 1 && (owner == owners[0] || owner.IsLinked))
                    {
                        File.WriteAllText(Path.Combine(owner.Folder, "pom.xml"), $"<project><!-- closed {++built} --></project>");
                        (owner.Files, owner.IsWritten) = (Changed(owner.Files, "option", step.Pick), true);
                    }
                    (imports, java, kotlin) = Window();
                    Assert.NotNull(await imports.OpenAsync(Cancel).WaitAsync(Soon, Cancel));
                    foreach (Owner one in links.Prepend(owners[0]))
                    {
                        anew.Add(one);
                        if (IsWhole(one)) continue;
                        one.Take(one.Files);
                        Expect(one);
                    }
                    break;
                case "reopen":
                    break;
                case var _ when owner != owners[0] && !owner.IsLinked:
                    break;
                case "cancel" when !isHidden:
                    // The files stay changed: the next import has it.
                    owner.Files = Changed(owner.Files, "add", step.Pick);
                    await HoldAsync(owner, async (import, asked) =>
                    {
                        Task cancelling = imports.CancelAsync(owner == owners[0] ? null : Link(imports, owner).Build!.Key, "stopped");
                        await Wait.UntilAsync(() => asked.Stopped.IsCancellationRequested);
                        // An answer that comes all the same is for nobody.
                        if (step.Pick % 2 == 0) asked.Answer(Candidate(asked, owner.Files));
                        else asked.Fail(new OperationCanceledException(asked.Stopped));
                        await cancelling.WaitAsync(Soon, Cancel);
                        await EndAsync(import);
                    });
                    Expect(owner);
                    break;
                case "late" when !isHidden:
                    await LateAsync(owner, step.Pick);
                    Expect(owner, 2);
                    break;
                case "fail" when !isHidden:
                    builds.Failure = $"no {step.Pick}";
                    await EndAsync(ReloadAsync(imports, owner));
                    builds.Failure = null;
                    owner.Failure = $"no {step.Pick}";
                    Expect(owner);
                    break;
                case "cancel" or "late" or "fail" or "link" or "unlink" or "trust":
                    break;
                case "claim" when !owners[1].IsLinked:
                    break;
                default:
                    if (step.Kind == "touch") File.AppendAllText(Path.Combine(owner.Folder, "pom.xml"), "\n");
                    if (step.Kind == "burst") for (int at = 0; at < 5; at++) File.WriteAllText(Path.Combine(owner.Folder, "pom.xml"), $"<project><!-- {step.Pick} {at} --></project>");
                    if (step.Kind == "disk") Build(owner, step.Pick);
                    if (step.Kind is "touch" or "burst") owner.IsWritten = true;
                    Owner of = step.Kind == "claim" ? owners[0] : owner;
                    of.Files = Changed(of.Files, step.Kind, step.Pick);
                    await EndAsync(ReloadAsync(imports, of));
                    if (of == owner && isHidden)
                    {
                        owner.IsAwaited = true;
                        break;
                    }
                    of.Take(of.Files);
                    Expect(of);
                    if (of == owners[0] && !of.Now!.HasA && owners[1].IsAwaited)
                    {
                        owners[1].IsAwaited = false;
                        owners[1].Take(owners[1].Files);
                        Expect(owners[1]);
                    }
                    break;
            }
            int[] wanted = [.. before.Zip(more, (one, other) => one + other)];
            try
            {
                await Wait.UntilAsync(() => owners.Select((one, at) => builds.Of(one.Folder) >= wanted[at]).All(has => has));
            }
            catch (Exception never) when (never is not OperationCanceledException)
            {
                // The counts below say which.
            }
            await SettledAsync(imports);
            Evaluated = [.. owners.Select((one, at) => builds.Of(one.Folder) - before[at])];
            Assert.True(more.SequenceEqual(Evaluated), $"evaluated {string.Join('/', Evaluated)} times, not {string.Join('/', more)}");
            await CheckAsync();
            for (int at = 0; at < owners.Length; at++)
            {
                WorkspaceSnapshot? has = Snapshot(owners[at]);
                Kept[at] = has is not null && ReferenceEquals(had[at], has);
                if (had[at] is not { } older || has is null) continue;
                bool isSame = Deep.Of(older) == Deep.Of(has);
                Assert.True(anew.Contains(owners[at]) ? !Kept[at] : Kept[at] == isSame, $"{owners[at].Folder} {(Kept[at] ? "kept" : "lost")} its model, which is {(isSame ? "the same" : "another")}");
                Changes.Hold(older, has);
                if (anew.Contains(owners[at])) continue;
                // Which import a model was first good in stays with it.
                (long? was, long? isNow) = (At(view, owners[at])?.Health.LastSuccess, Slice(imports, owners[at])?.Health.LastSuccess);
                if (Kept[at] && was is not null) Assert.Equal(was, isNow);
            }
            if (held is not null && imports.Hold() is { } next)
            {
                foreach (HeldOwner one in held.Owners)
                    if (next.Owners.FirstOrDefault(other => ReferenceEquals(other.Session, one.Session)) is { } other && !anew.Contains(By(one.Snapshot.Root)))
                        Assert.Equal((ReferenceEquals(one.Snapshot, other.Snapshot), !ReferenceEquals(one.Snapshot, other.Snapshot)), (one.Hold.IsSame(other.Hold), one.Hold.IsReplaced));
            }
        }

        /// <summary>Whether what is kept of an owner is opened with no evaluation, whatever became of the imports after it: it is whole, and of the files there are.</summary>
        private static bool IsWhole(Owner owner)
        {
            owner.Failure = null;
            return !owner.IsWritten && !owner.Now!.Modules.Any(module => module.IsBroken);
        }

        private async Task HoldAsync(Owner owner, Func<Task, Asked, Task> then)
        {
            Channel<Asked> channel = Channel.CreateUnbounded<Asked>();
            builds.Held = channel;
            Task import = ReloadAsync(imports, owner);
            Asked asked = await channel.Reader.ReadAsync(Cancel).AsTask().WaitAsync(Soon, Cancel);
            builds.Held = null;
            await then(import, asked);
        }

        /// <summary>Two imports, of which the one begun first is heard of last: superseded while it is evaluated, or accepted and told of only after the newer one.</summary>
        private async Task LateAsync(Owner owner, int pick)
        {
            Said older = Changed(owner.Files, "option", pick), newer = pick % 4 < 2 ? Changed(older, "add", pick) : older;
            if (pick % 2 == 0)
            {
                await HoldAsync(owner, async (import, asked) =>
                {
                    owner.Files = newer;
                    Task second = ReloadAsync(imports, owner);
                    await Wait.UntilAsync(() => asked.Stopped.IsCancellationRequested);
                    asked.Answer(Candidate(asked, older));
                    await EndAsync(second);
                    await EndAsync(import);
                });
                owner.Take(newer);
                return;
            }
            using ManualResetEventSlim late = new(), tell = new();
            int ended = 0;
            ending = _ =>
            {
                if (Interlocked.Increment(ref ended) != 1) return;
                late.Set();
                tell.Wait(Soon);
            };
            try
            {
                owner.Files = older;
                Task first = Task.Run(() => ReloadAsync(imports, owner), Cancel);
                await Wait.UntilAsync(() => late.IsSet);
                owner.Files = newer;
                Task second = ReloadAsync(imports, owner);
                await EndAsync(second);
                tell.Set();
                await EndAsync(first);
            }
            finally
            {
                tell.Set();
                ending = null;
            }
            owner.Take(older);
            owner.Take(newer);
        }

        private Said Changed(Said said, string kind, int pick)
        {
            ImmutableArray<Mod> modules = said.Modules;
            int at = pick % modules.Length, way = pick / modules.Length;
            Multi shared = new(["jvm", "js"]), android = new(["android"], Variant: "debug");
            Mod module = modules[at];
            Said With(Mod other) => said with { Modules = modules.SetItem(at, other) };
            switch (kind)
            {
                case "add":
                    return said with { Modules = modules.Insert(at, New($"m{made + 1}", "mod:" + modules.MinBy(one => one.Id)!.Name, $"lib:{pick}")) };
                case "remove" when modules.Length > 1:
                    return said with { Modules = [.. modules.RemoveAt(at).Select(one => one with { Uses = one.Uses.Remove("mod:" + module.Name) })] };
                case "reorder" when modules.Length > 1:
                    return said with { Modules = modules.RemoveAt(at).Insert((at + 1) % modules.Length, module) };
                case "rename":
                    string name = $"r{++made}";
                    return said with { Modules = [.. modules.Select(one => one == module ? one with { Name = name, Label = name } : one with { Uses = [.. one.Uses.Select(use => use == "mod:" + module.Name ? "mod:" + name : use)] })] };
                case "dependency":
                    return With(module with { Uses = module.Uses.Insert(pick % (module.Uses.Length + 1), $"lib:x{++made}") });
                case "undepend" when module.Uses.Length > 0:
                    return With(module with { Uses = module.Uses.RemoveAt(pick % module.Uses.Length) });
                case "swap":
                    // The first module there is, from the one picked on, that has two to swap.
                    int from = Enumerable.Range(at, modules.Length).Select(one => one % modules.Length).FirstOrDefault(one => modules[one].Uses.Length > 1, -1);
                    return from < 0 ? said : said with { Modules = modules.SetItem(from, modules[from] with { Uses = [.. modules[from].Uses[1..], modules[from].Uses[0]] }) };
                case "option":
                    return With(module with { Release = module.Release == 17 ? 21 : 17 });
                case "root":
                    return With(module with { Root = module.Root == "src" ? "src2" : "src" });
                case "output":
                    return With(module with { Output = module.Output == "classes" ? "out" : "classes" });
                case "label":
                    return With(module with { Label = $"{module.Name} {++made}" });
                case "platforms":
                    return With(module with { Multi = module.Multi is not null ? null : way % 2 == 0 ? shared : android });
                // Each of these gives a module what it is of first, where it has none.
                case "target" when module.Multi is { Variant: null } multi:
                    string? more = way % 3 == 0 || multi.Targets.Length == 1 ? new[] { "wasmJs", "linuxX64", "js", "jvm" }.Except(multi.Targets).FirstOrDefault() : null;
                    return With(module with { Multi = multi with { Targets = more is not null ? multi.Targets.Add(more) : way % 3 == 1 ? [.. multi.Targets.Reverse()] : multi.Targets.RemoveAt(0) } });
                case "set" when module.Multi is { } multi:
                    return With(module with { Multi = way % 2 == 0 ? multi with { HasMiddle = !multi.HasMiddle } : multi with { Root = multi.Root == "" ? "2" : "" } });
                case "compile" when module.Multi is { } multi:
                    return With(module with { Multi = multi with { Release = multi.Release == 17 ? 21 : 17 } });
                case "variant" when module.Multi is { Variant: { } variant } multi:
                    return With(module with { Multi = multi with { Variant = variant == "debug" ? "release" : "debug" } });
                case "target" or "set" or "compile":
                    return With(module with { Multi = shared });
                case "variant":
                    return With(module with { Multi = android });
                case "break":
                    return With(module with { IsBroken = true });
                case "repair":
                    return said with { Modules = [.. modules.Select(one => one with { IsBroken = false })] };
                case "claim":
                    return said with { HasA = !said.HasA };
                default:
                    return said;
            }
        }

        private static WorkspaceSlice? At(LinkedWorkspace view, Owner owner) => view.Slices.SingleOrDefault(slice => PathNames.Same(slice.Root, owner.Folder));

        private static WorkspaceSlice? Slice(LinkedImports of, Owner owner) => At(of.View, owner);

        private WorkspaceSnapshot? Snapshot(Owner owner) => Slice(imports, owner)?.Snapshot;

        private static IEnumerable<string> Shown(WorkspaceHold? hold) => hold?.Owners.Select(owner => owner.Snapshot.Root) ?? [];

        /// <summary>A window opened anew on what was imported last: each owner's model by a session of its own, in the order they were linked.</summary>
        private async Task<LinkedImports> CleanAsync()
        {
            Dictionary<string, Said> says = new(PathNames.Comparer);
            Builds fresh = new(folder => says[folder]) { KeepsNothing = true };
            LinkedImports clean = Imports(fresh, $"clean{++cleans}");
            try
            {
                Owner own = owners[0];
                // The opened folder's build has no link's folder until the links are there.
                bool isLater = own.Before is not null || own.Now!.HasA;
                says[own.Folder] = (own.Before ?? own.Now!) with { HasA = false };
                Assert.NotNull(await clean.OpenAsync(Cancel).WaitAsync(Soon, Cancel));
                foreach (Owner link in links)
                {
                    says[link.Folder] = link.Before ?? link.Now!;
                    Assert.Null((await clean.LinkAsync(link.Folder, null, Cancel)).Refusal?.Reason);
                    await Wait.UntilAsync(() => Slice(clean, link) is not null);
                    if (link.Before is not null) await AgainAsync(link, link.Now!);
                }
                if (isLater) await AgainAsync(own, own.Now!);
                foreach (Owner owner in new[] { own }.Concat(links).Where(owner => owner.Failure is not null))
                {
                    fresh.Failure = owner.Failure;
                    await EndAsync(ReloadAsync(clean, owner));
                    fresh.Failure = null;
                }
                await SettledAsync(clean);
                return clean;
            }
            catch
            {
                await clean.DisposeAsync();
                throw;
            }

            async Task AgainAsync(Owner owner, Said said)
            {
                says[owner.Folder] = said;
                await EndAsync(ReloadAsync(clean, owner));
            }
        }

        /// <summary>Holds what the window has to one opened anew: models, health, who is shown, and what each server is given.</summary>
        private async Task CheckAsync()
        {
            await using LinkedImports clean = await CleanAsync();
            Assert.Equal(clean.View.Slices.Select(Health), imports.View.Slices.Select(Health));
            Assert.Equal(1 + links.Count, imports.View.Slices.Count);
            foreach ((WorkspaceSlice now, WorkspaceSlice anew) in imports.View.Slices.Zip(clean.View.Slices))
            {
                Assert.Equal(anew.Snapshot is null, now.Snapshot is null);
                if (now.Snapshot is null) continue;
                Assert.NotSame(anew.Snapshot, now.Snapshot);
                Deep.Same(anew.Snapshot!, now.Snapshot);
                Assert.True(WorkspaceChanges.Between(anew.Snapshot, now.Snapshot).IsNone, "the change set tells of a change where there is none");
                EffectiveContexts.Same(EffectiveContexts.Of(anew.Snapshot!), EffectiveContexts.Of(now.Snapshot));
            }
            WorkspaceHold held = imports.Hold()!, other = clean.Hold()!;
            Assert.Equal(Shown(other), Shown(held), PathNames.Comparer);
            Assert.Equal(other.Owners.Select(owner => owner.Name), held.Owners.Select(owner => owner.Name));
            using KotlinWorkspaceExport beside = new(root, Path.Combine(state, $"exports{cleans}"));
            // Each looks at the disk for itself, and none at what another makes: at once.
            Task<string> java = Task.Run(() => JavaOf(held), Cancel), javaAnew = Task.Run(() => JavaOf(other), Cancel), kotlin = Task.Run(() => KotlinOf(export, held), Cancel), kotlinAnew = Task.Run(() => KotlinOf(beside, other), Cancel);
            await Task.WhenAll(java, javaAnew, kotlin, kotlinAnew);
            Given given = new(await java, await kotlin);
            Assert.True(await javaAnew == given.Java, "the Java server's projects differ from those made anew");
            Assert.True(await kotlinAnew == given.Kotlin, "the Kotlin server's workspace differs from one made anew");
            Last = given;
            await GiveJavaAsync(held, other);
            await GiveKotlinAsync(given.Kotlin);
            CheckTree(held, other);
            if (Checked is not null) await Checked(held, other);
        }

        private IReadOnlyList<WorkspaceSnapshot?>? markedOf;
        private ExplorerMarks marks = ExplorerMarks.None;

        /// <summary>Whether the project tree's marks were made anew for the last step.</summary>
        public bool IsMarked { get; private set; }

        /// <summary>The project tree's marks, made again only where a model has other ones, are those made of the new window's models.</summary>
        private void CheckTree(WorkspaceHold held, WorkspaceHold other)
        {
            IReadOnlyList<WorkspaceSnapshot?> now = ModelsOf(held), anew = ModelsOf(other);
            IsMarked = markedOf is null || !ExplorerMarks.IsSame(markedOf, now);
            if (IsMarked) marks = ExplorerMarks.Of(now[0], [.. now.Skip(1).OfType<WorkspaceSnapshot>()], Cancel);
            markedOf = now;
            ExplorerMarks clean = ExplorerMarks.Of(anew[0], [.. anew.Skip(1).OfType<WorkspaceSnapshot>()], Cancel);
            Assert.NotEmpty(clean.Folders);
            Assert.Equal(clean.Folders.OrderBy(one => one.Key, StringComparer.Ordinal), marks.Folders.OrderBy(one => one.Key, StringComparer.Ordinal));
            Assert.Equal(clean.Output.Order(StringComparer.Ordinal), marks.Output.Order(StringComparer.Ordinal));
            foreach (string folder in anew.OfType<WorkspaceSnapshot>().SelectMany(one => one.Modules).SelectMany(module => module.SourceSets.SelectMany(set => set.Outputs).Append(module.Root)))
                Assert.Equal(clean.IsOutput(folder), marks.IsOutput(folder));
        }

        private WorkspaceSnapshot?[] ModelsOf(WorkspaceHold hold)
        {
            WorkspaceSnapshot[] all = [.. hold.Owners.Select(owner => owner.Snapshot)];
            return [all.FirstOrDefault(one => PathNames.Same(one.Root, owners[0].Folder)), .. all.Where(one => !PathNames.Same(one.Root, owners[0].Folder))];
        }

        /// <summary>What the servers are given of the workspace as the last step left it.</summary>
        public Given? Last { get; private set; }

        private static (string, SliceState, string?, bool) Health(WorkspaceSlice slice) => (slice.Root, slice.Health.State, slice.Health.Reason, slice.Health.LastSuccess is null);

        private static string JavaOf(WorkspaceHold hold)
        {
            JdtProjection made = ProjectionOf(hold);
            Assert.NotEmpty(made.Projects);
            return System.Text.Json.JsonSerializer.Serialize(made);
        }

        private static JdtProjection ProjectionOf(WorkspaceHold hold) =>
            JdtWorkspaceModels.Of([.. hold.Owners.Select(owner => new JdtOwner(owner.Snapshot.Queries.Observing(JvmObserved.Read(owner.Snapshot)), owner.Name))]);

        private static async Task<string> KotlinOf(KotlinWorkspaceExport export, WorkspaceHold hold)
        {
            KotlinWritten written = await export.WriteAsync(hold, cancel: Cancel);
            Assert.True(written.Written, written.Why);
            return await File.ReadAllTextAsync(export.File, Cancel);
        }


        public async ValueTask DisposeAsync()
        {
            await CloseAsync();
            export.Dispose();
            foreach (Owner owner in owners) WorkspaceTrust.TakeBack(owner.Folder);
            TestFolders.Delete(root);
            TestFolders.Delete(state);
        }
    }

    /// <summary>The two servers' files.</summary>
    private sealed record Given(string Java, string Kotlin);
}
