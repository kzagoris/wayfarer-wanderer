// From Passenger 2044e49b src/Passenger.App/Vcs/MergeWindow.cs, MIT (notices/Passenger/LICENSE).
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Passenger.Core;
using Passenger.Vcs;

namespace WayfarerWanderer.App.Shell.Vcs;

/// <summary>The merge window over the Conflicts dialog: the three-way merge, with Accept Left and Accept Right (the
/// whole file as that side has it), Cancel and Apply Changes (the result), either of which writes the file and marks it
/// resolved. Applying with changes left asks first, saying what would be written and going back to them unless told, as
/// cancelling a merge begun does; Escape cancels. The merge's own keys
/// go to it wherever in the window the keys are, ahead of the IDE's.</summary>
public sealed class MergeWindow : IdeWindow, IOwnKeys
{
    private readonly Func<string, Task<bool>> resolve;
    private readonly Func<string, string, string, string, Task<bool>> ask;
    private readonly Button[] buttons;
    private bool finished;

    /// <summary>The result, or a side, being written.</summary>
    private Task<bool>? finishing;

    /// <summary>Its merge takes the keys as it opens, at the first change, not a field.</summary>
    public override bool GivesKeysAsItOpens => false;

    /// <param name="resolve">Writes a text to the file and marks it resolved, saying whether it did.</param>
    /// <param name="ask">Asks the person: a title, the question, the button that agrees and the one that does not.</param>
    public MergeWindow(string title, MergeView view, Func<string, Task<bool>> resolve, Func<string, string, string, string, Task<bool>> ask)
    {
        this.resolve = resolve;
        this.ask = ask;
        Title = title;
        Width = 1300;
        Height = 800;
        MinWidth = 800;
        MinHeight = 400;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        View = view;

        Button acceptLeft = Action("Accept Left", () => AcceptAsync(MergeSide.Left));
        Button acceptRight = Action("Accept Right", () => AcceptAsync(MergeSide.Right));
        Button cancel = Action("Cancel", CancelAsync);
        Button apply = Action("Apply Changes", ApplyAsync);
        apply.Classes.Add(StyleClasses.Primary);
        buttons = [acceptLeft, acceptRight, cancel, apply];
        StackPanel sides = new() { Classes = { StyleClasses.Footer }, Children = { acceptLeft, acceptRight } };
        Border bar = DialogFooter.Bar(DialogFooter.Of(apply, cancel), sides);
        DockPanel.SetDock(bar, Avalonia.Controls.Dock.Bottom);
        Content = new DockPanel { Children = { bar, view } };

        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None)
            {
                IdeErrors.Observe(CancelAsync());
                e.Handled = true;
            }
        };
        Opened += (_, _) => view.GoToFirst();
        // Closed from its title bar with the merge begun, it asks first as Cancel does.
        Closing += (_, e) =>
        {
            if (!finished && e.CloseReason == WindowCloseReason.WindowClosing && View.IsModified)
            {
                e.Cancel = true;
                IdeErrors.Observe(CancelAsync());
            }
        };
    }

    public MergeView View { get; }

    public bool TakesKey(KeyEventArgs e) => MergeView.TakesKey(e);

    /// <summary>Whether it closed with the file written and marked resolved.</summary>
    public bool Resolved { get; private set; }

    /// <summary>Whether the merge was begun and is neither applied nor given up.</summary>
    internal bool HasUnsaved => !finished && View.IsModified;

    /// <summary>Closes it, the result given up: the person answered about it elsewhere.</summary>
    internal void Leave()
    {
        finished = true;
        Close(false);
    }

    /// <summary>Apply Changes: the result written and the file marked resolved, asked first when changes are left, where the
    /// answer Enter gives goes to them. Whether it was written.</summary>
    public async Task<bool> ApplyAsync()
    {
        if (finishing is { } writing)
        {
            return await writing;
        }
        int changes = View.UnresolvedChanges;
        int conflicts = View.UnresolvedConflicts;
        if (changes + conflicts > 0 && !await ask("Apply Changes", SavedAsItIs(changes), "Save Anyway", conflicts > 0 ? "Go to the Conflict" : "Go to the Change"))
        {
            View.GoToUnsolved();
            return false;
        }
        return await FinishAsync(View.ResultText);
    }

    /// <summary>Accept Left or Accept Right: the file as that side has it, whole, asked first when the result was changed.</summary>
    public async Task<bool> AcceptAsync(MergeSide side)
    {
        string what = side == MergeSide.Left ? "Accept Left" : "Accept Right";
        if (View.IsModified && !await ask(what, $"There are unsaved changes in the result file. Discard changes and {what.ToLowerInvariant()} anyway?",
            $"Discard Changes and {what}", "Continue Merge"))
        {
            return false;
        }
        return await FinishAsync(side == MergeSide.Left ? View.Texts.Left : View.Texts.Right);
    }

    /// <summary>Cancel: the file left in conflict, asked first when the merge was begun.</summary>
    public async Task CancelAsync()
    {
        if (View.IsModified && !await ask("Cancel File Merge", "Are you sure you want to exit without applying changes?", "Yes", "No"))
        {
            return;
        }
        Leave();
    }

    private async Task<bool> FinishAsync(string text)
    {
        if (finishing is { } writing)
        {
            return await writing;
        }
        finishing = WriteAsync(text);
        try
        {
            return await finishing;
        }
        finally
        {
            finishing = null;
        }
    }

    private async Task<bool> WriteAsync(string text)
    {
        foreach (Button button in buttons)
        {
            button.IsEnabled = false;
        }
        bool written = await resolve(text);
        foreach (Button button in buttons)
        {
            button.IsEnabled = true;
        }
        if (!written)
        {
            return false;
        }
        Resolved = true;
        finished = true;
        // The Conflicts dialog under it closes as its last file is resolved, and this with it.
        if (IsVisible)
        {
            Close(true);
        }
        return true;
    }

    /// <summary>What Apply Changes would write of the conflicts not solved, and of the <paramref name="changes"/> of one side
    /// not taken: where neither side of a conflict is in, the lines as they were before both.</summary>
    private string SavedAsItIs(int changes)
    {
        string extra = changes == 0 ? string.Empty
            : $" {Plural.Of(changes, "change")} only one side made {Plural.Agreeing(changes, "is", "are")} left out too.";
        IReadOnlyList<MergeChange> before = View.LeftAsBefore;
        if (before.Count > 0)
        {
            MergeChange first = before[0];
            if (before.Count == 1)
            {
                string written = (first.ResultEnd - first.ResultStart) switch
                {
                    0 => "nothing is written there",
                    1 => "the line goes back to how it was before both changes",
                    _ => "the lines go back to how they were before both changes",
                };
                return $"The conflict on line {Numbers.Said(first.ResultStart + 1)} isn't solved. Saved as it is, {written}, and yours and theirs are left out.{extra}";
            }
            return $"{Plural.Of(before.Count, "conflict")} {Plural.Agreeing(before.Count, "isn't", "aren't")} solved, the first on line {Numbers.Said(first.ResultStart + 1)}. Saved as it is, their lines go back to how they were before both changes, and yours and theirs are left out.{extra}";
        }
        if (View.Changes.FirstOrDefault(c => c.IsConflict && !c.IsResolved) is { } halfway)
        {
            int unresolved = View.UnresolvedConflicts;
            string intro = unresolved == 1
                ? $"The conflict on line {Numbers.Said(halfway.ResultStart + 1)} isn't solved"
                : $"{Plural.Of(unresolved, "conflict")} aren't solved, the first on line {Numbers.Said(halfway.ResultStart + 1)}";
            return $"{intro}. Saved as it is, the file has what the middle shows there.{extra}";
        }
        return changes == 1
            ? "1 change isn't taken. Saved as it is, the file is left without it."
            : $"{Plural.Of(changes, "change")} aren't taken. Saved as it is, the file is left without them.";
    }

    private static Button Action(string label, Func<Task> run)
    {
        Button button = new() { Content = label };
        button.Click += (_, _) => IdeErrors.Observe(run());
        return button;
    }
}
