// Its tools written over Wayfarer; OnUi, Numbered, Size and Room from Passenger 91ab762a src/Passenger.App/Mcp/PassengerTools.cs, MIT (notices/Passenger/LICENSE).
// Taken from v0.5.1 (018932bc) across WayfarerTools*.cs: RefusalWords (#2784), ide_action's CoveredBy and ide_actions' (on)/(off)
// (#2770, #2083), a file's diagnostics by place (#2778), callers at each call in order (#2764), symbol_info in a .gitignore and
// a .gitattributes (#2169), and a terminal line read whole (TerminalScreen.TextOf). The rest of upstream's change is .NET's,
// Godot's, Unity's or the move of its words to Words.
using System.ComponentModel;
using System.Globalization;
using System.Text;
using System.Text.Json.Serialization;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Passenger.Core;
using Passenger.Text;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App.Mcp;

/// <summary>Wayfarer's tools for an agent, over the Model Context Protocol, written over the window's own session, editor and
/// language servers with Passenger's tool names, parameters and answers (Passenger's are built on Roslyn and MSBuild, so
/// only their shape carries over): the window's workspace, the Java and Kotlin servers' knowledge of the code, Git, the
/// settings and the IDE itself, each run on the UI thread as the window's own commands are. Lines and columns count from
/// one, as an editor shows them; a relative path is the open folder's. A tool not ReadOnly says whether it is Destructive:
/// a person's window asks before an agent's call of one that is not declared harmless. <paramref name="connection"/> is the
/// agent's, through which a person's window asks before the agent replaces its folder.</summary>
public sealed partial class WayfarerTools(EditorWindow window, AgentConnection? connection = null)
{
    /// <summary>The variable that gives <see cref="ServerLimit"/> in milliseconds.</summary>
    public const string ServerLimitVariable = McpNames.ServerLimitVariable;

    /// <summary>How long a code tool waits for the folder's import and its language server to be ready for its question
    /// before it refuses: 2 minutes, made longer on a slower machine as the IDE's other waits on what it started are
    /// (<see cref="Waits"/>), or what <see cref="ServerLimitVariable"/> gives; a value there that is no whole number of
    /// milliseconds above 0 is fatal.</summary>
    public static TimeSpan ServerLimit => EnvironmentValues.Milliseconds(ServerLimitVariable, Waits.Of(TimeSpan.FromSeconds(120)));

    /// <summary>How an answer begins when a tool met a fault of the IDE's own, never one of the refusals an agent can act on.</summary>
    public const string Faulted = "Wayfarer failed: ";

    /// <summary>What of <see cref="AgentAnswers.MostCharacters"/> is kept for the words saying what an answer left out.</summary>
    private const int WordsRoom = 1_000;

    /// <summary>Whether the agent is attached to a person's window, beside the person.</summary>
    private bool Beside => connection is { Attached: true };

    // Workspace and editor

    [McpServerTool(Name = McpTools.Open, Title = "Open a folder or file", Destructive = false), Description(
        "Opens a folder (a Maven or Gradle project, or any directory) as the workspace, or a file in the editor (its folder " +
        "first if none is open), its caret at line and column if given, before that column's character. Opening another folder " +
        "in a person's window asks them first, and is refused while a file open has unsaved changes. Returns the workspace.")]
    public Task<Workspace> Open(string path, int? line = null, int? column = null, CancellationToken cancel = default) => OnUi(cancel, async () =>
    {
        string full = Named(path);
        if (Directory.Exists(full))
        {
            if (window.Folder is not { } open || !PathNames.Same(open, full))
            {
                await OpenFolderAsync(full, cancel);
            }
        }
        else if (File.Exists(full))
        {
            if (window.Folder is null)
            {
                await OpenFolderAsync(Path.GetDirectoryName(full)!, cancel);
            }
            string file = Resolve(full);
            try
            {
                window.OpenSource(file);
            }
            catch (InvalidDataException)
            {
                throw new InvalidOperationException($"{Relative(file)} is a binary file, which the editor does not open");
            }
            if (line is int l)
            {
                window.NavigateTo(file, new TextPosition(Math.Max(0, l - 1), Math.Max(0, (column ?? 1) - 1)));
            }
        }
        else
        {
            throw new FileNotFoundException($"No folder or file at {full}");
        }
        return Held(await WorkspaceNowAsync(cancel));
    });

