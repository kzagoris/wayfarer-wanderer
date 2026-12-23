using System.Text.Json;
using Passenger.Core;

namespace WayfarerWanderer.Jvm;

/// <summary>How giving a Kotlin server a model ended.</summary>
internal enum KotlinApplied
{
    /// <summary>The server answers by it.</summary>
    InForce,

    /// <summary>The server could not take it, and has none now (<see cref="KotlinServerModel.Problem"/>).</summary>
    Refused,

    /// <summary>Another was asked for before it was known to be in force.</summary>
    Superseded,
}

/// <summary>
/// Which of the models it was given a Kotlin server answers by, and what of its answers may be shown.
/// <para>The answer to <c>intellij/reloadWorkspace</c> does not tell: it is the same for a model the server could not read, which leaves it with
/// none. Its notifications do, and none of them names a revision. So the server is asked for one at a time: a revision asked for while another is
/// being read waits, in the place of the one that waited before, and is asked for once the import of the first has ended. One whose caller gave
/// up is read all the same, so it is waited for too. A revision is in force when its request is answered and an import that began after it was
/// asked for ended well. A server that never says how one ended is given no other, as a late word of it would be taken for the next's: it is to be started again.
/// So is a request waited for that failed once its import had begun, or that had no answer in time: the server reads the file all the same.</para>
/// <para>It watches its file too, and reads it again unasked, giving up the import it was asked for. So its imports are counted as they begin and end, the oldest first: one that began
/// before the file was as it is now (<see cref="Changing"/>) tells nothing, and any that began since tells of the same file, whoever asked for it. One that failed is not believed
/// while another goes on.</para>
/// <para>What is said of a file is shown where it is of the model last asked for and of the text the file has now (<see cref="Shows"/>,
/// <see cref="AskAsync"/>). A notification names the version of the text and no model: what comes before the import has ended is the old model's,
/// and what comes after it is taken to be the new one's. That is sure only of a text the server was given since (<see cref="IsSure"/>).</para>
/// Its caller tells it the server's notifications in the order they came. Any thread.
/// </summary>
/// <param name="folder">The folder of the <c>workspace.json</c> the server was started with.</param>
/// <param name="reload">Asks the server to read the file again; done once it has answered.</param>
/// <param name="longest">How long the server may take over one model; five minutes when null.</param>
internal sealed class KotlinServerModel(string folder, Func<CancellationToken, Task> reload, TimeSpan? longest = null)
{
    private static readonly TimeSpan Longest = TimeSpan.FromMinutes(5);

    private const string Silent = "The Kotlin language server did not say what became of the project's model. It has to be started again.";

    private sealed class Apply(long revision)
    {
        public long Revision => revision;

        /// <summary>Whether the server was asked for it; whether that was answered, or will not be; whether an import began since; and how the last of those ended.</summary>
        public bool Sent { get; set; }
        public bool Answered { get; set; }
        public bool Began { get; set; }
        public (bool Taken, string? Why)? Ended { get; set; }

        public CancellationTokenSource Request { get; } = new();
        public CancellationTokenSource Clock { get; } = new();
        public TaskCompletionSource<KotlinApplied> Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private readonly Lock gate = new();

    /// <summary>What the server has of a file: the version of its text, null once it was closed; the number of that change among all, as a file opened again may
    /// have a version it had; the model that was in force as the text was given, 0 for none; and the highest version of it when it was open before, -1 for none.</summary>
    private readonly record struct Text(int? Version, long Change, long By, int Past);

    private readonly Dictionary<string, Text> texts = new(PathNames.Comparer);
    private long changes;
    private Apply? running, waiting;
    private CancellationTokenSource answers = new();
    private bool closed, silent, changing;
    private long turn;

    /// <summary>The imports that go on: those that began before the file was asked for as it is now, and those since.</summary>
    private int older, reading;

    /// <summary>Done once none goes on; null where nobody waits for that.</summary>
    private TaskCompletionSource? quiet;

    /// <summary>The revision last asked for.</summary>
    public long Asked { get; private set; }

    /// <summary>The revision the server answers by; 0 for none, as after one it refused, and where that is not known.</summary>
    public long InForce { get; private set; }

    private long since;

    /// <summary>How long ago the server said that it had read the model it answers by; nothing where it answers by none.</summary>
    public TimeSpan InForceFor { get { lock (gate) return InForce > 0 ? System.Diagnostics.Stopwatch.GetElapsedTime(since) : TimeSpan.Zero; } }

    /// <summary>Why the server has not the model last asked for; null while it reads it and once it has it.</summary>
    public string? Problem { get; private set; }

    /// <summary>Whether what the server says now is of the model last asked for. One asked for and given up is asked for again to be.</summary>
    public bool IsCurrent { get { lock (gate) return Current; } }

