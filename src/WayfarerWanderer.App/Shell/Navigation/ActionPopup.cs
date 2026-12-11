// From Passenger 72f86ac4 src/Passenger.App/Navigation/ActionPopup.cs, MIT (notices/Passenger/LICENSE).
// Taken from v0.5.1: a greyed row says why in its tip (8d1489e12). Left at the stamp: the move to Words.
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace WayfarerWanderer.App.Shell.Navigation;

/// <summary>Find Action: every action by name, narrowed as words are typed, those that can run where it was opened before
/// those greyed, each part in its order (the recently run ones leading while nothing is typed), each with its group and
/// shortcuts and greyed where it cannot run; Enter or a double-click runs the chosen one, Escape gives up.</summary>
public sealed class ActionPopup : SearchPopup<IdeAction>
{
    private readonly ActionRegistry actions;
    private readonly ActionContext context;
    private readonly IReadOnlyList<string> recent;

    public ActionPopup(ActionRegistry actions, ActionContext context, IReadOnlyList<string> recent, string? initialQuery = null)
        : base("Actions", "Type an action's name", PopupFrame.Wide, initialQuery)
    {
        this.actions = actions;
        this.context = context;
        this.recent = recent;
        QueryChanged();
    }

    /// <summary>The context the actions are listed and run in: where the keys were as the popup opened.</summary>
    public ActionContext Context => context;

    protected override void QueryChanged()
    {
        if (actions is null)
        {
            return;
        }
        IReadOnlyList<IdeAction> found = actions.Find(Query);
        // What can run now first, each part in the order the words found it, or by group with nothing typed.
        ILookup<bool, IdeAction> runs = found.ToLookup(action => actions.WhyNot(action.Id, context) is null);
        IEnumerable<IdeAction> runnable = runs[true];
        if (Query.Trim().Length == 0)
        {
            runnable = [.. recent.Select(id => runs[true].FirstOrDefault(a => a.Id == id)).OfType<IdeAction>(), .. runs[true].Where(a => !recent.Contains(a.Id))];
        }
        Show([.. runnable, .. runs[false]], "No actions match");
    }

    /// <summary>An action's row: its title, greyed where it cannot run, its group, and its shortcuts at the right.</summary>
    protected override Control Row()
    {
        TextBlock title = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        TextBlock group = new() { Classes = { StyleClasses.Caption }, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(Gaps.Wide, 0, 0, 0) };
        group.Classes.Add(StyleClasses.Muted);
        // Its keys stay whole, a shortcut cut short naming none.
        TextBlock keys = ListRow.DetailText();
        ShrinkingRow.SetKeepsWidth(keys, true);
        // Transparent so the pointer anywhere along the row meets its tip.
        ShrinkingRow row = new() { Height = ListRow.Height, Margin = ListRow.Inset, Background = Brushes.Transparent, Children = { title, group, keys } };
        return row.Showing<IdeAction>(action =>
        {
            title.Text = action.TitleWhere(context);
            // Listed, so it can be found, but greyed: it cannot run here.
            string? why = actions.WhyNot(action.Id, context);
            title.Classes.Set(StyleClasses.Muted, why is not null);
            // Greyed, it says why in its tip, as every greyed action does.
            ToolTip.SetTip(row, why);
            group.Text = action.Group;
            keys.Text = actions.ShortcutsShown(action.Id) ?? string.Empty;
        });
    }
}
