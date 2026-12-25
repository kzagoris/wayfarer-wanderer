using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.Jvm;
using Xunit;

namespace WayfarerWanderer.Tests;

[Collection(JvmTrustCollection.Name)]
public sealed class GradleTaskConfigurationTests
{
    [Fact]
    public void DiscoveryIncludesUngroupedRootAndQualifiedSubprojectTasks()
    {
        string[] report = [
            "------------------------------------------------------------",
            "Tasks runnable from root project 'proxenos'",
            "------------------------------------------------------------",
            "",
            "Application tasks",
            "-----------------",
            "gui:run - Runs this project.",
            "",
            "Other tasks",
            "-----------",
            "runGui",
            "tools:gui:runGui",
            "",
            "Rules",
            "-----",
            "Pattern: clean<TaskName>: Cleans a task.",
        ];

        Assert.Equal([":gui:run", ":runGui", ":tools:gui:runGui"], JvmBuild.ParseTaskReport(report));
    }

    [Fact]
    public void DiscoveryHandlesTrailingWhitespaceOnSectionUnderlines()
    {
        string[] report = [
            "Application tasks",
            "-----------------  \r",
            "app:run - Runs app.",
            "",
            "Other tasks",
            "-----------\r",
            "runGui",
        ];

        Assert.Equal([":app:run", ":runGui"], JvmBuild.ParseTaskReport(report));
    }

    [Fact]
    public void GradleRunConfigurationsPersistSaveSelectEditAndRemove()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"wayfarer-gradle-runs-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            string file = Path.Combine(directory, "gradle-runs.json");
            GradleRunConfigurations runs = new(file);
            Guid id = Guid.NewGuid();
            GradleRunConfiguration initial = new(id, "Run GUI", ":runGui", ["--info"]);
            runs.Save(initial);

            GradleRunConfigurations reloaded = new(file);
            Assert.Equal(id, reloaded.Read().Selected);
            GradleRunConfiguration saved = Assert.Single(reloaded.Read().Configurations);
            Assert.Equal("Run GUI", saved.Name);
            Assert.Equal(":runGui", saved.Task);
            Assert.Equal(["--info"], saved.Arguments);

            GradleRunConfiguration updated = initial with { Name = "Run Desktop", Arguments = ["--stacktrace"] };
            reloaded.Save(updated);
            Assert.Equal("Run Desktop", runs.Reload().Configurations.Single().Name);

            runs.Select(null);
            Assert.Null(reloaded.Reload().Selected);

