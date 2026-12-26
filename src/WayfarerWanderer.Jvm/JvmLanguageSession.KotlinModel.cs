using Passenger.Core;

namespace WayfarerWanderer.Jvm;

/// <summary>How a session keeps its Kotlin server's model.</summary>
/// <param name="Longest">How long a server may take over one model; as usual where null.</param>
/// <param name="Parent">The folder the models are written under; the usual one where null.</param>
public sealed record KotlinModelOptions(TimeSpan? Longest = null, string? Parent = null)
{
    /// <summary>How long a start waits for linked builds that are read for the first time: one that hangs keeps no server from the others, whose model it is given once it is read.</summary>
    public TimeSpan Patience { get; init; } = TimeSpan.FromSeconds(20);

    public TimeSpan? Longest { get; } = Longest is not { } given || given > TimeSpan.Zero && given <= TimeSpan.FromHours(1) ? Longest
        : throw new ArgumentOutOfRangeException(nameof(Longest), Longest, "A server may take over one model for some time, up to an hour.");
}

// The Kotlin server and the project's model: by which route it has it, and when it is given it.
public sealed partial class JvmLanguageSession
{
    private readonly WorkspaceImportSession? imports;
    private readonly Lock modelGate = new();
    private KotlinModelLifecycle? kotlinModel;
    private bool modelClosed;

    /// <summary>The imports accepted by now.</summary>
    private ImportsTaken? Taken => Linked is { } all ? all.Taken : imports is { } own ? new([own]) : null;

    /// <summary>The opened folder's build with those linked in it, whose models the Kotlin server has together; null where there is but the one session.</summary>
    public LinkedImports? Linked { get; init; }

    /// <summary>The Kotlin server to start; the installed one by default.</summary>
    public Func<KotlinServerInstall>? KotlinServer { get; init; }

    /// <summary>How its model is kept where that is not as usual; for tests.</summary>
    public KotlinModelOptions? KotlinModelOptions { get; init; }

    /// <summary>The Kotlin server's model, which is this session's and not its client's: a server that takes the place of another goes on with it.</summary>
    internal KotlinModelLifecycle KotlinModel
    {
        get
        {
            lock (modelGate)
            {
                ObjectDisposedException.ThrowIf(modelClosed, this);
                if (kotlinModel is null)
                {
                    kotlinModel = new(() => new KotlinWorkspaceExport(root, KotlinModelOptions?.Parent), KotlinModelOptions?.Longest, () => KotlinRoute.IsGiven ? Held() : null);
                    WorkspaceTrust.Changed += OnTrustChanged;
                    kotlinModel.Changed += () => KotlinModelChanged?.Invoke();
                }
                return kotlinModel;
            }
        }
    }

    private void OnTrustChanged(object? sender, EventArgs e)
    {
        KotlinModelLifecycle? models;
        lock (modelGate) models = modelClosed ? null : kotlinModel;
        if (!WorkspaceTrust.Trusts(root)) models?.Distrust();
        // A linked build lost it: its modules leave the file before anything else is written, and the server goes on with the others'.
        else if (models is { HasGone: true }) UnawaitedWork.Observe(models.GiveAsync(Held()));
    }

    /// <summary>What the Kotlin server has of the project's model; null where it was never to be given one.</summary>
    public KotlinModelState? KotlinState { get { lock (modelGate) return kotlinModel?.State; } }

    /// <summary>Told, on any thread, as <see cref="KotlinState"/> is another.</summary>
    public event Action? KotlinModelChanged;

    /// <summary>By which route the Kotlin server has the project as it is known now.</summary>
    public KotlinModelRoute KotlinRoute => Linked is { HasLinks: true } all ? KotlinModelRoute.Of(all) : KotlinModelRoute.Of(imports?.State.Current, root);

    /// <summary>The models the Kotlin server is to have: those of all builds, which with nothing linked is the opened folder's own.</summary>
    private WorkspaceHold? Held() => Linked is { } all ? all.Hold() : imports?.Hold();

    /// <summary>Whether builds are linked, or were as the server's model was last given.</summary>
    private bool IsLinked
    {
        get
        {
            if (Linked is not { } all) return false;
            lock (modelGate) return all.HasLinks || kotlinModel is { HasLinked: true };
        }
    }

