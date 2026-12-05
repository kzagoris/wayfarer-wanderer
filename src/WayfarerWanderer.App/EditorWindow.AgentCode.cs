using System.Text.Json;
using Passenger.Core;
using Passenger.Text;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Navigation;
using WayfarerWanderer.App.Shell.Workspace;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App;

/// <summary>What an agent's code tools ask of the language servers, through the window's own: the server of a file's
/// language once the folder's import, the server's own import and the Kotlin classes Java sees are done, and a question
/// about a file asked of its text as the window holds it, or for a file it has not open, of its text on disk, sent for the
/// question alone.</summary>
public sealed partial class EditorWindow
{
    /// <summary>Java's or Kotlin's for a file's extension, else null.</summary>
    internal static string? AgentLanguageOf(string path) => Language(path);

    /// <summary>The languages the folder's source roots hold files of, Java first.</summary>
    internal IReadOnlyList<string> AgentLanguages(CancellationToken cancel) =>
        Session?.Snapshot is { } snapshot ? SourceLanguages(snapshot, cancel) : [];

    /// <summary>The running server of <paramref name="language"/>, started where it is not, once it has read the folder:
    /// waits for the folder's opening and import, the server's own import, and on Maven for the Kotlin classes Java sees
    /// (<see cref="RefreshKotlinClasses"/>). Throws saying why none can answer: no folder, a folder not trusted, an import
    /// that failed, a server not installed.</summary>
    internal async Task<JvmLanguageClient> AgentServerAsync(string language, Action<string?> say, CancellationToken cancel)
    {
        UiThread.Check();
        if (!WorkspaceOpened.IsCompleted)
        {
            say($"Waiting for {Folder ?? "the folder"} to open");
            await WorkspaceOpened.WaitAsync(cancel);
        }
        if (Session is not { } session)
        {
            throw new InvalidOperationException(Refusals.NoFolder);
        }
        if (!session.IsTrusted)
        {
            throw new InvalidOperationException($"{WorkspaceTrust.Untrusted}, so no language server reads it: the person trusts it first (Trust Project)");
        }
        if (session.IsImporting)
        {
            say($"Waiting for {session.Name}'s {session.Snapshot?.BuildSystem.ToString() ?? "build"} import");
            await session.WaitForImportAsync(cancel);
        }
        if (session.Snapshot is null)
        {
            throw new InvalidOperationException($"{session.Name}'s project could not be read, so no language server reads it: the import banner says why, and Try Again imports it again");
        }
        if (semanticLifetime.IsCancellationRequested)
        {
            throw new InvalidOperationException("The language servers are stopping");
        }
        say($"Waiting for the {(language == "kotlin" ? "Kotlin" : "Java")} language server");
        JvmLanguageClient client;
        try
        {
            client = await StartedClientAsync(language).WaitAsync(cancel);
        }
        catch (LanguageServerMissingException missing)
        {
            throw new InvalidOperationException(missing.Message);
        }
        await client.WaitUntilReadyAsync(cancel);
        if (language == "java")
        {
            // The Kotlin classes Java resolves Kotlin by, compiled and handed to JDT LS: one refresh may queue another.
            while (!kotlinRefresh.IsCompleted)
            {
                say("Waiting for the Kotlin classes Java sees");
                await kotlinRefresh.WaitAsync(cancel).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                cancel.ThrowIfCancellationRequested();
            }
        }
        say(null);
        return client;
    }

    /// <summary>Asks the server of <paramref name="path"/>'s language about it: of the window's text where the file is open
    /// (unsaved changes included), else of its text on disk, opened in the server for this question alone so the server
    /// never holds a copy older than the disk.</summary>
    internal async Task<T> AskServerForAgentAsync<T>(string path, Func<JvmLanguageClient, Task<T>> ask, Action<string?> say, CancellationToken cancel)
    {
        UiThread.Check();
        string language = Language(path) ?? throw new InvalidOperationException($"{Path.GetFileName(path)} is neither Java nor Kotlin: no language server reads it");
        JvmLanguageClient client = await AgentServerAsync(language, say, cancel);
        if (documents.ContainsKey(path))
        {
            return await ask(await LanguageClientAsync(path, cancel));
        }
        await sourceSync.WaitAsync(cancel);
        try
        {
            if (sentSources.ContainsKey(path))
            {
                return await ask(client);
            }
            string uri = new Uri(path).AbsoluteUri;
            string text = await File.ReadAllTextAsync(path, cancel);
            await client.NotifyAsync("textDocument/didOpen", new { textDocument = new { uri, languageId = language, version = 0, text } }, cancel);
            try
            {
                return await ask(client);
            }
            finally
            {
                await client.NotifyAsync("textDocument/didClose", new { textDocument = new { uri } }, CancellationToken.None);
            }
        }
        finally
        {
            sourceSync.Release();
        }
    }

