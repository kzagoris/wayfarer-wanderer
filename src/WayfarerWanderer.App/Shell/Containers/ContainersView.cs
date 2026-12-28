// From Passenger 32c967849 src/Passenger.App/Containers/ContainersView.cs, MIT (notices/Passenger/LICENSE): the engine's
// projects, services, containers, images, volumes and networks with their Log, Stats, Files and Details. Left out: .NET
// services' run, debug and profile actions, their metrics and telemetry, and Aspire's AppHosts and engines. Its frame and
// tabs are ToolWindows/RunWindowFrame.cs's and RunWindows.cs's, laid here as the one window that has them.
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Passenger.Core;
using Passenger.Editor;
using WayfarerWanderer.App.Shell.ToolWindows;

namespace WayfarerWanderer.App.Shell.Containers;

/// <summary>What the Containers window works with: the window's engine, its actions' work, the status bar, the browser a
/// port's link opens in, the folder the copies of a container's files go under, its actions' titles, and the items of its
/// rows' menus as the window makes them (greyed with why).</summary>
public sealed record ContainersParts(Func<ContainerEngine> Engine, ActionWork Work, Action<string> Say, Action<Uri> Browse, Func<string> StateFolder,
    Func<string, string> Title, Func<string, MenuItem> Item);

/// <summary>The Containers window: the engine's Compose projects with their services and containers (stopped ones still
/// listed), then every other container (Testcontainers' apart), images, volumes and networks, each row with its state,
/// health, ports (links) and image; and the chosen container's Log, Stats, Files and Details (a service's its container's),
/// or a project's merged Log and Stats. It asks the engine only while shown: its lists once, then again as the engine's
/// events say something changed; a container's log and stats stream only while their tab is shown. Its toolbar's buttons and
/// its tabs run the window's actions.</summary>
public sealed class ContainersView : DockPanel
{
    public const string LogTab = "Log";
    public const string StatsTab = "Stats";
    public const string FilesTab = "Files";
    public const string DetailsTab = "Details";

    private readonly ContainersParts parts;
    private readonly TreeList list;
    private readonly System.Collections.ObjectModel.ObservableCollection<RunItem<ContainerRow>> items = [];
    private readonly EmptyState empty = new("Reading the container engine…");
    private readonly EmptyState nothingChosen = new(ChooseToSee);
    private readonly ToolTabs.Strip<string> tabs = new() { Margin = new Thickness(Gaps.Normal, 0) };
    private readonly ContentControl detail = new();
    private readonly HashSet<string> collapsed = ["group:Images", "group:Volumes", "group:Networks"];
    private readonly Debounce refreshing;
    private IDisposable? following;
    private ContainerEngine? followed;
    private bool shown;
    private bool filling;
    private int reads;
    private string shownTab = LogTab;

    private const string ChooseToSee = "Choose a container to see its log, stats, files and details";

    /// <summary>Events that change nothing the window lists: a command run in a container, an attach, a copy.</summary>
    private static bool Quiet(string action) =>
        action.StartsWith("exec_", StringComparison.Ordinal) || action is "exec" or "attach" or "detach" or "resize" or "top" or "archive-path" or "extract-to-dir"
            or "export" or "copy";