    /// <summary>Whether the server is given nothing more, as it never said how an import ended: it is to be started again.</summary>
    public bool IsSilent { get { lock (gate) return silent; } }

    /// <summary>Whether the server was let go (<see cref="Close"/>).</summary>
    public bool IsClosed { get { lock (gate) return closed; } }

    /// <summary>The number of the model its answers are of, which is another each time it is to read one, or loses or finds one by itself: the same model given again counts too.</summary>
    public long Turn { get { lock (gate) return turn; } }

    /// <summary>Whether it answers by the model it did as <see cref="Turn"/> was this.</summary>
    public bool IsBy(long then) { lock (gate) return Current && turn == then; }

    private bool Current => !closed && !changing && running is null && Asked > 0 && InForce == Asked;

    /// <summary>The file is about to be another, or to go: whatever the server reads until it is asked to may be either, so none of its answers is shown until then. What was asked of it by the
    /// model before is given up.</summary>
    public void Changing()
    {
        CancellationTokenSource old;
        lock (gate)
        {
            if (closed) return;
            changing = true;
            turn++;
            Age();
            (old, answers) = (answers, new());
        }
        old.Cancel();
    }

    private void Age() => (older, reading) = (older + reading, 0);

    /// <summary>Waits until no import goes on that the server was not asked for, as that may end otherwise than the one before; no longer than it may take over a model.</summary>
    public async Task WhenReadAsync()
    {
        Task ends;
        lock (gate)
        {
            if (closed || silent || older + reading == 0) return;
            ends = (quiet ??= new(TaskCreationOptions.RunContinuationsAsynchronously)).Task;
        }
        try { await ends.WaitAsync(longest ?? Longest).ConfigureAwait(false); }
        catch (TimeoutException)
        {
            // It never said how that ended: it is asked.
        }
    }

    /// <summary>The server is about to be started with the file, which has this revision: it reads it with no request.</summary>
    public Task<KotlinApplied> StartAsync(long revision)
    {
        Apply apply = new(revision) { Sent = true, Answered = true };
        lock (gate)
        {
            // Let go before it was started: nothing would end this any more.
            if (closed) return Task.FromResult(KotlinApplied.Superseded);
            if (running is not null || Asked > 0) throw new InvalidOperationException("The server has started.");
            (Asked, running) = (revision, apply);
        }
        Watch(apply);
        return apply.Done.Task;
    }

    /// <summary>Has the server read its file again, which has this revision, once it has read what it was asked for before. What was asked of the
    /// server by the model before is given up. Cancelled, it answers no one, and what the server was asked for it still reads.</summary>
    public async Task<KotlinApplied> ApplyAsync(long revision, CancellationToken cancel = default)
    {
        cancel.ThrowIfCancellationRequested();
        Apply apply = new(revision);
        Apply? replaced = null;
        CancellationTokenSource old;
        bool isFirst;
        lock (gate)
        {
            if (closed || revision < Asked) return KotlinApplied.Superseded;
            Asked = revision;
            Problem = silent ? Silent : null;
            if (silent) return KotlinApplied.Refused;
            changing = false;
            turn++;
            (old, answers) = (answers, new());
            isFirst = running is null;
            if (isFirst)
            {
                running = apply;
                Age();
            }
            else (replaced, waiting) = (waiting, apply);
        }
        replaced?.Done.TrySetResult(KotlinApplied.Superseded);
        await old.CancelAsync().ConfigureAwait(false);
        if (isFirst) UnawaitedWork.Observe(SendAsync(apply));
        await using CancellationTokenRegistration given = cancel.Register(() => GiveUp(apply, cancel));
        return await apply.Done.Task.ConfigureAwait(false);
    }

    private void GiveUp(Apply apply, CancellationToken cancel)
    {
        lock (gate) if (ReferenceEquals(waiting, apply)) waiting = null;
        apply.Done.TrySetCanceled(cancel);
        apply.Request.Cancel();
    }

    private void Watch(Apply apply)
    {
        apply.Clock.Token.Register(() =>
        {
            Apply? next;
            lock (gate)
            {
                if (closed || !ReferenceEquals(running, apply)) return;
                (silent, running, next, waiting, InForce, Problem) = (true, null, waiting, null, 0, Silent);
                quiet?.TrySetResult();
            }
            apply.Done.TrySetResult(KotlinApplied.Refused);
            next?.Done.TrySetResult(KotlinApplied.Refused);
        });
        apply.Clock.CancelAfter(longest ?? Longest);
    }

