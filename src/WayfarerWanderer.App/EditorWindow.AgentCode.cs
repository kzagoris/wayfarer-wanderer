using System.Text.Json;
using Passenger.Core;
using Passenger.Editor;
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
    /// <summary>Optional per-window override for <see cref="Mcp.WayfarerTools.ServerLimit"/> (used by tests).</summary>
    internal TimeSpan? AgentServerLimit { get; set; }

    /// <summary>Java's or Kotlin's for a file's extension, else null.</summary>
    internal static string? AgentLanguageOf(string path) => Language(path);

    /// <summary>The folder's session once an agent's code question can be asked of it: the folder open, trusted and
    /// imported, waited for. Throws saying why none can answer: no folder, a folder not trusted, an import that failed. A
    /// question of the whole folder (its languages, its symbols) and one of a file wait for the same.</summary>
    internal async Task<ProjectSession> AgentSessionAsync(Action<string?> say, CancellationToken cancel, string? names = null)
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
            throw new InvalidOperationException($"{WorkspaceTrust.Untrusted.English}, so no language server reads it: the person trusts it first (Trust Project)");
        }
        if (languageSessionInjected)
        {
            // A test's language session answers in the server's place; no import is needed to ask it.
            return session;
        }
        if (session.Linked.HasLinks && names?.Trim() is { Length: > 0 } called && AgentLinksNamed(session, called) is { Count: > 0 } named)
        {
            // What names a linked build waits for that one alone.
            foreach (JvmOwnerKey link in named)
            {
                say($"Waiting for the linked build {SelectionOwners.Called(session.Linked, link)} to be imported");
                try
                {
                    await session.Linked.SelectedAsync(WorkSelection.OfBuild(link), cancel);
                }
                catch (SelectionRefusedException) when (named.Count > 1)
                {
                    // Which of them is meant is refused below, with the reason.
                }
            }
            return session;
        }
        if (session.IsImporting)
        {
            say($"Waiting for {session.Name}'s {session.Snapshot?.BuildSystem.ToString() ?? "build"} import");
            await session.WaitForImportAsync(cancel);
        }
        if (session.WhyNoBuild is not null && session.Linked is { HasLinks: true, Builds.Count: 0 })
        {
            say($"Waiting for the builds linked in {session.Name} to be imported");
            await session.Linked.SettleAsync(cancel);
        }
        // A folder without a build of its own, or with one that could not be read, is asked of the builds linked in it.
        return session.Snapshot is null && session.Linked.Builds.Count == 0
            ? throw new InvalidOperationException(session.WhyNoBuild is { } none ? $"{none}, so no language server reads it" : $"{session.Name}'s project could not be read, so no language server reads it: the import banner says why, and Try Again imports it again")
            : session;
    }

    /// <summary>The folder's problems looked at again, once the server of each language it has files of runs and has read it:
    /// for a window whose servers start only as they are asked (<see cref="AnswersForWorktree"/>), whose Problems list would
    /// be empty for want of them. Throws as <see cref="AgentServerAsync"/> does.</summary>
    internal async Task LookAtProblemsForAgentAsync(Action<string?> say, CancellationToken cancel)
    {
        ProjectSession session = await AgentSessionAsync(say, cancel);
        HashSet<string> languages = new(StringComparer.Ordinal);
        foreach (WorkspaceSnapshot build in session.Linked.Builds.Select(build => build.Snapshot).Append(session.Snapshot).OfType<WorkspaceSnapshot>().Distinct().ToArray())
        {
            languages.UnionWith((await SourceLanguagesAsync(build, cancel)).Languages);
        }
        // Java first, whose server the Kotlin classes are handed to.
        foreach (string language in languages.Order(StringComparer.Ordinal))
        {
            await AgentServerAsync(language, say, cancel);
        }
        if (languages.Count > 0)
        {
            say("Checking the project's problems");
            await RefreshProblemsAsync().WaitAsync(cancel);
            say(null);
        }
    }

    /// <summary>The running server of <paramref name="language"/>, started where it is not, once it has read the folder:
    /// waits for the folder (<see cref="AgentSessionAsync"/>), the server's own import, and on Maven for the Kotlin classes
    /// Java sees (<see cref="RefreshLanguageClasses"/>). Throws saying why none can answer: those of
    /// <see cref="AgentSessionAsync"/>, a server not installed.</summary>
    internal async Task<JvmLanguageClient> AgentServerAsync(string language, Action<string?> say, CancellationToken cancel)
    {
        await AgentSessionAsync(say, cancel);
        if (semanticLifetime.IsCancellationRequested)
        {
            throw new InvalidOperationException("The language servers are stopping");
        }
        say($"Waiting for the {(language == "kotlin" ? "Kotlin" : "Java")} language server");
        JvmLanguageClient client;
        try
        {
            client = LanguageSession.Running(language) ?? await StartedClientAsync(language).WaitAsync(cancel);
        }
        catch (LanguageServerMissingException missing)
        {
            throw new InvalidOperationException(missing.Message);
        }
        if (!client.IsReady)
        {
            string name = language == "kotlin" ? "Kotlin" : "Java";
            int done = 0;
            void SayImporting()
            {
                if (Volatile.Read(ref done) == 0 && !client.IsReady)
                {
                    say(StillImporting(name, client.Status));
                }
            }
            SayImporting();
            client.StatusChanged += SayImporting;
            try
            {
                await client.WaitUntilReadyAsync(cancel);
            }
            catch (TimeoutException) when (!client.IsReady)
            {
                throw new InvalidOperationException($"{StillImporting(name, client.Status)}: ask again in a while");
            }
            finally
            {
                Volatile.Write(ref done, 1);
                client.StatusChanged -= SayImporting;
            }
        }
        if (language == "java")
        {
            // The Kotlin classes Java resolves Kotlin by, compiled and handed to JDT LS: one refresh may queue another.
            while (!LanguageSession.KotlinRefresh.IsCompleted)
            {
                say("Waiting for the Kotlin classes Java sees");
                await LanguageSession.KotlinRefresh.WaitAsync(cancel).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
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

    /// <summary>The run configurations Run chooses from, as the toolbar's menu has them, the one Run starts now marked
    /// chosen (<see cref="RunConfigurationsOf"/>).</summary>
    internal IReadOnlyList<string> AgentRunConfigurations() => Session is { } session
        ? [.. AgentShellRuns(), .. session.Linked.HasLinks ? LinkedRunConfigurations(session) : RunConfigurationsOf(session.Snapshot, HasGradleRuns(session) ? session.GradleRuns.Read() : null, SelectedShellRun() is null && WhyNotChosenRun() is null ? CurrentLaunch() : null)]
        : [];

    /// <summary>The run configurations of a folder: on Gradle, the saved configurations by name with their task first, then
    /// each module's main classes (module: class), which Run takes for the file shown (<paramref name="current"/>, the
    /// toolbar's Current File). The one Run starts is marked (chosen): the saved configuration selected, else the main class
    /// Run picks.</summary>
    internal static IReadOnlyList<string> RunConfigurationsOf(WorkspaceSnapshot? snapshot, GradleRunConfigurations.Contents? gradle, JvmLaunchConfiguration? current)
    {
        if (snapshot is null)
        {
            return [];
        }
        return RunConfigurationsOf(gradle, run => $"{run.Name} (Gradle: {string.Join(' ', [run.Task, .. run.Arguments])})", snapshot.Modules.SelectMany(m => m.MainClasses.Select(main => ($"{m.Name}: {main.ClassName}",
            current is not null && current.Module == m.Id && current.MainClass == main.ClassName))));
    }

    /// <summary>What marks the run configuration that Run starts.</summary>
    private const string ChosenRun = " (chosen)";

    private static IReadOnlyList<string> RunConfigurationsOf(GradleRunConfigurations.Contents? gradle, Func<GradleRunConfiguration, string> called, IEnumerable<(string Name, bool IsCurrent)> mains)
    {
        GradleRunConfiguration? selected = gradle?.Configurations.FirstOrDefault(c => c.Id == gradle.Selected);
        string Chosen(string name, bool chosen) => chosen ? name + ChosenRun : name;
        IEnumerable<string> saved = (gradle?.Configurations ?? []).OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(c => Chosen(called(c), c == selected));
        return [.. saved, .. mains.Select(main => Chosen(main.Name, selected is null && main.IsCurrent))];
    }

    internal static string StillImporting(string languageName, string? status) =>
        status is { Length: > 0 } ? $"{languageName} is still importing ({status})" : $"{languageName} is still importing";

    /// <summary>Each language server's state as the language widget words it: ready, starting, importing, stopped, not
    /// installed, or not running.</summary>
    internal IReadOnlyList<string> LanguageServerStates() => [.. new[] { "java", "kotlin" }.Select(language =>
    {
        string name = language == "java" ? "Java (JDT LS)" : "Kotlin (kotlin-lsp)";
        (string? state, string _) = ServerState(language, name);
        JvmLanguageClient? client = languageClients.GetValueOrDefault(language) ?? LanguageSession.Running(language);
        return $"{name}: {state ?? (client is { HasExited: false } ? "ready" : "not running")}";
    })];

    /// <summary>The caret of the file shown, from 1, else null.</summary>
    internal (int Line, int Column)? Caret => Editor.IsVisible && SourcePath is not null ? (Editor.CaretPosition.Line + 1, Editor.CaretPosition.Column + 1) : null;

    /// <summary>The problems the servers reported for every file, as the Problems window lists them.</summary>
    internal IReadOnlyDictionary<string, IReadOnlyList<JvmDiagnostic>> AgentProblems => workspaceDiagnostics;

    /// <summary>Where the server says what is at <paramref name="at"/> of a file is declared: in a file on disk; a JDK's or
    /// a library's class as JDT LS gives its source, written where Go to Declaration writes it; and where JDT LS answers a
    /// Java call of a Kotlin declaration with the class the Kotlin compiler made of it (the Kotlin class bridge's), the Kotlin
    /// file that declares it, at the declaration the hover card's member and parameters name (<see cref="KotlinDeclarations"/>).
    /// None where it declares nothing; refused, saying the lines, where the Kotlin file has more than one declaration that
    /// fits the call.</summary>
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
        string? card = null;
        async Task<string> CardAsync() => card ??= await HoverForAgentAsync(path, at, say, cancel);
        foreach (JsonElement place in places)
        {
            if (FirstDeclaration(place) is { } file)
            {
                found.Add(file);
            }
            else if (FirstVirtualDeclaration(place) is { } virtualPlace && virtualPlace.Uri.StartsWith("jdt://", StringComparison.OrdinalIgnoreCase))
            {
                if (KotlinClassOf(virtualPlace.Uri) is { } compiled && await KotlinDeclarationAsync(path, compiled, await CardAsync(), cancel) is { } kotlin)
                {
                    found.Add(kotlin);
                }
                else if (await LanguageSession.MaterializeJdtClassAsync(await AgentServerAsync("java", say, cancel), virtualPlace.Uri, cancel) is { } source)
                {
                    found.Add((source, virtualPlace.At));
                }
            }
        }
        // A Kotlin declaration JDT LS sees only as the class the bridge handed it, which has no source: it answers nothing,
        // but its hover card names the class, whose Kotlin file declares it.
        if (found.Count == 0 && Language(path) == "java" && QualifiedInCard(await CardAsync()) is { } named
            && await KotlinDeclarationAsync(path, named, await CardAsync(), cancel) is { } declared)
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

    /// <summary>The Kotlin declaration a class the Kotlin compiler made answers for, where it is one of a file of the
    /// folder's Kotlin source roots: its facade (<c>GreetingKt</c> of <c>Greeting.kt</c>) or a class the file declares, in
    /// the package's folder, each file one the agent reads (<see cref="Mcp.AgentReach"/>). Its place is the declaration of
    /// the member <paramref name="card"/> names, told from its overloads by the card's parameters, else the class's where the
    /// card names no member. Null for any other class, or where the file declares no such member; refused where more than
    /// one declaration fits.</summary>
    private async Task<(string Path, TextPosition At)?> KotlinDeclarationAsync(string from, (string Package, string Class) named, string card, CancellationToken cancel)
    {
        (string Member, IReadOnlyList<string>? Parameters)? member = KotlinDeclarations.MemberInCard(card);
        if (await KotlinFoundAsync(from, named, member?.Member, member?.Parameters, cancel) is not { } found)
        {
            return null;
        }
        if (found.Found.At is { } place)
        {
            return (found.Path, place);
        }
        throw new InvalidOperationException($"{member?.Member} is declared in Kotlin in {found.Path} more than once, at lines {string.Join(", ", found.Found.Doubtful)}, "
            + "and which one the call reaches is not certain from its parameters: outline lists them, symbol_info at the call says its parameters' types");
    }

    /// <summary>The first Kotlin file of the Kotlin source roots, of the folder or where builds are linked of the build <paramref name="from"/> is in and those it uses, that declares the class the Kotlin compiler made
    /// (<see cref="KotlinDeclarationAsync"/>), with <paramref name="member"/> of it whose Java parameters are
    /// <paramref name="parameters"/> (the class itself where <paramref name="member"/> is null), and what the search of it
    /// found: the one declaration, or those in doubt. Null where no file declares it.</summary>
    /// <exception cref="InvalidOperationException">Several builds declare it, and none is known to be meant.</exception>
    internal async Task<(string Path, KotlinDeclarations.Found Found)?> KotlinFoundAsync(string from, (string Package, string Class) named, string? member,
        IReadOnlyList<string>? parameters, CancellationToken cancel)
    {
        if (Session is not { } session || session.Linked.Builds is not { Count: > 0 } builds)
        {
            return null;
        }
        if (!session.Linked.HasLinks)
        {
            return await KotlinIn(builds[0]);
        }
        // The build of the file that asks, then those it uses; of a file in no build, as a library's class is, any that alone has the class.
        SelectedBuild? asking = BuildOf(from).Build;
        if (asking is not null && await KotlinIn(asking) is { } its)
        {
            return its;
        }
        List<(string Path, KotlinDeclarations.Found Found)> others = [];
        foreach (SelectedBuild build in asking is null ? builds : UsedBy(asking, builds))
        {
            if (await KotlinIn(build) is { } one && !others.Any(other => PathNames.Same(other.Path, one.Path)))
            {
                others.Add(one);
            }
        }
        return others.Count > 1 ? throw new InvalidOperationException($"{named.Class} is declared in Kotlin in more than one build, and which is meant cannot be told: {string.Join(", ", others.Select(one => one.Path))}")
            : others.Count == 1 ? others[0] : null;

        Task<(string Path, KotlinDeclarations.Found Found)?> KotlinIn(SelectedBuild build) => KotlinFoundInAsync(build.Snapshot, named, member, parameters, session.Linked.HasLinks, cancel);
    }

    /// <summary>The builds whose output a build's classpaths name, and those that these use.</summary>
    private static List<SelectedBuild> UsedBy(SelectedBuild asking, IReadOnlyList<SelectedBuild> builds)
    {
        List<SelectedBuild> used = [asking];
        for (int at = 0; at < used.Count; at++)
        {
            HashSet<string> entries = [.. used[at].Snapshot.Modules.SelectMany(module => module.SourceSets).SelectMany(set => set.CompileClasspath.Concat(set.RuntimeClasspath)).Select(entry => Path.GetFullPath(entry.Path))];
            used.AddRange(builds.Where(build => !used.Contains(build) && build.Snapshot.Modules.Any(module => module.SourceSets.SelectMany(set => set.Outputs).Any(output => entries.Contains(Path.GetFullPath(output)))
                || entries.Any(entry => entry.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) && (PathNames.IsUnder(entry, Path.Combine(module.Root, "build", "libs")) || PathNames.IsUnder(entry, Path.Combine(module.Root, "target")))))));
        }
        return used[1..];
    }

    /// <summary>The first Kotlin file of a build's Kotlin source roots that declares the class (<see cref="KotlinFoundAsync"/>).</summary>
    /// <param name="bounded">Whether only so many files of a package, and none too long to be a source, are read.</param>
    private async Task<(string Path, KotlinDeclarations.Found Found)?> KotlinFoundInAsync(WorkspaceSnapshot snapshot, (string Package, string Class) named, string? member,
        IReadOnlyList<string>? parameters, bool bounded, CancellationToken cancel)
    {
        const int mostFiles = 2000;
        const long longest = 4 * 1024 * 1024;
        string folder = named.Package.Replace('.', Path.DirectorySeparatorChar);
        string? readable = Folder;
        // A production main's before a test's, whichever module is first; each folder once.
        string[] roots = [.. snapshot.Modules.SelectMany(m => m.SourceRoots).Where(r => r.Kind is JvmSourceKind.MainKotlin or JvmSourceKind.TestKotlin)
            .OrderBy(r => r.Kind == JvmSourceKind.TestKotlin).Select(r => r.Path).Distinct(PathNames.Comparer)];
        foreach (string root in roots)
        {
            // A source root may lie outside the folder, or a file in it link out: only what the agent reads is read.
            string[] files = await Task.Run(() =>
            {
                string inPackage = Path.Combine(root, folder);
                if (!Directory.Exists(inPackage))
                {
                    return [];
                }
                string facade = named.Class.EndsWith("Kt", StringComparison.Ordinal) ? Path.Combine(inPackage, named.Class[..^2] + ".kt") : string.Empty;
                IEnumerable<string> candidates = File.Exists(facade) ? [facade] : facade.Length > 0 ? [] : Directory.EnumerateFiles(inPackage, "*.kt");
                return (bounded ? candidates.Take(mostFiles).Where(file => new FileInfo(file).Length <= longest) : candidates).Select(PathNames.Canonical).Where(file => Mcp.AgentReach.Reads(file, readable)).ToArray();
            }, cancel);
            foreach (string file in files)
            {
                string text = OpenText(file)?.ToString() ?? await File.ReadAllTextAsync(file, cancel);
                KotlinDeclarations.Found found = KotlinDeclarations.In(text, named.Class, member, parameters);
                if (found.At is not null || found.Doubtful.Count > 0)
                {
                    return (file, found);
                }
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

    /// <summary>The package and class a <c>jdt://contents/…/package/Class.class?…</c> address names, else null. The path of
    /// a class that says its source file names that instead (<c>Greeting.kt</c>), and the class is only in the query:
    /// <c>…&lt;package(Class.class</c>. A nested class keeps its enclosing ones' names (<c>Outer$Inner</c>), so the one
    /// nested is found rather than the class around it.</summary>
    internal static (string Package, string Class)? KotlinClassOf(string jdtUri)
    {
        if (!Uri.TryCreate(jdtUri, UriKind.Absolute, out Uri? address))
        {
            return null;
        }
        string[] parts = Uri.UnescapeDataString(address.AbsolutePath).Trim('/').Split('/');
        string query = Uri.UnescapeDataString(address.Query);
        string file = parts[^1].EndsWith(".class", StringComparison.Ordinal) ? parts[^1] : query[(query.LastIndexOf('(') + 1)..];
        if (address.Scheme != "jdt" || parts.Length < 2 || !file.EndsWith(".class", StringComparison.Ordinal))
        {
            return null;
        }
        return (parts[^2] is "(default package)" ? string.Empty : parts[^2], file[..^".class".Length]);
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
        // The languages read once the import is: before it, the folder seems to hold none and the answer would be empty.
        ProjectSession session = await AgentSessionAsync(say, cancel);
        List<string> languages = [];
        foreach (SelectedBuild build in session.Linked.Builds)
        {
            languages.AddRange((await SourceLanguagesAsync(build.Snapshot, cancel)).Languages.Except(languages));
        }
        foreach (string language in languages)
        {
            JvmLanguageClient client = await AgentServerAsync(language, say, cancel);
            rows.AddRange(WorkspaceSymbols(await client.OwnSymbolsAsync(query, cancel), Session?.Root));
        }
        return rows;
    }

    /// <summary>Opens <paramref name="path"/> for an agent's edit without disturbing what the person sees: if it is open
    /// already, returns that document untouched; if another file is open in front, adds its tab behind the person's without
    /// changing <see cref="SourcePath"/> or moving their caret; only when no file is open yet does it show in the editor.</summary>
    internal OpenDocument OpenDocumentBehind(string path)
    {
        UiThread.Check();
        string full = Path.GetFullPath(path);
        if (documents.TryGetValue(full, out OpenDocument? existing) && HasTab(existing))
        {
            return existing;
        }
        if (SourcePath is null)
        {
            OpenSource(full);
            return documents[full];
        }
        if (existing is not null)
        {
            // Open in a diff alone: it gets its tab.
            EditorTabs.Add(existing);
            return existing;
        }
        FileText file = FileText.Load(full) ?? throw new InvalidDataException($"Cannot open binary file '{full}'.");
        OpenDocument opened = new(full, new TextDocument(file.Text), file);
        documents[full] = opened;
        FileOpened(opened);
        opened.Decorations = Decorated(opened.Document);
        ApplyKnownDiagnostics(opened);
        DocumentOpened(opened);
        EditorTabs.Add(opened);
        EditorTabs.TabStrip.IsVisible = true;
        EnsureLanguageServerStarted(full);
        return opened;
    }

    /// <summary>Applies <paramref name="edits"/> to <paramref name="open"/> as a single Undo step, keeping the person's
    /// active tab and mapping their caret cleanly through the change without jumping to the edit site.</summary>
    internal void ApplyEditsAsOneUndo(OpenDocument open, IReadOnlyList<TextEdit> edits)
    {
        UiThread.Check();
        if (edits.Count == 0)
        {
            return;
        }
        TextDocument document = open.Text;
        bool shown = EditorShowing(document) is not null;
        (SelectionSet Selections, Avalonia.Vector Scroll) view = EditorTabs.ViewOf(open);
        SelectionSet before = CaretsIn(open);
        SelectionSet after = TextEditing.MapThrough(before, edits);
        document.BreakUndoGroup();
        document.Edit(edits, before, after);
        if (!shown)
        {
            EditorTabs.Remember(open, after, view.Scroll);
        }
        document.BreakUndoGroup();
    }

    /// <summary>Saves one document for an agent: writes over disk, marks saved, notifies language servers and refreshes
    /// Kotlin classes when needed. Returns any save error or encoding conversion note. Where nobody sees the window
    /// (<see cref="AnswersForWorktree"/>), a text that could not be saved is taken back.</summary>
    internal (string? Refused, string? Converted) SaveDocumentForAgent(OpenDocument source)
    {
        (string? refused, string? converted) = SavedForAgent(source);
        if (refused is not null && AnswersForWorktree && source.IsModified)
        {
            refused = TakeBackForAgent(source) ? $"{refused}. Its text is as it was, so the change was not made" : null;
        }
        return (refused, converted);
    }

    /// <summary>Whether a file here holds text its disk does not, once every save under way has landed: what answers about a
    /// worktree is not ended for another while only it has that text.</summary>
    internal async Task<bool> HoldsUnsavedAsync(CancellationToken cancel)
    {
        UiThread.Check();
        await SettleLandingsAsync(cancel);
        return documents.Values.Any(each => each.IsModified);
    }

    /// <summary>Takes back a document's unsaved text where only this window has it (<see cref="AnswersForWorktree"/>): the
    /// disk's again, or as last read or written where the disk's cannot be read or is gone. False where the disk holds that
    /// very text, so there is nothing to take back and it counts as saved.</summary>
    internal bool TakeBackForAgent(OpenDocument source)
    {
        UiThread.Check();
        string unsaved = source.Text.Snapshot.ToString();
        if (!source.Reload(overUnsaved: true))
        {
            // Reload took the disk's text as the file's where it could be read, and left the editor's as it was.
            if (source.File.Text != unsaved)
            {
                source.Text.SetText(source.File.Text, SelectionSet.Single(0));
            }
            source.Text.MarkSaved();
        }
        if (source.Text.Snapshot.ToString() != unsaved)
        {
            return true;
        }
        NotifyDocumentSaved(source.Path, unsaved);
        return false;
    }

    private (string? Refused, string? Converted) SavedForAgent(OpenDocument source)
    {
        UiThread.Check();
        if (AgentSaveRefusal(source) is { } invalid)
        {
            return (invalid, null);
        }
        try
        {
            FileText? stands = LookBeforeWriting(source);
            string text = source.Text.Snapshot.ToString();
            (FileText written, Words? convertedWords) = FileText.SaveOver(source.Path, source.File, text, stands: stands);
            string? converted = convertedWords?.Shown;
            source.KeepLanded();
            source.Text.MarkSaved();
            source.OnSaved(written);
            NotifyDocumentSaved(source.Path, text);
            if (LanguageClassBridge.Compiles(source.Path))
            {
                RefreshLanguageClasses(forceCompile: true, saved: true);
            }
            return (null, converted);
        }
        catch (Exception refused) when (refused is IOException or UnauthorizedAccessException)
        {
            Cue(SoundCue.SaveRefused);
            return (refused.Message, null);
        }
    }

    /// <summary>Saves every open modified file for an agent's save_all, naming any file that could not be saved.</summary>
    internal (int TotalModified, IReadOnlyList<(string Path, string Why)> Failed) SaveAllForAgent()
    {
        UiThread.Check();
        List<OpenDocument> modified = [.. documents.Values.Where(d => d.IsModified)];
        List<(string Path, string Why)> invalid = [.. modified
            .Select(d => (d.Path, Why: AgentSaveRefusal(d)))
            .Where(d => d.Why is not null)
            .Select(d => (d.Path, d.Why!))];
        if (invalid.Count > 0)
        {
            return (modified.Count, invalid);
        }
        List<(string Path, string Why)> failed = [];
        bool savedKotlin = false;
        foreach (OpenDocument open in modified)
        {
            try
            {
                FileText? stands = LookBeforeWriting(open);
                string text = open.Text.Snapshot.ToString();
                (FileText written, _) = FileText.SaveOver(open.Path, open.File, text, stands: stands);
                open.KeepLanded();
                open.Text.MarkSaved();
                open.OnSaved(written);
                NotifyDocumentSaved(open.Path, text);
                if (LanguageClassBridge.Compiles(open.Path))
                {
                    savedKotlin = true;
                }
            }
            catch (Exception refused) when (refused is IOException or UnauthorizedAccessException)
            {
                Cue(SoundCue.SaveRefused);
                failed.Add((open.Path, refused.Message));
            }
        }
        if (savedKotlin)
        {
            RefreshLanguageClasses(forceCompile: true, saved: true);
        }
        return (modified.Count, failed);
    }

    /// <summary>Why an agent may not save <paramref name="source"/>: outside its workspace or read-only.</summary>
    private string? AgentSaveRefusal(OpenDocument source)
    {
        string canonical = PathNames.Canonical(source.Path);
        if (!Mcp.AgentReach.Changes(canonical, Folder))
        {
            return Folder is { } folder
                ? $"{canonical} is outside {folder}, the open folder, which is all an agent may change"
                : $"{Refusals.NoFolder}: open opens one";
        }
        return source.Text.IsReadOnly ? "read-only" : null;
    }

    /// <summary>Ensures the language server has the file's latest text and waits briefly for a matching diagnostics publish
    /// if the open file was edited since the last publish.</summary>
    internal async Task WaitForDiagnosticsForAgentAsync(string path, Action<string?> say, CancellationToken cancel)
    {
        UiThread.Check();
        string full = Path.GetFullPath(path);
        if (!documents.TryGetValue(full, out OpenDocument? open))
        {
            await OutlineForAgentAsync(full, say, cancel);
            // Its outline is of its text alone, its problems are not. The Kotlin server answers for a closed file too, but by the text it read of it last: one written a moment ago is given to it
            // for the question, as for any other. The model is waited for before, as nothing else is sent while the file is open so.
            if (LanguageSession.Running(Language(full)!) is not { HasGivenModel: true } running) return;
            await running.MarkAsync(isNewest: true, cancel);
            if (await AskServerForAgentAsync(full, client => client.SureDiagnosticsAsync(full, cancel), say, cancel) is not { } problems) return;
            JvmAnswerMark? of = documents.ContainsKey(full) ? running.DiagnosticsOf(full) : running.StillSaidOf(full);
            if (of is not { WhyNot: null }) throw new KotlinAnswerNotCurrentException(of?.WhyNot ?? $"The Kotlin language server did not say what problems {Path.GetFileName(full)} has.");
            ApplyDiagnostics(full, problems, null, of);
            return;
        }
        string language = Language(full) ?? throw new InvalidOperationException($"{Path.GetFileName(full)} is neither Java nor Kotlin: no language server reads it");
        (int? publishedVersion, long beforeSeq) = DiagnosticsState(full);
        // A file with none and one of which nothing is known would look the same.
        async Task<bool> SureProblemsAsync(JvmLanguageClient client)
        {
            if (await client.SureDiagnosticsAsync(full, cancel) is not { } list) return false;
            if (client.DiagnosticsOf(full) is { WhyNot: { } gone }) throw new KotlinAnswerNotCurrentException(gone);
            ApplyDiagnostics(full, list, FindOpenDocument(full)?.Version, client.DiagnosticsOf(full));
            return true;
        }
        int targetVersion = open.Document.Version;
        bool wasSynced = sentSources.TryGetValue(full, out (int Version, TextSnapshot Text) sent) && ReferenceEquals(sent.Text, open.Document.Snapshot);
        await (await AgentServerAsync(language, say, cancel)).WaitForModelAsync(cancel);
        if (await SureProblemsAsync(await LanguageClientAsync(full, cancel))) return;
        if (wasSynced && publishedVersion is int v && v >= targetVersion)
        {
            return;
        }
        // Wait briefly for the server's publishDiagnostics matching this version or sequence.
        string canonical = PathNames.Canonical(full);
        TaskCompletionSource arrived = new(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnPublished(string publishedPath, int? version)
        {
            if (PathNames.Same(publishedPath, canonical) && (version is null || version >= targetVersion))
            {
                arrived.TrySetResult();
            }
        }
        DiagnosticsPublished += OnPublished;
        try
        {
            (int? nowVersion, long nowSeq) = DiagnosticsState(full);
            if (nowSeq > beforeSeq && (nowVersion is null || nowVersion >= targetVersion))
            {
                return;
            }
            using CancellationTokenSource wait = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            wait.CancelAfter(TimeSpan.FromSeconds(2));
            try
            {
                await arrived.Task.WaitAsync(wait.Token);
            }
            catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
            {
                // The server may not re-publish when a clean file stays clean.
            }
        }
        finally
        {
            DiagnosticsPublished -= OnPublished;
        }
    }

    /// <summary>Reformats a Java or Kotlin file for an agent as one Undo step, opening it behind the person's tab and saving it.</summary>
    internal async Task<string> FormatForAgentAsync(string path, Action<string?> say, CancellationToken cancel)
    {
        UiThread.Check();
        string full = Path.GetFullPath(path);
        string language = Language(full) ?? throw new InvalidOperationException($"{Path.GetFileName(full)} is neither Java nor Kotlin: Reformat Code formats Java and Kotlin files");
        OpenDocument file = OpenDocumentBehind(full);
        if (file.Text.IsReadOnly)
        {
            throw new InvalidOperationException($"Reformat Code was not applied: {file.Name} is read-only");
        }
        await AgentServerAsync(language, say, cancel);
        IReadOnlyDictionary<string, object> options = Reformatting.Options(file.Indentation.Options, file.Conventions);
        (ChangeTracker asked, JsonElement answer, TextRange? within, string? note, string? fallback) = await AskFormatAsync(full, language, file.Text, null, options, cancel);
        string result;
        using (asked)
        {
            result = Applied(asked, answer, within, file) + note;
        }
        // The result carries the fallback note to the agent that asked: shown there, it is recorded as said.
        MarkFormatterFallbackSaid(fallback);
        if (result.StartsWith("Reformat Code was not applied", StringComparison.Ordinal))
        {
            throw new InvalidOperationException(result);
        }
        if (file.IsModified)
        {
            (string? refused, string? converted) = SaveDocumentForAgent(file);
            if (refused is not null)
            {
                throw new InvalidOperationException($"{result}, but could not be saved: {refused}");
            }
            if (converted is not null)
            {
                result = $"{result} ({converted})";
            }
        }
        return result;
    }

    /// <summary>Lists quick fixes and code actions at a position or range for an agent.</summary>
    internal async Task<IReadOnlyList<QuickFix>> CodeActionsForAgentAsync(string path, int line, int column, int? endLine, int? endColumn,
        Action<string?> say, CancellationToken cancel)
    {
        UiThread.Check();
        string full = Path.GetFullPath(path);
        {
            string language = Language(full) ?? throw new InvalidOperationException($"{Path.GetFileName(full)} is neither Java nor Kotlin: no language server reads it");
            await AgentServerAsync(language, say, cancel);
        }
        OpenDocument? open = documents.GetValueOrDefault(full);
        TextDocument document;
        if (open is not null)
        {
            document = open.Text;
        }
        else
        {
            FileText disk = FileText.Load(full) ?? throw new InvalidDataException($"Cannot open binary file '{full}'.");
            document = new TextDocument(disk.Text);
        }
        TextSnapshot text = document.Snapshot;
        TextRange range = AgentRange(text, full, line, column, endLine, endColumn);
        IReadOnlyList<Marker> problems = AgentProblemsInRange(full, text, range);
        if (open is not null)
        {
            return await QuickFixesAsync(full, document, range, problems, startServer: true, cancel);
        }
        JsonElement serverAnswer = await AskServerForAgentAsync(full, client => JvmLanguageSession.CodeActionsAsync(client, full,
            text.GetPosition(range.Start).Line, text.GetPosition(range.Start).Column,
            text.GetPosition(range.End).Line, text.GetPosition(range.End).Column,
            ServerDiagnostics(full, text, problems), null, cancel), say, cancel);
        return QuickFixes.Parse(serverAnswer, full, text);
    }

    /// <summary>Applies the code action titled <paramref name="title"/> at a position or range for an agent, as one Undo step,
    /// opening the file behind the person's tab and saving it.</summary>
    internal async Task<string> ApplyCodeActionForAgentAsync(string path, int line, int column, string title, int? endLine, int? endColumn,
        Action<string?> say, CancellationToken cancel)
    {
        UiThread.Check();
        string full = Path.GetFullPath(path);
        OpenDocument open = OpenDocumentBehind(full);
        if (open.Text.IsReadOnly)
        {
            throw new InvalidOperationException($"'{title}' was not applied: {open.Name} is read-only");
        }
        IReadOnlyList<QuickFix> fixes = await CodeActionsForAgentAsync(full, line, column, endLine, endColumn, say, cancel);
        QuickFix chosen = fixes.FirstOrDefault(f => f.Title == title || (f.Kind is { Length: > 0 } kind && $"{f.Title} [{kind}]" == title))
            ?? throw new InvalidOperationException(fixes.Count == 0
                ? $"No code actions are offered at {Path.GetFileName(full)}:{line}:{column}"
                : $"No action '{title}' here; there are: {string.Join("; ", fixes.Select(f => f.Title))}");
        if (!ReferenceEquals(open.Text.Snapshot, chosen.Text))
        {
            throw new InvalidOperationException($"'{title}' was not applied: {open.Name} changed meanwhile");
        }
        if (chosen.Unresolved is { } unresolved)
        {
            JsonElement resolved = await ResolveQuickFixAsync(full, unresolved, chosen.Mark, cancel);
            if (!ReferenceEquals(open.Text.Snapshot, chosen.Text))
            {
                throw new InvalidOperationException($"'{title}' was not applied: {open.Name} changed meanwhile");
            }
            chosen = QuickFixes.Resolved(chosen, resolved)
                ?? throw new InvalidOperationException($"'{title}' changes more than {open.Name}; only fixes within the file are applied");
        }
        if (chosen.Mark?.WhyNot is { } gone)
        {
            throw new KotlinAnswerNotCurrentException($"'{title}' was not applied: {gone}");
        }
        ApplyEditsAsOneUndo(open, chosen.Edits);
        (string? refused, string? converted) = SaveDocumentForAgent(open);
        if (refused is not null)
        {
            throw new InvalidOperationException($"Applied '{title}', but {open.Name} could not be saved: {refused}");
        }
        return converted is null ? $"Applied '{title}' to {open.Name}" : $"Applied '{title}' to {open.Name} ({converted})";
    }

    /// <summary>Renames the symbol at <paramref name="at"/> in <paramref name="path"/> across the workspace for an agent:
    /// opens each touched file behind the person's tab, applies each file's edits as one Undo step without moving the
    /// person's caret, and saves every changed file.</summary>
    internal async Task<(IReadOnlyList<string> ChangedFiles, string? Note)> RenameForAgentAsync(string path, TextPosition at, string newName,
        Action<string?> say, CancellationToken cancel)
    {
        UiThread.Check();
        if (string.IsNullOrWhiteSpace(newName))
        {
            throw new ArgumentException("newName names what to rename the symbol to");
        }
        string full = Path.GetFullPath(path);
        string root = Session?.Root ?? Folder ?? throw new InvalidOperationException(Refusals.NoFolder);
        JsonElement result;
        ProjectSession session = await AgentSessionAsync(say, cancel);
        if (!session.IsWhole)
        {
            throw new InvalidOperationException("The project model is stale: wait for or retry the import before renaming");
        }
        string language = Language(full) ?? throw new InvalidOperationException($"{Path.GetFileName(full)} is neither Java nor Kotlin: no language server reads it");
        await AgentServerAsync(language, say, cancel);
        OpenDocumentBehind(full);
        // The rename is of one model, one text of each open file and one of each closed one: what is another as it is applied refuses it, a whole model too.
        // Where builds are linked it is the model of the file's own.
        WorkspaceSnapshot? of = RenamedIn(session, full);
        Dictionary<string, TextSnapshot> texts = new(PathNames.Comparer);
        foreach (string source in OpenSourcePaths) texts[PathNames.Canonical(source)] = FindOpenDocument(source)!.Snapshot;
        List<JvmAnswerMark> marks = [await (await LanguageClientAsync(full, cancel)).MarkAsync(isNewest: true, cancel)];
        result = await LanguageSession.RenameAsync(full, at.Line, at.Column, newName, cancel);
        Dictionary<string, JsonElement> files = JvmSemanticEdits.Documents(result, root, p => sentSources.TryGetValue(p, out (int Version, TextSnapshot Text) v) ? v.Version : null);
        Dictionary<string, List<TextEdit>> rawEdits = new(PathNames.Comparer);
        foreach ((string target, JsonElement edits) in files)
        {
            string canonical = PathNames.Canonical(target);
            if (!Mcp.AgentReach.Changes(canonical, Folder))
            {
                throw new InvalidOperationException($"Rename was not applied: {canonical} is outside {Folder}");
            }
            if (!texts.TryGetValue(canonical, out TextSnapshot? source))
            {
                texts[canonical] = source = await Task.Run(() => TextSnapshot.From((FileText.Load(canonical) ?? throw new IOException($"Cannot read {canonical}")).Text), cancel);
            }
            rawEdits[canonical] = [.. edits.EnumerateArray()
                .Select(e => JvmSemanticEdits.Edit(source, e.GetProperty("range"), e.GetProperty("newText").GetString()!))
                .OrderBy(e => e.Start)];
        }
        string? note = null;
        if (Session is { } now && RenamedIn(now, full) is { } snapshot)
        {
            Dictionary<string, string> read = rawEdits.Keys.ToDictionary(file => file, file => texts[file].ToString(), PathNames.Comparer);
            (_, note, bool whole) = await CoordinateMixedRenameAsync(snapshot, snapshot.Root, rawEdits, read, newName, marks, cancel);
            foreach ((string file, string text) in read) texts.TryAdd(file, TextSnapshot.From(text));
            if (!whole)
            {
                throw new InvalidOperationException($"Rename was not applied: {note}");
            }
        }
        if (Session != session || session.WhyNotWhole() is not null)
        {
            throw new InvalidOperationException($"Rename was not applied: {(Session == session ? session.WhyNotWhole() : "the open folder changed meanwhile")}");
        }
        if (!ReferenceEquals(RenamedIn(session, full), of))
        {
            throw new InvalidOperationException("Rename was not applied: the project was read again meanwhile. Rename again");
        }
        if (Gone(marks) is { } gone)
        {
            throw new KotlinAnswerNotCurrentException($"Rename was not applied: {gone}");
        }
        // Validate every target file before changing any, so a refusal leaves nothing half-renamed.
        List<(OpenDocument Document, TextEdit[] Edits)> planned = [];
        foreach ((string target, List<TextEdit> edits) in rawEdits)
        {
            string canonical = PathNames.Canonical(target);
            if (!Mcp.AgentReach.Changes(canonical, Folder))
            {
                throw new InvalidOperationException($"Rename was not applied: {canonical} is outside {Folder}");
            }
            if (edits.Count == 0)
            {
                continue;
            }
            OpenDocument open = OpenDocumentBehind(canonical);
            if (open.Text.IsReadOnly)
            {
                throw new InvalidOperationException($"Rename was not applied: {open.Name} is read-only");
            }
            if (texts[canonical] is var was && !ReferenceEquals(open.Text.Snapshot, was) && open.Text.Snapshot.ToString() != was.ToString())
            {
                throw new InvalidOperationException($"Rename was not applied: {open.Name} changed meanwhile. Rename again");
            }
            if (open.LookAtDisk() is { IsOutside: true } disk)
            {
                throw new InvalidOperationException($"Rename was not applied: {DiskLook.Said([(open.Name, disk.State)])}");
            }
            planned.Add((open, [.. edits.OrderBy(e => e.Start)]));
        }
        List<string> changed = [];
        foreach ((OpenDocument open, TextEdit[] edits) in planned)
        {
            ApplyEditsAsOneUndo(open, edits);
            (string? refused, _) = SaveDocumentForAgent(open);
            if (refused is not null)
            {
                throw new InvalidOperationException($"Renamed in {open.Name}, but could not save it: {refused}");
            }
            changed.Add(open.Path);
        }
        return (changed, note);
    }

    private static TextRange AgentRange(TextSnapshot text, string path, int line, int column, int? endLine, int? endColumn)
    {
        int startLine = line >= 1 && line <= text.LineCount ? line - 1
            : throw new ArgumentException($"Line {line} is outside {Path.GetFileName(path)}, whose lines are 1 to {text.LineCount}");
        int startLineLen = text.GetLine(startLine).Length;
        if (column < 1 || column > startLineLen + 1)
        {
            throw new ArgumentException($"Column {column} is outside line {line}, whose columns are 1 to {startLineLen + 1}");
        }
        int start = text.GetOffset(new TextPosition(startLine, column - 1));
        if (endLine is null && endColumn is null)
        {
            return new TextRange(start, 0);
        }
        int lastLine = (endLine ?? line) is int el && el >= 1 && el <= text.LineCount ? el - 1
            : throw new ArgumentException($"endLine {endLine} is outside {Path.GetFileName(path)}, whose lines are 1 to {text.LineCount}");
        int lastLineLen = text.GetLine(lastLine).Length;
        int endCol = endColumn ?? (lastLineLen + 1);
        if (endCol < 1 || endCol > lastLineLen + 1)
        {
            throw new ArgumentException($"endColumn {endCol} is outside line {lastLine + 1}, whose columns are 1 to {lastLineLen + 1}");
        }
        int end = text.GetOffset(new TextPosition(lastLine, endCol - 1));
        return end < start ? throw new ArgumentException("endLine:endColumn is before line:column") : TextRange.FromBounds(start, end);
    }

    private IReadOnlyList<Marker> AgentProblemsInRange(string path, TextSnapshot text, TextRange range)
    {
        IReadOnlyList<JvmDiagnostic> published = AgentDiagnosticsFor(path);
        if (published.Count == 0)
        {
            return [];
        }
        int startLine = text.GetPosition(range.Start).Line;
        int endLine = text.GetPosition(range.End).Line;
        List<Marker> markers = [];
        foreach (JvmDiagnostic item in published)
        {
            if (item.EndLine < startLine || item.StartLine > endLine)
            {
                continue;
            }
            TextRange span = RangeOf(text, item);
            MarkerKind kind = item.Unnecessary ? MarkerKind.Unnecessary : item.Severity switch
            {
                JvmDiagnosticSeverity.Error => MarkerKind.Error,
                JvmDiagnosticSeverity.Warning => MarkerKind.Warning,
                _ => MarkerKind.Info,
            };
            markers.Add(Marker.Coded(span, kind, item.Code, item.Message));
        }
        return markers;
    }
}
