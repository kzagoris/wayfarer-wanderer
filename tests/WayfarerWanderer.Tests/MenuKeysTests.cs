using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Passenger.Editor;
using Passenger.Text;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Docking;
using WayfarerWanderer.App.Shell.Settings;
using WayfarerWanderer.App.Shell.ToolWindows;
using A = WayfarerWanderer.App.Shell.AppActions;

namespace WayfarerWanderer.Tests;

/// <summary>The menu key and Shift+F10 open the menu of whatever has the keys as they go down, and leave it open as they are
/// let go, in the window and in dialogs (<see cref="MenuKeys"/>, after Passenger's KeysPlaceTests). The test platform has
/// Windows' own two keys for a menu on every system (<see cref="TestApp"/>).</summary>
public sealed class MenuKeysTests : IDisposable
{
    private readonly string root = TestFolders.Create("wayfarer-menu-keys-");

    public MenuKeysTests()
    {
        File.WriteAllText(Path.Combine(root, "pom.xml"), "<project />\n");
        File.WriteAllText(Path.Combine(root, "Main.java"), "class Main {\n    int count;\n}\n");
    }

    public void Dispose()
    {
        try
        {
            TestFolders.Delete(root);
        }
        catch (IOException)
        {
            // A watcher still letting go: the temporary folder is the system's to clear.
        }
    }

    private async Task<EditorWindow> OpenAsync()
    {
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Width = 1000;
        window.Height = 700;
        window.Show();
        await window.OpenWorkspaceAsync(root, TestContext.Current.CancellationToken);
        window.OpenSource(Path.Combine(root, "Main.java"));
        Settle(window);
        return window;
    }

    /// <summary>In every kind of place, each key (Shift+F10 held until it repeats) opens one menu, whose first item that can
    /// run has the keys, and Escape gives them back to what had them.</summary>
    [AvaloniaFact]
    public async Task TheMenuKeyAndShiftF10OpenTheMenuOfWhateverHasTheKeys()
    {
        EditorWindow window = await OpenAsync();
        ListBox listed = new() { ItemsSource = new[] { "one", "two" }, SelectedIndex = 1 };
        ListMenus.Attach(listed, () => [ListMenus.Item("Greyed", () => { }, "why"), ListMenus.Item("Runs", () => { })]);
        TextBox field = new() { Text = "words" };
        Window dialog = new() { Width = 400, Height = 300, Content = new StackPanel { Children = { field, listed } } };
        dialog.Show(window);
        Settle(dialog);
        List<string> wrong = [];
        try
        {
            foreach ((string place, TopLevel shown, Func<bool> take) in ((string, TopLevel, Func<bool>)[])
            [
                ("the editor", window, () => window.Editor.Focus()),
                ("an Explorer row", window, () =>
                {
                    ListBox rows = window.Explorer.RowList;
                    rows.SelectedIndex = 0;
                    return rows.ContainerFromIndex(0)!.Focus();
                }),
                ("a tool window's button", window, () => window.GetVisualDescendants().OfType<ToggleButton>()
                    .First(b => b.Tag is ToolWindowIds.Explorer && b.IsEffectivelyVisible).Focus()),
                ("the Find bar's field", window, () =>
                {
                    window.Editor.Focus();
                    return window.RunFromMenu(A.Find);
                }),
                ("a dialog's field", dialog, () =>
                {
                    field.CaretIndex = field.Text!.Length;
                    return field.Focus();
                }),
                ("a dialog's list", dialog, () => listed.ContainerFromIndex(1)!.Focus()),
            ])
            {
                foreach ((Key key, RawInputModifiers held, int presses) in ((Key, RawInputModifiers, int)[])[(Key.Apps, RawInputModifiers.None, 1), (Key.F10, RawInputModifiers.Shift, 3)])
                {
                    string pressed = $"{(held == RawInputModifiers.None ? string.Empty : "Shift+")}{key} on {place}";
                    Assert.True(take(), $"{place} took no keys");
                    Settle(shown);
                    object? had = shown.FocusManager?.GetFocusedElement();
                    Press(shown, key, held, presses);
                    MenuBase[] open = Menus(shown);
                    if (open.Length != 1)
                    {
                        wrong.Add($"{pressed} ({had}) left {open.Length} menus open");
                        continue;
                    }
                    MenuItem? first = open[0].Items.OfType<MenuItem>().FirstOrDefault(i => i.IsEffectivelyEnabled);
                    object? now = shown.FocusManager?.GetFocusedElement();
                    if (first is null || now != first)
                    {
                        wrong.Add($"{pressed} left the keys on {now}, not on its menu's first item, {first?.Header}");
                    }
                    else if (!first.Classes.Contains(":focus-visible"))
                    {
                        wrong.Add($"{pressed} gave {first.Header} the keys with no ring to show it");
                    }
                    Press(shown, Key.Escape, RawInputModifiers.None, 1);
                    if (Menus(shown).Length > 0 || shown.FocusManager?.GetFocusedElement() != had)
                    {
                        wrong.Add($"Escape in the menu of {pressed} left {Menus(shown).Length} open and the keys on {shown.FocusManager?.GetFocusedElement()}, not {had}");
                    }
                }
            }
        }
        finally
        {
            dialog.Close();
            window.Close();
        }
        Assert.True(wrong.Count == 0, string.Join("\n", wrong));
    }