    /// <summary>A file's text as the window holds it, unsaved changes included, else null where it is not open.</summary>
    internal TextSnapshot? OpenText(string path) => documents.TryGetValue(path, out OpenDocument? open) ? open.Document.Snapshot : null;

    /// <summary>The paths of every file the window has open, the shown one's first.</summary>
    internal IReadOnlyList<(string Path, bool Modified)> OpenFiles() =>
        [.. documents.Values.OrderBy(d => PathNames.Same(d.Path, SourcePath ?? string.Empty) ? 0 : 1).Select(d => (d.Path, d.IsModified))];

    /// <summary>The run configuration Run starts now, by its name, else null.</summary>
    internal string? ChosenLaunch => CurrentLaunch() is { } launch ? $"{launch.Module}: {launch.MainClass}" : null;

    /// <summary>Each language server's state as the language widget words it: ready, starting, importing, stopped, not
    /// installed, or not running.</summary>
    internal IReadOnlyList<string> LanguageServerStates() => [.. new[] { "java", "kotlin" }.Select(language =>
    {
        string name = language == "java" ? "Java (JDT LS)" : "Kotlin (kotlin-lsp)";
        (string? state, string _) = ServerState(language, name);
        return $"{name}: {state ?? (languageClients.TryGetValue(language, out JvmLanguageClient? client) && !client.HasExited ? "ready" : "not running")}";
    })];

    /// <summary>The caret of the file shown, from 1, else null.</summary>
    internal (int Line, int Column)? Caret => Editor.IsVisible && SourcePath is not null ? (Editor.CaretPosition.Line + 1, Editor.CaretPosition.Column + 1) : null;

    /// <summary>The problems the servers reported for every file, as the Problems window lists them.</summary>
    internal IReadOnlyDictionary<string, IReadOnlyList<JvmDiagnostic>> AgentProblems => workspaceDiagnostics;

    /// <summary>Where the server says what is at <paramref name="at"/> of a file is declared: in a file on disk; a JDK's or
    /// a library's class as JDT LS gives its source, written where Go to Declaration writes it; and where JDT LS answers a
    /// Java call of a Kotlin declaration with the class the Kotlin compiler made of it (the Kotlin class bridge's), the Kotlin
    /// file that declares it, at the declaration of the name called. None where it declares nothing.</summary>
    internal async Task<IReadOnlyList<(string Path, TextPosition At)>> DeclarationsForAgentAsync(string path, TextPosition at, Action<string?> say, CancellationToken cancel)
    {
        JsonElement answer = await AskServerForAgentAsync(path,
            client => client.RequestAsync("textDocument/definition", new { textDocument = DocumentId(path), position = Point(at) }, cancel), say, cancel);
        List<(string Path, TextPosition At)> found = [];
        List<JsonElement> places = answer.ValueKind switch
        {
            JsonValueKind.Array => [.. answer.EnumerateArray()],
            JsonValueKind.Object => [answer],
            _ => [],
        };
        foreach (JsonElement place in places)
        {
            if (FirstDeclaration(place) is { } file)
            {
                found.Add(file);
            }
            else if (FirstVirtualDeclaration(place) is { } virtualPlace && virtualPlace.Uri.StartsWith("jdt://", StringComparison.OrdinalIgnoreCase))
            {
                if (KotlinClassOf(virtualPlace.Uri) is { } compiled && await KotlinDeclarationAsync(path, at, compiled, say, cancel) is { } kotlin)
                {
                    found.Add(kotlin);
                }
                else if (await MaterializeJdtClassAsync(await AgentServerAsync("java", say, cancel), virtualPlace.Uri, cancel) is { } source)
                {
                    found.Add((source, virtualPlace.At));
                }
            }
        }
        // A Kotlin declaration JDT LS sees only as the class the bridge handed it, which has no source: it answers nothing,
        // but its hover card names the class, whose Kotlin file declares it.
        if (found.Count == 0 && Language(path) == "java" && QualifiedInCard(await HoverForAgentAsync(path, at, say, cancel)) is { } named
            && await KotlinDeclarationAsync(path, at, named, say, cancel) is { } declared)
        {
            found.Add(declared);
        }
        if (found.Count == 0)
        {
            // What the server said that came to nothing, for whoever reads why an agent's definition found none.
            IdeLog.Write(IdeLog.Mcp, $"definition at {path}:{at.Line + 1}:{at.Column + 1}: the server answered {Mcp.AgentAnswers.Cut(answer.GetRawText(), 2000)}");
        }
        return found;
    }