    public ContainersView(ContainersParts parts)
    {
        this.parts = parts;
        refreshing = new Debounce(TimeSpan.FromMilliseconds(300), () => RefreshAsync());
        Log = new ContainerLogPane(parts.Engine);
        Stats = new ContainerStatsPane(parts.Engine);
        Files = new ContainerFilesPane(parts.Engine, parts.StateFolder);
        Details = new ContainerDetailsPane(parts.Engine, parts.Browse, () => State?.Endpoint);
        ImageDetails = new ImageDetailsPane(parts.Engine);

        ToolFlow tools = new() { Margin = new Thickness(Gaps.Small, Gaps.Hair) };
        foreach ((string action, string icon) in (ReadOnlySpan<(string, string)>)[
            (AppActions.ContainersRefresh, IconKeys.Rerun),
            (AppActions.ContainerStart, IconKeys.Run),
            (AppActions.ContainerStop, IconKeys.Stop),
            (AppActions.ContainerRestart, IconKeys.Redo),
            (AppActions.ContainerPause, IconKeys.Pause),
            (AppActions.ContainerRemove, IconKeys.Close),
            (AppActions.ContainerShell, IconKeys.Terminal),
            (AppActions.ContainerInspect, IconKeys.DocumentText),
            (AppActions.ContainerPull, IconKeys.ArrowDown),
            (AppActions.ContainerScale, IconKeys.Add),
            (AppActions.ContainerPrune, IconKeys.Clear)])
        {
            tools.Children.Add(ToolButtons.Of(action, icon, parts.Title(action), Request));
        }

        list = new TreeList { Classes = { StyleClasses.Tree }, ItemsSource = items };
        RunRows.Use<ContainerRow>(list, Row, Toggle, parts.Browse, "containerPort");
        list.SelectionChanged += (_, _) =>
        {
            if (!filling)
            {
                ShowChosen();
            }
        };
        RunRows.Toggles<ContainerRow>(list, Toggle);
        ListMenus.Attach(list, () => Chosen is not { Kind: not ContainerRowKind.Group } ? [] :
        [
            parts.Item(AppActions.ContainerStart),
            parts.Item(AppActions.ContainerStop),
            parts.Item(AppActions.ContainerRestart),
            parts.Item(AppActions.ContainerPause),
            new Separator(),
            parts.Item(AppActions.ContainerShell),
            parts.Item(AppActions.ContainerInspect),
            parts.Item(AppActions.ContainerPull),
            parts.Item(AppActions.ContainerScale),
            new Separator(),
            parts.Item(AppActions.ContainerRemove),
        ]);

        foreach (string name in Pages)
        {
            ActionButtons.Mark(tabs.Add(name, name, name: $"containers{name}Tab"), PageAction(name));
        }
        tabs.Chosen += (_, name) => Request(PageAction(name));
        Children.Add(ToolBars.Top(tools));
        DockPanel right = new() { Children = { ToolBars.Top(tabs), new Panel { Children = { detail, nothingChosen } } } };
        Children.Add(new PaneSplit(new Panel { Children = { list, empty } }, right, "2*,1,3*"));
        empty.ActionRequested += (_, action) => Request(action);
        ShowChosen();
    }

    /// <summary>One of the window's actions asked for by a button or a tab.</summary>
    public event EventHandler<string>? ActionRequested;

    private void Request(string action) => ActionRequested?.Invoke(this, action);

    /// <summary>The tabs' names, as their tabs and actions say them, in their order.</summary>
    public static IReadOnlyList<string> Pages { get; } = [LogTab, StatsTab, FilesTab, DetailsTab];

    /// <summary>The action that shows a tab, which its tab runs and Find Action reaches.</summary>
    public static string PageAction(string name) => name switch
    {
        LogTab => AppActions.ContainersLog,
        StatsTab => AppActions.ContainersStats,
        FilesTab => AppActions.ContainersFiles,
        DetailsTab => AppActions.ContainersDetails,
        _ => throw new ArgumentException("Unknown Containers tab.", nameof(name)),
    };

    /// <summary>The engine answered with another status (as shown, or as an action found).</summary>
    public event EventHandler<EngineState>? StateRead;

    public ContainerLogPane Log { get; }

    public ContainerStatsPane Stats { get; }

    public ContainerFilesPane Files { get; }

    public ContainerDetailsPane Details { get; }

    /// <summary>An image's Details tab, its known vulnerabilities through Docker Scout once asked.</summary>
    public ImageDetailsPane ImageDetails { get; }

    /// <summary>What the engine held at the last read.</summary>
    public ContainerSnapshot Snapshot { get; private set; } = ContainerSnapshot.Empty;

