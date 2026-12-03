using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Passenger.Core;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Settings;
using WayfarerWanderer.App.Shell.State;

namespace WayfarerWanderer.Tests;

[Collection(JvmTrustCollection.Name)]
public sealed class ProjectTrustTests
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
        string parent = PathNames.Canonical(Directory.CreateTempSubdirectory("wayfarer-course-").FullName);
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
            Directory.Delete(parent, recursive: true);
        }
    }

    [AvaloniaFact]
    public void ForActionDialogUsesActionVerbAndOmitsSafeModeButton()
    {
        string parent = PathNames.Canonical(Directory.CreateTempSubdirectory("wayfarer-action-").FullName);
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
            Directory.Delete(parent, recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task InteractiveOpenRespectsCancelSafeModeTrustProjectAndTrustParent()
    {
        string course = PathNames.Canonical(Directory.CreateTempSubdirectory("wayfarer-open-").FullName);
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
            Directory.Delete(course, recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task BuildRunDebugAndTestsStayEnabledInSafeModeAndPromptToTrust()
    {
        string parent = PathNames.Canonical(Directory.CreateTempSubdirectory("wayfarer-safe-actions-").FullName);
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
            Directory.Delete(parent, recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task TrustProjectActionAndExternalTrustChangesSyncLive()
    {
        string parent = PathNames.Canonical(Directory.CreateTempSubdirectory("wayfarer-sync-").FullName);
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
            Directory.Delete(parent, recursive: true);
        }
    }

    [AvaloniaFact]
    public void SettingsTrustedFoldersAddsSafeFoldersAndRejectsHomeOrRoot()
    {
        string course = PathNames.Canonical(Directory.CreateTempSubdirectory("wayfarer-settings-trust-").FullName);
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
            Directory.Delete(course, recursive: true);
        }
    }

    [Fact]
    public void NewProjectAutoTrustRuleTrustsStandaloneProjectWithoutTrustingParentOrEnclosingRepo()
    {
        string projectsRoot = PathNames.Canonical(Directory.CreateTempSubdirectory("wayfarer-projects-").FullName);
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
            Directory.Delete(projectsRoot, recursive: true);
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
