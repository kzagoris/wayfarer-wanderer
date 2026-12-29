// From Passenger 3639bfb3b src/Passenger.App/Welcome/WelcomeView.cs, MIT (notices/Passenger/LICENSE): its solutions and
// projects cut to folders, with Wayfarer's mark, New Project, Open and Clone Repository. From b32804b1e Remove Missing,
// from 0f3ff4f05 the window's folder gone and the worktrees offered for it.
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Passenger.Core;
using Passenger.Text;
using WayfarerWanderer.App.Shell.Vcs;
using WayfarerWanderer.App.Shell.ToolWindows;

namespace WayfarerWanderer.App.Shell.Welcome;

/// <summary>The Welcome screen, a start page in the window while nothing is open: Wayfarer's mark and version, New Project,
/// Open, Open File and Clone Repository, and the folders opened lately (each with the build it holds), newest first
/// and narrowed as a search is typed. Up and Down choose one from the search box or the list, Enter opens it, and Delete
/// (Backspace on the Mac) or its menu removes it. One gone from disk is marked, and the window says so when it is opened
/// (<see cref="Say"/>).</summary>
public sealed class WelcomeView : UserControl
{
    private readonly TextBox search;
    private readonly ListBox list;
    private readonly EmptyState empty;
    private readonly TextBlock notice;
    private readonly TextBlock left;
    private readonly TextBlock offered;
    private readonly ListBox worktrees;
    private readonly TextBlock title;
    private readonly TextBlock subtitle;
    private IReadOnlyList<RecentRow> all = [];

