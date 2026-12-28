using System.Diagnostics;
using System.Text.Json;
using Passenger.Core;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

// What Java is given of other languages' classes, compiled by each build itself. The builds here are answered by the test, which writes a class as they would.
public sealed partial class LinkedJavaServerTests
{
    private readonly RecordedRuns runs = new();
    private readonly List<string> reported = [];

    private string Cache => Path.Combine(state, "cache");

    private JvmLanguageSession Classes(JvmLanguageClient java) =>
        new(root, "", Cache, (_, _) => Task.FromResult(java), language => language == "java" ? java : null, _ => null) { ClassBuilds = () => new JvmBuild(runs) };

    private void Refresh(JvmLanguageSession session, JvmLanguageClient java, bool forceOwn = false, bool forceLinks = false)
    {
        void Report(Exception error)
        {
            lock (reported) reported.Add(error.Message);
        }
        if (imports!.JavaModels is { } all) session.RefreshLanguageClasses(all, java, forceOwn, forceLinks, Cancel, Report);
        else session.RefreshLanguageClasses(imports.Snapshot, java, forceOwn, Cancel, Report);
    }

    /// <summary>A build whose module core has a Kotlin file, and a wrapper.</summary>
    private void BuildKotlin(string folder)
    {
        Build(folder, new Made("core") { Kotlin = true });
        Write(Path.Combine(folder, "core", "kotlin", "Both.kt"), $"class Both {{ fun {Path.GetFileName(In(folder))}() = 1 }}\n");
        foreach (string wrapper in new[] { "mvnw", "mvnw.cmd" }) Write(Path.Combine(folder, wrapper), "");
        TestFolders.MakeExecutable(In(folder, "mvnw"));
    }

    /// <summary>Compiles as a wrapper would: the class says whose it is.</summary>
    private static ProcessResult Compiled(ProcessStartInfo start)
    {
        string at = Path.Combine(start.WorkingDirectory, "core", "target", "classes", "p");
        Directory.CreateDirectory(at);
        File.WriteAllText(Path.Combine(at, "Both.class"), "Lkotlin/Metadata; of " + Path.GetFileName(start.WorkingDirectory));
        return new ProcessResult(0, [], TimeSpan.Zero);
    }

    private string[] Compiles
    {
        get { lock (runs.Starts) return [.. runs.Starts.Select(start => Path.GetRelativePath(root, start.WorkingDirectory).Replace('\\', '/')).Order(StringComparer.Ordinal)]; }
    }

    /// <summary>The folder of other languages' classes a project was given; null where none.</summary>
    private static string? ClassesOf(Server server, string project)
    {
        using JsonDocument made = JsonDocument.Parse(server.Project(project));
        return Strings(made.RootElement).Where(text => text.Contains("kotlin-classes", StringComparison.Ordinal)).Distinct().SingleOrDefault();
    }

    private static IEnumerable<string> Strings(JsonElement of) => of.ValueKind switch
    {
        JsonValueKind.String => [of.GetString()!],
        JsonValueKind.Array => of.EnumerateArray().SelectMany(Strings),
        JsonValueKind.Object => of.EnumerateObject().SelectMany(property => Strings(property.Value)),
        _ => [],
    };

    private static string Whose(string? folder) => folder is null ? "none" : File.ReadAllText(Path.Combine(folder, "p", "Both.class")).Split(' ')[^1];

    /// <summary>What a linked build's own tool wrote is told without its secrets as its compile fails; the opened folder's is told as it was before there were links.</summary>
    [Fact]
    public async Task AFailedCompileOfALinkTellsNoSecret()
    {
        BuildKotlin(".");
        BuildKotlin("server");
        await OpenAsync("server");
        runs.Answer = (start, _) => Task.FromResult(new ProcessResult(1, [new(ProcessOutputStream.StandardError, "cannot fetch https://person:hunter2sentinel@repo.example/x"), new(ProcessOutputStream.StandardError, $"it failed in {Path.GetFileName(start.WorkingDirectory)} with --password=hunter2sentinel")], TimeSpan.Zero));
        await using Server server = new(root);
        await using JvmLanguageSession session = Classes(server.Client);
        await server.Client.ReloadModelAsync(Models, Cancel);
        Refresh(session, server.Client);
        await session.KotlinRefresh.WaitAsync(TimeSpan.FromSeconds(30) * TestRun.TimeScale, Cancel);
        string told = Assert.Single(reported, error => error.Contains("it failed in server", StringComparison.Ordinal));
        Assert.DoesNotContain("hunter2sentinel", told, StringComparison.Ordinal);
        Assert.Contains("repo.example", told, StringComparison.Ordinal);
        Assert.Contains("hunter2sentinel", Assert.Single(reported, error => error != told), StringComparison.Ordinal);
    }

