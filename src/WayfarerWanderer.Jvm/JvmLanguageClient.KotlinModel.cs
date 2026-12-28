using System.Text.Json;
using Passenger.Core;

namespace WayfarerWanderer.Jvm;

/// <summary>There is no answer of a Kotlin server's to show: it has no model of the project, or the file changed while it was asked. It is not that it found nothing.</summary>
public sealed class KotlinAnswerNotCurrentException(string why) : InvalidOperationException(why)
{
    /// <summary>Of a server that was not started: the project it was to be started with; null where there was none.</summary>
    public WorkspaceSnapshot? Of { get; internal set; }

    /// <summary>The same where builds are linked: the models of all of them.</summary>
    internal WorkspaceHold? Held { get; set; }

    /// <summary>The imports there were as it was tried.</summary>
    internal ImportsTaken? Taken { get; set; }
}

// The Kotlin server that is given Wayfarer's model: what it says is told to the model's owner, and passed on only where it is of the newest model and text.
public sealed partial class JvmLanguageClient
{
    private static readonly TimeSpan LongestAnswer = TimeSpan.FromMinutes(3), AskedAgain = TimeSpan.FromMilliseconds(250);

    private KotlinModelLifecycle? models;
    private KotlinServerModel? answering;
    private TimeSpan settling, firstLook;

    /// <summary>Done once the server says that its first look through the project is over; and when it was first asked with a model, 0 before.</summary>
    private readonly TaskCompletionSource looked = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private long firstAsked;

    private const int MostTries = 3;

    /// <summary>How long the Kotlin server may take to read one message: one that reads nothing for so long is stopped, as whoever sends it something would wait for ever.</summary>
    internal TimeSpan LongestSend { get; set; } = TimeSpan.FromMinutes(1);

    private async Task SentToKotlinAsync(Task sending, CancellationToken cancel)
    {
        Task<bool> sent = SentInTimeAsync(sending);
        // Given up by its sender, a message that was begun is finished all the same, or the server is stopped.
        if (!await sent.WaitAsync(cancel).ConfigureAwait(false)) throw new IOException("The Kotlin language server read nothing for too long, and was stopped.");
        await sending.ConfigureAwait(false);
    }

    private async Task<bool> SentInTimeAsync(Task sending)
    {
        try { await sending.WaitAsync(LongestSend).ConfigureAwait(false); }
        catch (TimeoutException) when (!sending.IsCompleted)
        {
            UnawaitedWork.Observe(sending.ContinueWith(late => _ = late.Exception, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default));
            transport.Kill();
            return false;
        }
        catch (Exception)
        {
            // Whoever sent it has that from the sending itself.
        }
        return true;
    }

    /// <summary>The words for an error of the Kotlin server's, which may have repeated a build's: its number alone is kept.</summary>
    private static string KotlinFailure(JsonElement error) => error.ValueKind == JsonValueKind.Object && error.TryGetProperty("code", out JsonElement code) && code.TryGetInt32(out int number)
        ? $"The Kotlin language server could not do that (error {number})." : "The Kotlin language server could not do that.";

    /// <summary>The files something was published of that may be of an earlier model or text, with the version it named and how often the server was asked in vain what is so.</summary>
    private readonly Dictionary<string, (int? Version, int Tries)> doubtful = new(PathNames.Comparer);

    /// <summary>What the diagnostics last known of each file are of.</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, JvmAnswerMark> saidOf = new(PathNames.Comparer);
    private bool isAskingDoubtful;
    private long shownModel, lastModel;

    /// <summary>Has this server, which is about to be told to initialize, answer by the session's model. To be asked before <c>initialize</c>, which is then to carry
    /// <see cref="ModelOptions"/>. Answers why it cannot, in words: then it is not to be started. Null where it is.</summary>
    internal async Task<string?> FollowModelAsync(KotlinModelLifecycle lifecycle, string? version, CancellationToken cancel, TimeSpan settling = default, TimeSpan firstLook = default)
    {
        (KotlinServerModel? server, string? why) = await lifecycle.ConnectAsync(version,
            given => RequestAsync("intellij/reloadWorkspace", new { initializationOptions = ModelOptions() }, given, LongestAnswer), cancel).ConfigureAwait(false);
        if (server is null) return why ?? "There is no model of the project to give to the Kotlin server.";
        (models, answering, this.settling, this.firstLook) = (lifecycle, server, settling, firstLook);
        lifecycle.Changed += OnModelChanged;
        lifecycle.Distrusted += OnDistrusted;
        // It ended before it was asked anything.
        if (Volatile.Read(ref ended) != 0) LetModelGo("The Kotlin language server ended.");
        return null;
    }

