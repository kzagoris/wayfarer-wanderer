using System.Diagnostics;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Xunit.v3;

[assembly: WayfarerWanderer.Tests.WindowsCloseWithTheirTest]

namespace WayfarerWanderer.Tests;

/// <summary>Every window a test opened is closed, and its close finished, before the test ends; then the frames it left asked
/// for are rendered. Avalonia's headless session gives each test its own application and font manager and disposes that font
/// manager as the test ends, yet a window outlives it: an <see cref="WayfarerWanderer.App.EditorWindow"/> with a folder open
/// puts its close off until the folder's session has stopped (<c>CloseSession</c>), so a test's <c>window.Close()</c> left it
/// open, and its late close and output laid its editors out during a later test, shaping their rows with the typefaces the
/// earlier test's font manager let go of. Likewise an editor's frame asked for in a test's last moments ran after the font
/// manager was disposed, as the session runs what is still queued only after disposing it. From Avalonia 12.2.0 a disposed
/// typeface frees its HarfBuzz font too, and either killed the test host with an access violation in hb_shape_full, in
/// about half of full runs.</summary>
public sealed class WindowsCloseWithTheirTestAttribute : BeforeAfterTestAttribute
{
    /// <summary>How long a test's windows may take to close: a folder's session stops its build tool and language servers.</summary>
    private static readonly TimeSpan Longest = TimeSpan.FromSeconds(60);

    /// <summary>Frames rendered at most: one may ask for the next (an editor's rows wrapped anew), never on and on.</summary>
    private const int Frames = 4;

    private static readonly Lock Watching = new();
    private static readonly HashSet<Window> Open = [];
    private static bool watched;

    public override void Before(MethodInfo methodUnderTest, IXunitTest test)
    {
        lock (Watching)
        {
            if (watched)
            {
                return;
            }
            watched = true;
            Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) => Open.Add(window));
            Window.WindowClosedEvent.AddClassHandler<Window>((window, _) => Open.Remove(window));
        }
    }

    public override void After(MethodInfo methodUnderTest, IXunitTest test)
    {
        if (Application.Current is null || !Dispatcher.UIThread.CheckAccess())
        {
            return;
        }
        // A close already under way goes on; a window the test left open starts closing.
        foreach (Window window in Open.ToList())
        {
            window.Close();
        }
        if (Open.Count > 0)
        {
            Stopwatch waited = Stopwatch.StartNew();
            DispatcherFrame frame = new();
            DispatcherTimer polling = new(TimeSpan.FromMilliseconds(20), DispatcherPriority.Background, (_, _) =>
            {
                if (Open.Count == 0 || waited.Elapsed > Longest)
                {
                    frame.Continue = false;
                }
            });
            polling.Start();
            Dispatcher.UIThread.PushFrame(frame);
            polling.Stop();
        }
        if (Open.Count > 0)
        {
            string left = string.Join(", ", Open.Select(window => $"'{window.Title}'"));
            Open.Clear();
            throw new InvalidOperationException($"The test's windows never finished closing within {Longest.TotalSeconds:0} s: {left}.");
        }
        Dispatcher.UIThread.RunJobs();
        for (int i = 0; i < Frames; i++)
        {
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
        }
    }
}