    /// <summary>A class of one name in two builds is in a folder of each, compiled by each build's own wrapper; what a link has goes with it, and the other's is not compiled again.</summary>
    [Fact]
    public async Task EachBuildsClassesAreItsOwnAndALinkTakesItsAlong()
    {
        BuildKotlin(".");
        BuildKotlin("server");
        await OpenAsync("server");
        runs.Answer = (start, _) => Task.FromResult(Compiled(start));
        await using Server server = new(root);
        await using JvmLanguageSession session = Classes(server.Client);
        await server.Client.ReloadModelAsync(Models, Cancel);
        Assert.Null(ClassesOf(server, "core.main"));
        Refresh(session, server.Client);
        await session.KotlinRefresh.WaitAsync(TimeSpan.FromSeconds(30) * TestRun.TimeScale, Cancel);
        Assert.Empty(reported);
        Assert.Equal([".", "server"], Compiles);
        string own = ClassesOf(server, "core.main")!, linked = ClassesOf(server, "core.main@server") ?? "";
        Assert.Equal((Path.GetFileName(root), "server"), (Whose(own), Whose(linked == "" ? null : linked)));
        Assert.Equal(Path.Combine(Cache, "kotlin-classes", "1", "0"), own);
        Assert.False(PathNames.IsUnder(linked, Path.Combine(Cache, "kotlin-classes")));

        // Nothing changed: nothing is compiled or given. A file of the link's: that build alone.
        int times = server.Times;
        Refresh(session, server.Client);
        await session.KotlinRefresh;
        Assert.Equal((2, times), (Compiles.Length, server.Times));
        Write("server/core/kotlin/More.kt", "class More\n");
        Refresh(session, server.Client);
        await session.KotlinRefresh;
        Assert.Equal([".", "server", "server"], Compiles);
        Assert.Equal(own, ClassesOf(server, "core.main"));
        Assert.False(Directory.Exists(linked));
        linked = ClassesOf(server, "core.main@server")!;
        Assert.True(Directory.Exists(linked));

        Assert.Null(await imports!.UnlinkAsync(Kept("server"), Cancel));
        await server.Client.ReloadModelAsync(imports.Snapshot!, Cancel);
        Refresh(session, server.Client);
        await session.KotlinRefresh;
        Assert.Equal(["core.main"], server.Names);
        Assert.Equal((3, own), (Compiles.Length, ClassesOf(server, "core.main")));
        Assert.True(Directory.Exists(own));
        Assert.False(Directory.Exists(linked));
        Assert.Empty(Directory.Exists(Path.Combine(Cache, "linked-classes")) ? Directory.EnumerateFileSystemEntries(Path.Combine(Cache, "linked-classes")) : []);

        // Linked again it has its own again, whichever stood there before.
        await LinkAsync("server");
        await server.Client.ReloadModelAsync(Models, Cancel);
        Refresh(session, server.Client);
        await session.KotlinRefresh;
        Assert.Equal((own, "server"), (ClassesOf(server, "core.main"), Whose(ClassesOf(server, "core.main@server"))));
        Assert.Equal(1, Compiles.Count(folder => folder == "."));
        Assert.Empty(reported);
    }

