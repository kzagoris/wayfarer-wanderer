using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Passenger;
using Passenger.Terminal;
using SkiaSharp;
using WayfarerWanderer.App;

namespace WayfarerWanderer.Tests;

public class OutputColourTests
{
    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DiagnosticInkFollowsTheThemeAcrossBuildAndWrappedRunLines(bool dark)
    {
        BuildToolWindow build = new();
        ProgramConsole run = new();
        StackPanel panes = new();
        panes.Children.Add(build);
        run.Height = 220;
        panes.Children.Add(run);
        Window window = new() { Content = panes, Width = 440, Height = 360,
            RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light };
        await using TerminalSession session = new();
        try
        {
            build.Append("\x1b[31mMain.java:42: error: cannot find symbol\x1b[0m\n[WARNING] unchecked conversion");
            window.Show();
            run.View.Session = session;
            window.UpdateLayout();
            session.Say("Exception in thread \"main\" " +
                "java.lang.IllegalStateException: could not find the requested route" + "\r\n" +
                "warning: deprecated\r\nProcess finished with exit code 1\r\nProcess finished with exit code 0");

            string[] keys = [TokenKeys.Syntax_BuildError, TokenKeys.Syntax_BuildWarning];
            var rows = build.GetVisualDescendants().OfType<ListBox>().Single().GetVisualDescendants().OfType<TextBlock>().ToArray();
            Assert.Equal(2, rows.Length);
            for (int i = 0; i < rows.Length; i++)
            {
                Assert.Equal(build.Output[i], rows[i].Text);
                Assert.DoesNotContain('\x1b', build.Output[i]);
                Assert.Same(Tokens.Find(build, keys[i]), rows[i].Foreground);
            }
            using var frame = window.CaptureRenderedFrame();
            Assert.NotNull(frame);
            using MemoryStream png = new();
            frame.Save(png, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
            if (Environment.GetEnvironmentVariable("WAYFARER_TEST_OUTPUT") is { } folder)
            {
                Directory.CreateDirectory(folder);
                File.WriteAllBytes(Path.Combine(folder, dark ? "output-dark.png" : "output-light.png"), png.ToArray());
            }
            using SKBitmap pixels = SKBitmap.Decode(png.ToArray());
            void CheckRunInk(int line, string key)
            {
                Point middle = run.View.TranslatePoint(run.View.PointOf(line, 0), window)!.Value;
                Color ink = Assert.IsAssignableFrom<ISolidColorBrush>(Tokens.Find(run.View, key)).Color;
                SKColor expected = new(ink.R, ink.G, ink.B);
                Assert.Contains(expected, Enumerable.Range((int)middle.Y - 6, 13)
                    .SelectMany(y => Enumerable.Range((int)middle.X, 160).Select(x => pixels.GetPixel(x, y))));
            }
            CheckRunInk(0, keys[0]);
            CheckRunInk(1, keys[0]);
            CheckRunInk(2, keys[1]);
            CheckRunInk(3, keys[0]);
            CheckRunInk(4, TokenKeys.Terminal_Foreground);
        }
        finally
        {
            window.Close();
        }
    }
}
