// From Passenger 87363144 src/Passenger.App/ActionButtons.cs, MIT (notices/Passenger/LICENSE).
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;

namespace WayfarerWanderer.App.Shell;

/// <summary>A button that runs one of the window's actions (the toolbar's Build, Run, Debug, Stop): a click asks for the
/// action as its keys do, it greys as its action does, its tip saying why (<see cref="Follow"/>), and from the moment its
/// work begins until it is done the button shows it, a ring turning round its icon and its tip saying the stage. One call
/// per button, so a new button gets it all.</summary>
public static class ActionButtons
{
    /// <summary>How far the ring stands out from the icon it surrounds on every side.</summary>
    private const double RingOutset = 5;

    /// <summary>The id of the action a button runs, as <see cref="Bind"/> set it.</summary>
    public static readonly AttachedProperty<string?> ActionProperty =
        AvaloniaProperty.RegisterAttached<Button, string?>("Action", typeof(ActionButtons));

    public static string? GetAction(Button button) => button.GetValue(ActionProperty);

    /// <summary>Set on a button from the moment its action's work begins until it is done.</summary>
    private static readonly AttachedProperty<bool> WorkingProperty =
        AvaloniaProperty.RegisterAttached<Control, bool>("Working", typeof(ActionButtons));

    /// <summary>Whether the button shows its action's work under way.</summary>
    public static bool IsWorking(Control button) => button.GetValue(WorkingProperty);

    /// <summary>The buttons bound to each window's actions (<see cref="Bind"/>), which <see cref="Follow"/> greys.</summary>
    private static readonly ConditionalWeakTable<ActionRegistry, List<(Button Button, string Id)>> Bound = [];

    /// <summary>What each button hears of the actions' work by, for <see cref="Forget"/> to take away.</summary>
    private static readonly ConditionalWeakTable<Button, EventHandler<WorkChange>> Followed = [];

    /// <summary>Lets go of the buttons in a page that is taken away for good: the actions, which outlive it, neither grey them nor hold them any more.</summary>
    public static void Forget(Avalonia.LogicalTree.ILogical within, ActionRegistry actions)
    {
        HashSet<Button> gone = [.. Avalonia.LogicalTree.LogicalExtensions.GetLogicalDescendants(within).OfType<Button>()];
        if (Bound.TryGetValue(actions, out List<(Button Button, string Id)>? bound)) bound.RemoveAll(one => gone.Contains(one.Button));
        foreach (Button button in gone)
        {
            if (!Followed.TryGetValue(button, out EventHandler<WorkChange>? heard)) continue;
            actions.Work.Changed -= heard;
            Followed.Remove(button);
        }
    }

    /// <summary>The buttons there are to grey, for a test of what is let go of.</summary>
    internal static int CountOf(ActionRegistry actions) => Bound.TryGetValue(actions, out var bound) ? bound.Count : 0;

    /// <summary>Makes the button run the action through <paramref name="request"/> (the window's, which says why one cannot
    /// run) and show its work, its tip naming the action's keys (<see cref="ActionTips"/>).</summary>
    public static void Bind(Button button, string id, ActionRegistry actions, Func<string, bool> request)
    {
        button.Click += (_, _) => request(id);
        ActionTips.Set(button, id, ToolTip.GetTip(button) as string ?? actions[id]?.Title ?? id);
        Greys(button, id, actions);
    }

    /// <summary>Has a button that asks for its action its own way (a tool window's, made by <see cref="ToolButtons.Of(string, string, string, Action{string})"/>,
    /// its tip naming the action's keys already) grey as the action does and show its work, as a bound one does.</summary>
    public static void Greys(Button button, string id, ActionRegistry actions)
    {
        ToolTip.SetShowOnDisabled(button, true);
        Show(button, id, actions);
        Bound.GetOrCreateValue(actions).Add((button, id));
        if (!IsWorking(button))
        {
            Grey(button, id, actions, actions.Context());
        }
    }

