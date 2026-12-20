// From Passenger ea297eeaa src/Passenger.App/ActionRegistry.cs, MIT (notices/Passenger/LICENSE): Over for Class Diagrams omitted.
using Avalonia.Controls;
using Avalonia.Input;
using Passenger.Editor;

namespace WayfarerWanderer.App.Shell;

/// <summary>A window's actions, each added once by the feature it belongs to, and the keymap that binds them: what every
/// list of actions reads (Find Action, the menus, Settings' keymap, an agent's ide_actions) and what every way of running
/// one goes through (its keys, a menu item, Find Action, ide_action). An action whose work is under way starts nothing
/// more, however it is asked for, and says what is under way.</summary>
public sealed class ActionRegistry(Func<ActionContext> context, Func<Keymap> keymap, ActionWork work)
{
    private readonly Dictionary<string, IdeAction> byId = new(StringComparer.Ordinal);
    private IReadOnlyList<IdeAction>? sorted;

    /// <summary>Where the main menu lists an action besides the places it names itself, given to it as it is added: the
    /// window's one table of places, so the menus and Settings' Keymap page read them from the action alike.</summary>
    public Func<string, IReadOnlyList<MenuPlace>>? Places { get; init; }

    /// <summary>Adds an action; an id added twice is a mistake in the code, never a choice between two.</summary>
    public void Add(IdeAction action)
    {
        if (Places?.Invoke(action.Id) is { Count: > 0 } places)
        {
            action = action with { Menus = [.. action.Menus, .. places] };
        }
        if (!byId.TryAdd(action.Id, action))
        {
            throw new InvalidOperationException($"The action {action.Id} is added twice");
        }
        sorted = null;
    }

    /// <summary>The action of an id, or of an id it had before (<see cref="AppActions.Formerly"/>).</summary>
    public IdeAction? this[string id] => byId.GetValueOrDefault(AppActions.Now(id));

    /// <summary>What the window's actions are doing that takes a while.</summary>
    public ActionWork Work => work;

    /// <summary>An action about to run, however it was asked for, with where it runs: Local History names what a
    /// refactoring writes by it, and Find Usages' results take the keys only where they still are.</summary>
    public event EventHandler<(IdeAction Action, ActionContext Context)>? Running;

    /// <summary>Every action, in the order Find Action lists them before anything is typed: by group, then title.</summary>
    public IReadOnlyList<IdeAction> All => sorted ??=
        InMenuOrder([.. byId.Values.OrderBy(a => a.Group, StringComparer.Ordinal).ThenBy(a => a.Title, StringComparer.Ordinal)]);

    /// <summary>Actions as listed, but those that keep their menu's order (<see cref="IdeAction.KeepsMenuOrder"/>) put in
    /// it, each run of a menu's in the places its actions took.</summary>
    private static IdeAction[] InMenuOrder(IdeAction[] listed)
    {
        IEnumerable<IGrouping<(string Path, int Group), int>> runs = Enumerable.Range(0, listed.Length)
            .Where(at => listed[at] is { KeepsMenuOrder: true, Menus.Count: > 0 })
            .GroupBy(at => (listed[at].Menus[0].Path, listed[at].Menus[0].Group));
        foreach (IGrouping<(string Path, int Group), int> run in runs)
        {
            int[] places = [.. run];
            IdeAction[] ordered = [.. places.Select(at => listed[at]).OrderBy(a => a.Menus[0].Order)];
            for (int i = 0; i < places.Length; i++)
            {
                listed[places[i]] = ordered[i];
            }
        }
        return listed;
    }

    /// <summary>The window's keymap, the person's shortcuts over the platform's.</summary>
    public Keymap Keymap => keymap();

    /// <summary>Where an action asked for now runs: what the window shows and what has its keys.</summary>
    public ActionContext Context() => context();

    /// <summary>An action's first shortcut as menus and tips show it ("⌘K, W"), or null with none.</summary>
    public string? Shortcut(string id) => KeyWords.Of(Keymap, KeysOf(id));

    /// <summary>An action's first shortcut and its first mouse shortcut beside it, as Find Action and the menus show them
    /// ("F12, ⌘Click"), or null with neither.</summary>
    public string? ShortcutsShown(string id) => Joined(Shortcut(id), Keymap.MouseShortcutsFor(KeysOf(id)) is { Count: > 0 } mouse ? KeyWords.Of(mouse[0]) : null);

    private static string? Joined(string? keys, string? mouse) => keys is null ? mouse : mouse is null ? keys : $"{keys}, {mouse}";

    /// <summary>An action's one-keystroke shortcut as a menu shows it; none for a chord, which a menu cannot show.</summary>
    public KeyGesture? Gesture(string id) => GestureOf(Keymap, KeysOf(id));

    private static KeyGesture? GestureOf(Keymap keymap, string action) =>
        keymap.ShortcutsFor(action).FirstOrDefault(s => s.Second is null) is { } shortcut ? new KeyGesture(shortcut.First.Key, shortcut.First.Modifiers) : null;

