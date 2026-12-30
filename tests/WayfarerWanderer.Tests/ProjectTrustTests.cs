using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Passenger.Core;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Settings;
using WayfarerWanderer.App.Shell.State;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

[Collection(JvmTrustCollection.Name)]
public sealed partial class ProjectTrustTests
{
    [Fact]
    public void BroadLocationGuardRejectsHomeAncestorsDiskRootsAndRelativePaths()
    {
        string home = PathNames.Canonical(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        string? homeParent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(home));
        string root = Path.GetPathRoot(home)!;

        Assert.False(ProjectTrustDialog.CanTrustLocation("relative/path"));
        Assert.False(ProjectTrustDialog.CanTrustLocation(root));
        Assert.False(ProjectTrustDialog.CanTrustLocation(home));
        if (homeParent is not null)
        {
            Assert.False(ProjectTrustDialog.CanTrustLocation(homeParent));
        }

        string safeDir = Path.Combine(home, "WayfarerProjects");
        Assert.True(ProjectTrustDialog.CanTrustLocation(safeDir));
        Assert.Null(ProjectTrustDialog.SafeParentOf(safeDir)); // Its parent is home, so never offered.

        string courseProject = Path.Combine(home, "CS121", "lab-01");
        Assert.Equal(PathNames.Canonical(Path.Combine(home, "CS121")), ProjectTrustDialog.SafeParentOf(courseProject));
    }

    [AvaloniaFact]
    public void ForOpenDialogTogglesButtonLabelWithParentCheckboxAndExplainsGitRepo()
    {
        string parent = TestFolders.Create("wayfarer-course-");
        string repo = Path.Combine(parent, "course-repo");
        string sub = Path.Combine(repo, "lab-01");
        Directory.CreateDirectory(Path.Combine(repo, ".git"));
        Directory.CreateDirectory(sub);
        try
        {
            ProjectTrustDialog dialog = ProjectTrustDialog.ForOpen(sub);
            Assert.False(dialog.IsActionPrompt);
            Assert.Equal("Trust and open course-repo?", dialog.Title);
            Assert.True(PathNames.Same(repo, dialog.Trusting));
            Assert.True(PathNames.Same(parent, dialog.ParentFolder!));
            Assert.Equal(ProjectTrustDialog.TrustProjectLabel, dialog.PrimaryButton.Content);
            Assert.NotNull(dialog.SafeModeButton);
            Assert.Equal(ProjectTrustDialog.SafeModeLabel, dialog.SafeModeButton.Content);
            Assert.Equal("Cancel", dialog.CancelButton.Content);
            Assert.NotNull(dialog.ParentCheckBox);

            dialog.TrustAllInParent = true;
            Assert.Equal(ProjectTrustDialog.TrustFolderLabel, dialog.PrimaryButton.Content);

            dialog.TrustAllInParent = false;
            Assert.Equal(ProjectTrustDialog.TrustProjectLabel, dialog.PrimaryButton.Content);
        }
        finally
        {
            TestFolders.Delete(parent);
        }
    }

    [AvaloniaFact]
    public void ForActionDialogUsesActionVerbAndOmitsSafeModeButton()
    {
        string parent = TestFolders.Create("wayfarer-action-");
        string project = Path.Combine(parent, "hello");
        Directory.CreateDirectory(project);
        try
        {
            ProjectTrustDialog dialog = ProjectTrustDialog.ForAction(project, "run", "Run");
            Assert.True(dialog.IsActionPrompt);
            Assert.Equal("Trust hello to run?", dialog.Title);
            Assert.Equal("Trust & Run", dialog.PrimaryButton.Content);
            Assert.Null(dialog.SafeModeButton);
            Assert.Equal(ProjectTrustDialog.StayInSafeModeLabel, dialog.CancelButton.Content);

            dialog.TrustAllInParent = true;
            Assert.Equal("Trust Folder & Run", dialog.PrimaryButton.Content);
        }
        finally
        {
            TestFolders.Delete(parent);
        }
    }