    /// <summary>The engine's state at the last read; null before one.</summary>
    public EngineState? State { get; private set; }

    /// <summary>Whether a read has landed since the window was shown.</summary>
    public bool HasRead { get; private set; }

    /// <summary>The rows listed, headings among them.</summary>
    public IReadOnlyList<ContainerRow> Rows => [.. items.Select(item => item.Data)];

    /// <summary>What the list says in place of rows; null while it lists any.</summary>
    public string? Placeholder => empty.IsVisible ? empty.Text : null;

    /// <summary>The row chosen, which the window's actions act on.</summary>
    public ContainerRow? Chosen => (list.SelectedItem as RunItem<ContainerRow>)?.Data;

    /// <summary>The detail tab shown: Log, Stats, Files or Details.</summary>
    public string ShownTab => shownTab;

    /// <summary>The engine's CLI was chosen anew (its events start again through it by themselves): its state and what it
    /// holds read again, while the window shows.</summary>
    public void EngineChosen()
    {
        UiThread.Check();
        if (shown)
        {
            Follow();
            refreshing.Restart();
        }
    }

    /// <summary>Chooses the first row that is one, as a click would.</summary>
    public bool Choose(Func<ContainerRow, bool> which)
    {
        if (items.FirstOrDefault(item => which(item.Data)) is not { } row)
        {
            return false;
        }
        list.SelectedItem = row;
        list.ScrollIntoView(row);
        return true;
    }

    /// <summary>Why a detail tab cannot be shown now, or null: the row chosen (or none) has no such tab.</summary>
    public string? WhyNotTab(string name) => tabs[name].IsVisible ? null : Chosen is { } row ? $"{row.Name} has no {name} tab" : NoTab(name);

    /// <summary>Why a tab cannot be shown while no container is chosen.</summary>
    public static string NoTab(string name) => $"Choose a container to see its {name} tab";

    /// <summary>Shows a detail tab.</summary>
    public void ShowTab(string name)
    {
        shownTab = name;
        ShowChosen();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        shown = true;
        Follow();
        IdeErrors.Observe(RefreshAsync());
        ShowChosen();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        shown = false;
        HasRead = false;
        // A read under way lands on nothing.
        reads++;
        refreshing.Stop();
        following?.Dispose();
        (following, followed) = (null, null);
        Log.Stop();
        Stats.Stop();
        Details.Show(null);
        ImageDetails.Show(null);
    }

    /// <summary>Follows the window's engine's events while the window shows.</summary>
    private void Follow()
    {
        ContainerEngine engine = parts.Engine();
        if (followed == engine)
        {
            return;
        }
        following?.Dispose();
        followed = engine;
        following = engine.Follow(told =>
        {
            // Its own tabs' exec, attach and copy change nothing listed, and would read again for ever.
            if (told.Type is "container" or "network" or "volume" or "image" or ContainerEngine.EngineEvent && !Quiet(told.Action))
            {
                UiThread.Post(() =>
                {
                    if (shown)
                    {
                        refreshing.Restart();
                    }
                });
            }
        });
    }

    /// <summary>Reads the engine's state and what it holds again, off the UI thread; the rows follow, the one chosen kept.</summary>
    public async Task RefreshAsync()
    {
        UiThread.Check();
        int read = ++reads;
        ContainerEngine engine = parts.Engine();
        (EngineState state, ContainerSnapshot? snapshot, string? problem) = await BackgroundWork.Run(async () =>
        {
            EngineState state = await engine.StateAsync(again: true);
            if (state.Status is not (EngineStatus.Ready or EngineStatus.NoCompose))
            {
                return (state, (ContainerSnapshot?)null, (string?)null);
            }
            try
            {
                return (state, await ContainerSnapshot.ReadAsync(engine), null);
            }
            catch (Exception failed) when (failed is ContainerCommandException or System.Text.Json.JsonException || ChildFailures.Of(failed))
            {
                return (state, null, ContainerFailure.Why(failed));
            }
        });
        if (read != reads)
        {
            return;
        }
        bool changed = State?.Status != state.Status;
        State = state;
        Snapshot = snapshot ?? ContainerSnapshot.Empty;
        HasRead = true;
        // An engine that serves but for Compose lists what it holds: its problem is the status bar's to say.
        empty.Text = state.Status is EngineStatus.Ready or EngineStatus.NoCompose ? problem ?? "The engine holds no containers, images, volumes or networks"
            : state.Problem ?? problem;
        bool starts = state is { Status: EngineStatus.NotRunning, IsPodman: false, IsWslc: false } && EngineState.DesktopApp is not null;
        empty.Offer(starts ? AppActions.StartDockerDesktop : null, starts ? parts.Title(AppActions.StartDockerDesktop) : null);
        Fill();
        if (changed)
        {
            StateRead?.Invoke(this, state);
        }
    }