    /// <summary>The options of <c>initialize</c> and of <c>intellij/reloadWorkspace</c> that name the file: the server imports nothing itself.</summary>
    internal object ModelOptions(string? indexFolder = null) => configuration.Init(bundles, models!.Folder, indexFolder);

    /// <summary>Whether it answers by Wayfarer's model; else it reads the project itself.</summary>
    public bool HasGivenModel => models is not null;

    /// <summary>What its answers are of: another once it is ready, and at each model of Wayfarer's it takes. What was asked before is asked again then. The model is 0 for a server that has none
    /// of Wayfarer's, and stays the last one while the next is read.</summary>
    public (bool Ready, long Model) AnswersBy => (IsReady, Interlocked.Read(ref lastModel));

    /// <summary>Waits until it has read the model it was given, and throws where it has none: what it publishes then, or does not, says nothing of the project.</summary>
    public async Task WaitForModelAsync(CancellationToken cancel)
    {
        if (models is { } lifecycle && answering is { } server && await lifecycle.WaitAsync(server, cancel).ConfigureAwait(false) is { } none) throw new KotlinAnswerNotCurrentException(none);
    }

    private void LetModelGo(string? why)
    {
        if (models is not { } lifecycle || answering is not { } server) return;
        lifecycle.Changed -= OnModelChanged;
        lifecycle.Distrusted -= OnDistrusted;
        lifecycle.Disconnect(server, why);
    }

    /// <summary>It is not to go on with a folder that is not trusted: it has read its files already.</summary>
    private void OnDistrusted() => transport.Kill();

    private void OnModelChanged()
    {
        if (models is not { } lifecycle || answering is not { IsClosed: false } server || HasExited) return;
        if (!lifecycle.State.IsWorking) MarkKotlinReady();
        long now = server.IsCurrent ? server.InForce : 0;
        if (now > 0) Interlocked.Exchange(ref lastModel, now);
        if (Interlocked.Exchange(ref shownModel, now) != now && now > 0) HintsChanged?.Invoke();
        StatusChanged?.Invoke();
    }

    /// <summary>Whether an answer to a request is of the project's model. What the server runs or is told is not asked again and changes nothing by being late.</summary>
    private static bool IsOfModel(string method) => method.StartsWith("textDocument/", StringComparison.Ordinal) || method.StartsWith("typeHierarchy/", StringComparison.Ordinal)
        || method.StartsWith("callHierarchy/", StringComparison.Ordinal) || method is "workspace/symbol" or "completionItem/resolve" or "codeAction/resolve" or "inlayHint/resolve";

    /// <summary>Asks a server that has Wayfarer's model. One that reads another now, or takes one while it is asked, is asked once it has it: the caller waits, as for a
    /// slow answer. Where it is to have none, or the text the question was of is another by now, that is said (<see cref="KotlinAnswerNotCurrentException"/>), as an
    /// empty answer would be taken for nothing found. For the same reason one that found nothing right after the server took a model is asked again until that is
    /// <see cref="KotlinServerInstall.Settling"/> ago, or the server has found something by then (<see cref="ShowsItFinds"/>): one question at a time, whoever asks,
    /// so many that find nothing ask no more of it than one. Nor is nothing believed before the server's first look through the project is over (<see cref="KotlinServerInstall.FirstLook"/>): it is
    /// asked for problems only then, as a file with errors has none until then, or some of them. What a file has by its text alone needs no model.</summary>
    private async Task<JsonElement> AskByModelAsync(KotlinServerModel server, string method, object parameters, CancellationToken cancel)
    {
        JsonElement asked = JsonSerializer.SerializeToElement(parameters);
        string? path = PathIn(asked);
        long text = server.ChangeOf(path);
        void SameText()
        {
            if (server.ChangeOf(path) != text) throw new KotlinAnswerNotCurrentException($"{Path.GetFileName(path)} changed while the Kotlin language server was asked about it.");
        }
        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(LongestAnswer);
        bool isProbing = false;
        try
        {
            if (method == "textDocument/documentSymbol")
            {
                JsonElement outline = await RequestAsync(method, asked, limit.Token, LongestAnswer).ConfigureAwait(false);
                SameText();
                return outline;
            }
            while (true)
            {
                string? none = await models!.WaitAsync(server, limit.Token).ConfigureAwait(false);
                SameText();
                if (none is not null) throw new KotlinAnswerNotCurrentException(none);
                if (IsForWriting(method) && models.WhyNotNewest(server) is { } older) throw new KotlinAnswerNotCurrentException(older);
                if (method == FileProblems && !HasLooked)
                {
                    await FirstLookAsync(limit.Token).ConfigureAwait(false);
                    continue;
                }
                long turn = server.Turn;
                bool isSettled = HasSettled(server, turn, method);
                (bool isCurrent, JsonElement answer) = await server.AskAsync(path, given => RequestAsync(method, asked, given, LongestAnswer), limit.Token).ConfigureAwait(false);
                SameText();
                // Another was accepted while it was asked: that one is waited for.
                isCurrent &= !models.IsBehind;
                if (isCurrent && !IsNothing(answer) && ShowsItFinds(method)) Interlocked.Exchange(ref settledTurn, turn);
                if (isCurrent && (isSettled || !IsNothing(answer))) return answer;
                // The next that waits to ask again has its turn.
                if (isProbing) probing.Release();
                isProbing = false;
                if (!isCurrent) continue;
                await probing.WaitAsync(limit.Token).ConfigureAwait(false);
                isProbing = true;
                if (!HasSettled(server, turn, method)) await Task.Delay(AskedAgain, limit.Token).ConfigureAwait(false);
                if (!HasSettled(server, turn, method)) continue;
                // The others that waited ask beside this one.
                probing.Release();
                isProbing = false;
            }
        }
        catch (OperationCanceledException) when (limit.IsCancellationRequested && !cancel.IsCancellationRequested)
        {
            throw new TimeoutException("The Kotlin language server did not answer in time.");
        }
        finally { if (isProbing) probing.Release(); }
    }

