using System.Text.Json;
using Passenger.Core;
using Passenger.Editor;
using Passenger.Text;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Workspace;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App;

/// <summary>One file modified by an agent's <c>refactor</c> call, matching Passenger's <c>RefactorFile</c> shape.</summary>
public sealed record AgentRefactorFile(string Path, string Change, IReadOnlyList<int> Lines);

/// <summary>Result of an agent's <c>refactor</c> tool call.</summary>
public sealed record AgentRefactorOutcome(
    string Kind,
    string? Action,
    IReadOnlyList<AgentRefactorFile> ChangedFiles,
    IReadOnlyList<string> AvailableActions,
    string Message);

/// <summary>Phase 4 agent code-navigation and refactoring helpers: references (<c>usages</c>), type/call hierarchy and
/// implementations (<c>hierarchy</c>), and LSP refactoring code actions (<c>refactor</c>).</summary>
public sealed partial class EditorWindow
{
    /// <summary>Finds all references (declaration included) to the symbol at <paramref name="at"/> in
    /// <paramref name="path"/>.</summary>
    internal async Task<IReadOnlyList<(string Path, TextPosition At)>> ReferencesForAgentAsync(
        string path, TextPosition at, Action<string?> say, CancellationToken cancel)
    {
        UiThread.Check();
        IReadOnlyList<JvmLocation> raw;
        string language = Language(path) ?? throw new InvalidOperationException($"{Path.GetFileName(path)} is neither Java nor Kotlin: no language server reads it");
        raw = await AskServerForAgentAsync(path, client =>
        {
            if (!client.HasReferences)
            {
                throw new InvalidOperationException($"The {(language == "kotlin" ? "Kotlin" : "Java")} language server does not offer references");
            }
            return client.ReferencesAsync(path, at.Line, at.Column, includeDeclaration: true, cancel);
        }, say, cancel);
        return await ResolveJvmLocationsForAgentAsync(raw, say, cancel);
    }

