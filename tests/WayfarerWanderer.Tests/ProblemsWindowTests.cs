using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Passenger.Core;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Docking;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>The Problems window's files open and close as every tree's rows do, stay as they were left as the problems
/// change, and open for a filter that matches what they hold and for a problem stepped to.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed class ProblemsWindowTests : IDisposable
{
    private readonly string root = PathNames.Canonical(Directory.CreateTempSubdirectory("wayfarer-problems-").FullName);
    private readonly string main;
    private readonly string other;
    private readonly string build;

    public ProblemsWindowTests()
    {
        main = Write("src/main/java/demo/Main.java");
        other = Write("src/main/java/demo/Other.java");
        build = Write("Build.java");
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(root, recursive: true);
        }
        catch (IOException)
        {
            // A watcher still letting go: the temporary folder is the system's to clear.
        }
    }

    private string Write(string relative)
    {
        string path = Path.Combine(root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, string.Join('\n', Enumerable.Range(0, 30).Select(i => $"line{i}")) + "\n");
        return PathNames.Canonical(path);
    }

    private static JvmDiagnostic Problem(string path, int line, JvmDiagnosticSeverity severity, string message, string? code = null) =>
        new(path, line, 4, line, 8, severity, message, code);

    private JvmDiagnostic[] Some() =>
    [
        Problem(build, 2, JvmDiagnosticSeverity.Warning, "The import java.util.List is never used", "268435844"),
        Problem(other, 5, JvmDiagnosticSeverity.Error, "Type mismatch: cannot convert from String to int", "16777233"),
        Problem(main, 9, JvmDiagnosticSeverity.Warning, "The value of the local variable total is not used", "536870973"),
        Problem(main, 12, JvmDiagnosticSeverity.Error, "lines cannot be resolved to a variable", "33554515"),
        Problem(main, 20, JvmDiagnosticSeverity.Information, "TODO name the greeting"),
    ];

    private async Task<(EditorWindow Window, ProblemsToolWindow Problems, TreeList List)> OpenAsync()
    {
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Width = 1000;
        window.Height = 700;
        window.Show();
        await window.OpenWorkspaceAsync(root, TestContext.Current.CancellationToken);
        window.ProblemsTool.Update(Some(), root);
        window.ToolDock.Show(ToolWindowIds.Problems);
        Settle(window);
        return (window, window.ProblemsTool, window.ProblemsTool.GetVisualDescendants().OfType<TreeList>().Single());
    }

    private static void Settle(EditorWindow window)
    {
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    /// <summary>The rows as a person reads them: a file's name with + closed or - open and its count, a problem's message.</summary>
    private static string[] Listed(ProblemsToolWindow problems) => [.. problems.Rows.Select(row => row switch
    {
        ProblemFileRow file => $"{(file.IsExpanded ? '-' : '+')}{file.Name} {file.Count}",
        ProblemItemRow problem => problem.Diagnostic.Message,
        _ => "?",
    })];

    private static ProblemFileRow FileRow(ProblemsToolWindow problems, string path) => problems.Rows.OfType<ProblemFileRow>().Single(r => PathNames.Same(r.Path, path));

    private static void ClickChevron(EditorWindow window, TreeList list, ProblemRow row)
    {
        RowExpander chevron = list.ContainerFromItem(row)!.GetVisualDescendants().OfType<RowExpander>().Single();
        Assert.True(chevron.Expands && chevron.IsEffectivelyVisible, "A file's row shows its chevron");
        Point centre = chevron.TranslatePoint(new Point(chevron.Bounds.Width / 2, chevron.Bounds.Height / 2), window)!.Value;
        window.MouseDown(centre, MouseButton.Left);
        window.MouseUp(centre, MouseButton.Left);
        Settle(window);
    }

    private static void Press(EditorWindow window, Key key, PhysicalKey physical)
    {
        window.KeyPress(key, RawInputModifiers.None, physical, null);
        window.KeyRelease(key, RawInputModifiers.None, physical, null);
        Settle(window);
    }

    private static void Picture(EditorWindow window, string name)
    {
        if (Environment.GetEnvironmentVariable("WAYFARER_TEST_OUTPUT") is { Length: > 0 } folder)
        {
            using WriteableBitmap? frame = window.CaptureRenderedFrame();
            frame!.Save(Path.Combine(folder, name), PngBitmapEncoderOptions.Default);
        }
    }

    [AvaloniaFact]
    public async Task FilesOpenAndCloseByTheirChevronsTheKeysAndTheHeader()
    {
        (EditorWindow window, ProblemsToolWindow problems, TreeList list) = await OpenAsync();
        try
        {
            string[] whole =
            [
                "-Main.java 3", "lines cannot be resolved to a variable", "The value of the local variable total is not used", "TODO name the greeting",
                "-Other.java 1", "Type mismatch: cannot convert from String to int",
                "-Build.java 1", "The import java.util.List is never used",
            ];
            Assert.Equal(whole, Listed(problems));
            Picture(window, "problems-open.png");

            // The chevron closes a file, which still counts its problems.
            ClickChevron(window, list, FileRow(problems, main));
            Assert.Equal(["+Main.java 3", .. whole[4..]], Listed(problems));
            Picture(window, "problems-closed.png");

            // Left on a problem goes to its file, again closes it; Right opens it.
            list.SelectedItem = problems.Rows.OfType<ProblemItemRow>().First(r => r.Diagnostic.Path == other);
            ListKeys.Hold(list);
            Settle(window);
            Press(window, Key.Left, PhysicalKey.ArrowLeft);
            Assert.Same(FileRow(problems, other), list.SelectedItem);
            Press(window, Key.Left, PhysicalKey.ArrowLeft);
            Assert.False(FileRow(problems, other).IsExpanded);
            Press(window, Key.Right, PhysicalKey.ArrowRight);
            Assert.True(FileRow(problems, other).IsExpanded);

            // Enter closes and opens a file, and on a problem goes to it.
            Press(window, Key.Enter, PhysicalKey.Enter);
            Assert.False(FileRow(problems, other).IsExpanded);
            Press(window, Key.Enter, PhysicalKey.Enter);
            Press(window, Key.Down, PhysicalKey.ArrowDown);
            JvmDiagnostic? gone = null;
            problems.ProblemChosen += (_, problem) => gone = problem;
            Press(window, Key.Enter, PhysicalKey.Enter);
            Assert.Equal(other, gone?.Path);
            Assert.Equal(other, window.SourcePath);

            // The header's Collapse All gives a problem's choice to its file; Expand All opens every one.
            Button Header(string action) => problems.GetVisualAncestors().OfType<ToolPane>().First().GetVisualDescendants().OfType<Button>()
                .Single(b => b.Name == action && b.IsEffectivelyVisible);
            Assert.IsType<ProblemItemRow>(list.SelectedItem);
            Header(AppActions.CollapseAll).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Settle(window);
            Assert.Equal(["+Main.java 3", "+Other.java 1", "+Build.java 1"], Listed(problems));
            Assert.Same(FileRow(problems, other), list.SelectedItem);
            Header(AppActions.ExpandAll).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Settle(window);
            Assert.Equal(whole, Listed(problems));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task AFilterOpensTheFilesItMatchesAndClosesThemAgainOnceCleared()
    {
        (EditorWindow window, ProblemsToolWindow problems, _) = await OpenAsync();
        try
        {
            problems.CollapseAll();
            problems.Filter.Text = "other mismatch";
            Assert.Equal(["-Other.java 1", "Type mismatch: cannot convert from String to int"], Listed(problems));
            Settle(window);
            Picture(window, "problems-filtered.png");

            problems.Filter.Text = "nothing like it";
            Assert.Empty(problems.Rows);
            Assert.Empty(problems.Shown);

            problems.Filter.Text = string.Empty;
            Assert.Equal(["+Main.java 3", "+Other.java 1", "+Build.java 1"], Listed(problems));
            // Those closed are still the window's to step through.
            Assert.Equal(5, problems.Shown.Count());
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task RowsStayAsTheyWereLeftAsTheProblemsChangeAndAStepOpensItsFile()
    {
        (EditorWindow window, ProblemsToolWindow problems, TreeList list) = await OpenAsync();
        try
        {
            ClickChevron(window, list, FileRow(problems, main));
            list.SelectedItem = problems.Rows.OfType<ProblemItemRow>().First(r => r.Diagnostic.Path == other);
            object? chosen = list.SelectedItem;

            // An edit moves the chosen problem a line down and adds one to the closed file.
            JvmDiagnostic[] next = [.. Some().Select(p => p.Path == other ? p with { StartLine = 6, EndLine = 6 } : p),
                Problem(main, 1, JvmDiagnosticSeverity.Error, "Syntax error on token")];
            problems.Update(next, root);
            Assert.False(FileRow(problems, main).IsExpanded);
            Assert.Equal(4, FileRow(problems, main).Count);
            Assert.Same(chosen, list.SelectedItem);
            Assert.Equal(6, Assert.IsType<ProblemItemRow>(chosen).Diagnostic.StartLine);

            // Its file now first (the other's errors are gone), the row chosen keeps the choice though the files changed places.
            problems.Update(next.Where(p => p.Path != main || p.Severity != JvmDiagnosticSeverity.Error), root);
            Assert.Equal(other, Assert.IsType<ProblemFileRow>(problems.Rows[0]).Path);
            Assert.Same(chosen, list.SelectedItem);

            // Next Occurrence goes to a problem of the closed file, opened for it.
            window.OpenSource(other);
            window.Editor.GoTo(new Passenger.Text.TextPosition(6, 4));
            Assert.Null(window.Actions.Registry.Run(AppActions.NextOccurrence));
            Settle(window);
            JvmDiagnostic at = Assert.IsType<ProblemItemRow>(list.SelectedItem).Diagnostic;
            if (PathNames.Same(at.Path, build))
            {
                Assert.Null(window.Actions.Registry.Run(AppActions.NextOccurrence));
                Settle(window);
                at = Assert.IsType<ProblemItemRow>(list.SelectedItem).Diagnostic;
            }
            Assert.Equal(main, at.Path);
            Assert.True(FileRow(problems, main).IsExpanded);
            Assert.Equal(main, window.SourcePath);
        }
        finally
        {
            window.Close();
        }
    }
}
