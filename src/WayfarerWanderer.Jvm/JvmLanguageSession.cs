using System.Text.Json;
using Passenger.Core;

namespace WayfarerWanderer.Jvm;

/// <summary>The Java and Kotlin language session: one deep interface over the language servers for everything the editor
/// asks of them. It owns the document-sync contract (a request is only made for text the server was sent), the Maven
/// Kotlin-bridge refresh and its coalescing, and the typed semantic queries, including <c>jdt://</c> materialization.
/// The transport beneath <see cref="JvmLanguageClient"/> is the seam: a process in production, memory in tests.</summary>
public sealed partial class JvmLanguageSession : IAsyncDisposable
{
    private readonly string root;
    private readonly string jdtSources;
    private readonly string? cacheRoot;
    private readonly Func<string, CancellationToken, Task<JvmLanguageClient>> clientFor;
    private readonly Func<string, JvmLanguageClient?> runningFor;
    private readonly Func<string, (int Version, string Text)?> sentTextFor;
    private readonly Lock bridgeGate = new();
    private LanguageClassBridge? bridge;
    private Task bridgeRefresh = Task.CompletedTask;
    private bool bridgeQueued;
    private bool bridgeForceCompile;
    private WorkspaceSnapshot? bridgeSnapshot;
    private JvmLanguageClient? bridgeJava;

    public JvmLanguageSession(string root, string jdtSources, string? cacheRoot,
        Func<string, CancellationToken, Task<JvmLanguageClient>> clientFor,
        Func<string, JvmLanguageClient?> runningFor,
        Func<string, (int Version, string Text)?> sentTextFor, WorkspaceImportSession? imports = null)
    {
        this.root = root;
        this.imports = imports;
        this.jdtSources = jdtSources;
        this.cacheRoot = cacheRoot;
        this.clientFor = clientFor;
        this.runningFor = runningFor;
        this.sentTextFor = sentTextFor;
    }

    /// <summary>The workspace folder this session's servers were started for.</summary>
    public string Root => root;

    private Func<JsonElement, CancellationToken, Task<(bool Applied, string? FailureReason)>>? applyEditHandler;

    /// <summary>Handles a <c>workspace/applyEdit</c> request a server sends outside a scoped command: forwarded to every
    /// running client now and attached to a client this session starts one for. The window's reviewed preview and apply is
    /// attached here (and again on the client itself); null refuses the edit cleanly.</summary>
    public Func<JsonElement, CancellationToken, Task<(bool Applied, string? FailureReason)>>? ApplyEditHandler
    {
        get => applyEditHandler;
        set
        {
            applyEditHandler = value;
            if (runningFor("java") is { } java) java.ApplyEditHandler = value;
            if (runningFor("kotlin") is { } kotlin) kotlin.ApplyEditHandler = value;
        }
    }

    /// <summary>The language a file is read by, or null for one no Java or Kotlin server reads.</summary>
    public static string? LanguageOf(string path) => Path.GetExtension(path) switch { ".kt" => "kotlin", ".java" => "java", _ => null };

    /// <summary>The running server of a language, or null.</summary>
    public JvmLanguageClient? Running(string language) => runningFor(language);

    /// <summary>The running server of a file's language, or null.</summary>
    public JvmLanguageClient? RunningFor(string path) => LanguageOf(path) is { } language ? runningFor(language) : null;

    /// <summary>The text the server was last sent for a file, with its version, or null.</summary>
    public (int Version, string Text)? SentText(string path) => sentTextFor(path);

    /// <summary>The client of a file's language, started if needed, with every open source of it sent as it reads now.</summary>
    public Task<JvmLanguageClient> ClientAsync(string path, CancellationToken cancel) => clientFor(path, cancel);

    // ---- declarations -------------------------------------------------------------------------------