    /// <summary>The Kotlin declaration a <c>jdt://</c> class answers for, where the class is one the Kotlin compiler made of
    /// a file of the folder's Kotlin source roots: its facade (<c>GreetingKt</c> of <c>Greeting.kt</c>) or a class the file
    /// declares, in the package's folder. Its place is the declaration of the name at <paramref name="at"/> in the Java file
    /// (the function or property called), else the class's, else the file's start. Null for any other class.</summary>
    private async Task<(string Path, TextPosition At)?> KotlinDeclarationAsync(string javaPath, TextPosition at, (string Package, string Class) named,
        Action<string?> say, CancellationToken cancel)
    {
        if (Session?.Snapshot is not { } snapshot)
        {
            return null;
        }
        string folder = named.Package.Replace('.', Path.DirectorySeparatorChar);
        string? file = null;
        foreach (JvmSourceRoot root in snapshot.Modules.SelectMany(m => m.SourceRoots).Where(r => r.Kind is JvmSourceKind.MainKotlin or JvmSourceKind.TestKotlin))
        {
            string inPackage = Path.Combine(root.Path, folder);
            if (!Directory.Exists(inPackage))
            {
                continue;
            }
            string facade = named.Class.EndsWith("Kt", StringComparison.Ordinal) ? Path.Combine(inPackage, named.Class[..^2] + ".kt") : string.Empty;
            if (File.Exists(facade))
            {
                file = facade;
                break;
            }
            file = Directory.EnumerateFiles(inPackage, "*.kt").FirstOrDefault(kt => File.ReadLines(kt).Any(line =>
                System.Text.RegularExpressions.Regex.IsMatch(line, $@"\b(class|object|interface)\s+{System.Text.RegularExpressions.Regex.Escape(named.Class)}\b")));
            if (file is not null)
            {
                break;
            }
        }
        if (file is null)
        {
            return null;
        }
        string? called = NameAt(OpenText(javaPath)?.ToString() ?? await File.ReadAllTextAsync(javaPath, cancel), at);
        string[] lines = (OpenText(file)?.ToString() ?? await File.ReadAllTextAsync(file, cancel)).Split('\n');
        return (file, (called is null ? null : DeclaredIn(lines, $@"\b(?:fun|val|var)\s+(?:<[^>]*>\s*)?(?:[\w.]+\.)?({System.Text.RegularExpressions.Regex.Escape(called)})\b"))
            ?? DeclaredIn(lines, $@"\b(?:class|object|interface)\s+({System.Text.RegularExpressions.Regex.Escape(named.Class)})\b")
            ?? new TextPosition(0, 0));
    }

    /// <summary>Where a Kotlin file's text first declares what <paramref name="declaration"/> matches, at its name (its first
    /// group), read from the text rather than asked of kotlin-lsp, which may be long in reading the folder; null where none.</summary>
    private static TextPosition? DeclaredIn(string[] lines, string declaration)
    {
        for (int line = 0; line < lines.Length; line++)
        {
            if (System.Text.RegularExpressions.Regex.Match(lines[line], declaration) is { Success: true } found)
            {
                return new TextPosition(line, found.Groups[1].Index);
            }
        }
        return null;
    }

