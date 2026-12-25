using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using Passenger.Core;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App;

/// <summary>The Linked Builds page: the opened folder's own build and those linked in it, each with how it stands and what can be done with it. What is done happens at once and goes on when the
/// dialog closes, so none of it counts as <see cref="Changed"/>. The page follows the state while it is shown.</summary>
public sealed partial class ProjectStructureDialog
{
    private readonly LinkedBuildsState? links;

    /// <summary>The build whose row is chosen, and where it stood, for the next one to be chosen as it goes.</summary>
    private string? selectedBuild;
    private int selectedAt;

    /// <summary>Asks for the build to link, given the one shown before where that changed; null on Cancel. A test sets another, as with the two questions below.</summary>
    internal Func<LinkCandidate?, Task<LinkCandidate?>> AskLink { get; set; } = null!;

    internal Func<LinkedBuildRow, Task<bool>> ConfirmUnlink { get; set; } = null!;

    internal Func<LinkedBuildRow, Task<bool>> ConfirmTrust { get; set; } = null!;

    /// <summary>The opened folder's own trust prompt, which Trust… is while that folder is not trusted; none when the dialog stands alone.</summary>
    internal Func<Task>? TrustFolder { get; set; }

    internal static ConfirmDialog UnlinkQuestion(LinkedBuildRow row) => new($"Unlink '{row.Name}'?",
        "Its modules leave the project tree, and its run configurations wait until it is linked again. Programs that are running go on.", "Unlink",
        detail: new TextBlock { Text = "No file is deleted.", FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap });

    internal static ConfirmDialog TrustQuestion(LinkedBuildRow row) => new($"Trust '{row.Name}'?",
        "Importing it runs its build scripts, which can run any code on this computer. Trust it only if you know where it came from.", "Trust and Import", "Leave Untrusted",
        MutedText.Wrapped(row.Root));

