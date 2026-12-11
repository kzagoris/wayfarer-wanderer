// After Passenger 72f86ac4 Mcp/PassengerTools.Ide.cs's Local History tools (MIT,
// notices/Passenger/LICENSE): local_history, local_history_label and local_history_revert over Wayfarer's
// Local History, with the window's RevertLocalHistoryAsync putting a path back as it was before a change
// set. An agent's own file changes are kept under its tool's name (OnUi), so its change sets read as such
// here too.
using System.ComponentModel;
using System.Globalization;
using ModelContextProtocol.Server;
using Passenger.Core;
using Passenger.Text;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.History;

namespace WayfarerWanderer.App.Mcp;

/// <summary>The Local History tools: what the history kept of a file or folder as text, a label put across
/// it, and putting a path back as it was before a change set.</summary>
public sealed partial class WayfarerTools
{
    /// <summary>How long a Local History answer waits for what was just kept to be kept.</summary>
    private static readonly TimeSpan HistoryLimit = TimeSpan.FromSeconds(20);

    [McpServerTool(Name = McpTools.LocalHistory, Title = "Local History", ReadOnly = true), Description(
        "The Local History of a file or folder (the open folder by default), as its window lists it, 5 days of activity: each " +
        "change set that touched it, newest first (at most 100), with its number, time, title (Change, Create, Rename, External " +
        "change, a label's...) and files (at most 10). With set, what was there before it, which " +
        "local_history_revert puts back: a file's text (exists false where there was none), or the folder's files that differ " +
        "now.")]
    public Task<LocalHistoryInfo> LocalHistoryOf(string? path = null, long? set = null, int? from = null, CancellationToken cancel = default) =>
        OnUi(cancel, async () =>
    {
        if (from is not null && set is null)
        {
            throw new ArgumentException("from reads on a file's text before a change set: give set too", nameof(from));
        }
        (LocalHistory history, string full) = HistoryOf(path);
        history.LookAgain();
        await UntilNotRecording(history, cancel);
        (IReadOnlyList<HistoryEvent> events, IReadOnlyDictionary<string, string?> known) = history.Snapshot();
        bool isFolder = Directory.Exists(full);
        IReadOnlyList<HistoryRow> rows = await BackgroundWork.Run(() => isFolder ? HistoryRows.OfFolder(events, full) : HistoryRows.OfFile(events, known, full), cancel);
        if (rows.Count == 0 && !isFolder && !File.Exists(full))
        {
            throw new InvalidOperationException($"No file or folder is at {Relative(full)}, and Local History holds no change of one there");
        }
        if (set is not long chosen)
        {
            List<HistoryRowInfo> newest = [.. rows.Take(MostHistoryRows).Select(Row)];
            int kept = AgentAnswers.Fitting(newest, Size, Room(new LocalHistoryInfo(Relative(full), [])));
            return new LocalHistoryInfo(Relative(full), [.. newest.Take(kept)])
            {
                More = kept == rows.Count ? null : AgentAnswers.More(rows.Count - kept, "change set", "local_history of a file or folder within lists its own"),
            };
        }
        HistoryRow row = rows.FirstOrDefault(r => r.Set == chosen)
            ?? throw new ArgumentException(string.Create(CultureInfo.InvariantCulture, $"No change set {chosen} is in the history of {Relative(full)}; local_history lists those there are"));
        if (isFolder)
        {
            IReadOnlyList<HistoryDifference> since = await BackgroundWork.Run(() => HistoryRows.Since(events, known, chosen, full), cancel);
            (IReadOnlyList<HistoryDifference> differing, string? more) = AgentAnswers.Listed(since, AgentAnswers.MostFiles, "file",
                string.Create(CultureInfo.InvariantCulture, $"local_history of a folder within, with set {chosen}, lists its own"));
            return new LocalHistoryInfo(Relative(full), [Row(row)])
            {
                Files = [.. differing.Select(f => new VcsChange(Relative(f.Path), f.Kind.ToString().ToLowerInvariant(), null))],
                More = more,
            };
        }
        if (row.Version is not { } version)
        {
            return new LocalHistoryInfo(Relative(full), [Row(row)]) { Exists = false };
        }
        byte[] bytes = await BackgroundWork.Run(() => history.Content(version), cancel)
            ?? throw new InvalidOperationException($"What {Relative(full)} held before change set {chosen} is no longer kept");
        LocalHistoryInfo before = new(Relative(full), [Row(row)]) { Exists = true };
        string[] lines = (FileText.FromBytes(bytes)?.Text ?? string.Empty).Split('\n');
        int first = (from ?? 1) - 1;
        if (first < 0 || first >= lines.Length)
        {
            throw new ArgumentException(string.Create(CultureInfo.InvariantCulture, $"from {from} is not a line of the text {Relative(full)} held before change set {chosen}, which has {Plural.Of(lines.Length, "line")}"), nameof(from));
        }
        int shown = Math.Max(1, AgentAnswers.Fitting(lines[first..], line => System.Text.Json.JsonSerializer.Serialize(line).Length, Room(before)));
        return before with
        {
            Text = JsonWithin(string.Join('\n', lines[first..(first + shown)]), Room(before)),
            More = first + shown == lines.Length ? null : AgentAnswers.More(lines.Length - first - shown, "line", $"from {first + shown + 1} reads on"),
        };

        HistoryRowInfo Row(HistoryRow r)
        {
            (IReadOnlyList<string> files, string? more) = AgentAnswers.Listed(r.Files, MostRowFiles, "file", "local_history of a folder within names its own");
            return new(r.Set, Moments.Said(r.Time, MomentParts.DayAndClockSeconds),
                r.Title, r.IsLabel, [.. files.Select(Relative)]) { More = more };
        }
    });

