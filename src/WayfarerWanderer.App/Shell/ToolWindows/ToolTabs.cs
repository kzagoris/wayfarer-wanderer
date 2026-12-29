// From Passenger 9d9a8016f src/Passenger.App/ToolWindows/ToolTabs.cs, MIT (notices/Passenger/LICENSE), with English
// literals in place of Words and the tab made open or closed kept for the windows not yet caught up.
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using Passenger.Editor;

namespace WayfarerWanderer.App.Shell.ToolWindows;

/// <summary>A tool window's tab, in the one look every tool window's tabs have (Shell.axaml's <c>ToggleButton.panelTab</c>:
/// its name, the open one underlined in the accent), a press on the open one leaving it open (<see cref="ChoiceToggle"/>),
/// and a × on one that closes (a search's, a shell's, a history's), shown on the open tab and the one under the pointer; a
/// middle-click closes it too. A window's tabs are a <see cref="Strip{TKey}"/>, but for a list's rows (a session's tab),
/// which the list makes and its model keeps one open. Wherever they stand they give way in a <see cref="Row"/>.</summary>
public static class ToolTabs
{
    /// <summary>The least a tab's name gives way to: a few letters and its ellipsis.</summary>
    private const double NameLeast = 42;

    /// <summary>The room a tab takes beside its name, its padding either side (Shell.axaml's panelTab).</summary>
    private const double TabPadding = Gaps.Wide + Gaps.Wide;

    /// <summary>The room a closable tab's × takes, its 16-pixel square and the gap before it.</summary>
    private const double CloseRoom = 16 + Gaps.Small;

    /// <summary>Tabs Next Tab and Previous Tab step through, and Close Tool Window Tab closes the one shown of, while what
    /// holds them has the keys: a tool window's (<see cref="Strip{TKey}"/>), the Terminal's shells.</summary>
    public interface ITabbed
    {
        /// <summary>Shows the tab <paramref name="step"/> places on from the one shown (back for a negative step), round at
        /// the ends, as a press on it shows it; false where no other tab shows.</summary>
        bool StepTab(int step);

        /// <summary>Closes the tab shown as its × does; false where it has none.</summary>
        bool CloseTab();
    }

    /// <summary>A row of tabs, one open: <see cref="ChoiceRow{TKey}"/>'s tabs, each standing for what it opens, which Next
    /// Tab and Previous Tab step through while its tool window has the keys. Its tabs stand in a <see cref="Row"/> wherever
    /// it is, so short of room they give way on one row, never onto another line, those with no room going whole behind
    /// Hidden Tabs. It shows only while it offers the person something (<see cref="Offers"/>), whatever its owner sets: a lone
    /// tab that closes nothing says only what the window shows below it.</summary>
    public sealed class Strip<TKey> : ChoiceRow<TKey>, ITabbed
        where TKey : notnull
    {
        private readonly Dictionary<TKey, Action> closes = [];

        static Strip() => IsVisibleProperty.OverrideMetadata<Strip<TKey>>(new StyledPropertyMetadata<bool>(coerce: (strip, shown) => shown && ((Strip<TKey>)strip).Offers));

        public Strip()
        {
            HoldIn(Row());
            CoerceValue(IsVisibleProperty);
        }

        protected override void TogglesChanged()
        {
            if (!Keys.Any()) closes.Clear();
            CoerceValue(IsVisibleProperty);
        }

        /// <summary>Whether the tabs shown offer a choice between two or more, or a tab to close.</summary>
        public bool Offers
        {
            get
            {
                List<TKey> shown = [.. Keys.Where(key => this[key].IsVisible)];
                return shown.Count > 1 || shown.Any(closes.ContainsKey);
            }
        }

        public bool StepTab(int step) => StepChoice(step);

        public bool CloseTab()
        {
            if (!HasChoice || !closes.TryGetValue(Choice!, out Action? close))
            {
                return false;
            }
            close();
            return true;
        }

        /// <summary>Adds a tab for <paramref name="key"/>, closed, as <see cref="Tab"/> makes it, named <paramref name="name"/>.</summary>
        public ToggleButton Add(TKey key, object title, Action? close = null, string closeTip = "Close", string? name = null)
        {
            if (close is null)
            {
                closes.Remove(key);
            }
            else
            {
                closes[key] = close;
            }
            ToggleButton tab = Join(key, Tab(title, close, closeTip), name);
            tab.PropertyChanged += (_, e) =>
            {
                if (e.Property == IsVisibleProperty)
                {
                    CoerceValue(IsVisibleProperty);
                }
            };
            return tab;
        }
    }

