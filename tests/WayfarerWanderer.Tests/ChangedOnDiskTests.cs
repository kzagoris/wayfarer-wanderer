using System.Text;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Passenger.Core;
using Passenger.Editor;
using Passenger.Text;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Workspace;

namespace WayfarerWanderer.Tests;

/// <summary>No save writes over what something else did to a file since it was read: Save asks, Save All writes what is safe and
/// says or asks about the rest once, and what saves on its own leaves the file unsaved and says so. Content is compared, so the
/// same text there again asks nothing.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed class ChangedOnDiskTests : IDisposable
{
    private const string Typed = "mine\n";
    private const string Theirs = "theirs\n";

    private readonly string root = PathNames.Canonical(TestFolders.Create("wayfarer-outside-"));
    private readonly List<string> asked = [];
    private readonly EditorWindow window;

    public ChangedOnDiskTests()
    {
        foreach (string name in new[] { "A.txt", "B.txt", "C.txt" })
        {
            File.WriteAllText(At(name), $"{name}\n");
        }
        window = EditorApplication.CreateWindow(null);
        window.KeptStateRoot = Path.Combine(root, "state");
        window.Show();
    }

    public void Dispose()
    {
        window.UnsavedChangesPromptRunner = null;
        window.Close();
        Dispatcher.UIThread.RunJobs();
        TestFolders.Delete(root);
    }

    /// <summary>However short the text was, one that grew is shown and taken as any other.</summary>
    [AvaloniaFact]
    public void AShortFileThatGrewIsStillText()
    {
        File.WriteAllText(At("A.txt"), "");
        OpenDocument a = Edited("A.txt");
        string longer = new('x', 500);
        File.WriteAllText(At("A.txt"), longer);
        DiskLook look = a.LookAtDisk();
        Assert.Equal((DiskState.Changed, longer), (look.State, look.Text?.Text));
        Assert.NotNull(new ChangedOnDiskDialog("A.txt", look).ReloadButton);
    }

    [AvaloniaFact]
    public void SaveOverAnUntouchedFileAsksNothing()
    {
        OpenDocument a = Edited("A.txt");
        Answer(ChangedOnDiskChoice.Cancel);
        Save();
        Assert.Empty(asked);
        Assert.Equal(Typed + "A.txt\n", Read("A.txt"));
        // What it wrote itself is no outside change, however often.
        Type(a);
        Save();
        Assert.Empty(asked);
        Assert.False(a.IsModified);
    }

    [AvaloniaFact]
    public void OverwriteWritesOverTheChangeTheQuestionWasAbout()
    {
        OpenDocument a = Edited("A.txt");
        File.WriteAllText(At("A.txt"), Theirs);
        Answer(ChangedOnDiskChoice.Overwrite);
        Save();
        Assert.Contains("A.txt changed on disk", Assert.Single(asked), StringComparison.Ordinal);
        Assert.Equal(Typed + "A.txt\n", Read("A.txt"));
        Assert.False(a.IsModified);
    }

    [AvaloniaFact]
    public void CancelLeavesBothTexts()
    {
        OpenDocument a = Edited("A.txt");
        File.WriteAllText(At("A.txt"), Theirs);
        Answer(ChangedOnDiskChoice.Cancel);
        Save();
        Assert.Equal(Theirs, Read("A.txt"));
        Assert.True(a.IsModified);
        Assert.Equal(Typed + "A.txt\n", a.Text.Snapshot.ToString());
    }

    [AvaloniaFact]
    public void ReloadTakesTheDisksTextAndUndoBringsWhatWasTypedBack()
    {
        OpenDocument a = Edited("A.txt");
        File.WriteAllText(At("A.txt"), Theirs);
        Answer(ChangedOnDiskChoice.Reload);
        Save();
        Assert.Equal(Theirs, a.Text.Snapshot.ToString());
        Assert.False(a.IsModified);
        Assert.Equal(Theirs, Read("A.txt"));
        a.Text.Undo();
        Assert.Equal(Typed + "A.txt\n", a.Text.Snapshot.ToString());
        Assert.True(a.IsModified);
        // Known of by now, so saved unasked.
        Save();
        Assert.Single(asked);
        Assert.Equal(Typed + "A.txt\n", Read("A.txt"));
    }

    [AvaloniaFact]
    public async Task ShowDifferenceWritesNothingAndTheNextSaveAsksAgain()
    {
        OpenDocument a = Edited("A.txt");
        File.WriteAllText(At("A.txt"), Theirs);
        Answer(ChangedOnDiskChoice.ShowDifference);
        Save();
        await Wait.UntilAsync(() => window.StatusText == "A.txt is still unsaved: Save asks again");
        Assert.True(a.IsModified);
        Assert.Equal(Theirs, Read("A.txt"));
        Answer(ChangedOnDiskChoice.Overwrite);
        Save();
        Assert.Equal(2, asked.Count);
        Assert.Equal(Typed + "A.txt\n", Read("A.txt"));
        foreach (Avalonia.Controls.Window diff in window.OwnedWindows.ToList())
        {
            diff.Close();
        }
    }

    /// <summary>An answer is about the disk as the question found it: written again meanwhile, it is asked about again.</summary>
    [AvaloniaFact]
    public void AChangeThatLandsDuringTheQuestionIsAskedAboutToo()
    {
        Edited("A.txt");
        File.WriteAllText(At("A.txt"), Theirs);
        window.ChangedOnDiskPromptRunner = dialog =>
        {
            asked.Add(dialog.Question);
            if (asked.Count == 1)
            {
                File.WriteAllText(At("A.txt"), "theirs again\n");
                return Task.FromResult(ChangedOnDiskChoice.Overwrite);
            }
            return Task.FromResult(ChangedOnDiskChoice.Cancel);
        };
        Save();
        Assert.Equal(2, asked.Count);
        Assert.Equal("theirs again\n", Read("A.txt"));
    }

    /// <summary>Text typed while it asks (another split, an agent) is not dropped by an answer given before it.</summary>
    [AvaloniaFact]
    public void TextTypedDuringTheQuestionIsNotReloadedOver()
    {
        OpenDocument a = Edited("A.txt");
        File.WriteAllText(At("A.txt"), Theirs);
        window.ChangedOnDiskPromptRunner = dialog =>
        {
            asked.Add(dialog.Question);
            if (asked.Count == 1)
            {
                Type(a, "more\n");
                return Task.FromResult(ChangedOnDiskChoice.Reload);
            }
            return Task.FromResult(ChangedOnDiskChoice.Cancel);
        };
        Save();
        Assert.Equal(2, asked.Count);
        Assert.StartsWith("more\n", a.Text.Snapshot.ToString(), StringComparison.Ordinal);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void AFileGoneIsAskedAbout(bool renamed)
    {
        OpenDocument a = Edited("A.txt");
        if (renamed) File.Move(At("A.txt"), At("Moved.txt"));
        else File.Delete(At("A.txt"));
        Answer(ChangedOnDiskChoice.Cancel);
        Save();
        Assert.Contains("no longer on disk", Assert.Single(asked), StringComparison.Ordinal);
        Assert.False(File.Exists(At("A.txt")));
        Assert.True(a.IsModified);
        Answer(ChangedOnDiskChoice.Overwrite);
        Save();
        Assert.Equal(Typed + "A.txt\n", Read("A.txt"));
        Assert.False(a.IsModified);
    }

    [AvaloniaFact]
    public void AFileGoneCanBeClosedInstead()
    {
        Edited("A.txt");
        File.Delete(At("A.txt"));
        Answer(ChangedOnDiskChoice.Reload);
        Save();
        Assert.Null(window.FindOpenDocument(At("A.txt")));
        Assert.False(File.Exists(At("A.txt")));
    }

    [AvaloniaFact]
    public void TheSameTextAgainAsksNothing()
    {
        Edited("A.txt");
        // A checkout away and back: another file with the same text, at another time.
        File.Delete(At("A.txt"));
        File.WriteAllText(At("A.txt"), "A.txt\n");
        File.SetLastWriteTimeUtc(At("A.txt"), DateTime.UtcNow.AddHours(1));
        Answer(ChangedOnDiskChoice.Cancel);
        Save();
        Assert.Empty(asked);
        Assert.Equal(Typed + "A.txt\n", Read("A.txt"));
    }

    [AvaloniaFact]
    public void AnEncodingChangedAloneIsKeptAndAsksNothing()
    {
        Edited("A.txt");
        File.WriteAllText(At("A.txt"), "A.txt\n", new UnicodeEncoding(false, true));
        Answer(ChangedOnDiskChoice.Cancel);
        Save();
        Assert.Empty(asked);
        byte[] bytes = File.ReadAllBytes(At("A.txt"));
        Assert.Equal([0xFF, 0xFE], bytes[..2]);
        Assert.Equal(Typed + "A.txt\n", Encoding.Unicode.GetString(bytes[2..]));
    }

    [AvaloniaTheory]
    [InlineData("\n", "\r\n")]
    [InlineData("\r\n", "\n")]
    [InlineData("\r\n", "\r")]
    [InlineData("\n", "\r")]
    public void LineBreaksChangedAloneAreKeptAndAskNothing(string before, string after)
    {
        File.WriteAllText(At("A.txt"), $"one{before}two{before}");
        OpenDocument a = Edited("A.txt", "mine ");
        File.WriteAllText(At("A.txt"), $"one{after}two{after}");
        Answer(ChangedOnDiskChoice.Cancel);
        Save();
        Assert.Empty(asked);
        Assert.Equal($"mine one{after}two{after}", Read("A.txt"));
        Assert.False(a.IsModified);
    }

    [AvaloniaFact]
    public void AFileInTwoSplitsIsOneFile()
    {
        OpenDocument a = Edited("A.txt");
        window.Actions.Registry.Run(AppActions.SplitRight);
        Dispatcher.UIThread.RunJobs();
        File.WriteAllText(At("A.txt"), Theirs);
        Answer(ChangedOnDiskChoice.Reload);
        Save();
        Assert.Single(asked);
        Assert.Equal(Theirs, a.Text.Snapshot.ToString());
        Save();
        Assert.Single(asked);
    }

    [AvaloniaFact]
    public void AFileNotTypedInIsReadAgainRatherThanWrittenOver()
    {
        window.OpenSource(At("A.txt"));
        File.WriteAllText(At("A.txt"), Theirs);
        Answer(ChangedOnDiskChoice.Overwrite);
        Save();
        Assert.Empty(asked);
        Assert.Equal(Theirs, Read("A.txt"));
        Assert.Equal(Theirs, window.ShownDocument!.Text.Snapshot.ToString());
    }

    [AvaloniaFact]
    public void SaveAllSavesWhatIsSafeAndSaysTheRestOnce()
    {
        OpenDocument a = Edited("A.txt");
        OpenDocument b = Edited("B.txt");
        OpenDocument c = Edited("C.txt");
        File.WriteAllText(At("A.txt"), Theirs);
        File.WriteAllText(At("B.txt"), Theirs);
        Answer(ChangedOnDiskChoice.Overwrite);
        window.Actions.Registry.Run(AppActions.SaveAll);
        Assert.Empty(asked);
        Assert.Equal((true, true, false), (a.IsModified, b.IsModified, c.IsModified));
        Assert.Equal(Theirs, Read("A.txt"));
        Assert.Equal(Theirs, Read("B.txt"));
        Assert.Equal(Typed + "C.txt\n", Read("C.txt"));
        Assert.Contains("A.txt, B.txt changed on disk", window.StatusText, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public void SaveAllAsksOfTheOneLeft()
    {
        Edited("A.txt");
        Edited("B.txt");
        File.WriteAllText(At("A.txt"), Theirs);
        Answer(ChangedOnDiskChoice.Overwrite);
        window.Actions.Registry.Run(AppActions.SaveAll);
        Assert.Single(asked);
        Assert.Equal(Typed + "A.txt\n", Read("A.txt"));
        Assert.Equal(Typed + "B.txt\n", Read("B.txt"));
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void AutosaveLeavesItUnsavedSaysSoOnceAndAsksNothing(bool gone)
    {
        OpenDocument a = Edited("A.txt");
        if (gone) File.Delete(At("A.txt"));
        else File.WriteAllText(At("A.txt"), Theirs);
        Answer(ChangedOnDiskChoice.Overwrite);
        window.Autosaves = true;
        window.Autosave();
        Assert.Empty(asked);
        Assert.True(a.IsModified);
        Assert.Equal(gone ? null : Theirs, File.Exists(At("A.txt")) ? Read("A.txt") : null);
        Assert.Contains("autosave left it unsaved", window.StatusText, StringComparison.Ordinal);
        window.StatusText = "another";
        window.Autosave();
        Assert.Equal("another", window.StatusText);
    }

    [AvaloniaFact]
    public void AnAgentsSaveLeavesItUnsavedAndSaysWhy()
    {
        OpenDocument a = Edited("A.txt");
        File.WriteAllText(At("A.txt"), Theirs);
        Answer(ChangedOnDiskChoice.Overwrite);
        (int total, IReadOnlyList<(string Path, string Why)> failed) = window.SaveAllForAgent();
        Assert.Equal(1, total);
        Assert.Single(failed);
        Assert.NotNull(window.SaveDocumentForAgent(a).Refused);
        Assert.Empty(asked);
        Assert.Equal(Theirs, Read("A.txt"));
        Assert.True(a.IsModified);
    }

    [AvaloniaFact]
    public void ClosingATabKeepsItOpenRatherThanWriteOver()
    {
        OpenDocument a = Edited("A.txt");
        File.WriteAllText(At("A.txt"), Theirs);
        Assert.False(window.CloseTab(a));
        Assert.Equal(Theirs, Read("A.txt"));
        Assert.Contains("A.txt stays open", window.StatusText, StringComparison.Ordinal);
    }

    /// <summary>A change of how the file is stored writes the file too, and so does its Undo.</summary>
    [AvaloniaFact]
    public void ConvertingAndItsUndoDoNotWriteOverEither()
    {
        window.OpenSource(At("A.txt"));
        OpenDocument a = window.ShownDocument!;
        window.ConvertLineSeparators(a, LineSeparator.CRLF);
        Assert.Equal("A.txt\r\n", Read("A.txt"));
        File.WriteAllText(At("A.txt"), Theirs);
        a.Text.Undo();
        Assert.Equal(Theirs, Read("A.txt"));
        window.ConvertLineSeparators(a, LineSeparator.CRLF);
        Assert.Equal(Theirs, Read("A.txt"));
    }

    [AvaloniaFact]
    public void TheQuestionsButtonsAnswerIt()
    {
        ChangedOnDiskDialog dialog = new("A.txt", new DiskLook(DiskState.Changed, new FileText(Theirs, new UTF8Encoding(false), false), "x"));
        dialog.Show();
        Assert.True(dialog.DifferenceButton!.IsDefault);
        dialog.OverwriteButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        Assert.Equal(ChangedOnDiskChoice.Overwrite, dialog.Chosen);
        ChangedOnDiskDialog gone = new("A.txt", new DiskLook(DiskState.Gone));
        Assert.Null(gone.DifferenceButton);
        Assert.Equal("Close File", gone.ReloadButton!.Content);
        Assert.Null(new ChangedOnDiskDialog("A.txt", new DiskLook(DiskState.Unread)).ReloadButton);
    }

    private string At(string name) => Path.Combine(root, name);

    private string Read(string name) => File.ReadAllText(At(name));

    private void Save() => window.Actions.TryExecute(WayfarerWanderer.App.EditorActions.SaveSource);

    private void Answer(ChangedOnDiskChoice choice) => window.ChangedOnDiskPromptRunner = dialog =>
    {
        asked.Add(dialog.Question);
        return Task.FromResult(choice);
    };

    private OpenDocument Edited(string name, string typed = Typed)
    {
        window.OpenSource(At(name));
        OpenDocument open = window.ShownDocument!;
        Type(open, typed);
        return open;
    }

    private static void Type(OpenDocument open, string typed = Typed) =>
        open.Text.Edit([new TextEdit(0, 0, typed)], SelectionSet.Single(0), SelectionSet.Single(0));

    /// <summary>A file Windows lets nothing read just as a save begins, right after it was found unchanged: the save waits and
    /// lands over what the file held alone. What another program wrote in that gap stands, the text unsaved again, and the next
    /// Save asks.</summary>
    [AvaloniaTheory]
    [InlineData("save", false)]
    [InlineData("save", true)]
    [InlineData("agent", false)]
    [InlineData("agent", true)]
    [InlineData("breaks", false)]
    [InlineData("breaks", true)]
    public async Task AFileUnreadAsASaveBeginsIsNotWrittenOverBlind(string by, bool changedInTheGap)
    {
        if (by == "agent")
        {
            await window.OpenWorkspaceAsync(root, TestContext.Current.CancellationToken);
        }
        OpenDocument a = Edited("A.txt");
        if (by == "breaks")
        {
            Save();
        }
        string held = Read("A.txt");
        void Outside(string path)
        {
            FileText.Writing -= Outside;
            if (changedInTheGap)
            {
                File.WriteAllText(At("A.txt"), Theirs);
            }
        }
        FileText.UnreadForTest = At("A.txt");
        FileText.Writing += Outside;
        try
        {
            switch (by)
            {
                case "agent":
                    Assert.Null(window.SaveDocumentForAgent(a).Refused);
                    break;
                case "breaks":
                    window.ConvertLineSeparators(a, LineSeparator.CRLF);
                    break;
                default:
                    Save();
                    break;
            }
        }
        finally
        {
            FileText.UnreadForTest = null;
            FileText.Writing -= Outside;
        }
        // Held for now, whatever the file holds.
        Assert.Equal(changedInTheGap ? Theirs : held, Read("A.txt"));
        Assert.False(a.Landing.IsCompleted);
        await Wait.UntilAsync(() => a.Landing.IsCompleted && a.IsModified == changedInTheGap, "the save to land or be refused", () => window.StatusText ?? string.Empty);
        Assert.Equal(changedInTheGap ? Theirs : by == "breaks" ? held.ReplaceLineEndings("\r\n") : Typed + "A.txt\n", Read("A.txt"));
        Assert.Empty(asked);
        Answer(ChangedOnDiskChoice.Cancel);
        Type(a);
        Save();
        Assert.Equal(changedInTheGap ? 1 : 0, asked.Count);
        Assert.Equal(changedInTheGap, Read("A.txt") == Theirs);
    }

    /// <summary>A save Windows held back lands over what the file held as it began, or the save before it, and over nothing another program wrote meanwhile.</summary>
    [AvaloniaTheory]
    [InlineData("before", true)]
    [InlineData("earlier", true)]
    [InlineData("theirs", false)]
    [InlineData(null, false)]
    public async Task ASaveHeldBackLandsOnlyOverWhatItKnows(string? there, bool lands)
    {
        string folder = TestFolders.Create("wayfarer-landing-");
        try
        {
            string file = Path.Combine(folder, "a.txt");
            byte[] mine = "mine"u8.ToArray();
            File.WriteAllText(file, "before");
            byte[] stood = FileText.PrintOf(file)!;
            foreach (bool isQueued in new[] { false, true })
            {
                if (there is null) File.Delete(file);
                else File.WriteAllText(file, there);
                string temporary = Path.Combine(folder, "a.new");
                if (!isQueued) File.WriteAllBytes(temporary, mine);
                Exception? refused = await (isQueued
                    ? FileText.LandAsync(file, file, mine, null, null, (Task.FromResult<Exception?>(null), "earlier"u8.ToArray()), null, stood)
                    : FileText.LandAsync(file, file, mine, null, null, null, (temporary, null), there == "earlier" ? System.Security.Cryptography.SHA256.HashData("earlier"u8) : stood));
                Assert.Equal(lands, refused is null);
                Assert.Equal(lands ? "mine" : there, File.Exists(file) ? File.ReadAllText(file) : null);
                Assert.False(File.Exists(temporary));
            }
        }
        finally
        {
            TestFolders.Delete(folder);
        }
    }
}
