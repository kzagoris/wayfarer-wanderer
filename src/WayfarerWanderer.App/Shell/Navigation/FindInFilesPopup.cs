// From Passenger 873631443 src/Passenger.App/Navigation/FindInFilesPopup.cs, MIT (notices/Passenger/LICENSE), without
// the Find window's button and key (Wayfarer's Find tool window takes its results instead), the projects' labels
// (its scope is a module) and the replace boxes shared with the editor's find bar.
using Avalonia;
using Avalonia.Automation;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Passenger.Core;
using Passenger.Editor;
using Passenger.Text;
using WayfarerWanderer.App.Shell.Languages;
using WayfarerWanderer.App.Shell.ToolWindows;

namespace WayfarerWanderer.App.Shell.Navigation;

/// <summary>What Find in Files' scope offers and where it starts: the scope kept (or asked for from the Project tool
/// window), the project's modules, the directories and file masks used lately, the latest first, and the named scopes;
/// a directory inside the open folder is shown from it (<paramref name="Folder"/>).</summary>
public sealed record FindChoices(SearchScope Start, IReadOnlyList<SearchModule> Modules, IReadOnlyList<string> Directories,
    IReadOnlyList<string> Scopes, IReadOnlyList<string> Masks, string? Folder);

/// <summary>Find in Files (and Replace in Files): the query with Match case, Words and Regex (Alt+C, Alt+O, Alt+X), the
/// scope (Project, Module, Directory with Recursively, or a named Scope: Alt+P, Alt+M, Alt+D, Alt+S, Alt+Y) and the file
/// mask (Alt+K), the lines with matches as they are found, each once with its file and line and every match on it bold,
/// the chosen one's file previewed below; Enter or a double-click goes to its first match, Escape closes. In Replace mode
/// a replacement and Replace All.</summary>
public sealed class FindInFilesPopup : UserControl, IAnswers<SearchMatch?>
{
    private static readonly TimeSpan Pause = TimeSpan.FromMilliseconds(250);

    /// <summary>The scopes, with the letter of each one's Alt key.</summary>
    private static readonly (SearchScopeKind Kind, string Name, Key Key)[] Kinds =
    [
        (SearchScopeKind.Project, "Project", Key.P),
        (SearchScopeKind.Module, "Module", Key.M),
        (SearchScopeKind.Directory, "Directory", Key.D),
        (SearchScopeKind.Scope, "Scope", Key.S),
    ];

    /// <summary>The key that turns the file mask on and off, its field taking the keys as it turns on.</summary>
    private static readonly Keystroke MaskKey = new(Key.K, KeyModifiers.Alt);

    private readonly Func<SearchQuery, SearchScope, Action<IReadOnlyList<SearchMatch>>, CancellationToken, Task<FilesFound>> search;
    private readonly Func<string, TextSnapshot?> textOf;
    private readonly TextBox query;
    private readonly TextBox? replacement;
    private readonly ToggleButton matchCase;
    private readonly ToggleButton words;
    private readonly ToggleButton regex;
    private readonly Segments<SearchScopeKind> kinds = new() { Margin = new Thickness(0, 0, Gaps.Normal, 0) };
    private readonly Dictionary<SearchScopeKind, Control> details = [];
    private readonly IReadOnlyList<SearchModule> modules;
    private readonly ComboBox moduleBox;
    /// <summary>The open folder, from which a directory inside it is shown and a directory typed is read.</summary>
    private readonly string? folder;

    /// <summary>The Directory scope's directory, one inside the open folder shown from it (<see cref="Shown"/>), so a deep
    /// one's own name stands in sight.</summary>
    private readonly ComboBox directoryBox;
    private readonly ToggleButton recursive;
    private readonly ComboBox scopeBox;
    private readonly CheckBox maskOn;
    private readonly ComboBox maskBox;
    private readonly ListBox results;
    private readonly TextBlock status;
    private readonly CodeEditor preview;
    private readonly Debounce typing;
    private SearchScopeKind kind;
    private CancellationTokenSource? asking;
    private FilesFound found = FilesFound.None;
    private AvaloniaList<SearchLine> lines = [];
    private readonly Debounce counting;
    private long countedAt;

