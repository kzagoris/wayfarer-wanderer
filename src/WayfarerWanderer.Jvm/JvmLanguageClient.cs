using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using Passenger.Core;

namespace WayfarerWanderer.Jvm;

/// <summary>One project window's JSON-RPC conversation with one language server, over a
/// <see cref="ILanguageTransport"/>: a process's stdio in production, memory in tests.</summary>
public sealed partial class JvmLanguageClient : IAsyncDisposable
{
    private readonly ILanguageTransport transport;
    private readonly string? state;
    private readonly bool ownsState;
    private readonly FileStream? stateLock;
    private readonly object[] folders;
    private readonly ConcurrentDictionary<int, TaskCompletionSource<JsonElement>> pending = new();

    /// <summary>The commands given up on that the server has not answered yet, each done as it does: it may still be working
    /// at one, and send its edit, which says nothing of the command it is of.</summary>
    private readonly ConcurrentDictionary<int, TaskCompletionSource> givenUp = new();

    /// <summary>How long a command waits for the server to answer one given up on before it.</summary>
    internal TimeSpan LongestGivenUp { get; set; } = TimeSpan.FromSeconds(10);
    private readonly ConcurrentDictionary<string, IReadOnlyList<JvmDiagnostic>> diagnostics = new(PathNames.Comparer);
    private readonly TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly string root;
    private WorkspaceSnapshot? snapshot;
    private JvmLanguageConfiguration configuration;
    private JavaFormatterSelection formatterChoice;
    private (string? Url, string? Profile) sentFormatter;
    private string lastError = "";
    private bool expiredBuild;

    /// <summary>The clearing of other projects' Kotlin indexes that began with this server; it ends with it.</summary>
    private Task clearing = Task.CompletedTask;
    private int nextId;
    private int ended;

    private readonly string language;
    private string[] bundles = [];

    private JvmLanguageClient(ILanguageTransport transport, string? state, bool ownsState, FileStream? stateLock, string root, string language,
        WorkspaceSnapshot? snapshot, JavaFormatterSelection? formatterChoice = null)
    {
        this.transport = transport;
        this.language = language;
        this.state = state;
        this.ownsState = ownsState;
        this.stateLock = stateLock;
        this.snapshot = snapshot;
        // The choice this client was started with, passed explicitly by its window (never a shared static a
        // Settings change elsewhere overwrites): pushed again by the window where it changed since.
        this.formatterChoice = formatterChoice ?? new(JavaFormatterChoice.IntelliJ, null, null);
        configuration = new(snapshot, language, formatterChoice: this.formatterChoice);
        (string? sentUrl, string? sentProfile, _) = configuration.FormatterNow();
        sentFormatter = (sentUrl, sentProfile);
        this.root = root;
        folders = [new { uri = new Uri(root).AbsoluteUri, name = Path.GetFileName(root) }];
        // Servers that never wait for readiness must not leave its failure unobserved.
        ready.Task.ContinueWith(task => _ = task.Exception, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);
        serving.Task.ContinueWith(task => _ = task.Exception, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);
        transport.Received += OnMessage;
        transport.ErrorLine += OnErrorLine;
        transport.Ended += OnEnded;
    }

    /// <summary>A client over a transport that needs no handshake, its server's whole capability set taken as offered:
    /// the language-session tests' server, answering through <see cref="InMemoryLanguageTransport"/>.</summary>
    internal static JvmLanguageClient Attach(ILanguageTransport transport, string language, string root, WorkspaceSnapshot? snapshot = null,
        IEnumerable<string>? commands = null, bool hasSignatureHelp = true, bool hasCodeActions = true,
        JavaFormatterSelection? formatterChoice = null, bool ready = true, bool hasTypeDefinition = true,
        bool? hasDocumentDiagnostics = null, string? state = null)
    {
        JvmLanguageClient client = new(transport, state, false, null, root, language, snapshot, formatterChoice)
        {
            HasHover = true, HasReferences = true, HasImplementation = true, HasTypeDefinition = hasTypeDefinition, HasTypeHierarchy = true, HasCallHierarchy = true, HasFoldingRanges = true,
            HasDocumentHighlights = true, HasSelectionRange = true, HasDocumentDiagnostics = hasDocumentDiagnostics ?? language == "kotlin",
            Formats = true, FormatsRanges = true, HasInlayHints = true, ResolvesInlayHints = true, HasSignatureHelp = hasSignatureHelp,
            HasCodeActions = hasCodeActions,
            Commands = commands?.ToHashSet(StringComparer.Ordinal) ?? new HashSet<string>(StringComparer.Ordinal),
        };
        if (ready) client.ready.TrySetResult();
        return client;
    }

    /// <summary>Starts a server. The Kotlin server of a project it is given the model of is started by its session (<see cref="JvmLanguageSession.StartKotlinAsync"/>): here it is refused.</summary>
    public static Task<JvmLanguageClient> StartAsync(string root, string language, CancellationToken cancel,
        WorkspaceSnapshot? snapshot = null, string? cacheRoot = null, JavaFormatterSelection? formatterChoice = null, int? heap = null, LinkedImports? owner = null) =>
        StartAsync(root, language, null, cancel, snapshot, cacheRoot, formatterChoice, heap, owner: owner);

    /// <summary>Starts the Java server of a folder with linked builds, for all of them.</summary>
    public static Task<JvmLanguageClient> StartAsync(string root, JavaModels models, CancellationToken cancel, string? cacheRoot = null, JavaFormatterSelection? formatterChoice = null, int? heap = null,
        LinkedImports? owner = null)
    {
        ArgumentNullException.ThrowIfNull(models);
        return StartAsync(root, "java", null, cancel, models.Own, cacheRoot, formatterChoice, heap, models, owner);
    }

