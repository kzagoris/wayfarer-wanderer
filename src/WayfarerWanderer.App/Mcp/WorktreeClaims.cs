// From Passenger 92c0fbf23 src/Passenger.App/Mcp/WorktreeClaims.cs, MIT (notices/Passenger/LICENSE): files
// are read up to a limit, room is taken under a lock every process honours, and a process to end is known again by its own handle.
using System.Diagnostics;
using System.Globalization;
using System.Text;
using Passenger.Core;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App.Mcp;

/// <summary>The Wayfarers that answer agents about other worktrees now, whichever
/// agent's they are, each claimed in a file of the sockets' folder (<see cref="McpHost.OwnSocketFolder"/>) by the process
/// that starts it, before it does: so as many run on the machine as it has room for, one at rest is asked to make room, an
/// update knows what runs from the app goes with an agent's Wayfarer or relay, and a worktree the person removes is let go.
/// A file is named for the process that wrote it, and says nothing once that has ended. Any thread.</summary>
internal sealed class WorktreeClaims : IDisposable
{
    private const string Extension = ".worktree";

    /// <summary>The extension of a file that says a worktree is being removed, which nothing is started on meanwhile.</summary>
    private const string RemovingExtension = ".removing";

    /// <summary>The extension of a file beside a claim's that asks who claimed it to make room for another agent's.</summary>
    private const string AskedExtension = ".asked";

    /// <summary>How far apart two processes read the start of a third at most: Linux gives it from a boot each reads anew.</summary>
    private static readonly TimeSpan StartsAlike = TimeSpan.FromSeconds(1);

    /// <summary>The most of a file that is read.</summary>
    private const int Longest = 64 * 1024;

    /// <summary>How long room is waited for while others take theirs, which each does in moments.</summary>
    private static readonly TimeSpan TakingLimit = TimeSpan.FromSeconds(10);

    /// <summary>How long one about to start on a worktree the person removes is waited for, which sees the removal and gives up in moments.</summary>
    private static readonly TimeSpan StartingLimit = TimeSpan.FromSeconds(5);

    private static int numbered;

    private readonly Lock saying = new();
    private readonly string worktree;

    /// <summary>When it was claimed, by the machine's one clock (<see cref="Stopwatch"/>), which puts all claims in one order.</summary>
    private readonly long claimed = Stopwatch.GetTimestamp();

    private int child;
    private long childStarted;
    private long unusedSince;
    private bool disposed;

    private WorktreeClaims(string file, string worktree)
    {
        FilePath = file;
        this.worktree = worktree;
    }

    /// <summary>Its file, which names it to every process.</summary>
    public string FilePath { get; }

    /// <summary>One that runs, or is about to: its file, when it was claimed, its process (0 before that has started, or once
    /// it has ended), how long it has gone with no call (null while one is under way) and its worktree.</summary>
    internal sealed record Claimed(string File, long At, int ProcessId, TimeSpan? Unused, string Worktree)
    {
        /// <summary>When its process started (UTC ticks), which tells it from another given its id since.</summary>
        public long Began { get; init; }
    }

    /// <summary>A claim to answer about a worktree, or, where <paramref name="most"/> were claimed before it, none and those.
    /// Throws where the folder takes no file, or others hold its lock past <see cref="TakingLimit"/>. Off the window's thread.</summary>
    public static (WorktreeClaims? Taken, IReadOnlyList<Claimed> Running) Take(string worktree, int most)
    {
        // One at a time on the machine: a claim made before another but written after it would let both have the last room.
        using FileStream taking = Taking();
        WorktreeClaims claim = new(Named(Extension), worktree);
        claim.Say();
        // Those claimed before it alone, so of two made at once one stays.
        Claimed[] running = [.. All().Where(each => each.At < claim.claimed || each.At == claim.claimed && string.CompareOrdinal(each.File, claim.FilePath) < 0)];
        if (running.Length < most)
        {
            return (claim, running);
        }
        claim.Dispose();
        return (null, running);
    }

    /// <summary>Says the Wayfarer claimed has started, as this process.</summary>
    public void Started(Process process)
    {
        long began;
        try
        {
            began = process.StartTime.ToUniversalTime().Ticks;
        }
        catch (Exception gone) when (gone is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return;
        }
        lock (saying)
        {
            (child, childStarted) = (process.Id, began);
            Say();
        }
    }