    /// <summary>Where the server says the symbol at 0-based <paramref name="line"/>:<paramref name="column"/> is declared,
    /// in a file on disk: a <c>jdt://</c> class is materialized first, unless <paramref name="sourceOf"/> knows the file its
    /// address was compiled from. Null where it declares nothing.</summary>
    public async Task<(string Path, int Line, int Column)?> DeclarationAsync(string path, int line, int column, CancellationToken cancel,
        Func<string, Task<(string Path, int Line, int Column)?>>? sourceOf = null)
    {
        JvmLanguageClient client = await clientFor(path, cancel).ConfigureAwait(false);
        JsonElement answer = await client.RequestAsync("textDocument/definition",
            new { textDocument = DocumentId(path), position = Position(line, column) }, cancel).ConfigureAwait(false);
        if (FirstDeclaration(answer) is { } file)
        {
            return file;
        }
        if (FirstVirtualDeclaration(answer) is { } virtualTarget && virtualTarget.Uri.StartsWith("jdt://", StringComparison.OrdinalIgnoreCase))
        {
            if (sourceOf is not null && await sourceOf(virtualTarget.Uri).ConfigureAwait(false) is { } source)
            {
                return source;
            }
            string? materialized = await MaterializeJdtClassAsync(virtualTarget.Uri, cancel).ConfigureAwait(false);
            return materialized is null ? null : (materialized, virtualTarget.Line, virtualTarget.Column);
        }
        return null;
    }

    /// <summary>The first place a definition answer names in a file on disk: a Location, a list of them, or LocationLinks.</summary>
    public static (string Path, int Line, int Column)? FirstDeclaration(JsonElement answer)
    {
        foreach (JsonElement place in Places(answer))
        {
            string? uri = place.TryGetProperty("targetUri", out JsonElement target) ? target.GetString()
                : place.TryGetProperty("uri", out JsonElement plain) ? plain.GetString() : null;
            JsonElement range = place.TryGetProperty("targetSelectionRange", out JsonElement named) ? named
                : place.TryGetProperty("range", out JsonElement whole) ? whole : default;
            if (uri is null || range.ValueKind != JsonValueKind.Object || ServerAddress.PathOf(uri) is not { } path)
            {
                continue;
            }
            (int line, int column) = PositionOf(range.GetProperty("start"));
            return (path, line, column);
        }
        return null;
    }

    /// <summary>The first non-file URI declaration target (such as JDT LS's <c>jdt://</c> for JDK and library classes).</summary>
    public static (string Uri, int Line, int Column)? FirstVirtualDeclaration(JsonElement answer)
    {
        foreach (JsonElement place in Places(answer))
        {
            string? uri = place.TryGetProperty("targetUri", out JsonElement target) ? target.GetString()
                : place.TryGetProperty("uri", out JsonElement plain) ? plain.GetString() : null;
            JsonElement range = place.TryGetProperty("targetSelectionRange", out JsonElement named) ? named
                : place.TryGetProperty("range", out JsonElement whole) ? whole : default;
            if (uri is null || range.ValueKind != JsonValueKind.Object || !Uri.TryCreate(uri, UriKind.Absolute, out Uri? parsed) || parsed.IsFile)
            {
                continue;
            }
            (int line, int column) = PositionOf(range.GetProperty("start"));
            return (uri, line, column);
        }
        return null;
    }

    private static IEnumerable<JsonElement> Places(JsonElement answer) => answer.ValueKind switch
    {
        JsonValueKind.Array => [.. answer.EnumerateArray()],
        JsonValueKind.Object => [answer],
        _ => [],
    };

    /// <summary>Asks the Java server for the source (from attached <c>-sources.jar</c> or JDK <c>src.zip</c>) or decompiled
    /// stub of a <c>jdt://</c> class and writes it to a read-only cache file so the editor can open and highlight it.</summary>
    public async Task<string?> MaterializeJdtClassAsync(string jdtUri, CancellationToken cancel) =>
        runningFor("java") is { HasExited: false } java ? await MaterializeJdtClassAsync(java, jdtUri, cancel).ConfigureAwait(false) : null;

    /// <summary>The same, asked of a Java server the caller holds.</summary>
    public async Task<string?> MaterializeJdtClassAsync(JvmLanguageClient java, string jdtUri, CancellationToken cancel)
    {
        JsonElement contents = await java.RequestAsync("java/classFileContents", new { uri = jdtUri }, cancel).ConfigureAwait(false);
        if (contents.ValueKind != JsonValueKind.String || contents.GetString() is not { Length: > 0 } source)
        {
            return null;
        }
        string fileName = "Class";
        if (Uri.TryCreate(jdtUri, UriKind.Absolute, out Uri? parsed))
        {
            string segment = Path.GetFileNameWithoutExtension(Uri.UnescapeDataString(parsed.AbsolutePath));
            if (segment.Length > 0)
            {
                fileName = segment;
            }
        }
        return WrittenReadOnly(jdtUri, fileName + ".java", source);
    }

