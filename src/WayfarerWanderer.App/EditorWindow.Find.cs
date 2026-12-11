using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Passenger.Editor;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Docking;
using WayfarerWanderer.App.Shell.Editors;
using A = WayfarerWanderer.App.Shell.AppActions;

namespace WayfarerWanderer.App;

/// <summary>Find and replace in the file shown, IntelliJ IDEA's Edit › Find: the bar over the editor (<see cref="FindBar"/>)
/// opened on the word at the caret, Find Next and Find Previous going on with its query, the word at the caret looked for
/// again, In Selection, and the bar opened empty. Find in a tool window gives its filter the keys instead (the Project
/// window's, Problems', Find's, Tests', Build's, the Git log's), and in the Terminal or a program's console opens a bar over
/// its scrollback and screen; Replace greys there, saying why.</summary>
public sealed partial class EditorWindow
{
    /// <summary>The bar over the editor.</summary>
    public FindBar FindBar { get; } = new();

    private void AddFind()
    {
        // The Explorer's filter, a tool window's filter, a console's or the Terminal's text, else the file shown.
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
            else
            {
                Following().Open(replace: false);
            }
        })
        {
            WhyNot = context => ToolWindowWithKeys(context)?.Id == ToolWindowIds.Explorer || FilterOf(context) is not null || ConsoleFind(context) is not null
                ? null : WhyNoFindBar(),
        });
        Actions.Registry.Add(new IdeAction(A.Replace, "Replace", EditorGroup, _ => Following().Open(replace: true))
        {
            WhyNot = WhyNotReplace,
        });
        Actions.Registry.Add(new IdeAction(A.FindNext, "Find Next", EditorGroup, context => FindGoesOn(context).Next())
        {
            WhyNot = WhyFindGoesNowhere,
        });
        Actions.Registry.Add(new IdeAction(A.FindPrevious, "Find Previous", EditorGroup, context => FindGoesOn(context).Previous())
        {
            WhyNot = WhyFindGoesNowhere,
        });
        Actions.Registry.Add(new IdeAction(A.FindWordAtCaret, "Find Word at Caret", EditorGroup,
            context => FindGoesOn(context).FindAtCaret(forward: true)) { WhyNot = WhyNotFindFromCaret });
        Actions.Registry.Add(new IdeAction(A.FindPreviousWordAtCaret, "Find Previous Word at Caret", EditorGroup,
            context => FindGoesOn(context).FindAtCaret(forward: false)) { WhyNot = WhyNotFindFromCaret });
        Actions.Registry.Add(new IdeAction(A.FindInSelection, "Find in Selection", EditorGroup,
            context => FindGoesOn(context).ToggleInSelection()) { WhyNot = WhyNotFindFromCaret });
        Actions.Registry.Add(new IdeAction(A.IncrementalSearch, "Incremental Search", EditorGroup,
            context => FindGoesOn(context).OpenEmpty()) { WhyNot = WhyFindGoesNowhere });
        // What had the keys before a menu took them, so Edit › Find from the menu finds where the person was.
        AddHandler(GotFocusEvent, (_, e) =>
        {
            if (e.Source is Visual got && !InMenu(got))
            {
                keysBeforeMenu = new WeakReference<Visual>(got);
            }
        }, RoutingStrategies.Bubble, handledEventsToo: true);

        // Escape with nothing of the editor's own to do (no popup, no extra carets) closes the bar over it.
        Editor.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (!e.Handled && FindBar.IsVisible && keys.ActionFor(new Shortcut(Keystroke.From(e))) == Passenger.Editor.EditorActions.Escape)
            {
                FindBar.Close();
                e.Handled = true;
            }
        }, RoutingStrategies.Bubble);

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
        ToolWindowWithKeys(context) is { IsBuilt: true } window ? SearchBox.FindingIn(window.Content, KeysAt(context)) : null;

    /// <summary>Find over the console with the keys wherever it stands (a run's part's, the Debug window's), else over the
    /// console of the tool window with them: the Terminal's scrollback and screen, the Run window's console, the Debug
    /// window's while it shows its console.</summary>
    private FindBar? ConsoleFind(ActionContext context) =>
        (KeysAt(context) as Visual)?.FindAncestorOfType<ProgramConsole>(includeSelf: true)?.Find
        ?? ToolWindowWithKeys(context)?.Id switch
        {
            ToolWindowIds.Terminal => TerminalPanel.Find,
            ToolWindowIds.Run => runTool?.Console.Find,
            ToolWindowIds.Debug => debugTool is { ShowsConsole: true } debug ? debug.Console.Find : null,
            _ => null,
        };

    /// <summary>The find bar Find Next and Find Previous, Find Word at Caret, Find in Selection and Incremental Search go
    /// on in: a console's with the keys, else the editor's.</summary>
    private FindBar FindGoesOn(ActionContext context) => ConsoleFind(context) ?? Following();

    /// <summary>Why the find bar's actions go nowhere: no console has the keys and no file is shown.</summary>
    private string? WhyFindGoesNowhere(ActionContext context) => ConsoleFind(context) is not null ? null : WhyNoFindBar();

    /// <summary>Why Find Word at Caret and Find in Selection go nowhere: as the find bar's other actions, or the keys are
    /// in a terminal, whose Find looks for what is typed in it.</summary>
    private string? WhyNotFindFromCaret(ActionContext context) =>
        ConsoleFind(context) is { SearchesTerminal: true } ? "The Terminal's Find looks for what is typed in it" : WhyFindGoesNowhere(context);

    /// <summary>Why Replace greys: the keys are in a console or the Terminal, whose text only its program writes, or in a
    /// tool window whose Find filters its list, or no file is shown, or the file is read-only.</summary>
    private string? WhyNotReplace(ActionContext context) =>
        ConsoleFind(context) is not null ? "The output is read-only"
        : FilterOf(context) is not null ? $"{ToolWindowWithKeys(context)!.Title} has nothing to replace: Find filters its list"
        : WhyNoFindBar() ?? (Editor.IsReadOnly ? Editor.ReadOnlyWhy?.Shown ?? "The file is read-only" : null);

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
