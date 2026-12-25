using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Passenger.Core;
using WayfarerWanderer.App;
using WayfarerWanderer.Jvm;
using EditorActions = WayfarerWanderer.App.EditorActions;

namespace WayfarerWanderer.Tests;

/// <summary>The banner for missing JDKs where builds are linked: it looks at each of them, and serves the one it names alone.</summary>
public sealed partial class LinkedWindowTests
{
    private static readonly JdkRequirement Wanted = new(null, 99, null, JdkRequirement.Project);

    /// <summary>The builds whose project asks for a JDK 99, which each has once one is chosen for its folder.</summary>
    private readonly HashSet<string> lacking = new(PathNames.Comparer);

    /// <summary>A test with a JDK table of its own that has only <c>picked</c>, a JDK 99, and with no JDK chosen for any folder.</summary>
    private Task WithJdksAsync(Func<Jdk, Task> test) => ClosedAfterAsync(async () =>
    {
        JdkEnvironment before = JdkEnvironment.Current;
        try
        {
            JdkRegistry jdks = new(Path.Combine(state, "jdks.json"), () => [], state);
            JdkEnvironment.Current = new(jdks, new ProjectJdkChoices(null));
            string home = Path.Combine(state, "picked");
            Directory.CreateDirectory(Path.Combine(home, "bin"));
            File.WriteAllText(Path.Combine(home, "bin", OperatingSystem.IsWindows() ? "java.exe" : "java"), string.Empty);
            File.WriteAllText(Path.Combine(home, "release"), "JAVA_VERSION=\"99.0.1\"\nIMPLEMENTOR=\"Test\"\n");
            Jdk picked = jdks.Add(home, "picked");
            models.As = (folder, made) => !lacking.Contains(folder) ? made : made with
            {
                Modules = [.. made.Modules.Select(module => module with { CompileToolchain = new(JdkEnvironment.Current.Choices.Chosen(folder) is null ? null : home, 99, null) { Requirement = Wanted } })],
            };
            await test(picked);
            await CloseAsync();
        }
        finally
        {
            JdkEnvironment.Current = before;
        }
    });

    private int[] ReadsOfAll(params string[] folders) => [.. folders.Select(folder => models.Reads.GetValueOrDefault(PathNames.Canonical(In(folder))))];

    private static string None => "none";

    private string[] ChosenFor(params string[] folders) => [.. folders.Select(folder => JdkEnvironment.Current.Choices.Chosen(In(folder)) ?? None)];

    private Task BannerAsync(string words) => Wait.UntilAsync(() => Window.JdkBanner.IsVisible && Window.JdkBannerText.Text == words, "the banner to say: " + words, () => $"{Window.JdkBanner.IsVisible}: {Window.JdkBannerText.Text}");

    /// <summary>The opened folder's need comes first, then the links' in their order. Choose…, Download… and Project Structure… are each of the build named, which alone is read again.</summary>
    [AvaloniaFact]
    public Task TheBannerServesTheBuildItNamesAndThenTheNext() => WithJdksAsync(async picked =>
    {
        string[] all = [".", "desktop", "server"];
        lacking.UnionWith(all.Select(folder => In(folder)));
        await OpenAsync(own: true, "desktop", "server");
        await TaggedAsync("desktop", "Up to date");
        await TaggedAsync("server", "Up to date");
        List<(string Root, string? Page)> opened = [];
        Window.ShowStructure = dialog => { opened.Add((Path.GetFileName(dialog.Root), dialog.Page)); return Task.FromResult(false); };
        List<string> asked = [];
        Window.PickJdk = missing => { asked.Add(JdkEnvironment.Current.SayMissing([missing])); return Task.FromResult<Jdk?>(picked); };
        Window.DownloadJdk = wanted => { Assert.Equal(Wanted, wanted); return Task.FromResult<Jdk?>(picked); };
        async Task StructureOnAsync(string name)
        {
            opened.Clear();
            Window.ProjectStructureButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Wait.UntilAsync(() => opened.Count > 0, "Project Structure to open");
            Assert.Equal([(name, ProjectStructureDialog.ProblemsPage)], opened);
        }
        int[] reads = ReadsOfAll(all);

        await BannerAsync("The project needs JDK 99 (any vendor), and 2 more. No installed JDK matches.");
        await StructureOnAsync(Path.GetFileName(root));
        await Window.ChooseJdkAsync();
        Assert.Equal([reads[0] + 1, reads[1], reads[2]], ReadsOfAll(all));
        Assert.Equal(["picked", None, None], ChosenFor(all));

        await BannerAsync("The linked build desktop needs JDK 99 (any vendor), and 1 more. No installed JDK matches.");
        await StructureOnAsync("desktop");
        Window.ChooseJdkButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await BannerAsync("The linked build server needs JDK 99 (any vendor). No installed JDK matches.");
        Assert.Equal([reads[0] + 1, reads[1] + 1, reads[2]], ReadsOfAll(all));
        Assert.Equal(["picked", "picked", None], ChosenFor(all));

        await StructureOnAsync("server");
        await Window.DownloadMissingJdkAsync();
        await Wait.UntilAsync(() => !Window.JdkBanner.IsVisible, "the banner to go", () => Window.JdkBannerText.Text ?? string.Empty);
        Assert.Equal([.. reads.Select(read => read + 1)], ReadsOfAll(all));
        Assert.Equal(["picked", "picked", "picked"], ChosenFor(all));
        Assert.Equal(["The project needs JDK 99 (any vendor). No installed JDK matches.", "The linked build desktop needs JDK 99 (any vendor). No installed JDK matches."], asked);
    });

