// From Passenger ebfb2ddc0514 src/Passenger.Profiler/Snapshots.cs, MIT (notices/Passenger/LICENSE): recordings are
// .jfr, and Trim deletes only completed recordings whose verified identity (size and SHA-256) matches Wayfarer's
// manifest inside the folder Wayfarer made for them.
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Passenger.Core;

namespace WayfarerWanderer.Jvm.Profiling;

/// <summary>A snapshot kept on disk: its .jfr file, named for when it was written, and its size.</summary>
public sealed record SnapshotFile(string Path, string Name, DateTime Written, long Bytes);

/// <summary>The recordings Wayfarer makes for a project, in <c>profiler/recordings</c> under the project's state folder:
/// only the newest <see cref="Kept"/>, nor more than <see cref="KeptBytes"/> of them together, are kept. Past either, the
/// oldest go first; the newest stays whatever its size. A recording's path is chosen with <see cref="NewRecording"/>, and
/// registered with its size and SHA-256 once writing finishes (<see cref="RegisterRecording"/>). A file the manifest does
/// not name — or one replaced externally after registration — is listed and never deleted. Every call takes the project's
/// state folder, never the recordings' own, so no folder can pass for the one Wayfarer made by its name.</summary>
public static class Snapshots
{
    /// <summary>The manifest: its first line says what it is, and each after it names a completed recording with its
    /// byte length and SHA-256 digest.</summary>
    public const string ManifestName = ".wayfarer-recordings";

    public const int Kept = 10;

    public const long KeptBytes = 2L * 1024 * 1024 * 1024;

    private const string Heading = "wayfarer recordings v2";

    private static readonly Lock Gate = new();

    private readonly record struct OwnedEntry(long Bytes, string Sha256);

