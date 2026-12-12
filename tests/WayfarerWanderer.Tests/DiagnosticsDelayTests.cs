using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Passenger.Editor;
using Passenger.Text;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Shell.Settings;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>Diagnostics while typing: what the server newly finds in the file typed in waits for typing to pause, what it
/// no longer finds clears at once, and each answer lands where the text it was found in has moved to, an older one dropped.</summary>
public sealed class DiagnosticsDelayTests
{
    private const string Source = "class Main {\n    int x = missing;\n}\n";

    [AvaloniaFact]
    public async Task NewDiagnosticsWaitForTypingToPauseAndFixedOnesClearAtOnce()
    {
        string root = Directory.CreateTempSubdirectory("wayfarer-diag-delay-").FullName;
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Show();
        try
        {
            string java = Path.Combine(root, "Main.java");
            File.WriteAllText(java, Source);
            window.OpenSource(java);
            JvmDiagnostic missing = Unresolved(java, "missing", 1, 12);
            JvmDiagnostic other = Unresolved(java, "other", 1, 12);

            // Not typing: shown as it comes.
            window.ApplyDiagnostics(java, [missing]);
            Assert.Single(window.Editor.Decorations.Markers);

            using (window.HoldDiagnosticsPause())
            {
                window.Editor.Document.Rewrite(0, 0, " ");
                Dispatcher.UIThread.RunJobs();

                // A new one waits; the one still found stays.
                window.ApplyDiagnostics(java, [missing, other]);
                Assert.Equal(["missing cannot be resolved to a variable"], window.Editor.Decorations.Markers.Select(m => m.Said));
                Assert.Single(window.ProblemsTool.Items);
                Assert.True(window.HoldsDiagnostics);

                // The one fixed clears at once; the new one still waits.
                window.ApplyDiagnostics(java, [other]);
                Assert.Empty(window.Editor.Decorations.Markers);
                Assert.Empty(window.ProblemsTool.Items);
                Assert.True(window.HoldsDiagnostics);
            }

            // Typing paused: the new one shows.
            await Settled(() => window.Editor.Decorations.Markers.Count == 1);
            Assert.Equal("other cannot be resolved to a variable", window.Editor.Decorations.Markers[0].Said);
            Assert.Single(window.ProblemsTool.Items);
            Assert.False(window.HoldsDiagnostics);
        }
        finally
        {
            window.Close();
            Directory.Delete(root, true);
        }
    }

    [AvaloniaFact]
    public void NewDiagnosticsOnTheLineTypedOnWaitUntilTheCaretLeavesIt()
    {
        string root = Directory.CreateTempSubdirectory("wayfarer-diag-line-").FullName;
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Show();
        try
        {
            // Typing elsewhere has paused at once: only the line typed on waits.
            window.SettingsKept.Update(s => s with { DiagnosticsDelay = 0 });
            Dispatcher.UIThread.RunJobs();
            string java = Path.Combine(root, "Main.java");
            File.WriteAllText(java, Source);
            window.OpenSource(java);
            Dispatcher.UIThread.RunJobs();
            TextDocument document = window.Editor.Document;
            JvmDiagnostic above = Unresolved(java, "Main", 0, 6);
            JvmDiagnostic typedOn = Unresolved(java, "missing", 1, 12);
            JvmDiagnostic fixedOne = Unresolved(java, "fixed", 1, 4);
            window.ApplyDiagnostics(java, [fixedOne]);
            Assert.Single(window.Editor.Decorations.Markers);

            using (window.HoldEditedLinePause())
            {
                int end = document.Snapshot.GetLine(1).End;
                window.Editor.Select(new TextRange(end, end));
                window.Editor.Type(" ");
                Dispatcher.UIThread.RunJobs();

                // The new one on the line typed on waits; the new one above shows; the one fixed clears at once.
                window.ApplyDiagnostics(java, [above, typedOn]);
                Assert.Equal(["Main cannot be resolved to a variable"], window.Editor.Decorations.Markers.Select(m => m.Said));
                Assert.Single(window.ProblemsTool.Items);
                Assert.True(window.HoldsDiagnostics);

                // The caret moves along the line: it still waits.
                window.Editor.Select(new TextRange(end - 3, end - 3));
                Dispatcher.UIThread.RunJobs();
                Assert.True(window.HoldsDiagnostics);

                // The caret leaves the line: it shows, the wait not yet over.
                window.Editor.Select(new TextRange(0, 0));
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(2, window.Editor.Decorations.Markers.Count);
                Assert.Equal(2, window.ProblemsTool.Items.Count);
                Assert.False(window.HoldsDiagnostics);

                // One shown already stays while that line is typed on again.
                window.Editor.Type(" ");
                Dispatcher.UIThread.RunJobs();
                window.ApplyDiagnostics(java, [above, typedOn]);
                Assert.Equal(2, window.Editor.Decorations.Markers.Count);
                Assert.False(window.HoldsDiagnostics);

                // A change made from outside the editor (a reload, a refactoring) holds nothing on the caret's line.
                end = document.Snapshot.GetLine(1).End;
                window.Editor.Select(new TextRange(end, end));
                document.Rewrite(end, 0, " ");
                Dispatcher.UIThread.RunJobs();
                window.ApplyDiagnostics(java, [above, typedOn, Unresolved(java, "other", 1, 12)]);
                Assert.Equal(3, window.Editor.Decorations.Markers.Count);
                Assert.False(window.HoldsDiagnostics);
            }
        }
        finally
        {
            window.SettingsKept.Update(_ => new AppSettings());
            window.Close();
            Directory.Delete(root, true);
        }
    }

