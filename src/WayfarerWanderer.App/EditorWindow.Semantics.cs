using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Threading;
using Passenger.Core;
using Passenger.Editor;
using Passenger.Text;
using WayfarerWanderer.App.Shell.Editors;
using WayfarerWanderer.App.Shell.Vcs;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App;

public sealed partial class EditorWindow
{
    internal const string CompleteAction = "app.jvm.complete", RenameAction = "app.jvm.rename", UndoRenameAction = "app.jvm.undoRename";
    private readonly Dictionary<string, JvmLanguageClient> languageClients = [];
    private readonly Dictionary<string, (int Version, TextSnapshot Text)> sentSources = new(PathNames.Comparer);
    private CancellationTokenSource semanticLifetime = new();
    private IReadOnlyList<SemanticFileChange>? lastRename;
    private JvmLanguageSession? languageSession;
    private bool languageSessionInjected;
    private bool semanticBusy;
    private readonly Dictionary<string, Task<JvmLanguageClient>> startingClients = [];
    private readonly JavaImportCarryOver javaImportCarryOver = new();
    private readonly SemaphoreSlim sourceSync = new(1, 1);
    private CompletionPopup? completionPopup
    {
        get => Cards.Completion;
        set => Cards.Completion = value;
    }

    private CompletionSession? completing;
    private CancellationTokenSource? completionAsk;

    /// <summary>What the open suggestion list was asked for: the document and where the word began, and the server's
    /// answer (or the file's own help's, <see cref="Assist"/>, with no server), narrowed locally as the word grows.</summary>
    private sealed record CompletionSession(string Path, TextDocument Document, int WordStart, JvmLanguageClient? Client,
        IReadOnlyList<CompletionChoice> Choices, bool Incomplete)
    {
        public IFileAssist? Assist { get; init; }

        /// <summary>What the server's answer is of; null for what is none of its.</summary>
        public JvmAnswerMark? Mark { get; init; }
    }

    /// <summary>How long typing a letter waits for the next before asking the server, so a word typed quickly asks once.</summary>
    internal static TimeSpan CompletionDelay { get; set; } = TimeSpan.FromMilliseconds(120);

    /// <summary>The suggestion list under the caret: for tests.</summary>
    public CompletionPopup Completion => completionPopup ??= NewCompletionPopup();

    private static string? Language(string path) => Path.GetExtension(path) switch { ".kt" => "kotlin", ".java" => "java", _ => null };
    private bool SemanticAvailable() => SemanticAvailable(SourcePath);

    private bool SemanticAvailable(string? path) => !semanticBusy && path is not null && Language(path) != null && (languageSessionInjected ||
        Session is { IsTrusted: true } session && HasModelFor(session, Language(path)!) && PathNames.IsUnder(PathNames.Canonical(path), PathNames.Canonical(session.Root)));

    /// <summary>The text last sent to a file's server, with its version: what a query must match to be asked of it.</summary>
    internal (int Version, string Text)? SentSourceFor(string path) =>
        sentSources.TryGetValue(path, out (int Version, TextSnapshot Text) sent) ? (sent.Version, sent.Text.ToString()) : null;

    private void AddSemanticActions()
    {
        Actions.Add(new(CompleteAction, "Complete Code", () => ShownAssist is not null || SemanticAvailable(),
            () => UnawaitedWork.Observe(ShownAssist is { } assist ? AskAssistCompletionAsync(assist, explicitly: true)
                : AskCompletionAsync(trigger: null, explicitly: true, delay: TimeSpan.Zero))) { KeysOf = Shell.AppActions.Complete });
        // A workspace rename edits files from the model; while it is older than the build files (an import failed or is
        // running) the rename waits. Completion only suggests, so it stays.
        // In a .fxml file, Rename on an fx:id or a #handler renames it in the view and in its controller.
        Actions.Add(new(RenameAction, "Rename Symbol…", () => (SemanticAvailable() && Session?.IsWhole == true) || FxmlRenameAvailable(),
            () => UnawaitedWork.Observe(FxmlRenameAvailable() ? RenameFxmlAsync() : RunSemanticAsync(StartInlineRenameAsync)))
        {
            KeysOf = Shell.AppActions.Rename,
            WhyNot = () => SemanticAvailable() && Session?.IsWhole == true || FxmlRenameAvailable() ? null
                : SourcePath is null ? Shell.Refusals.NoFile
                : (SemanticAvailable() || IsFxml(SourcePath)) && Session?.WhyNotWhole() is { } older ? older
                : "Rename Symbol… is not available here",
        });
        Actions.Add(new(UndoRenameAction, "Undo Workspace Rename", () => !semanticBusy && lastRename != null && Session?.IsTrusted == true,
            () => UnawaitedWork.Observe(RunSemanticAsync(UndoRenameAsync))));
        AddHandler(KeyDownEvent, (_, args) =>
        {
            if (completionPopup?.TakeKey(args.Key, args.KeyModifiers) == true)
            {
                // Escape gives the list up: the next word asks again rather than narrowing the answer it dismissed.
                if (args.Key == Key.Escape)
                {
                    CloseCompletion();
                }
                args.Handled = true;
                return;
            }
            // The editor's keys: elsewhere (the Debug window's evaluate box and variables) they are the focused control's.
            if (args.Source is Avalonia.Visual source && source != Editor && !Avalonia.VisualTree.VisualExtensions.IsVisualAncestorOf(Editor, source))
                return;
            if (TakeInlineRenameKey(args))
            {
                args.Handled = true;
                return;
            }
            string? bound = keys.ActionFor(new Passenger.Editor.Shortcut(Passenger.Editor.Keystroke.From(args)));
            // The keymaps bind Complete Code by the shell's id (Ctrl+Space, and Ctrl+I in VS Code's).
            if (bound is CompleteAction or Shell.AppActions.Complete || (bound is null && args.Key == Key.Space && args.KeyModifiers == KeyModifiers.Control))
                args.Handled = Actions.TryExecute(CompleteAction);
            else if (bound is RenameAction or Shell.AppActions.Rename || (bound is null && args.Key == Key.F2 && args.KeyModifiers == KeyModifiers.None))
                args.Handled = Actions.TryExecute(RenameAction);
        }, RoutingStrategies.Tunnel);
        splits.ForEachEditor(editor =>
        {
            editor.Typed += (_, text) =>
            {
                if (editor == Editor)
                {
                    OnTypedForCompletion(text);
                }
            };
            editor.ScrollChanged += (_, _) =>
            {
                if (editor == Editor)
                {
                    FollowCompletion();
                }
            };
            editor.LostFocus += (_, _) =>
            {
                if (!IsActive)
                {
                    CloseCompletion();
                }
            };
        });
        CaretsMoved += () =>
        {
            if (completing is not null) NarrowCompletion();
            FollowInlineRename();
        };
        Deactivated += (_, _) => CloseCompletion();
    }

    private Task stoppedLanguageClients = Task.CompletedTask;