    public WelcomeView()
    {
        Classes.Add(StyleClasses.Welcome);
        Image mark = new() { Classes = { StyleClasses.WelcomeMark }, Source = new Bitmap(AssetLoader.Open(new Uri("avares://WayfarerWanderer.App/Shell/Assets/wayfarer.png"))) };
        RenderOptions.SetBitmapInterpolationMode(mark, BitmapInterpolationMode.HighQuality);
        title = new() { Classes = { StyleClasses.WelcomeTitle }, Text = $"Welcome to {Product.Name}" };
        subtitle = new()
        {
            Classes = { StyleClasses.WelcomeSubtitle },
            Text = $"Version {OwnVersion.Shown}. Start a new Java or Kotlin project, open a folder of one or a file, or clone a repository.",
            TextWrapping = TextWrapping.Wrap,
        };
        Grid hero = new() { Classes = { StyleClasses.WelcomeHero }, ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        // The mark gives its room to the words in a narrow page, where beside them it would break the title mid-word.
        hero.SizeChanged += (_, e) => mark.IsVisible = e.NewSize.Width >= NarrowHero;
        hero.Children.Add(mark);
        hero.Children.Add(new StackPanel { [Grid.ColumnProperty] = 1, VerticalAlignment = VerticalAlignment.Center, Children = { title, subtitle } });

        NewProjectButton = Action(IconKeys.Add, "New Project", "From a template");
        NewProjectButton.Click += (_, _) => NewProjectRequested?.Invoke(this, EventArgs.Empty);
        OpenFolderButton = Action(IconKeys.FolderOpen, "Open", "A folder of code");
        OpenFolderButton.Click += (_, _) => OpenFolderRequested?.Invoke(this, EventArgs.Empty);
        OpenFileButton = Action(IconKeys.DocumentText, "Open File", "Any file, on its own");
        OpenFileButton.Click += (_, _) => OpenFileRequested?.Invoke(this, EventArgs.Empty);
        CloneButton = Action(IconKeys.Branch, "Clone Repository", "From a Git URL");
        CloneButton.Click += (_, _) => CloneRequested?.Invoke(this, EventArgs.Empty);
        WrapPanel actions = new() { Classes = { StyleClasses.WelcomeActions }, Children = { NewProjectButton, OpenFolderButton, OpenFileButton, CloneButton } };
        // As many across as fit whole, in rows as even as they go, so no tile is cut off at its edge or left alone in a row.
        actions.SizeChanged += (_, e) =>
        {
            double gap = actions.ItemSpacing;
            int fit = Math.Clamp((int)((e.NewSize.Width + gap) / (ActionWidth + gap)), 1, actions.Children.Count);
            int rows = (actions.Children.Count + fit - 1) / fit;
            int across = (actions.Children.Count + rows - 1) / rows;
            actions.ItemWidth = Math.Floor((e.NewSize.Width - (across - 1) * gap) / across);
        };

        TextBlock recent = new() { Classes = { StyleClasses.WelcomeSection }, Text = "Recent folders", VerticalAlignment = VerticalAlignment.Center };
        search = SearchBox.Of("Search recent folders");
        search.Classes.Add(StyleClasses.WelcomeSearch);
        RemoveMissingButton = new Button
        {
            Classes = { StyleClasses.Link },
            Content = "Remove Missing",
            IsVisible = false,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(Gaps.Wide, 0, 0, 0),
        };
        RemoveMissingButton.Click += (_, _) => RemoveMissingRequested?.Invoke(this, EventArgs.Empty);
        Grid.SetColumn(RemoveMissingButton, 1);
        Grid.SetColumn(search, 2);
        search.TextChanged += (_, _) => Filter();
        Grid bar = new() { Classes = { StyleClasses.WelcomeRecentBar }, ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*"), Children = { recent, RemoveMissingButton, search } };

        notice = new TextBlock { TextWrapping = TextWrapping.Wrap, IsVisible = false, Margin = new Thickness(Gaps.Tight, 0, Gaps.Tight, Gaps.Wide) };
        notice.Bind(TextBlock.ForegroundProperty, notice.GetResourceObservable(TokenKeys.Warning));
        list = new ListBox
        {
            Classes = { StyleClasses.Tree, StyleClasses.WelcomeList },
        };
        ReusedRows.Use(list, Row);
        ListKeys.Act(list, new ListActs
        {
            Open = OpenChosen,
            Remove = () =>
            {
                if (Selected is { } chosen)
                {
                    RemoveRequested?.Invoke(this, chosen);
                }
            },
        });
        ListKeys.Search(search, list, OpenChosen);
        ListMenus.Attach(list, () => list.SelectedItem is not RecentRow chosen ? [] :
        [
            ListMenus.Open("Open", () => Chosen?.Invoke(this, chosen)),
            ListMenus.Item(FileManager.Showing, () => RevealRequested?.Invoke(this, chosen), chosen.Missing ? Refusals.RecentGone : null),
            ListMenus.Item("Copy Path", () => IdeErrors.Observe(ListMenus.CopyAsync(this, chosen.Path))),
            new Separator(),
            ListMenus.Remove("Remove from Recent Folders", () => RemoveRequested?.Invoke(this, chosen)),
        ]);
        empty = new EmptyState();
        left = new WrappingWords { IsVisible = false, Margin = new Thickness(0, 0, 0, Gaps.Wide) };
        left.Bind(TextBlock.ForegroundProperty, left.GetResourceObservable(TokenKeys.Warning));
        offered = new WrappingWords { Classes = { StyleClasses.WelcomeSection }, IsVisible = false, Margin = new Thickness(0, 0, 0, Gaps.Normal) };
        worktrees = new ListBox { Classes = { StyleClasses.Tree, StyleClasses.WelcomeList, StyleClasses.WelcomeWorktrees }, IsVisible = false };
        ReusedRows.Use(worktrees, OfferedRow);
        ListKeys.Act(worktrees, new ListActs
        {
            Open = () =>
            {
                if (worktrees.SelectedItem is WorktreeRow chosen)
                {
                    WorktreeChosen?.Invoke(this, chosen);
                }
            },
        });

        Page page = new() { Classes = { StyleClasses.WelcomePage } };
        foreach (Control top in (Control[])[hero, left, offered, worktrees, actions, bar, notice])
        {
            DockPanel.SetDock(top, Dock.Top);
            page.Children.Add(top);
        }
        page.Children.Add(new Border { Classes = { StyleClasses.WelcomeRecent }, Child = new Panel { Children = { list, empty } } });
        ScrollViewer scroller = new() { Content = page };
        scroller.SizeChanged += (_, e) => page.View = e.NewSize.Height - page.Margin.Top - page.Margin.Bottom;
        Content = new Panel { Children = { scroller, new ThemeBackdrop(BackgroundPlaces.Welcome) } };
        Filter();
    }

    /// <summary>The page in its scroller: as tall as the view, the recent ones' list filling what the parts above it leave
    /// and scrolling itself, while that is at least the list's least (Shell.axaml's <c>Border.welcomeRecent</c>); on a
    /// shorter view, as tall as its parts with the list at its least, the view scrolling them.</summary>
    private sealed class Page : DockPanel
    {
        private double view;

        /// <summary>The height the page has in its scroller's view.</summary>
        public double View
        {
            get => view;
            set
            {
                if (Math.Abs(value - view) > 0.5)
                {
                    view = value;
                    InvalidateMeasure();
                }
            }
        }

        protected override Type StyleKeyOverride => typeof(DockPanel);

        protected override Size MeasureOverride(Size availableSize)
        {
            // The parts above the list each as tall as it wants (one given less cuts its lines), the list at its least.
            Control[] shown = [.. Children.Where(c => c.IsVisible)];
            double least = 0;
            foreach (Control part in shown.SkipLast(1))
            {
                part.Measure(availableSize.WithHeight(double.PositiveInfinity));
                least += part.DesiredSize.Height;
            }
            least += shown.LastOrDefault() is { } list ? list.MinHeight + list.Margin.Top + list.Margin.Bottom : 0;
            double height = Math.Max(least, View);
            return base.MeasureOverride(availableSize.WithHeight(height)).WithHeight(height);
        }
    }

    /// <summary>The narrowest the hero is with the mark beside its words.</summary>
    private const double NarrowHero = 360;

    /// <summary>The narrowest an action's tile is, its name and hint beside its icon, wrapping where a language's words are
    /// longer, the tiles of a row as tall as its tallest.</summary>
    private const double ActionWidth = 200;

    /// <summary>One of the page's actions: its icon, its name, and in a few words what it opens.</summary>
    private static Button Action(string icon, string name, string hint)
    {
        PathIcon glyph = new() { Classes = { StyleClasses.WelcomeActionIcon } };
        glyph.Bind(PathIcon.DataProperty, glyph.GetResourceObservable(icon));
        Border chip = new() { Classes = { StyleClasses.WelcomeActionChip }, Child = glyph, VerticalAlignment = VerticalAlignment.Center };
        TextBlock label = new WrappingWords { Classes = { StyleClasses.WelcomeActionTitle }, Text = name };
        TextBlock what = new WrappingWords { Classes = { StyleClasses.WelcomeActionHint }, Text = hint };
        DockPanel.SetDock(chip, Dock.Left);
        return new Button
        {
            Classes = { StyleClasses.WelcomeAction },
            Content = new DockPanel { Children = { chip, new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { label, what } } } },
        };
    }

    /// <summary>A click on New Project.</summary>
    public event EventHandler? NewProjectRequested;

    /// <summary>A click on Open.</summary>
    public event EventHandler? OpenFolderRequested;

    /// <summary>A click on Open File, for a file to open in the editor.</summary>
    public event EventHandler? OpenFileRequested;

    /// <summary>A click on Clone Repository.</summary>
    public event EventHandler? CloneRequested;

    /// <summary>A recent folder to open, by Enter, a double-click or its menu.</summary>
    public event EventHandler<RecentRow>? Chosen;

    /// <summary>Remove Missing: all marked gone to take off the list.</summary>
    public event EventHandler? RemoveMissingRequested;

    /// <summary>One to take off the list, by its key or its menu.</summary>
    public event EventHandler<RecentRow>? RemoveRequested;

    /// <summary>A recent folder to show in the file manager.</summary>
    public event EventHandler<RecentRow>? RevealRequested;

    /// <summary>The New Project button, for a click on it.</summary>
    public Button NewProjectButton { get; }

    /// <summary>The Open button, for a click on it.</summary>
    public Button OpenFolderButton { get; }

    /// <summary>The Open File button, for a click on it.</summary>
    public Button OpenFileButton { get; }

    /// <summary>The Clone Repository button, for a click on it.</summary>
    public Button CloneButton { get; }

    /// <summary>One of the worktrees offered (<see cref="Offer"/>), by Enter or a double-click.</summary>
    public event EventHandler<WorktreeRow>? WorktreeChosen;

    /// <summary>What the screen says of the window's folder gone.</summary>
    public string? Left => left.IsVisible ? left.Text : null;

    /// <summary>The worktrees offered, in the order shown.</summary>
    public IReadOnlyList<WorktreeRow> Offered => worktrees.ItemsSource as IReadOnlyList<WorktreeRow> ?? [];

    /// <summary>Says that the window's folder is <paramref name="gone"/>, and offers the other worktrees of the repository it
    /// was in under <paramref name="heading"/>, the first chosen and given the keys the empty search had; none hides them.</summary>
    public void Offer(string? gone, string? heading, IReadOnlyList<WorktreeRow> rows)
    {
        left.Text = gone;
        left.IsVisible = gone is not null;
        offered.Text = heading;
        AutomationProperties.SetName(worktrees, heading);
        offered.IsVisible = worktrees.IsVisible = rows.Count > 0;
        worktrees.ItemsSource = rows;
        worktrees.SelectedIndex = rows.Count > 0 ? 0 : -1;
        if (rows.Count > 0 && search.IsKeyboardFocusWithin && string.IsNullOrEmpty(search.Text))
        {
            Dispatcher.UIThread.Post(() => (worktrees.ContainerFromIndex(0) ?? worktrees).Focus(), DispatcherPriority.Loaded);
        }
        ShowLeft();
    }

    /// <summary>Why the window left its folder is seen first: a list scrolls a short page to the row it chooses as the page
    /// comes or its rows do, which would leave that above the view.</summary>
    private void ShowLeft()
    {
        if (left.IsVisible && IsVisible)
        {
            Dispatcher.UIThread.Post(() => left.BringIntoView(), DispatcherPriority.Background);
        }
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsVisibleProperty)
        {
            ShowLeft();
        }
    }