    [AvaloniaFact]
    public async Task InteractiveOpenRespectsCancelSafeModeTrustProjectAndTrustParent()
    {
        string course = TestFolders.Create("wayfarer-open-");
        string lab1 = CreateIdeaProject(course, "lab-01");
        string lab2 = CreateIdeaProject(course, "lab-02");

        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Show();
        try
        {
            // Cancel leaves no session open and does not trust.
            window.TrustPromptRunner = _ => Task.FromResult(ProjectTrustDecision.Cancel);
            Assert.False(await window.OpenWorkspaceInteractiveAsync(lab1, TestContext.Current.CancellationToken));
            Assert.Null(window.Session);
            Assert.False(WorkspaceTrust.Trusts(lab1));

            // Preview in Safe Mode opens untrusted and shows the Safe Mode banner.
            window.TrustPromptRunner = _ => Task.FromResult(ProjectTrustDecision.SafeMode);
            Assert.True(await window.OpenWorkspaceInteractiveAsync(lab1, TestContext.Current.CancellationToken));
            Assert.NotNull(window.Session);
            Assert.False(window.Session.IsTrusted);
            Assert.True(window.TrustBanner.IsVisible);

            // Trust Project trusts only lab1; lab2 still prompts.
            window.TrustPromptRunner = _ => Task.FromResult(ProjectTrustDecision.TrustProject);
            Assert.True(await window.OpenWorkspaceInteractiveAsync(lab1, TestContext.Current.CancellationToken));
            Assert.True(window.Session!.IsTrusted);
            Assert.False(window.TrustBanner.IsVisible);
            Assert.False(WorkspaceTrust.Trusts(lab2));

            // Trust Parent trusts the course folder so lab2 opens without prompting again.
            int promptCount = 0;
            window.TrustPromptRunner = _ =>
            {
                promptCount++;
                return Task.FromResult(ProjectTrustDecision.TrustParent);
            };
            Assert.True(await window.OpenWorkspaceInteractiveAsync(lab2, TestContext.Current.CancellationToken));
            Assert.Equal(1, promptCount);
            Assert.True(WorkspaceTrust.Trusts(course));
            Assert.True(WorkspaceTrust.Trusts(lab2));

            // Opening lab2 again requires no prompt.
            Assert.True(await window.OpenWorkspaceInteractiveAsync(lab2, TestContext.Current.CancellationToken));
            Assert.Equal(1, promptCount);
        }
        finally
        {
            window.Close();
            WorkspaceTrust.TakeBack(course);
            WorkspaceTrust.TakeBack(lab1);
            WorkspaceTrust.TakeBack(lab2);
            TestFolders.Delete(course);
        }
    }

    [AvaloniaFact]
    public async Task BuildRunDebugAndTestsStayEnabledInSafeModeAndPromptToTrust()
    {
        string parent = TestFolders.Create("wayfarer-safe-actions-");
        string project = CreateIdeaProject(parent, "demo");

        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Show();
        try
        {
            await window.OpenWorkspaceAsync(project, TestContext.Current.CancellationToken);
            Assert.False(window.Session!.IsTrusted);
            Assert.True(window.TrustBanner.IsVisible);

            // All four execution actions stay enabled in Safe Mode so clicking them prompts to trust.
            Assert.All(
                new[] { EditorActions.Build, EditorActions.Run, EditorActions.Debug, EditorActions.RunTests },
                id => Assert.True(window.Actions[id].Available(), id));

            // Clicking Build and choosing Stay in Safe Mode keeps the project untrusted.
            string? promptedTitle = null;
            TaskCompletionSource prompted = new(TaskCreationOptions.RunContinuationsAsynchronously);
            window.TrustPromptRunner = dialog =>
            {
                promptedTitle = dialog.Title;
                prompted.TrySetResult();
                return Task.FromResult(ProjectTrustDecision.Cancel);
            };
            Assert.True(window.Actions.TryExecute(EditorActions.Build));
            await prompted.Task;
            Assert.Equal("Trust demo to build?", promptedTitle);
            Assert.False(window.Session.IsTrusted);
            Assert.True(window.TrustBanner.IsVisible);

            // Clicking Run prompts with "run", and trusting promotes the session and hides the banner.
            TaskCompletionSource runPrompted = new(TaskCreationOptions.RunContinuationsAsynchronously);
            window.TrustPromptRunner = dialog =>
            {
                promptedTitle = dialog.Title;
                runPrompted.TrySetResult();
                return Task.FromResult(ProjectTrustDecision.TrustProject);
            };
            Assert.True(window.Actions.TryExecute(EditorActions.Run));
            await runPrompted.Task;
            Assert.Equal("Trust demo to run?", promptedTitle);
            Assert.True(window.Session.IsTrusted);
            Assert.False(window.TrustBanner.IsVisible);
        }
        finally
        {
            window.Close();
            WorkspaceTrust.TakeBack(project);
            TestFolders.Delete(parent);
        }
    }

