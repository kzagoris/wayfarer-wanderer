using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Passenger;
using Passenger.Text;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Docking;
using WayfarerWanderer.App.Shell.Settings;

namespace WayfarerWanderer.Tests;

/// <summary>A tool window dragged over a place is outlined where it stands once let go there (<see cref="DockHost.LandingOf"/>,
/// after Passenger's WindowArrangementTests), and the foot names every tab it has room for.</summary>
// The chosen theme is process-wide.
[Collection(JvmTrustCollection.Name)]
public sealed class DockLandingTests
{
    /// <summary>What stands as the Explorer is dragged: where from and to, the places showing a window of their own, those with a
    /// window hidden (an edge tab, else a stripe icon), and whether the layout is the wide one.</summary>
    private readonly record struct Landing(ToolAnchor From, ToolAnchor To, ToolAnchor[] Open, ToolAnchor[] Hidden, bool Wide = false);

    private bool leftHeld;

    [AvaloniaTheory]
    [InlineData("Cubicle")]
    [InlineData(null)]
    public void AWindowDraggedToAPlaceIsOutlinedWhereItLands(string? look)
    {
        ToolAnchor[] none = [];
        List<Landing> landings =
        [
            new(ToolAnchor.RightTop, ToolAnchor.BottomLeft, [ToolAnchor.BottomLeft], none),
            new(ToolAnchor.RightTop, ToolAnchor.BottomRight, [ToolAnchor.BottomLeft, ToolAnchor.BottomRight], none),
            new(ToolAnchor.RightTop, ToolAnchor.LeftTop, [ToolAnchor.BottomLeft], none),
            new(ToolAnchor.LeftTop, ToolAnchor.RightBottom, [ToolAnchor.RightTop, ToolAnchor.BottomLeft], none),
            new(ToolAnchor.LeftTop, ToolAnchor.RightTop, [ToolAnchor.RightTop, ToolAnchor.RightBottom, ToolAnchor.BottomLeft], none),
            new(ToolAnchor.RightTop, ToolAnchor.LeftTop, none, [ToolAnchor.LeftBottom]),
            new(ToolAnchor.LeftTop, ToolAnchor.BottomRight, none, [ToolAnchor.BottomLeft]),
            new(ToolAnchor.BottomLeft, ToolAnchor.RightBottom, none, [ToolAnchor.BottomRight]),
            new(ToolAnchor.RightTop, ToolAnchor.BottomLeft, none, [ToolAnchor.BottomLeft], Wide: true),
            new(ToolAnchor.RightTop, ToolAnchor.BottomLeft, [ToolAnchor.LeftTop], none, Wide: true),
        ];
        foreach (ToolAnchor to in Enum.GetValues<ToolAnchor>())
        {
            ToolAnchor from = to is ToolAnchor.RightTop or ToolAnchor.RightBottom or ToolAnchor.BottomRight ? ToolAnchor.LeftTop : ToolAnchor.RightTop;
            // A strip that closes as its place opens, one that stands as the place left closes, and none.
            landings.AddRange([new(from, to, none, [to]), new(from, to, none, [from]), new(from, to, none, none)]);
        }
        InLook(look, window =>
        {
            List<string> astray = [.. landings.Select(landing => Outlined(window, landing)).OfType<string>()];
            Assert.True(astray.Count == 0, $"A window dragged is outlined where it does not land:\n{string.Join('\n', astray)}");
        });
    }

    /// <summary>Under titled tabs each window opened in the bottom place adds its tab to the foot, whole while there is room.</summary>
    [AvaloniaFact]
    public void TheFootNamesEveryTabItHasRoomForAsWindowsOpenThere() => InLook("Cubicle", window =>
    {
        DockHost dock = window.ToolDock;
        window.Width = 1900;
        Dictionary<string, DockedWindow> placed = Closed(dock, ToolAnchor.LeftTop);
        string[] opened = [ToolWindowIds.Build, ToolWindowIds.Problems, ToolWindowIds.Find, ToolWindowIds.Git, ToolWindowIds.Terminal];
        foreach ((int order, string id) in opened.Index())
        {
            placed[id] = new DockedWindow(ToolAnchor.BottomLeft, order, false) { Closed = true };
        }
        dock.Apply(dock.Capture() with { Windows = placed });
        foreach ((int before, string id) in opened.Index())
        {
            dock.Show(id);
            Settle(window);
            if (before == 0)
            {
                // One window alone at a place has no tab there.
                continue;
            }
            FittingTabs foot = Pane(window, id).GetVisualDescendants().OfType<FittingTabs>().Single(t => t.IsEffectivelyVisible);
            Assert.Equal(before + 1, foot.Tabs.Count());
            Assert.DoesNotContain(foot.Tabs, foot.IsGone);
        }
    });

