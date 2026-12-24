// From Passenger 91ab762a src/Passenger.App/ToolWindows/TerminalPanel.cs, MIT (notices/Passenger/LICENSE): its shells
// and Agent Shell, without run configurations' programs or a .NET installation's PATH.
using System.Collections.ObjectModel;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Passenger.Core;
using Passenger.Terminal;
using WayfarerWanderer.App.Shell.ToolWindows;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App.Shell.Terminal;

/// <summary>A tab of the Terminal window: a shell, its name (Local), and the folder its shell started in.</summary>
public sealed class TerminalTab(TerminalSession session, string name, string? initialDirectory = null) : Observable
{
    private bool isActive;

    public TerminalSession Session { get; } = session;

    public string Name { get; } = name;

    /// <summary>The folder this tab's shell started in, kept for a shell that never reports its folder (no OSC 7).</summary>
    public string? InitialDirectory { get; } = initialDirectory;

    /// <summary>The folder this tab's shell is in now: the one it last reported (OSC 7) where it reports one,
    /// else <see cref="InitialDirectory"/>.</summary>
    public string? WorkingDirectory => Elsewhere ? null : Session.Screen.WorkingDirectory ?? InitialDirectory;

    // OSC 7 may name a remote host even before the system has identified a foreground ssh process.
    internal bool RemoteProcess { get; set; }
    internal bool Elsewhere => Session.Screen.IsElsewhere || RemoteProcess && !Session.Screen.AtOwnPrompt;

    public bool IsActive
    {
        get => isActive;
        set => Set(ref isActive, value);
    }
}

/// <summary>The Terminal window: a shell per tab in the open folder, the first started when the window is first shown, +
/// for another; a tab whose shell ends closes, and the window hides with its last. Shown, it takes the keys only as asked
/// (<see cref="FocusView"/>, a tab started or chosen, stepped to by Next Tab or Previous Tab), never because a layout shows
/// it; Close Tool Window Tab closes the shell shown as its × does.</summary>
public sealed class TerminalPanel : DockPanel, ToolTabs.ITabbed
{
    private readonly ObservableCollection<TerminalTab> tabs = [];
    // Refusals.NothingSelected's words, until Refusals is caught up with v0.4.2.
    private readonly TerminalView view = new() { NothingSelected = "No text is selected" };
    private readonly Func<string> folder;
    private int opened;
    private bool firstComing;
    private (TerminalTab Tab, Task<(TerminalSession Shell, string? Problem)> Ready, long Generation)? agents;

    /// <summary>The tab name for the agents' own shell.</summary>
    public const string AgentShellName = "Agent Shell";

    /// <summary>How long the agents' shell is given to prompt as it starts.</summary>
    private static readonly TimeSpan AgentPromptLimit = TimeSpan.FromSeconds(20);

    /// <summary>The shell agents' commands run in (terminal_run), in a tab of its own, never a person's: null until the first
    /// is started (<see cref="AgentShellAsync"/>), and again once its shell has ended.</summary>
    public TerminalSession? AgentShell => agents is { } own && tabs.Contains(own.Tab) ? own.Tab.Session : null;

    /// <param name="folder">Where a new shell starts: the folder the window holds, else the home folder.</param>
    public TerminalPanel(Func<string> folder)
    {
        this.folder = folder;
        // The shells' tabs are in the window's header, after its title, then New Session.
        ItemsControl strip = new()
        {
            ItemsSource = tabs,
            VerticalAlignment = VerticalAlignment.Center,
            // In a narrow window the last tabs give way first, each name ending in an ellipsis, as the Debug window's do.
            ItemsPanel = new FuncTemplate<Panel?>(() => new ShrinkingRow { Spacing = Gaps.Hair }),
        };
        ReusedRows.Use(strip, Tab);
        Children.Add(view);
        Bind(BackgroundProperty, this.GetResourceObservable(TokenKeys.Terminal_Background));
        AttachedToVisualTree += (_, _) =>
        {
            if (tabs.Count == 0 && !firstComing)
            {
                // After what the window does as it shows, so a layout's Terminal starts in the folder it opens then.
                firstComing = true;
                UiThread.Post(() =>
                {
                    firstComing = false;
                    if (tabs.Count == 0)
                    {
                        IdeErrors.Observe(NewSessionAsync(null, focus: false));
                    }
                });
            }
        };
        Button add = ToolButtons.Of(AppActions.NewTerminalSession, IconKeys.Add, "New Session", action => ActionRequested?.Invoke(this, action));
        HeaderTools = new ShrinkingRow { Spacing = Gaps.Tight, Children = { strip, add } };
    }

