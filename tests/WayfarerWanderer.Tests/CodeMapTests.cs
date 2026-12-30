using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Passenger.Editor;
using Passenger.Text;

namespace WayfarerWanderer.Tests;

/// <summary>The code map beside the error stripe. Adapted from Passenger's CodeMapTests (18bdfc501).</summary>
public sealed class CodeMapTests
{
    private static (Window Window, CodeEditor Editor) WithMap(string text, bool shown = true)
    {
        CodeEditor editor = new() { Document = new TextDocument(text), ShowCodeMap = shown, Eases = false };
        Window window = new() { Width = 900, Height = 700, Content = editor };
        window.Show();
        StickyLinesTests.Settle(window);
        editor.Focus();
        return (window, editor);
    }

    private static string Long(int lines = 4000) => string.Concat(Enumerable.Range(0, lines).Select(i => $"        int value{i} = {i};\n"));

    private static Point InWindow(Window window, CodeEditor editor, Point at) => editor.TranslatePoint(at, window)!.Value;

    internal static Color Pixel(Window window, Point at)
    {
        using WriteableBitmap frame = window.CaptureRenderedFrame()!;
        using ILockedFramebuffer buffer = frame.Lock();
        int pixel = System.Runtime.InteropServices.Marshal.ReadInt32(buffer.Address + ((int)at.Y * buffer.RowBytes) + ((int)at.X * 4));
        return buffer.Format == PixelFormat.Rgba8888
            ? Color.FromRgb((byte)pixel, (byte)(pixel >> 8), (byte)(pixel >> 16))
            : Color.FromRgb((byte)(pixel >> 16), (byte)(pixel >> 8), (byte)pixel);
    }

    private static void ClickLandsOn(Window window, CodeEditor editor, int line)
    {
        double y = editor.CodeMapYOf(line) ?? throw new InvalidOperationException($"The map shows no row for line {line}");
        Assert.Equal(line, editor.CodeMapLineAt(y));
        Point at = InWindow(window, editor, new Point(editor.CodeMapArea.Center.X, y));
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
        StickyLinesTests.Settle(window);
        int middle = editor.CodeMapLineAt(editor.CodeMapSlider.Center.Y);
        Assert.True(Math.Abs(middle - line) <= 2, $"A click on line {line} left the view's middle on {middle}");
    }

    [AvaloniaFact]
    public void ItIsOffUntilAskedForStandsBesideTheStripeAndGivesWayInANarrowEditor()
    {
        (Window window, CodeEditor editor) = WithMap("class A {\n}\n", shown: false);
        Assert.False(editor.CodeMapShown);
        Rect track = editor.StripeTrack;
        editor.ShowCodeMap = true;
        StickyLinesTests.Settle(window);
        Rect map = editor.CodeMapArea;
        Assert.Equal(CodeEditor.DefaultCodeMapWidth, map.Width);
        // The stripe stays where it was, and the map ends at its edge.
        Assert.Equal(track, editor.StripeTrack);
        Assert.True(Math.Abs(map.Right - editor.StripeTrack.X) < 0.5);
        window.Width = 300;
        StickyLinesTests.Settle(window);
        Assert.False(editor.CodeMapShown);
        window.Width = 900;
        StickyLinesTests.Settle(window);
        Assert.True(editor.CodeMapShown);
        editor.Document = new TextDocument(string.Empty);
        StickyLinesTests.Settle(window);
        Assert.True(editor.CodeMapShown);
        window.Close();
    }

    [AvaloniaFact]
    public void AClickTakesTheViewThereAndADragScrollsOn()
    {
        (Window window, CodeEditor editor) = WithMap(Long());
        ClickLandsOn(window, editor, editor.CodeMapLineAt(editor.CodeMapArea.Bottom - 20));
        double clicked = editor.ScrollOffset.Y;
        Point press = InWindow(window, editor, new Point(editor.CodeMapArea.Center.X, editor.CodeMapSlider.Center.Y));
        window.MouseDown(press, MouseButton.Left);
        window.MouseMove(press + new Vector(0, 10), RawInputModifiers.LeftMouseButton);
        window.MouseUp(press + new Vector(0, 10), MouseButton.Left);
        Assert.True(editor.ScrollOffset.Y > clicked);
        window.Close();
    }

    [AvaloniaFact]
    public void AClosedFoldAndAWrappedLineAreOneRowEach()
    {
        (Window window, CodeEditor editor) = WithMap(Long());
        TextSnapshot text = editor.Document.Snapshot;
        editor.SetFoldRegions([new FoldRegion(text.GetLine(10).End, text.GetLine(1000).End, "{...}", Folded: true)]);
        StickyLinesTests.Settle(window);
        double row = editor.CodeMapYOf(10)!.Value - editor.CodeMapYOf(9)!.Value;
        Assert.Equal(editor.CodeMapYOf(10)!.Value + row, editor.CodeMapYOf(1001)!.Value, 0.5);
        ClickLandsOn(window, editor, 1100);
        window.Close();

        (window, editor) = WithMap(string.Concat(Enumerable.Range(0, 600).Select(i => $"var v{i} = \"{new string('x', 300)}\";\n")));
        editor.SoftWrap = true;
        StickyLinesTests.Settle(window);
        row = editor.CodeMapYOf(1)!.Value - editor.CodeMapYOf(0)!.Value;
        Assert.Equal(row, editor.CodeMapYOf(2)!.Value - editor.CodeMapYOf(1)!.Value, 0.01);
        ClickLandsOn(window, editor, editor.CodeMapLineAt(editor.CodeMapArea.Bottom - 20));
        window.Close();
    }

