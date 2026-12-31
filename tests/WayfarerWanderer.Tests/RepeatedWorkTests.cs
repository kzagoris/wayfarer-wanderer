using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Passenger.Core;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Explorer;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>How much is done again as a project is read again, by what changed: one row a kind of change, each in a real window with both language servers, for the opened folder alone
/// and with one build linked in it. The importer and the servers are made by hand; the numbers are exact.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed partial class RepeatedWorkTests : IDisposable
{
    /// <summary>What was done from one moment to another.</summary>
    /// <param name="Own">Evaluations of the opened folder's own build.</param>
    /// <param name="Link">Evaluations of the linked one.</param>
    /// <param name="Java">Times the Java server's projects were worked out, its file was replaced, and it was asked to read that.</param>
    /// <param name="Kotlin">The same of the Kotlin server.</param>
    /// <param name="Trees">Times the tree was marked.</param>
    /// <param name="Indexes">Indexes made of a snapshot.</param>
    /// <param name="Told">Times the window was told of another snapshot.</param>
    /// <param name="Jdks">Times it was looked at whether a JDK is missing.</param>
    /// <param name="Banner">Times the words of the missing-JDK banner, or whether it shows, became others.</param>
    /// <param name="Previews">Times a running previewer of the opened folder's build was let go of.</param>
    private sealed record Counts(int Own, int Link, Served Java, Served Kotlin, int Trees, int Indexes, int Told, int Jdks, int Banner, int Previews);

    private sealed record Served(int Made, int Put, int Asked)
    {
        public static Served operator -(Served now, Served before) => new(now.Made - before.Made, now.Put - before.Put, now.Asked - before.Asked);
    }

    /// <summary>A change, what it costs, and whether each server's file is another after it.</summary>
    private sealed record Row(string Change, bool HasLink, Counts Costs, bool IsJavaAnother, bool IsKotlinAnother);

    private static readonly Served Once = new(1, 1, 1), Never = new(0, 0, 0), Made = new(1, 0, 0);

    private static readonly Row[] Table =
    [
        new("the same", false, new(1, 0, Never, Never, 0, 0, 1, 2, 0, 0), false, false),
        new("other stamps", false, new(1, 0, Never, Never, 0, 0, 1, 2, 0, 0), false, false),
        new("a dependency", false, new(1, 0, Once, Once, 0, 1, 1, 2, 0, 1), true, true),
        new("a source root", false, new(1, 0, Once, Once, 1, 1, 1, 2, 0, 1), true, true),
        new("a Java option", false, new(1, 0, Once, Once, 0, 1, 1, 2, 0, 1), true, true),
        new("an output", false, new(1, 0, Once, Once, 1, 1, 1, 2, 0, 1), false, true),
        new("health", false, new(2, 0, Never, Never, 0, 0, 1, 3, 0, 0), false, false),
        new("a label", false, new(1, 0, Made, Made, 1, 1, 1, 2, 0, 1), false, false),
        new("five events", false, new(1, 0, Never, Never, 0, 0, 1, 2, 0, 0), false, false),
        new("the same", true, new(1, 0, Never, Never, 0, 0, 1, 2, 0, 0), false, false),
        new("other stamps", true, new(1, 0, Never, Never, 0, 0, 1, 2, 0, 0), false, false),
        new("a dependency", true, new(1, 0, Once, Once, 0, 1, 1, 3, 0, 1), true, true),
        new("a source root", true, new(1, 0, Once, Once, 1, 1, 1, 3, 0, 1), true, true),
        new("a Java option", true, new(1, 0, Once, Once, 0, 1, 1, 3, 0, 1), true, true),
        new("an output", true, new(1, 0, Once, Once, 1, 1, 1, 3, 0, 1), false, true),
        new("health", true, new(2, 0, Never, Never, 0, 0, 1, 5, 0, 0), false, false),
        new("a label", true, new(1, 0, Made, Made, 1, 1, 1, 3, 0, 1), false, false),
        new("five events", true, new(1, 0, Never, Never, 0, 0, 1, 2, 0, 0), false, false),
        new("a source written", false, new(1, 0, Once, Once, 0, 0, 1, 2, 0, 0), false, false),
        new("a source written", true, new(1, 0, Once, Once, 0, 0, 1, 2, 0, 0), false, false),
        new("a source written in the link", true, new(0, 1, Once, Once, 0, 0, 0, 1, 0, 0), false, false),
        new("the same in the link", true, new(0, 1, Never, Never, 0, 0, 0, 1, 0, 0), false, false),
        new("a dependency in the link", true, new(0, 1, Once, Once, 0, 1, 0, 1, 0, 0), true, true),
        new("a source root in the link", true, new(0, 1, Once, Once, 1, 1, 0, 1, 0, 0), true, true),
        new("an output written", false, new(1, 0, Once, Once, 0, 0, 1, 2, 0, 1), false, false),
        new("an output written", true, new(1, 0, Once, Once, 0, 0, 1, 2, 0, 1), false, false),
        // The servers read a class by its time: one made anew with the same bytes is another to them.
        new("an output made the same", false, new(1, 0, Once, Once, 0, 0, 1, 2, 0, 1), false, false),
        new("an output made the same", true, new(1, 0, Once, Once, 0, 0, 1, 2, 0, 1), false, false),
        // Heard of between the import's end and its model being shown: the servers wait for that.
        new("a dependency in the link, told of early", true, new(0, 1, Once, Once, 0, 1, 0, 1, 0, 0), true, true),
        // Five build files within the wait, which give another source root; with a link, whichever the window hears of first.
        new("five files", false, new(1, 0, Once, Once, 1, 1, 1, 2, 0, 1), true, true),
        new("five files", true, new(1, 0, Once, Once, 1, 1, 1, 3, 0, 1), true, true),
        new("five files, the links told first", true, new(1, 0, Once, Once, 1, 1, 1, 3, 0, 1), true, true),
        new("five files, the links told last", true, new(1, 0, Once, Once, 1, 1, 1, 3, 0, 1), true, true),
        // Each server once or twice, which stands here as once; the looks at the JDKs are not counted.
        new("files of both", true, new(1, 1, Once, Once, 0, 2, 1, 0, 0, 1), true, true),
        new("a file put back", false, new(0, 0, Never, Never, 0, 0, 0, 0, 0, 0), false, false),
        new("the same bytes", false, new(1, 0, Never, Never, 0, 0, 1, 2, 0, 0), false, false),
        // The system tells of a new folder late: what was in it as the server took the model is not given again, and what came since is.
        new("a folder made", false, new(1, 0, Once, Once, 0, 0, 1, 2, 0, 0), false, false),
        new("a folder made, and more in it later", false, new(1, 0, new(2, 2, 2), Once, 0, 0, 1, 2, 0, 0), false, false),
        // What an annotation processor writes under Maven, of which the model says nothing.
        new("a generated source made", false, new(1, 0, Once, Once, 0, 0, 1, 2, 0, 0), true, true),
        new("a generated source changed", false, new(1, 0, Once, Once, 0, 0, 1, 2, 0, 0), false, false),
        new("a generated source gone", false, new(1, 0, Once, Once, 0, 0, 1, 2, 0, 0), true, true),
        new("a library built anew", false, new(1, 0, Once, Once, 0, 0, 1, 2, 0, 1), false, false),
        new("a library built anew in the link", true, new(0, 1, Once, Once, 0, 0, 0, 1, 0, 0), false, false),
    ];

    public static TheoryData<string, bool> Rows
    {
        get
        {
            TheoryData<string, bool> rows = [];
            foreach (Row row in Table) rows.Add(row.Change, row.HasLink);
            return rows;
        }
    }

    private readonly string root = PathNames.Canonical(TestFolders.Create("repeated-work-")), state = TestFolders.Create("repeated-work-state-");
    private readonly ProjectTrustTests.Everything everything = new();
    private readonly Builds builds = new();
    private readonly KotlinStandIn stand = new();
    private readonly StrongBox<int> indexes = new();
    private int javaMade, javaPut, kotlinMade, kotlinPut, told, banner, previews;

    public void Dispose()
    {
        everything.Dispose();
        TestFolders.Delete(root);
        TestFolders.Delete(state);
    }

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private string Link => Path.Combine(root, "link");

    /// <summary>Each folder's build: a module core of Java and Kotlin with one library, made into what is asked for.</summary>
    private sealed class Builds : IWorkspaceImporter
    {
        public ConcurrentDictionary<string, int> Reads { get; } = new(PathNames.Comparer);

        public ConcurrentDictionary<string, Func<WorkspaceSnapshot, WorkspaceSnapshot>> As { get; } = new(PathNames.Comparer);

        public bool Fails { get; set; }

        public Task<WorkspaceCandidate> EvaluateAsync(string workspaceRoot, long generation, CancellationToken cancellationToken)
        {
            string folder = LinkAdmission.Folder(workspaceRoot);
            Reads.AddOrUpdate(folder, 1, (_, before) => before + 1);
            if (Fails) throw new ProjectHostFailed("The project could not be read.");
            WorkspaceCandidate made = LinkedWorkspaceTests.KotlinAnswer(new(workspaceRoot, generation, cancellationToken), "library", file: "pom.xml");
            WorkspaceSnapshot whole = made.Snapshot with { BuildInputs = [.. made.Snapshot.BuildInputs, .. Inputs(folder).Skip(1).Select(path => new JvmBuildInput(path, new DateTimeOffset(File.GetLastWriteTimeUtc(path)).ToUnixTimeMilliseconds(), new FileInfo(path).Length))] };
            WorkspaceSnapshot snapshot = OfSet(whole, set => set with { Compiler = new() { Release = 17 }, Outputs = [Path.Combine(folder, "core", "target", "classes")] });
            return Task.FromResult(new WorkspaceCandidate(As.TryGetValue(folder, out Func<WorkspaceSnapshot, WorkspaceSnapshot>? becomes) ? becomes(snapshot) : snapshot, made.Payload));
        }
    }

    /// <summary>The five files a folder's build is read from.</summary>
    private static string[] Inputs(string folder) => [Path.Combine(folder, "pom.xml"), .. Enumerable.Range(1, 4).Select(at => Path.Combine(folder, "core", $"build{at}.xml"))];

    private static WorkspaceSnapshot OfModule(WorkspaceSnapshot snapshot, Func<JvmModule, JvmModule> change) => snapshot with { Modules = [change(snapshot.Modules[0]), .. snapshot.Modules.Skip(1)] };

    private static WorkspaceSnapshot OfSet(WorkspaceSnapshot snapshot, Func<JvmSourceSet, JvmSourceSet> change) =>
        OfModule(snapshot, module => module with { SourceSets = [change(module.SourceSets[0]), .. module.SourceSets.Skip(1)] });

    private static WorkspaceSnapshot WithLibrary(WorkspaceSnapshot snapshot) => OfSet(snapshot, set =>
    {
        JvmClasspathEntry added = new(Path.Combine(snapshot.Root, "lib", "added.jar"), "g:added:1", null);
        return set with { CompileClasspath = [.. set.CompileClasspath, added], RuntimeClasspath = [.. set.RuntimeClasspath, added] };
    });

    /// <summary>What a build is read as once it was changed so.</summary>
    private static WorkspaceSnapshot Changed(string change, WorkspaceSnapshot snapshot) => change switch
    {
        "other stamps" => snapshot with { BuildInputs = [.. snapshot.BuildInputs.Select(input => input with { Modified = input.Modified + 1000, Length = input.Length + 7 })] },
        "a dependency" or "a dependency in the link" or "a dependency in the link, told of early" or "files of both" => WithLibrary(snapshot),
        "a source root" or "a source root in the link" or "five files" or "five files, the links told first" or "five files, the links told last" => OfSet(snapshot, set => set with { Roots = [.. set.Roots, new(Path.Combine(snapshot.Root, "core", "more"), JvmSourceKind.MainJava)] }),
        "a Java option" => OfSet(snapshot, set => set with { Compiler = new() { Release = 11 } }),
        "an output" => OfSet(snapshot, set => set with { Outputs = [Path.Combine(snapshot.Root, "core", "elsewhere")] }),
        "a label" => OfModule(snapshot, module => module with { Name = "Core, called otherwise" }),
        _ => snapshot,
    };

    private static void Write(string folder)
    {
        foreach (string sources in new[] { "src", "more" })
        {
            Directory.CreateDirectory(Path.Combine(folder, "core", sources, "p"));
            File.WriteAllText(Path.Combine(folder, "core", sources, "p", sources == "src" ? "Of.java" : "More.java"), $"package p;\n\nclass {(sources == "src" ? "Of" : "More")} {{ }}\n");
        }
        Directory.CreateDirectory(Path.Combine(folder, "core", "target", "classes"));
        File.WriteAllText(Path.Combine(folder, "core", "target", "classes", "Of.class"), "compiled");
        Directory.CreateDirectory(Path.Combine(folder, "lib"));
        File.WriteAllText(Path.Combine(folder, "lib", "added.jar"), "");
        File.WriteAllText(Path.Combine(folder, "library.jar"), "");
        foreach (string input in Inputs(folder)) File.WriteAllText(input, "<project/>");
        // Windows tells of a folder that got something new only once it is next looked into, which would be as it becomes a source folder: the Java server is given everything again for that.
        foreach (string made in Directory.EnumerateDirectories(folder, "*", SearchOption.AllDirectories)) Assert.True(Directory.Exists(made));
    }

    /// <summary>Has the window hear of an import once its session has the model and the workspace does not show it yet, as a busy machine does.</summary>
    private static void TellWhileMerging(LinkedImports linked) => linked.Merging = _ =>
    {
        linked.Merging = null;
        using ManualResetEventSlim heard = new();
        // Added after the window's, so it is heard once that is done.
        void Hear() => Dispatcher.UIThread.Post(heard.Set);
        linked.LinksChanged += Hear;
        typeof(LinkedImports).GetMethod("Progressed", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(linked, null);
        Assert.True(heard.Wait(TimeSpan.FromSeconds(10)), "the window never heard of it");
        linked.LinksChanged -= Hear;
    };

    /// <summary>Holds the end of the opened folder's import until the window heard of the workspace with its model.</summary>
    private static void HoldOwnFor(LinkedImports linked)
    {
        object shown = linked.State;
        ManualResetEventSlim heard = new();
        linked.LinksChanged += () => { if (!ReferenceEquals(linked.State, shown)) Dispatcher.UIThread.Post(heard.Set); };
        linked.Own.Ended += _ => heard.Wait(TimeSpan.FromSeconds(10));
    }

    [GeneratedRegex("\"revision\":[0-9]+")]
    private static partial Regex Revision { get; }

    [AvaloniaTheory]
    [MemberData(nameof(Rows))]
    public async Task WhatAChangeCosts(string change, bool hasLink)
    {
        Row row = Table.Single(row => row.Change == change && row.HasLink == hasLink);
        // Before anything is opened: the flows that begin from here count their indexes in it.
        WorkspaceQueries.Counting.Value = indexes;
        Write(root);
        if (hasLink) Write(Link);
        string generated = Path.Combine(root, "core", "target", "generated-sources", "annotations");
        void Generate(string text)
        {
            Directory.CreateDirectory(Path.Combine(generated, "p"));
            File.WriteAllText(Path.Combine(generated, "p", "Made.java"), $"package p;\n\nclass Made {{ {text} }}\n");
        }
        if (change is "a generated source changed" or "a generated source gone") Generate("");
        LinkedJavaServerTests.Server java = new(root);
        EditorWindow window = EditorApplication.CreateWindow(null);
        try
        {
            (window.WorkspaceImporter, window.WorkspaceCache) = (() => builds, Path.Combine(state, WorkspaceModelCache.FileName));
            (window.KotlinServer, window.KotlinModelOptions) = (stand.Install, new(Parent: Path.Combine(state, "exports")));
            window.Show();
            await window.OpenWorkspaceAsync(root, Cancel);
            ProjectSession session = window.Session!;
            if (hasLink)
            {
                Assert.Null((await session.Linked.LinkAsync(Link, null, Cancel)).Refusal?.Reason);
                await Wait.UntilAsync(() => session.Linked.Builds.Count(build => build.IsLink) == 1, "the link to be read");
            }
            Dictionary<string, JvmLanguageClient> clients = (Dictionary<string, JvmLanguageClient>)typeof(EditorWindow).GetField("languageClients", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
            KotlinModelLifecycle models = window.LanguageSession.KotlinModel;
            java.Client.Projected = () => Interlocked.Increment(ref javaMade);
            java.Client.Giving = () => Interlocked.Increment(ref javaPut);
            models.Projected = () => Interlocked.Increment(ref kotlinMade);
            models.Asking = () => Interlocked.Increment(ref kotlinPut);
            session.SnapshotChanged += () => told++;
            clients["java"] = java.Client;
            if (session.Linked.JavaModels is { } all) await java.Client.ReloadModelAsync(all, Cancel);
            else await java.Client.ReloadModelAsync(session.Snapshot!, Cancel);
            JvmLanguageClient kotlin = clients["kotlin"] = await window.LanguageSession.StartKotlinAsync(null, Cancel);
            string javaFile = Path.Combine(Path.GetFullPath(Path.Combine(java.Client.ServerLogPath!, "..", "..", "..")), "wayfarer-model.json");
            string kotlinFile = Path.Combine(KotlinStandIn.FolderIn(stand.Options(0)[^1])!, KotlinWorkspaceExport.FileName);
            string JavaHas() => Revision.Replace(File.ReadAllText(javaFile), "");

            Counts Now() => new(builds.Reads.GetValueOrDefault(LinkAdmission.Folder(root)), builds.Reads.GetValueOrDefault(LinkAdmission.Folder(Link)), new(javaMade, javaPut, java.Times),
                new(kotlinMade, kotlinPut, stand.Asked("intellij/reloadWorkspace")), window.Explorer.Updates, Volatile.Read(ref indexes.Value), told, window.JdkLooks, banner, previews);

            // Nothing runs, everyone has the newest, and nothing more was done for a while.
            async Task SettleAsync()
            {
                Counts last = Now();
                Stopwatch since = Stopwatch.StartNew();
                await Wait.UntilAsync(() =>
                {
                    Counts now = Now();
                    bool isIdle = !session.IsImporting && session.Linked.Builds.All(build => build.Snapshot.ReadyQueries is not null) && !java.Client.IsPublishing
                        && (session.Linked.JavaModels is { } both ? java.Client.Has(both) : ReferenceEquals(java.Client.Snapshot, session.Snapshot))
                        && window.LanguageSession.KotlinState is { IsWorking: false } && !window.LanguageSession.KotlinIsBehind(kotlin);
                    if (!isIdle || now != last) since.Restart();
                    last = now;
                    return since.ElapsedMilliseconds > 700;
                }, "the work to end", () => Now().ToString());
            }

            // One that runs and is not shown: it is let go of or it is not, and nothing draws.
            JvmModule core = session.Snapshot!.Modules[0];
            window.FxmlPreviews.Connect = _ => (new Preview(() => previews++), null);
            Assert.Null(window.FxmlPreviews.Send(new(Path.Combine(root, "core", "src", "p", "View.fxml"), root, core, core.SourceSets[0]), new() { Sequence = 1, Path = "View.fxml", Xaml = "<VBox/>" }));
            FollowBanner(window);
            _ = RowsOf(window.Explorer);
            await SettleAsync();
            Counts before = Now();
            (string javaHad, string kotlinHad) = (JavaHas(), File.ReadAllText(kotlinFile));
            bool isOfLink = change.Contains("in the link", StringComparison.Ordinal);
            builds.As[LinkAdmission.Folder(isOfLink ? Link : root)] = snapshot => Changed(change, snapshot);
            if (change == "health")
            {
                builds.Fails = true;
                await Assert.ThrowsAsync<ProjectHostFailed>(() => session.ReimportAsync());
                await SettleAsync();
                // By itself it costs an evaluation and a look at the JDKs, and the model stays.
                Assert.True(session.IsStale);
                Assert.Equal(before with { Own = before.Own + 1 }, Now() with { Jdks = before.Jdks });
                builds.Fails = false;
            }
            // Behind the IDE's back: the model says nothing of it.
            if (change.StartsWith("a source written", StringComparison.Ordinal))
                await File.WriteAllTextAsync(Path.Combine(isOfLink ? Link : root, "core", "src", "p", "Of.java"), "package p;\n\nclass Of { int more; }\n", Cancel);
            if (change == "an output written")
                await File.WriteAllTextAsync(Path.Combine(root, "core", "target", "classes", "Of.class"), "compiled anew", Cancel);
            if (change == "an output made the same") File.SetLastWriteTimeUtc(Path.Combine(root, "core", "target", "classes", "Of.class"), DateTime.UtcNow.AddSeconds(5));
            if (change.StartsWith("a library", StringComparison.Ordinal)) await File.WriteAllTextAsync(Path.Combine(isOfLink ? Link : root, "library.jar"), "built anew", Cancel);
            if (change is "a generated source made" or "a generated source changed") Generate("int more;");
            if (change == "a generated source gone") Directory.Delete(generated, true);
            string folder = Path.Combine(root, "core", "src", "q");
            if (change.StartsWith("a folder made", StringComparison.Ordinal))
            {
                Directory.CreateDirectory(folder);
                await File.WriteAllTextAsync(Path.Combine(folder, "New.java"), "package q;\n\nclass New { }\n", Cancel);
            }
            if (change.EndsWith("told of early", StringComparison.Ordinal)) TellWhileMerging(session.Linked);
            if (change.EndsWith("the links told first", StringComparison.Ordinal)) HoldOwnFor(session.Linked);
            // The window hears of the opened folder's model by its session; the workspace tells of links only after.
            if (change.EndsWith("the links told last", StringComparison.Ordinal)) session.Linked.Changed += _ => SpinWait.SpinUntil(() => Volatile.Read(ref told) > before.Told, TimeSpan.FromSeconds(10));
            if (change == "files of both") builds.As[LinkAdmission.Folder(Link)] = WithLibrary;
            if (change.StartsWith("five files", StringComparison.Ordinal) || change == "files of both")
            {
                Stopwatch writing = Stopwatch.StartNew();
                foreach (string file in Inputs(root)) File.WriteAllText(file, "<project><!-- another --></project>");
                if (change == "files of both") foreach (string file in Inputs(Link)) File.WriteAllText(file, "<project><!-- another --></project>");
                // The watchers wait half a second for more: files further apart are two changes, whose cost is not this row's.
                Assert.SkipWhen(writing.ElapsedMilliseconds > 400, $"The computer took {writing.ElapsedMilliseconds} ms to write the files, which are to be one change.");
                await Wait.UntilAsync(() => Now().Own > before.Own && (change != "files of both" || Now().Link > before.Link), "the watchers to have them read again");
            }
            else if (change is "a file put back" or "the same bytes")
            {
                string pom = Inputs(root)[0], had = File.ReadAllText(pom);
                DateTime written = File.GetLastWriteTimeUtc(pom);
                File.WriteAllText(pom, "<project><!-- not for long --></project>");
                File.WriteAllText(pom, had);
                File.SetLastWriteTimeUtc(pom, change == "the same bytes" ? written.AddSeconds(5) : written);
                await Wait.ForAsync(TimeSpan.FromSeconds(1.5), "an import would begin once the files were quiet", Cancel);
            }
            else if (change == "five events")
            {
                for (int at = 0; at < 5; at++) File.WriteAllText(Path.Combine(root, "pom.xml"), $"<project><!-- {at} --></project>");
                await Wait.UntilAsync(() => Now().Own > before.Own, "the watcher to have it read again");
            }
            else if (isOfLink) await session.Linked.ReloadAsync(session.Linked.Links.Single(), Cancel);
            else await session.ReimportAsync();
            await SettleAsync();
            if (change.StartsWith("a folder made", StringComparison.Ordinal))
            {
                if (change.EndsWith("later", StringComparison.Ordinal)) await File.WriteAllTextAsync(Path.Combine(folder, "More.java"), "package q;\n\nclass More { }\n", Cancel);
                await java.Client.FilesChangedAsync([folder], _ => false, Cancel);
                await SettleAsync();
            }

            Counts after = Now();
            Counts cost = new(after.Own - before.Own, after.Link - before.Link, after.Java - before.Java, after.Kotlin - before.Kotlin, after.Trees - before.Trees, after.Indexes - before.Indexes,
                after.Told - before.Told, after.Jdks - before.Jdks, after.Banner - before.Banner, after.Previews - before.Previews);
            if (change == "files of both")
            {
                foreach (int times in new[] { cost.Java.Made, cost.Java.Put, cost.Java.Asked, cost.Kotlin.Made, cost.Kotlin.Put, cost.Kotlin.Asked }) Assert.True(times is 1 or 2, $"Each step is to be done once or twice: {cost}");
                cost = cost with { Java = Once, Kotlin = Once, Jdks = 0 };
                foreach (string of in new[] { root, Link }) Assert.True(JavaHas().Contains(JsonEncodedText.Encode(Path.Combine(of, "lib", "added.jar")).ToString(), StringComparison.OrdinalIgnoreCase), "the Java server lacks the library");
                using JsonDocument kotlinHas = JsonDocument.Parse(File.ReadAllText(kotlinFile));
                Assert.Equal(2, kotlinHas.RootElement.GetProperty("libraries").EnumerateArray().Count(library => library.GetProperty("name").GetString()!.StartsWith("g:added:1", StringComparison.Ordinal)));
            }
            TestContext.Current.TestOutputHelper?.WriteLine($"{change}, link {hasLink}: {cost}; Java's file has {new FileInfo(javaFile).Length} bytes, Kotlin's {new FileInfo(kotlinFile).Length}");
            Assert.Equal((row.Costs, row.IsJavaAnother, row.IsKotlinAnother), (cost, JavaHas() != javaHad, File.ReadAllText(kotlinFile) != kotlinHad));
            // The tree is of the models there are, and looks as one made anew from them.
            WorkspaceSnapshot[] links = [.. session.Linked.Builds.Where(build => build.IsLink).Select(build => build.Snapshot)];
            Assert.True(window.Explorer.IsMarkedBy(session.Snapshot, links));
            ExplorerView anew = new();
            anew.Load(root, null);
            try
            {
                await anew.UpdateAsync(session.Snapshot, links);
                var rows = RowsOf(anew);
                Assert.Equal(rows, RowsOf(window.Explorer));
                Assert.Equal(hasLink ? 2 : 1, rows.Count(row => row.Kind == JvmFolder.Module));
                Assert.Equal((hasLink ? 2 : 1) + (change.StartsWith("a source root", StringComparison.Ordinal) || change.StartsWith("five files", StringComparison.Ordinal) ? 1 : 0), rows.Count(row => row is { Kind: JvmFolder.SourceRoot, Detail: "sources" }));
            }
            finally { anew.Unload(); }
            // The servers had something to be asked about.
            Assert.NotEmpty(java.Names);
            Assert.Contains("library", stand.Has);
        }
        finally
        {
            TaskCompletionSource closed = new();
            window.Closed += (_, _) => closed.TrySetResult();
            window.Close();
            await closed.Task.WaitAsync(TimeSpan.FromSeconds(30) * TestRun.TimeScale, CancellationToken.None);
            java.Forget();
        }
    }
}
