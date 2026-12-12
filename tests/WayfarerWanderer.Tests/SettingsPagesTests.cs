using System.Text.Json;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Shell.Settings;
using WayfarerWanderer.App.Shell.State;

namespace WayfarerWanderer.Tests;

/// <summary>Settings' pages as upstream splits them (Item 7, Steps 7a and 7b): Editor's Typing, Analysis and Hints,
/// Saving and Code Style pages, the Explorer page, and Build, Run and Debug's Run, Debugger and Unit Tests pages,
/// each holding the rows this step moved to it and no other page holding them. A moved row keeps its settings.json
/// key and value; Build holds nothing Wayfarer implements and stays out (Step 7b).</summary>
public sealed class SettingsPagesTests
{
    /// <summary>Every row this step moved, by the page it stands on now, its label as Settings always showed it.</summary>
    private static readonly (string Page, string Label)[] MovedRows =
    [
        (SettingsDialog.TypingPage, "Close tags on '>' and '</'"),
        (SettingsDialog.TypingPage, "Tab steps over a typed closing bracket or quote"),
        (SettingsDialog.TypingPage, "Show Parameter Info while typing"),
        (SettingsDialog.AnalysisPage, "Show parameter name hints"),
        (SettingsDialog.AnalysisPage, "Show type name hints"),
        (SettingsDialog.AnalysisPage, "Show usage counts over declarations"),
        (SettingsDialog.AnalysisPage, "Error highlighting delay"),
        (SettingsDialog.AnalysisPage, "Hold new problems where you are typing"),
        (SettingsDialog.AnalysisPage, "Error highlighting delay where you are typing"),
        (SettingsDialog.AnalysisPage, "Hold new problems while typing in"),
        (SettingsDialog.AnalysisPage, "What waits where you are typing"),
        (SettingsDialog.AnalysisPage, "Show problems at the end of the line"),
        (SettingsDialog.AnalysisPage, "Opacity of problems at the end of the line"),
        (SettingsDialog.SavingPage, "Reformat on save"),
        (SettingsDialog.ExplorerPage, "Always select opened file"),
        (SettingsDialog.ExplorerPage, "Show icons on plain folders"),
        (SettingsDialog.ExplorerPage, "Fill icons on plain folders"),
        (SettingsDialog.RunPage, "Console font size"),
    ];

    /// <summary>Every moved setting with the page it stands on now and its name in settings.json, unchanged.</summary>
    private static readonly (Setting Setting, string Page, string Member)[] MovedSettings =
    [
        (Declared.CloseTags, SettingsDialog.TypingPage, "closeTags"),
        (Declared.TabStepsOverClosers, SettingsDialog.TypingPage, "tabStepsOverClosers"),
        (Declared.ParameterInfoOnTyping, SettingsDialog.TypingPage, "parameterInfoOnTyping"),
        (Declared.ParameterHints, SettingsDialog.AnalysisPage, "parameterHints"),
        (Declared.TypeHints, SettingsDialog.AnalysisPage, "typeHints"),
        (Declared.ShowUsageCounts, SettingsDialog.AnalysisPage, "showUsageCounts"),
        (Declared.DiagnosticsDelay, SettingsDialog.AnalysisPage, "diagnosticsDelay"),
        (Declared.ProblemsHeldUntil, SettingsDialog.AnalysisPage, "problemsHeldUntil"),
        (Declared.EditedLineDiagnosticsDelay, SettingsDialog.AnalysisPage, "editedLineDiagnosticsDelay"),
        (Declared.ProblemsHeldIn, SettingsDialog.AnalysisPage, "problemsHeldIn"),
        (Declared.ProblemsHeldPart, SettingsDialog.AnalysisPage, "problemsHeldPart"),
        (Declared.ProblemsAtLineEnd, SettingsDialog.AnalysisPage, "problemsAtLineEnd"),
        (Declared.ProblemsAtLineEndOpacity, SettingsDialog.AnalysisPage, "problemsAtLineEndOpacity"),
        (Declared.ReformatOnSave, SettingsDialog.SavingPage, "reformatOnSave"),
        (Declared.AlwaysSelectOpenedFile, SettingsDialog.ExplorerPage, "alwaysSelectOpenedFile"),
        (Declared.PlainFolderIcons, SettingsDialog.ExplorerPage, "plainFolderIcons"),
        (Declared.FilledFolderIcons, SettingsDialog.ExplorerPage, "filledFolderIcons"),
        (Declared.ConsoleFontSize, SettingsDialog.RunPage, "consoleFontSize"),
    ];