    /// <summary>What compiles as its link goes, or loses trust, is stopped; the opened folder's compile goes on and is given.</summary>
    [Theory]
    [InlineData("unlinked")]
    [InlineData("trust")]
    public async Task ACompileEndsWithItsLinkAndNoOther(string what)
    {
        BuildKotlin(".");
        BuildKotlin("server");
        await OpenAsync("server");
        TaskCompletionSource let = new(TaskCreationOptions.RunContinuationsAsynchronously), over = new(TaskCreationOptions.RunContinuationsAsynchronously), stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
        runs.Answer = async (start, cancel) =>
        {
            if (!PathNames.Same(start.WorkingDirectory, root))
            {
                try { await over.Task.WaitAsync(cancel); }
                finally { stopped.TrySetResult(); }
            }
            await let.Task.WaitAsync(cancel);
            return Compiled(start);
        };
        await using Server server = new(root);
        await using JvmLanguageSession session = Classes(server.Client);
        await server.Client.ReloadModelAsync(Models, Cancel);
        try
        {
            Refresh(session, server.Client);
            await Wait.UntilAsync(() => Compiles.Length == 2, "both to compile", () => string.Join(' ', Compiles), TimeSpan.FromSeconds(20));
            if (what == "unlinked") Assert.Null(await imports!.UnlinkAsync(Kept("server"), Cancel));
            else
            {
                WorkspaceTrust.Decline(In("server"));
                await Wait.UntilAsync(() => imports!.JavaModels is null || imports.JavaModels.Snapshots.Count == 1);
            }
            Refresh(session, server.Client);
            await stopped.Task.WaitAsync(TimeSpan.FromSeconds(20) * TestRun.TimeScale, Cancel);
            let.TrySetResult();
            await session.KotlinRefresh.WaitAsync(TimeSpan.FromSeconds(20) * TestRun.TimeScale, Cancel);
            if (imports!.JavaModels is { } left) await server.Client.ReloadModelAsync(left, Cancel);
            else await server.Client.ReloadModelAsync(imports.Snapshot!, Cancel);
            Refresh(session, server.Client);
            await session.KotlinRefresh;
            Assert.Equal(["core.main"], server.Names);
            Assert.Equal((Path.GetFileName(root), 2), (Whose(ClassesOf(server, "core.main")), Compiles.Length));
            Assert.Empty(reported);
        }
        finally
        {
            // A close waits for what compiles.
            let.TrySetResult();
            over.TrySetResult();
            WorkspaceTrust.Forget(In("server"));
        }
    }

    /// <summary>The link went just before its compile starts, or came to be in conflict or has another model without the module, and nobody asked for a refresh of what there is by now yet.</summary>
    [Theory]
    [InlineData("stays")]
    [InlineData("unlinked")]
    [InlineData("in conflict")]
    [InlineData("replaced")]
    public async Task NoCompileStartsOfALinkThatWent(string how)
    {
        bool goes = how != "stays";
        BuildKotlin(".");
        BuildKotlin("server");
        Build("tools", new Made("core"));
        await OpenAsync("tools", "server");
        runs.Answer = (start, _) => Task.FromResult(Compiled(start));
        runs.Held = async start =>
        {
            if (PathNames.Same(start.WorkingDirectory, root)) return;
            if (how == "unlinked") Assert.Null(await imports!.UnlinkAsync(Kept("server"), Cancel));
            if (how == "in conflict")
            {
                builds.Further[In("server")] = builds.Further[In("tools")] = In("shared");
                await imports!.ReloadAsync(Kept("tools"), Cancel);
                await imports.ReloadAsync(Kept("server"), Cancel);
                await Wait.UntilAsync(() => Slice("server")?.Snapshot is null, "the conflict");
            }
            if (how == "replaced")
            {
                Build("server", new Made("other"));
                await imports!.ReloadAsync(Kept("server"), Cancel);
                await Wait.UntilAsync(() => Slice("server")!.Snapshot!.Modules[0].Name == "other", "the reload");
            }
        };
        await using Server server = new(root);
        await using JvmLanguageSession session = Classes(server.Client);
        await server.Client.ReloadModelAsync(Models, Cancel);
        Refresh(session, server.Client);
        await session.KotlinRefresh.WaitAsync(TimeSpan.FromSeconds(30) * TestRun.TimeScale, Cancel);
        // First, as it says why where one is missing.
        Assert.Empty(reported);
        Assert.Equal(goes ? ["."] : [".", "server"], Compiles);
    }

