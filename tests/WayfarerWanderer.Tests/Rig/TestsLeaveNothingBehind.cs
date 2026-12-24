using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Passenger.Core;
using WayfarerWanderer.App.Shell;
using Xunit.v3;

[assembly: WayfarerWanderer.Tests.TestsLeaveNothingBehind]

namespace WayfarerWanderer.Tests;

/// <summary>What every test leaves is put away before the next begins, in turn: a window test's windows close, the work they
/// started lands, the frames they asked for are drawn, the errors the IDE caught fail the test, and the folders the test made
/// go (<see cref="TestFolders"/>).
/// <para>Avalonia's headless session gives each test its own application, dispatcher and font manager, and disposes them as the
/// test ends, yet what a test left outlives them. A window with a folder open puts its close off until the folder's session has
/// stopped, and its late layout shaped text with typefaces already disposed, which killed the test host in hb_shape_full. Work
/// whose continuation was to run on the gone dispatcher never ends: where the IDE keeps such work for the process (the look at
/// the kept themes, <see cref="ThemeListing.LookKeptAsync"/>), a later test waited on it forever.</para></summary>
[AttributeUsage(AttributeTargets.Assembly)]
public sealed class TestsLeaveNothingBehindAttribute : BeforeAfterTestAttribute
{
    /// <summary>How long a test's windows may take to close: a folder's session stops its build tool and language servers.</summary>
    private static readonly TimeSpan LongestClose = TimeSpan.FromSeconds(60);

    /// <summary>How long the work the windows started may take to land.</summary>
    private static readonly TimeSpan LongestWork = TimeSpan.FromSeconds(10);

    /// <summary>Frames rendered at most: one may ask for the next (an editor's rows wrapped anew), never on and on.</summary>
    private const int Frames = 4;

    private static readonly HashSet<Window> Open = [];
    private static bool watched;

    /// <summary>The tests running that have no window, by their ids. They run beside the window test, and the background work
    /// counted is the process's: work of theirs would be waited for as that test's own, and fail it where theirs goes on for
    /// longer than <see cref="LongestWork"/>, as a test that runs one git after another on a busy machine does.</summary>
    private static readonly ConcurrentDictionary<string, bool> Windowless = new(StringComparer.Ordinal);

    static TestsLeaveNothingBehindAttribute() =>
        BackgroundWork.Waited = () => TestContext.Current.Test?.UniqueID is not { } test || !Windowless.ContainsKey(test);

    public override void Before(MethodInfo methodUnderTest, IXunitTest test)
    {
        TestFolders.Begin(test.UniqueID);
        if (IsWindowTest(methodUnderTest))
        {
            UiThread.Own();
            WatchWindows();
            // Work posted late to an earlier test's dispatcher, which never runs it, is not this test's to wait for.
            BackgroundWork.Forget();
            IdeErrors.Clear();
        }
        else
        {
            Windowless[test.UniqueID] = true;
        }
    }

    public override void After(MethodInfo methodUnderTest, IXunitTest test)
    {
        List<string> wrong = [];
        Windowless.TryRemove(test.UniqueID, out _);
        if (IsWindowTest(methodUnderTest))
        {
            if (!CloseWindows(out string? left))
            {
                wrong.Add(left!);
            }
            wrong.AddRange(UnexpectedErrors(methodUnderTest));
        }
        try
        {
            TestFolders.End(test.UniqueID);
        }
        catch (IOException held)
        {
            wrong.Add(held.Message);
        }
        if (wrong.Count > 0)
        {
            throw new InvalidOperationException(string.Join("\n\n", wrong));
        }
    }

    /// <summary>Follows the windows opened from now on, once. On the UI thread alone: from a test with no window, whose thread is
    /// another, it made Avalonia's window type as the first window test's application made its own, and the registry of
    /// events, which takes one thread, was corrupted for every test after.</summary>
    private static void WatchWindows()
    {
        if (!watched)
        {
            watched = true;
            Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) => Open.Add(window));
            Window.WindowClosedEvent.AddClassHandler<Window>((window, _) => Open.Remove(window));
        }
    }

    private static bool IsWindowTest(MethodInfo method) =>
        method.GetCustomAttribute<AvaloniaFactAttribute>() is not null || method.GetCustomAttribute<AvaloniaTheoryAttribute>() is not null;

    private static bool CloseWindows(out string? left)
    {
        List<string> still = [];
        // A close already under way goes on; a window the test left open starts closing.
        foreach (Window window in Open.ToList())
        {
            if (window is WayfarerWanderer.App.EditorWindow ide)
            {
                // Its test's answer about unsaved files may be Cancel, which would keep it open.
                ide.UnsavedChangesPromptRunner = null;
            }
            window.Close();
        }
        if (!Pumped(() => Open.Count == 0, LongestClose))
        {
            still.Add($"The test's windows never finished closing within {LongestClose.TotalSeconds:0} s: {string.Join(", ", Open.Select(window => $"'{window.Title}'"))}.");
            Open.Clear();
        }
        if (!Pumped(() => BackgroundWork.Pending == 0, LongestWork))
        {
            still.Add($"The IDE's background work never landed within {LongestWork.TotalSeconds:0} s of the test's end: {string.Join(", ", BackgroundWork.Held().Select(held => held.What))}.");
            // Let go of, so only this test says so.
            BackgroundWork.Forget();
        }
        Dispatcher.UIThread.RunJobs();
        for (int i = 0; i < Frames; i++)
        {
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
        }
        left = still.Count == 0 ? null : string.Join("\n\n", still);
        return left is null;
    }

    /// <summary>Runs the window's work until a condition holds; whether it did within the limit.</summary>
    private static bool Pumped(Func<bool> done, TimeSpan limit)
    {
        if (done())
        {
            return true;
        }
        limit *= TestRun.CleanupScale;
        Stopwatch waited = Stopwatch.StartNew();
        DispatcherFrame frame = new();
        DispatcherTimer polling = new(TimeSpan.FromMilliseconds(20), DispatcherPriority.Background, (_, _) =>
        {
            if (done() || waited.Elapsed > limit)
            {
                frame.Continue = false;
            }
        });
        polling.Start();
        Dispatcher.UIThread.PushFrame(frame);
        polling.Stop();
        return done();
    }

    private static IEnumerable<string> UnexpectedErrors(MethodInfo method)
    {
        string[] expected = [.. method.GetCustomAttributes<ExpectsIdeErrorAttribute>().Select(e => e.Words)];
        IReadOnlyList<IdeError> caught = IdeErrors.Errors;
        IdeErrors.Clear();
        return caught.Where(error => !expected.Any(words => error.Details.Contains(words, StringComparison.Ordinal)))
            .Select(error => $"The IDE caught an error during the test{(error.Count > 1 ? $", {error.Count} times" : "")}: {error.Details}");
    }
}
