// After Passenger a0fa4317e tests/Passenger.Tests/MenuTests.cs, MIT (notices/Passenger/LICENSE).
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.VisualTree;
using Passenger;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Shell;

namespace WayfarerWanderer.Tests;

/// <summary>Hyprland blurs what is behind a window wherever it is see-through: with its variable set, every popup fills its room
/// with a square frame and casts no shadow; without it, the theme's room, shadow and corners stand.</summary>
public sealed class BlurredPopupsTests
{
    [AvaloniaFact]
    public void UnderHyprlandEveryPopupIsItsFrameAloneAndElsewhereTheThemes()
    {
        Application app = Application.Current!;
        string[] keys = [TokenKeys.MenuShadowRoom, TokenKeys.PopupShadow, TokenKeys.PopupRadius];
        object?[] theirs = [.. keys.Select(key => app.FindResource(key))];
        Assert.NotEqual(default(Thickness), theirs[0]);
        MenuItem more = new() { Header = "More", ItemsSource = (MenuItem[])[new MenuItem { Header = "Inner" }] };
        ContextMenu menu = new() { ItemsSource = (MenuItem[])[new MenuItem { Header = "Cut" }, more] };
        ComboBox choices = new() { ItemsSource = (string[])["Debug", "Release"] };
        MenuItem rename = new() { Header = "Rename" };
        Button button = new() { Content = "More", Flyout = new MenuFlyout { Items = { rename } }, ContextMenu = menu };
        ToolTip.SetTip(button, "Says more");
        Window apart = new() { Width = 500, Height = 400, Content = new StackPanel { Children = { choices, button } } };
        apart.Show();
        try
        {
            BlurredPopups.Follow(app, "v0.57.2_1766900000");
            Assert.All(keys.Zip(theirs), pair => Assert.NotEqual(pair.Second, app.FindResource(pair.First)));
            menu.Open(button);
            Settle();
            Fills("a menu", menu);
            more.Open();
            Settle();
            Fills("a submenu", more.GetVisualDescendants().OfType<Popup>().Single().Child!);
            menu.Close();
            choices.IsDropDownOpen = true;
            Settle();
            Fills("a drop-down's list", choices.ContainerFromIndex(0)!);
            choices.IsDropDownOpen = false;
            button.Flyout.ShowAt(button);
            Settle();
            Fills("a menu button's list", rename);
            button.Flyout.Hide();
            ToolTip.SetIsOpen(button, true);
            Settle();
            Fills("a tip", apart.GetVisualDescendants().OfType<ToolTip>().Single());
        }
        finally
        {
            BlurredPopups.Follow(app, null);
            apart.Close();
        }
        Assert.Equal(theirs, keys.Select(key => app.FindResource(key)));

        void Settle() => StickyLinesTests.Settle(apart);

        static void Fills(string what, Visual shown)
        {
            OverlayPopupHost host = shown.GetSelfAndVisualAncestors().OfType<OverlayPopupHost>().First();
            Border frame = host.GetVisualDescendants().OfType<Border>().First(b => b.Background is ISolidColorBrush { Color.A: 255 });
            Assert.False(Enumerable.Range(0, frame.BoxShadow.Count).Any(i => frame.BoxShadow[i].Color.A > 0), $"{what} casts a shadow");
            Assert.True(frame.CornerRadius == default, $"{what} has corners of {frame.CornerRadius}");
            Rect drawn = new(frame.TranslatePoint(default, host)!.Value, frame.Bounds.Size);
            Assert.True(Math.Abs(drawn.X) + Math.Abs(drawn.Y) + Math.Abs(drawn.Width - host.Bounds.Width) + Math.Abs(drawn.Height - host.Bounds.Height) < 1,
                $"{what}'s frame is drawn at {drawn} in a popup of {host.Bounds.Size}");
        }
    }

    /// <summary>A menu's shadow, and a menu button's list's, is drawn round its frame, not cut off at the menu's bounds.</summary>
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void AMenusShadowIsDrawnRoundItsFrame(bool isFlyout)
    {
        BlurredPopups.Follow(Application.Current!, null);
        Control menu = isFlyout ? new MenuFlyoutPresenter { ItemsSource = (MenuItem[])[new MenuItem { Header = "Cut" }] } : new ContextMenu { ItemsSource = (MenuItem[])[new MenuItem { Header = "Cut" }] };
        (menu.HorizontalAlignment, menu.VerticalAlignment) = (Avalonia.Layout.HorizontalAlignment.Left, Avalonia.Layout.VerticalAlignment.Top);
        Window window = new() { Width = 300, Height = 200, Content = menu, TransparencyLevelHint = [WindowTransparencyLevel.Transparent] };
        window.Show();
        try
        {
            StickyLinesTests.Settle(window);
            Border frame = menu.GetVisualDescendants().OfType<Border>().First();
            Assert.Contains(Enumerable.Range(0, frame.BoxShadow.Count), i => frame.BoxShadow[i].Color.A > 0);
            Point foot = frame.TranslatePoint(new Point(frame.Bounds.Width / 2, frame.Bounds.Height), window)!.Value;
            Assert.NotEqual(CodeMapTests.Pixel(window, foot + new Point(0, 60)), CodeMapTests.Pixel(window, foot + new Point(0, 4)));
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>A popup over the window (Go to File) stands square too, and an empty variable is no Hyprland.</summary>
    [AvaloniaFact]
    public void ACardOverTheWindowIsSquareAndAnEmptyVariableIsNoHyprland()
    {
        Application app = Application.Current!;
        object? radius = app.FindResource(TokenKeys.PopupRadius);
        BlurredPopups.Follow(app, string.Empty);
        Assert.Equal(radius, app.FindResource(TokenKeys.PopupRadius));
        Border card = new() { Classes = { StyleClasses.Popup } };
        Window window = new() { Content = card };
        window.Show();
        try
        {
            BlurredPopups.Follow(app, "one");
            StickyLinesTests.Settle(window);
            Assert.Equal(default, card.CornerRadius);
            Assert.DoesNotContain(Enumerable.Range(0, card.BoxShadow.Count), i => card.BoxShadow[i].Color.A > 0);
        }
        finally
        {
            BlurredPopups.Follow(app, null);
            window.Close();
        }
    }
}
