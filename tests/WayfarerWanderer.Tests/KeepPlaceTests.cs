using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Passenger.Editor;
using Passenger.Text;

namespace WayfarerWanderer.Tests;

/// <summary>The usages counted and the folds found land a moment after a jump opened a file: where the person moved the caret or the
/// view in that moment, the view stays on the lines they look at, never on what came to stand at its height (<see cref="CodeEditor"/>).</summary>
public sealed class KeepPlaceTests
{
    [AvaloniaFact]
    public void RowsAndFoldsLandingAfterAKeyOrScrollThatFollowedAJumpLeaveTheTopLineAtTheTop()
    {
        string code = "class Rows\n{\n" + string.Concat(Enumerable.Range(0, 60).Select(i => $"    int M{i}()\n    {{\n        return {i};\n    }}\n\n")) + "}\n";
        foreach (string moved in new[] { "RIGHT", "DOWN", "a scroll" })
        {
            TextDocument document = new(code);
            CodeEditor editor = new() { Document = document };
            Window window = new() { Width = 800, Height = 420, Content = editor };
            window.Show();
            try
            {
                Settle(window);
                TextSnapshot text = document.Snapshot;
                int declared = 2 + (40 * 5);
                editor.GoTo(new TextPosition(declared, 8));
                editor.Focus();
                Settle(window);

                if (moved == "a scroll")
                {
                    editor.ScrollTo(editor.ScrollOffset + new Vector(0, editor.LineHeight));
                }
                else
                {
                    window.KeyPress(moved == "RIGHT" ? Key.Right : Key.Down, RawInputModifiers.None, PhysicalKey.None, null);
                }
                Settle(window);

                double stood = editor.PointOf(text.GetLineStart(declared)).Y;
                Assert.True(stood > 0 && stood < editor.Bounds.Height, $"After the jump and {moved}, the line jumped to stands at {stood:0}, out of the view");

                editor.SetRowsAbove([.. Enumerable.Range(0, 20).Select(i => new RowAbove(text.GetLineStart(2 + (i * 5)) + 4, [new RowAboveWord($"{i} usages", i)]))]);
                Settle(window);
                double after = editor.PointOf(text.GetLineStart(declared)).Y;
                Assert.True(Math.Abs(after - stood) < 0.5, $"Rows landing above, after a jump and {moved}, moved the line jumped to from {stood:0} to {after:0} in a view of {editor.Bounds.Height:0}");

                editor.SetFoldRegions([.. Enumerable.Range(0, 10).Select(i => new FoldRegion(text.GetLine(2 + (i * 5)).End, text.GetLine(5 + (i * 5)).End, "...", Folded: true))]);
                Settle(window);
                after = editor.PointOf(text.GetLineStart(declared)).Y;
                Assert.True(Math.Abs(after - stood) < 0.5, $"Folds landing above, after a jump and {moved}, moved the line jumped to from {stood:0} to {after:0} in a view of {editor.Bounds.Height:0}");
            }
            finally
            {
                window.Close();
            }
        }
    }

    private static void Settle(Window window)
    {
        for (int i = 0; i < 3; i++)
        {
            window.CaptureRenderedFrame()?.Dispose();
            Dispatcher.UIThread.RunJobs();
        }
    }
}