    private readonly SemaphoreSlim probing = new(1);

    /// <summary>The model (<see cref="KotlinServerModel.Turn"/>) that the server has found something by; -1 for none.</summary>
    private long settledTurn = -1;

    private const string FileProblems = "textDocument/diagnostic";

    /// <summary>Whether nothing found is an answer. That a declaration is found says nothing of problems: those come later.</summary>
    private bool HasSettled(KotlinServerModel server, long turn, string method) => HasLooked && (server.InForceFor >= settling || method != FileProblems && Interlocked.Read(ref settledTurn) == turn);

    /// <summary>Whether the server's first look through the project is over, or was waited for as long as it may take.</summary>
    private bool HasLooked => looked.Task.IsCompleted || LookLeft <= TimeSpan.Zero;

    private TimeSpan LookLeft
    {
        get
        {
            if (firstLook == TimeSpan.Zero) return TimeSpan.Zero;
            long now = System.Diagnostics.Stopwatch.GetTimestamp(), first = Interlocked.CompareExchange(ref firstAsked, now, 0);
            return firstLook - System.Diagnostics.Stopwatch.GetElapsedTime(first == 0 ? now : first, now);
        }
    }

    private async Task FirstLookAsync(CancellationToken cancel)
    {
        TimeSpan left = LookLeft;
        if (left <= TimeSpan.Zero) return;
        try { await looked.Task.WaitAsync(left, cancel).ConfigureAwait(false); }
        catch (TimeoutException)
        {
            // It does not say so, or takes longer than any was seen to: it is believed from here on.
        }
    }

    /// <summary>Whether something found says that the server knows the project by now: not so what it has of a file's text alone, as its folds, its syntax errors or a keyword to complete.</summary>
    private static bool ShowsItFinds(string method) => method is "textDocument/definition" or "textDocument/typeDefinition" or "textDocument/implementation" or "textDocument/references";

    /// <summary>Whether an answer found nothing: none, an empty list, or a report or a list of completions with nothing in it, or that does not say.</summary>
    private static bool IsNothing(JsonElement answer) => answer.ValueKind switch
    {
        JsonValueKind.Null or JsonValueKind.Undefined => true,
        JsonValueKind.Array => answer.GetArrayLength() == 0,
        JsonValueKind.Object => answer.TryGetProperty("items", out JsonElement items) ? items.ValueKind != JsonValueKind.Array || items.GetArrayLength() == 0
            : answer.TryGetProperty("kind", out _) || !answer.EnumerateObject().Any(),
        _ => false,
    };

    private static string? PathIn(JsonElement said) =>
        said.ValueKind == JsonValueKind.Object && said.TryGetProperty("textDocument", out JsonElement document) ? ServerAddress.PathOf(Text(document, "uri")) : null;

    /// <summary>Notes the text the server is about to be sent of a file, so that what it says of the one before is told from what it says of this.</summary>
    private static void NoteText(KotlinServerModel server, string method, object parameters)
    {
        if (method is not ("textDocument/didOpen" or "textDocument/didChange" or "textDocument/didClose")) return;
        JsonElement said = JsonSerializer.SerializeToElement(parameters);
        if (PathIn(said) is not { } path) return;
        if (method != "textDocument/didClose" && said.GetProperty("textDocument").TryGetProperty("version", out JsonElement version) && version.TryGetInt32(out int number)) server.Edited(path, number);
        else server.Closed(path);
    }

