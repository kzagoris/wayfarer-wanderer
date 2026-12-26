using Passenger.Core;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App;

// The Kotlin server and the model it is given of the project: started and given anew with it, and what is shown of that.
public sealed partial class EditorWindow
{
    /// <summary>The Kotlin server to start in place of the installed one; for tests.</summary>
    internal Func<KotlinServerInstall>? KotlinServer { get; set; }

    /// <summary>Where its models are written and how long it may take over one, where that is not as usual; for tests.</summary>
    internal KotlinModelOptions? KotlinModelOptions { get; set; }

    /// <summary>Why the Kotlin server could not be started for want of a model, and of which project that was: the next one read starts it.</summary>
    private (KotlinAnswerNotCurrentException Why, WorkspaceSnapshot? Of)? kotlinWithoutModel;

    /// <summary>The project as it was when a server that said nothing of its model was replaced, which is done once: not again until the project is read again, or a server takes its model.</summary>
    private WorkspaceSnapshot? kotlinReplacedFor;

    /// <summary>The same where builds are linked: the models of all of them.</summary>
    private JavaModels? kotlinReplacedForAll;

    /// <summary>The imports accepted by then: a project read again to the very same model was read again all the same.</summary>
    private ImportsTaken? kotlinReplacedAt;

    /// <summary>What was last said of the Kotlin the server does not have.</summary>
    private string? kotlinLeftOut;

    /// <summary>Says what the model in force leaves out, once: not again with each model that leaves out the same, and no longer once one leaves out nothing.</summary>
    private void SayWhatKotlinLeavesOut(string? now)
    {
        if (now == kotlinLeftOut) return;
        if (kotlinLeftOut is { } before && StatusText == before) StatusText = null;
        kotlinLeftOut = now;
        if (now is not null) StatusText = now;
    }

    private JvmLanguageSession Following(JvmLanguageSession session)
    {
        session.KotlinModelChanged += () => Shell.UiThread.Post(() =>
        {
            if (languageSession != session || closing) return;
            if (session.KotlinState is { IsWorking: false, InForce: > 0 } state) SayWhatKotlinLeavesOut(state.LeftOut);
            LanguageServerChanged();
            ReplaceSilentKotlin();
        });
        return session;
    }

    /// <summary>The folder is left: nothing of its Kotlin server is shown any more. Done once the model's file is gone.</summary>
    private Task LetKotlinModelGo()
    {
        (kotlinWithoutModel, kotlinReplacedFor, kotlinReplacedForAll, kotlinReplacedAt) = (null, null, null, null);
        SayWhatKotlinLeavesOut(null);
        return languageSession?.CloseKotlinModelAsync().AsTask() ?? Task.CompletedTask;
    }

    /// <summary>The project was read: a Kotlin server that was wanted, and had no model to start with, starts now.</summary>
    private void StartKotlinWithItsModel()
    {
        if (kotlinWithoutModel is null || Session is not { IsTrusted: true } session || !HasModelFor(session, "kotlin")) return;
        kotlinWithoutModel = null;
        StartLanguageServerAfterInstall("kotlin");
    }

    /// <summary>A Kotlin server could not be started for want of a model. Where the project was read again meanwhile that one is tried, and no other until the next.</summary>
    private void KotlinNotStarted(KotlinAnswerNotCurrentException none, CancellationToken lifetime)
    {
        kotlinWithoutModel = (none, none.Of);
        if (!LanguageSession.KotlinHasNewerSince(none)) return;
        // Once this start is over.
        Shell.UiThread.Post(() =>
        {
            if (!lifetime.IsCancellationRequested && kotlinWithoutModel is { } now && now.Why == none) StartKotlinWithItsModel();
        });
    }

