using System.Collections.Concurrent;
using System.Text.Json;
using Passenger.Core;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>What the Java server of a folder with linked builds is given, and when: all builds' projects together, again as a build comes, goes or is another, and never what does
/// not stand any more. The server here takes the model and says what a real one would of it; <c>LinkedJavaServerTests.Real.cs</c> asks a real one.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed partial class LinkedJavaServerTests : IAsyncDisposable
{
    private readonly string root = PathNames.Canonical(TestFolders.Create("linked-java-server-")), state = TestFolders.Create("linked-java-state-");
    private readonly Builds builds = new();
    private LinkedImports? imports;

    public LinkedJavaServerTests() => WorkspaceTrust.Trust(root);

    public async ValueTask DisposeAsync()
    {
        if (imports is not null) await imports.DisposeAsync();
        WorkspaceTrust.TakeBack(root);
        TestFolders.Delete(root);
        TestFolders.Delete(state);
    }

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private string In(params string[] parts) => Path.GetFullPath(Path.Combine([root, .. parts.Where(part => part != ".")]));

    /// <summary>A module of one set of a build: its level, and what it is compiled with.</summary>
    private sealed record Made(string Name, int Level = 17, string[]? Uses = null, JvmToolchain? On = null)
    {
        /// <summary>Whether it has a folder of Kotlin sources too.</summary>
        public bool Kotlin { get; init; }

        /// <summary>What it is called, where that is not the name its folder has.</summary>
        public string? Label { get; init; }
    }

    /// <summary>The builds' answers, by folder: made by hand, no tool runs.</summary>
    private sealed class Builds : IWorkspaceImporter
    {
        public static readonly JvmToolchain Jdk = new(JdkEnvironment.Current.FindTooling().Home, 21, null);

        public ConcurrentDictionary<string, Made[]> Modules { get; } = new(PathNames.Comparer);

        /// <summary>The further builds a build says it has.</summary>
        public ConcurrentDictionary<string, string> Further { get; } = new(PathNames.Comparer);

        public string? Failing { get; set; }

        public Task<WorkspaceCandidate> EvaluateAsync(string workspaceRoot, long generation, CancellationToken cancellationToken)
        {
            string folder = LinkAdmission.Folder(workspaceRoot);
            FileInfo input = new(Path.Combine(folder, "pom.xml"));
            if (!input.Exists || Failing is { } failing && PathNames.Same(failing, folder)) throw new ProjectHostFailed("The project could not be read.");
            Made[] made = Modules[folder];
            HostJvm java = new(Jdk.Home!, "21", 21, null);
            HostWorkspaceResult result = new(generation, folder, "maven", input.FullName, null,
                [new(":", folder), .. Further.TryGetValue(folder, out string? further) ? new[] { new HostBuild(":further", further) } : []],
                [.. made.Select(module => new HostBuildTarget(module.Name, ":", module.Name + "/pom.xml", module.Name, Path.Combine(folder, module.Name), null, null, null,
                    [new(module.Name + ":main", "main", "main", false, [new(Path.Combine(folder, module.Name, "src"), "java", false)], null, null, null)], [], [], null, null, null))],
                [new(input.FullName, new DateTimeOffset(input.LastWriteTimeUtc).ToUnixTimeMilliseconds(), input.Length)], null);
            WorkspaceSnapshot snapshot = HostModel.ToSnapshot(result, java);
            snapshot = snapshot with { Modules = [.. snapshot.Modules.Zip(made, By)] };
            return Task.FromResult(new WorkspaceCandidate(snapshot, new(result, java, string.Empty, [])));
        }

        private static JvmModule By(JvmModule module, Made made)
        {
            JvmClasspathEntry[] uses = [.. (made.Uses ?? []).Select(use => new JvmClasspathEntry(use, "g:core:1", null))];
            JvmSourceSet set = module.SourceSets[0] with
            {
                Outputs = [Path.Combine(module.Root, "target", "classes")], CompileClasspath = uses, RuntimeClasspath = uses, Compiler = new JvmCompilerSettings { Release = made.Level },
            };
            if (made.Kotlin) set = set with { Roots = [.. set.Roots, new JvmSourceRoot(Path.Combine(module.Root, "kotlin"), JvmSourceKind.MainKotlin)] };
            return new(module.Id, made.Label ?? module.Name, module.Root, [.. set.Roots], new JvmClasspath([], [], []), made.On ?? Jdk, made.On ?? Jdk, made.On ?? Jdk, [], []) { Key = module.Key, SourceSets = [set] };
        }
    }

    private string Write(string path, string text)
    {
        string full = In(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
        return full;
    }

    /// <summary>A build in a folder with these modules, each with a class.</summary>
    private void Build(string folder, params Made[] modules)
    {
        Write(Path.Combine(folder, "pom.xml"), "<project/>");
        Answer(folder, modules);
    }

    /// <summary>What a build is read as from now on, its files left alone: a build file written wakes the watcher, which imports it once more than a test asks for.</summary>
    private void Answer(string folder, params Made[] modules)
    {
        builds.Modules[In(folder)] = modules;
        foreach (Made module in modules) Write(Path.Combine(folder, module.Name, "src", "p", "Of.java"), "package p;\n\npublic class Of { }\n");
    }

    private async Task<LinkedImports> OpenAsync(params string[] links)
    {
        imports = new(root, () => builds, Path.Combine(state, WorkspaceModelCache.FileName), TimeSpan.FromMilliseconds(1));
        // One with no build of its own is refused by the importer, and keeps its links.
        if (File.Exists(In("pom.xml"))) await imports.OpenAsync(Cancel);
        else await Assert.ThrowsAsync<ProjectHostFailed>(() => imports.OpenAsync(Cancel));
        foreach (string link in links) await LinkAsync(link);
        return imports;
    }

    private async Task LinkAsync(string link)
    {
        Assert.Null((await imports!.LinkAsync(In(link), null, Cancel)).Refusal?.Reason);
        await Wait.UntilAsync(() => Slice(link)?.Snapshot is not null, link + " to be read");
    }

    private WorkspaceSlice? Slice(string folder) => imports!.View.Slices.SingleOrDefault(slice => PathNames.Same(slice.Root, In(folder)));

    private KeptLink Kept(string folder) => imports!.Links.Single(link => PathNames.Same(link.Build!.Root, In(folder)));

    private JavaModels Models => imports!.JavaModels ?? throw new InvalidOperationException("There is no model of several builds.");

    /// <summary>A server that takes each model as a real one would: what it made, changed and removed is by what it had.</summary>
    internal sealed class Server : IAsyncDisposable
    {
        private readonly string state = TestFolders.Create("linked-java-lsp-");
        private Dictionary<string, string> projects = new(StringComparer.OrdinalIgnoreCase);

        public Server(string root)
        {
            Transport = new() { Responder = (method, message, _) => Task.FromResult(method == "workspace/executeCommand" ? Taken(message.GetProperty("params")) : null) };
            Client = JvmLanguageClient.Attach(Transport, "java", root, state: state);
        }

        public InMemoryLanguageTransport Transport { get; }

        public JvmLanguageClient Client { get; }

        /// <summary>How many models it took.</summary>
        public int Times { get; private set; }

        /// <summary>Done as it is asked to take a model, before it reads that.</summary>
        public Action? Taking { get; set; }

        /// <summary>Whether it takes none.</summary>
        public bool Refuses { get; set; }

        /// <summary>Whether a model that was made ready and not given lies beside the one given.</summary>
        public bool HasStaged => Directory.EnumerateFiles(state, "*.tmp", SearchOption.AllDirectories).Any();

        /// <summary>Whether a model was put where it reads it.</summary>
        public bool HasModel => Directory.EnumerateFiles(state, "wayfarer-model.json", SearchOption.AllDirectories).Any();

        /// <summary>A project that it has a problem with.</summary>
        public string? Wrong { get; set; }

        /// <summary>A project that its answer says nothing of.</summary>
        public string? Omits { get; set; }

        /// <summary>A project that it leaves as it was.</summary>
        public string? Keeps { get; set; }

        /// <summary>A project as it was last given.</summary>
        public string Project(string name) => projects[name];

        public string[] Names => [.. projects.Keys.Order(StringComparer.Ordinal)];

        /// <summary>What came of the last model: made, changed (those made among them, as JDT LS counts) and removed.</summary>
        public (int, int, int) Came => (Client.ModelApplied!.Created, Client.ModelApplied.Changed, Client.ModelApplied.Removed);

        private JsonElement? Taken(JsonElement asked)
        {
            if (asked.GetProperty("command").GetString() != "wayfarer.applyWorkspaceModel") return null;
            Taking?.Invoke();
            if (Refuses) return JsonSerializer.SerializeToElement<object?>(null);
            using JsonDocument model = JsonDocument.Parse(File.ReadAllText(asked.GetProperty("arguments")[0].GetString()!));
            Dictionary<string, string> now = model.RootElement.GetProperty("projects").EnumerateArray().ToDictionary(project => project.GetProperty("name").GetString()!, project => project.GetRawText(), StringComparer.OrdinalIgnoreCase);
            JavaModelApplied applied = new(model.RootElement.GetProperty("revision").GetInt64(), "25", now.Keys.Count(name => !projects.ContainsKey(name)),
                now.Count(project => projects.GetValueOrDefault(project.Key) != project.Value), projects.Keys.Count(name => !now.ContainsKey(name)), 1,
                [.. now.Keys.Where(name => name != Omits).Select(name => new JavaProjectState(name, null, null, 1, 0, name == Wrong ? ["It is wrong."] : [], name == Keeps))]);
            projects = now;
            Times++;
            return JsonSerializer.SerializeToElement(applied, JsonSerializerOptions.Web);
        }

        public async ValueTask DisposeAsync()
        {
            await Client.DisposeAsync();
            Forget();
        }

        /// <summary>Deletes what it kept, where another let the client go.</summary>
        public void Forget() => TestFolders.Delete(state);
    }

    [Fact]
    public async Task TheServerHasTheProjectsOfAllBuildsAndOfThoseLeftAsOneGoes()
    {
        Build(".", new Made("core"));
        Build("server", new Made("core", 11));
        await OpenAsync();
        Assert.Null(imports!.JavaModels);
        await using Server server = new(root);
        await server.Client.ReloadModelAsync(imports.Snapshot!, Cancel);
        Assert.Equal(["core.main"], server.Names);

        await LinkAsync("server");
        JavaModels both = Models;
        Assert.False(server.Client.Has(both));
        await server.Client.ReloadModelAsync(both, Cancel);
        Assert.Equal(["core.main", "core.main@server"], server.Names);
        Assert.Equal((1, 1, 0), server.Came);
        Assert.True(server.Client.Has(both));

        Assert.Null(await imports.UnlinkAsync(Kept("server"), Cancel));
        Assert.Null(imports.JavaModels);
        await server.Client.ReloadModelAsync(imports.Snapshot!, Cancel);
        Assert.Equal(["core.main"], server.Names);
        Assert.Equal((0, 0, 1), server.Came);
        Assert.False(server.Client.Has(both));
    }

    [Fact]
    public async Task AFolderWithNoBuildOfItsOwnHasItsLinksProjects()
    {
        Build("server", new Made("core"));
        Build("tools", new Made("core"));
        await OpenAsync("server", "tools");
        Assert.Null(imports!.Snapshot);
        await using Server server = new(root);
        await server.Client.ReloadModelAsync(Models, Cancel);
        Assert.Equal(["core.main@server", "core.main@tools"], server.Names);
        Assert.Null(await imports.UnlinkAsync(Kept("server"), Cancel));
        await server.Client.ReloadModelAsync(Models, Cancel);
        Assert.Equal(["core.main@tools"], server.Names);
        Assert.Equal((0, 0, 1), server.Came);
    }

    /// <summary>A build read again in vain is as it was, and one that is another by now changes nothing of the others.</summary>
    [Fact]
    public async Task OnlyAnotherModelIsGivenAgain()
    {
        Build(".", new Made("core"));
        Build("server", new Made("core"));
        await OpenAsync("server");
        await using Server server = new(root);
        await server.Client.ReloadModelAsync(Models, Cancel);
        Assert.Equal(1, server.Times);

        builds.Failing = In("server");
        await imports!.ReloadAsync(Kept("server"), Cancel);
        await Wait.UntilAsync(() => Slice("server")!.Health.State != SliceState.Current, "the reload to have failed");
        await server.Client.ReloadModelAsync(Models, Cancel);
        Assert.Equal((1, 2), (server.Times, server.Names.Length));

        builds.Failing = null;
        Answer("server", new Made("core", 21), new Made("more"));
        WorkspaceSnapshot before = Slice("server")!.Snapshot!;
        await imports.ReloadAsync(Kept("server"), Cancel);
        await Wait.UntilAsync(() => !ReferenceEquals(Slice("server")!.Snapshot, before), "the reload");
        await server.Client.ReloadModelAsync(Models, Cancel);
        await server.Client.ReloadModelAsync(Models, Cancel);
        Assert.Equal(2, server.Times);
        Assert.Equal(["core.main", "core.main@server", "more.main@server"], server.Names);
        Assert.Equal((1, 2, 0), server.Came);
    }

    /// <summary>A link that a build of another's comes to be in is left out, and only that one.</summary>
    [Fact]
    public async Task ALinkInConflictHasNoProjects()
    {
        foreach (string folder in new[] { ".", "server", "tools" }) Build(folder, new Made("core"));
        await OpenAsync("server", "tools");
        await using Server server = new(root);
        await server.Client.ReloadModelAsync(Models, Cancel);
        Assert.Equal(["core.main", "core.main@server", "core.main@tools"], server.Names);
        builds.Further[In("server")] = builds.Further[In("tools")] = In("shared");
        await imports!.ReloadAsync(Kept("server"), Cancel);
        await imports.ReloadAsync(Kept("tools"), Cancel);
        await Wait.UntilAsync(() => Slice("tools")?.Snapshot is null, "the conflict");
        await server.Client.ReloadModelAsync(Models, Cancel);
        Assert.Equal(["core.main", "core.main@server"], server.Names);
        Assert.Equal((0, 0, 1), server.Came);
    }

    /// <summary>What was made of models that were replaced meanwhile is not given: what replaced them is. Where nothing newer came, it is given.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ModelsReplacedAsTheyWereMadeReadyAreNotGiven(bool replaced)
    {
        Build(".", new Made("core"));
        Build("server", new Made("core"));
        await OpenAsync("server");
        JavaModels first = Models;
        await using Server server = new(root);
        int asked = 0;
        server.Client.Giving = () =>
        {
            if (++asked > 1 || !replaced) return;
            Build("server", new Made("other"));
            imports!.ReloadAsync(Kept("server"), Cancel).GetAwaiter().GetResult();
            Wait.UntilAsync(() => Slice("server")!.Snapshot!.Modules[0].Name == "other", "the reload").GetAwaiter().GetResult();
        };
        await server.Client.ReloadModelAsync(first, Cancel);
        Assert.Equal((replaced ? 2 : 1, 1), (asked, server.Times));
        Assert.Equal(["core.main", replaced ? "other.main@server" : "core.main@server"], server.Names);
        Assert.Equal(!replaced, server.Client.Has(first));
        Assert.True(server.Client.Has(Models));
        // The older come last is passed over.
        await server.Client.ReloadModelAsync(first, Cancel);
        Assert.Equal(1, server.Times);
    }

    /// <summary>A build that goes as the server is about to be asked, or as it reads the model, has no project in the end, though nobody comes with the next models; and what is still held of it
    /// before the asking is not asked for.</summary>
    [Theory]
    [InlineData("asked", false)]
    [InlineData("asked", true)]
    [InlineData("read", false)]
    [InlineData("read", true)]
    public async Task ABuildThatWentAsItsModelWasTakenIsNotTheServers(string when, bool goes)
    {
        foreach (string folder in new[] { ".", "server", "tools" }) Build(folder, new Made("core"));
        await OpenAsync("server", "tools");
        await using Server server = new(root);
        bool isDone = false;
        void Go()
        {
            if (isDone) return;
            isDone = true;
            if (!goes) return;
            WorkspaceTrust.Decline(In("server"));
            Wait.UntilAsync(() => Models.Snapshots.Count == 2, "the link to go").GetAwaiter().GetResult();
        }
        if (when == "asked") server.Client.Asking = Go;
        else server.Taking = Go;
        try
        {
            await server.Client.ReloadModelAsync(Models, Cancel);
            Assert.True(isDone);
            Assert.Equal(goes ? ["core.main", "core.main@tools"] : ["core.main", "core.main@server", "core.main@tools"], server.Names);
            Assert.Equal(goes && when == "read" ? 2 : 1, server.Times);
            Assert.True(server.Client.Has(Models));
        }
        finally { WorkspaceTrust.Forget(In("server")); }
    }

    /// <summary>Models that the server could not take are not taken for had, so that whoever follows the links tries again; and the file made ready for it does not stay.</summary>
    [Fact]
    public async Task ModelsTheServerCouldNotTakeAreNotHad()
    {
        Build(".", new Made("core"));
        Build("server", new Made("core"));
        await OpenAsync("server");
        await using Server server = new(root) { Refuses = true };
        await server.Client.ReloadModelAsync(Models, Cancel);
        Assert.Contains(server.Client.JavaImportProblems, problem => problem.ModuleRoot is null);
        Assert.False(server.Client.Has(Models));
        server.Refuses = false;
        server.Client.Giving = () => throw new IOException("The file is held.");
        await server.Client.ReloadModelAsync(Models, Cancel);
        Assert.Equal((0, false), (server.Times, server.Client.Has(Models)));
        Assert.False(server.HasStaged);
        server.Client.Giving = null;
        await server.Client.ReloadModelAsync(Models, Cancel);
        Assert.Equal((1, true), (server.Times, server.Client.Has(Models)));
        Assert.Empty(server.Client.JavaImportProblems);
    }

    [Theory]
    [InlineData("stands")]
    [InlineData("untrusted")]
    [InlineData("closed")]
    public async Task NothingIsGivenOfAFolderThatIsNotTrustedOrClosedMeanwhile(string then)
    {
        Build(".", new Made("core"));
        Build("server", new Made("core"));
        await OpenAsync("server");
        await using Server server = new(root);
        bool asked = false;
        server.Client.Giving = () =>
        {
            asked = true;
            if (then == "untrusted") WorkspaceTrust.TakeBack(root);
            if (then == "closed") imports!.DisposeAsync().AsTask().GetAwaiter().GetResult();
        };
        await server.Client.ReloadModelAsync(Models, Cancel);
        Assert.True(asked);
        Assert.Equal(then == "stands" ? 1 : 0, server.Times);
        Assert.DoesNotContain(server.Client.JavaImportProblems, problem => problem.ModuleRoot is null);
    }

    [Fact]
    public async Task ALinksLibrariesAndFilesAreAskedForToo()
    {
        Build(".", new Made("core"));
        Build("server", new Made("core"), new Made("late"));
        Directory.Delete(In("server", "late", "src"), recursive: true);
        await OpenAsync("server");
        await using Server server = new(root) { Wrong = "core.main@server" };
        await server.Client.ReloadModelAsync(Models, Cancel);
        Assert.False(server.Client.NeedsRestartFor(Models));

        // What the server has a problem with is the link's module, by a name that tells it from the other.
        JavaImportProblem problem = Assert.Single(server.Client.JavaImportProblems);
        Assert.Equal(In("server", "core"), problem.ModuleRoot, PathNames.Comparer);
        Assert.Contains("core (server)", problem.Summary, StringComparison.Ordinal);
        Assert.Equal(problem, server.Client.JavaImportProblemFor(In("server", "core", "src", "p", "Of.java")));
        Assert.Null(server.Client.JavaImportProblemFor(In("core", "src", "p", "Of.java")));

        // A file of a link's source folder is told of; the first of a folder that was not there makes the projects anew.
        string more = Write(Path.Combine("server", "core", "src", "p", "More.java"), "package p;\n\nclass More { }\n");
        await server.Client.FilesChangedAsync([more], _ => false, Cancel);
        Assert.Contains(server.Transport.Sent, message => message.TryGetProperty("method", out JsonElement method) && method.GetString() == "workspace/didChangeWatchedFiles"
            && message.GetRawText().Contains("server/core/src/p/More.java", StringComparison.Ordinal));
        Assert.Equal(1, server.Times);
        await server.Client.FilesChangedAsync([Write(Path.Combine("server", "late", "src", "p", "First.java"), "package p;\n\nclass First { }\n")], _ => false, Cancel);
        Assert.Equal(["core.main", "core.main@server", "late.main@server"], server.Names);

        // Lombok is an agent of the server as it starts: one that only a link uses asks for another start too.
        string lombok = Write(Path.Combine("server", "libs", "lombok-1.18.30.jar"), string.Empty);
        WorkspaceSnapshot before = Slice("server")!.Snapshot!;
        Build("server", new Made("core", 17, [lombok]));
        await imports!.ReloadAsync(Kept("server"), Cancel);
        await Wait.UntilAsync(() => !ReferenceEquals(Slice("server")!.Snapshot, before), "the reload");
        Assert.True(server.Client.NeedsRestartFor(Models));
    }
}
