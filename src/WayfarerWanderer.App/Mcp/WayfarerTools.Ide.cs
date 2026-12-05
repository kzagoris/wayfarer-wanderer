using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Passenger.Core;
using Passenger.Text;
using Passenger.Vcs;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Navigation;
using WayfarerWanderer.App.Shell.State;

namespace WayfarerWanderer.App.Mcp;

/// <summary>The IDE's own tools: Find in Files, Git's status and history, the settings and the actions.</summary>
public sealed partial class WayfarerTools
{
    [McpServerTool(Name = McpTools.FindInFiles, Title = "Find in Files", ReadOnly = true), Description(
        "Every match of text in the folder's files, as Find in Files finds them: an open file as the editor has it, every " +
        "other text file on disk (binary and very large files left out, and build output, dependencies and version control), " +
        "each with its line's text, at most limit (1000; capped says so); stopped names the files a regex ran too long in. " +
        "scope: project (the default; module or directory given alone takes its own), module (module's name), directory " +
        "(directory, its subdirectories unless recursive is false), openFiles, currentFile or recentlyViewed. mask: names by * " +
        "and ?, comma-separated, ! leaving one out (\"*.java, !*Test.java\").")]
    public Task<FindInFilesResult> FindInFiles(string text, bool matchCase = false, bool wholeWords = false, bool regex = false,
        string? scope = null,
        string? module = null,
        string? directory = null,
        bool recursive = true,
        string? mask = null,
        int limit = 200, CancellationToken cancel = default) => OnUi(cancel, async () =>
    {
        if (text.Length == 0)
        {
            throw new ArgumentException("text names what to find");
        }
        if (limit is < 1 or > 1000)
        {
            throw new ArgumentException($"limit {limit} is outside 1 to 1000");
        }
        await OpenedAsync(cancel);
        if (window.Session is not { } session)
        {
            throw new InvalidOperationException($"{Refusals.NoFolder}: open opens one");
        }
        string kind = scope ?? (module is not null ? "module" : directory is not null ? "directory" : "project");
        SearchScope asked = kind switch
        {
            "project" or "solution" => new(SearchScopeKind.Project, null, null, recursive, null, mask),
            "module" or "project:" => new(SearchScopeKind.Module, ModuleFolder(session, module), null, recursive, null, mask),
            "directory" => new(SearchScopeKind.Directory, null, Resolve(Named(directory ?? throw new ArgumentException("scope directory takes directory"))), recursive, null, mask),
            "openFiles" => new(SearchScopeKind.Scope, null, null, recursive, EditorWindow.OpenFilesScope, mask),
            "currentFile" => new(SearchScopeKind.Scope, null, null, recursive, EditorWindow.CurrentFileScope, mask),
            "recentlyViewed" => new(SearchScopeKind.Scope, null, null, recursive, EditorWindow.RecentlyViewedScope, mask),
            _ => throw new ArgumentException($"scope {kind} is none of project, module, directory, openFiles, currentFile, recentlyViewed"),
        };
        if (asked.Problem() is { } problem)
        {
            throw new ArgumentException(problem);
        }
        const int most = 1000;
        FilesFound found = Reached(await window.SearchFilesAsync(new SearchQuery(text, matchCase, wholeWords, regex), asked, cancel, most + 1));
        List<Place> matches = [.. found.Matches.Select(m => new Place(Relative(m.Path), m.Line + 1, m.Column + 1, AgentAnswers.Line(m.LineText, m.Column + 1)))];
        bool capped = matches.Count > most;
        int count = Math.Min(matches.Count, most);
        IReadOnlyList<string>? stopped = found.Stopped.Count > 0 ? [.. found.Stopped.Select(Relative)] : null;
        FindInFilesResult answer = new(count, capped, [], stopped);
        int fit = AgentAnswers.Fitting(matches.Take(Math.Min(count, limit)).ToList(), Size, Room(answer));
        return answer with
        {
            Matches = [.. matches.Take(fit)],
            More = fit < count ? AgentAnswers.More(count - fit, "match", "a narrower scope, mask or text, or a larger limit, lists them") : null,
        };
    });

    /// <summary>A search's matches in the files the agent may read (<see cref="AgentReach"/>), by where each file is
    /// (canonical): one the person has open outside the folder (the open files', current file's and recent files' scopes
    /// search those), one a module's folder outside it holds, or one a link in it leads out to, is none of the agent's.</summary>
    private FilesFound Reached(FilesFound searched)
    {
        string? folder = window.Folder;
        Dictionary<string, bool> reads = new(StringComparer.Ordinal);
        bool Reads(string path)
        {
            if (!reads.TryGetValue(path, out bool may))
            {
                reads[path] = may = AgentReach.Reads(PathNames.Canonical(path), folder);
            }
            return may;
        }
        return searched with
        {
            Matches = [.. searched.Matches.Where(m => Reads(m.Path))],
            Stopped = [.. searched.Stopped.Where(Reads)],
        };
    }