    /// <summary>A server that did not say what became of its model is given no other: a new one takes its place, once for each time the project is read. That one may be as silent, and then it is
    /// left at what the status bar says.</summary>
    private void ReplaceSilentKotlin()
    {
        if (languageSession?.KotlinState is not { IsWorking: false } state) return;
        if (state is { InForce: > 0, IsStale: false }) (kotlinReplacedFor, kotlinReplacedForAll) = (null, null);
        if (state.NeedsRestart && Session is { IsTrusted: true } && languageClients.GetValueOrDefault("kotlin") is { HasGivenModel: true, HasExited: false } client)
            UnawaitedWork.Observe(ReplaceKotlinAsync(client, semanticLifetime.Token));
    }

    private Task ReplaceKotlinAsync(JvmLanguageClient client, CancellationToken token)
    {
        ImportsTaken? taken = Session?.Linked.Taken;
        bool isReadAgain = taken is not null && kotlinReplacedAt?.IsSame(taken) != true;
        if (Session?.Linked.JavaModels is { } all)
        {
            if (!isReadAgain && kotlinReplacedForAll?.IsSame(all) == true) return Task.CompletedTask;
            kotlinReplacedForAll = all;
        }
        else if (Session?.Snapshot is { } now)
        {
            if (!isReadAgain && ReferenceEquals(now, kotlinReplacedFor)) return Task.CompletedTask;
            kotlinReplacedFor = now;
        }
        kotlinReplacedAt = taken;
        return RestartKotlinAsync(client, token);
    }

    private void KotlinStarted(JvmLanguageClient client, CancellationToken lifetime)
    {
        kotlinWithoutModel = null;
        // It may have said nothing for too long before it was the window's.
        Shell.UiThread.Post(() =>
        {
            if (!lifetime.IsCancellationRequested) ReplaceSilentKotlin();
        });
        // The project was read again while the server started. Once this start is over: a new server may have to take its place.
        if (LanguageSession.KotlinIsBehind(client))
            Shell.UiThread.Post(() =>
            {
                if (!lifetime.IsCancellationRequested && LanguageSession.KotlinIsBehind(client)) UnawaitedWork.Observe(ReloadKotlinAsync(client, Session?.Snapshot, lifetime));
            });
    }

    /// <summary>A linked build came, went or is another by now: a running Kotlin server is given the models of those there are, and one that had none to start with starts. A build that
    /// only could not be read again changes nothing.</summary>
    private void KotlinFollowsLinks(ProjectSession session)
    {
        // One that starts looks for itself once it has (KotlinStarted).
        if (!session.IsTrusted || startingClients.TryGetValue("kotlin", out Task<JvmLanguageClient>? starting) && !starting.IsCompleted) return;
        if (languageClients.GetValueOrDefault("kotlin") is { HasExited: false } kotlin)
        {
            if (LanguageSession.KotlinIsBehind(kotlin)) UnawaitedWork.Observe(ReloadKotlinAsync(kotlin, session.Snapshot, semanticLifetime.Token));
        }
        else if (kotlinWithoutModel is { } none && LanguageSession.KotlinHasNewerSince(none.Why))
        {
            StartKotlinWithItsModel();
        }
    }

    /// <summary>Has the Kotlin server answer by the project as it was read now, by a new server where the running one cannot: once, whatever becomes of that.</summary>
    private async Task ReloadKotlinAsync(JvmLanguageClient client, WorkspaceSnapshot? snapshot, CancellationToken token)
    {
        try
        {
            if (await LanguageSession.ReloadKotlinAsync(client, snapshot, token)) await (client.HasGivenModel && LanguageSession.KotlinRoute.IsGiven ? ReplaceKotlinAsync(client, token) : RestartKotlinAsync(client, token));
        }
        catch (ObjectDisposedException) when (token.IsCancellationRequested) { }
    }

    private async Task RestartKotlinAsync(JvmLanguageClient client, CancellationToken token)
    {
        if (token.IsCancellationRequested || closing || languageClients.GetValueOrDefault("kotlin") != client) return;
        JvmLanguageClient next;
        try { next = await StartedClientAsync("kotlin", restart: true); }
        // The state of the server says so, and what starts one next.
        catch (Exception error) when (error is KotlinAnswerNotCurrentException or KotlinLanguageServerUnusableException or UntrustedFolderException) { return; }
        if (!token.IsCancellationRequested) await SyncOpenSourcesForClientAsync(next, "kotlin", token);
    }