    /// <summary>The folder Wayfarer writes a project's recordings to, made with its manifest where there is none. A
    /// <see cref="ProfilerFailure"/> where the place is a link, leads out of <paramref name="projectStateRoot"/>, or holds
    /// files already that Wayfarer did not make.</summary>
    public static string OwnedFolder(string projectStateRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectStateRoot);
        string folder = FolderUnder(projectStateRoot);
        lock (Gate)
        {
            if (Redirected(projectStateRoot))
            {
                throw new ProfilerFailure($"Recordings are not kept in '{folder}': it leads to another folder.");
            }
            Directory.CreateDirectory(folder);
            if (Redirected(projectStateRoot))
            {
                throw new ProfilerFailure($"Recordings are not kept in '{folder}': it leads to another folder.");
            }
            if (Manifest(folder) is null)
            {
                if (Directory.EnumerateFileSystemEntries(folder).Any())
                {
                    throw new ProfilerFailure($"Recordings are not kept in '{folder}': it holds files Wayfarer Wanderer did not make.");
                }
                WriteManifest(folder, []);
            }
        }
        return folder;
    }

    /// <summary>The folder <see cref="OwnedFolder"/> made, or null where it has made none that still stands as it made it.
    /// Makes nothing.</summary>
    public static string? FindOwned(string projectStateRoot)
    {
        if (string.IsNullOrWhiteSpace(projectStateRoot))
        {
            return null;
        }
        try
        {
            string folder = FolderUnder(projectStateRoot);
            return !Redirected(projectStateRoot) && Directory.Exists(folder) && Manifest(folder) is not null ? folder : null;
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>An unused path for a recording about to be written. Does not register ownership until writing finishes
    /// (<see cref="RegisterRecording"/>), so a failed recording never leaves a stale manifest entry. <paramref name="name"/>
    /// is a file name without its extension; one a file has already is refused.</summary>
    public static string NewRecording(string projectStateRoot, string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (name != Path.GetFileName(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.Any(char.IsControl) || name is "." or "..")
        {
            throw new ArgumentException($"'{name}' is no file name.", nameof(name));
        }
        string folder = OwnedFolder(projectStateRoot);
        string file = name + ".jfr";
        string path = Path.Combine(folder, file);
        lock (Gate)
        {
            if (Path.Exists(path) || new FileInfo(path).LinkTarget is not null)
            {
                throw new ProfilerFailure($"There is a recording named '{file}' already.");
            }
        }
        return path;
    }

    /// <summary>Records a completed recording's verifiable identity (byte length and SHA-256) in the project's manifest
    /// so <see cref="Trim"/> may later reclaim it if it remains unchanged.</summary>
    public static void RegisterRecording(string projectStateRoot, string recordingPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectStateRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(recordingPath);
        lock (Gate)
        {
            string folder = OwnedFolder(projectStateRoot);
            string full = Path.GetFullPath(recordingPath);
            string? parent = Path.GetDirectoryName(full);
            if (parent is null || !PathNames.Same(parent, folder) || !full.EndsWith(".jfr", StringComparison.OrdinalIgnoreCase))
            {
                throw new ProfilerFailure($"'{recordingPath}' is not a recording in '{folder}'.");
            }
            FileInfo info = new(full);
            if (!info.Exists || info.LinkTarget is not null)
            {
                throw new ProfilerFailure($"'{recordingPath}' is missing or is a symbolic link and cannot be registered.");
            }
            if (Manifest(folder) is not { } made)
            {
                throw new ProfilerFailure($"Recordings manifest missing in '{folder}'.");
            }
            made[info.Name] = new OwnedEntry(info.Length, HashOf(full));
            WriteManifest(folder, made);
        }
    }

    /// <summary>The folder's .jfr snapshots, the newest first; none when it is not there or cannot be read.</summary>
    public static IReadOnlyList<SnapshotFile> List(string folder)
    {
        try
        {
            DirectoryInfo found = new(folder);
            return !found.Exists ? [] : [.. found.EnumerateFiles("*.jfr")
                .Select(file => new SnapshotFile(file.FullName, Path.GetFileNameWithoutExtension(file.Name), file.LastWriteTimeUtc, file.Length))
                .OrderByDescending(file => file.Written)
                .ThenByDescending(file => file.Name, StringComparer.Ordinal)];
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>Removes the oldest of the recordings Wayfarer made for a project past the cap, and says which went. Any
    /// file not registered in the manifest — or whose size or SHA-256 no longer matches — is left untouched and counts
    /// toward nothing. Stale manifest entries for missing or externally replaced files are pruned.</summary>
    public static IReadOnlyList<SnapshotFile> Trim(string projectStateRoot)
    {
        lock (Gate)
        {
            if (FindOwned(projectStateRoot) is not { } folder || Manifest(folder) is not { } made)
            {
                return [];
            }
            List<SnapshotFile> removed = [];
            HashSet<string> stale = new(StringComparer.Ordinal);
            HashSet<string> seen = new(StringComparer.Ordinal);
            int kept = 0;
            long bytes = 0;
            bool full = false;
            foreach (SnapshotFile file in List(folder))
            {
                string fileName = Path.GetFileName(file.Path);
                if (!made.TryGetValue(fileName, out OwnedEntry expected))
                {
                    continue;
                }
                seen.Add(fileName);
                if (!MatchesIdentity(file.Path, expected))
                {
                    stale.Add(fileName);
                    continue;
                }
                full |= kept > 0 && (kept == Kept || bytes + file.Bytes > KeptBytes);
                if (!full)
                {
                    kept++;
                    bytes += file.Bytes;
                    continue;
                }
                try
                {
                    File.Delete(file.Path);
                    removed.Add(file);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                }
            }
            foreach (string name in made.Keys)
            {
                if (!seen.Contains(name))
                {
                    stale.Add(name);
                }
            }
            if (removed.Count > 0 || stale.Count > 0)
            {
                foreach (SnapshotFile gone in removed)
                {
                    made.Remove(Path.GetFileName(gone.Path));
                }
                foreach (string name in stale)
                {
                    made.Remove(name);
                }
                WriteManifest(folder, made);
            }
            return removed;
        }
    }

    private static bool MatchesIdentity(string path, OwnedEntry expected)
    {
        try
        {
            FileInfo info = new(path);
            return info.Exists && info.LinkTarget is null && info.Length == expected.Bytes
                && string.Equals(HashOf(path), expected.Sha256, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static string HashOf(string path)
    {
        using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    private static string FolderUnder(string projectStateRoot) => Path.Combine(Path.GetFullPath(projectStateRoot), "profiler", "recordings");

    /// <summary>Whether a link on the way from the state folder to the recordings leads somewhere else. The state folder may
    /// itself be reached through one.</summary>
    private static bool Redirected(string projectStateRoot)
    {
        string root = Path.GetFullPath(projectStateRoot);
        string profiler = Path.Combine(root, "profiler");
        string folder = Path.Combine(profiler, "recordings");
        return new DirectoryInfo(profiler).LinkTarget is not null || new DirectoryInfo(folder).LinkTarget is not null
            || !PathNames.Same(PathNames.Canonical(folder), Path.Combine(PathNames.Canonical(root), "profiler", "recordings"));
    }

    /// <summary>The recordings the folder's manifest names; null where it has no manifest of Wayfarer's, a link being none.</summary>
    private static Dictionary<string, OwnedEntry>? Manifest(string folder)
    {
        FileInfo manifest = new(Path.Combine(folder, ManifestName));
        if (!manifest.Exists || manifest.LinkTarget is not null)
        {
            return null;
        }
        string[] lines = File.ReadAllLines(manifest.FullName);
        if (lines.Length == 0 || lines[0] != Heading)
        {
            return null;
        }
        Dictionary<string, OwnedEntry> entries = new(StringComparer.Ordinal);
        foreach (string line in lines.Skip(1))
        {
            if (line.Length == 0)
            {
                continue;
            }
            string[] parts = line.Split('\t');
            if (parts.Length == 3 && parts[0].Length > 0 && long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out long length) && parts[2].Length == 64)
            {
                entries[parts[0]] = new OwnedEntry(length, parts[2]);
            }
        }
        return entries;
    }

    private static void WriteManifest(string folder, Dictionary<string, OwnedEntry> entries)
    {
        StringBuilder text = new();
        text.Append(Heading).Append('\n');
        foreach (KeyValuePair<string, OwnedEntry> pair in entries.OrderBy(item => item.Key, StringComparer.Ordinal))
        {
            text.Append(pair.Key).Append('\t')
                .Append(pair.Value.Bytes.ToString(CultureInfo.InvariantCulture)).Append('\t')
                .Append(pair.Value.Sha256).Append('\n');
        }
        AtomicFile.Write(Path.Combine(folder, ManifestName), Encoding.UTF8.GetBytes(text.ToString()));
    }
}