    /// <summary>Starts the Kotlin server. Where it is given the project's model it waits for an import that is under way, writes the model that came of it, and starts the server with that:
    /// with no model there is no server, and <see cref="KotlinAnswerNotCurrentException"/> says why. A server too old to take one is not started either
    /// (<see cref="KotlinLanguageServerUnusableException"/>). A model accepted while it starts is for the caller to give then (<see cref="KotlinIsBehind"/>).</summary>
    public async Task<JvmLanguageClient> StartKotlinAsync(string? stateFolder, CancellationToken cancel)
    {
        WorkspaceTrust.Check(root);
        cancel.ThrowIfCancellationRequested();
        KotlinServerInstall install = KotlinServer?.Invoke() ?? KotlinServerInstall.Find();
        long began = System.Diagnostics.Stopwatch.GetTimestamp();
        ImportsTaken? tried = null;
        try
        {
            while (true)
            {
                cancel.ThrowIfCancellationRequested();
                tried = Taken;
                if (Linked is { HasLinks: true } all && KotlinRoute is { IsGiven: true } shared)
                {
                    if (await StartLinkedAsync(all, shared, install, began, stateFolder, cancel).ConfigureAwait(false) is { } started) return started;
                    continue;
                }
                WorkspaceSnapshot? known = imports?.State.Current;
                KotlinModelRoute route = KotlinModelRoute.Of(known, root);
                if (!route.IsGiven)
                {
                    // What is known may be the project as it was when another tool built it, or none did: the server would import the build itself.
                    if (imports is { IsImporting: true })
                    {
                        await imports.WhenIdleAsync(cancel).ConfigureAwait(false);
                        continue;
                    }
                    if (BuildInputWatcher.HasBuildFile(root))
                        throw new KotlinAnswerNotCurrentException("There is a Gradle or Maven build in the project now that was not read yet. The Kotlin language server starts once it is.") { Of = known };
                }
                if (!route.IsGiven) return await JvmLanguageClient.StartAsync(root, "kotlin", new(install, route, null), cancel, known, stateFolder).ConfigureAwait(false);
                if (KotlinWorkspaceFormat.Refusal(install.Version) is { } refusal) throw new KotlinLanguageServerUnusableException(install.Home, refusal);
                if (imports is { IsImporting: true })
                {
                    // One that failed counts as ended: the model it leaves, if any, is the last good one.
                    await imports.WhenIdleAsync(cancel).ConfigureAwait(false);
                    continue;
                }
                WorkspaceHold? hold = Held();
                KotlinModelLifecycle models = KotlinModel;
                await models.GiveAsync(hold, cancel: cancel).ConfigureAwait(false);
                // Read again as it was written: that one is the model to start with.
                if (hold?.End == HoldEnd.Replaced) continue;
                try { return await JvmLanguageClient.StartAsync(root, "kotlin", new(install, route, models), cancel, hold?.Owners[0].Snapshot, stateFolder).ConfigureAwait(false); }
                catch (KotlinAnswerNotCurrentException none)
                {
                    none.Of = hold?.Owners[0].Snapshot ?? known;
                    throw;
                }
            }
        }
        catch (KotlinAnswerNotCurrentException none)
        {
            none.Taken ??= tried;
            throw;
        }
        catch (ObjectDisposedException) when (cancel.IsCancellationRequested) { throw new OperationCanceledException(cancel); }
    }

    /// <summary>Starts it with the models of all builds. Null where another set of models took their place meanwhile, which is to be started with.</summary>
    private async Task<JvmLanguageClient?> StartLinkedAsync(LinkedImports all, KotlinModelRoute route, KotlinServerInstall install, long began, string? stateFolder, CancellationToken cancel)
    {
        if (KotlinWorkspaceFormat.Refusal(install.Version) is { } refusal) throw new KotlinLanguageServerUnusableException(install.Home, refusal);
        // One wait for builds that are read for the first time, however often this comes here; and time for what is read already to be shown.
        TimeSpan left = (KotlinModelOptions ?? new()).Patience - System.Diagnostics.Stopwatch.GetElapsedTime(began), least = TimeSpan.FromSeconds(1);
        await all.SettledAsync(left > least ? left : least, cancel).ConfigureAwait(false);
        ImportsTaken taken = all.Taken;
        WorkspaceHold? hold = Held();
        KotlinModelLifecycle models = KotlinModel;
        await models.GiveAsync(hold, cancel: cancel).ConfigureAwait(false);
        if (IsPassed(hold)) return null;
        WorkspaceSnapshot? own = OwnOf(hold);
        try { return await JvmLanguageClient.StartAsync(root, "kotlin", new(install, route, models), cancel, own, stateFolder).ConfigureAwait(false); }
        catch (KotlinAnswerNotCurrentException none)
        {
            if (IsPassed(hold)) return null;
            (none.Of, none.Held, none.Taken) = (own, hold, taken);
            throw;
        }
    }

    /// <summary>Whether others took the place of the models held, while the folder is open and trusted.</summary>
    private static bool IsPassed(WorkspaceHold? hold) => hold is not null && hold.End != HoldEnd.None && hold.Over == HoldEnd.None;

    private static WorkspaceSnapshot? OwnOf(WorkspaceHold? hold) => hold?.Owners.FirstOrDefault(owner => owner.Name.Folder is null)?.Snapshot;

    /// <summary>Whether there are other models now than those a start of the Kotlin server failed with, of any build, or one was read again since and found the same: what is on disk of it may be
    /// another.</summary>
    public bool KotlinHasNewerSince(KotlinAnswerNotCurrentException failed)
    {
        ArgumentNullException.ThrowIfNull(failed);
        bool isReadAgain = failed.Taken is { } tried && Taken is { } last && !last.IsSame(tried);
        return Linked is { HasLinks: true } ? Held() is { } now && (isReadAgain || failed.Held is null || !failed.Held.IsSame(now)) : KotlinHasNewerThan(isReadAgain ? null : failed.Of);
    }

