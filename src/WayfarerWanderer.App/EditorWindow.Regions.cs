// From Passenger fcbf2fbb7 src/Passenger.App/MainWindow.Regions.cs, MIT (notices/Passenger/LICENSE): the window's
// regions in one fixed order, as they stand on the screen, and Next and Previous Region round them - here over
// the editor splits (each its own region, worked in as its editor takes the keys), toolbar, docked
// tool windows, the edges' tabs of hidden ones and the status bar, tool windows taking their keys back to where
// they last had them (ToolWindow.TakeKeys) and the bars to where they last had them here. English literals in
// place of Words.
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using Passenger.Editor;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Docking;
using WayfarerWanderer.App.Shell.Editors;

namespace WayfarerWanderer.App;

/// <summary>The window's regions, which Next Region and Previous Region take the keys round in one order: the
/// toolbar, each banner shown over the window's middle, the left edge's tabs, the tool windows docked on the left, each editor split in its tree order, those
/// on the right, the right edge's tabs, those along the bottom, the bottom edge's tabs, the status bar, and round
/// to the toolbar again. A region where nothing can take the keys (no file open in a split, a status bar with
/// nothing to press, a tool window closed) is passed over, and wrapping goes round both ways. A region entered is told to a screen reader by its name. Works from the
/// terminal and from tool windows; an open popup keeps its keys, and a dialog (its own window) never sees them.</summary>
public sealed partial class EditorWindow
{
    private static readonly ToolAnchor[] RegionLeftPlaces = [ToolAnchor.LeftTop, ToolAnchor.LeftBottom];
    private static readonly ToolAnchor[] RegionRightPlaces = [ToolAnchor.RightTop, ToolAnchor.RightBottom];
    private static readonly ToolAnchor[] RegionBottomPlaces = [ToolAnchor.BottomLeft, ToolAnchor.BottomRight];

    /// <summary>A region: what it is called, the control holding it, and how it takes the keys (false where it
    /// could not).</summary>
    internal sealed record Region(string Name, Control Holder, Func<bool> TakeKeys);

    /// <summary>Where the keys last were in each region's holder, given back on re-entering it.</summary>
    private readonly Dictionary<Control, Control> regionKeys = [];

    private void AddRegions()
    {
        Actions.Registry.Add(new IdeAction(AppActions.NextRegion, "Next Region", "Window", _ => GoRoundRegion(1))
        {
            FromTerminal = true,
            Words = ["Next Pane", "Next Area", "Focus Next"],
        });
        Actions.Registry.Add(new IdeAction(AppActions.PreviousRegion, "Previous Region", "Window", _ => GoRoundRegion(-1))
        {
            FromTerminal = true,
            Words = ["Previous Pane", "Previous Area", "Focus Previous"],
        });
        AddHandler(InputElement.GotFocusEvent, (_, e) =>
        {
            if (e.Source as Control is { } focused)
            {
                RememberRegionFocus(focused);
            }
        }, Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo: true);
        Closed += (_, _) => regionKeys.Clear();
    }

    /// <summary>The regions shown now, in their order.</summary>
    internal List<Region> Regions()
    {
        List<Region> regions = [new("Toolbar", toolbar, () => FirstTakingWithMemory(toolbar))];
        if (TrustBanner.IsVisible && Laid(TrustBanner))
        {
            regions.Add(new(trustBannerTitle.Text ?? "Safe Mode", TrustBanner, () => FirstTakingWithMemory(TrustBanner)));
        }
        foreach (Banner banner in (Banner[])[UnsavedConsoleBanner, GoneBanner])
        {
            if (banner.Said is { } said && Laid(banner))
            {
                Banner shown = banner;
                regions.Add(new(said, shown, () => FirstTakingWithMemory(shown)));
            }
        }
        regions.AddRange(EdgeRegion(ToolAnchor.LeftTop));
        regions.AddRange(ToolDock.ShownAt(RegionLeftPlaces).Where(shown => Laid(shown.Place)).Select(ToolRegion));
        foreach (EditorGroup group in splits.Groups)
        {
            EditorGroup split = group;
            regions.Add(new("Editor", split.Dock, () => TakeSplitKeys(split)));
        }
        regions.AddRange(ToolDock.ShownAt(RegionRightPlaces).Where(shown => Laid(shown.Place)).Select(ToolRegion));
        regions.AddRange(EdgeRegion(ToolAnchor.RightTop));
        regions.AddRange(ToolDock.ShownAt(RegionBottomPlaces).Where(shown => Laid(shown.Place)).Select(ToolRegion));
        regions.AddRange(EdgeRegion(ToolAnchor.BottomLeft));
        if (statusBarFrame is { } statusBar)
        {
            regions.Add(new("Status bar", statusBar, () => FirstTakingWithMemory(statusBar)));
        }
        return regions;

        Region ToolRegion((ToolWindow Window, Control Place) shown) =>
            new(shown.Window.Title, shown.Place, () => shown.Window.TakeKeys(NavigationMethod.Tab));

        Region[] EdgeRegion(ToolAnchor place)
        {
            EdgeTabs? edge = ToolDock.EdgeOf(place);
            return edge is not null && Laid(edge)
                ? [new(edge.Said, edge, () => FirstTakingWithMemory(edge, edge.TakeKeys))]
                : [];
        }

        // A maximised tool window leaves the others, and the editors, no room.
        static bool Laid(Control region) => region.IsEffectivelyVisible && region.Bounds.Width > 0 && region.Bounds.Height > 0;
    }

