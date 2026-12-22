using System.Text.Json;
using Passenger.Core;

namespace WayfarerWanderer.Jvm;

/// <summary>What came of writing a workspace for the Kotlin server.</summary>
/// <param name="Revision">The revision that is in the file now; 0 for none.</param>
/// <param name="Written">Whether this write put it there.</param>
/// <param name="Why">Why not, in words. Where it did, null, or why the workspace is empty though the project has Kotlin: no variant has the name that is asked
/// for, and it takes the place of the one before, which is of another.</param>
/// <param name="Projection">What was made; null where it did not come to that.</param>
internal sealed record KotlinWritten(long Revision, bool Written, string? Why, KotlinProjection? Projection);

/// <summary>The <c>workspace.json</c> of one session of a project, in a folder of its own that only the user has: never in the project, and gone with the
/// session. What a session that died left goes as the next export is made (<see cref="KotlinExportFolder"/>). The server's index is not here and stays.
/// <para>The file is whole or as it was: a write that is cancelled, fails or comes late leaves the last good one, and nothing beside it.</para></summary>
internal sealed class KotlinWorkspaceExport : IDisposable
{
    public const string FileName = KotlinExportFolder.FileName;

    /// <summary>The most that is written: a project ten times Elasticsearch's size fits.</summary>
    public const int MostBytes = 64 * 1024 * 1024;

    private const string Closed = "The project was closed.", Newer = "A newer model of the project took its place.",
        Old = "The model it was last given, if any, stands and is out of date.", Stale = "The project's build files changed since its model was read, and by that none of its Kotlin can be told to the Kotlin server. " + Old;

    private readonly string root;
    private readonly int most;
    private readonly KotlinExportFolder folder;
    private readonly Lock gate = new();
    private long asked, last;
    private bool closed;

    /// <param name="project">The project's folder.</param>
    /// <param name="parent">Where to make the export's own folder; the user's own for them when null.</param>
    /// <param name="most">The most bytes, for tests.</param>
    public KotlinWorkspaceExport(string project, string? parent = null, int most = MostBytes)
    {
        root = PathNames.Canonical(project);
        this.most = most;
        folder = new(project, parent);
    }

    /// <summary>The folder the server is told of.</summary>
    public string Folder => folder.Folder;

    public string File => Path.Combine(Folder, FileName);

    /// <summary>Told as a write is under way: the temporary file has its bytes and is about to take the other's place; for tests.</summary>
    internal Action<long>? Replacing { get; set; }

    /// <summary>Told as the first bytes were written; for tests.</summary>
    internal Action<long>? Filling { get; set; }

    /// <summary>Makes the workspace of a session's model as the disk is now and puts it in the file, where the session has that model still as it does
    /// and nothing was asked for since: whatever becomes of a later ask, this one gave way to it. A cancelled one throws <see cref="OperationCanceledException"/>.</summary>
    public async Task<KotlinWritten> WriteAsync(WorkspaceImportSession.ModelHold hold, IReadOnlyDictionary<JvmSourceSetKey, string>? classes = null, CancellationToken cancel = default)
    {
        ArgumentNullException.ThrowIfNull(hold);
        cancel.ThrowIfCancellationRequested();
        string? why = !PathNames.Same(PathNames.Canonical(hold.Snapshot.Root), root) ? "The model is another project's." : Ended(hold.End);
        long revision = 0;
        lock (gate)
        {
            why = closed ? Closed : why;
            if (why is null) revision = ++asked;
        }
        if (why is not null) return Not(why);
        try
        {
            WorkspaceQueries queries = await JvmLanguageClient.QueriesAsync(hold.Snapshot, cancel).ConfigureAwait(false);
            return await Task.Run(() => Write(hold, queries, classes, revision, cancel), cancel).ConfigureAwait(false);
        }
        // What an import says of a build may be anything; the last good file stands.
        catch (Exception error) when (error is InvalidOperationException or ArgumentException or NotSupportedException)
        {
            return Not("The project's model could not be made into the Kotlin server's: " + Secrets.WithoutAny(error.Message));
        }
    }

    private KotlinWritten Not(string why, KotlinProjection? made = null)
    {
        lock (gate) return new(last, false, why, made);
    }