    [AvaloniaFact]
    public async Task DefaultHoldsEditedLineWithoutTimingOutUntilTheCaretLeavesIt()
    {
        string root = Directory.CreateTempSubdirectory("wayfarer-diag-until-leave-").FullName;
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Show();
        try
        {
            window.SettingsKept.Update(s => s with { DiagnosticsDelay = 0, EditedLineDiagnosticsDelay = 50 });
            Dispatcher.UIThread.RunJobs();
            string java = Path.Combine(root, "Main.java");
            File.WriteAllText(java, Source);
            window.OpenSource(java);
            Dispatcher.UIThread.RunJobs();
            int end = window.Editor.Document.Snapshot.GetLine(1).End;
            window.Editor.Select(new TextRange(end, end));
            window.Editor.Type(" ");
            Dispatcher.UIThread.RunJobs();

            // Default UntilLeave: stays held past the delay value while the caret remains on the line.
            window.ApplyDiagnostics(java, [Unresolved(java, "missing", 1, 12)]);
            Assert.Empty(window.Editor.Decorations.Markers);
            Assert.True(window.HoldsDiagnostics);
            await Task.Delay(150);
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(window.Editor.Decorations.Markers);
            Assert.True(window.HoldsDiagnostics);

            // Moving to another line reveals it immediately.
            window.Editor.Select(new TextRange(0, 0));
            Dispatcher.UIThread.RunJobs();
            Assert.Single(window.Editor.Decorations.Markers);
            Assert.False(window.HoldsDiagnostics);
        }
        finally
        {
            window.SettingsKept.Update(_ => new AppSettings());
            window.Close();
            Directory.Delete(root, true);
        }
    }

    [AvaloniaFact]
    public void ExplicitSaveRevealsHeldErrorsOnTheCurrentLine()
    {
        string root = Directory.CreateTempSubdirectory("wayfarer-diag-save-").FullName;
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Show();
        try
        {
            string java = Path.Combine(root, "Main.java");
            File.WriteAllText(java, Source);
            window.OpenSource(java);
            Dispatcher.UIThread.RunJobs();
            int end = window.Editor.Document.Snapshot.GetLine(1).End;
            window.Editor.Select(new TextRange(end, end));
            window.Editor.Type(" ");
            Dispatcher.UIThread.RunJobs();

            window.ApplyDiagnostics(java, [Unresolved(java, "missing", 1, 12)]);
            Assert.Empty(window.Editor.Decorations.Markers);
            Assert.True(window.HoldsDiagnostics);

            Assert.True(window.Actions.TryExecute(WayfarerWanderer.App.EditorActions.SaveSource));
            Dispatcher.UIThread.RunJobs();
            Assert.Single(window.Editor.Decorations.Markers);
            Assert.False(window.HoldsDiagnostics);
        }
        finally
        {
            window.SettingsKept.Update(_ => new AppSettings());
            window.Close();
            Directory.Delete(root, true);
        }
    }