    private async Task SendAsync(Apply apply)
    {
        lock (gate)
        {
            if (!ReferenceEquals(running, apply)) return;
            apply.Sent = true;
        }
        Watch(apply);
        string? failed = null;
        try { await reload(apply.Request.Token).ConfigureAwait(false); }
        // Given up by its caller: the server reads the file all the same.
        catch (OperationCanceledException) when (apply.Request.IsCancellationRequested) { }
        // No answer in time says nothing of the file: how its import ends does.
        catch (TimeoutException) { }
        // Its own words may be of the build: they are not repeated, here or below.
        catch (Exception) { failed = "The Kotlin language server did not take the project's model."; }
        Action? told;
        lock (gate)
        {
            if (!ReferenceEquals(running, apply)) return;
            apply.Answered = true;
            // Refused outright, it reads nothing. Where its import has begun that goes on, and its end would else be taken for the next one's.
            if (failed is not null && !apply.Began) apply.Ended ??= (false, failed);
            told = Settle();
        }
        told?.Invoke();
    }

    /// <summary>Takes a notification of the server's; any may be given. Answers whether it read the file again with nobody asking, and has the model by that or lost it
    /// (<see cref="IsCurrent"/>).</summary>
    public bool Take(JsonElement message)
    {
        if (message.ValueKind != JsonValueKind.Object || !message.TryGetProperty("method", out JsonElement method) || !message.TryGetProperty("params", out JsonElement said) || said.ValueKind != JsonValueKind.Object) return false;
        Action? told = null;
        bool isUnasked = false;
        lock (gate)
        {
            if (closed) return false;
            if (method.ValueEquals("intellij/importLog"))
            {
                if (!said.TryGetProperty("started", out JsonElement started) || started.ValueKind != JsonValueKind.True) return false;
                // An import that began before the server was asked read an older file, or may have.
                if (changing || Asked == 0 || running is { Sent: false }) older++;
                else reading++;
                if (running is { Sent: true }) running.Began = true;
            }
            else if (method.ValueEquals("intellij/workspaceImportState") && Word(said, "phase") == "CANCELLED")
            {
                // Another takes its place, and what that comes to counts. One that was given up before it began was none.
                if (older + reading == 0) return false;
                if (EndOldest() && running is { Ended.Taken: false }) running.Ended = null;
            }
            else if (method.ValueEquals("intellij/workspaceImportState") && End(said) is { } end)
            {
                bool wasBegun = older + reading > 0, isOfFile = !wasBegun || EndOldest();
                if (running is not null)
                {
                    // A folder with no file to read is never begun on.
                    if (!running.Sent || !isOfFile || !running.Began && !end.IsBlocked) return false;
                    running.Ended = (end.Taken, end.Why);
                    told = Settle();
                }
                // Nobody asked for it: the file is the same, but the server may have lost it, or have it after all.
                else if (Asked > 0 && !silent && !changing && isOfFile && (end.Taken ? wasBegun : InForce > 0))
                {
                    (InForce, Problem, isUnasked) = (end.Taken ? Asked : 0, end.Why, true);
                    turn++;
                    since = System.Diagnostics.Stopwatch.GetTimestamp();
                }
            }
        }
        told?.Invoke();
        return isUnasked;
    }

    /// <summary>The import that began first of those that go on has ended. Answers whether it was of the file as it is now.</summary>
    private bool EndOldest()
    {
        bool isOfFile = older == 0;
        if (isOfFile) reading--;
        else older--;
        if (older + reading == 0)
        {
            quiet?.TrySetResult();
            quiet = null;
        }
        return isOfFile;
    }

    /// <summary>How an import of the folder ended, as <c>intellij/workspaceImportState</c> says it; null for another of its words.</summary>
    private (bool Taken, string? Why, bool IsBlocked)? End(JsonElement said)
    {
        if (Word(said, "phase") != "FINISHED" || !said.TryGetProperty("folders", out JsonElement folders) || folders.ValueKind != JsonValueKind.Array) return null;
        JsonElement own = folders.EnumerateArray().FirstOrDefault(one => Word(one, "folderUri") is { } uri && Uri.TryCreate(uri, UriKind.Absolute, out Uri? at) && at.IsFile
            && PathNames.Same(Path.TrimEndingDirectorySeparator(Path.GetFullPath(at.LocalPath)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder))));
        return Word(own, "status") switch
        {
            "BLOCKED" => (false, "The Kotlin language server found no model to read.", true),
            "SUCCESS" when Word(own, "tool") == "json" => (true, null, false),
            null or "SUCCESS" => (false, "The Kotlin language server read something else than the project's model from Wayfarer.", false),
            _ => (false, "The Kotlin language server could not read the project's model.", false),
        };
    }

