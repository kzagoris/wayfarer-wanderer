using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Passenger.Vcs;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Mcp;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Settings;
using WayfarerWanderer.App.Shell.Vcs;

namespace WayfarerWanderer.Tests;

/// <summary>A dialog opens with the keys where the ring, a chosen row or a field's edge shows them (IdeWindow.Keys.cs), and
/// Left and Right take them along its buttons (<see cref="DialogFooter"/>); after Passenger's DialogButtonsTests.</summary>
public sealed class DialogKeysTests
{
    /// <summary>Each dialog opens on what it names, else its first field, its default button, or what does not agree.</summary>
    [AvaloniaFact]
    public async Task ADialogOpensWithTheKeysWhereTheyShow()
    {
        string root = TestFolders.Create("wayfarer-dialog-keys-");
        List<string> wrong = [];
        try
        {
            foreach ((Func<IdeWindow> make, Func<IdeWindow, Control, bool> named, string what) in ((Func<IdeWindow>, Func<IdeWindow, Control, bool>, string)[])
            [
                (() => new ConfirmDialog("Undo?", "It can be undone.", "Undo", lasting: false), Button("Undo"), "its default button"),
                (() => new ConfirmDialog("Delete?", "It lasts.", "Delete"), Button("Cancel"), "Cancel, its default"),
                (() => new ConfirmDialog("Let it?", "An agent asks.", "Allow") { EnterAgrees = false }, Button("Cancel"), "Cancel, as Enter does not agree"),
                (() => new ChoiceDialog("Which?", "Either.", ["One", "Two"], "Two"), Button("Two"), "the choice Enter takes"),
                (() => new UnsavedChangesDialog(["A.java"], "before closing"), Button("Save All"), "Save All"),
                (() => ProjectTrustDialog.ForOpen(root), Button("Cancel"), "Cancel, which trusts nothing"),
                (() => new AgentAdmissionDialog("Agent", root), Button(AgentAdmissionDialog.DontAllow), "Don't allow"),
                (() => new AskDialog("Name", "Name", "given"), (_, keys) => keys is TextBox { SelectedText: "given" }, "its field, chosen to type over"),
                (() => new ChooseDialog("Modules", "Which?", ["app", "lib"], ticked: true), (_, keys) => keys is CheckBox { Content: "app" }, "its first box"),
                (() => new AttachDebuggerDialog(), (_, keys) => keys is TextBox { Text: "5005" }, "the port"),
                (() => new DiskLibraryDialog(root), Button("Add Jars…"), "Add Jars…"),
                (() => new ProjectStructureDialog(root, null), (_, keys) => keys is ListBoxItem { IsSelected: true }, "the page chosen"),
                (() => new RemoteDialog(new RemoteStart(null, [], [], [], null)), (dialog, keys) => keys == ((RemoteDialog)dialog).UrlBox, "the URL, the name being offered"),
                (() => new PushDialog(new PushStart("main", "origin", "main", ["origin"]), (_, _, _) => Task.FromResult<PushPreview?>(null)),
                    (dialog, keys) => keys == ((PushDialog)dialog).PushButton || !((PushDialog)dialog).PushButton.IsEnabled && keys == ((PushDialog)dialog).BranchBox, "Push, else its field"),
            ])
            {
                IdeWindow dialog = make();
                dialog.Show();
                Settle(dialog);
                Control? keys = dialog.FocusManager?.GetFocusedElement() as Control;
                if (keys is null || !named(dialog, keys) || !keys.Classes.Contains(":focus-visible"))
                {
                    wrong.Add($"{dialog.Title} opened with the keys on {keys} ({(keys as ContentControl)?.Content}, ring {keys?.Classes.Contains(":focus-visible")}), not on {what}");
                }
                dialog.Close();
            }
            Assert.True(wrong.Count == 0, string.Join("\n", wrong));
        }
        finally
        {
            await Task.Yield();
            TestFolders.Delete(root);
        }

        static Func<IdeWindow, Control, bool> Button(string words) => (_, keys) => keys is Button { Content: string shown } && shown == words;
    }

    /// <summary>Remotes gives the keys to nothing until its remotes are read, then to the first row; no key pressed meanwhile
    /// answers it, and once the person has moved the keys a read moves them no more.</summary>
    [AvaloniaFact]
    public async Task ADialogThatReadsAsItOpensGivesTheKeysOnceItHasRead()
    {
        TaskCompletionSource<IReadOnlyList<RemoteInfo>> read = new();
        RemotesDialog dialog = new(() => read.Task, _ => Task.CompletedTask, _ => Task.CompletedTask);
        dialog.Show();
        try
        {
            Settle(dialog);
            Assert.Null(dialog.FocusManager?.GetFocusedElement());
            Press(dialog, Key.Enter);
            Press(dialog, Key.Space);
            Assert.True(dialog.IsVisible);
            read.SetResult([new RemoteInfo("origin", "https://example.com/a.git"), new RemoteInfo("fork", "https://example.com/b.git")]);
            await Wait.UntilAsync(() => dialog.FocusManager?.GetFocusedElement() is ListBoxItem { DataContext: RemoteInfo { Name: "origin" } } row && row.Classes.Contains(":focus-visible"));
            Press(dialog, Key.Tab);
            object? moved = dialog.FocusManager?.GetFocusedElement();
            Assert.IsNotType<ListBoxItem>(moved);
            await dialog.ReadAsync();
            Settle(dialog);
            Assert.Same(moved, dialog.FocusManager?.GetFocusedElement());
        }
        finally
        {
            dialog.Close();
        }
    }