    [AvaloniaFact]
    public async Task PressingEnterMovesHoldToNewLineAndPreviousLineWaitsForDiagnosticsDelay()
    {
        string root = Directory.CreateTempSubdirectory("wayfarer-diag-enter-").FullName;
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Show();
        try
        {
            window.SettingsKept.Update(s => s with { DiagnosticsDelay = 60 });
            Dispatcher.UIThread.RunJobs();
            string java = Path.Combine(root, "Main.java");
            File.WriteAllText(java, Source);
            window.OpenSource(java);
            Dispatcher.UIThread.RunJobs();
            int end = window.Editor.Document.Snapshot.GetLine(1).End;
            window.Editor.Select(new TextRange(end, end));
            window.Editor.Type(" ");
            Dispatcher.UIThread.RunJobs();

            JvmDiagnostic firstLine = Unresolved(java, "missing", 1, 12);
            window.ApplyDiagnostics(java, [firstLine]);
            Assert.Empty(window.Editor.Decorations.Markers);

            using (window.HoldDiagnosticsPause())
            {
                Assert.True(window.Editor.TryExecute(Passenger.Editor.EditorActions.NewLine));
                Dispatcher.UIThread.RunJobs();

                // While DiagnosticsDelay is still running, the previous line's error still waits.
                JvmDiagnostic secondLine = Unresolved(java, "other", 2, 4);
                window.ApplyDiagnostics(java, [firstLine, secondLine]);
                Assert.Empty(window.Editor.Decorations.Markers);
                Assert.True(window.HoldsDiagnostics);
            }

            // Once DiagnosticsDelay settles, the previous line's error shows while the new line stays held.
            await Settled(() => window.Editor.Decorations.Markers.Count == 1);
            Assert.Equal(["missing cannot be resolved to a variable"], window.Editor.Decorations.Markers.Select(m => m.Said));
            Assert.True(window.HoldsDiagnostics);
        }
        finally
        {
            window.SettingsKept.Update(_ => new AppSettings());
            window.Close();
            Directory.Delete(root, true);
        }
    }

    [AvaloniaFact]
    public void EnterSplittingBracesKeepsHoldOnTheNewInnerLine()
    {
        string root = Directory.CreateTempSubdirectory("wayfarer-diag-split-").FullName;
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Show();
        try
        {
            window.SettingsKept.Update(s => s with { DiagnosticsDelay = 0 });
            Dispatcher.UIThread.RunJobs();
            string java = Path.Combine(root, "Main.java");
            File.WriteAllText(java, "class Main {\n    void run() {}\n}\n");
            window.OpenSource(java);
            Dispatcher.UIThread.RunJobs();
            TextDocument document = window.Editor.Document;
            int between = document.Snapshot.ToString().IndexOf("{}", StringComparison.Ordinal) + 1;
            window.Editor.Select(new TextRange(between, 0));
            Assert.True(window.Editor.TryExecute(Passenger.Editor.EditorActions.NewLine));
            Dispatcher.UIThread.RunJobs();

            // Caret landed on line 2 (between '{' on line 1 and '}' on line 3): new error on line 2 stays held.
            Assert.Equal(2, window.Editor.CaretPosition.Line);
            window.ApplyDiagnostics(java, [Unresolved(java, "missing", 2, 4)]);
            Assert.Empty(window.Editor.Decorations.Markers);
            Assert.True(window.HoldsDiagnostics);

            // Leaving the inner line reveals it.
            window.Editor.Select(new TextRange(0, 0));
            Dispatcher.UIThread.RunJobs();
            Assert.Single(window.Editor.Decorations.Markers);
            Assert.False(window.HoldsDiagnostics);
        }
        finally
        {
            window.SettingsKept.Update(_ => new AppSettings());
            window.Close();
            Directory.Delete(root, true);
        }
    }