    private void ResetSemanticSession()
    {
        EndInlineRename(putCaretBack: false);
        CloseCompletion();
        CloseParameterInfo();
        CloseQuickDoc();
        ClearDiagnostics();
        ResetCheckingRing();
        ClearMissingLanguageServers();
        ForgetGeneratedSources();
        ClearHierarchy();
        Task[] starting = [.. startingClients.Values.Where(task => !task.IsCompleted)];
        startingClients.Clear();
        CancelExplicitHighlightAsk();
        semanticLifetime.Cancel();
        semanticLifetime.Dispose();
        semanticLifetime = new();
        ForgetJavaOutOfMemory();
        Task letGo = LetKotlinModelGo();
        if (languageClients.Count != 0 || starting.Length != 0 || !letGo.IsCompleted)
        {
            stoppedLanguageClients = Task.WhenAll(languageClients.Values.Select(server => server.DisposeAsync().AsTask())
                .Concat(starting.Select(WaitForCancelledStartAsync))
                .Append(letGo)
                .Append(stoppedLanguageClients.IsCompleted ? Task.CompletedTask : stoppedLanguageClients));
            UnawaitedWork.Observe(stoppedLanguageClients);
        }
        languageClients.Clear();
        (javaAskedFor, javaRetriedFor) = (null, null);
        javaImportCarryOver.Clear();
        sentSources.Clear();
        ForgetSentTexts(_ => true);
        if (languageSession is { } ending)
        {
            UnawaitedWork.Observe(ending.DisposeAsync().AsTask());
            languageSession = null;
        }
        languageSessionInjected = false;
        LightBulbWhenServerChanged();
        lastRename = null;
    }

    private static async Task WaitForCancelledStartAsync(Task starting)
    {
        // Its original caller observes startup failures. Closing waits for startup's cancellation and disposal.
        await starting.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }

    private void ReloadLanguageModels(WorkspaceSnapshot snapshot, bool restartJava = false)
    {
        ForgetConsoleLinks();
        CancellationToken token = semanticLifetime.Token;
        bool reloadJava = !retryingJavaImport && !restartJava;
        languageClients.TryGetValue("java", out var java);
        bool freshJava = restartJava || reloadJava && java is not null
            && (java.JavaImportProblems.Any(problem => problem.ModuleRoot is null) || NeedsRestartFor(java, snapshot));
        // Reloading can replace the Kotlin client before the loop advances.
        foreach (var (language, client) in languageClients.ToArray())
            if (!client.HasExited && (language != "java" || reloadJava && !freshJava))
                UnawaitedWork.Observe(language == "kotlin" ? ReloadKotlinAsync(client, snapshot, token) : ReloadJavaAsync(client, snapshot, token));
        if (freshJava)
            UnawaitedWork.Observe(RestartJavaAfterImportAsync(token));
        RefreshLanguageClasses(forceCompile: true, isReload: true);
        StartLanguageServers();
    }

    /// <summary>The Java formatter choice as this window's Settings stand now, passed explicitly to its Java
    /// client (at its start and on each push), never through a process-wide preference another window's
    /// Settings would overwrite.</summary>
    private WayfarerWanderer.Jvm.JavaFormatterSelection FormatterChoiceNow() =>
        new(SettingsKept.Value.JavaFormatter, SettingsKept.Value.JavaFormatterFile, SettingsKept.Value.JavaFormatterProfile);

    /// <summary>The fallback reason last said in the status bar, so the same fallback is said once, not on every
    /// reformat while it stands; cleared where the choice stands whole again.</summary>
    private string? formatterFallbackSaid;

    /// <summary>Whether a fallback is newly fallen back (once per fallback, cleared where the choice stands
    /// whole again), without recording it as said: a caller records it with <see cref="MarkFormatterFallbackSaid"/>
    /// only where it actually says it, so a reformat that shows no fallback does not consume the saying.</summary>
    private bool FormatterFallbackPending(string? why)
    {
        if (why is null)
        {
            formatterFallbackSaid = null;
            return false;
        }
        return formatterFallbackSaid != why;
    }

    /// <summary>Records a fallback as said, once it has been shown.</summary>
    private void MarkFormatterFallbackSaid(string? why)
    {
        if (why is not null)
        {
            formatterFallbackSaid = why;
        }
    }

    /// <summary>Says in the status bar, once per fallback, that a formatter file that cannot be read leaves
    /// IntelliJ IDEA's style in its place; clears the saying where there is no fallback.</summary>
    private void SayFormatterFallback(string? why)
    {
        if (FormatterFallbackPending(why))
        {
            StatusText = $"The Java formatter file could not be read: {why}. IntelliJ IDEA's style is used.";
            MarkFormatterFallbackSaid(why);
        }
    }

    /// <summary>The Java formatter choice follows a Settings change at once: a running Java server is sent the
    /// settings document as it stands now (no restart), and a formatter file that cannot be read leaves
    /// IntelliJ IDEA's style in its place, said in the status bar. One still starting is sent the choice again
    /// when it registers (in <see cref="StartedClientAsync"/>), where it changed meanwhile.</summary>
    private void FollowFormatterSettings(Shell.Settings.SettingsChange change)
    {
        var after = change.After;
        if (after.JavaFormatter == change.Before.JavaFormatter
            && after.JavaFormatterFile == change.Before.JavaFormatterFile
            && after.JavaFormatterProfile == change.Before.JavaFormatterProfile)
        {
            return;
        }
        var selection = new WayfarerWanderer.Jvm.JavaFormatterSelection(after.JavaFormatter, after.JavaFormatterFile, after.JavaFormatterProfile);
        SayFormatterFallback(WayfarerWanderer.Jvm.JavaFormatterFiles.WhyNot(selection, Session?.Root));
        if (languageClients.TryGetValue("java", out WayfarerWanderer.Jvm.JvmLanguageClient? java) && !java.HasExited)
        {
            UnawaitedWork.Observe(java.PushConfigurationAsync(selection, semanticLifetime.Token));
        }
    }