            runs.Select(id);
            runs.Remove(id);
            Assert.Empty(reloaded.Reload().Configurations);
            Assert.Null(reloaded.Read().Selected);
        }
        finally
        {
            TestFolders.Delete(directory);
        }
    }

    [AvaloniaFact]
    public async Task SoftModalBlocksOwnerInputWithoutDisablingOwnerAndReturnsResult()
    {
        int clicks = 0;
        int keys = 0;
        Button button = new() { Content = "Click", Width = 120, Height = 40 };
        button.Click += (_, _) => clicks++;
        Window owner = new() { Width = 300, Height = 200, Content = button };
        owner.KeyDown += (_, _) => keys++;
        owner.Show();
        owner.UpdateLayout();

        TestModalDialog dialog = new() { Width = 200, Height = 120 };
        try
        {
            Point center = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), owner)!.Value;
            Task<string?> pending = dialog.ShowSoftModalAsync<string?>(owner);
            Assert.True(owner.IsEnabled);

            owner.MouseMove(center);
            owner.MouseDown(center, MouseButton.Left);
            owner.MouseUp(center, MouseButton.Left);
            owner.KeyPressQwerty(PhysicalKey.A, RawInputModifiers.None);
            Assert.Equal(0, clicks);
            Assert.Equal(0, keys);

            dialog.Close("saved");
            Assert.Equal("saved", await pending);

            owner.MouseMove(center);
            owner.MouseDown(center, MouseButton.Left);
            owner.MouseUp(center, MouseButton.Left);
            owner.KeyPressQwerty(PhysicalKey.A, RawInputModifiers.None);
            Assert.Equal(1, clicks);
            Assert.Equal(1, keys);
        }
        finally
        {
            if (dialog.IsVisible)
            {
                dialog.Close();
            }
            owner.Close();
        }
    }

    [AvaloniaFact]
    public async Task SoftModalKeepsOwnerBlockedUntilNestedDialogsAllClose()
    {
        int keys = 0;
        Window owner = new() { Width = 300, Height = 200 };
        owner.KeyDown += (_, _) => keys++;
        owner.Show();

        TestModalDialog outer = new() { Width = 220, Height = 140 };
        TestModalDialog inner = new() { Width = 180, Height = 100 };
        try
        {
            Task<bool> outerTask = outer.ShowSoftModalAsync<bool>(owner);
            Task<bool> innerTask = inner.ShowSoftModalAsync<bool>(owner);

            inner.Close(true);
            Assert.True(await innerTask);

            owner.KeyPressQwerty(PhysicalKey.B, RawInputModifiers.None);
            Assert.Equal(0, keys);

            outer.Close(false);
            Assert.False(await outerTask);

            owner.KeyPressQwerty(PhysicalKey.B, RawInputModifiers.None);
            Assert.Equal(1, keys);
        }
        finally
        {
            if (inner.IsVisible)
            {
                inner.Close();
            }
            if (outer.IsVisible)
            {
                outer.Close();
            }
            owner.Close();
        }
    }

    private sealed class TestModalDialog : IdeWindow;

    /// <summary>One saved task of one name for each of two linked Gradle builds: each runs by its own wrapper in its folder, on its JDK with its classes, also once the window was
    /// opened again; with its link gone it is refused, and so is one that does not say which build it is of.</summary>
    [AvaloniaFact]
    [Trait("Category", "JVM")]
    public Task ASavedTaskOfEachLinkedBuildRunsInItsOwn() => RealBuilds.InAsync(async (root, state) =>
    {
        int[] jdks = RealBuilds.Jdks();
        RealBuilds.Gradle(root, "desktop", jdks[0]);
        RealBuilds.Gradle(root, "server", jdks[1]);
        EditorWindow window = await RealBuilds.OpenAsync(root, state, link: true, "desktop", "server");
        try
        {
            foreach (string build in new[] { "desktop", "server" })
                window.Session!.GradleRuns.Save(new(Guid.NewGuid(), "Say", ":core:say", []) { Owner = RealBuilds.Owner(window.Session.Linked, root, build) });
            for (int opened = 1; opened <= 2; opened++)
            {
                foreach ((string build, string other, int jdk) in new[] { ("server", "desktop", jdks[1]), ("desktop", "server", jdks[0]) })
                {
                    (int, int) before = (RealBuilds.Ran(root, build) + 1, RealBuilds.Ran(root, other));
                    Assert.Equal(0, await RunAsync(Saved(build)));
                    RealBuilds.Is(RealBuilds.Said(Output()), window.Session!.Linked, root, build, other, jdk);
                    Assert.Equal(before, (RealBuilds.Ran(root, build), RealBuilds.Ran(root, other)));
                }
                if (opened == 2) break;
                await RealBuilds.CloseAsync(window);
                window = await RealBuilds.OpenAsync(root, state, link: false, "desktop", "server");
            }

            (int, int) ran = (RealBuilds.Ran(root, "desktop"), RealBuilds.Ran(root, "server"));
            Assert.NotEqual(0, await RunAsync(Saved("desktop") with { Owner = null }));
            Assert.Contains("2 builds have it: desktop (Gradle), server (Gradle)", Output(), StringComparison.Ordinal);
            GradleRunConfiguration gone = Saved("server");
            Assert.Null(await RealBuilds.UnlinkAsync(window.Session!.Linked, root, "server"));
            Assert.NotEqual(0, await RunAsync(gone));
            Assert.Contains("The build in server is not linked now", Output(), StringComparison.Ordinal);
            Assert.Equal(ran, (RealBuilds.Ran(root, "desktop"), RealBuilds.Ran(root, "server")));
        }
        finally
        {
            await RealBuilds.CloseAsync(window);
        }

        string Output() => string.Join('\n', window.BuildTool.Output);
        GradleRunConfiguration Saved(string build) => window.Session!.GradleRuns.Reload().Configurations.Single(run => run.Owner is { } owner && Passenger.Core.PathNames.Same(owner.Root, Path.Combine(root, build)));
        async Task<int> RunAsync(GradleRunConfiguration run)
        {
            int exit = (await window.Session!.RunSavedGradleTaskAsync(run.Task, run.Arguments, "Running " + run.Name, TestContext.Current.CancellationToken, run.Owner)).ExitCode;
            // The run's last lines may still be queued for the window as its task ends: whatever was queued before this has run after it.
            await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => { }, Avalonia.Threading.DispatcherPriority.Background);
            return exit;
        }
    });
}