    /// <summary>Opens <paramref name="folder"/> in the window, in place of the one open: a person's window asks them first.</summary>
    private async Task OpenFolderAsync(string folder, CancellationToken cancel)
    {
        // Refused before the person is asked, and asked again as the tabs close (EditorWindow.OpenWorkspaceAsync).
        if (window.UnsavedForAgent(folder) is { } unsaved)
        {
            throw new InvalidOperationException(unsaved);
        }
        if (Beside && !window.AgentsUnattended && window.Folder is { } replacing)
        {
            AgentConnection.WorkspaceMark started = connection!.Mark(window);
            string agent = connection.Agent;
            AgentCall.Current?.Waits($"Waiting for the person at {AgentConnection.Where(window)} to let {agent} open {folder} (at most {AgentConnection.Limit(window)})");
            Admission said = await window.AllowAgentOpenAsync(agent, folder, replacing, cancel);
            AgentCall.Current?.Waited(said.ToString());
            cancel.ThrowIfCancellationRequested();
            if (!connection.StillAt(window, started))
            {
                throw new InvalidOperationException(AgentConnection.FolderChanged(replacing));
            }
            if (said != Admission.Allowed)
            {
                throw new InvalidOperationException(said switch
                {
                    Admission.NotAllowed => $"The person at {AgentConnection.Where(window)} did not let {agent} open {folder} in place of {replacing}. Ask them, or work in {replacing}.",
                    Admission.FolderChanged => AgentConnection.FolderChanged(replacing),
                    _ => $"Nobody at {AgentConnection.Where(window)} answered within {AgentConnection.Limit(window)} whether {agent} may open {folder} in place of {replacing}. A later call asks again.",
                });
            }
        }
        await window.OpenForAgentAsync(folder, connection, cancel);
    }

    [McpServerTool(Name = McpTools.RequestFullAccess, Title = "Ask for every tool", Destructive = false), Description(
        "On a person's window, asks them once to let every tool go on without a question at each call: until the agent disconnects " +
        "or the window opens another folder, for any agent until the window closes, or always in the folder, and answers which; denied, a later request is refused unasked, each tool still asking.")]
    public Task<string> RequestFullAccess(CancellationToken cancel = default) => OnUi(cancel, async () =>
    {
        (string said, bool refused) = connection is null
            ? (AgentConnection.NothingAsks, false)
            : await connection.AllowEveryToolAsync(window, AgentCall.Current, cancel);
        cancel.ThrowIfCancellationRequested();
        return refused ? throw new InvalidOperationException(said) : said;
    });

    [McpServerTool(Name = McpTools.Workspace, Title = "The workspace", ReadOnly = true), Description(
        "The open folder, its build system (Maven, Gradle or IntelliJ) and modules (each with its folder and source roots, and older where they are an earlier import's), the " +
        "run configurations as the toolbar lists them (Gradle's saved ones with their task, then each module's main classes; " +
        "the one Run starts marked chosen), whether the folder is trusted, the import's and the language servers' " +
        "state, and the open files (unsaved marked) with the active one and its caret. within is a folder of the workspace asked about.")]
    public Task<Workspace> GetWorkspace(string? within = null, CancellationToken cancel = default) => OnUi(cancel, async () =>
    {
        _ = WithinPath(within);
        return Held(await WorkspaceNowAsync(cancel));
    });

    /// <summary>Called once the disk was asked which source folders are there: a seam for tests.</summary>
    internal static Func<Task>? WorkspaceLooked { get; set; }