    /// <summary>The query and scope the matches shown were found for.</summary>
    private (SearchQuery Query, SearchScope Scope)? shownFor;

    private Task? searching;

    /// <param name="opensOn">What is looked for as it opens, searched for at once where it is anything.</param>
    /// <param name="ligatures">Settings' Enable ligatures, which the matched lines and the preview follow.</param>
    public FindInFilesPopup(Func<SearchQuery, SearchScope, Action<IReadOnlyList<SearchMatch>>, CancellationToken, Task<FilesFound>> search, Func<string, TextSnapshot?> textOf,
        bool replace, SearchQuery opensOn, FindChoices choices, bool ligatures)
    {
        this.search = search;
        this.textOf = textOf;
        modules = choices.Modules;
        Width = PopupFrame.Widest;
        query = SearchBox.InPopup(replace ? "Replace in Files" : "Find in Files", "Text to find");
        query.Text = opensOn.Text;
        matchCase = OptionToggles.Of(OptionToggles.MatchCase);
        words = OptionToggles.Of(OptionToggles.Words);
        regex = OptionToggles.Of(OptionToggles.Regex);
        (matchCase.IsChecked, words.IsChecked, regex.IsChecked) = (opensOn.MatchCase, opensOn.WholeWords, opensOn.Regex);
        DockPanel find = new() { Margin = new Thickness(Gaps.Wide, 0, Gaps.Wide, Gaps.Small) };
        StackPanel toggles = new() { Orientation = Orientation.Horizontal, Spacing = Gaps.Hair, Margin = new Thickness(Gaps.Small, 0, 0, 0), Children = { matchCase, words, regex } };
        DockPanel.SetDock(toggles, Dock.Right);
        find.Children.Add(toggles);
        find.Children.Add(query);

        maskOn = PopupFrame.Option("File mask:", choices.Start.Mask is not null, takesKeys: true);
        ToolTip.SetTip(maskOn, ActionTips.Named("File mask", KeyWords.Of(MaskKey)));
        maskBox = Field(choices.Masks.Count > 0 ? choices.Masks : ["*.java", "*.kt"], editable: true);
        maskBox.Width = 150;
        maskBox.Text = choices.Start.Mask ?? choices.Masks.FirstOrDefault() ?? "*.java";
        maskBox.IsEnabled = maskOn.IsChecked == true;
        StackPanel mask = new() { Orientation = Orientation.Horizontal, Spacing = Gaps.Small, Children = { maskOn, maskBox } };
        DockPanel header = new() { Margin = new Thickness(Gaps.Wide, Gaps.Normal, Gaps.Wide, Gaps.Small) };
        DockPanel.SetDock(mask, Dock.Right);
        header.Children.Add(mask);
        header.Children.Add(new TextBlock { Classes = { StyleClasses.PaneTitle }, Text = replace ? "Replace in Files" : "Find in Files", VerticalAlignment = VerticalAlignment.Center });
        StackPanel top = new() { Children = { header, find } };
        if (replace)
        {
            replacement = SearchBox.InPopup("Replacement", "Replacement");
            Button all = new() { Content = "Replace All", Classes = { StyleClasses.Primary }, Margin = new Thickness(Gaps.Small, 0, 0, 0) };
            all.Click += (_, _) => RequestReplace();
            DockPanel row = new() { Margin = new Thickness(Gaps.Wide, 0, Gaps.Wide, Gaps.Small) };
            DockPanel.SetDock(all, Dock.Right);
            row.Children.Add(all);
            row.Children.Add(replacement);
            top.Children.Add(row);
        }

        moduleBox = Field(choices.Modules, editable: false);
        moduleBox.SelectedItem = choices.Modules.FirstOrDefault(m => m.Folder == choices.Start.Module) ?? choices.Modules.FirstOrDefault();
        folder = choices.Folder;
        directoryBox = Field(choices.Directories.Select(Shown).ToList(), editable: true);
        directoryBox.Text = choices.Start.Directory is { } start ? Shown(start) : string.Empty;
        recursive = OptionToggles.Of(OptionToggles.Recursively);
        recursive.IsChecked = choices.Start.Recursive;
        Button browse = ToolButtons.Of(IconKeys.FolderOpen, "Choose a directory", () => IdeErrors.Observe(BrowseAsync()));
        browse.Margin = new Thickness(Gaps.Tight, 0, Gaps.Hair, 0);
        DockPanel directory = new() { Children = { recursive, browse, directoryBox } };
        DockPanel.SetDock(recursive, Dock.Right);
        DockPanel.SetDock(browse, Dock.Right);
        scopeBox = Field(choices.Scopes, editable: false);
        scopeBox.SelectedItem = choices.Scopes.FirstOrDefault(s => s == choices.Start.Named) ?? choices.Scopes.FirstOrDefault();
        details[SearchScopeKind.Project] = new Panel();
        details[SearchScopeKind.Module] = moduleBox;
        details[SearchScopeKind.Directory] = directory;
        details[SearchScopeKind.Scope] = scopeBox;
        foreach ((SearchScopeKind each, string name, Key key) in Kinds)
        {
            ToolTip.SetTip(kinds.Add(each, name), ActionTips.Named(name, KeyWords.Of(key, KeyModifiers.Alt)));
        }
        kinds.Chosen += (_, each) => ScopeKind = each;
        Panel shown = new();
        foreach (Control detail in details.Values)
        {
            shown.Children.Add(detail);
        }
        DockPanel scope = new() { Margin = new Thickness(Gaps.Wide, 0, Gaps.Wide, Gaps.Small), Children = { kinds, shown } };
        DockPanel.SetDock(kinds, Dock.Left);
        top.Children.Add(scope);
        Show(choices.Start.Kind);

        status = new TextBlock { Classes = { StyleClasses.Muted, StyleClasses.Caption }, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(Gaps.Wide, 0, Gaps.Wide, Gaps.Small) };
        top.Children.Add(status);
        results = new ListBox
        {
            Classes = { StyleClasses.Tree },
            Height = ResultsHeight,
        };
        ReusedRows.Use(results, () => Row(ligatures));
        results.SelectionChanged += (_, _) => ShowPreview();
        ListKeys.Act(results, new ListActs { Open = Choose });
        ListMenus.Attach(results, () => results.SelectedItem is not SearchLine chosen ? [] :
        [
            ListMenus.Open("Go to", Choose),
            ListMenus.Item("Copy Path", () => IdeErrors.Observe(ListMenus.CopyAsync(this, chosen.Path))),
            ListMenus.Item("Copy Line", () => IdeErrors.Observe(ListMenus.CopyAsync(this, chosen.LineText.Trim()))),
        ]);
        preview = new CodeEditor { IsReadOnly = true, ReadOnlyWhy = Refusals.PreviewReadOnly, ShowErrorStripe = false, Height = PreviewHeight, Focusable = false, Ligatures = ligatures };
        // Clear of the frame's rounded foot, which the editor's square corners would cover.
        Border previewFrame = new() { BorderThickness = Hairlines.Above, Padding = new Thickness(0, 0, 0, Gaps.Normal), Child = preview };
        previewFrame.Bind(Border.BorderBrushProperty, previewFrame.GetResourceObservable(TokenKeys.Divider));
        Content = new Border
        {
            Classes = { StyleClasses.Popup },
            Child = new StackPanel { Children = { top, results, previewFrame } },
        };
        typing = new Debounce(Pause, () => searching = Refresh());
        counting = new Debounce(Pause, () =>
        {
            ShowCount();
            return Task.CompletedTask;
        });
        query.TextChanged += (_, _) => Retype();
        foreach (ToggleButton option in new[] { matchCase, words, regex })
        {
            option.IsCheckedChanged += (_, _) => Retype();
        }
        recursive.IsCheckedChanged += (_, _) => Rescope();
        maskOn.IsCheckedChanged += (_, _) =>
        {
            maskBox.IsEnabled = maskOn.IsChecked == true;
            Rescope();
        };
        moduleBox.SelectionChanged += (_, _) => Rescope();
        scopeBox.SelectionChanged += (_, _) => Rescope();
        directoryBox.PropertyChanged += (_, e) => Retyped(e, ComboBox.TextProperty);
        maskBox.PropertyChanged += (_, e) => Retyped(e, ComboBox.TextProperty);
        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
        Dispatcher.UIThread.Post(() =>
        {
            query.Focus();
            query.SelectAll();
        }, DispatcherPriority.Loaded);
        if (query.Text is { Length: > 0 })
        {
            searching = Refresh();
        }
    }