    /// <summary>Raised when the last shell has ended, so the window can hide.</summary>
    public event EventHandler? Emptied;

    /// <summary>One of the window's actions asked for by its button.</summary>
    public event EventHandler<string>? ActionRequested;

    /// <summary>A command the shell of a person's tab ran failed, with its exit status (<see cref="TerminalSession.CommandEnded"/>).</summary>
    public event EventHandler<int>? CommandFailed;

    /// <summary>The window header's own tools: the tabs, then New Session.</summary>
    public Control HeaderTools { get; }

    /// <summary>The shell to start in place of the user's, and its arguments (Settings' Shell path).</summary>
    public (string App, string[] Arguments)? Shell { get; set; }

    public TerminalView View => view;

    /// <summary>The links in this terminal's lines (frames and compiler messages as the consoles find them, any path
    /// to a file or folder, web addresses and programs' own links), attached by the window; null until then.</summary>
    public ConsoleLinks? Links { get; private set; }

    /// <summary>The folder the active shell last said it is in (OSC 7), as the links finder last forgot for.</summary>
    private string? shellFolder;
    private bool remoteLinks;
    private CancellationTokenSource? probing;
    private long checkedAt;

    // A shell with no prompt marks may return without drawing another line. Keep checking while it is away.
    private void CheckForeground()
    {
        if (ActiveTab is not { } tab || tab.Session.ProcessId is not int pid)
        {
            return;
        }
        if (tab.Session.Screen.AtOwnPrompt)
        {
            tab.RemoteProcess = false;
            StopChecking();
            return;
        }
        if (probing is null && Stopwatch.GetElapsedTime(checkedAt) >= TimeSpan.FromSeconds(1))
        {
            probing = new();
            IdeErrors.Observe(CheckAsync(tab, pid, probing));
        }
    }

    private void StopChecking()
    {
        probing?.Cancel();
        probing = null;
        checkedAt = 0;
    }

    private async Task CheckAsync(TerminalTab tab, int pid, CancellationTokenSource check)
    {
        try
        {
            do
            {
                checkedAt = Stopwatch.GetTimestamp();
                bool? away = await BackgroundWork.Run(() => DotnetProcesses.ElsewhereInFront(pid))
                    .ConfigureAwait(ConfigureAwaitOptions.ContinueOnCapturedContext | ConfigureAwaitOptions.ForceYielding);
                if (check.IsCancellationRequested || ActiveTab != tab || tab.Session.ProcessId != pid)
                {
                    return;
                }
                TerminalScreen screen = tab.Session.Screen;
                if (away == false && tab.RemoteProcess)
                {
                    screen.BackInFront();
                }
                tab.RemoteProcess = !screen.AtOwnPrompt && (away ?? tab.RemoteProcess);
                RefreshFolders();
                if (!tab.RemoteProcess || screen.MarksOwnPrompts)
                {
                    break;
                }
                await Task.Delay(TimeSpan.FromSeconds(1), check.Token);
            }
            while (!check.IsCancellationRequested);
        }
        catch (OperationCanceledException) when (check.IsCancellationRequested)
        {
        }
        finally
        {
            if (probing == check)
            {
                probing = null;
            }
            check.Dispose();
        }
    }

    private void RefreshFolders()
    {
        bool remote = ActiveTab?.Elsewhere == true;
        string? at = ActiveFolder;
        if (remote != remoteLinks || at != shellFolder)
        {
            remoteLinks = remote;
            shellFolder = at;
            Links?.FoldersChanged();
        }
    }

    /// <summary>The previous links finder's <see cref="ConsoleLinks.Changed"/> handler, unsubscribed when a new finder attaches.</summary>
    private EventHandler? linksChanged;