    /// <summary>Each button bound to the window's actions greyed as its action is now, in the window's context, its tip
    /// saying why after its name and keys (<see cref="ToolButtons.Grey"/>), set only where that changed: the one way a
    /// bound button greys, asked again as what greys an action changes. One whose action's work is under way keeps its
    /// ring and stage until the work ends.</summary>
    public static void Follow(ActionRegistry actions)
    {
        if (!Bound.TryGetValue(actions, out List<(Button Button, string Id)>? bound))
        {
            return;
        }
        ActionContext context = actions.Context();
        foreach ((Button button, string id) in bound)
        {
            if (IsWorking(button))
            {
                continue;
            }
            Grey(button, id, actions, context);
        }
    }

    private static void Grey(Button button, string id, ActionRegistry actions, ActionContext context)
    {
        string? why = actions.WhyNot(id, context);
        if (button.IsEnabled != (why is null) || !Equals(ToolButtons.WhyGreyed(button), why))
        {
            ToolButtons.Grey(button, why, ActionTips.Of(button));
        }
    }

    /// <summary>Marks a tool window's button as running an action it asks for its own way, so the window shows that
    /// action's work on it (<see cref="ShowMarked"/>).</summary>
    public static void Mark(Button button, string id) => button.SetValue(ActionProperty, id);

    /// <summary>Shows each marked button's action's work on it, in what a window hosts.</summary>
    public static void ShowMarked(Avalonia.LogicalTree.ILogical within, ActionRegistry actions)
    {
        foreach (Button button in Avalonia.LogicalTree.LogicalExtensions.GetLogicalDescendants(within).OfType<Button>().ToList())
        {
            if (GetAction(button) is { } id)
            {
                Show(button, id, actions);
            }
        }
    }

    /// <summary>Has the button show its action's work: a ring round its icon and the stage in its tip while it works.</summary>
    private static void Show(Button button, string id, ActionRegistry actions)
    {
        button.SetValue(ActionProperty, id);
        string? tip = ToolTip.GetTip(button) as string;
        void Show()
        {
            Working? under = actions.Work.Of(actions[id]?.WorkId ?? id);
            button.SetValue(WorkingProperty, under is not null);
            // A tip naming the action's keys names those of the keymap in force now.
            string? words = ActionTips.Of(button) ?? tip;
            ToolTip.SetTip(button, under is null ? ToolButtons.Refusing(button, words) : $"{words}: {under.Stage}");
            Ring(button, under is not null);
            if (under is null && Bound.TryGetValue(actions, out var bound) && bound.Contains((button, id)))
            {
                Grey(button, id, actions, actions.Context());
            }
        }
        void Heard(object? sender, WorkChange change)
        {
            if (change.Work.Id == (actions[id]?.WorkId ?? id))
            {
                Show();
            }
        }
        actions.Work.Changed += Heard;
        // A button marked again hears twice, as it did: both go with it.
        Followed.AddOrUpdate(button, Followed.TryGetValue(button, out EventHandler<WorkChange>? before) ? before + Heard : Heard);
        if (actions.Work.Of(actions[id]?.WorkId ?? id) is not null)
        {
            Show();
        }
    }

    /// <summary>Shows a ring turning round a button's icon, or takes it away: over the icon, standing out past it without
    /// growing the button, so nothing beside it moves. A working action's button shows it (<see cref="Bind"/>), as does a
    /// button while background checking runs.</summary>
    public static void Ring(Button button, bool on)
    {
        if (on && button.Content is Control icon and not Panel { Children: [_, WorkingRing] })
        {
            // Over the icon, standing out past it without growing the button, so nothing on the toolbar moves.
            WorkingRing ring = new() { Margin = new Thickness(-RingOutset), HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch };
            button.Content = null;
            button.Content = new Panel { Children = { icon, ring } };
        }
        else if (!on && button.Content is Panel { Children: [Control own, WorkingRing] } shown)
        {
            shown.Children.Clear();
            button.Content = own;
        }
    }
}
