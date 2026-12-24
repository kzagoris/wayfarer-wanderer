using System.Diagnostics;
using System.Runtime.CompilerServices;
using Avalonia.Threading;
using WayfarerWanderer.App;

namespace WayfarerWanderer.Tests;

/// <summary>The one place a test lets time pass (Task.Delay and Thread.Sleep are banned elsewhere, BannedSymbols.txt): a wait
/// for what the test checks, which fails naming it once its limit is out, and time a test needs to pass, with why. On the UI
/// thread the window's work runs meanwhile.</summary>
internal static class Wait
{
    private static readonly TimeSpan Often = TimeSpan.FromMilliseconds(10);

    /// <summary>How long a wait lasts unless it says: long enough that only what never comes reaches it.</summary>
    private static readonly TimeSpan Usual = TimeSpan.FromSeconds(30);

    /// <summary>Waits until <paramref name="done"/> holds, and fails where it does not within the limit
    /// (<see cref="TestRun.TimeScale"/> times as long), saying what was waited for (the condition as written, unless
    /// <paramref name="what"/> says it) and how things stood (<paramref name="now"/>). <paramref name="each"/> runs before every
    /// further look: a window's layout.</summary>
    public static async Task UntilAsync(Func<bool> done, string? what = null, Func<string>? now = null, TimeSpan? limit = null, Action? each = null,
        CancellationToken? cancel = null, [CallerArgumentExpression(nameof(done))] string condition = "")
    {
        TimeSpan most = (limit ?? Usual) * TestRun.TimeScale;
        using CancellationTokenSource either = CancellationTokenSource.CreateLinkedTokenSource(cancel ?? CancellationToken.None, TestContext.Current.CancellationToken);
        long began = Stopwatch.GetTimestamp();
        while (!done())
        {
            if (Stopwatch.GetElapsedTime(began) > most)
            {
                Assert.Fail($"Waited {most.TotalSeconds:0} s for {what ?? condition}{(now is null ? string.Empty : $": {now()}")}");
            }
#pragma warning disable RS0030 // The one wait between looks at a condition.
            await Task.Delay(Often, either.Token);
#pragma warning restore RS0030
            RunWindowWork();
            each?.Invoke();
        }
    }

    /// <summary>Wait for a task with the same scaled deadline and UI pumping as a condition.
    /// Propagate the task's own failure so callers can assert cancellation and domain errors.</summary>
    public static async Task ForTaskAsync(Task task, TimeSpan limit, [CallerArgumentExpression(nameof(task))] string what = "")
    {
        await UntilAsync(() => task.IsCompleted, what, limit: limit);
        await task;
    }

    public static async Task<T> ForTaskAsync<T>(Task<T> task, TimeSpan limit, [CallerArgumentExpression(nameof(task))] string what = "")
    {
        await ForTaskAsync((Task)task, limit, what);
        return await task;
    }

    /// <summary>Fails at once where the folder a window opened was not imported, saying why: no language server will answer for
    /// it, and a test that then asks one would wait its minutes out. Opening a folder waits for its import.</summary>
    public static void Imported(EditorWindow window) =>
        Assert.True(window.Session?.Snapshot is not null,
            $"The folder was not imported: {window.ImportBannerTitle.Text} / {window.ImportBannerText.Text}\n{string.Join("\n", window.BuildTool.Output)}");

    /// <summary>What a file the IDE writes holds now, for a condition of <see cref="UntilAsync"/>: null while it is not there or
    /// cannot be read. The file is opened sharing everything. <see cref="File.ReadAllText(string)"/> shares neither writing nor
    /// deletion, so on Windows it fails while the file is written, and a look that comes first has the IDE's own save
    /// refused, which then writes the file in place.</summary>
    public static string? TextOf(string path)
    {
        try
        {
            using StreamReader reader = new(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
            return reader.ReadToEnd();
        }
        catch (Exception unread) when (unread is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Time that must pass for what the test checks over it (that nothing happens), never for something to happen.</summary>
    public static async Task ForAsync(TimeSpan time, string why, CancellationToken? cancel = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(why);
        using CancellationTokenSource either = CancellationTokenSource.CreateLinkedTokenSource(cancel ?? CancellationToken.None, TestContext.Current.CancellationToken);
#pragma warning disable RS0030 // Time a test needs to pass, said why.
        await Task.Delay(time, either.Token);
#pragma warning restore RS0030
    }

    /// <summary>A short rest between tries on a thread that can await nothing.</summary>
    internal static void Pause()
    {
#pragma warning disable RS0030 // The one wait between tries.
        Thread.Sleep(50);
#pragma warning restore RS0030
    }

    private static void RunWindowWork()
    {
        // A plain test's thread has no window's work to run, and asking for its dispatcher would make it one.
        if (SynchronizationContext.Current is AvaloniaSynchronizationContext)
        {
            Dispatcher.UIThread.RunJobs();
        }
    }
}
