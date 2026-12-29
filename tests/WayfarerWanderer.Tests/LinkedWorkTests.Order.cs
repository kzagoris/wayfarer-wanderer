using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Passenger.Core;
using WayfarerWanderer.App;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>What comes first where a Stop, a close, a lost link or lost trust meets work that waits, asks or is about to start.</summary>
public sealed partial class LinkedWorkTests
{
    /// <summary>Stop ends the import that a build waits for, and is held before it ends the build: the build begins no import of its own in between, with links or without.</summary>
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ABuildThatWaitedForAStoppedImportBeginsNoOther(bool linked)
    {
        await OpenAsync(true, linked ? ["server"] : []);
        // Opened again, so that the folder has no model of its own yet.
        await Session.DisposeAsync();
        answers.Asked.Clear();
        answers.Keep(root);
        keptIn = "again";
        TaskCompletionSource<CancellationToken> evaluating = new(TaskCreationOptions.RunContinuationsAsynchronously);
        answers.WhenHeld = token => evaluating.TrySetResult(token);
        Task opening = OpenAsync();
        TimeSpan limit = TimeSpan.FromSeconds(30) * TestRun.TimeScale;
        CancellationToken import = await evaluating.Task.WaitAsync(limit, Cancel);
        Task<ProcessResult> asked = Session.BuildAsync(".", cancellationToken: Cancel);
        // CancelAsync can finish inline, leaving no continuation to hold. Keep its callback until Stop has suspended.
        using ManualResetEventSlim release = new();
        using CancellationTokenRegistration registration = import.Register(() => release.Wait(limit, Cancel));
        HeldContext held = new();
        Task<bool> stop = held.Begin(async () => { await Session.CancelAsync(); return true; });
        release.Set();
        try
        {
            await Wait.UntilAsync(() => held.Count > 0, "the import to be ended");
            await Wait.UntilAsync(() => asked.IsCompleted || answers.Asked.Count(folder => PathNames.Same(folder, root)) > 1, "the build to end or to import");
            Assert.False(stop.IsCompleted);
            Assert.Single(answers.Asked, folder => PathNames.Same(folder, root));
        }
        finally
        {
            await Wait.UntilAsync(() => { held.GoOn(); return stop.IsCompleted; });
        }
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => asked);
        await opening;
        Assert.Single(answers.Asked, folder => PathNames.Same(folder, root));
        Assert.Empty(runs.Starts);
    }

    /// <summary>A linked build's tool, held where it is about to start: not started where its wrapper leads to another file by then, or its build is read with another JDK.</summary>
    [AvaloniaTheory]
    [InlineData("nothing", true)]
    [InlineData("read again", true)]
    [InlineData("wrapper", false)]
    [InlineData("JDK", false)]
    public async Task ALinksBuildStartsByTheWrapperAndJdkItWasMadeOf(string what, bool starts)
    {
        answers.ImportJdk = Path.Combine(state, "jdk-one");
        await OpenAsync(true, "desktop");
        TaskCompletionSource held = new(TaskCreationOptions.RunContinuationsAsynchronously), let = new(TaskCreationOptions.RunContinuationsAsynchronously);
        runs.Held = _ =>
        {
            held.TrySetResult();
            return let.Task;
        };
        Task<ProcessResult> asked = Session.BuildAsync(".", cancellationToken: Cancel, owner: Owner("desktop"));
        await held.Task.WaitAsync(TimeSpan.FromSeconds(20) * TestRun.TimeScale, Cancel);
        try
        {
            if (what == "wrapper")
            {
                string wrapper = Path.Combine(In("desktop"), OperatingSystem.IsWindows() ? "gradlew.bat" : "gradlew"), other = Path.Combine(state, "other.bat");
                File.WriteAllText(other, "");
                TestFolders.MakeExecutable(other);
                File.Delete(wrapper);
                try { File.CreateSymbolicLink(wrapper, other); }
                catch (IOException) { Assert.Skip("This system lets no one without the right make a link."); }
            }
            else if (what != "nothing")
            {
                if (what == "JDK") answers.ImportJdk = Path.Combine(state, "jdk-two");
                answers.Tasks[In("desktop")] = "again";
                WorkspaceSnapshot old = Slice("desktop")!.Snapshot!;
                await Session.Linked.ReloadAsync(Owner("desktop"), Cancel);
                await Wait.UntilAsync(() => Slice("desktop")?.Snapshot is { } now && !ReferenceEquals(now, old));
            }
        }
        finally
        {
            let.SetResult();
        }
        ProcessResult result = await asked.WaitAsync(TimeSpan.FromSeconds(20) * TestRun.TimeScale, Cancel);
        Assert.Equal((starts ? 0 : 1, starts ? 1 : 0), (result.ExitCode, runs.Starts.Count));
        if (!starts) Assert.Contains(what == "wrapper" ? "leads to another file now" : "with another JDK now", Assert.Single(result.Output).Line, StringComparison.Ordinal);
    }

    /// <summary>Asking a linked build for its tasks starts its wrapper, so it ends with the link or its trust; and it is not what the console shows.</summary>
    [AvaloniaTheory]
    [InlineData("nothing")]
    [InlineData("unlinked")]
    [InlineData("link")]
    [InlineData("folder")]
    public async Task AskingForTasksEndsWithItsBuild(string what)
    {
        await OpenAsync(true, "desktop", "server");
        Assert.Equal(0, (await Session.BuildAsync("core", cancellationToken: Cancel, owner: Owner("server"))).ExitCode);
        JvmOwnerKey shows = Session.WorkedOn!;
        TaskCompletionSource<CancellationToken> asks = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource let = new(TaskCreationOptions.RunContinuationsAsynchronously);
        runs.Answer = async (_, cancel) =>
        {
            asks.TrySetResult(cancel);
            await let.Task.WaitAsync(cancel);
            return new ProcessResult(0, [], TimeSpan.Zero);
        };
        Task<IReadOnlyList<string>> found = Session.DiscoverGradleTasksAsync(Cancel, Owner("desktop"));
        CancellationToken token = await asks.Task.WaitAsync(TimeSpan.FromSeconds(20) * TestRun.TimeScale, Cancel);
        Assert.True(SelectionOwners.Same(shows, Session.WorkedOn));
        await HappensAsync(what, "desktop");
        if (what == "nothing")
        {
            Assert.False(token.IsCancellationRequested);
            let.SetResult();
            Assert.Empty(await found);
            return;
        }
        try
        {
            Exception? ended = await Record.ExceptionAsync(() => found.WaitAsync(TimeSpan.FromSeconds(10) * TestRun.TimeScale, Cancel));
            Assert.IsType(what == "unlinked" ? typeof(TargetChangedException) : typeof(UntrustedFolderException), ended);
        }
        finally
        {
            let.TrySetResult();
        }
        Assert.False(Session.IsRunning);
    }

    /// <summary>Another build chosen in the dialog of a Gradle run: the wrapper asked before is ended, and not only its answer passed over.</summary>
    [AvaloniaFact]
    public async Task AnotherBuildChosenEndsTheAskingOfTheOneBefore()
    {
        await OpenAsync(true, "desktop");
        System.Collections.Concurrent.ConcurrentDictionary<string, CancellationToken> asked = new(PathNames.Comparer);
        runs.Answer = async (start, cancel) =>
        {
            asked[start.WorkingDirectory] = cancel;
            await new TaskCompletionSource().Task.WaitAsync(cancel);
            return new ProcessResult(0, [], TimeSpan.Zero);
        };
        using CancellationTokenSource closed = new();
        GradleRunDialog dialog = new(Session, Session.Linked.Builds, null, closed.Token);
        dialog.Show();
        try
        {
            await Wait.UntilAsync(() => asked.ContainsKey(root), "the opened folder's build to be asked");
            ComboBox choice = Assert.Single(dialog.GetVisualDescendants().OfType<ComboBox>());
            choice.SelectedIndex = 1;
            await Wait.UntilAsync(() => asked.ContainsKey(In("desktop")), "desktop to be asked");
            await Wait.UntilAsync(() => asked[root].IsCancellationRequested, "the asking before to be ended");
            Assert.False(asked[In("desktop")].IsCancellationRequested);
        }
        finally
        {
            closed.Cancel();
            dialog.Close();
        }
    }

    /// <summary>What it is given to go on with it keeps, until it is told to let it go on.</summary>
    private sealed class HeldContext : SynchronizationContext
    {
        private readonly System.Collections.Concurrent.ConcurrentQueue<(SendOrPostCallback Go, object? With)> kept = [];

        public int Count => kept.Count;

        public override void Post(SendOrPostCallback d, object? state) => kept.Enqueue((d, state));

        public Task<T> Begin<T>(Func<Task<T>> work)
        {
            SynchronizationContext? before = Current;
            SetSynchronizationContext(this);
            try { return work(); }
            finally { SetSynchronizationContext(before); }
        }

        public void GoOn()
        {
            SynchronizationContext? before = Current;
            SetSynchronizationContext(this);
            try { while (kept.TryDequeue(out (SendOrPostCallback Go, object? With) next)) next.Go(next.With); }
            finally { SetSynchronizationContext(before); }
        }
    }

    /// <summary>Work that waits for its build's import, and has not come so far as to know the build, as the folder closes: the close waits for its end, and says so where that does not come in time.</summary>
    [AvaloniaTheory]
    [InlineData(false, true)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public async Task ACloseWaitsForWorkThatHasNotFoundItsBuildYet(bool discovers, bool ends)
    {
        await OpenAsync(true, "desktop");
        answers.Keep(In("desktop"));
        Task reload = Session.Linked.ReloadAsync(Owner("desktop"), Cancel);
        await Wait.UntilAsync(() => answers.Asked.Count(folder => PathNames.Same(folder, In("desktop"))) == 2);
        // It waits for the shell's environment first: with that there, it comes to the import at once.
        await ShellReady.Landed.WaitAsync(Cancel);
        HeldContext held = new();
        JvmOwnerKey owner = Owner("desktop");
        Task asked = discovers ? held.Begin(() => Session.DiscoverGradleTasksAsync(Cancel, owner)) : held.Begin(() => Session.BuildAsync(".", cancellationToken: Cancel, owner: owner));
        Assert.False(asked.IsCompleted);
        Assert.Equal(0, held.Count);
        if (!ends) Session.ClosesInHaste();
        Task closing = Session.DisposeAsync().AsTask();
        await Wait.UntilAsync(() => held.Count > 0 || closing.IsCompleted, "the work to hear of the close");
        if (ends)
        {
            Assert.False(closing.IsCompleted);
            while (!asked.IsCompleted) { held.GoOn(); await Task.Yield(); }
        }
        await closing.WaitAsync(TimeSpan.FromSeconds(30) * TestRun.TimeScale, Cancel);
        Assert.Equal(ends, asked.IsCompleted);
        await Wait.UntilAsync(() => Said("did not stop in time") == (ends ? 0 : 1), "the close to say what did not end");
        held.GoOn();
        await Wait.UntilAsync(() => { held.GoOn(); return asked.IsCompleted; });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => asked);
        await Record.ExceptionAsync(() => reload);
        Assert.Empty(runs.Starts);
    }

    /// <summary>The close has ended the import that a build or a listing of tasks waits for, and has not come to the work itself: that hears of the close, and not of a build that failed.</summary>
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WorkWhoseImportTheCloseEndedIsCancelledAndHasNotFailed(bool discovers)
    {
        await OpenAsync(true, "desktop");
        answers.Keep(In("desktop"));
        Task reload = Session.Linked.ReloadAsync(Owner("desktop"), Cancel);
        await Wait.UntilAsync(() => answers.Asked.Count(folder => PathNames.Same(folder, In("desktop"))) == 2);
        await ShellReady.Landed.WaitAsync(Cancel);
        HeldContext held = new(), closes = new();
        JvmOwnerKey owner = Owner("desktop");
        Task asked = discovers ? held.Begin(() => Session.DiscoverGradleTasksAsync(Cancel, owner)) : held.Begin(() => Session.BuildAsync(".", cancellationToken: Cancel, owner: owner));
        Assert.False(asked.IsCompleted);
        Assert.Equal(0, held.Count);
        Task closing = closes.Begin(async () => { await Session.DisposeAsync(); return true; });
        try
        {
            // The close goes no further than it must for the import to end: what comes after that is kept from it.
            await Wait.UntilAsync(() => { if (held.Count == 0) closes.GoOn(); return held.Count > 0; }, "the import to end by the close");
            await Wait.UntilAsync(() => { held.GoOn(); return asked.IsCompleted; }, "the work to end");
            Assert.False(closing.IsCompleted);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => asked);
            Assert.Equal(0, Said("Build failed"));
        }
        finally
        {
            await Wait.UntilAsync(() => { closes.GoOn(); held.GoOn(); return closing.IsCompleted; }, "the close");
        }
        await closing;
        await Record.ExceptionAsync(() => reload);
        Assert.Empty(runs.Starts);
    }

    /// <summary>What a window does as it is told of lost trust may itself change trust, or wait for who does: no lock of the work is held meanwhile.</summary>
    [AvaloniaFact]
    public async Task ItsWindowIsToldWithNoLockHeld()
    {
        await OpenAsync(true, "desktop");
        TaskCompletionSource runsNow = new(TaskCreationOptions.RunContinuationsAsynchronously);
        runs.Answer = async (_, cancel) =>
        {
            runsNow.TrySetResult();
            await new TaskCompletionSource().Task.WaitAsync(cancel);
            return new ProcessResult(0, [], TimeSpan.Zero);
        };
        Task asked = AskAsync(Kind.Task, Owner("desktop"));
        await runsNow.Task.WaitAsync(TimeSpan.FromSeconds(20) * TestRun.TimeScale, Cancel);
        bool? wasFree = null;
        buildWindow.Output.CollectionChanged += (_, _) =>
        {
            if (wasFree is not null || Said("What ran of it was stopped.") == 0) return;
            Thread other = new(() => WorkspaceTrust.Ask(root).Dispose()) { IsBackground = true };
            other.Start();
            wasFree = other.Join(TimeSpan.FromSeconds(5));
        };
        await HappensAsync("link", "desktop");
        await Assert.ThrowsAnyAsync<Exception>(() => asked.WaitAsync(TimeSpan.FromSeconds(20) * TestRun.TimeScale, Cancel));
        await Wait.UntilAsync(() => wasFree is not null);
        Assert.True(wasFree);
        Assert.Equal(1, Said("What ran of it was stopped."));
    }
}
