using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Passenger.Core;
using Passenger.Editor;
using Passenger.Text;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Coverage;
using WayfarerWanderer.App.Testing;
using WayfarerWanderer.Jvm;
using WayfarerWanderer.Jvm.Coverage;

namespace WayfarerWanderer.Tests;

/// <summary>Coverage without a build: JaCoCo's report read, the marks as the text changes, what the build is asked, the gutter and
/// the Coverage window.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed class CoverageTests
{
    private const string Report = """
        <?xml version="1.0" encoding="UTF-8" standalone="yes"?><!DOCTYPE report PUBLIC "-//JACOCO//DTD Report 1.1//EN" "report.dtd">
        <report name="JaCoCo Coverage Report"><sessioninfo id="a" start="1" dump="2"/>
        <package name="demo/app">
          <class name="demo/app/Grades$Scale" sourcefilename="Grades.java"><method name="top" desc="()I" line="12"><counter type="LINE" missed="1" covered="0"/></method>
            <counter type="LINE" missed="1" covered="0"/><counter type="METHOD" missed="1" covered="0"/><counter type="CLASS" missed="1" covered="0"/></class>
          <class name="demo/app/Grades" sourcefilename="Grades.java"><method name="&lt;init&gt;" desc="()V" line="3"><counter type="LINE" missed="0" covered="1"/></method>
            <method name="of" desc="(I)I" line="5"><counter type="BRANCH" missed="1" covered="1"/><counter type="LINE" missed="1" covered="2"/></method>
            <counter type="BRANCH" missed="1" covered="1"/><counter type="LINE" missed="1" covered="3"/><counter type="METHOD" missed="0" covered="2"/><counter type="CLASS" missed="0" covered="1"/></class>
          <class name="demo/app/Marker" sourcefilename="Marker.java"/>
          <class name="demo/app/ToolsKt" sourcefilename="Tools.kt"><method name="shout" desc="()V" line="4"><counter type="LINE" missed="0" covered="1"/></method>
            <counter type="LINE" missed="0" covered="1"/><counter type="METHOD" missed="0" covered="1"/><counter type="CLASS" missed="0" covered="1"/></class>
          <sourcefile name="Grades.java"><line nr="3" mi="0" ci="3" mb="0" cb="0"/><line nr="5" mi="0" ci="4" mb="1" cb="1"/><line nr="6" mi="2" ci="0" mb="0" cb="0"/><line nr="8" mi="0" ci="2" mb="0" cb="0"/></sourcefile>
          <sourcefile name="Tools.kt"><line nr="4" mi="0" ci="3" mb="0" cb="0"/></sourcefile>
        </package></report>
        """;

    private static (IReadOnlyList<CoveragePackage> Packages, Dictionary<string, IReadOnlyList<CoverageLine>> Files) Read()
    {
        Dictionary<string, IReadOnlyList<CoverageLine>> files = [];
        using MemoryStream xml = new(Encoding.UTF8.GetBytes(Report));
        return (JacocoXmlReader.Read(xml, (folder, name) => $"/src/{folder}/{name}", files, TestContext.Current.CancellationToken), files);
    }

    [Fact]
    public void ReadsAReportWithNestedClassesInTheirOwn()
    {
        (IReadOnlyList<CoveragePackage> packages, Dictionary<string, IReadOnlyList<CoverageLine>> files) = Read();
        CoveragePackage package = Assert.Single(packages);
        Assert.Equal("demo.app", package.Name);
        // A class with no code (Marker) is none to cover.
        Assert.Equal(["Grades", "ToolsKt"], package.Classes.Select(one => one.Name));
        CoverageClass grades = package.Classes[0];
        Assert.Equal((new CoverageCount(3, 2), new CoverageCount(1, 1), new CoverageCount(1, 1), new CoverageCount(2, 1)),
            (grades.Lines, grades.Branches, grades.Classes, grades.Methods));
        Assert.Equal("/src/demo/app/Grades.java", grades.Path);
        Assert.Contains(grades.Members, method => method.Name == "Scale.top" && !method.Ran);
        Assert.Equal([LineCoverage.Covered, LineCoverage.Partial, LineCoverage.Missed, LineCoverage.Covered], files["/src/demo/app/Grades.java"].Select(line => line.State));
        Assert.Equal("Partly covered, 1 of 2 branches", CoverageColumn.Said(files["/src/demo/app/Grades.java"][1]));
    }

    [Fact]
    public void ACountIsSaidOfAllAndNoneAloneAsAllAndNone()
    {
        Assert.Equal(string.Empty, CoverageView.Said(default));
        Assert.Equal("100% (4/4)", CoverageView.Said(new(4, 0)));
        Assert.Equal("99% (999/1000)", CoverageView.Said(new(999, 1)));
        Assert.Equal("<1% (1/1000)", CoverageView.Said(new(1, 999)));
        Assert.Equal("0% (0/3)", CoverageView.Said(new(0, 3)));
        Assert.Equal("75% (3/4)", CoverageView.Said(new(3, 1)));
    }

    /// <summary>Marks on lines 2 and 4 (from one) of five; an edit by offsets into them, and where each then stands, from zero.</summary>
    [Theory]
    [InlineData(0, 0, "new\n", new[] { 2, 4 })] // A line put in before both.
    [InlineData(5, 0, "\n    ", new[] { 1, 4 })] // Return at the end of line 2.
    [InlineData(3, 0, "\n", new[] { 2, 4 })] // Return at its start.
    [InlineData(4, 0, "x", new[] { 3 })] // Typing in it.
    [InlineData(3, 3, "", new[] { 2 })] // It is taken out whole.
    [InlineData(6, 3, "", new[] { 1, 2 })] // The line between them is.
    [InlineData(13, 1, "zz", new[] { 1, 3 })] // Typing in the last.
    [InlineData(5, 1, "", new[] { 2 })] // The next line joined to it.
    public void MarksKeepToTheirLinesAsTheTextChanges(int start, int length, string text, int[] stand)
    {
        TextDocument document = new("a1\nb2\nc3\nd4\ne5");
        using CoverageMarks marks = new(document, [new(2, new(1, 0), default), new(4, new(0, 1), default)]);
        document.Edit([new TextEdit(start, length, text)], SelectionSet.Single(0), SelectionSet.Single(0));
        Assert.Equal(stand, Enumerable.Range(0, document.Snapshot.LineCount).Where(line => marks.At(line) is not null));
    }

    [Fact]
    public void SeveralEditsAtOnceMoveMarksByAllThatIsBeforeThem()
    {
        TextDocument document = new("a1\nb2\nc3\nd4\ne5");
        using CoverageMarks marks = new(document, [new(2, new(1, 0), default), new(4, new(0, 1), default)]);
        document.Edit([new TextEdit(0, 0, "x\n"), new TextEdit(6, 0, "y\ny\n")], SelectionSet.Single(0), SelectionSet.Single(0));
        Assert.Equal([2, 6], Enumerable.Range(0, document.Snapshot.LineCount).Where(line => marks.At(line) is not null));
    }

    [Fact]
    public void TheBuildIsGivenTheAgentForTheTestsAskedForAlone()
    {
        TestInvocation Of(JvmBuildSystem system, string module) => new("/tmp/results", "/tmp/project", TestSelector.ForModule(system, module), [(module, "/tmp/project")]);
        const string agent = "-javaagent:/opt/a b/jacoco-agent.jar=destfile=/tmp/x.exec,append=true";

        IReadOnlyList<string> maven = Of(JvmBuildSystem.Maven, "app").BuildRequest(coverage: agent).AdditionalArguments;
        Assert.Contains($"-Dmaven.surefire.debug='{agent}'", maven);
        Assert.Contains("-Djacoco.skip=true", maven);
        // Every fork is measured, so how many there are is the project's own.
        Assert.DoesNotContain(maven, argument => argument.StartsWith("-DforkCount", StringComparison.Ordinal));

        IReadOnlyList<string> gradle = Of(JvmBuildSystem.Gradle, "app").BuildRequest(coverage: agent).AdditionalArguments;
        Assert.Contains(gradle, argument => argument.StartsWith("-Dwayfarer.testCoverage=", StringComparison.Ordinal));
        Assert.Contains("-Dwayfarer.testTask=:app:test", gradle);
        Assert.DoesNotContain(Of(JvmBuildSystem.Gradle, "").BuildRequest(coverage: agent).AdditionalArguments, argument => argument.StartsWith("-Dwayfarer.testTask", StringComparison.Ordinal));
        Assert.Throws<ArgumentException>(() => Of(JvmBuildSystem.Maven, "app").BuildRequest(debugPort: 5005, coverage: agent));
    }

    [AvaloniaFact]
    public void ActionsAreRegisteredPlacedFoundAndGreyedWithoutAFolder()
    {
        EditorWindow window = EditorApplication.CreateWindow(null);
        try
        {
            foreach (string id in new[] { AppActions.RunTestsWithCoverage, AppActions.HideCoverage })
            {
                Assert.False(window.Actions[id].Available(), id);
                Assert.False(string.IsNullOrWhiteSpace(window.Actions[id].WhyNot?.Invoke()), id);
                Assert.Contains(MainMenuPlaces.Of(id), place => place.Path == "Tests");
            }
            Assert.Contains(MainMenuPlaces.Of(AppActions.ShowCoverage), place => place.Path == "Tests");
            Assert.Contains(window.Actions.Find("Code Coverage"), action => action.Id == AppActions.RunTestsWithCoverage);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ACoverageMarksTheGutterFillsItsWindowAndIsHidden()
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        string folder = TestFolders.Create("wayfarer coverage ");
        string source = Path.Combine(folder, "Grades.java"), other = Path.Combine(folder, "Other.java");
        File.WriteAllText(source, "package demo;\n\nclass Grades {\n    int of(int x) {\n        if (x > 1) {\n            return 1;\n        }\n        return 0;\n    }\n}\n");
        File.WriteAllText(other, "class Other {\n    int x = 1;\n}\n");
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Width = 1000;
        window.Height = 700;
        window.Show();
        try
        {
            await window.OpenWorkspaceAsync(folder, cancel);
            ProjectSession session = window.Session!;
            window.OpenSource(source);
            CoverageColumn column = window.Splits.Active.Coverage;
            GutterFont font = new(8, 18);
            Assert.Equal(0, column.Width(font));

            CoverageMethod of = new("of", "(I)I", 5, new(2, 1), new(1, 1));
            CoverageReport report = new("GradesTest", DateTime.UtcNow.AddMinutes(1),
                [new("app", [new("demo", [new("Grades", source, new(1, 0), new(1, 0), new(2, 1), new(1, 1), [of])])])],
                new Dictionary<string, IReadOnlyList<CoverageLine>>(PathNames.Comparer)
                {
                    [source] = [new(5, new(3, 0), new(1, 1)), new(6, new(0, 2), default), new(8, new(2, 0), default)],
                    [other] = [new(2, new(1, 0), default)],
                });
            session.ShowCoverage(report);
            Assert.True(window.ToolDock.IsShown(ToolWindowIds.Coverage));
            Assert.Equal("GradesTest: 67% (2/3) lines, 50% (1/2) branches", window.CoverageWindow.Summary);
            Assert.Equal(["demo", "Grades"], window.CoverageWindow.Tree.Rows.Select(row => row.Node.Name));
            Assert.True(column.Width(font) > 0);
            Assert.Equal([LineCoverage.Partial, LineCoverage.Missed, LineCoverage.Covered], new[] { 4, 5, 7 }.Select(line => column.Marks!.At(line)!.Value.State));
            Assert.Null(column.Marks!.At(3));

            // A press says what came of the line, and one beside a line without code is the next column's.
            GutterPress At(int line) => new(new GutterClick(line, KeyModifiers.None, new Point(4, 4), Context: false), X: 0, Width: 8);
            Assert.Equal(GutterAnswer.Passed, column.Press(At(3)));
            Assert.Equal(GutterAnswer.Taken, column.Press(At(4)));
            Assert.Contains(window.CoverageMenu!.Items.OfType<MenuItem>(), item => (item.Header as string) == "Hide Coverage");
            window.CoverageMenu.Close();

            // A file opened later is marked too; one written since the run is not, and the window says so.
            window.OpenSource(other);
            Assert.NotNull(window.Splits.Active.Coverage.Marks);
            window.OpenSource(source);
            Assert.NotNull(window.Splits.Active.Coverage.Marks);
            session.ShowCoverage(report with { Started = DateTime.UtcNow.AddDays(-1) });
            Assert.Null(window.Splits.Active.Coverage.Marks);

            Assert.True(window.Actions.TryExecute(AppActions.HideCoverage));
            Assert.Null(session.Coverage);
            Assert.False(window.CoverageWindow.HasTree);
            Assert.Equal(0, window.Splits.Active.Coverage.Width(font));
        }
        finally
        {
            window.Close();
            TestFolders.Delete(folder);
        }
    }
}
