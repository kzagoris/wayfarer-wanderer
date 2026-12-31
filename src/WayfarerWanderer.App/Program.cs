using Avalonia;
using Avalonia.Headless;
using Velopack;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Passenger.Core;
using Avalonia.Controls.ApplicationLifetimes;
using Passenger.Editor;
using Passenger.Text;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.AtSpi;
using WayfarerWanderer.App.Shell.State;
using WayfarerWanderer.App.Shell.Vcs;

namespace WayfarerWanderer.App;

public partial class EditorApplication : Application
{
    private static bool classHandlersAdded;

    /// <summary>The person's state, settings first, held while the desktop app runs; none for a headless run.</summary>
    public static StateStore? State { get; private set; }

    /// <summary>What the desktop app was started to open: a folder, a window with nothing open, or the folder open as
    /// Wayfarer last quit.</summary>
    public static LaunchArguments Launch { get; set; } = LaunchArguments.None;

    /// <summary>Whether this process's windows run with nobody to see them (an agent's own <c>--mcp</c>, a <c>--headless</c>
    /// window): nothing in them moves by itself, carets stay drawn and a working ring stands, so they draw a frame only as
    /// something in them changes, never frame after frame for nobody (upstream's <c>StandsStill</c>). Set before
    /// Avalonia is set up.</summary>
    public static bool StandsStill { get; set; }

    public override void Initialize()
    {
        BackgroundWork.Install(work => Dispatcher.UIThread.Post(work));
        // What the window's thread is, for the waits on the shell's environment in the JVM libraries: never on it.
        WayfarerWanderer.Jvm.ShellReady.IsUiThread = () => Shell.UiThread.OnUiThread;
        AvaloniaXamlLoader.Load(this);
        // The shell's look as Passenger's App sets it up: the accent from the tokens, the fonts, the scale and the caret.
        Themes.TakeAccentFromTokens(this);
        FallbackFonts.Install(PlatformFallback.Named, FaceTracking.Set);
        CodeFonts.Install(PlatformWidths.Monospaced, PlatformWidths.Readable);
        CodeFonts.Use(this, CodeEditor.CodeFont);
        WindowFonts.Use(this, WindowFonts.Carried);
        InterfaceScale.Use(this, 1);
        BlurredPopups.Follow(this, Environment.GetEnvironmentVariable(BlurredPopups.HyprlandVariable));
        Carets.UseWidth(this, Carets.DefaultWidth);
        SystemWheel.LookAgain();
        if (StandsStill)
        {
            Carets.UseBlink(this, CaretBlink.Steady);
        }
        if (classHandlersAdded)
        {
            return;
        }
        classHandlersAdded = true;
        InterfaceScale.Install();
        MenuShadow.Install();
        MenuKeys.Install();
        TrimmedTip.Install();
        // A tip at the pointer by a screen's foot opens above what it names, not over the pointer (Avalonia#19829).
        PointerTips.Install();
        // In-window menus write keys as the keymap does (Shift+Ctrl+R as ⇧⌃R on macOS), not as Fluent writes a KeyGesture.
        TemplatedControl.TemplateAppliedEvent.AddClassHandler<MenuItem>((item, e) =>
        {
            if (item.InputGesture is { } keys && e.NameScope.Find<TextBlock>("PART_InputGestureText") is { } shown)
            {
                shown.Text = new Keystroke(keys.Key, keys.KeyModifiers).Display().Shown;
            }
        });
    }

    public static EditorWindow CreateWindow(TextDocument? document) => new(document);

    /// <summary>Names the product as Wayfarer for the shared libraries' messages and the state folder: first in a process,
    /// before anything reads the program's path (the app's Main, a test host's start).</summary>
    public static void Identify() => Product.Identify(Program.Name, Program.ProgramName);

