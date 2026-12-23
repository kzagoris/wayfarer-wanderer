using Passenger.Core;

namespace WayfarerWanderer.Jvm;

/// <summary>How a session keeps its Kotlin server's model.</summary>
/// <param name="Longest">How long a server may take over one model; as usual where null.</param>
/// <param name="Parent">The folder the models are written under; the usual one where null.</param>
public sealed record KotlinModelOptions(TimeSpan? Longest = null, string? Parent = null)
{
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
                    kotlinModel = new(() => new KotlinWorkspaceExport(root, KotlinModelOptions?.Parent), KotlinModelOptions?.Longest, () => KotlinRoute.IsGiven ? imports?.Hold() : null);
                    WorkspaceTrust.Changed += OnTrustChanged;
                    kotlinModel.Changed += () => KotlinModelChanged?.Invoke();
                }
                return kotlinModel;
            }
        }
    }

    private void OnTrustChanged(object? sender, EventArgs e)
    {
        if (WorkspaceTrust.Trusts(root)) return;
        KotlinModelLifecycle? models;
        lock (modelGate) models = modelClosed ? null : kotlinModel;
        models?.Distrust();
    }

    /// <summary>What the Kotlin server has of the project's model; null where it was never to be given one.</summary>
    public KotlinModelState? KotlinState { get { lock (modelGate) return kotlinModel?.State; } }

    /// <summary>Told, on any thread, as <see cref="KotlinState"/> is another.</summary>
    public event Action? KotlinModelChanged;

    /// <summary>By which route the Kotlin server has the project as it is known now.</summary>
    public KotlinModelRoute KotlinRoute => KotlinModelRoute.Of(imports?.State.Current, root);

    /// <summary>Starts the Kotlin server. Where it is given the project's model it waits for an import that is under way, writes the model that came of it, and starts the server with that:
    /// with no model there is no server, and <see cref="KotlinAnswerNotCurrentException"/> says why. A server too old to take one is not started either
    /// (<see cref="KotlinLanguageServerUnusableException"/>). A model accepted while it starts is for the caller to give then (<see cref="KotlinIsBehind"/>).</summary>
    public async Task<JvmLanguageClient> StartKotlinAsync(string? stateFolder, CancellationToken cancel)
    {
        WorkspaceTrust.Check(root);
        cancel.ThrowIfCancellationRequested();
        KotlinServerInstall install = KotlinServer?.Invoke() ?? KotlinServerInstall.Find();
        try
        {
            while (true)
            {
                cancel.ThrowIfCancellationRequested();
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
                WorkspaceImportSession.ModelHold? hold = imports?.Hold();
                KotlinModelLifecycle models = KotlinModel;
                await models.GiveAsync(hold, cancel: cancel).ConfigureAwait(false);
                // Read again as it was written: that one is the model to start with.
                if (hold?.End == HoldEnd.Replaced) continue;
                try { return await JvmLanguageClient.StartAsync(root, "kotlin", new(install, route, models), cancel, hold?.Snapshot, stateFolder).ConfigureAwait(false); }
                catch (KotlinAnswerNotCurrentException none)
                {
                    none.Of = hold?.Snapshot ?? known;
                    throw;
                }
            }
        }
        catch (ObjectDisposedException) when (cancel.IsCancellationRequested) { throw new OperationCanceledException(cancel); }
    }

    /// <summary>Whether the project was read again since a start of the Kotlin server failed that was to have the model of <paramref name="tried"/>.</summary>
    public bool KotlinHasNewerThan(WorkspaceSnapshot? tried) => imports?.State.Current is { } now && !ReferenceEquals(now, tried);

    /// <summary>Whether a Kotlin server that just started has an older project than there is now, or one by another route. One that reads the folder itself is told by its reloads alone.</summary>
    public bool KotlinIsBehind(JvmLanguageClient client) => imports?.State.Current is { } now && !ReferenceEquals(now, client.Snapshot) && (client.HasGivenModel || KotlinRoute.IsGiven);

    /// <summary>Has a running Kotlin server answer by the project as it is now: given its model, or told to read the folder again. Answers whether only a new server can.</summary>
    public async Task<bool> ReloadKotlinAsync(JvmLanguageClient client, WorkspaceSnapshot snapshot, CancellationToken cancel)
    {
        bool isGiven = KotlinModelRoute.Of(snapshot, root).IsGiven;
        if (isGiven != client.HasGivenModel) return true;
        await client.ReloadModelAsync(snapshot, cancel).ConfigureAwait(false);
        return isGiven && (await KotlinModel.GiveAsync(imports?.Hold(), cancel: cancel).ConfigureAwait(false)).NeedsRestart;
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