    [AvaloniaFact]
    public void CompletionEditHoldsNewErrorsOnTheCaretLine()
    {
        string root = Directory.CreateTempSubdirectory("wayfarer-diag-complete-").FullName;
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Show();
        try
        {
            window.SettingsKept.Update(s => s with { DiagnosticsDelay = 0 });
            Dispatcher.UIThread.RunJobs();
            string java = Path.Combine(root, "Main.java");
            File.WriteAllText(java, Source);
            window.OpenSource(java);
            Dispatcher.UIThread.RunJobs();
            TextDocument document = window.Editor.Document;
            int end = document.Snapshot.GetLine(1).End;
            window.Editor.Select(new TextRange(end, 0));

            // Completion inserts via document.Edit + GoTo + HoldCaretLineAsEdited (outside CodeEditor.IsEditingAtCarets).
            document.Edit([new TextEdit(end, 0, " + ")], SelectionSet.Single(end), SelectionSet.Single(end + 3));
            window.Editor.GoTo(document.Snapshot.GetPosition(end + 3));
            window.HoldCaretLineAsEdited();
            Dispatcher.UIThread.RunJobs();

            window.ApplyDiagnostics(java, [Unresolved(java, "missing", 1, 12)]);
            Assert.Empty(window.Editor.Decorations.Markers);
            Assert.True(window.HoldsDiagnostics);

            window.Editor.Select(new TextRange(0, 0));
            Dispatcher.UIThread.RunJobs();
            Assert.Single(window.Editor.Decorations.Markers);
            Assert.False(window.HoldsDiagnostics);
        }
        finally
        {
            window.SettingsKept.Update(_ => new AppSettings());
            window.Close();
            Directory.Delete(root, true);
        }
    }

    [AvaloniaFact]
    public async Task TheEditedLinesWaitRunsOutAndNoneHoldsItLongerThanTheFile()
    {
        string root = Directory.CreateTempSubdirectory("wayfarer-diag-line-delay-").FullName;
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Show();
        try
        {
            window.SettingsKept.Update(s => s with { DiagnosticsDelay = 0, ProblemsHeldUntil = ProblemHoldWait.AfterDelay, EditedLineDiagnosticsDelay = 100 });
            Dispatcher.UIThread.RunJobs();
            string java = Path.Combine(root, "Main.java");
            File.WriteAllText(java, Source);
            window.OpenSource(java);
            Dispatcher.UIThread.RunJobs();
            int end = window.Editor.Document.Snapshot.GetLine(1).End;
            window.Editor.Select(new TextRange(end, end));
            window.Editor.Type(" ");
            Dispatcher.UIThread.RunJobs();

            // Held while the caret stays, until the edited line's wait runs out.
            window.ApplyDiagnostics(java, [Unresolved(java, "missing", 1, 12)]);
            Assert.Empty(window.Editor.Decorations.Markers);
            await Settled(() => window.Editor.Decorations.Markers.Count == 1);
            Assert.False(window.HoldsDiagnostics);

            // 0 in AfterDelay mode: the line typed on waits no longer than the rest of the file.
            window.SettingsKept.Update(s => s with { EditedLineDiagnosticsDelay = 0 });
            Dispatcher.UIThread.RunJobs();
            window.Editor.Type(" ");
            Dispatcher.UIThread.RunJobs();
            window.ApplyDiagnostics(java, [Unresolved(java, "missing", 1, 12), Unresolved(java, "other", 1, 12)]);
            Assert.Equal(2, window.Editor.Decorations.Markers.Count);
            Assert.False(window.HoldsDiagnostics);

            // Off: the line typed on waits no longer than the rest of the file even with a non-zero delay.
            window.SettingsKept.Update(s => s with { ProblemsHeldUntil = ProblemHoldWait.Off, EditedLineDiagnosticsDelay = 3000 });
            Dispatcher.UIThread.RunJobs();
            window.Editor.Type(" ");
            Dispatcher.UIThread.RunJobs();
            window.ApplyDiagnostics(java, [Unresolved(java, "missing", 1, 12), Unresolved(java, "other", 1, 12), Unresolved(java, "third", 1, 12)]);
            Assert.Equal(3, window.Editor.Decorations.Markers.Count);
            Assert.False(window.HoldsDiagnostics);
        }
        finally
        {
            window.SettingsKept.Update(_ => new AppSettings());
            window.Close();
            Directory.Delete(root, true);
        }
    }