    /// <summary>The workspace as the window has it, once the folder it opens is open.</summary>
    private async Task<Workspace> WorkspaceNowAsync(CancellationToken cancel)
    {
        await OpenedAsync(cancel);
        ProjectSession? session = window.Session;
        WorkspaceSnapshot? snapshot = session?.Snapshot;
        IReadOnlyList<SelectedBuild> builds = session?.Linked.Builds ?? [];
        IReadOnlyList<ModuleInfo> Modules(Func<string, bool> there)
        {
            string? open = window.Folder;
            return [.. builds.SelectMany(build => build.Snapshot.Modules.Select(m => new ModuleInfo(EditorWindow.Said(build, m), Relative(m.Root, open),
                [.. m.SourceRoots.Where(r => there(r.Path)).Select(r => $"{Relative(r.Path, open)} ({SourceKind(r.Kind)})").Distinct(StringComparer.Ordinal)])
            {
                Older = build.Snapshot.Retained.Contains(m.Key) ? "of an earlier import: the module could not be read now" : null,
            }))];
        }
        IReadOnlyList<ModuleInfo> modules;
        for (int tries = 0; ; tries++)
        {
            // Which of the folders are there is asked of the disk, off the window's thread.
            HashSet<string> there = await Task.Run(() => builds.SelectMany(build => build.Snapshot.Modules).SelectMany(m => m.SourceRoots).Select(r => r.Path).Distinct(StringComparer.Ordinal).Where(Directory.Exists).ToHashSet(StringComparer.Ordinal), cancel);
            await (WorkspaceLooked?.Invoke() ?? Task.CompletedTask);
            // All that is told is of one model, the one there is: where it was read again meanwhile, or another folder opened, it is asked again.
            IReadOnlyList<SelectedBuild> now = window.Session?.Linked.Builds ?? [];
            bool same = window.Session == session && now.Select(build => build.Snapshot).SequenceEqual(builds.Select(build => build.Snapshot), ReferenceEqualityComparer.Instance);
            (session, snapshot, builds) = (window.Session, window.Session?.Snapshot, now);
            if (same || tries == 2)
            {
                // Of a model that is another each time every folder is listed, there or not.
                modules = Modules(same ? there.Contains : _ => true);
                break;
            }
        }
        IReadOnlyList<string> runs = window.AgentRunConfigurations();
        return new Workspace(
            window.Folder,
            snapshot?.BuildSystem.ToString(),
            modules,
            runs,
            [.. window.OpenFiles().Select(f => f.Modified ? $"{Relative(f.Path)} (unsaved)" : Relative(f.Path))],
            window.SourcePath is { } shown ? Relative(shown) : null)
        {
            Trust = session is null ? null : session.IsTrusted ? "trusted"
                : $"{WorkspaceTrust.Untrusted.English}: no import, no language server and no build until the person trusts it (Trust Project)",
            Import = session is null ? null : session.IsImporting ? "importing"
                : session.WhyNoBuild is not null ? "none: the folder has no build of its own, only builds linked in it"
                : snapshot is null ? "not read: the import failed, or the folder is not trusted"
                : session.IsStale ? "stale: the build files changed since the last import that read them" : "read",
            Builds = session is not { Linked.HasLinks: true } ? null
                : [.. session.Linked.Standings.Select(build => new BuildInfo(build.Called, Relative(build.Root, window.Folder), build.System?.ToString(), build.State, build.Reason))],
            LanguageServers = session is null ? null : window.LanguageServerStates(),
            Caret = window.Caret is { } caret ? $"{caret.Line}:{caret.Column}" : null,
        };
    }

    /// <summary>Waits for the folder the window opens, if it opens one.</summary>
    private async Task OpenedAsync(CancellationToken cancel)
    {
        if (!window.WorkspaceOpened.IsCompleted)
        {
            AgentCall.Say($"Waiting for {window.Folder ?? "the folder"} to open");
            await window.WorkspaceOpened.WaitAsync(cancel);
            AgentCall.Say(null);
        }
    }

    /// <summary>A source root's kind, as workspace says it.</summary>
    private static string SourceKind(JvmSourceKind kind) => kind switch
    {
        JvmSourceKind.MainJava => "Java",
        JvmSourceKind.MainKotlin => "Kotlin",
        JvmSourceKind.TestJava => "Java tests",
        JvmSourceKind.TestKotlin => "Kotlin tests",
        JvmSourceKind.MainResources => "resources",
        JvmSourceKind.TestResources => "test resources",
        _ => "generated",
    };

    /// <summary>workspace's answer held within <see cref="AgentAnswers.MostCharacters"/>: its modules, run configurations and
    /// open files whole where they fit; else each list's first entries, the rest said in more.</summary>
    private static Workspace Held(Workspace answered)
    {
        if (Size(answered) <= AgentAnswers.MostCharacters)
        {
            return answered;
        }
        int share = Math.Max(0, Room(answered with { Modules = [], RunConfigurations = [], OpenFiles = [] }) / 3);
        int modules = AgentAnswers.Fitting(answered.Modules, Size, share);
        int runs = AgentAnswers.Fitting(answered.RunConfigurations, Size, share);
        int files = AgentAnswers.Fitting(answered.OpenFiles, Size, share);
        List<string> left = [];
        void Left(int count, int kept, string noun)
        {
            if (kept < count)
            {
                left.Add($"{Numbers.Said(count - kept)} more {Plural.Noun(count - kept, noun)}");
            }
        }
        Left(answered.Modules.Count, modules, "module");
        Left(answered.RunConfigurations.Count, runs, "run configuration");
        Left(answered.OpenFiles.Count, files, "open file");
        return answered with
        {
            Modules = [.. answered.Modules.Take(modules)],
            RunConfigurations = [.. answered.RunConfigurations.Take(runs)],
            OpenFiles = [.. answered.OpenFiles.Take(files)],
            More = $"{Plural.Listed(left)} left out",
        };
    }

