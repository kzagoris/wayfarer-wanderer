using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Passenger.Editor;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Docking;
using WayfarerWanderer.App.Shell.Editors;
using WayfarerWanderer.App.Shell.History;
using WayfarerWanderer.App.Shell.Vcs;
using A = WayfarerWanderer.App.Shell.AppActions;

namespace WayfarerWanderer.App;

/// <summary>Find and replace in the file shown, IntelliJ IDEA's Edit › Find: the bar over the editor (<see cref="FindBar"/>)
/// opened on the word at the caret, Find Next and Find Previous going on with its query, the word at the caret looked for
/// again, In Selection, and the bar opened empty. Find in a tool window gives its filter the keys instead (the Project
/// window's, Problems', Find's, Tests', Build's, the Git log's), and in the Terminal or a program's console opens a bar over
/// its scrollback and screen; Replace greys there, saying why.</summary>
public sealed partial class EditorWindow
{
    /// <summary>The bar over the editor worked in.</summary>
    public FindBar FindBar => splits.Active.FindBar;

    /// <summary>Every action whose keys are Find's, wherever they are pressed: routed to the view with the keys
    /// (a tool window's filter, a console, a diff's side, else the editor).</summary>
    internal static readonly HashSet<string> FindShortcutActions =
        [A.Find, A.FindNext, A.FindPrevious, A.FindWordAtCaret, A.FindPreviousWordAtCaret, A.FindInSelection, A.IncrementalSearch];

