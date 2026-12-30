using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Passenger.Core;

namespace WayfarerWanderer.Jvm;

/// <summary>The JVM project host could not answer: it would not start (no host staged, no JVM new enough), it ended or
/// stopped answering while a request waited, or the request failed in it. The one failure a caller catches.</summary>
public sealed class ProjectHostFailed(string reason, Exception? inner = null, bool hostEnded = false, JdkRequirement? missingJdk = null, bool trustEnded = false) : Exception(Secrets.WithoutUsers(reason), inner)
{
    /// <summary>What a person is told and the log keeps, so an address a build tool quotes has no user in it (<see cref="Secrets"/>).</summary>
    public string Reason => Message;

    /// <summary>The host's process ended under the request (it crashed, was killed, or stopped answering): a host
    /// started anew may answer it.</summary>
    public bool HostEnded { get; } = hostEnded;

    /// <summary>The host was ended because a folder it served, not always the one asked about, is trusted no more
    /// (<see cref="ProjectHosts.EndServingAsync"/>): who asked about a trusted one may ask again.</summary>
    internal bool TrustEnded { get; } = trustEnded;

    /// <summary>The JDK the whole import waits for, where none here meets it: Gradle's own, as the project asks for it.</summary>
    public JdkRequirement? MissingJdk { get; } = missingJdk;
}

/// <summary>A JVM project host ended for the memory it held: the folders it served and what it held.</summary>
public sealed record HostHeldTooMuch(IReadOnlyList<string> Folders, HelperOverMemory Over);

/// <summary>How a host is started and watched. The defaults are the product's; tests shorten them.</summary>
public sealed record ProjectHostOptions
{
    public static ProjectHostOptions Default { get; } = new();

    /// <summary>How long the host has to write its first line.</summary>
    public TimeSpan StartLimit { get; init; } = TimeSpan.FromMinutes(1);

    /// <summary>The most the host's process may hold before it is ended; null for <see cref="HelperWatchdog.Bound"/>.</summary>
    public Func<long>? MemoryBound { get; init; }