    /// <summary>A module's folder by its name, as workspace lists it.</summary>
    private static string ModuleFolder(ProjectSession session, string? module) =>
        session.Snapshot?.Modules.FirstOrDefault(m => string.Equals(m.Name, module, StringComparison.OrdinalIgnoreCase))?.Root
        ?? throw new ArgumentException(module is null ? "scope module takes module, a name workspace lists"
            : $"No module is named {module}: workspace lists them");

    [McpServerTool(Name = McpTools.VcsStatus, Title = "Changed files", ReadOnly = true), Description(
        "The branch (its upstream, and the commits it is ahead and behind as last fetched) and the files changed since the " +
        "last commit (modified, added, deleted, renamed, unversioned, conflicted), a folder of untracked files as one entry with " +
        "how many it holds (files), as git status shows it; at most 200, more saying the rest. With path, a folder's changes alone.")]
    public Task<VcsStatus> VcsStatus(string? path = null, CancellationToken cancel = default) => OnUi(cancel, async () =>
    {
        Git repository = await RepositoryAsync(cancel);
        string scope = path is null ? repository.Root : Resolve(Named(path));
        await window.Vcs.RefreshAsync();
        IReadOnlyList<string> untracked = await repository.UntrackedFoldersAsync();
        IReadOnlyList<ListedChange> listed = AgentAnswers.Gathered(window.Vcs.Changes, untracked, scope);
        List<VcsChange> changes = [.. listed.Select(l => new VcsChange(Relative(l.Change.Path), KindOf(l.Change.Kind), l.Change.From is { } from ? Relative(from) : null)
        {
            Files = l.Files,
            Staged = l.Change.Staged switch { StagedState.Part => "part", StagedState.Whole => "whole", _ => null },
        })];
        string? branch = window.Vcs.Branch is { } named
            ? $"{named}{(window.Vcs.Upstream is { } upstream ? $" → {upstream}" : string.Empty)}{(window.Vcs.Divergence is (int ahead, int behind) ? $" (ahead {ahead}, behind {behind})" : string.Empty)}"
            : null;
        VcsStatus status = new(branch, []);
        (IReadOnlyList<VcsChange> kept, string? more) = AgentAnswers.Listed(changes, AgentAnswers.MostFiles, "change", "path narrows them to a folder");
        int fit = AgentAnswers.Fitting(kept, Size, Room(status));
        return status with
        {
            Changes = [.. kept.Take(fit)],
            More = fit < kept.Count ? AgentAnswers.More(changes.Count - fit, "change", "path narrows them to a folder") : more,
        };
    });