    private async Task RestartJavaAfterImportAsync(CancellationToken token)
    {
        try
        {
            await StartedClientAsync("java", restart: true);
            if (!token.IsCancellationRequested && SourcePath is { } path && Language(path) == "java")
                await LanguageClientAsync(path, token);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (!token.IsCancellationRequested)
        {
            BuildTool.AppendError(error.Message);
            StatusText = "Could not retry the Java import. See Build for details.";
        }
    }

    /// <summary>Whether a trusted folder's language servers start as soon as its model is read, rather than on the first
    /// completion or rename. Tests turn it off so opening a fixture starts no server.</summary>
    public static bool StartsLanguageServersOnOpen { get; set; } = true;

    private string? WorkspaceCacheRoot() =>
        EditorApplication.State is { } state && Session is { } session
            ? Shell.State.ProjectState.FolderOf(state.Root, session.Root)
            : null;

    /// <summary>The Java and Kotlin language session every semantic feature asks: lifecycle, document sync, the Maven
    /// Kotlin bridge and typed queries. Tests set one over an in-memory transport, crossing the same interface.</summary>
    public JvmLanguageSession LanguageSession
    {
        get => languageSession ??= Following(new JvmLanguageSession(Session?.Root ?? Folder ?? "", JdtSources, WorkspaceCacheRoot(),
            (path, cancel) => LanguageClientAsync(path, cancel),
            language => languageClients.TryGetValue(language, out JvmLanguageClient? client) && !client.HasExited ? client : null,
            path => sentSources.TryGetValue(path, out (int Version, TextSnapshot Text) sent) ? (sent.Version, sent.Text.ToString()) : null, Session?.Imports) { KotlinServer = KotlinServer, KotlinModelOptions = KotlinModelOptions, Linked = Session?.Linked });
        set
        {
            languageSession = value;
            languageSessionInjected = value is not null;
            if (value is not null)
            {
                value.ApplyEditHandler = HandleWorkspaceApplyEditAsync;
                if (value.Running("java") is { } java) FollowDiagnostics(java);
                if (value.Running("kotlin") is { } kotlin) FollowDiagnostics(kotlin);
            }
            FollowActionButtons();
        }
    }

    /// <summary>Starts the server of each language needed right away: Java on any project with Java sources, and Kotlin
    /// on Kotlin-only projects or when a Kotlin file is already open. In mixed projects, the Kotlin server starts as
    /// soon as a Kotlin file opens so Java-only sessions avoid its startup CPU and memory. A server that cannot start
    /// says nothing here; the first ask tries again and reports why.</summary>
    private void StartLanguageServers()
    {
        StartKotlinWithItsModel();
        if (!StartsLanguageServersOnOpen || Session is not { IsTrusted: true } session || !HasModelFor(session, "java")) return;
        WorkspaceSnapshot? snapshot = session.Snapshot;
        CancellationToken lifetime = semanticLifetime.Token;
        UnawaitedWork.Observe(StartAsync());

        async Task StartAsync()
        {
            try
            {
                IReadOnlyList<string> languages = snapshot is null ? [] : (await SourceLanguagesAsync(snapshot, lifetime)).Languages;
                // A newer model asks for itself.
                if (!ReferenceEquals(session.Snapshot, snapshot)) return;
                if (!languages.Contains("java", StringComparer.Ordinal) && await LinksHaveJavaAsync(session, lifetime)) languages = ["java", .. languages];
                bool hasJava = languages.Contains("java", StringComparer.Ordinal);
                foreach (string language in languages)
                {
                    if (lifetime.IsCancellationRequested || Session != session || !session.IsTrusted) return;
                    if (language == "kotlin" && hasJava && !OpenSourcePaths.Any(p => Language(p) == "kotlin"))
                    {
                        continue;
                    }
                    try { await StartedClientAsync(language); }
                    catch (Exception error) when (error is not OperationCanceledException) { /* reported on the first ask */ }
                }
            }
            catch (OperationCanceledException) { }
        }
    }

    /// <summary>Starts the language server for an opened source file in a trusted workspace when background server
    /// startup is enabled, so deferred servers (such as Kotlin in a mixed project) warm up as soon as a file opens.</summary>
    private void EnsureLanguageServerStarted(string path)
    {
        if (!StartsLanguageServersOnOpen || Session is not { IsTrusted: true } session) return;
        if (Language(path) is not { } language || !HasModelFor(session, language) || !PathNames.IsUnder(PathNames.Canonical(path), PathNames.Canonical(session.Root))) return;
        if (languageClients.TryGetValue(language, out var running) && !running.HasExited) return;
        if (startingClients.TryGetValue(language, out var starting) && !starting.IsCompleted) return;
        UnawaitedWork.Observe(StartSilentlyAsync());

        async Task StartSilentlyAsync()
        {
            try { await StartedClientAsync(language); }
            catch (Exception error) when (error is not OperationCanceledException) { /* reported on the first ask */ }
        }
    }

    private void StartLanguageServerAfterInstall(string language)
    {
        if (Session is not { IsTrusted: true } session || !HasModelFor(session, language)) return;
        UnawaitedWork.Observe(StartSilentlyAsync());

        async Task StartSilentlyAsync()
        {
            try { await StartedClientAsync(language); }
            catch (Exception error) when (error is not OperationCanceledException) { /* reported on the first ask */ }
        }
    }

    /// <summary>The languages, of those with a server, that the model's source roots hold files of: Java first, since on
    /// Maven the Kotlin class bridge waits for the Java server.</summary>
    private static Task<(IReadOnlyList<string> Languages, bool Whole)> SourceLanguagesAsync(WorkspaceSnapshot snapshot, CancellationToken token) =>
        SourceScan.RunAsync(snapshot, () => SourceScan.Languages(snapshot, token), token);

    private async Task RunSemanticAsync(Func<Task> action)
    {
        semanticBusy = true;
        CancellationToken lifetime = semanticLifetime.Token;
        try { await action(); }
        catch (OperationCanceledException) { }
        catch (KotlinAnswerNotCurrentException none) { if (!lifetime.IsCancellationRequested) StatusText = none.Message; }
        catch (Exception error)
        {
            ToolDock.ShowBehind(Shell.ToolWindowIds.Build);
            BuildTool.AppendError(error.Message);
        }
        finally { semanticBusy = false; }
    }

    /// <summary>The running server for <paramref name="path"/>'s language, started once however many asks wait on it, with
    /// every open source of that language sent to it as it reads now. Sends go one at a time, so versions arrive in order.</summary>
    private async Task<JvmLanguageClient> LanguageClientAsync(string path, CancellationToken token)
    {
        string language = Language(path)!;
        JvmLanguageClient client = LanguageSession.Running(language) ?? await StartedClientAsync(language).WaitAsync(token);
        client.ApplyEditHandler = HandleWorkspaceApplyEditAsync;
        await SyncOpenSourcesForClientAsync(client, language, token);
        return client;
    }

    /// <summary>Sends every open source of <paramref name="language"/> to <paramref name="client"/> whose text has changed
    /// since the last send. Serialized by <see cref="sourceSync"/> so document versions arrive in order.</summary>
    private async Task SyncOpenSourcesForClientAsync(JvmLanguageClient client, string language, CancellationToken token)
    {
        await sourceSync.WaitAsync(token);
        try
        {
            foreach (string source in OpenSourcePaths.Where(p => Language(p) == language))
            {
                TextDocument document = FindOpenDocument(source)!;
                string uri = new Uri(source).AbsoluteUri;
                var snapshot = document.Snapshot;
                int version = document.Version;
                bool sentBefore = sentSources.TryGetValue(source, out var previous);
                if (sentBefore && ReferenceEquals(previous.Text, snapshot)) continue;
                // Followed from before the send, so diagnostics found in this text land where it has moved to meanwhile.
                TrackSentText(source, document);
                try
                {
                    if (sentBefore)
                    {
                        var end = previous.Text.GetPosition(previous.Text.Length);
                        await client.NotifyAsync("textDocument/didChange", new
                        {
                            textDocument = new { uri, version },
                            contentChanges = new[] { new { range = new { start = Point(default), end = Point(end) }, text = snapshot.ToString() } }
                        }, token);
                    }
                    else
                        await client.NotifyAsync("textDocument/didOpen", new { textDocument = new { uri, languageId = language, version, text = snapshot.ToString() } }, token);
                }
                catch
                {
                    ForgetSentText(source);
                    throw;
                }
                sentSources[source] = (version, snapshot);
            }
        }
        finally { sourceSync.Release(); }
        token.ThrowIfCancellationRequested();
    }

    /// <summary>The status words of each language server start running now, so a start that ends never puts back another's
    /// that has ended meanwhile.</summary>
    private readonly HashSet<string> liveStartingWords = new(StringComparer.Ordinal);

    /// <summary>The server of a language, started on the first ask and again after it exits. Starting belongs to the
    /// session, not to the ask that began it, so a keystroke's ask given up does not stop the server coming up.</summary>
    /// <param name="startingWords">What the status bar says while it starts, in place of "Starting the … server…".</param>
    private Task<JvmLanguageClient> StartedClientAsync(string language, bool restart = false, string? startingWords = null)
    {
        // What still asks as the window closes (folds, once typing paused) must not start a server that no one would end.
        if (closing) return Task.FromCanceled<JvmLanguageClient>(new CancellationToken(canceled: true));
        if (!restart && languageClients.TryGetValue(language, out var running) && !running.HasExited)
            return Task.FromResult(running);
        if (startingClients.TryGetValue(language, out var starting) && !starting.IsCompleted)
            return starting;
        if (language == "kotlin" && expiredKotlinServer is { } knownExpired)
        {
            if ((KotlinServer is { } stands ? stands().Home : JvmLanguageServers.TryFindHome(language)) is { } home && PathNames.Same(knownExpired.Home, home))
                return Task.FromException<JvmLanguageClient>(knownExpired);
            expiredKotlinServer = null;
            ClearMissingLanguageServer(language);
        }
        // Tried again once the project is read, and not at each ask until then.
        if (language == "kotlin" && !restart && kotlinWithoutModel is { } none && Session is { IsImporting: false } unread && ReferenceEquals(unread.Imports.State.Current, none.Of))
            return Task.FromException<JvmLanguageClient>(none.Why);
        if (language == "java")
        {
            // Asked for by a person (or by an import of a changed project), it is tried anew.
            if (restart) ForgetJavaOutOfMemory();
            else if (javaOutOfMemory is { } ran) return Task.FromException<JvmLanguageClient>(ran);
        }
        starting = StartAsync();
        startingClients[language] = starting;
        ShowLanguage();
        return starting;

        async Task<JvmLanguageClient> StartAsync()
        {
            CancellationToken lifetime = semanticLifetime.Token;
            if (languageClients.Remove(language, out var ending))
            {
                if (language == "java") javaImportCarryOver.Take(ending.JavaImportProblems);
                await ending.DisposeAsync();
                lifetime.ThrowIfCancellationRequested();
                foreach (string key in sentSources.Keys.Where(p => Language(p) == language).ToArray()) sentSources.Remove(key);
                ForgetSentTexts(p => Language(p) == language);
            }
            // The formatter choice this start is given, passed explicitly: one changed in Settings while the
            // server starts is pushed again below, once it registers, rather than lost to the captured choice.
            WayfarerWanderer.Jvm.JavaFormatterSelection formatterAtStart = FormatterChoiceNow();
            string message = startingWords ?? (language == "kotlin" ? "Starting the Kotlin language server…" : "Starting the Java language server…");
            string? was = StatusText;
            // What was said is another start's words: put back only while that start still runs.
            bool wasStarting = was is not null && liveStartingWords.Contains(was);
            liveStartingWords.Add(message);
            StatusText = message;
            JavaModels? tried = null;
            ImportsTaken? readBefore = Session?.Linked.Taken;
            try
            {
                // A server that could not take the project at all is followed by one with a fresh workspace.
                JvmLanguageClient client = language == "kotlin" ? await LanguageSession.StartKotlinAsync(WorkspaceCacheRoot(), lifetime)
                    : JavaServer is { } stands ? await stands(tried = Session!.Linked.JavaModels, lifetime)
                    : (tried = Session!.Linked.JavaModels) is { } models ? await JvmLanguageClient.StartAsync(Session.Root, models, lifetime, javaImportCarryOver.CacheRoot(WorkspaceCacheRoot(), restart), formatterAtStart, javaHeap, Session.Linked)
                    : await JvmLanguageClient.StartAsync(Session.Root, language, lifetime, Session.Snapshot, javaImportCarryOver.CacheRoot(WorkspaceCacheRoot(), restart), formatterAtStart, javaHeap, Session.Linked);
                if (lifetime.IsCancellationRequested)
                {
                    await client.DisposeAsync();
                    lifetime.ThrowIfCancellationRequested();
                }
                languageClients[language] = client;
                client.ApplyEditHandler = HandleWorkspaceApplyEditAsync;
                if (language == "java")
                {
                    // A fallback at the start is said here too, not only where a Settings change brings one.
                    SayFormatterFallback(client.FormatterFellBack);
                    // The choice pushed again where Settings changed it while this server was starting and no
                    // running client yet stood to be told.
                    if (FormatterChoiceNow() is { } now && now != formatterAtStart)
                    {
                        UnawaitedWork.Observe(client.PushConfigurationAsync(now, lifetime));
                    }
                }
                if (language == "java")
                {
                    javaImportCarryOver.Clear();
                    // A project imported again while the server started: it was told of the one before. Where that is the same, what is on disk may be another.
                    bool isReadAgain = readBefore is not null && Session?.Linked.Taken.IsSame(readBefore) == false;
                    if (Session is { } opened && (client.HasLinked || opened.Linked.HasLinks))
                    {
                        // Once this start is over, as it may have to be started again or to go.
                        Shell.UiThread.Post(() =>
                        {
                            if (!lifetime.IsCancellationRequested && Session == opened) JavaFollowsLinks(opened, isReadAgain);
                        });
                    }
                    else if (Session?.Snapshot is { } latest && (isReadAgain || !ReferenceEquals(latest, client.Snapshot)))
                    {
                        // Started again for another Lombok, once this start is over: until then it answers for that one too.
                        if (client.NeedsRestartFor(latest)) Shell.UiThread.Post(() => UnawaitedWork.Observe(RestartJavaAfterImportAsync(lifetime)));
                        else UnawaitedWork.Observe(client.ReloadModelAsync(latest, Session.Linked, lifetime));
                    }
                }
                if (language == "kotlin") KotlinStarted(client, lifetime);
                ClearMissingLanguageServer(language);
                client.StatusChanged += () => Shell.UiThread.Post(() =>
                {
                    if (languageClients.GetValueOrDefault(language) == client)
                    {
                        LanguageServerChanged();
                        LanguageServerMaybeHeldTooMuch(language, client);
                    }
                });
                FollowHints(client);
                FollowDiagnostics(client);
                if (language == "java") FollowGeneratedSources(client);
                if (language == "java") RefreshLanguageClasses();
                return client;
            }
            catch (KotlinLanguageServerUnusableException expired)
            {
                if (!lifetime.IsCancellationRequested)
                    NoteExpiredKotlinLanguageServer(expired);
                throw;
            }
            catch (KotlinAnswerNotCurrentException none)
            {
                if (!lifetime.IsCancellationRequested) KotlinNotStarted(none, lifetime);
                throw;
            }
            catch (LanguageServerHeldTooMuchException held)
            {
                Shell.UiThread.Post(() =>
                {
                    if (!lifetime.IsCancellationRequested) LanguageServerHeldTooMuch(language, held.Over);
                });
                throw;
            }
            catch (LanguageServerOutOfMemoryException ran)
            {
                Shell.UiThread.Post(() =>
                {
                    if (!lifetime.IsCancellationRequested) JavaServerOutOfMemory(ran.Heap);
                });
                throw;
            }
            catch (LanguageServerMissingException missing)
            {
                Shell.UiThread.Post(() =>
                {
                    if (!lifetime.IsCancellationRequested)
                    {
                        NoteMissingLanguageServer(missing.Language);
                    }
                });
                throw;
            }
            finally
            {
                liveStartingWords.Remove(message);
                if (StatusText == message) StatusText = wasStarting && !liveStartingWords.Contains(was!) ? null : was;
                Shell.UiThread.Post(LanguageServerChanged);
                // It did not start, and the links that changed meanwhile were left to its end.
                if (tried is not null && !languageClients.ContainsKey(language))
                {
                    Shell.UiThread.Post(() =>
                    {
                        if (!lifetime.IsCancellationRequested && Session is { } opened && opened.Linked.JavaModels?.IsSame(tried) != true) JavaFollowsLinks(opened);
                    });
                }
            }
        }
    }

    /// <summary>On Maven and Gradle, ensures Kotlin classes are compiled and handed to the Java server, so Java sees Kotlin
    /// declarations. Saves during a refresh coalesce into one more refresh. Where builds are linked each has its own.</summary>
    /// <param name="saved">Whether that is for files that were saved: of several builds only those whose files they are, are compiled.</param>
    /// <param name="forceLinks">Whether linked builds are compiled again too, not only the opened folder's.</param>
    /// <param name="isReload">Whether a compile is forced only as the project was read again: one found the same, with its sources as they were, needs none.</param>
    private void RefreshLanguageClasses(bool forceCompile = false, bool saved = false, bool forceLinks = false, bool isReload = false)
    {
        if (Session is not { IsTrusted: true } session) return;
        JavaModels? all = session.Linked.JavaModels;
        // With no build there is nothing to compile; what was compiled of a link that went still goes.
        if (all is null && session.Snapshot is null && languageSession is null) return;
        CancellationToken lifetime = semanticLifetime.Token;
        JvmLanguageClient? java = languageClients.GetValueOrDefault("java");
        if (all is not null) LanguageSession.RefreshLanguageClasses(all, java, forceCompile && !saved, forceLinks, lifetime, Report, isReload);
        else LanguageSession.RefreshLanguageClasses(session.Snapshot, java, forceCompile, lifetime, Report, isReload);

        // The session reports from its refresh's continuation, off the UI thread; the build output is the UI's, and a
        // workspace closed meanwhile has no refresh left to report.
        void Report(Exception error) => Shell.UiThread.Post(() =>
        {
            if (!lifetime.IsCancellationRequested) BuildTool.AppendError(error.Message);
        });
    }

    /// <summary>Whether Java sees classes of other languages of any build by the bridge.</summary>
    private bool HasLanguageClasses => Session is { } session && session.Linked.Builds.Any(build => LanguageClassBridge.Applies(build.Snapshot));

    private void NotifyDocumentClosed(string path)
    {
        ForgetSentText(path);
        if (Language(path) is not { } language || !sentSources.Remove(path) || !languageClients.TryGetValue(language, out var client) || client.HasExited)
        {
            return;
        }
        UnawaitedWork.Observe(client.NotifyAsync("textDocument/didClose", new { textDocument = DocumentId(path) }, semanticLifetime.Token));
    }

    private void NotifyDocumentSaved(string path, string text)
    {
        FollowSave(path);
        if (Language(path) is not { } language || !sentSources.ContainsKey(path) || !languageClients.TryGetValue(language, out var client) || client.HasExited)
        {
            return;
        }
        UnawaitedWork.Observe(client.NotifyAsync("textDocument/didSave", new { textDocument = DocumentId(path), text }, semanticLifetime.Token));
    }

    private static object Point(TextPosition p) => new { line = p.Line, character = p.Column };
    private static object DocumentId(string path) => new { uri = new Uri(path).AbsoluteUri };

    private CompletionPopup NewCompletionPopup()
    {
        CompletionPopup popup = new(Editor);
        popup.PlacementChanged += () => parameterInfoCard?.FollowCompletion(popup.OverlayTop);
        popup.Chosen += choice => UnawaitedWork.Observe(AcceptCompletionAsync(choice));
        return popup;
    }

    /// <summary>Typing opens suggestions: a dot at once, a letter that starts or grows a word after a short pause; with the
    /// list open a letter narrows it (asking again only if the server said its list was partial) and anything else closes it.</summary>
    private void OnTypedForCompletion(string text)
    {
        if (text.Length == 0) return;
        if (ShownAssist is { } assist)
        {
            OnTypedForAssist(assist, text);
            return;
        }
        if (semanticBusy || inlineRename is not null) return;
        char last = text[^1];
        if (completing is not null)
        {
            if (CompletionModel.IsWordCharacter(last))
            {
                NarrowCompletion();
                if (completing is { Incomplete: true })
                    UnawaitedWork.Observe(AskCompletionAsync(null, explicitly: false, CompletionDelay));
                return;
            }
            CloseCompletion();
        }
        if (last == '.')
        {
            UnawaitedWork.Observe(AskCompletionAsync(last, explicitly: false, TimeSpan.Zero));
            return;
        }
        if (!CompletionModel.IsWordCharacter(last)) return;
        // A number is not a name to complete.
        var snapshot = Editor.Document.Snapshot;
        int caret = Editor.Selections.Primary.Caret;
        int start = CompletionModel.WordStart(snapshot, caret);
        if (start < caret && !char.IsDigit(snapshot[start]))
            UnawaitedWork.Observe(AskCompletionAsync(null, explicitly: false, CompletionDelay));
    }

    /// <summary>Asks the server for suggestions at the caret and lists them. An ask made by typing gives way to the next
    /// keystroke's and fails quietly; one asked for (Ctrl+Space) says why it found nothing.</summary>
    private async Task AskCompletionAsync(char? trigger, bool explicitly, TimeSpan delay)
    {
        completionAsk?.Cancel();
        using CancellationTokenSource ask = CancellationTokenSource.CreateLinkedTokenSource(semanticLifetime.Token);
        completionAsk = ask;
        CancellationToken token = ask.Token;
        try
        {
            if (delay > TimeSpan.Zero) await Task.Delay(delay, token);
            if (SourcePath is not { } path) return;
            CodeEditor editor = Editor;
            TextDocument document = editor.Document;
            if (!SemanticAvailable())
            {
                // No server to ask: the live and postfix templates Settings leaves on are offered alone.
                int caret0 = Editor.Selections.Primary.Caret;
                int wordStart0 = CompletionModel.WordStart(document.Snapshot, caret0);
                IReadOnlyList<CompletionChoice> local = LocalTemplateChoices(document.Snapshot, path, wordStart0, caret0, 0);
                if (local.Count == 0) return;
                completing = new(path, document, wordStart0, null, local, false);
                NarrowCompletion();
                return;
            }
            var client = await LanguageClientAsync(path, token);
            JvmAnswerMark mark = await client.MarkAsync(isNewest: false, token);
            int caret = Editor.Selections.Primary.Caret;
            var snapshot = document.Snapshot;
            int wordStart = CompletionModel.WordStart(snapshot, caret);
            object context = trigger is { } character ? new { triggerKind = 2, triggerCharacter = character.ToString() } : new { triggerKind = 1 };
            var result = await client.RequestAsync("textDocument/completion",
                new { textDocument = DocumentId(path), position = Point(snapshot.GetPosition(caret)), context }, token);
            token.ThrowIfCancellationRequested();
            // The answer is for the word asked about; typing that grew the same word keeps it, anything else drops it.
            if (SourcePath != path || !Shows(editor, document) || LanguageSession.Running(Language(path)!) != client ||
                CompletionModel.WordStart(document.Snapshot, Editor.Selections.Primary.Caret) != wordStart)
                return;
            var parsed = CompletionModel.Parse(result, out bool incomplete);
            // The templates Settings leaves on ride along after the server's own, marked by their keys.
            IReadOnlyList<CompletionChoice> localChoices = LocalTemplateChoices(document.Snapshot, path, wordStart,
                Editor.Selections.Primary.Caret, parsed.Count);
            IReadOnlyList<CompletionChoice> choices = [.. parsed, .. localChoices];
            completing = new(path, document, wordStart, client, choices, incomplete) { Mark = mark };
            NarrowCompletion();
            if (completionPopup is not { IsOpen: true } && explicitly)
                StatusText = choices.Count == 0 ? EmptyCompletionMessage(client, path) : "No suggestions match.";
        }
        catch (OperationCanceledException) { }
        catch (KotlinAnswerNotCurrentException none) when (explicitly) { if (!token.IsCancellationRequested) StatusText = none.Message; }
        catch (Exception error) when (explicitly)
        {
            ToolDock.ShowBehind(Shell.ToolWindowIds.Build);
            BuildTool.AppendError(error.Message);
        }
        catch (Exception) { /* a suggestion asked by typing that fails shows nothing; Ctrl+Space reports it */ }
        finally
        {
            if (completionAsk == ask) completionAsk = null;
        }
    }

    /// <summary>Shows the suggestions that match the word typed so far, or closes the list once the caret has left the word.</summary>
    private void NarrowCompletion()
    {
        if (completing is not { } session) return;
        int caret = Editor.Selections.Primary.Caret;
        var snapshot = session.Document.Snapshot;
        if (SourcePath != session.Path || !ReferenceEquals(Editor.Document, session.Document) || Editor.Selections.Count > 1 ||
            caret < session.WordStart || caret > snapshot.Length || CompletionStart(session, snapshot, caret) != session.WordStart)
        {
            CloseCompletion();
            return;
        }
        var shown = CompletionModel.Narrow(session.Choices, snapshot.GetText(session.WordStart, caret - session.WordStart));
        if (shown.Count == 0)
        {
            // A partial list may still have matches the server did not send; the next keystroke asks again.
            if (!session.Incomplete) CloseCompletion();
            else
            {
                completionPopup?.Close();
                LightBulbHearCompletion();
            }
            return;
        }
        CloseQuickDoc();
        Completion.Show(shown, Editor.PointOf(session.WordStart), Editor.LineHeight, snapshot.GetText(session.WordStart, caret - session.WordStart));
        LightBulbHearCompletion();
    }

    /// <summary>Keeps the open list under its word as the view scrolls or rows come above it (a declaration's usages), and
    /// closes it once the word is out of sight.</summary>
    private void FollowCompletion()
    {
        if (completing is not { } session || completionPopup is not { IsOpen: true } || session.WordStart > Editor.Document.Snapshot.Length) return;
        Avalonia.Point word = Editor.PointOf(session.WordStart);
        if (word.Y < 0 || word.Y + Editor.LineHeight > Editor.Bounds.Height) CloseCompletion();
        else completionPopup.Follow(word, Editor.LineHeight);
    }

    private void CloseCompletion()
    {
        completionAsk?.Cancel();
        completing = null;
        completionPopup?.Close();
        LightBulbHearCompletion();
    }

    /// <summary>Takes a suggestion into the text: resolved first when the server holds back its extra edits (JDT LS adds a
    /// type's import only then), and applied to the text as it reads now.</summary>
    private async Task AcceptCompletionAsync(CompletionChoice choice)
    {
        if (completing is not { } session) return;
        CodeEditor editor = Editor;
        CloseCompletion();
        if (session.Assist is { } assist)
        {
            AcceptAssistChoice(session, assist, choice);
            return;
        }
        JsonElement item = choice.Item;
        if (session.Mark?.WhyNot is null && !item.TryGetProperty("additionalTextEdits", out _) && item.TryGetProperty("data", out _) && session.Client is not null)
        {
            try
            {
                using CancellationTokenSource resolving = CancellationTokenSource.CreateLinkedTokenSource(semanticLifetime.Token);
                resolving.CancelAfter(TimeSpan.FromSeconds(2));
                JsonElement resolved = await session.Client.RequestAsync("completionItem/resolve", item, resolving.Token);
                if (resolved.ValueKind == JsonValueKind.Object) item = resolved.Clone();
            }
            catch (Exception error) when (error is OperationCanceledException or InvalidOperationException or IOException) { /* insert it unresolved */ }
        }
        if (SourcePath != session.Path || !Shows(editor, session.Document)) return;
        var snapshot = session.Document.Snapshot;
        int caret = Editor.Selections.Primary.Caret;
        if (caret < session.WordStart || CompletionModel.WordStart(snapshot, caret) != session.WordStart) return;
        // Of another model by now: what a command puts in is left out whole, as the item's own edit then takes text away; else its own text goes in, without the import that model named.
        bool isOwn = item.TryGetProperty("wayfarerTemplate", out _) || item.TryGetProperty("wayfarerPostfix", out _);
        if (!isOwn && session.Mark?.WhyNot is { } gone)
        {
            if (item.TryGetProperty("command", out JsonElement by) && by.ValueKind == JsonValueKind.Object)
            {
                StatusText = $"The suggestion was not inserted: {gone}";
                Editor.Focus();
                return;
            }
            if (item.TryGetProperty("additionalTextEdits", out _))
            {
                StatusText = $"The suggestion was inserted without its import: {gone}";
                item = JsonSerializer.SerializeToElement(item.EnumerateObject().Where(part => part.Name != "additionalTextEdits").ToDictionary(part => part.Name, part => part.Value));
            }
        }
        // A template or postfix item of our own: expanded by Snippet.Parse from its text, not the item's.
        string language = TemplateLanguage(session.Path) ?? string.Empty;
        if (item.TryGetProperty("wayfarerTemplate", out JsonElement templateKey) && templateKey.GetString() is { } key)
        {
            // Re-checked as it is accepted: the place may no longer be where the template's scope stands.
            if (Templates.All.FirstOrDefault(t => t.Key == key) is { } template
                && LiveTemplates.AvailableAt(snapshot.ToString(), session.WordStart, template.Scope, language == "kotlin"))
            {
                ExpandLive(template, session.WordStart, caret);
            }
            Editor.Focus();
            return;
        }
        if (item.TryGetProperty("wayfarerPostfix", out JsonElement postfixKey) && postfixKey.GetString() is { } pkey
            && Templates.Postfix.FirstOrDefault(p => $"{p.Language}:{p.Name}" == pkey) is { } postfix
            && session.WordStart > 0
            && LiveTemplates.ExpressionBefore(snapshot.ToString(), session.WordStart - 1, language == "kotlin") is { } wrapped
            && (!postfix.Statement || LiveTemplates.WholeStatement(snapshot.ToString(), wrapped)))
        {
            ExpandPostfix(postfix, wrapped, caret);
            Editor.Focus();
            return;
        }
        try
        {
            if (CompletionModel.IsSnippet(item))
            {
                var (extra, replace, snippet) = CompletionModel.SnippetEdits(snapshot, item, session.WordStart, caret, Editor.Indent);
                if (extra.Count > 0)
                {
                    SelectionSet before = SelectionSet.Single(caret);
                    session.Document.Edit(extra, before, TextEditing.MapThrough(before, extra));
                }
                Editor.InsertSnippet(replace, snippet);
            }
            else
            {
                var (edits, after) = CompletionModel.Edits(snapshot, item, session.WordStart, caret);
                session.Document.Edit(edits, SelectionSet.Single(caret), SelectionSet.Single(after));
                Editor.GoTo(session.Document.Snapshot.GetPosition(after));
                HoldCaretLineAsEdited();
            }
        }
        catch (InvalidDataException error)
        {
            ToolDock.ShowBehind(Shell.ToolWindowIds.Build);
            BuildTool.AppendError(error.Message);
            Editor.Focus();
            return;
        }
        if (item.TryGetProperty("command", out JsonElement command) && session.Client is { HasExited: false } client)
            await RunCompletionCommandAsync(session, client, item, command);
        if (ReferenceEquals(Editor, editor)) Editor.Focus();
    }

    /// <summary>Runs a suggestion's command, which kotlin-lsp's carry: its item's own edit only takes the text back to what
    /// the server was asked about, and the command sends the insertion (the name, its import, a call's parentheses) back as
    /// an edit of this file to apply.</summary>
    private async Task RunCompletionCommandAsync(CompletionSession session, JvmLanguageClient client, JsonElement item, JsonElement command)
    {
        if (command.ValueKind != JsonValueKind.Object || !command.TryGetProperty("command", out JsonElement named) ||
            named.ValueKind != JsonValueKind.String || named.GetString() is not { Length: > 0 } name || !client.Commands.Contains(name))
            return;
        JsonElement? arguments = command.TryGetProperty("arguments", out JsonElement given) ? given : null;
        CodeEditor editor = Editor;
        using CancellationTokenSource running = CancellationTokenSource.CreateLinkedTokenSource(semanticLifetime.Token);
        running.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            await client.ExecuteCommandAsync(name, arguments,
                edit => Dispatcher.UIThread.InvokeAsync(() => ApplyCompletionEdit(editor, session, item, edit)).GetTask(), running.Token, session.Mark);
        }
        catch (Exception error) when (error is OperationCanceledException or TimeoutException or IOException)
        {
            // The suggestion's text stays as it was; nothing more to take in.
        }
        catch (InvalidOperationException error)
        {
            StatusText = "The suggestion could not be completed: " + error.Message;
        }
    }