    private void Fill()
    {
        string? chosen = Chosen?.Key;
        List<ContainerRow> rows = [];
        ContainerSnapshot snapshot = Snapshot;
        if (snapshot.Projects.Count > 0)
        {
            Group("Compose", Plural.Of(snapshot.Projects.Count, "project"), () =>
            {
                foreach (ComposeProject project in snapshot.Projects)
                {
                    string key = $"project:{project.Name}";
                    bool open = !collapsed.Contains(key);
                    rows.Add(new ContainerRow(ContainerRowKind.Project, 1, key, project.Name) { Detail = project.Status, Project = project, Expands = true, Expanded = open });
                    if (!open)
                    {
                        continue;
                    }
                    foreach ((string service, IReadOnlyList<ContainerInfo> containers) in project.Services)
                    {
                        string serviceKey = $"service:{project.Name}/{service}";
                        bool serviceOpen = !collapsed.Contains(serviceKey) && containers.Count > 1;
                        rows.Add(new ContainerRow(ContainerRowKind.Service, 2, serviceKey, service)
                        {
                            Detail = containers.Count == 1 ? containers[0].Image : Plural.Of(containers.Count, "container"),
                            Project = project,
                            Service = service,
                            Container = containers.Count == 1 ? containers[0] : null,
                            Expands = containers.Count > 1,
                            Expanded = serviceOpen,
                        });
                        if (serviceOpen)
                        {
                            rows.AddRange(containers.Select(c => ContainerRowOf(c, 3)));
                        }
                    }
                }
            });
        }
        foreach ((string name, List<ContainerInfo> containers) in (ReadOnlySpan<(string, List<ContainerInfo>)>)[
            ("Containers", [.. snapshot.Containers.Where(c => !c.IsTestcontainers)]), ("Testcontainers", [.. snapshot.Containers.Where(c => c.IsTestcontainers)])])
        {
            if (containers.Count > 0)
            {
                Group(name, Numbers.Said(containers.Count), () => rows.AddRange(containers.Select(c => ContainerRowOf(c, 1))));
            }
        }
        foreach ((string name, ContainerRowKind kind, IReadOnlyList<EngineObject> objects) in (ReadOnlySpan<(string, ContainerRowKind, IReadOnlyList<EngineObject>)>)[
            ("Images", ContainerRowKind.Image, snapshot.Images), ("Volumes", ContainerRowKind.Volume, snapshot.Volumes), ("Networks", ContainerRowKind.Network, snapshot.Networks)])
        {
            if (objects.Count > 0)
            {
                Group(name, Numbers.Said(objects.Count), () => rows.AddRange(objects.Select(o =>
                    new ContainerRow(kind, 1, $"{o.Kind}:{o.Id}:{o.Name}", o.Name) { Detail = DetailOf(o), Object = o })));
            }
        }
        // Rows taken out may choose nothing for a moment, which must not end the chosen row's streams.
        filling = true;
        try
        {
            RunRows.Put(items, [.. rows.DistinctBy(row => row.Key).Select(row => (row.Key, row))]);
            list.SelectedItem = chosen is null ? null : items.FirstOrDefault(item => item.Key == chosen);
        }
        finally
        {
            filling = false;
        }
        empty.IsVisible = rows.Count == 0;
        ShowChosen();

        void Group(string name, string count, Action fill)
        {
            string key = $"group:{name}";
            bool open = !collapsed.Contains(key);
            rows.Add(new ContainerRow(ContainerRowKind.Group, 0, key, name) { Detail = count, Expands = true, Expanded = open });
            if (open)
            {
                fill();
            }
        }
    }