    [McpServerTool(Name = McpTools.VcsLog, Title = "The history", ReadOnly = true), Description(
        "The newest commits of every branch, remote, tag and HEAD (count of them, at most 500), with their branches and tags, " +
        "their author and date. before, a commit an answer listed, reads on: the commits after it in the same history, in the " +
        "same order. An answer past its room says the before that reads on.")]
    public Task<CallToolResult> VcsLog(int count = 20, string? before = null, CancellationToken cancel = default) => OnUi(cancel, async () =>
    {
        if (count is < 1 or > 500)
        {
            throw new ArgumentException($"count {count} is outside 1 to 500");
        }
        Git repository = await RepositoryAsync(cancel);
        // One walk, the first page's, read each time: with before, every commit that may come before it in that walk too,
        // and those after it taken, so paging never leaves the history the first page began.
        string? after = before is null ? null : await repository.CommitNamedAsync(before)
            ?? throw new ArgumentException($"No commit {before} is in the repository: before takes the hash of a commit vcs_log listed");
        int reading = after is null ? count
            : await repository.LogDepthAsync(after) is int depth ? depth + count
            : throw new ArgumentException($"{before} is no commit of the history vcs_log lists");
        IReadOnlyList<CommitInfo> commits = await repository.LogAsync(reading);
        IEnumerable<CommitInfo> listed = commits;
        if (after is not null)
        {
            int at = commits.ToList().FindIndex(c => c.Hash == after);
            listed = at >= 0 ? commits.Skip(at + 1)
                : throw new ArgumentException($"{before} is no commit of the history vcs_log lists");
        }
        // A subject past a line's room is cut, so even the first commit fits an answer.
        List<VcsCommit> page = [.. listed.Take(count).Select(c => new VcsCommit(c.Hash, c.Subject.Length > MostSubject ? AgentAnswers.Cut(c.Subject, MostSubject) : c.Subject, c.Author,
            c.Time.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture), c.Refs))];
        return Held(page, "commit", "a smaller count lists fewer at once", last => $"before {last.Hash} reads on");
    });

    /// <summary>How long a commit's subject vcs_log gives.</summary>
    private const int MostSubject = 500;

    /// <summary>The folder's Git repository, once its status was first read; refused where the folder is in none.</summary>
    private async Task<Git> RepositoryAsync(CancellationToken cancel)
    {
        await OpenedAsync(cancel);
        if (window.Session is null)
        {
            throw new InvalidOperationException($"{Refusals.NoFolder}: open opens one");
        }
        if (window.Vcs.Repository is null)
        {
            await window.Vcs.RefreshAsync();
        }
        return window.Vcs.Repository ?? throw new InvalidOperationException(window.Vcs.NoRepository);
    }

    private static string KindOf(ChangeKind kind) => kind.ToString().ToLowerInvariant();

    [McpServerTool(Name = McpTools.Settings, Title = "The IDE's settings", ReadOnly = true), Description(
        "Every setting the Settings dialog has, by its settings.json name (editorFontSize, theme...), with its value and kind; " +
        "kept is false for a headless Wayfarer's own, kept nowhere.")]
    public Task<SettingsInfo> GetSettings(CancellationToken cancel = default) => OnUi(cancel, () =>
    {
        JsonElement all = JsonSerializer.SerializeToElement(window.SettingsKept.Value, StateFile.Options);
        List<SettingInfo> settings = [.. all.EnumerateObject().Select(p => new SettingInfo(p.Name, p.Value.Clone(), KindOf(p.Value)))];
        return Task.FromResult(new SettingsInfo(window.SettingsKept.IsKept, settings));
    });

    private static string KindOf(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.True or JsonValueKind.False => "boolean",
        JsonValueKind.Number => "number",
        JsonValueKind.String => "text",
        JsonValueKind.Array => "list",
        JsonValueKind.Object => "object",
        _ => "unset",
    };

    [McpServerTool(Name = McpTools.IdeActions, Title = "The IDE's actions", ReadOnly = true), Description(
        "Every action of the IDE's menus and Find Action, as id: name [group] (shortcut on this platform), and why one cannot " +
        "run here now.")]
    public Task<CallToolResult> IdeActions(
        [Description("Only those whose id, name or group holds it (\"rebase\", \"Git\")")] string? query = null,
        CancellationToken cancel = default) => OnUi(cancel, () =>
    {
        ActionRegistry registry = window.Actions.Registry;
        ActionContext context = registry.Context();
        List<string> lines = [.. registry.All
            .Where(a => query is null || a.Id.Contains(query, StringComparison.OrdinalIgnoreCase) || a.Title.Contains(query, StringComparison.OrdinalIgnoreCase)
                || a.Group.Contains(query, StringComparison.OrdinalIgnoreCase))
            .Select(a =>
            {
                string line = $"{a.Id}: {a.Title} [{a.Group}]";
                if (registry.Shortcut(a.Id) is { Length: > 0 } keys)
                {
                    line += $" ({keys})";
                }
                if (registry.WhyNot(a.Id, context) is { } why)
                {
                    line += $": not now, {why}";
                }
                return line;
            })];
        string text = lines.Count == 0 ? $"No action's id, name or group holds {query}"
            : string.Join('\n', lines.Take(AgentAnswers.LinesWithin(lines, AgentAnswers.MostCharacters - WordsRoom)));
        return Task.FromResult(new CallToolResult { Content = [new TextContentBlock { Text = text }] });
    });
}

/// <summary>Find in Files' matches: how many it found (at most 1000, capped then), those returned, and the files a regex
/// ran too long in, whose search stopped there.</summary>
public sealed record FindInFilesResult(int Count, bool Capped, IReadOnlyList<Place> Matches, IReadOnlyList<string>? Stopped)
{
    /// <summary>How many matches found were left out, and how to read them.</summary>
    public string? More { get; init; }
}

/// <summary>Git's status as an agent reads it: the branch, and the changed files.</summary>
public sealed record VcsStatus(string? Branch, IReadOnlyList<VcsChange> Changes)
{
    /// <summary>How many changes were left out, and how to read them.</summary>
    public string? More { get; init; }
}

/// <summary>A changed file: its path, how it changed, where it was renamed from.</summary>
public sealed record VcsChange(string Path, string Kind, string? From)
{
    /// <summary>For an untracked folder git shows whole, how many files it holds.</summary>
    public int? Files { get; init; }

    /// <summary>How much of the change git's index holds: part or whole; null for none.</summary>
    public string? Staged { get; init; }
}

/// <summary>A commit as vcs_log lists it.</summary>
public sealed record VcsCommit(string Hash, string Subject, string Author, string Date, IReadOnlyList<string> Refs);

/// <summary>The settings as an agent reads them: whether they are the person's, and each setting.</summary>
public sealed record SettingsInfo(bool Kept, IReadOnlyList<SettingInfo> Settings);

/// <summary>A setting by its name in settings.json: its value and its kind.</summary>
public sealed record SettingInfo(string Name, JsonElement Value, string Kind);
