using System.Text.Json;
using Passenger.Core;

namespace WayfarerWanderer.App.Shell.State;

/// <summary>A small value a folder keeps in its own state (never in the repository) as one JSON file, read as it is made
/// and written whole on each change under the lock every Wayfarer on the same state honours, as Run Anything's command
/// lines are (<see cref="RecentCommands"/>); held in memory alone where the IDE keeps no state. A change the file could not
/// take is made again over what it holds before the next that lands.</summary>
internal sealed class KeptFile<T>
    where T : class
{
    private readonly string? file;
    private readonly Func<T> empty;
    private readonly List<Func<T, T>> unwritten = [];
    private T current;

    /// <param name="file">The file, or null to keep the value in memory alone.</param>
    /// <param name="empty">The value while the file has none (or one that does not read).</param>
    public KeptFile(string? file, Func<T> empty)
    {
        this.file = file;
        this.empty = empty;
        current = ReadFile();
    }

    /// <summary>The value as last read or changed.</summary>
    public T Value => current;

    /// <summary>The value changed and written, over what the file holds now.</summary>
    public void Change(Func<T, T> change)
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
                T updated = change(unwritten.Aggregate(ReadFile(), (kept, earlier) => earlier(kept)));
                AtomicFile.Write(file, JsonSerializer.SerializeToUtf8Bytes(updated, StateFile.Options));
                current = updated;
                unwritten.Clear();
            }
        }
        catch (Exception failed) when (failed is IOException or UnauthorizedAccessException)
        {
            unwritten.Add(change);
            current = change(current);
            IdeLog.Write(IdeLog.Ide, $"Could not keep {Path.GetFileName(file)}: {failed.Message}");
        }
    }

    private T ReadFile()
    {
        if (file is null)
        {
            return empty();
        }
        try
        {
            using FileStream stream = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            return JsonSerializer.Deserialize<T>(stream, StateFile.Options) ?? empty();
        }
        catch (Exception unreadable) when (unreadable is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            return empty();
        }
    }
}