    /// <summary>An image's, a volume's or a network's muted words: an image's size and when it was made, a volume's or
    /// network's driver.</summary>
    private static string DetailOf(EngineObject thing) => thing.Kind != "image" ? thing.Detail
        : thing.Created is not { } at ? thing.SizeShown
        : thing.Bytes is null && thing.Detail.Length == 0 ? $"Created {Moments.Said(at)}"
        : $"{thing.SizeShown}, created {Moments.Said(at)}";

    private static ContainerRow ContainerRowOf(ContainerInfo container, int depth) =>
        new(ContainerRowKind.Container, depth, $"container:{container.Name}", container.Name) { Detail = container.Image, Container = container };

    /// <summary>Opens every group, project and service of several containers.</summary>
    public void ExpandAll()
    {
        collapsed.Clear();
        Fill();
    }

    /// <summary>Closes every row with rows under it, those of a closed group too.</summary>
    public void CollapseAll()
    {
        collapsed.Clear();
        Fill();
        collapsed.UnionWith(items.Select(item => item.Data).Where(row => row.Expands).Select(row => row.Key));
        Fill();
    }

    /// <summary>Expands or collapses a row with rows under it.</summary>
    public void Toggle(ContainerRow? row)
    {
        if (row is not { Expands: true })
        {
            return;
        }
        if (!collapsed.Remove(row.Key))
        {
            collapsed.Add(row.Key);
        }
        Fill();
    }

    /// <summary>The chosen row's details: a container's Log, Stats, Files and Details, a service's Log, Stats and its
    /// container's Details, a project's Log and Stats, an image's Details alone, nothing for the rest; streamed only while
    /// shown.</summary>
    private void ShowChosen()
    {
        ContainerRow? row = Chosen;
        bool container = row?.Container is not null;
        bool image = row is { Kind: ContainerRowKind.Image, Object: not null };
        bool detailed = row is { Kind: ContainerRowKind.Service or ContainerRowKind.Container } && row.Containers.Count > 0 || image;
        bool streams = shown && (row is { Kind: ContainerRowKind.Project or ContainerRowKind.Service or ContainerRowKind.Container } || image);
        if (image)
        {
            shownTab = DetailsTab;
        }
        tabs[LogTab].IsVisible = !image;
        tabs[StatsTab].IsVisible = !image;
        tabs[FilesTab].IsVisible = container;
        tabs[DetailsTab].IsVisible = detailed;
        if ((shownTab == FilesTab && !container) || (shownTab == DetailsTab && !detailed))
        {
            shownTab = LogTab;
        }
        tabs.Choice = shownTab;
        foreach (ToggleButton tab in tabs.Toggles)
        {
            tab.IsEnabled = streams;
        }
        nothingChosen.IsVisible = !streams;
        detail.IsVisible = streams;
        detail.Content = shownTab switch
        {
            StatsTab => Stats,
            FilesTab => Files,
            DetailsTab => image ? ImageDetails : Details,
            _ => Log,
        };
        Log.Show(streams && shownTab == LogTab ? row : null);
        Stats.Show(streams && shownTab == StatsTab ? row : null);
        Files.Show(streams && shownTab == FilesTab ? row : null);
        Details.Show(streams && shownTab == DetailsTab && !image ? row : null);
        ImageDetails.Show(streams && image ? row!.Object : null);
    }

