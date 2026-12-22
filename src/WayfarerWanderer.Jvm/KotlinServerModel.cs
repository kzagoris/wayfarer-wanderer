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
/// asked for ended well. A server that never says how one ended is given no other, as a late word of it would be taken for the next's: it is to be started again.</para>
/// <para>What is said of a file is shown where it is of the model last asked for and of the text the file has now (<see cref="Shows"/>,
/// <see cref="AskAsync"/>). A notification names the version of the text and no model: what comes before the import has ended is the old model's,
/// and what comes after it is taken to be the new one's.</para>
/// Its caller tells it the server's notifications in the order they came. Any thread.
/// </summary>
/// <param name="folder">The folder of the <c>workspace.json</c> the server was started with.</param>
/// <param name="reload">Asks the server to read the file again; done once it has answered.</param>
/// <param name="longest">How long the server may take over one model; five minutes when null.</param>
internal sealed class KotlinServerModel(string folder, Func<CancellationToken, Task> reload, TimeSpan? longest = null)
{
    private const string Silent = "The Kotlin language server did not say what became of the project's model. It has to be started again.";

    private sealed class Apply(long revision)
    {
        public long Revision => revision;

        /// <summary>Whether the server was asked for it; whether that was answered, or will not be; whether an import began since; and how that ended.</summary>
        public bool Sent { get; set; }
        public bool Answered { get; set; }
        public bool Reading { get; set; }
        public (bool Taken, string? Why)? Ended { get; set; }

        public CancellationTokenSource Request { get; } = new();
        public CancellationTokenSource Clock { get; } = new();
        public TaskCompletionSource<KotlinApplied> Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private readonly Lock gate = new();
    private readonly Dictionary<string, int> texts = new(PathNames.Comparer);
    private Apply? running, waiting;
    private CancellationTokenSource answers = new();
    private bool closed, silent;

    /// <summary>The revision last asked for.</summary>
    public long Asked { get; private set; }

    /// <summary>The revision the server answers by; 0 for none, as after one it refused, and where that is not known.</summary>
    public long InForce { get; private set; }

    /// <summary>Why the server has not the model last asked for; null while it reads it and once it has it.</summary>
    public string? Problem { get; private set; }

    /// <summary>Whether what the server says now is of the model last asked for. One asked for and given up is asked for again to be.</summary>
    public bool IsCurrent { get { lock (gate) return Current; } }

    private bool Current => !closed && running is null && Asked > 0 && InForce == Asked;

