using Avalonia.Input;
using Avalonia.Interactivity;
using Passenger.Editor;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Editors;
using A = WayfarerWanderer.App.Shell.AppActions;

namespace WayfarerWanderer.App;

/// <summary>Find and replace in the file shown, IntelliJ IDEA's Edit › Find: the bar over the editor (<see cref="FindBar"/>)
/// opened on the word at the caret, Find Next and Find Previous going on with its query, the word at the caret looked for
/// again, In Selection, and the bar opened empty; Find in the Project window gives its filter the keys instead.</summary>
public sealed partial class EditorWindow
{
    /// <summary>The bar over the editor.</summary>
    public FindBar FindBar { get; } = new();

    private void AddFind()
    {
        Actions.Registry.Add(new IdeAction(A.Find, "Find", EditorGroup, context =>
        {
            if (context.ToolWindow?.Id == ToolWindowIds.Explorer)
            {
                Explorer.FocusFilter();
            }
            else
            {
                Following().Open(replace: false);
            }
        })
        {
            WhyNot = context => context.ToolWindow?.Id == ToolWindowIds.Explorer ? null : WhyNoFindBar(),
        });
        AddFinding(A.Replace, "Replace", () => Following().Open(replace: true),
            () => WhyNoFindBar() ?? (Editor.IsReadOnly ? Editor.ReadOnlyWhy?.Shown ?? "The file is read-only" : null));
        AddFinding(A.FindNext, "Find Next", FindBar.Next);
        AddFinding(A.FindPrevious, "Find Previous", FindBar.Previous);
        AddFinding(A.FindWordAtCaret, "Find Word at Caret", () => FindBar.FindAtCaret(forward: true));
        AddFinding(A.FindPreviousWordAtCaret, "Find Previous Word at Caret", () => FindBar.FindAtCaret(forward: false));
        AddFinding(A.FindInSelection, "Find in Selection", FindBar.ToggleInSelection);
        AddFinding(A.IncrementalSearch, "Incremental Search", FindBar.OpenEmpty);

        // Escape with nothing of the editor's own to do (no popup, no extra carets) closes the bar over it.
        Editor.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (!e.Handled && FindBar.IsVisible && keys.ActionFor(new Shortcut(Keystroke.From(e))) == Passenger.Editor.EditorActions.Escape)
            {
                FindBar.Close();
                e.Handled = true;
            }
        }, RoutingStrategies.Bubble);

        void AddFinding(string id, string title, Action run, Func<string?>? whyNot = null) =>
            Actions.Registry.Add(new IdeAction(id, title, EditorGroup, _ =>
            {
                Following();
                run();
            })
            {
                WhyNot = _ => (whyNot ?? WhyNoFindBar)(),
            });
    }

    /// <summary>The bar, following the text shown: a window made on a text alone shows it without a file's showing.</summary>
    private FindBar Following()
    {
        if (FindBar.Attached != Editor.Document)
        {
            FollowFindBar();
        }
        return FindBar;
    }

    /// <summary>Why the bar finds in nothing: no file is shown.</summary>
    private string? WhyNoFindBar() => Editor.IsVisible ? null : Refusals.NoFile;

    /// <summary>The bar follows the file shown, its replace row greyed where the file is read-only; with none shown it closes.</summary>
    private void FollowFindBar()
    {
        if (Editor.IsVisible)
        {
            FindBar.Attach(Editor, Editor.IsReadOnly ? Editor.ReadOnlyWhy?.Shown ?? "The file is read-only" : null);
        }
        else
        {
            FindBar.Detach();
        }
    }
}
