using System.Text.Json;
using System.Text.Json.Nodes;

namespace WayfarerWanderer.Jvm;

public interface ILaunchConfigurationStore
{
    Task SaveAsync(JvmLaunchConfiguration configuration, CancellationToken cancellationToken = default);

    Task<JvmLaunchConfiguration?> LoadAsync(string id, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<JvmLaunchConfiguration>> ListAsync(CancellationToken cancellationToken = default);

    Task DeleteAsync(string id, CancellationToken cancellationToken = default);
}

/// <summary>The launch configurations of an opened folder, a file each in its <c>.wayfarer/launches</c>, which travels with the project. One that
/// states no owner has a file as before builds could be linked. One of the opened folder's own build has the owner beside its plain module. One of
/// a linked build has a module in words that no build has (two slashes together are in no name and no relative path, which is all that ids are), which an older Wayfarer lists and refuses to run, and the plain id with the owner.</summary>
public sealed class LaunchConfigurationStore : ILaunchConfigurationStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    private readonly string root;

    /// <summary>The canonical opened folder, two above the files. It is asked for once an owner is written or read.</summary>
    private readonly Lazy<string> opened;

    public LaunchConfigurationStore(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        this.root = Path.GetFullPath(root);
        opened = new(() => LinkAdmission.Folder(Path.Combine(this.root, "..", "..")));
    }

    /// <summary>The most files that are looked at: they come with the project.</summary>
    internal const int MostFiles = 1000;

