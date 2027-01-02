// From Passenger 87363144 src/Passenger.App/MainWindow.MarkdownPreview.cs and MainWindow.Preview.cs, MIT
// (notices/Passenger/LICENSE): English literals; the previews laid out by the designers' layout (DesignerLayout, the preview
// beside the editor or alone in its place), one preview of each kind for each split, the layouts on
// segments of the tab strip; no split turned under the editor, and no XAML or form previews.
using Avalonia.Controls;
using Passenger.Core;
using Passenger.Editor;
using Passenger.Text;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Editors;
using WayfarerWanderer.App.Shell.Previews;
using WayfarerWanderer.App.Shell.State;
using A = WayfarerWanderer.App.Shell.AppActions;

namespace WayfarerWanderer.App;

/// <summary>The previews beside the editor: a Markdown file's (<see cref="MarkdownPreview"/>), an SVG's picture
/// (<see cref="SvgPreview"/>) and an HTML file's page (<see cref="HtmlPreview"/>); and every preview's layouts: Editor,
/// Split and Preview on the tab strip (Editor Only, Editor and Preview and Preview Only in Find Action) choose what every
/// file of the kind shown shows, and View's Markdown, SVG and HTML Preview turn its kind's preview on or off, the choice
/// kept in the store's previews.json, so a file opens as the last one was left; a link to a file in a preview opens that
/// file here. A Markdown file's and an SVG's run nothing of the file's, so a folder not trusted is previewed as one trusted
/// is; an HTML page's scripts are its code, so there its text and structure alone are drawn.</summary>
public sealed partial class EditorWindow
{
    /// <summary>What a preview's action says on a file of no kind it takes.</summary>
    private static string PreviewIsFor(params IReadOnlyList<PaneKind> kinds) =>
        $"The preview is for {Plural.Listed([.. kinds.Select(KindName)])}";

    private static string KindName(PaneKind kind) => kind switch
    {
        PaneKind.Markdown => "Markdown files",
        PaneKind.Svg => "SVG files",
        _ => "HTML files",
    };

    /// <summary>A test's previews.json where the window keeps no state of the application's.</summary>
    private StateDocument<PreviewsState>? ownPreviews;

    /// <summary>The layout of each kind where no state is kept at all.</summary>
    private PreviewsState unkeptPreviews = new();

    /// <summary>The Markdown preview, beside the editor while a Markdown file shows with one, of the split worked in.</summary>
    public MarkdownPreview MarkdownPreview => splits.Active.MarkdownPreview;

    /// <summary>The SVG picture, of the split worked in.</summary>
    public SvgPreview SvgPreview => splits.Active.SvgPreview;

    /// <summary>The HTML page, of the split worked in.</summary>
    public HtmlPreview HtmlPreview => splits.Active.HtmlPreview;

    /// <summary>A previewed file's Editor | Split | Preview, at the tab strip's end while one shows.</summary>
    public Segments<PaneView> PreviewLayouts => splits.Active.Tools.PreviewLayouts;

    /// <summary>Where the layouts are kept: the application's state, a test's state folder, or nowhere.</summary>
    private StateDocument<PreviewsState>? PreviewsKept =>
        EditorApplication.State?.Previews
        ?? (KeptStateRoot is { } root ? ownPreviews ??= new StateDocument<PreviewsState>(Path.Combine(root, StateStore.PreviewsFile)) : null);

    /// <summary>The layouts in force.</summary>
    public PreviewsState Previews => PreviewsKept?.Value ?? unkeptPreviews;

    /// <summary>The kind of preview a file has, by its extension, or null for none.</summary>
    public static PaneKind? KindOf(string? path) => Path.GetExtension(path)?.ToLowerInvariant() switch
    {
        ".md" or ".markdown" => PaneKind.Markdown,
        ".svg" => PaneKind.Svg,
        ".html" or ".htm" => PaneKind.Html,
        _ => null,
    };

    /// <summary>The preview of a kind in the split worked in.</summary>
    public FilePreview PreviewOf(PaneKind kind) => PreviewOf(splits.Active, kind);