    /// <summary>A workspace edit a suggestion's command asks for, applied to the file it was asked in, as one step of Undo;
    /// refused for another file, or where the text is no longer what the server last read.</summary>
    private bool ApplyCompletionEdit(CodeEditor editor, CompletionSession session, JsonElement item, JsonElement edit)
    {
        if (SourcePath != session.Path || !Shows(editor, session.Document) || session.Mark?.WhyNot is not null || ModelAt(session.Path) is not { } model ||
            !sentSources.TryGetValue(session.Path, out var sent) || sent.Text.ToString() != session.Document.Snapshot.ToString())
            return false;
        // The one file is in the opened folder, also where that has no build of its own.
        Dictionary<string, JsonElement> files = JvmSemanticEdits.Documents(edit, Session?.Snapshot?.Root ?? Session?.Root ?? model.Root, path => sentSources.TryGetValue(path, out var known) ? known.Version : null);
        if (files.Count != 1 || !files.TryGetValue(session.Path, out JsonElement changes))
            return false;
        TextSnapshot text = session.Document.Snapshot;
        TextEdit[] edits = [.. changes.EnumerateArray()
            .Select(e => JvmSemanticEdits.Edit(text, e.GetProperty("range"), e.GetProperty("newText").GetString() ?? ""))
            .OrderBy(e => e.Start)];
        if (edits.Length == 0) return true;
        SelectionSet before = Editor.Selections;
        SelectionSet after = CaretAfterCompletion(before, edits, item);
        session.Document.Edit(edits, before, after);
        Editor.GoTo(session.Document.Snapshot.GetPosition(after.Primary.Caret));
        HoldCaretLineAsEdited();
        return true;
    }

