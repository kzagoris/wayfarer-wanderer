// Adapted from Passenger 8e8f8c852 and 3d402594b (unsaved text kept across a crash, a kill or the system's session end), MIT
// (notices/Passenger/LICENSE): owner-only drafts kept in the folder's state directory, never written into the workspace or
// over the file on disk until the person puts them back and saves. Upstream keeps a file's text in Local History's blobs.
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Passenger.Core;
using Passenger.Text;

namespace WayfarerWanderer.App.Shell.Editors;

/// <summary>Text typed in a file whose Wayfarer ended before a save took it.</summary>
/// <param name="Path">The file's path, as it was open.</param>
/// <param name="Text">What was typed: the file's whole text.</param>
/// <param name="SavedHash">SHA-256 hex digest of the file's text on disk as the editor last read or wrote it.</param>
/// <param name="Time">When it was last kept.</param>
/// <param name="AsTyped">Whether the file on disk still has the text it was typed over (<paramref name="SavedHash"/>).</param>
/// <param name="Gone">Whether there is no file at the path now.</param>
/// <param name="DraftFile">Where it is kept.</param>
public sealed record UnsavedText(string Path, string Text, string SavedHash, DateTimeOffset Time, bool AsTyped, bool Gone, string DraftFile)
{
    /// <summary>The file's path with its links followed, by which it is told from another.</summary>
    public string Canonical { get; init; } = Path;
}

/// <summary>Text typed in the open folder's window and not saved yet, kept as it is typed so it is there at the next start
/// however Wayfarer ended (a crash, a kill, a power cut, the system's shutdown): an owner-only file a text, in the folder's
/// state directory, never in the folder or over the file itself. One goes as its file is saved, its changes undone or
/// discarded, or the window closes; what an ended process left is read as the folder opens again
/// (<see cref="ReadOrphaned"/>), the person choosing what becomes of it. Reads and writes files alone, so a folder not
/// trusted keeps one too. Disk work is done in order, each file's older writes giving way to its newer, and a text over
/// <see cref="FileText.KeptLimit"/> bytes is not kept.</summary>
public sealed class UnsavedTexts
{
    /// <summary>Named for DB Deck's consoles, whose texts alone it kept at first: a draft of an older version is found.</summary>
    public const string DraftsFolder = "unsaved-consoles";

    /// <summary>The most a kept file is read for: a text at its limit with every character escaped.</summary>
    private const long MostStored = (FileText.KeptLimit * 6L) + (64 * 1024);

    /// <summary>How many characters of texts are read to be offered at once, as they are held until they are put back or hidden.</summary>
    private const long MostOffered = 64L * 1024 * 1024;

    /// <summary>The windows of this process that kept texts so far, so one closing never takes another's.</summary>
    private static int windows;

    private sealed record StoredDraft(string? Path, string? Text, string? SavedHash, DateTimeOffset Time, string? By);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        // Only this class reads it: most text stands as it is rather than six bytes a letter.
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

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

    public UnsavedTexts(string folder, string kept, string? processTag = null, Func<DateTimeOffset>? clock = null, Func<int, long?>? processStarted = null)
    {
        folderRoot = PathNames.Canonical(folder);
        keptRoot = PathNames.Canonical(kept);
        draftsDirectory = Path.Combine(keptRoot, DraftsFolder);
        this.clock = clock ?? (() => DateTimeOffset.Now);
        this.processStarted = processStarted ?? ProcessStartSeconds;
        self = processTag ?? CurrentProcessTag(this.processStarted);
        selfSuffix = $"-{FileNames.Hash(self, 8)}.json";
    }

    /// <summary>Whether <paramref name="path"/> is a DB Deck console of this folder.</summary>
    public bool IsConsole(string path) => Database.DatabaseState.IsConsole(PathNames.Canonical(path), folderRoot, keptRoot);

    /// <summary>Keeps a file's text, in order after what was asked before, unless a newer <see cref="KeepAsync(string, string, string)"/>
    /// or <see cref="ForgetAsync"/> of the file comes first. Whether it was kept.</summary>
    public Task<bool> KeepAsync(string path, string text, string savedText) => KeepAsync(path, () => text, savedText);

    /// <summary>As above, its text (an editor's snapshot) made off the caller's thread.</summary>
    public Task<bool> KeepAsync(string path, Func<string> text, string savedText)
    {
        string canonical = PathNames.Canonical(path);
        long gen = BumpGeneration(canonical);
        return Enqueue(() => IsCurrent(canonical, gen) && KeepCore(path, canonical, text(), savedText));
    }

