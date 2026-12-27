using System.Diagnostics;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Passenger.Core;
using WayfarerWanderer.App.Previews;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>What a preview of a file is drawn with: the module and source set the file is in, as the project has them now.</summary>
public sealed class PreviewTargetTests : IDisposable
{
    private readonly string root = TestFolders.Create("wayfarer-preview-target-");

    public void Dispose() => TestFolders.Delete(root);

    private string At(params string[] parts) => Path.Combine([root, .. parts]);

    private JvmModule Module(string library)
    {
        JvmToolchain jdk = new(At("jdk"), 21, null);
        JvmSourceSet Set(string name, params string[] more) => new($"app:{name}", name, name == "test",
            [new(At("app", "src", name, "resources"), name == "test" ? JvmSourceKind.TestResources : JvmSourceKind.MainResources)],
            [Directory.CreateDirectory(At("out", name, "classes")).FullName, Directory.CreateDirectory(At("out", name, "resources")).FullName], [],
            [.. more.Prepend(At("out", name, "classes")).Select(path => new JvmClasspathEntry(path, null, null))]) { Key = TestKeys.Set($"app:{name}") };
        return new("app", "app", At("app"), jdk, jdk, jdk, [], [])
            { Key = TestKeys.Module("app"), SourceSets = [Set("main", At(library), At("shared.jar"), At(library)), Set("test", At("junit.jar")), Set("samples", At("samples.jar"))] };
    }

    /// <summary>A module read again with another classpath is another previewer's, and an answer of the one before is not shown over its.</summary>
    [AvaloniaFact]
    public async Task AModuleThatChangedIsDrawnByAnotherPreviewer()
    {
        List<Told> started = [];
        List<int> shown = [];
        using PreviewHost<FxmlPreviewRequest> host = new(Previewer.Fxml, "hung")
        {
            Connect = _ =>
            {
                started.Add(new Told());
                return (started[^1], null);
            },
        };
        host.Replied += (_, reply) => shown.Add(reply.Sequence);
        string view = At("app", "src", "main", "resources", "a.fxml");
        FxmlPreviewRequest request = new() { Sequence = 1, Path = view, Xaml = "" };
        Assert.Null(host.Send(new PreviewTarget(view, root, Module("one.jar")), request));
        // Read again to the same: the same previewer.
        Assert.Null(host.Send(new PreviewTarget(view, root, Module("one.jar")), request with { Sequence = 2 }));
        await Wait.UntilAsync(() => started.Count > 0, "the previewer to start");
        Assert.Single(started);
        Assert.Null(host.Send(new PreviewTarget(view, root, Module("two.jar")), request with { Sequence = 3 }));
        await Wait.UntilAsync(() => started.Count > 1, "the other previewer to start");
        Assert.Equal(2, started.Count);
        Assert.True(started[0].Disposed);
        started[0].Reply(2);
        started[1].Reply(3);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal([3], shown);
        host.Dispose();
        Assert.True(started[1].Disposed);
        Assert.Equal("The window is closing", host.Send(new PreviewTarget(view, root, Module("two.jar")), request with { Sequence = 4 }));
        Assert.Equal(2, started.Count);
    }

    /// <summary>A file is drawn with what its own set runs on, both its outputs among it, and one of no set with what main does.</summary>
    [Theory]
    // In the set's own order, and one that is there twice stays twice.
    [InlineData("main", "one.jar", "shared.jar", "one.jar")]
    [InlineData("test", "junit.jar")]
    [InlineData("samples", "samples.jar")]
    public async Task AFileIsDrawnWithItsOwnSet(string set, params string[] libraries)
    {
        JvmModule app = Module("one.jar");
        WorkspaceSnapshot snapshot = new(1, root, JvmBuildSystem.Gradle, "settings.gradle", app.ImportToolchain, [app]);
        string view = At("app", "src", set, "resources", "a.fxml");
        // As it is found before the snapshot's answers are made, and by them.
        JvmTarget before = JvmTarget.OfFile(snapshot, view)!;
        await snapshot.PrepareQueriesAsync(TestContext.Current.CancellationToken);
        JvmTarget held = JvmTarget.OfFile(snapshot, view)!;
        Assert.Equal((set, set), (before.SetName, held.SetName));
        string expected = string.Join(Path.PathSeparator, ["previewer.jar", At("out", set, "classes"), .. libraries.Select(library => At(library)), At("out", set, "resources")]);
        foreach (Previewer previewer in new[] { Previewer.Fxml, Previewer.Form, Previewer.Compose })
        {
            ProcessStartInfo start = previewer.Command(held.Of, held.In, "previewer.jar").Start!;
            Assert.Equal(expected, start.ArgumentList[start.ArgumentList.IndexOf("-cp") + 1]);
        }
        Assert.Contains(At("app", "src", set, "resources"), FxmlPreviewer.ResourceRoots(held.Of, held.In));
        Assert.Contains(At("app", "src", set, "resources"), FormPreviewer.ResourceRoots(snapshot, held.Of, held.In));
        Assert.Equal("main", JvmTarget.OfFile(snapshot, At("app", "docs", "a.fxml"))!.SetName);
        Assert.Null(JvmTarget.OfFile(snapshot, At("elsewhere", "a.fxml")));
    }

    private sealed class Told : IPreviewTransport<FxmlPreviewRequest>
    {
        public event EventHandler<PreviewReply>? Replied;

        public event EventHandler<string>? Ended
        {
            add { }
            remove { }
        }

        public bool Disposed { get; private set; }

        public void Reply(int sequence) => Replied?.Invoke(this, new PreviewReply { Kind = "frame", Sequence = sequence });

        public void Send(FxmlPreviewRequest request)
        {
        }

        public void Dispose() => Disposed = true;
    }
}