    /// <summary>Where the caret goes once a suggestion's command has edited the file: past the text inserted where it stood
    /// (kotlin-lsp inserts the rest of the name at the caret, "ting" after "Gree"), inside the parentheses of a call that
    /// takes arguments; elsewhere it keeps its place among the edits.</summary>
    internal static SelectionSet CaretAfterCompletion(SelectionSet before, IReadOnlyList<TextEdit> edits, JsonElement item)
    {
        int caret = before.Primary.Caret;
        int at = edits.ToList().FindIndex(e => e.Start <= caret && caret <= e.Start + e.Length);
        if (at < 0)
            return TextEditing.MapThrough(before, edits);
        TextEdit touching = edits[at];
        int shift = edits.Where(e => e.Start < touching.Start).Sum(e => e.Text.Length - e.Length);
        int after = touching.Start + shift + touching.Text.Length;
        bool takesArguments = item.TryGetProperty("labelDetails", out JsonElement details) && details.ValueKind == JsonValueKind.Object &&
            details.TryGetProperty("detail", out JsonElement detail) && detail.ValueKind == JsonValueKind.String &&
            detail.GetString() is ['(', _, ..] parameters && !parameters.StartsWith("()", StringComparison.Ordinal);
        if (takesArguments && touching.Text.EndsWith("()", StringComparison.Ordinal))
            after--;
        return SelectionSet.Single(after);
    }