    /// <summary>Ends the one being read, where all is known of it, and has the one that waits asked for. With the gate held; what is to be told is told after it.</summary>
    private Action? Settle()
    {
        if (running is not { Answered: true, Ended: { } end } apply) return null;
        // It reads the file again already.
        if (!end.Taken && reading > 0) return null;
        Apply? next = waiting;
        (running, waiting) = (next, null);
        if (next is not null) Age();
        // Where a later one was asked for the file may have been that one's already: which of them the server has is not known.
        bool isLast = Asked == apply.Revision;
        InForce = isLast && end.Taken ? apply.Revision : 0;
        since = System.Diagnostics.Stopwatch.GetTimestamp();
        Problem = isLast ? end.Why : null;
        return () =>
        {
            apply.Clock.CancelAfter(Timeout.InfiniteTimeSpan);
            apply.Done.TrySetResult(!isLast ? KotlinApplied.Superseded : end.Taken ? KotlinApplied.InForce : KotlinApplied.Refused);
            if (next is not null) UnawaitedWork.Observe(SendAsync(next));
        };
    }

    /// <summary>A file's text is given to the server, with this version of it.</summary>
    public void Edited(string path, int version)
    {
        lock (gate)
        {
            string file = PathNames.Canonical(path);
            texts[file] = new(version, ++changes, Current ? InForce : 0, texts.TryGetValue(file, out Text before) ? before.Past : -1);
        }
    }

    /// <summary>A file is closed in the server, which reads the disk's from then on and says no version of it.</summary>
    public void Closed(string path)
    {
        lock (gate)
        {
            string file = PathNames.Canonical(path);
            texts[file] = new(null, ++changes, 0, texts.TryGetValue(file, out Text before) ? Math.Max(before.Past, before.Version ?? -1) : -1);
        }
    }

    /// <summary>The number of the last change of a file's text the server was told of; 0 for none, and for no file.</summary>
    public long ChangeOf(string? path)
    {
        if (path is null) return 0;
        lock (gate) return texts.GetValueOrDefault(PathNames.Canonical(path)).Change;
    }

    /// <summary>The version of a file's text that the server has; null for one it was given none of.</summary>
    public int? VersionOf(string path)
    {
        lock (gate) return texts.GetValueOrDefault(PathNames.Canonical(path)).Version;
    }

    /// <summary>Whether what the server says of a file without being asked is to be shown: it has the model last asked for, and what it says is of
    /// the text the file has now. Of a file it was given no text of, it says no version.</summary>
    public bool Shows(string path, int? version)
    {
        lock (gate) return Current && version == texts.GetValueOrDefault(PathNames.Canonical(path)).Version;
    }

    /// <summary>Whether what is shown of a file (<see cref="Shows"/>) can only be of the model in force: its text was given to the server since. Else the server
    /// may have said it late, by the model before or by none, of the same text, or of another that had the same version when the file was open before; only what it is asked now tells.</summary>
    public bool IsSure(string path)
    {
        lock (gate) return Current && texts.TryGetValue(PathNames.Canonical(path), out Text text) && text.By == InForce && text.Version > text.Past;
    }

    /// <summary>Asks the server something of a file, or of the project where that is null, and has the answer only where it is of the model last asked for and
    /// of the text the file had throughout: not so where the server has none, or either changed meanwhile, which gives the question up. A failure is
    /// no answer either where one of them changed.</summary>
    public async Task<(bool IsCurrent, T? Answer)> AskAsync<T>(string? path, Func<CancellationToken, Task<T>> ask, CancellationToken cancel)
    {
        long text = ChangeOf(path);
        CancellationTokenSource by;
        long mine;
        lock (gate)
        {
            if (!Current) return (false, default);
            (by, mine) = (answers, turn);
        }
        bool IsStill()
        {
            long now = ChangeOf(path);
            lock (gate) return Current && turn == mine && now == text;
        }
        using CancellationTokenSource either = CancellationTokenSource.CreateLinkedTokenSource(cancel, by.Token);
        T answer;
        try { answer = await ask(either.Token).ConfigureAwait(false); }
        catch (Exception) when (!cancel.IsCancellationRequested && !IsStill()) { return (false, default); }
        return IsStill() ? (true, answer) : (false, default);
    }

    /// <summary>The server is let go: nothing of it is shown any more, and what waits for it ends.</summary>
    public void Close()
    {
        Apply?[] ending;
        CancellationTokenSource old;
        lock (gate)
        {
            if (closed) return;
            (closed, InForce, old) = (true, 0, answers);
            ending = [running, waiting];
            (running, waiting) = (null, null);
            quiet?.TrySetResult();
        }
        old.Cancel();
        foreach (Apply apply in ending.OfType<Apply>())
        {
            apply.Clock.CancelAfter(Timeout.InfiniteTimeSpan);
            apply.Done.TrySetResult(KotlinApplied.Superseded);
            // Nobody waits for its answer any more.
            apply.Request.Cancel();
        }
    }

    private static string? Word(JsonElement of, string name) =>
        of.ValueKind == JsonValueKind.Object && of.TryGetProperty(name, out JsonElement word) && word.ValueKind == JsonValueKind.String ? word.GetString() : null;
}