    public override void OnFrameworkInitializationCompleted()
    {
        // As setup ends, once the platform has all its keys.
        MenuKeys.TakeFrom(this);
        ConsoleInterrupts.Hear();
        // What the system asks of contrast: the system's own in the person's window, only what stands in for it in a
        // headless run.
        SystemContrast.Seen = ApplicationLifetime is IClassicDesktopStyleApplicationLifetime;
        SystemContrast.LookAgain();
        if (SystemContrast.Seen)
        {
            ScreenReaders.LookAgain();
        }
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            SystemEnd.TakeForWindows();
            // Only the person's desktop app reads and writes the state folder; a headless run keeps the defaults.
            IdeErrors.Install();
            if (OperatingSystem.IsLinux())
            {
                AccessibilityBus.TextOf = BusTexts.Of;
                if (AccessibilityBus.Install() is { } theirs)
                {
                    IdeErrors.Write($"Orca is told nothing of the caret in the editor, the terminal and text fields: {theirs}");
                }
            }
            State = StateStore.Open(StateStore.DefaultRoot);
            EditorWindow.HearOfKeptFiles();
            WayfarerWanderer.Jvm.JdkEnvironment.Current = WayfarerWanderer.Jvm.JdkEnvironment.In(State.Root);
            WayfarerWanderer.Jvm.IdeaPlatform.Current = new WayfarerWanderer.Jvm.IdeaPlatform(Path.Combine(State.Root, "path-variables.json"));
            // What cut-off JDK downloads left: their .part files and staging folders.
            string stateRoot = State.Root;
            _ = Task.Run(() => WayfarerWanderer.Jvm.JdkDownloader.CleanUp(stateRoot));
            State.Settings.PutInForce();
            EditorWindow.TrustKept(State);
            desktop.Exit += (_, _) =>
            {
                bool updatesEnabled = State.Settings.Value.CheckForUpdates;
                State.Release();
                StateStore.LandWaiting();
                // The system gives no time to install in: an update made ready waits for the next quit.
                EditorWindow.InstallUpdate(updatesEnabled && !SystemEnd.Asked);
            };
            EditorWindow window = CreateWindow(null);
            // --no-mcp: a window no agent's --mcp-attach ever joins.
            window.AgentsAllowed = Launch.ListenForAgents;
            // One an agent started comes without the keys, which stay with what the person is at.
            window.ShowActivated = !Mcp.McpProxy.StartedForAgent;
            desktop.MainWindow = window;
            window.WatchUpdates(stateRoot);
            // The theme asked first on a new state folder, over the folder the command line names; without one, the folder
            // open as Wayfarer last quit opens again, unless the start asked for a window with nothing open.
            bool firstStart = window.ShowFirstStartOnce();
            // The notes of a version updated to, once; one an agent started to work in leaves them to the person's next start.
            if (Mcp.McpProxy.StartedForAgent)
            {
                IdeErrors.Write("What's New: started for an agent, so no notes are shown");
            }
            else
            {
                window.ShowWhatsNewOnce();
            }
            if (Launch.Folder is { } folder)
            {
                if (Directory.Exists(folder))
                {
                    window.Title = $"Wayfarer Wanderer - {Path.GetFileName(Path.TrimEndingDirectorySeparator(folder))}";
                }
                if (Launch.Worktree is { } worktree)
                {
                    // As Open Worktree… opens one: trusted where its repository is, asking nothing.
                    window.TrustAsRepository(worktree.Folder, worktree.Repository);
                }
                // Let the main window map and paint before loading the Explorer tree, Git status and workspace model.
                if (Launch.File is { } file)
                {
                    // A window Open in New Window (or a folder opened in a new window) started: the folder through the
                    // same interactive path, its trust question included, then the file at the caret it was given.
                    TextPosition? caret = Launch.Caret;
                    Dispatcher.UIThread.Post(async () =>
                    {
                        if (await window.OpenWorkspaceInteractiveAsync(folder) && File.Exists(file))
                        {
                            window.NavigateTo(file, caret ?? new TextPosition(0, 0));
                        }
                        window.FollowRecentShortcuts();
                    }, DispatcherPriority.Loaded);
                }
                else
                {
                    Dispatcher.UIThread.Post(() =>
                    {
                        window.OpenRecent(folder);
                        window.FollowRecentShortcuts();
                    }, DispatcherPriority.Loaded);
                }
            }
            else if (!firstStart && !Launch.NewWindow)
            {
                Dispatcher.UIThread.Post(() =>
                {
                    IdeErrors.Observe(window.ReopenLastAsync());
                    window.FollowRecentShortcuts();
                }, DispatcherPriority.Loaded);
            }
            else
            {
                window.FollowRecentShortcuts();
            }
        }