    [McpServerTool(Name = McpTools.SaveAll, Title = "Save every file", Destructive = true), Description(
        "Saves every open file with unsaved changes.")]
    public Task<string> SaveAll(CancellationToken cancel = default) => OnUi(cancel, () =>
    {
        (int total, IReadOnlyList<(string Path, string Why)> failed) = window.SaveAllForAgent();
        if (failed.Count > 0)
        {
            string names = string.Join(", ", failed.Select(f => $"{Relative(f.Path)} ({f.Why})"));
            throw new InvalidOperationException($"Saved {Numbers.Said(total - failed.Count)} of {Numbers.Said(total)} files; not saved: {names}");
        }
        return Task.FromResult(total == 0 ? "Nothing to save" : $"Saved {Plural.Of(total, "file")}");
    });

    [McpServerTool(Name = McpTools.Edit, Title = "Edit a file", Destructive = true), Description(
        "Replaces text in one file as the editor does: oldText exactly as the file has it (case, spaces and indentation; lines " +
        "joined by \\n), found once (every time with all), becomes newText (empty deletes it), as one Undo step, opening its tab " +
        "behind the person's without moving their caret, and saved. Returns where it changed and those lines as they are now, " +
        "numbered as editor_text's. Text not there, or there more than once without all, changes nothing and says so.")]
    public Task<string> Edit(
        string path,
        string oldText,
        string newText,
        bool all = false,
        CancellationToken cancel = default) => OnUi(cancel, () =>
    {
        if (string.IsNullOrEmpty(oldText))
        {
            throw new ArgumentException("Give oldText, the text to replace as the file has it; to add text, give the line before it as oldText and that line with the new text after it as newText");
        }
        string full = ResolveChange(Named(path));
        if (Directory.Exists(full))
        {
            throw new ArgumentException($"{Relative(full)} is a folder, not a file");
        }
        if (!File.Exists(full) && window.OpenText(full) is null)
        {
            throw new FileNotFoundException($"No file at {full}");
        }
        Shell.Workspace.OpenDocument document;
        try
        {
            document = window.OpenDocumentBehind(full);
        }
        catch (InvalidDataException)
        {
            throw new InvalidOperationException($"{Relative(full)} is a binary file, with no text to edit");
        }
        string name = Relative(document.Path);
        if (document.Text.IsReadOnly)
        {
            throw new InvalidOperationException($"{name} is read-only, so nothing changed");
        }
        // One the person has not changed is edited as the disk has it now, rather than as it was when it was opened.
        document.Reload();
        TextSnapshot text = document.Text.Snapshot;
        string eol = document.Text.LineEnding;
        // A file's breaks can differ, and editor_text shows them alike: a line is found whichever ends it.
        List<TextRange> found = [.. LineEndings.Occurrences(text, oldText)];
        if (found.Count == 0)
        {
            throw new InvalidOperationException($"{name} has no \"{AgentAnswers.Cut(oldText, 121)}\" as written (case, spaces and line breaks included), so nothing changed; editor_text shows the file as the editor has it");
        }
        if (found.Count > 1 && !all)
        {
            int[] lines = [.. found.Select(o => text.GetLineFromOffset(o.Start) + 1).Distinct()];
            throw new InvalidOperationException($"{name} has \"{AgentAnswers.Cut(oldText, 121)}\" {Numbers.Said(found.Count)} times (lines {string.Join(", ", lines.Take(10))}{(lines.Length > 10 ? ", …" : string.Empty)}), so nothing changed: give more of the text around the one to change, or all true for every one");
        }
        List<TextEdit> edits = [.. found.Select(o => new TextEdit(o.Start, o.Length, LineEndings.Through(text.GetText(o), newText ?? string.Empty, eol)))];
        window.ApplyEditsAsOneUndo(document, edits);
        (string? refused, string? converted) = window.SaveDocumentForAgent(document);
        if (refused is not null && window.AnswersForWorktree && !document.IsModified)
        {
            throw new InvalidOperationException($"{name} was not changed: it could not be saved, {refused}");
        }
        string saved = refused is not null ? $"not saved: {refused}"
            : converted is not null ? $"saved ({converted})"
            : "saved";
        TextSnapshot after = document.Text.Snapshot;
        List<(int First, int Last)> spans = [];
        int moved = 0;
        foreach (TextEdit edit in edits)
        {
            int start = edit.Start + moved;
            moved += edit.Text.Length - edit.Length;
            int first = after.GetLineFromOffset(start);
            int last = after.GetLineFromOffset(Math.Min(after.Length, start + edit.Text.Length));
            spans.Add((first, last));
        }
        const int mostEditLines = 40;
        StringBuilder said = new($"Changed {name} {(edits.Count == 1 ? string.Create(CultureInfo.InvariantCulture, $"at line {spans[0].First + 1}") : $"in {Numbers.Said(edits.Count)} places")}, {saved}:");
        int shown = 0;
        int lastShown = -1;
        foreach ((int first, int last) in spans)
        {
            for (int line = Math.Max(first, lastShown + 1); line <= last && shown < mostEditLines; line++, shown++)
            {
                said.Append('\n').Append(string.Create(CultureInfo.InvariantCulture, $"{line + 1,6}\t{after.GetLineText(line)}"));
                lastShown = line;
            }
        }
        if (shown >= mostEditLines)
        {
            said.Append("\n…");
        }
        return Task.FromResult(said.ToString());
    });

