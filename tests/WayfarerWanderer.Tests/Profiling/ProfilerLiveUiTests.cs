using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Passenger.Core;
using Passenger.Text;
using WayfarerWanderer.App;
using Passenger.Editor;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Testing;
using WayfarerWanderer.App.Shell.Profiling;
using WayfarerWanderer.Jvm;
using WayfarerWanderer.Jvm.Profiling;

namespace WayfarerWanderer.Tests.Profiling;

/// <summary>Live profiling as the window offers it: the recording's bar in each state, the dialog that lists the running
/// JVMs, the Profile button and its actions, and a folder not trusted, which profiles nothing but opens a recording.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed class ProfilerLiveUiTests
{
    private const string Both = "Get Snapshot, Stop Profiling";

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [AvaloniaTheory]
    [InlineData(JvmRecordingOwnership.Launched, JvmRecordingState.Recording, true, "Recording", Both + ", Stop Program")]
    [InlineData(JvmRecordingOwnership.Attached, JvmRecordingState.Recording, true, "Recording", Both + ", Detach")]
    [InlineData(JvmRecordingOwnership.Launched, JvmRecordingState.Recording, false, "Starting", "Stop Program")]
    [InlineData(JvmRecordingOwnership.Launched, JvmRecordingState.Snapshotting, true, "Writing snapshot", "Stop Program")]
    [InlineData(JvmRecordingOwnership.Attached, JvmRecordingState.Snapshotting, true, "Writing snapshot", "")]
    [InlineData(JvmRecordingOwnership.Launched, JvmRecordingState.StoppingProgram, true, "Stopping program", "")]
    [InlineData(JvmRecordingOwnership.Attached, JvmRecordingState.Detaching, true, "Detaching", "")]
    public void TheBarOffersWhatTheRecordingsStateAllows(JvmRecordingOwnership ownership, JvmRecordingState state, bool ready, string says, string offers)
    {
        ProfilerView view = new();
        Window window = Host(view);
        List<JvmRecordingAction> asked = [];
        view.RecordingActionRequested += (_, action) => asked.Add(action);
        try
        {
            view.ShowLive(Live(ownership, state, ready));
            window.Show();
            Settle(window);
            string[] texts = Texts(view);
            Assert.Contains(says, texts);
            Assert.Contains("1:05  ·  Orders  ·  High detail", texts);
            Button[] shown = [.. Buttons(view).Where(button => button.Content is "Get Snapshot" or "Stop Profiling" or "Stop Program" or "Detach")];
            Assert.Equal(["Get Snapshot", "Stop Profiling", ownership == JvmRecordingOwnership.Launched ? "Stop Program" : "Detach"], shown.Select(button => button.Content));
            Assert.Equal(offers, string.Join(", ", shown.Where(button => button.IsEnabled).Select(button => button.Content)));
            Assert.All(shown, button => Assert.Equal(button.IsEnabled, ToolTip.GetTip(button) is null));
            // A recording on disk can be opened whatever is recorded now.
            Assert.True(Assert.Single(Buttons(view), button => button.Content is "Open Snapshot…").IsEnabled);
            foreach (Button button in shown.Where(button => button.IsEnabled))
            {
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            Assert.Equal(offers, string.Join(", ", asked.Select(action => action switch
            {
                JvmRecordingAction.GetSnapshot => "Get Snapshot",
                JvmRecordingAction.StopProfiling => "Stop Profiling",
                JvmRecordingAction.StopProgram => "Stop Program",
                _ => "Detach",
            })));

            view.ShowLive(null);
            Settle(window);
            Assert.DoesNotContain(Buttons(view), button => button.Content is "Get Snapshot");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task TheLiveBarIsPictured()
    {
        ProfilerView view = new();
        Window window = Host(view);
        try
        {
            view.Show(await JfrSnapshotReader.ReadAsync(Recording(), Cancel));
            view.ShowLive(Live(JvmRecordingOwnership.Launched, JvmRecordingState.Recording, true));
            window.Show();
            await view.Idle;
            Settle(window);
            Picture(window, "live-recording", 1200, 800);
            view.ShowLive(Live(JvmRecordingOwnership.Attached, JvmRecordingState.Snapshotting, true));
            Settle(window);
            Picture(window, "live-attached-busy", 1200, 800);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task TheDialogPutsTheProgramStartedHereFirstFiltersAndHidesSecrets()
    {
        IReadOnlyList<LocalJvmProcess> listed = JcmdClient.ParseList(
        [
            "2210 org.gradle.launcher.daemon.bootstrap.GradleDaemon 9.7.1",
            "4312 example.orders.OrderServer --port 8080 --db.password=hunter2 --url=https://me:hunter2@db.example/orders",
            "5120 /opt/tools/report.jar nightly --token hunter2",
            "6001 example.app.App wayfarer",
        ]);
        int asked = 0;
        AttachProfilerDialog dialog = new(_ => Task.FromResult<(IReadOnlyList<LocalJvmProcess>, int?)>((asked++ == 0 ? listed : [], 6001)));
        try
        {
            dialog.Show();
            await dialog.Idle;
            Settle(dialog);
            Assert.Equal([6001, 2210, 4312, 5120], dialog.Shown.Select(process => process.Pid));
            Assert.Equal(6001, dialog.Chosen!.Pid);
            Assert.True(dialog.CanAttach);
            string[] texts = Texts(dialog);
            Assert.Contains("6001  Started here  wayfarer", texts);
            Assert.DoesNotContain(texts, text => text.Contains("hunter2", StringComparison.Ordinal));
            Assert.Contains(texts, text => text.Contains("--db.password=***", StringComparison.Ordinal));
            Picture(dialog, "attach-dialog", (int)dialog.Bounds.Width, (int)dialog.Bounds.Height);

            dialog.Filter = "ORDER 8080";
            Settle(dialog);
            Assert.Equal(4312, Assert.Single(dialog.Shown).Pid);
            Assert.Equal(4312, dialog.Chosen!.Pid);
            dialog.Filter = "hunter2";
            Settle(dialog);
            Assert.Empty(dialog.Shown);
            Assert.False(dialog.CanAttach);
            Assert.Equal("No program matches.", dialog.Notice);
            dialog.Filter = "";
            Settle(dialog);
            dialog.Chosen = dialog.Shown[^1];
            Assert.Equal(JvmProfilingPreset.Default, dialog.Preset);
            dialog.Preset = JvmProfilingPreset.HighDetail;
            Assert.Equal(JvmProfilingPreset.HighDetail, dialog.Preset);

            dialog.Refresh();
            await dialog.Idle;
            Assert.Equal("No Java program is running.", dialog.Notice);
            Assert.False(dialog.CanAttach);
        }
        finally
        {
            dialog.Close();
        }
    }

    [AvaloniaFact]
    public async Task NothingListedBeforeIsAttachedToWhileTheProgramsAreLookedForAgain()
    {
        LocalJvmProcess one = new(10, "One", ""), two = new(20, "Two", "");
        Queue<TaskCompletionSource<(IReadOnlyList<LocalJvmProcess>, int?)>> lists = new([new(), new()]);
        TaskCompletionSource<(IReadOnlyList<LocalJvmProcess>, int?)>[] asked = [.. lists];
        AttachProfilerDialog dialog = new(_ => lists.Dequeue().Task);
        bool closed = false;
        dialog.Closed += (_, _) => closed = true;
        try
        {
            dialog.Show();
            asked[0].SetResult(([one, two], null));
            await dialog.Idle;
            dialog.Chosen = two;
            Assert.True(dialog.CanAttach);

            dialog.Refresh();
            Assert.Null(dialog.Chosen);
            Assert.False(dialog.CanAttach);
            dialog.Filter = "Two";
            Settle(dialog);
            Assert.Null(dialog.Chosen);
            dialog.Chosen = two;
            Assert.False(dialog.CanAttach);
            dialog.TryAttach();
            Assert.False(closed);
            dialog.Filter = "";

            asked[1].SetResult(([one, two], null));
            await dialog.Idle;
            Assert.Equal(20, dialog.Chosen!.Pid);
            Assert.True(dialog.CanAttach);
        }
        finally
        {
            dialog.Close();
        }
    }

    [AvaloniaFact]
    public async Task TheDialogSaysWhyNoProgramIsListed()
    {
        AttachProfilerDialog dialog = new(_ => throw new ProfilerFailure("No JDK found here has jcmd."));
        try
        {
            dialog.Show();
            await dialog.Idle;
            Assert.Equal("No JDK found here has jcmd.", dialog.Notice);
            Assert.False(dialog.CanAttach);
        }
        finally
        {
            dialog.Close();
        }
    }

    [AvaloniaFact]
    public void ProfileStandsBesideDebugAndEachActionIsFoundAndSaysWhyNot()
    {
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Width = 1400;
        window.Height = 800;
        try
        {
            window.Show();
            Settle(window);
            string[] names = [.. window.GetVisualDescendants().OfType<Button>().Where(button => button.IsEffectivelyVisible).Select(AutomationProperties.GetName).OfType<string>()];
            int debug = Array.IndexOf(names, "Debug");
            Assert.True(debug >= 0, string.Join(", ", names));
            Assert.Equal("Profile", names[debug + 1]);
            foreach ((string id, string title) in new[] { (AppActions.Profile, "Profile"), (AppActions.ProfileHere, "Profile at Caret"), (AppActions.AttachProfiler, "Attach Profiler"),
                (AppActions.GetProfileSnapshot, "Get Snapshot"), (AppActions.StopProfiling, "Stop Profiling"),
                (AppActions.StopProfiledProgram, "Stop Program"), (AppActions.DetachProfiler, "Detach Profiler") })
            {
                IdeAction action = window.Actions.Registry.All.Single(action => action.Id == id);
                Assert.Equal(Refusals.NoFolder, action.WhyNot(new ActionContext(window.Editor, null)));
                Assert.Contains(window.ShowFindAction(title).Rows, row => row.Id == id);
                Assert.Contains(MainMenuPlaces.Of(id), place => place.Path == "Run");
            }
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task AFolderNotTrustedProfilesNothingButOpensARecording()
    {
        string folder = TestFolders.Create("wayfarer-profile-untrusted-");
        File.WriteAllText(Path.Combine(folder, "App.java"), "class App { public static void main(String[] args) { } }");
        EditorWindow window = EditorApplication.CreateWindow(null);
        int prompts = 0, listed = 0;
        window.TrustPromptRunner = _ =>
        {
            prompts++;
            return Task.FromResult(ProjectTrustDecision.Cancel);
        };
        window.AttachProfilerPrompt = _ =>
        {
            listed++;
            return Task.FromResult<AttachProfilerChoice?>(null);
        };
        try
        {
            window.Show();
            await window.OpenWorkspaceAsync(folder, Cancel);
            ProjectSession session = window.Session!;
            Assert.False(session.IsTrusted);
            await Assert.ThrowsAsync<UntrustedFolderException>(() => session.ProfileAsync(new JvmLaunchConfiguration { Module = ".", MainClass = "App" }, cancellationToken: Cancel));
            await Assert.ThrowsAsync<UntrustedFolderException>(() => session.ProfileTestsAsync(new TestSelector(JvmBuildSystem.Maven, ".", "AppTest"), cancellationToken: Cancel));
            await Assert.ThrowsAsync<UntrustedFolderException>(() => session.ListLocalJvmsAsync(Cancel));
            await Assert.ThrowsAsync<UntrustedFolderException>(() => session.AttachProfilerAsync(new LocalJvmProcess(Environment.ProcessId, "App", ""), cancellationToken: Cancel));
            Assert.Null(session.Profiling);

            // Each action asks for trust, and does nothing without it.
            foreach (string id in new[] { AppActions.Profile, AppActions.ProfileHere, AppActions.AttachProfiler })
            {
                int before = prompts;
                Assert.True(window.Actions.TryExecute(id), id);
                await Wait.UntilAsync(() => prompts == before + 1);
            }
            Assert.Equal(0, listed);
            Assert.Null(window.LastLaunch);

            await window.OpenProfileSnapshotAsync(Recording());
            Assert.True(window.Profiler.Snapshot!.Weight > 0);
        }
        finally
        {
            window.Close();
            TestFolders.Delete(folder);
        }
    }

    [AvaloniaFact]
    [Trait("Category", "JVM")]
    public async Task TheGuttersProfileIsRecordedRerunAndStoppedFromTheWindow()
    {
        string app = Path.Combine("app", "src", "main", "java", "example", "app", "App.java");
        string folder = JvmProfilingIntegrationTests.Fixture("maven-layouts", app, JvmProfilingIntegrationTests.BusyApp);
        string state = TestFolders.Create("wayfarer-profile-state-");
        string other = TestFolders.Create("wayfarer-profile-other-");
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Width = 1400;
        window.Height = 900;
        TimeSpan limit = TimeSpan.FromMinutes(4);
        try
        {
            window.Show();
            await window.OpenWorkspaceAsync(folder, Cancel);
            ProjectSession session = window.Session!;
            session.ProfilerState = state;
            window.OpenSource(Path.Combine(folder, app));
            RunMark mark = Assert.Single(window.RunMarks.Marks, mark => mark.Kind == RunMarkKind.Main);

            // A saved configuration that runs a task of the build's own is greyed before it is clicked, and says why.
            JvmLaunchConfiguration custom = new() { Name = "App", Module = session.Snapshot!.Modules.Single(m => m.Name == "app").Id, MainClass = "example.app.App", BuildTask = "exec:java" };
            await session.Launches.SaveAsync(custom, Cancel);
            foreach (string id in new[] { AppActions.Profile, AppActions.ProfileHere })
            {
                Assert.Contains("exec:java", window.Actions.Registry.All.Single(action => action.Id == id).WhyNot(new ActionContext(window.Editor, null)), StringComparison.Ordinal);
            }
            window.RunMarks.Press(new GutterPress(new GutterClick(mark.Line, KeyModifiers.None, new Point(4, 4), Context: false), X: 0, Width: 20));
            MenuItem greyed = Assert.Single(window.RunMarkMenu!.Items.OfType<MenuItem>(), item => item.Header as string == "Profile 'App.main()'");
            Assert.False(greyed.IsEnabled);
            Assert.Contains("exec:java", ToolTip.GetTip(greyed) as string, StringComparison.Ordinal);
            window.RunMarkMenu?.Close();
            await session.Launches.DeleteAsync(custom.Id, Cancel);

            window.RunMarks.Press(new GutterPress(new GutterClick(mark.Line, KeyModifiers.None, new Point(4, 4), Context: false), X: 0, Width: 20));
            MenuItem profile = Assert.Single(window.RunMarkMenu!.Items.OfType<MenuItem>(), item => item.Header as string == "Profile 'App.main()'");
            Assert.True(profile.IsEnabled);
            profile.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            window.RunMarkMenu?.Close();

            await Wait.UntilAsync(() => session.Profiling?.IsReady == true, "the profiled program", () => window.Profiler.Status + " " + string.Join('\n', window.BuildTool.Output), limit);
            JvmProfilingSession first = session.Profiling!;
            Assert.Equal(LaunchMode.Profile, window.LastLaunch);
            Assert.True(window.ToolDock[ToolWindowIds.Profiler].IsShown);
            Assert.Equal("App", window.Profiler.Live!.Target);
            Assert.Contains("App", window.Actions.Registry.All.Single(action => action.Id == AppActions.Profile).WhyNot(new ActionContext(window.Editor, null))!, StringComparison.Ordinal);

            await Wait.ForAsync(TimeSpan.FromSeconds(1), "samples to be taken");
            Press("Get Snapshot");
            await Wait.UntilAsync(() => window.Profiler.Snapshot is not null, "the snapshot", () => window.Profiler.Status, limit);
            Assert.True(window.Profiler.Snapshot!.Weight > 0);
            Assert.Equal(JvmRecordingState.Recording, first.State);
            Settle(window);
            Picture(window, "profile-window", 1400, 900);

            Assert.True(window.Actions.TryExecute(WayfarerWanderer.App.EditorActions.Rerun));
            await Wait.UntilAsync(() => session.Profiling is { IsReady: true } again && again != first, "the program profiled again", () => window.Profiler.Status, limit);
            Assert.Equal(JvmRecordingState.ProgramStopped, first.State);
            Assert.Equal(LaunchMode.Profile, window.LastLaunch);

            JvmProfilingSession second = session.Profiling!;
            Press("Stop Program");
            await Wait.UntilAsync(() => !session.IsRunning && second.State == JvmRecordingState.ProgramStopped, "the program to stop", limit: limit);
            Assert.NotNull(await second.Ended);
            await Wait.UntilAsync(() => window.Profiler.Live is null);

            await window.OpenWorkspaceAsync(other, Cancel);
            Assert.Null(window.LastLaunch);
        }
        finally
        {
            if (window.Session is { } open)
            {
                await open.DisposeAsync();
            }
            window.Close();
            await JvmProfilingIntegrationTests.ReleaseAsync(folder);
            TestFolders.Delete(state);
            TestFolders.Delete(other);
        }

        void Press(string button) => Assert.Single(Buttons(window.Profiler), shown => shown.Content as string == button && shown.IsEnabled).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private static LiveRecording Live(JvmRecordingOwnership ownership, JvmRecordingState state, bool ready) =>
        new("Orders", JvmProfilingPreset.HighDetail, ownership, state, ready, () => TimeSpan.FromSeconds(65), action =>
            !ready && action != JvmRecordingAction.StopProgram ? "The program is still starting." : JvmRecordingLifecycle.Apply(state, ownership, action).WhyNot);

    private static Window Host(Control view) => new()
    {
        Width = 1200,
        Height = 800,
        Background = new SolidColorBrush(Color.Parse("#1C1E22")),
        Content = view,
    };

    private static void Settle(Window window)
    {
        for (int settle = 0; settle < 3; settle++)
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }
    }

    private static IEnumerable<Button> Buttons(Control root) => root.GetVisualDescendants().OfType<Button>().Where(button => button.IsEffectivelyVisible);

    private static string[] Texts(Control root) =>
        [.. root.GetVisualDescendants().OfType<TextBlock>().Where(words => words.IsEffectivelyVisible && words.Bounds is { Width: > 0, Height: > 0 }).Select(words => words.Text).OfType<string>()];

    private static void Picture(Window window, string name, int width, int height)
    {
        string folder = Repo.At("artifacts", "profiler-pictures", "phase2");
        Directory.CreateDirectory(folder);
        using RenderTargetBitmap shot = new(new PixelSize(width, height), new Vector(96, 96));
        shot.Render(window);
        using FileStream png = File.Create(Path.Combine(folder, name + ".png"));
        shot.Save(png, PngBitmapEncoderOptions.Default);
        Assert.True(png.Length > 1000);
    }

    private static string Recording() => Repo.At("tests", "fixtures", "profiling", "cpu-loop.jfr");
}
