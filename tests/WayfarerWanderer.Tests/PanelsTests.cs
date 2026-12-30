using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Passenger;
using Passenger.Text;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Docking;
using WayfarerWanderer.App.Shell.Editors;
using WayfarerWanderer.App.Shell.Settings;

namespace WayfarerWanderer.Tests;

/// <summary>The window's panels (<see cref="Panels"/>): apart in the frame with a line round each where the theme gives them room, as
/// Cubicle does, and as they were where it gives none.</summary>
// The chosen theme is process-wide.
[Collection(JvmTrustCollection.Name)]
public sealed class PanelsTests
{
    [AvaloniaFact]
    public void CubiclesPanelsStandApartInTheFrameWithALineRoundEach() => InLook("Cubicle", window =>
    {
        DockHost dock = window.ToolDock;
        // With both of the right side's groups open, no tabs stand along the window's edge.
        dock.Show(ToolWindowIds.Structure);
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Rect frame = Placed(window, dock);
        Rect explorer = Placed(window, Pane(window, ToolWindowIds.Explorer));
        Rect build = Placed(window, Pane(window, ToolWindowIds.Build));
        Rect editors = Placed(window, dock.Center!);
        Assert.Equal(4, editors.X - frame.X, 0.5);
        Assert.Equal(4, explorer.X - editors.Right, 0.5);
        Assert.Equal(4, frame.Right - explorer.Right, 0.5);
        Assert.Equal(4, build.Y - editors.Bottom, 0.5);
        Assert.Equal(4, frame.Bottom - build.Bottom, 0.5);
        Assert.Equal(editors.Y, explorer.Y, 0.5);
        Assert.Equal(Colour("Frame"), Assert.IsType<SolidColorBrush>(dock.Background, exactMatch: false).Color);
        // Round the tool window but for its foot, where its tabs hang from a line of their own.
        Border edge = Pane(window, ToolWindowIds.Build).Edge;
        Assert.True(edge.IsEffectivelyVisible);
        Assert.Equal(Hairlines.OpenBelow, edge.BorderThickness);
        Assert.Equal(Colour("PanelEdge"), Assert.IsType<SolidColorBrush>(edge.BorderBrush, exactMatch: false).Color);
        Border strip = Pane(window, ToolWindowIds.Build).GetVisualDescendants().OfType<Border>().Single(b => b.Classes.Contains(StyleClasses.ToolTabStrip));
        Assert.Equal(Placed(window, strip).Y + 1, Placed(window, edge).Bottom, 0.5);
    });

    [AvaloniaFact]
    public void WayfarersOwnPanelsMeetWithNoLine() => InLook(null, window =>
    {
        ToolPane explorer = Pane(window, ToolWindowIds.Explorer);
        Assert.Equal(0, Panels.GetGap(explorer));
        Assert.Equal(0, Assert.IsType<SolidColorBrush>(explorer.Edge.BorderBrush, exactMatch: false).Color.A);
        Assert.DoesNotContain(StyleClasses.Apart, window.ToolDock.Classes);
        Assert.Equal(Colour("Frame"), Colour("StatusBar"));
        Assert.Equal(Colour("TextMuted"), Colour("StatusBar.PausedText"));
    });

    [AvaloniaFact]
    public void SplitEditorsStandApartAndGoBackAsTheThemeDoes() => InLook("Cubicle", window =>
    {
        string folder = TestFolders.Create("wayfarer-panels-");
        try
        {
            string file = Path.Combine(folder, "Main.java");
            File.WriteAllText(file, "class Main {}\n");
            // With no tab the line goes all round, else its tabs stand on it.
            Assert.Equal(Hairlines.Round, window.Splits.Active.Tabs.Edge.BorderThickness);
            window.OpenSource(file);
            Assert.Null(window.Actions.Registry.Run(AppActions.SplitRight));
            Settle(window);
            EditorGroup[] groups = [.. window.Splits.Groups];
            Assert.Equal(2, groups.Length);
            Assert.Equal(4, Between());
            foreach (EditorGroup group in groups)
            {
                Assert.Equal(Hairlines.OpenAbove, group.Tabs.Edge.BorderThickness);
                Assert.Equal(Placed(window, group.Tabs.TabStrip).Bottom - 1, Placed(window, group.Tabs.Edge).Y, 0.5);
                Assert.Equal(Placed(window, group.Dock).Width, group.Tabs.Edge.Bounds.Width, 0.5);
            }
            window.SettingsKept.Update(s => s with { Look = null });
            Settle(window);
            Assert.Equal(1, Between());

            double Between() => Math.Round(Placed(window, groups[1].Dock).X - Placed(window, groups[0].Dock).Right, 1);
        }
        finally
        {
            TestFolders.Delete(folder);
        }
    });

    /// <summary>A theme laid over Cubicle with a frame of its own has the status bar in its own colours, not in Cubicle's blue.</summary>
    [Fact]
    public void AFrameOfItsOwnTakesTheBarWithIt()
    {
        ThemeFile cubicle = File("Cubicle", ("Frame", 0xFF1D2E4E), ("StatusBar", 0xFF2B4470), ("Text", 0xFFFFFFFF));
        ThemeFile laid = ThemeFiles.Over(cubicle, File("Mine", ("Frame", 0xFF101010)));
        Assert.False(ThemeFiles.Gives(laid, "StatusBar"));
        Assert.True(ThemeFiles.Gives(laid, "Text"));
        Assert.True(ThemeFiles.Gives(ThemeFiles.Over(cubicle, File("Mine", ("Text", 0xFF101010))), "StatusBar"));

        static ThemeFile File(string name, params (string Token, uint Argb)[] dark) => new(name, string.Empty, new Dictionary<string, TokenValue>(),
            dark.ToDictionary(t => t.Token, t => (TokenValue)new ColourValue(t.Argb, 1)), new Dictionary<string, TokenValue>());
    }

    private static Color Colour(string token)
    {
        Assert.True(Application.Current!.TryGetResource(ThemeResources.KeyOf(token), ThemeVariant.Dark, out object? found));
        return Assert.IsType<SolidColorBrush>(found, exactMatch: false).Color;
    }

    private static ToolPane Pane(EditorWindow window, string id) =>
        window.ToolDock.GetVisualDescendants().OfType<ToolPane>().Single(p => p.Window?.Id == id && p.IsEffectivelyVisible);

    private static Rect Placed(Window window, Visual part) => new(part.TranslatePoint(default, window)!.Value, part.Bounds.Size);

    private static void InLook(string? look, Action<EditorWindow> check)
    {
        EditorWindow window = EditorApplication.CreateWindow(new TextDocument("class Main {}"));
        (window.Width, window.Height) = (1300, 850);
        window.RequestedThemeVariant = ThemeVariant.Dark;
        window.Show();
        try
        {
            window.SettingsKept.Update(s => s with { Look = look is null ? null : SourcedTheme.BuiltIn(look), Theme = ThemeChoice.Dark });
            Settle(window);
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