    /// <summary>Takes the keys <paramref name="step"/> regions on from the one holding them, or from the first (the
    /// last, going back) where none does, passing over a region that cannot take them, wrapping round. An open
    /// popup keeps its keys, so nothing moves while one shows.</summary>
    internal void GoRoundRegion(int step)
    {
        if (SearchShown is not null || asking.IsOpen)
        {
            return;
        }
        List<Region> regions = Regions();
        Visual? focused = FocusManager?.GetFocusedElement() as Visual;
        if (focused is Control held)
        {
            RememberRegionFocus(held);
        }
        int at = focused is null ? -1 : regions.FindIndex(r => r.Holder == focused || r.Holder.IsVisualAncestorOf(focused));
        if (!IsActive && IsVisible)
        {
            Activate();
        }
        for (int tried = 1; tried <= regions.Count; tried++)
        {
            int next = at < 0
                ? (step > 0 ? tried - 1 : regions.Count - tried)
                : (((at + (step * tried)) % regions.Count) + regions.Count) % regions.Count;
            if (regions[next].TakeKeys())
            {
                Announcer?.Tell(regions[next].Name, Urgency.Polite, this);
                return;
            }
        }
    }

    /// <summary>Remembers where the keys were in the region holding <paramref name="focused"/>, so re-entering
    /// that region gives them back there: the toolbar, the status bar, an edge's tabs, a split, or a tool
    /// window (whose own taking already remembers, kept here too).</summary>
    private void RememberRegionFocus(Control focused)
    {
        Control? HolderOf(Control holder) => holder == focused || holder.IsVisualAncestorOf(focused) ? holder : null;
        Control? holder = HolderOf(toolbar)
            ?? (statusBarFrame is { } statusBar ? HolderOf(statusBar) : null)
            ?? focused.FindAncestorOfType<EdgeTabs>(includeSelf: true)
            ?? (splits is { } all ? all.Groups.Select(g => HolderOf(g.Dock)).FirstOrDefault(h => h is not null) : null);
        if (holder is null)
        {
            foreach (ToolWindow window in ToolDock.Windows)
            {
                if (window.IsBuilt && (window.Content == focused || window.Content.IsVisualAncestorOf(focused)))
                {
                    holder = window.Content;
                    break;
                }
            }
        }
        if (holder is not null)
        {
            regionKeys[holder] = focused;
        }
    }

    /// <summary>Takes a split's keys: the split worked in (its file shown at the carets it was left at), then back
    /// to where its keys last were, else to its editor as by Tab, else to the first thing taking them in its
    /// body (a designer's). False where the split has no file to show.</summary>
    private bool TakeSplitKeys(EditorGroup group)
    {
        if (!splits.Groups.Contains(group) || group.Tabs.Active is null)
        {
            return false;
        }
        if (group != splits.Active)
        {
            WorkIn(group);
        }
        if (regionKeys.TryGetValue(group.Dock, out Control? last) && last.IsEffectivelyVisible && last.IsEffectivelyEnabled
            && last.Focusable && last.Focus(NavigationMethod.Tab))
        {
            return true;
        }
        if (FocusEditor(NavigationMethod.Tab))
        {
            return true;
        }
        return FirstTaking(group.Body);
    }

    /// <summary>Gives the keys, as by Tab, to where they last were in <paramref name="area"/> where that is kept
    /// and still takes them, else to the first control along it that takes them, from its left; or by
    /// <paramref name="otherwise"/> where one is given (an edge's own taking).</summary>
    private bool FirstTakingWithMemory(Control area, Func<bool>? otherwise = null)
    {
        if (regionKeys.TryGetValue(area, out Control? last) && area.IsVisualAncestorOf(last) && last.IsEffectivelyVisible
            && last.IsEffectivelyEnabled && last.Focusable && KeyboardNavigation.GetIsTabStop(last)
            && last.Focus(NavigationMethod.Tab))
        {
            return true;
        }
        if ((otherwise?.Invoke() ?? FirstTaking(area)))
        {
            return true;
        }
        // Nothing in the area takes the keys as by Tab (the status bar's widgets stand unfocusable while none
        // shows): the area itself holds them while it is the region entered, as a tool window's view does.
        if (area.Focusable)
        {
            return area.Focus(NavigationMethod.Tab);
        }
        area.Focusable = true;
        area.LostFocus += LetGo;
        if (!area.Focus(NavigationMethod.Tab))
        {
            LetGo(area, new Avalonia.Interactivity.RoutedEventArgs());
            return false;
        }
        return true;

        void LetGo(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
        {
            area.LostFocus -= LetGo;
            area.Focusable = false;
        }
    }

    /// <summary>Gives the keys, as by Tab, to the first control along a bar (<paramref name="area"/>) that takes
    /// them, from its left.</summary>
    private static bool FirstTaking(Control area) => area.GetVisualDescendants().OfType<Control>()
        .Where(c => c.Focusable && c.IsEffectivelyVisible && c.IsEffectivelyEnabled && KeyboardNavigation.GetIsTabStop(c))
        .OrderBy(c => c.TranslatePoint(default, area)?.X ?? double.MaxValue)
        .Any(c => c.Focus(NavigationMethod.Tab));
}
