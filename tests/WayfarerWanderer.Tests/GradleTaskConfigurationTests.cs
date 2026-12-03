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

        Assert.Equal([":gui:run", ":runGui", ":tools:gui:runGui"], GradleTaskDiscovery.Parse(report));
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

        Assert.Equal([":app:run", ":runGui"], GradleTaskDiscovery.Parse(report));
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
            Directory.Delete(directory, recursive: true);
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
}