    /// <summary>What an answer had now is of: the model, and the text of a file where one is named. To be taken before the server is asked, once it has read its model
    /// (<see cref="MarkAsync"/>).</summary>
    internal JvmAnswerMark Mark(string? path = null, bool isNewest = false) => new(this, answering?.Turn ?? 0, path, answering?.ChangeOf(path) ?? 0, isNewest);

    /// <summary>Waits until the server has read its model, for what is to be offered or done by its answers. Throws <see cref="KotlinAnswerNotCurrentException"/> where it has none, or is to have
    /// the newest there is of the project (<paramref name="isNewest"/>), as for what writes, and has an older. One that has none of Wayfarer's models is not waited for, and its mark always stands.</summary>
    public async Task<JvmAnswerMark> MarkAsync(bool isNewest, CancellationToken cancel)
    {
        await WaitForModelAsync(cancel).ConfigureAwait(false);
        if (isNewest && answering is { } server && models!.WhyNotNewest(server) is { } older) throw new KotlinAnswerNotCurrentException(older);
        return Mark(null, isNewest);
    }

    /// <summary>Why the server's answers now are not of the newest model there is of the project; null where they are, and for one that has none of Wayfarer's.</summary>
    public string? WhyNotNewest => answering is { } server ? models!.WhyNotNewest(server) : null;

    internal string? WhyNot(long turn, string? path, long text, bool isNewest)
    {
        if (answering is not { } server) return null;
        if (!server.IsBy(turn) || models!.IsBehind) return "The project was read again since. Ask for it again.";
        if (path is not null && server.ChangeOf(path) != text) return $"{Path.GetFileName(path)} changed since. Ask for it again.";
        return isNewest ? models.WhyNotNewest(server) : null;
    }

    /// <summary>Whether an answer is for changing files by: the server is to have the newest model for it, as by an older one it may leave out what uses a name now.</summary>
    private static bool IsForWriting(string method) => method is "textDocument/rename" or "textDocument/prepareRename" or "textDocument/codeAction" or "codeAction/resolve";

    /// <summary>Whether what was published of a file is to be shown now. It names no model: one of the model before, or of none, that was found late, of the same text, looks as
    /// one of the new. So unless the text was given to the server since it has its model, it is only taken for word that there is something to ask. Where it cannot be asked, what was
    /// last known stays. The same goes for no problems before the server's first look is over.</summary>
    private bool TakesPublished(KotlinServerModel server, string path, int? version, IReadOnlyList<JvmDiagnostic> said)
    {
        if (models!.IsBehind || !server.Shows(path, version)) return false;
        if (server.IsSure(path) && (said.Count > 0 || HasLooked)) return true;
        if (HasDocumentDiagnostics) AskLater(server, path, version);
        return false;
    }

    /// <summary>Has the server asked, in a while, what problems a file has: what was said of it is of another model or text by now. What comes of it is told as anything it publishes.
    /// Nothing is done of a server that was given none of Wayfarer's models.</summary>
    public void AskDiagnosticsAgain(string path)
    {
        if (answering is not { IsClosed: false } server || !HasDocumentDiagnostics) return;
        string file = PathNames.Canonical(path);
        AskLater(server, file, server.VersionOf(file));
    }

    private void AskLater(KotlinServerModel server, string path, int? version)
    {
        lock (doubtful)
        {
            doubtful[path] = (version, 0);
            if (isAskingDoubtful) return;
            isAskingDoubtful = true;
        }
        UnawaitedWork.Observe(Task.Run(() => AskDoubtfulAsync(server)));
    }

    private async Task AskDoubtfulAsync(KotlinServerModel server)
    {
        while (true)
        {
            string path;
            (int? Version, int Tries) published;
            lock (doubtful)
            {
                if (doubtful.Count == 0)
                {
                    isAskingDoubtful = false;
                    return;
                }
                (path, published) = doubtful.First();
                doubtful.Remove(path);
            }
            JvmAnswerMark of = Mark(path);
            IReadOnlyList<JvmDiagnostic>? now = null;
            try { now = await PullAsync(path, lifetime.Token).ConfigureAwait(false); }
            // Of another text or no model by now, or the server is gone.
            catch (Exception error) when (error is KotlinAnswerNotCurrentException or OperationCanceledException or IOException or ObjectDisposedException) { continue; }
            // It failed at this one: asked a few times more, and what was last known stays.
            catch (Exception) { }
            if (now is null)
            {
                lock (doubtful)
                    if (published.Tries < MostTries) doubtful.TryAdd(path, (published.Version, published.Tries + 1));
                try { await Task.Delay(AskedAgain, lifetime.Token).ConfigureAwait(false); }
                catch (Exception error) when (error is OperationCanceledException or ObjectDisposedException) { }
                continue;
            }
            if (of.WhyNot is null && server.Shows(path, published.Version)) Say(path, published.Version, now, of);
        }
    }

