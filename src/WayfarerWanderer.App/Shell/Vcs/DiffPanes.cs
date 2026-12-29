// From Passenger 24ddc10d src/Passenger.App/Vcs/DiffPanes.cs, MIT (notices/Passenger/LICENSE): each pane coloured by a
// highlighter of its own. Taken from 12fd7db14: the editor's settings for code, and Soft-Wrap as Settings starts it.
using Avalonia.Controls;
using WayfarerWanderer.App.Shell.Workspace;
using Passenger.Editor;
using Passenger.Text;
using Passenger.Vcs;

namespace WayfarerWanderer.App.Shell.Vcs;

/// <summary>Every diff and merge a window shows, made one way whoever opens it: each pane coloured by its file's language,
/// and taking the editor's settings as the window's editors do; a diff's Highlighting Differences as Settings has it, a
/// change to it kept for every diff after; a diff's and a merge's Soft-Wrap as Settings has it as each is made, its own
/// from then on; and the colours made let go once the view leaves its window.</summary>
/// <param name="chosen">Highlighting Differences as Settings has it now.</param>
/// <param name="keep">Keeps the way a person chose in a diff.</param>
/// <param name="takeSettings">Has a pane take the editor's settings, as the window's editors take them.</param>
/// <param name="wraps">Whether a new diff or merge wraps its lines, as Settings has it now.</param>
/// <param name="sideMenu">Opens a diff's side's menu, at the pointer that asked or from the keys.</param>
public sealed class DiffPanes(Func<DiffHighlighting> chosen, Action<DiffHighlighting> keep, Action<CodeEditor> takeSettings, Func<bool> wraps,
    Action<CodeEditor, Avalonia.Point?>? sideMenu = null)
{
    /// <summary>A file's diff: <paramref name="diff"/>'s other text on the left in <paramref name="leftPath"/>'s colours,
    /// <paramref name="mine"/> on the right in <paramref name="rightPath"/>'s, editable while it is <paramref name="open"/>'s
    /// own text; <paramref name="noFile"/> the side whose version has no such file, shown saying so; <paramref name="places"/>
    /// where each side's lines are (<see cref="DiffView.Places"/>).</summary>
    public DiffView ForFile(string name, FileDiff diff, TextDocument mine, OpenDocument? open, (string Left, string Right) titles,
        string leftPath, string rightPath, (string? Left, string? Right) places = default, MergeSide? noFile = null)
    {
        DiffView view = new(name, diff, mine, editable: open is not null, titles, chosen(), noFile) { Source = rightPath, Places = places };
        if (sideMenu is not null)
        {
            foreach (CodeEditor side in (CodeEditor[])[view.Left, view.Right])
            {
                side.ContextMenuRequested += (_, at) => sideMenu(side, at);
            }
        }
        view.HighlightingChanged += (_, way) => keep(way);
        Colour(view, [(view.Left, leftPath, null), (view.Right, rightPath, open)]);
        takeSettings(view.Left);
        takeSettings(view.Right);
        view.SoftWrap = wraps();
        return view;
    }

    /// <summary>A file's three-way merge, its three panes in the file's colours, its result's lines at <paramref name="place"/>
    /// (<see cref="MergeView.Place"/>).</summary>
    public MergeView ForMerge(MergeTexts texts, string path, string? place = null)
    {
        MergeView view = new(texts, Path.GetFileName(path)) { Place = place };
        Colour(view, [(view.Left, path, null), (view.Result, path, null), (view.Right, path, null)]);
        foreach (CodeEditor pane in (CodeEditor[])[view.Left, view.Result, view.Right])
        {
            takeSettings(pane);
        }
        view.SoftWrap = wraps();
        return view;
    }

    /// <summary>Colours each pane while the view is in a window: let go as it leaves one, made again as it is put back
    /// (after the view shows its texts again, whose handler runs first).</summary>
    private static void Colour(Control view, IReadOnlyList<(CodeEditor Pane, string Path, OpenDocument? Open)> panes)
    {
        List<Action> letGo = [];
        bool coloured = false;
        void Paint()
        {
            coloured = true;
            foreach ((CodeEditor pane, string path, OpenDocument? open) in panes)
            {
                ColourPane(pane, path, open, letGo);
            }
        }
        Paint();
        view.DetachedFromVisualTree += (_, _) =>
        {
            coloured = false;
            letGo.ForEach(go => go());
            letGo.Clear();
        };
        view.AttachedToVisualTree += (_, _) =>
        {
            if (!coloured)
            {
                Paint();
            }
        };
    }

    /// <summary>A pane's colours: a highlighter of its own for the file's language, let go by <paramref name="letGo"/>, the
    /// theme's for the language over them. An open file's own text is coloured afresh, as Wayfarer's languages colour one
    /// text per highlighter.</summary>
    private static void ColourPane(CodeEditor pane, string path, OpenDocument? open, List<Action> letGo)
    {
        Languages.Language language = Languages.Language.ForPath(open?.Path ?? path);
        ThemeLanguages.Follow(pane, language.Id);
        pane.SetGuideSource(language.Blocks, open?.Conventions["max_line_length"]);
        // Its comment marks too, null where it has none, not the editor's C-style ones.
        pane.LineCommentPrefix = language.LineComment;
        pane.BlockComment = language.BlockComment;
        if (Languages.Highlighters.For(language, pane.Document) is { } colours)
        {
            pane.Highlighter = colours;
            if (colours is IDisposable owned)
            {
                letGo.Add(owned.Dispose);
            }
        }
    }
}