    /// <summary>Finds one level of hierarchy for the symbol at <paramref name="at"/> in <paramref name="path"/>:
    /// <c>callers</c>, <c>callees</c>, <c>supertypes</c>, <c>subtypes</c>, or <c>implementations</c>.</summary>
    internal async Task<IReadOnlyList<AgentHierarchyNode>> HierarchyForAgentAsync(
        string path, TextPosition at, string direction, Action<string?> say, CancellationToken cancel)
    {
        UiThread.Check();
        string normalized = direction.Trim().ToLowerInvariant();
        if (normalized is not ("callers" or "callees" or "supertypes" or "subtypes" or "implementations"))
        {
            throw new ArgumentException($"direction '{direction}' is none of callers, callees, supertypes, subtypes, implementations", nameof(direction));
        }
        string language = Language(path) ?? throw new InvalidOperationException($"{Path.GetFileName(path)} is neither Java nor Kotlin: no language server reads it");
        string langLabel = language == "kotlin" ? "Kotlin" : "Java";
        if (normalized == "implementations")
        {
            IReadOnlyList<JvmLocation> impls = await AskServerForAgentAsync(path, client =>
            {
                if (!client.HasImplementation)
                {
                    throw new InvalidOperationException($"The {langLabel} language server does not offer implementations");
                }
                return client.ImplementationAsync(path, at.Line, at.Column, cancel);
            }, say, cancel);
            IReadOnlyList<(string Path, TextPosition At)> resolved = await ResolveJvmLocationsForAgentAsync(impls, say, cancel);
            return [.. resolved.Select(r => new AgentHierarchyNode(Path.GetFileNameWithoutExtension(r.Path), "implementation", null, r.Path, r.At))];
        }

        if (normalized is "supertypes" or "subtypes")
        {
            IReadOnlyList<JvmHierarchyItem> items = await AskServerForAgentAsync(path, async client =>
            {
                if (!client.HasTypeHierarchy)
                {
                    throw new InvalidOperationException($"The {langLabel} language server does not offer type hierarchy");
                }
                IReadOnlyList<JvmHierarchyItem> roots = await client.PrepareTypeHierarchyAsync(path, at.Line, at.Column, cancel);
                if (roots.Count == 0)
                {
                    return [];
                }
                List<JvmHierarchyItem> related = [];
                foreach (JvmHierarchyItem root in roots)
                {
                    IReadOnlyList<JvmHierarchyItem> found = normalized == "supertypes"
                        ? await client.SupertypesAsync(root, cancel)
                        : await client.SubtypesAsync(root, cancel);
                    related.AddRange(found);
                }
                return (IReadOnlyList<JvmHierarchyItem>)related;
            }, say, cancel);
            return await ResolveHierarchyItemsForAgentAsync(items, say, cancel);
        }

        // callers / callees
        bool incoming = normalized == "callers";
        IReadOnlyList<JvmCallItem> calls = await AskServerForAgentAsync(path, async client =>
        {
            if (!client.HasCallHierarchy)
            {
                throw new InvalidOperationException($"The {langLabel} language server does not offer call hierarchy");
            }
            IReadOnlyList<JvmHierarchyItem> roots = await client.PrepareCallHierarchyAsync(path, at.Line, at.Column, cancel);
            if (roots.Count == 0)
            {
                return [];
            }
            List<JvmCallItem> found = [];
            foreach (JvmHierarchyItem root in roots)
            {
                IReadOnlyList<JvmCallItem> edges = incoming
                    ? await client.IncomingCallsAsync(root, cancel)
                    : await client.OutgoingCallsAsync(root, cancel);
                found.AddRange(edges);
            }
            return (IReadOnlyList<JvmCallItem>)found;
        }, say, cancel);

        List<AgentHierarchyNode> nodes = [];
        foreach (JvmCallItem call in calls)
        {
            string? resolvedPath = await ResolveHierarchyPathAsync(call.Item.Uri, call.Item.LocalPath, say, cancel);
            if (resolvedPath is null)
            {
                continue;
            }
            if (incoming && call.Ranges.Count > 0)
            {
                // A caller at each of its calls, in the order they are written, where the server may give them in any.
                foreach ((int line, int col) in call.Ranges.OrderBy(r => r.Line).ThenBy(r => r.Column))
                {
                    nodes.Add(new AgentHierarchyNode(call.Item.Name, call.Item.KindName, call.Item.Detail, resolvedPath, new TextPosition(line, col)));
                }
            }
            else
            {
                nodes.Add(new AgentHierarchyNode(call.Item.Name, call.Item.KindName, call.Item.Detail, resolvedPath, new TextPosition(call.Item.Line, call.Item.Column)));
            }
        }
        IReadOnlyList<AgentHierarchyNode> distinct = [.. nodes.DistinctBy(n => (n.Path, n.At, n.Name))];
        // Callers in the Hierarchy window's one order, by file, line and column, where the server gives its own.
        return incoming ? Shell.ToolWindows.CallerOrder.Of(distinct, n => n.Path, n => n.At.Line, n => n.At.Column) : distinct;
    }

    private async Task<IReadOnlyList<(string Path, TextPosition At)>> ResolveJvmLocationsForAgentAsync(
        IReadOnlyList<JvmLocation> locations, Action<string?> say, CancellationToken cancel)
    {
        List<(string Path, TextPosition At)> resolved = [];
        foreach (JvmLocation loc in locations)
        {
            if (loc.LocalPath is { } local)
            {
                resolved.Add((local, new TextPosition(loc.Line, loc.Column)));
            }
            else if (loc.Uri.StartsWith("jdt://", StringComparison.OrdinalIgnoreCase))
            {
                if (await LanguageSession.MaterializeJdtClassAsync(await AgentServerAsync("java", say, cancel), loc.Uri, cancel) is { } materialized)
                {
                    resolved.Add((materialized, new TextPosition(loc.Line, loc.Column)));
                }
            }
        }
        return [.. resolved.DistinctBy(p => (PathNames.Canonical(p.Path), p.At))];
    }

    private async Task<IReadOnlyList<AgentHierarchyNode>> ResolveHierarchyItemsForAgentAsync(
        IReadOnlyList<JvmHierarchyItem> items, Action<string?> say, CancellationToken cancel)
    {
        List<AgentHierarchyNode> nodes = [];
        foreach (JvmHierarchyItem item in items)
        {
            string? resolvedPath = await ResolveHierarchyPathAsync(item.Uri, item.LocalPath, say, cancel);
            if (resolvedPath is not null)
            {
                nodes.Add(new AgentHierarchyNode(item.Name, item.KindName, item.Detail, resolvedPath, new TextPosition(item.Line, item.Column)));
            }
        }
        return [.. nodes.DistinctBy(n => (n.Path, n.At, n.Name))];
    }