    /// <summary>Says since when it has gone with no call (a <see cref="Stopwatch"/>'s moment), 0 while one is under way.</summary>
    public void Used(long since)
    {
        lock (saying)
        {
            if (since != unusedSince)
            {
                unusedSince = since;
                Say();
            }
        }
    }

    /// <summary>Whether another agent's Wayfarer or relay asks for its room (<see cref="Ask"/>).</summary>
    public bool Asked => File.Exists(AskedOf(FilePath));

    /// <summary>Asks who claimed one to let it go for another agent's, where it is still at rest as they look; they answer by
    /// ending it, its file going, or by taking the question away (<see cref="Keep"/>).</summary>
    public static void Ask(Claimed one) => AtomicFile.Write(AskedOf(one.File), []);

    /// <summary>Whether one is still asked for its room.</summary>
    public static bool IsAsked(Claimed one) => File.Exists(AskedOf(one.File));

    /// <summary>The question for a claim's room taken away: it is in use, or nobody waits for it any more.</summary>
    public static void Keep(string file) => Remove(AskedOf(file));

    /// <summary>Every claim whose process still runs, and started before it was written (a dead one's id taken again).</summary>
    public static IReadOnlyList<Claimed> All() => [.. Files(Extension).Select(each =>
        each.Said.Split('\n', 5) is [{ } at, { } id, { } began, { } since, { } worktree] && Number(at) is long claimed && Number(id) is long child && Number(began) is long started
            && Number(since) is long unused
            ? new Claimed(each.File, claimed, Is((int)child, started) ? (int)child : 0, unused == 0 ? null : Stopwatch.GetElapsedTime(unused), worktree) { Began = started }
            : null).OfType<Claimed>()];

    /// <summary>Whether a process is one of them: it ends with the agent's Wayfarer or relay that claimed it.</summary>
    public static bool Holds(int processId) => All().Any(each => each.ProcessId == processId);

    /// <summary>Whether the person removes a worktree now.</summary>
    public static bool IsRemoving(string worktree) => Files(RemovingExtension).Any(each => PathNames.Same(each.Said, worktree));

    /// <summary>A worktree the person removes let go: nothing is started on it until what this gives is disposed, and each
    /// Wayfarer that answers about it ends now, with all it started and its build daemons, which would write there again. Throws
    /// (<see cref="IOException"/>) where one does not end, or may still start. Off the window's thread.</summary>
    public static async Task<IDisposable> RemovingAsync(string worktree)
    {
        string file = Named(RemovingExtension);
        AtomicFile.Write(file, Encoding.UTF8.GetBytes(worktree));
        Removing removing = new(file);
        try
        {
            // Said first, so one claimed before is found here, and one after finds this.
            HashSet<string> ended = new(PathNames.Comparer);
            long began = Stopwatch.GetTimestamp();
            while (true)
            {
                Claimed[] left = [.. All().Where(each => PathNames.Same(each.Worktree, worktree) && !ended.Contains(each.File))];
                foreach (Claimed each in left.Where(each => each.ProcessId > 0))
                {
                    await EndAsync(each);
                    ended.Add(each.File);
                }
                // Claimed with no process yet: it may be starting.
                if (left.All(each => each.ProcessId > 0 || each.Began > 0))
                {
                    return removing;
                }
                if (Stopwatch.GetElapsedTime(began) > StartingLimit)
                {
                    throw new IOException("Wayfarer is starting there to answer an agent, and did not give up in time. Try again shortly.");
                }
                await Task.Delay(TimeSpan.FromMilliseconds(50));
            }
        }
        catch
        {
            removing.Dispose();
            throw;
        }
    }