    private void ShowLinkedBuilds()
    {
        if (links is not { } state) return;
        ListBox list = new()
        {
            Classes = { StyleClasses.Tree },
            [AutomationProperties.NameProperty] = "Builds",
            // Each row keeps its own container, so a button pressed is never another build's by the time it is let go.
            ItemsPanel = new FuncTemplate<Panel?>(() => new StackPanel()),
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        KeyboardNavigation.SetTabNavigation(list, KeyboardNavigationMode.Continue);
        Button link = new() { Content = "Link Build…", Classes = { StyleClasses.Primary }, [AutomationProperties.NameProperty] = "Link Build" };
        Button all = new() { Content = "Reload All", [AutomationProperties.NameProperty] = "Reload All" };
        ToolTip.SetShowOnDisabled(link, true);
        ToolTip.SetShowOnDisabled(all, true);
        TextBlock note = MutedText.Wrapped(string.Empty);
        note.Margin = new Thickness(0, 0, Gaps.Group, Gaps.Normal);
        // Heard, not seen: what became of the chosen build.
        TextBlock said = new() { Name = "Said", Height = 1, Opacity = 0, IsHitTestVisible = false, TextTrimming = TextTrimming.CharacterEllipsis };
        AutomationProperties.SetLiveSetting(said, AutomationLiveSetting.Polite);
        AutomationProperties.SetLiveSetting(problem, AutomationLiveSetting.Polite);
        (string Id, string Tag)? heard = null;
        HashSet<string>? before = null;

        void Choose(int at, bool keys)
        {
            list.SelectedIndex = at;
            list.ScrollIntoView(at);
            if (keys) list.ContainerFromIndex(at)?.Focus(NavigationMethod.Directional);
        }

        void ToRow(string id)
        {
            if (!list.IsAttachedToVisualTree()) return;
            for (int at = 0; at < state.Builds.Count; at++)
            {
                if (state.Builds[at].Row.Id == id) Choose(at, keys: true);
            }
        }

        async Task DoAsync(LinkedBuildRow row, Func<LinkedBuildRow, Task<bool>>? ask, Func<string, Task<string?>> work)
        {
            problem.IsVisible = false;
            if (ask is not null)
            {
                bool agreed = await ask(row);
                ToRow(row.Id);
                if (!agreed) return;
            }
            SayProblem(await work(row.Id));
        }

        void SayProblem(string? whyNot)
        {
            if (whyNot is null || Page != LinkedBuildsPage) return;
            problem.Text = Sentence(whyNot);
            problem.IsVisible = true;
        }

        async Task LinkAsync()
        {
            problem.IsVisible = false;
            LinkCandidate? changed = null;
            string? whyNot;
            do
            {
                if (await AskLink(changed) is not { } shown)
                {
                    link.Focus(NavigationMethod.Directional);
                    return;
                }
                HashSet<string> known = [.. state.Builds.Select(item => item.Row.Id)];
                before = known;
                whyNot = await state.LinkAsync(shown);
                if (whyNot is not null) before = null;
                changed = shown;
            }
            while (whyNot == LinkCandidate.Changed && IsVisible);
            SayProblem(whyNot);
            Follow();
        }

        async Task ReloadAllAsync()
        {
            problem.IsVisible = false;
            SayProblem(await state.ReloadAllAsync());
        }

        void Follow()
        {
            string? whyNotLink = state.WhyNotLink, whyNotAll = state.WhyNotReloadAll;
            link.IsEnabled = whyNotLink is null;
            ToolTip.SetTip(link, whyNotLink ?? "Adds the build in a folder inside this one");
            all.IsVisible = state.HasLinks;
            all.IsEnabled = whyNotAll is null;
            ToolTip.SetTip(all, whyNotAll ?? "Imports every build again");
            string noted = whyNotLink is not null ? Sentence(whyNotLink) : state.Builds.Count == 0 ? "This folder has no build of its own. Link Build… adds one from a folder inside it." : string.Empty;
            note.Text = noted;
            note.IsVisible = noted.Length > 0;
            for (int at = 0; at < state.Builds.Count; at++) NameRow(list.ContainerFromIndex(at), state.Builds[at]);

            Control? focused = FocusManager?.GetFocusedElement() as Control;
            bool isLost = focused is null || ReferenceEquals(focused, this) || !focused.IsAttachedToVisualTree() || focused == list;
            if (before is { } known && state.Builds.FirstOrDefault(item => !known.Contains(item.Row.Id)) is { } made)
            {
                before = null;
                Choose(state.Builds.IndexOf(made), keys: isLost || focused == link);
            }
            else if (state.Builds.Count > 0 && list.SelectedItem is null)
            {
                Choose(Math.Min(selectedAt, state.Builds.Count - 1), keys: isLost && selectedBuild is not null && IsActive);
            }
            if (list.SelectedItem is LinkedBuildItem { Row: var row })
            {
                selectedAt = list.SelectedIndex;
                string tag = row.IsImporting ? "Importing" : row.Tag;
                if (heard is { } last && last.Id == row.Id && last.Tag != tag) said.Text = Whole(row);
                heard = (row.Id, tag);
            }
        }

        ReusedRows.Use(list, () => BuildItem((row, button) => UnawaitedWork.Observe(button switch
        {
            BuildButton.Reload => DoAsync(row, null, state.ReloadAsync),
            BuildButton.Cancel => DoAsync(row, null, state.CancelAsync),
            BuildButton.Unlink => DoAsync(row, ConfirmUnlink, state.UnlinkAsync),
            _ when !state.IsFolderTrusted => TrustFolder?.Invoke() ?? Task.CompletedTask,
            _ => DoAsync(row, ConfirmTrust, state.TrustAsync),
        }), () => state.IsFolderTrusted, OpenOn));
        list.ContainerPrepared += (_, e) =>
        {
            if (e.Index < state.Builds.Count) NameRow(e.Container, state.Builds[e.Index]);
        };
        list.SelectionChanged += (_, _) =>
        {
            if (list.SelectedItem is LinkedBuildItem { Row: var row }) (selectedBuild, selectedAt) = (row.Id, list.SelectedIndex);
        };
        // The row whose button has the keys is the chosen one.
        list.AddHandler(GotFocusEvent, (_, e) =>
        {
            if ((e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true) is { } container && list.IndexFromContainer(container) is >= 0 and var at) list.SelectedIndex = at;
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        list.AddHandler(KeyDownEvent, StepAlongRow, RoutingStrategies.Tunnel);
        // The menu key is told to the row, which holds what has the menu.
        list.AddHandler(ContextRequestedEvent, (_, e) =>
        {
            if (e.Handled || e.Source is not ListBoxItem row || row.GetVisualDescendants().OfType<Grid>().FirstOrDefault(grid => grid.ContextMenu is not null) is not { } item) return;
            item.ContextMenu!.Open(item);
            e.Handled = true;
        });
        link.Click += (_, _) => UnawaitedWork.Observe(LinkAsync());
        all.Click += (_, _) => UnawaitedWork.Observe(ReloadAllAsync());

        WrapPanel actions = new() { ItemSpacing = Gaps.Normal, LineSpacing = Gaps.Normal, Margin = new Thickness(0, 0, Gaps.Group, Gaps.Normal), Children = { link, all } };
        list.Margin = new Thickness(0, 0, Gaps.Group, Gaps.Normal);
        DockPanel.SetDock(actions, Dock.Top);
        DockPanel.SetDock(note, Dock.Top);
        DockPanel.SetDock(said, Dock.Bottom);
        DockPanel page = new() { Children = { actions, note, said, list } };

        // Only while the page is there to be seen do the seconds of an import go on and is anything followed.
        IDisposable? looking = null;
        void Start()
        {
            if (looking is not null) return;
            looking = state.Look();
            state.Changed += Follow;
            Follow();
        }
        void Stop()
        {
            if (looking is null) return;
            state.Changed -= Follow;
            looking.Dispose();
            looking = null;
        }
        page.AttachedToVisualTree += (_, _) => Start();
        page.DetachedFromVisualTree += (_, _) => Stop();
        Closed += (_, _) => Stop();
        list.ItemsSource = state.Builds;
        int chosen = Math.Max(0, state.Builds.ToList().FindIndex(item => item.Row.Id == selectedBuild));
        if (state.Builds.Count > 0) list.SelectedIndex = chosen;
        Follow();
        pageHost.Content = page;
    }

    /// <summary>The folder of the build that Project Structure is to open on as this closes, asked for on the Linked Builds page; null for none.</summary>
    internal string? Next { get; private set; }

    private void OpenOn(LinkedBuildRow row)
    {
        Next = row.Root;
        Close(Changed);
    }

    private static string Sentence(string words) => words.Length > 0 && words[^1] is '.' or '!' or '?' or '…' ? words : words + ".";

    /// <summary>All that a row says, for a screen reader; without the seconds of an import, which would be said each.</summary>
    private static string Whole(LinkedBuildRow row) =>
        string.Join(", ", new[] { row.Name, Tool(row), row.IsImporting ? "Importing" : row.Tag, row.Detail, row.Used }.Where(words => !string.IsNullOrEmpty(words)));

    private static string? Tool(LinkedBuildRow row) => row.IsOwn ? row.Tool is null ? "this folder" : $"{row.Tool} · this folder" : row.Tool;

    private static void NameRow(Control? container, LinkedBuildItem item)
    {
        if (container is not null) AutomationProperties.SetName(container, Whole(item.Row));
    }

    /// <summary>Right goes from a row to its buttons and along them, and Left back to the row.</summary>
    private static void StepAlongRow(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None || e.Key is not (Key.Left or Key.Right) || (e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true) is not { } row) return;
        Control[] stops = [row, .. row.GetVisualDescendants().OfType<Button>().Where(button => button.IsEffectivelyVisible && button.IsEffectivelyEnabled)];
        int next = Array.IndexOf(stops, e.Source) + (e.Key == Key.Right ? 1 : -1);
        if (next >= 0 && next < stops.Length) stops[next].Focus(NavigationMethod.Directional);
        e.Handled = true;
    }

    private enum BuildButton
    {
        Reload,
        Cancel,
        Trust,
        Unlink,
    }

    /// <summary>A build's row: its name, build tool and state, a bar while it is imported, a line more under them, and the buttons for what can be done now.</summary>
    private static Control BuildItem(Action<LinkedBuildRow, BuildButton> press, Func<bool> isFolderTrusted, Action<LinkedBuildRow> open)
    {
        TextBlock name = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = FontWeight.SemiBold };
        TextBlock tool = MutedText.Of(string.Empty), plain = MutedText.Of(string.Empty);
        Border failed = ProblemTag(null), fact = FactTag(string.Empty);
        ProgressBar bar = new() { IsIndeterminate = true, Width = 120, MinWidth = 60, Height = 4, MinHeight = 4, VerticalAlignment = VerticalAlignment.Center };
        // A long reason has lines of its own and gives way; what is said of the model and its use is never cut.
        const int longest = 100;
        TextBlock reason = MutedText.CaptionWrapped(string.Empty), detail = MutedText.CaptionWrapped(string.Empty);
        reason.MaxLines = 3;
        reason.TextTrimming = TextTrimming.CharacterEllipsis;
        WrapPanel first = new() { ItemSpacing = Gaps.Normal, LineSpacing = Gaps.Hair, Children = { name, tool, bar, plain, failed, fact } };
        StackPanel words = new() { Spacing = Gaps.Hair, VerticalAlignment = VerticalAlignment.Center, Children = { first, reason, detail } };
        StackPanel buttons = new() { Orientation = Orientation.Horizontal, Spacing = Gaps.Normal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(Gaps.Wide, 0, 0, 0) };
        Grid item = new() { ColumnDefinitions = new ColumnDefinitions("*,Auto"), MinHeight = 48, Margin = new Thickness(Gaps.Tight, Gaps.Small), Children = { words, buttons } };
        Grid.SetColumn(buttons, 1);
        Dictionary<BuildButton, Button> made = [];
        foreach ((BuildButton what, string content) in new[] { (BuildButton.Reload, "Reload"), (BuildButton.Cancel, "Cancel"), (BuildButton.Trust, "Trust…"), (BuildButton.Unlink, "Unlink…") })
        {
            Button button = made[what] = new() { Content = content };
            button.Click += (_, _) =>
            {
                if (item.DataContext is LinkedBuildItem pressed) press(pressed.Row, what);
            };
            buttons.Children.Add(button);
        }
        MenuItem structure = new() { Header = "Project Structure…" };
        structure.Click += (_, _) =>
        {
            if (item.DataContext is LinkedBuildItem { Row: { HasModel: true } chosen }) open(chosen);
        };
        ToolTip.SetShowOnDisabled(structure, true);
        item.ContextMenu = new ContextMenu { ItemsSource = new[] { structure } };
        return item.Showing<LinkedBuildItem>(shown =>
        {
            LinkedBuildRow row = shown.Row;
            name.Text = row.Name;
            structure.IsEnabled = row.HasModel;
            ToolTip.SetTip(structure, row.HasModel ? null : $"'{row.Name}' has no model to show");
            ToolTip.SetTip(name, row.Root.Length > 0 ? row.Root : row.Name);
            tool.Text = Tool(row);
            tool.IsVisible = tool.Text is not null;
            bool hasFailed = row.Tag == "Import failed", isPlain = row.IsImporting || row.Tag == "Up to date";
            bar.IsVisible = row.IsImporting;
            AutomationProperties.SetName(bar, "Importing " + row.Name);
            (plain.IsVisible, failed.IsVisible, fact.IsVisible) = (isPlain, !isPlain && hasFailed, !isPlain && !hasFailed);
            plain.Text = Tags.WordsOf(failed).Text = Tags.WordsOf(fact).Text = row.Tag;
            reason.IsVisible = row.Reason.Length > longest || row.Reason.Contains('\n', StringComparison.Ordinal);
            reason.Text = reason.IsVisible ? row.Reason : string.Empty;
            ToolTip.SetTip(reason, reason.IsVisible ? row.Reason : null);
            detail.Text = string.Join(" · ", new[] { reason.IsVisible ? row.Detail[row.Reason.Length..].TrimStart() : row.Detail, row.Used }.Where(part => !string.IsNullOrEmpty(part)));
            detail.IsVisible = detail.Text.Length > 0;
            ToolTip.SetTip(detail, detail.IsVisible ? detail.Text : null);
            Button? had = made.Values.FirstOrDefault(button => button.IsFocused);
            foreach ((BuildButton what, Button button) in made)
            {
                AutomationProperties.SetName(button, $"{what} {row.Name}");
                button.IsVisible = what switch
                {
                    BuildButton.Reload => row.WhyNotReload is null,
                    BuildButton.Cancel => row.WhyNotCancel is null,
                    // Where the opened folder is not trusted it is that folder's own prompt, on every row.
                    BuildButton.Trust => row.WhyNotTrust is null || (row.Tag == "Not trusted" && !isFolderTrusted()),
                    _ => row.WhyNotUnlink is null,
                };
            }
            // The keys stay in the row as the button that had them goes.
            if (had is { IsVisible: false }) item.FindAncestorOfType<ListBoxItem>()?.Focus(NavigationMethod.Directional);
        });
    }
}