    /// <summary>The largest source file <see cref="MaterializeJarSourceAsync"/> reads out of an archive, uncompressed.</summary>
    public const long MostJarSource = 16 * 1024 * 1024;

    /// <summary>The source file a <c>jar:</c> address names in an archive on this machine (kotlin-lsp's places in a library's
    /// or the Kotlin standard library's <c>-sources.jar</c>), read off the caller's thread and written read-only where the
    /// JDK's classes are (<see cref="WrittenReadOnly"/>), so the editor can open it; null for any other address, a compiled
    /// class, or an entry the archive lacks. An entry larger than <see cref="MostJarSource"/> is refused, saying so.</summary>
    public Task<string?> MaterializeJarSourceAsync(string jarUri, CancellationToken cancel)
    {
        int bang = jarUri.IndexOf("!/", StringComparison.Ordinal);
        if (!jarUri.StartsWith("jar:", StringComparison.OrdinalIgnoreCase) || bang < 0)
        {
            return Task.FromResult<string?>(null);
        }
        string entryName = Uri.UnescapeDataString(jarUri[(bang + 2)..]);
        string archive = Uri.UnescapeDataString(jarUri[4..bang]);
        archive = archive.StartsWith("file:", StringComparison.OrdinalIgnoreCase) ? archive[5..] : archive;
        string bare = archive.TrimStart('/');
        archive = bare.Length > 1 && bare[1] == ':' ? bare : "/" + bare;
        if (Path.GetExtension(entryName) is not (".kt" or ".java" or ".kts") || Path.GetExtension(archive) is not (".jar" or ".zip") || !File.Exists(archive))
        {
            return Task.FromResult<string?>(null);
        }
        return Task.Run(async () =>
        {
            try
            {
                using System.IO.Compression.ZipArchive zip = System.IO.Compression.ZipFile.OpenRead(archive);
                if (zip.GetEntry(entryName) is not { } entry)
                {
                    return null;
                }
                if (entry.Length > MostJarSource)
                {
                    throw new InvalidOperationException($"{Path.GetFileName(entryName)} in {Path.GetFileName(archive)} is {entry.Length / (1024 * 1024)} MB, "
                        + $"larger than the {MostJarSource / (1024 * 1024)} MB a library's source is read out to");
                }
                using StreamReader reader = new(entry.Open());
                return WrittenReadOnly(jarUri, Path.GetFileName(entryName), await reader.ReadToEndAsync(cancel).ConfigureAwait(false));
            }
            catch (InvalidDataException)
            {
                return null;
            }
        }, cancel);
    }

