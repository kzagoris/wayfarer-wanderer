using Avalonia.Headless.XUnit;
using Passenger.Core;
using WayfarerWanderer.App;
using WayfarerWanderer.Jvm;
using Xunit;

namespace WayfarerWanderer.Tests;

/// <summary>The window's missing-JDK banner, after a real import: an IntelliJ module that names a JDK no JDK here meets
/// shows it, and Choose… with a JDK of the table, or Download… with the JDK it downloads, imports again and puts it
/// away.</summary>
[Collection(JvmTrustCollection.Name)]
public class MissingJdkBannerTests
{
    [AvaloniaFact]
    public async Task AMissingJdkShowsTheBannerAndChoosingOneImportsAgainAndPutsItAway()
    {
        // A name and a feature no JDK here has, so the test cannot pass by accident on a machine with every JDK.
        // Letters only: a release in the name (wanted-19…) would be asked for instead of the language level.
        string name = "wanted-" + new string([.. Guid.NewGuid().ToString("N")[..8].Select(c => char.IsDigit(c) ? (char)('g' + c - '0') : c)]);
        int absent = Math.Max(Environment.Version.Major, JdkEnvironment.Current.Registry.All().Select(jdk => jdk.Feature).DefaultIfEmpty(0).Max()) + 40;
        string root = WorkspaceImportTests.Copy("idea/course");
        string iml = Path.Combine(root, "Course.iml");
        File.WriteAllText(iml, File.ReadAllText(iml).Replace("<orderEntry type=\"inheritedJdk\" />",
            $"<orderEntry type=\"jdk\" jdkName=\"{name}\" jdkType=\"JavaSDK\" />", StringComparison.Ordinal));
        string misc = Path.Combine(root, ".idea", "misc.xml");
        File.WriteAllText(misc, File.ReadAllText(misc).Replace("languageLevel=\"JDK_25\"", $"languageLevel=\"JDK_{absent}\"", StringComparison.Ordinal));
        string jdk = TestFolders.Create("wayfarer-chosen-jdk-");
        Directory.CreateDirectory(Path.Combine(jdk, "bin"));
        File.WriteAllText(Path.Combine(jdk, "bin", OperatingSystem.IsWindows() ? "java.exe" : "java"), string.Empty);
        File.WriteAllText(Path.Combine(jdk, "release"), $"JAVA_VERSION=\"{absent}.0.1\"\nIMPLEMENTOR=\"Eclipse Adoptium\"\n");
        WorkspaceTrust.Trust(root);
        Func<ToolingJvm> before = ProjectHosts.FindJvm;
        ToolingJvm real = JdkEnvironment.Current.FindTooling();
        ProjectHosts.FindJvm = () => real;
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Show();
        try
        {
            await window.OpenWorkspaceAsync(root, TestContext.Current.CancellationToken);
            Assert.True(window.JdkBanner.IsVisible);
            Assert.Equal($"Module 'Course' needs JDK {absent} (any vendor). No installed JDK matches.", window.JdkBannerText.Text);
            Assert.True(window.DownloadJdkButton.IsEnabled);
            Assert.True(window.ChooseJdkButton.IsEnabled);

            MissingJdk? asked = null;
            window.PickJdk = missing =>
            {
                asked = missing;
                return Task.FromResult<Jdk?>(new Jdk("picked", jdk, $"{absent}.0.1", absent, "Eclipse Adoptium", JdkOrigin.Detected));
            };
            await window.ChooseJdkAsync();

            Assert.Equal(new JdkRequirement(name, absent, null, JdkRequirement.Idea), asked?.Requirement);
            Assert.Equal(name, JdkEnvironment.Current.Registry.Named(name)?.Name);
            Assert.False(window.JdkBanner.IsVisible);
            Assert.True(PathNames.Same(Path.GetFullPath(jdk), Assert.Single(window.Session!.Snapshot!.Modules).CompileToolchain.Home!));
        }
        finally
        {
            ProjectHosts.FindJvm = before;
            window.Close();
            await ProjectHosts.ReleaseAsync(root);
            JdkEnvironment.Current.Registry.Remove(name);
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root) ?? root);
            TestFolders.Delete(jdk);
        }
    }

    /// <summary>Elasticsearch on a machine without JDK 21: no module is read at all, as the whole import waits for the JDK
    /// Gradle itself is to run on.</summary>
    [AvaloniaFact]
    public async Task AnImportThatCannotStartWithoutAJdkOffersItAndRetriesOnceDownloaded()
    {
        int absent = Math.Max(Environment.Version.Major, JdkEnvironment.Current.Registry.All().Select(jdk => jdk.Feature).DefaultIfEmpty(0).Max()) + 40;
        ToolingJvm real = JdkEnvironment.Current.FindTooling();
        string root = WorkspaceImportTests.Copy("gradle");
        string daemon = Path.Combine(root, "gradle", "gradle-daemon-jvm.properties");
        File.WriteAllText(daemon, $"toolchainVersion={absent}\n");
        WorkspaceTrust.Trust(root);
        Func<ToolingJvm> before = ProjectHosts.FindJvm;
        ProjectHosts.FindJvm = () => real;
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Show();
        try
        {
            await window.OpenWorkspaceAsync(root, TestContext.Current.CancellationToken);
            await Wait.UntilAsync(() => window.JdkBanner.IsVisible, "the banner", () => $"{window.ImportBannerTitle.Text} {window.ImportBannerText.Text} {window.StatusText} {window.Session?.IsImporting} {string.Join("|", window.MissingJdkList)}", TimeSpan.FromSeconds(60));
            Assert.Equal($"Gradle needs JDK {absent} (any vendor). No installed JDK matches.", window.JdkBannerText.Text);
            Assert.False(window.ImportBanner.IsVisible);
            Assert.Null(window.Session!.Snapshot);

            JdkRequirement? asked = null;
            window.DownloadJdk = wanted =>
            {
                asked = wanted;
                // No JDK of that release exists to run Gradle: the project now asks for one that does.
                File.WriteAllText(daemon, $"toolchainVersion={real.Feature}\n");
                return Task.FromResult<Jdk?>(JdkEnvironment.Current.All().First(jdk => PathNames.Same(jdk.Home, real.Home)));
            };
            await window.DownloadMissingJdkAsync();

            Assert.Equal(new JdkRequirement(null, absent, null, JdkRequirement.GradleDaemon), asked);
            Assert.NotEmpty(window.Session.Snapshot!.Modules);
            Assert.True(!window.JdkBanner.IsVisible, window.JdkBannerText.Text);
        }
        finally
        {
            ProjectHosts.FindJvm = before;
            window.Close();
            await ProjectHosts.ReleaseAsync(root);
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root) ?? root);
        }
    }

    [AvaloniaFact]
    public async Task DownloadingTheMissingJdkImportsAgainAndPutsTheBannerAway()
    {
        // A name and a feature no JDK here has, so the test cannot pass by accident on a machine with every JDK.
        // Letters only: a release in the name (wanted-19…) would be asked for instead of the language level.
        string name = "wanted-" + new string([.. Guid.NewGuid().ToString("N")[..8].Select(c => char.IsDigit(c) ? (char)('g' + c - '0') : c)]);
        int absent = Math.Max(Environment.Version.Major, JdkEnvironment.Current.Registry.All().Select(jdk => jdk.Feature).DefaultIfEmpty(0).Max()) + 40;
        string root = WorkspaceImportTests.Copy("idea/course");
        string iml = Path.Combine(root, "Course.iml");
        File.WriteAllText(iml, File.ReadAllText(iml).Replace("<orderEntry type=\"inheritedJdk\" />",
            $"<orderEntry type=\"jdk\" jdkName=\"{name}\" jdkType=\"JavaSDK\" />", StringComparison.Ordinal));
        string misc = Path.Combine(root, ".idea", "misc.xml");
        File.WriteAllText(misc, File.ReadAllText(misc).Replace("languageLevel=\"JDK_25\"", $"languageLevel=\"JDK_{absent}\"", StringComparison.Ordinal));
        string jdk = TestFolders.Create("wayfarer-chosen-jdk-");
        Directory.CreateDirectory(Path.Combine(jdk, "bin"));
        File.WriteAllText(Path.Combine(jdk, "bin", OperatingSystem.IsWindows() ? "java.exe" : "java"), string.Empty);
        File.WriteAllText(Path.Combine(jdk, "release"), $"JAVA_VERSION=\"{absent}.0.1\"\nIMPLEMENTOR=\"Eclipse Adoptium\"\n");
        WorkspaceTrust.Trust(root);
        Func<ToolingJvm> before = ProjectHosts.FindJvm;
        ToolingJvm real = JdkEnvironment.Current.FindTooling();
        ProjectHosts.FindJvm = () => real;
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Show();
        try
        {
            await window.OpenWorkspaceAsync(root, TestContext.Current.CancellationToken);
            Assert.True(window.JdkBanner.IsVisible);
            Assert.Equal($"Module 'Course' needs JDK {absent} (any vendor). No installed JDK matches.", window.JdkBannerText.Text);
            Assert.True(window.DownloadJdkButton.IsEnabled);
            Assert.True(window.ChooseJdkButton.IsEnabled);

            JdkRequirement? asked = null;
            window.DownloadJdk = wanted =>
            {
                asked = wanted;
                return Task.FromResult<Jdk?>(JdkEnvironment.Current.Registry.Add(jdk, origin: JdkOrigin.Downloaded));
            };
            await window.DownloadMissingJdkAsync();

            // Kept under its own name: the IntelliJ name resolves to it by its release.
            Assert.Equal(new JdkRequirement(name, absent, null, JdkRequirement.Idea), asked);
            Assert.False(window.JdkBanner.IsVisible);
            Assert.True(PathNames.Same(Path.GetFullPath(jdk), Assert.Single(window.Session!.Snapshot!.Modules).CompileToolchain.Home!));
        }
        finally
        {
            ProjectHosts.FindJvm = before;
            window.Close();
            await ProjectHosts.ReleaseAsync(root);
            JdkEnvironment.Current.Registry.Remove(name);
            foreach (Jdk kept in JdkEnvironment.Current.Registry.All().Where(k => PathNames.Same(k.Home, jdk)))
            {
                JdkEnvironment.Current.Registry.Remove(kept.Name);
            }
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root) ?? root);
            TestFolders.Delete(jdk);
        }
    }
}
