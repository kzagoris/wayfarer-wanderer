using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Passenger;
using Passenger.Text;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Shell;

namespace WayfarerWanderer.Tests;

/// <summary>A menu is as wide as its commands and their keys need, a name in it giving way (<see cref="MenuRows"/>, after
/// Passenger's MenuTests), and what opens in a popup shows the arrow.</summary>
public sealed class MenuRowsTests
{
    private static readonly string LongName = $"Run '{string.Concat(Enumerable.Repeat("A_long_name_", 12))}' Until Failure";

    /// <summary>A context menu, a flyout and a submenu of each stop at one width for a name, which gives way inside them, and
    /// stand wider where a command's own words and keys need it, both whole.</summary>
    [AvaloniaFact]
    public void AMenuStopsAtOneWidthForANameAndGrowsForItsCommands()
    {
        Border asked = new() { Background = Brushes.Transparent };
        Window window = new() { Width = 1400, Height = 500, Content = asked };
        window.Show();
        try
        {
            double named = (double)window.FindResource("Passenger.MenuWidth")!;
            foreach (bool wide in (bool[])[false, true])
            {
                ContextMenu context = new() { ItemsSource = Items(wide).Append(Holding(wide)).ToArray() };
                context.Open(asked);
                Holds(context, wide);
                Holds(Submenu(context.Items.OfType<MenuItem>().Last()), wide);
                context.Close();
                MenuFlyout flyout = new() { ItemsSource = Items(wide).Append(Holding(wide)).ToArray() };
                flyout.ShowAt(asked);
                Settle(window);
                Holds(window.GetVisualDescendants().OfType<MenuFlyoutPresenter>().First(p => p.IsEffectivelyVisible), wide);
                Holds(Submenu(flyout.ItemsSource!.OfType<MenuItem>().Last()), wide);
                flyout.Hide();
                Settle(window);
            }

            void Holds(Control menu, bool wide)
            {
                Settle(window);
                MenuRows rows = menu.GetVisualDescendants().OfType<MenuRows>().First();
                MenuItem[] items = [.. rows.Children.OfType<MenuItem>()];
                Assert.True(wide ? rows.Bounds.Width > named : Math.Abs(rows.Bounds.Width - named) <= 1, $"{menu} stands {rows.Bounds.Width} wide, where a name alone takes {named}");
                string shown = Shown(Title(items[0]));
                Assert.Contains("…", shown);
                Assert.EndsWith("' Until Failure", shown);
                Assert.All(items.Skip(1).Where(i => i.InputGesture is not null), item => Assert.False(Cut(Title(item)) || Cut(Keys(item)), $"{Shown(Title(item))} {Shown(Keys(item)!)}"));
            }
        }
        finally
        {
            window.Close();
        }

        static MenuItem[] Items(bool wide) => wide ? [new MenuItem { Header = LongName }, Command()] : [new MenuItem { Header = LongName }];

        static MenuItem Holding(bool wide) => new() { Header = "More", ItemsSource = Items(wide) };

        Control Submenu(MenuItem item)
        {
            item.Open();
            Settle(window);
            return item.GetVisualDescendants().OfType<Popup>().Single().Child!;
        }
    }