    /// <summary>Linked anew while its JDK is chosen, the same folder is another link, which was not asked about. One that was only read again is served.</summary>
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public Task AJdkIsForTheLinkItWasChosenFor(bool anew) => WithJdksAsync(async picked =>
    {
        lacking.Add(In("server"));
        await OpenAsync(own: true, "server");
        await TaggedAsync("server", "Up to date");
        await BannerAsync("The linked build server needs JDK 99 (any vendor). No installed JDK matches.");
        Window.PickJdk = async _ =>
        {
            if (anew)
            {
                Assert.Null(await Window.LinkedBuilds!.UnlinkAsync(RowNamed("server").Id));
                Assert.Null((await Session.Linked.LinkAsync(In("server"), null, Cancel)).Refusal?.Reason);
                await TaggedAsync("server", "Up to date");
            }
            else Assert.Null(await Window.LinkedBuilds!.ReloadAsync(RowNamed("server").Id));
            return picked;
        };
        await Window.ChooseJdkAsync();
        Assert.Equal([anew ? None : "picked"], ChosenFor("server"));
        if (anew) Assert.Equal("'server' is not linked any more, so no JDK was set for it", Window.StatusText);
    });

    /// <summary>With links the opened folder is given no JDK either once it is not trusted. That it is given one while it is: <see cref="TheBannerServesTheBuildItNamesAndThenTheNext"/>.</summary>
    [AvaloniaFact]
    public Task TheOpenedFolderIsGivenNoJdkOnceItsTrustIsGone() => WithJdksAsync(async picked =>
    {
        TrustNothing();
        WorkspaceTrust.Trust(root);
        lacking.Add(root);
        await OpenAsync(own: true, "server");
        await TaggedAsync("server", "Up to date");
        await BannerAsync("The project needs JDK 99 (any vendor). No installed JDK matches.");
        Window.PickJdk = _ =>
        {
            WorkspaceTrust.TakeBack(root);
            return Task.FromResult<Jdk?>(picked);
        };
        await Window.ChooseJdkAsync();
        Assert.Equal([None], ChosenFor("."));
        Assert.Equal("The opened folder is not trusted any more, so no JDK was set for it", Window.StatusText);
    });

    /// <summary>The build that was named as the button was pressed is served, though the banner names another by then. Once it is unlinked nothing is written and nothing read.</summary>
    [AvaloniaFact]
    public Task TheBuildNamedAsTheButtonWasPressedIsServedOrNone() => WithJdksAsync(async picked =>
    {
        string[] links = ["desktop", "server"];
        lacking.UnionWith(links.Select(folder => In(folder)));
        await OpenAsync(own: false, links);
        await TaggedAsync("desktop", "Up to date");
        await TaggedAsync("server", "Up to date");
        await BannerAsync("The linked build desktop needs JDK 99 (any vendor), and 1 more. No installed JDK matches.");
        Window.PickJdk = async _ =>
        {
            lacking.Remove(In("desktop"));
            Assert.Null(await Window.LinkedBuilds!.ReloadAsync(RowNamed("desktop").Id));
            await BannerAsync("The linked build server needs JDK 99 (any vendor). No installed JDK matches.");
            return picked;
        };
        int[] reads = ReadsOfAll(links);
        await Window.ChooseJdkAsync();
        Assert.Equal([reads[0] + 2, reads[1]], ReadsOfAll(links));
        Assert.Equal(["picked", None], ChosenFor(links));

        reads = ReadsOfAll(links);
        Window.PickJdk = async _ =>
        {
            Assert.Null(await Window.LinkedBuilds!.UnlinkAsync(RowNamed("server").Id));
            return picked;
        };
        await Window.ChooseJdkAsync();
        Assert.Equal(reads, ReadsOfAll(links));
        Assert.Equal(["picked", None], ChosenFor(links));
        Assert.Equal("'server' is not linked any more, so no JDK was set for it", Window.StatusText);
        await Wait.UntilAsync(() => !Window.JdkBanner.IsVisible, "the banner to go");
    });