    /// <summary>A match to go to, or null when dismissed.</summary>
    public event EventHandler<SearchMatch?>? Done;

    /// <summary>The matches the search shown found.</summary>
    public FilesFound Found => found;

    /// <summary>Replace All pressed: the query, its replacement, and the files it matched in.</summary>
    public event EventHandler<(SearchQuery Query, string Replacement, FilesFound Found)>? ReplaceRequested;

    /// <summary>The scope or the mask changed, for the window to keep.</summary>
    public event EventHandler<SearchScope>? ScopeChanged;

    public IReadOnlyList<SearchMatch> Matches => found.Matches;

    /// <summary>The rows: the lines the matches are on, each once.</summary>
    public IReadOnlyList<SearchLine> Lines => lines;

    /// <summary>The line chosen, which Enter goes to and the preview shows.</summary>
    public SearchLine? Selected
    {
        get => results.SelectedItem as SearchLine;
        set => results.SelectedItem = value;
    }

    public string Status => status.Text ?? string.Empty;

    /// <summary>The query's box, which has the keys as the popup opens.</summary>
    public TextBox QueryBox => query;

    public SearchQuery Query => new(query.Text ?? string.Empty, matchCase.IsChecked == true, words.IsChecked == true, regex.IsChecked == true);

    /// <summary>Where the popup looks as it stands: the scope chosen, what each scope names, and the mask while it is on.</summary>
    public SearchScope Scope => new(kind, (moduleBox.SelectedItem as SearchModule)?.Folder, Directory, recursive.IsChecked == true,
        scopeBox.SelectedItem as string, maskOn.IsChecked == true ? maskBox.Text ?? string.Empty : null);