        base.OnFrameworkInitializationCompleted();
    }
}

internal static class Program
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<EditorApplication>()
        .UseSkia().UseHarfBuzz();

    /// <summary>The product's name as its windows and the shared libraries' messages say it, and its app host's file name,
    /// which git's askpass and gpg are told to start.</summary>
    public const string Name = "Wayfarer Wanderer";

    public const string ProgramName = "WayfarerWanderer.App";

    /// <summary>Starts reading the login shell's environment where <see cref="LaunchArguments.LoadsShellEnvironment"/>
    /// says this start does: after git's helpers, the installer hooks, an agent relay's leaving and every refusal
    /// above, before anything here starts a program or looks for a JDK. The read runs in the background (on Windows
    /// the person's own Path is taken in here); nothing waits on it in Main or on the window's first frame.</summary>
    private static void LoadShell(LaunchArguments launch)
    {
        if (launch.LoadsShellEnvironment(Mcp.McpProxy.StartsHeadless))
        {
            WayfarerWanderer.Jvm.ShellReady.Load(ShellVariables.Keeps);
        }
    }

    [STAThread]
    private static int Main(string[] args)
    {
        // Before anything reads the program's path or the state folder, so both are Wayfarer's.
        EditorApplication.Identify();
        // An agent's server is never git's helper, though the agent's environment names one (git runs neither with
        // --mcp-attach): the helpers would answer on its standard output, the agent's JSON-RPC.
        bool attaching = LaunchArguments.AsksForAttach(args);
        // Run by git to ask for a login: the window answers over the operation's socket, and nothing of the IDE starts.
        if (!attaching && Passenger.Vcs.GitAskPass.Answer(args) is int asked)
        {
            return asked;
        }
        // Run by git as its gpg to sign a commit, nothing of the IDE started. Main has no synchronization context yet, so
        // waiting here holds no thread the work needs.
        if (!attaching && Passenger.Vcs.GpgLoopback.RunAsync(args).GetAwaiter().GetResult() is int signed)
        {
            return signed;
        }
        // Run by git as an interactive rebase's sequence editor: the planned steps written over git's, nothing of the IDE
        // started.
        if (!attaching && Passenger.Vcs.RebaseTodo.Write(args) is int planned)
        {
            return planned;
        }
        // What the copy's place says, before anything reads the state folder it may be: fatal where a marker is malformed.
        try
        {
            ThisCopy.Read();
        }
        catch (FormatException error)
        {
            Console.Error.WriteLine($"wayfarer: {error.Message}");
            return 2;
        }
        // Clear AppImage mount variables once ThisCopy has captured the image path, so child tools and terminals
        // never inherit them or mistake themselves for running inside this AppImage.
        if (OperatingSystem.IsLinux() && ThisCopy.AppImage is not null)
        {
            Environment.SetEnvironmentVariable("APPIMAGE", null);
            Environment.SetEnvironmentVariable("APPDIR", null);
            Environment.SetEnvironmentVariable("ARGV0", null);
            Environment.SetEnvironmentVariable("OWD", null);
        }
        // Before anything reads the state folder, so the programs Wayfarer starts take the same one.
        StateStore.NameWhole();
        // An installer's hook is Velopack's before the command line is read as Wayfarer's (its names in any case, Squirrel's
        // former ones, a version after): Velopack runs it and ends the process.
        bool installed = OperatingSystem.IsWindows() && File.Exists(Path.Combine(AppContext.BaseDirectory, "sq.version"));
        if (installed && LaunchArguments.IsInstallerHook(args))
        {
            VelopackApp.Build().SetArgs(args).SetAutoApplyOnStartup(false).Run();
        }
        // The rest of the command line read before Velopack's startup, so --mcp-attach can leave first.
        AcceptanceOptions? acceptance;
        LaunchArguments launch;
        try
        {
            acceptance = AcceptanceOptions.Parse(args);
            launch = acceptance is null ? LaunchArguments.Parse(args) : LaunchArguments.None;
            // What an agent's --mcp-attach told a Wayfarer it started, taken out of the environment, so nothing it runs inherits it.
            Mcp.McpProxy.CheckVariables(acceptRelaySession: launch.McpAttach);
            _ = Mcp.McpHost.StartsLanguageServer;
            _ = Mcp.WorktreeRoom.Idle;
            _ = Mcp.WorktreeRoom.Resting;
        }
        catch (FormatException error)
        {
            Console.Error.WriteLine($"wayfarer: {error.Message}");
            return 2;
        }
        // An agent's server: its standard output is the agent's JSON-RPC from the first byte, so it leaves before Velopack's
        // startup, Avalonia and the first start's questions, and says what goes wrong in the IDE's log alone.
        if (launch.McpAttach)
        {
            return Mcp.McpProxy.Run(launch.AttachTo, launch.Folder);
        }
        if (launch.Mcp)
        {
            LoadShell(launch);
            return Mcp.McpHost.RunStdio(launch);
        }
        // A window nobody is at, which an agent's --mcp-attach starts for the tests: no Velopack, and no state of the person's.
        if (launch.Headless)
        {
            LoadShell(launch);
            return Mcp.McpHost.RunHeadless(launch);
        }
        // A worktree another window has open is not opened twice: that window comes forward, with the file named.
        if (launch.Worktree is { } worktree && OpenWorktrees.HeldElsewhere(worktree.Folder, StateStore.DefaultRoot))
        {
            // Main has no synchronization context yet, so waiting here holds no thread the work needs.
            if (OpenWorktrees.AskForwardAsync(worktree.Folder, StateStore.DefaultRoot, launch.File, launch.Caret).GetAwaiter().GetResult())
            {
                return 0;
            }
            Console.Error.WriteLine($"wayfarer: {OpenWorktrees.DidNotCome(worktree.Folder)}");
            return 2;
        }
        if (installed)
        {
            VelopackApp.Build().SetArgs(args).SetAutoApplyOnStartup(false).Run();
        }
        if (acceptance is not null)
        {
            return AcceptanceRunner.Run(acceptance);
        }
        // A window's display may be out of reach on Linux, where Avalonia's X11 platform would end the start on an exception.
        if (XDisplay.Lack() is { } lack)
        {
            Console.Error.WriteLine($"wayfarer: {Name} was not started: {lack}.");
            return 2;
        }
        EditorApplication.Launch = launch;
        LoadShell(launch);

        // What the JVM project host says on its error stream goes to the IDE's log, as Passenger logs its host.
        WayfarerWanderer.Jvm.JvmProjectHost.ErrorLine += (process, line) =>
            Shell.IdeLog.Write(Shell.IdeLog.Ide, $"JVM project host (process {process}): {line}");
        WayfarerWanderer.Jvm.WorkspaceQueries.Failed += said => Shell.IdeLog.Write(Shell.IdeLog.Ide, said);
        WayfarerWanderer.Jvm.JvmLanguageClient.ContextsNoted += said => Shell.IdeLog.Write(Shell.IdeLog.Ide, said);
        IDisposable? linuxScale = Shell.LinuxDisplayScale.Apply();
        try
        {
            return BuildAvaloniaApp()
                .UseDesktopPlatform()
                .AfterPlatformServicesSetup(_ =>
                {
                    linuxScale?.Dispose();
                    linuxScale = null;
                })
                .StartWithClassicDesktopLifetime(args);
        }
        finally
        {
            linuxScale?.Dispose();
        }
    }
}
