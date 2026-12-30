// After Passenger 3ef5169f2 tests/Passenger.Tests/NavigationTests.cs, MIT (notices/Passenger/LICENSE).
using Avalonia;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Passenger.Editor;
using Passenger.Text;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Editors;

namespace WayfarerWanderer.Tests;

/// <summary>Back returns to where the person was before a click, a mark of the scrollbar, a sticky line or a step of Find took the
/// caret more than ten lines away; a nearer click and the arrows leave Forward as it was.</summary>
public sealed class BackAfterClicksTests : IDisposable
{
    private readonly string root = TestFolders.Create("wayfarer-back-clicks-");
    private readonly EditorWindow window;

    /// <summary>How many clicks were made, each on another row of the view than the last, so no two are a double click.</summary>
    private int clicks;

    public BackAfterClicksTests()
    {
        Dictionary<int, string> found = new() { [100] = "n", [200] = "ne", [400] = "newer", [500] = "newer", [505] = "newer" };
        File.WriteAllText(Path.Combine(root, "A.java"), "class A {}\n");
        File.WriteAllText(Path.Combine(root, "B.java"), string.Join('\n', Enumerable.Range(0, 700).Select(i => found.TryGetValue(i, out string? word) ? $"byte {word};" : $"byte b{i};")));
        window = EditorApplication.CreateWindow(null);
        (window.Width, window.Height) = (1000, 700);
        window.Show();
        window.OpenSource(Path.Combine(root, "A.java"));
        window.OpenSource(Path.Combine(root, "B.java"));
        Settle();
    }

    public void Dispose()
    {
        window.Close();
        TestFolders.Delete(root);
    }

    [AvaloniaFact]
    public void AClickFarFromTheCaretLeavesItsPlaceANearOneAndTheArrowsKeepForward()
    {
        ClickLine(20);
        ClickLine(300);
        ClickLine(600);
        Step(AppActions.Back, "B.java", 300);
        ClickLine(308);
        ClickLine(306);
        window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
        Step(AppActions.Forward, "B.java", 600);
        Step(AppActions.Back, "B.java", 307);
        Step(AppActions.Back, "B.java", 20);
        Step(AppActions.Back, "B.java", 0);
        Step(AppActions.Back, "A.java", 0);
    }

    /// <summary>A drag leaves the place it began away from, once; clicks that add to the selection or a caret leave none.</summary>
    [AvaloniaFact]
    public void ADragLeavesOnePlaceAndClicksWithShiftOrAltNone()
    {
        ClickLine(40);
        Point from = Spot(200);
        Point to = from + new Point(0, 5 * window.Editor.LineHeight);
        window.MouseDown(from, MouseButton.Left, RawInputModifiers.None);
        window.MouseMove(to, RawInputModifiers.LeftMouseButton);
        window.MouseUp(to, MouseButton.Left, RawInputModifiers.None);
        Settle();
        Assert.False(window.Editor.Selections.Primary.IsEmpty);
        ClickLine(400, RawInputModifiers.Shift);
        ClickLine(500, RawInputModifiers.Alt);
        Step(AppActions.Back, "B.java", 40);
    }

    /// <summary>The keys of a query leave one place, however many matches they pass; each far step of Find leaves its own, a near
    /// one none.</summary>
    [AvaloniaFact]
    public void AQueryTypedInFindLeavesOnePlaceAndItsFarStepsTheirs()
    {
        ClickLine(20);
        Assert.True(window.RunFromMenu(AppActions.Find));
        Settle();
        foreach (string key in (string[])["n", "e", "w"])
        {
            window.KeyTextInput(key);
            Settle();
        }
        Assert.Equal(400, window.Editor.CaretPosition.Line);
        Assert.True(window.RunFromMenu(AppActions.FindNext));
        Assert.True(window.RunFromMenu(AppActions.FindNext));
        Settle();
        Assert.Equal(505, window.Editor.CaretPosition.Line);
        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        Step(AppActions.Back, "B.java", 400);
        Step(AppActions.Back, "B.java", 20);
    }