    /// <summary>The scope chosen, as its tab (or its Alt key) chooses it.</summary>
    public SearchScopeKind ScopeKind
    {
        get => kind;
        set
        {
            bool changed = value != kind;
            Show(value);
            if (changed)
            {
                Rescope();
            }
        }
    }

    /// <summary>The module the Module scope searches, by its folder.</summary>
    public string? Module
    {
        get => (moduleBox.SelectedItem as SearchModule)?.Folder;
        set => moduleBox.SelectedItem = modules.FirstOrDefault(m => m.Folder == value);
    }

    /// <summary>The directory the Directory scope searches, whole: one typed from the open folder is read from it.</summary>
    public string? Directory
    {
        get => directoryBox.Text?.Trim() is { Length: > 0 } typed && folder is not null && !System.IO.Path.IsPathRooted(typed)
            ? System.IO.Path.Combine(folder, typed) : directoryBox.Text?.Trim();
        set => directoryBox.Text = value is null ? null : Shown(value);
    }

    /// <summary>A directory as the Directory box shows it: from the open folder where it lies inside it, else whole.</summary>
    private string Shown(string directory) =>
        folder is not null && PathNames.IsUnder(directory, folder) ? PathNames.Shown(directory, folder) : directory;

    /// <summary>Whether the Directory scope searches the directory's subdirectories too.</summary>
    public bool Recursive
    {
        get => recursive.IsChecked == true;
        set => recursive.IsChecked = value;
    }

    /// <summary>The named scope the Scope scope searches.</summary>
    public string? NamedScope
    {
        get => scopeBox.SelectedItem as string;
        set => scopeBox.SelectedItem = value;
    }

    /// <summary>The file mask while it is on, else null; set to null turns it off.</summary>
    public string? FileMask
    {
        get => maskOn.IsChecked == true ? maskBox.Text ?? string.Empty : null;
        set
        {
            if (value is not null)
            {
                maskBox.Text = value;
            }
            maskOn.IsChecked = value is not null;
        }
    }