    /// <summary>Runs an action's command on a row as the window's one action of that id under way, the status bar saying
    /// its stage and then what came of it; the lists read again after. Null once done, else why it failed or did not run.</summary>
    public async Task<string?> ActAsync(string id, string action, ContainerRow row, IReadOnlyList<string>? given = null)
    {
        UiThread.Check();
        ContainerEngine engine = parts.Engine();
        (IReadOnlyList<string>? words, string? whyNot) = given is null ? ContainerCommands.For(action, row, engine.Known) : (given, null);
        if (words is null || whyNot is not null)
        {
            return whyNot ?? $"{row.Name} {ContainerCommands.Cannot(action)}";
        }
        if (parts.Work.Begin(id, ContainerCommands.Stage(action, row)) is not { } working)
        {
            return ActionWork.Busy(parts.Work.Of(id)!);
        }
        using (working)
        {
            string? problem = await BackgroundWork.Run(async () =>
            {
                try
                {
                    ChildResult result = await engine.RunAsync(words, ContainerEngine.AskLimit * 15, working.Stopping);
                    return result.Succeeded ? null : ContainerEngine.Said(result);
                }
                catch (OperationCanceledException)
                {
                    return "Stopped";
                }
                catch (Exception failed) when (ChildFailures.Of(failed))
                {
                    return ContainerFailure.Why(failed);
                }
            });
            string said = problem is null ? $"{ContainerEngine.Words(words)}: done" : $"{ContainerEngine.Words(words)} failed: {problem}";
            parts.Say(said);
            working.Tell(problem is null, said);
            if (shown)
            {
                await RefreshAsync();
            }
            return problem;
        }
    }

    /// <summary>A row (<see cref="RunRows"/>): a heading with its count, a project with its status, a service or container
    /// with its health and ports (links on the engine's machine while it runs), an image, volume or network with what it
    /// is.</summary>
    private RunRow Row(ContainerRow row)
    {
        IReadOnlyList<ContainerInfo> containers = row.Containers;
        bool runs = row.Kind is ContainerRowKind.Project or ContainerRowKind.Service or ContainerRowKind.Container;
        bool serves = row.Kind is ContainerRowKind.Service or ContainerRowKind.Container;
        bool trailing = row.Kind is ContainerRowKind.Project or ContainerRowKind.Group;
        return new RunRow(row.Depth, row.Label)
        {
            Heading = row.Kind == ContainerRowKind.Group,
            Expands = row.Expands,
            Expanded = row.Expanded,
            State = runs ? StateOf(containers) : RunState.None,
            StateTip = runs ? string.Join(", ", containers.Select(c => $"{c.Name}: {ContainerStates.Told(c)}")) : null,
            Health = serves ? containers.Select(c => c.Health).FirstOrDefault(h => h is not null) : null,
            Links = serves ? [.. containers.SelectMany(c => c.Ports).Distinct().Take(3).Select(port =>
                new RunLink(port.ToString(), containers.Any(c => c.IsRunning) ? port.LinkOn(State?.Endpoint) : null))] : [],
            Detail = trailing ? null : row.Detail,
            Trailing = trailing ? row.Detail ?? string.Empty : null,
            Tip = row.Container is { } one ? $"{one.Name}\n{one.Id}\n{one.Image}\n{ContainerStates.Told(one)}"
                : row.Object is { } thing ? $"{thing.Name}\n{thing.Id}" : row.Name,
        };
    }

    /// <summary>The state dot's: failed (one restarting after each crash, or ended with an error) first, then running
    /// (unhealthy while its health check fails), paused between states, the rest stopped.</summary>
    private static RunState StateOf(IReadOnlyList<ContainerInfo> containers) =>
        containers.Any(c => c.IsFailed) ? RunState.Failed
        : containers.Any(c => c.IsRunning && HealthStates.IsUnhealthy(c.Health)) ? RunState.Unhealthy
        : containers.Any(c => c.IsRunning) ? RunState.Running
        : containers.Any(c => c.IsPaused) ? RunState.Between
        : RunState.Stopped;
}