    /// <summary>Find closed and opened again begins from where the last query ended, which is a place of its own.</summary>
    [AvaloniaFact]
    public void AQueryTypedAfterAnotherLeavesWhereThatOneEnded()
    {
        ClickLine(20);
        Query("ne", 200);
        Query("b600", 600);
        Step(AppActions.Back, "B.java", 200);
        Step(AppActions.Back, "B.java", 20);

        void Query(string words, int line)
        {
            Assert.True(window.RunFromMenu(AppActions.IncrementalSearch));
            Settle();
            window.KeyTextInput(words);
            Settle();
            Assert.Equal(line, window.Editor.CaretPosition.Line);
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Settle();
        }
    }

    [AvaloniaFact]
    public void AMarkOfTheScrollbarLeavesThePlaceTheCaretWasAt()
    {
        ClickLine(20);
        CodeEditor editor = window.Editor;
        editor.SetMarkers([new Marker(new TextRange(editor.Document.Snapshot.GetLineStart(350), 4), MarkerKind.Error, "wrong")]);
        Settle();
        Point mark = editor.TranslatePoint(editor.StripePoint(Assert.Single(editor.StripeMarks, m => m.Kind == StripeMarkKind.Error)), window)!.Value;
        window.MouseDown(mark, MouseButton.Left, RawInputModifiers.None);
        window.MouseUp(mark, MouseButton.Left, RawInputModifiers.None);
        Settle();
        Assert.Equal(350, editor.CaretPosition.Line);
        Step(AppActions.Back, "B.java", 20);
    }

    /// <summary>A click into another split of the file leaves the caret of the split the person was in, never that split's own.</summary>
    [AvaloniaFact]
    public void AClickIntoAnotherSplitOfTheFileLeavesTheCaretThePersonWasAt()
    {
        ClickLine(20);
        Assert.True(window.RunFromMenu(AppActions.SplitRight));
        Settle();
        ClickLine(550);
        EditorGroup left = window.Splits.Groups[0];
        ClickLine(300, group: left);
        Assert.Same(left, window.Splits.Active);
        Step(AppActions.Back, "B.java", 550);
        Step(AppActions.Forward, "B.java", 300);

        ClickLine(450, group: left);
        ClickLine(100, group: window.Splits.Groups[1]);
        Step(AppActions.Back, "B.java", 450);
        Step(AppActions.Back, "B.java", 300);
    }

    private void Step(string action, string file, int line)
    {
        Assert.True(window.RunFromMenu(action), $"{action} is greyed");
        Settle();
        Assert.Equal((file, line), (Path.GetFileName(window.SourcePath), window.Editor.CaretPosition.Line));
    }

    /// <summary>A click on a line of the file shown, scrolled to as a wheel does, the caret staying where it was meanwhile.</summary>
    private void ClickLine(int line, RawInputModifiers modifiers = RawInputModifiers.None, EditorGroup? group = null)
    {
        CodeEditor editor = (group ?? window.Splits.Active).Editor;
        Point at = Spot(line, editor);
        window.MouseDown(at, MouseButton.Left, modifiers);
        window.MouseUp(at, MouseButton.Left, modifiers);
        Settle();
        Assert.True(modifiers == RawInputModifiers.Alt || editor.CaretPosition.Line == line, $"A click on line {line} put the caret on {editor.CaretPosition.Line}");
    }

    private Point Spot(int line, CodeEditor? editor = null)
    {
        editor ??= window.Editor;
        editor.ScrollTo(new Vector(0, Math.Max(0, (line - 3 - (clicks++ % 6)) * editor.LineHeight)));
        Settle();
        Point at = editor.PointOf(editor.Document.Snapshot.GetOffset(new TextPosition(line, 2))) + new Point(1, editor.LineHeight / 2);
        return editor.TranslatePoint(at, window)!.Value;
    }

    private void Settle() => StickyLinesTests.Settle(window);
}