    public string Text
    {
        get => query.Text ?? string.Empty;
        set => query.Text = value;
    }

    public string Replacement
    {
        get => replacement?.Text ?? string.Empty;
        set
        {
            if (replacement is not null)
            {
                replacement.Text = value;
            }
        }
    }

    public bool MatchCase
    {
        get => matchCase.IsChecked == true;
        set => matchCase.IsChecked = value;
    }

    public bool Words
    {
        get => words.IsChecked == true;
        set => words.IsChecked = value;
    }

    public bool Regex
    {
        get => regex.IsChecked == true;
        set => regex.IsChecked = value;
    }

    /// <summary>Searches now, as a pause in typing does.</summary>
    public Task SearchAsync()
    {
        typing.Stop();
        searching = Refresh();
        return searching;
    }

    /// <summary>The search under way, if any.</summary>
    public Task Searching => searching ?? Task.CompletedTask;

    /// <summary>Replace All, on the matches of the query and scope as they stand: those shown may be the last search's for
    /// a moment (a key or the scope changed within the pause before the next), so they are searched again first.</summary>
    public void RequestReplace() => IdeErrors.Observe(ReplaceAsync());

    private async Task ReplaceAsync()
    {
        if (shownFor != (Query, Scope))
        {
            await SearchAsync();
        }
        if (found.Matches.Count > 0 && shownFor == (Query, Scope))
        {
            ReplaceRequested?.Invoke(this, (Query, Replacement, found));
        }
    }

    /// <summary>Takes the line chosen, as Enter does.</summary>
    public void Choose()
    {
        if (results.SelectedItem is SearchLine line)
        {
            Done?.Invoke(this, line.First);
        }
    }

    /// <summary>Gives the popup up, as Escape does.</summary>
    public void GiveUp() => Done?.Invoke(this, null);

    /// <summary>The results' height and the preview's with room for them.</summary>
    private const double ResultsHeight = ListRow.Height * 10;

    private const double PreviewHeight = 180;

    /// <summary>The least each gives way to: three results and three lines of the one chosen.</summary>
    private const double LeastResults = ListRow.Height * 3;

    private const double LeastPreview = 60;

    /// <summary>Short of the room its parts take (a short window), the results and the preview give way together, each down
    /// to its least, so the popup stays whole above the window's foot.</summary>
    protected override Size MeasureOverride(Size availableSize)
    {
        Size laid = base.MeasureOverride(availableSize.WithHeight(double.PositiveInfinity));
        double whole = laid.Height + (ResultsHeight - results.Height) + (PreviewHeight - preview.Height);
        double give = Math.Clamp((whole - availableSize.Height) / (ResultsHeight - LeastResults + PreviewHeight - LeastPreview), 0, 1);
        double resultsHeight = Math.Round(ResultsHeight - (give * (ResultsHeight - LeastResults)));
        double previewHeight = Math.Round(PreviewHeight - (give * (PreviewHeight - LeastPreview)));
        if (resultsHeight != results.Height || previewHeight != preview.Height)
        {
            (results.Height, preview.Height) = (resultsHeight, previewHeight);
        }
        return base.MeasureOverride(availableSize);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        typing.Stop();
        counting.Stop();
        asking?.Cancel();
        (preview.Highlighter as IDisposable)?.Dispose();
    }

    /// <summary>A change to what is asked: the older query's matches go at once, so none is replaced for what is no longer
    /// asked, and a query that finds nothing says why now rather than that it searches.</summary>
    private void Retype()
    {
        asking?.Cancel();
        SearchQuery asked = Query;
        Show(FilesFound.None, asked.Text.Length == 0 ? string.Empty : FileSearch.Problem(asked) ?? Scope.Problem() ?? "Searching…", null);
        typing.Restart();
    }

    private void Retyped(AvaloniaPropertyChangedEventArgs change, AvaloniaProperty text)
    {
        if (change.Property == text)
        {
            Rescope();
        }
    }

    private void Rescope()
    {
        ScopeChanged?.Invoke(this, Scope);
        Retype();
    }