    /// <summary>What is wrong with the outline of the Explorer dragged by its header; null where it is the place it lands in.</summary>
    private string? Outlined(EditorWindow window, Landing landing)
    {
        (ToolAnchor from, ToolAnchor to, ToolAnchor[] open, ToolAnchor[] hidden, bool wide) = landing;
        DockHost dock = window.ToolDock;
        dock.Wide = wide ? WideLayout.Always : WideLayout.Never;
        // Every other window is closed, under stripe icons at the side the Explorer goes from.
        Dictionary<string, DockedWindow> placed = Closed(dock, from);
        foreach ((ToolAnchor place, string id) in open.Zip((string[])[ToolWindowIds.Problems, ToolWindowIds.Build, ToolWindowIds.Bookmarks]))
        {
            placed[id] = new DockedWindow(place, 0, true);
        }
        foreach (ToolAnchor place in hidden)
        {
            placed[ToolWindowIds.Structure] = new DockedWindow(place, 1, false);
        }
        placed[ToolWindowIds.Explorer] = new DockedWindow(from, 0, true);
        dock.Apply(dock.Capture() with { Windows = placed });
        Settle(window);
        Rect frame = Placed(window, dock);
        Rect editors = Placed(window, dock.Center!);
        Point at = to switch
        {
            ToolAnchor.BottomLeft => new Point(frame.X + frame.Width * 0.3, frame.Y + frame.Height * 0.85),
            ToolAnchor.BottomRight => new Point(frame.X + frame.Width * 0.7, frame.Y + frame.Height * 0.85),
            ToolAnchor.LeftTop or ToolAnchor.LeftBottom => new Point(editors.X + 40, frame.Y + frame.Height * (to == ToolAnchor.LeftTop ? 0.2 : 0.6)),
            _ => new Point((open.Contains(ToolAnchor.RightTop) ? editors.Right + frame.Right : 2 * editors.Right - 80) / 2, frame.Y + frame.Height * (to == ToolAnchor.RightTop ? 0.2 : 0.6)),
        };
        TextBlock title = Pane(window, ToolWindowIds.Explorer).GetVisualDescendants().OfType<TextBlock>().First(t => t.Classes.Contains(StyleClasses.ToolTitle));
        // Never pressed twice at one point, which would be a double click.
        Rect named = Placed(window, title);
        Point held = named.Center.WithX(leftHeld ? named.Right - 4 : named.Left + 4);
        leftHeld = !leftHeld;
        window.MouseMove(held);
        window.MouseDown(held, MouseButton.Left);
        window.MouseMove(held + new Point(20, 20));
        window.MouseMove(at);
        Settle(window);
        // The outline is drawn two pixels inside the place.
        Rect outline = dock.GetVisualDescendants().OfType<DropOverlay>().SingleOrDefault(lit => lit.IsVisible) is { } overlay
            ? Placed(window, overlay.Children.OfType<Border>().First()).Inflate(2) : default;
        window.MouseUp(at, MouseButton.Left);
        Settle(window);
        Rect landed = Placed(window, Pane(window, ToolWindowIds.Explorer));
        bool fits = Math.Abs(outline.Left - landed.Left) <= 1 && Math.Abs(outline.Top - landed.Top) <= 1
            && Math.Abs(outline.Right - landed.Right) <= 1 && Math.Abs(outline.Bottom - landed.Bottom) <= 1;
        return fits && dock[ToolWindowIds.Explorer].Anchor == to ? null
            : $"{from} to {to}{(wide ? ", wide" : "")}, open [{string.Join(' ', open)}], hidden [{string.Join(' ', hidden)}]: outlined at {outline}, landed in {dock[ToolWindowIds.Explorer].Anchor} at {landed}";
    }

    private static Dictionary<string, DockedWindow> Closed(DockHost dock, ToolAnchor at) =>
        dock.Windows.Index().ToDictionary(w => w.Item.Id, w => new DockedWindow(at, w.Index + 2, false) { Closed = true });

    private static ToolPane Pane(EditorWindow window, string id) =>
        window.ToolDock.GetVisualDescendants().OfType<ToolPane>().Single(p => p.Window?.Id == id && p.IsEffectivelyVisible);

    private static Rect Placed(Window window, Visual part) => new(part.TranslatePoint(default, window)!.Value, part.Bounds.Size);

    private static void InLook(string? look, Action<EditorWindow> check)
    {
        EditorWindow window = EditorApplication.CreateWindow(new TextDocument("class Main {}"));
        (window.Width, window.Height) = (1300, 850);
        window.Show();
        try
        {
            window.SettingsKept.Update(s => s with { Look = look is null ? null : SourcedTheme.BuiltIn(look) });
            Settle(window);
            Assert.Equal(look is not null, window.ToolDock.TitledTabs);
            check(window);
        }
        finally
        {
            window.SettingsKept.Update(_ => new AppSettings());
            window.Close();
            Themes.Apply(Application.Current!, null, null);
        }
    }

    private static void Settle(TopLevel shown)
    {
        for (int i = 0; i < 3; i++)
        {
            Dispatcher.UIThread.RunJobs();
            shown.UpdateLayout();
        }
    }
}