    [McpServerTool(Name = McpTools.EditorText, Title = "A file's text in the editor", ReadOnly = true), Description(
        "A file's text as the editor holds it, unsaved changes included (a file not open, as it is on disk), its lines numbered.")]
    public Task<string> EditorText(string path, int? from = null, int? to = null, int? column = null, CancellationToken cancel = default) => OnUi(cancel, async () =>
    {
        string file = Resolve(Named(path));
        string[] lines = await LinesOfAsync(file, cancel);
        int first = LineIn(lines, file, from ?? 1);
        if (to is int end && end <= first)
        {
            throw new ArgumentException($"to {end} is before from {first + 1}");
        }
        int length = lines[first].Length;
        if (column is int at && (at < 1 || at > length + 1))
        {
            throw new ArgumentException($"Column {at} is outside line {first + 1}, whose columns are 1 to {length + 1}");
        }
        int last = Math.Min((to ?? lines.Length) - 1, lines.Length - 1);
        return Numbered(lines, first, last, (column ?? 1) - 1);
    });

    /// <summary>A file's lines as the window holds it, else as the disk does; a folder or a binary file refused.</summary>
    private async Task<string[]> LinesOfAsync(string file, CancellationToken cancel)
    {
        if (window.OpenText(file) is { } open)
        {
            return Lines(open.GetText(0, open.Length));
        }
        if (Directory.Exists(file))
        {
            throw new ArgumentException($"{Relative(file)} is a folder, not a file");
        }
        if (!File.Exists(file))
        {
            throw new FileNotFoundException($"No file at {file}");
        }
        string text = await Task.Run(() => File.ReadAllText(file), cancel);
        return text.Contains('\0') ? throw new InvalidOperationException($"{Relative(file)} is a binary file, with no text to read") : Lines(text);
    }

    private static string[] Lines(string text) => [.. text.Split('\n').Select(l => l.EndsWith('\r') ? l[..^1] : l)];

    /// <summary>A line asked for (from 1) as from 0, refused where the file has no such line.</summary>
    private int LineIn(string[] lines, string file, int line) => line >= 1 && line <= lines.Length ? line - 1
        : throw new ArgumentException($"{Relative(file)} has {Plural.Of(lines.Length, "line")}: line {line} is outside it");