    [Fact]
    public void TheNewPagesStandUnderTheirParentsInUpstreamsOrder()
    {
        Assert.Equal([SettingsDialog.EditorPage, SettingsDialog.TypingPage], SettingsDialog.PathOf(SettingsDialog.TypingPage));
        Assert.Equal([SettingsDialog.EditorPage, SettingsDialog.AnalysisPage], SettingsDialog.PathOf(SettingsDialog.AnalysisPage));
        Assert.Equal([SettingsDialog.EditorPage, SettingsDialog.SavingPage], SettingsDialog.PathOf(SettingsDialog.SavingPage));
        Assert.Equal([SettingsDialog.ExplorerPage], SettingsDialog.PathOf(SettingsDialog.ExplorerPage));
        Assert.Equal([SettingsDialog.BuildRunDebugPage, SettingsDialog.RunPage], SettingsDialog.PathOf(SettingsDialog.RunPage));
        Assert.Equal([SettingsDialog.EditorPage, SettingsDialog.CodeStylePage], SettingsDialog.PathOf(SettingsDialog.CodeStylePage));
        Assert.Equal([SettingsDialog.BuildRunDebugPage, SettingsDialog.DebuggerPage], SettingsDialog.PathOf(SettingsDialog.DebuggerPage));
        Assert.Equal([SettingsDialog.BuildRunDebugPage, SettingsDialog.UnitTestsPage], SettingsDialog.PathOf(SettingsDialog.UnitTestsPage));
        Assert.Equal("Settings | Editor | Typing", SettingsDialog.PlaceOfPage(SettingsDialog.TypingPage));
        Assert.Equal("Settings | Editor | Analysis and Hints", SettingsDialog.PlaceOfPage(SettingsDialog.AnalysisPage));
        Assert.Equal("Settings | Editor | Saving", SettingsDialog.PlaceOfPage(SettingsDialog.SavingPage));
        Assert.Equal("Settings | Editor | Code Style", SettingsDialog.PlaceOfPage(SettingsDialog.CodeStylePage));
        Assert.Equal("Settings | Explorer", SettingsDialog.PlaceOfPage(SettingsDialog.ExplorerPage));
        Assert.Equal("Settings | Build, Run and Debug | Run", SettingsDialog.PlaceOfPage(SettingsDialog.RunPage));
        Assert.Equal("Settings | Build, Run and Debug | Debugger", SettingsDialog.PlaceOfPage(SettingsDialog.DebuggerPage));
        Assert.Equal("Settings | Build, Run and Debug | Unit Tests", SettingsDialog.PlaceOfPage(SettingsDialog.UnitTestsPage));

        string[] pages = [.. SettingsDialog.EveryPage];
        int At(string page) => Array.IndexOf(pages, page);
        Assert.True(At(SettingsDialog.TypingPage) < At(SettingsDialog.AnalysisPage));
        Assert.True(At(SettingsDialog.AnalysisPage) < At(SettingsDialog.CodeFoldingPage));
        Assert.True(At(SettingsDialog.CodeFoldingPage) < At(SettingsDialog.SavingPage));
        Assert.True(At(SettingsDialog.SavingPage) < At(SettingsDialog.CodeStylePage));
        Assert.True(At(SettingsDialog.CodeStylePage) < At(SettingsDialog.LiveTemplatesPage));
        Assert.True(At(SettingsDialog.PostfixCompletionPage) < At(SettingsDialog.ExplorerPage));
        Assert.True(At(SettingsDialog.ExplorerPage) < At(SettingsDialog.TerminalPage));
        Assert.True(At(SettingsDialog.BuildRunDebugPage) < At(SettingsDialog.RunPage));
        Assert.True(At(SettingsDialog.RunPage) < At(SettingsDialog.DebuggerPage));
        Assert.True(At(SettingsDialog.DebuggerPage) < At(SettingsDialog.UnitTestsPage));
        Assert.True(At(SettingsDialog.UnitTestsPage) < At(SettingsDialog.LanguagesPage));

        // Build holds no setting Wayfarer implements (docs/todo.md) and stays out.
        Assert.DoesNotContain("Build", pages);
    }

