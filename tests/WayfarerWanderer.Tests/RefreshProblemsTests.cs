using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Passenger.Core;
using Passenger.Text;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Docking;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>Refresh Problems for JVM projects: action wiring, greyed WhyNot states, disk reread without overwriting
/// unsaved edits, conditional build reload only when build inputs changed, Java and Kotlin re-analysis without stale
/// problems or lost valid ones, non-stacking repeated presses, cancellation on close/workspace switch, Workspace Trust
/// enforcement, delayed background checking ring, and real JDT LS bundle execution.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed class RefreshProblemsTests : IDisposable
{
    private readonly List<string> folders = [];
    private readonly List<string> trusted = [];
    private readonly bool startedServersBefore = EditorWindow.StartsLanguageServersOnOpen;

    public RefreshProblemsTests()
    {
        EditorWindow.StartsLanguageServersOnOpen = false;
    }

    public void Dispose()
    {
        EditorWindow.StartsLanguageServersOnOpen = startedServersBefore;
        foreach (string folder in trusted)
        {
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(folder));
        }
        foreach (string folder in folders)
        {
            try
            {
                TestFolders.Delete(folder);
            }
            catch (IOException)
            {
                // A watcher still releasing its handle.
            }
        }
    }

    private string NewFolder(string prefix, bool trust)
    {
        string root = TestFolders.Create(prefix);
        folders.Add(root);
        if (trust)
        {
            WorkspaceTrust.Trust(root);
            trusted.Add(root);
        }
        return root;
    }

    private static string WriteFile(string root, string relative, string content)
    {
        string path = Path.Combine(root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return PathNames.Canonical(path);
    }

    private static JvmDiagnostic Error(string path, int line, string message, string code = "E1") =>
        new(path, line, 0, line, 5, JvmDiagnosticSeverity.Error, message, code);

    private static object PublishParams(string path, params (int Line, string Message, string Code)[] items) => new
    {
        uri = new Uri(path).AbsoluteUri,
        diagnostics = items.Select(item => new
        {
            range = new { start = new { line = item.Line, character = 0 }, end = new { line = item.Line, character = 5 } },
            severity = 1,
            code = item.Code,
            message = item.Message,
        }).ToArray(),
    };

    private static JsonElement DocumentDiagnosticReport(params (int Line, string Message, string Code)[] items) =>
        JsonSerializer.SerializeToElement(new
        {
            kind = "full",
            items = items.Select(item => new
            {
                range = new { start = new { line = item.Line, character = 0 }, end = new { line = item.Line, character = 5 } },
                severity = 1,
                code = item.Code,
                message = item.Message,
            }).ToArray(),
        });

    private static void EditDocument(TextDocument document, string text) =>
        document.Edit([new TextEdit(0, document.Snapshot.Length, text)],
            SelectionSet.Single(0), SelectionSet.Single(0));

    private static void Settle(EditorWindow window)
    {
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    private static bool HasRing(Button button) => button.Content is Panel { Children: [_, WorkingRing] };

    private static void Picture(EditorWindow window, string name)
    {
        if (Environment.GetEnvironmentVariable("WAYFARER_TEST_OUTPUT") is { Length: > 0 } folder)
        {
            Directory.CreateDirectory(folder);
            using WriteableBitmap? frame = window.CaptureRenderedFrame();
            frame!.Save(Path.Combine(folder, name), PngBitmapEncoderOptions.Default);
        }
    }

    private sealed class CountingImporter(string pomPath, params string[] sourceRoots) : IWorkspaceImporter
    {
        public int ImportCalls { get; private set; }

        public Task<WorkspaceCandidate> EvaluateAsync(string workspaceRoot, long generation, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ImportCalls++;
            FileInfo info = new(pomPath);
            JvmBuildInput input = info.Exists
                ? new(pomPath, new DateTimeOffset(info.LastWriteTimeUtc).ToUnixTimeMilliseconds(), info.Length)
                : new(pomPath, -1, -1);
            JvmSourceRoot[] roots = [.. sourceRoots.Select(r => new JvmSourceRoot(r, r.Contains("kotlin", StringComparison.OrdinalIgnoreCase) ? JvmSourceKind.MainKotlin : JvmSourceKind.MainJava))];
            JvmToolchain none = new(null, null, null);
            JvmModule module = new("app", "app", workspaceRoot, none, none, none, [], []) { Key = TestKeys.Module("app"), SourceSets = [HandModels.MainSet("app", roots)] };
            WorkspaceSnapshot snapshot = new(generation, workspaceRoot, JvmBuildSystem.Maven, pomPath, none, [module])
            {
                BuildInputs = [input],
            };
            return Task.FromResult(new WorkspaceCandidate(snapshot));
        }
    }

    [AvaloniaFact]
    public async Task ActionIsRegisteredInRegistryMainMenuFindActionAndToolbarWithConcreteWhyNot()
    {
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Width = 1000;
        window.Height = 700;
        window.Show();
        try
        {
            // Registered in ActionRegistry, placed in MainMenuPlaces under Code, and searchable in Find Action.
            IdeAction? action = window.Actions.Registry[AppActions.RefreshProblems];
            Assert.NotNull(action);
            Assert.Equal("Refresh Problems", action.Title);
            Assert.Contains(MainMenuPlaces.Of(AppActions.RefreshProblems), place => place.Path == "Code");
            Assert.Contains(window.Actions.Registry.Find("Refresh Problems"), found => found.Id == AppActions.RefreshProblems);
            Assert.Contains(window.Actions.Registry.Find("Reanalyse"), found => found.Id == AppActions.RefreshProblems);

            window.ToolDock.Show(ToolWindowIds.Problems);
            Settle(window);
            Button refresh = window.ProblemsTool.Refresh;

            // No folder open -> greyed with Refusals.NoFolder.
            Assert.Equal(Refusals.NoFolder, window.Actions.Registry.WhyNot(AppActions.RefreshProblems, window.Actions.Registry.Context()));
            Assert.False(refresh.IsEnabled);
            Assert.Contains(Refusals.NoFolder, ToolTip.GetTip(refresh) as string ?? string.Empty, StringComparison.Ordinal);

            // Untrusted folder -> greyed with Refusals.Untrusted.
            string untrusted = NewFolder("wayfarer-refresh-untrusted-", trust: false);
            await window.OpenWorkspaceAsync(untrusted, TestContext.Current.CancellationToken);
            Settle(window);
            Assert.Equal(Refusals.Untrusted, window.Actions.Registry.WhyNot(AppActions.RefreshProblems, window.Actions.Registry.Context()));
            Assert.False(refresh.IsEnabled);
            Assert.Contains(Refusals.Untrusted, ToolTip.GetTip(refresh) as string ?? string.Empty, StringComparison.Ordinal);

            // Trusted folder without a running language server -> greyed with concrete WhyNot.
            string trustedRoot = NewFolder("wayfarer-refresh-trusted-", trust: true);
            string pom = WriteFile(trustedRoot, "pom.xml", "<project/>");
            window.WorkspaceImporter = () => new CountingImporter(pom, Path.Combine(trustedRoot, "src/main/java"));
            await window.OpenWorkspaceAsync(trustedRoot, TestContext.Current.CancellationToken);
            Settle(window);
            Assert.Equal("No Java or Kotlin language server is running", window.Actions.Registry.WhyNot(AppActions.RefreshProblems, window.Actions.Registry.Context()));
            Assert.False(refresh.IsEnabled);

            // Running language server -> enabled.
            TestLanguageSession.Install(window, trustedRoot, "java");
            Settle(window);
            Assert.Null(window.Actions.Registry.WhyNot(AppActions.RefreshProblems, window.Actions.Registry.Context()));
            Assert.True(refresh.IsEnabled);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task RefreshRereadsCleanDiskFilesPreservesUnsavedTextAndReplacesStaleJavaProblems()
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        string root = NewFolder("wayfarer-refresh-java-", trust: true);
        string pom = WriteFile(root, "pom.xml", "<project/>");
        string cleanFile = WriteFile(root, "src/main/java/Clean.java", "class Clean { int x = 1; }\n");
        string dirtyFile = WriteFile(root, "src/main/java/Dirty.java", "class Dirty { int a = 1; }\n");
        string staleFixed = WriteFile(root, "src/main/java/Fixed.java", "class Fixed {}\n");
        string validClosed = WriteFile(root, "src/main/java/ValidClosed.java", "class ValidClosed { int bad = \"nope\"; }\n");

        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Width = 1000;
        window.Height = 700;
        window.WorkspaceImporter = () => new CountingImporter(pom, Path.Combine(root, "src/main/java"));
        window.Show();
        try
        {
            await window.OpenWorkspaceAsync(root, cancel);

            TaskCompletionSource buildEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource buildRelease = new(TaskCreationOptions.RunContinuationsAsynchronously);
            InMemoryLanguageTransport? transport = null;
            transport = TestLanguageSession.Install(window, root, "java", async (method, _, token) =>
            {
                if (method == "java/buildWorkspace")
                {
                    buildEntered.TrySetResult();
                    await buildRelease.Task.WaitAsync(token);
                    // Re-publish valid closed error and newly broken clean file; omit staleFixed so it clears.
                    transport!.RaiseNotification("textDocument/publishDiagnostics", PublishParams(validClosed, (0, "Type mismatch in ValidClosed", "J1")));
                    transport.RaiseNotification("textDocument/publishDiagnostics", PublishParams(cleanFile, (0, "Type mismatch in Clean", "J2")));
                    return TestLanguageSession.Json("1");
                }
                return null;
            });

            window.OpenSource(cleanFile);
            window.OpenSource(dirtyFile);

            // Make unsaved edit in Dirty.java, then change BOTH Clean.java and Dirty.java on disk outside the app.
            EditDocument(window.FindOpenDocument(dirtyFile)!, "class Dirty { int unsavedEdit = 42; }\n");
            Assert.True(window.ShownDocument!.IsModified);
            File.WriteAllText(cleanFile, "class Clean { int brokenFromDisk = \"bad\"; }\n");
            File.WriteAllText(dirtyFile, "class Dirty { int diskOverwriteAttempt = 999; }\n");

            // Seed pre-refresh diagnostics: one stale (Fixed.java) and one valid (ValidClosed.java).
            window.ApplyDiagnostics(staleFixed, [Error(staleFixed, 0, "Old error in Fixed")]);
            window.ApplyDiagnostics(validClosed, [Error(validClosed, 0, "Type mismatch in ValidClosed", "J1")]);
            window.ToolDock.Show(ToolWindowIds.Problems);
            Settle(window);

            // Capture idle toolbar picture before refreshing.
            Picture(window, "problems-refresh-idle.png");
            Assert.False(HasRing(window.ProblemsTool.Refresh));

            List<string> stages = [];
            string? told = null;
            window.Actions.Registry.Work.Changed += (_, change) =>
            {
                if (change.Work.Id == AppActions.RefreshProblems && !change.Ended)
                {
                    stages.Add(change.Work.Stage);
                }
            };
            window.Actions.Registry.Work.Told += (_, said) => told = said.Said;

            // Click Refresh in Problems' toolbar.
            window.ProblemsTool.Refresh.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await buildEntered.Task.WaitAsync(cancel);
            Settle(window);

            // While refreshing: ring is turning on Refresh button; capture refreshing toolbar picture.
            Assert.True(HasRing(window.ProblemsTool.Refresh));
            Assert.True(ActionButtons.IsWorking(window.ProblemsTool.Refresh));
            Picture(window, "problems-refresh-working.png");

            buildRelease.TrySetResult();
            await Wait.UntilAsync(() => window.Actions.Registry.Work.Of(AppActions.RefreshProblems) is null,
                "Refresh Problems to complete", cancel: cancel);
            Settle(window);

            // Clean file reloaded from disk; dirty file preserved its unsaved editor text.
            Assert.Equal("class Clean { int brokenFromDisk = \"bad\"; }\n", window.FindOpenDocument(cleanFile)!.Snapshot.ToString());
            Assert.Equal("class Dirty { int unsavedEdit = 42; }\n", window.FindOpenDocument(dirtyFile)!.Snapshot.ToString());
            Assert.True(window.FindOpenDocument(dirtyFile)!.IsModified);
            Assert.False(window.FindOpenDocument(cleanFile)!.IsModified);

            // Both open files' current text (reloaded clean + unsaved dirty) were sent to the server.
            Assert.Equal("class Clean { int brokenFromDisk = \"bad\"; }\n", window.SentSourceFor(cleanFile)?.Text);
            Assert.Equal("class Dirty { int unsavedEdit = 42; }\n", window.SentSourceFor(dirtyFile)?.Text);

            // Stages, outcome, ring stopped, stale cleared, valid kept, new added.
            Assert.Equal(["Looking at the files on disk again", "Checking problems again"], stages);
            Assert.Equal("Problems refreshed: 2 errors", told);
            Assert.False(HasRing(window.ProblemsTool.Refresh));
            Assert.False(ActionButtons.IsWorking(window.ProblemsTool.Refresh));
            Assert.DoesNotContain(window.ProblemsTool.Items, d => PathNames.Same(d.Path, staleFixed));
            Assert.Contains(window.ProblemsTool.Items, d => PathNames.Same(d.Path, validClosed) && d.Message == "Type mismatch in ValidClosed");
            Assert.Contains(window.ProblemsTool.Items, d => PathNames.Same(d.Path, cleanFile) && d.Message == "Type mismatch in Clean");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task RefreshReloadsBuildOnlyWhenInputsChanged()
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        string root = NewFolder("wayfarer-refresh-inputs-", trust: true);
        string pom = WriteFile(root, "pom.xml", "<project><version>1</version></project>\n");
        string java = WriteFile(root, "src/main/java/Main.java", "class Main {}\n");
        CountingImporter importer = new(pom, Path.Combine(root, "src/main/java"));

        EditorWindow window = EditorApplication.CreateWindow(null);
        window.WorkspaceImporter = () => importer;
        window.Show();
        try
        {
            await window.OpenWorkspaceAsync(root, cancel);
            Assert.Equal(1, importer.ImportCalls);

            int buildWorkspaceCalls = 0;
            TestLanguageSession.Install(window, root, "java", (method, _, _) =>
            {
                if (method == "java/buildWorkspace") buildWorkspaceCalls++;
                return Task.FromResult<JsonElement?>(TestLanguageSession.Json("1"));
            });

            // 1. Inputs unchanged -> no reimport!
            List<string> firstStages = [];
            window.Actions.Registry.Work.Changed += (_, change) =>
            {
                if (change.Work.Id == AppActions.RefreshProblems && !change.Ended) firstStages.Add(change.Work.Stage);
            };
            await window.RefreshProblemsAsync();
            Assert.Equal(1, importer.ImportCalls);
            Assert.Equal(1, buildWorkspaceCalls);
            Assert.DoesNotContain("Reloading changed build files", firstStages);

            // 2. Modify pom.xml on disk -> reimports build AND reports reload stage!
            File.WriteAllText(pom, "<project><version>2-changed-length</version></project>\n");
            firstStages.Clear();
            await window.RefreshProblemsAsync();
            Assert.Equal(2, importer.ImportCalls);
            Assert.Equal(2, buildWorkspaceCalls);
            Assert.Contains("Reloading changed build files", firstStages);

            // 3. Refresh again without further pom.xml changes -> no third import!
            firstStages.Clear();
            await window.RefreshProblemsAsync();
            Assert.Equal(2, importer.ImportCalls);
            Assert.Equal(3, buildWorkspaceCalls);
            Assert.DoesNotContain("Reloading changed build files", firstStages);
            // The import found the model there was, whose own stamps are the first file's.
            Assert.Equal((1, 2), (window.Session!.Snapshot!.Generation, window.Session.Imports.Taken));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task RefreshPullsKotlinDiagnosticsForOpenAndClosedFilesAndClearsDeletedOnes()
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        string root = NewFolder("wayfarer-refresh-kotlin-", trust: true);
        string pom = WriteFile(root, "pom.xml", "<project/>");
        string openKt = WriteFile(root, "src/main/kotlin/Open.kt", "fun ok(): Int = 1\n");
        string closedKt = WriteFile(root, "src/main/kotlin/Closed.kt", "fun bad(): Int = \"nope\"\n");
        string deletedKt = PathNames.Canonical(Path.Combine(root, "src/main/kotlin/Deleted.kt"));

        EditorWindow window = EditorApplication.CreateWindow(null);
        window.WorkspaceImporter = () => new CountingImporter(pom, Path.Combine(root, "src/main/kotlin"));
        window.Show();
        try
        {
            await window.OpenWorkspaceAsync(root, cancel);

            List<string> pulledPaths = [];
            TestLanguageSession.Install(window, root, "kotlin", (method, request, _) =>
            {
                if (method == "textDocument/diagnostic")
                {
                    string uri = request.GetProperty("params").GetProperty("textDocument").GetProperty("uri").GetString()!;
                    string path = PathNames.Canonical(new Uri(uri).LocalPath);
                    pulledPaths.Add(path);
                    if (PathNames.Same(path, openKt))
                    {
                        return Task.FromResult<JsonElement?>(DocumentDiagnosticReport((0, "Unsaved Kotlin mismatch", "K1")));
                    }
                    if (PathNames.Same(path, closedKt))
                    {
                        return Task.FromResult<JsonElement?>(DocumentDiagnosticReport((0, "Closed Kotlin mismatch", "K2")));
                    }
                }
                return Task.FromResult<JsonElement?>(DocumentDiagnosticReport());
            }, hasDocumentDiagnostics: true);

            window.OpenSource(openKt);
            EditDocument(window.FindOpenDocument(openKt)!, "fun unsaved(): Int = \"bad\"\n");

            // Seed a stale diagnostic for a closed Kotlin file that no longer exists on disk.
            window.ApplyDiagnostics(deletedKt, [Error(deletedKt, 0, "Stale deleted error")]);

            await window.RefreshProblemsAsync();

            Assert.Contains(openKt, pulledPaths, PathNames.Comparer);
            Assert.Contains(closedKt, pulledPaths, PathNames.Comparer);
            Assert.DoesNotContain(deletedKt, pulledPaths, PathNames.Comparer);

            // Unsaved text preserved; deleted file cleared; both open and closed errors reported.
            Assert.Equal("fun unsaved(): Int = \"bad\"\n", window.FindOpenDocument(openKt)!.Snapshot.ToString());
            Assert.DoesNotContain(window.ProblemsTool.Items, d => PathNames.Same(d.Path, deletedKt));
            Assert.Contains(window.ProblemsTool.Items, d => PathNames.Same(d.Path, openKt) && d.Message == "Unsaved Kotlin mismatch");
            Assert.Contains(window.ProblemsTool.Items, d => PathNames.Same(d.Path, closedKt) && d.Message == "Closed Kotlin mismatch");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task RepeatedPressesDoNotStackUpWork()
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        string root = NewFolder("wayfarer-refresh-nostack-", trust: true);
        string pom = WriteFile(root, "pom.xml", "<project/>");
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.WorkspaceImporter = () => new CountingImporter(pom, Path.Combine(root, "src/main/java"));
        window.Show();
        try
        {
            await window.OpenWorkspaceAsync(root, cancel);
            int calls = 0;
            TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TestLanguageSession.Install(window, root, "java", async (method, _, token) =>
            {
                if (method == "java/buildWorkspace")
                {
                    Interlocked.Increment(ref calls);
                    entered.TrySetResult();
                    await release.Task.WaitAsync(token);
                    return TestLanguageSession.Json("1");
                }
                return null;
            });

            window.ToolDock.Show(ToolWindowIds.Problems);
            Settle(window);

            // First press starts the refresh.
            window.ProblemsTool.Refresh.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await entered.Task.WaitAsync(cancel);

            // Second and third presses while running must be refused and must NOT start another server request.
            string? secondRefusal = window.Actions.Registry.Run(AppActions.RefreshProblems);
            Assert.NotNull(secondRefusal);
            Assert.StartsWith("Already under way:", secondRefusal, StringComparison.Ordinal);
            window.ProblemsTool.Refresh.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(1, Volatile.Read(ref calls));

            release.TrySetResult();
            await Wait.UntilAsync(() => window.Actions.Registry.Work.Of(AppActions.RefreshProblems) is null,
                "Refresh Problems to finish", cancel: cancel);
            Assert.Equal(1, Volatile.Read(ref calls));
            Assert.True(window.ProblemsTool.Refresh.IsEnabled);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task SwitchingWorkspaceAndClosingWindowCancelInFlightRefresh()
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        string root1 = NewFolder("wayfarer-refresh-cancel1-", trust: true);
        string root2 = NewFolder("wayfarer-refresh-cancel2-", trust: true);
        string pom1 = WriteFile(root1, "pom.xml", "<project/>");
        string pom2 = WriteFile(root2, "pom.xml", "<project/>");

        // Part A: Switching workspace cancels in-flight Refresh Problems.
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.WorkspaceImporter = () => new CountingImporter(pom1, Path.Combine(root1, "src/main/java"));
        window.Show();
        try
        {
            await window.OpenWorkspaceAsync(root1, cancel);
            TaskCompletionSource entered1 = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource cancelled1 = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TestLanguageSession.Install(window, root1, "java", async (method, _, token) =>
            {
                if (method == "java/buildWorkspace")
                {
                    entered1.TrySetResult();
                    try
                    {
                        await new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously).Task.WaitAsync(token);
                    }
                    catch (OperationCanceledException)
                    {
                        cancelled1.TrySetResult();
                        throw;
                    }
                }
                return null;
            });

            TimeSpan step = TimeSpan.FromSeconds(5);
            Task refreshTask = window.RefreshProblemsAsync();
            await entered1.Task.WaitAsync(step, cancel);

            window.WorkspaceImporter = () => new CountingImporter(pom2, Path.Combine(root2, "src/main/java"));
            await window.OpenWorkspaceAsync(root2, cancel).WaitAsync(step, cancel);
            await cancelled1.Task.WaitAsync(step, cancel);
            await refreshTask.WaitAsync(step, cancel);
            Assert.Null(window.Actions.Registry.Work.Of(AppActions.RefreshProblems));
        }
        finally
        {
            window.Close();
        }

        // Part B: Closing the window cancels in-flight Refresh Problems.
        EditorWindow closingWindow = EditorApplication.CreateWindow(null);
        closingWindow.WorkspaceImporter = () => new CountingImporter(pom1, Path.Combine(root1, "src/main/java"));
        closingWindow.Show();
        await closingWindow.OpenWorkspaceAsync(root1, cancel);
        TaskCompletionSource entered2 = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource cancelled2 = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TestLanguageSession.Install(closingWindow, root1, "java", async (method, _, token) =>
        {
            if (method == "java/buildWorkspace")
            {
                entered2.TrySetResult();
                try
                {
                    await new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously).Task.WaitAsync(token);
                }
                catch (OperationCanceledException)
                {
                    cancelled2.TrySetResult();
                    throw;
                }
            }
            return null;
        });

        TimeSpan step2 = TimeSpan.FromSeconds(5);
        Task closingRefresh = closingWindow.RefreshProblemsAsync();
        await entered2.Task.WaitAsync(step2, cancel);
        closingWindow.Close();
        await cancelled2.Task.WaitAsync(step2, cancel);
        await closingRefresh.WaitAsync(step2, cancel);
    }

    [AvaloniaFact]
    public async Task UntrustedFolderNeverRunsImportOrBuildOnRefresh()
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        string root = NewFolder("wayfarer-refresh-trustgate-", trust: false);
        string pom = WriteFile(root, "pom.xml", "<project/>");
        CountingImporter importer = new(pom, Path.Combine(root, "src/main/java"));

        EditorWindow window = EditorApplication.CreateWindow(null);
        window.WorkspaceImporter = () => importer;
        window.Show();
        try
        {
            await window.OpenWorkspaceAsync(root, cancel);
            Assert.Equal(0, importer.ImportCalls);

            // Even if build inputs change on disk, Refresh Problems is refused and runs nothing.
            File.WriteAllText(pom, "<project><modified>true</modified></project>\n");
            window.ToolDock.Show(ToolWindowIds.Problems);
            Settle(window);

            Assert.False(window.ProblemsTool.Refresh.IsEnabled);
            Assert.Equal(Refusals.Untrusted, window.Actions.Registry.Run(AppActions.RefreshProblems));
            await window.RefreshProblemsAsync();
            Assert.Equal(0, importer.ImportCalls);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task BackgroundCheckingRingOnlyAppearsAfterDelayAndClearsImmediately()
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        string root = NewFolder("wayfarer-refresh-ring-", trust: true);
        string pom = WriteFile(root, "pom.xml", "<project/>");
        string kt = WriteFile(root, "src/main/kotlin/Sample.kt", "fun main() {}\n");
        TimeSpan originalDelay = EditorWindow.CheckingRingDelay;
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.WorkspaceImporter = () => new CountingImporter(pom, Path.Combine(root, "src/main/kotlin"));
        window.Show();
        try
        {
            await window.OpenWorkspaceAsync(root, cancel);
            window.ToolDock.Show(ToolWindowIds.Problems);
            Settle(window);

            TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TestLanguageSession.Install(window, root, "kotlin", async (method, _, token) =>
            {
                if (method == "textDocument/diagnostic")
                {
                    entered.TrySetResult();
                    await release.Task.WaitAsync(token);
                    return DocumentDiagnosticReport();
                }
                return null;
            }, hasDocumentDiagnostics: true);

            JvmLanguageClient client = window.LanguageSession.Running("kotlin")!;

            // Fast round with default 1s delay -> finishes before delay, ring NEVER shows.
            EditorWindow.CheckingRingDelay = TimeSpan.FromSeconds(5);
            Task quickPull = client.PullDiagnosticsAsync(kt, cancel);
            await entered.Task.WaitAsync(cancel);
            Settle(window);
            Assert.False(window.CheckingRingShown);
            Assert.False(HasRing(window.ProblemsTool.Refresh));
            release.TrySetResult();
            await quickPull;
            Settle(window);
            Assert.False(window.CheckingRingShown);

            // Slow round that runs longer than delay -> ring turns on, then clears immediately when done.
            EditorWindow.CheckingRingDelay = TimeSpan.FromMilliseconds(40);
            entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
            release = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Task slowPull = client.PullDiagnosticsAsync(kt, cancel);
            await entered.Task.WaitAsync(cancel);
            await Wait.UntilAsync(() => window.CheckingRingShown && HasRing(window.ProblemsTool.Refresh),
                "background checking ring to appear after delay", cancel: cancel);

            release.TrySetResult();
            await slowPull;
            await Wait.UntilAsync(() => !window.CheckingRingShown && !HasRing(window.ProblemsTool.Refresh),
                "background checking ring to clear when checking ends", cancel: cancel);
        }
        finally
        {
            EditorWindow.CheckingRingDelay = originalDelay;
            window.Close();
        }
    }

    [Trait("Category", "JVM")]
    [Fact(SkipUnless = nameof(JdtlsKotlinBundleTests.JdtInstalled), SkipType = typeof(JdtlsKotlinBundleTests),
        Skip = "JDT LS is not installed (VS Code redhat.java or WAYFARER_JDTLS_HOME).")]
    public async Task RealJdtlsRefreshDiagnosticsPicksUpDiskChangesAndClearsFixedErrors()
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        string root = NewFolder("wayfarer-jdtls-refresh-", trust: true);
        JvmFixtures.Copy("idea/course", root);
        string main = PathNames.Canonical(Path.Combine(root, "src", "Main.java"));
        string helper = PathNames.Canonical(Path.Combine(root, "src", "Helper.java"));
        string mainOriginal = await File.ReadAllTextAsync(main, cancel);
        string original = await File.ReadAllTextAsync(helper, cancel);
        try
        {
            WorkspaceSnapshot snapshot = await new ProjectHostImporter().ImportAsync(root, 1, cancel);
            await using JvmLanguageClient java = await JvmLanguageClient.StartAsync(root, "java", cancel, snapshot);
            Assert.True(java.BundleProblem is null, java.BundleProblem);
            await java.WaitUntilReadyAsync(cancel);

            // Keep Main.java open with an unsaved edit that has an error so we also prove Refresh
            // preserves unsaved open-file diagnostics while re-checking closed files on disk.
            string unsavedMain = mainOriginal.Replace("System.out.println", "int unsavedBroken = \"nope\"; System.out.println", StringComparison.Ordinal);
            await java.NotifyAsync("textDocument/didOpen", new
            {
                textDocument = new { uri = new Uri(main).AbsoluteUri, languageId = "java", version = 1, text = unsavedMain },
            }, cancel);
            await Wait.UntilAsync(() => java.Diagnostics.TryGetValue(main, out var list) && list.Any(d => d.Severity == JvmDiagnosticSeverity.Error),
                "JDT LS to publish initial unsaved error for open Main.java", limit: TimeSpan.FromMinutes(1), cancel: cancel);

            // Introduce an error in closed Helper.java on disk outside the app, then run RefreshJavaDiagnosticsAsync.
            await File.WriteAllTextAsync(helper, original.Replace("return ", "int broken = \"nope\"; return ", StringComparison.Ordinal), cancel);
            await java.RefreshJavaDiagnosticsAsync(modelJustReloaded: false, cancel);
            await Wait.UntilAsync(() => java.Diagnostics.TryGetValue(helper, out var list) && list.Any(d => d.Severity == JvmDiagnosticSeverity.Error),
                "JDT LS to publish error for closed Helper.java after refresh", limit: TimeSpan.FromMinutes(1), cancel: cancel);
            Assert.True(java.Diagnostics.TryGetValue(main, out var mainAfterBreak) && mainAfterBreak.Any(d => d.Severity == JvmDiagnosticSeverity.Error),
                "Expected unsaved Main.java error to survive Refresh");

            // Fix Helper.java on disk and refresh again -> Helper error clears while Main's valid error stays.
            await File.WriteAllTextAsync(helper, original, cancel);
            await java.RefreshJavaDiagnosticsAsync(modelJustReloaded: false, cancel);
            await Wait.UntilAsync(() => !java.Diagnostics.TryGetValue(helper, out var list) || list.All(d => d.Severity != JvmDiagnosticSeverity.Error),
                "JDT LS to clear error for fixed Helper.java after refresh", limit: TimeSpan.FromMinutes(1), cancel: cancel);
            Assert.True(java.Diagnostics.TryGetValue(main, out var mainAfterFix) && mainAfterFix.Any(d => d.Severity == JvmDiagnosticSeverity.Error),
                "Expected unsaved Main.java error to stay after Helper.java is fixed");
        }
        finally
        {
            await ProjectHosts.ReleaseAsync(root);
        }
    }
}
