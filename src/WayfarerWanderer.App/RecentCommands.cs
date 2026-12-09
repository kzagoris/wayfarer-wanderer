using System.Text.Json;
using Passenger.Core;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.State;

namespace WayfarerWanderer.App;

/// <summary>The command lines Run Anything ran in a Terminal tab of this folder, the latest first, kept in the folder's
/// own state (never in the repository) so the next Run Anything offers them again; held in memory alone where the IDE
/// keeps no state.</summary>
internal sealed class RecentCommands
{
    /// <summary>How many command lines are kept.</summary>
    public const int Kept = 20;

    private readonly string? file;
    private string[] current;

    /// <summary>The changes the file could not take, made again over what it holds before the next that lands, so a
    /// command line forgotten while it could not be written stays forgotten.</summary>
    private readonly List<Func<string[], string[]>> unwritten = [];

    public RecentCommands(string? file)
    {
        this.file = file;
        current = ReadFile();
    }

    /// <summary>The command lines kept, the latest first.</summary>
    public IReadOnlyList<string> Read() => current;

    /// <summary>A command line run: kept first, once.</summary>
    public void Ran(string command) => Change(kept => [command, .. kept.Where(c => c != command).Take(Kept - 1)]);

    /// <summary>A command line let go of, which Run Anything no longer offers.</summary>
    public void Forget(string command) => Change(kept => [.. kept.Where(c => c != command)]);

    private string[] ReadFile()
    {
        if (file is null)
        {
            return [];
        }
        try
        {
            using FileStream stream = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            return JsonSerializer.Deserialize<string[]>(stream, StateFile.Options) is { } read
                ? [.. read.Where(c => !string.IsNullOrWhiteSpace(c)).Take(Kept)] : [];
        }
        catch (Exception unreadable) when (unreadable is IOException or UnauthorizedAccessException or JsonException)
        {
            return [];
        }
    }

    private void Change(Func<string[], string[]> change)
    {
        if (file is null)
        {
            current = change(current);
            return;
        }
        try
        {
            lock (StateFile.Lock(file))
            {
                using FileStream held = StateFile.Hold(file, StateFile.HeldFor);
                string[] updated = change(unwritten.Aggregate(ReadFile(), (kept, earlier) => earlier(kept)));
                AtomicFile.Write(file, JsonSerializer.SerializeToUtf8Bytes(updated, StateFile.Options));
                current = updated;
                unwritten.Clear();
            }
        }
        catch (Exception failed) when (failed is IOException or UnauthorizedAccessException)
        {
            // Offered again in this window all the same, and kept on disk with the next that lands.
            unwritten.Add(change);
            current = change(current);
            IdeLog.Write(IdeLog.Ide, $"Could not keep Run Anything's command lines in {file}: {failed.Message}");
        }
    }
}