    private static FilePreview PreviewOf(EditorGroup group, PaneKind kind) => kind switch
    {
        PaneKind.Markdown => group.MarkdownPreview,
        PaneKind.Svg => group.SvgPreview,
        _ => group.HtmlPreview,
    };

    /// <summary>The preview showing alone in the editor's place, holding the keys; null where none is: as this window last laid
    /// its file out, whatever another window has chosen since.</summary>
    public FilePreview? PreviewAlone => splits.Active.PreviewAlone;

    /// <summary>The file a preview may show: the file shown, while the editor shows it and no diff covers it.</summary>
    private string? PreviewedPath => DesignedPath(splits.Active);

    /// <summary>The previews' links, their layouts' segments on each split's tab strip, and their actions.</summary>
    private void AddFilePreviews()
    {
        splits.ForEachGroup(group =>
        {
            foreach (FilePreview preview in group.Previews)
            {
                preview.WebLinkClicked += (_, link) => IdeErrors.Observe(Launcher.LaunchUriAsync(link));
                preview.FileLinkClicked += (_, path) =>
                {
                    WorkIn(group);
                    IdeErrors.Observe(OpenLinkedFileAsync(path));
                };
            }
            ScrollTogether(group.Editor, group.MarkdownPreview);
            group.Tools.PreviewLayouts.Chosen += (_, view) =>
            {
                WorkIn(group);
                if (KindOf(PreviewedPath) is { } kind)
                {
                    ChooseLayout(kind, view);
                }
            };
        });

        AddPreviewToggle(A.MarkdownPreview, "Markdown Preview", PaneKind.Markdown, 0, ["Preview Markdown"]);
        AddPreviewToggle(A.SvgPreview, "SVG Preview", PaneKind.Svg, 1, ["Preview SVG", "SVG Picture"]);
        AddPreviewToggle(A.HtmlPreview, "HTML Preview", PaneKind.Html, 2, ["Preview HTML", "Web Page Preview"]);
        AddPreviewLayout(A.EditorOnly, "Editor Only", PaneView.Editor, ["Hide Preview", "Hide Markdown Preview"]);
        AddPreviewLayout(A.EditorAndPreview, "Editor and Preview", PaneView.Split, ["Preview Beside the Editor", "Markdown Preview Beside the Editor"]);
        AddPreviewLayout(A.PreviewOnly, "Preview Only", PaneView.Preview, ["Preview Alone", "Markdown Preview Alone"]);
        Closed += (_, _) => ownPreviews?.Flush();
    }

    /// <summary>A split's Markdown preview follows its editor's scroll (its top line at the preview's top), and the editor
    /// follows the preview's scroll back, each guarded while the other is being moved.</summary>
    private static void ScrollTogether(CodeEditor editor, MarkdownPreview preview)
    {
        bool following = false;
        editor.ScrollChanged += (_, _) =>
        {
            if (following || !preview.IsVisible)
            {
                return;
            }
            following = true;
            try
            {
                preview.SyncToLine(editor.LinesShown.First);
            }
            finally
            {
                following = false;
            }
        };
        preview.Scrolled += (_, _) =>
        {
            if (following || !preview.IsVisible || preview.TopLine() is not { } line)
            {
                return;
            }
            following = true;
            try
            {
                // The source line's visual row, not its number times a line's height: wrapped lines take
                // rows of their own and folded ones none, so the editor is scrolled to where the line
                // stands (its point's row, with the scroll it already has).
                TextSnapshot snapshot = editor.Document.Snapshot;
                int offset = snapshot.GetLineStart(Math.Clamp(line, 0, Math.Max(0, snapshot.LineCount - 1)));
                double rowTop = editor.PointOf(offset).Y + editor.ScrollOffset.Y;
                editor.ScrollTo(new Avalonia.Vector(editor.ScrollOffset.X, rowTop));
            }
            finally
            {
                following = false;
            }
        };
    }

    /// <summary>Why a preview's action that takes some kinds of file is greyed: no file is shown, or one of another kind.</summary>
    private string? WhyNotPreview(params IReadOnlyList<PaneKind> kinds) => PreviewedPath is not { } path ? Refusals.NoFile
        : KindOf(path) is { } kind && kinds.Contains(kind) ? null : PreviewIsFor(kinds);