    /// <summary>No menu of the main menu cuts a command's title or its keys in a small window.</summary>
    [AvaloniaFact]
    public void NoMenuOfTheMainMenuCutsATitleOrItsKeysInASmallWindow()
    {
        EditorWindow window = EditorApplication.CreateWindow(new TextDocument("class Main {}"));
        window.Show();
        (window.Width, window.Height) = (640, 900);
        try
        {
            List<string> cut = [];
            foreach (MenuEntry entry in window.MainMenuEntries)
            {
                MenuItem menu = window.MainMenuNamed(entry.Title!);
                ContextMenu shown = new();
                foreach (object? item in menu.Items.ToList())
                {
                    menu.Items.Remove(item);
                    shown.Items.Add(item);
                }
                shown.Open(window.Editor);
                Settle(window);
                MenuItem[] rows = [.. shown.GetVisualDescendants().OfType<MenuRows>().First().Children.OfType<MenuItem>()];
                Assert.NotEmpty(rows);
                cut.AddRange(rows.Where(item => Cut(Title(item)) || Cut(Keys(item))).Select(item => $"{entry.Title}: {Shown(Title(item))} {(Keys(item) is { } keys ? Shown(keys) : "")}"));
                shown.Close();
                Settle(window);
            }
            Assert.True(cut.Count == 0, string.Join("; ", cut));
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>In a window narrower than a menu's words and keys, the keys end first and a title only once they have no room;
    /// as the window widens both stand whole again.</summary>
    [AvaloniaFact]
    public void AMenuShortOfRoomEndsItsKeysBeforeATitle()
    {
        Border asked = new() { Background = Brushes.Transparent };
        Window window = new() { Width = 1200, Height = 300, Content = asked };
        window.Show();
        try
        {
            double whole = 0;
            foreach ((double less, bool keysCut, bool titleCut) in ((double, bool, bool)[])[(0, false, false), (30, true, false), (400, true, true), (0, false, false)])
            {
                window.Width = less == 0 ? 1200 : whole - less;
                Settle(window);
                ContextMenu menu = new() { ItemsSource = new[] { Command(), new MenuItem { Header = "One.java" } } };
                menu.Open(asked);
                Settle(window);
                MenuItem item = menu.Items.OfType<MenuItem>().First();
                Border frame = menu.GetVisualDescendants().OfType<Border>().First(b => b.BoxShadow.Count > 0);
                double left = frame.TranslatePoint(default, window)!.Value.X;
                whole = less == 0 ? frame.Bounds.Width + menu.Margin.Left + menu.Margin.Right : whole;
                Assert.True((Cut(Keys(item)), Cut(Title(item))) == (keysCut, titleCut) && left >= -0.5 && left + frame.Bounds.Width <= window.Width + 0.5,
                    $"In {window.Width} the menu, {frame.Bounds.Width} wide at {left}, shows '{Shown(Title(item))}' with '{Shown(Keys(item)!)}'");
                menu.Close();
                Settle(window);
            }
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>A menu over the editor's text (its I-beam), its submenu and a flyout over a control with the hand show the
    /// arrow, while a field and a link in the flyout show their own.</summary>
    [AvaloniaFact]
    public void ThePointerOverAPopupIsTheArrowWhateverItWasOpenedOver()
    {
        TextBox text = new() { Text = "words", Height = 60 };
        Border hand = new() { Background = Brushes.Transparent, Height = 60, Cursor = new Cursor(StandardCursorType.Hand) };
        Window window = new() { Width = 900, Height = 600, Content = new StackPanel { Children = { text, hand } } };
        window.Show();
        try
        {
            Settle(window);
            MenuItem under = new() { Header = "Under" };
            MenuItem more = new() { Header = "More", ItemsSource = new[] { under } };
            ContextMenu menu = new() { ItemsSource = new[] { more } };
            foreach (Control over in (Control[])[text, hand])
            {
                menu.Open(over);
                Settle(window);
                more.Open();
                Settle(window);
                Assert.Equal("Arrow", $"{more.Cursor}");
                Assert.Equal("Arrow", $"{under.Cursor}");
                menu.Close();
                Settle(window);
            }

            Border words = new() { Background = Brushes.Transparent, Child = new TextBlock { Text = "Words" } };
            TextBox field = new();
            Button link = new() { Classes = { StyleClasses.Link }, Content = "Link" };
            Flyout flyout = new() { Content = new StackPanel { Children = { words, field, link } } };
            flyout.ShowAt(hand);
            Settle(window);
            Assert.Equal("Arrow", $"{words.Cursor}");
            Assert.Contains(field.GetVisualDescendants().OfType<Control>(), part => $"{part.Cursor}" == "Ibeam");
            Assert.Equal("Hand", $"{link.Cursor}");
            flyout.Hide();
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>A command of long words with the longest keys a keymap gives.</summary>
    private static MenuItem Command() => new()
    {
        Header = "Compare the File Shown with Its Version on the Branch It Tracks",
        InputGesture = new KeyGesture(Key.F11, KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Shift | KeyModifiers.Meta),
    };

    private static TextBlock Title(MenuItem item) => item.GetVisualDescendants().OfType<ContentPresenter>().First(p => p.Name == "PART_HeaderPresenter")
        .GetVisualDescendants().OfType<TextBlock>().First();

    private static TextBlock? Keys(MenuItem item) => item.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(t => t.Name == "PART_InputGestureText" && t.IsEffectivelyVisible);

    /// <summary>Whether words end in an ellipsis, or have no room even for that.</summary>
    private static bool Cut(TextBlock? words) => words is { Text.Length: > 0 } && (words.TextLayout.TextLines.Any(line => line.HasCollapsed) || string.IsNullOrWhiteSpace(Shown(words)));

    private static string Shown(TextBlock words) => string.Concat(words.TextLayout.TextLines.SelectMany(l => l.TextRuns).Select(r => r.Text.ToString()));

    private static void Settle(TopLevel shown)
    {
        Dispatcher.UIThread.RunJobs();
        shown.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }
}
