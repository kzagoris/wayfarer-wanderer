using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.ToolWindows;

namespace WayfarerWanderer.App;

/// <summary>The programs of the Run or Debug window side by side, a page each with a console of its own: the first is the one Run
/// and Debug start their program in, and is always there; each copy started beside it has another, under its own tab. The tabs
/// stand in the window's header and show only while there is more than one. After Passenger's Run window, whose copies
/// each have a tab beside the console Run itself uses.</summary>
public sealed class ProgramPages<TPage> : Panel
    where TPage : Control
{
    private readonly List<(TPage Page, TextBlock Name, PathIcon Mark)> pages = [];

    /// <summary>How each program does, in the words of its tab's tip.</summary>
    private readonly Dictionary<TPage, string> tips = [];
    private readonly Func<TPage> make;

    /// <param name="make">Makes a page.</param>
    /// <param name="name">What the first page is called until a program runs in it.</param>
    public ProgramPages(Func<TPage> make, string name)
    {
        this.make = make;
        Main = Shown = Add(name);
        Tabs.Choice = Main;
        Tabs.Chosen += (_, page) =>
        {
            Show(page);
            Chosen?.Invoke(page);
        };
    }

    /// <summary>The page of the program that Run or Debug starts.</summary>
    public TPage Main { get; }

    /// <summary>The page shown.</summary>
    public TPage Shown { get; private set; }

    /// <summary>All of them, the first one's first.</summary>
    public IReadOnlyList<TPage> All => [.. pages.Select(page => page.Page)];

    /// <summary>The pages' tabs, for the window's header.</summary>
    public ToolTabs.Strip<TPage> Tabs { get; } = new() { VerticalAlignment = VerticalAlignment.Center };

    /// <summary>The names on the tabs, in their order.</summary>
    public IReadOnlyList<string> Names => [.. pages.Select(page => page.Name.Text ?? string.Empty)];

    /// <summary>The person chose a page by its tab.</summary>
    public event Action<TPage>? Chosen;

    /// <summary>The × of a copy's tab was pressed: who runs the program ends it, and takes the page away.</summary>
    public event Action<TPage>? CloseAsked;

    /// <summary>Adds a page behind the others, not shown yet.</summary>
    public TPage Add(string name)
    {
        TPage page = make();
        page.IsVisible = pages.Count == 0;
        PathIcon mark = new() { Width = 10, Height = 10, IsVisible = false, VerticalAlignment = VerticalAlignment.Center };
        pages.Add((page, new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center }, mark));
        Children.Add(page);
        LayTabs();
        return page;
    }

    /// <summary>Takes a copy's page away; the first one's is shown where it was the one shown. The first itself stays.</summary>
    public void Remove(TPage page)
    {
        int index = pages.FindIndex(one => one.Page == page);
        if (index <= 0) return;
        pages.RemoveAt(index);
        tips.Remove(page);
        Children.Remove(page);
        LayTabs();
        if (Shown == page) Show(Main);
    }

    public void Show(TPage page)
    {
        if (!pages.Any(one => one.Page == page)) return;
        Shown = page;
        foreach ((TPage each, _, _) in pages) each.IsVisible = each == page;
        ShowMainTab();
        Tabs.Choice = page;
    }

    /// <summary>The first page has no tab beside the copies' while nothing ran in it, unless it is the one shown.</summary>
    private void ShowMainTab()
    {
        if (pages.Count > 0) Tabs[pages[0].Page].IsVisible = pages[0].Mark.IsVisible || Shown is null || Shown == pages[0].Page;
    }

    /// <summary>Names a page's tab and says how its program does, for the eye and for a screen reader.</summary>
    public void Tell(TPage page, string name, RunState state, string said)
    {
        int index = pages.FindIndex(one => one.Page == page);
        if (index < 0) return;
        (_, TextBlock words, PathIcon mark) = pages[index];
        words.Text = name;
        mark.IsVisible = state != RunState.None;
        if (state != RunState.None && !Equals(mark.Tag, state))
        {
            mark.Tag = state;
            mark.Bind(PathIcon.DataProperty, mark.GetResourceObservable(RunRows.ShapeOf(state)));
            mark.Bind(TemplatedControl.ForegroundProperty, mark.GetResourceObservable(RunRows.Colour(state)));
        }
        ShowMainTab();
        tips[page] = said.Length == 0 ? name : $"{name}: {said}";
        SayTip(page);
    }

    private void SayTip(TPage page)
    {
        if (!tips.TryGetValue(page, out string? said)) return;
        AutomationProperties.SetName(Tabs[page], said);
        ToolTip.SetTip(Tabs[page], said);
    }

    private void LayTabs()
    {
        // The words and mark of a tab made before go on in the one made now.
        foreach ((_, TextBlock name, _) in pages) (name.Parent as Panel)?.Children.Clear();
        Tabs.Clear();
        foreach ((TPage page, TextBlock name, PathIcon mark) in pages)
        {
            StackPanel title = new() { Orientation = Orientation.Horizontal, Spacing = Gaps.Small, Children = { mark, name } };
            Tabs.Add(page, title, page == pages[0].Page ? null : () => CloseAsked?.Invoke(page), "Stop and Close");
            SayTip(page);
        }
        ShowMainTab();
        if (Shown is { } shown && pages.Any(one => one.Page == shown)) Tabs.Choice = shown;
    }
}
