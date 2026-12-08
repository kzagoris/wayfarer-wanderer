using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Passenger.Text;
using WayfarerWanderer.App;
using A = WayfarerWanderer.App.Shell.AppActions;

namespace WayfarerWanderer.Tests;

public class FindBarTests
{
    [AvaloniaFact]
    public void FindOpensOnTheWordAtTheCaretAndStepsAndReplacesItsMatches()
    {
        TextDocument document = new("alpha beta gamma beta\nbeta");
        var window = EditorApplication.CreateWindow(document);
        window.Show();
        try
        {
            // The caret at the first beta's end: Find chooses that copy, not the next.
            window.Editor.Select(new TextRange(10, 0));
            Assert.True(window.Actions.TryExecute(A.Find));
            Dispatcher.UIThread.RunJobs();
            Assert.True(window.FindBar.IsVisible);
            Assert.Equal("beta", window.FindBar.QueryBox.Text);
            Assert.Equal("1/3", window.FindBar.CountText);
            Assert.Equal(new TextRange(6, 4), window.Editor.Selections.Primary.Range);

            Assert.True(window.Actions.TryExecute(A.FindNext));
            Assert.Equal("2/3", window.FindBar.CountText);
            Assert.Equal(new TextRange(17, 4), window.Editor.Selections.Primary.Range);
            Assert.True(window.Actions.TryExecute(A.FindPrevious));
            Assert.Equal("1/3", window.FindBar.CountText);

            window.FindBar.QueryBox.Text = "gam";
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("1/1", window.FindBar.CountText);
            window.FindBar.QueryBox.Text = "omega";
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("0 results", window.FindBar.CountText);

            // Replace opens the replace row; Replace All writes every match.
            window.Editor.Select(new TextRange(0, 0));
            Assert.True(window.Actions.TryExecute(A.Replace));
            Dispatcher.UIThread.RunJobs();
            Assert.True(window.FindBar.ReplaceShown);
            window.FindBar.QueryBox.Text = "beta";
            window.FindBar.ReplaceBox.Text = "delta";
            Dispatcher.UIThread.RunJobs();
            window.FindBar.FindControl<Button>("ReplaceAllButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal("alpha delta gamma delta\ndelta", document.Snapshot.ToString());
            Assert.Equal("Replaced 3", window.FindBar.CountText);

            // Escape in the editor first lets go of the selection, as the editor's own does, then closes the bar.
            window.Editor.Focus();
            window.Editor.Select(new TextRange(0, 5));
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Assert.True(window.FindBar.IsVisible);
            Assert.True(window.Editor.Selections.Primary.IsEmpty);
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Assert.False(window.FindBar.IsVisible);
            Assert.Empty(window.Editor.Highlights);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void FindWordAtCaretLooksForTheWordWithTheEditorKeepingTheKeys()
    {
        TextDocument document = new("one two one two one");
        var window = EditorApplication.CreateWindow(document);
        window.Show();
        try
        {
            window.Editor.Select(new TextRange(1, 0));
            Assert.True(window.Actions.TryExecute(A.FindWordAtCaret));
            Assert.Equal("one", window.FindBar.QueryBox.Text);
            Assert.Equal(new TextRange(8, 3), window.Editor.Selections.Primary.Range);
            Assert.Equal("2/3", window.FindBar.CountText);
            Assert.True(window.Actions.TryExecute(A.FindPreviousWordAtCaret));
            Assert.Equal(new TextRange(0, 3), window.Editor.Selections.Primary.Range);
        }
        finally
        {
            window.Close();
        }
    }
}