    /// <summary>Keeps a file's text before it returns (as the system ends Wayfarer), whatever was asked before giving way.</summary>
    public bool Keep(string path, string text, string savedText)
    {
        string canonical = PathNames.Canonical(path);
        BumpGeneration(canonical);
        lock (diskGate)
        {
            return KeepCore(path, canonical, text, savedText);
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

    /// <summary>Whether a text of this window's for <paramref name="path"/> is on disk.</summary>
    public bool Keeps(string path) => File.Exists(DraftPath(PathNames.Canonical(path), self));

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
    public Task DismissAsync(UnsavedText draft) => Enqueue(() =>
    {
        DeleteQuietly(draft.DraftFile);
        return true;
    });

    /// <summary>Synchronously deletes a specific recovered draft.</summary>
    public void Dismiss(UnsavedText draft)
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

    /// <summary>The texts ended processes left, the newest first, each file's older ones too (typed in another window). One
    /// the file has by now, or that is no such record, is deleted; one that does not read now is left for another time, and
    /// one of a process still running is its own.</summary>
    public IReadOnlyList<UnsavedText> ReadOrphaned(CancellationToken cancel = default)
    {
        if (!Directory.Exists(draftsDirectory))
        {
            return [];
        }
        List<UnsavedText> found = [];
        IEnumerable<string> files;
        try
        {
            files = Directory.EnumerateFiles(draftsDirectory, "*.json").ToList();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return [];
        }
        long characters = 0;
        foreach (string file in files)
        {
            cancel.ThrowIfCancellationRequested();
            if (characters > MostOffered)
            {
                // The rest stays where it is, for when these have gone.
                break;
            }
            StoredDraft? draft;
            string canonical;
            try
            {
                draft = ReadDraft(file);
                if (draft is null)
                {
                    DeleteQuietly(file);
                    continue;
                }
                canonical = PathNames.Canonical(draft.Path!);
            }
            catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
            {
                DeleteQuietly(file);
                continue;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                IdeErrors.Write($"Text typed and not saved could not be read from {file}: {error.Message}");
                continue;
            }
            if (IsHeldByRunningProcess(draft.By!))
            {
                continue;
            }
            string? diskHash = ReadDiskHash(canonical);
            if (diskHash == Hash(Encoding.UTF8.GetBytes(draft.Text!)))
            {
                DeleteQuietly(file);
                continue;
            }
            characters += draft.Text!.Length;
            found.Add(new UnsavedText(draft.Path!, draft.Text!, draft.SavedHash!, draft.Time, diskHash is not null && diskHash == draft.SavedHash, !Path.Exists(canonical), file)
            {
                Canonical = canonical,
            });
        }
        return [.. found.OrderByDescending(u => u.Time)];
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

    private bool KeepCore(string path, string canonical, string text, string savedText)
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
        StoredDraft draft = new(Path.GetFullPath(path), text, savedHash, clock(), self);
        string target = DraftPath(canonical, self);
        try
        {
            OwnFiles.Made(draftsDirectory);
            OwnFiles.Write(target, JsonSerializer.Serialize(draft, JsonOptions));
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            IdeErrors.Write($"Text typed in {Path.GetFileName(canonical)} and not saved could not be kept: {error.Message}");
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

    private string DraftPath(string canonicalPath, string ownerTag) =>
        Path.Combine(draftsDirectory, $"{FileNames.Hash(canonicalPath, 16)}-{FileNames.Hash(ownerTag, 8)}.json");

    private bool IsHeldByRunningProcess(string ownerTag)
    {
        if (ownerTag == self)
        {
            return true;
        }
        if (ownerTag.Split('-') is not [var pidText, var startedText, ..]
            || !int.TryParse(pidText, NumberStyles.None, CultureInfo.InvariantCulture, out int pid)
            || !long.TryParse(startedText, NumberStyles.Integer, CultureInfo.InvariantCulture, out long expectedStart))
        {
            return false;
        }
        return processStarted(pid) is { } actualStart && actualStart == expectedStart;
    }

    private static string CurrentProcessTag(Func<int, long?> started) =>
        string.Create(CultureInfo.InvariantCulture, $"{Environment.ProcessId}-{started(Environment.ProcessId) ?? 0}-{Interlocked.Increment(ref windows)}");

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

    /// <summary>The record a file holds, null where it holds none; what the disk refuses is thrown.</summary>
    private static StoredDraft? ReadDraft(string file)
    {
        try
        {
            FileInfo info = new(file);
            if (info.Length > MostStored)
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
        catch (JsonException)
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

    /// <summary>A text's digest, as <see cref="UnsavedText.SavedHash"/> has the saved one's.</summary>
    internal static string Hashed(string text) => Hash(Encoding.UTF8.GetBytes(text));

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