    private void Say(string path, int? version, IReadOnlyList<JvmDiagnostic> list, JvmAnswerMark of)
    {
        Keep(path, list, of);
        DiagnosticsChanged?.Invoke(path, version, list);
        DiagnosticsSaid?.Invoke(path, version, list, of);
    }

    private void Keep(string path, IReadOnlyList<JvmDiagnostic> list, JvmAnswerMark of)
    {
        if (answering is not null) saidOf[path] = of;
        if (list.Count == 0) diagnostics.TryRemove(path, out _);
        else diagnostics[path] = list;
    }

    /// <summary>A file that was opened in the server for a question alone, with the disk's text, is closed again: what was said of its problems is so of the text that it is closed with. Answers what
    /// that is of; null where it does not stand, or nothing is known.</summary>
    public JvmAnswerMark? StillSaidOf(string path)
    {
        string file = PathNames.Canonical(path);
        return saidOf.TryGetValue(file, out JvmAnswerMark? of) && of.IsOfItsModel ? saidOf[file] = Mark(path) : null;
    }

    /// <summary>What the diagnostics last known of a file are of; null where that is not told, or none are known.</summary>
    public JvmAnswerMark? DiagnosticsOf(string path) => saidOf.GetValueOrDefault(PathNames.Canonical(path));

    /// <summary>As <see cref="DiagnosticsChanged"/>, with what they are of: whoever shows them later asks whether that still stands.</summary>
    public event Action<string, int?, IReadOnlyList<JvmDiagnostic>, JvmAnswerMark>? DiagnosticsSaid;

    /// <summary>Asks for a file's diagnostics by the newest model of the project and the text the server has of it. Null for a server that was given none of Wayfarer's models, which is not asked.
    /// Throws where that is not known: never an empty list for it.</summary>
    public async Task<IReadOnlyList<JvmDiagnostic>?> SureDiagnosticsAsync(string path, CancellationToken cancel)
    {
        if (answering is null) return null;
        string unknown = $"The Kotlin language server did not say what problems {Path.GetFileName(path)} has.";
        for (int tries = 1; ; tries++)
        {
            await MarkAsync(true, cancel).ConfigureAwait(false);
            JvmAnswerMark of = Mark(path, isNewest: true);
            if (!HasDocumentDiagnostics) return DiagnosticsOf(path) is { WhyNot: null } ? diagnostics.GetValueOrDefault(PathNames.Canonical(path)) ?? [] : throw new KotlinAnswerNotCurrentException(unknown);
            IReadOnlyList<JvmDiagnostic> list = await PullAsync(path, cancel).ConfigureAwait(false) ?? throw new KotlinAnswerNotCurrentException(unknown);
            // The server read its model again meanwhile, as it also does by itself right after it was given one: what it said is of the one before.
            if (!of.IsOfItsModel && tries < MostTries) continue;
            if (of.WhyNot is { } changed) throw new KotlinAnswerNotCurrentException(changed);
            Keep(PathNames.Canonical(path), list, of);
            return list;
        }
    }
}

/// <summary>What an answer of a language server's is of: the server, the model it had and, where one is named, the text of a file. What is offered, waits or is run by the answer carries it, and
/// asks before it changes or shows anything. Any thread, and it reads no disk.</summary>
public sealed class JvmAnswerMark
{
    private readonly JvmLanguageClient client;
    private readonly long turn, text;
    private readonly string? path;
    private readonly bool isNewest;

    internal JvmAnswerMark(JvmLanguageClient client, long turn, string? path, long text, bool isNewest) =>
        (this.client, this.turn, this.path, this.text, this.isNewest) = (client, turn, path, text, isNewest);

    /// <summary>Whether the server answers by that model still, whatever became of the file's text.</summary>
    public bool IsOfItsModel => client.WhyNot(turn, null, 0, false) is null;

    /// <summary>Why it is not to be used any more, in words; null while it is. Always null for a server that was given none of Wayfarer's models.</summary>
    public string? WhyNot => client.WhyNot(turn, path, text, isNewest);
}
