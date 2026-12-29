// Adapted from Passenger 8e8f8c852 (unsaved DB Deck console recovery across crash, kill or system session end), MIT
// (notices/Passenger/LICENSE): owner-only drafts kept in the folder's state directory, never written into the workspace or
// over the console file on disk until the person puts them back and saves.
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Passenger.Core;
using Passenger.Text;

namespace WayfarerWanderer.App.Shell.Database;

/// <summary>Unsaved SQL typed in a DB Deck console whose Wayfarer ended before a save took it.</summary>
/// <param name="Path">Canonical path of the console file.</param>
/// <param name="Text">Recovered SQL text.</param>
/// <param name="SavedHash">SHA-256 hex digest of the console file on disk when the draft was captured.</param>
/// <param name="Time">When the draft was last saved to recovery storage.</param>
/// <param name="AsTyped">Whether the console file on disk still matches <paramref name="SavedHash"/>.</param>
/// <param name="DraftFile">Owner-only recovery file path in the state directory.</param>
public sealed record UnsavedConsole(string Path, string Text, string SavedHash, DateTimeOffset Time, bool AsTyped, string DraftFile);

/// <summary>Crash recovery for unsaved DB Deck query consoles: writes owner-only drafts under the folder's state directory
/// (<c>unsaved-consoles/</c>) while a console has unsaved edits, clears them on save/undo/discard/clean exit, and loads
/// orphaned drafts from ended processes when the folder opens again. All disk mutations are serialized with monotonic
/// per-path generations so superseded writes never overwrite newer state or resurrect forgotten drafts, and every draft is
/// bounded to <see cref="FileText.KeptLimit"/> bytes.</summary>
public sealed class ConsoleRecovery
{
    public const string DraftsFolder = "unsaved-consoles";

    private sealed record StoredDraft(string? Path, string? Text, string? SavedHash, DateTimeOffset Time, string? By);

    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private readonly string keptRoot;
    private readonly string folderRoot;
    private readonly string draftsDirectory;
    private readonly string self;
    private readonly string selfSuffix;
    private readonly Func<DateTimeOffset> clock;
    private readonly Func<int, long?> processStarted;

    private readonly Lock stateGate = new();
    private readonly Lock diskGate = new();
    private readonly Dictionary<string, long> generations = new(PathNames.Comparer);
    private long nextGeneration;
    private long forgetAllGeneration;
    private Task queue = Task.CompletedTask;

    public ConsoleRecovery(string folder, string kept, string? processTag = null, Func<DateTimeOffset>? clock = null, Func<int, long?>? processStarted = null)
    {
        folderRoot = PathNames.Canonical(folder);
        keptRoot = PathNames.Canonical(kept);
        draftsDirectory = Path.Combine(keptRoot, DraftsFolder);
        this.clock = clock ?? (() => DateTimeOffset.Now);
        this.processStarted = processStarted ?? ProcessStartSeconds;
        self = processTag ?? CurrentProcessTag(this.processStarted);
        selfSuffix = $"-{FileNames.Hash(self, 8)}.json";
    }

    /// <summary>Whether <paramref name="path"/> is a DB Deck console belonging to this folder.</summary>
    public bool IsConsole(string path) => DatabaseState.IsConsole(PathNames.Canonical(path), folderRoot, keptRoot);

    /// <summary>Enqueues an owner-only recovery draft write on the serialized queue, skipping it if superseded by a newer
    /// <see cref="KeepAsync"/>, <see cref="ForgetAsync"/>, or <see cref="ForgetAll"/> call for the same path.</summary>
    public Task<bool> KeepAsync(string path, string text, string savedText)
    {
        string canonical = PathNames.Canonical(path);
        if (!DatabaseState.IsConsole(canonical, folderRoot, keptRoot))
        {
            return Task.FromResult(false);
        }
        long gen = BumpGeneration(canonical);
        return Enqueue(() =>
        {
            if (!IsCurrent(canonical, gen))
            {
                return false;
            }
            return KeepCore(canonical, text, savedText);
        });
    }

    /// <summary>Synchronously persists an unsaved draft (for shutdown flush and unit tests), bumping the path's generation
    /// so any earlier queued write or forget cannot race past it.</summary>
    public bool Keep(string path, string text, string savedText)
    {
        string canonical = PathNames.Canonical(path);
        if (!DatabaseState.IsConsole(canonical, folderRoot, keptRoot))
        {
            return false;
        }
        BumpGeneration(canonical);
        lock (diskGate)
        {
            return KeepCore(canonical, text, savedText);
        }
    }