    /// <summary>A keymap that gives Shift+F10 to another action (IntelliJ IDEA's, to Run) keeps it: no menu opens by it in
    /// the window, though the menu key opens one there, and Shift+F10 one in a dialog, which that keymap does not reach.</summary>
    [AvaloniaFact]
    public async Task AKeymapThatGivesShiftF10ToRunKeepsItFromTheMenus()
    {
        A.Choose(KeymapPreset.IntelliJ, new Dictionary<string, string[]>());
        EditorWindow window = await OpenAsync();
        TextBox field = new() { Text = "words" };
        Window dialog = new() { Width = 400, Height = 300, Content = field };
        try
        {
            Assert.NotEqual(A.ShowContextMenu, A.Keymap().ActionFor(Passenger.Editor.Shortcut.Parse("shift F10")));
            // A row, not the editor: Run has nothing to start here, and what is looked for is a menu.
            ListBox rows = window.Explorer.RowList;
            rows.SelectedIndex = 0;
            rows.ContainerFromIndex(0)!.Focus();
            Press(window, Key.F10, RawInputModifiers.Shift, 1);
            Assert.Empty(Menus(window));
            // Run asked whether to trust the folder, a dialog that keeps the keys until it is answered.
            Assert.IsType<ProjectTrustDialog>(Assert.Single(window.OwnedWindows)).Close();
            Settle(window);
            rows.ContainerFromIndex(0)!.Focus();
            Press(window, Key.Apps, RawInputModifiers.None, 1);
            Assert.Single(Menus(window));
            Press(window, Key.Escape, RawInputModifiers.None, 1);

            dialog.Show(window);
            Settle(dialog);
            field.Focus();
            Press(dialog, Key.F10, RawInputModifiers.Shift, 1);
            Assert.Single(Menus(dialog));
        }
        finally
        {
            A.Choose(KeymapPreset.VisualStudio, new Dictionary<string, string[]>());
            dialog.Close();
            window.Close();
        }
    }