    /// <summary>The server is about to be started with the file, which has this revision: it reads it with no request.</summary>
    public Task<KotlinApplied> StartAsync(long revision)
    {
        Apply apply = new(revision) { Sent = true, Answered = true };
        lock (gate)
        {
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
            (old, answers) = (answers, new());
            isFirst = running is null;
            if (isFirst) running = apply;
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
            }
            apply.Done.TrySetResult(KotlinApplied.Refused);
            next?.Done.TrySetResult(KotlinApplied.Refused);
        });
        apply.Clock.CancelAfter(longest ?? TimeSpan.FromMinutes(5));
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
        catch (Exception error) { failed = "The Kotlin language server did not take the project's model: " + TextCuts.To(Secrets.WithoutAny(error.Message), 301); }
        Action? told;
        lock (gate)
        {
            if (!ReferenceEquals(running, apply)) return;
            apply.Answered = true;
            // Refused outright, it reads nothing.
            if (failed is not null) apply.Ended = (false, failed);
            told = Settle();
        }
        told?.Invoke();
    }

    /// <summary>Takes a notification of the server's; any may be given.</summary>
    public void Take(JsonElement message)
    {
        if (message.ValueKind != JsonValueKind.Object || !message.TryGetProperty("method", out JsonElement method) || !message.TryGetProperty("params", out JsonElement said) || said.ValueKind != JsonValueKind.Object) return;
        Action? told = null;
        lock (gate)
        {
            if (method.ValueEquals("intellij/importLog"))
            {
                // An import that began before the server was asked read an older file, or may have.
                if (said.TryGetProperty("started", out JsonElement started) && started.ValueKind == JsonValueKind.True && running is { Sent: true }) running.Reading = true;
            }
            else if (method.ValueEquals("intellij/workspaceImportState") && End(said) is { } end)
            {
                if (running is not null)
                {
                    if (!running.Sent) return;
                    // A folder with no file to read is never begun on.
                    if (!running.Reading && !end.IsBlocked) return;
                    running.Ended = (end.Taken, end.Why);
                    told = Settle();
                }
                // Nobody asked for it: the file is the same, but the server may have lost it.
                else if (!end.Taken && Asked > 0) (InForce, Problem) = (0, end.Why);
            }
        }
        told?.Invoke();
    }

    /// <summary>How an import of the folder ended, as <c>intellij/workspaceImportState</c> says it; null for another of its words.</summary>
    private (bool Taken, string? Why, bool IsBlocked)? End(JsonElement said)
    {
        if (Word(said, "phase") != "FINISHED" || !said.TryGetProperty("folders", out JsonElement folders) || folders.ValueKind != JsonValueKind.Array) return null;
        JsonElement own = folders.EnumerateArray().FirstOrDefault(one => Word(one, "folderUri") is { } uri && Uri.TryCreate(uri, UriKind.Absolute, out Uri? at) && at.IsFile
            && PathNames.Same(Path.TrimEndingDirectorySeparator(Path.GetFullPath(at.LocalPath)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder))));
        string? status = Word(own, "status"), message = Word(own, "message") is { } words ? TextCuts.To(Secrets.WithoutAny(words), 301) : null;
        return status switch
        {
            "BLOCKED" => (false, $"The Kotlin language server found no model to read ({message}).", true),
            "SUCCESS" when Word(own, "tool") == "json" => (true, null, false),
            null or "SUCCESS" => (false, "The Kotlin language server read something else than the project's model from Wayfarer.", false),
            _ => (false, $"The Kotlin language server could not read the project's model: {message ?? status}", false),
        };
    }

    /// <summary>Ends the one being read, where all is known of it, and has the one that waits asked for. With the gate held; what is to be told is told after it.</summary>
    private Action? Settle()
    {
        if (running is not { Answered: true, Ended: { } end } apply) return null;
        Apply? next = waiting;
        (running, waiting) = (next, null);
        // Where a later one was asked for the file may have been that one's already: which of them the server has is not known.
        bool isLast = Asked == apply.Revision;
        InForce = isLast && end.Taken ? apply.Revision : 0;
        Problem = isLast ? end.Why : null;
        return () =>
        {
            apply.Clock.CancelAfter(Timeout.InfiniteTimeSpan);
            apply.Done.TrySetResult(!isLast ? KotlinApplied.Superseded : end.Taken ? KotlinApplied.InForce : KotlinApplied.Refused);
            if (next is not null) UnawaitedWork.Observe(SendAsync(next));
        };
    }

    /// <summary>A file's text was given to the server, with this version of it.</summary>
    public void Edited(string path, int version)
    {
        lock (gate) texts[PathNames.Canonical(path)] = version;
    }

    /// <summary>Whether what the server says of a file without being asked is to be shown: it has the model last asked for, and what it says is of
    /// the text the file has now. Of a file it was given no text of, it says no version.</summary>
    public bool Shows(string path, int? version)
    {
        lock (gate) return Current && (texts.TryGetValue(PathNames.Canonical(path), out int text) ? version == text : version is null);
    }

    /// <summary>Asks the server something of a file, and has the answer only where it is of the model last asked for and of the text the file had
    /// throughout: not so where the server has none, or either changed meanwhile, which gives the question up.</summary>
    public async Task<(bool IsCurrent, T? Answer)> AskAsync<T>(string path, Func<CancellationToken, Task<T>> ask, CancellationToken cancel)
    {
        string file = PathNames.Canonical(path);
        CancellationTokenSource by;
        int text;
        lock (gate)
        {
            if (!Current) return (false, default);
            (by, text) = (answers, texts.GetValueOrDefault(file));
        }
        using CancellationTokenSource either = CancellationTokenSource.CreateLinkedTokenSource(cancel, by.Token);
        T answer;
        try { answer = await ask(either.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (by.IsCancellationRequested && !cancel.IsCancellationRequested) { return (false, default); }
        lock (gate) return Current && ReferenceEquals(by, answers) && texts.GetValueOrDefault(file) == text ? (true, answer) : (false, default);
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
        }
        old.Cancel();
        foreach (Apply apply in ending.OfType<Apply>())
        {
            apply.Clock.CancelAfter(Timeout.InfiniteTimeSpan);
            apply.Done.TrySetResult(KotlinApplied.Superseded);
        }
    }

    private static string? Word(JsonElement of, string name) =>
        of.ValueKind == JsonValueKind.Object && of.TryGetProperty(name, out JsonElement word) && word.ValueKind == JsonValueKind.String ? word.GetString() : null;
}