    /// <summary>Commit Signing with SSH and no key greys OK, saying one is needed, the keys in the Key field; a key given, OK
    /// acts.</summary>
    [AvaloniaFact]
    public void CommitSigningWaitsForAnSshKey()
    {
        CommitSigningDialog dialog = new(new SigningSetup(false, SigningFormat.Ssh, null), null, null);
        dialog.Show();
        try
        {
            Button ok = dialog.GetVisualDescendants().OfType<Button>().Single(b => b.IsDefault);
            // Its own look for keys may have found one of this computer's.
            dialog.Key = string.Empty;
            Settle(dialog);
            Assert.False(ok.IsEnabled);
            Assert.Equal("SSH needs a key to sign with", ToolTip.GetTip(ok));
            Assert.Equal("SigningKey", (dialog.FocusManager?.GetFocusedElement() as TextBox)?.Name);
            Press(dialog, Key.Enter);
            Assert.Null(dialog.Choice);
            dialog.Key = "~/.ssh/id_ed25519.pub";
            Settle(dialog);
            Assert.True(ok.IsEnabled);
        }
        finally
        {
            dialog.Close();
        }
    }

    /// <summary>The ring is kept within the window at whatever scale the interface is drawn.</summary>
    [AvaloniaFact]
    public void TheFocusRingKnowsItsWindowInItsOwnScale()
    {
        FocusRing ring = new() { Width = 50, Height = 20, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top, Margin = new Thickness(10, 5, 0, 0) };
        LayoutTransformControl scaled = new() { LayoutTransform = new Avalonia.Media.ScaleTransform(2, 2), Child = new Panel { Children = { ring } } };
        Window window = new() { Width = 400, Height = 200, Content = scaled };
        window.Show();
        try
        {
            Settle(window);
            Rect here = ring.WindowHere()!.Value;
            Point at = ring.TranslatePoint(default, window)!.Value;
            Assert.Equal(new Size(200, 100), here.Size);
            Assert.Equal((-at.X / 2, -at.Y / 2), (here.X, here.Y));
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>Right (Down where the buttons stand one under another) takes the keys to the next button that can act as they
    /// stand, round from the last to the first, Left (Up) back, the ring showing and nothing pressed; a field keeps its
    /// arrows.</summary>
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheArrowsTakeTheKeysAlongADialogsButtons(bool stacked)
    {
        string words = stacked ? string.Concat(Enumerable.Repeat("A long answer ", 5)) : string.Empty;
        ChoiceDialog dialog = new("Which?", "One of these.", [$"{words}One", $"{words}Greyed", $"{words}Two"], $"{words}One",
            refused: new Dictionary<string, string> { [$"{words}Greyed"] = "Not now" });
        dialog.Show();
        try
        {
            Settle(dialog);
            Button[] stops = [.. dialog.Answers.Where(b => b.IsEffectivelyEnabled).OrderBy(b => stacked ? At(b).Y : At(b).X)];
            Assert.Equal(3, stops.Length);
            Assert.Equal(stacked, At(stops[0]).Y != At(stops[1]).Y);
            stops[0].Focus(NavigationMethod.Tab);
            for (int i = 1; i <= stops.Length; i++)
            {
                Press(dialog, stacked ? Key.Down : Key.Right);
                Assert.Same(stops[i % stops.Length], dialog.FocusManager?.GetFocusedElement());
                Assert.Contains(":focus-visible", stops[i % stops.Length].Classes);
                Assert.True(dialog.IsVisible);
            }
            Press(dialog, stacked ? Key.Up : Key.Left);
            Assert.Same(stops[^1], dialog.FocusManager?.GetFocusedElement());
        }
        finally
        {
            dialog.Close();
        }

        AskDialog ask = new("Name", "Name", "given");
        ask.Show();
        Settle(ask);
        TextBox field = Assert.IsType<TextBox>(ask.FocusManager?.GetFocusedElement());
        Press(ask, Key.Right);
        Assert.Same(field, ask.FocusManager?.GetFocusedElement());
        ask.Close();

        Point At(Button button) => button.TranslatePoint(default, dialog)!.Value;
    }

    private static void Press(TopLevel shown, Key key)
    {
        shown.KeyPress(key, RawInputModifiers.None, PhysicalKey.None, null);
        shown.KeyRelease(key, RawInputModifiers.None, PhysicalKey.None, null);
        Settle(shown);
    }

    private static void Settle(TopLevel shown)
    {
        Dispatcher.UIThread.RunJobs();
        shown.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }
}