    /// <param name="root">The project's folder.</param>
    /// <param name="language">The server's language.</param>
    /// <param name="kotlin">For the Kotlin server, by which route it comes by the project's model: never guessed where the project is not known.</param>
    /// <param name="cancel">Gives it up.</param>
    /// <param name="snapshot">The project's model.</param>
    /// <param name="cacheRoot">Where the server keeps what it makes of the project.</param>
    /// <param name="formatterChoice">The Java formatter.</param>
    /// <param name="heap">The Java server's memory.</param>
    internal static async Task<JvmLanguageClient> StartAsync(string root, string language, KotlinStart? kotlin, CancellationToken cancel,
        WorkspaceSnapshot? snapshot = null, string? cacheRoot = null, JavaFormatterSelection? formatterChoice = null, int? heap = null, JavaModels? several = null,
        LinkedImports? owner = null)
    {
        WorkspaceTrust.Check(root);
        cancel.ThrowIfCancellationRequested();
        if (language == "kotlin")
        {
            kotlin ??= snapshot is null ? throw new InvalidOperationException("The Kotlin language server is started for a project that was read, or by a route that is named.")
                : new(KotlinServerInstall.Find(), KotlinModelRoute.Of(snapshot, root), null);
            if (snapshot is not null && KotlinModelRoute.Of(snapshot, root).IsGiven != kotlin.Route.IsGiven || kotlin.Route.IsGiven != kotlin.Models is not null)
                throw new InvalidOperationException("The Kotlin language server is not to import a Gradle or Maven project itself.");
            if (kotlin.Route.IsGiven && KotlinWorkspaceFormat.Refusal(kotlin.Install.Version) is { } refusal) throw new KotlinLanguageServerUnusableException(kotlin.Install.Home, refusal);
            if (kotlin.Models is { } given && await given.WhyNoneAsync(cancel).ConfigureAwait(false) is { } none) throw new KotlinAnswerNotCurrentException(none);
        }
        await ShellReady.Landed.WaitAsync(cancel).ConfigureAwait(false);
        (string state, bool ownsState, FileStream? stateLock) = AcquireState(cacheRoot, language);
        JvmLanguageClient? client = null;
        string? kotlinHome = null;
        try
        {
            if (!ownsState && language == "java")
            {
                PrepareJdtCache(state);
                DropWorkspaceFromBefore(state);
            }
            int memory = heap ?? (several is null ? JavaServerHeap.For(snapshot) : JavaServerHeap.For(several.Snapshots));
            kotlinHome = kotlin?.Install.Home;
            ProcessStartInfo? start = kotlin?.Install.Connect is null ? JvmLanguageServers.Command(language, root, state, snapshot: snapshot, heap: memory, kotlinHome: kotlinHome, all: several?.Snapshots) : null;
            // JDT LS loads Wayfarer's extension, which makes its projects. Without it a Java file is still read by itself.
            string[] bundles = [];
            string? bundleProblem = null;
            if (language == "java")
            {
                try { bundles = [await JdtlsKotlinBundle.EnsureAsync(JvmLanguageServers.JdtHome(), cancel).ConfigureAwait(false)]; }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    bundleProblem = error.Message;
                }
            }
            if (several?.Readying is { } readying) await readying().ConfigureAwait(false);
            // The command runs code of the builds' own, a Lombok of theirs: none starts by a build that went as the extension was made ready.
            while (several is not null)
            {
                (JavaModels? left, WorkspaceSnapshot? own) = several.Left() ?? throw new OperationCanceledException("The builds that the Java server was to start for are gone.");
                if (ReferenceEquals(left, several)) break;
                (several, snapshot) = (left, own);
                memory = heap ?? (several is null ? JavaServerHeap.For(snapshot) : JavaServerHeap.For(several.Snapshots));
                start = JvmLanguageServers.Command(language, root, state, snapshot: snapshot, heap: memory, all: several?.Snapshots);
            }
            ILanguageTransport? transport = kotlin?.Install.Connect?.Invoke();
            if (transport is null)
            {
                if (kotlin is not null) WorkspaceTrust.Check(root);
                start!.RedirectStandardInput = start.RedirectStandardOutput = start.RedirectStandardError = true;
                Process process = await ChildProcesses.StartAsync(start).ConfigureAwait(false);
                ChildProcesses.HoldFamily(process);
                transport = new ProcessLanguageTransport(process, language == "kotlin" ? "Kotlin language server" : "Java language server");
            }
            kotlin?.Install.Reached?.Invoke(transport);
            client = new(transport, state, ownsState, stateLock, root, language, snapshot, formatterChoice)
            {
                BundleProblem = bundleProblem, bundles = bundles, Heap = memory,
                lombok = language != "java" ? null : several is null ? JdtlsLombok.Jar(snapshot, JdtlsLombok.Bundled()) : JdtlsLombok.JarOf(several.Snapshots, JdtlsLombok.Bundled()),
                JdtlsInstall = language == "java" ? JdtlsInstalls.Find() : null,
            };
            client.importing = owner?.Own;
            if (several is not null) client.Take(several);
            // Before it is told anything: what it says of the model from its first word on is heard.
            if (kotlin?.Models is { } models && await client.FollowModelAsync(models, kotlin.Install.Version, cancel, kotlin.Install.Settling, kotlin.Install.FirstLook).ConfigureAwait(false) is { } why) throw new KotlinAnswerNotCurrentException(why);
            if (kotlin is not null) WorkspaceTrust.Check(root);
            // A reload keeps the index the server was started with: it is named here alone.
            string? index = language == "kotlin" ? KotlinServerIndexes.Folder(state) : null;
            if (index is not null && !ownsState) KotlinServerIndexes.Note(state, root);
            object initializationOptions = client.HasGivenModel ? client.ModelOptions(index) : client.configuration.Init(bundles, indexFolder: index);
            JsonElement initialized = await client.RequestAsync("initialize", InitializeParameters(root, client.folders, initializationOptions), cancel).ConfigureAwait(false);
            JsonElement capabilities = initialized.ValueKind == JsonValueKind.Object && initialized.TryGetProperty("capabilities", out JsonElement caps) ? caps : default;
            JsonElement hints = capabilities.ValueKind == JsonValueKind.Object && capabilities.TryGetProperty("inlayHintProvider", out JsonElement provider) ? provider : default;
            JsonElement hover = capabilities.ValueKind == JsonValueKind.Object && capabilities.TryGetProperty("hoverProvider", out JsonElement hoverProvider) ? hoverProvider : default;
            client.HasHover = hover.ValueKind is JsonValueKind.True or JsonValueKind.Object;
            client.HasReferences = Offered(capabilities, "referencesProvider");
            client.HasDocumentHighlights = Offered(capabilities, "documentHighlightProvider");
            client.HasSelectionRange = Offered(capabilities, "selectionRangeProvider");
            client.HasImplementation = Offered(capabilities, "implementationProvider");
            client.HasTypeDefinition = Offered(capabilities, "typeDefinitionProvider");
            client.HasFoldingRanges = Offered(capabilities, "foldingRangeProvider");
            client.HasTypeHierarchy = Offered(capabilities, "typeHierarchyProvider");
            client.HasCallHierarchy = Offered(capabilities, "callHierarchyProvider");
            client.HasCodeActions = Offered(capabilities, "codeActionProvider");
            client.HasDocumentDiagnostics = Offered(capabilities, "diagnosticProvider");
            client.Formats = Offered(capabilities, "documentFormattingProvider");
            client.FormatsRanges = Offered(capabilities, "documentRangeFormattingProvider");
            if (capabilities.ValueKind == JsonValueKind.Object && capabilities.TryGetProperty("executeCommandProvider", out JsonElement runs)
                && runs.ValueKind == JsonValueKind.Object && runs.TryGetProperty("commands", out JsonElement named) && named.ValueKind == JsonValueKind.Array)
                client.Commands = named.EnumerateArray().Where(c => c.ValueKind == JsonValueKind.String).Select(c => c.GetString()!)
                    .ToHashSet(StringComparer.Ordinal);
            JsonElement signatureHelp = capabilities.ValueKind == JsonValueKind.Object && capabilities.TryGetProperty("signatureHelpProvider", out JsonElement helpProvider) ? helpProvider : default;
            client.HasSignatureHelp = signatureHelp.ValueKind is JsonValueKind.True or JsonValueKind.Object;
            if (signatureHelp.ValueKind == JsonValueKind.Object)
            {
                client.SignatureHelpTriggerCharacters = signatureHelp.TryGetProperty("triggerCharacters", out JsonElement triggers) && triggers.ValueKind == JsonValueKind.Array
                    ? [.. triggers.EnumerateArray().Where(t => t.ValueKind == JsonValueKind.String).Select(t => t.GetString()!)]
                    : [];
                client.SignatureHelpRetriggerCharacters = signatureHelp.TryGetProperty("retriggerCharacters", out JsonElement retriggers) && retriggers.ValueKind == JsonValueKind.Array
                    ? [.. retriggers.EnumerateArray().Where(t => t.ValueKind == JsonValueKind.String).Select(t => t.GetString()!)]
                    : [];
            }
            client.HasInlayHints = hints.ValueKind is JsonValueKind.True or JsonValueKind.Object;
            client.ResolvesInlayHints = hints.ValueKind == JsonValueKind.Object
                && hints.TryGetProperty("resolveProvider", out JsonElement resolves) && resolves.ValueKind == JsonValueKind.True;
            await client.NotifyAsync("initialized", new { }, cancel).ConfigureAwait(false);
            if (language == "java") await client.StartModelAsync(cancel).ConfigureAwait(false);
            if (index is not null && !ownsState && KotlinServerIndexes.AllOf(cacheRoot) is { } all)
            {
                CancellationToken closed = client.lifetime.Token;
                client.clearing = Task.Run(() => KotlinServerIndexes.ClearUnused(all, DateTime.UtcNow, closed), CancellationToken.None);
            }
            return client;
        }
        catch (Exception error)
        {
            if (client is not null) await client.DisposeAsync().ConfigureAwait(false);
            else
            {
                stateLock?.Dispose();
                if (ownsState)
                {
                    try { Directory.Delete(state, true); } catch (IOException) { }
                }
            }
            // Disposal drains stderr. The expiry notice can arrive after the LSP pipe closes.
            if (kotlinHome is not null && client?.expiredBuild == true && !cancel.IsCancellationRequested)
                throw new KotlinLanguageServerExpiredException(kotlinHome, error);
            // Stopped for its memory as it started: said as such, so its window answers as for a running one.
            if (client?.OverMemory is { } over && !cancel.IsCancellationRequested)
                throw new LanguageServerHeldTooMuchException(over, error);
            if (client?.OutOfMemory == true && !cancel.IsCancellationRequested)
                throw new LanguageServerOutOfMemoryException(client.Heap, error);
            throw;
        }
    }

    /// <summary>What a server is told as it starts: the folder, its options and all that this client does.</summary>
    internal static object InitializeParameters(string root, object[] folders, object initializationOptions) => new
    {
        processId = Environment.ProcessId, rootUri = new Uri(root).AbsoluteUri, rootPath = root,
        workspaceFolders = folders,
        initializationOptions,
        capabilities = new { workspace = new { configuration = true, workspaceFolders = true, applyEdit = true,
                workspaceEdit = new { documentChanges = true, resourceOperations = new[] { "create", "rename", "delete" } },
                inlayHint = new { refreshSupport = true } },
            textDocument = new { // JDT LS documents a suggestion only for a client that says documentation may wait to be resolved. Nothing
                // else may: an item is put in as it was listed, without waiting for the server.
                completion = new { completionItem = new { snippetSupport = true, documentationFormat = new[] { "markdown", "plaintext" },
                    resolveSupport = new { properties = new[] { "documentation" } } } },
                publishDiagnostics = new { relatedInformation = true, versionSupport = true },
                hover = new { dynamicRegistration = false, contentFormat = new[] { "markdown", "plaintext" } },
                documentSymbol = new { hierarchicalDocumentSymbolSupport = true },
                references = new { dynamicRegistration = false },
                documentHighlight = new { dynamicRegistration = false },
                selectionRange = new { dynamicRegistration = false },
                implementation = new { dynamicRegistration = false, linkSupport = true },
                typeDefinition = new { dynamicRegistration = false, linkSupport = true },
                foldingRange = new { dynamicRegistration = false },
                typeHierarchy = new { dynamicRegistration = false },
                callHierarchy = new { dynamicRegistration = false },
                // Reformat Code: the whole file, or the selected lines where the server formats a range.
                formatting = new { dynamicRegistration = false },
                rangeFormatting = new { dynamicRegistration = false },
                // An action's edit is worked out when it is chosen (codeAction/resolve). Asked for up front, JDT LS
                // works out every action's, and its "Ignore compiler problem(s)" does so by turning those problems
                // off in every project's settings: the file's warnings go, unasked.
                codeAction = new { dynamicRegistration = false, isPreferredSupport = true, dataSupport = true,
                    resolveSupport = new { properties = new[] { "edit" } },
                    codeActionLiteralSupport = new { codeActionKind = new { valueSet = new[] { "quickfix", "refactor", "refactor.extract", "refactor.extract.function", "refactor.extract.variable", "refactor.extract.constant", "refactor.inline", "refactor.rewrite", "source", "source.organizeImports" } } } },
                inlayHint = new { dynamicRegistration = false, resolveSupport = new { properties = new[] { "tooltip", "label.tooltip", "label.location" } } } } }
    };

    /// <summary>Uses a persistent per-workspace cache folder when one is given and no other window holds its lock;
    /// otherwise falls back to a private temporary folder deleted on exit.</summary>
    private static (string State, bool OwnsState, FileStream? Lock) AcquireState(string? cacheRoot, string language)
    {
        if (!string.IsNullOrWhiteSpace(cacheRoot))
        {
            try
            {
                string persistent = Path.Combine(cacheRoot, "lsp", language);
                Directory.CreateDirectory(persistent);
                FileStream held = new(Path.Combine(persistent, ".lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                return (persistent, false, held);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // Another window owns this workspace's cache, or the cache folder is not writable: use a private temp folder.
            }
        }
        // In this Wayfarer's own helper folder, which the next Wayfarer removes should this one end without deleting it.
        return (HelperFolders.Private("wayfarer-lsp-"), true, null);
    }

    private static void PrepareJdtCache(string state)
    {
        try
        {
            string stampFile = Path.Combine(state, "jdtls.stamp");
            string current = JvmLanguageServers.JdtInstallationFingerprint();
            if (File.Exists(stampFile) && File.ReadAllText(stampFile).Trim() == current)
            {
                return;
            }
            string config = Path.Combine(state, "configuration");
            if (Directory.Exists(config))
            {
                Directory.Delete(config, true);
            }
            File.WriteAllText(stampFile, current);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            // A stamp that cannot be updated leaves JDT LS to refresh its own configuration.
        }
    }

    /// <summary>Counted up at each change to how the Java server's projects are made that those kept do not take by being made
    /// again: 1 is the first made of Wayfarer's own import, before which they were m2e's, Buildship's and Eclipse's.</summary>
    private const string WorkspaceVersion = "1";

    /// <summary>Drops, once per <see cref="WorkspaceVersion"/>, the workspace kept from an earlier one, whose projects lie in
    /// the user's own folders and would claim the same files.</summary>
    internal static void DropWorkspaceFromBefore(string state)
    {
        try
        {
            string stampFile = Path.Combine(state, "workspace.stamp");
            if (File.Exists(stampFile) && File.ReadAllText(stampFile) == WorkspaceVersion)
            {
                return;
            }
            string workspace = Path.Combine(state, "workspace");
            if (Directory.Exists(workspace))
            {
                Directory.Delete(workspace, true);
            }
            File.Delete(Path.Combine(state, "own-output.stamp"));
            File.WriteAllText(stampFile, WorkspaceVersion);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Tried again at the next start.
        }
    }

    public bool HasExited => transport.HasExited;

    /// <summary>The server's process, for what measures it; null for one that is not a process of ours.</summary>
    internal int? ServerProcessId => (transport as ProcessLanguageTransport)?.ProcessId;

    /// <summary>Why the server was stopped for the memory it held (<see cref="HelperWatchdog"/>); null for one that was not.</summary>
    public HelperOverMemory? OverMemory => (transport as ProcessLanguageTransport)?.OverMemory;

    /// <summary>The heap a Java server was started with, in MB.</summary>
    public int Heap { get; internal init; } = JavaServerHeap.Least;

    /// <summary>Whether the server ended because <see cref="Heap"/> was too little for it.</summary>
    public bool OutOfMemory => (transport as ProcessLanguageTransport)?.OutOfMemory == true;

    /// <summary>Whether the server said it gives hover documentation (<c>textDocument/hover</c>).</summary>
    public bool HasHover { get; private set; }

    /// <summary>Whether the server finds symbol references (<c>textDocument/references</c>).</summary>
    public bool HasReferences { get; private set; }

    /// <summary>Whether the server finds implementations (<c>textDocument/implementation</c>).</summary>
    public bool HasImplementation { get; private set; }

    /// <summary>Whether the server finds the declaration of a symbol's type (<c>textDocument/typeDefinition</c>).</summary>
    public bool HasTypeDefinition { get; private set; }

    /// <summary>Whether the server highlights a symbol's uses in its file (<c>textDocument/documentHighlight</c>).</summary>
    public bool HasDocumentHighlights { get; private set; }

    /// <summary>Whether the server answers selection ranges (<c>textDocument/selectionRange</c>), as it said when it
    /// started or registered since.</summary>
    public bool HasSelectionRange { get; private set; }

    /// <summary>Whether the server says what folds in a file (<c>textDocument/foldingRange</c>), as it said when it started
    /// or registered since.</summary>
    public bool HasFoldingRanges { get; private set; }

    /// <summary>Whether the server supports type hierarchy (<c>textDocument/prepareTypeHierarchy</c>).</summary>
    public bool HasTypeHierarchy { get; private set; }

    /// <summary>Whether the server supports call hierarchy (<c>textDocument/prepareCallHierarchy</c>).</summary>
    public bool HasCallHierarchy { get; private set; }

    /// <summary>Whether the server formats a file (<c>textDocument/formatting</c>), as it said when it started or
    /// registered since.</summary>
    public bool Formats { get; private set; }

    /// <summary>Whether the server formats part of a file (<c>textDocument/rangeFormatting</c>).</summary>
    public bool FormatsRanges { get; private set; }

    /// <summary>The commands the server runs itself (<c>executeCommandProvider</c>), as it said when it started: those of a
    /// suggestion's that are not the client's own (VS Code's <c>editor.action.triggerParameterHints</c>).</summary>
    public IReadOnlySet<string> Commands { get; private set; } = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>Handles a <c>workspace/applyEdit</c> request the server sends outside a command this client runs through
    /// <see cref="ExecuteCommandAsync(string, JsonElement?, Func{JsonElement, Task{bool}}, CancellationToken)"/>: the
    /// parameters of the request (its <c>edit</c> and <c>label</c>), answered with whether the edit was applied and, where
    /// it was not, why. Null refuses the edit cleanly. The window attaches its preview-and-apply handler here.</summary>
    public Func<JsonElement, CancellationToken, Task<(bool Applied, string? FailureReason)>>? ApplyEditHandler { get; set; }

    /// <summary>Cancelled when this client is disposed, so a handler waiting on the person does not wait on a dead client.</summary>
    private readonly CancellationTokenSource lifetime = new();

    /// <summary>Whether a server's capabilities offer a provider: <c>true</c>, or its options.</summary>
    private static bool Offered(JsonElement capabilities, string provider) =>
        capabilities.ValueKind == JsonValueKind.Object && capabilities.TryGetProperty(provider, out JsonElement offered)
        && offered.ValueKind is JsonValueKind.True or JsonValueKind.Object;

    /// <summary>Formatting the server registers or withdraws once running (<c>client/registerCapability</c>): Wayfarer
    /// asks for it up front, but a server may still register it later.</summary>
    private void Registered(JsonElement message, bool on)
    {
        if (!message.TryGetProperty("params", out JsonElement said) || said.ValueKind != JsonValueKind.Object)
            return;
        string list = on ? "registrations" : "unregisterations";
        if (!said.TryGetProperty(list, out JsonElement items) && !said.TryGetProperty("unregistrations", out items) || items.ValueKind != JsonValueKind.Array)
            return;
        foreach (JsonElement item in items.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("method", out JsonElement method))
                continue;
            if (method.ValueEquals("textDocument/formatting")) Formats = on;
            else if (method.ValueEquals("textDocument/rangeFormatting")) FormatsRanges = on;
            else if (method.ValueEquals("textDocument/references")) HasReferences = on;
            else if (method.ValueEquals("textDocument/implementation")) HasImplementation = on;
            else if (method.ValueEquals("textDocument/typeDefinition")) HasTypeDefinition = on;
            else if (method.ValueEquals("textDocument/foldingRange")) HasFoldingRanges = on;
            else if (method.ValueEquals("textDocument/prepareTypeHierarchy")) HasTypeHierarchy = on;
            else if (method.ValueEquals("textDocument/prepareCallHierarchy")) HasCallHierarchy = on;
            else if (method.ValueEquals("textDocument/signatureHelp")) HasSignatureHelp = on;
            else if (method.ValueEquals("textDocument/codeAction")) HasCodeActions = on;
            else if (method.ValueEquals("textDocument/documentHighlight")) HasDocumentHighlights = on;
            else if (method.ValueEquals("textDocument/selectionRange")) HasSelectionRange = on;
            else if (method.ValueEquals("textDocument/diagnostic")) HasDocumentDiagnostics = on;
        }
    }

    /// <summary>Whether the server said it gives inlay hints (<c>textDocument/inlayHint</c>).</summary>
    public bool HasInlayHints { get; private set; }

    /// <summary>Whether the server fills in a hint's tooltip when asked (<c>inlayHint/resolve</c>), which its hover card says.</summary>
    public bool ResolvesInlayHints { get; private set; }

    /// <summary>Whether the server gives a call's signature at the caret (<c>textDocument/signatureHelp</c>):
    /// Parameter Info.</summary>
    public bool HasSignatureHelp { get; private set; }

    /// <summary>Whether the server offers code actions (<c>textDocument/codeAction</c>): quick fixes and refactorings.</summary>
    public bool HasCodeActions { get; private set; }

    /// <summary>Whether the server supports per-document pull diagnostics (<c>textDocument/diagnostic</c>).</summary>
    public bool HasDocumentDiagnostics { get; private set; }

    /// <summary>The language this client serves (<c>"java"</c> or <c>"kotlin"</c>).</summary>
    public string Language => language;

    private int checkingDepth;

    /// <summary>Whether the server is running a re-check or reload round after initial readiness.</summary>
    public bool IsChecking => Volatile.Read(ref checkingDepth) > 0;

    /// <summary>Raised (possibly off the UI thread) when <see cref="IsChecking"/> changes.</summary>
    public event Action? CheckingChanged;

    private IDisposable BeginChecking()
    {
        if (!IsReady)
        {
            return NoopChecking.Instance;
        }
        if (Interlocked.Increment(ref checkingDepth) == 1)
        {
            CheckingChanged?.Invoke();
        }
        return new CheckingScope(this);
    }

    private void EndChecking()
    {
        if (Interlocked.Decrement(ref checkingDepth) == 0)
        {
            CheckingChanged?.Invoke();
        }
    }

    private sealed class NoopChecking : IDisposable
    {
        public static readonly NoopChecking Instance = new();
        public void Dispose() { }
    }

    private sealed class CheckingScope(JvmLanguageClient owner) : IDisposable
    {
        private int disposed;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) == 0)
            {
                owner.EndChecking();
            }
        }
    }

    /// <summary>The characters the server asks to be told it was typed for a signature (<c>signatureHelpProvider.triggerCharacters</c>).</summary>
    public IReadOnlyList<string> SignatureHelpTriggerCharacters { get; private set; } = [];

    /// <summary>The characters the server asks to be re-asked about for a signature already shown
    /// (<c>signatureHelpProvider.retriggerCharacters</c>).</summary>
    public IReadOnlyList<string> SignatureHelpRetriggerCharacters { get; private set; } = [];

    /// <summary>Why Wayfarer's JDT LS extension is unavailable, or null.</summary>
    public string? BundleProblem { get; private init; }

    /// <summary>Completes when the server reports that its import finished.</summary>
    public Task WaitUntilReadyAsync(CancellationToken cancel) => ready.Task.WaitAsync(TimeSpan.FromMinutes(5), cancel);

    /// <summary>Whether the server has said its import finished: JDT LS after Wayfarer's model is applied, and the
    /// Kotlin server after its <c>intellij/importLog</c> ends or its first useful answer.</summary>
    public bool IsReady => ready.Task.IsCompletedSuccessfully;

    /// <summary>What the server last said of its state (JDT LS's <c>language/status</c> message: "Importing Maven
    /// project(s)", "Ready"), or null before it said anything.</summary>
    public string? Status { get; private set; }

    /// <summary>Raised off the UI thread when readiness, status or Java import health changes, or the connection ends.</summary>
    public event Action? StatusChanged;

    /// <summary>Raised, on the reader's thread, when the server says the inlay hints it gave may have changed
    /// (<c>workspace/inlayHint/refresh</c>): JDT LS once its build ends, so a file's hints asked for before are asked again.
    /// The Kotlin server never says so; its first answers, given while it still analyses, lack the types, so the end of
    /// each of its imports (<see cref="ImportEnded"/>) is taken to say it.</summary>
    public event Action? HintsChanged;

    /// <summary>Whether a notification is the Kotlin server's word that an import of the workspace ended, done or failed: the
    /// last line of its import's log (<c>intellij/importLog</c>), "Workspace imported successfully" with <c>succeeded</c>.</summary>
    public static bool ImportEnded(JsonElement notification) =>
        notification.ValueKind == JsonValueKind.Object
        && notification.TryGetProperty("method", out JsonElement method) && method.ValueEquals("intellij/importLog")
        && notification.TryGetProperty("params", out JsonElement said) && said.ValueKind == JsonValueKind.Object
        && (Flag(said, "succeeded") || Flag(said, "failed"));

    private static string? Text(JsonElement owner, string name) =>
        owner.ValueKind == JsonValueKind.Object && owner.TryGetProperty(name, out JsonElement text) && text.ValueKind == JsonValueKind.String ? text.GetString() : null;

    private static bool Flag(JsonElement owner, string name) => owner.TryGetProperty(name, out JsonElement flag) && flag.ValueKind == JsonValueKind.True;

    /// <summary>
    /// Tells the server the build model changed after a reimport. The Java server's projects are made of it again. The Kotlin
    /// server watches no build file itself: it imports again on <c>intellij/reloadWorkspace</c>, as JetBrains' own editor
    /// extension asks when a build file is saved. Its answer does not say what became of that: the end of its import does
    /// (<see cref="ImportEnded"/>). One that was given Wayfarer's model is asked by the session alone
    /// (<see cref="JvmLanguageSession.ReloadKotlinAsync"/>), and its <c>intellij/workspaceImportState</c> tells (<see cref="KotlinServerModel"/>).
    /// </summary>
    public async Task ReloadModelAsync(WorkspaceSnapshot next, CancellationToken cancel)
    {
        lock (modelGate)
        {
            // A snapshot older than the one it has, of the same project, came late: the newer stands.
            if (IsOlder(next, snapshot)) return;
            (snapshot, linked) = (next, null);
        }
        // Nothing of it is the Java server's to be told again: a formatter file that now resolves otherwise goes with the
        // next reformat (RefreshFormatterAsync).
        configuration = new(next, language, formatterChoice: formatterChoice);
        if (language == "java") await PublishModelAsync(cancel).ConfigureAwait(false);
        // One that has Wayfarer's model is given it by the session (KotlinModelLifecycle), never told to import.
        else if (models is null)
        {
            object options = configuration.Init(bundles);
            using IDisposable checking = BeginChecking();
            await RequestAsync("intellij/reloadWorkspace", new { initializationOptions = options }, cancel).ConfigureAwait(false);
            MarkKotlinReady();
        }
    }

    /// <summary>The same of the opened folder's own model, which is given only while the session that imports it still has it, and the folder is open and trusted.</summary>
    public Task ReloadModelAsync(WorkspaceSnapshot next, LinkedImports owner, CancellationToken cancel)
    {
        ArgumentNullException.ThrowIfNull(owner);
        importing = owner.Own;
        return ReloadModelAsync(next, cancel);
    }

    /// <summary>Whether <paramref name="next"/> is an earlier import of the project <paramref name="current"/> is of: a lower generation of the
    /// same folder, which the one session that imports it gave out before.</summary>
    internal static bool IsOlder(WorkspaceSnapshot next, WorkspaceSnapshot? current) =>
        current is not null && next.Generation < current.Generation && PathNames.Same(next.Root, current.Root);

    /// <summary>Has the Java server take the sources a build has just generated, in folders only the plugin that
    /// wrote them names (<see cref="GeneratedRoots"/>). Where that fails Java goes on without them.</summary>
    public async Task TakeGeneratedSourcesAsync(CancellationToken cancel = default)
    {
        if (language != "java") return;
        try
        {
            using CancellationTokenSource either = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, cancel);
            await WaitUntilReadyAsync(either.Token).ConfigureAwait(false);
            await PublishModelAsync(either.Token).ConfigureAwait(false);
        }
        catch (Exception error) when (error is OperationCanceledException or TimeoutException or IOException or InvalidOperationException or ObjectDisposedException)
        {
        }
    }

    /// <summary>The Java formatter choice this client was started or last pushed with.</summary>
    internal JavaFormatterSelection FormatterChoice => formatterChoice;

    /// <summary>Why this client's formatter choice fell back to IntelliJ IDEA's style (its file gone or
    /// unreadable, its profile unsettled); null where it did not.</summary>
    public string? FormatterFellBack => language == "java" ? configuration.FormatterFellBack : null;

    /// <summary>Sends the settings document for <paramref name="selection"/> without a restart: the configuration
    /// is remade against the model in force with that choice, so what the window's Settings now say is what the
    /// server is told.</summary>
    public async Task PushConfigurationAsync(JavaFormatterSelection selection, CancellationToken cancel)
    {
        formatterChoice = selection;
        configuration = new(snapshot, language, formatterChoice: selection, folder: linked is null ? null : root);
        (string? sentUrl, string? sentProfile, _) = configuration.FormatterNow();
        if (language == "java")
        {
            await NotifyAsync("workspace/didChangeConfiguration", new { settings = configuration.Document() }, cancel).ConfigureAwait(false);
        }
        sentFormatter = (sentUrl, sentProfile);
    }

    /// <summary>Checks the Java formatter file again (its existence and write time, not its contents) before a
    /// reformat, and pushes the settings again where what it resolves to changed since they were last sent: the
    /// fallback where the file has gone, the file again where it has returned. Returns why the choice falls back
    /// now, or null where it stands as chosen.</summary>
    public async Task<string?> RefreshFormatterAsync(CancellationToken cancel)
    {
        if (language != "java")
        {
            return null;
        }
        (string? Url, string? Profile, string? FellBack) now = configuration.FormatterNow();
        if ((now.Url, now.Profile) != sentFormatter)
        {
            await NotifyAsync("workspace/didChangeConfiguration", new { settings = configuration.Document() }, cancel).ConfigureAwait(false);
            sentFormatter = (now.Url, now.Profile);
        }
        return now.FellBack;
    }

    public Task NotifyAsync(string method, object parameters, CancellationToken cancel)
    {
        if (answering is { } server) NoteText(server, method, parameters);
        return SendAsync(new { jsonrpc = "2.0", method, @params = parameters }, cancel);
    }

    private readonly SemaphoreSlim commands = new(1);
    private volatile Func<JsonElement, Task<bool>>? commandEdits;
    private volatile JvmAnswerMark? commandOf;

    /// <summary>Runs a server's command (<c>workspace/executeCommand</c>) whose edits come back as <c>workspace/applyEdit</c>
    /// while it runs, as kotlin-lsp's completion does: each edit asked for then is handed to <paramref name="applyEdit"/>,
    /// which says whether it was applied. An edit asked for at any other time or after cancellation is refused.</summary>
    /// <param name="command">Its name.</param>
    /// <param name="arguments">What it is given.</param>
    /// <param name="applyEdit">Applies an edit.</param>
    /// <param name="cancel">Gives it up.</param>
    /// <param name="of">What it was offered by; what the server has now where null. Where that no longer stands nothing is run, and <see cref="KotlinAnswerNotCurrentException"/> says why:
    /// it is never run again by itself, as it may write. An edit that comes once it no longer stands is refused.</param>
    public Task<JsonElement> ExecuteCommandAsync(string command, JsonElement? arguments, Func<JsonElement, Task<bool>> applyEdit, CancellationToken cancel, JvmAnswerMark? of = null) =>
        ExecuteCoreAsync(command, arguments, applyEdit, cancel, of);

    /// <summary>Runs a server's command (<c>workspace/executeCommand</c>) whose edits come back as <c>workspace/applyEdit</c>
    /// while it runs, handed to <see cref="ApplyEditHandler"/> (the window's reviewed preview and apply) rather than to a
    /// caller-supplied function: for a code action that is only a server command, such as JDT LS's <c>java.action.*</c>.</summary>
    public Task<JsonElement> ExecuteCommandAsync(string command, JsonElement? arguments, CancellationToken cancel) =>
        ExecuteCoreAsync(command, arguments, null, cancel, null);

    private async Task<JsonElement> ExecuteCoreAsync(string command, JsonElement? arguments, Func<JsonElement, Task<bool>>? applyEdit, CancellationToken cancel, JvmAnswerMark? of)
    {
        await commands.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            // An edit of the one before, coming while this one runs, would be taken for this one's.
            await Task.WhenAll(givenUp.Values.Select(command => command.Task)).WaitAsync(LongestGivenUp, cancel).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            commands.Release();
            if (error is not TimeoutException) throw;
            throw new InvalidOperationException("The language server is still working at a command that was cancelled: try again in a while.");
        }
        of ??= Mark();
        if (of.WhyNot is { } gone)
        {
            commands.Release();
            throw new KotlinAnswerNotCurrentException(gone);
        }
        using CancellationTokenSource? active = applyEdit is null ? null : CancellationTokenSource.CreateLinkedTokenSource(cancel);
        Func<JsonElement, Task<bool>>? scoped = applyEdit is null || active is null ? null
            : edit => active.IsCancellationRequested ? Task.FromResult(false) : applyEdit(edit);
        commandEdits = scoped;
        commandOf = of;
        try
        {
            return await RequestAsync("workspace/executeCommand", arguments is { ValueKind: JsonValueKind.Array } given
                ? new { command, arguments = given } : new { command }, cancel).ConfigureAwait(false);
        }
        finally
        {
            active?.Cancel();
            commandOf = null;
            if (ReferenceEquals(commandEdits, scoped))
            {
                commandEdits = null;
            }
            commands.Release();
        }
    }

    /// <summary>Asks the server. One that has Wayfarer's model answers by the newest of it and of the file's text, or that it does not is thrown
    /// (<see cref="KotlinAnswerNotCurrentException"/>).</summary>
    public Task<JsonElement> RequestAsync(string method, object parameters, CancellationToken cancel) => answering is { } server && IsOfModel(method)
        ? AskByModelAsync(server, method, parameters, cancel) : RequestAsync(method, parameters, cancel, LongestAnswer);

    private async Task<JsonElement> RequestAsync(string method, object parameters, CancellationToken cancel, TimeSpan limit)
    {
        int id = Interlocked.Increment(ref nextId);
        TaskCompletionSource<JsonElement> answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
        pending[id] = answer;
        Task? written = null;
        try
        {
            if (HasExited) throw new IOException("Language server exited. " + LastWords);
            written = transport.SendAsync(JsonSerializer.SerializeToElement<object>(new { jsonrpc = "2.0", id, method, @params = parameters }), cancel);
            await SentAsync(written, cancel).ConfigureAwait(false);
            JsonElement result = await answer.Task.WaitAsync(limit, cancel).ConfigureAwait(false);
            if (language == "kotlin" && !IsReady && UsefulKotlinAnswer(method, result)) MarkKotlinReady();
            return result;
        }
        catch (Exception error) when (!HasExited && (error is TimeoutException || (error is OperationCanceledException && cancel.IsCancellationRequested)))
        {
            if (method == "workspace/executeCommand" && written is not null)
            {
                givenUp[id] = new(TaskCreationOptions.RunContinuationsAsynchronously);
                // Answered at the same moment, or given up on before a word of it was written, which is never answered:
                // nothing of it is to come. One whose writing has begun is finished, and answered.
                if (answer.Task.IsCompleted) Answered(id);
                _ = written.ContinueWith(_ => Answered(id), CancellationToken.None,
                    TaskContinuationOptions.OnlyOnCanceled | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
            // The server is told too, so an ask given up on stops taking its time.
            _ = NotifyAsync("$/cancelRequest", new { id }, CancellationToken.None)
                .ContinueWith(sent => _ = sent.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
            throw;
        }
        finally { pending.TryRemove(id, out _); }
    }

    /// <summary>Nothing more is to come of a command given up on.</summary>
    private void Answered(int command)
    {
        if (givenUp.TryRemove(command, out TaskCompletionSource? waited)) waited.TrySetResult();
    }

    /// <summary>Pulls fresh diagnostics for <paramref name="path"/> via <c>textDocument/diagnostic</c> when the server
    /// supports pull diagnostics (such as kotlin-lsp). Returns null when unsupported or unchanged, and where the text changed
    /// meanwhile, of which it will publish some.</summary>
    public async Task<IReadOnlyList<JvmDiagnostic>?> PullDiagnosticsAsync(string path, CancellationToken cancel)
    {
        if (!HasDocumentDiagnostics || HasExited)
        {
            return null;
        }
        using IDisposable checking = BeginChecking();
        long text = answering?.ChangeOf(path) ?? 0;
        JvmAnswerMark of = Mark(path);
        IReadOnlyList<JvmDiagnostic>? list;
        try { list = await PullAsync(path, cancel).ConfigureAwait(false); }
        catch (KotlinAnswerNotCurrentException) when (answering?.ChangeOf(path) != text) { return null; }
        if (list is null || (answering?.ChangeOf(path) ?? 0) != text)
        {
            return null;
        }
        // Asked again of a newer model meanwhile: what it said is of that.
        Keep(PathNames.Canonical(path), list, of.WhyNot is null ? of : Mark(path));
        return list;
    }

    private async Task<IReadOnlyList<JvmDiagnostic>?> PullAsync(string path, CancellationToken cancel) =>
        JvmDiagnostic.ParseDocumentReport(path, await RequestAsync("textDocument/diagnostic", new
        {
            textDocument = new { uri = new Uri(path).AbsoluteUri },
        }, cancel).ConfigureAwait(false));

    /// <summary>The project's own classes and members <paramref name="query"/> names, as <c>workspace/symbol</c> answers.
    /// JDT LS answers that with the JDK's and libraries' too, and may cut the list short, so it is asked for the sources'
    /// alone.</summary>
    public Task<JsonElement> OwnSymbolsAsync(string query, CancellationToken cancel) => language == "java"
        ? RequestAsync("java/searchSymbols", new { query, sourceOnly = true }, cancel)
        : RequestAsync("workspace/symbol", new { query }, cancel);

    /// <summary>Finds every reference to the symbol at 0-based <paramref name="line"/>:<paramref name="column"/>.</summary>
    public async Task<IReadOnlyList<JvmLocation>> ReferencesAsync(string path, int line, int column, bool includeDeclaration, CancellationToken cancel)
    {
        JsonElement answer = await RequestAsync("textDocument/references", new
        {
            textDocument = new { uri = new Uri(path).AbsoluteUri },
            position = new { line, character = column },
            context = new { includeDeclaration },
        }, cancel).ConfigureAwait(false);
        // The project's own: a JDK method's are in every JDK class that calls it too, hundreds of them.
        return [.. JvmNavigation.ParseLocations(answer).Where(use => use.LocalPath is not null)];
    }

    /// <summary>Every place the server says the symbol at 0-based <paramref name="line"/>:<paramref name="column"/>
    /// is declared (<c>textDocument/definition</c>), as locations stand: for telling a declaration from its uses.</summary>
    public async Task<IReadOnlyList<JvmLocation>> DefinitionLocationsAsync(string path, int line, int column, CancellationToken cancel)
    {
        JsonElement answer = await RequestAsync("textDocument/definition", new
        {
            textDocument = new { uri = new Uri(path).AbsoluteUri },
            position = new { line, character = column },
        }, cancel).ConfigureAwait(false);
        return JvmNavigation.ParseLocations(answer);
    }

    /// <summary>Finds implementations of the type or method at 0-based <paramref name="line"/>:<paramref name="column"/>.</summary>
    public async Task<IReadOnlyList<JvmLocation>> ImplementationAsync(string path, int line, int column, CancellationToken cancel)
    {
        JsonElement answer = await RequestAsync("textDocument/implementation", new
        {
            textDocument = new { uri = new Uri(path).AbsoluteUri },
            position = new { line, character = column },
        }, cancel).ConfigureAwait(false);
        return JvmNavigation.ParseLocations(answer);
    }

    /// <summary>Where the type of the symbol at 0-based <paramref name="line"/>:<paramref name="column"/> is declared
    /// (<c>textDocument/typeDefinition</c>).</summary>
    public async Task<IReadOnlyList<JvmLocation>> TypeDefinitionAsync(string path, int line, int column, CancellationToken cancel)
    {
        JsonElement answer = await RequestAsync("textDocument/typeDefinition", new
        {
            textDocument = new { uri = new Uri(path).AbsoluteUri },
            position = new { line, character = column },
        }, cancel).ConfigureAwait(false);
        return JvmNavigation.ParseLocations(answer);
    }

    /// <summary>The uses of the symbol at 0-based <paramref name="line"/>:<paramref name="column"/> highlighted in
    /// its file (<c>textDocument/documentHighlight</c>), each with its kind (1 Text, 2 Read, 3 Write).</summary>
    public async Task<IReadOnlyList<JvmDocumentHighlight>> DocumentHighlightsAsync(string path, int line, int column, CancellationToken cancel)
    {
        JsonElement answer = await RequestAsync("textDocument/documentHighlight", new
        {
            textDocument = new { uri = new Uri(path).AbsoluteUri },
            position = new { line, character = column },
        }, cancel).ConfigureAwait(false);
        return JvmNavigation.ParseDocumentHighlights(answer);
    }

    /// <summary>The selection-range chain at each of <paramref name="positions"/> (<c>textDocument/selectionRange</c>):
    /// one nested range per position, in order, each wider range its parent.</summary>
    public async Task<IReadOnlyList<JvmSelectionRange?>> SelectionRangesAsync(string path, IReadOnlyList<(int Line, int Column)> positions, CancellationToken cancel)
    {
        if (positions.Count == 0)
        {
            return [];
        }
        JsonElement answer = await RequestAsync("textDocument/selectionRange", new
        {
            textDocument = new { uri = new Uri(path).AbsoluteUri },
            positions = positions.Select(p => new { line = p.Line, character = p.Column }).ToArray(),
        }, cancel).ConfigureAwait(false);
        return JvmNavigation.ParseSelectionRanges(answer);
    }

    /// <summary>What folds in a file, as its server answers (<c>textDocument/foldingRange</c>).</summary>
    public async Task<IReadOnlyList<JvmFoldingRange>> FoldingRangesAsync(string path, CancellationToken cancel)
    {
        JsonElement answer = await RequestAsync("textDocument/foldingRange", new
        {
            textDocument = new { uri = new Uri(path).AbsoluteUri },
        }, cancel).ConfigureAwait(false);
        return JvmNavigation.ParseFoldingRanges(answer);
    }

    /// <summary>Prepares the type hierarchy root items at 0-based <paramref name="line"/>:<paramref name="column"/>.</summary>
    public async Task<IReadOnlyList<JvmHierarchyItem>> PrepareTypeHierarchyAsync(string path, int line, int column, CancellationToken cancel)
    {
        JsonElement answer = await RequestAsync("textDocument/prepareTypeHierarchy", new
        {
            textDocument = new { uri = new Uri(path).AbsoluteUri },
            position = new { line, character = column },
        }, cancel).ConfigureAwait(false);
        return JvmNavigation.ParseHierarchyItems(answer);
    }

    /// <summary>Finds direct supertypes of <paramref name="item"/>.</summary>
    public async Task<IReadOnlyList<JvmHierarchyItem>> SupertypesAsync(JvmHierarchyItem item, CancellationToken cancel)
    {
        JsonElement answer = await RequestAsync("typeHierarchy/supertypes", new { item = item.Raw }, cancel).ConfigureAwait(false);
        return JvmNavigation.ParseHierarchyItems(answer);
    }

    /// <summary>Finds direct subtypes of <paramref name="item"/>.</summary>
    public async Task<IReadOnlyList<JvmHierarchyItem>> SubtypesAsync(JvmHierarchyItem item, CancellationToken cancel)
    {
        JsonElement answer = await RequestAsync("typeHierarchy/subtypes", new { item = item.Raw }, cancel).ConfigureAwait(false);
        return JvmNavigation.ParseHierarchyItems(answer);
    }

    /// <summary>Prepares the call hierarchy root items at 0-based <paramref name="line"/>:<paramref name="column"/>.</summary>
    public async Task<IReadOnlyList<JvmHierarchyItem>> PrepareCallHierarchyAsync(string path, int line, int column, CancellationToken cancel)
    {
        JsonElement answer = await RequestAsync("textDocument/prepareCallHierarchy", new
        {
            textDocument = new { uri = new Uri(path).AbsoluteUri },
            position = new { line, character = column },
        }, cancel).ConfigureAwait(false);
        return JvmNavigation.ParseHierarchyItems(answer);
    }

    /// <summary>Finds incoming callers of <paramref name="item"/>.</summary>
    public async Task<IReadOnlyList<JvmCallItem>> IncomingCallsAsync(JvmHierarchyItem item, CancellationToken cancel)
    {
        JsonElement answer = await RequestAsync("callHierarchy/incomingCalls", new { item = item.Raw }, cancel).ConfigureAwait(false);
        return JvmNavigation.ParseCallItems(answer, incoming: true);
    }

    /// <summary>Finds outgoing callees of <paramref name="item"/>.</summary>
    public async Task<IReadOnlyList<JvmCallItem>> OutgoingCallsAsync(JvmHierarchyItem item, CancellationToken cancel)
    {
        JsonElement answer = await RequestAsync("callHierarchy/outgoingCalls", new { item = item.Raw }, cancel).ConfigureAwait(false);
        return JvmNavigation.ParseCallItems(answer, incoming: false);
    }

    private Task SendAsync(object message, CancellationToken cancel)
    {
        return SentAsync(transport.SendAsync(JsonSerializer.SerializeToElement(message), cancel), cancel);
    }

    private Task SentAsync(Task sending, CancellationToken cancel) =>
        language == "kotlin" && !sending.IsCompleted ? SentToKotlinAsync(sending, cancel) : sending;

    /// <summary>What the server said last, for the words of its end. The Kotlin server's own words may be a build's, and are not repeated.</summary>
    private string LastWords => language != "kotlin" ? lastError : OverMemory is { } over ? over.Message + ", and was stopped." : "";

    private void OnErrorLine(string line)
    {
        if (!string.IsNullOrWhiteSpace(line)) lastError = line;
        if (language == "kotlin" && line.Contains("This build of ", StringComparison.OrdinalIgnoreCase)
            && line.Contains(" has expired", StringComparison.OrdinalIgnoreCase))
            expiredBuild = true;
    }

    private void OnEnded() =>
        Fail(new IOException("Language server connection ended. " + LastWords));

    /// <summary>Ends the conversation: readiness and every waiting request fail once, and the UI hears of it.</summary>
    private void Fail(Exception error)
    {
        if (Interlocked.Exchange(ref ended, 1) != 0) return;
        LetModelGo("The Kotlin language server ended.");
        foreach (int command in givenUp.Keys) Answered(command);
        ready.TrySetException(error);
        serving.TrySetException(error);
        if (Interlocked.Exchange(ref checkingDepth, 0) > 0)
        {
            CheckingChanged?.Invoke();
        }
        StatusChanged?.Invoke();
        foreach (var answer in pending.Values)
            answer.TrySetException(error);
    }

    private void OnMessage(JsonElement message)
    {
        try
        {
            if (!message.TryGetProperty("id", out var id))
            {
                if (answering is { } server)
                {
                    if (message.TryGetProperty("method", out JsonElement says) && says.ValueEquals("intellij/ready-for-test")) looked.TrySetResult();
                    models!.Take(server, message);
                }
                // Of one that has Wayfarer's model the import's log is not the end: OnModelChanged says these.
                else if (ImportEnded(message))
                {
                    if (language == "kotlin") MarkKotlinReady();
                    HintsChanged?.Invoke();
                }
                if (message.TryGetProperty("method", out var notice))
                {
                    string? name = notice.GetString();
                    // The Kotlin server's import log is not repeated: it has a build's own words.
                    if (name == "language/status" && message.TryGetProperty("params", out var said))
                    {
                        if (Text(said, "message") is { Length: > 0 } text)
                            Status = text;
                        // Started comes before JDT LS has removed the Java nature of projects with no classpath yet.
                        if (Text(said, "type") is "ServiceReady") serving.TrySetResult();
                        StatusChanged?.Invoke();
                    }
                    else if (name == "textDocument/publishDiagnostics" && message.TryGetProperty("params", out var diagParams)
                        && JvmDiagnostic.ParseNotification(diagParams) is { } published)
                    {
                        if (TakeProjectProblems(published.Path, published.Diagnostics)) return;
                        JvmAnswerMark of = Mark(published.Path);
                        if (answering is { } by && !TakesPublished(by, published.Path, published.Version, published.Diagnostics)) return;
                        Say(published.Path, published.Version, published.Diagnostics, of);
                    }
                }
                return;
            }
            if (message.TryGetProperty("method", out var method))
            {
                RespondAsync(id, method.GetString(), message)
                    .ContinueWith(task => _ = task.Exception, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);
                return;
            }
            if (!id.TryGetInt32(out int number)) return;
            if (!pending.TryRemove(number, out var answer))
            {
                Answered(number);
                return;
            }
            if (message.TryGetProperty("error", out var error)) answer.TrySetException(new InvalidOperationException(language == "kotlin" ? KotlinFailure(error) : error.ToString()));
            else answer.TrySetResult(message.GetProperty("result").Clone());
            Answered(number);
        }
        catch (Exception error)
        {
            Fail(new IOException("Language server connection ended. " + LastWords, error));
        }
    }

    private void MarkKotlinReady()
    {
        if (ready.TrySetResult())
        {
            Status = null;
            StatusChanged?.Invoke();
        }
    }

    /// <summary>Whether an LSP response from the Kotlin server carries semantic data (meaning its workspace model is
    /// loaded even in folders that emit no <c>intellij/importLog</c>). <c>textDocument/documentSymbol</c> is excluded
    /// because kotlin-lsp answers it from syntax alone while its Gradle or Maven import is still running.</summary>
    private static bool UsefulKotlinAnswer(string method, JsonElement result) => method switch
    {
        "textDocument/completion" => result.ValueKind == JsonValueKind.Array && result.GetArrayLength() > 0
            || result.ValueKind == JsonValueKind.Object && result.TryGetProperty("items", out JsonElement items)
                && items.ValueKind == JsonValueKind.Array && items.GetArrayLength() > 0,
        "textDocument/definition" or "textDocument/references" or "textDocument/implementation"
            or "workspace/symbol" =>
            result.ValueKind == JsonValueKind.Array && result.GetArrayLength() > 0 || result.ValueKind == JsonValueKind.Object,
        "textDocument/hover" => result.ValueKind == JsonValueKind.Object && result.TryGetProperty("contents", out _),
        _ => false,
    };

    private async Task RespondAsync(JsonElement id, string? method, JsonElement message)
    {
        object? result;
        switch (method)
        {
            // By a model that is gone, or once its command was given up: nobody waits for it any more.
            case "workspace/applyEdit" when answering is not null && (commandOf is not { } by || by.WhyNot is not null):
                result = new { applied = false, failureReason = "It is not of the project's model any more, or of no command that runs." };
                break;
            // Of a command given up on, which the server has not answered (none other runs until it has): applied, it would
            // change files after the cancel.
            case "workspace/applyEdit" when !givenUp.IsEmpty:
                result = new { applied = false, failureReason = "The command it is of was cancelled." };
                break;
            case "workspace/applyEdit" when commandEdits is { } apply && message.TryGetProperty("params", out JsonElement asked)
                && asked.TryGetProperty("edit", out JsonElement edit):
                bool applied;
                try { applied = await apply(edit.Clone()).ConfigureAwait(false); }
                // An edit that cannot be applied is the server's to hear about; it never ends the connection.
                catch (Exception) { applied = false; }
                result = applied ? new { applied } : new { applied, failureReason = "The edit no longer fits the file." };
                break;
            case "workspace/configuration":
                result = message.GetProperty("params").GetProperty("items").EnumerateArray().Select(item =>
                {
                    string? section = item.TryGetProperty("section", out JsonElement name) ? name.GetString() : null;
                    return configuration.Section(section);
                }).ToArray(); break;
            case "workspace/workspaceFolders": result = folders; break;
            case "workspace/applyEdit" when ApplyEditHandler is { } handle && message.TryGetProperty("params", out JsonElement wanted):
                (bool Applied, string? FailureReason) outcome;
                try { outcome = await handle(wanted.Clone(), lifetime.Token).ConfigureAwait(false); }
                // An edit that cannot be applied is the server's to hear about; it never ends the connection.
                catch (Exception error) { outcome = (false, error.Message); }
                result = outcome.Applied ? new { applied = true }
                    : new { applied = false, failureReason = outcome.FailureReason ?? "The edit was not applied." };
                break;
            case "workspace/applyEdit": result = new { applied = false, failureReason = "No workspace edit handler is attached" }; break;
            case "client/registerCapability": Registered(message, on: true); result = null; break;
            case "client/unregisterCapability": Registered(message, on: false); result = null; break;
            case "window/workDoneProgress/create":
            case "workspace/semanticTokens/refresh": case "workspace/diagnostic/refresh": result = null; break;
            case "workspace/inlayHint/refresh": result = null; HintsChanged?.Invoke(); break;
            default:
                await SendAsync(new { jsonrpc = "2.0", id, error = new { code = -32601, message = "Unsupported client method: " + method } }, default).ConfigureAwait(false);
                return;
        }
        await SendAsync(new { jsonrpc = "2.0", id, result }, default).ConfigureAwait(false);
    }

    public IReadOnlyDictionary<string, IReadOnlyList<JvmDiagnostic>> Diagnostics => diagnostics;

    /// <summary>A file's diagnostics published: its path, the version of its text they were found in (null where the server
    /// does not say), and the diagnostics.</summary>
    public event Action<string, int?, IReadOnlyList<JvmDiagnostic>>? DiagnosticsChanged;

    public async ValueTask DisposeAsync()
    {
        lifetime.Cancel();
        LetGivenGo();
        LetModelGo(null);
        if (!transport.HasExited)
        {
            try
            {
                using CancellationTokenSource stop = new(TimeSpan.FromSeconds(1));
                await RequestAsync("shutdown", new { }, stop.Token).ConfigureAwait(false);
                await NotifyAsync("exit", new { }, stop.Token).ConfigureAwait(false);
                await transport.WaitForExitAsync(stop.Token).ConfigureAwait(false);
            }
            catch
            {
                // Fall back to hard termination when the server does not stop promptly.
            }
        }
        transport.Kill();
        await transport.WaitForExitAsync().ConfigureAwait(false);
        await transport.DisposeAsync().ConfigureAwait(false);
        stateLock?.Dispose();
        await clearing.ConfigureAwait(false);
        lifetime.Dispose();
        if (ownsState && state is not null)
        {
            try
            {
                Directory.Delete(state, true);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // Windows may hold a library the server loaded a moment after it ended: the next Wayfarer removes the folder.
            }
        }
    }
}