    /// <summary>Attaches a links finder to the view. The folder the active shell says it is in is watched as lines
    /// are read and when the shown tab changes: a change forgets what was found, so a relative path after a
    /// <c>cd</c> is found again under the new folder. Programs' OSC 8 links are read through the finder, and an
    /// answer landing off the window's thread repaints the view.</summary>
    public void AttachLinks(ConsoleLinks links)
    {
        if (Links is { } previous && linksChanged is not null)
        {
            previous.Changed -= linksChanged;
        }
        Links = links;
        shellFolder = null;
        view.Links = line =>
        {
            CheckForeground();
            RefreshFolders();
            return links.ForTerminal(line);
        };
        view.LinkTo = links.LinkForOsc8;
        linksChanged = (_, _) => UiThread.Post(view.InvalidateVisual);
        links.Changed += linksChanged;
    }

    private Editors.FindBar? find;

    /// <summary>Find over the terminal's scrollback and screen, made over it the first time it is asked for.</summary>
    public Editors.FindBar Find
    {
        get
        {
            if (find is null)
            {
                find = new Editors.FindBar { [DockProperty] = Avalonia.Controls.Dock.Top };
                Children.Insert(Children.IndexOf(view), find);
                find.Attach(view);
            }
            return find;
        }
    }

    /// <summary>The find bar, where it has been made.</summary>
    public Editors.FindBar? FindMade => find;

    public IReadOnlyList<TerminalTab> Tabs => tabs;

    public TerminalSession? Active => ActiveTab?.Session;

    /// <summary>The folder the active shell is in: the one it reported (OSC 7) where it reports one, else its
    /// tab's starting folder (<see cref="TerminalTab.InitialDirectory"/>); null with no tab shown.</summary>
    public string? ActiveFolder => ActiveTab?.WorkingDirectory;

    /// <summary>The tab shown.</summary>
    public TerminalTab? ActiveTab => tabs.FirstOrDefault(t => t.IsActive);

    /// <summary>Starts a shell in a tab of its own and shows it with the keys: in the open folder, or in another (Open In,
    /// Terminal).</summary>
    public Task<TerminalSession> NewSessionAsync(string? at = null) => NewSessionAsync(at, focus: true);

    /// <summary>Starts a shell in a tab of its own and shows it, with the keys only where <paramref name="focus"/> says; the
    /// shell's marks (zsh's through a .zshenv of the IDE's) tell it each command's end.</summary>
    private async Task<TerminalSession> NewSessionAsync(string? at, bool focus)
    {
        TerminalSession session = new(view.Session?.Screen.Columns ?? 120, view.Session?.Screen.Rows ?? 30);
        string name = ++opened == 1 ? "Local" : $"Local ({opened})";
        string startFolder = at ?? folder();
        TerminalTab tab = new(session, name, startFolder);
        tabs.Add(tab);
        Show(tab, focus);
        session.Exited += (_, _) => Close(tab);
        session.CommandEnded += (_, status) =>
        {
            if (status != 0)
            {
                CommandFailed?.Invoke(this, status);
            }
        };
        try
        {
            if (Shell is { } given && string.IsNullOrWhiteSpace(given.App))
            {
                throw new InvalidOperationException("the Shell path in Settings names no program to start");
            }
            string zsh = await BackgroundWork.Run(() => FirstOnPath.ZshFolder(Path.Combine(State.StateStore.DefaultRoot, "cache", "terminal")));
            await session.StartAsync(startFolder, Shell?.App, Shell?.Arguments, await GivenAsync(Shell), marks: zsh);
        }
        catch (Exception failed) when (failed is IOException or InvalidOperationException or ArgumentException or System.ComponentModel.Win32Exception)
        {
            session.Screen.Feed($"{Product.Name} could not start a shell: {failed.Message}\r\n");
        }
        return session;
    }