    /// <summary>A build ended: the Kotlin server is told of the folders and classes it waited for.</summary>
    private async Task TakeKotlinBuiltAsync()
    {
        CancellationToken token = semanticLifetime.Token;
        try
        {
            if (languageSession is { } session && await session.TakeBuiltAsync(token) && languageClients.GetValueOrDefault("kotlin") is { } client) await ReplaceKotlinAsync(client, token);
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>The words for an answer the Kotlin server has not to give yet, which is not that it found nothing; null for any other failure.</summary>
    private static string? NotYet(Exception error) => (error as KotlinAnswerNotCurrentException)?.Message;

    /// <summary>What a person asked of a language server. Where the Kotlin server has no answer yet, the status bar says so while it is <paramref name="stillAsked"/>, and nothing was answered.</summary>
    private async Task<(bool Answered, T? Answer)> AnsweredAsync<T>(Task<T> asking, Func<bool> stillAsked)
    {
        try { return (true, await asking); }
        catch (KotlinAnswerNotCurrentException none)
        {
            if (stillAsked()) StatusText = none.Message;
            return (false, default);
        }
    }

    /// <summary>Why the problems of Kotlin files are not known, where that is for want of a model; null where they are, or nobody asked for them.</summary>
    internal string? WhyNoKotlinProblems => kotlinWithoutModel is { } none ? none.Why.Message
        : languageSession is { } session && session.Running("kotlin") is { HasGivenModel: true } && session.KotlinState is { InForce: 0 } state
            ? state.IsWorking ? "The Kotlin language server is reading the project." : state.Reason ?? "The Kotlin language server has no model of the project."
        : null;

    /// <summary>Why an agent's list of problems has none of Kotlin files: there is no model to know them by, or an older one than the project's. Null where neither is so.</summary>
    internal string? WhyKotlinProblemsAreLeftOut => WhyNoKotlinProblems ?? languageSession?.Running("kotlin")?.WhyNotNewest;

    /// <summary>What of the project the last import could not read, as the Kotlin server has it; null where it read all.</summary>
    internal static string? KotlinIsPartlyOld(WorkspaceSnapshot snapshot) =>
        snapshot.IsPartlyOld || snapshot.Modules.Any(module => module.Platforms is { IsRetained: true }) ? "Part of the project could not be read, so it has that as an earlier import had it."
        // That no Android variant is selected is said of what is left out.
        : snapshot.Modules.Any(module => module.Platforms is { } platforms && platforms.Problems.Any(problem => problem != platforms.Android?.Unselected)) ? "Not all of what the project's Kotlin is compiled for could be read."
        : null;

    /// <summary>What there is to say of the Kotlin server's model while it runs: null where it has the newest and nothing is to be said of it.</summary>
    private (string? State, string Tip)? KotlinServerState(string name)
    {
        if (LanguageSession.KotlinRoute is { IsGiven: false } route) return Session is null ? null : (null, $"{name}: the language server is ready. {route.Why}{(route.LeftOut is { } links ? " " + links : "")}");
        if (LanguageSession.KotlinState is not { } state) return null;
        if (state.IsWorking) return ("Importing…", $"{name}: the language server is reading the project");
        string why = (state.Reason is { } reason ? " " + reason : "") + (state is { InForce: > 0, LeftOut: { } left } ? " " + left : "");
        string? older = Session is not { IsImporting: false } session ? null
            : session.IsStale ? "The project's last import failed, so it answers by the one before."
            : session.Snapshot is { } now ? KotlinIsPartlyOld(now) : null;
        return state.InForce == 0 ? ("No model", $"{name}: the language server has no model of the project.{why}")
            : state.IsStale ? ("Out of date", $"{name}: the language server answers by an older model of the project.{why}")
            : older is not null ? ("Out of date", $"{name}: the language server is ready. {older}{why}")
            : why.Length > 0 ? (null, $"{name}: the language server is ready.{why}")
            : null;
    }
}