    /// <summary>Lines from <paramref name="first"/> to <paramref name="last"/> (from 0) numbered as editor_text numbers them,
    /// the first from its <paramref name="column"/> (from 0), held within <see cref="AgentAnswers.MostCharacters"/>: those
    /// that fit, at least the first, cut where it alone runs past, then what was left out and the from (and column) that
    /// reads on.</summary>
    private static string Numbered(string[] lines, int first, int last, int column = 0)
    {
        StringBuilder shown = new();
        int room = AgentAnswers.MostCharacters - WordsRoom;
        int at = first;
        for (; at <= last; at++)
        {
            string line = lines[at];
            int from = at == first ? column : 0;
            string number = $"{at + 1,6}\t";
            int length = number.Length + line.Length - from;
            if (length + 1 > room && at > first)
            {
                break;
            }
            int kept = Math.Min(line.Length - from, Math.Max(0, room - number.Length));
            if (kept < line.Length - from && kept > 0 && char.IsHighSurrogate(line[from + kept - 1]))
            {
                kept--;
            }
            shown.Append(at > first ? "\n" : string.Empty).Append(number).Append(line, from, kept);
            if (kept < line.Length - from)
            {
                int after = last - at;
                return string.Create(CultureInfo.InvariantCulture,
                    $"{shown}\nLine {at + 1} is cut short, {line.Length - from - kept:N0} of its {line.Length:N0} characters left out"
                    + $"{(after > 0 ? $" and {Numbers.Said(after)} more {Plural.Noun(after, "line")} after it" : string.Empty)}: from {at + 1} with column {from + kept + 1} reads on");
            }
            room -= length + 1;
        }
        return at > last ? shown.ToString() : $"{shown}\n{AgentAnswers.More(last - at + 1, "line", $"from {at + 1} reads on")}";
    }

    // What every tool shares

