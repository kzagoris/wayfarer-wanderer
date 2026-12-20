using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Passenger.Core;
using WayfarerWanderer.App;
using WayfarerWanderer.Jvm;
using Xunit;

namespace WayfarerWanderer.Tests;

/// <summary>An import is never silent: after a real import of a build that does not evaluate, the window is open on the
/// folder all the same (its title, Build saying how the import ended) and a banner says why, with Try Again.</summary>
public class ImportStatusTests
{
    [Trait("Category", "JVM")]
    [AvaloniaFact]
    public async Task AnImportThatFailsLeavesTheFolderOpenAndABannerThatSaysWhy()
    {
        string root = WorkspaceImportTests.Copy("maven");
        File.WriteAllText(Path.Combine(root, "pom.xml"), "<project><modelVersion>4.0.0</modelVersion><broken>\n");
        WorkspaceTrust.Trust(root);
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Show();
        try
        {
            await window.OpenWorkspaceAsync(root, TestContext.Current.CancellationToken);
            // What the import told on its way is posted to the UI thread.
            Dispatcher.UIThread.RunJobs();
            string name = Path.GetFileName(root);
            Assert.Equal($"Wayfarer Wanderer - {name}", window.Title);
            Assert.True(window.ImportBanner.IsVisible);
            Assert.Equal($"Wayfarer could not import {name}", window.ImportBannerTitle.Text);
            Assert.False(string.IsNullOrWhiteSpace(window.ImportBannerText.Text));
            Assert.Null(window.ImportShown);
            Assert.Contains(window.BuildTool.Output, line => line.StartsWith($"Import of {root} failed after ", StringComparison.Ordinal));
            Assert.Contains(window.BuildTool.Output, line => line == $"Importing {root}…");

            // Repaired, Try Again imports it and puts the banner away.
            File.Copy(Path.Combine(WorkspaceImportTests.FixtureFolder("maven"), "pom.xml"), Path.Combine(root, "pom.xml"), overwrite: true);
            await window.TryImportAgainAsync();
            Dispatcher.UIThread.RunJobs();
            Assert.False(window.ImportBanner.IsVisible);
            Assert.NotNull(window.Session!.Snapshot);
        }
        finally
        {
            window.Close();
            await ProjectHosts.ReleaseAsync(root);
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root) ?? root);
        }
    }
}
