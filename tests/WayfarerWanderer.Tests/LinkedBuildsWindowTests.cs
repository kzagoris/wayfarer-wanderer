using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Passenger.Core;
using WayfarerWanderer.App;
using WayfarerWanderer.Jvm;
using EditorActions = WayfarerWanderer.App.EditorActions;

namespace WayfarerWanderer.Tests;

/// <summary>Linked builds from beginning to end in the window, on real builds by their real wrappers: desktop (Gradle) and server (Maven), each with a module core. With importers that answer
/// by hand in <see cref="LinkedWindowTests"/>.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed class LinkedBuildsWindowTests
{
    private static readonly TimeSpan Long = TimeSpan.FromMinutes(3);

    private static LinkedBuildRow? RowOf(EditorWindow window, string name) => window.LinkedBuilds!.Builds.SingleOrDefault(item => item.Row.Name == name)?.Row;

    private static Task TaggedAsync(EditorWindow window, string name, string tag) => Wait.UntilAsync(() => RowOf(window, name)?.Tag == tag, $"{name} to be {tag}",
        () => string.Join('\n', window.LinkedBuilds!.Builds.Select(item => $"{item.Row.Name}: {item.Row.Tag}, {item.Row.Detail}")), Long);

    private static string[] Links(EditorWindow window) => [.. window.LinkedBuilds!.Builds.Where(item => !item.Row.IsOwn).Select(item => item.Row.Name)];

    private static string Chosen(EditorWindow window)
    {
        window.UpdateToolbar();
        return ((DockPanel)window.RunConfigWidget.Content!).Children.OfType<TextBlock>().Single().Text!;
    }

    private static string? WhyNot(EditorWindow window, string action) => window.Actions.Registry.WhyNot(action, window.Actions.Registry.Context());

    private static string Built(EditorWindow window) => string.Join('\n', window.BuildTool.Output);

    /// <summary>Linked by the keys; its POM broken: the row has the reason and the time of the model it still works from, and Run starts from that and says so. Mended it is up to date. Unlinked by
    /// the keys no file of it changed, and its program goes on.</summary>
    [AvaloniaFact]
    [Trait("Category", "JVM")]
    public Task ABrokenPomIsSaidAndMendedAndUnlinkingLeavesFilesAndPrograms() => RealBuilds.InAsync(async (root, state) =>
    {
        int[] jdks = RealBuilds.Jdks();
        RealBuilds.Make(root, jdks[0], jdks[1]);
        string server = Path.Combine(root, "server"), core = Path.Combine(server, "core"), waits = Path.Combine(core, "src", "main", "java", "example", "Waits.java");
        string Main(string build) => Path.Combine(root, build, "core", "src", "main", "java", "example", "Main.java");
        File.WriteAllText(waits, """
            package example;

            import java.nio.file.*;

            public class Waits {
                public static void main(String[] args) throws Exception {
                    Files.writeString(Path.of("begun.txt"), "begun");
                    for (int i = 0; i < 1200 && !Files.exists(Path.of("go.txt")); i++) Thread.sleep(100);
                    Files.writeString(Path.of("ended.txt"), Files.exists(Path.of("go.txt")) ? "told" : "gave up");
                }
            }

            """);
        EditorWindow window = await RealBuilds.OpenAsync(root, state, link: true, "desktop");
        try
        {
            await LinkedKeys.LinkAsync(window, "server", "Maven build: server/pom.xml");
            await TaggedAsync(window, "server", "Up to date");
            foreach (string build in new[] { "desktop", "server" })
            {
                window.OpenSource(Main(build));
                Assert.Equal($"core · Main ({build})", Chosen(window));
            }

            string pom = Path.Combine(server, "pom.xml"), good = File.ReadAllText(pom);
            string imported = RowOf(window, "server")!.Detail["Imported ".Length..];
            File.WriteAllText(pom, good.Replace("</project>", "<broken>", StringComparison.Ordinal));
            Assert.True(window.Editor.Focus());
            LinkedKeys.Find(window, "Reload Linked Build");
            await TaggedAsync(window, "server", "Import failed");
            string failed = RowOf(window, "server")!.Detail;
            Assert.EndsWith($" Using the model from {imported}", failed, StringComparison.Ordinal);
            Assert.Contains("pom.xml", failed, StringComparison.Ordinal);
            Assert.Equal("Up to date", RowOf(window, "desktop")!.Tag);
            SelectedBuild old = window.Session!.Linked.BuildOfFile(Main("server")).Build!;
            Assert.True(PathNames.Same(old.Snapshot.Root, server) && old.Snapshot.Module("core") is not null, old.Snapshot.Root);
            Assert.Equal("core · Main (server)", Chosen(window));
            Assert.Null(WhyNot(window, EditorActions.Run));
            int ran = RealBuilds.Ran(root, "server");
            Assert.Null(window.Actions.Registry.Run(EditorActions.Run));
            await Wait.UntilAsync(() => RealBuilds.Ran(root, "server") == ran + 1 && !window.Session!.IsRunning, "Maven to be started from the older model", () => Built(window), Long);
            Assert.Contains("The last import of the linked build server failed: this uses the model of the last import that read the build files.", Built(window), StringComparison.Ordinal);

            File.WriteAllText(pom, good);
            Assert.True(window.Editor.Focus());
            LinkedKeys.Find(window, "Reload Linked Build");
            await TaggedAsync(window, "server", "Up to date");
            Assert.Matches(@"^Imported \d\d:\d\d$", RowOf(window, "server")!.Detail);

            window.OpenSource(waits);
            Assert.Null(window.Actions.Registry.Run(EditorActions.Run));
            await Wait.UntilAsync(() => WorkspaceImportTests.CanBeRead(Path.Combine(core, "begun.txt")), "the program to begin", () => Built(window), Long);
            Assert.DoesNotContain("The last import of", Built(window), StringComparison.Ordinal);
            Dictionary<string, string> before = LinkedKeys.Files(server);
            Assert.True(window.Editor.Focus());
            LinkedKeys.Find(window, "Unlink Build…");
            await LinkedKeys.AnswerAsync(window, "Unlink");
            await Wait.UntilAsync(() => Links(window) is ["desktop"], "server to be unlinked", () => string.Join(", ", Links(window)));
            Assert.Equal(before, LinkedKeys.Files(server));
            Assert.False(File.Exists(Path.Combine(core, "ended.txt")));
            File.WriteAllText(Path.Combine(core, "go.txt"), "go");
            await Wait.UntilAsync(() => File.Exists(Path.Combine(core, "ended.txt")) && !window.Session!.IsRunning, "the program to go on to its end", () => Built(window), Long);
            Assert.Equal("told", File.ReadAllText(Path.Combine(core, "ended.txt")));
        }
        finally
        {
            await RealBuilds.CloseAsync(window);
        }
    });

    /// <summary>The links of a folder opened again are there in the order they were linked in, and imported; one unlinked before is not. One whose folder went meanwhile is Unavailable, and is
    /// unlinked on the page by the keys.</summary>
    [AvaloniaFact]
    [Trait("Category", "JVM")]
    public Task TheLinksAreThereAgainInTheirOrder() => RealBuilds.InAsync(async (root, state) =>
    {
        int[] jdks = RealBuilds.Jdks();
        RealBuilds.Make(root, jdks[0], jdks[1]);
        RealBuilds.Gradle(root, "legacy", jdks[0]);
        EditorWindow window = await RealBuilds.OpenAsync(root, state, link: true, "server", "legacy", "desktop");
        try
        {
            Assert.Equal(["server", "legacy", "desktop"], Links(window));
            Assert.Null(await RealBuilds.UnlinkAsync(window.Session!.Linked, root, "legacy"));
            await RealBuilds.CloseAsync(window);

            window = await RealBuilds.OpenAsync(root, state, link: false, "server", "desktop");
            await TaggedAsync(window, "server", "Up to date");
            await TaggedAsync(window, "desktop", "Up to date");
            Assert.Equal(["server", "desktop"], Links(window));
            Assert.Equal(2, window.Session!.Linked.Builds.Count(build => build.IsLink));
            Assert.All(window.Session.Linked.Builds, build => Assert.NotNull(build.Snapshot.Module("core")));
            await RealBuilds.CloseAsync(window);

            await WorkspaceImportTests.EndAllHostsAsync();
            Directory.Move(Path.Combine(root, "server"), Path.Combine(state, "server"));
            window = await RealBuilds.OpenAsync(root, state, link: false, "desktop");
            await TaggedAsync(window, "server", "Unavailable");
            Assert.NotEqual(string.Empty, RowOf(window, "server")!.Detail);
            Assert.Equal(["server", "desktop"], Links(window));
            LinkedKeys.Find(window, "Linked Builds…");
            ProjectStructureDialog page = await LinkedKeys.DialogAsync<ProjectStructureDialog>(window);
            LinkedKeys.TabTo(page, "Unlink server");
            await LinkedKeys.AnswerAsync(page, "Unlink");
            await Wait.UntilAsync(() => Links(window) is ["desktop"], "server to be unlinked", () => string.Join(", ", Links(window)));
            LinkedKeys.TabTo(page, "Close");
            Assert.False(page.IsVisible);
            Assert.True(File.Exists(Path.Combine(state, "server", "pom.xml")));
        }
        finally
        {
            await RealBuilds.CloseAsync(window);
        }
    });
}
