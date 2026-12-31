using System.ComponentModel;
using System.Globalization;
using System.Text;
using System.Text.Json;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Passenger.Core;
using Passenger.Text;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Navigation;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App.Mcp;

/// <summary>The code tools: what the Java and Kotlin language servers know of the folder's code, asked through the window's
/// own clients once the import and the server are ready (<see cref="ServerLimit"/>).</summary>
public sealed partial class WayfarerTools
{
    [McpServerTool(Name = McpTools.Outline, Title = "A file's structure", ReadOnly = true), Description(
        "A Java or Kotlin file's structure, indented, each part with its line: its classes, interfaces, objects and enums, and " +
        "their members (functions, constructors, properties and fields), as its language server outlines it.")]
    public Task<string> Outline(string path, int? from = null, CancellationToken cancel = default) => OnUi(cancel, async () =>
    {
        string file = CodeFile(path);
        IReadOnlyList<SymbolRow> rows = await WithServerAsync((say, within) => window.OutlineForAgentAsync(file, say, within), cancel);
        List<string> lines = [.. rows.Where(r => r.Position.Line + 1 >= (from ?? 1))
            .Select(r => $"{new string(' ', 2 * r.Depth)}{r.Position.Line + 1}: {KindOf(r.Kind)} {r.Name}{(string.IsNullOrEmpty(r.Detail) ? string.Empty : $" {r.Detail}")}")];
        if (lines.Count == 0)
        {
            return from is null ? $"{Relative(file)} declares nothing its language server outlines" : $"{Relative(file)} declares nothing from line {from}";
        }
        int kept = AgentAnswers.LinesWithin(lines, AgentAnswers.MostCharacters - WordsRoom);
        string shown = string.Join('\n', lines.Take(kept));
        return kept < lines.Count && int.TryParse(lines[kept].TrimStart().Split(':')[0], out int next)
            ? $"{shown}\n{AgentAnswers.More(lines.Count - kept, "part", $"from {next} reads on")}"
            : shown;
    });