    [AvaloniaFact]
    public async Task TrustProjectActionAndExternalTrustChangesSyncLive()
    {
        string parent = TestFolders.Create("wayfarer-sync-");
        string project = CreateIdeaProject(parent, "sync-app");

        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Show();
        try
        {
            await window.OpenWorkspaceAsync(project, TestContext.Current.CancellationToken);
            Assert.False(window.Session!.IsTrusted);
            Assert.True(window.TrustBanner.IsVisible);
            Assert.Null(window.Actions.Registry.WhyNot(AppActions.TrustFolder, window.Actions.Registry.Context()));

            // External trust (e.g. from Settings or another window) updates the banner live.
            WorkspaceTrust.Trust(project);
            Dispatcher.UIThread.RunJobs();
            Assert.True(window.Session.IsTrusted);
            Assert.False(window.TrustBanner.IsVisible);
            Assert.NotNull(window.Actions.Registry.WhyNot(AppActions.TrustFolder, window.Actions.Registry.Context()));

            // External revocation shows the Safe Mode banner again.
            WorkspaceTrust.TakeBack(project);
            Dispatcher.UIThread.RunJobs();
            Assert.False(window.Session.IsTrusted);
            Assert.True(window.TrustBanner.IsVisible);

            // Executing the Trust Project action promotes it back to trusted.
            Assert.Null(window.Actions.Registry.Run(AppActions.TrustFolder));
            Dispatcher.UIThread.RunJobs();
            Assert.True(window.Session.IsTrusted);
            Assert.False(window.TrustBanner.IsVisible);
        }
        finally
        {
            window.Close();
            WorkspaceTrust.TakeBack(project);
            TestFolders.Delete(parent);
        }
    }

