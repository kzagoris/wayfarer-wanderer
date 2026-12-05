using System.ComponentModel;
using System.Text;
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
        "in their outline.")]
    public Task<CallToolResult> FindSymbol(
        string query,
        [Description("class, interface, enum, object, method, function, constructor, property, field...")] string? kind = null,
        int limit = 50,
        [Description("Only the symbols named query exactly")] bool exact = false,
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
        List<SymbolFound> found = await SymbolsNamedAsync(query, kind, exact, cancel);
        (IReadOnlyList<SymbolFound> kept, string? more) = AgentAnswers.Listed(found, limit, "symbol", "kind or a longer query narrows them, a larger limit lists them");
        (kept, string? cut) = AgentAnswers.Within(kept, Size, AgentAnswers.MostCharacters - WordsRoom, "symbol", "kind or a longer query narrows them");
        string answer = System.Text.Json.JsonSerializer.Serialize(kept, McpHost.AnswerJson);
        List<ContentBlock> content = [new TextContentBlock { Text = answer }];
        if ((more ?? cut) is { } left)
        {
            content.Add(new TextContentBlock { Text = left });
        }
        else if (kept.Count == 0)
        {
            content = [new TextContentBlock { Text = $"No symbol of the folder's code is named {(exact ? string.Empty : "like ")}{query}{(kind is null ? string.Empty : $" ({kind})")}" }];
        }
        return new CallToolResult { Content = content };
    });

    /// <summary>The symbols the language servers find by <paramref name="query"/>, of the folder's own code, best first.</summary>
    private async Task<List<SymbolFound>> SymbolsNamedAsync(string query, string? kind, bool exact, CancellationToken cancel)
    {
        IReadOnlyList<SymbolRow> rows = await WithServerAsync((say, within) => window.SymbolsForAgentAsync(query, say, within), cancel);
        string? folder = window.Folder;
        return [.. rows
            .Where(r => folder is not null && PathNames.IsUnder(r.Path, folder))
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
        "of each declaration the name names.")]
    public Task<string> SymbolInfo(string? path = null, int? line = null, int? column = null, string? symbol = null, CancellationToken cancel = default) => OnUi(cancel, async () =>
    {
        List<string> said = [];
        foreach ((string file, TextPosition at) in await AskedAtAsync(path, line, column, symbol, cancel))
        {
            string card = await WithServerAsync((say, within) => window.HoverForAgentAsync(file, at, say, within), cancel);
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
        "gives it, written to a file to read. A place outside what an agent reads is given without its line's text.")]
    public Task<CallToolResult> Definition(string? path = null, int? line = null, int? column = null, string? symbol = null, CancellationToken cancel = default) => OnUi(cancel, async () =>
    {
        if (symbol is not null && path is null)
        {
            return Held([.. (await AskedAtAsync(null, null, null, symbol, cancel)).Select(p => PlaceOf(p.Path, p.At, null))], "declaration", "symbol with its type (Type.member) narrows them");
        }
        (string file, TextPosition at) = (await AskedAtAsync(path, line, column, symbol, cancel))[0];
        IReadOnlyList<(string Path, TextPosition At)> found = await WithServerAsync((say, within) => window.DeclarationsForAgentAsync(file, at, say, within), cancel);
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

    /// <summary>The places a tool asks about: a file's line and column, or each declaration a symbol's name names.</summary>
    private async Task<IReadOnlyList<(string Path, TextPosition At)>> AskedAtAsync(string? path, int? line, int? column, string? symbol, CancellationToken cancel)
    {
        if (path is null)
        {
            if (symbol is null)
            {
                throw new ArgumentException("Give path, line and column, or symbol");
            }
            string name = symbol.Contains('.') ? symbol[(symbol.LastIndexOf('.') + 1)..] : symbol;
            string? container = symbol.Contains('.') ? symbol[..symbol.LastIndexOf('.')] : null;
            List<SymbolFound> named = [.. (await SymbolsNamedAsync(name, null, exact: true, cancel))
                .Where(s => container is null || s.Container is { } c && (c == container || c.EndsWith("." + container, StringComparison.Ordinal)))];
            return named.Count > 0 ? [.. named.Select(s => (Named(s.Path), new TextPosition(s.Line - 1, s.Column - 1)))]
                : throw new InvalidOperationException($"No symbol of the folder's code is named {symbol}: find_symbol finds it by part of its name");
        }
        string file = CodeFile(path);
        if (line is not int l || column is not int c)
        {
            throw new ArgumentException("Give line and column with path");
        }
        string[] lines = await LinesOfAsync(file, cancel);
        int at = LineIn(lines, file, l);
        return c < 1 || c > lines[at].Length + 1
            ? throw new ArgumentException($"Column {c} is outside line {l}, whose columns are 1 to {lines[at].Length + 1}")
            : [(file, new TextPosition(at, c - 1))];
    }

    /// <summary>A Java or Kotlin file an agent names, refused where it is neither.</summary>
    private string CodeFile(string path)
    {
        string file = Resolve(Named(path));
        return EditorWindow.AgentLanguageOf(file) is not null ? file
            : throw new InvalidOperationException($"{Relative(file)} is not a Java or Kotlin file, which the language servers read");
    }

    [McpServerTool(Name = McpTools.Diagnostics, Title = "Errors and warnings", ReadOnly = true), Description(
        "A Java or Kotlin file's errors, warnings and notes as its language server last reported them, once it has read the " +
        "file: the Problems window's own, which a server publishes on its own time, so a change made a moment before may not be " +
        "in them yet (ask again). With no path, or a folder's, what the Problems window lists (within it), errors first, by " +
        "file, at most 200 in all. severity (error, warning, info, hint) narrows either.")]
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
        }
        IEnumerable<JvmDiagnostic> source = within is not null && File.Exists(within)
            ? window.AgentDiagnosticsFor(within)
            : window.AgentProblems.Where(p => within is null || PathNames.Within(p.Key, within)).SelectMany(p => p.Value);
        List<Finding> found = [.. source
            .Where(d => most is null || (int)d.Severity <= most)
            .OrderBy(d => (int)d.Severity).ThenBy(d => d.Path, PathNames.Comparer).ThenBy(d => d.StartLine).ThenBy(d => d.StartColumn)
            .Select(d => new Finding(SeverityOf(d.Severity), d.Code, d.Message, Relative(d.Path), d.StartLine + 1, d.StartColumn + 1))];
        (IReadOnlyList<Finding> kept, string? more) = AgentAnswers.Listed(found, AgentAnswers.MostFindings, "problem", "path or severity narrows them");
        (kept, string? cut) = AgentAnswers.Within(kept, Size, AgentAnswers.MostCharacters - WordsRoom, "problem", "path or severity narrows them");
        return (more ?? cut) is { } left ? new { Findings = kept, More = left } : kept;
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
}