    /// <summary>Show Context Menu is greyed, saying why, where what has the keys has no menu.</summary>
    [AvaloniaFact]
    public async Task ShowContextMenuSaysWhyNotWhereThereIsNoMenu()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            window.Editor.Focus();
            Assert.Null(WhyNot());
            window.Explorer.RowList.SelectedIndex = 0;
            window.Explorer.RowList.ContainerFromIndex(0)!.Focus();
            Assert.Null(WhyNot());
            Button bare = window.GetVisualDescendants().OfType<Button>()
                .First(b => b.Focusable && b.IsEffectivelyVisible && b.IsEffectivelyEnabled && !MenuKeys.Offers(b));
            Assert.True(bare.Focus());
            Assert.Equal(MenuKeys.NoMenu, WhyNot());
        }
        finally
        {
            window.Close();
        }

        string? WhyNot() => window.Actions.Registry.WhyNot(A.ShowContextMenu, window.Actions.Registry.Context());
    }

    /// <summary>In the terminal the keys open its own menu, as terminals do, rather than typing in the shell; on macOS, where
    /// no program opens a menu by them, they stay the shell's.</summary>
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void InTheTerminalShiftF10OpensItsMenuAndEscapeGivesItTheKeysBack(bool unbound)
    {
        // Given to no action by the person's own keymap, the key opens the menu all the same.
        A.Choose(KeymapPreset.VisualStudio, unbound ? new Dictionary<string, string[]> { [A.ShowContextMenu] = [] } : []);
        EditorWindow window = EditorApplication.CreateWindow(new TextDocument("one\n"));
        window.Show();
        try
        {
            window.ToolDock.Show(ToolWindowIds.Terminal);
            Settle(window);
            window.TerminalPanel.FocusView();
            Settle(window);
            Passenger.Terminal.TerminalView view = window.TerminalPanel.View;
            Assert.True(view.IsFocused);
            Press(window, Key.F10, RawInputModifiers.Shift, 1);
            if (OperatingSystem.IsMacOS())
            {
                Assert.True(view is { IsFocused: true, ContextMenu.IsOpen: false });
                return;
            }
            Assert.True(view.ContextMenu is { IsOpen: true, IsKeyboardFocusWithin: true });
            Press(window, Key.Escape, RawInputModifiers.None, 1);
            Assert.True(view is { IsFocused: true, ContextMenu.IsOpen: false });
        }
        finally
        {
            A.Choose(KeymapPreset.VisualStudio, new Dictionary<string, string[]>());
            window.Close();
        }
    }

    /// <summary>A variable's menu, made as it is asked for, stands under its row by the keys, not where the pointer is, and
    /// not under the rows below it that its item holds.</summary>
    [AvaloniaFact]
    public void AVariablesMenuStandsUnderItsRowByTheKeys()
    {
        VariablesView variables = new([new VariableNode("count", "3", "int", 0, null)]);
        Window dialog = new() { Width = 400, Height = 300, Content = variables };
        dialog.Show();
        try
        {
            variables.Selected = variables.Rows[0];
            Settle(dialog);
            TreeViewItem row = dialog.GetVisualDescendants().OfType<TreeViewItem>().First();
            Assert.True(row.Focus());
            Press(dialog, Key.Apps, RawInputModifiers.None, 1);
            ContextMenu menu = Assert.IsType<ContextMenu>(Assert.Single(Menus(dialog)));
            Assert.Equal(PlacementMode.BottomEdgeAlignedLeft, menu.Placement);
            Assert.Equal("PART_LayoutRoot", menu.PlacementTarget?.Name);
            Assert.Contains(row, menu.PlacementTarget!.GetVisualAncestors());
        }
        finally
        {
            dialog.Close();
        }
    }

    /// <summary>A key pressed as often as it repeats, then let go.</summary>
    private static void Press(TopLevel shown, Key key, RawInputModifiers held, int presses)
    {
        for (; presses > 0; presses--)
        {
            shown.KeyPress(key, held, PhysicalKey.None, null);
            Settle(shown);
        }
        shown.KeyRelease(key, held, PhysicalKey.None, null);
        Settle(shown);
    }

    private static void Settle(TopLevel shown)
    {
        Dispatcher.UIThread.RunJobs();
        shown.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }

    private static MenuBase[] Menus(TopLevel shown) => [.. shown.GetVisualDescendants().OfType<MenuBase>().Where(m => m.IsEffectivelyVisible)];
}
