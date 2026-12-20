using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Testing;

namespace WayfarerWanderer.Tests;

public sealed class GutterInteractivityTests
{
    private const string SampleJava = """
        package com.example.untitled;

        import java.util.List;

        public class Application {

            private final String greeting = "Hello";

            public static void main(String[] args) {
                System.out.println("Hello from untitled!");
            }

            public String hello() {
                return greeting;
            }
        }
        """;

    [AvaloniaFact]
    public void HoveringInteractiveGutterColumnsShowsHandCursorAndHighlights()
    {
        string folder = TestFolders.Create("wayfarer gutter hover ");
        string path = Path.Combine(folder, "Application.java");
        File.WriteAllText(path, SampleJava);
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Width = 1100;
        window.Height = 700;
        try
        {
            window.Show();
            window.OpenSource(path);
            Render(window);

            RunMark mark = Assert.Single(window.RunMarks.Marks, m => m.Kind == RunMarkKind.Main);

            // Hovering the play icon shows a hand cursor.
            Point onPlay = ToWindow(window, window.Editor.GutterColumnPoint(window.RunMarks, mark.Line));
            window.MouseMove(onPlay, RawInputModifiers.None);
            Render(window, "gutter-hover-play");
            Assert.True(window.Editor.ShowsHand);

            // Hovering an empty line in the run-mark strip does not show a hand cursor.
            Point onEmptyRunMark = ToWindow(window, window.Editor.GutterColumnPoint(window.RunMarks, 0));
            window.MouseMove(onEmptyRunMark, RawInputModifiers.None);
            Render(window);
            Assert.False(window.Editor.ShowsHand);

            // Hovering the breakpoint strip shows a hand cursor (both empty and with a breakpoint).
            Point onBreakpoint = ToWindow(window, window.Editor.GutterColumnPoint(window.Breakpoints, mark.Line + 1));
            window.MouseMove(onBreakpoint, RawInputModifiers.None);
            Render(window, "gutter-hover-breakpoint-empty");
            Assert.True(window.Editor.ShowsHand);

            window.Breakpoints.Toggle(mark.Line + 1);
            Render(window, "gutter-hover-breakpoint-set");
            Assert.True(window.Editor.ShowsHand);

            // Moving into the code area restores the non-hand cursor.
            Point onCode = ToWindow(window, window.Editor.PointOf(window.Editor.Document.Snapshot.GetOffset(new Passenger.Text.TextPosition(0, 4))));
            window.MouseMove(onCode, RawInputModifiers.None);
            Render(window);
            Assert.False(window.Editor.ShowsHand);
        }
        finally
        {
            window.Close();
            TestFolders.Delete(folder);
        }
    }

    [AvaloniaFact]
    public void ClickingRunMarkAnchorsMenuDirectlyBelowIcon()
    {
        string folder = TestFolders.Create("wayfarer gutter menu ");
        string path = Path.Combine(folder, "Application.java");
        File.WriteAllText(path, SampleJava);
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Width = 1100;
        window.Height = 700;
        try
        {
            window.Show();
            window.OpenSource(path);
            Render(window);

            RunMark mark = Assert.Single(window.RunMarks.Marks, m => m.Kind == RunMarkKind.Main);
            Rect expectedAnchor = window.Editor.GutterColumnRect(window.RunMarks, mark.Line);
            Assert.True(expectedAnchor.Width > 0);
            Assert.True(expectedAnchor.Height > 0);
            Assert.True(expectedAnchor.Y > 40, $"Expected main() to be well below the editor top, got Y={expectedAnchor.Y}.");

            Point clickAt = ToWindow(window, window.Editor.GutterColumnPoint(window.RunMarks, mark.Line));
            window.MouseMove(clickAt, RawInputModifiers.None);
            window.MouseDown(clickAt, MouseButton.Left, RawInputModifiers.None);
            window.MouseUp(clickAt, MouseButton.Left, RawInputModifiers.None);
            Render(window, "gutter-run-mark-menu");

            ContextMenu menu = Assert.IsType<ContextMenu>(window.RunMarkMenu);
            Assert.Equal(mark.Line, window.RunMarks.ActiveLine);
            Assert.Equal(PlacementMode.BottomEdgeAlignedLeft, menu.Placement);
            Assert.Equal(expectedAnchor, menu.PlacementRect);

            // Verify the opened popup's actual rendered position is directly below the icon, not at the top of the editor.
            Point anchorBottomLeft = ToWindow(window, expectedAnchor.BottomLeft);
            Point? menuTopLeft = menu.TranslatePoint(new Point(0, 0), window);
            if (menuTopLeft is { } actual)
            {
                Assert.True(actual.Y >= anchorBottomLeft.Y - 4,
                    $"Expected menu top ({actual.Y}) at or below icon bottom ({anchorBottomLeft.Y}).");
                Assert.True(Math.Abs(actual.X - anchorBottomLeft.X) <= 8,
                    $"Expected menu left ({actual.X}) aligned with icon left ({anchorBottomLeft.X}).");
            }

            menu.Close();
            Dispatcher.UIThread.RunJobs();
            Assert.Null(window.RunMarkMenu);
            Assert.Null(window.RunMarks.ActiveLine);
        }
        finally
        {
            window.Close();
            TestFolders.Delete(folder);
        }
    }

    private static Point ToWindow(EditorWindow window, Point editorPoint) =>
        window.Editor.TranslatePoint(editorPoint, window)
        ?? throw new InvalidOperationException("Editor is not attached to the window.");

    private static void Render(Window window, string? pictureName = null)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        using WriteableBitmap? frame = window.CaptureRenderedFrame();
        if (pictureName is not null && frame is not null
            && Environment.GetEnvironmentVariable("WAYFARER_TEST_OUTPUT") is { Length: > 0 } output)
        {
            Directory.CreateDirectory(output);
            frame.Save(Path.Combine(output, pictureName + ".png"), PngBitmapEncoderOptions.Default);
        }
    }
}