    /// <summary>How many change sets local_history lists, the newest.</summary>
    private const int MostHistoryRows = 100;

    /// <summary>How many files local_history names for each change set.</summary>
    private const int MostRowFiles = 10;

    /// <summary>Waits, looking again every 50 ms, until what the history was keeping is kept or the limit is up:
    /// the queue drains off the UI thread and raises nothing as it empties.</summary>
    private static async Task UntilNotRecording(LocalHistory history, CancellationToken cancel)
    {
        Deadline until = Deadline.In(HistoryLimit);
        while (history.IsRecording && !until.Passed)
        {
            await Task.Delay(50, cancel);
        }
    }

    /// <summary>The longest prefix of <paramref name="text"/> whose JSON takes <paramref name="room"/> characters.</summary>
    private static string JsonWithin(string text, int room)
    {
        int lo = 0;
        int hi = text.Length;
        while (lo < hi)
        {
            int mid = (lo + hi + 1) / 2;
            if (System.Text.Json.JsonSerializer.Serialize(text[..mid]).Length <= room)
            {
                lo = mid;
            }
            else
            {
                hi = mid - 1;
            }
        }
        return text[..lo];
    }

    [McpServerTool(Name = McpTools.LocalHistoryRevert, Title = "Revert to a Local History version", Destructive = true), Description(
        "Puts a file or folder back as it was before Local History's change set set, as Revert Selected and Later Changes " +
        "does: an open file's text as one Undo step, saved; a closed one's bytes; a file that did not exist then deleted. The " +
        "revert is kept in the history too.")]
    public Task<string> LocalHistoryRevert(string path, long set, CancellationToken cancel = default) =>
        OnUi(cancel, async () =>
    {
        // Bound to the workspace this call started in, with its own token: the revert stands down where the
        // folder changed under it or the agent gave up, however long its awaits take.
        ProjectSession? session = window.Session;
        long generation = window.WorkspaceGeneration;
        (LocalHistory history, string full) = HistoryOf(path);
        await UntilNotRecording(history, cancel);
        if (await window.RevertLocalHistoryAsync(full, set, cancel, session, generation) is { } problem)
        {
            throw new InvalidOperationException(problem);
        }
        return string.Create(CultureInfo.InvariantCulture, $"{Relative(full)} is as it was before change set {set}");
    });

    [McpServerTool(Name = McpTools.LocalHistoryLabel, Title = "Put a Local History label", Destructive = false), Description(
        "Puts a label across the folder's Local History now, as Put Label does: a point local_history lists by its name, to go " +
        "back to with local_history_revert.")]
    public Task<string> LocalHistoryLabel(string name, CancellationToken cancel = default) => OnUi(cancel, async () =>
    {
        (LocalHistory history, _) = HistoryOf(null);
        string label = name.Trim();
        if (label.Length == 0)
        {
            throw new ArgumentException("A label needs a name");
        }
        history.Label(label);
        await UntilNotRecording(history, cancel);
        return !history.IsRecording ? $"Label {label} put"
            : history.WaitsForAnother ? $"Label {label} waits for another Wayfarer on the same state, which holds Local History: it is kept once that one lets go, and local_history lists it then"
            : $"Label {label} is still being kept: local_history lists it once it is";
    });

    /// <summary>The open folder's Local History and a path in the folder an agent named (the folder itself when none).</summary>
    private (LocalHistory History, string Path) HistoryOf(string? path)
    {
        if (window.LocalHistory is not { } history || window.Folder is not { } folder)
        {
            throw new InvalidOperationException(Refusals.NoFolder);
        }
        string full = path is null ? folder : Resolve(Named(path));
        return PathNames.Within(full, folder) ? (history, full) : throw new ArgumentException($"{full} is not in the open folder, whose Local History this is");
    }
}

/// <summary>A file's or folder's Local History; with a change set chosen, what was there before it.</summary>
public sealed record LocalHistoryInfo(string Path, IReadOnlyList<HistoryRowInfo> Rows)
{
    /// <summary>A file's text before the set.</summary>
    public string? Text { get; init; }

    /// <summary>Whether the file existed before the set.</summary>
    public bool? Exists { get; init; }

    /// <summary>A folder's files that are not now what they were before the set: added, deleted or modified since.</summary>
    public IReadOnlyList<VcsChange>? Files { get; init; }

    /// <summary>How many more change sets, files before the set, or lines of its text were left out, and how to read them.</summary>
    public string? More { get; init; }
}

/// <summary>A change set of Local History as its window lists it.</summary>
public sealed record HistoryRowInfo(long Set, string Time, string Title, bool Label, IReadOnlyList<string> Files)
{
    /// <summary>How many more files the set changed there, left out, and how to read them.</summary>
    public string? More { get; init; }
}