    private async Task<string?> ResolveHierarchyPathAsync(string uri, string? localPath, Action<string?> say, CancellationToken cancel)
    {
        if (localPath is not null)
        {
            return localPath;
        }
        if (uri.StartsWith("jdt://", StringComparison.OrdinalIgnoreCase))
        {
            return await LanguageSession.MaterializeJdtClassAsync(await AgentServerAsync("java", say, cancel), uri, cancel);
        }
        return null;
    }

    /// <summary>Runs a refactoring code action (<c>optimize_imports</c>, <c>extract_method</c>,
    /// <c>extract_variable</c>, <c>extract_constant</c>, <c>inline</c>) through the language server, applying all
    /// edits behind the person's active tab as one Undo step per file and saving every changed file.</summary>
    internal async Task<AgentRefactorOutcome> RefactorForAgentAsync(
        string kind,
        string path,
        int? line,
        int? column,
        int? endLine,
        int? endColumn,
        string? actionChoice,
        bool describe,
        Action<string?> say,
        CancellationToken cancel,
        bool ofSeveral = false)
    {
        UiThread.Check();
        string normalized = NormalizeRefactorKind(kind);
        string[] only = RefactorOnlyKinds(normalized);
        int startLine = normalized == "optimize_imports" ? line ?? 1
            : line ?? throw new ArgumentException($"{normalized} needs the place it works on: path, line and column", nameof(line));
        int startColumn = normalized == "optimize_imports" ? column ?? 1
            : column ?? throw new ArgumentException($"{normalized} needs the place it works on: path, line and column", nameof(column));

        ProjectSession? expectedSession = Session;
        long expectedGeneration = WorkspaceGeneration;
        string expectedRoot = Session?.Root ?? Folder ?? throw new InvalidOperationException(Refusals.NoFolder);
        bool liveServer = true;

        string full = PathNames.Canonical(Path.GetFullPath(path));
        OpenDocument? open = describe
            ? documents.GetValueOrDefault(full)
            : OpenDocumentBehind(full);
        TextSnapshot snapshotBefore;
        if (open is not null)
        {
            if (!describe && open.Text.IsReadOnly)
            {
                throw new InvalidOperationException($"{normalized} was not applied: {open.Name} is read-only");
            }
            snapshotBefore = open.Text.Snapshot;
        }
        else
        {
            FileText disk = FileText.Load(full) ?? throw new InvalidDataException($"Cannot open binary file '{full}'.");
            snapshotBefore = new TextDocument(disk.Text).Snapshot;
        }

        JvmAnswerMark? mark = null;
        void EnsureStillValid(string actionTitle, bool checkOriginalSnapshot = true)
        {
            cancel.ThrowIfCancellationRequested();
            if (mark?.WhyNot is { } gone)
            {
                throw new KotlinAnswerNotCurrentException($"'{actionTitle}' was not applied: {gone}");
            }
            if (WorkspaceGeneration != expectedGeneration || !ReferenceEquals(Session, expectedSession))
            {
                throw new InvalidOperationException($"'{actionTitle}' was not applied: the open folder changed meanwhile");
            }
            if (expectedSession is not null && !expectedSession.IsTrusted)
            {
                throw new InvalidOperationException(Refusals.Untrusted);
            }
            if (checkOriginalSnapshot && open is not null && !ReferenceEquals(open.Text.Snapshot, snapshotBefore))
            {
                throw new InvalidOperationException($"'{actionTitle}' was not applied: {open.Name} changed meanwhile");
            }
        }

        TextRange range = AgentRange(snapshotBefore, full, startLine, startColumn, endLine, endColumn);
        IReadOnlyList<Marker> problems = AgentProblemsInRange(full, snapshotBefore, range);
        JsonElement rawActions;
        JvmLanguageClient? activeClient = null;
        {
            string language = Language(full) ?? throw new InvalidOperationException($"{Path.GetFileName(full)} is neither Java nor Kotlin: no language server reads it");
            activeClient = await AgentServerAsync(language, say, cancel);
            rawActions = await AskServerForAgentAsync(full, async client =>
            {
                activeClient = client;
                mark = await client.MarkAsync(isNewest: true, cancel);
                return await JvmLanguageSession.CodeActionsAsync(client, full,
                    snapshotBefore.GetPosition(range.Start).Line, snapshotBefore.GetPosition(range.Start).Column,
                    snapshotBefore.GetPosition(range.End).Line, snapshotBefore.GetPosition(range.End).Column,
                    ServerDiagnostics(full, snapshotBefore, problems), only, cancel);
            }, say, cancel);
        }

        EnsureStillValid(normalized, checkOriginalSnapshot: !describe);

        List<RefactorCandidate> candidates = ParseRefactorCandidates(rawActions, normalized);
        IReadOnlyList<string> available = [.. candidates.Select(c => c.Shown)];
        if (describe)
        {
            string summary = available.Count == 0
                ? $"No {normalized} refactoring is offered at {Path.GetFileName(full)}:{startLine}:{startColumn}"
                : $"Offered {normalized} refactorings: {string.Join("; ", available)}";
            return new AgentRefactorOutcome(normalized, null, [], available, summary);
        }

        if (candidates.Count == 0)
        {
            throw new InvalidOperationException($"No {normalized} refactoring is offered at {Path.GetFileName(full)}:{startLine}:{startColumn}");
        }

        RefactorCandidate chosen = actionChoice is { Length: > 0 } wanted
            ? candidates.FirstOrDefault(c => c.Title.Equals(wanted, StringComparison.OrdinalIgnoreCase)
                || c.Shown.Equals(wanted, StringComparison.OrdinalIgnoreCase))
              ?? throw new InvalidOperationException($"No {normalized} action '{wanted}' here; offered: {string.Join("; ", available)}")
            : candidates[0];

        EnsureStillValid(chosen.Title);

        JsonElement? workspaceEdit = chosen.Edit;
        (string Command, JsonElement? Arguments)? command = chosen.Command;

        if (workspaceEdit is null && command is null && chosen.Unresolved is { } unresolved)
        {
            JsonElement resolved = await ResolveQuickFixAsync(full, unresolved, mark, cancel);
            EnsureStillValid(chosen.Title);
            workspaceEdit = ExtractWorkspaceEdit(resolved);
            command = ExtractServerCommand(resolved);
        }

        if (workspaceEdit is null && command is null)
        {
            throw new InvalidOperationException($"'{chosen.Title}' cannot be applied automatically: its language server did not supply an edit");
        }

        List<AgentRefactorFile> changedAll = [];
        if (workspaceEdit is { } directEdit)
        {
            changedAll.AddRange(ApplyAgentWorkspaceEdit(directEdit, chosen.Title, expectedRoot, verifySentSnapshots: liveServer, ofSeveral));
        }

        if (command is { } serverCommand)
        {
            Func<string, JsonElement?, Func<JsonElement, Task<bool>>, CancellationToken, Task<JsonElement>>? runner =
                activeClient is not null
                    ? (name, given, apply, stop) => activeClient.ExecuteCommandAsync(name, given, apply, stop, mark)
                    : null;
            if (runner is null)
            {
                if (workspaceEdit is null)
                {
                    throw new InvalidOperationException($"'{chosen.Title}' requires language server command '{serverCommand.Command}', which is not running");
                }
            }
            else
            {
                string? editError = null;
                JsonElement commandResult = await runner(serverCommand.Command, serverCommand.Arguments, async incomingEdit =>
                {
                    bool ok = false;
                    await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
                    {
                        try
                        {
                            EnsureStillValid(chosen.Title, checkOriginalSnapshot: false);
                            IReadOnlyList<AgentRefactorFile> applied = ApplyAgentWorkspaceEdit(incomingEdit, chosen.Title, expectedRoot, verifySentSnapshots: liveServer, ofSeveral);
                            changedAll.AddRange(applied);
                            ok = true;
                        }
                        catch (Exception error)
                        {
                            editError = error.Message;
                            ok = false;
                        }
                    });
                    return ok;
                }, cancel);
                if (editError is not null)
                {
                    throw new InvalidOperationException(editError);
                }
                EnsureStillValid(chosen.Title, checkOriginalSnapshot: false);
                if (LooksLikeWorkspaceEdit(commandResult))
                {
                    changedAll.AddRange(ApplyAgentWorkspaceEdit(commandResult, chosen.Title, expectedRoot, verifySentSnapshots: liveServer, ofSeveral));
                }
            }
        }