    /// <summary>Where what it says of the folder gone stands from the top of the screen, for a test; null while it says nothing.</summary>
    internal double? LeftAt => left.IsVisible ? left.TranslatePoint(default, this)?.Y : null;

    /// <summary>Remove Missing beside the list's heading, there while any is marked.</summary>
    public Button RemoveMissingButton { get; }

    /// <summary>The words the page says above its actions: its title, then what it offers.</summary>
    public string Heading => $"{title.Text}\n{subtitle.Text}";

    public string Query
    {
        get => search.Text ?? string.Empty;
        set => search.Text = value;
    }

    /// <summary>The rows listed, after the search.</summary>
    public IReadOnlyList<RecentRow> Rows => list.ItemsSource as IReadOnlyList<RecentRow> ?? [];

    /// <summary>The row Enter opens.</summary>
    public RecentRow? Selected => list.SelectedItem as RecentRow;

    /// <summary>What the screen says of the last one opened, when it could not be.</summary>
    public string? Notice => notice.IsVisible ? notice.Text : null;

    /// <summary>A row's place in the list, for a click on it; null when it is not listed.</summary>
    public Control? RowControl(RecentRow row) => Rows.ToList().IndexOf(row) is var at and >= 0 ? list.ContainerFromIndex(at) : null;