    /// <summary>A click while most lines are still counted a row each, the thread pool wrapping them, lands on its line all the
    /// same: those round it are wrapped first.</summary>
    [AvaloniaFact]
    public void AClickBeforeTheLinesRoundItWereWrappedLandsOnItsLine()
    {
        (Window window, CodeEditor editor) = WithMap(string.Concat(Enumerable.Range(0, 30_000).Select(i => $"var v{i} = \"{new string('x', 300)}\";\n")));
        editor.SoftWrap = true;
        ClickLandsOn(window, editor, editor.CodeMapLineAt(editor.CodeMapArea.Bottom - 20));
        window.Close();
    }

    [AvaloniaFact]
    public void ItsEdgeDragsItsWidthAndEscapePutsItBack()
    {
        (Window window, CodeEditor editor) = WithMap(Long());
        List<double> told = [];
        editor.CodeMapResized += (_, width) => told.Add(width);
        void Drag(bool escape)
        {
            Point edge = InWindow(window, editor, new Point(editor.CodeMapArea.X + 1, 100));
            window.MouseDown(edge, MouseButton.Left);
            window.MouseMove(edge - new Vector(30, 0), RawInputModifiers.LeftMouseButton);
            if (escape)
            {
                window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            }
            window.MouseUp(edge - new Vector(30, 0), MouseButton.Left);
            StickyLinesTests.Settle(window);
        }
        Drag(escape: false);
        Assert.Equal(CodeEditor.DefaultCodeMapWidth + 30, editor.CodeMapWidth);
        Drag(escape: true);
        Assert.Equal(CodeEditor.DefaultCodeMapWidth + 30, editor.CodeMapWidth);
        Assert.Equal([CodeEditor.DefaultCodeMapWidth + 30], told);
        Assert.Equal(0, editor.ScrollOffset.Y);
        window.Close();
    }

    /// <summary>Hidden for want of room it follows no edit, so it keeps no text it drew from either.</summary>
    [AvaloniaFact]
    public void HiddenOrGivenAnotherDocumentItKeepsNoTextOfTheLast()
    {
        (Window window, CodeEditor editor) = WithMap(Long(200));
        TextSnapshot first = editor.Document.Snapshot;
        Assert.True(editor.CodeMapHolds(first));
        window.Width = 300;
        StickyLinesTests.Settle(window);
        Assert.False(editor.CodeMapShown);
        Assert.False(editor.CodeMapHolds(first));
        window.Width = 900;
        StickyLinesTests.Settle(window);
        Assert.True(editor.CodeMapHolds(first));
        editor.Document = new TextDocument("class A {\n}\n");
        Assert.False(editor.CodeMapHolds(first));
        window.Close();
    }

    [AvaloniaFact]
    public void AKeyPaintsItsLineAloneAndAMinifiedFileCostsTheMapsWidth()
    {
        (Window window, CodeEditor editor) = WithMap(Long());
        long before = editor.CodeMapRowsPainted;
        Assert.True(before > 100);
        editor.Type("x");
        StickyLinesTests.Settle(window);
        Assert.InRange(editor.CodeMapRowsPainted - before, 1, 2);
        before = editor.CodeMapRowsPainted;
        editor.ScrollTo(new Vector(0, editor.LineHeight * 10));
        StickyLinesTests.Settle(window);
        Assert.InRange(editor.CodeMapRowsPainted - before, 1, 30);
        window.Close();

        (window, editor) = WithMap(string.Concat(Enumerable.Repeat(string.Concat(Enumerable.Repeat("a=1;", 100_000)) + "\n", 3)), shown: false);
        long read = editor.CharactersMeasured;
        editor.ShowCodeMap = true;
        StickyLinesTests.Settle(window);
        Assert.True(editor.CodeMapShown);
        // Every line of it no further than the map shows, whatever else a frame of the text itself measures.
        Assert.InRange(editor.CharactersMeasured - read, 1, 60_000);
        window.Close();
    }

    [AvaloniaFact]
    public void TheCaretComesOutFromUnderItAndAMarkIsTheStripesOwnColour()
    {
        (Window window, CodeEditor editor) = WithMap($"{new string('x', 2000)}\n{Long(200)}");
        editor.TryExecute(EditorActions.LineEnd);
        StickyLinesTests.Settle(window);
        Assert.True(editor.PointOf(editor.Document.Snapshot.GetLine(0).End).X < editor.CodeMapArea.X);
        int start = editor.Document.Snapshot.GetLineStart(150);
        editor.SetMarkers([new Marker(TextRange.FromBounds(start, start + 3), MarkerKind.Error, "wrong")]);
        StickyLinesTests.Settle(window);
        CodeEditor.StripeMark error = Assert.Single(editor.StripeMarks, m => m.Kind == StripeMarkKind.Error);
        Color whole = ((ISolidColorBrush)editor.StripeBrushOf(error)).Color;
        double y = editor.CodeMapYOf(150)!.Value;
        Assert.True(y > editor.CodeMapSlider.Bottom);
        Assert.Equal(whole, Pixel(window, InWindow(window, editor, new Point(editor.CodeMapArea.Right - 1.5, y))));
        window.Close();
    }
}