    private static Window ChoiceDialog(string title, Control content, string acceptText, out Button accept)
    {
        Window dialog = new() { Title = title, Width = 580, Height = 340, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        Button ok = new() { Content = acceptText }, cancel = new() { Content = "Cancel" };
        accept = ok;
        ok.Click += (_, _) => dialog.Close(true);
        cancel.Click += (_, _) => dialog.Close(false);
        StackPanel buttons = new() { Orientation = Orientation.Horizontal, Spacing = 8, Children = { ok, cancel } };
        DockPanel.SetDock(buttons, Dock.Bottom);
        dialog.Content = new DockPanel { Margin = new(12), Children = { buttons, content } };
        return dialog;
    }

    /// <summary>Renames the symbol at a place in a file across the workspace through its language server, writing every
    /// touched file (each saved already) as one change Undo Workspace Rename takes back. Applied at once, but after a
    /// review of its edits where the mixed Java and Kotlin rename could not be coordinated; each file's edits applied, or
    /// null when the review was declined.</summary>
    private async Task<IReadOnlyDictionary<string, TextEdit[]>?> RenameSymbolAsync(string path, TextPosition caret, string newName, string? oldName = null)
    {
        var origin = Editor;
        var document = origin.Document;
        var token = semanticLifetime.Token;
        // Where builds are linked it is the model of the file's own, as an agent's rename is.
        var snapshot = RenamedIn(Session!, path) ?? Session!.Snapshot;
        string root = Session!.Root;
        var versions = OpenSourcePaths.ToDictionary(p => p, p => FindOpenDocument(p)!.Version, PathNames.Comparer);
        List<JvmAnswerMark> marks = [];
        Validate();
        var client = await LanguageClientAsync(path, token);
        marks.Add(await client.MarkAsync(isNewest: true, token));
        var result = await client.RequestAsync("textDocument/rename", new { textDocument = DocumentId(path), position = Point(caret), newName }, token);
        Validate();
        // What is open is read here, and the files and what becomes of them off the window's thread: none is changed before Validate, which is asked again.
        Dictionary<string, int> sent = sentSources.ToDictionary(pair => pair.Key, pair => pair.Value.Version, PathNames.Comparer);
        Dictionary<string, (bool Modified, TextSnapshot Text)> open = new(PathNames.Comparer);
        foreach (string source in versions.Keys) open[source] = (FindOpenDocument(source)!.IsModified, FindOpenDocument(source)!.Snapshot);
        // Each file's text that the edits are of: one that is another as they are put in it refuses them.
        Dictionary<string, string> texts = new(PathNames.Comparer);
        var (files, changes, lines) = await Task.Run(() =>
        {
            var documents = JvmSemanticEdits.Documents(result, root, p => sent.TryGetValue(p, out int version) ? version : null);
            Dictionary<string, List<TextEdit>> edited = new(PathNames.Comparer);
            foreach (var (file, edits) in documents)
            {
                token.ThrowIfCancellationRequested();
                var source = TextSnapshot.From((FileText.Load(file) ?? throw new IOException("Cannot read " + file)).Text);
                texts[file] = source.ToString();
                edited[file] = [.. edits.EnumerateArray().Select(e => JvmSemanticEdits.Edit(source, e.GetProperty("range"), e.GetProperty("newText").GetString()!)).OrderBy(e => e.Start)];
            }
            var (made, said) = Planned(edited);
            return (edited, made, said);
        }, token);
        if (snapshot is not null)
        {
            // What was found is added where all of it was.
            Dictionary<string, List<TextEdit>> found = files.ToDictionary(pair => pair.Key, pair => pair.Value.ToList(), PathNames.Comparer);
            (bool coordinated, string? note, bool whole) = await CoordinateMixedRenameAsync(snapshot, BuildOf(path).Build is { IsLink: true } ? snapshot.Root : root, found, texts, newName, marks, token);
            if (coordinated)
            {
                files = found;
                (changes, lines) = await Task.Run(() => Planned(files), token);
            }
            // One that could not look at every source is never applied by itself, however little it changes.
            if (note is not null && (changes.Count > 1 || !whole))
            {
                Validate();
                lines.Insert(0, $"Note: {note} Review edits carefully before applying.");
                var review = ChoiceDialog("Review Rename", new ListBox { ItemsSource = lines }, "Apply", out _);
                if (!await review.ShowDialog<bool>(this)) return null;
            }
        }
        Validate();
        Dictionary<string, TextEdit[]> applied = files.ToDictionary(pair => pair.Key, pair => pair.Value.OrderBy(e => e.Start).ToArray(), PathNames.Comparer);
        using (Shell.Editors.CommandHistory.Recording recording = Commands.Record(oldName is { } old ? $"Rename {old} to {newName}" : $"Rename to {newName}"))
        {
            foreach (SemanticFileChange change in changes)
            {
                if (documents.Values.FirstOrDefault(d => PathNames.Same(d.Path, change.Path)) is { } doc)
                {
                    recording.Watch(doc, saved: true);
                }
                else
                {
                    recording.WroteClosed(change.Path, change.Before, change.After);
                }
            }
            ApplyRename(changes, false);
        }
        lastRename = changes;
        return applied;

        (List<SemanticFileChange> Changes, List<string> Lines) Planned(Dictionary<string, List<TextEdit>> edited)
        {
            RenamePlanning?.Invoke();
            List<SemanticFileChange> made = [];
            List<string> said = [];
            foreach (var (file, replacements) in edited)
            {
                token.ThrowIfCancellationRequested();
                byte[] bytes = File.ReadAllBytes(file);
                FileText disk = FileText.Load(file) ?? throw new IOException("Cannot read " + file);
                if (disk.IsBinary || open.TryGetValue(file, out var shown) && (shown.Modified || shown.Text.ToString() != disk.Text))
                    throw new InvalidOperationException("Save or reload " + file + " before renaming.");
                if (disk.Text != texts[file]) throw new InvalidOperationException("The file changed: " + file);
                var source = TextSnapshot.From(disk.Text);
                var ordered = replacements.OrderBy(e => e.Start).ToArray();
                foreach (var change in ordered)
                {
                    var location = source.GetPosition(change.Start);
                    said.Add($"{Path.GetRelativePath(root, file)}  {location.Line + 1}:{location.Column + 1}  {source.GetText(change.Start, change.Length)} → {change.Text}");
                }
                made.Add(new(file, disk, source.Apply(ordered).ToString(), bytes));
            }
            return (made, said);
        }

        void Validate()
        {
            token.ThrowIfCancellationRequested();
            WorkspaceTrust.Check(root);
            if (Session?.WhyNotWhole() is { } older)
                throw new InvalidOperationException($"Nothing was renamed. {older}.");
            if (Gone(marks) is { } gone)
                throw new KotlinAnswerNotCurrentException($"Nothing was renamed. {gone}");
            if (!ReferenceEquals(Session is { } now ? RenamedIn(now, path) ?? now.Snapshot : null, snapshot) || SourcePath != path || !Shows(origin, document) ||
                OpenSourcePaths.Count != versions.Count ||
                versions.Any(kv => FindOpenDocument(kv.Key)?.Version != kv.Value))
                throw new InvalidOperationException("The workspace changed. Request a new preview.");
        }
    }

    /// <summary>Completes a rename of a method that Java and Kotlin both call, where the project's sources are of both: each server renames its own language's,
    /// and <see cref="MixedMethodRename"/> finds what they left. The sources are read off the window's thread, and the servers asked on it.</summary>
    /// <param name="snapshot">The model the rename is of.</param>
    /// <param name="root">The project's folder.</param>
    /// <param name="edits">The edits of each file, to which those found are added.</param>
    /// <param name="texts">The text of each file that its edits are of, to which those of the files found are added.</param>
    /// <param name="newName">The new name.</param>
    /// <param name="marks">What the answers the rename is made of are of, to which those had here are added: each is to stand still as it is applied (<see cref="Gone"/>).</param>
    /// <param name="token">Stops it.</param>
    /// <returns>Whether the edits are whole now, what could not be told where they may not be, and whether every source was looked at; no note for a project
    /// known to be of one language.</returns>
    private async Task<(bool Coordinated, string? Note, bool Whole)> CoordinateMixedRenameAsync(WorkspaceSnapshot snapshot, string root, Dictionary<string, List<TextEdit>> edits,
        Dictionary<string, string> texts, string newName, List<JvmAnswerMark> marks, CancellationToken token)
    {
        const string Unseen = "Not every source of the project could be looked at, so a use of the name in the other language may be left.";
        (IReadOnlyList<string> languages, bool all) = await SourceLanguagesAsync(snapshot, token);
        if (languages.Count < 2) return (false, all ? null : Unseen, all);
        try
        {
            return await Task.Run<(bool, string?, bool)>(async () =>
            {
                MixedMethodRename coordinator = new(snapshot, root, token);
                if (coordinator.Incomplete) return (false, Unseen, false);
                if (!coordinator.Mixed) return (false, null, true);
                if (edits.Keys.FirstOrDefault(file => coordinator.TextOf(file) is { } text && text != texts[file]) is { } other) return (false, $"{Path.GetFileName(other)} is not on the disk as the rename read it.", true);
                string? note;
                try
                {
                    note = await coordinator.CoordinateAsync(edits, newName, (file, at) => Dispatcher.UIThread.InvokeAsync(async () =>
                    {
                        JvmLanguageClient client = await LanguageClientAsync(file, token);
                        // Where the name is used is asked as for navigation, but it is to change files.
                        marks.Add(await client.MarkAsync(isNewest: true, token));
                        return await client.RequestAsync("textDocument/definition", new { textDocument = DocumentId(file), position = Point(at) }, token);
                    }));
                }
                finally
                {
                    foreach (string file in edits.Keys.Where(file => !texts.ContainsKey(file))) texts[file] = coordinator.TextOf(file)!;
                }
                if (note is null) coordinator.Revalidate();
                return (note is null, note, true);
            }, token);
        }
        // Which uses the other language has is not known: a rename without them would leave them as they are.
        catch (KotlinAnswerNotCurrentException) { throw; }
        catch (Exception error) when (error is IOException or InvalidOperationException)
        {
            return (false, error.Message, true);
        }
    }

    /// <summary>Why a change made of these answers is not to be applied any more; null while each stands.</summary>
    private static string? Gone(List<JvmAnswerMark> marks) => marks.Select(mark => mark.WhyNot).FirstOrDefault(why => why is not null);

    /// <summary>Called as a rename's changes are worked out: a seam for tests.</summary>
    internal Action? RenamePlanning { get; set; }

    private Task UndoRenameAsync()
    {
        ApplyRename(lastRename!, true);
        lastRename = null;
        return Task.CompletedTask;
    }

    private void ApplyRename(IReadOnlyList<SemanticFileChange> changes, bool undo)
    {
        string root = PathNames.Canonical(Session!.Root);
        foreach (var change in changes)
        {
            // Asked again as it is written: a link may lead a folder elsewhere since the server named the file.
            if (!PathNames.IsUnder(PathNames.Canonical(change.Path), root))
                throw new InvalidOperationException($"{change.Path} is not in {root} any more.");
            var doc = FindOpenDocument(change.Path);
            if (doc != null && (doc.IsReadOnly || doc.IsModified || doc.Snapshot.ToString() != (undo ? change.After : change.Before.Text)))
                throw new InvalidOperationException("The document changed: " + change.Path);
        }
        SemanticFileTransaction.Write(changes, undo);
        foreach (var change in changes)
        {
            if (FindOpenDocument(change.Path) is not { } doc) continue;
            string text = undo ? change.Before.Text : change.After;
            doc.SetText(text, SelectionSet.Single(0));
            doc.MarkSaved();
            documents[change.Path].File = change.Before with { Text = text };
        }
    }
}