    [McpServerTool(Name = McpTools.FindSymbol, Title = "Go to symbol", ReadOnly = true), Description(
        "The folder's own Java and Kotlin classes and members whose names match query, as Go to Symbol finds them through the " +
        "language servers, the name itself first, then names starting with it, types before members. Other files' names are " +
        "in their outline. within narrows to a folder or file.")]
    public Task<CallToolResult> FindSymbol(
        string query,
        [Description("class, interface, enum, object, method, function, constructor, property, field...")] string? kind = null,
        int limit = 50,
        [Description("Only the symbols named query exactly")] bool exact = false,
        string? within = null,
        CancellationToken cancel = default) => OnUi(cancel, async () =>
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            throw new ArgumentException("query names what to find");
        }
        if (limit < 1)
        {
            throw new ArgumentException($"limit {limit} finds nothing: give 1 or more");
        }
        string? inside = Narrowed(within);
        List<SymbolFound> found = await SymbolsNamedAsync(query, kind, exact, inside, cancel);
        (IReadOnlyList<SymbolFound> kept, string? more) = AgentAnswers.Listed(found, limit, "symbol", "kind, within or a longer query narrows them, a larger limit lists them");
        (kept, string? cut) = AgentAnswers.Within(kept, Size, AgentAnswers.MostCharacters - WordsRoom, "symbol", "kind, within or a longer query narrows them");
        string answer = System.Text.Json.JsonSerializer.Serialize(kept, McpHost.AnswerJson);
        List<ContentBlock> content = [new TextContentBlock { Text = answer }];
        if ((more ?? cut) is { } left)
        {
            content.Add(new TextContentBlock { Text = left });
        }
        else if (kept.Count == 0)
        {
            content = [new TextContentBlock { Text = $"No symbol of the folder's code is named {(exact ? string.Empty : "like ")}{query}{(kind is null ? string.Empty : $" ({kind})")}{(inside is null ? string.Empty : $" in {Relative(inside)}")}" }];
        }
        return new CallToolResult { Content = content };
    });

    /// <summary>The symbols the language servers find by <paramref name="query"/>, of the folder's own code, or of
    /// what lies in <paramref name="inside"/> (a full path) where one is given, best first.</summary>
    private async Task<List<SymbolFound>> SymbolsNamedAsync(string query, string? kind, bool exact, string? inside, CancellationToken cancel)
    {
        IReadOnlyList<SymbolRow> rows = await WithServerAsync((say, withinLimit) => window.SymbolsForAgentAsync(query, say, withinLimit), cancel);
        string? folder = window.Folder;
        return [.. rows
            .Where(r => folder is not null && PathNames.IsUnder(r.Path, folder) && (inside is null || PathNames.Within(PathNames.Canonical(r.Path), inside)))
            .Where(r => kind is null || KindOf(r.Kind).Equals(kind, StringComparison.OrdinalIgnoreCase)
                || (kind.Equals("method", StringComparison.OrdinalIgnoreCase) && r.Kind is SymbolKind.Function)
                || (kind.Equals("function", StringComparison.OrdinalIgnoreCase) && r.Kind is SymbolKind.Method))
            .Where(r => !exact || r.Name == query || BareName(r.Name) == query)
            .DistinctBy(r => (r.Path, r.Position, r.Name))
            .OrderBy(r => NameMatch(BareName(r.Name), query))
            .ThenBy(r => r.IsType ? 0 : 1)
            .ThenBy(r => r.Name, StringComparer.Ordinal)
            .Select(r => new SymbolFound(r.Name, KindOf(r.Kind), r.Where, Relative(r.Path), r.Position.Line + 1, r.Position.Column + 1))];
    }

    /// <summary>A method's name without the parameters a server writes after it (message(String) as message).</summary>
    private static string BareName(string name) => name.IndexOf('(') is int open and > 0 ? name[..open] : name;

    /// <summary>How well a name matches a query: itself, then starting with it, then the rest.</summary>
    private static int NameMatch(string name, string query) =>
        name.Equals(query, StringComparison.Ordinal) ? 0
        : name.Equals(query, StringComparison.OrdinalIgnoreCase) ? 1
        : name.StartsWith(query, StringComparison.OrdinalIgnoreCase) ? 2
        : 3;

    [McpServerTool(Name = McpTools.SymbolInfo, Title = "What a symbol is", ReadOnly = true), Description(
        "What the symbol at a position is, as the hover card says: its declaration and documentation; by symbol, the hover card " +
        "of each declaration the name names, of those in within (a folder or file) where given; in a .gitignore what a line ignores or keeps in the working tree, as git answers, " +
        "in a .gitattributes what an attribute or value does, and in an .editorconfig what a key does and the values it takes, " +
        "or what files a section's glob matches.")]
    public Task<string> SymbolInfo(string? path = null, int? line = null, int? column = null, string? symbol = null, string? within = null, CancellationToken cancel = default) => OnUi(cancel, async () =>
    {
        if (path is not null && symbol is null && ConfigFile(path) is { } config)
        {
            TextPosition place = await PlaceInAsync(config, line, column, cancel);
            return await window.ConfigHoverForAgentAsync(config, place, cancel) is { Length: > 0 } read
                ? AgentAnswers.Cut(read, AgentAnswers.MostCharacters - WordsRoom)
                : $"Nothing is said of line {line}, column {column} of {Relative(config)}";
        }
        List<string> said = [];
        foreach ((string file, TextPosition at) in await AskedAtAsync(path, line, column, symbol, cancel, Narrowed(within)))
        {
            string card = await WithServerAsync((say, withinLimit) => window.HoverForAgentAsync(file, at, say, withinLimit), cancel);
            if (card.Length > 0)
            {
                said.Add(symbol is null ? card : $"{Relative(file)}:{at.Line + 1}:{at.Column + 1}\n{card}");
            }
        }
        return said.Count > 0 ? AgentAnswers.Cut(string.Join("\n\n", said), AgentAnswers.MostCharacters - WordsRoom)
            : $"Its language server says nothing of {(symbol ?? $"line {line}, column {column}")}";
    });

    [McpServerTool(Name = McpTools.Definition, Title = "Go to definition", ReadOnly = true), Description(
        "Where the symbol at a position is declared, as Go to Declaration goes: in the folder's code (a Java call of a Kotlin " +
        "function or class goes to its Kotlin declaration), or a JDK or library class's source as the Java language server " +
        "gives it, written to a file to read. A place outside what an agent reads is given without its line's text. within, a folder or file, narrows what symbol names.")]
    public Task<CallToolResult> Definition(string? path = null, int? line = null, int? column = null, string? symbol = null, string? within = null, CancellationToken cancel = default) => OnUi(cancel, async () =>
    {
        string? inside = Narrowed(within);
        if (symbol is not null && path is null)
        {
            return Held([.. (await AskedAtAsync(null, null, null, symbol, cancel, inside)).Select(p => PlaceOf(p.Path, p.At, null))], "declaration", "symbol with its type (Type.member) narrows them");
        }
        (string file, TextPosition at) = (await AskedAtAsync(path, line, column, symbol, cancel))[0];
        IReadOnlyList<(string Path, TextPosition At)> found = await WithServerAsync((say, withinLimit) => window.DeclarationsForAgentAsync(file, at, say, withinLimit), cancel);
        List<Place> places = [];
        foreach ((string named, TextPosition where) in found)
        {
            // Read only where the agent may read: a server's answer may name any file on the disk.
            string declared = PathNames.Canonical(named);
            string[]? lines = null;
            if (AgentReach.Reads(declared, window.Folder))
            {
                try
                {
                    lines = await LinesOfAsync(declared, cancel);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
                {
                    // Gone or binary since the server named it: its place is still its place, without its text.
                }
            }
            places.Add(PlaceOf(declared, where, lines));
        }
        return places.Count > 0 ? Held(places, "declaration", "symbol_info at the position says which it is")
            : throw new InvalidOperationException($"Its language server finds no declaration at {Relative(file)}:{at.Line + 1}:{at.Column + 1}");
    });

    private Place PlaceOf(string path, TextPosition at, string[]? lines) =>
        new(Relative(path), at.Line + 1, at.Column + 1, lines is not null && at.Line < lines.Length ? AgentAnswers.Line(lines[at.Line], at.Column + 1) : string.Empty);

    /// <summary>The places a tool asks about: a file's line and column, or each declaration a symbol's name names, of those in
    /// <paramref name="inside"/> (a full path) where one is given.</summary>
    private async Task<IReadOnlyList<(string Path, TextPosition At)>> AskedAtAsync(string? path, int? line, int? column, string? symbol, CancellationToken cancel, string? inside = null)
    {
        if (path is null)
        {
            if (symbol is null)
            {
                throw new ArgumentException("Give path, line and column, or symbol");
            }
            string name = symbol.Contains('.') ? symbol[(symbol.LastIndexOf('.') + 1)..] : symbol;
            string? container = symbol.Contains('.') ? symbol[..symbol.LastIndexOf('.')] : null;
            List<SymbolFound> named = [.. (await SymbolsNamedAsync(name, null, exact: true, inside, cancel))
                .Where(s => container is null || s.Container is { } c && (c == container || c.EndsWith("." + container, StringComparison.Ordinal)))];
            return named.Count > 0 ? [.. named.Select(s => (Named(s.Path), new TextPosition(s.Line - 1, s.Column - 1)))]
                : throw new InvalidOperationException($"No symbol of the folder's code {(inside is null ? string.Empty : $"in {Relative(inside)} ")}is named {symbol}: find_symbol finds it by part of its name");
        }
        string file = CodeFile(path);
        return [(file, await PlaceInAsync(file, line, column, cancel))];
    }

    /// <summary>The place a line and column (from 1) name in a file, refused outside it.</summary>
    private async Task<TextPosition> PlaceInAsync(string file, int? line, int? column, CancellationToken cancel)
    {
        if (line is not int l || column is not int c)
        {
            throw new ArgumentException("Give line and column with path");
        }
        string[] lines = await LinesOfAsync(file, cancel);
        int at = LineIn(lines, file, l);
        return c < 1 || c > lines[at].Length + 1
            ? throw new ArgumentException($"Column {c} is outside line {l}, whose columns are 1 to {lines[at].Length + 1}")
            : new TextPosition(at, c - 1);
    }

    /// <summary>What an agent's code tools do in a .gitignore, a .gitattributes or an .editorconfig, which no language server
    /// reads.</summary>
    private const string ConfigHas = "symbol_info says what a .gitignore's line ignores or keeps in the working tree, as git answers, "
        + "what a .gitattributes' attribute or value does, or what an .editorconfig's key does and what files its section's glob matches";

    /// <summary>The .gitignore or .gitattributes an agent names (<see cref="EditorWindow.IsConfigFile"/>), else null.</summary>
    private string? ConfigFile(string path)
    {
        string file = Resolve(Named(path));
        return window.IsConfigFile(file) ? file : null;
    }

    /// <summary>A Java or Kotlin file an agent names, refused where it is neither; a .gitignore's or .gitattributes'
    /// refusal says what the tools do there instead.</summary>
    private string CodeFile(string path)
    {
        string file = Resolve(Named(path));
        return EditorWindow.AgentLanguageOf(file) is not null ? file
            : window.IsConfigFile(file) ? throw new InvalidOperationException($"{Relative(file)} has no language server, and so none of this tool's answers: {ConfigHas}")
            : throw new InvalidOperationException($"{Relative(file)} is not a Java or Kotlin file, which the language servers read");
    }

    [McpServerTool(Name = McpTools.Diagnostics, Title = "Errors and warnings", ReadOnly = true), Description(
        "A Java or Kotlin file's errors, warnings and notes as its language server last reported them, once it has read the " +
        "file: the Problems window's own, which a server publishes on its own time, so a change made a moment before may not be " +
        "in them yet (ask again), by place as the editor marks them. With no path, or a folder's, what the Problems window lists " +
        "(within it), errors first, by file and place, at most 200 in all. severity (error, warning, info, hint) narrows either.")]
    public Task<object> Diagnostics(string? path = null, string? severity = null, CancellationToken cancel = default) => OnUi<object>(cancel, async () =>
    {
        int? most = severity is null ? null : Rank(severity) ?? throw new ArgumentException($"severity {severity} is none of error, warning, info, hint");
        string? within = path is null ? null : Resolve(Named(path));
        if (within is not null && File.Exists(within))
        {
            string file = CodeFile(within);
            await WithServerAsync(async (say, at) =>
            {
                await window.WaitForDiagnosticsForAgentAsync(file, say, at);
                return true;
            }, cancel);
        }
        else
        {
            await OpenedAsync(cancel);
            if (window.Session is null)
            {
                throw new InvalidOperationException($"{Refusals.NoFolder}: open opens one");
            }
            if (window.AnswersForWorktree)
            {
                await WithServerAsync(async (say, at) =>
                {
                    await window.LookAtProblemsForAgentAsync(say, at);
                    return true;
                }, cancel);
            }
        }
        bool oneFile = within is not null && File.Exists(within), isAnyOld = false;
        bool IsOld(string file)
        {
            bool isOld = window.AreDiagnosticsOld(file);
            isAnyOld |= isOld;
            return isOld;
        }
        IEnumerable<JvmDiagnostic> source = oneFile
            ? window.AgentDiagnosticsFor(within!)
            : window.AgentProblems.Where(p => (within is null || PathNames.Within(p.Key, within)) && !IsOld(p.Key)).SelectMany(p => p.Value);
        // A file's by place, as the editor marks them; the Problems window's severest first, then by file and place.
        List<Finding> found = [.. source
            .Where(d => most is null || (int)d.Severity <= most)
            .OrderBy(d => oneFile ? 0 : (int)d.Severity).ThenBy(d => d.Path, PathNames.Comparer).ThenBy(d => d.StartLine).ThenBy(d => d.StartColumn)
            .ThenBy(d => (int)d.Severity)
            .Select(d => new Finding(SeverityOf(d.Severity), d.Code, d.Message, Relative(d.Path), d.StartLine + 1, d.StartColumn + 1))];
        (IReadOnlyList<Finding> kept, string? more) = AgentAnswers.Listed(found, AgentAnswers.MostFindings, "problem", "path or severity narrows them");
        (kept, string? cut) = AgentAnswers.Within(kept, Size, AgentAnswers.MostCharacters - WordsRoom, "problem", "path or severity narrows them");
        // The folder's problems where the Kotlin server has none to say, or an older model's: not that its files have none.
        string? unread = oneFile ? null : window.WhyKotlinProblemsAreLeftOut is { } why ? $"{why} Problems of Kotlin files are not in this list."
            : isAnyOld ? "The project was read again since. Problems of Kotlin files that were not looked at since are not in this list." : null;
        return (unread is null ? more ?? cut : $"{unread} {more ?? cut}".TrimEnd()) is { } left ? new { Findings = kept, More = left } : kept;
    });

    private static int? Rank(string severity) => severity.ToLowerInvariant() switch
    {
        "error" => 1,
        "warning" => 2,
        "info" or "information" => 3,
        "hint" => 4,
        _ => null,
    };

    private static string SeverityOf(JvmDiagnosticSeverity severity) => severity switch
    {
        JvmDiagnosticSeverity.Error => "error",
        JvmDiagnosticSeverity.Warning => "warning",
        JvmDiagnosticSeverity.Information => "info",
        _ => "hint",
    };

    [McpServerTool(Name = McpTools.Rename, Title = "Rename a symbol", Destructive = true), Description(
        "Renames the Java or Kotlin symbol at a position (or named by symbol) everywhere it is used, across Java and Kotlin " +
        "where both are present, as one Undo step per file, opening tabs behind the person's without moving their caret, and " +
        "saves the changed files.")]
    public Task<string> Rename(string newName, string? path = null, int? line = null, int? column = null, string? symbol = null,
        bool renameFiles = true, bool force = false,
        CancellationToken cancel = default) => OnUi(cancel, async () =>
    {
        if (string.IsNullOrWhiteSpace(newName))
        {
            throw new ArgumentException("newName names what to rename the symbol to");
        }
        if (force)
        {
            throw new ArgumentException("force is not supported for Java and Kotlin rename");
        }
        (string file, TextPosition at) = (await AskedAtAsync(path, line, column, symbol, cancel))[0];
        ResolveChange(file);
        (IReadOnlyList<string> changed, string? note) = await WithServerAsync((say, within) => window.RenameForAgentAsync(file, at, newName, say, within), cancel);
        if (changed.Count == 0)
        {
            return "Nothing changed";
        }
        string listed = AgentAnswers.Named([.. changed.Select(Relative)], "file", "diagnostics or vcs_status lists the rest");
        string summary = $"Renamed in {Plural.Of(changed.Count, "file")}: {listed}";
        return note is null ? summary : $"{summary}; note: {note}";
    });

    [McpServerTool(Name = McpTools.Format, Title = "Reformat a file", Destructive = true), Description(
        "Reformats a Java or Kotlin file as Reformat Code does (using .editorconfig and Wayfarer's default profile), as one " +
        "Undo step, opening its tab behind the person's without moving their caret, and saves it.")]
    public Task<string> Format(string path, CancellationToken cancel = default) => OnUi(cancel, async () =>
    {
        string file = CodeFile(path);
        ResolveChange(file);
        return await WithServerAsync((say, within) => window.FormatForAgentAsync(file, say, within), cancel);
    });

    [McpServerTool(Name = McpTools.CodeActions, Title = "Fixes and refactorings", ReadOnly = true), Description(
        "The quick fixes and code actions offered at a position (or over a selection to endLine:endColumn) in a Java or Kotlin " +
        "file, as Show Context Actions lists them, as 'title [kind]', which apply_code_action takes. Only actions editing that " +
        "file are offered.")]
    public Task<IReadOnlyList<string>> CodeActions(string path, int line, int column, int? endLine = null, int? endColumn = null,
        string? title = null, CancellationToken cancel = default) => OnUi<IReadOnlyList<string>>(cancel, async () =>
    {
        string file = CodeFile(path);
        IReadOnlyList<QuickFix> fixes = await WithServerAsync((say, within) => window.CodeActionsForAgentAsync(file, line, column, endLine, endColumn, say, within), cancel);
        List<(string Title, string Shown)> listed = [.. fixes.Select(f => (f.Title, f.Kind is { Length: > 0 } kind ? $"{f.Title} [{kind}]" : f.Title))];
        if (title is null)
        {
            return [.. listed.Select(a => a.Shown)];
        }
        List<string> matched = [.. listed.Where(a => a.Title == title).Select(a => a.Shown)];
        return matched.Count > 0 ? matched
            : throw new InvalidOperationException(listed.Count == 0
                ? $"No code actions are offered at {Relative(file)}:{line}:{column}"
                : $"No action '{title}' here; there are: {string.Join("; ", listed.Select(a => a.Title))}");
    });

    [McpServerTool(Name = McpTools.ApplyCodeAction, Title = "Apply a fix or refactoring", Destructive = true), Description(
        "Applies the code action titled as code_actions lists it at a position (or selection to endLine:endColumn), as one Undo " +
        "step, opening its tab behind the person's without moving their caret, and saves the file.")]
    public Task<string> ApplyCodeAction(string path, int line, int column, string title, int? endLine = null, int? endColumn = null,
        string? choice = null, string? name = null,
        CancellationToken cancel = default) => OnUi(cancel, async () =>
    {
        if (choice is not null)
        {
            throw new ArgumentException("choice is not supported for Java and Kotlin code actions");
        }
        if (name is not null)
        {
            throw new ArgumentException("name is not supported for Java and Kotlin code actions");
        }
        string file = CodeFile(path);
        ResolveChange(file);
        return await WithServerAsync((say, within) => window.ApplyCodeActionForAgentAsync(file, line, column, title, endLine, endColumn, say, within), cancel);
    });

    /// <summary>A symbol's kind as the tools say it.</summary>
    private static string KindOf(SymbolKind kind) => kind.ToString().ToLowerInvariant() switch
    {
        "enummember" => "enum constant",
        "typeparameter" => "type parameter",
        var named => named,
    };

    [McpServerTool(Name = McpTools.Usages, Title = "Find usages", ReadOnly = true), Description(
        "Every place the Java or Kotlin symbol at a position (or named by symbol) is used, its declaration included, as Find " +
        "Usages finds them, grouped by file, each as line:column and its line's text. within narrows to a folder or file; " +
        "from reads on from a line in that file.")]
    public Task<UsagesFound> Usages(
        string? path = null,
        int? line = null,
        int? column = null,
        string? symbol = null,
        string? within = null,
        int? from = null,
        CancellationToken cancel = default) => OnUi(cancel, async () =>
    {
        string? inside = WithinPath(within);
        if (from is not null && (inside is null || !File.Exists(inside)))
        {
            throw new ArgumentException("from reads on a file's places: within names that file", nameof(from));
        }
        (string file, TextPosition at) = (await AskedAtAsync(path, line, column, symbol, cancel))[0];
        IReadOnlyList<(string Path, TextPosition At)> raw = await WithServerAsync((say, withinLimit) => window.ReferencesForAgentAsync(file, at, say, withinLimit), cancel);
        List<Place> places = [];
        Dictionary<string, string[]?> lineCache = new(PathNames.Comparer);
        foreach ((string named, TextPosition where) in raw)
        {
            string canonical = PathNames.Canonical(named);
            if (inside is not null && !PathNames.Within(canonical, inside))
            {
                continue;
            }
            if (from is int fromLine && where.Line + 1 < fromLine)
            {
                continue;
            }
            if (!lineCache.TryGetValue(canonical, out string[]? lines))
            {
                lines = await TryReadAllowedLinesAsync(canonical, cancel);
                lineCache[canonical] = lines;
            }
            places.Add(PlaceOf(canonical, where, lines));
        }
        EnsureCurrentCall(cancel);
        return GroupUsagesByFile(inside, from, symbol, places);
    });

    [McpServerTool(Name = McpTools.Hierarchy, Title = "Call or type hierarchy", ReadOnly = true), Description(
        "One level of the hierarchy of the Java or Kotlin symbol at a position (or named by symbol): direction callers (one at " +
        "each of its calls, in the order they are written), callees, supertypes, subtypes, or implementations (Go to Implementation's). within narrows to a folder " +
        "or file.")]
    public Task<CallToolResult> Hierarchy(
        string? path = null,
        int? line = null,
        int? column = null,
        string direction = "callers",
        string? symbol = null,
        string? within = null,
        CancellationToken cancel = default) => OnUi(cancel, async () =>
    {
        string? inside = WithinPath(within);
        string normalized = direction.Trim().ToLowerInvariant();
        if (normalized is not ("callers" or "callees" or "supertypes" or "subtypes" or "implementations"))
        {
            throw new ArgumentException($"direction '{direction}' is none of callers, callees, supertypes, subtypes, implementations", nameof(direction));
        }
        (string file, TextPosition at) = (await AskedAtAsync(path, line, column, symbol, cancel))[0];
        IReadOnlyList<AgentHierarchyNode> nodes = await WithServerAsync(
            (say, withinLimit) => window.HierarchyForAgentAsync(file, at, normalized, say, withinLimit), cancel);
        Dictionary<string, string[]?> lineCache = new(PathNames.Comparer);
        List<HierarchyEntry> entries = [];
        foreach (AgentHierarchyNode node in nodes)
        {
            string canonical = PathNames.Canonical(node.Path);
            if (inside is not null && !PathNames.Within(canonical, inside))
            {
                continue;
            }
            if (!lineCache.TryGetValue(canonical, out string[]? lines))
            {
                lines = await TryReadAllowedLinesAsync(canonical, cancel);
                lineCache[canonical] = lines;
            }
            string text = lines is not null && node.At.Line >= 0 && node.At.Line < lines.Length
                ? AgentAnswers.Line(lines[node.At.Line], node.At.Column + 1)
                : string.Empty;
            string? detail = node.Container is { Length: > 0 } container ? $"{node.Kind} · {container}" : node.Kind;
            entries.Add(new HierarchyEntry(node.Name, node.Kind, detail, node.Container, Relative(canonical), node.At.Line + 1, node.At.Column + 1, text));
        }
        EnsureCurrentCall(cancel);
        string noun = normalized.EndsWith('s') ? normalized[..^1] : normalized;
        return Held(entries, noun, "within, a folder or file, lists those there");
    });

    [McpServerTool(Name = McpTools.Refactor, Title = "Refactor Java or Kotlin code", Destructive = true), Description(
        "Runs a language-server refactoring code action (kind: optimize_imports, extract_method, extract_variable, " +
        "extract_constant, inline) at path, line, column (with an optional selection to endLine:endColumn; optimize_imports " +
        "acts on the whole file without needing line/column). options is an optional JSON object: {action: \"...\"} picks one " +
        "when several actions are offered. describe true lists offered actions without changing files. Edits open behind the " +
        "person's active tab as one Undo step per file and are saved.")]
    public Task<RefactorAnswer> Refactor(
        string kind,
        string? path = null,
        int? line = null,
        int? column = null,
        int? endLine = null,
        int? endColumn = null,
        JsonElement? options = null,
        bool describe = false,
        CancellationToken cancel = default) => OnUi(cancel, async () =>
    {
        if (string.IsNullOrWhiteSpace(kind))
        {
            throw new ArgumentException("kind names the refactoring (optimize_imports, extract_method, extract_variable, extract_constant, inline)", nameof(kind));
        }
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException("path names the Java or Kotlin file to refactor", nameof(path));
        }
        string? actionChoice = ReadActionOption(options);
        string file = CodeFile(path);
        if (!describe)
        {
            ResolveChange(file);
        }
        AgentRefactorOutcome outcome = await WithServerAsync(
            (say, withinLimit) => window.RefactorForAgentAsync(kind, file, line, column, endLine, endColumn, actionChoice, describe, say, withinLimit), cancel);
        return new RefactorAnswer(
            outcome.Kind,
            outcome.Action,
            [.. outcome.ChangedFiles.Select(f => new RefactorFile(Relative(f.Path), f.Change, f.Lines))],
            outcome.AvailableActions,
            outcome.Message);
    });

    private void EnsureCurrentCall(CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        if (McpHost.CurrentCall.Value is { } active && !active.Connection.StillAt(window, active.Mark))
        {
            throw new InvalidOperationException(AgentConnection.FolderChanged(active.Mark.Folder));
        }
    }

    private string? WithinPath(string? within)
    {
        if (within is null)
        {
            return null;
        }
        string full = Resolve(Named(within));
        return Directory.Exists(full) || File.Exists(full)
            ? full
            : throw new ArgumentException($"within names {within}, which is no folder or file here", nameof(within));
    }

    /// <summary>The folder or file (in full) a search for symbols is narrowed to: none for the open folder itself.</summary>
    private string? Narrowed(string? within) =>
        WithinPath(within) is { } full && !(window.Folder is { } open && PathNames.Same(full, open)) ? full : null;

    private async Task<string[]?> TryReadAllowedLinesAsync(string canonical, CancellationToken cancel)
    {
        if (!AgentReach.Reads(canonical, window.Folder))
        {
            return null;
        }
        try
        {
            return await LinesOfAsync(canonical, cancel);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            return null;
        }
    }

    private UsagesFound GroupUsagesByFile(string? within, int? from, string? symbol, IReadOnlyList<Place> places)
    {
        List<Place> filtered = [.. places
            .Where(p => (within is null || IsInsideShown(p.Path, within)) && (from is null || p.Line >= from))
            .OrderBy(p => p.Path, StringComparer.Ordinal)
            .ThenBy(p => p.Line)
            .ThenBy(p => p.Column)];
        List<FilePlaces> files = [.. filtered
            .GroupBy(p => p.Path, StringComparer.Ordinal)
            .Select(g => new FilePlaces(g.Key, [.. g.Select(FormatUsagePlace)]))];
        UsagesFound found = new(symbol, filtered.Count, files, filtered.Count == 0 ? "No usages found" : null);
        (int whole, int named) = AgentAnswers.Grouped(files, Size, f => Size(Counted(f)), Room(found with { Files = [] }));
        if (whole == files.Count)
        {
            return found;
        }
        if (files is [{ } only])
        {
            return FitSingleFileUsages(found, only, filtered);
        }
        string[] said = [.. new[]
        {
            Said(files.Skip(whole).Take(named), "counted, not listed"),
            Said(files.Skip(whole + named), "left out"),
        }.OfType<string>()];
        return found with
        {
            Files = [.. files.Take(whole), .. files.Skip(whole).Take(named).Select(Counted)],
            More = $"{Plural.Listed(said)}: within, a folder or file, lists their places",
        };

        static string? Said(IEnumerable<FilePlaces> those, string what) =>
            those.Sum(f => f.Places!.Count) is int count && count == 0
                ? null
                : string.Create(CultureInfo.InvariantCulture, $"{count:N0} {Plural.Noun(count, "place")} in {those.Count():N0} {Plural.Noun(those.Count(), "file")} {what}");

        static FilePlaces Counted(FilePlaces file) => file with { Places = null, Count = file.Places!.Count };
    }

    private static string FormatUsagePlace(Place place) =>
        place.Text.Length == 0
            ? string.Create(CultureInfo.InvariantCulture, $"{place.Line}:{place.Column}")
            : string.Create(CultureInfo.InvariantCulture, $"{place.Line}:{place.Column} {place.Text}");

    private UsagesFound FitSingleFileUsages(UsagesFound found, FilePlaces file, IReadOnlyList<Place> places)
    {
        int kept = AgentAnswers.Fitting(file.Places!, Size, Room(found with { Files = [file with { Places = [] }] }));
        if (kept == places.Count)
        {
            return found;
        }
        int next = places[kept].Line;
        while (kept > 0 && places[kept - 1].Line == next && places[0].Line != next)
        {
            kept--;
        }
        string hint;
        if (next > places[0].Line)
        {
            hint = string.Create(CultureInfo.InvariantCulture, $"from {next} with within {file.Path} lists those from that line on");
        }
        else
        {
            int? laterLine = places.Skip(kept).Select(p => (int?)p.Line).FirstOrDefault(l => l > places[0].Line);
            hint = laterLine is int after
                ? string.Create(CultureInfo.InvariantCulture, $"line {places[0].Line} had too many places for one answer; from {after} with within {file.Path} reads on after it")
                : string.Create(CultureInfo.InvariantCulture, $"all remaining places are on line {places[0].Line}");
        }
        return found with
        {
            Files = [file with { Places = [.. file.Places!.Take(kept)] }],
            More = AgentAnswers.More(places.Count - kept, "place", hint),
        };
    }

    private bool IsInsideShown(string shown, string within) =>
        PathNames.Within(Path.IsPathRooted(shown) || window.Folder is not { } folder ? shown : Path.Join(folder, shown), within);

    private static string? ReadActionOption(JsonElement? options)
    {
        if (options is not { } raw || raw.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return null;
        }
        if (raw.ValueKind != JsonValueKind.Object)
        {
            throw new ArgumentException("options must be a JSON object", nameof(options));
        }
        if (raw.TryGetProperty("action", out JsonElement action))
        {
            return action.ValueKind == JsonValueKind.String ? action.GetString()
                : throw new ArgumentException("options.action must be a string", nameof(options));
        }
        return null;
    }
}

public sealed record FilePlaces(string Path, IReadOnlyList<string>? Places, int? Count = null);

public sealed record UsagesFound(string? Symbol, int Count, IReadOnlyList<FilePlaces> Files, string? Note = null, string? More = null);

public sealed record HierarchyEntry(string Name, string Kind, string? Detail, string? Container, string Path, int Line, int Column, string Text);

public sealed record RefactorFile(string Path, string Change, IReadOnlyList<int> Lines);

public sealed record RefactorAnswer(string Kind, string? Action, IReadOnlyList<RefactorFile> Files, IReadOnlyList<string> Available, string Message);