    /// <summary>A kind's preview turned on or off under View, checked while its files show it: on, beside its editor. The
    /// Markdown preview's keys (VS Code's Ctrl+K, V) turn the shown file's own kind's, an SVG's or an HTML file's too, as
    /// each kind's toggle shows them (<see cref="AppActions.KeysIn"/>).</summary>
    private void AddPreviewToggle(string id, string title, PaneKind kind, int order, IReadOnlyList<string> words)
    {
        bool keys = kind == PaneKind.Markdown;
        PaneKind Kind() => keys && KindOf(PreviewedPath) is { } shown ? shown : kind;
        Actions.Registry.Add(new IdeAction(id, title, "Editor", _ =>
        {
            PaneKind toggled = Kind();
            SetLayout(toggled, Previews.Of(toggled) == PaneView.Editor ? PaneView.Split : PaneView.Editor);
        })
        {
            WhyNot = _ => !keys ? WhyNotPreview(kind) : PreviewedPath is null ? Refusals.NoFile : KindOf(PreviewedPath) is null ? PreviewIsFor(kind) : null,
            IsChecked = _ => Previews.Of(Kind()) != PaneView.Editor,
            Words = words,
            KeysOf = () => AppActions.KeysIn(id) is var shared && shared != id ? shared : null,
        });
    }

    /// <summary>A layout of the file shown's kind as an action, checked while it is in force.</summary>
    private void AddPreviewLayout(string id, string title, PaneView view, IReadOnlyList<string> words) =>
        Actions.Registry.Add(new IdeAction(id, title, "Editor", _ => ChooseLayout(KindOf(PreviewedPath)!.Value, view))
        {
            WhyNot = _ => WhyNotPreview(Enum.GetValues<PaneKind>()),
            IsChecked = _ => KindOf(PreviewedPath) is { } kind && Previews.Of(kind) == view,
            Words = words,
        });

    /// <summary>A kind's layout chosen, as its action or its segment on the tab strip chooses it, the keys following what
    /// shows: the preview alone takes them, the editor shown again gets them back. Editor and Preview chosen again
    /// turns the split under the editor (Stacked), and choosing it a third time beside it again.</summary>
    public void ChooseLayout(PaneKind kind, PaneView view)
    {
        if (view == PaneView.Split && Previews.Of(kind) == PaneView.Split)
        {
            view = PaneView.Stacked;
        }
        else if (view == PaneView.Split && Previews.Of(kind) == PaneView.Stacked)
        {
            view = PaneView.Split;
        }
        bool focused = Editor.IsKeyboardFocusWithin || PreviewLayouts.IsKeyboardFocusWithin || PreviewOf(kind).IsKeyboardFocusWithin;
        SetLayout(kind, view);
        if (!focused)
        {
            return;
        }
        if (view == PaneView.Preview)
        {
            PreviewOf(kind).Focus();
        }
        else
        {
            Editor.Focus();
        }
    }

    /// <summary>Sets a kind's layout, kept for every folder, and lays the file shown out again.</summary>
    public void SetLayout(PaneKind kind, PaneView view)
    {
        if (PreviewsKept is { } kept)
        {
            kept.Set(kept.Value.With(kind, view));
        }
        else
        {
            unkeptPreviews = unkeptPreviews.With(kind, view);
        }
        DesignersFollowFile();
        // Every window keeping the same layouts lays its file out again by them.
        if (PreviewsKept is { } shared)
        {
            foreach (EditorWindow other in Windows.Where(w => w != this && ReferenceEquals(w.PreviewsKept, shared)))
            {
                other.DesignersFollowFile();
            }
        }
    }

