using System.Text.Json;
using Passenger.Core;
using Passenger.Text;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Navigation;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App;

/// <summary>Find Usages (<c>textDocument/references</c>) and Go to Implementation (<c>textDocument/implementation</c>)
/// over JDT LS and kotlin-lsp: Find Usages populates the Find tool window so each site can be visited by click or Enter;
/// Go to Implementation jumps directly when there is one target or lists all targets in Find.</summary>
public sealed partial class EditorWindow
{
    /// <summary>Finds references in place of the language servers: for tests.</summary>
    public Func<string, TextPosition, bool, CancellationToken, Task<IReadOnlyList<JvmLocation>>>? ReferencesFinder { get; set; }

    /// <summary>Finds implementations in place of the language servers: for tests.</summary>
    public Func<string, TextPosition, CancellationToken, Task<IReadOnlyList<JvmLocation>>>? ImplementationFinder { get; set; }

    /// <summary>Supplies hierarchy entries in place of the language servers: for tests.</summary>
    public Func<string, TextPosition, string, CancellationToken, Task<IReadOnlyList<AgentHierarchyNode>>>? HierarchyProvider { get; set; }

    private void AddUsages()
    {
        Actions.Registry.Add(new IdeAction(AppActions.FindUsages, "Find Usages", NavigateGroup, _ => IdeErrors.Observe(FindUsagesAsync()))
        {
            WhyNot = _ => SourcePath is null || !Editor.IsVisible ? "No file is open" : null,
            Words = ["Find References", "References", "Usages"],
        });
        Actions.Registry.Add(new IdeAction(AppActions.GoToImplementation, "Go to Implementation", NavigateGroup, _ => IdeErrors.Observe(GoToImplementationAsync()))
        {
            WhyNot = _ => SourcePath is null || !Editor.IsVisible ? "No file is open" : null,
            Words = ["Implementation", "Implementations", "Derived"],
        });
    }

    /// <summary>Runs Find Usages at the active editor caret and shows the results in the Find tool window.</summary>
    public async Task FindUsagesAsync()
    {
        if (SourcePath is not { } path)
        {
            return;
        }
        long generation = WorkspaceGeneration;
        TextDocument text = Editor.Document;
        TextSnapshot snapshot = text.Snapshot;
        int offset = Editor.Selections.Primary.Caret;
        TextPosition at = Editor.CaretPosition;
        string symbolLabel = SymbolWordAt(snapshot, offset) ?? $"{Path.GetFileName(path)}:{at.Line + 1}:{at.Column + 1}";
        bool StillSame() => WorkspaceGeneration == generation && SourcePath == path && ReferenceEquals(Editor.Document, text)
            && ReferenceEquals(text.Snapshot, snapshot) && Editor.Selections.Primary.Caret == offset;

        IReadOnlyList<JvmLocation>? found = await ReferencesAsync(path, at, includeDeclaration: true, semanticLifetime.Token);
        if (!StillSame())
        {
            return;
        }
        if (found is null)
        {
            StatusText = Language(path) is null ? $"Nothing to find: {Path.GetFileName(path)} has no usages Wayfarer can find"
                : SemanticAvailable() ? "No usages found at the caret"
                : "Usages are found once the folder is trusted and its project read";
            return;
        }
        List<(string Path, TextPosition At, int EndLine, int EndColumn)> resolved = await ResolveLocationsForUiAsync(found, semanticLifetime.Token);
        if (!StillSame())
        {
            return;
        }
        List<SearchMatch> rows = await ToSearchMatchesAsync(resolved, semanticLifetime.Token);
        if (!StillSame())
        {
            return;
        }
        FindTool.ShowUsages($"'{symbolLabel}'", rows, Session?.Root);
        ToolDock.Show(ToolWindowIds.Find);
        StatusText = rows.Count == 0
            ? $"No usages found for '{symbolLabel}'"
            : $"Found {Plural.Of(rows.Count, "usage")} of '{symbolLabel}'";
    }

    /// <summary>Runs Go to Implementation at the active editor caret, jumping directly when there is one target or
    /// showing all implementations in the Find tool window when there are several.</summary>
    public async Task GoToImplementationAsync()
    {
        if (SourcePath is not { } path)
        {
            return;
        }
        long generation = WorkspaceGeneration;
        TextDocument text = Editor.Document;
        TextSnapshot snapshot = text.Snapshot;
        int offset = Editor.Selections.Primary.Caret;
        TextPosition at = Editor.CaretPosition;
        string symbolLabel = SymbolWordAt(snapshot, offset) ?? $"{Path.GetFileName(path)}:{at.Line + 1}:{at.Column + 1}";
        bool StillSame() => WorkspaceGeneration == generation && SourcePath == path && ReferenceEquals(Editor.Document, text)
            && ReferenceEquals(text.Snapshot, snapshot) && Editor.Selections.Primary.Caret == offset;

        IReadOnlyList<JvmLocation>? found = await ImplementationsAsync(path, at, semanticLifetime.Token);
        if (!StillSame())
        {
            return;
        }
        if (found is null || found.Count == 0)
        {
            StatusText = Language(path) is null ? $"Nothing to go to: {Path.GetFileName(path)} has no implementations Wayfarer can find"
                : SemanticAvailable() ? "No implementations found at the caret"
                : "Implementations are found once the folder is trusted and its project read";
            return;
        }
        List<(string Path, TextPosition At, int EndLine, int EndColumn)> resolved = await ResolveLocationsForUiAsync(found, semanticLifetime.Token);
        if (!StillSame())
        {
            return;
        }
        if (resolved.Count == 0)
        {
            StatusText = "No implementations found at the caret";
            return;
        }
        if (resolved.Count == 1)
        {
            NavigateTo(resolved[0].Path, resolved[0].At);
            return;
        }
        List<SearchMatch> rows = await ToSearchMatchesAsync(resolved, semanticLifetime.Token);
        if (!StillSame())
        {
            return;
        }
        FindTool.ShowUsages($"implementations of '{symbolLabel}'", rows, Session?.Root);
        ToolDock.Show(ToolWindowIds.Find);
        NavigateTo(resolved[0].Path, resolved[0].At);
        StatusText = $"Found {Plural.Of(resolved.Count, "implementation")} of '{symbolLabel}'";
    }

