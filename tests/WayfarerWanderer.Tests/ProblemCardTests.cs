using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using System.Text.Json;
using Passenger.Editor;
using Passenger.Text;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Settings;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>A squiggle's message read where it is: in the hover card above the documentation, after its line's code as
/// Settings says, and in the card Next and Previous Highlighted Error open at each problem in turn.</summary>
public sealed class ProblemCardTests
{
    private const string Source = "class Main {\n    int x = missing;\n    int unused;\n    void f() { other(); }\n}\n";

    [AvaloniaFact]
    public async Task HoveringASquiggleShowsItsProblemAboveTheDocumentationOrAlone()
    {
        string root = Directory.CreateTempSubdirectory("wayfarer-problem-hover-").FullName;
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Show();
        try
        {
            string java = Open(window, root);
            window.ApplyDiagnostics(java, [Missing(java)]);
            int at = window.Editor.Document.Snapshot.GetOffset(new TextPosition(1, 14));

            // With documentation, the problem comes first.
            JsonElement? hover = JsonSerializer.SerializeToElement(new { contents = new { kind = "markdown", value = "```java\nint missing\n```\nA field." } });
            TestLanguageSession.Install(window, root, responder: (method, _, _) =>
                Task.FromResult<JsonElement?>(method == "textDocument/hover" ? hover : null));
            Assert.True(await window.ShowQuickDocAtAsync(at, window.Editor.PointOf(at), sticky: false, startServer: false));
            Assert.Equal(["missing cannot be resolved to a variable"], window.QuickDocCard.Problems.Select(p => p.Said));
            Assert.StartsWith("570425394: missing cannot be resolved", window.QuickDocCard.Text, StringComparison.Ordinal);
            Assert.Contains("A field.", window.QuickDocCard.Text, StringComparison.Ordinal);
            Save(window, "problem-hover.png");

            // Without any, the problem alone.
            window.QuickDocCard.Close();
            hover = null;
            Assert.True(await window.ShowQuickDocAtAsync(at, window.Editor.PointOf(at), sticky: false, startServer: false));
            Assert.Single(window.QuickDocCard.Problems);
            Assert.True(window.QuickDocCard.Document?.IsEmpty);

            // Off the squiggle, no problem and no documentation: no card.
            window.QuickDocCard.Close();
            Assert.False(await window.ShowQuickDocAtAsync(2, window.Editor.PointOf(2), sticky: false, startServer: false));
            Assert.False(window.QuickDocCard.IsOpen);
        }
        finally
        {
            window.Close();
            Directory.Delete(root, true);
        }
    }

    [AvaloniaFact]
    public void ProblemsShowAtTheEndOfTheirLineAsSettingsSay()
    {
        string root = Directory.CreateTempSubdirectory("wayfarer-problem-line-end-").FullName;
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Show();
        try
        {
            string java = Open(window, root);
            window.ApplyDiagnostics(java, [Missing(java), Unused(java)]);
            Assert.Equal(LineEndMessages.ErrorsAndWarnings, window.Editor.LineEndMessages);
            using (window.CaptureRenderedFrame())
            {
                Assert.NotNull(window.Editor.AnnotationBox(1, "missing cannot be resolved to a variable"));
                Assert.NotNull(window.Editor.AnnotationBox(2, "The value of the field Main.unused is not used"));
            }
            Save(window, "problem-line-end.png");

            // They are faded by default, as much as the setting says, and still there to hover at the faintest.
            Assert.Equal(AppSettings.DefaultProblemsAtLineEndOpacity / 100.0, window.Editor.LineEndMessageOpacity);
            window.SettingsKept.Update(s => s with { ProblemsAtLineEndOpacity = 10 });
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(0.1, window.Editor.LineEndMessageOpacity, 6);
            using (window.CaptureRenderedFrame())
            {
                Assert.NotNull(window.Editor.AnnotationBox(1, "missing cannot be resolved to a variable"));
            }
            window.SettingsKept.Update(s => s with { ProblemsAtLineEndOpacity = AppSettings.DefaultProblemsAtLineEndOpacity });
            Dispatcher.UIThread.RunJobs();

            window.SettingsKept.Update(s => s with { ProblemsAtLineEnd = LineEndMessages.Errors });
            Dispatcher.UIThread.RunJobs();
            using (window.CaptureRenderedFrame())
            {
                Assert.NotNull(window.Editor.AnnotationBox(1, "missing cannot be resolved to a variable"));
                Assert.Null(window.Editor.AnnotationBox(2, "The value of the field Main.unused is not used"));
            }

            window.SettingsKept.Update(s => s with { ProblemsAtLineEnd = LineEndMessages.Off });
            Dispatcher.UIThread.RunJobs();
            using (window.CaptureRenderedFrame())
            {
                Assert.Null(window.Editor.AnnotationBox(1, "missing cannot be resolved to a variable"));
            }

            // A line break typed above carries the message down with its squiggle.
            window.SettingsKept.Update(s => s with { ProblemsAtLineEnd = LineEndMessages.ErrorsAndWarnings });
            Dispatcher.UIThread.RunJobs();
            window.Editor.Document.Rewrite(0, 0, "\n");
            Dispatcher.UIThread.RunJobs();
            using (window.CaptureRenderedFrame())
            {
                Assert.NotNull(window.Editor.AnnotationBox(2, "missing cannot be resolved to a variable"));
                Assert.Null(window.Editor.AnnotationBox(1, "missing cannot be resolved to a variable"));
            }
        }
        finally
        {
            window.Close();
            Directory.Delete(root, true);
        }
    }