    /// <summary>Ends a Wayfarer claimed on a worktree the person removes, and its build daemons, which outlive it.</summary>
    private static async Task EndAsync(Claimed one)
    {
        try
        {
            using Process answering = Process.GetProcessById(one.ProcessId);
            // Looked at again on the handle that ends it: its id may be another program's since it was listed.
            if (!Began(answering, one.Began))
            {
                return;
            }
            IdeErrors.Write(string.Create(CultureInfo.InvariantCulture, $"Agents: Wayfarer {one.ProcessId}, which answered about the worktree {one.Worktree}, ends, as the person removes it"));
            ChildProcesses.Kill(answering);
            await answering.WaitForExitAsync().EndedWithin(TimeSpan.FromSeconds(5));
        }
        catch (Exception gone) when (gone is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // It ended meanwhile.
        }
        await PrivateDaemons.EndAsync(one.ProcessId);
        // A zombie, which its parent has yet to hear of, has ended.
        if (DotnetProcesses.Runs(one.ProcessId) && Is(one.ProcessId, one.Began))
        {
            throw new IOException($"Wayfarer (process {one.ProcessId}), which answers an agent about it, did not end.");
        }
    }

    private sealed class Removing(string file) : IDisposable
    {
        public void Dispose() => Remove(file);
    }

    public void Dispose()
    {
        lock (saying)
        {
            disposed = true;
            Remove(FilePath);
            Remove(AskedOf(FilePath));
        }
    }

    /// <summary>The lock under which room is taken, once whoever holds it lets go; the system lets go of one whose process ended.</summary>
    private static FileStream Taking()
    {
        string file = Path.Combine(McpHost.OwnSocketFolder(), "worktrees.lock");
        long began = Stopwatch.GetTimestamp();
        while (true)
        {
            try
            {
                return new FileStream(file, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException) when (Stopwatch.GetElapsedTime(began) < TakingLimit)
            {
                Thread.Sleep(10);
            }
        }
    }

    private static string AskedOf(string file) => Path.ChangeExtension(file, AskedExtension);

    private static string Named(string extension) =>
        Path.Combine(McpHost.OwnSocketFolder(), string.Create(CultureInfo.InvariantCulture, $"{Environment.ProcessId}-{Interlocked.Increment(ref numbered)}{extension}"));

    /// <summary>Its file written as it stands, unless it was let go. Under <see cref="saying"/>, but as it is made.</summary>
    private void Say()
    {
        if (!disposed)
        {
            AtomicFile.Write(FilePath, Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"{claimed}\n{child}\n{childStarted}\n{unusedSince}\n{worktree}")));
        }
    }

    private static long? Number(string said) => long.TryParse(said, NumberStyles.None, CultureInfo.InvariantCulture, out long number) ? number : null;

    /// <summary>Whether a process is the one that started at <paramref name="began"/> (UTC ticks), not another given its id since.</summary>
    private static bool Is(int process, long began)
    {
        if (process == 0)
        {
            return false;
        }
        try
        {
            using Process found = Process.GetProcessById(process);
            return Began(found, began);
        }
        catch (Exception gone) when (gone is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    private static bool Began(Process process, long began) =>
        (process.StartTime.ToUniversalTime() - new DateTime(began, DateTimeKind.Utc)).Duration() < StartsAlike;

    private static IEnumerable<(string File, string Said)> Files(string extension)
    {
        foreach (string file in McpHost.FoundSocketFolder() is { } sockets ? Directory.GetFiles(sockets, "*" + extension) : [])
        {
            (string, string)? read = null;
            try
            {
                if (McpHost.ProcessOf(file) is int owner)
                {
                    string said = ReadBounded(file);
                    using Process process = Process.GetProcessById(owner);
                    read = process.StartTime.ToUniversalTime() <= File.GetLastWriteTimeUtc(file) ? (file, said) : null;
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException
                or System.ComponentModel.Win32Exception)
            {
                // Let go meanwhile, or its process has ended.
            }
            if (read is { } found)
            {
                yield return found;
            }
        }
    }

    /// <summary>What a file says, its first <see cref="Longest"/> bytes at most: a claim is a few numbers and one path.</summary>
    private static string ReadBounded(string file)
    {
        using FileStream stream = new(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        byte[] read = new byte[Math.Min(stream.Length, Longest)];
        return Encoding.UTF8.GetString(read, 0, stream.ReadAtLeast(read, read.Length, throwOnEndOfStream: false));
    }

    private static void Remove(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Left, it says nothing once this process has ended.
        }
    }
}