    private async Task<IReadOnlyList<JvmLocation>?> ReferencesAsync(string path, TextPosition at, bool includeDeclaration, CancellationToken cancel)
    {
        if (ReferencesFinder is { } finder)
        {
            return await finder(path, at, includeDeclaration, cancel);
        }
        if (Language(path) is null || !SemanticAvailable())
        {
            return null;
        }
        try
        {
            JvmLanguageClient client = await LanguageClientAsync(path, cancel);
            if (!client.HasReferences)
            {
                return null;
            }
            return await client.ReferencesAsync(path, at.Line, at.Column, includeDeclaration, cancel);
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or JsonException or KeyNotFoundException)
        {
            return null;
        }
    }

    private async Task<IReadOnlyList<JvmLocation>?> ImplementationsAsync(string path, TextPosition at, CancellationToken cancel)
    {
        if (ImplementationFinder is { } finder)
        {
            return await finder(path, at, cancel);
        }
        if (Language(path) is null || !SemanticAvailable())
        {
            return null;
        }
        try
        {
            JvmLanguageClient client = await LanguageClientAsync(path, cancel);
            if (!client.HasImplementation)
            {
                return null;
            }
            return await client.ImplementationAsync(path, at.Line, at.Column, cancel);
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or JsonException or KeyNotFoundException)
        {
            return null;
        }
    }

    private async Task<List<(string Path, TextPosition At, int EndLine, int EndColumn)>> ResolveLocationsForUiAsync(IReadOnlyList<JvmLocation> locations, CancellationToken cancel)
    {
        List<(string Path, TextPosition At, int EndLine, int EndColumn)> targets = [];
        foreach (JvmLocation loc in locations)
        {
            if (loc.LocalPath is { } local && File.Exists(local))
            {
                targets.Add((local, new TextPosition(loc.Line, loc.Column), loc.EndLine, loc.EndColumn));
            }
            else if (loc.Uri.StartsWith("jdt://", StringComparison.OrdinalIgnoreCase) && RunningServerFor("java") is { } javaClient)
            {
                if (await MaterializeJdtClassAsync(javaClient, loc.Uri, cancel) is { } materialized)
                {
                    targets.Add((materialized, new TextPosition(loc.Line, loc.Column), loc.EndLine, loc.EndColumn));
                }
            }
        }
        return targets;
    }

    private async Task<List<SearchMatch>> ToSearchMatchesAsync(IReadOnlyList<(string Path, TextPosition At, int EndLine, int EndColumn)> locations, CancellationToken cancel)
    {
        Dictionary<string, string[]> cache = new(PathNames.Comparer);
        List<SearchMatch> rows = [];
        foreach ((string local, TextPosition at, int endLine, int endCol) in locations)
        {
            if (!File.Exists(local))
            {
                continue;
            }
            if (!cache.TryGetValue(local, out string[]? lines))
            {
                string content = OpenText(local)?.ToString() ?? await File.ReadAllTextAsync(local, cancel);
                lines = content.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');
                cache[local] = lines;
            }
            string lineText = at.Line >= 0 && at.Line < lines.Length ? lines[at.Line] : string.Empty;
            int length = endLine == at.Line && endCol > at.Column ? endCol - at.Column : 1;
            rows.Add(new SearchMatch(local, at.Line, at.Column, length, lineText));
        }
        return rows;
    }

    private static string? SymbolWordAt(TextSnapshot text, int offset)
    {
        if (text.Length == 0)
        {
            return null;
        }
        int pos = Math.Clamp(offset, 0, text.Length);
        if (pos == text.Length || (!char.IsLetterOrDigit(text[pos]) && text[pos] != '_'))
        {
            if (pos > 0 && (char.IsLetterOrDigit(text[pos - 1]) || text[pos - 1] == '_'))
            {
                pos--;
            }
            else
            {
                return null;
            }
        }
        int start = pos;
        while (start > 0 && (char.IsLetterOrDigit(text[start - 1]) || text[start - 1] == '_'))
        {
            start--;
        }
        int end = pos + 1;
        while (end < text.Length && (char.IsLetterOrDigit(text[end]) || text[end] == '_'))
        {
            end++;
        }
        return end > start ? text.GetText(start, end - start) : null;
    }
}

/// <summary>One normalized hierarchy entry returned by <see cref="EditorWindow.HierarchyForAgentAsync"/>.</summary>
public sealed record AgentHierarchyNode(string Name, string Kind, string? Container, string Path, TextPosition At);