    [Fact]
    public void MovedSettingsKeepTheirMemberAndStandOnTheirNewPage()
    {
        foreach ((Setting setting, string page, string member) in MovedSettings)
        {
            Assert.Equal(page, setting.Row?.Page);
            Assert.Equal(member, setting.Member);
        }
    }

    [AvaloniaFact]
    public void EveryMovedRowShowsOnItsNewPageAndNoOther()
    {
        var window = EditorApplication.CreateWindow(null);
        window.Show();
        SettingsDialog dialog = window.ShowSettings();
        try
        {
            Dictionary<string, IReadOnlyList<string>> shownByPage = [];
            foreach (string page in SettingsDialog.EveryPage)
            {
                dialog.Page = page;
                shownByPage[page] = dialog.Shown;
            }
            foreach ((string page, string label) in MovedRows)
            {
                Assert.Contains(label, shownByPage[page]);
                Assert.Equal(1, shownByPage.Values.Count(shown => shown.Contains(label)));
            }

            // The rows that stay on Editor still show there.
            Assert.Contains("Font size", shownByPage[SettingsDialog.EditorPage]);
            Assert.Contains("Show navigation bar", shownByPage[SettingsDialog.EditorPage]);
            Assert.Contains("Show line numbers", shownByPage[SettingsDialog.EditorPage]);
            Assert.Contains("Show whitespaces", shownByPage[SettingsDialog.EditorPage]);
            Assert.Contains("Soft-wrap these files", shownByPage[SettingsDialog.EditorPage]);
            Assert.Contains("Middle click", shownByPage[SettingsDialog.EditorPage]);
        }
        finally
        {
            dialog.Close();
            window.SettingsKept.Update(_ => new AppSettings());
            window.Close();
        }
    }

    [AvaloniaFact]
    public void EveryPageShowsARowOrListsThePagesUnderIt()
    {
        var window = EditorApplication.CreateWindow(null);
        window.Show();
        SettingsDialog dialog = window.ShowSettings();
        try
        {
            // Every page with rows of its own shows them; a group page lists the pages under it. (Trusted Folders
            // has its row only where the window keeps trust answers, so it is in neither set here.)
            foreach (string page in dialog.Pages)
            {
                dialog.Page = page;
                Assert.True(dialog.Shown.Count > 0 || dialog.Links.Count > 0, page);
            }
            foreach (string page in SettingsDialog.EveryPage.Except(dialog.Pages).Except([SettingsDialog.TrustPage]))
            {
                dialog.Page = page;
                Assert.True(dialog.Shown.Count > 0 || dialog.Links.Count > 0, page);
            }

            // A group with no rows of its own lists the pages under it.
            dialog.Page = SettingsDialog.BuildRunDebugPage;
            Assert.Empty(dialog.Shown);
            Assert.Equal([SettingsDialog.RunPage, SettingsDialog.DebuggerPage, SettingsDialog.UnitTestsPage], dialog.Links.Select(l => l.Page));
            dialog.Page = SettingsDialog.EditorPage;
            Assert.NotEmpty(dialog.Shown);
        }
        finally
        {
            dialog.Close();
            window.SettingsKept.Update(_ => new AppSettings());
            window.Close();
        }
    }