    /// <summary>Runs a command (a container's shell, Compose) in a tab of its own, shown with the keys. Its tab closes as it
    /// ends, or stays with its last words and exit code where <paramref name="stays"/> says.</summary>
    public async Task<TerminalSession> RunAsync(string name, ProcessStartInfo start, bool stays)
    {
        UiThread.Check();
        TerminalSession session = new(view.Session?.Screen.Columns ?? 120, view.Session?.Screen.Rows ?? 30);
        string startFolder = string.IsNullOrEmpty(start.WorkingDirectory) ? folder() : start.WorkingDirectory;
        TerminalTab tab = new(session, name, startFolder);
        tabs.Add(tab);
        Show(tab, focus: true);
        session.Exited += (_, code) =>
        {
            if (stays)
            {
                session.Say($"\x1b[0m\r\nProcess finished with exit code {code}\r\n");
            }
            else
            {
                Close(tab);
            }
        };
        try
        {
            await session.StartAsync(startFolder, start.FileName, [.. start.ArgumentList], ProgramConsole.Variables(start));
        }
        catch (Exception failed) when (failed is IOException or InvalidOperationException or ArgumentException or System.ComponentModel.Win32Exception)
        {
            session.Screen.Feed($"{Path.GetFileName(start.FileName)} could not start: {failed.Message}\r\n");
        }
        return session;
    }

    /// <summary>The variables a shell named in Settings is given on macOS and Linux: the IDE's with the login shell's, waited
    /// for, which the C library's copy a terminal starts from lacks. None for the login shell, which reads its files
    /// itself and so waits for nothing.</summary>
    private static async Task<IReadOnlyDictionary<string, string>?> GivenAsync((string App, string[] Arguments)? named)
    {
        if (named is null || OperatingSystem.IsWindows())
        {
            return null;
        }
        await ShellReady.Landed;
        return Environment.GetEnvironmentVariables().Cast<System.Collections.DictionaryEntry>()
            .Where(variable => variable.Value is string { Length: > 0 })
            .ToDictionary(variable => (string)variable.Key, variable => (string)variable.Value!, StringComparer.Ordinal);
    }

    /// <summary>The shell agents' commands run in, at its first prompt, in the window's one tab of it: the one running or
    /// starting, else one started in the open folder, in place of one that could not start; shown with the keys only where
    /// <paramref name="show"/> says, else shown only while no tab is, the keys left where they are. Its problem is why it
    /// could not start, or ended before it prompted, else null.</summary>
    public Task<(TerminalSession Shell, string? Problem)> AgentShellAsync(bool show, long generation)
    {
        UiThread.Check();
        int at = tabs.Count;
        if (agents is { } own && tabs.IndexOf(own.Tab) is int index and >= 0)
        {
            if (own.Generation == generation && (!own.Ready.IsCompleted || own.Tab.Session.IsRunning))
            {
                return own.Ready;
            }
            at = index;
            tabs.RemoveAt(at);
            IdeErrors.Observe(own.Tab.Session.DisposeAsync().AsTask());
        }
        TerminalSession session = new(view.Session?.Screen.Columns ?? 120, view.Session?.Screen.Rows ?? 30);
        string startFolder = folder();
        TerminalTab tab = new(session, AgentShellName, startFolder);
        tabs.Insert(at, tab);
        if (show || ActiveTab is null)
        {
            Show(tab, focus: show);
        }
        int code = 0;
        session.Exited += (_, exited) =>
        {
            code = exited;
            Close(tab);
        };
        Task<(TerminalSession, string?)> ready = StartAsync();
        agents = (tab, ready, generation);
        return ready;

        async Task<(TerminalSession, string?)> StartAsync()
        {
            (string App, string[] Arguments)? given = Shell;
            string program = (given ?? TerminalSession.DefaultShell()).App;
            try
            {
                if (given is { } custom && string.IsNullOrWhiteSpace(custom.App))
                {
                    throw new InvalidOperationException("the Shell path in Settings names no program to start");
                }
                string zsh = await BackgroundWork.Run(() => FirstOnPath.ZshFolder(Path.Combine(State.StateStore.DefaultRoot, "cache", "terminal")));
                await session.StartAsync(startFolder, given?.App, given?.Arguments, await GivenAsync(given), marks: zsh);
            }
            catch (Exception failed) when (failed is IOException or InvalidOperationException or ArgumentException or System.ComponentModel.Win32Exception)
            {
                session.Screen.Feed($"{Product.Name} could not start a shell: {failed.Message}\r\n");
                return (session, $"{Product.Name} could not start the Agent Shell's shell, '{program}': {failed.Message}");
            }
            long began = Stopwatch.GetTimestamp();
            long changed = began;
            int version = -1;
            while (Stopwatch.GetElapsedTime(began) < AgentPromptLimit
                && (Prompt(session.Screen).Length == 0 || Stopwatch.GetElapsedTime(changed) < TimeSpan.FromMilliseconds(300)))
            {
                if (!session.IsRunning)
                {
                    string said = string.Join(' ', session.Screen.Lines.Select(l => l.Text().Trim()).Where(l => l.Length > 0)).Trim();
                    return (session, $"The Agent Shell's shell, '{program}', ended as it started, with exit code {code}{(said.Length > 0 ? $": {said}" : string.Empty)}");
                }
                if (session.Screen.Version != version)
                {
                    version = session.Screen.Version;
                    changed = Stopwatch.GetTimestamp();
                }
                await Task.Delay(50);
            }
            return (session, null);
        }
    }