    /// <summary>Enqueues deletion of this process's draft for <paramref name="path"/> on the serialized queue.</summary>
    public Task ForgetAsync(string path)
    {
        string canonical = PathNames.Canonical(path);
        long gen = BumpGeneration(canonical);
        return Enqueue(() =>
        {
            if (IsCurrent(canonical, gen))
            {
                DeleteQuietly(DraftPath(canonical, self));
            }
            return true;
        });
    }

    /// <summary>Synchronously deletes this process's draft for <paramref name="path"/>.</summary>
    public void Forget(string path)
    {
        string canonical = PathNames.Canonical(path);
        BumpGeneration(canonical);
        lock (diskGate)
        {
            DeleteQuietly(DraftPath(canonical, self));
        }
    }

    /// <summary>Synchronously deletes every draft owned by this process and supersedes all pending queued writes.</summary>
    public void ForgetAll()
    {
        BumpAllGenerations();
        lock (diskGate)
        {
            DeleteAllOwnDrafts();
        }
    }

    /// <summary>Enqueues deletion of a specific recovered draft (after Put It Back or Hide) off the UI thread.</summary>
    public Task DismissAsync(UnsavedConsole draft) => Enqueue(() =>
    {
        DeleteQuietly(draft.DraftFile);
        return true;
    });

    /// <summary>Synchronously deletes a specific recovered draft.</summary>
    public void Dismiss(UnsavedConsole draft)
    {
        lock (diskGate)
        {
            DeleteQuietly(draft.DraftFile);
        }
    }

    /// <summary>Completes once every queued <see cref="KeepAsync"/>, <see cref="ForgetAsync"/>,
    /// and <see cref="DismissAsync"/> operation started before this call has finished.</summary>
    public Task DrainAsync()
    {
        lock (stateGate)
        {
            return queue;
        }
    }

    /// <summary>Reads all orphaned unsaved console drafts left by ended processes. Drafts whose text already matches the
    /// console file on disk, or whose JSON is malformed/oversized, are pruned automatically. Running processes' drafts are
    /// left untouched.</summary>
    public IReadOnlyList<UnsavedConsole> ReadOrphaned(CancellationToken cancel = default)
    {
        if (!Directory.Exists(draftsDirectory))
        {
            return [];
        }
        Dictionary<string, UnsavedConsole> newest = new(PathNames.Comparer);
        IEnumerable<string> files;
        try
        {
            files = Directory.EnumerateFiles(draftsDirectory, "*.json").ToList();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return [];
        }
        foreach (string file in files)
        {
            cancel.ThrowIfCancellationRequested();
            StoredDraft? draft = ReadDraft(file);
            if (draft is null)
            {
                DeleteQuietly(file);
                continue;
            }
            string canonical;
            try
            {
                canonical = PathNames.Canonical(draft.Path!);
            }
            catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
            {
                DeleteQuietly(file);
                continue;
            }
            if (!DatabaseState.IsConsole(canonical, folderRoot, keptRoot))
            {
                DeleteQuietly(file);
                continue;
            }
            if (IsHeldByRunningProcess(draft.By!))
            {
                continue;
            }
            string? diskHash = ReadDiskHash(canonical);
            string draftHash = Hash(Encoding.UTF8.GetBytes(draft.Text!));
            if (diskHash == draftHash)
            {
                DeleteQuietly(file);
                continue;
            }
            bool asTyped = diskHash is not null && diskHash == draft.SavedHash;
            UnsavedConsole entry = new(canonical, draft.Text!, draft.SavedHash!, draft.Time, asTyped, file);
            if (!newest.TryGetValue(canonical, out UnsavedConsole? existing) || entry.Time > existing.Time)
            {
                if (existing is not null)
                {
                    DeleteQuietly(existing.DraftFile);
                }
                newest[canonical] = entry;
            }
            else
            {
                DeleteQuietly(file);
            }
        }
        return [.. newest.Values.OrderByDescending(u => u.Time)];
    }

    private long BumpGeneration(string canonical)
    {
        lock (stateGate)
        {
            long gen = ++nextGeneration;
            generations[canonical] = gen;
            return gen;
        }
    }