    /// <summary>A tool's work on the UI thread, its waits ended by <paramref name="cancel"/> (the agent gave up on the call,
    /// or went). What it refuses (no folder, no such file, a server not ready in time) reaches the agent in its own words:
    /// the SDK passes only an McpException's message on, and hides every other's.</summary>
    private async Task<T> OnUi<T>(CancellationToken cancel, Func<Task<T>> work)
    {
        cancel.ThrowIfCancellationRequested();
        try
        {
            return await UiThread.InvokeAsync(async () =>
            {
                // Ended while it waited its turn (its agent shut out as the window left the folder): it does nothing in the next.
                cancel.ThrowIfCancellationRequested();
                using AgentAsks.Scope _ = AgentAsks.Begin(Beside);
                if (McpHost.CurrentCall.Value is { } active)
                {
                    await window.RefreshAgentSettingsAsync(cancel);
                    cancel.ThrowIfCancellationRequested();
                    if (!active.Connection.StillAt(window, active.Mark))
                    {
                        throw new InvalidOperationException(AgentConnection.FolderChanged(active.Mark.Folder));
                    }
                    if (McpTools.Untrusted.TryGetValue(active.ToolName, out string? untrusted) && window.Session is { IsTrusted: false })
                    {
                        throw new InvalidOperationException(untrusted);
                    }
                    // What an agent changes is kept in Local History under its tool's name, one change set a call.
                    if (ChangingTools.Contains(active.ToolName) && window.LocalHistory is { } history)
                    {
                        using (history.During($"Agent {active.Connection.Agent}: {active.ToolName}"))
                        {
                            return await work();
                        }
                    }
                }
                return await work();
            });
        }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException or IOException or UnauthorizedAccessException
            or TimeoutException)
        {
            throw new ModelContextProtocol.McpException(RefusalWords(error), error);
        }
        catch (OperationCanceledException error) when (!cancel.IsCancellationRequested)
        {
            // Given up inside the IDE, not by the agent (a folder left under the call): said, where the SDK would hide it.
            throw new ModelContextProtocol.McpException($"{Faulted}{error.GetType().Name}: {error.Message}", error);
        }
        catch (Exception error) when (error is not (OperationCanceledException or ModelContextProtocol.McpException))
        {
            // A fault of the IDE's: logged, and its words the agent's, where the SDK would hide them.
            IdeErrors.Report(error);
            throw new ModelContextProtocol.McpException($"{Faulted}{error.GetType().Name}: {error.Message}", error);
        }
    }

    /// <summary>The tools that change the folder's files, whose saves Local History keeps under the tool's name
    /// (<see cref="OnUi{T}"/>).</summary>
    private static readonly HashSet<string> ChangingTools =
    [
        McpTools.Edit, McpTools.ReplaceInFiles, McpTools.Rename, McpTools.Refactor, McpTools.ApplyCodeAction,
        McpTools.Format, McpTools.SaveAll, McpTools.LocalHistoryRevert, McpTools.LibraryAdd,
    ];

    /// <summary>A tool's refusal in Wayfarer's words alone: an argument's without the parameter .NET names after them,
    /// which the words name already.</summary>
    public static string RefusalWords(Exception refused) =>
        refused is ArgumentException { ParamName: { Length: > 0 } named } argument && new ArgumentException(string.Empty, named).Message is { } after
        && argument.Message.EndsWith(after, StringComparison.Ordinal)
            ? argument.Message[..^after.Length]
            : refused.Message;

    /// <summary>Revalidates the workspace and trust of a call after asynchronous preparation.</summary>
    private void EnsureCurrent(ProjectSession session, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        ConnectedTool.ActiveCall? active = McpHost.CurrentCall.Value;
        if (!ReferenceEquals(window.Session, session)
            || active is not null && !active.Connection.StillAt(window, active.Mark))
        {
            throw new InvalidOperationException(AgentConnection.FolderChanged(active?.Mark.Folder ?? session.Root));
        }
        if (active is not null && McpTools.Untrusted.TryGetValue(active.ToolName, out string? untrusted) && !session.IsTrusted)
        {
            throw new InvalidOperationException(untrusted);
        }
    }

    /// <summary>Work that waits on the import and a language server, given up after <see cref="ServerLimit"/> with a
    /// refusal saying what it still waited on.</summary>
    private async Task<T> WithServerAsync<T>(Func<Action<string?>, CancellationToken, Task<T>> work, CancellationToken cancel)
    {
        TimeSpan limit = window.AgentServerLimit ?? ServerLimit;
        using CancellationTokenSource within = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        within.CancelAfter(limit);
        AgentCall? call = AgentCall.Current;
        string? waiting = null;
        void Say(string? doing)
        {
            Volatile.Write(ref waiting, doing);
            call?.SayDoing(doing);
        }
        try
        {
            return await work(Say, within.Token);
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested && within.IsCancellationRequested)
        {
            string? doing = Volatile.Read(ref waiting);
            if (doing is not null && doing.Contains(" is still importing", StringComparison.Ordinal))
            {
                throw new InvalidOperationException($"{doing} after {Durations.Said(limit)}: ask again in a while " +
                    $"({ServerLimitVariable} gives a longer wait in milliseconds)");
            }
            throw new TimeoutException($"{doing ?? "The language server"} took longer than {Durations.Said(limit)}: ask again in a while " +
                $"({ServerLimitVariable} gives a longer wait in milliseconds)");
        }
        finally
        {
            call?.SayDoing(null);
        }
    }

    /// <summary>What an answer's entry takes of <see cref="AgentAnswers.MostCharacters"/>: its JSON as the answer writes it.</summary>
    private static int Size<T>(T entry) => System.Text.Json.JsonSerializer.Serialize(entry, McpHost.AnswerJson).Length;

    /// <summary>What of <see cref="AgentAnswers.MostCharacters"/> an answer's list may take: the rest is kept for what the
    /// answer says beside it (<paramref name="beside"/>'s JSON) and the words saying what it left out.</summary>
    private static int Room<T>(T beside) => AgentAnswers.MostCharacters - Size(beside) - WordsRoom;

    /// <summary>A list's answer held within <see cref="AgentAnswers.MostCharacters"/>: its first entries as JSON, then words of
    /// how many it left out (<paramref name="noun"/>) and how to read them (<paramref name="how"/>), where the size cut them
    /// the last entry kept's words first (<paramref name="readOn"/>).</summary>
    private static CallToolResult Held<T>(IReadOnlyList<T> entries, string noun, string how, Func<T, string>? readOn = null)
    {
        int kept = AgentAnswers.Fitting(entries, Size, AgentAnswers.MostCharacters - WordsRoom);
        int left = entries.Count - kept;
        string said = kept < entries.Count && kept > 0 && readOn is not null ? $"{readOn(entries[kept - 1])}; {how}" : how;
        return Listed(kept == entries.Count ? entries : [.. entries.Take(kept)], left == 0 ? null : AgentAnswers.More(left, noun, said));
    }

    /// <summary>A list's answer: its entries as JSON and, after them, <paramref name="more"/>'s words where it has some.</summary>
    private static CallToolResult Listed<T>(IReadOnlyList<T> kept, string? more)
    {
        TextContentBlock json = new() { Text = System.Text.Json.JsonSerializer.Serialize(kept, McpHost.AnswerJson) };
        return new CallToolResult { Content = more is null ? [json] : [json, new TextContentBlock { Text = more }] };
    }

    /// <summary>A path an agent gave, refused in the one sentence where the agent may not read it (<see cref="AgentReach"/>).</summary>
    private string Resolve(string full) => OpenPartOf(full) is { } part ? part : AgentReach.Reads(full, window.Folder) ? full
        : throw new InvalidOperationException(window.Folder is { } folder
            ? $"{full} is outside {folder}, the open folder, which is all an agent reads (besides the JDK's and the libraries' sources)"
            : $"{Refusals.NoFolder}: open opens one");

    /// <summary>For a call sent here for its worktree, which may name it whole, or a folder of it above the open one: the open
    /// folder, which is meant, the answer saying what it leaves out; null for any other path.</summary>
    private string? OpenPartOf(string full)
    {
        if (AgentCall.Current is { NamesInFull: true } sent && window.Folder is { } open && PathNames.IsUnder(open, full)
            && WorkspaceTrust.WorkTreeOf(open) is { } tree && PathNames.Within(full, tree))
        {
            sent.LeftOut = $"Of {full}, only {open} is open here, as it is in the folder this agent's {Product.Name} has open: nothing outside it is in this answer.";
            return open;
        }
        return null;
    }

    /// <summary>A path an agent gave to change, refused where it lies outside the open folder (<see cref="AgentReach.Changes"/>).</summary>
    private string ResolveChange(string full) => AgentReach.Changes(full, window.Folder) ? full
        : throw new InvalidOperationException(AgentReach.KeepsAnswers(full) ? $"{full} keeps the person's settings and answers, which only they change"
            : window.Folder is { } folder
            ? $"{full} is outside {folder}, the open folder, which is all an agent may change"
            : $"{Refusals.NoFolder}: open opens one");

    /// <summary>A path an agent gave, from the open folder unless rooted, as the IDE names it, wherever it is. One whose
    /// asking would reach another machine or open a device is refused unasked (<see cref="FoundPaths"/>).</summary>
    private string Named(string path)
    {
        string? folder = window.Folder;
        string given = Path.IsPathRooted(path) || folder is null ? path : Path.Combine(folder, path);
        return FoundPaths.Askable(given, folder is { } open ? [open] : []) ? PathNames.Canonical(Path.GetFullPath(given))
            : throw new InvalidOperationException($"{given} is not a path {Product.Name} reads: it would reach another machine or a device");
    }

    private string Relative(string path) => Relative(path, window.Folder);

    private static string Relative(string path, string? open) => open is { } folder && AgentCall.Current is not { NamesInFull: true } && PathNames.IsUnder(path, folder)
        ? Path.GetRelativePath(folder, path)
        : path;
}

