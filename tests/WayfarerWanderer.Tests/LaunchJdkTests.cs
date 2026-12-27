using System.Diagnostics;
using Avalonia.Headless.XUnit;
using Passenger.Core;
using WayfarerWanderer.App;
using WayfarerWanderer.Jvm;
using Xunit;

namespace WayfarerWanderer.Tests;

/// <summary>A run configuration's own JDK, by name: found by name or by the release the name carries, refused when older
/// than the module compiles for, launched directly on, and shown in the missing-JDK banner when none matches.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed class LaunchJdkTests : IDisposable
{
    private readonly string root = TestFolders.Create("wayfarer-launch-jdk-");

    public void Dispose() => TestFolders.Delete(root);

    [Fact]
    public void ANamedJdkResolvesByNameThenByItsReleaseAndAnOlderOneIsRefused()
    {
        JdkRegistry registry = new(null, () => [], Path.Combine(root, "no-intellij"));
        Jdk seventeen = registry.Add(FakeJdk("c17", "17.0.12", "Amazon.com Inc."), "work-17");
        Jdk twentyOne = registry.Add(FakeJdk("t21", "21.0.5", "Eclipse Adoptium"));
        JvmModule module = Module(compilesFor: 17);

        JdkEnvironment environment = new(registry, new ProjectJdkChoices(null));
        Assert.Equal(seventeen.Home, environment.ResolveLaunchHome(module, Configuration("work-17")));
        Assert.Equal(twentyOne.Home, environment.ResolveLaunchHome(module, Configuration("corretto-21")));
        LaunchJdkMissingException missing = Assert.Throws<LaunchJdkMissingException>(() => environment.ResolveLaunchHome(module, Configuration("zulu-25")));
        Assert.Equal(new JdkRequirement("zulu-25", 25, null, JdkRequirement.Launch), missing.Requirement);
        InvalidDataException old = Assert.Throws<InvalidDataException>(() => environment.ResolveLaunchHome(Module(compilesFor: 21), Configuration("work-17")));
        Assert.Contains("Java 17", old.Message, StringComparison.Ordinal);
        Assert.Contains("Java 21", old.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AJdkNameCarriesItsReleaseAsTheHostReadsIt()
    {
        Assert.Equal(21, JdkRequirement.FeatureOfName("corretto-21"));
        Assert.Equal(21, JdkRequirement.FeatureOfName("temurin-21.0.5"));
        Assert.Equal(17, JdkRequirement.FeatureOfName("17 (2)"));
        Assert.Equal(8, JdkRequirement.FeatureOfName("1.8"));
        Assert.Equal(8, JdkRequirement.FeatureOfName("jdk1.8.0_202"));
        Assert.Equal(21, JdkRequirement.FeatureOfName("JDK-21"));
        Assert.Null(JdkRequirement.FeatureOfName("my-jdk-v2"));
        Assert.Null(JdkRequirement.FeatureOfName("wanted-0012ab34"));
        Assert.Null(JdkRequirement.FeatureOfName("Project JDK"));
    }

    [Fact]
    public void ADirectLaunchRunsOnTheNamedJdk()
    {
        string name = "launch-" + Guid.NewGuid().ToString("N")[..8];
        // A test's own environment, never the app's shared table.
        JdkRegistry registry = new(null, () => [], Path.Combine(root, "no-intellij"));
        Jdk jdk = registry.Add(FakeJdk("named", "21.0.5", "Eclipse Adoptium"), name);
        JvmModule module = Module(compilesFor: 17);
        WorkspaceSnapshot snapshot = new(1, root, JvmBuildSystem.Gradle, "settings.gradle.kts", module.ImportToolchain, [module]);
        DirectJvmLaunchAdapter adapter = new() { Jdks = new JdkEnvironment(registry, new ProjectJdkChoices(null)) };
        ProcessStartInfo start = adapter.Command(snapshot, Configuration(name));
        Assert.Equal(Path.Combine(jdk.Home, "bin", OperatingSystem.IsWindows() ? "java.exe" : "java"), start.FileName);
    }

    [Fact]
    public void VmOptionsGoToTheJvmAheadOfTheClasspathAndTheMainClass()
    {
        Assert.Equal(["--enable-native-access=ALL-UNNAMED", "-Dname=a b", "-Xmx512m"],
            VmOptionsLine.Split("  --enable-native-access=ALL-UNNAMED \"-Dname=a b\"   -Xmx512m "));
        Assert.Equal("--enable-native-access=ALL-UNNAMED \"-Dname=a b\"", VmOptionsLine.Join(["--enable-native-access=ALL-UNNAMED", "-Dname=a b"]));
        Assert.Empty(VmOptionsLine.Split("   "));

        string java = FakeJdk("vm", "21.0.5", "Eclipse Adoptium");
        JvmToolchain toolchain = new(java, 21, null);
        JvmModule module = new("app", "app", root, toolchain, toolchain, toolchain, ["run"],
            [new JvmMainClass("example.App", string.Empty)]) { Key = TestKeys.Module("app"), SourceSets = [HandModels.MainSet("app", compile: ["app.jar"], runtime: ["app.jar"])] };
        WorkspaceSnapshot snapshot = new(1, root, JvmBuildSystem.Idea, ".idea", toolchain, [module]);
        ProcessStartInfo start = new DirectJvmLaunchAdapter().Command(snapshot,
            new JvmLaunchConfiguration { Name = "App", Module = "app", MainClass = "example.App", VmOptions = ["--enable-native-access=ALL-UNNAMED"], Arguments = ["x"] });
        Assert.Equal(["--enable-native-access=ALL-UNNAMED", "-cp", "app.jar", "example.App", "x"], start.ArgumentList);
    }

    [AvaloniaFact]
    public async Task EditVmOptionsSavesThemInTheMainClasssRunConfiguration()
    {
        string project = WorkspaceImportTests.Copy("idea/course");
        Jdk? own = JdkEnvironment.Current.Registry.All().FirstOrDefault(jdk => jdk.Feature >= 8);
        Assert.SkipWhen(own is null, "No JDK here for the project itself.");
        string misc = Path.Combine(project, ".idea", "misc.xml");
        File.WriteAllText(misc, File.ReadAllText(misc).Replace("project-jdk-name=\"openjdk-25\"", $"project-jdk-name=\"{own!.Name}\"", StringComparison.Ordinal)
            .Replace("languageLevel=\"JDK_25\"", own.Feature <= 8 ? "languageLevel=\"JDK_1_8\"" : $"languageLevel=\"JDK_{own.Feature}\"", StringComparison.Ordinal));
        WorkspaceTrust.Trust(project);
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Show();
        try
        {
            await window.OpenWorkspaceAsync(project, TestContext.Current.CancellationToken);
            Assert.NotNull(window.Actions.Registry[EditorActions.EditVmOptions]);
            string? shown = null;
            window.AskVmOptions = configuration =>
            {
                shown = VmOptionsLine.Join(configuration.VmOptions);
                return Task.FromResult<string?>("--enable-native-access=ALL-UNNAMED -Xmx256m");
            };
            await window.EditVmOptionsAsync();
            Assert.Equal(string.Empty, shown);
            JvmLaunchConfiguration saved = Assert.Single(await window.Session!.Launches.ListAsync(TestContext.Current.CancellationToken));
            Assert.Equal(["--enable-native-access=ALL-UNNAMED", "-Xmx256m"], saved.VmOptions);

            // Asked again, the field holds what was saved; Cancel leaves it.
            window.AskVmOptions = configuration =>
            {
                shown = VmOptionsLine.Join(configuration.VmOptions);
                return Task.FromResult<string?>(null);
            };
            await window.EditVmOptionsAsync();
            Assert.Equal("--enable-native-access=ALL-UNNAMED -Xmx256m", shown);
            Assert.Equal(["--enable-native-access=ALL-UNNAMED", "-Xmx256m"], Assert.Single(await window.Session!.Launches.ListAsync(TestContext.Current.CancellationToken)).VmOptions);
        }
        finally
        {
            window.Close();
            await ProjectHosts.ReleaseAsync(project);
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(project) ?? project);
        }
    }

    [AvaloniaFact]
    public async Task ARunConfigurationsMissingJdkShowsTheBannerAndChoosingOneKeepsItUnderThatName()
    {
        int absent = Math.Max(Environment.Version.Major, JdkEnvironment.Current.Registry.All().Select(jdk => jdk.Feature).DefaultIfEmpty(0).Max()) + 40;
        string wanted = $"nowhere-{absent}";
        string project = WorkspaceImportTests.Copy("idea/course");
        string chosen = FakeJdk("chosen", $"{absent}.0.1", "Eclipse Adoptium");
        // The project itself names a JDK of this machine, so only the run configuration's is missing.
        Jdk? own = JdkEnvironment.Current.Registry.All().FirstOrDefault(jdk => jdk.Feature >= 8);
        Assert.SkipWhen(own is null, "No JDK here for the project itself.");
        string misc = Path.Combine(project, ".idea", "misc.xml");
        File.WriteAllText(misc, File.ReadAllText(misc).Replace("project-jdk-name=\"openjdk-25\"", $"project-jdk-name=\"{own!.Name}\"", StringComparison.Ordinal)
            .Replace("languageLevel=\"JDK_25\"", own.Feature <= 8 ? "languageLevel=\"JDK_1_8\"" : $"languageLevel=\"JDK_{own.Feature}\"", StringComparison.Ordinal));
        WorkspaceTrust.Trust(project);
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Show();
        try
        {
            await window.OpenWorkspaceAsync(project, TestContext.Current.CancellationToken);
            Assert.False(window.JdkBanner.IsVisible);
            window.PickRunJdk = _ => Task.FromResult<string?>(wanted);
            await window.ChooseRunJdkAsync();
            JvmLaunchConfiguration saved = Assert.Single(await window.Session!.Launches.ListAsync(TestContext.Current.CancellationToken));
            Assert.Equal((wanted, string.Empty), (saved.Jdk, saved.JavaHome));

            await window.RunCurrentAsync();
            Assert.True(window.JdkBanner.IsVisible);
            Assert.Equal($"The run configuration '{saved.Name}' needs JDK {absent} (any vendor). No installed JDK matches.", window.JdkBannerText.Text);

            window.PickJdk = _ => Task.FromResult<Jdk?>(new Jdk("picked", chosen, $"{absent}.0.1", absent, "Eclipse Adoptium", JdkOrigin.Detected));
            await window.ChooseJdkAsync();
            Assert.False(window.JdkBanner.IsVisible);
            Assert.True(PathNames.Same(Path.GetFullPath(chosen), JdkEnvironment.Current.Registry.Named(wanted)!.Home));
        }
        finally
        {
            window.Close();
            JdkEnvironment.Current.Registry.Remove(wanted);
            await ProjectHosts.ReleaseAsync(project);
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(project) ?? project);
        }
    }

    private JvmModule Module(int compilesFor)
    {
        JvmToolchain toolchain = new(null, compilesFor, null);
        return new JvmModule("app", "app", root, toolchain, toolchain, toolchain, ["run"],
            [new JvmMainClass("example.App", string.Empty)]) { Key = TestKeys.Module("app"), SourceSets = [HandModels.MainSet("app", compile: ["app.jar"], runtime: ["app.jar"])] };
    }

    private static JvmLaunchConfiguration Configuration(string jdk) =>
        new() { Name = "App", Module = "app", MainClass = "example.App", Jdk = jdk };

    private string FakeJdk(string name, string version, string vendor)
    {
        string home = Path.Combine(root, name);
        Directory.CreateDirectory(Path.Combine(home, "bin"));
        File.WriteAllText(Path.Combine(home, "bin", OperatingSystem.IsWindows() ? "java.exe" : "java"), string.Empty);
        File.WriteAllText(Path.Combine(home, "release"), $"JAVA_VERSION=\"{version}\"\nIMPLEMENTOR=\"{vendor}\"\n");
        return home;
    }
}