    private void AddFind()
    {
        // The Explorer's filter, a tool window's filter, a console's or the Terminal's text, a diff's side with the
        // keys, else the file shown.
        Actions.Registry.Add(new IdeAction(A.Find, "Find", EditorGroup, context =>
        {
            if (ToolWindowWithKeys(context)?.Id == ToolWindowIds.Explorer)
            {
                Explorer.FocusFilter();
            }
            else if (FilterOf(context) is { } filter)
            {
                SearchBox.TakeKeys(filter);
            }
            else if (ConsoleFind(context) is { } console)
            {
                console.Open(replace: false);
            }
            else if (DiffFind(context) is { } diff)
            {
                diff.Open(replace: false);
            }
            else
            {
                Following().Open(replace: false);
            }
        })
        {
            WhyNot = context => ToolWindowWithKeys(context)?.Id == ToolWindowIds.Explorer || FilterOf(context) is not null || ConsoleFind(context) is not null || DiffViewAt(context) is not null
                ? null : WhyNoFindBar(),
        });
        Actions.Registry.Add(new IdeAction(A.Replace, "Replace", EditorGroup, context =>
        {
            if (DiffFind(context) is { } diff)
            {
                diff.Open(replace: true);
            }
            else
            {
                Following().Open(replace: true);
            }
        })
        {
            WhyNot = WhyNotReplace,
        });
        // Kept usage highlights take F3 and Shift+F3 while the find bar is shut; with it open they find as ever.
        Actions.Registry.Add(new IdeAction(A.FindNext, "Find Next", EditorGroup, context =>
        {
            if (!StepThroughPinnedUsages(context, forward: true))
            {
                RoutedFind(context, bar => bar.Next());
            }
        })
        {
            WhyNot = WhyFindGoesNowhere,
        });
        Actions.Registry.Add(new IdeAction(A.FindPrevious, "Find Previous", EditorGroup, context =>
        {
            if (!StepThroughPinnedUsages(context, forward: false))
            {
                RoutedFind(context, bar => bar.Previous());
            }
        })
        {
            WhyNot = WhyFindGoesNowhere,
        });
        Actions.Registry.Add(new IdeAction(A.FindWordAtCaret, "Find Word at Caret", EditorGroup,
            context => RoutedFind(context, bar => bar.FindAtCaret(forward: true))) { WhyNot = WhyNotFindFromCaret });
        Actions.Registry.Add(new IdeAction(A.FindPreviousWordAtCaret, "Find Previous Word at Caret", EditorGroup,
            context => RoutedFind(context, bar => bar.FindAtCaret(forward: false))) { WhyNot = WhyNotFindFromCaret });
        Actions.Registry.Add(new IdeAction(A.FindInSelection, "Find in Selection", EditorGroup,
            context => RoutedFind(context, bar => bar.ToggleInSelection())) { WhyNot = WhyNotFindFromCaret });
        Actions.Registry.Add(new IdeAction(A.IncrementalSearch, "Incremental Search", EditorGroup,
            context => RoutedFind(context, bar => bar.OpenEmpty())) { WhyNot = WhyFindGoesNowhere });
        // What had the keys before a menu took them, so Edit › Find from the menu finds where the person was.
        AddHandler(GotFocusEvent, (_, e) =>
        {
            if (e.Source is Visual got && !InMenu(got))
            {
                keysBeforeMenu = new WeakReference<Visual>(got);
            }
        }, RoutingStrategies.Bubble, handledEventsToo: true);

        // Escape with nothing of the editor's own to do (no popup, no extra carets) closes the bar over it.
        splits.ForEachGroup(group => group.Editor.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (!e.Handled && group.FindBar.IsVisible && keys.ActionFor(new Shortcut(Keystroke.From(e))) == Passenger.Editor.EditorActions.Escape)
            {
                group.FindBar.Close();
                e.Handled = true;
            }
        }, RoutingStrategies.Bubble));
    }

    /// <summary>What last had the keys outside a menu.</summary>
    private WeakReference<Visual>? keysBeforeMenu;

    /// <summary>Whether a control is a menu's (the main menu's, a context menu's), which takes the keys only while it runs
    /// one of its items.</summary>
    private static bool InMenu(Visual visual) =>
        visual is MenuItem or MenuBase || visual.FindAncestorOfType<MenuItem>(includeSelf: true) is not null || visual.FindAncestorOfType<MenuBase>() is not null;

    /// <summary>What had the keys as an action was asked: the control focused, or, from a menu, what had them before it.</summary>
    private Visual? KeysAt(ActionContext context) =>
        context.Focused is Visual focused && !InMenu(focused) ? focused
        : keysBeforeMenu is { } before && before.TryGetTarget(out Visual? was) && was.IsAttachedToVisualTree() ? was : null;

    /// <summary>The tool window with the keys: the one an action was asked in, else the one holding what has the keys.</summary>
    private ToolWindow? ToolWindowWithKeys(ActionContext context) =>
        context.ToolWindow ?? (KeysAt(context) is { } keysAt
            ? ToolDock.Windows.FirstOrDefault(w => w.IsBuilt && (w.Content == keysAt || w.Content.IsVisualAncestorOf(keysAt)))
            : null);

    /// <summary>The filter Find's keys go to in the tool window with the keys (<see cref="SearchBox.FindingIn"/>); null where
    /// none shows.</summary>
    private TextBox? FilterOf(ActionContext context) =>
        ToolWindowWithKeys(context) is { IsBuilt: true } window && DiffViewAt(context) is null
            ? SearchBox.FindingIn(window.Content, KeysAt(context)) : null;

    /// <summary>Find over the console with the keys wherever it stands (a run's part's, the Debug window's), else over the
    /// console of the tool window with them: the Terminal's scrollback and screen, the Run window's console, the Debug
    /// window's while it shows its console.</summary>
    private FindBar? ConsoleFind(ActionContext context) =>
        (KeysAt(context) as Visual)?.FindAncestorOfType<ProgramConsole>(includeSelf: true)?.Find
        ?? ToolWindowWithKeys(context)?.Id switch
        {
            ToolWindowIds.Terminal => TerminalPanel.Find,
            ToolWindowIds.Run => runTool?.Console.Find,
            ToolWindowIds.Containers => containersView is { ShownTab: Shell.Containers.ContainersView.LogTab } view ? view.Log.Console.Find : null,
            ToolWindowIds.Debug => debugTool is { ShowsConsole: true } debug ? debug.Console.Find : null,
            _ => null,
        };

    /// <summary>The find bar Find Next and Find Previous, Find Word at Caret, Find in Selection and Incremental Search go
    /// on in: a console's with the keys, else the editor's.</summary>
    private FindBar FindGoesOn(ActionContext context) => ConsoleFind(context) ?? Following();

    /// <summary>The diff with the keys in the editor or Local History; null where
    /// none is (a diff in its own window takes its Find keys there).</summary>
    private DiffView? DiffViewAt(ActionContext context) =>
        KeysAt(context)?.FindAncestorOfType<DiffView>(includeSelf: true) is { } view
            && (view == inlineDiffView || view.FindAncestorOfType<HistoryTab>() is not null) ? view : null;

    /// <summary>The find bar bound to the side of the inline diff with the keys, where one has them.</summary>
    private FindBar? DiffFind(ActionContext context) => DiffViewAt(context)?.FindForSide();

    /// <summary>Runs a Find action (<paramref name="run"/>) on the bar where the keys are: a tool window's filter takes
    /// them itself (so Build's Find Word at Caret filters its output, never the editor behind it), else a diff's side
    /// with the keys, else a console's, else the editor's.</summary>
    private void RoutedFind(ActionContext context, Action<FindBar> run)
    {
        if (FilterOf(context) is { } filter)
        {
            SearchBox.TakeKeys(filter);
        }
        else if (DiffFind(context) is { } diff)
        {
            run(diff);
        }
        else
        {
            run(FindGoesOn(context));
        }
    }

    /// <summary>Why the find bar's actions go nowhere: no filter, console or diff has the keys and no file is shown.</summary>
    private string? WhyFindGoesNowhere(ActionContext context) =>
        FilterOf(context) is not null || ConsoleFind(context) is not null || DiffViewAt(context) is not null ? null : WhyNoFindBar();

    /// <summary>Why Find Word at Caret and Find in Selection go nowhere: as the find bar's other actions, or the keys are
    /// in a terminal or table, whose Find looks for what is typed in it.</summary>
    private string? WhyNotFindFromCaret(ActionContext context) =>
        ConsoleFind(context) is { SearchesTerminal: true } ? "The Terminal's Find looks for what is typed in it"
        : splits.Active.ShowsTable && FilterOf(context) is null && ConsoleFind(context) is null && DiffViewAt(context) is null ? "Show Text to search at the caret or in selection"
        : WhyFindGoesNowhere(context);

    /// <summary>Why Replace greys: the keys are in a console or the Terminal, whose text only its program writes, or in a
    /// tool window whose Find filters its list, or in a diff's read-only side, or no file is shown, or the table is shown,
    /// or the file is read-only.</summary>
    private string? WhyNotReplace(ActionContext context) =>
        ConsoleFind(context) is not null ? "The output is read-only"
        : FilterOf(context) is not null ? $"{ToolWindowWithKeys(context)!.Title} has nothing to replace: Find filters its list"
        : DiffViewAt(context) is { } diff ? (diff.KeyedSide.IsReadOnly ? diff.KeyedSide.ReadOnlyWhy?.Shown ?? "The diff's side is read-only" : null)
        : WhyNoFindBar() ?? (splits.Active.ShowsTable ? "Show Text to replace"
            : Editor.IsReadOnly ? Editor.ReadOnlyWhy?.Shown ?? "The file is read-only" : null);

    /// <summary>The bar, following the text or table shown: a window made on a text alone shows it without a file's showing.</summary>
    private FindBar Following()
    {
        if (FindBar.Attached != Editor.Document || !ReferenceEquals(FindBar.Table, splits.Active.Table))
        {
            FollowFindBar(splits.Active);
        }
        return FindBar;
    }

    /// <summary>Why the bar finds in nothing: no file is shown.</summary>
    private string? WhyNoFindBar() => Editor.IsVisible || splits.Active.ShowsTable ? null : Refusals.NoFile;

    /// <summary>A group's bar follows the file or table its editor shows, its replace row greyed where the file is read-only
    /// or shown as a table; with none shown it closes.</summary>
    private static void FollowFindBar(EditorGroup group)
    {
        CodeEditor editor = group.Editor;
        if (editor.IsVisible || group.ShowsTable)
        {
            group.FindBar.Attach(editor, group.Table, editor.IsReadOnly ? editor.ReadOnlyWhy?.Shown ?? "The file is read-only" : null);
        }
        else
        {
            group.FindBar.Detach();
        }
    }
}