        IReadOnlyList<AgentRefactorFile> merged = MergeRefactorFiles(changedAll);
        string msg = merged.Count == 0
            ? $"'{chosen.Title}' made no changes"
            : $"Applied '{chosen.Title}' to {Plural.Of(merged.Count, "file")}";
        return new AgentRefactorOutcome(normalized, chosen.Title, merged, available, msg);
    }

    private static bool LooksLikeWorkspaceEdit(JsonElement element) =>
        element.ValueKind == JsonValueKind.Object
        && ((element.TryGetProperty("changes", out JsonElement c) && c.ValueKind == JsonValueKind.Object)
            || (element.TryGetProperty("documentChanges", out JsonElement dc) && dc.ValueKind == JsonValueKind.Array));

    private static IReadOnlyList<AgentRefactorFile> MergeRefactorFiles(IReadOnlyList<AgentRefactorFile> items) =>
        [.. items.GroupBy(f => f.Path, PathNames.Comparer)
            .Select(g => new AgentRefactorFile(g.Key, "changed", [.. g.SelectMany(f => f.Lines).Distinct().Order()]))];

    /// <summary>Validates and applies an LSP <c>WorkspaceEdit</c> for an agent, ensuring every target file is inside
    /// <see cref="Mcp.AgentReach.Changes"/>, matches the snapshot the server saw (for live servers), and is writable on
    /// disk before modifying or saving any file; applies each file as one Undo step behind the person's tab.</summary>
    private IReadOnlyList<AgentRefactorFile> ApplyAgentWorkspaceEdit(JsonElement workspaceEdit, string label, string expectedRoot, bool verifySentSnapshots, bool ofSeveral)
    {
        UiThread.Check();
        Dictionary<string, JsonElement> files = JvmSemanticEdits.Documents(workspaceEdit, expectedRoot,
            p => sentSources.TryGetValue(p, out (int Version, TextSnapshot Text) v) ? v.Version : null);
        // Edits all over the project are of what the whole of it says, as a rename is.
        if ((ofSeveral || files.Count > 1) && Session?.WhyNotWhole() is { } older)
        {
            throw new InvalidOperationException(ofSeveral ? $"'{label}' was not applied. {older}" : $"'{label}' was not applied, as it changes {files.Count} files. {older}");
        }
        List<(OpenDocument Document, TextEdit[] Edits, int[] Lines)> planned = [];
        foreach ((string target, JsonElement editsElement) in files)
        {
            string canonical = PathNames.Canonical(target);
            if (!Mcp.AgentReach.Changes(canonical, expectedRoot))
            {
                throw new InvalidOperationException($"'{label}' was not applied: {canonical} is outside {expectedRoot}");
            }
            if (File.Exists(canonical) && (File.GetAttributes(canonical) & FileAttributes.ReadOnly) != 0)
            {
                throw new InvalidOperationException($"'{label}' was not applied: {Path.GetFileName(canonical)} is read-only");
            }
            OpenDocument doc = OpenDocumentBehind(canonical);
            if (AgentSaveRefusal(doc) is { } refusal)
            {
                throw new InvalidOperationException($"'{label}' was not applied: {doc.Name} ({refusal})");
            }
            if (doc.LookAtDisk() is { IsOutside: true } disk)
            {
                throw new InvalidOperationException($"'{label}' was not applied: {Shell.Workspace.DiskLook.Said([(doc.Name, disk.State)])}");
            }
            if (verifySentSnapshots && sentSources.TryGetValue(canonical, out (int Version, TextSnapshot Text) sent)
                && !ReferenceEquals(doc.Text.Snapshot, sent.Text))
            {
                throw new InvalidOperationException($"'{label}' was not applied: {doc.Name} changed since the language server last saw it");
            }
            TextSnapshot source = doc.Text.Snapshot;
            TextEdit[] edits = [.. editsElement.EnumerateArray()
                .Select(e => JvmSemanticEdits.Edit(source, e.GetProperty("range"), e.GetProperty("newText").GetString()!))
                .Select((e, i) => (e, i))
                .OrderBy(x => x.e.Start).ThenBy(x => x.i)
                .Select(x => x.e)];
            for (int i = 1; i < edits.Length; i++)
            {
                if (edits[i].Start < edits[i - 1].Start + edits[i - 1].Length)
                {
                    throw new InvalidOperationException($"'{label}' was not applied: overlapping edits in {doc.Name}");
                }
            }
            if (edits.Length > 0)
            {
                int[] lines = [.. edits.Select(e => source.GetPosition(e.Start).Line + 1).Distinct().Order()];
                planned.Add((doc, edits, lines));
            }
        }
        List<AgentRefactorFile> changed = [];
        using Shell.Editors.CommandHistory.Recording recording = Commands.Record(label);
        foreach ((OpenDocument doc, TextEdit[] edits, int[] lines) in planned)
        {
            recording.Watch(doc, saved: true);
            ApplyEditsAsOneUndo(doc, edits);
            recording.AfterApplying(doc);
            (string? refused, _) = SaveDocumentForAgent(doc);
            if (refused is not null)
            {
                throw new InvalidOperationException($"Applied '{label}' to {doc.Name}, but could not save it: {refused}");
            }
            changed.Add(new AgentRefactorFile(doc.Path, "changed", lines));
        }
        return changed;
    }

    internal static string NormalizeRefactorKind(string kind) =>
        kind.Trim().ToLowerInvariant().Replace(' ', '_').Replace('-', '_') switch
        {
            "organize_imports" or "optimize_imports" => "optimize_imports",
            "extract_method" or "extract_function" => "extract_method",
            "extract_variable" => "extract_variable",
            "extract_constant" => "extract_constant",
            "extract_field" => "extract_field",
            "introduce_parameter" => "introduce_parameter",
            "inline" => "inline",
            _ => throw new ArgumentException($"No refactoring '{kind}'; supported kinds are optimize_imports, extract_method, extract_variable, extract_constant, extract_field, introduce_parameter, inline", nameof(kind)),
        };

    private static string[] RefactorOnlyKinds(string normalized) => normalized switch
    {
        "optimize_imports" => ["source.organizeImports"],
        "extract_method" => ["refactor.extract.function", "refactor.extract"],
        "extract_variable" => ["refactor.extract.variable", "refactor.extract"],
        "extract_constant" => ["refactor.extract.constant", "refactor.extract"],
        "extract_field" => ["refactor.extract.field", "refactor.extract"],
        "introduce_parameter" => ["refactor.introduce.parameter", "refactor.extract.parameter", "refactor.extract"],
        "inline" => ["refactor.inline"],
        _ => ["refactor"],
    };

    private sealed record RefactorCandidate(
        string Title,
        string? Kind,
        bool Preferred,
        JsonElement? Edit,
        JsonElement? Unresolved,
        (string Command, JsonElement? Arguments)? Command)
    {
        /// <summary>What the server's answer that it came in is of; null where that is not known.</summary>
        public JvmAnswerMark? Mark { get; init; }

        public string Shown => Kind is { Length: > 0 } k ? $"{Title} [{k}]" : Title;
    }

    private static List<RefactorCandidate> ParseRefactorCandidates(JsonElement answer, string normalized, JvmAnswerMark? mark = null)
    {
        if (answer.ValueKind != JsonValueKind.Array)
        {
            return [];
        }
        List<RefactorCandidate> candidates = [];
        foreach (JsonElement item in answer.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object
                || !item.TryGetProperty("title", out JsonElement titleProp)
                || titleProp.GetString() is not { Length: > 0 } title
                || title == "Ignore compiler problem(s)"
                || (item.TryGetProperty("disabled", out JsonElement disabled) && disabled.ValueKind == JsonValueKind.Object))
            {
                continue;
            }
            string? kind = item.TryGetProperty("kind", out JsonElement k) && k.ValueKind == JsonValueKind.String ? k.GetString() : null;
            if (!MatchesRefactorKind(normalized, kind, title))
            {
                continue;
            }
            bool preferred = item.TryGetProperty("isPreferred", out JsonElement p) && p.ValueKind == JsonValueKind.True;
            JsonElement? edit = ExtractWorkspaceEdit(item);
            (string Command, JsonElement? Arguments)? cmd = ExtractServerCommand(item);
            JsonElement? unresolved = edit is null && cmd is null && item.TryGetProperty("data", out JsonElement data)
                && data.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined)
                ? item.Clone()
                : null;
            if (edit is null && cmd is null && unresolved is null)
            {
                continue;
            }
            candidates.Add(new RefactorCandidate(title, kind, preferred, edit, unresolved, cmd) { Mark = mark });
        }
        return [.. candidates.OrderByDescending(c => c.Preferred).ThenBy(c => c.Title, StringComparer.Ordinal)];
    }

    private static bool MatchesRefactorKind(string normalized, string? kind, string title) => normalized switch
    {
        "optimize_imports" =>
            (kind is not null && kind.StartsWith("source.organizeImports", StringComparison.OrdinalIgnoreCase))
            || title.Contains("organize import", StringComparison.OrdinalIgnoreCase)
            || title.Contains("optimize import", StringComparison.OrdinalIgnoreCase),
        "extract_method" =>
            (kind is not null && kind.StartsWith("refactor.extract.function", StringComparison.OrdinalIgnoreCase))
            || title.Contains("extract to method", StringComparison.OrdinalIgnoreCase)
            || title.Contains("extract method", StringComparison.OrdinalIgnoreCase)
            || title.Contains("extract function", StringComparison.OrdinalIgnoreCase),
        "extract_variable" =>
            (kind is not null && kind.StartsWith("refactor.extract.variable", StringComparison.OrdinalIgnoreCase))
            || title.Contains("extract to local variable", StringComparison.OrdinalIgnoreCase)
            || title.Contains("extract variable", StringComparison.OrdinalIgnoreCase)
            || title.Contains("introduce local variable", StringComparison.OrdinalIgnoreCase),
        "extract_constant" =>
            (kind is not null && kind.StartsWith("refactor.extract.constant", StringComparison.OrdinalIgnoreCase))
            || title.Contains("extract to constant", StringComparison.OrdinalIgnoreCase)
            || title.Contains("extract constant", StringComparison.OrdinalIgnoreCase)
            || title.Contains("introduce constant", StringComparison.OrdinalIgnoreCase),
        "extract_field" =>
            (kind is not null && kind.StartsWith("refactor.extract.field", StringComparison.OrdinalIgnoreCase))
            || title.Contains("extract to field", StringComparison.OrdinalIgnoreCase)
            || title.Contains("extract field", StringComparison.OrdinalIgnoreCase)
            || title.Contains("introduce field", StringComparison.OrdinalIgnoreCase),
        "introduce_parameter" =>
            (kind is not null && (kind.StartsWith("refactor.introduce.parameter", StringComparison.OrdinalIgnoreCase)
                || kind.StartsWith("refactor.extract.parameter", StringComparison.OrdinalIgnoreCase)))
            || title.Contains("introduce parameter", StringComparison.OrdinalIgnoreCase)
            || title.Contains("extract parameter", StringComparison.OrdinalIgnoreCase),
        "inline" =>
            (kind is not null && kind.StartsWith("refactor.inline", StringComparison.OrdinalIgnoreCase))
            || title.StartsWith("inline ", StringComparison.OrdinalIgnoreCase),
        "refactor_this" =>
            kind is not null && kind.StartsWith("refactor", StringComparison.OrdinalIgnoreCase),
        _ => false,
    };

    private static JsonElement? ExtractWorkspaceEdit(JsonElement item)
    {
        if (item.TryGetProperty("edit", out JsonElement edit) && edit.ValueKind == JsonValueKind.Object)
        {
            return edit.Clone();
        }
        JsonElement command = item.TryGetProperty("command", out JsonElement c) ? c : default;
        if (command.ValueKind == JsonValueKind.String)
        {
            command = item;
        }
        if (command.ValueKind == JsonValueKind.Object && command.TryGetProperty("command", out JsonElement name)
            && name.ValueKind == JsonValueKind.String && name.GetString() == "java.apply.workspaceEdit"
            && command.TryGetProperty("arguments", out JsonElement arguments) && arguments.ValueKind == JsonValueKind.Array
            && arguments.GetArrayLength() > 0 && arguments[0].ValueKind == JsonValueKind.Object)
        {
            return arguments[0].Clone();
        }
        return null;
    }

    private static (string Command, JsonElement? Arguments)? ExtractServerCommand(JsonElement item)
    {
        JsonElement command = item.TryGetProperty("command", out JsonElement c) ? c : default;
        if (command.ValueKind == JsonValueKind.String)
        {
            command = item;
        }
        if (command.ValueKind != JsonValueKind.Object
            || !command.TryGetProperty("command", out JsonElement name)
            || name.ValueKind != JsonValueKind.String
            || name.GetString() is not { Length: > 0 } commandName
            || commandName == "java.apply.workspaceEdit")
        {
            return null;
        }
        JsonElement? args = command.TryGetProperty("arguments", out JsonElement a) && a.ValueKind == JsonValueKind.Array
            ? a.Clone()
            : null;
        return (commandName, args);
    }
}