    private KotlinWritten Write(WorkspaceImportSession.ModelHold hold, WorkspaceQueries queries, IReadOnlyDictionary<JvmSourceSetKey, string>? classes, long revision, CancellationToken cancel)
    {
        KotlinProjection made = KotlinWorkspaceModels.Of(queries.Observing(JvmObserved.Read(hold.Snapshot, classes: classes, cancel: cancel), cancel), cancel: cancel);
        if (made.Workspace is not { } workspace)
            return Not(hold.Snapshot.Modules.Any(module => module.Failed) ? "No Kotlin of the project is known, as not all of it could be imported. " + Old : "The project has no Kotlin, so the Kotlin server is given nothing.", made);
        // Kotlin, and none of it to tell: an empty workspace takes the place of a good one only where it is known that there is nothing to have.
        string? none = workspace.Modules.Count > 0 ? null : "None of the project's Kotlin can be told to the Kotlin server. " + string.Join("; ", made.Gaps);
        if (none is not null && !HasNoSuchVariant(hold.Snapshot)) return Not($"{none}. {Old}", made);
        string? late = Ended(hold.End) ?? folder.WhyNot() ?? (none is not null && hold.IsStale ? Stale : null);
        lock (gate) late ??= WhyNot(revision);
        if (late is not null) return Not(late, made);
        try
        {
            AtomicFile.Write(File, stream =>
            {
                using Bounded bounded = new(stream, most, cancel, () => Filling?.Invoke(revision));
                JsonSerializer.Serialize(bounded, workspace, KotlinWorkspace.Json);
            }, OperatingSystem.IsWindows() ? null : UnixFileMode.UserRead | UnixFileMode.UserWrite, AtomicFile.Temporary, (temporary, file) =>
            {
                Replacing?.Invoke(revision);
                late = folder.WhyNot();
                // The session first, then this: nothing here asks the session with its own gate held.
                late = Ended(hold.Put(() =>
                {
                    lock (gate)
                    {
                        cancel.ThrowIfCancellationRequested();
                        late = WhyNot(revision) ?? late ?? (none is not null && hold.IsStale ? Stale : null);
                        if (late is not null) return;
                        AtomicFile.Move(temporary, file);
                        last = revision;
                    }
                })) ?? late;
                if (late is not null) throw new LateException();
            });
        }
        catch (LateException) { return Not(late!, made); }
        catch (TooLargeException) { return Not($"The project's workspace is larger than the {most / (1024 * 1024)} MB the Kotlin server is given.", made); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return Not("The Kotlin server's workspace could not be written: " + Secrets.WithoutAny(error.Message), made); }
        finally
        {
            // Closed while the temporary file was there, the folder could not go.
            bool over;
            lock (gate) over = closed;
            if (over) folder.Dispose();
        }
        return new(revision, true, none, made);
    }

    /// <summary>Whether all there is of Kotlin is Android modules whose variants were read, none of which has the name asked for: not where any of it
    /// could not be read, is an earlier import's, or was asked for by what is no name.</summary>
    private static bool HasNoSuchVariant(WorkspaceSnapshot snapshot) => !snapshot.IsPartlyOld && snapshot.Modules.All(module => !module.Failed
        && (module.Platforms is { } platforms ? platforms is { IsRetained: false, Android.IsAbsent: true } : module.Compilations.All(one => one.Language != "kotlin")));

    /// <summary>Why a revision may not take the place of the one there, for the export's own part; null where it may. Asked with the gate held.</summary>
    private string? WhyNot(long revision) => closed ? Closed : revision != asked ? Newer : null;

    private static string? Ended(HoldEnd end) => end switch
    {
        HoldEnd.None => null,
        HoldEnd.Closed => Closed,
        HoldEnd.Untrusted => "The project is not trusted.",
        HoldEnd.Left => "Another project was opened since, or the project's trust was taken back.",
        _ => Newer,
    };

    /// <summary>Ends the session: no write after it puts anything there, and what there is goes.</summary>
    public void Dispose()
    {
        lock (gate)
        {
            if (closed) return;
            closed = true;
        }
        folder.Dispose();
    }

    private sealed class LateException : Exception;

    private sealed class TooLargeException : Exception;

    /// <summary>What is written through it, up to so many bytes and for as long as it is not cancelled.</summary>
    private sealed class Bounded(Stream to, int most, CancellationToken cancel, Action filling) : Stream
    {
        private long written;

        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            cancel.ThrowIfCancellationRequested();
            if (written + buffer.Length > most) throw new TooLargeException();
            to.Write(buffer);
            if (written == 0) filling();
            written += buffer.Length;
        }

        public override void Flush() { }
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => written;
        public override long Position { get => written; set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}

/// <summary>Whether a Kotlin server takes a workspace so, by its version before it is started and by what it says after.</summary>
internal static class KotlinWorkspaceFormat
{
    /// <summary>The oldest server seen to read the format.</summary>
    public static Version Oldest { get; } = new(271, 3588);

    /// <summary>Why a server is not to be given a workspace, by its version (<c>271.3588.0</c>); null where it may be asked. One newer than those
    /// tried is asked, and believed only once it says it took the workspace (<see cref="KotlinServerModel"/>).</summary>
    public static string? Refusal(string? version) =>
        !Version.TryParse(version, out Version? known) ? "The Kotlin language server does not say its version, so it is not known to take a project's model from Wayfarer."
        : known < Oldest ? $"The Kotlin language server {known} is too old to take a project's model from Wayfarer. It needs {Oldest} or later."
        : null;
}