    /// <summary>Whether the project was read again since a start of the Kotlin server failed that was to have the model of <paramref name="tried"/>.</summary>
    public bool KotlinHasNewerThan(WorkspaceSnapshot? tried) => imports?.State.Current is { } now && !ReferenceEquals(now, tried);

    /// <summary>Whether a Kotlin server that just started has an older project than there is now, or one by another route, or was given its model before a build was read again. One that reads the folder itself
    /// is told by its reloads alone.</summary>
    public bool KotlinIsBehind(JvmLanguageClient client)
    {
        ArgumentNullException.ThrowIfNull(client);
        if (!IsLinked) return imports?.State.Current is { } now && (!ReferenceEquals(now, client.Snapshot) && (client.HasGivenModel || KotlinRoute.IsGiven) || client.HasGivenModel && KotlinModel.IsReadSince);
        return !client.HasGivenModel ? KotlinRoute.IsGiven : Held() is { } held ? !KotlinModel.WasGiven(held) || KotlinModel.IsReadSince : KotlinModel.HasLinked;
    }

    /// <summary>Has a running Kotlin server answer by the project as it is now: given its model, or told to read the folder again. Answers whether only a new server can.</summary>
    /// <param name="client">The server.</param>
    /// <param name="snapshot">The model of the opened folder's own build; null where it has none.</param>
    /// <param name="cancel">Gives it up.</param>
    public async Task<bool> ReloadKotlinAsync(JvmLanguageClient client, WorkspaceSnapshot? snapshot, CancellationToken cancel)
    {
        ArgumentNullException.ThrowIfNull(client);
        if (IsLinked) return await ReloadLinkedAsync(client, snapshot, cancel).ConfigureAwait(false);
        if (snapshot is null) return false;
        bool isGiven = KotlinModelRoute.Of(snapshot, root).IsGiven;
        if (isGiven != client.HasGivenModel) return true;
        await client.ReloadModelAsync(snapshot, cancel).ConfigureAwait(false);
        return isGiven && (await KotlinModel.GiveAsync(Held(), cancel: cancel).ConfigureAwait(false)).NeedsRestart;
    }

    /// <summary>The same where builds are linked or were: once for each set of models and each time one of the builds was read, whoever comes with it, and not for a build that only could
    /// not be read again.</summary>
    private async Task<bool> ReloadLinkedAsync(JvmLanguageClient client, WorkspaceSnapshot? snapshot, CancellationToken cancel)
    {
        WorkspaceHold? hold = Held();
        if (hold is null)
        {
            // The last went: the server stays and has nothing, as with a project that has no model.
            if (client.HasGivenModel && KotlinModel.HasLinked) await KotlinModel.GiveAsync(null, cancel: cancel).ConfigureAwait(false);
            return false;
        }
        bool isGiven = KotlinRoute.IsGiven;
        if (isGiven != client.HasGivenModel) return true;
        if (snapshot is not null && !ReferenceEquals(snapshot, client.Snapshot)) await client.ReloadModelAsync(snapshot, cancel).ConfigureAwait(false);
        // One that is not shown yet is told of as it is (LinkedImports.LinksChanged).
        if (!isGiven || IsPassed(hold)) return false;
        if (!KotlinModel.WasGiven(hold)) return (await KotlinModel.GiveAsync(hold, cancel: cancel).ConfigureAwait(false)).NeedsRestart;
        // The same is looked at once what is under way with it is over, and not in its place.
        await KotlinModel.WhenIdleAsync(cancel).ConfigureAwait(false);
        if (KotlinModel.IsReadSince) return (await KotlinModel.GiveAsync(hold, cancel: cancel).ConfigureAwait(false)).NeedsRestart;
        return KotlinModel.State.NeedsRestart;
    }

    /// <summary>After a build, however it ended: where it made what the Kotlin server's model waits for, gives it that model again. Answers whether only a new server can have it.</summary>
    public async Task<bool> TakeBuiltAsync(CancellationToken cancel)
    {
        KotlinModelLifecycle? models;
        lock (modelGate) models = modelClosed ? null : kotlinModel;
        return models is not null && !models.State.NeedsRestart && (await models.TakeWhatWasMadeAsync(cancel).ConfigureAwait(false)).NeedsRestart;
    }

    /// <summary>Ends what is under way with the Kotlin server's model and removes its file.</summary>
    public ValueTask CloseKotlinModelAsync()
    {
        KotlinModelLifecycle? last;
        lock (modelGate) (last, modelClosed) = (kotlinModel, true);
        WorkspaceTrust.Changed -= OnTrustChanged;
        return last?.DisposeAsync() ?? ValueTask.CompletedTask;
    }
}
