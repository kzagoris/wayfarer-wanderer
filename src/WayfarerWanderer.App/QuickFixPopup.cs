using Avalonia.Controls;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Editors;
using WayfarerWanderer.App.Shell.Navigation;

namespace WayfarerWanderer.App;

/// <summary>Show Context Actions' list under the caret: the fixes for the problems there first, then the server's other
/// actions, each by its title and its kind; a name typed narrows them, Enter or a click applies the one chosen, Escape
/// leaves.</summary>
public sealed class QuickFixPopup : SearchPopup<QuickFix>
{
    private readonly IReadOnlyList<QuickFix> fixes;

    public QuickFixPopup(IReadOnlyList<QuickFix> fixes)
        : base(fixes.All(f => f.FixesProblem) ? "Quick Fixes" : "Context Actions", "Type to narrow", PopupFrame.Narrow + 60)
    {
        this.fixes = fixes;
        QueryChanged();
    }

    protected override void QueryChanged()
    {
        string typed = Query.Trim();
        Show([.. fixes.Where(f => f.Title.Contains(typed, StringComparison.OrdinalIgnoreCase))], "No action's title holds it");
    }

    protected override Control Row() => HiddenTabsPopup.TabRow<QuickFix>((fix, icon, title, kind) =>
    {
        icon.DataKey = IconKeys.Wand;
        icon.ForegroundKey = fix.FixesProblem ? TokenKeys.Editor_Warning : TokenKeys.TextMuted;
        title.Text = fix.Title;
        kind.Text = fix.KindSaid;
    });
}