    /// <summary>The recent ones, newest first: the one chosen stays chosen if it is still there, else the one now in its
    /// place.</summary>
    public void Show(IReadOnlyList<RecentRow> rows)
    {
        all = rows;
        RemoveMissingButton.IsVisible = rows.Any(row => row.Missing);
        Filter();
    }

    /// <summary>Says something of the one last opened (it is gone), or nothing.</summary>
    public void Say(string? text)
    {
        notice.Text = text;
        notice.IsVisible = text is not null;
    }

    /// <summary>The keys go to the search, as the screen opens.</summary>
    public void FocusSearch() => Dispatcher.UIThread.Post(() => search.Focus(), DispatcherPriority.Loaded);

    private void Filter()
    {
        RecentRow? was = Selected;
        int at = Math.Max(0, list.SelectedIndex);
        bool focused = list.IsKeyboardFocusWithin;
        string[] words = Query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        List<RecentRow> shown = [.. all.Where(row => words.All(w => Matches(row, w)))];
        list.ItemsSource = shown;
        int chosen = was is null ? -1 : shown.FindIndex(r => r.Path == was.Path);
        list.SelectedIndex = shown.Count == 0 ? -1 : chosen >= 0 ? chosen : Math.Min(at, shown.Count - 1);
        empty.Text = all.Count == 0 ? "No recent folders yet\nThe folders you open are listed here" : "Nothing matches";
        empty.IsVisible = shown.Count == 0;
        if (focused && list.SelectedIndex >= 0)
        {
            // The rows are made anew, so the focus goes back to the one chosen.
            Dispatcher.UIThread.Post(() => ListKeys.Hold(list), DispatcherPriority.Loaded);
        }
    }