    /// <summary>The package and class JDT LS's hover card names first: <c>String example.GreetingKt.message(String name)</c>
    /// for a method or field (the class before the member), <c>example.GreetingKt</c> for a class; null where it names none.</summary>
    internal static (string Package, string Class)? QualifiedInCard(string card)
    {
        string? first = card.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0 && !l.StartsWith("```", StringComparison.Ordinal));
        if (first is null)
        {
            return null;
        }
        // The last qualified name before the parameters: a method's return type (java.util.List<String>) comes before it.
        string named = first.IndexOf('(') is int parameters and >= 0 ? first[..(parameters + 1)] : first;
        System.Text.RegularExpressions.Match? qualified = System.Text.RegularExpressions.Regex.Matches(named,
            @"(?<![\w$.])((?:[a-z_][\w$]*\.)+)([A-Z][\w$]*)(?:\.([\w$]+))?(?=\s*(?:\(|<|$))").LastOrDefault();
        return qualified is not null ? (qualified.Groups[1].Value.TrimEnd('.'), qualified.Groups[2].Value) : null;
    }

    /// <summary>The package and class a <c>jdt://contents/…/package/Class.class?…</c> address names, else null.</summary>
    internal static (string Package, string Class)? KotlinClassOf(string jdtUri)
    {
        if (!Uri.TryCreate(jdtUri, UriKind.Absolute, out Uri? address))
        {
            return null;
        }
        string[] parts = Uri.UnescapeDataString(address.AbsolutePath).Trim('/').Split('/');
        if (parts.Length < 2 || !parts[^1].EndsWith(".class", StringComparison.Ordinal))
        {
            return null;
        }
        string name = parts[^1][..^".class".Length];
        int inner = name.IndexOf('$');
        return (parts[^2] is "(default package)" ? string.Empty : parts[^2], inner < 0 ? name : name[..inner]);
    }

    /// <summary>The Java name at a place of a text, else null.</summary>
    private static string? NameAt(string text, TextPosition at)
    {
        string[] lines = text.Split('\n');
        if (at.Line >= lines.Length)
        {
            return null;
        }
        string line = lines[at.Line];
        int start = Math.Min(at.Column, line.Length);
        int end = start;
        while (start > 0 && (char.IsLetterOrDigit(line[start - 1]) || line[start - 1] is '_' or '$'))
        {
            start--;
        }
        while (end < line.Length && (char.IsLetterOrDigit(line[end]) || line[end] is '_' or '$'))
        {
            end++;
        }
        return end > start ? line[start..end] : null;
    }

    /// <summary>A file's outline as its server gives it, in the file's order.</summary>
    internal async Task<IReadOnlyList<SymbolRow>> OutlineForAgentAsync(string path, Action<string?> say, CancellationToken cancel) =>
        DocumentSymbols(await AskServerForAgentAsync(path,
            client => client.RequestAsync("textDocument/documentSymbol", new { textDocument = DocumentId(path) }, cancel), say, cancel), path);

    /// <summary>What the server's hover card says of a place of a file, as Markdown; empty where it says nothing.</summary>
    internal async Task<string> HoverForAgentAsync(string path, TextPosition at, Action<string?> say, CancellationToken cancel) =>
        JvmInlayHints.Hover(await AskServerForAgentAsync(path,
            client => client.RequestAsync("textDocument/hover", new { textDocument = DocumentId(path), position = Point(at) }, cancel), say, cancel));

    /// <summary>The classes and members a query names, from the server of each language the folder's sources hold.</summary>
    internal async Task<IReadOnlyList<SymbolRow>> SymbolsForAgentAsync(string query, Action<string?> say, CancellationToken cancel)
    {
        List<SymbolRow> rows = [];
        foreach (string language in AgentLanguages(cancel))
        {
            JvmLanguageClient client = await AgentServerAsync(language, say, cancel);
            rows.AddRange(WorkspaceSymbols(await client.RequestAsync("workspace/symbol", new { query }, cancel), Session?.Root));
        }
        return rows;
    }
}
