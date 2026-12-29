using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Passenger.Editor;
using Passenger.Text;
using Passenger.Vcs;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Editors;
using WayfarerWanderer.App.Shell.Navigation;
using WayfarerWanderer.App.Shell.Previews;
using WayfarerWanderer.App.Shell.Settings;
using WayfarerWanderer.App.Shell.ToolWindows;
using WayfarerWanderer.App.Shell.Vcs;

namespace WayfarerWanderer.Tests;

/// <summary>Screen reader words, announcements, named controls, and hidden overflow exclusion across Wayfarer's shell
/// (upstream Passenger 8c42aaa7c, 5a6d058e8, 417267b53, ebf34a257).</summary>
public sealed class ScreenReaderWordsTests : IDisposable
{
    private readonly string folder = TestFolders.Create("wayfarer-sr-");

    public void Dispose() => TestFolders.Delete(folder);

    [AvaloniaFact]
    public void RowPeerReportsCheckStateTipHelpAndNotifiesOnToggle()
    {
        ICheckChoice[] choices =
        [
            new TestChoice("Alpha", "First item", true),
            new TestChoice("Beta", "Second item", false),
        ];
        ListBox list = CheckRows.List(choices);
        Window window = new() { Width = 420, Height = 260, Content = list };
        window.Show();
        try
        {
            Settle(window);
            ListBoxItem item = Assert.IsAssignableFrom<ListBoxItem>(list.ContainerFromIndex(0));
            RowPeer peer = Assert.IsType<RowPeer>(ControlAutomationPeer.CreatePeerForElement(item));
            if (OperatingSystem.IsMacOS())
            {
                Assert.Contains("checked", peer.GetName(), StringComparison.Ordinal);
                Assert.Null(peer.GetProvider<IToggleProvider>());
            }
            else
            {
                IToggleProvider toggle = Assert.IsAssignableFrom<IToggleProvider>(peer.GetProvider<IToggleProvider>());
                Assert.Equal(ToggleState.On, toggle.ToggleState);
                List<object?> changes = [];
                peer.PropertyChanged += (_, e) =>
                {
                    if (e.Property == TogglePatternIdentifiers.ToggleStateProperty)
                    {
                        changes.Add(e.NewValue);
                    }
                };
                toggle.Toggle();
                Settle(window);
                Assert.Equal(ToggleState.Off, toggle.ToggleState);
                Assert.Contains(ToggleState.Off, changes);
            }

            AutomationPeer checkPeer = Walk(peer).Single(p => p.GetAutomationControlType() == AutomationControlType.CheckBox);
            Assert.Contains("Alpha", checkPeer.GetName(), StringComparison.Ordinal);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void EditableTableNamesRemoveButtonsByRowAndMovesFocusOnDelete()
    {
        ListTable table = new("Folder", "Remove folder", "None");
        table.Set([], ["/tmp/first", "/tmp/second"]);
        Window window = new() { Width = 500, Height = 260, Content = table };
        window.Show();
        try
        {
            Settle(window);
            Button firstRemove = table.Rows[0].Remove;
            Button secondRemove = table.Rows[1].Remove;
            Assert.Equal("/tmp/first", AutomationProperties.GetHelpText(firstRemove));
            Assert.Equal("/tmp/second", AutomationProperties.GetHelpText(secondRemove));

            Assert.True(firstRemove.Focus(NavigationMethod.Tab));
            firstRemove.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Settle(window);
            Assert.Single(table.Rows);
            Assert.Same(secondRemove, window.FocusManager?.GetFocusedElement());
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void BannerSearchAndDialogErrorsAnnounceToScreenReaders()
    {
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Width = 1000;
        window.Height = 700;
        window.Show();
        try
        {
            Settle(window);
            List<(string Words, AutomationLiveSetting Live)> heard = Listen(window.Announcer);

            // Banner: link help text is banner words, links ordered left-to-right, and text announces politely once stood.
            window.GoneBanner.Say("The open folder was removed.");
            Settle(window);
            window.Announcer.FlushNow();
            Assert.Contains(("The open folder was removed.", AutomationLiveSetting.Polite), heard);

            // Next Region announces the entered region's name and includes visible banners after Toolbar.
            heard.Clear();
            List<EditorWindow.Region> regions = window.Regions();
            Assert.Contains(regions, r => r.Name == "The open folder was removed.");
            window.GoRoundRegion(1);
            Settle(window);
            window.Announcer.FlushNow();
            Assert.Contains(heard, h => h.Live == AutomationLiveSetting.Polite && window.Regions().Any(r => r.Name == h.Words));

            // SearchPopup: announces choice politely once stood, and Down announces next choice assertively.
            File.WriteAllText(Path.Combine(folder, "Order.java"), "class Order {}\n");
            File.WriteAllText(Path.Combine(folder, "OrderLine.java"), "class OrderLine {}\n");
            TextBox field = SearchBox.InPopup("Test search", "Type to search");
            RowList list = new() { ItemsSource = new[] { "Order.java", "OrderLine.java" }, SelectedIndex = 0 };
            ListKeys.Search(field, list);
            Panel host = new() { Children = { new StackPanel { Children = { field, list } } } };
            Window popupHost = new() { Width = 400, Height = 300, Content = host };
            Announcer popupAnnouncer = new(popupHost, host);
            List<(string Words, AutomationLiveSetting Live)> popupHeard = Listen(popupAnnouncer);
            popupHost.Show();
            try
            {
                Settle(popupHost);
                field.Focus();
                Settle(popupHost);
                field.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Down, KeyModifiers = KeyModifiers.None });
                Settle(popupHost);
                popupAnnouncer.FlushNow();
                Assert.Contains(("OrderLine.java, 2 of 2", AutomationLiveSetting.Assertive), popupHeard);
            }
            finally
            {
                popupHost.Close();
            }

            // Dialog refusal via WrappingWords with error class announces assertively in the dialog's own Announcer.
            Window dialog = new() { Width = 400, Height = 200 };
            WrappingWords problem = new() { Classes = { "error" }, IsVisible = false };
            DockPanel page = new() { Children = { problem } };
            dialog.Content = page;
            dialog.Show(window);
            try
            {
                Settle(dialog);
                Announcer? dialogAnnouncer = Announcer.Of(dialog);
                Assert.NotNull(dialogAnnouncer);
                Assert.NotSame(window.Announcer, dialogAnnouncer);
                List<(string Words, AutomationLiveSetting Live)> dialogHeard = Listen(dialogAnnouncer);
                problem.Text = "Folder is not trusted.";
                problem.IsVisible = true;
                Settle(dialog);
                dialogAnnouncer.FlushNow();
                Assert.Contains(("Folder is not trusted.", AutomationLiveSetting.Assertive), dialogHeard);
            }
            finally
            {
                dialog.Close();
            }
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void ControlsCarryAccessibleNamesAndColourPickerWorksByKeyboard()
    {
        Assert.Equal("Divider", AutomationProperties.GetName(new HairlineSplitter()));
        Assert.Equal("Size, sorted descending", ColumnTitles.SortedSaid("Size", descending: true));
        Assert.Equal("Name, sorted ascending", ColumnTitles.SortedSaid("Name", descending: false));

        ShortcutPanel shortcut = new("Second stroke");
        Assert.Equal("Keyboard shortcut", AutomationProperties.GetName(shortcut.First));
        Assert.Same(shortcut.SecondStroke, AutomationProperties.GetLabeledBy(shortcut.Second));

        MarkdownPreview preview = new();
        ScrollViewer previewScroll = preview.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault()
            ?? Assert.IsType<ScrollViewer>(preview.Child);
        Assert.Equal("Markdown preview", AutomationProperties.GetName(previewScroll));

        TextDocument mine = new("b\n");
        DiffView diff = new("Demo.java", FileDiff.Compare("a\n", mine.Snapshot), mine, editable: true, titles: ("HEAD", "Working tree"));
        Assert.Equal("HEAD", AutomationProperties.GetName(diff.Left));
        Assert.Equal("Working tree", AutomationProperties.GetName(diff.Right));

        // ColourPicker sliders expose accessible names, IValueProvider / IRangeValueProvider, and Enter on Cancel leaves colour untouched.
        ColourPicker picker = new(new Argb(0xFF, 0x33, 0x66, 0x99));
        Argb? result = new Argb(0xFF, 0, 0, 0);
        picker.Chosen += (_, chosen) => result = chosen;
        Window window = new() { Width = 360, Height = 360, Content = picker };
        window.Show();
        try
        {
            Settle(window);
            AutomationPeer root = ControlAutomationPeer.CreatePeerForElement(picker);
            AutomationPeer[] sliders = [.. Walk(root).Where(p => p.GetAutomationControlType() == AutomationControlType.Slider)];
            Assert.Equal(["Shade", "Hue", "Opacity"], sliders.Select(s => s.GetName()));
            IRangeValueProvider hue = Assert.IsAssignableFrom<IRangeValueProvider>(sliders[1].GetProvider<IRangeValueProvider>());
            Assert.Equal(210, hue.Value);
            Assert.Equal(360, hue.Maximum);
            hue.SetValue(0);
            Assert.Equal(0, hue.Value);

            Button cancel = picker.GetVisualDescendants().OfType<Button>().Single(b => !b.IsDefault);
            Assert.True(cancel.Focus(NavigationMethod.Tab));
            cancel.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter, KeyModifiers = KeyModifiers.None });
            Settle(window);
            Assert.Null(result);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void PartsRowExcludesHiddenOverflowControlsFromTabOrderAndScreenReader()
    {
        TextBox filter = new() { Width = 200 };
        AutomationProperties.SetName(filter, "Filter");
        Border slot = new() { Child = filter };
        ShrinkingRow.SetGoesWhole(slot, true);
        Button first = new() { Width = 80, Content = "Refresh" };
        Button more = new() { Width = 40, Content = "More" };
        ShrinkingRow row = new() { Lister = more, Children = { first, slot } };
        Window window = new() { Width = 500, Height = 100, Content = row };
        window.Show();
        try
        {
            foreach ((double width, Control expectedShown, Control expectedHidden) in new (double, Control, Control)[]
            {
                (500, filter, more),
                (200, more, filter),
                (500, filter, more),
            })
            {
                window.Width = width;
                Settle(window);
                HashSet<Control> heard = [.. Walk(ControlAutomationPeer.CreatePeerForElement(window)).OfType<ControlAutomationPeer>().Select(p => p.Owner)];
                Assert.Contains(expectedShown, heard);
                Assert.DoesNotContain(expectedHidden, heard);
                Assert.True(first.Focus(NavigationMethod.Tab));
                window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
                Settle(window);
                Assert.Same(expectedShown, window.FocusManager?.GetFocusedElement());
            }
        }
        finally
        {
            window.Close();
        }
    }

    private static List<(string Words, AutomationLiveSetting Live)> Listen(Announcer announcer)
    {
        List<(string Words, AutomationLiveSetting Live)> heard = [];
        AutomationPeer peer = ControlAutomationPeer.CreatePeerForElement(announcer.Region);
        peer.PropertyChanged += (_, e) =>
        {
            if (e.Property == AutomationElementIdentifiers.NameProperty && e.NewValue is string { Length: > 0 } words)
            {
                heard.Add((words, AutomationProperties.GetLiveSetting(announcer.Region)));
            }
        };
        return heard;
    }

    private static IEnumerable<AutomationPeer> Walk(AutomationPeer peer)
    {
        yield return peer;
        foreach (AutomationPeer child in peer.GetChildren())
        {
            foreach (AutomationPeer nested in Walk(child))
            {
                yield return nested;
            }
        }
    }

    private static void Settle(Window window)
    {
        for (int i = 0; i < 3; i++)
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }
    }

    private sealed class TestChoice(string name, string detail, bool chosen) : ICheckChoice
    {
        public string Name => name;

        public string Detail => detail;

        public bool CanChoose => true;

        public bool IsChosen { get; set; } = chosen;
    }
}
