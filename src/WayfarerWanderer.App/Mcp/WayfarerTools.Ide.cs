using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Passenger.Core;
using Passenger.Terminal;
using Passenger.Text;
using Passenger.Vcs;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Navigation;
using WayfarerWanderer.App.Shell.Settings;
using WayfarerWanderer.App.Shell.State;
using WayfarerWanderer.App.Shell.Terminal;
using WayfarerWanderer.App.Shell.Vcs;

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
        string? project = null,
        string? directory = null,
        bool recursive = true,
        string? mask = null,
        int limit = 200, CancellationToken cancel = default) => OnUi(cancel, async () =>
    {
        if (limit is < 1 or > 1000)
        {
            throw new ArgumentException($"limit {limit} is outside 1 to 1000");
        }
        (SearchQuery query, SearchScope asked) = await BuildSearchAsync(text, matchCase, wholeWords, regex, scope, module, project, directory, recursive, mask, cancel);
        const int most = 1000;
        (FilesFound found, _) = Reached(await window.SearchFilesAsync(query, asked, cancel, most + 1), changes: false);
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

    [McpServerTool(Name = McpTools.ReplaceInFiles, Title = "Replace in Files", Destructive = true), Description(
        "Replaces every match find_in_files finds (its text, options, scope and mask) with replacement, as Replace All does: " +
        "an open file's as one Undo step without moving the person's caret and saved; a closed file's in its own encoding (UTF-8 " +
        "where that cannot hold the replacement, as the answer says). A regex's replacement takes its groups ($1, ${name}) and " +
        "\\n, \\t, \\\\ for a line break, a tab, a backslash; every line break is written as the file's own. Returns how many " +
        "matches in which files, and each file left as it was with why.")]
    public Task<string> ReplaceInFiles(string text, string replacement, bool matchCase = false, bool wholeWords = false, bool regex = false,
        string? scope = null,
        string? module = null,
        string? project = null,
        string? directory = null,
        bool recursive = true,
        string? mask = null,
        CancellationToken cancel = default) => OnUi(cancel, async () =>
    {
        (SearchQuery query, SearchScope asked) = await BuildSearchAsync(text, matchCase, wholeWords, regex, scope, module, project, directory, recursive, mask, cancel);
        (MatchCounts counted, IReadOnlyList<string> unreached) = Reached(await window.CountMatchesAsync(query, asked, cancel), changes: true);
        string? outside = unreached.Count == 0 ? null : $"not replaced (outside open folder): {string.Join(", ", unreached.Select(Relative))}";
        IReadOnlyList<FileMatches> replaceable = counted.Replaceable;
        if (replaceable.Count == 0)
        {
            return counted.StoppedIn(Relative) is { } stopped ? $"Nothing was replaced: {stopped}"
                : outside is not null ? $"Nothing was replaced: {outside}"
                : "Nothing matches, so nothing was replaced";
        }
        (long replacedMatches, IReadOnlyList<string> changedFiles, IReadOnlyList<string> converted, IReadOnlyList<(string Path, string Why)> refused) =
            await window.ReplaceInFilesCountsAsync(query, replacement ?? string.Empty, replaceable, cancel, openClosedForAgent: true);
        List<string> notes = [.. converted];
        if (outside is not null)
        {
            notes.Add(outside);
        }
        // Save modified open files that were touched by this replacement; one taken back, as it could not be saved, is none.
        HashSet<string> takenBack = new(PathNames.Comparer);
        foreach (string changedPath in changedFiles)
        {
            if (window.FindOpenDocument(changedPath) is { IsModified: true })
            {
                Shell.Workspace.OpenDocument open = window.OpenDocumentBehind(changedPath);
                (string? saveRefused, string? saveConverted) = window.SaveDocumentForAgent(open);
                if (saveRefused is not null)
                {
                    if (!open.IsModified)
                    {
                        takenBack.Add(changedPath);
                    }
                    notes.Add(open.IsModified ? $"{Relative(changedPath)} is changed in the editor but could not be saved: {saveRefused}" : $"{Relative(changedPath)} could not be saved: {saveRefused}");
                }
                else if (saveConverted is not null)
                {
                    notes.Add(saveConverted);
                }
            }
        }
        if (takenBack.Count > 0)
        {
            changedFiles = [.. changedFiles.Where(path => !takenBack.Contains(path))];
            replacedMatches -= replaceable.Where(file => takenBack.Contains(file.Path)).Sum(file => (long)file.Matches);
        }
        if (refused.Count > 0)
        {
            notes.Add("not replaced: " + string.Join(", ", refused.Select(r => $"{Relative(r.Path)} ({r.Why})")));
        }
        if (replacedMatches == 0 || changedFiles.Count == 0)
        {
            throw new InvalidOperationException($"Nothing was replaced; {string.Join("; ", notes)}");
        }
        string files = AgentAnswers.Named([.. changedFiles.Select(Relative)], "file", "vcs_status lists them");
        string summary = $"Replaced {MatchCounts.Said(replacedMatches, changedFiles.Count)}: {files}";
        return notes.Count == 0 ? summary : $"{summary}; {string.Join("; ", notes)}";
    });

    private async Task<(SearchQuery Query, SearchScope Scope)> BuildSearchAsync(string text, bool matchCase, bool wholeWords, bool regex,
        string? scope, string? module, string? project, string? directory, bool recursive, string? mask, CancellationToken cancel)
    {
        if (text.Length == 0)
        {
            throw new ArgumentException("text names what to find");
        }
        SearchQuery query = new(text, matchCase, wholeWords, regex);
        if (FileSearch.Problem(query) is { } bad)
        {
            throw new ArgumentException(bad);
        }
        await OpenedAsync(cancel);
        if (window.Session is not { } session)
        {
            throw new InvalidOperationException($"{Refusals.NoFolder}: open opens one");
        }
        if (module is not null && project is not null && !module.Equals(project, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("module and project name the same scope; give only one");
        }
        string? projectName = module ?? project;
        if (projectName is not null && await ModuleAskedAsync(projectName, cancel) is var named && named != projectName)
        {
            // A folder given for the whole build searches it all.
            (projectName, scope) = (named, named is null && scope is null or "module" ? "project" : scope);
        }
        string kind = scope ?? (projectName is not null ? "module" : directory is not null ? "directory" : "project");
        if (kind == "module" && session.IsTrusted && projectName is not null && session.Linked.Named(projectName).Count > 0)
        {
            await WithServerAsync((say, within) => window.AgentSessionAsync(say, within, projectName), cancel);
        }
        SearchScope asked = kind switch
        {
            "project" or "solution" => new(SearchScopeKind.Project, null, null, recursive, null, mask),
            "module" or "project:" => new(SearchScopeKind.Module, ModuleFolder(session, projectName), null, recursive, null, mask),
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
        return (query, asked);
    }

    private Func<string, bool> AllowedPaths(bool changes)
    {
        string? folder = window.Folder;
        Dictionary<string, bool> allowed = new(StringComparer.Ordinal);
        bool Allows(string path)
        {
            if (!allowed.TryGetValue(path, out bool may))
            {
                string canonical = PathNames.Canonical(path);
                allowed[path] = may = changes ? AgentReach.Changes(canonical, folder) : AgentReach.Reads(canonical, folder);
            }
            return may;
        }
        return Allows;
    }

    /// <summary>A search's matches in the files the agent may read or change (<see cref="AgentReach"/>), by where each file is
    /// (canonical): one the person has open outside the folder (the open files', current file's and recent files' scopes
    /// search those), one a module's folder outside it holds, or one a link in it leads out to, is none of the agent's.</summary>
    private (FilesFound Kept, IReadOnlyList<string> LeftOut) Reached(FilesFound searched, bool changes)
    {
        Func<string, bool> Allows = AllowedPaths(changes);
        List<string> leftOut = [.. searched.Matches.Select(m => m.Path).Concat(searched.Stopped).Distinct(PathNames.Comparer).Where(p => !Allows(p))];
        return (searched with
        {
            Matches = [.. searched.Matches.Where(m => Allows(m.Path))],
            Stopped = [.. searched.Stopped.Where(Allows)],
        }, leftOut);
    }

    private (MatchCounts Kept, IReadOnlyList<string> LeftOut) Reached(MatchCounts counted, bool changes)
    {
        Func<string, bool> Allows = AllowedPaths(changes);
        List<string> leftOut = [.. counted.Files.Select(f => f.Path).Concat(counted.Stopped).Distinct(PathNames.Comparer).Where(p => !Allows(p))];
        return (counted with
        {
            Files = [.. counted.Files.Where(f => Allows(f.Path))],
            Stopped = [.. counted.Stopped.Where(Allows)],
        }, leftOut);
    }

    /// <summary>A module's folder by its name, as workspace lists it.</summary>
    private static string ModuleFolder(ProjectSession session, string? module) =>
        module is not null && session.Linked.HasLinks ? EditorWindow.AgentModule(session, module.Trim()).Module.Root :
        module is not null && session.Snapshot is { } snapshot && snapshot.Called(module) is { Count: > 0 } called
        ? called.Count == 1 ? called[0].Root : throw new ArgumentException($"Which module {module} is cannot be told.{snapshot.Meant(module)}")
        : throw new ArgumentException(module is null ? "scope module takes module, a name workspace lists"
            : $"No module is named {module}: workspace lists them");

    [McpServerTool(Name = McpTools.VcsStatus, Title = "Changed files", ReadOnly = true), Description(
        "The branch (its upstream, and the commits it is ahead and behind as last fetched) and the files changed since the " +
        "last commit (modified, added, deleted, renamed, unversioned, conflicted), a folder of untracked files as one entry with " +
        "how many it holds (files), as git status shows it; at most 200, more saying the rest. staged and held say how much of a change git's index holds and the Commit window " +
        "holds back (left out by vcs_commit): part or whole. With path, a folder's changes alone.")]
    public Task<VcsStatus> VcsStatus(string? path = null, CancellationToken cancel = default) => OnUi(cancel, async () =>
    {
        Git repository = await RepositoryAsync(cancel);
        string scope = path is null ? repository.Root : Resolve(Named(path));
        await window.Vcs.RefreshAsync();
        IReadOnlyList<string> untracked = await repository.UntrackedFoldersAsync();
        IReadOnlyList<ListedChange> listed = AgentAnswers.Gathered(window.Vcs.Changes, untracked, scope);
        Dictionary<FileChange, string> held = [];
        string? unknown = null;
        try
        {
            await Open().HeldBack.ReadAgainAsync(window.Vcs);
        }
        catch (GitUnreadException unread)
        {
            unknown = $"not known: {unread.Message}";
        }
        foreach (ListedChange l in listed)
        {
            if (unknown is not null)
            {
                if (l.Change.Kind is not ChangeKind.Unversioned)
                {
                    held[l.Change] = unknown;
                }
                continue;
            }
            try
            {
                if (await HeldNowAsync(window.Vcs, l.Change) is { } now)
                {
                    held[l.Change] = now is { Diff: { } diff, Hunks: { } part } && part.Count < diff.Hunks.Count ? "part" : "whole";
                }
            }
            catch (GitUnreadException unread)
            {
                held[l.Change] = $"not known: {unread.Message}";
            }
        }
        List<VcsChange> changes = [.. listed.Select(l => new VcsChange(Relative(l.Change.Path), KindOf(l.Change.Kind), l.Change.From is { } from ? Relative(from) : null)
        {
            Files = l.Files,
            Staged = l.Change.Staged switch { StagedState.Part => "part", StagedState.Whole => "whole", _ => null },
            Held = held.GetValueOrDefault(l.Change),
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

    /// <summary>What the Commit window holds back of a change, which a commit naming no file leaves out.</summary>
    private Task<HeldNow?> HeldNowAsync(VcsController vcs, FileChange change) =>
        vcs.Repository is not { } repository || Open().HeldBack.Of(repository, change) is null
            ? Task.FromResult<HeldNow?>(null) : Open().HeldBack.NowAsync(vcs, change, vcs.Merge.CommitsWhole);

    [McpServerTool(Name = McpTools.VcsLog, Title = "The history", ReadOnly = true), Description(
        "The newest commits of every branch, remote, tag and HEAD (count of them, at most 500), with their branches and tags, " +
        "their author and date. With path, the commits from HEAD that changed that file (followed through renames) or folder; " +
        "with startLine and endLine too (as editor_text numbers them, unsaved changes and all), those that changed those lines. " +
        "before, a commit an answer listed, reads on: the commits after it in the same history, in the same order. An answer past its room says the before that reads on.")]
    public Task<CallToolResult> VcsLog(int count = 20, string? path = null, int? startLine = null, int? endLine = null,
        string? before = null, CancellationToken cancel = default) => OnUi(cancel, async () =>
    {
        if (count is < 1 or > 500)
        {
            throw new ArgumentException($"count {count} is outside 1 to 500");
        }
        (int, int)? lines = (startLine, endLine) switch
        {
            (null, null) => null,
            (int first, int last) when path is not null && first >= 1 && last >= first => (first - 1, last - 1),
            _ => throw new ArgumentException("startLine and endLine come together, with a path, from 1 and the last at or after the first"),
        };
        Git repository = await RepositoryAsync(cancel);
        string? after = before is null ? null : await repository.CommitNamedAsync(before)
            ?? throw new ArgumentException($"No commit {before} is in the repository: before takes the hash of a commit vcs_log listed");

        async Task<int> ReadingAsync(IReadOnlyList<string>? revisions) => after is null ? count
            : await repository.LogDepthAsync(after, revisions) is int depth ? depth + count
            : throw new ArgumentException($"{before} is no commit of the history vcs_log lists");

        IReadOnlyList<T> After<T>(IReadOnlyList<T> read, Func<T, string> hash)
        {
            if (after is null)
            {
                return [.. read.Take(count)];
            }
            for (int at = 0; at < read.Count; at++)
            {
                if (hash(read[at]) == after)
                {
                    return [.. read.Skip(at + 1).Take(count)];
                }
            }
            throw new ArgumentException($"{before} is no commit of the history vcs_log lists");
        }

        if (path is null)
        {
            IReadOnlyList<CommitInfo> commits = After(await repository.LogAsync(await ReadingAsync(null)), c => c.Hash);
            List<VcsCommit> page = [.. commits.Select(c => new VcsCommit(c.Hash, c.Subject.Length > MostSubject ? AgentAnswers.Cut(c.Subject, MostSubject) : c.Subject, c.Author,
                c.Time.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture), c.Refs))];
            return Held(page, "commit", "a smaller count lists fewer at once", last => $"before {last.Hash} reads on");
        }

        string full = Resolve(Named(path));
        bool isFolder = Directory.Exists(full);
        if (lines is (_, int lastAsked) && !isFolder)
        {
            string[] fileLines = await LinesOfAsync(full, cancel);
            if (lastAsked >= fileLines.Length)
            {
                throw new ArgumentException(string.Create(CultureInfo.InvariantCulture,
                    $"{Relative(full)} has {Plural.Of(fileLines.Length, "line")}: endLine {lastAsked + 1} is past its end"));
            }
        }
        // Read now, so a rename made a moment ago is followed to where the last commit has the file; the lines are the
        // editor's, unsaved changes and all, as Show History for Selection takes them.
        await window.Vcs.RefreshAsync();
        HistoryScope scope = await window.HistoryScopeAsync(full, lines);
        IReadOnlyList<HistoryCommit> history = After(await repository.HistoryAsync(scope, await ReadingAsync(["HEAD"])), h => h.Commit.Hash);
        List<VcsCommit> historyPage = [.. history.Select(h =>
        {
            CommitInfo c = h.Commit;
            (IReadOnlyList<FileChange> listed, string? more) = AgentAnswers.Listed(h.Changes, 20, "file", "vcs_log with a path within lists its own");
            return new VcsCommit(c.Hash, c.Subject.Length > MostSubject ? AgentAnswers.Cut(c.Subject, MostSubject) : c.Subject, c.Author,
                c.Time.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture), c.Refs)
            {
                Changes = [.. listed.Select(ch => new VcsChange(Relative(ch.Path), KindOf(ch.Kind), ch.From is { } f ? Relative(f) : null))],
                More = more,
            };
        })];
        return Held(historyPage, "commit", "a smaller count lists fewer at once", last => $"before {last.Hash} reads on");
    });

    [McpServerTool(Name = McpTools.VcsCommit, Title = "Commit", Destructive = true), Description(
        "Commits the paths given (a folder's, every change under it, new files too), else every changed file except the " +
        "unversioned and those held back in the Commit window (saved first), each staged file as git's index holds it, with message; amend changes the last " +
        "commit (with paths [], its message alone), push pushes after. lines maps a modified file to its lines to commit " +
        "(\"3,12-14\"); stage true stages the paths and lines given into git's index instead (false unstages them). With " +
        "movesFirst, commits moved files first with that message when git would otherwise lose track of a move.")]
    public Task<string> VcsCommit(string? message = null, IReadOnlyList<string>? paths = null, Dictionary<string, string>? lines = null,
        bool amend = false, bool push = false, string? movesFirst = null, bool? stage = null, CancellationToken cancel = default) => OnUi(cancel, async () =>
    {
        if (movesFirst?.Trim().Length == 0)
        {
            throw new ArgumentException("movesFirst is empty: it is the message of the moves' own commit", nameof(movesFirst));
        }
        await RepositoryAsync(cancel);
        VcsController vcs = window.Vcs;
        await vcs.RefreshAsync();

        List<FileChange> passed = paths is null && lines is not { Count: > 0 } ? [.. vcs.Changes.Where(c => c.Kind is not ChangeKind.Unversioned && c.Uncommittable is not null)] : [];
        List<FileChange> chosen = paths is null
            ? lines is { Count: > 0 } ? [] : [.. vcs.Changes.Where(c => c.Kind is not ChangeKind.Unversioned && c.Uncommittable is null)]
            : [];
        foreach (string given in paths ?? [])
        {
            string full = Path.TrimEndingDirectorySeparator(ResolveChange(Named(given)));
            if (vcs.Changes.FirstOrDefault(c => PathNames.Same(c.Path, full)) is { } file)
            {
                chosen.Add(file);
                continue;
            }
            FileChange[] under = [.. vcs.Changes.Where(c => PathNames.IsUnder(c.Path, full) || c.From is { } from && PathNames.IsUnder(from, full))];
            if (under.Length == 0)
            {
                throw new ArgumentException($"{Relative(full)} has no changes to commit");
            }
            chosen.AddRange(under.Where(c => c.Uncommittable is null));
            passed.AddRange(under.Where(c => c.Uncommittable is not null));
        }
        chosen = [.. chosen.Distinct()];
        passed = [.. passed.Distinct()];

        Dictionary<string, PartialCommit> partial = new(PathNames.Comparer);
        // Each file whose every change the lines name: whole, but where a part of it is staged, which would go in alone.
        Dictionary<string, PartialCommit> whole = new(PathNames.Comparer);
        Dictionary<FileChange, PartialCommit> parts = [];
        List<string> left = [.. passed.Select(c => $"{Relative(c.Path)} ({c.Uncommittable?.English})")];
        foreach ((string given, string ranges) in lines ?? [])
        {
            string full = ResolveChange(Named(given));
            FileChange change = vcs.Changes.FirstOrDefault(c => PathNames.Same(c.Path, full))
                ?? throw new ArgumentException($"{Relative(full)} has no changes to commit");
            if (change.Uncommittable is { } uncommittable)
            {
                throw new ArgumentException(uncommittable.English);
            }
            if (!chosen.Contains(change))
            {
                chosen.Add(change);
            }
            PartialCommit some = await ChosenChangesAsync(vcs, change, ranges);
            if (some.Hunks.SequenceEqual(some.Diff.Hunks))
            {
                whole[full] = some;
            }
            else
            {
                partial[full] = some;
                parts[change] = some;
                int rest = some.Diff.Hunks.Count(h => !some.Hunks.Contains(h));
                left.Add($"{Plural.Of(rest, "change")} of {Relative(full)}");
            }
        }

        if (stage is { } staging)
        {
            return await StageForAgentAsync(vcs, [.. chosen.Where(c => !parts.ContainsKey(c))], parts, staging);
        }

        // With nothing named, what the Commit window holds back stays out as its commit leaves it out, whole in a merge's commit.
        if (paths is null && lines is not { Count: > 0 })
        {
            ProjectSession session = Open();
            await session.HeldBack.ReadAgainAsync(vcs);
            foreach (FileChange change in chosen.ToArray())
            {
                if (await HeldNowAsync(vcs, change) is not { } held)
                {
                    continue;
                }
                if (held is not { Diff: { } diff, Hunks: { } kept } || kept.Count == diff.Hunks.Count)
                {
                    chosen.Remove(change);
                    left.Add($"{Relative(change.Path)} (held back in the Commit window)");
                }
                else
                {
                    partial[change.Path] = new PartialCommit(diff, [.. diff.Hunks.Where(h => !kept.Contains(h))], change.From);
                    left.Add($"{Plural.Of(kept.Count, "change")} of {Relative(change.Path)} (held back in the Commit window)");
                }
            }
        }
        foreach (FileChange change in chosen.Where(c => vcs.GoesInAsStaged(c, partial) && whole.ContainsKey(c.Path)))
        {
            partial[change.Path] = whole[change.Path];
        }
        // A file staged in part goes in as the index holds it, as the Commit window commits it, the rest left.
        left.AddRange(chosen.Where(c => c.Staged == StagedState.Part && vcs.GoesInAsStaged(c, partial)).Select(c => $"{Relative(c.Path)}'s changes not staged"));
        string? first = movesFirst is not null && !amend && (await vcs.LostMovesAsync(chosen, partial)).Count > 0 ? movesFirst : null;
        AgentCall.Say($"Committing {Plural.Of(chosen.Count, "file")}{(first is null ? string.Empty : ", their moves first")}{(push ? " and pushing" : string.Empty)}");
        try
        {
            CommitResult result = await vcs.CommitAsync(chosen, message ?? string.Empty, amend, push, ask: false,
                signing: new CommitSigning(SignOff: vcs.SignOff), partial: partial, movesFirst: first);
            if (!result.Commit.Succeeded)
            {
                throw new InvalidOperationException(chosen.Count == 0 && left.Count > 0
                    ? $"{result.Commit.Message}: {Plural.Listed(left)}"
                    : result.Commit.Message);
            }
            string made = result.Made is { } head ? $"{head.Short} {head.Subject}" : result.Commit.Message;
            if (result.Moves is { } moves)
            {
                made = $"{moves.Short} {moves.Subject} (the moves), then {made}";
            }
            if (left.Count > 0)
            {
                made = $"{made}; left uncommitted: {Plural.Listed(left)}";
            }
            return result.Push switch
            {
                null => made,
                { Succeeded: true } pushed => $"{made}; {pushed.Message}",
                { } refused => throw new InvalidOperationException($"Committed {made}, but the push did not go: {refused.Message}"),
            };
        }
        finally
        {
            AgentCall.Say(null);
        }
    });

    private static async Task<string> StageForAgentAsync(VcsController vcs, IReadOnlyList<FileChange> whole,
        IReadOnlyDictionary<FileChange, PartialCommit> parts, bool stage)
    {
        if (vcs.WhyNotStage([.. whole, .. parts.Keys]) is { } refused)
        {
            throw new ArgumentException(refused);
        }
        List<string> said = [];
        if (whole.Count > 0)
        {
            VcsOutcome outcome = await vcs.StageAsync(whole, stage);
            if (!outcome.Succeeded)
            {
                throw new InvalidOperationException(outcome.Message);
            }
            said.Add(outcome.Message);
        }
        foreach ((FileChange change, PartialCommit chosen) in parts)
        {
            VcsOutcome outcome = stage
                ? await vcs.StageChangesAsync(change.Path, chosen)
                : await vcs.UnstageChangesAsync(change, chosen.Diff, chosen.Hunks);
            if (!outcome.Succeeded)
            {
                throw new InvalidOperationException(outcome.Message);
            }
            said.Add(outcome.Message);
        }
        return said.Count == 0 ? "Nothing to stage" : string.Join("; ", said);
    }

    private async Task<PartialCommit> ChosenChangesAsync(VcsController vcs, FileChange change, string ranges)
    {
        string name = Relative(change.Path);
        if (change.Kind is not (ChangeKind.Modified or ChangeKind.Renamed) || change.Mode is not null || change.Submodule != SubmoduleChange.None
            || await vcs.BinaryChangeAsync(change.Path) is not null)
        {
            throw new ArgumentException($"{name} is {change.Kind.ToString().ToLowerInvariant()}: only a modified text file's changes go in apart; commit it whole with paths");
        }
        string head = (await vcs.KnownHeadAsync(change.Path))?.Text ?? string.Empty;
        TextSnapshot text = window.OpenText(change.Path) ?? new TextDocument(FileText.Load(change.Path)?.Text ?? string.Empty).Snapshot;
        FileDiff diff = await BackgroundWork.Run(() => FileDiff.Compare(head, text));
        (IReadOnlyList<DiffHunk> hunks, string? why) = PartialCommit.Touched(diff, ranges);
        return why is not null ? throw new ArgumentException($"{name}: {why}")
            : new PartialCommit(diff, hunks, change.From);
    }

    [McpServerTool(Name = McpTools.VcsCheckout, Title = "Check out a branch", Destructive = true), Description(
        "Checks out a branch (with create, a new one from HEAD), as the branch menu does; open files take what is on disk " +
        "after. changes: bring (uncommitted changes go along) or stash (put away first, new files too; vcs_stash pops them).")]
    public Task<string> VcsCheckout(string branch, bool create = false, string changes = "bring", CancellationToken cancel = default) => OnUi(cancel, async () =>
    {
        if (changes is not ("bring" or "stash"))
        {
            throw new ArgumentException($"No changes '{changes}'; there are bring and stash", nameof(changes));
        }
        Git repository = await RepositoryAsync(cancel);
        VcsController vcs = window.Vcs;
        if (!create && await repository.RefNamesAsync() is { Count: > 0 } refs
            && !refs.Any(r => r.Name == branch || r.Kind == RefKind.Remote && r.Name.EndsWith($"/{branch}", StringComparison.Ordinal)))
        {
            string[] locals = [.. refs.Where(r => r.Kind == RefKind.Local).Select(r => r.Name)];
            throw new InvalidOperationException($"No branch {branch} is here: create true makes it from HEAD; local branches: {AgentAnswers.Named(locals, "branch", "vcs_log lists every branch's commits")}");
        }
        if (!create && await vcs.WhyNotCheckoutAsync(branch) is { } refused)
        {
            throw new InvalidOperationException(refused);
        }
        AgentCall.Say($"Checking out {branch}");
        try
        {
            EnsureAllSaved();
            await vcs.RefreshAsync();
            StashInfo? stashed = null;
            if (changes == "stash" && vcs.Changes.Count > 0)
            {
                if (vcs.WhyNotStash is { } noStash)
                {
                    throw new InvalidOperationException(noStash);
                }
                VcsOutcome stashOutcome = await vcs.StashAsync($"Before checkout {branch}");
                if (stashOutcome.Problem is { } stashFailed)
                {
                    throw new InvalidOperationException(stashFailed);
                }
                try
                {
                    stashed = (await vcs.StashesAsync()).FirstOrDefault();
                }
                catch (GitUnreadException unread)
                {
                    throw new InvalidOperationException($"The changes are in the stash list, as \"Before checkout {branch}\", and nothing was checked out: {unread.Message}", unread);
                }
            }
            VcsOutcome switched = create ? await vcs.NewBranchAsync(branch) : await vcs.CheckoutAsync(branch);
            if (switched.Problem is { } failed)
            {
                throw new InvalidOperationException(failed);
            }
            return stashed is null ? $"On {vcs.Branch}" : $"On {vcs.Branch}; the changes were stashed as stash@{{0}} ({stashed.Message})";
        }
        finally
        {
            AgentCall.Say(null);
        }
    });

    [McpServerTool(Name = McpTools.VcsStash, Title = "Stash or unstash changes", Destructive = true), Description(
        "Stash Changes and Unstash Changes. action: list (the stashes, newest first, by index and commit), push (every " +
        "uncommitted change, new files too, put away under message, open files saved first), pop or apply (stash index's " +
        "changes back, or commit's wherever it now is; pop drops it after), drop (throw it away).")]
    public Task<IReadOnlyList<StashSummary>> VcsStash(string action = "list", string message = "", int index = 0, string? commit = null,
        CancellationToken cancel = default) => OnUi<IReadOnlyList<StashSummary>>(cancel, async () =>
    {
        if (action is not ("list" or "push" or "pop" or "apply" or "drop"))
        {
            throw new ArgumentException($"No stash action '{action}'; there are list, push, pop, apply and drop", nameof(action));
        }
        if (action == "list" && message.Length > 0)
        {
            throw new ArgumentException("A message names the stash push puts away: give action push, as list (the default) stashes nothing", nameof(message));
        }
        await RepositoryAsync(cancel);
        VcsController vcs = window.Vcs;
        if (action != "list")
        {
            IReadOnlyList<StashInfo> before = await vcs.StashesAsync();
            bool byCommit = !string.IsNullOrEmpty(commit);
            StashInfo? stash = byCommit
                ? before.FirstOrDefault(s => s.Commit.StartsWith(commit!, StringComparison.OrdinalIgnoreCase))
                : before.FirstOrDefault(s => s.Index == index);
            if (action != "push" && stash is null)
            {
                throw new InvalidOperationException(byCommit
                    ? $"No stash in the list has commit {commit}: it was popped or dropped since the list was read, or never was a stash"
                    : string.Create(CultureInfo.InvariantCulture, $"No stash {index}; there are {Numbers.Said(before.Count)}"));
            }
            if (action == "push")
            {
                await vcs.RefreshAsync();
            }
            if ((action == "push" ? vcs.WhyNotStash : action is "pop" or "apply" ? await vcs.WhyNotUnstashAsync(stash!) : null) is { } refused)
            {
                throw new InvalidOperationException(refused);
            }
            EnsureAllSaved();
            VcsOutcome done = action switch
            {
                "push" => await vcs.StashAsync(message),
                "pop" or "apply" => await vcs.UnstashAsync(stash!, action == "pop"),
                "drop" => await vcs.DropStashAsync(stash!),
                _ => throw new ArgumentException($"No stash action '{action}'; there are list, push, pop, apply and drop", nameof(action)),
            };
            if (done.Problem is { } failed)
            {
                throw new InvalidOperationException(failed);
            }
        }
        return [.. (await vcs.StashesAsync()).Select(s => new StashSummary(s.Index, GitHashes.Short(s.Commit), s.Message, s.Time.ToString("O", CultureInfo.InvariantCulture)))];
    });

    [McpServerTool(Name = McpTools.VcsResolve, Title = "Resolve a conflict", Destructive = true), Description(
        "Resolves a file in conflict (vcs_status lists them): take yours or theirs, that side's version whole (a side that " +
        "deleted it deletes it), or give text, the merged file to write; then marks it resolved.")]
    public Task<string> VcsResolve(string path, string? take = null, string? text = null, CancellationToken cancel = default) => OnUi(cancel, async () =>
    {
        await RepositoryAsync(cancel);
        VcsController vcs = window.Vcs;
        await vcs.RefreshAsync();
        string full = ResolveChange(Named(path));
        GitConflict conflict = vcs.Conflicts.FirstOrDefault(c => PathNames.Same(c.Path, full))
            ?? throw new ArgumentException(vcs.Conflicts.Count == 0
                ? "No file is in conflict"
                : $"{Relative(full)} is not in conflict; {string.Join(", ", vcs.Conflicts.Select(c => Relative(c.Path)))} are");
        VcsOutcome done = (take, text) switch
        {
            ("yours" or "theirs", null) => await vcs.AcceptAsync([conflict], yours: take == "yours"),
            (null, { } merged) => await vcs.ResolveAsync(full, merged),
            _ => throw new ArgumentException("Give take (yours or theirs) or text, the merged file, not both"),
        };
        if (done.Problem is { } failed)
        {
            throw new InvalidOperationException(failed);
        }
        int left = vcs.Conflicts.Count;
        return left == 0 ? $"{Relative(full)} resolved; no conflicts are left"
            : $"{Relative(full)} resolved; {Plural.Of(left, "file")} {(left == 1 ? "is" : "are")} still in conflict";
    });

    // Terminal

    private static readonly ConditionalWeakTable<TerminalSession, SemaphoreSlim> TerminalTurns = new();

    [McpServerTool(Name = McpTools.TerminalRun, Title = "Run in the terminal", Destructive = true), Description(
        "Types a command into the agents' own Agent Shell tab in the Terminal tool window (started if needed, behind the " +
        "person's tab) and presses Enter, waiting up to waitSeconds for the shell to prompt again and returning what it printed, " +
        "saying so if the command still runs.")]
    public Task<string> TerminalRun(string command, int waitSeconds = 15, CancellationToken cancel = default) => OnUi(cancel, async () =>
    {
        await OpenedAsync(cancel);
        (TerminalSession shell, SemaphoreSlim turn) = await TerminalTurnAsync(cancel);
        try
        {
            return await TypedTerminalAsync(shell, command, waitSeconds, cancel);
        }
        finally
        {
            AgentCall.Say(null);
            turn.Release();
        }
    });

    private async Task<(TerminalSession Shell, SemaphoreSlim Turn)> TerminalTurnAsync(CancellationToken cancel)
    {
        while (true)
        {
            TerminalSession shell = await AgentShellAsync(cancel);
            SemaphoreSlim turn = TerminalTurns.GetValue(shell, _ => new SemaphoreSlim(1, 1));
            if (!turn.Wait(0))
            {
                AgentCall.Current?.Waits("Waiting for an earlier command in the terminal to finish");
                await turn.WaitAsync(cancel);
                AgentCall.Current?.Waited(shell.IsRunning ? "its turn" : "the terminal ended");
            }
            if (shell.IsRunning)
            {
                return (shell, turn);
            }
            turn.Release();
        }
    }

    private async Task<TerminalSession> AgentShellAsync(CancellationToken cancel)
    {
        TerminalPanel panel = window.TerminalPanel;
        TerminalSession? had = panel.AgentShell;
        Task<(TerminalSession Shell, string? Problem)> ready = panel.AgentShellAsync(show: !Beside, window.WorkspaceGeneration);
        if (panel.AgentShell != had)
        {
            window.ToolDock.ShowBehind(ToolWindowIds.Terminal);
        }
        bool waits = !ready.IsCompleted;
        if (waits)
        {
            AgentCall.Current?.Waits("Waiting for the Agent Shell's shell to start and prompt");
        }
        (TerminalSession shell, string? problem) = await ready.WaitAsync(cancel);
        if (waits)
        {
            AgentCall.Current?.Waited(problem ?? "prompted");
        }
        return problem is null ? shell : throw new InvalidOperationException(problem);
    }

    private static async Task<string> TypedTerminalAsync(TerminalSession shell, string command, int waitSeconds, CancellationToken cancel)
    {
        TerminalScreen screen = shell.Screen;
        long before = screen.ScreenTop + screen.CursorRow;
        string prompt = TerminalPanel.Prompt(screen);
        int version = screen.Version;
        shell.Write(command + "\r");
        TimeSpan limit = TimeSpan.FromSeconds(Math.Clamp(waitSeconds, 1, 600));
        AgentCall.Say($"Waiting up to {Durations.Said(limit)} for the terminal's command to finish");
        long began = Stopwatch.GetTimestamp();
        long last = began;
        long looked = began;
        bool answered = false;
        bool ended = false;
        while (!ended && Stopwatch.GetElapsedTime(began) < limit && shell.IsRunning)
        {
            await Task.Delay(100, cancel);
            if (screen.Version != version)
            {
                version = screen.Version;
                last = Stopwatch.GetTimestamp();
                answered = true;
                continue;
            }
            string now = TerminalPanel.Prompt(screen);
            if (!answered || screen.ScreenTop + screen.CursorRow <= before || now.Trim().Length == 0)
            {
                continue;
            }
            TimeSpan quiet = Stopwatch.GetElapsedTime(last);
            if (prompt.Length > 0 && now == prompt)
            {
                ended = quiet > TimeSpan.FromMilliseconds(200);
            }
            else if (quiet > TimeSpan.FromSeconds(2) && Stopwatch.GetElapsedTime(looked) > TimeSpan.FromSeconds(1) && shell.ProcessId is int id)
            {
                looked = Stopwatch.GetTimestamp();
                ended = await BackgroundWork.Run(() => DotnetProcesses.ShellInFront(id), cancel) == true;
            }
        }
        // A line wider than the terminal comes whole, its rows joined where it wrapped.
        List<string> lines = [.. screen.TextOf(Math.Max(before, screen.FirstLine), screen.ScreenTop + screen.CursorRow).Select(l => l.TrimEnd())];
        string printed = string.Join('\n', lines).TrimEnd();
        (string shown, int left) = AgentAnswers.LastLines(printed, AgentAnswers.MostCharacters - WordsRoom);
        string output = left == 0 ? shown : $"{AgentAnswers.More(left, "line", AgentAnswers.RunAgain)}\n{shown}";
        return ended || !shell.IsRunning
            ? output
            : $"{output}\nStill running after {Durations.Said(limit)}: {McpTools.Output} of terminal shows what it prints from here, and the next {McpTools.TerminalRun}'s line goes to it";
    }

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

    [McpServerTool(Name = McpTools.SettingsSet, Title = "Change settings", Destructive = true), Description(
        "Changes settings as Settings' OK does: changes maps each settings.json name settings lists to a JSON value of its kind " +
        "({\"editorFontSize\": 15, \"theme\": \"Dark\"}): numbers are brought into range, choices matched by name, objects merged. " +
        "Anything Settings lacks or refuses is refused, changing nothing. mcpServer, agentFolders, agentTools, checkForUpdates and the settings naming a program (terminalShell, javaLanguageServer…) are the " +
        "person's alone and always refused. Returns each setting as it was and is now.")]
    public Task<IReadOnlyList<SettingChange>> SetSettings(
        Dictionary<string, JsonElement> changes,
        CancellationToken cancel = default) => OnUi<IReadOnlyList<SettingChange>>(cancel, () =>
    {
        if (changes is not { Count: > 0 })
        {
            throw new ArgumentException("Name at least one setting to change, with its new value; settings lists them");
        }
        AppSettings before = window.SettingsKept.Value;
        JsonObject was = SettingsNode(Declared.InForce(before));
        List<string> named = [];
        AppSettings asked = AskedSettings(before, changes, named);
        if (Declared.All.Select(s => s.Refused(before, asked)).FirstOrDefault(r => r is not null) is { } refused)
        {
            throw new ArgumentException($"{refused}; Settings refuses it too, and nothing changed");
        }
        window.SettingsKept.Apply(before, asked);
        AppSettings after = window.SettingsKept.Value;
        JsonObject now = SettingsNode(after);
        JsonObject shown = SettingsNode(Declared.InForce(after));
        JsonObject wanted = SettingsNode(asked);
        return Task.FromResult<IReadOnlyList<SettingChange>>([.. named.Distinct(StringComparer.Ordinal).Select(name =>
        {
            (double Min, double Max)? range = SettingRange(name, SettingProperties[name]);
            string? note = JsonNode.DeepEquals(now[name], wanted[name]) ? null
                : range is { } bounds ? string.Create(CultureInfo.InvariantCulture, $"brought into its range, {bounds.Min} to {bounds.Max}")
                : "set back to what Settings allows";
            note ??= now[name] is null && shown[name] is not null ? "the theme's until set; null follows the theme again" : null;
            return new SettingChange(name, JsonSerializer.SerializeToElement(was[name]), JsonSerializer.SerializeToElement(shown[name]), note);
        })]);
    });

    private static readonly IReadOnlyDictionary<string, PropertyInfo> SettingProperties = typeof(AppSettings)
        .GetProperties(BindingFlags.Public | BindingFlags.Instance)
        .Where(p => p.CanRead && p.GetIndexParameters().Length == 0)
        .ToDictionary(p => JsonNamingPolicy.CamelCase.ConvertName(p.Name), p => p, StringComparer.Ordinal);

    private static JsonObject SettingsNode(AppSettings settings) => (JsonObject)JsonSerializer.SerializeToNode(settings, StateFile.Options)!;

    private static AppSettings SettingsOf(JsonObject node) => node.Deserialize<AppSettings>(StateFile.Options) ?? new AppSettings();

    private static AppSettings AskedSettings(AppSettings before, Dictionary<string, JsonElement> changes, List<string> named)
    {
        JsonObject next = SettingsNode(before);
        foreach ((string given, JsonElement value) in changes)
        {
            string name = SettingProperties.Keys.FirstOrDefault(k => k == given)
                ?? SettingProperties.Keys.FirstOrDefault(k => k.Equals(given, StringComparison.OrdinalIgnoreCase))
                ?? throw new ArgumentException($"Settings has no setting {given}; the settings tool lists those it has");
            PropertyInfo property = SettingProperties[name];
            if (AppSettings.PersonsAlone(property.Name, name) is { } persons)
            {
                throw new InvalidOperationException($"{persons}; nothing changed");
            }
            next[name] = SettingValue(name, property, next[name], value);
            named.Add(name);
        }
        return SettingsOf(next);
    }

    private static string SettingKind(PropertyInfo property)
    {
        Type type = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
        return type == typeof(bool) ? "boolean"
            : type == typeof(int) ? "integer"
            : type == typeof(double) ? "number"
            : type == typeof(string) ? "text"
            : type.IsEnum ? "choice"
            : "object";
    }

    private static (double Min, double Max)? SettingRange(string name, PropertyInfo property)
    {
        Type type = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
        if (type != typeof(int) && type != typeof(double))
        {
            return null;
        }
        double low = Probe(int.MinValue);
        double high = Probe(int.MaxValue);
        return low == int.MinValue && high == int.MaxValue ? null : (low, high);

        double Probe(int value)
        {
            JsonObject node = SettingsNode(new AppSettings());
            node[name] = value;
            return Convert.ToDouble(property.GetValue(SettingsOf(node).Clamped()), CultureInfo.InvariantCulture);
        }
    }

    private static JsonNode? SettingValue(string name, PropertyInfo property, JsonNode? current, JsonElement value)
    {
        Type type = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
        JsonNode? given = JsonNode.Parse(value.GetRawText());
        if (type.IsEnum)
        {
            return value.ValueKind == JsonValueKind.String && Enum.TryParse(type, value.GetString(), ignoreCase: true, out object? chosen) && Enum.IsDefined(type, chosen!)
                ? JsonValue.Create(Enum.GetName(type, chosen!))
                : throw new ArgumentException($"{name} is one of {string.Join(", ", Enum.GetNames(type))}, not {value.GetRawText()}");
        }
        if (current is JsonObject members && given is JsonObject changed)
        {
            JsonObject merged = (JsonObject)members.DeepClone();
            foreach ((string member, JsonNode? to) in changed)
            {
                merged[member] = to?.DeepClone();
            }
            given = merged;
        }
        try
        {
            if (given is null && property.PropertyType.IsValueType && Nullable.GetUnderlyingType(property.PropertyType) is null)
            {
                throw new JsonException();
            }
            _ = given.Deserialize(property.PropertyType, StateFile.Options);
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or FormatException or NotSupportedException)
        {
            throw new ArgumentException($"{name} takes {(SettingKind(property) is "integer" or "object" ? "an" : "a")} {SettingKind(property)}, not {value.GetRawText()}", error);
        }
        return given;
    }

    private static readonly HashSet<string> UntrustedActions = new(StringComparer.Ordinal)
    {
        EditorActions.Build,
        EditorActions.BuildModule,
        EditorActions.Rebuild,
        EditorActions.Clean,
        EditorActions.Package,
        EditorActions.ReloadProject,
        EditorActions.ExecuteBuildTask,
        EditorActions.RunTests,
        AppActions.RunTestsWithCoverage,
        EditorActions.Run,
        AppActions.RunAnotherCopy,
        AppActions.DebugAnotherCopy,
        EditorActions.Debug,
        EditorActions.DebugAttach,
        EditorActions.Rerun,
        EditorActions.RunWithHotReload,
        AppActions.Profile,
        AppActions.ProfileHere,
        AppActions.AttachProfiler,
        AppActions.NewTerminalSession,
        AppActions.ShowTerminal,
        // As container_exec and container_action are.
        AppActions.ContainerPause,
        AppActions.ContainerPull,
        AppActions.ContainerPrune,
        AppActions.ContainerScale,
        AppActions.ContainerShell,
        AppActions.ComposeUp,
        AppActions.ComposeDown,
    };

    [McpServerTool(Name = McpTools.IdeAction, Title = "Run an IDE action", Destructive = true), Description(
        "Runs an IDE action by its id (wayfarer.build.module, app.vcs.push...; ide_actions lists them) as its shortcut would, " +
        "waits for any work it begins and says what it came to, or why it cannot run; one a tool does is refused, naming the " +
        "tool. Trusting a folder is the person's alone; actions that execute workspace code are refused while the folder is untrusted.")]
    public Task<string> IdeAction(string action, string? input = null, CancellationToken cancel = default) => OnUi(cancel, async () =>
    {
        string canonicalId = AppActions.Now(action);
        if (McpTools.Covered.TryGetValue(canonicalId, out string? tool))
        {
            throw new InvalidOperationException(CoveredBy(action, tool));
        }
        if (input is not null)
        {
            throw new InvalidOperationException($"{action} takes no input");
        }
        if (canonicalId == AppActions.TrustFolder)
        {
            throw new InvalidOperationException("Trusting a folder is the person's alone: an agent cannot run Trust Project");
        }
        if (window.Session is { IsTrusted: false } && UntrustedActions.Contains(canonicalId))
        {
            throw new InvalidOperationException(Refusals.Untrusted);
        }
        ActionRegistry registry = window.Actions.Registry;
        IdeAction? named = registry[action];
        if (named is null)
        {
            throw new ArgumentException($"No action is called {action}: ide_actions lists them, a query narrowing it to those whose id, name or group holds it", nameof(action));
        }
        if (named.Group.Equals("Git", StringComparison.OrdinalIgnoreCase) && window.Vcs.Repository is not null)
        {
            await window.Vcs.RefreshAsync();
        }
        if (window.UnsavedLeftBy(canonicalId) is { } unsaved)
        {
            throw new InvalidOperationException(unsaved);
        }
        AgentCall.Follow(registry.Work, named.WorkId);
        Hearing heard = ActionWork.Hear();
        List<string> unanswered = [];
        using IDisposable? asking = !window.AgentsUnattended ? null : Avalonia.Controls.Window.WindowOpenedEvent.AddClassHandler<Avalonia.Controls.Window>((opened, _) =>
        {
            if (opened != window && ActionWork.Heard == heard)
            {
                unanswered.Add(opened.Title ?? "a dialog");
                UiThread.Post(opened.Close);
            }
        }, handledEventsToo: true);
        string? why;
        string? keysRefused;
        try
        {
            using AgentAsks.ActionScope act = AgentAsks.Act();
            why = registry.Run(action);
            keysRefused = act.Refused;
        }
        finally
        {
            heard.Ran();
        }
        if (keysRefused is not null)
        {
            throw new InvalidOperationException(keysRefused);
        }
        if (why is not null)
        {
            throw new InvalidOperationException($"{action} did not run: {why}");
        }
        await heard.DoneAsync(cancel);
        if (unanswered.Count > 0)
        {
            throw new InvalidOperationException($"{action} asked in {string.Join(", ", unanswered)}, which nobody is at this IDE to answer: it was closed unanswered"
                + (heard.Outcome is { } then ? $"; {then.Said}" : string.Empty));
        }
        return heard.Outcome switch
        {
            { Failed: true } failed => throw new InvalidOperationException(failed.Said),
            { } came => came.Said,
            null => $"Ran {action}",
        };
    });

    /// <summary>Why ide_action refuses an action a tool does (<see cref="McpTools.Covered"/>): the tool to call instead.</summary>
    public static string CoveredBy(string action, string tool) => $"{action} is the {tool} tool's to do: call {tool}";

    [McpServerTool(Name = McpTools.IdeActions, Title = "The IDE's actions", ReadOnly = true), Description(
        "Every action of the IDE's menus and Find Action that ide_action runs (none a tool does), as id: name [group] (shortcut " +
        "on this platform), (on) or (off) for one that turns something on and off, and why one cannot run here now.")]
    public Task<CallToolResult> IdeActions(
        [Description("Only those whose id, name or group holds it (\"rebase\", \"Git\")")] string? query = null,
        CancellationToken cancel = default) => OnUi(cancel, () =>
    {
        ActionRegistry registry = window.Actions.Registry;
        ActionContext context = registry.Context();
        List<string> lines = [.. registry.All
            .Where(a => !McpTools.Covered.ContainsKey(a.Id))
            .Where(a => query is null || a.Id.Contains(query, StringComparison.OrdinalIgnoreCase) || a.Title.Contains(query, StringComparison.OrdinalIgnoreCase)
                || a.Group.Contains(query, StringComparison.OrdinalIgnoreCase))
            .Select(a =>
            {
                string line = $"{a.Id}: {a.Title} [{a.Group}]";
                if (registry.Shortcut(a.Id) is { Length: > 0 } keys)
                {
                    line += $" ({keys})";
                }
                if (a.IsChecked?.Invoke(context) is { } on)
                {
                    line += on ? " (on)" : " (off)";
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

    /// <summary>How much of the change the Commit window holds back: part or whole; null, and not said, for none, as of a commit's changes.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Held { get; init; }
}

/// <summary>A commit as vcs_log lists it.</summary>
public sealed record VcsCommit(string Hash, string Subject, string Author, string Date, IReadOnlyList<string> Refs)
{
    public IReadOnlyList<VcsChange>? Changes { get; init; }

    public string? More { get; init; }
}

/// <summary>A stash entry as vcs_stash lists it.</summary>
public sealed record StashSummary(int Index, string Commit, string Message, string Time);

/// <summary>The settings as an agent reads them: whether they are the person's, and each setting.</summary>
public sealed record SettingsInfo(bool Kept, IReadOnlyList<SettingInfo> Settings);

/// <summary>A setting by its name in settings.json: its value and its kind.</summary>
public sealed record SettingInfo(string Name, JsonElement Value, string Kind);

/// <summary>One changed setting returned by settings_set.</summary>
public sealed record SettingChange(string Name, JsonElement Was, JsonElement Now, string? Note);