    [AvaloniaFact]
    public void NextAndPreviousErrorGoFromProblemToProblemWrappingAndShowEach()
    {
        string root = Directory.CreateTempSubdirectory("wayfarer-problem-next-").FullName;
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Show();
        try
        {
            string java = Open(window, root);
            TextSnapshot text = window.Editor.Document.Snapshot;

            Assert.True(window.Actions.TryExecute(AppActions.NextError));
            Assert.False(window.QuickDocCard.IsOpen);
            Assert.Equal("No problems in this file", window.StatusText);

            window.ApplyDiagnostics(java, [Missing(java), Unused(java), Other(java)]);
            int missing = text.GetOffset(new TextPosition(1, 12));
            int unused = text.GetOffset(new TextPosition(2, 8));
            int other = text.GetOffset(new TextPosition(3, 15));

            Assert.True(window.Actions.TryExecute(AppActions.NextError));
            Assert.Equal(missing, window.Editor.Selections.Primary.Caret);
            Assert.Equal("missing cannot be resolved to a variable", window.StatusText);
            Assert.True(window.QuickDocCard.IsOpen);
            Assert.Equal(["missing cannot be resolved to a variable"], window.QuickDocCard.Problems.Select(p => p.Said));
            Assert.StartsWith("Problem 1 of 3", window.QuickDocCard.ProblemsNote, StringComparison.Ordinal);
            Save(window, "problem-next.png");

            Assert.True(window.Actions.TryExecute(AppActions.NextError));
            Assert.Equal(unused, window.Editor.Selections.Primary.Caret);
            Assert.True(window.Actions.TryExecute(AppActions.NextError));
            Assert.Equal(other, window.Editor.Selections.Primary.Caret);

            // Past the last, back to the first; before the first, the last.
            Assert.True(window.Actions.TryExecute(AppActions.NextError));
            Assert.Equal(missing, window.Editor.Selections.Primary.Caret);
            Assert.True(window.Actions.TryExecute(AppActions.PreviousError));
            Assert.Equal(other, window.Editor.Selections.Primary.Caret);
            Assert.Equal(["other() is undefined"], window.QuickDocCard.Problems.Select(p => p.Said));

            // The caret leaving the problem closes its card.
            window.Editor.Select(new TextRange(0, 0));
            Dispatcher.UIThread.RunJobs();
            Assert.False(window.QuickDocCard.IsOpen);
        }
        finally
        {
            window.Close();
            Directory.Delete(root, true);
        }
    }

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

    private static JvmDiagnostic Other(string path) =>
        new(path, 3, 15, 3, 20, JvmDiagnosticSeverity.Error, "other() is undefined", "67108964");

    private static void Save(EditorWindow window, string name)
    {
        if (Environment.GetEnvironmentVariable("WAYFARER_TEST_OUTPUT") is { Length: > 0 } folder)
        {
            Directory.CreateDirectory(folder);
            using var frame = window.CaptureRenderedFrame();
            frame?.Save(Path.Combine(folder, name), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
        }
    }
}