    /// <summary>Saves the configuration, over its file as that is now: of a file that another window saved since this configuration was read, what was not
    /// changed here stays. A file that does not read is set aside first, and told of.</summary>
    /// <exception cref="IOException">It was not written, and why.</exception>
    public Task SaveAsync(JvmLaunchConfiguration configuration, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        Validate(configuration);
        string file = FileOf(configuration.Id);
        return Task.Run(() => KeptFiles.Change(file, () =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            JsonObject? there = null;
            try
            {
                there = KeptFiles.Read(file);
                if (there is not null) Parsed(there);
            }
            catch (Exception damaged) when (damaged is JsonException or ArgumentException or InvalidOperationException)
            {
                KeptFiles.SetAside(file, damaged, "a new one is begun");
                there = null;
            }
            KeptFiles.Write(file, Merged(configuration, there), JsonOptions);
        }), cancellationToken);
    }

    /// <summary>What to write: the configuration, but for what it still has as it was read and the file has otherwise by now.</summary>
    private JsonObject Merged(JvmLaunchConfiguration configuration, JsonObject? there)
    {
        JsonObject mine = Document(Written(configuration));
        if (there is null)
        {
            return mine;
        }
        JsonObject? read = configuration.AsRead.Text is { } text ? JsonNode.Parse(text)!.AsObject() : null;
        // As it would have been written unchanged, with what an older file does not say.
        JsonObject? unchanged = read is null ? null : Document(Written(Taken(Parsed(read))));
        foreach (string key in mine.Select(entry => entry.Key).Union(there.Select(entry => entry.Key)).ToList())
        {
            bool isMine = unchanged is null ? mine.ContainsKey(key) : !JsonNode.DeepEquals(mine[key], unchanged[key]);
            if (isMine)
            {
                continue;
            }
            if (there.TryGetPropertyValue(key, out JsonNode? theirs))
            {
                mine[key] = theirs?.DeepClone();
            }
            else if (read?.ContainsKey(key) == true)
            {
                mine.Remove(key);
            }
        }
        return mine;
    }

    private static JsonObject Document(JvmLaunchConfiguration written) => JsonSerializer.SerializeToNode(written, JsonOptions)!.AsObject();

    /// <summary>The configuration that a file holds, its owner as it is written.</summary>
    /// <exception cref="JsonException">It holds none.</exception>
    /// <exception cref="ArgumentException">It lacks what every configuration has.</exception>
    private static JvmLaunchConfiguration Parsed(JsonObject file)
    {
        JvmLaunchConfiguration read = file.Deserialize<JvmLaunchConfiguration>(JsonOptions) ?? throw new JsonException("it holds no configuration");
        Validate(read);
        return read;
    }

    private JvmLaunchConfiguration Taken(JvmLaunchConfiguration parsed) => WithOwner(parsed) with { IsSaved = true };

    /// <summary>The configuration of a file; null for no file.</summary>
    private JvmLaunchConfiguration? ReadFile(string file) => KeptFiles.Read(file) is not { } read ? null
        : Taken(Parsed(read)) with { AsRead = new(read.ToJsonString()) };

    public Task<JvmLaunchConfiguration?> LoadAsync(string id, CancellationToken cancellationToken = default)
    {
        string file = FileOf(id);
        return Task.Run(() => ReadFile(file), cancellationToken);
    }

    /// <summary>Every configuration that reads. A file that does not is left as it is and told of, and keeps no other from being listed.</summary>
    public Task<IReadOnlyList<JvmLaunchConfiguration>> ListAsync(CancellationToken cancellationToken = default) => Task.Run(() =>
    {
        try
        {
            return ReadAll(Files(), cancellationToken).Read;
        }
        catch (DirectoryNotFoundException)
        {
            return [];
        }
    }, cancellationToken);

    private FileInfo[] Files() => Directory.Exists(root)
        ? [.. new DirectoryInfo(root).EnumerateFiles("*.json").Take(MostFiles).OrderBy(file => file.FullName, StringComparer.Ordinal)] : [];

    /// <summary>What the files hold, and whether each could be opened.</summary>
    private (IReadOnlyList<JvmLaunchConfiguration> Read, bool IsAll) ReadAll(IEnumerable<FileInfo> files, CancellationToken cancel = default)
    {
        List<JvmLaunchConfiguration> configurations = [];
        bool isAll = true;
        foreach (FileInfo file in files)
        {
            cancel.ThrowIfCancellationRequested();
            try
            {
                if (ReadFile(file.FullName) is { } read) configurations.Add(read);
                KeptFiles.Reads(file.FullName);
            }
            catch (Exception unreadable) when (unreadable is IOException or UnauthorizedAccessException or JsonException or ArgumentException or InvalidOperationException)
            {
                isAll &= unreadable is not (IOException or UnauthorizedAccessException);
                KeptFiles.Say(file.FullName, $"The launch configuration {file.Name} does not read ({KeptFiles.Words(unreadable)}), so it is not listed. It is left as it is: {file.FullName}");
            }
        }
        return (configurations, isAll);
    }

    private readonly Lock foundGate = new();
    private (string Stamp, IReadOnlyList<JvmLaunchConfiguration> Saved) found = ("", []);

    /// <summary>The configuration saved for a main class, as <see cref="ListAsync"/> would have it first, for what is asked
    /// again and again of the window's thread: the files are read only where one changed, and one that does not read is
    /// none. Null for the <paramref name="owner"/> finds those that state none.</summary>
    public JvmLaunchConfiguration? Find(string module, string mainClass, JvmOwnerKey? owner = null) =>
        Kept().FirstOrDefault(item => item.MainClass == mainClass && item.Module == module && item.OwnerProblem is null && SelectionOwners.Same(item.Owner, owner));

    /// <summary>Every configuration that reads, as <see cref="ListAsync"/> would have them, by the rule of <see cref="Find"/>.</summary>
    public IReadOnlyList<JvmLaunchConfiguration> Kept()
    {
        lock (foundGate)
        {
            try
            {
                FileInfo[] files = Files();
                string stamp = string.Join('\n', files.Select(file => $"{file.Name}/{file.LastWriteTimeUtc.Ticks}/{file.Length}"));
                if (stamp != found.Stamp)
                {
                    (IReadOnlyList<JvmLaunchConfiguration> read, bool isAll) = ReadAll(files);
                    // One being written is asked for again.
                    found = (isAll ? stamp : "?", read);
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // Being written: asked again soon.
            }
            return found.Saved;
        }
    }

    public Task DeleteAsync(string id, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string path = FileOf(id);
        if (File.Exists(path))
        {
            File.Delete(path);
        }
        return Task.CompletedTask;
    }

    private string FileOf(string id)
    {
        if (string.IsNullOrWhiteSpace(id) || id.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            Path.GetFileName(id) != id || id is "." or "..")
        {
            throw new ArgumentException("A launch configuration id must be a file name.", nameof(id));
        }
        return Path.Combine(root, id + ".json");
    }

    private static void Validate(JvmLaunchConfiguration configuration)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(configuration.Id);
        ArgumentException.ThrowIfNullOrWhiteSpace(configuration.Name);
        ArgumentException.ThrowIfNullOrWhiteSpace(configuration.Module);
        ArgumentException.ThrowIfNullOrWhiteSpace(configuration.MainClass);
    }

    /// <summary>A configuration as its file has it. What names no owner is written as it was read.</summary>
    private JvmLaunchConfiguration Written(JvmLaunchConfiguration configuration)
    {
        if (configuration.Owner is not { } owner)
        {
            return configuration;
        }
        bool isLink = OwnerInFiles.IsLink(owner, opened.Value);
        return configuration with
        {
            KeptOwner = OwnerInFiles.Entry(owner, opened.Value, isLink ? configuration.Module : null),
            Module = isLink ? $"{configuration.Module} (linked build //{OwnerInFiles.Folder(owner, opened.Value)})" : configuration.Module,
        };
    }

    /// <summary>A configuration as it was read, with the owner its file names, or why that is none.</summary>
    private JvmLaunchConfiguration WithOwner(JvmLaunchConfiguration read)
    {
        if (read.KeptOwner is not { } entry)
        {
            return read;
        }
        (JvmOwnerKey? owner, string? module, string? problem) = OwnerInFiles.Read(entry, opened.Value);
        if (owner is not null && OwnerInFiles.IsLink(owner, opened.Value) && module is null)
        {
            (owner, problem) = (null, "The configuration does not say which module of a linked build it is of, so it is not run. Choose it again.");
        }
        return owner is null ? read with { OwnerProblem = problem }
            : read with { Owner = owner, KeptOwner = null, Module = OwnerInFiles.IsLink(owner, opened.Value) ? module! : read.Module };
    }
}