    [AvaloniaFact]
    public async Task DiagnosticsLandWhereTheTextTheyWereFoundInMovedAndOlderOnesAreDropped()
    {
        string root = Directory.CreateTempSubdirectory("wayfarer-diag-version-").FullName;
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Show();
        try
        {
            string java = Path.Combine(root, "Main.java");
            File.WriteAllText(java, Source);
            window.OpenSource(java);
            TextDocument document = window.Editor.Document;
            int older = document.Version;
            document.Rewrite(0, 0, "\n");
            window.TrackSentText(java, document);
            int sent = document.Version;

            // Typed after the send: a line above, and a word before the name on its own line.
            document.Rewrite(0, 0, "// note\n");
            int line = document.Snapshot.GetLineStart(3);
            document.Rewrite(line + 4, 0, "final ");
            Dispatcher.UIThread.RunJobs();

            // Found in the text as sent, where "missing" stood on line 2 at column 12.
            window.ApplyDiagnostics(java, [Unresolved(java, "missing", 2, 12)], sent);
            await Settled(() => window.Editor.Decorations.Markers.Count == 1);
            Assert.Equal("missing", document.Snapshot.GetText(window.Editor.Decorations.Markers[0].Range));

            // An answer for a text older than the one sent changes nothing.
            window.ApplyDiagnostics(java, [], older);
            Assert.Single(window.Editor.Decorations.Markers);
            Assert.Single(window.ProblemsTool.Items);
        }
        finally
        {
            window.Close();
            Directory.Delete(root, true);
        }
    }

    [AvaloniaFact]
    public async Task WarningsOfTheLastAnswerWithoutErrorsStayWhileTheFileHasErrors()
    {
        string root = Directory.CreateTempSubdirectory("wayfarer-diag-good-").FullName;
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Show();
        try
        {
            string java = Path.Combine(root, "Main.java");
            File.WriteAllText(java, "class Main {\n    void main() {\n        int k = 3;\n        int y = 5;\n        go();\n    }\n}\n");
            window.OpenSource(java);
            // The window takes the file from disk again as it is first activated, over edits made without typing.
            Dispatcher.UIThread.RunJobs();
            TextDocument document = window.Editor.Document;
            int semicolon = document.Snapshot.GetLineStart(4) + 12;
            JvmDiagnostic insert = new(java, 4, 11, 4, 12, JvmDiagnosticSeverity.Error,
                "Syntax error, insert \";\" to complete BlockStatements", "1610612976");

            window.TrackSentText(java, document);
            window.ApplyDiagnostics(java, [Unused(java, "k", 2), Unused(java, "y", 3)], document.Version);
            await Settled(() => window.Editor.Decorations.Markers.Count == 2);

            // The semicolon deleted: the compiler stops looking into the method, so it no longer says k and y are unused.
            document.Rewrite(semicolon, 1, string.Empty);
            window.TrackSentText(java, document);
            window.ApplyDiagnostics(java, [insert], document.Version);
            await Settled(() => window.Editor.Decorations.Markers.Count == 3);
            Assert.Equal(["k", "y"], Underlined(window, MarkerKind.Warning));
            Assert.Equal(3, window.ProblemsTool.Items.Count);

            // One it still says shows once.
            window.ApplyDiagnostics(java, [insert, Unused(java, "y", 3)], document.Version);
            Assert.Equal(["k", "y"], Underlined(window, MarkerKind.Warning));
            Assert.Equal(3, window.ProblemsTool.Items.Count);

            // Typed against k: its warning no longer stands for what is there.
            document.Rewrite(document.Snapshot.GetLineStart(2) + 13, 0, "k");
            window.TrackSentText(java, document);
            window.ApplyDiagnostics(java, [insert], document.Version);
            await Settled(() => window.Editor.Decorations.Markers.Count == 2);
            Assert.Equal(["y"], Underlined(window, MarkerKind.Warning));

            // An answer without errors says what stands, and the next error keeps only that.
            document.Rewrite(semicolon + 1, 0, ";");
            window.TrackSentText(java, document);
            window.ApplyDiagnostics(java, [], document.Version);
            Assert.Empty(window.Editor.Decorations.Markers);
            document.Rewrite(semicolon + 1, 1, string.Empty);
            window.TrackSentText(java, document);
            window.ApplyDiagnostics(java, [insert], document.Version);
            await Settled(() => window.Editor.Decorations.Markers.Count == 1);
            Assert.Empty(Underlined(window, MarkerKind.Warning));
        }
        finally
        {
            window.Close();
            Directory.Delete(root, true);
        }
    }

