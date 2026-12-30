// From Passenger 8a1df7e4 src/Passenger.App/MainWindow.Breadcrumbs.cs, MIT (notices/Passenger/LICENSE): the outline asked of
// the JVM language servers, and asked even where the navigation bar names the caret's place, since the bar is given it
// from here; its pause is its own (Wayfarer has no TypingPauses).
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Layout;
using Passenger.Core;
using Passenger.Editor;
using Passenger.Text;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Navigation;

namespace WayfarerWanderer.App;

/// <summary>The status bar's path: the shown file's last folders and its name, then, where the navigation bar over the
/// editor does not name them (<see cref="Shell.Editors.NavigationBar.NamesOutline"/>), the type and member the caret is
/// in, from the language server's outline (asked again as editing pauses, and never starting a server of its own accord),
/// which the bar is given too; a click on a member goes to it, on the file or a folder shows it in the Project window.</summary>
public sealed partial class EditorWindow
{
    private readonly PathCrumbs breadcrumbs = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Avalonia.Thickness(0, 0, 18, 0) };
    private readonly Dictionary<TextDocument, (int Version, IReadOnlyList<SymbolRow> Rows)> cachedOutlines = [];
    private IReadOnlyList<SymbolRow> outline = [];
    private string? outlined;
    private Debounce? outlineAgain;
    private int outlining;
    private TextDocument? followedText;

    /// <summary>What the path shows, so a caret that moves within the same member leaves its buttons as they are.</summary>
    private readonly List<Crumb> shownCrumbs = [];

    /// <summary>The path's buttons and the marks between them, made as the longest path shown needs them; those past the path
    /// shown are hidden.</summary>
    private readonly List<(TextBlock Between, Button Crumb)> crumbButtons = [];

    /// <summary>The path shown, part by part.</summary>
    public IReadOnlyList<string> Breadcrumbs => [.. shownCrumbs.Select(c => c.Target is null ? c.Text : Shell.Editors.NavigationBar.NameOf(c.Text))];

    /// <summary>How long editing pauses before the outline is asked for again.</summary>
    private static readonly TimeSpan OutlinePause = TimeSpan.FromMilliseconds(400);

    private void AddBreadcrumbs()
    {
        breadcrumbHost.Children.Add(breadcrumbs);
        outlineAgain = new Debounce(OutlinePause, OutlineAsync);
    }

    /// <summary>Another file shown, or none: its own parts at once, its cached outline immediately if known, else asked at once.</summary>
    private void BreadcrumbsFollowFile()
    {
        TextDocument? text = Editor.IsVisible && SourcePath is not null ? Editor.Document : null;
        string? path = text is null ? null : SourcePath;
        bool switched = !ReferenceEquals(text, followedText);
        if (switched)
        {
            if (followedText is not null)
            {
                followedText.Changed -= OnFollowedTextChanged;
            }
            followedText = text;
            if (text is not null)
            {
                text.Changed += OnFollowedTextChanged;
            }
            outlineAgain?.Stop();
            outline = [];
            outlined = null;
        }
        NavigationFollowsFile(splits.Active);
        if (switched && text is not null && path is not null)
        {
            if (IsFxml(path))
            {
                ShowFxmlOutline(path);
            }
            else if (cachedOutlines.TryGetValue(text, out (int Version, IReadOnlyList<SymbolRow> Rows) cached))
            {
                outline = cached.Rows;
                outlined = path;
                if (cached.Version != text.Version && RunningServerFor(path) is not null)
                {
                    IdeErrors.Observe(OutlineAsync());
                }
            }
            else if (RunningServerFor(path) is not null)
            {
                IdeErrors.Observe(OutlineAsync());
            }
        }
        ShowBreadcrumbs();
    }

    /// <summary>A group's navigation bar follows the file its editor shows, with the outline known for it where the bar has
    /// none yet.</summary>
    private void NavigationFollowsFile(Shell.Editors.EditorGroup group)
    {
        string? path = group.Editor.IsVisible ? PathIn(group) : null;
        group.NavigationBar.Show(path, path is not null && WillOutline(path));
        if (path is not null && !group.NavigationBar.HasOutline && KnownOutline(path, group.Editor.Document) is { } rows)
        {
            group.NavigationBar.ShowOutline(path, rows);
        }
    }

    /// <summary>A file's outline given to the bar of every split showing it.</summary>
    private void ShowOutlineOf(string path, IReadOnlyList<SymbolRow> rows)
    {
        foreach (Shell.Editors.EditorGroup group in splits.Groups)
        {
            group.NavigationBar.ShowOutline(path, rows);
        }
    }

    private void ForgetOutline(TextDocument document) => cachedOutlines.Remove(document);

    /// <summary>Whether a file will have an outline for the navigation bar: a .fxml file's is read from its text, a Java or
    /// Kotlin file's asked of its server in a folder trusted (or a session given), once the server is up.</summary>
    private bool WillOutline(string path) =>
        IsFxml(path) || Language(path) is not null
            && (languageSessionInjected || Session is { IsTrusted: true } session && PathNames.IsUnder(path, session.Root));

    /// <summary>The outline known for a file's text: a .fxml file's read from it, else the one
    /// its server last gave; null where none is known yet.</summary>
    private IReadOnlyList<SymbolRow>? KnownOutline(string path, TextDocument text) =>
        IsFxml(path) ? FxmlOutline(path, text.Snapshot)
            : cachedOutlines.TryGetValue(text, out (int Version, IReadOnlyList<SymbolRow> Rows) cached) ? cached.Rows : null;

    /// <summary>A .fxml file's outline, read from its text (no server reads FXML): its objects for the bar and the path.</summary>
    private void ShowFxmlOutline(string path)
    {
        if (!Editor.IsVisible || SourcePath != path)
        {
            return;
        }
        outline = FxmlOutline(path, Editor.Document.Snapshot);
        outlined = path;
        ShowOutlineOf(path, outline);
        ShowBreadcrumbs();
        foreach (Shell.Editors.EditorGroup group in splits.Groups.Where(g => FileIn(g)?.Path == path))
        {
            ShowFxmlController(group);
        }
    }

    private void ClearOutlines() => cachedOutlines.Clear();

    private void OnFollowedTextChanged(object? sender, DocumentChangedEventArgs e) => OutlineLater();

    /// <summary>The running server of a file's language, or null: the path asks only a server already up.</summary>
    private Jvm.JvmLanguageClient? RunningServerFor(string path) =>
        Language(path) is { } language && LanguageSession.Running(language) is { } client
            && (languageSessionInjected || Session is { IsTrusted: true } session && PathNames.IsUnder(path, session.Root))
            ? client : null;

    /// <summary>Asks for the outline once editing pauses, for a file a running server has.</summary>
    private void OutlineLater()
    {
        if (SourcePath is { } path && (RunningServerFor(path) is not null || IsFxml(path)))
        {
            outlineAgain?.Restart();
        }
    }

    /// <summary>Asks for the outline again as a server comes up or says it is ready while the path has none for the file
    /// shown: asked before, it found none.</summary>
    private void OutlineWhenUnseen()
    {
        if (SourcePath is { } path && outlined != path && RunningServerFor(path) is not null)
        {
            IdeErrors.Observe(OutlineAsync());
        }
    }

    private async Task OutlineAsync()
    {
        int asked = ++outlining;
        if (SourcePath is { } fxml && IsFxml(fxml))
        {
            ShowFxmlOutline(fxml);
            return;
        }
        if (SourcePath is not { } path || RunningServerFor(path) is null)
        {
            return;
        }
        TextDocument? document = Editor.IsVisible ? Editor.Document : null;
        int version = document?.Version ?? 0;
        long generation = signpostGeneration;
        try
        {
            Jvm.JvmLanguageClient client = await LanguageClientAsync(path, semanticLifetime.Token);
            JsonElement answer = await client.RequestAsync("textDocument/documentSymbol", new { textDocument = new { uri = new Uri(path).AbsoluteUri } }, semanticLifetime.Token);
            IReadOnlyList<SymbolRow> symbols = DocumentSymbols(answer, path);
            if (document is not null)
            {
                // One asked for before the server was ready may be empty: kept, no signposts would show until the next edit.
                if (generation == signpostGeneration)
                {
                    cachedOutlines[document] = (version, symbols);
                }
                // Another split is worked in since: the bars of those showing the file have its outline all the same.
                if (SourcePath != path)
                {
                    ShowOutlineOf(path, symbols);
                }
            }
            if (asked == outlining && SourcePath == path)
            {
                outline = symbols;
                outlined = path;
                ShowOutlineOf(path, outline);
                ShowBreadcrumbs();
                StructureFollowOutline();
            }
        }
        catch (Exception error) when (error is OperationCanceledException or IOException or InvalidOperationException or JsonException or KeyNotFoundException)
        {
            // The path keeps the file's own parts; the next edit asks again.
        }
    }

    private void ShowBreadcrumbs()
    {
        List<Crumb> wanted = [];
        if (Editor.IsVisible && SourcePath is { } path)
        {
            wanted.AddRange(FileCrumbs(path));
            if (outlined == path && !NavigationBar.NamesOutline)
            {
                int line = Editor.CaretPosition.Line;
                // The rows are in the file's order, each under its container: the caret's chain is the deepest run of rows
                // spanning its line, each a level deeper than the one before.
                List<SymbolRow> chain = [];
                foreach (SymbolRow row in outline)
                {
                    if (!row.Spans(line))
                    {
                        continue;
                    }
                    while (chain.Count > 0 && chain[^1].Depth >= row.Depth)
                    {
                        chain.RemoveAt(chain.Count - 1);
                    }
                    if (row.Depth == chain.Count)
                    {
                        chain.Add(row);
                    }
                }
                // The package is the file's own context; the path names what is in it.
                wanted.AddRange(chain.Where(r => r.Kind is not (SymbolKind.Package or SymbolKind.Namespace or SymbolKind.Module))
                    .Select(r => new Crumb(r.Name, path, r.Position, Muted: false)));
            }
        }
        if (wanted.SequenceEqual(shownCrumbs))
        {
            return;
        }
        shownCrumbs.Clear();
        shownCrumbs.AddRange(wanted);
        for (int i = 0; i < wanted.Count; i++)
        {
            if (i == crumbButtons.Count)
            {
                AddCrumbButton();
            }
            (TextBlock between, Button crumb) = crumbButtons[i];
            Crumb part = wanted[i];
            between.IsVisible = i > 0;
            crumb.IsVisible = true;
            crumb.Content = part.Target is null ? part.Text : Shell.Editors.NavigationBar.NameOf(part.Text);
            crumb.Classes.Set(StyleClasses.Faint, part.Muted);
        }
        for (int i = wanted.Count; i < crumbButtons.Count; i++)
        {
            crumbButtons[i].Between.IsVisible = false;
            crumbButtons[i].Crumb.IsVisible = false;
        }
    }

    /// <summary>The file's parts of the path: its last two folders under the open folder (a deep path would push the rest of
    /// the status bar off) and its name.</summary>
    private Crumb[] FileCrumbs(string path)
    {
        string? root = Session?.Root;
        string relative = root is not null && PathNames.IsUnder(path, root) ? Path.GetRelativePath(root, path) : Path.GetFileName(path);
        string[] parts = relative.Split(Path.DirectorySeparatorChar);
        List<Crumb> made = [];
        for (int i = Math.Max(0, parts.Length - 3); i < parts.Length - 1; i++)
        {
            made.Add(new Crumb(parts[i], Path.Combine([root ?? string.Empty, .. parts[..(i + 1)]]), null, Muted: true));
        }
        made.Add(new Crumb(parts[^1], path, null, Muted: false));
        return [.. made];
    }

    /// <summary>A button of the path and the mark before it, which a click on reads the part shown there when clicked.</summary>
    private void AddCrumbButton()
    {
        int index = crumbButtons.Count;
        TextBlock between = new() { Text = "›", Classes = { StyleClasses.Status }, Margin = new Avalonia.Thickness(4, 0), VerticalAlignment = VerticalAlignment.Center };
        Button crumb = new() { Classes = { StyleClasses.Crumb }, Focusable = false };
        crumb.Click += (_, _) =>
        {
            if (index >= shownCrumbs.Count)
            {
                return;
            }
            Crumb part = shownCrumbs[index];
            if (part.Target is { } target)
            {
                NavigateTo(part.Path, target);
            }
            else
            {
                ToolDock.Show(ToolWindowIds.Explorer);
                Explorer.Reveal(part.Path);
            }
        };
        breadcrumbs.Children.Add(between);
        breadcrumbs.Children.Add(crumb);
        crumbButtons.Add((between, crumb));
    }

    /// <summary>A part of the path: a folder (muted) or the file, which a click shows in the Project window, or what the caret
    /// is in, which it goes to, named as its outline names it.</summary>
    private readonly record struct Crumb(string Text, string Path, TextPosition? Target, bool Muted);
}