    private void BumpAllGenerations()
    {
        lock (stateGate)
        {
            forgetAllGeneration = ++nextGeneration;
            generations.Clear();
        }
    }

    private bool IsCurrent(string canonical, long gen)
    {
        lock (stateGate)
        {
            return gen > forgetAllGeneration && generations.TryGetValue(canonical, out long current) && current == gen;
        }
    }

    private Task<T> Enqueue<T>(Func<T> work)
    {
        lock (stateGate)
        {
            Task<T> next = queue.ContinueWith(_ =>
            {
                lock (diskGate)
                {
                    return work();
                }
            }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
            queue = next;
            return next;
        }
    }

    private bool KeepCore(string canonical, string text, string savedText)
    {
        byte[] textBytes = Encoding.UTF8.GetBytes(text);
        if (textBytes.Length > FileText.KeptLimit)
        {
            return false;
        }
        string savedHash = Hash(Encoding.UTF8.GetBytes(savedText));
        string textHash = Hash(textBytes);
        if (textHash == savedHash)
        {
            DeleteQuietly(DraftPath(canonical, self));
            return false;
        }
        StoredDraft draft = new(canonical, text, savedHash, clock(), self);
        string target = DraftPath(canonical, self);
        try
        {
            OwnFiles.Made(draftsDirectory);
            OwnFiles.Write(target, JsonSerializer.Serialize(draft, JsonOptions));
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            IdeErrors.Write($"Database console recovery was not written for {Path.GetFileName(canonical)}: {error.Message}");
            return false;
        }
    }

    private void DeleteAllOwnDrafts()
    {
        if (!Directory.Exists(draftsDirectory))
        {
            return;
        }
        try
        {
            foreach (string file in Directory.EnumerateFiles(draftsDirectory, $"*{selfSuffix}").ToList())
            {
                DeleteQuietly(file);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Best effort cleanup.
        }
    }

    private string DraftPath(string canonicalConsolePath, string ownerTag) =>
        Path.Combine(draftsDirectory, $"{FileNames.Hash(canonicalConsolePath, 16)}-{FileNames.Hash(ownerTag, 8)}.json");

    private bool IsHeldByRunningProcess(string ownerTag)
    {
        if (ownerTag == self)
        {
            return true;
        }
        if (ownerTag.Split('-') is not [var pidText, var startedText]
            || !int.TryParse(pidText, NumberStyles.None, CultureInfo.InvariantCulture, out int pid)
            || !long.TryParse(startedText, NumberStyles.Integer, CultureInfo.InvariantCulture, out long expectedStart))
        {
            return false;
        }
        return processStarted(pid) is { } actualStart && actualStart == expectedStart;
    }

    private static string CurrentProcessTag(Func<int, long?> started) =>
        string.Create(CultureInfo.InvariantCulture, $"{Environment.ProcessId}-{started(Environment.ProcessId) ?? 0}");

    private static long? ProcessStartSeconds(int pid)
    {
        try
        {
            using Process process = Process.GetProcessById(pid);
            if (process.HasExited)
            {
                return null;
            }
            return (long)Math.Round(process.StartTime.ToUniversalTime().Subtract(DateTime.UnixEpoch).TotalSeconds);
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            return null;
        }
    }

    private static StoredDraft? ReadDraft(string file)
    {
        try
        {
            FileInfo info = new(file);
            if (!info.Exists || info.Length > FileText.KeptLimit * 2L)
            {
                return null;
            }
            StoredDraft? draft = JsonSerializer.Deserialize<StoredDraft>(File.ReadAllText(file, Encoding.UTF8), JsonOptions);
            if (draft is null || draft.Path is not { Length: > 0 } || draft.Text is null || draft.SavedHash is null || draft.By is null
                || Encoding.UTF8.GetByteCount(draft.Text) > FileText.KeptLimit)
            {
                return null;
            }
            return draft;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private static string? ReadDiskHash(string path)
    {
        try
        {
            FileInfo info = new(path);
            if (!info.Exists || info.Length > FileText.KeptLimit)
            {
                return null;
            }
            return FileText.Load(path) is { } loaded ? Hash(Encoding.UTF8.GetBytes(loaded.Text)) : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    private static void DeleteQuietly(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Best effort cleanup; orphaned file will be pruned on next read.
        }
    }
}