    /// <summary>A row of tabs, a <see cref="Strip{TKey}"/>'s or a list's in a tool window's header: short of room, tabs with
    /// no room go whole behind Hidden Tabs, the open one staying, and Hidden Tabs at the row's end lists them, each opening
    /// as a press on its tab does.</summary>
    public static ShrinkingRow Row()
    {
        ShrinkingRow row = null!;
        Button hidden = ToolButtons.Of(IconKeys.ChevronDown, "Hidden Tabs", () => ShowHidden(row));
        hidden.Name = "HiddenToolTabs";
        hidden.VerticalAlignment = VerticalAlignment.Center;
        row = new ShrinkingRow { Spacing = Gaps.Hair, HoldsTabs = true, Lister = hidden };
        return row;
    }

    /// <summary>Hidden Tabs' menu: each tab the row has no room for, by its words, opening it as a press on it does, or
    /// greyed as its tab is, saying why (<see cref="ToolButtons.Grey"/>).</summary>
    private static void ShowHidden(ShrinkingRow row)
    {
        if (row.Lister is not { } hidden)
        {
            return;
        }
        ContextMenu menu = new() { Placement = PlacementMode.BottomEdgeAlignedRight };
        foreach (Control gone in row.GoneWhole)
        {
            // The tab itself, or the one a list's presenter holds.
            if ((gone as ToggleButton ?? gone.GetVisualDescendants().OfType<ToggleButton>().FirstOrDefault()) is { } tab)
            {
                menu.Items.Add(ListMenus.Item(Named(tab), () => tab.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)), ToolButtons.WhyGreyed(tab)));
            }
        }
        menu.Open(hidden);
    }

    /// <summary>A tab's words: its string content, else what its text blocks say.</summary>
    private static string Named(ToggleButton tab)
    {
        if (tab.Content is string text)
        {
            return text;
        }
        TextBlock[] said = [.. tab.GetLogicalDescendants().OfType<TextBlock>().Where(words => !string.IsNullOrEmpty(words.Text))];
        return string.Join(" ", said.Select(words => words.Text));
    }

    /// <summary>A tab open or closed as made, for the windows not yet caught up with v0.4.2 that keep their tabs' choice
    /// themselves rather than in a <see cref="Strip{TKey}"/>.</summary>
    public static ToggleButton Tab(object title, bool open, Action? close = null, string closeTip = "Close")
    {
        ToggleButton tab = Tab(title, close, closeTip);
        tab.IsChecked = open;
        return tab;
    }

    public static ToggleButton Tab(object title, Action? close = null, string closeTip = "Close")
    {
        if (close is null)
        {
            return new ChoiceToggle { Classes = { StyleClasses.PanelTab }, [ShrinkingRow.LeastProperty] = TabPadding + NameLeast, Content = title };
        }
        Control name = title as Control ?? new TextBlock { Text = title.ToString(), VerticalAlignment = VerticalAlignment.Center };
        Button button = ToolButtons.Small(IconKeys.Close, closeTip);
        button.Classes.Add(StyleClasses.TabClose);
        button.Margin = new Thickness(Gaps.Small, 0, 0, 0);
        DockPanel.SetDock(button, Dock.Right);
        button.Click += (_, e) =>
        {
            close();
            e.Handled = true;
        };
        ChoiceToggle tab = new()
        {
            Classes = { StyleClasses.PanelTab },
            // Its name gives way before its ×, ending in an ellipsis, down to a few letters, so every tab stays to choose.
            [ShrinkingRow.LeastProperty] = TabPadding + NameLeast + CloseRoom,
            // Given less room than it wants, it takes all of it, its ellipsis where the room ends rather than a letter before.
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Content = new DockPanel { Children = { button, name } },
        };
        // Heard before the toggle, which takes no press but the left button's.
        tab.AddHandler(InputElement.PointerPressedEvent, (_, e) =>
        {
            if (e.GetCurrentPoint(tab).Properties.IsMiddleButtonPressed)
            {
                close();
                e.Handled = true;
            }
        }, RoutingStrategies.Tunnel);
        return tab;
    }
}