    /// <summary>A split's file's preview laid out as its kind's layout says, and the others put away: the columns the
    /// designers' layout gives the editor and the preview (rows, stacked under it), or null where the file has no
    /// preview (a designer's file lays them out itself).</summary>
    private (bool Code, bool Divider, bool Preview, bool Stacked)? PreviewsFollowFile(EditorGroup group, string? path)
    {
        PaneKind? shown = KindOf(path);
        group.Tools.PreviewLayouts.IsVisible = shown is not null;
        foreach (PaneKind kind in Enum.GetValues<PaneKind>())
        {
            FilePreview preview = PreviewOf(group, kind);
            bool showing = kind == shown && Previews.Of(kind) != PaneView.Editor;
            preview.IsVisible = showing;
            preview.Follow(showing ? group.Editor.Document : null, showing ? path : null, Session?.Root);
        }
        group.PreviewAlone = shown is { } alone && Previews.Of(alone) == PaneView.Preview ? PreviewOf(group, alone) : null;
        if (shown is not { } previewed)
        {
            return null;
        }
        PaneView view = Previews.Of(previewed);
        group.Tools.PreviewLayouts.Choice = view == PaneView.Stacked ? PaneView.Split : view;
        if (view == PaneView.Preview && group.Editor.IsKeyboardFocusWithin)
        {
            PreviewOf(group, previewed).Focus();
        }
        return (view != PaneView.Preview, view is PaneView.Split or PaneView.Stacked, view != PaneView.Editor, view == PaneView.Stacked);
    }

    /// <summary>A file a preview's link names, opened in the editor; one not there said in the status bar.</summary>
    private async Task OpenLinkedFileAsync(string path)
    {
        var editor = Editor;
        var document = editor.Document;
        int click = ++previewLink;
        int workspace = workspaceRequest;
        string? source = SourcePath;
        string? folder = Session?.Root;
        CancellationToken lifetime = semanticLifetime.Token;
        (string? target, bool directory, Shell.ToolWindows.LinkedLines? lines) = await BackgroundWork.Run(() =>
        {
            if (lifetime.IsCancellationRequested)
            {
                return ((string?)null, false, (Shell.ToolWindows.LinkedLines?)null);
            }
            if (FoundPaths.Askable(path))
            {
                string canonical = PathNames.Canonical(path);
                if (folder is null || PathNames.Within(canonical, PathNames.Canonical(folder)))
                {
                    if (File.Exists(canonical))
                    {
                        return (canonical, false, (Shell.ToolWindows.LinkedLines?)null);
                    }
                    if (folder is not null && Directory.Exists(canonical))
                    {
                        return (canonical, true, (Shell.ToolWindows.LinkedLines?)null);
                    }
                }
            }
            int hash = path.IndexOf('#');
            if (hash >= 0 && Shell.ToolWindows.LinkedLines.OfFragment(path[hash..]) is { } parsed)
            {
                string raw = path[..hash];
                if (FoundPaths.Askable(raw))
                {
                    string canonical = PathNames.Canonical(raw);
                    if ((folder is null || PathNames.Within(canonical, PathNames.Canonical(folder))) && File.Exists(canonical))
                    {
                        return (canonical, false, parsed);
                    }
                }
            }
            return ((string?)null, false, (Shell.ToolWindows.LinkedLines?)null);
        });
        if (click != previewLink || workspace != workspaceRequest || closing || lifetime.IsCancellationRequested
            || SourcePath != source || !Shows(editor, document) || folder != Session?.Root)
        {
            return;
        }
        if (directory)
        {
            ToolDock.Show(ToolWindowIds.Explorer);
            ToolDock.UpdateLayout();
            if (Explorer.Locate(target!))
            {
                return;
            }
        }
        else if (target is not null)
        {
            try
            {
                if (lines is { } named)
                {
                    NavigateTo(target, named.From);
                    if (named.Last is { } last && SourcePath is { } active && PathNames.Same(active, target))
                    {
                        Editor.ShowLines(named.From.Line, last);
                    }
                }
                else
                {
                    OpenSource(target);
                }
            }
            catch (InvalidDataException)
            {
                StatusText = $"{Path.GetFileName(path)} is not text, so it does not open in the editor";
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                StatusText = $"{Path.GetFileName(path)} could not be opened: {error.Message}";
            }
            return;
        }
        StatusText = $"{(folder is null ? path : Path.GetRelativePath(folder, path))} is not there";
    }

    private int previewLink;
}
