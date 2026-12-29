using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Settings;

namespace WayfarerWanderer.Tests;

/// <summary>Settings' Keymap page as a ListBox: whole-row hover, click selection without opening the menu, keyboard
/// arrows/Home/End, Enter and double-click opening Edit Shortcuts with Escape restoring focus, screen-reader names, and
/// context-sensitive search placeholder.</summary>
public sealed class KeymapListTests : IDisposable
{
    private readonly string state = TestFolders.Create("wayfarer-keymaplist-state-");

    public void Dispose() => TestFolders.Delete(state);

    [AvaloniaFact]
    public void KeymapListSupportsRowSelectionKeyboardNavigationEditMenuAndScreenReaderNames()
    {
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.KeptStateRoot = state;
        window.Width = 1200;
        window.Height = 800;
        window.Show();
        try
        {
            SettingsDialog dialog = window.ShowSettings(SettingsDialog.KeymapPage);
            dialog.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            // Search placeholder switches between Keymap and other pages.
            TextBox search = dialog.GetVisualDescendants().OfType<TextBox>().First(b => b.Classes.Contains("search"));
            Assert.Equal("Action name or shortcut", search.PlaceholderText);
            Assert.Equal("Action name or shortcut", AutomationProperties.GetName(search));
            dialog.Page = SettingsDialog.EditorPage;
            dialog.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("Search settings", search.PlaceholderText);
            dialog.Page = SettingsDialog.KeymapPage;
            dialog.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            ListBox list = dialog.KeymapList;
            Assert.True(list.ItemCount > 10);

            // Click selects a row without opening Edit Shortcuts, and screen reader sees selection & name with shortcuts.
            ListBoxItem row = dialog.KeymapRow(AppActions.Build);
            Point rowCenter = row.TranslatePoint(new Point(row.Bounds.Width / 2, row.Bounds.Height / 2), dialog)!.Value;
            dialog.MouseDown(rowCenter, MouseButton.Left);
            dialog.MouseUp(rowCenter, MouseButton.Left);
            dialog.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            Assert.True(row.IsSelected && row.IsFocused && list.ContextMenu is { IsOpen: false });
            AutomationPeer peer = ControlAutomationPeer.CreatePeerForElement(row);
            Assert.True(peer.GetProvider<ISelectionItemProvider>()?.IsSelected == true);
            IReadOnlyList<string> own = dialog.ShortcutsShown(AppActions.Build);
            Assert.NotEmpty(own);
            Assert.Equal($"{window.Actions.Registry[AppActions.Build]!.Title}, {string.Join("; ", own)}", peer.GetName());

            // Enter opens Edit Shortcuts with first item focused; Escape closes it and returns focus to the row.
            dialog.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            dialog.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            Assert.True(list.ContextMenu is { IsOpen: true });
            MenuItem first = list.ContextMenu!.Items.OfType<MenuItem>().First();
            Assert.Equal("Add Keyboard Shortcut", first.Header);

            dialog.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            dialog.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            Assert.True(dialog.IsVisible && !list.ContextMenu.IsOpen && row.IsFocused);

            // Down, Home, End move the selection.
            int indexBefore = list.SelectedIndex;
            dialog.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(indexBefore + 1, list.SelectedIndex);

            dialog.KeyPressQwerty(PhysicalKey.End, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(list.ItemCount - 1, list.SelectedIndex);

            dialog.KeyPressQwerty(PhysicalKey.Home, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(0, list.SelectedIndex);

            // Double-click opens Edit Shortcuts on the clicked row.
            ListBoxItem back = dialog.KeymapRow(AppActions.Back);
            Point backCenter = back.TranslatePoint(new Point(back.Bounds.Width / 2, back.Bounds.Height / 2), dialog)!.Value;
            dialog.MouseDown(backCenter, MouseButton.Left);
            dialog.MouseUp(backCenter, MouseButton.Left);
            dialog.MouseDown(backCenter, MouseButton.Left);
            dialog.MouseUp(backCenter, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            Assert.True(list.ContextMenu.IsOpen && back.IsSelected);
            list.ContextMenu.Close();
            dialog.Close();
        }
        finally
        {
            window.Close();
        }
    }
}