/// <summary>The workspace as an agent reads it.</summary>
public sealed record Workspace(
    string? Folder,
    string? BuildSystem,
    IReadOnlyList<ModuleInfo> Modules,
    IReadOnlyList<string> RunConfigurations,
    IReadOnlyList<string> OpenFiles,
    string? ActiveFile)
{
    /// <summary>Whether the folder is trusted, so Wayfarer imports and runs its code ("trusted"), or why none of it runs;
    /// null with no folder open.</summary>
    public string? Trust { get; init; }

    /// <summary>The build import's state: importing, read, stale, or why it was not read; null with no folder open.</summary>
    public string? Import { get; init; }

    /// <summary>Each build in the folder, its own and those linked in it; null where none is linked.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<BuildInfo>? Builds { get; init; }

    /// <summary>Each language server's state ("java: ready"); null with no folder open.</summary>
    public IReadOnlyList<string>? LanguageServers { get; init; }

    /// <summary>The active file's caret, line:column.</summary>
    public string? Caret { get; init; }

    /// <summary>How many modules, run configurations and open files the answer left out; null where it holds them all.</summary>
    public string? More { get; init; }
}

/// <summary>One of several builds as workspace lists it: what it is called in the brackets after a module's name, its folder, how far its model may be relied on, and why it is not current.</summary>
public sealed record BuildInfo(string Name, string Path, string? BuildSystem, string State, string? Reason);

/// <summary>A module as workspace lists it: its name, folder and source roots that exist, each with its kind.</summary>
public sealed record ModuleInfo(string Name, string Path, IReadOnlyList<string> SourceRoots)
{
    /// <summary>Why what is said of the module is older than its build file; null where it is not.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Older { get; init; }
}

public sealed record Finding(string Severity, string? Code, string Message, string? Path, int Line, int Column);

public sealed record Place(string Path, int Line, int Column, string Text);

public sealed record SymbolFound(string Name, string Kind, string? Container, string Path, int Line, int Column);