    /// <summary>A word typed names a row by its name (CamelHumps too) or anywhere in its path.</summary>
    private static bool Matches(RecentRow row, string word) =>
        row.Name.Contains(word, StringComparison.OrdinalIgnoreCase) || row.Shown.Contains(word, StringComparison.OrdinalIgnoreCase)
        || FuzzyMatch.Score(word, row.Name) is not null;

    private void OpenChosen()
    {
        if (Selected is { } chosen)
        {
            Chosen?.Invoke(this, chosen);
        }
    }

    /// <summary>A recent folder's row, its kind at its end, Missing for one no longer on disk.</summary>
    private static Control Row() => Row<RecentRow>(row => (row.Name, row.Title, row.Shown, row.Kind, row.Missing));

    /// <summary>A worktree's row: what it has checked out over where it is, its main one or one another window shows said at
    /// its end.</summary>
    private static Control OfferedRow() => Row<WorktreeRow>(row => (row.Worktree.Name, row.Label, RecentRow.Home(row.Worktree.Folder),
        row.Elsewhere ? "Open in another window" : row.Worktree.IsMain ? "Main worktree" : "Worktree", false));

    /// <summary>A row of the page's lists: the badge of the initials of what it is called, its name over where it is, its
    /// kind, and Missing for one no longer on disk, its name and badge muted.</summary>
    private static Control Row<T>(Func<T, (string Called, string Name, string Where, string? Kind, bool Missing)> read)
        where T : class
    {
        Border badge = Tags.Initials(out TextBlock letters);
        TextBlock name = new() { Classes = { StyleClasses.WelcomeRowName }, TextTrimming = TextTrimming.CharacterEllipsis };
        TextBlock where = new() { Classes = { StyleClasses.Muted, StyleClasses.WelcomeRowPath }, TextTrimming = PathTrimming.LastNames };
        DockPanel line = new() { Classes = { StyleClasses.WelcomeRow } };
        DockPanel.SetDock(badge, Dock.Left);
        line.Children.Add(badge);
        TextBlock gone = ListRow.DetailText();
        gone.Text = "Missing";
        DockPanel.SetDock(gone, Dock.Right);
        gone.Bind(TextBlock.ForegroundProperty, gone.GetResourceObservable(TokenKeys.Warning));
        line.Children.Add(gone);
        Border kind = Tags.Of(null, TokenKeys.Text, TokenKeys.Hover);
        kind.Margin = new Thickness(Gaps.Wide, 0, Gaps.Tight, 0);
        DockPanel.SetDock(kind, Dock.Right);
        line.Children.Add(kind);
        line.Children.Add(new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = Gaps.Hair, Children = { name, where } });
        return line.Showing<T>(shown =>
        {
            (string called, string said, string at, string? sort, bool missing) = read(shown);
            letters.Text = Initials(called);
            badge.Classes.Set(StyleClasses.Missing, missing);
            name.Text = said;
            name.Classes.Set(StyleClasses.Muted, missing);
            where.Text = at;
            gone.IsVisible = missing;
            kind.IsVisible = sort is not null;
            Tags.WordsOf(kind).Text = sort;
        });
    }

    /// <summary>The badge's two letters, as Passenger's project badge has them: the first two words' initials, or a lone
    /// word's first two letters.</summary>
    public static string Initials(string name)
    {
        string[] words = name.Split([' ', '-', '_', '.'], StringSplitOptions.RemoveEmptyEntries);
        string letters = words.Length switch
        {
            0 => "?",
            1 => words[0][..Math.Min(2, words[0].Length)],
            _ => $"{words[0][0]}{words[1][0]}",
        };
        return letters.ToUpperInvariant();
    }
}