    /// <summary>Shows a scope's tab chosen and its own fields: the module, the directory, the named scope.</summary>
    private void Show(SearchScopeKind shown)
    {
        kind = shown;
        kinds.Choice = shown;
        foreach ((SearchScopeKind each, Control detail) in details)
        {
            detail.IsVisible = each == shown;
        }
    }

    private async Task BrowseAsync()
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage)
        {
            return;
        }
        IReadOnlyList<IStorageFolder> picked = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Directory",
            SuggestedStartLocation = System.IO.Directory.Exists(Directory) ? await storage.TryGetFolderFromPathAsync(Directory!) : null,
        });
        if (picked.Count == 1 && picked[0].TryGetLocalPath() is { } path)
        {
            Directory = path;
        }
    }

    private async Task Refresh()
    {
        asking?.Cancel();
        CancellationTokenSource cancel = asking = new();
        SearchQuery asked = Query;
        SearchScope where = Scope;
        if (asked.Text.Length == 0)
        {
            Show(FilesFound.None, string.Empty, (asked, where));
            return;
        }
        if ((FileSearch.Problem(asked) ?? where.Problem()) is { } problem)
        {
            Show(FilesFound.None, problem, (asked, where));
            return;
        }
        Show(FilesFound.None, "Searching…", null);
        try
        {
            Arrivals arrivals = new(this, cancel);
            FilesFound searched = await search(asked, where, arrivals.Came, cancel.Token);
            if (cancel.IsCancellationRequested)
            {
                return;
            }
            Show(searched, searched.Said(System.IO.Path.GetFileName), (asked, where));
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>The matches a search under way has found so far, the rows for their lines added in their order beneath
    /// those shown, the first chosen as it comes; nothing once another search began or this one's end is shown.</summary>
    private void TakeIn(Arrivals arrivals)
    {
        List<SearchMatch> come = arrivals.Take();
        if (arrivals.Search != asking || arrivals.Search.IsCancellationRequested || shownFor is not null || come.Count == 0)
        {
            return;
        }
        Add(SearchLine.Of(come));
        if (counting.IsWaiting)
        {
            return;
        }
        if (countedAt == 0 || System.Diagnostics.Stopwatch.GetElapsedTime(countedAt) >= Pause)
        {
            ShowCount();
        }
        else
        {
            counting.Restart();
        }
    }

    /// <summary>While a search goes on, how many matches in how many files it has listed, said as its end says them, a few
    /// times a second at most; nothing once its end is shown.</summary>
    private void ShowCount()
    {
        if (shownFor is not null || lines.Count == 0 || asking is not { IsCancellationRequested: false })
        {
            return;
        }
        countedAt = System.Diagnostics.Stopwatch.GetTimestamp();
        int matches = lines.Sum(line => line.Matches.Count);
        int files = lines.Select(line => line.Path).Distinct(PathNames.Comparer).Count();
        status.Text = $"Searching… {Plural.Of(matches, "match", "matches")} in {Plural.Of(files, "file")}";
    }

    private void Show(FilesFound shown, string said, (SearchQuery Query, SearchScope Scope)? of)
    {
        counting.Stop();
        countedAt = 0;
        found = shown;
        shownFor = of;
        if (of is null || shown.Matches.Count == 0)
        {
            lines = [];
            results.ItemsSource = lines;
            ShowPreview();
        }
        else
        {
            // Progress is a prefix of whole files. Keep the chosen row and append any final batch
            // that the dispatcher has not picked up yet.
            Add(SearchLine.Of(shown.Matches).Skip(lines.Count));
        }
        status.Text = said;
    }

    private void Add(IEnumerable<SearchLine> more)
    {
        bool first = lines.Count == 0;
        lines.AddRange(more);
        if (first && lines.Count > 0)
        {
            results.SelectedIndex = 0;
        }
    }

    /// <summary>The matches a search under way tells of, on its workers' threads in turn, which the window takes in a
    /// batch at a time as it gets to them.</summary>
    private sealed class Arrivals(FindInFilesPopup popup, CancellationTokenSource search)
    {
        private readonly Lock gate = new();
        private List<SearchMatch> come = [];
        private bool posted;

        public CancellationTokenSource Search => search;

        public void Came(IReadOnlyList<SearchMatch> matches)
        {
            lock (gate)
            {
                come.AddRange(matches);
                if (posted)
                {
                    return;
                }
                posted = true;
            }
            Dispatcher.UIThread.Post(() => popup.TakeIn(this));
        }

        public List<SearchMatch> Take()
        {
            lock (gate)
            {
                List<SearchMatch> taken = come;
                come = [];
                posted = false;
                return taken;
            }
        }
    }

    /// <summary>The code under the rows: the chosen match's file, scrolled to it.</summary>
    public CodeEditor Preview => preview;

    private void ShowPreview()
    {
        (preview.Highlighter as IDisposable)?.Dispose();
        preview.Highlighter = null;
        if (results.SelectedItem is not SearchLine line || textOf(line.Path) is not { } text)
        {
            preview.Show(new TextDocument(), SelectionSet.Single(0), default);
            return;
        }
        TextDocument shown = new(text.ToString());
        preview.Show(shown, SelectionSet.Single(0), default);
        preview.Highlighter = Highlighters.ForPath(line.Path, shown);
        preview.SetGuideSource(Languages.Language.ForPath(line.Path).Blocks, null);
        if (line.Line < shown.Snapshot.LineCount)
        {
            int start = shown.Snapshot.GetLineStart(line.Line);
            preview.SetHighlights([.. line.Matches.Select(m => new TextRange(start + m.Column, m.Length))], 0);
            preview.GoTo(new TextRange(start + line.First.Column, line.First.Length));
        }
    }

    private void OnKey(object? sender, KeyEventArgs e)
    {
        if (OptionToggles.Hear(e, (OptionToggles.MatchCase, matchCase), (OptionToggles.Words, words), (OptionToggles.Regex, regex), (OptionToggles.Recursively, recursive)))
        {
            return;
        }
        if (e.KeyModifiers == KeyModifiers.Alt && Kinds.FirstOrDefault(k => k.Key == e.Key) is { Name: not null } chosen)
        {
            ScopeKind = chosen.Kind;
            e.Handled = true;
            return;
        }
        if (Keystroke.From(e) == MaskKey)
        {
            maskOn.IsChecked = maskOn.IsChecked != true;
            if (maskOn.IsChecked == true)
            {
                maskBox.Focus();
            }
            e.Handled = true;
            return;
        }
        switch (e.Key)
        {
            case Key.Escape:
                GiveUp();
                e.Handled = true;
                break;
            case Key.Enter when replacement?.IsFocused != true && !InField():
                Choose();
                e.Handled = true;
                break;
            case Key.Up or Key.Down or Key.PageUp or Key.PageDown when !InField() && ListKeys.Move(results, e):
                e.Handled = true;
                break;
        }
    }

    /// <summary>Whether the keys are in a scope's or the mask's field, whose own Enter and arrows choose in its list.</summary>
    private bool InField() => new[] { moduleBox, directoryBox, scopeBox, maskBox }.Any(f => f.IsKeyboardFocusWithin);

    /// <summary>A compact drop-down field of the popup's scope and mask, typed into when editable.</summary>
    private static ComboBox Field(System.Collections.IEnumerable items, bool editable) => new ToolDropDown
    {
        ItemsSource = items,
        IsEditable = editable,
        HorizontalAlignment = HorizontalAlignment.Stretch,
    };

    /// <summary>A line's row for whichever line the list hands its container: its code around its first match, every match
    /// on it in bold (<see cref="MarkedCode"/>), and where it is.</summary>
    private static Control Row(bool ligatures)
    {
        MarkedCode code = new(ligatures);
        // Where the line is stays whole, its code giving way.
        TextBlock where = ListRow.DetailText();
        ShrinkingRow.SetKeepsWidth(where, true);
        ShrinkingRow row = new() { Height = ListRow.Height, Margin = ListRow.Inset, Children = { code.Words, where } };
        return row.Showing<SearchLine>(line =>
        {
            code.Show(line.LineText, line.Places);
            where.Text = FilePlace.Of(line.Path, line.Line);
            ToolTip.SetTip(row, line.Path);
        });
    }
}