    /// <summary>An import whose folder loses its trust, or is closed, gives the window neither a model nor word of one.</summary>
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnImportThatOutlivesItsTrustOrItsFolderChangesNothing(bool closed)
    {
        string root = TestFolders.Create("wayfarer-outlived-");
        WorkspaceTrust.Trust(root);
        LateImporter importer = new();
        BuildToolWindow build = new();
        TestToolWindow tests = new();
        DebugToolWindow debug = new();
        ProjectSession session = new(root, () => build, () => tests, () => debug, null, () => importer);
        List<string> told = [];
        session.ImportStarted += _ => told.Add("started");
        session.ImportEnded += ending => told.Add($"{ending.Outcome}: {ending.Reason}");
        session.SnapshotChanged += () => told.Add("changed");
        try
        {
            Task<WorkspaceSnapshot> import = session.ImportAsync(TestContext.Current.CancellationToken);
            if (closed) await session.DisposeAsync();
            else WorkspaceTrust.TakeBack(root);
            importer.Answer.SetResult(new(new(1, root, JvmBuildSystem.Maven, "pom.xml", new JvmToolchain(null, null, null), [])));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => import);
            Dispatcher.UIThread.RunJobs();
            Assert.Null(session.Snapshot);
            Assert.False(session.IsImporting);
            Assert.Equal(["started", closed ? "Cancelled: the folder was closed" : "Cancelled: trust in the folder was taken back"], told);
        }
        finally
        {
            await session.DisposeAsync();
            WorkspaceTrust.TakeBack(root);
            TestFolders.Delete(root);
        }
    }

    /// <summary>The window hears of a model read again when it is the session's, once: not of an import that gave way, was stopped or
    /// failed, nor again as an older model is done being written. How each ended it hears all the same.</summary>
    [AvaloniaFact]
    public async Task OnlyAModelThatIsTheSessionsIsAChange()
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        string root = TestFolders.Create("wayfarer-changes-"), state = TestFolders.Create("wayfarer-changes-state-");
        WorkspaceTrust.Trust(root);
        EachImporter importer = new();
        BuildToolWindow build = new();
        TestToolWindow tests = new();
        DebugToolWindow debug = new();
        ProjectSession session = new(root, () => build, () => tests, () => debug, null, () => importer, null, Path.Combine(state, WorkspaceModelCache.FileName));
        List<long> changes = [];
        List<string> ended = [];
        session.SnapshotChanged += () => changes.Add(session.Snapshot!.Generation);
        session.ImportEnded += ending => ended.Add($"{ending.Generation} {ending.Outcome}");
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously), writing = new(TaskCreationOptions.RunContinuationsAsynchronously);
        session.Imports.Replacing = snapshot =>
        {
            if (snapshot.Generation != 3) return;
            writing.TrySetResult();
            release.Task.Wait(cancel);
        };
        // Each has a variant of its own: one equal to the last would leave that the model.
        void Answer(int generation)
        {
            HostWorkspaceResult result = new(generation, root, "maven", Path.Combine(root, "pom.xml"), null, [new(":", root)], [], [], null);
            importer.Asked[generation - 1].SetResult(new(HostModel.ToSnapshot(result, new(root, null, null, null)) with { AndroidVariant = "v" + generation }, Payload(result)));
        }
        // The build files are looked at first, on another thread.
        Task AskedAsync(int generation) => Wait.UntilAsync(() => importer.Asked.Count >= generation, "evaluation " + generation);
        async Task SettledAsync(Task reimport)
        {
            await Task.WhenAny(reimport);
            Dispatcher.UIThread.RunJobs();
        }
        try
        {
            // The first gives way to the second.
            Task first = session.ReimportAsync();
            await AskedAsync(1);
            Task second = session.ReimportAsync();
            Answer(1);
            await SettledAsync(first);
            Assert.Empty(changes);
            await AskedAsync(2);
            Answer(2);
            await SettledAsync(second);
            Assert.Equal([2L], changes);

            // The third's write ends after the fourth is the model.
            Task third = session.ReimportAsync();
            await AskedAsync(3);
            Answer(3);
            await writing.Task.WaitAsync(TimeSpan.FromSeconds(20) * TestRun.TimeScale, cancel);
            Task fourth = session.ReimportAsync();
            await AskedAsync(4);
            Answer(4);
            await SettledAsync(fourth);
            Assert.Equal([2L, 4L], changes);
            release.SetResult();
            await SettledAsync(third);
            Assert.Equal([2L, 4L], changes);

            // Told of a write that the fourth has read, as one is that comes to it late: nothing is asked for.
            await session.ReimportAsync(isForWritten: true).WaitAsync(TimeSpan.FromSeconds(30) * TestRun.TimeScale, TestContext.Current.CancellationToken);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal((4, 2), (importer.Asked.Count, changes.Count));

            Task stopped = session.ReimportAsync();
            await AskedAsync(5);
            await session.CancelAsync();
            Answer(5);
            await SettledAsync(stopped);
            Task failed = session.ReimportAsync();
            await AskedAsync(6);
            importer.Asked[5].SetException(new ProjectHostFailed("broken on purpose"));
            await SettledAsync(failed);
            Assert.IsType<ProjectHostFailed>(failed.Exception?.InnerException);
            Assert.True(session.IsStale);
            Assert.Equal([2L, 4L], changes);
            Assert.Equal(["1 Superseded", "2 Succeeded", "3 Succeeded", "4 Succeeded", "5 Cancelled", "6 Failed"], ended.Order());
        }
        finally
        {
            release.TrySetResult();
            await session.DisposeAsync();
            WorkspaceTrust.TakeBack(root);
            TestFolders.Delete(root);
            TestFolders.Delete(state);
        }

        static WorkspaceModelPayload Payload(HostWorkspaceResult result) => new(result, new(result.Root, null, null, null), string.Empty, []);
    }

    private sealed class EachImporter : IWorkspaceImporter
    {
        /// <summary>By their order, each there once it is counted: one is asked for on any thread.</summary>
        public System.Collections.Concurrent.ConcurrentDictionary<int, TaskCompletionSource<WorkspaceCandidate>> Asked { get; } = [];

        public Task<WorkspaceCandidate> EvaluateAsync(string workspaceRoot, long generation, CancellationToken cancellationToken)
        {
            TaskCompletionSource<WorkspaceCandidate> made = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Asked[(int)generation - 1] = made;
            return made.Task;
        }
    }

    private sealed class LateImporter : IWorkspaceImporter
    {
        public TaskCompletionSource<WorkspaceCandidate> Answer { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<WorkspaceCandidate> EvaluateAsync(string workspaceRoot, long generation, CancellationToken cancellationToken) => Answer.Task;
    }

    [AvaloniaFact]
    public void SettingsTrustedFoldersAddsSafeFoldersAndRejectsHomeOrRoot()
    {
        string course = TestFolders.Create("wayfarer-settings-trust-");
        string repo = Path.Combine(course, "repo");
        string sub = Path.Combine(repo, "sub");
        Directory.CreateDirectory(Path.Combine(repo, ".git"));
        Directory.CreateDirectory(sub);

        EditorWindow window = EditorApplication.CreateWindow(null);
        TrustState kept = new();
        SettingsDialog dialog = new(
            window.SettingsKept.Value,
            window.Actions.Registry,
            (_, _) => { },
            trust: new TrustAnswers(kept, (from, now) => kept = EditorWindow.PutInForce(kept, from, now)));
        try
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string root = Path.GetPathRoot(home)!;

            // Rejects home directory and disk root with a visible warning.
            Assert.NotNull(dialog.TryAddTrustedFolder(home));
            Assert.True(dialog.TrustedFolderNote.IsVisible);
            Assert.Empty(dialog.TrustedFolders.Rows);

            Assert.NotNull(dialog.TryAddTrustedFolder(root));
            Assert.True(dialog.TrustedFolderNote.IsVisible);
            Assert.Empty(dialog.TrustedFolders.Rows);

            // Adding a subfolder of a Git repo normalizes to the repo root with a note.
            Assert.Null(dialog.TryAddTrustedFolder(sub));
            Assert.True(dialog.TrustedFolderNote.IsVisible);
            Assert.Single(dialog.TrustedFolders.Rows);
            Assert.True(PathNames.Same(repo, dialog.TrustedFolders.Rows[0].Folder));
            Assert.True(dialog.TrustedFolders.Rows[0].Trusted.IsChecked);

            // Adding the parent course folder subsumes the repo under it cleanly.
            Assert.Null(dialog.TryAddTrustedFolder(course));
            Assert.False(dialog.TrustedFolderNote.IsVisible);
            Assert.Single(dialog.TrustedFolders.Rows);
            Assert.True(PathNames.Same(course, dialog.TrustedFolders.Rows[0].Folder));
        }
        finally
        {
            dialog.Close();
            window.Close();
            WorkspaceTrust.TakeBack(course);
            WorkspaceTrust.TakeBack(repo);
            TestFolders.Delete(course);
        }
    }

    [Fact]
    public void NewProjectAutoTrustRuleTrustsStandaloneProjectWithoutTrustingParentOrEnclosingRepo()
    {
        string projectsRoot = TestFolders.Create("wayfarer-projects-");
        string created = Path.Combine(projectsRoot, "hello-world");
        string sibling = Path.Combine(projectsRoot, "downloaded-zip");
        string enclosingRepo = Path.Combine(projectsRoot, "untrusted-repo");
        string nestedProject = Path.Combine(enclosingRepo, "nested-app");
        Directory.CreateDirectory(created);
        Directory.CreateDirectory(sibling);
        Directory.CreateDirectory(Path.Combine(enclosingRepo, ".git"));
        Directory.CreateDirectory(nestedProject);

        try
        {
            // Standalone project (including one with its own .git) trusts alone.
            Assert.True(WorkspaceTrust.TrustsAlone(created));
            WorkspaceTrust.Trust(created);
            Assert.True(WorkspaceTrust.Trusts(created));
            Assert.False(WorkspaceTrust.Trusts(projectsRoot));
            Assert.False(WorkspaceTrust.Trusts(sibling));

            // A project created inside an enclosing Git repo does NOT trust alone.
            Assert.False(WorkspaceTrust.TrustsAlone(nestedProject));
        }
        finally
        {
            WorkspaceTrust.TakeBack(created);
            TestFolders.Delete(projectsRoot);
        }
    }

    /// <summary>Clone Repository opens the clone as any folder: its trust asked for, nothing of it trusted before the answer.</summary>
    [AvaloniaFact]
    public async Task AClonedRepositoryOpensAsAnyFolderAskingWhetherToTrustIt()
    {
        string root = PathNames.Canonical(TestFolders.Create("wayfarer-clone-"));
        string source = Directory.CreateDirectory(Path.Combine(root, "shared")).FullName;
        File.WriteAllText(Path.Combine(source, "Readme.md"), "# Shared\n");
        TestGit.Init(source);
        string clones = Directory.CreateDirectory(Path.Combine(root, "clones")).FullName, clone = Path.Combine(clones, "shared");
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Show();
        List<(string Trusting, bool Trusted)> asked = [];
        TaskCompletionSource<ProjectTrustDecision> answer = new();
        window.TrustPromptRunner = dialog =>
        {
            asked.Add((dialog.Trusting, WorkspaceTrust.Trusts(clone)));
            return answer.Task;
        };
        try
        {
            WayfarerWanderer.App.Shell.Vcs.CloneDialog dialog = window.ShowCloneRepository();
            dialog.Url = source;
            dialog.Folder = clones;
            await dialog.CloneAsync();
            Assert.Equal(clone, dialog.Cloned);
            await Wait.UntilAsync(() => asked.Count == 1);
            Assert.Equal((clone, false), asked[0]);
            answer.SetResult(ProjectTrustDecision.SafeMode);
            await Wait.UntilAsync(() => window.Session is not null);
            Assert.Equal(clone, window.Session!.Root);
            Assert.False(window.Session.IsTrusted);
            Assert.True(window.TrustBanner.IsVisible);
        }
        finally
        {
            window.Close();
            WorkspaceTrust.TakeBack(clone);
        }
    }

    private static string CreateIdeaProject(string parent, string name)
    {
        string dir = Path.Combine(parent, name);
        Directory.CreateDirectory(Path.Combine(dir, "src"));
        File.WriteAllText(Path.Combine(dir, $"{name}.iml"), """
            <?xml version="1.0" encoding="UTF-8"?>
            <module type="JAVA_MODULE" version="4">
              <component name="NewModuleRootManager" inherit-compiler-output="true">
                <content url="file://$MODULE_DIR$">
                  <sourceFolder url="file://$MODULE_DIR$/src" isTestSource="false" />
                </content>
                <orderEntry type="inheritedJdk" />
                <orderEntry type="sourceFolder" forTests="false" />
              </component>
            </module>
            """);
        File.WriteAllText(Path.Combine(dir, "src", "Main.java"), "public class Main { public static void main(String[] args) {} }\n");
        return dir;
    }
}