    /// <summary>A class's or library file's source written read-only to a folder of its own under the user's own
    /// <see cref="jdtSources"/> (in the user's temporary folder), named by its address, and its path. A file already there
    /// with that source is taken as it is; any other is written whole beside it and moved into place, so another window or
    /// ask writing the same file at once never sees it partly written or writable, and whichever is first wins.</summary>
    private string WrittenReadOnly(string address, string fileName, string source)
    {
        string hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(address)))[..12];
        string safe = string.Concat(fileName.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
        string cacheDir = UserTemporary.Own(Path.Combine(PathNames.Canonical(UserTemporary.Own(jdtSources)), hash));
        string target = Path.Combine(cacheDir, safe);
        if (Holds(target, source))
        {
            return target;
        }
        string written = Path.Combine(cacheDir, $".{safe}.{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(written, source);
            File.SetAttributes(written, FileAttributes.ReadOnly);
            try
            {
                File.Move(written, target, overwrite: false);
            }
            catch (IOException) when (File.Exists(target))
            {
                // Another got there first: its file is whole, and if it holds this source it is this one's too.
                if (!Holds(target, source))
                {
                    // One written before (a source since changed): Windows replaces no read-only file.
                    File.SetAttributes(target, FileAttributes.Normal);
                    File.Move(written, target, overwrite: true);
                }
            }
        }
        finally
        {
            if (File.Exists(written))
            {
                File.SetAttributes(written, FileAttributes.Normal);
                File.Delete(written);
            }
        }
        return target;
    }

    /// <summary>Whether a file is there, read-only, with exactly <paramref name="source"/>.</summary>
    private static bool Holds(string path, string source)
    {
        try
        {
            return File.Exists(path) && File.GetAttributes(path).HasFlag(FileAttributes.ReadOnly) && File.ReadAllText(path) == source;
        }
        catch (IOException)
        {
            return false;
        }
    }

    // ---- references, implementations, hierarchy -----------------------------------------------------

    public async Task<IReadOnlyList<JvmLocation>> ReferencesAsync(string path, int line, int column, bool includeDeclaration, CancellationToken cancel)
    {
        JvmLanguageClient client = await clientFor(path, cancel).ConfigureAwait(false);
        return await client.ReferencesAsync(path, line, column, includeDeclaration, cancel).ConfigureAwait(false);
    }

    /// <summary>Every place the symbol at 0-based <paramref name="line"/>:<paramref name="column"/> is declared,
    /// as locations stand (no <c>jdt://</c> class is materialized): for telling a declaration from its uses.</summary>
    public async Task<IReadOnlyList<JvmLocation>> DefinitionsAsync(string path, int line, int column, CancellationToken cancel)
    {
        JvmLanguageClient client = await clientFor(path, cancel).ConfigureAwait(false);
        return await client.DefinitionLocationsAsync(path, line, column, cancel).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<JvmLocation>> ImplementationsAsync(string path, int line, int column, CancellationToken cancel)
    {
        JvmLanguageClient client = await clientFor(path, cancel).ConfigureAwait(false);
        return await client.ImplementationAsync(path, line, column, cancel).ConfigureAwait(false);
    }

    /// <summary>Where the type of the symbol at 0-based <paramref name="line"/>:<paramref name="column"/> is declared, as
    /// locations stand.</summary>
    public async Task<IReadOnlyList<JvmLocation>> TypeDefinitionsAsync(string path, int line, int column, CancellationToken cancel)
    {
        JvmLanguageClient client = await clientFor(path, cancel).ConfigureAwait(false);
        return await client.TypeDefinitionAsync(path, line, column, cancel).ConfigureAwait(false);
    }

    /// <summary>The uses of the symbol at 0-based <paramref name="line"/>:<paramref name="column"/> its server
    /// highlights in the file, each with its kind; empty where its server offers no document highlights.</summary>
    public async Task<IReadOnlyList<JvmDocumentHighlight>> DocumentHighlightsAsync(string path, int line, int column, CancellationToken cancel)
    {
        JvmLanguageClient client = await clientFor(path, cancel).ConfigureAwait(false);
        return client.HasDocumentHighlights
            ? await client.DocumentHighlightsAsync(path, line, column, cancel).ConfigureAwait(false)
            : [];
    }

    /// <summary>The selection-range chain at each position its server answers; empty where its server offers no
    /// selection ranges (<see cref="JvmLanguageClient.HasSelectionRange"/>).</summary>
    public async Task<IReadOnlyList<JvmSelectionRange?>> SelectionRangesAsync(string path, IReadOnlyList<(int Line, int Column)> positions, CancellationToken cancel)
    {
        JvmLanguageClient client = await clientFor(path, cancel).ConfigureAwait(false);
        return client.HasSelectionRange
            ? await client.SelectionRangesAsync(path, positions, cancel).ConfigureAwait(false)
            : [];
    }

    /// <summary>What folds in a file, as its server answers; empty where its server offers no folding ranges
    /// (<see cref="JvmLanguageClient.HasFoldingRanges"/>), asked of it not at all.</summary>
    public async Task<IReadOnlyList<JvmFoldingRange>> FoldingRangesAsync(string path, CancellationToken cancel)
    {
        JvmLanguageClient client = await clientFor(path, cancel).ConfigureAwait(false);
        return client.HasFoldingRanges
            ? await client.FoldingRangesAsync(path, cancel).ConfigureAwait(false)
            : [];
    }

    public async Task<IReadOnlyList<JvmHierarchyItem>> PrepareTypeHierarchyAsync(string path, int line, int column, CancellationToken cancel)
    {
        JvmLanguageClient client = await clientFor(path, cancel).ConfigureAwait(false);
        return await client.PrepareTypeHierarchyAsync(path, line, column, cancel).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<JvmHierarchyItem>> SupertypesAsync(JvmHierarchyItem item, CancellationToken cancel)
    {
        JvmLanguageClient client = await clientFor(item.LocalPath ?? root, cancel).ConfigureAwait(false);
        return await client.SupertypesAsync(item, cancel).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<JvmHierarchyItem>> SubtypesAsync(JvmHierarchyItem item, CancellationToken cancel)
    {
        JvmLanguageClient client = await clientFor(item.LocalPath ?? root, cancel).ConfigureAwait(false);
        return await client.SubtypesAsync(item, cancel).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<JvmHierarchyItem>> PrepareCallHierarchyAsync(string path, int line, int column, CancellationToken cancel)
    {
        JvmLanguageClient client = await clientFor(path, cancel).ConfigureAwait(false);
        return await client.PrepareCallHierarchyAsync(path, line, column, cancel).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<JvmCallItem>> IncomingCallsAsync(JvmHierarchyItem item, CancellationToken cancel)
    {
        JvmLanguageClient client = await clientFor(item.LocalPath ?? root, cancel).ConfigureAwait(false);
        return await client.IncomingCallsAsync(item, cancel).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<JvmCallItem>> OutgoingCallsAsync(JvmHierarchyItem item, CancellationToken cancel)
    {
        JvmLanguageClient client = await clientFor(item.LocalPath ?? root, cancel).ConfigureAwait(false);
        return await client.OutgoingCallsAsync(item, cancel).ConfigureAwait(false);
    }

    // ---- hover, code actions, formatting, rename, commands -------------------------------------------

    /// <summary>The server's hover answer at 0-based <paramref name="line"/>:<paramref name="column"/>.</summary>
    public async Task<JsonElement> HoverAsync(string path, int line, int column, CancellationToken cancel)
    {
        JvmLanguageClient client = await clientFor(path, cancel).ConfigureAwait(false);
        return await client.RequestAsync("textDocument/hover",
            new { textDocument = DocumentId(path), position = Position(line, column) }, cancel).ConfigureAwait(false);
    }

    /// <summary>The server's signature help at 0-based <paramref name="line"/>:<paramref name="column"/> in
    /// <paramref name="path"/> (Parameter Info): null where its server offers no
    /// <c>signatureHelpProvider</c>, or where <paramref name="triggerCharacter"/> is one it did not name as a
    /// trigger. <paramref name="isRetrigger"/> says the card already shows this call and the caret moved inside it.</summary>
    public async Task<JsonElement?> SignatureHelpAsync(string path, int line, int column, string? triggerCharacter, bool isRetrigger, CancellationToken cancel)
    {
        JvmLanguageClient client = await clientFor(path, cancel).ConfigureAwait(false);
        return await SignatureHelpAsync(client, path, line, column, triggerCharacter, isRetrigger, cancel).ConfigureAwait(false);
    }

    /// <summary>The signature help of <paramref name="client"/> as it holds the file now; see the path overload.</summary>
    public static async Task<JsonElement?> SignatureHelpAsync(JvmLanguageClient client, string path, int line, int column, string? triggerCharacter, bool isRetrigger, CancellationToken cancel)
    {
        if (!client.HasSignatureHelp)
        {
            return null;
        }
        if (triggerCharacter is not null && !isRetrigger && client.SignatureHelpTriggerCharacters.Count > 0
            && !client.SignatureHelpTriggerCharacters.Contains(triggerCharacter, StringComparer.Ordinal))
        {
            return null;
        }
        object context = triggerCharacter is not null
            ? new { triggerKind = 2, triggerCharacter, isRetrigger }
            : new { triggerKind = 1, isRetrigger };
        JsonElement answer = await client.RequestAsync("textDocument/signatureHelp",
            new { textDocument = DocumentId(path), position = Position(line, column), context }, cancel).ConfigureAwait(false);
        return answer.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined ? null : answer;
    }

    /// <summary>The server's code actions over a range, with the problems as it published them.</summary>
    public async Task<JsonElement> CodeActionsAsync(string path, int startLine, int startColumn, int endLine, int endColumn,
        IReadOnlyList<object> diagnostics, IEnumerable<string>? only, CancellationToken cancel)
    {
        JvmLanguageClient client = await clientFor(path, cancel).ConfigureAwait(false);
        return await CodeActionsAsync(client, path, startLine, startColumn, endLine, endColumn, diagnostics, only, cancel).ConfigureAwait(false);
    }

    /// <summary>The code actions of <paramref name="client"/> as it holds the file now, without syncing it first: for a
    /// caller that already sent the file and holds the source sync, which the path overload would wait on.</summary>
    public static Task<JsonElement> CodeActionsAsync(JvmLanguageClient client, string path, int startLine, int startColumn, int endLine, int endColumn,
        IReadOnlyList<object> diagnostics, IEnumerable<string>? only, CancellationToken cancel)
    {
        object context = only is null
            ? new { diagnostics, triggerKind = 1 }
            : new { diagnostics, only, triggerKind = 1 };
        return client.RequestAsync("textDocument/codeAction", new
        {
            textDocument = DocumentId(path),
            range = new { start = Position(startLine, startColumn), end = Position(endLine, endColumn) },
            context,
        }, cancel);
    }

    /// <summary>The edits of an action the server offered without them.</summary>
    public async Task<JsonElement> ResolveCodeActionAsync(string path, JsonElement action, CancellationToken cancel)
    {
        JvmLanguageClient client = await clientFor(path, cancel).ConfigureAwait(false);
        return await client.RequestAsync("codeAction/resolve", action, cancel).ConfigureAwait(false);
    }

    /// <summary>A formatting answer for a file, whole or within a range where the server formats ranges, and whether it
    /// was ranged. The file is sent as it reads now first, so the answer's places are in that text.</summary>
    public async Task<(JsonElement Answer, bool Ranged)> FormatAsync(string path, int? startLine, int? startColumn, int? endLine, int? endColumn,
        IReadOnlyDictionary<string, object> options, CancellationToken cancel)
    {
        JvmLanguageClient client = await clientFor(path, cancel).ConfigureAwait(false);
        // The Java formatter file is checked again before the reformat: gone since it was pushed, the fallback
        // is pushed in its place first (and the file again, where it has returned).
        await client.RefreshFormatterAsync(cancel).ConfigureAwait(false);
        if (!client.Formats && !client.FormatsRanges)
        {
            throw new NotSupportedException((LanguageOf(path) == "kotlin" ? "The Kotlin language server" : "The Java language server") + " lays out no file");
        }
        bool ranged = startLine is not null && endLine is not null && client.FormatsRanges;
        if (!ranged && !client.Formats)
        {
            throw new NotSupportedException((LanguageOf(path) == "kotlin" ? "The Kotlin language server" : "The Java language server") + " lays out only a selection: select the lines to reformat");
        }
        JsonElement answer = ranged
            ? await client.RequestAsync("textDocument/rangeFormatting", new
            {
                textDocument = DocumentId(path),
                range = new
                {
                    start = Position(startLine!.Value, startColumn ?? 0),
                    end = Position(endLine!.Value, endColumn ?? 0),
                },
                options,
            }, cancel).ConfigureAwait(false)
            : await client.RequestAsync("textDocument/formatting", new { textDocument = DocumentId(path), options }, cancel).ConfigureAwait(false);
        return (answer, ranged);
    }

    /// <summary>A workspace edit renaming the symbol at a place.</summary>
    public async Task<JsonElement> RenameAsync(string path, int line, int column, string newName, CancellationToken cancel)
    {
        JvmLanguageClient client = await clientFor(path, cancel).ConfigureAwait(false);
        return await client.RequestAsync("textDocument/rename",
            new { textDocument = DocumentId(path), position = Position(line, column), newName }, cancel).ConfigureAwait(false);
    }

    /// <summary>Runs a server command, the edits it asks for meanwhile handed to <paramref name="applyEdit"/>.</summary>
    public async Task<JsonElement> ExecuteCommandAsync(string path, string command, JsonElement? arguments,
        Func<JsonElement, Task<bool>> applyEdit, CancellationToken cancel, JvmAnswerMark? of = null)
    {
        JvmLanguageClient client = await clientFor(path, cancel).ConfigureAwait(false);
        return await client.ExecuteCommandAsync(command, arguments, applyEdit, cancel, of).ConfigureAwait(false);
    }

    /// <summary>Runs a server command for <paramref name="path"/>'s language (<c>workspace/executeCommand</c>), the edits it
    /// asks for meanwhile handed to <see cref="ApplyEditHandler"/>: for a code action that is only a server command.</summary>
    public async Task<JsonElement> ExecuteCommandAsync(string path, string command, JsonElement? arguments, CancellationToken cancel)
    {
        JvmLanguageClient client = await clientFor(path, cancel).ConfigureAwait(false);
        if (applyEditHandler is { } handler) client.ApplyEditHandler = handler;
        return await client.ExecuteCommandAsync(command, arguments, cancel).ConfigureAwait(false);
    }

    // ---- Kotlin class bridge ------------------------------------------------------------------------

    /// <summary>The bridge's builds make what any other makes: the Kotlin server is told after each, and nobody waits for what it makes of that.</summary>
    private JvmBuild BridgeBuild()
    {
        JvmBuild build = new();
        build.Ended += () => UnawaitedWork.Observe(TakeBuiltAsync(CancellationToken.None));
        return build;
    }

    /// <summary>Refreshes the Kotlin classes the Java server sees, coalescing saves into one more refresh.
    /// <paramref name="report"/> hears a failure that is not cancellation.</summary>
    public void RefreshLanguageClasses(WorkspaceSnapshot? snapshot, JvmLanguageClient? java, bool forceCompile, CancellationToken token, Action<Exception>? report = null)
    {
        if (snapshot is null || java is null || !LanguageClassBridge.Applies(snapshot)) return;
        TaskCompletionSource start = new(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (bridgeGate)
        {
            if (forceCompile) bridgeForceCompile = true;
            // The refresh queued takes the latest snapshot and server asked for, whichever asked first.
            bridgeSnapshot = snapshot;
            bridgeJava = java;
            if (bridgeQueued) return;
            bridgeQueued = true;
            bridge ??= new(BridgeBuild(), cacheRoot);
            bridgeRefresh = RunAsync(bridgeRefresh, start.Task, bridge);
        }
        start.SetResult();

        async Task RunAsync(Task previous, Task ready, LanguageClassBridge refreshing)
        {
            await ready.ConfigureAwait(false);
            try { await previous.ConfigureAwait(false); } catch (Exception) { /* reported by the earlier refresh */ }
            WorkspaceSnapshot? Latest()
            {
                lock (bridgeGate) return bridgeSnapshot;
            }
            bool compile;
            WorkspaceSnapshot latest;
            JvmLanguageClient server;
            lock (bridgeGate)
            {
                bridgeQueued = false;
                if (token.IsCancellationRequested) return;
                compile = bridgeForceCompile;
                bridgeForceCompile = false;
                (latest, server) = (bridgeSnapshot!, bridgeJava!);
            }
            try { await refreshing.RefreshAsync(server, latest, cancel: token, forceCompile: compile, now: Latest).ConfigureAwait(false); }
            // Another model came as this one waited: the refresh asked for with it is of that.
            catch (TargetChangedException) { }
            catch (OperationCanceledException) { }
            catch (Exception error) when (!token.IsCancellationRequested) { report?.Invoke(error); }
        }
    }

    /// <summary>The bridge refresh under way, which an agent waits for before relying on the Java server's view.</summary>
    public Task KotlinRefresh
    {
        get { lock (bridgeGate) return bridgeRefresh; }
    }

    /// <summary>Forgets the bridge's queue, as a workspace change does.</summary>
    public void ResetKotlinBridge()
    {
        lock (bridgeGate)
        {
            bridgeQueued = false;
            bridgeForceCompile = false;
        }
    }

    // ---- JSON helpers ------------------------------------------------------------------------------

    private static object DocumentId(string path) => new { uri = new Uri(path).AbsoluteUri };

    private static object Position(int line, int column) => new { line, character = column };

    private static (int Line, int Column) PositionOf(JsonElement position) =>
        (position.TryGetProperty("line", out JsonElement line) ? line.GetInt32() : 0,
         position.TryGetProperty("character", out JsonElement character) ? character.GetInt32() : 0);

    public async ValueTask DisposeAsync()
    {
        LanguageClassBridge? active;
        Task pending;
        lock (bridgeGate)
        {
            active = bridge;
            pending = bridgeRefresh;
        }
        await CloseKotlinModelAsync().ConfigureAwait(false);
        active?.Dispose();
        try { await pending.ConfigureAwait(false); } catch (Exception) { /* its caller reported it */ }
    }
}