    /// <summary>How often a host with a request waiting is pinged.</summary>
    public TimeSpan PingInterval { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>How many pings in a row may go unanswered before the host is taken to have hung and is ended.</summary>
    public int MissedPings { get; init; } = 3;

    /// <summary>How long the builds of a host that is stopped have to end, the asking included, before what it started is ended with it. Gradle ends its
    /// daemon itself where a build has not stopped after ten seconds.</summary>
    public TimeSpan StopLimit { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>The longest answer read, in characters; a longer one ends the request it is for.</summary>
    public int LongestAnswer { get; init; } = HostProtocol.LongestAnswer;

    /// <summary>Environment variables given to the host beyond the app's.</summary>
    public IReadOnlyDictionary<string, string> Environment { get; init; } = new Dictionary<string, string>();
}

/// <summary>
/// One JVM project host (<c>jvm-host/host.jar</c>): build evaluation in a JVM process of its own, as Passenger's
/// project host is MSBuild's. Requests go out as lines of JSON and their answers, partial ones first, come back on the
/// reader's thread. While any request waits, the host is pinged; one that stops answering is ended, and every request
/// waiting fails as at its own end. Ending the host ends that process alone, never the Gradle daemon it talked to, but where
/// a build whose trust was taken back does not stop (<see cref="StopAsync"/>).
/// </summary>
public sealed class JvmProjectHost : IAsyncDisposable
{
    /// <summary>A line of the host's standard error, for the IDE's log.</summary>
    public static event Action<int, string>? ErrorLine;

    private readonly Process process;
    private readonly StreamWriter input;
    private readonly ProjectHostOptions options;
    private readonly ConcurrentDictionary<int, Pending> pending = new();
    /// <summary>The requests cancelled that the host has not answered yet: it may still work at them, though nobody waits.</summary>
    private readonly ConcurrentDictionary<int, TaskCompletionSource> outlasting = new();
    private readonly object writeGate = new();
    private readonly CancellationTokenSource watching = new();
    private readonly Queue<string> recentErrors = new();
    private int nextId;
    private long lastHeard;
    private volatile bool gone;
    private string? crashed;

    /// <summary>Done once all the host printed as errors is read.</summary>
    private Task errorsRead = Task.CompletedTask;
    private string? endedBecause;
    private volatile bool trustEnded;
    /// <summary>Whether it is asked nothing more, and ends once it has answered (<see cref="StopAsync"/>).</summary>
    private volatile bool stopping;

    /// <summary>Whether it is being stopped, or was.</summary>
    internal bool IsStopping => stopping;

    private IDisposable? memory;

    private JvmProjectHost(Process process, ProjectHostOptions options, HostReady ready, ToolingJvm jvm)
    {
        this.process = process;
        this.options = options;
        input = new StreamWriter(ChildProcesses.Input(process).BaseStream, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
        Ready = ready;
        Jvm = jvm;
        ProcessId = process.Id;
        lastHeard = Stopwatch.GetTimestamp();
    }

    public int ProcessId { get; }

    public HostReady Ready { get; }

    public ToolingJvm Jvm { get; }

    public bool HasExited => gone || HasEnded(process);

    /// <summary>The folders this host serves (<see cref="ProjectHosts"/>).</summary>
    internal HashSet<string> Served { get; } = new(PathNames.Comparer);

    /// <summary>Whether it has ever served a build linked in a folder, or a folder with one linked in it. What it prints is told by it, on another thread.</summary>
    private volatile bool servesLinks;

    internal void NoteLinks(bool serves) => servesLinks |= serves;

    /// <summary>Whether it works for one evaluation and is given to nobody else (<see cref="ProjectHosts.ForAsync(string, bool, CancellationToken)"/>), read and changed under the hosts' gate.</summary>
    internal bool IsAlone { get; set; }

    /// <summary>For tests: run once a request may be sent and is not yet.</summary>
    internal Action? Starting { get; set; }

    /// <summary>The folders this host serves now.</summary>
    public IReadOnlyList<string> ServedFolders => [.. Served];

    /// <summary>The staged host's jar: beside the app (<c>jvm-host/host.jar</c>), else where <c>WAYFARER_JVM_HOST</c>
    /// says, else under a repository's <c>artifacts/jvm-host</c> above the app; null when none is found.</summary>
    public static string? Locate()
    {
        string beside = Path.Combine(AppContext.BaseDirectory, "jvm-host", "host.jar");
        if (File.Exists(beside))
        {
            return beside;
        }
        if (System.Environment.GetEnvironmentVariable("WAYFARER_JVM_HOST") is { Length: > 0 } named)
        {
            string jar = Directory.Exists(named) ? Path.Combine(named, "host.jar") : named;
            if (File.Exists(jar))
            {
                return jar;
            }
        }
        // A development build run from the repository: only the repository's own stage, found by its solution file,
        // never a jar some other folder above the app holds.
        for (DirectoryInfo? folder = new(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            if (File.Exists(Path.Combine(folder.FullName, "WayfarerWanderer.slnx")))
            {
                string staged = Path.Combine(folder.FullName, "artifacts", "jvm-host", "host.jar");
                return File.Exists(staged) ? staged : null;
            }
        }
        return null;
    }

    /// <summary>Starts a host on <paramref name="jvm"/> and waits for its first line; a <see cref="ProjectHostFailed"/>
    /// when it cannot start or says why it will not.</summary>
    public static async Task<JvmProjectHost> StartAsync(ToolingJvm jvm, ProjectHostOptions? options = null, CancellationToken cancel = default)
    {
        ArgumentNullException.ThrowIfNull(jvm);
        options ??= ProjectHostOptions.Default;
        string jar = Locate() ?? throw new ProjectHostFailed("The JVM project host is missing from Wayfarer's folder (jvm-host/host.jar).");
        // What it keeps of a build is small (Elasticsearch's leaves about 100 MB live), but with no limit a JVM takes a quarter
        // of the machine before it looks for what is free.
        // Run in the host's own folder, never the workspace's, which may be deleted under it.
        ProcessStartInfo start = ChildProcesses.Command(jvm.Java, [.. HelperFolders.JvmOptions(), "-Xss4m", "-Xmx512m", "-XX:+UseSerialGC", .. JvmLanguageServers.OutOfMemory, "-jar", jar], Path.GetDirectoryName(jar));
        foreach (KeyValuePair<string, string> variable in options.Environment)
        {
            start.Environment[variable.Key] = variable.Value;
        }
        start.RedirectStandardInput = true;
        start.RedirectStandardOutput = true;
        start.RedirectStandardError = true;
        start.StandardOutputEncoding = Encoding.UTF8;
        start.StandardErrorEncoding = Encoding.UTF8;
        Process process;
        try
        {
            process = await ChildProcesses.StartAsync(start).ConfigureAwait(false);
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or IOException or InvalidOperationException)
        {
            throw new ProjectHostFailed($"The JVM project host could not start on {jvm.Home}: {error.Message}", error);
        }
        BoundedLineReader output = new(ChildProcesses.Output(process));
        BoundedLine? first;
        try
        {
            first = await output.ReadAsync(LongestFirst, cancel).AsTask().WaitAsync(options.StartLimit, cancel).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            End(process);
            process.Dispose();
            throw error is TimeoutException ? new ProjectHostFailed($"The JVM project host did not start within {options.StartLimit.TotalSeconds:0} seconds.", error) : error;
        }
        HostReady ready;
        try
        {
            ready = ReadReady((first ?? throw new ProjectHostFailed($"The JVM project host ended as it started ({Exited(process)}).")).Text);
        }
        catch
        {
            End(process);
            process.Dispose();
            throw;
        }
        JvmProjectHost host = new(process, options, ready, jvm);
        host.errorsRead = Task.Run(() => host.ReadErrorsAsync(new BoundedLineReader(ChildProcesses.Errors(process))));
        _ = Task.Run(() => host.ReadAsync(output));
        _ = Task.Run(() => host.WatchAsync(host.watching.Token));
        host.memory = HelperWatchdog.Watch(process, "JVM project host", over =>
        {
            // EndHeldTooMuchAsync ends the host before its first await: observed, and ended, by the time it returns.
            UnawaitedWork.Observe(ProjectHosts.EndHeldTooMuchAsync(host, over));
            return true;
        }, options.MemoryBound);
        return host;
    }

    /// <summary>What the host's first line says of it. The version is read before the rest, which in another may be otherwise.</summary>
    internal static HostReady ReadReady(string line)
    {
        HostReply reply = HostReply.Read(line) ?? throw new ProjectHostFailed("The JVM project host's first line does not read.");
        if (reply.Error is { } error)
        {
            throw new ProjectHostFailed($"The JVM project host would not start: {error}.");
        }
        if (reply.Result is not { ValueKind: JsonValueKind.Object } result || !result.TryGetProperty("protocol", out JsonElement said)
            || said.ValueKind != JsonValueKind.Number || !said.TryGetInt32(out int protocol))
        {
            throw new ProjectHostFailed("The JVM project host did not say which protocol it speaks.");
        }
        if (protocol != HostProtocol.Version)
        {
            throw new ProjectHostFailed($"The JVM project host speaks protocol {protocol}, and Wayfarer speaks {HostProtocol.Version}: they are of different versions. Install Wayfarer again.");
        }
        try
        {
            return result.Deserialize<HostReady>(HostProtocol.Json) is { Java: not null } ready
                ? ready
                : throw new ProjectHostFailed("The JVM project host did not say which JVM it runs on.");
        }
        catch (JsonException unread)
        {
            throw new ProjectHostFailed("The JVM project host's first line does not read.", unread);
        }
    }

    /// <summary>Sends a request and waits for its result, handing each partial answer to <paramref name="partial"/> on the
    /// reader's thread. Cancelling sends the host <c>cancel</c> and ends the wait as cancelled, whether or not the host has ended the
    /// work by then: <paramref name="outlasts"/> is given, before the wait ends, what is done once it has answered or is gone itself.</summary>
    public async Task<JsonElement> RequestAsync(string method, object? parameters, Action<JsonElement>? partial = null, CancellationToken cancel = default, Action<Task>? outlasts = null)
    {
        cancel.ThrowIfCancellationRequested();
        int id = Interlocked.Increment(ref nextId);
        Pending waiting = new(partial);
        pending[id] = waiting;
        if (gone || stopping)
        {
            pending.TryRemove(id, out _);
            throw new ProjectHostFailed(EndedReason(), hostEnded: true, trustEnded: trustEnded);
        }
        try
        {
            Starting?.Invoke();
            Send(new HostRequest(id, method, parameters ?? new { }), starts: true);
        }
        catch
        {
            pending.TryRemove(id, out _);
            // A stop that saw it among those pending waits for it no more.
            waiting.Answer.TrySetCanceled(CancellationToken.None);
            throw;
        }
        await using CancellationTokenRegistration registration = cancel.Register(() =>
        {
            TaskCompletionSource over = new(TaskCreationOptions.RunContinuationsAsynchronously);
            outlasting[id] = over;
            outlasts?.Invoke(over.Task);
            // Not on this thread, which cancels others too: a host that does not read keeps whoever writes to it.
            _ = Task.Run(() => TrySend(new HostRequest(Interlocked.Increment(ref nextId), HostProtocol.Cancel, new HostCancelParams(id))));
            // Answered as this was asked, or by a host that is gone: nothing more comes of it.
            if (!waiting.Answer.TrySetCanceled(cancel) || gone)
            {
                Over(id);
            }
        });
        try
        {
            return await waiting.Answer.Task.ConfigureAwait(false);
        }
        finally
        {
            pending.TryRemove(id, out _);
        }
    }

    /// <summary>The host works at a cancelled request no more.</summary>
    private void Over(int id)
    {
        if (outlasting.TryRemove(id, out TaskCompletionSource? over))
        {
            over.TrySetResult();
        }
    }

    /// <param name="request">The request.</param>
    /// <param name="starts">Whether it has the host begin something: refused once the host is being stopped, and looked at as it is written, so that
    /// what is written before has its cancel after it.</param>
    private void Send(HostRequest request, bool starts = false)
    {
        string line = JsonSerializer.Serialize(request, HostProtocol.Json);
        lock (writeGate)
        {
            if (starts && stopping)
            {
                throw new ProjectHostFailed(EndedReason(), hostEnded: true, trustEnded: trustEnded);
            }
            try
            {
                input.WriteLine(line);
            }
            catch (Exception error) when (error is IOException or ObjectDisposedException or InvalidOperationException)
            {
                throw new ProjectHostFailed(EndedReason(), error, hostEnded: true, trustEnded: trustEnded);
            }
        }
    }

    private void TrySend(HostRequest request)
    {
        try
        {
            Send(request);
        }
        catch (ProjectHostFailed)
        {
            // Gone already: every request waiting fails as at its end.
        }
    }

    /// <summary>The longest first line, and the longest line of the host's log, in characters. A longer one of the log is cut and
    /// what comes after it still read, or the host would wait to write it.</summary>
    private const int LongestFirst = 64 * 1024, LongestLogged = 16 * 1024;

    private async Task ReadAsync(BoundedLineReader output)
    {
        try
        {
            while (await output.ReadAsync(options.LongestAnswer).ConfigureAwait(false) is { } line)
            {
                Volatile.Write(ref lastHeard, Stopwatch.GetTimestamp());
                if (line.Cut || HostReply.Read(line.Text) is not { } reply)
                {
                    Refuse(line);
                    continue;
                }
                if (!pending.TryGetValue(reply.Id, out Pending? waiting))
                {
                    if (reply.Partial is null) Over(reply.Id);
                    continue;
                }
                if (reply.Partial is { } value)
                {
                    try
                    {
                        waiting.Partial?.Invoke(value);
                    }
                    catch (Exception error)
                    {
                        waiting.Answer.TrySetException(error);
                    }
                }
                else if (reply.Error is { } error)
                {
                    if (error == "cancelled" && stopping)
                    {
                        // By the host's end, not by whoever asked, who had the answer cancelled already.
                        waiting.Answer.TrySetException(new ProjectHostFailed(EndedReason(), hostEnded: true, trustEnded: trustEnded));
                    }
                    else if (error == "cancelled")
                    {
                        waiting.Answer.TrySetCanceled();
                    }
                    else
                    {
                        waiting.Answer.TrySetException(new ProjectHostFailed(Secrets.WithoutSure(error), missingJdk: reply.Failure?.MissingJdk));
                    }
                }
                else
                {
                    waiting.Answer.TrySetResult(reply.Result ?? default);
                }
                // Cancelled at this very moment, it is not taken from those pending yet.
                if (reply.Partial is null) Over(reply.Id);
            }
        }
        catch (Exception error) when (error is IOException or ObjectDisposedException or InvalidOperationException)
        {
            // Its output closed with it.
        }
        await WaitForExitAsync().ConfigureAwait(false);
        if (endedBecause is null)
        {
            // Its last words come apart from its answers. What it started may hold them open, so not for long.
            await errorsRead.WaitAsync(LastWords).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
        Fail(EndedReason(), hostEnded: true);
    }

    /// <summary>A line that is no answer, or one too long to be read: the request whose id it starts with fails, as nothing else
    /// would end it, and the host's others go on. One too long that names none ends the host: whose it was cannot be told.</summary>
    private void Refuse(BoundedLine line)
    {
        string why = line.Cut ? $"an answer is longer than the {options.LongestAnswer} characters Wayfarer reads" : "an answer does not read";
        ErrorLine?.Invoke(ProcessId, $"{why}: {TextCuts.To(line.Text, 301)}");
        // Cut off by the host's end, which fails every request.
        if (line.Unended) return;
        if (HostReply.IdOf(line.Text) is not { } id)
        {
            if (line.Cut) End(why);
            return;
        }
        if (pending.TryGetValue(id, out Pending? waiting) && waiting.Answer.TrySetException(new ProjectHostFailed($"The JVM project host was not understood: {why}.")))
        {
            // Of a partial answer the host still works at the rest. Not on this thread, which alone reads what the host writes.
            _ = Task.Run(() => TrySend(new HostRequest(Interlocked.Increment(ref nextId), HostProtocol.Cancel, new HostCancelParams(id))));
        }
    }

    private async Task ReadErrorsAsync(BoundedLineReader errors)
    {
        try
        {
            while (await errors.ReadAsync(LongestLogged).ConfigureAwait(false) is { Text: var said })
            {
                if (said.Length == 0)
                {
                    continue;
                }
                // Build tools print to it too, and it goes to the log. Of a host that serves no link every word is told that is no secret.
                string line = servesLinks ? Secrets.Withheld(said) : Secrets.WithoutSure(said);
                lock (recentErrors)
                {
                    recentErrors.Enqueue(line);
                    if (recentErrors.Count > 20)
                    {
                        recentErrors.Dequeue();
                    }
                    if (crashed is null && line.StartsWith("Unhandled exception", StringComparison.Ordinal))
                    {
                        crashed = Passenger.Core.TextCuts.To(line, 301);
                    }
                }
                ErrorLine?.Invoke(ProcessId, line);
            }
        }
        catch (Exception error) when (error is IOException or ObjectDisposedException or InvalidOperationException)
        {
            // Closed with the process.
        }
    }

    /// <summary>Pings the host while a request waits; one silent for <see cref="ProjectHostOptions.MissedPings"/> intervals
    /// has hung, and is ended.</summary>
    private async Task WatchAsync(CancellationToken stop)
    {
        using PeriodicTimer timer = new(options.PingInterval);
        try
        {
            while (await timer.WaitForNextTickAsync(stop).ConfigureAwait(false))
            {
                if (gone)
                {
                    return;
                }
                if (pending.IsEmpty)
                {
                    Volatile.Write(ref lastHeard, Stopwatch.GetTimestamp());
                    continue;
                }
                if (Stopwatch.GetElapsedTime(Volatile.Read(ref lastHeard)) > options.PingInterval * options.MissedPings)
                {
                    End($"it stopped answering for {(options.PingInterval * options.MissedPings).TotalSeconds:0} seconds");
                    return;
                }
                int id = Interlocked.Increment(ref nextId);
                TrySend(new HostRequest(id, HostProtocol.Ping, new { }));
            }
        }
        catch (OperationCanceledException)
        {
            // Disposed.
        }
    }

    /// <summary>Ends the host now: every request waiting fails as at the host's own end, so a host started anew may
    /// answer it. Only the host's own process ends; the Gradle daemon and anything else it talked to stay.</summary>
    public void End(string why) => End(why, forTrust: false);

    /// <param name="why">Why, as a person is told.</param>
    /// <param name="forTrust">Whether it is for a folder that is trusted no more (<see cref="ProjectHostFailed.TrustEnded"/>).</param>
    internal void End(string why, bool forTrust)
    {
        trustEnded |= forTrust;
        endedBecause = why;
        Fail($"The JVM project host was ended: {why}.", hostEnded: true);
        End(process);
    }

    /// <summary>Ends the host for a folder that is trusted no more, once the builds it runs have stopped: each is cancelled, whoever asked for
    /// it, and who asked for a trusted folder's may ask again as it has (<see cref="ProjectHostFailed.TrustEnded"/>). Killed first, the host would leave
    /// Maven's processes and Gradle's build going on. One that has not answered within <paramref name="limit"/> is ended with every process
    /// it started, the Gradle daemon too, as that may be what still runs the folder's code. The limit is for the asking too, which a host that
    /// does not read holds up. From the call on nothing more is begun; the caller is not kept for the rest.</summary>
    internal Task StopAsync(string why, TimeSpan limit)
    {
        trustEnded = true;
        endedBecause = why;
        // Before those that wait are looked at: a request made meanwhile is either among them or refused.
        stopping = true;
        return Task.Run(() => StoppedAsync(why, limit));
    }

    private async Task StoppedAsync(string why, TimeSpan limit)
    {
        bool answered = true;
        try
        {
            await CancelledAsync().WaitAsync(limit).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            answered = false;
        }
        Fail($"The JVM project host was ended: {why}.", hostEnded: true);
        End(process, tree: !answered);
        // A kill returns before the process has ended.
        await WaitForExitAsync().ConfigureAwait(false);

        async Task CancelledAsync()
        {
            await Task.Run(() =>
            {
                lock (writeGate)
                {
                    // Whatever was being written as the stop came is written, and among those pending.
                }
                foreach (KeyValuePair<int, Pending> waiting in pending.Where(one => !one.Value.Answer.Task.IsCompleted))
                {
                    TrySend(new HostRequest(Interlocked.Increment(ref nextId), HostProtocol.Cancel, new HostCancelParams(waiting.Key)));
                }
            }).ConfigureAwait(false);
            await AnsweredAsync().ConfigureAwait(false);
        }
    }

    /// <summary>Ends the host with every process it started, for a build that did not stop as its folder closed.</summary>
    internal void EndWithTree(string why)
    {
        endedBecause = why;
        Fail($"The JVM project host was ended: {why}.", hostEnded: true);
        End(process, tree: true);
    }

    /// <summary>Done once the host works at nothing it was asked, cancelled or not.</summary>
    private async Task AnsweredAsync()
    {
        while (true)
        {
            // In this order: one cancelled in between is noted as outlasting before its answer is.
            Task[] left = [.. pending.Values.Select(waiting => (Task)waiting.Answer.Task).Where(answer => !answer.IsCompleted), .. outlasting.Values.Select(over => over.Task)];
            if (left.Length == 0)
            {
                return;
            }
            await Task.WhenAll(left).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    private void Fail(string why, bool hostEnded)
    {
        gone = true;
        memory?.Dispose();
        watching.Cancel();
        foreach (KeyValuePair<int, Pending> waiting in pending)
        {
            waiting.Value.Answer.TrySetException(new ProjectHostFailed(why, hostEnded: hostEnded, trustEnded: trustEnded));
        }
        foreach (int id in outlasting.Keys)
        {
            Over(id);
        }
    }

    private string EndedReason()
    {
        if (endedBecause is { } because)
        {
            return $"The JVM project host was ended: {because}.";
        }
        string how = Exited(process);
        string? said;
        lock (recentErrors)
        {
            said = crashed ?? recentErrors.LastOrDefault();
        }
        return said is null ? $"The JVM project host ended ({how})." : $"The JVM project host ended ({how}): {said}";
    }

    /// <summary>How long the last words of a host that ended by itself are waited for.</summary>
    private static readonly TimeSpan LastWords = TimeSpan.FromSeconds(2);

    private async Task WaitForExitAsync()
    {
        try
        {
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
        }
        catch (Exception error) when (error is TimeoutException or InvalidOperationException)
        {
            // Still going, or not ours to wait for; its reason says so.
        }
    }

    private static string Exited(Process process)
    {
        try
        {
            return process.HasExited ? $"exit code {process.ExitCode}" : "still running";
        }
        catch (InvalidOperationException)
        {
            return "gone";
        }
    }

    private static bool HasEnded(Process process)
    {
        try
        {
            return process.HasExited;
        }
        catch (InvalidOperationException)
        {
            return true;
        }
    }

    /// <summary>Kills the host's process alone. Never its tree, but for a build that must not go on (<see cref="StopAsync"/>): the Gradle daemon
    /// the Tooling API started is shared with the developer's own builds and outlives the host.</summary>
    private static void End(Process process, bool tree = false)
    {
        ChildProcesses.Ending(process);
        try
        {
            process.Kill(entireProcessTree: tree);
        }
        catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception or AggregateException)
        {
            // Ended already, or some of its tree.
        }
    }

    /// <summary>Closes the host's input, which ends it, and ends it outright if it has not gone a moment later.</summary>
    public async ValueTask DisposeAsync()
    {
        Fail("The JVM project host has ended.", hostEnded: false);
        ChildProcesses.CloseInput(process);
        try
        {
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
        }
        catch (Exception error) when (error is TimeoutException or InvalidOperationException)
        {
            End(process);
        }
        process.Dispose();
    }

    private sealed class Pending(Action<JsonElement>? partial)
    {
        public Action<JsonElement>? Partial { get; } = partial;

        public TaskCompletionSource<JsonElement> Answer { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}

/// <summary>One reply line: its request's id, and its partial answer, result or error, with what the error is where the host
/// says.</summary>
public sealed partial record HostReply(int Id, JsonElement? Partial, JsonElement? Result, string? Error, HostFailure? Failure = null)
{
    /// <summary>The id a reply starts with, however much of it is there; null where it starts with none.</summary>
    internal static int? IdOf(string line) => StartingId().Match(line) is { Success: true } id ? int.Parse(id.Groups[1].Value, CultureInfo.InvariantCulture) : null;

    [GeneratedRegex(@"^\s*\{\s*""id""\s*:\s*([0-9]{1,9})\s*[,}]")]
    private static partial Regex StartingId();

    public static HostReply? Read(string line)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(line);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("id", out JsonElement id) || !id.TryGetInt32(out int number))
            {
                return null;
            }
            JsonElement? partial = root.TryGetProperty("partial", out JsonElement p) ? p.Clone() : null;
            JsonElement? result = root.TryGetProperty("result", out JsonElement r) ? r.Clone() : null;
            string? error = root.TryGetProperty("error", out JsonElement e) ? e.ValueKind == JsonValueKind.String ? e.GetString() : "failed" : null;
            return partial is null && result is null && error is null ? null : new HostReply(number, partial, result, error, FailureOf(root));
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>One that does not read leaves the error its words: the request is answered all the same.</summary>
    private static HostFailure? FailureOf(JsonElement root)
    {
        try { return root.TryGetProperty("failure", out JsonElement failure) ? failure.Deserialize<HostFailure>(HostProtocol.Json) : null; }
        catch (JsonException) { return null; }
    }
}

/// <summary>
/// The process's JVM project hosts, one per tooling JVM, shared by every window as Passenger's project hosts are shared
/// per SDK. A host serves folders: a window that lets its folder go releases it, and a host that serves none ends. A
/// host that ended is started again when next asked for. Trust is checked before any host starts.
/// </summary>
public static class ProjectHosts
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly List<JvmProjectHost> Running = [];

    /// <summary>Options for hosts started from now on; tests shorten the limits.</summary>
    public static ProjectHostOptions Options { get; set; } = ProjectHostOptions.Default;

    /// <summary>Finds the tooling JVM a host runs on; tests replace it.</summary>
    public static Func<ToolingJvm> FindJvm { get; set; } = () => JdkEnvironment.Current.FindTooling();

    /// <summary>The host for a folder: one running on the tooling JVM already, else one started. A folder not trusted
    /// is refused (<see cref="UntrustedFolderException"/>) before anything starts.</summary>
    public static Task<JvmProjectHost> ForAsync(string folder, CancellationToken cancel = default) => ForAsync(folder, alone: false, cancel);

    /// <param name="folder">The folder.</param>
    /// <param name="alone">Whether to start one that nobody else is given until it is handed back (<see cref="HandBackAsync"/>).</param>
    /// <param name="cancel">Ends the wait.</param>
    internal static async Task<JvmProjectHost> ForAsync(string folder, bool alone, CancellationToken cancel)
    {
        WorkspaceTrust.Check(folder);
        await ShellReady.Landed.WaitAsync(cancel).ConfigureAwait(false);
        ToolingJvm jvm;
        try
        {
            jvm = FindJvm();
        }
        catch (ToolingJvmMissingException missing)
        {
            throw new ProjectHostFailed(missing.Message, missing);
        }
        await Gate.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            // Again under the gate: trust taken back while this waited ends the hosts serving the folder under the same gate.
            WorkspaceTrust.Check(folder);
            Running.RemoveAll(host => host.HasExited);
            JvmProjectHost? host = alone ? null : Running.FirstOrDefault(running => !running.IsAlone && PathNames.Same(running.Jvm.Home, jvm.Home));
            if (host is null)
            {
                host = await JvmProjectHost.StartAsync(jvm, Options, cancel).ConfigureAwait(false);
                host.IsAlone = alone;
                Running.Add(host);
            }
            host.Served.Add(folder);
            host.NoteLinks(ServesLinks(host));
            return host;
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>Gives up a host that worked for one evaluation alone, once that is over: it is everybody's where no other runs on its JVM, and ends else.</summary>
    internal static async Task HandBackAsync(JvmProjectHost host)
    {
        await Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!Running.Contains(host))
            {
                return;
            }
            if (!Running.Exists(other => !other.IsAlone && !other.HasExited && PathNames.Same(other.Jvm.Home, host.Jvm.Home)))
            {
                host.IsAlone = false;
                return;
            }
            Running.Remove(host);
        }
        finally
        {
            Gate.Release();
        }
        await host.DisposeAsync().ConfigureAwait(false);
    }

    /// <summary>How many leases there are of each folder that has any, held while it is read or changed and never waited for with.</summary>
    private static readonly Dictionary<string, int> Leased = new(PathNames.Comparer);

    /// <summary>The leases of linked builds by both their folders, the build's and the one it is linked in, held as <see cref="Leased"/> is.</summary>
    private static readonly List<HostLease> Links = [];

    /// <summary>The hosts that end once their builds have stopped (<see cref="EndServingAsync"/>), read and changed under the gate.</summary>
    private static readonly List<(JvmProjectHost Host, Task Stopped)> Stopping = [];

    /// <summary>Keeps a host that serves a folder from ending with another's release of it: each owner of each session has its own. It
    /// starts no host, and asks nothing about trust.</summary>
    /// <param name="folder">The folder.</param>
    /// <param name="linkedIn">The opened folder it is linked in; null for one that is opened itself.</param>
    internal static HostLease Lease(string folder, string? linkedIn = null)
    {
        HostLease lease = new(Path.GetFullPath(folder), linkedIn);
        lock (Leased)
        {
            Leased[lease.Folder] = Leased.GetValueOrDefault(lease.Folder) + 1;
            if (linkedIn is not null)
            {
                Links.Add(lease);
            }
        }
        return lease;
    }

    /// <summary>Whether a host serves a build linked in a folder, or a folder with one linked in it.</summary>
    private static bool ServesLinks(JvmProjectHost host)
    {
        lock (Leased)
        {
            return Links.Exists(link => host.Served.Contains(link.Folder) || host.Served.Contains(link.LinkedIn!));
        }
    }

    /// <summary>Whether anyone has a lease of a folder.</summary>
    internal static bool IsLeased(string folder)
    {
        lock (Leased)
        {
            return Leased.ContainsKey(Path.GetFullPath(folder));
        }
    }

    /// <summary>A folder held (<see cref="Lease"/>) until this is given up, which may be asked for any number of times and is done once.
    /// The folder is let go with its last lease.</summary>
    internal sealed class HostLease(string folder, string? linkedIn) : IAsyncDisposable
    {
        private int given;

        public string Folder => folder;

        public string? LinkedIn => linkedIn;

        public ValueTask DisposeAsync() => new(GiveUpAsync(withTree: false));

        /// <param name="withTree">Whether a host that ends with this is ended with what it started, as a build it runs did not stop.</param>
        public async Task GiveUpAsync(bool withTree)
        {
            if (Interlocked.Exchange(ref given, 1) != 0)
            {
                return;
            }
            lock (Leased)
            {
                Links.Remove(this);
                int left = Leased[folder] - 1;
                if (left > 0)
                {
                    Leased[folder] = left;
                    return;
                }
                Leased.Remove(folder);
            }
            await ReleaseAsync(folder, withTree).ConfigureAwait(false);
        }
    }

    /// <summary>Lets a folder go that nobody has a lease of: a host that then serves no folder ends. Done once a host that is ending for lost trust
    /// has ended too, if it served the folder.</summary>
    public static Task ReleaseAsync(string folder) => ReleaseAsync(folder, withTree: false);

    private static async Task ReleaseAsync(string folder, bool withTree)
    {
        List<JvmProjectHost> ending = [];
        Task[] stopping;
        await Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            // Under the gate, which whoever took a lease since passes before it is given a host.
            if (IsLeased(folder))
            {
                return;
            }
            foreach (JvmProjectHost host in Running)
            {
                host.Served.Remove(folder);
                if (host.Served.Count == 0)
                {
                    ending.Add(host);
                }
            }
            Running.RemoveAll(ending.Contains);
            stopping = [.. Stopping.Where(one => one.Host.Served.Contains(folder)).Select(one => one.Stopped)];
        }
        finally
        {
            Gate.Release();
        }
        foreach (JvmProjectHost host in ending)
        {
            if (withTree) host.EndWithTree("a build did not stop as its folder was closed");
            await host.DisposeAsync().ConfigureAwait(false);
        }
        await Task.WhenAll(stopping).ConfigureAwait(false);
    }

    /// <summary>Ends the hosts serving a folder or one under it (one whose trust was taken back): what each was asked
    /// fails as at a host's own end, so another window's asks go to a host started anew. One that serves linked builds has its builds
    /// stopped first (<see cref="JvmProjectHost.StopAsync"/>), and this is done once it has ended. It is out of service from the moment it is
    /// asked to: who asks meanwhile has another, and waits for nothing of it.</summary>
    public static async Task EndServingAsync(string folder, string why)
    {
        Task[] stopping;
        await Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            foreach (JvmProjectHost host in Running.Where(h => h.Served.Any(served => PathNames.Within(served, folder))).ToList())
            {
                Running.Remove(host);
                if (ServesLinks(host))
                {
                    Stopping.Add((host, host.StopAsync(why, Options.StopLimit)));
                }
                else
                {
                    host.End(why, forTrust: true);
                }
            }
            Stopping.RemoveAll(one => one.Stopped.IsCompleted);
            stopping = [.. Stopping.Where(one => one.Host.Served.Any(served => PathNames.Within(served, folder))).Select(one => one.Stopped)];
        }
        finally
        {
            Gate.Release();
        }
        await Task.WhenAll(stopping).ConfigureAwait(false);
    }

    /// <summary>A host held more of the machine's memory than a helper may (<see cref="HelperWatchdog.Bound"/>) and was
    /// ended: the folders it served, and what it held. Raised on any thread, after the host left the running ones.</summary>
    public static event Action<HostHeldTooMuch>? HeldTooMuch;

    /// <summary>Ends a host that held more of the machine's memory than a helper may, at once: what was asked of it fails
    /// as at a host's own end, and the next ask starts one anew (<see cref="ForAsync"/>). Said to the windows of the
    /// folders it served (<see cref="HeldTooMuch"/>).</summary>
    internal static async Task EndHeldTooMuchAsync(JvmProjectHost host, HelperOverMemory over)
    {
        host.End($"it grew to {Sizes.Said(over.Held)} of memory");
        string[] served;
        await Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            Running.Remove(host);
            served = [.. host.Served];
        }
        finally
        {
            Gate.Release();
        }
        HeldTooMuch?.Invoke(new HostHeldTooMuch(served, over));
    }

    /// <summary>The hosts running now, for tests and the IDE's log.</summary>
    public static IReadOnlyList<JvmProjectHost> Current
    {
        get
        {
            Gate.Wait();
            try
            {
                return [.. Running.Where(host => !host.HasExited)];
            }
            finally
            {
                Gate.Release();
            }
        }
    }

    /// <summary>The folders at a place, or under it, that a host running now serves, for tests: one whose test is over was never let go.</summary>
    internal static IReadOnlyList<string> ServedWithin(string place)
    {
        // Under the gate, which whoever adds or takes a folder holds.
        Gate.Wait();
        try
        {
            return [.. Running.Where(host => !host.HasExited).SelectMany(host => host.Served).Where(folder => PathNames.Within(folder, place)).Distinct(PathNames.Comparer)];
        }
        finally
        {
            Gate.Release();
        }
    }
}

/// <summary>The <see cref="IWorkspaceImporter"/> that asks the JVM project host: trust first, then the host for the
/// folder's tooling JVM, then one <c>import</c> whose partial answers report progress.</summary>
public sealed class ProjectHostImporter : IWorkspaceImporter, IImportReporter, IEvaluationsOutlast, ILooksOnceMore
{
    private Action? lastLook;

    Action? ILooksOnceMore.LastLook { set => lastLook = value; }

    /// <summary>The cancelled imports the host has not answered yet, by generation.</summary>
    private readonly ConcurrentDictionary<long, Task> stopping = new();

    Task IEvaluationsOutlast.WhenOver(long generation) => stopping.GetValueOrDefault(generation, Task.CompletedTask);

    /// <summary>Modules evaluated so far, raised on the host's reader thread.</summary>
    public event Action<ImportProgress>? Progress;

    /// <summary>The step the import is on, raised on the host's reader thread.</summary>
    public event Action<ImportStep>? Stepped;

    /// <summary>A line the build tool printed, raised on the host's reader thread.</summary>
    public event Action<ImportOutput>? Printed;

    /// <summary>A Gradle or Maven installation to use where a workspace has no wrapper; null for none.</summary>
    public string? BuildTool { get; init; }

    /// <summary>The model alone of an evaluation, for a caller with no session of its own.</summary>
    public async Task<WorkspaceSnapshot> ImportAsync(string workspaceRoot, long generation, CancellationToken cancellationToken) =>
        (await EvaluateAsync(workspaceRoot, generation, cancellationToken).ConfigureAwait(false)).Snapshot;

    /// <summary>What a person or the project chose of what a request says, not what is found by it: looking for the machine's
    /// JDKs takes longer than reading the kept model, which has the JDKs found for it (<see cref="WorkspaceModelCache"/>). Path
    /// variables, global libraries and the names IntelliJ has for JDKs are only an IntelliJ project's. Of the
    /// environment it has <c>JAVA_HOME</c> alone, a folder that builds without a JDK of their own run on, and nothing that may be a secret. What
    /// an Android module is imported by beside is <see cref="ProjectJdk.AndroidSettings"/>, which the model of no other build depends on.</summary>
    public string SettingsOf(string workspaceRoot, JvmBuildSystem system)
    {
        string root = Path.GetFullPath(workspaceRoot);
        JdkEnvironment jdks = JdkEnvironment.Current;
        bool idea = system == JvmBuildSystem.Idea;
        IEnumerable<string?> said =
        [
            BuildTool, jdks.ToolingName, jdks.Choices.Chosen(root), jdks.ProjectRequirement(root)?.ToString(), Environment.GetEnvironmentVariable("JAVA_HOME"),
            "profiles", .. jdks.MavenProfiles(root),
            "jdks", .. jdks.Registry.NamedHomes(idea).SelectMany(jdk => new[] { jdk.Name, jdk.Home }),
            .. idea ? IdeaPlatform.Current.PathVariables().SelectMany(variable => new[] { variable.Key, variable.Value }) : [],
            .. idea ? IdeaPlatform.Current.GlobalLibraries().SelectMany(library => new[] { "library", library.Name, library.MavenId, library.Transitive?.ToString() }.Concat(library.Classes)) : [],
        ];
        // A digest, as it is kept beside the model and none of it is to be read there.
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\0', said))));
    }

    public async Task<WorkspaceCandidate> EvaluateAsync(string workspaceRoot, long generation, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workspaceRoot);
        string root = Path.GetFullPath(workspaceRoot);
        return await EvaluateAsync(await ProjectHosts.ForAsync(root, cancellationToken).ConfigureAwait(false), root, generation, cancellationToken).ConfigureAwait(false);
    }

    async Task<WorkspaceCandidate> IEvaluationsOutlast.EvaluateAloneAsync(string workspaceRoot, long generation, CancellationToken cancellationToken)
    {
        string root = Path.GetFullPath(workspaceRoot);
        JvmProjectHost host = await ProjectHosts.ForAsync(root, alone: true, cancellationToken).ConfigureAwait(false);
        try
        {
            return await EvaluateAsync(host, root, generation, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            Task over = ((IEvaluationsOutlast)this).WhenOver(generation);
            if (over.IsCompleted)
            {
                await ProjectHosts.HandBackAsync(host).ConfigureAwait(false);
            }
            else
            {
                // Cancelled, and still worked at.
                _ = over.ContinueWith(_ => UnawaitedWork.Observe(ProjectHosts.HandBackAsync(host)), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
            }
        }
    }

    private async Task<WorkspaceCandidate> EvaluateAsync(JvmProjectHost host, string root, long generation, CancellationToken cancellationToken)
    {
        int evaluated = 0;
        // Before the request is made: a choice changed between the two makes the kept model one to evaluate again, never one that stands.
        Dictionary<JvmBuildSystem, string> settings = Enum.GetValues<JvmBuildSystem>().ToDictionary(system => system, system => SettingsOf(root, system));
        JdkEnvironment jdks = JdkEnvironment.Current;
        (string? Name, string? Problem) variant = jdks.AndroidVariant(root);
        string android = jdks.AndroidSettings(variant);
        HostImportParams parameters = new(root, generation, jdks.ResolveProject(root)?.Home, HostRequirement.From(jdks.ProjectRequirement(root)), jdks.MavenProfiles(root), BuildTool,
            [.. jdks.All().Select(jdk => new HostJdk(jdk.Name, jdk.Home, jdk.Version, jdk.Feature, jdk.Vendor))],
            IdeaPlatform.Current.PathVariables(), [.. IdeaPlatform.Current.GlobalLibraries().Select(HostLibrary.From)], variant.Name, variant.Problem);
        // The host may have taken its time to start, and finding all this too.
        WorkspaceTrust.Check(root);
        lastLook?.Invoke();
        JsonElement answer = await host.RequestAsync(HostProtocol.Import, parameters, partial =>
        {
            HostImportPartial? told = Understood(() => partial.Deserialize<HostImportPartial>(HostProtocol.Json));
            if (told?.Target is { } target)
            {
                Progress?.Invoke(new ImportProgress(generation, Interlocked.Increment(ref evaluated), target.Id));
            }
            else if (told?.Step is { } step)
            {
                Stepped?.Invoke(new ImportStep(generation, step.Text, step.Done, step.Total));
            }
            else if (told?.Output is { } line)
            {
                Printed?.Invoke(new ImportOutput(generation, line));
            }
        }, cancellationToken, over =>
        {
            stopping[generation] = over;
            _ = over.ContinueWith(_ => stopping.TryRemove(generation, out Task? _), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }).ConfigureAwait(false);
        HostWorkspaceResult result = Understood(() => answer.Deserialize<HostWorkspaceResult>(HostProtocol.Json))
            ?? throw new ProjectHostFailed("The JVM project host answered the import with nothing.");
        WorkspaceSnapshot snapshot = Understood(() => HostModel.Converted(result, host.Ready.Java, cancellationToken)) with { AndroidSettings = android };
        return new(snapshot, new(result, host.Ready.Java, settings[snapshot.BuildSystem],
            WorkspaceModelCache.JdksOf(result, host.Ready.Java, parameters.Jdks)) { AndroidSettings = android });
    }

    /// <summary>An answer that is JSON and not what the protocol says is the host's fault, never the build's.</summary>
    internal static T Understood<T>(Func<T> read)
    {
        try
        {
            return read();
        }
        catch (Exception error) when (error is JsonException or InvalidDataException)
        {
            throw new ProjectHostFailed($"The JVM project host's answer does not read: {error.Message}", error);
        }
    }
}