    /// <summary>A build that could not be imported at all for want of a JDK is named too, and one whose module lacks one; not while its folder is not trusted.</summary>
    [AvaloniaFact]
    public Task ALinkThatFailedForWantOfAJdkIsNamed() => WithJdksAsync(async picked =>
    {
        await OpenAsync(own: true);
        Build("server");
        bool starts = false;
        models.Hold = folder => starts || !PathNames.Same(folder, In("server")) ? Task.CompletedTask
            : Task.FromException(new ProjectHostFailed("Gradle has no JDK to run on.", missingJdk: new JdkRequirement(null, 99, null, JdkRequirement.GradleDaemon)));
        Assert.Null((await Session.Linked.LinkAsync(In("server"), null, Cancel)).Refusal?.Reason);
        await TaggedAsync("server", "Import failed");
        await BannerAsync("Gradle for server needs JDK 99 (any vendor). No installed JDK matches.");
        List<(string Root, string? Page)> opened = [];
        Window.ShowStructure = dialog => { opened.Add((Path.GetFileName(dialog.Root), dialog.Page)); return Task.FromResult(false); };
        Window.ProjectStructureButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Wait.UntilAsync(() => opened.Count > 0, "Project Structure to open");
        Assert.Equal([(Path.GetFileName(root), ProjectStructureDialog.LinkedBuildsPage)], opened);

        // With Gradle's there, its module's is asked for next.
        models.As = (folder, made) => !PathNames.Same(folder, In("server")) ? made : made with
        {
            Modules = [.. made.Modules.Select(module => module with { CompileToolchain = new(null, 99, null) { Requirement = Wanted with { Source = JdkRequirement.GradleToolchain } } })],
        };
        int[] reads = ReadsOfAll(".", "server");
        Window.PickJdk = _ => { starts = true; return Task.FromResult<Jdk?>(picked); };
        await Window.ChooseJdkAsync();
        Assert.Equal([reads[0], reads[1] + 1], ReadsOfAll(".", "server"));
        await BannerAsync("Module 'core' of server needs JDK 99 (any vendor). No installed JDK matches.");

        using (WorkspaceTrust.Ask(In("server")))
        {
            await TaggedAsync("server", "Not trusted");
            await Wait.UntilAsync(() => !Window.JdkBanner.IsVisible, "the banner to go");
        }
    });

    /// <summary>A run configuration of a link that names a JDK there is not says of which build it is; choosing one keeps it under that name and reads nothing again.</summary>
    [AvaloniaFact]
    public Task ARunConfigurationsJdkIsOfItsBuild() => WithJdksAsync(async picked =>
    {
        await OpenAsync(own: true, "server");
        await TaggedAsync("server", "Up to date");
        // Else a real one starts for the open file, on the JDK that is none.
        TestLanguageSession.Install(Window, root);
        // One that the table has is kept under the name it has there.
        JdkEnvironment.Current.Registry.Remove(picked.Name);
        ToEditor("server");
        Window.PickRunJdk = _ => Task.FromResult<string?>("absent-98");
        await Window.ChooseRunJdkAsync();
        int[] reads = ReadsOfAll(".", "server");
        Take(EditorActions.Run);
        await Wait.UntilAsync(() => Window.JdkBanner.IsVisible, "the banner");
        Assert.StartsWith("The run configuration 'Main' of server needs ", Window.JdkBannerText.Text, StringComparison.Ordinal);
        Assert.Empty(Ran("server"));
        Window.PickJdk = _ => Task.FromResult<Jdk?>(picked);
        await Window.ChooseJdkAsync();
        Assert.False(Window.JdkBanner.IsVisible);
        Assert.NotNull(JdkEnvironment.Current.Registry.Named("absent-98"));
        Assert.Equal(reads, ReadsOfAll(".", "server"));

        // It goes with its link.
        Window.PickRunJdk = _ => Task.FromResult<string?>("absent-97");
        await Window.ChooseRunJdkAsync();
        Take(EditorActions.Run);
        await Wait.UntilAsync(() => Window.JdkBanner.IsVisible, "the banner");
        Assert.Null(await Window.LinkedBuilds!.UnlinkAsync(RowNamed("server").Id));
        await Wait.UntilAsync(() => !Window.JdkBanner.IsVisible, "the banner to go", () => Window.JdkBannerText.Text ?? string.Empty);
    });
}