    /// <summary>Two windows of one folder: neither takes the other's classes of a link away, by a newer compile or as the link goes from it.</summary>
    [Fact]
    public async Task TwoWindowsKeepTheirClassesOfALinkApart()
    {
        BuildKotlin(".");
        BuildKotlin("server");
        await OpenAsync("server");
        runs.Answer = (start, _) => Task.FromResult(Compiled(start));
        await using Server first = new(root), second = new(root);
        await using JvmLanguageSession one = Classes(first.Client), other = Classes(second.Client);
        await first.Client.ReloadModelAsync(Models, Cancel);
        await second.Client.ReloadModelAsync(Models, Cancel);
        Refresh(one, first.Client);
        await one.KotlinRefresh.WaitAsync(TimeSpan.FromSeconds(30) * TestRun.TimeScale, Cancel);
        string its = ClassesOf(first, "core.main@server")!;
        Assert.Equal("server", Whose(its));
        Refresh(other, second.Client, forceLinks: true);
        await other.KotlinRefresh.WaitAsync(TimeSpan.FromSeconds(30) * TestRun.TimeScale, Cancel);
        Assert.Equal(("server", "server"), (Whose(ClassesOf(second, "core.main@server")), Whose(its)));
        other.RefreshLanguageClasses(imports!.Snapshot, second.Client, false, Cancel);
        await other.KotlinRefresh.WaitAsync(TimeSpan.FromSeconds(30) * TestRun.TimeScale, Cancel);
        Assert.Equal("server", Whose(its));
        Assert.Empty(reported);
    }

    /// <summary>Of many links two compile at a time, the others in the order they were asked, and the opened folder's own build waits for none of them. One that ends, or whose link goes as it
    /// compiles, gives its place to the next; one whose link goes as it waits never starts.</summary>
    [Theory]
    [InlineData("ends")]
    [InlineData("goes")]
    [InlineData("goes as it waits")]
    [InlineData("loses trust as it waits")]
    public async Task LinksCompileTwoAtATimeInTheOrderAsked(string what)
    {
        string[] links = ["a", "b", "c", "d"];
        foreach (string folder in links.Prepend(".")) BuildKotlin(folder);
        await OpenAsync(links);
        Dictionary<string, TaskCompletionSource> let = links.Prepend(".").ToDictionary(folder => Path.GetFileName(In(folder)), _ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        List<string> started = [];
        int compiling = 0, most = 0;
        runs.Answer = async (start, cancel) =>
        {
            string folder = Path.GetFileName(start.WorkingDirectory);
            bool isLink = !PathNames.Same(start.WorkingDirectory, root);
            lock (started)
            {
                started.Add(isLink ? folder : ".");
                if (isLink) most = Math.Max(most, ++compiling);
            }
            try { await let[folder].Task.WaitAsync(cancel); }
            finally
            {
                lock (started) if (isLink) compiling--;
            }
            return Compiled(start);
        };
        string[] Started()
        {
            lock (started) return [.. started];
        }
        void Let(string folder) => let[Path.GetFileName(In(folder))].TrySetResult();
        Task StartsAsync(int count) => Wait.UntilAsync(() => Started().Length >= count, count + " to have started", () => string.Join(' ', Started()), TimeSpan.FromSeconds(20));

        await using Server server = new(root);
        await using JvmLanguageSession session = Classes(server.Client);
        await server.Client.ReloadModelAsync(Models, Cancel);
        try
        {
            Refresh(session, server.Client);
            await StartsAsync(3);
            Assert.Equal([".", "a", "b"], Started().Order(StringComparer.Ordinal));
            Let(".");
            if (what is "goes" or "goes as it waits")
            {
                Assert.Null(await imports!.UnlinkAsync(Kept(what == "goes" ? "a" : "c"), Cancel));
                Refresh(session, server.Client);
            }
            // Nobody asks for a refresh without it: it is looked at as its turn comes.
            else if (what == "loses trust as it waits") WorkspaceTrust.Decline(In("c"));
            if (what != "goes") Let("a");
            await StartsAsync(4);
            string third = what is "ends" or "goes" ? "c" : "d";
            Assert.Equal(third, Started()[3]);
            Assert.Equal(2, most);
            foreach (string folder in links) Let(folder);
            await session.KotlinRefresh.WaitAsync(TimeSpan.FromSeconds(30) * TestRun.TimeScale, Cancel);
            Assert.Equal(third == "c" ? ["c", "d"] : ["d"], Started()[3..]);
            Assert.Equal(2, most);
            Assert.Empty(reported);
        }
        finally
        {
            foreach (string folder in links.Prepend(".")) Let(folder);
            WorkspaceTrust.Forget(In("c"));
        }
    }
}