    /// <summary>The text before the cursor on its line, which at a shell waiting for a command is its prompt.</summary>
    public static string Prompt(TerminalScreen screen) =>
        screen.IsAlternate ? string.Empty : screen.Lines[screen.CursorRow].Text(0, screen.CursorColumn);

    /// <summary>Ends every shell, with all it started, as the window closes.</summary>
    public Task CloseAllAsync()
    {
        StopChecking();
        TerminalTab[] closing = [.. tabs];
        tabs.Clear();
        view.Session = null;
        return Task.WhenAll(closing.Select(tab => tab.Session.DisposeAsync().AsTask()));
    }

    public bool StepTab(int step)
    {
        if (tabs.Count < 2 || ActiveTab is not { } shown)
        {
            return false;
        }
        Show(tabs[(((tabs.IndexOf(shown) + step) % tabs.Count) + tabs.Count) % tabs.Count]);
        return true;
    }

    private void Show(TerminalTab tab, bool focus = true)
    {
        foreach (TerminalTab each in tabs)
        {
            each.IsActive = each == tab;
        }
        StopChecking();
        view.Session = tab.Session;
        RefreshFolders();
        Avalonia.Automation.AutomationProperties.SetName(view, tab.Name);
        if (focus)
        {
            FocusView();
        }
    }

    /// <summary>The keys to the shell, once the view is laid out (a control not yet arranged cannot take the focus).</summary>
    public void FocusView() => Avalonia.Threading.Dispatcher.UIThread.Post(() => view.Focus(), Avalonia.Threading.DispatcherPriority.Loaded);

    public bool CloseTab()
    {
        if (ActiveTab is not { } shown)
        {
            return false;
        }
        Close(shown);
        return true;
    }

    private void Close(TerminalTab tab)
    {
        int index = tabs.IndexOf(tab);
        if (index < 0)
        {
            return;
        }
        if (tab.IsActive)
        {
            StopChecking();
        }
        tabs.RemoveAt(index);
        IdeErrors.Observe(tab.Session.DisposeAsync().AsTask());
        if (tabs.Count == 0)
        {
            view.Session = null;
            Emptied?.Invoke(this, EventArgs.Empty);
            return;
        }
        if (tab.IsActive)
        {
            Show(tabs[Math.Min(index, tabs.Count - 1)]);
        }
    }

    /// <summary>A shell's tab for whichever shell the strip hands it: its name and its ×, which ends the shell and closes
    /// the tab.</summary>
    private Control Tab()
    {
        TextBlock name = new() { VerticalAlignment = VerticalAlignment.Center };
        Avalonia.Controls.Primitives.ToggleButton button = null!;
        button = ToolTabs.Tab(name, () =>
        {
            if (button.DataContext is TerminalTab tab)
            {
                Close(tab);
            }
        }, "Close Session");
        button.Click += (_, _) =>
        {
            if (button.DataContext is TerminalTab tab)
            {
                Show(tab);
            }
        };
        return button.Showing<TerminalTab>(tab =>
        {
            name.Text = tab.Name;
            button.IsChecked = tab.IsActive;
        });
    }
}
