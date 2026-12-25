using System.Text.Json;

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

    public async Task SaveAsync(JvmLaunchConfiguration configuration, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        Validate(configuration);
        JvmLaunchConfiguration written = Written(configuration);
        Directory.CreateDirectory(root);
        string destination = FileOf(configuration.Id);
        string staging = destination + ".new";
        try
        {
            await using (FileStream stream = new(staging, FileMode.Create, FileAccess.Write, FileShare.None, 4096,
                             FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await JsonSerializer.SerializeAsync(stream, written, JsonOptions, cancellationToken).ConfigureAwait(false);
            }
            File.Move(staging, destination, overwrite: true);
        }
        finally
        {
            if (File.Exists(staging))
            {
                File.Delete(staging);
            }
        }
    }

    public async Task<JvmLaunchConfiguration?> LoadAsync(string id, CancellationToken cancellationToken = default)
    {
        string path = FileOf(id);
        if (!File.Exists(path))
        {
            return null;
        }
        await using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.Asynchronous);
        JvmLaunchConfiguration? configuration = await JsonSerializer.DeserializeAsync<JvmLaunchConfiguration>(
            stream,
            JsonOptions,
            cancellationToken).ConfigureAwait(false);
        return configuration is null ? null : ValidateAndReturn(configuration);
    }

    public async Task<IReadOnlyList<JvmLaunchConfiguration>> ListAsync(CancellationToken cancellationToken = default)
    {
        if (!Directory.Exists(root))
        {
            return [];
        }
        List<JvmLaunchConfiguration> configurations = [];
        foreach (string file in Directory.EnumerateFiles(root, "*.json").Order(StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            await using FileStream stream = new(file, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.Asynchronous);
            JvmLaunchConfiguration? configuration = await JsonSerializer.DeserializeAsync<JvmLaunchConfiguration>(
                stream,
                JsonOptions,
                cancellationToken).ConfigureAwait(false);
            if (configuration is not null)
            {
                configurations.Add(ValidateAndReturn(configuration));
            }
        }
        return configurations;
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
                FileInfo[] files = Directory.Exists(root)
                    ? [.. new DirectoryInfo(root).EnumerateFiles("*.json").OrderBy(file => file.FullName, StringComparer.Ordinal)] : [];
                string stamp = string.Join('\n', files.Select(file => $"{file.Name}/{file.LastWriteTimeUtc.Ticks}/{file.Length}"));
                if (stamp != found.Stamp)
                {
                    found = (stamp, [.. files.Select(Read).OfType<JvmLaunchConfiguration>()]);
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // Being written: asked again soon.
            }
            return found.Saved;
        }

        JvmLaunchConfiguration? Read(FileInfo file)
        {
            try
            {
                return JsonSerializer.Deserialize<JvmLaunchConfiguration>(File.ReadAllText(file.FullName), JsonOptions) is { } read ? WithOwner(read) with { IsSaved = true } : null;
            }
            catch (JsonException)
            {
                return null;
            }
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

    private JvmLaunchConfiguration ValidateAndReturn(JvmLaunchConfiguration configuration)
    {
        Validate(configuration);
        return WithOwner(configuration) with { IsSaved = true };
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
