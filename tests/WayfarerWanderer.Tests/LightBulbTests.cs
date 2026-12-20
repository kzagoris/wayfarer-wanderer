using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Passenger.Editor;
using Passenger.Text;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Navigation;
using WayfarerWanderer.App.Shell.Settings;
using WayfarerWanderer.App.Shell.State;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>The light bulb beside the caret's line: lit where Show Context Actions lists a fix of a problem the line
/// shows, an outline where refactorings alone stand, none where nothing is offered — asked once the caret rests, never
/// while typing or in plain text, never again for the same text, caret and problems, and never starting a server;
/// dropped at an edit, a caret move, a file switch or asking for the list; standing in the bookmarks' strip.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed class LightBulbTests
{
    private const string Source = "class Main {\n    int x = missing;\n    int unused;\n}\n";

    [AvaloniaFact]
    public async Task LitForAFixOfALinesProblemUnlitForRefactoringsAloneNoneForNothingAndNothingAskedTwice()
    {
        (TimeSpan fixes, TimeSpan refactorings) = ShortenPauses();
        string root = TestFolders.Create("wayfarer-light-bulb-");
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Show();
        try
        {
            string java = Open(window, root);
            window.ApplyDiagnostics(java, [Missing(java), Unused(java)]);
            JsonElement actions = QuickFixAnswer(java);
            int requests = 0;
            TestLanguageSession.Install(window, root, responder: Counting(() => actions, () => requests++));
            double textAt = window.Editor.PointOf(0).X;
            Place(window, 1, 4);

            await Wait.UntilAsync(() => window.LightBulbStanding is { Lit: true, Line: 1 });
            Assert.Equal(1, requests);
            (Control mark, _, _) = window.LightBulbStanding!.Value;
            Button bulb = mark.GetVisualDescendants().OfType<Button>().Single();
            Assert.False(bulb.Focusable);
            Assert.Equal("Show Context Actions", Avalonia.Automation.AutomationProperties.GetName(bulb));
            Assert.Equal($"Show Context Actions ({ActionTips.Keys(AppActions.QuickFix)})", ToolTip.GetTip(bulb) as string);
            Assert.Equal(textAt, window.Editor.PointOf(0).X);
            await ReleasePictures.CaptureAsync("quick-fixes", window, mark);

            // Away and back to the very caret: asked again would ask again, and it does not.
            Place(window, 2, 4);
            Assert.Null(window.LightBulbStanding);
            Place(window, 1, 4);
            await Wait.UntilAsync(() => window.LightBulbStanding is { Lit: true, Line: 1 });
            Assert.Equal(1, requests);

            // Refactorings alone on a clean line: the quiet outline, after its longer rest.
            actions = RefactorAnswer(java);
            Place(window, 0, 6);
            await Wait.UntilAsync(() => window.LightBulbStanding is { Lit: false, Line: 0 });
            Assert.Equal(2, requests);

            // A source action alone, which servers offer nearly everywhere: no bulb at all.
            actions = SourceAnswer();
            Place(window, 2, 4);
            await Wait.UntilAsync(() => requests == 3);
            await Wait.ForAsync(TimeSpan.FromMilliseconds(200), "an outline wrongly shown for a source action would stand by now");
            Assert.Null(window.LightBulbStanding);

            // Nothing offered: no bulb.
            actions = JsonDocument.Parse("[]").RootElement.Clone();
            Place(window, 1, 9);
            await Wait.UntilAsync(() => requests == 4);
            await Wait.ForAsync(TimeSpan.FromMilliseconds(150), "a bulb wrongly shown for an empty answer would stand by now");
            Assert.Null(window.LightBulbStanding);
        }
        finally
        {
            RestorePauses(fixes, refactorings);
            window.Close();
            TestFolders.Delete(root);
        }
    }

    [AvaloniaFact]
    public async Task AnActionWithoutAKindLightsNothingWhereNoProblemStands()
    {
        (TimeSpan fixes, TimeSpan refactorings) = ShortenPauses();
        string root = TestFolders.Create("wayfarer-light-bulb-kindless-");
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Show();
        try
        {
            string java = Open(window, root);
            int requests = 0;
            TestLanguageSession.Install(window, root,
                responder: Counting(() => KindlessAnswer(java), () => requests++));
            Place(window, 1, 14);

            // Asked, and answered with an action carrying no kind: with no problem shown it fixes nothing, so the
            // outline at most — never lit.
            await Wait.UntilAsync(() => requests == 1 && window.LightBulbStanding is { Lit: false, Line: 1 });
            Assert.False(window.LightBulbStanding!.Value.Lit);
        }
        finally
        {
            RestorePauses(fixes, refactorings);
            window.Close();
            TestFolders.Delete(root);
        }
    }

    [AvaloniaFact]
    public async Task AnEditDropsTheBulbAtOnceAndNothingIsAskedWhileTyping()
    {
        (TimeSpan fixes, TimeSpan refactorings) = ShortenPauses();
        // Long enough that a slow machine's typing is still typing.
        EditorWindow.LightBulbDelay = TimeSpan.FromSeconds(1);
        string root = TestFolders.Create("wayfarer-light-bulb-typing-");
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Show();
        try
        {
            string java = Open(window, root);
            window.ApplyDiagnostics(java, [Missing(java)]);
            int requests = 0;
            TestLanguageSession.Install(window, root,
                responder: Counting(() => QuickFixAnswer(java), () => requests++));
            Place(window, 1, 14);
            await Wait.UntilAsync(() => window.LightBulbStanding is { Lit: true, Line: 1 });
            Assert.Equal(1, requests);

            Type(window, "x");
            Assert.Null(window.LightBulbStanding);

            for (int i = 0; i < 8; i++)
            {
                Type(window, "x");
                await Wait.ForAsync(TimeSpan.FromMilliseconds(15), "typing goes on, so no question may be asked yet");
                Assert.Equal(1, requests);
                Assert.Null(window.LightBulbStanding);
            }

            // Typing paused: asked once for the new text, and lit again.
            await Wait.UntilAsync(() => window.LightBulbStanding is { Lit: true, Line: 1 });
            Assert.Equal(2, requests);
        }
        finally
        {
            RestorePauses(fixes, refactorings);
            window.Close();
            TestFolders.Delete(root);
        }
    }

    [AvaloniaFact]
    public async Task StaleAnswerForAnOlderCaretNeverShows()
    {
        (TimeSpan fixes, TimeSpan refactorings) = ShortenPauses();
        string root = TestFolders.Create("wayfarer-light-bulb-stale-");
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Show();
        TaskCompletionSource<JsonElement?> late = new(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            string java = Open(window, root);
            window.ApplyDiagnostics(java, [Missing(java)]);
            int requests = 0;
            bool first = true;
            TestLanguageSession.Install(window, root, responder: (method, _, _) =>
            {
                if (method != "textDocument/codeAction")
                {
                    return Task.FromResult<JsonElement?>(null);
                }
                requests++;
                if (first)
                {
                    first = false;
                    return late.Task;
                }
                return Task.FromResult<JsonElement?>(RefactorAnswer(java));
            });
            Place(window, 1, 14);
            await Wait.UntilAsync(() => requests == 1);

            // The caret moves on before the answer comes: that question, lit for the line left behind,
            // is given up; the new place is asked in its turn and answered unlit.
            Place(window, 0, 6);
            late.TrySetResult(QuickFixAnswer(java));
            await Wait.UntilAsync(() => window.LightBulbStanding is { Lit: false, Line: 0 });
            Assert.Equal(2, requests);
            await Wait.ForAsync(TimeSpan.FromMilliseconds(200), "the late answer would have lit the old line by now");
            Assert.Equal((false, 0), (window.LightBulbStanding!.Value.Lit, window.LightBulbStanding!.Value.Line));
        }
        finally
        {
            late.TrySetResult(null);
            RestorePauses(fixes, refactorings);
            window.Close();
            TestFolders.Delete(root);
        }
    }

    [AvaloniaFact]
    public async Task AClickOpensTheListAndAFileSwitchDropsTheBulb()
    {
        (TimeSpan fixes, TimeSpan refactorings) = ShortenPauses();
        string root = TestFolders.Create("wayfarer-light-bulb-click-");
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Show();
        try
        {
            string java = Open(window, root);
            window.ApplyDiagnostics(java, [Missing(java)]);
            JsonElement actions = QuickFixAnswer(java);
            int requests = 0;
            TestLanguageSession.Install(window, root, responder: Counting(() => actions, () => requests++));
            Place(window, 1, 4);
            await Wait.UntilAsync(() => window.LightBulbStanding is { Lit: true, Line: 1 });
            Button bulb = window.LightBulbStanding!.Value.Mark.GetVisualDescendants().OfType<Button>().Single();

            bulb.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Wait.UntilAsync(() => window.QuickFixesShown is not null);
            Assert.Equal(["Create field 'missing'"], window.QuickFixesShown!.Rows.Select(fix => fix.Title));
            Assert.Null(window.LightBulbStanding);
            Assert.False(ToolTip.GetServiceEnabled(bulb));
            Assert.Equal(2, requests);

            window.QuickFixesShown!.GiveUp();
            await Wait.UntilAsync(() => window.QuickFixesShown is null
                && window.LightBulbStanding is { Lit: true, Line: 1 });
            Assert.True(ToolTip.GetServiceEnabled(bulb));
            // The list asked, and the bulb's return asked nothing again.
            Assert.Equal(2, requests);

            // Another file: the bulb goes at once, and the new file is asked in its turn.
            actions = JsonDocument.Parse("[]").RootElement.Clone();
            string other = Path.Combine(root, "Other.java");
            File.WriteAllText(other, "class Other {}\n");
            window.OpenSource(other);
            Dispatcher.UIThread.RunJobs();
            Assert.Null(window.LightBulbStanding);
            Place(window, 0, 6);
            await Wait.UntilAsync(() => requests >= 3);
            await Wait.ForAsync(TimeSpan.FromMilliseconds(150), "no bulb may stand in a file offering nothing");
            Assert.Null(window.LightBulbStanding);
            // One more where opening it took longer than the short pause, before the caret was placed.
            int askedThere = requests;

            // Back in the first file at the same caret: its bulb stands again, asking nothing.
            window.OpenSource(java);
            Dispatcher.UIThread.RunJobs();
            Place(window, 1, 4);
            await Wait.UntilAsync(() => window.LightBulbStanding is { Lit: true, Line: 1 });
            Assert.Equal(askedThere, requests);
        }
        finally
        {
            RestorePauses(fixes, refactorings);
            window.Close();
            TestFolders.Delete(root);
        }
    }

    [AvaloniaFact]
    public async Task TheSettingsThreeValuesAreTakenInAtOnce()
    {
        (TimeSpan fixes, TimeSpan refactorings) = ShortenPauses();
        string root = TestFolders.Create("wayfarer-light-bulb-setting-");
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Show();
        try
        {
            // The row itself: on Analysis and Hints, next to Show usage counts, with its three choices.
            Assert.Equal(SettingsDialog.AnalysisPage, Declared.MarkFixes.Row?.Page);
            Assert.Equal("Show a light bulb beside the caret's line", Declared.MarkFixes.Row?.Label);
            ComboBox choices = Declared.MarkFixes.Box(new AppSettings(), _ => { });
            Assert.Equal(["For fixes and refactorings", "For fixes only", "Never"], choices.ItemsSource!.Cast<object>());

            string java = Open(window, root);
            window.ApplyDiagnostics(java, [Missing(java)]);
            JsonElement actions = RefactorAnswer(java);
            int requests = 0;
            TestLanguageSession.Install(window, root, responder: Counting(() => actions, () => requests++));
            Place(window, 0, 6);
            await Wait.UntilAsync(() => window.LightBulbStanding is { Lit: false, Line: 0 });
            Assert.Equal(1, requests);

            // For fixes only: the outline goes at once, and nothing is asked again for it.
            window.SettingsKept.Update(settings => settings with { MarkFixes = FixesMarked.Fixes });
            await Wait.UntilAsync(() => window.LightBulbStanding is null);
            await Wait.ForAsync(TimeSpan.FromMilliseconds(150), "the outline under Fixes only would have been asked for again by now");
            Assert.Equal(1, requests);

            // A fix still lights it.
            actions = QuickFixAnswer(java);
            Place(window, 1, 4);
            await Wait.UntilAsync(() => window.LightBulbStanding is { Lit: true, Line: 1 });
            Assert.Equal(2, requests);

            // Never: gone at once, and no question in any place.
            window.SettingsKept.Update(settings => settings with { MarkFixes = FixesMarked.Never });
            await Wait.UntilAsync(() => window.LightBulbStanding is null);
            Place(window, 0, 6);
            Place(window, 1, 9);
            await Wait.ForAsync(TimeSpan.FromMilliseconds(200), "under Never a question would have been asked by now");
            Assert.Equal(2, requests);
            Assert.Null(window.LightBulbStanding);

            // Back on: the lit bulb stands again where it stood, asking nothing.
            window.SettingsKept.Update(settings => settings with { MarkFixes = FixesMarked.FixesAndRefactorings });
            Place(window, 1, 4);
            await Wait.UntilAsync(() => window.LightBulbStanding is { Lit: true, Line: 1 });
            Assert.Equal(2, requests);
        }
        finally
        {
            window.SettingsKept.Update(_ => new AppSettings());
            RestorePauses(fixes, refactorings);
            window.Close();
            TestFolders.Delete(root);
        }
    }

    [AvaloniaFact]
    public async Task LitItCoversABookmarkUnlitItGivesWayToOne()
    {
        (TimeSpan fixes, TimeSpan refactorings) = ShortenPauses();
        string root = TestFolders.Create("wayfarer-light-bulb-bookmark-");
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Show();
        try
        {
            string java = Open(window, root);
            window.ApplyDiagnostics(java, [Missing(java)]);
            JsonElement actions = QuickFixAnswer(java);
            TestLanguageSession.Install(window, root, responder: Counting(() => actions, () => { }));
            Place(window, 1, 4);
            await Wait.UntilAsync(() => window.LightBulbStanding is { Lit: true, Line: 1 });

            // A bookmark set on the caret's line takes the bulb away at once...
            window.Editor.Decorations.SetBookmarks([1]);
            Assert.Null(window.LightBulbStanding);
            Assert.Contains(1, window.Editor.Decorations.Bookmarks);

            // ...and once the caret has moved and rested again, the lit bulb stands over it.
            Place(window, 2, 4);
            Place(window, 1, 4);
            await Wait.UntilAsync(() => window.LightBulbStanding is { Lit: true, Line: 1 });
            Assert.Contains(1, window.Editor.Decorations.Bookmarks);
            Control mark = window.LightBulbStanding!.Value.Mark;
            Assert.True(mark.IsVisualAncestorOf(window.Editor) || window.Editor.IsVisualAncestorOf(mark));

            // Taken off under it, the lit bulb stands on.
            window.Editor.Decorations.SetBookmarks([]);
            Assert.Equal((true, 1), (window.LightBulbStanding!.Value.Lit, window.LightBulbStanding!.Value.Line));

            // Unlit, it gives way to one set on its line.
            actions = RefactorAnswer(java);
            Place(window, 0, 6);
            await Wait.UntilAsync(() => window.LightBulbStanding is { Lit: false, Line: 0 });
            window.Editor.Decorations.SetBookmarks([0]);
            Assert.Null(window.LightBulbStanding);
            Assert.Contains(0, window.Editor.Decorations.Bookmarks);
        }
        finally
        {
            RestorePauses(fixes, refactorings);
            window.Close();
            TestFolders.Delete(root);
        }
    }

    [AvaloniaFact]
    public async Task TheBulbStandsInASplitsEditorAndNotInTheOther()
    {
        (TimeSpan fixes, TimeSpan refactorings) = ShortenPauses();
        string root = TestFolders.Create("wayfarer-light-bulb-split-");
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Show();
        try
        {
            string java = Open(window, root);
            window.ApplyDiagnostics(java, [Missing(java)]);
            int requests = 0;
            TestLanguageSession.Install(window, root,
                responder: Counting(() => QuickFixAnswer(java), () => requests++));
            Place(window, 1, 4);
            await Wait.UntilAsync(() => window.LightBulbStanding is { Lit: true, Line: 1 });
            Assert.Equal(1, requests);

            Assert.True(window.RunFromMenu(AppActions.SplitRight));
            Dispatcher.UIThread.RunJobs();
            Assert.True(window.Splits.Groups.Count == 2);
            CodeEditor other = window.Splits.Groups.First(group => group != window.Splits.Active).Editor;
            Assert.NotSame(other, window.Editor);

            // In the split worked in, the bulb stands again — the editor with the keys is there — asking nothing.
            await Wait.UntilAsync(() => window.LightBulbStanding is { Lit: true, Line: 1 });
            Assert.Equal(1, requests);
            Control mark = window.LightBulbStanding!.Value.Mark;
            Assert.True(window.Editor.IsVisualAncestorOf(mark));
            Assert.False(other.IsVisualAncestorOf(mark));
            window.StepSplit(1);
            await Wait.UntilAsync(() => window.LightBulbStanding is { Lit: true, Line: 1 });
            Assert.True(other.IsVisualAncestorOf(window.LightBulbStanding!.Value.Mark));
            Assert.Equal(1, requests);
        }
        finally
        {
            RestorePauses(fixes, refactorings);
            window.Close();
            TestFolders.Delete(root);
        }
    }

    [AvaloniaFact]
    public async Task NothingIsAskedInPlainTextWhileReadOnlyOrBeforeTheServerIsReady()
    {
        (TimeSpan fixes, TimeSpan refactorings) = ShortenPauses();
        string root = TestFolders.Create("wayfarer-light-bulb-guards-");
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Show();
        try
        {
            string java = Open(window, root);
            window.ApplyDiagnostics(java, [Missing(java)]);
            int requests = 0;
            TestLanguageSession.Install(window, root, ready: false,
                responder: Counting(() => QuickFixAnswer(java), () => requests++));

            // The server is not ready: nothing asked, no bulb, and none started for it.
            Place(window, 1, 4);
            await Wait.ForAsync(TimeSpan.FromMilliseconds(200), "a question before the server is ready would have been asked by now");
            Assert.Equal(0, requests);
            Assert.Null(window.LightBulbStanding);

            // Ready (a fresh client in its place, as a restart brings): asked, and lit.
            TestLanguageSession.Install(window, root,
                responder: Counting(() => QuickFixAnswer(java), () => requests++));
            window.LanguageServerChanged();
            await Wait.UntilAsync(() => window.LightBulbStanding is { Lit: true, Line: 1 });
            Assert.Equal(1, requests);

            // Read-only: the bulb goes and nothing more is asked.
            window.Editor.IsReadOnly = true;
            Place(window, 1, 9);
            Assert.Null(window.LightBulbStanding);
            await Wait.ForAsync(TimeSpan.FromMilliseconds(200), "a question in a read-only file would have been asked by now");
            Assert.Equal(1, requests);
            window.Editor.IsReadOnly = false;

            // Plain text: no pause ever starts, typing included, and no question.
            string text = Path.Combine(root, "notes.txt");
            File.WriteAllText(text, "missing\n");
            window.OpenSource(text);
            Dispatcher.UIThread.RunJobs();
            Place(window, 0, 3);
            Type(window, "x");
            await Wait.ForAsync(TimeSpan.FromMilliseconds(200), "a question in plain text would have been asked by now");
            Assert.Equal(1, requests);
            Assert.Null(window.LightBulbStanding);
        }
        finally
        {
            RestorePauses(fixes, refactorings);
            window.Close();
            TestFolders.Delete(root);
        }
    }

    [Fact]
    public void TheSettingDefaultsToFixesAndRefactoringsAndIsKeptInTheSettingsFile()
    {
        Assert.Equal(FixesMarked.FixesAndRefactorings, new AppSettings().MarkFixes);
        Assert.Equal(SettingsDialog.AnalysisPage, Declared.MarkFixes.Row?.Page);
        Assert.Equal("markFixes", Declared.MarkFixes.Member);

        AppSettings never = JsonSerializer.Deserialize<AppSettings>("{\"markFixes\": \"Never\"}", StateFile.Options)!.Clamped();
        Assert.Equal(FixesMarked.Never, never.MarkFixes);
        string stored = JsonSerializer.Serialize(new AppSettings { MarkFixes = FixesMarked.Fixes }, StateFile.Options);
        Assert.Contains("\"markFixes\": \"Fixes\"", stored);
        AppSettings unknown = JsonSerializer.Deserialize<AppSettings>("{\"markFixes\": \"Whenever\"}", StateFile.Options)!.Clamped();
        Assert.Equal(FixesMarked.FixesAndRefactorings, unknown.MarkFixes);
    }

    [AvaloniaFact]
    public Task TheBulbComesBackHoweverItsListCloses() => WithWindowAsync("list", async (window, root, java) =>
    {
        int requests = 0;
        TestLanguageSession.Install(window, root, responder: Counting(() => QuickFixAnswer(java), () => requests++));
        Place(window, 1, 4);
        await LitAsync(window, 1);

        // A press on the bulb itself opens the list, the keys' editor never left.
        Control mark = window.LightBulbStanding!.Value.Mark;
        Button bulb = mark.GetVisualDescendants().OfType<Button>().Single();
        Click(window, bulb.TranslatePoint(new Point(bulb.Bounds.Width / 2, bulb.Bounds.Height / 2), window)!.Value);
        await Wait.UntilAsync(() => window.QuickFixesShown is not null);
        Assert.Equal(1, window.Editor.CaretPosition.Line);
        Assert.Null(window.LightBulbStanding);

        // Given up by a press outside it, which answers nothing.
        Click(window, window.Editor.TranslatePoint(window.Editor.PointOf(window.Editor.Document.Snapshot.GetOffset(new TextPosition(1, 6))), window)!.Value);
        Assert.Null(window.QuickFixesShown);
        Place(window, 1, 4);
        await LitAsync(window, 1);
        Assert.True(ToolTip.GetServiceEnabled(bulb));

        // Replaced by another popup.
        await window.ShowQuickFixesAsync();
        Assert.NotNull(window.QuickFixesShown);
        ActionPopup other = window.ShowFindAction();
        Assert.Same(other, window.SearchShown);
        other.GiveUp();
        Dispatcher.UIThread.RunJobs();
        Assert.Null(window.SearchShown);
        Place(window, 1, 4);
        await LitAsync(window, 1);
        Assert.True(ToolTip.GetServiceEnabled(bulb));
    });

    [AvaloniaFact]
    public Task TheBulbComesBackWhenTheListsQuestionBreaks() => WithWindowAsync("list-breaks", async (window, root, java) =>
    {
        bool breaks = false;
        TestLanguageSession.Install(window, root,
            responder: Counting(() => breaks ? throw new NotSupportedException("broken") : QuickFixAnswer(java), () => { }));
        Place(window, 1, 4);
        await LitAsync(window, 1);

        breaks = true;
        await Assert.ThrowsAsync<NotSupportedException>(window.ShowQuickFixesAsync);
        breaks = false;
        await LitAsync(window, 1);
    });

    [AvaloniaFact]
    public Task NoneStandsWhileACompletionListIsOpenAndItComesBackAfterOneThatFoundNothing() => WithWindowAsync("completion", async (window, root, java) =>
    {
        int requests = 0;
        bool empty = false;
        TestLanguageSession.Install(window, root, responder: (method, _, _) =>
        {
            switch (method)
            {
                case "textDocument/codeAction":
                    requests++;
                    return Task.FromResult<JsonElement?>(QuickFixAnswer(java));
                case "textDocument/completion":
                    return Task.FromResult<JsonElement?>(TestLanguageSession.Json(empty
                        ? """{ "isIncomplete": true, "items": [] }"""
                        : """{ "isIncomplete": true, "items": [ { "label": "missing" } ] }"""));
                default:
                    return Task.FromResult<JsonElement?>(null);
            }
        });
        Place(window, 1, 19);
        await LitAsync(window, 1);
        Assert.Equal(1, requests);

        Assert.True(window.Actions.TryExecute(EditorWindow.CompleteAction));
        await Wait.UntilAsync(() => window.Completion.IsOpen);
        Assert.Null(window.LightBulbStanding);
        await Wait.ForAsync(TimeSpan.FromMilliseconds(200), "a question beside an open completion list would have been asked by now");
        Assert.Null(window.LightBulbStanding);
        Assert.Equal(1, requests);

        // A partial list nothing matches closes with its session kept: the bulb is not held back by it.
        empty = true;
        window.KeyTextInput("q");
        await Wait.UntilAsync(() => !window.Completion.IsOpen);
        await LitAsync(window, 1);
        Assert.Equal(2, requests);
    });

    [AvaloniaFact]
    public Task NoneStandsWhileATemplateIsFilledIn() => WithWindowAsync("template", async (window, root, java) =>
    {
        int requests = 0;
        TestLanguageSession.Install(window, root, responder: Counting(() => QuickFixAnswer(java), () => requests++));
        Place(window, 1, 4);
        await LitAsync(window, 1);

        TextSnapshot text = window.Editor.Document.Snapshot;
        window.Editor.EditTogether([new TextRange(text.GetOffset(new TextPosition(1, 12)), 7)]);
        Assert.True(window.Editor.IsInSnippet);
        Assert.Null(window.LightBulbStanding);
        await Wait.ForAsync(TimeSpan.FromMilliseconds(200), "a question within the template would have been asked by now");
        Assert.Equal(1, requests);
        Assert.Null(window.LightBulbStanding);

        window.Editor.StopSnippet();
        Place(window, 1, 4);
        await LitAsync(window, 1);
    });

    [AvaloniaFact]
    public Task OneQuestionIsOutAtATimeAndNeverTwiceForTheSamePlace() => WithWindowAsync("one-question", async (window, root, java) =>
    {
        TaskCompletionSource<JsonElement?> late = new(TaskCreationOptions.RunContinuationsAsynchronously);
        List<CancellationToken> asked = [];
        TestLanguageSession.Install(window, root, responder: Gated(asked, () => late.Task));
        window.Editor.Decorations.SetBookmarks([0]);
        Place(window, 0, 6);
        await Wait.UntilAsync(() => asked.Count == 1);

        // The bookmark taken off asks at once, for what is being asked already; so does the editor taking the keys again.
        window.Editor.Decorations.SetBookmarks([]);
        FocusAgain(window);
        await Wait.ForAsync(TimeSpan.FromMilliseconds(200), "a second question for the same place would have been asked by now");
        Assert.Single(asked);
        Assert.False(asked[0].IsCancellationRequested);
        late.SetResult(RefactorAnswer(java));
        await Wait.UntilAsync(() => window.LightBulbStanding is { Lit: false, Line: 0 });
        Assert.Single(asked);

        // Another place's question cancels the one out.
        late = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Place(window, 1, 4);
        await Wait.UntilAsync(() => asked.Count == 2);
        Place(window, 1, 14);
        Assert.True(asked[1].IsCancellationRequested);
        await Wait.UntilAsync(() => asked.Count == 3);
        Assert.False(asked[2].IsCancellationRequested);
        late.SetResult(null);
    });

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public Task AnAnswerThatComesAfterAnEditOrAFileSwitchNeverShows(bool edit) => WithWindowAsync("late", async (window, root, java) =>
    {
        TaskCompletionSource<JsonElement?> late = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<JsonElement?> answer = late.Task;
        List<CancellationToken> asked = [];
        TestLanguageSession.Install(window, root, responder: Gated(asked, () => answer));
        string other = Path.Combine(root, "Other.java");
        File.WriteAllText(other, Source);
        Place(window, 1, 4);
        await Wait.UntilAsync(() => asked.Count == 1);

        answer = Task.FromResult<JsonElement?>(TestLanguageSession.Json("[]"));
        if (edit)
        {
            Type(window, " ");
        }
        else
        {
            window.OpenSource(other);
            window.Editor.Focus();
            Dispatcher.UIThread.RunJobs();
        }
        Assert.True(asked[0].IsCancellationRequested);
        late.SetResult(QuickFixAnswer(java));
        await Wait.UntilAsync(() => asked.Count == 2);
        await Wait.ForAsync(TimeSpan.FromMilliseconds(200), "the late answer would have lit the bulb by now");
        Assert.Null(window.LightBulbStanding);
        Assert.Equal(2, asked.Count);
    });

    [AvaloniaFact]
    public Task AnotherServerIsAskedAnewAndNoneLeavesNoBulb() => WithWindowAsync("restart", async (window, root, java) =>
    {
        int requests = 0;
        TestLanguageSession.Install(window, root, responder: Counting(() => QuickFixAnswer(java), () => requests++));
        window.LanguageServerChanged();
        Place(window, 1, 4);
        await LitAsync(window, 1);
        Assert.Equal(1, requests);

        // Said again of the same server, nothing is asked again.
        window.LanguageServerChanged();
        await Wait.ForAsync(TimeSpan.FromMilliseconds(150), "a question for the same server would have been asked by now");
        Assert.Equal(1, requests);

        // Another in its place, the text, caret and problems as they were: asked, its own answer shown.
        TestLanguageSession.Install(window, root, responder: Counting(() => RefactorAnswer(java), () => requests++));
        window.LanguageServerChanged();
        await Wait.UntilAsync(() => window.LightBulbStanding is { Lit: false, Line: 1 });
        Assert.Equal(2, requests);

        // Gone: the bulb goes with it, and none is started.
        window.LanguageSession = null!;
        window.LanguageServerChanged();
        Assert.Null(window.LightBulbStanding);
        Assert.Equal(2, requests);
    });

    [AvaloniaTheory]
    [InlineData("Add @SuppressWarnings 'unused' to 'x'")]
    [InlineData("Suppress 'UNUSED_VARIABLE' for property x")]
    public Task ASuppressionAloneShowsNoBulb(string title) => WithWindowAsync("suppress", async (window, root, java) =>
    {
        int requests = 0;
        TestLanguageSession.Install(window, root, responder: Counting(
            () => TestLanguageSession.Json(QuickFixAnswer(java).GetRawText().Replace("Create field 'missing'", title, StringComparison.Ordinal)), () => requests++));
        Place(window, 1, 4);
        await Wait.UntilAsync(() => requests == 1);
        await Wait.ForAsync(TimeSpan.FromMilliseconds(200), "a bulb for a suppression would stand by now");
        Assert.Null(window.LightBulbStanding);

        // The list offers it all the same.
        await window.ShowQuickFixesAsync();
        QuickFix listed = Assert.Single(window.QuickFixesShown!.Rows);
        Assert.Equal((title, true, true), (listed.Title, listed.Suppresses, listed.FixesProblem));
    });

    [Theory]
    [InlineData("Remove unnecessary @SuppressWarnings 'unused'")]
    [InlineData("Remove 'x' and all assignments")]
    [InlineData("Suppressed exceptions: add to the caught one")]
    public void OtherFixesAreNoSuppressions(string title) =>
        Assert.False(new QuickFix(title, "quickfix", false, "Main.java", TextSnapshot.From(""), []).Suppresses);

    [AvaloniaFact]
    public Task AQuestionThatFailsTakesTheOlderBulbAway() => WithWindowAsync("fails", async (window, root, java) =>
    {
        bool fails = false;
        int requests = 0;
        TestLanguageSession.Install(window, root,
            responder: Counting(() => fails ? throw new IOException("gone") : QuickFixAnswer(java), () => requests++));
        Place(window, 1, 4);
        await LitAsync(window, 1);

        fails = true;
        Place(window, 1, 14);
        Assert.NotNull(window.LightBulbStanding);
        await Wait.UntilAsync(() => window.LightBulbStanding is null);
        Assert.Equal(2, requests);

        // Nothing was learned there, so it is asked once the caret is back.
        fails = false;
        Place(window, 0, 6);
        Place(window, 1, 14);
        await LitAsync(window, 1);
    });

    [AvaloniaFact]
    public Task NothingWaitsOrAsksOnceTheWindowHasClosed() => WithWindowAsync("closed", async (window, root, java) =>
    {
        TaskCompletionSource<JsonElement?> late = new(TaskCreationOptions.RunContinuationsAsynchronously);
        List<CancellationToken> asked = [];
        TestLanguageSession.Install(window, root, responder: Gated(asked, () => late.Task));
        Place(window, 1, 4);
        await Wait.UntilAsync(() => asked.Count == 1);
        Assert.False(window.LightBulbWaits);
        Place(window, 1, 14);
        Assert.True(window.LightBulbWaits);

        window.Close();
        Assert.True(asked[0].IsCancellationRequested);
        Assert.False(window.LightBulbWaits);

        // What would start it in an open window: a server's news, the caret, an edit, the list's end.
        TestLanguageSession.Install(window, root, responder: Gated(asked, () => late.Task));
        window.LanguageServerChanged();
        Type(window, "x");
        Task listing = window.ShowQuickFixesAsync();
        late.SetResult(null);
        await listing;
        Assert.False(window.LightBulbWaits);
        Assert.Null(window.LightBulbStanding);
    });

    [AvaloniaFact]
    public async Task TheSettingIsTakenInByEveryOpenWindow()
    {
        // One store, as the app's windows share its own.
        SettingsStore kept = SettingsStore.Unkept();
        await WithWindowAsync("two-a", (first, firstRoot, firstJava) =>
            WithWindowAsync("two-b", async (second, secondRoot, secondJava) =>
            {
                TestLanguageSession.Install(second, secondRoot, responder: Counting(() => QuickFixAnswer(secondJava), () => { }));
                Place(second, 1, 4);
                await LitAsync(second, 1);
                TestLanguageSession.Install(first, firstRoot, responder: Counting(() => QuickFixAnswer(firstJava), () => { }));
                first.Activate();
                Place(first, 1, 4);
                await LitAsync(first, 1);
                Assert.NotNull(second.LightBulbStanding);

                kept.Update(settings => settings with { MarkFixes = FixesMarked.Never });
                await Wait.UntilAsync(() => first.LightBulbStanding is null && second.LightBulbStanding is null);
            }, kept), kept);
    }

    [AvaloniaFact]
    public Task PicturesOfTheBulbLitAndUnlit() => WithWindowAsync("pictures", async (window, root, java) =>
    {
        JsonElement actions = QuickFixAnswer(java);
        TestLanguageSession.Install(window, root, responder: Counting(() => actions, () => { }));
        Place(window, 1, 4);
        await LitAsync(window, 1);
        Assert.True(window.LightBulbStanding!.Value.Mark.IsEffectivelyVisible);
        Save(window, "bulb-lit.png");

        actions = RefactorAnswer(java);
        Place(window, 0, 6);
        await Wait.UntilAsync(() => window.LightBulbStanding is { Lit: false, Line: 0 });
        Assert.True(window.LightBulbStanding!.Value.Mark.IsEffectivelyVisible);
        Save(window, "bulb-unlit.png");
    });

    /// <summary>A window on Main.java, its missing name underlined, with the pauses short.</summary>
    private static async Task WithWindowAsync(string name, Func<EditorWindow, string, string, Task> test, SettingsStore? settings = null)
    {
        (TimeSpan fixes, TimeSpan refactorings) = ShortenPauses();
        string root = TestFolders.Create($"wayfarer-light-bulb-{name}-");
        EditorWindow window = settings is null ? EditorApplication.CreateWindow(null) : new EditorWindow(null, settings);
        window.Show();
        try
        {
            string java = Open(window, root);
            window.ApplyDiagnostics(java, [Missing(java)]);
            await test(window, root, java);
        }
        finally
        {
            RestorePauses(fixes, refactorings);
            window.Close();
            TestFolders.Delete(root);
        }
    }

    private static Task LitAsync(EditorWindow window, int line) =>
        Wait.UntilAsync(() => window.LightBulbStanding is { Lit: true } bulb && bulb.Line == line);

    private static void Click(EditorWindow window, Point at)
    {
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }

    private static void FocusAgain(EditorWindow window)
    {
        window.FocusManager!.Focus(null);
        window.Editor.Focus();
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>A responder keeping each question's cancellation and answering it as <paramref name="answer"/> comes.</summary>
    private static Func<string, JsonElement, CancellationToken, Task<JsonElement?>> Gated(
        List<CancellationToken> asked, Func<Task<JsonElement?>> answer) =>
        (method, _, cancel) =>
        {
            if (method != "textDocument/codeAction")
            {
                return Task.FromResult<JsonElement?>(null);
            }
            asked.Add(cancel);
            return answer();
        };

    private static void Save(EditorWindow window, string name)
    {
        if (Environment.GetEnvironmentVariable("WAYFARER_TEST_OUTPUT") is { Length: > 0 } folder)
        {
            Directory.CreateDirectory(folder);
            using var frame = window.CaptureRenderedFrame();
            frame?.Save(Path.Combine(folder, name), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
        }
    }

    private static (TimeSpan Fixes, TimeSpan Refactorings) ShortenPauses()
    {
        (TimeSpan Fixes, TimeSpan Refactorings) before = (EditorWindow.LightBulbDelay, EditorWindow.LightBulbRefactoringDelay);
        EditorWindow.LightBulbDelay = TimeSpan.FromMilliseconds(30);
        EditorWindow.LightBulbRefactoringDelay = TimeSpan.FromMilliseconds(70);
        return before;
    }

    private static void RestorePauses(TimeSpan fixes, TimeSpan refactorings)
    {
        EditorWindow.LightBulbDelay = fixes;
        EditorWindow.LightBulbRefactoringDelay = refactorings;
    }

    /// <summary>A stand-in session's responder counting the questions Show Context Actions asks.</summary>
    private static Func<string, JsonElement, CancellationToken, Task<JsonElement?>> Counting(
        Func<JsonElement> answer, Action asked) =>
        (method, _, _) =>
        {
            if (method != "textDocument/codeAction")
            {
                return Task.FromResult<JsonElement?>(null);
            }
            asked();
            return Task.FromResult<JsonElement?>(answer());
        };

    private static void Place(EditorWindow window, int line, int column)
    {
        window.Editor.Select(new TextRange(window.Editor.Document.Snapshot.GetOffset(new TextPosition(line, column)), 0));
        window.Editor.Focus();
        Dispatcher.UIThread.RunJobs();
    }

    private static void Type(EditorWindow window, string text)
    {
        int caret = window.Editor.Selections.Primary.Caret;
        window.Editor.Document.Edit([new TextEdit(caret, 0, text)], SelectionSet.Single(caret + text.Length), SelectionSet.Single(caret + text.Length));
        Dispatcher.UIThread.RunJobs();
    }

    private static JsonElement QuickFixAnswer(string java)
    {
        string uri = new Uri(java).AbsoluteUri;
        return JsonDocument.Parse($$"""
            [ { "title": "Create field 'missing'", "kind": "quickfix",
                "edit": { "changes": { "{{uri}}": [ { "range": { "start": { "line": 1, "character": 0 }, "end": { "line": 1, "character": 0 } }, "newText": "    int missing;\n" } ] } } } ]
            """).RootElement.Clone();
    }

    private static JsonElement KindlessAnswer(string java)
    {
        string uri = new Uri(java).AbsoluteUri;
        return JsonDocument.Parse($$"""
            [ { "title": "Create field 'missing'",
                "edit": { "changes": { "{{uri}}": [ { "range": { "start": { "line": 1, "character": 0 }, "end": { "line": 1, "character": 0 } }, "newText": "    int missing;\n" } ] } } } ]
            """).RootElement.Clone();
    }

    private static JsonElement RefactorAnswer(string java)
    {
        string uri = new Uri(java).AbsoluteUri;
        return JsonDocument.Parse($$"""
            [ { "title": "Extract to constant", "kind": "refactor.extract",
                "edit": { "documentChanges": [ { "textDocument": { "uri": "{{uri}}", "version": null },
                  "edits": [ { "range": { "start": { "line": 1, "character": 12 }, "end": { "line": 1, "character": 19 } }, "newText": "MISSING" } ] } ] } } ]
            """).RootElement.Clone();
    }

    private static JsonElement SourceAnswer() => JsonDocument.Parse("""
        [ { "title": "Generate constructors...", "kind": "source",
            "command": { "title": "Generate", "command": "java.action.generateConstructorsPrompt" } } ]
        """).RootElement.Clone();

    private static string Open(EditorWindow window, string root)
    {
        string java = Path.Combine(root, "Main.java");
        File.WriteAllText(java, Source);
        window.OpenSource(java);
        Dispatcher.UIThread.RunJobs();
        return java;
    }

    private static JvmDiagnostic Missing(string path) =>
        new(path, 1, 12, 1, 19, JvmDiagnosticSeverity.Error, "missing cannot be resolved to a variable", "570425394");

    private static JvmDiagnostic Unused(string path) =>
        new(path, 2, 8, 2, 14, JvmDiagnosticSeverity.Warning, "The value of the field Main.unused is not used", "570425421");
}
