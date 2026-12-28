using Avalonia.Headless.XUnit;
using Passenger.Core;
using Passenger.Text;
using WayfarerWanderer.App;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>The window's Kotlin server, by a server made by hand that reads the real file: which projects it is given the model of, and when. No build tool and no server runs.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed partial class KotlinCutoverTests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    /// <summary>A window on a trusted folder, whose imports and Kotlin servers are made by hand.</summary>
    private sealed class Setting : IAsyncDisposable
    {
        public Setting(string? buildFile = "settings.gradle", bool isTrusted = true)
        {
            Root = TestFolders.Create("wayfarer-cutover-");
            if (buildFile is not null) File.WriteAllText(Path.Combine(Root, buildFile), "");
            Source = Path.Combine(Directory.CreateDirectory(Path.Combine(Root, "src")).FullName, "Main.kt");
            File.WriteAllText(Source, "fun main() {}\n");
            if (isTrusted) WorkspaceTrust.Trust(Root);
            Window = EditorApplication.CreateWindow(null);
            Models = new() { Setting = this };
            Window.WorkspaceImporter = () => Models;
            Window.KotlinServer = Stand.Install;
            Window.Show();
        }

        public string Root { get; }

        public string Source { get; }

        public KotlinStandIn Stand { get; } = new();

        public Held Models { get; }

        public EditorWindow Window { get; }

        public string? State => Window.LanguageShown;

        public async Task OpenAsync(params string[] libraries)
        {
            Models.Answers.Libraries = libraries;
            await Window.OpenWorkspaceAsync(Root, Cancel);
        }

        /// <summary>Opens the file, which asks for the server already, and asks for it.</summary>
        public Task<JvmLanguageClient> AskAsync()
        {
            if (Window.SourcePath != Source) Window.OpenSource(Source);
            return Window.LanguageSession.ClientAsync(Source, Cancel);
        }

        /// <summary>What the first server was told of texts.</summary>
        public string[] Texts => [.. Stand.Server(0).Sent.Where(sent => sent.TryGetProperty("method", out var method) && method.GetString()!.StartsWith("textDocument/did", StringComparison.Ordinal)).Select(sent => sent.GetRawText())];

        public async Task ImportAsync(params string[] libraries)
        {
            Models.Answers.Libraries = libraries;
            await Window.Session!.ReimportAsync();
        }

        public Task HasAsync(string? model, string what) => Wait.UntilAsync(() => Stand.Has == model && Window.LanguageSession.KotlinState is not { IsWorking: true }, what, now: () => $"{Stand.Has} {State}", cancel: Cancel);

        public async ValueTask DisposeAsync()
        {
            // The test may go on from within the end of a server's start, which it waited for. The window waits for that end too, and is told of it only after the test, whose own end waits
            // for the window: so that is let end first.
            await Task.Yield();
            Window.Close();
            WorkspaceTrust.TakeBack(Root);
        }
    }

    /// <summary>An importer that can be held, and can fail.</summary>
    private sealed class Held : IWorkspaceImporter
    {
        public required Setting Setting { get; init; }

        public KotlinExportWritingTests.Models Answers { get; } = new();

        public Func<Task> Before { get; set; } = () => Task.CompletedTask;

        public async Task<WorkspaceCandidate> EvaluateAsync(string workspaceRoot, long generation, CancellationToken cancellationToken)
        {
            await Before().WaitAsync(cancellationToken);
            WorkspaceCandidate made = await Answers.EvaluateAsync(workspaceRoot, generation, cancellationToken);
            JvmModule app = made.Snapshot.Modules[0];
            JvmSourceSet main = app.SourceSets[0];
            return new(made.Snapshot with { Modules = [app with { SourceSets = [main with { Roots = [new(Path.Combine(workspaceRoot, "src"), JvmSourceKind.MainKotlin), .. main.Roots] }] }, .. made.Snapshot.Modules.Skip(1)] });
        }

        public void Is(JvmBuildSystem system) => Answers.As = made => made with { BuildSystem = system };
    }

    [Theory]
    [InlineData(JvmBuildSystem.Gradle, false, true, null)]
    [InlineData(JvmBuildSystem.Maven, false, true, null)]
    [InlineData(JvmBuildSystem.Idea, true, false, "It reads this project itself: Wayfarer does not have all that IntelliJ's own build tells the Kotlin compiler.")]
    [InlineData(null, true, true, null)]
    [InlineData(null, false, false, "It reads this folder itself: there is no Gradle or Maven build in it.")]
    public void TheRouteIsOfWhatBuildsTheProject(JvmBuildSystem? system, bool hasBuildFile, bool isGiven, string? why)
    {
        KotlinModelRoute route = KotlinModelRoute.Of(system, hasBuildFile);
        Assert.Equal((isGiven, why), (route.IsGiven, route.Why));
    }

    /// <summary>The words of 36acaaca, for a project IntelliJ builds itself; a Gradle project beside it is given its model.</summary>
    [AvaloniaTheory]
    [InlineData(JvmBuildSystem.Idea)]
    [InlineData(JvmBuildSystem.Gradle)]
    [InlineData(JvmBuildSystem.Maven)]
    public async Task EachProjectsServerIsToldByItsRoute(JvmBuildSystem system)
    {
        await using Setting on = new(system == JvmBuildSystem.Idea ? null : "settings.gradle");
        on.Models.Is(system);
        await on.OpenAsync("good");
        JvmLanguageClient client = await on.AskAsync();
        await on.HasAsync(system == JvmBuildSystem.Idea ? "own" : "good", "the server to start");
        await on.ImportAsync("better");
        if (system == JvmBuildSystem.Idea)
        {
            await Wait.UntilAsync(() => on.Stand.Options(0).Length == 2, "the reload", cancel: Cancel);
            // The index is named as it starts; a reload keeps it.
            string[] options = on.Stand.Options(0);
            Assert.Equal(["bundles", "indexDir"], System.Text.Json.JsonDocument.Parse(options[0]).RootElement.EnumerateObject().Select(one => one.Name));
            Assert.Equal("""{"bundles":[]}""", options[1]);
            Assert.Null(on.Window.LanguageSession.KotlinState);
            await Wait.UntilAsync(() => on.State == "Kotlin", "the server to be ready", now: () => on.State ?? "", cancel: Cancel);
            Assert.Contains("It reads this project itself: Wayfarer does not have all that IntelliJ's own build tells the Kotlin compiler.", on.Window.LanguageTip, StringComparison.Ordinal);
        }
        else
        {
            await on.HasAsync("better", "the newer model");
            string[] told = on.Stand.Options(0);
            string uri = new Uri(KotlinStandIn.FolderIn(told[0])!).AbsoluteUri;
            string model = $$"""{"bundles":[],"projects":[{"type":"json","path":"{{uri}}"}]""";
            Assert.Equal(2, told.Length);
            Assert.StartsWith(model + ",\"indexDir\":", told[0], StringComparison.Ordinal);
            Assert.Equal(model + "}", told[1]);
            Assert.DoesNotContain("itself", on.Window.LanguageTip, StringComparison.Ordinal);
        }
        Assert.Equal(1, on.Stand.Count);
        Assert.Same(client, on.Window.LanguageSession.Running("kotlin"));
    }

    [AvaloniaFact]
    public async Task AStartWaitsForTheImportThatRuns()
    {
        await using Setting on = new();
        await on.OpenAsync("old");
        TaskCompletionSource read = new();
        on.Models.Before = () => read.Task;
        Task again = on.ImportAsync("new");
        await Wait.UntilAsync(() => on.Window.Session!.IsImporting, "the import", cancel: Cancel);
        Task<JvmLanguageClient> asked = on.AskAsync();
        await Wait.UntilAsync(() => on.State == "Kotlin · Starting…", "the start to be shown", now: () => on.State ?? "", cancel: Cancel);
        Assert.Equal(0, on.Stand.Count);
        read.SetResult();
        await asked;
        await again;
        await on.HasAsync("new", "the server to have the new model");
        Assert.Equal((1, 1), (on.Stand.Count, on.Stand.Options(0).Length));
    }

    [AvaloniaFact]
    public async Task WithNoModelThereIsNoServerUntilThereIsOne()
    {
        await using Setting on = new();
        on.Models.Before = () => throw new InvalidDataException("bad build");
        await Record.ExceptionAsync(() => on.OpenAsync("good"));
        on.Window.OpenSource(on.Source);
        await Assert.ThrowsAsync<KotlinAnswerNotCurrentException>(on.AskAsync);
        await Wait.UntilAsync(() => on.State == "Kotlin · No model", "the reason to be shown", now: () => on.State ?? "", cancel: Cancel);
        Assert.Contains("The project has no model that may be given to the Kotlin server", on.Window.LanguageTip, StringComparison.Ordinal);
        Assert.Equal(0, on.Stand.Count);
        on.Models.Before = () => Task.CompletedTask;
        await on.ImportAsync("good");
        await on.HasAsync("good", "the server to start by itself");
        Assert.Equal(1, on.Stand.Count);
        await Wait.UntilAsync(() => on.State == "Kotlin", "nothing more to be said", now: () => on.State ?? "", cancel: Cancel);
    }

    [AvaloniaFact]
    public async Task AModelReadWhileTheServerStartsEndsInForce()
    {
        await using Setting on = new();
        await on.OpenAsync("first");
        TaskCompletionSource started = new();
        on.Stand.Starting = () => started.Task;
        Task<JvmLanguageClient> asked = on.AskAsync();
        await Wait.UntilAsync(() => on.Stand.Count == 1, "the server to be asked to start", cancel: Cancel);
        await on.ImportAsync("second");
        started.SetResult();
        await asked;
        await on.HasAsync("second", "the newest model");
        Assert.Equal((1, false), (on.Stand.Count, on.Window.LanguageSession.KotlinState!.IsStale));
    }

    [AvaloniaFact]
    public async Task AReloadKeepsTheServerAndUnsavedText()
    {
        await using Setting on = new();
        await on.OpenAsync("good");
        await on.AskAsync();
        on.Window.Editor.Document.Edit([new TextEdit(0, 0, "val unsaved = 1\n")], on.Window.Editor.Selections, on.Window.Editor.Selections);
        await on.AskAsync();
        await on.HasAsync("good", "the server to start");
        string[] before = on.Texts;
        await on.ImportAsync("better");
        await on.HasAsync("better", "the newer model");
        await on.AskAsync();
        Assert.StartsWith("val unsaved = 1", on.Window.Editor.Document.Snapshot.ToString(), StringComparison.Ordinal);
        Assert.Contains("val unsaved = 1", before[^1], StringComparison.Ordinal);
        Assert.Equal(before, on.Texts);
        Assert.Equal(1, on.Stand.Count);
    }

    /// <summary>A project that comes by a Gradle build is given to a new server, once: the one that reads the folder itself is let go.</summary>
    [AvaloniaFact]
    public async Task AnotherRouteTakesOneNewServer()
    {
        await using Setting on = new(buildFile: null);
        on.Models.Is(JvmBuildSystem.Idea);
        await on.OpenAsync("good");
        await on.AskAsync();
        await on.HasAsync("own", "the server to read the folder itself");
        on.Models.Is(JvmBuildSystem.Gradle);
        await on.ImportAsync("given");
        await on.HasAsync("given", "a new server with the model");
        Assert.True(on.Stand.Server(0).HasExited);
        Assert.Equal((2, 1), (on.Stand.Count, on.Stand.Options(1).Length));
        Assert.Contains(on.Stand.Server(1).Sent, sent => sent.TryGetProperty("method", out var method) && method.GetString() == "textDocument/didOpen");
    }

    [AvaloniaFact]
    public async Task AServerTooOldIsNotStartedAndAnotherIsOffered()
    {
        await using Setting on = new();
        (on.Stand.Home, on.Stand.Version) = ("old", "271.2085.0");
        await on.OpenAsync("good");
        const string refusal = "The Kotlin language server 271.2085.0 is too old to take a project's model from Wayfarer. It needs 271.3588 or later.";
        Assert.Equal(refusal, (await Assert.ThrowsAsync<KotlinLanguageServerUnusableException>(on.AskAsync)).Message);
        await Wait.UntilAsync(() => on.State == "Kotlin · Too old", "the state", now: () => on.State ?? "", cancel: Cancel);
        Assert.Equal((0, true, refusal, "Update JetBrains kotlin-lsp"), (on.Stand.Count, on.Window.LanguageServerBanner.IsVisible, on.Window.LanguageServerBannerText.Text, on.Window.DownloadLanguageServerButton.Content));
        string? replaced = null;
        on.Window.DownloadLanguageServer = (_, expired, _, _) =>
        {
            (replaced, on.Stand.Home, on.Stand.Version) = (expired, "new", "271.3588.0");
            return Task.FromResult<string?>("new");
        };
        await on.Window.DownloadMissingLanguageServerAsync();
        await on.HasAsync("good", "the new server to start");
        Assert.Equal(("old", false), (replaced, on.Window.LanguageServerBanner.IsVisible));
    }

    /// <summary>A build that made a folder the model waited for has the server read the model again; one that made nothing asks nothing of it.</summary>
    [AvaloniaFact]
    public async Task ABuildThatMadeWhatWasAwaitedIsTold()
    {
        await using Setting on = new();
        string generated = Path.Combine(on.Root, "build", "generated");
        on.Models.Answers.As = made => made with { Modules = [made.Modules[0] with { SourceSets = [made.Modules[0].SourceSets[0] with { Roots = [new(generated, JvmSourceKind.Generated)] }] }] };
        await on.OpenAsync("good");
        await on.AskAsync();
        await on.HasAsync("good", "the server to start");
        // There is no wrapper here: the build fails, as one does that generated before it failed.
        await on.Window.Session!.BuildAsync(".", cancellationToken: Cancel);
        await on.Window.LanguageSession.TakeBuiltAsync(Cancel);
        Assert.Single(on.Stand.Options(0));
        Directory.CreateDirectory(generated);
        await on.Window.Session!.BuildAsync(".", cancellationToken: Cancel);
        await Wait.UntilAsync(() => on.Stand.Options(0).Length == 2, "the server to be told of the folder", cancel: Cancel);
        await on.HasAsync("good", "the model again");
        await on.Window.Session!.BuildAsync(".", cancellationToken: Cancel);
        await on.Window.LanguageSession.TakeBuiltAsync(Cancel);
        Assert.Equal(2, on.Stand.Options(0).Length);
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ClosingWhileItStartsOrReloadsLeavesNoFile(bool starts)
    {
        await using Setting on = new();
        await on.OpenAsync("good");
        TaskCompletionSource held = new();
        if (starts) on.Stand.Starting = () => held.Task;
        Task<JvmLanguageClient> asked = on.AskAsync();
        await Wait.UntilAsync(() => on.Stand.Count == 1 && on.Stand.Options(0).Length == 1, "the server to be started", cancel: Cancel);
        string folder = KotlinStandIn.FolderIn(on.Stand.Options(0)[0])!;
        Assert.True(File.Exists(Path.Combine(folder, "workspace.json")));
        if (!starts)
        {
            await asked;
            await on.HasAsync("good", "the server to start");
            UnawaitedWork.Observe(on.ImportAsync("better"));
        }
        await on.Window.OpenWorkspaceAsync(TestFolders.Create("wayfarer-cutover-other-"), Cancel);
        await Wait.UntilAsync(() => !Directory.Exists(folder) && on.Stand.Server(0).HasExited, "the file and the server to go", cancel: Cancel);
        if (starts) await Assert.ThrowsAnyAsync<OperationCanceledException>(() => asked);
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AFolderThatIsNotTrustedStartsNothing(bool isTrusted)
    {
        await using Setting on = new(isTrusted: isTrusted);
        await on.OpenAsync("good");
        if (isTrusted) await on.AskAsync();
        else await Assert.ThrowsAsync<UntrustedFolderException>(on.AskAsync);
        Assert.Equal((isTrusted ? 1 : 0, isTrusted), (on.Stand.Count, on.Window.LanguageSession.KotlinState is not null));
    }

    [Fact]
    public Task NoServerOfAGradleProjectStartsWithoutItsModel() => KotlinExportWritingTests.InAsync(async project =>
    {
        WorkspaceSnapshot snapshot = (await project.ImportAsync("good")).Snapshot;
        KotlinStandIn stand = new();
        await Assert.ThrowsAsync<InvalidOperationException>(() => JvmLanguageClient.StartAsync(project.Root, "kotlin", new(stand.Install(), KotlinModelRoute.NoBuild, null), Cancel, snapshot));
        await Assert.ThrowsAsync<InvalidOperationException>(() => JvmLanguageClient.StartAsync(project.Root, "kotlin", new(stand.Install(), KotlinModelRoute.Given, null), Cancel, snapshot));
        await Assert.ThrowsAsync<InvalidOperationException>(() => JvmLanguageClient.StartAsync(project.Root, "kotlin", Cancel));
        Assert.Equal(0, stand.Count);
        // By a route that is named, and by the session.
        await using (await JvmLanguageClient.StartAsync(project.Root, "kotlin", new(stand.Install(), KotlinModelRoute.NoBuild, null), Cancel)) Assert.Equal("own", stand.Has);
        await using JvmLanguageSession session = new(project.Root, "", null, (_, _) => throw new InvalidOperationException(), _ => null, _ => null, project.Session) { KotlinServer = stand.Install };
        await using (await session.StartKotlinAsync(null, Cancel)) Assert.Equal((2, "good"), (stand.Count, stand.Has));
    });
}
