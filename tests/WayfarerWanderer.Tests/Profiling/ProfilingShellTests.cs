using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.ToolWindows;

namespace WayfarerWanderer.Tests.Profiling;

public sealed class ProfilingShellTests
{
    [AvaloniaFact]
    public void AFilterOverSeveralListsActsOnTheOneShowing()
    {
        TextBox filter = SearchBox.Of("Filter");
        ListBox types = new() { ItemsSource = new[] { "int", "long" } };
        ListBox objects = new() { ItemsSource = new[] { "obj", "arr" } };
        bool showTypes = true;
        int entered = 0;
        ListFilter.Over(filter, [types, objects], () => showTypes ? types : objects, enter: () => entered++);
        Window host = new() { Width = 400, Height = 300, Content = new StackPanel { Children = { filter, types, objects } } };
        host.Show();
        try
        {
            filter.Focus();
            Dispatcher.UIThread.RunJobs();
            filter.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Down, KeyModifiers = KeyModifiers.Shift });
            Assert.Null(types.SelectedItem);

            filter.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Down, KeyModifiers = KeyModifiers.None });
            Assert.Equal("int", types.SelectedItem);
            Assert.Null(objects.SelectedItem);
            filter.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter, KeyModifiers = KeyModifiers.None });
            Assert.Equal(1, entered);

            showTypes = false;
            objects.SelectedItem = null;
            filter.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Down, KeyModifiers = KeyModifiers.None });
            Assert.Equal("obj", objects.SelectedItem);

            Control row = objects.ContainerFromIndex(0)!;
            row.RaiseEvent(new TextInputEventArgs { RoutedEvent = InputElement.TextInputEvent, Text = "ar", Source = row });
            Assert.Equal("ar", filter.Text);
            Assert.True(filter.IsFocused);

            Assert.True(filter.IsKeyboardFocusWithin);
            filter.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape, KeyModifiers = KeyModifiers.None });
            Assert.Equal(string.Empty, filter.Text);
            objects.SelectedItem = null;
            showTypes = false;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("obj", objects.SelectedItem);
        }
        finally
        {
            host.Close();
        }
    }

    [AvaloniaFact]
    public void RenameNamesAFilterOfFindsKeys()
    {
        TextBox finding = SearchBox.Finding("Filter types");
        TextBox renamed = SearchBox.Of("Filter types");
        SearchBox.Rename(renamed, "Filter types");
        Assert.Equal(AutomationProperties.GetName(finding), AutomationProperties.GetName(renamed));
        Assert.Equal(finding.PlaceholderText, renamed.PlaceholderText);

        SearchBox.Rename(finding, "Filter objects");
        Assert.Equal("Filter objects", AutomationProperties.GetName(finding));
        string? keys = ActionTips.Keys(AppActions.Find);
        Assert.Equal(keys is null ? "Filter objects" : $"{keys} to filter", finding.PlaceholderText);
    }
}