    /// <summary>An action's one-keystroke shortcut as macOS's menu bar takes it, a key equivalent: none on the keypad, since
    /// Avalonia gives the bar a keypad key as its character alone, which the main keys' / or - would press too.</summary>
    public KeyGesture? MenuBarGesture(string id) =>
        Keymap.ShortcutsFor(KeysOf(id)).FirstOrDefault(s => s.Second is null && !s.First.IsOnKeypad) is { } shortcut
            ? new KeyGesture(shortcut.First.Key, shortcut.First.Modifiers) : null;

    /// <summary>An action's shortcut in a menu item's column of keys, whoever builds the menu: its one keystroke as the
    /// item's gesture, a chord as its text. The gesture is shown, not bound: the window's keymap runs the keys.</summary>
    public void ShowKeys(MenuItem item, string id) => ShowKeys(item, Keymap, KeysOf(id));

    /// <summary>As <see cref="ShowKeys(MenuItem, string)"/>, the keys <paramref name="keymap"/> gives <paramref name="action"/>,
    /// for a menu made away from a window's registry (a list's, a diff's Settings).</summary>
    public static void ShowKeys(MenuItem item, Keymap keymap, string action)
    {
        item.InputGesture = GestureOf(keymap, action);
        string? keys = item.InputGesture is { } gesture ? KeyWords.Of(gesture.Key, gesture.KeyModifiers)
            : keymap.ShortcutsFor(action).FirstOrDefault() is { Second: not null } chord ? KeyWords.Of(chord) : null;
        string? mouse = keymap.MouseShortcutsFor(action) is { Count: > 0 } gestures ? KeyWords.Of(gestures[0]) : null;
        if ((item.InputGesture is null && keys is not null) || mouse is not null)
        {
            ShowText(item, Joined(keys, mouse)!);
        }
    }

    /// <summary>The action whose keys run this one: another's where it shares them (<see cref="IdeAction.KeysOf"/>), else its own.</summary>
    private string KeysOf(string id) => byId.GetValueOrDefault(id)?.KeysOf?.Invoke() ?? id;

    /// <summary>A chord or a mouse shortcut in an item's shortcut column ("⌘E, C", "F12, ⌘Click"): a KeyGesture holds one
    /// keystroke, so the text Fluent's item draws its gesture with is given them. macOS's menu bar gets neither, since a
    /// key equivalent there would take the chord's first key before the window could wait for its second, and holds no
    /// gesture of the mouse.</summary>
    private static void ShowText(MenuItem item, string shown) => item.TemplateApplied += (_, e) =>
    {
        if (e.NameScope.Find<TextBlock>("PART_InputGestureText") is { } keys)
        {
            keys.Text = shown;
        }
    };

    /// <summary>The actions whose title, group, id or other names have every word typed, those whose title or other name
    /// starts with the query first.</summary>
    public IReadOnlyList<IdeAction> Find(string query)
    {
        string[] words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0)
        {
            return All;
        }
        string typed = query.Trim();
        IEnumerable<string> Names(IdeAction action) => [action.Title, .. action.Words];
        // What an action is named ranks before what it shows (a tool window's tabs), which ranks before its group's words.
        return InMenuOrder([.. All
            .Where(a => words.All(w => Names(a).Any(n => n.Contains(w, StringComparison.OrdinalIgnoreCase))
                || a.Shows.Any(n => n.Contains(w, StringComparison.OrdinalIgnoreCase)) || a.Group.Contains(w, StringComparison.OrdinalIgnoreCase)
                || a.Id.Contains(w, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(a => Names(a).Any(n => n.StartsWith(typed, StringComparison.OrdinalIgnoreCase)) ? 0
                : Names(a).Any(n => words.All(w => n.Contains(w, StringComparison.OrdinalIgnoreCase))) ? 1
                : a.Shows.Any(n => n.StartsWith(typed, StringComparison.OrdinalIgnoreCase)) ? 2
                : a.Shows.Any(n => words.All(w => n.Contains(w, StringComparison.OrdinalIgnoreCase))) ? 3 : 4)
            .ThenBy(a => a.Title.Length)]);
    }

    /// <summary>Null when the action can run in this context, else why not: no action has the id, its work is under way
    /// already, or what it needs is not there.</summary>
    public string? WhyNot(string id, ActionContext context) =>
        !byId.TryGetValue(AppActions.Now(id), out IdeAction? action) ? $"No action is called {id}"
        : work.Of(action.WorkId) is { } under ? ActionWork.Busy(under)
        : action.WhyNot(context);

    /// <summary>Runs an action where it is asked for now; null once it has run, else why it could not.</summary>
    public string? Run(string id) => Run(id, Context());

    /// <summary>Runs an action in a context made before something else took the keys (a menu, a popup); null once it has
    /// run, else why it could not.</summary>
    public string? Run(string id, ActionContext context)
    {
        if (WhyNot(id, context) is { } why)
        {
            return why;
        }
        IdeAction action = byId[AppActions.Now(id)];
        Running?.Invoke(this, (action, context));
        action.Run(context);
        return null;
    }
}