    [AvaloniaFact]
    public void ASearchLandsOnThePageARowMovedTo()
    {
        var window = EditorApplication.CreateWindow(null);
        window.Show();
        SettingsDialog dialog = window.ShowSettings();
        try
        {
            (string Query, string Page, string Label)[] searches =
            [
                ("close tags", SettingsDialog.TypingPage, "Close tags on '>' and '</'"),
                ("parameter info while typing", SettingsDialog.TypingPage, "Show Parameter Info while typing"),
                ("error highlighting delay", SettingsDialog.AnalysisPage, "Error highlighting delay"),
                ("usage counts", SettingsDialog.AnalysisPage, "Show usage counts over declarations"),
                ("reformat on save", SettingsDialog.SavingPage, "Reformat on save"),
                ("always select opened file", SettingsDialog.ExplorerPage, "Always select opened file"),
                ("console font size", SettingsDialog.RunPage, "Console font size"),
            ];
            foreach ((string query, string page, string label) in searches)
            {
                dialog.Query = query;
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(page, dialog.Page);
                Assert.Contains(label, dialog.Shown);
                dialog.Query = string.Empty;
                Dispatcher.UIThread.RunJobs();
            }
        }
        finally
        {
            dialog.Close();
            window.SettingsKept.Update(_ => new AppSettings());
            window.Close();
        }
    }

    [Fact]
    public void ASettingsFileWrittenBeforeTheSplitLoadsWithTheSameValues()
    {
        // A settings.json as the split found it: the moved settings under the names they have always had.
        const string written = """
            {
              "closeTags": false,
              "tabStepsOverClosers": false,
              "parameterInfoOnTyping": false,
              "parameterHints": false,
              "typeHints": false,
              "showUsageCounts": false,
              "diagnosticsDelay": 250,
              "problemsHeldUntil": "AfterDelay",
              "editedLineDiagnosticsDelay": 1234,
              "problemsAtLineEndOpacity": 42,
              "reformatOnSave": true,
              "alwaysSelectOpenedFile": false,
              "plainFolderIcons": false,
              "filledFolderIcons": true,
              "consoleFontSize": 19
            }
            """;
        AppSettings loaded = JsonSerializer.Deserialize<AppSettings>(written, StateFile.Options)!.Clamped();
        Assert.False(loaded.CloseTags);
        Assert.False(loaded.TabStepsOverClosers);
        Assert.False(loaded.ParameterInfoOnTyping);
        Assert.False(loaded.ParameterHints);
        Assert.False(loaded.TypeHints);
        Assert.False(loaded.ShowUsageCounts);
        Assert.Equal(250, loaded.DiagnosticsDelay);
        Assert.Equal(ProblemHoldWait.AfterDelay, loaded.ProblemsHeldUntil);
        Assert.Equal(1234, loaded.EditedLineDiagnosticsDelay);
        Assert.Equal(42, loaded.ProblemsAtLineEndOpacity);
        Assert.True(loaded.ReformatOnSave);
        Assert.False(loaded.AlwaysSelectOpenedFile);
        Assert.False(loaded.PlainFolderIcons);
        Assert.True(loaded.FilledFolderIcons);
        Assert.Equal(19, loaded.ConsoleFontSize);
    }

    [AvaloniaFact]
    public void ChangingAMovedRowAndApplyingStoresTheSameKey()
    {
        var window = EditorApplication.CreateWindow(null);
        window.Show();
        SettingsDialog dialog = window.ShowSettings(SettingsDialog.TypingPage);
        try
        {
            dialog.Change(s => s with
            {
                CloseTags = false,
                DiagnosticsDelay = 250,
                ReformatOnSave = true,
                AlwaysSelectOpenedFile = false,
                ConsoleFontSize = 19,
            });
            dialog.Ok();
            Dispatcher.UIThread.RunJobs();

            AppSettings kept = window.SettingsKept.Value;
            Assert.False(kept.CloseTags);
            Assert.Equal(250, kept.DiagnosticsDelay);
            Assert.True(kept.ReformatOnSave);
            Assert.False(kept.AlwaysSelectOpenedFile);
            Assert.Equal(19, kept.ConsoleFontSize);

            string stored = JsonSerializer.Serialize(kept, StateFile.Options);
            Assert.Contains("\"closeTags\": false", stored);
            Assert.Contains("\"diagnosticsDelay\": 250", stored);
            Assert.Contains("\"reformatOnSave\": true", stored);
            Assert.Contains("\"alwaysSelectOpenedFile\": false", stored);
            Assert.Contains("\"consoleFontSize\": 19", stored);
        }
        finally
        {
            dialog.Close();
            window.SettingsKept.Update(_ => new AppSettings());
            window.Close();
        }
    }
}