    [AvaloniaFact]
    public void SettingsSetsTheDelayAndNoneShowsWhatComesWhileTyping()
    {
        string root = Directory.CreateTempSubdirectory("wayfarer-diag-setting-").FullName;
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Show();
        SettingsDialog dialog = window.ShowSettings();
        try
        {
            dialog.Page = SettingsDialog.AnalysisPage;
            Assert.Contains("Error highlighting delay", dialog.Shown);
            Assert.Contains("Hold new problems where you are typing", dialog.Shown);
            Assert.Contains("Error highlighting delay where you are typing", dialog.Shown);
            Assert.Contains("Hold new problems while typing in", dialog.Shown);
            Assert.Contains("What waits where you are typing", dialog.Shown);
            Assert.Equal(ProblemHoldWait.UntilLeave, window.SettingsKept.Value.ProblemsHeldUntil);
            Assert.Equal(ProblemHoldScope.Line, window.SettingsKept.Value.ProblemsHeldIn);
            Assert.Equal(AppSettings.DefaultEditedLineDiagnosticsDelay, window.SettingsKept.Value.EditedLineDiagnosticsDelay);
            Assert.Equal(AppSettings.DefaultDiagnosticsDelay, window.SettingsKept.Value.DiagnosticsDelay);
            Assert.False(Declared.EditedLineDiagnosticsDelay.Row!.When!.Holds(window.SettingsKept.Value));
            Assert.True(Declared.EditedLineDiagnosticsDelay.Row!.When!.Holds(window.SettingsKept.Value with { ProblemsHeldUntil = ProblemHoldWait.AfterDelay }));
            dialog.Change(s => s with { DiagnosticsDelay = 0 });
            dialog.Ok();
            Dispatcher.UIThread.RunJobs();

            string java = Path.Combine(root, "Main.java");
            File.WriteAllText(java, Source);
            window.OpenSource(java);
            window.Editor.Document.Rewrite(0, 0, " ");
            Dispatcher.UIThread.RunJobs();
            window.ApplyDiagnostics(java, [Unresolved(java, "missing", 1, 12)]);
            Assert.Single(window.Editor.Decorations.Markers);
            Assert.False(window.HoldsDiagnostics);
        }
        finally
        {
            dialog.Close();
            window.SettingsKept.Update(_ => new AppSettings());
            window.Close();
            Directory.Delete(root, true);
        }
    }

    private static JvmDiagnostic Unresolved(string path, string name, int line, int column) =>
        new(path, line, column, line, column + name.Length, JvmDiagnosticSeverity.Error, $"{name} cannot be resolved to a variable", "570425394");

    private static JvmDiagnostic Unused(string path, string name, int line) =>
        new(path, line, 12, line, 13, JvmDiagnosticSeverity.Warning, $"The value of the local variable {name} is not used", "536870973");

    private static List<string> Underlined(EditorWindow window, MarkerKind kind) =>
        [.. window.Editor.Decorations.Markers.Where(m => m.Kind == kind).Select(m => window.Editor.Document.Snapshot.GetText(m.Range)).Order()];

    /// <summary>Waits, running the window's work, until a condition holds; fails after three seconds.</summary>
    private static async Task Settled(Func<bool> holds)
    {
        for (int i = 0; i < 300 && !holds(); i++)
        {
            await Task.Delay(10);
            Dispatcher.UIThread.RunJobs();
        }
        Assert.True(holds());
    }
}
