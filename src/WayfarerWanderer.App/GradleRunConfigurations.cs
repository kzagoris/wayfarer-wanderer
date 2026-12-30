using System.Text.Json;
using System.Text.Json.Serialization;
using Passenger.Core;
using WayfarerWanderer.App.Shell.State;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App;

internal sealed record GradleRunConfiguration(Guid Id, string Name, string Task, string[] Arguments)
{
    /// <summary>The build the task is of, where that was stated: one of several in the opened folder. Null in every run made or kept while no build is
    /// linked, and in older ones.</summary>
    [JsonIgnore]
    public JvmOwnerKey? Owner { get; init; }

    /// <summary>Why the owner that the file names is none, so that nothing is run; null where it names one, or says nothing of any.</summary>
    [JsonIgnore]
    public string? OwnerProblem { get; init; }

    /// <summary>What the file has of an owner: <see cref="Owner"/> as it is written, or as it was read what names none.</summary>
    [JsonInclude]
    [JsonPropertyName("owner")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal JsonElement? KeptOwner { get; init; }

    /// <summary>What a later Wayfarer keeps with it, written back as it was read.</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Unknown { get; init; }
}

/// <summary>Named Gradle launches and the toolbar selection in this workspace's local state. Those of linked builds have a file of their own beside the
/// other, made with the first and gone with the last: an older Wayfarer, which would run them of the opened folder's build, neither shows them nor writes
/// over them. The selection stays in the first file. The second is not written where it does not read.</summary>
internal sealed class GradleRunConfigurations
{
    /// <param name="Configurations">The runs, those of linked builds last.</param>
    /// <param name="Selected">The selected one's id.</param>
    internal sealed record Contents(GradleRunConfiguration[] Configurations, Guid? Selected)
    {
        /// <summary>Why the runs of linked builds do not read, for a person; null where they do, or there are none.</summary>
        [JsonIgnore]
        public string? LinkedProblem { get; init; }

        /// <summary>Why the first file does not read, for a person; null where it does, or there is none.</summary>
        [JsonIgnore]
        public string? OwnProblem { get; init; }

        /// <summary>Whether the second file has anything, or does not read.</summary>
        [JsonIgnore]
        public bool HasLinked { get; init; }

        /// <summary>Whether the selected one is in the second file, as an entry that is no run.</summary>
        [JsonIgnore]
        public bool IsSelectedDamaged { get; init; }
    }

    /// <summary>What the second file has, in its order: an entry that is no run is kept as it is.</summary>
    private sealed record Linked(IReadOnlyList<(JsonElement Entry, GradleRunConfiguration? Run)> Entries, string? Problem);

    internal const string LinkedFileName = "linked-gradle-runs.json";

    internal const int LinkedVersion = 1;

    /// <summary>The longest second file read or written, in bytes.</summary>
    internal const int LongestLinked = 1024 * 1024;

    private readonly string? file, linkedFile;
    /// <summary>The canonical opened folder, asked for once an owner is written or read.</summary>
    private readonly Lazy<string?> opened;
    private readonly Func<bool>? hasLinks, keepsLinks;
    private Contents current;

    /// <summary>A test hold after each of the two files was written, with its path: one that throws stops the change there.</summary>
    internal Action<string>? FileWritten { get; set; }

    /// <param name="file">The first file; null to keep nothing.</param>
    /// <param name="folder">The opened folder, from which the files say where a build lies.</param>
    /// <param name="hasLinks">Whether builds are linked in it by now; null for never.</param>
    /// <param name="keepsLinks">Whether the kept list has a link by now, one of another window's too; read from the disk, and asked only where the first file does not read.</param>
    public GradleRunConfigurations(string? file, string? folder = null, Func<bool>? hasLinks = null, Func<bool>? keepsLinks = null)
    {
        this.keepsLinks = keepsLinks;
        this.hasLinks = hasLinks;
        this.file = file;
        linkedFile = file is null ? null : Path.Combine(Path.GetDirectoryName(Path.GetFullPath(file))!, LinkedFileName);
        opened = new(() => folder is null ? null : OwnerInFiles.Opened(folder));
        current = ReadFiles().All;
    }

    public Contents Read() => current;

    /// <summary>Why the runs of a file are not known; null where they are. A first file that does not read is an empty one where no build is linked and no run of
    /// one is kept, as it was before builds could be linked.</summary>
    public string? WhyNotRead => Guarded(current) ?? current.LinkedProblem;

    /// <summary>Why the run that was selected is not known, so that nothing else is started for it until another is selected; null where it is, or none was.</summary>
    public string? WhyNotSelected => Guarded(current) ?? (current.Selected is not { } id || current.Configurations.Any(run => run?.Id == id) ? null
        : current.LinkedProblem ?? (current.IsSelectedDamaged ? "The Gradle run that is chosen cannot be read. Choose another." : null));

    private string? Guarded(Contents read) => read.OwnProblem is { } problem && (read.HasLinked || hasLinks?.Invoke() == true) ? problem : null;

    public Contents Reload() => file is null ? current : current = ReadFiles().All;

    private (Contents All, Linked Linked) ReadFiles()
    {
        Contents own = ReadFile();
        Linked linked = ReadLinked();
        // One that is in both was on its way from one to the other: the first file is written between, and says where it is.
        HashSet<Guid> first = [.. own.Configurations.OfType<GradleRunConfiguration>().Select(run => run.Id)];
        GradleRunConfiguration[] runs = [.. linked.Entries.Select(entry => entry.Run).OfType<GradleRunConfiguration>().Where(run => !first.Contains(run.Id))];
        return (own with
        {
            Configurations = [.. own.Configurations.Select(WithOwner), .. runs], LinkedProblem = linked.Problem,
            HasLinked = linked.Problem is not null || linked.Entries.Count > 0 || own.OwnProblem is not null && keepsLinks?.Invoke() == true,
            IsSelectedDamaged = own.Selected is { } id && linked.Entries.Any(entry => entry.Run is null && IsOf(entry.Entry, id)),
        }, linked);
        static bool IsOf(JsonElement entry, Guid id) => entry.ValueKind == JsonValueKind.Object && entry.TryGetProperty("id", out JsonElement said)
            && said.ValueKind == JsonValueKind.String && said.TryGetGuid(out Guid its) && its == id;
    }

    private Contents ReadFile()
    {
        if (file is null)
        {
            return new([], null);
        }
        try
        {
            using FileStream stream = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            return JsonSerializer.Deserialize<Contents>(stream, StateFile.Options) is { Configurations: not null } read
                ? read : Unread("is damaged");
        }
        catch (Exception none) when (none is FileNotFoundException or DirectoryNotFoundException)
        {
            return new([], null);
        }
        catch (Exception unreadable) when (unreadable is IOException or UnauthorizedAccessException or JsonException)
        {
            return Unread(unreadable is JsonException ? "is damaged" : "cannot be opened");
        }

        Contents Unread(string why) => new([], null) { OwnProblem = $"The file of the Gradle runs {why}: {file}. Which was chosen is not known until it is repaired or set aside." };
    }

    private Linked ReadLinked()
    {
        if (linkedFile is null)
        {
            return new([], null);
        }
        byte[] bytes;
        try
        {
            using FileStream stream = File.Open(linkedFile, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            bytes = new byte[Math.Min(stream.Length, LongestLinked) + 1];
            int length = stream.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
            if (length > LongestLinked)
            {
                return Unread("is too long");
            }
            Array.Resize(ref bytes, length);
        }
        catch (Exception none) when (none is FileNotFoundException or DirectoryNotFoundException)
        {
            return new([], null);
        }
        catch (Exception unreadable) when (unreadable is IOException or UnauthorizedAccessException)
        {
            return Unread("cannot be opened");
        }
        try
        {
            using JsonDocument document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 16, AllowDuplicateProperties = false });
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("version", out JsonElement said) || said.ValueKind != JsonValueKind.Number)
            {
                return Unread("is damaged");
            }
            if (!said.TryGetInt32(out int version) || version != LinkedVersion)
            {
                return Unread("was written by another version of Wayfarer");
            }
            return root.TryGetProperty("configurations", out JsonElement runs) && runs.ValueKind == JsonValueKind.Array
                ? new([.. runs.EnumerateArray().Select(entry => (entry.Clone(), Run(entry)))], null) : Unread("is damaged");
        }
        catch (Exception damaged) when (damaged is JsonException or InvalidOperationException)
        {
            // Its message has some of what the file holds.
            return Unread("is damaged");
        }
    }

    private Linked Unread(string why) => new([], $"The file of the Gradle runs of linked builds {why}: {linkedFile}. None is listed until it is repaired or deleted.");

    /// <summary>A run of a linked build; null for an entry that is none. One that names no owner, or the opened folder's own build, is not run of that build.</summary>
    private GradleRunConfiguration? Run(JsonElement entry)
    {
        try
        {
            return entry.Deserialize<GradleRunConfiguration>(StateFile.Options) is { Name: not null, Task: not null, Arguments: not null } read
                ? OfLink(WithOwner(read.KeptOwner is null ? read with { KeptOwner = JsonSerializer.SerializeToElement(new object()) } : read), read.KeptOwner) : null;
        }
        catch (Exception unlike) when (unlike is JsonException or InvalidOperationException)
        {
            return null;
        }

        GradleRunConfiguration OfLink(GradleRunConfiguration run, JsonElement? said) => run.Owner is null || IsLinks(run) ? run
            : run with { Owner = null, KeptOwner = said, OwnerProblem = "The run is kept among those of linked builds and names the opened folder's own, so it is not run. Choose it again." };
    }

    private GradleRunConfiguration WithOwner(GradleRunConfiguration read)
    {
        if (read?.KeptOwner is not { } entry)
        {
            return read!;
        }
        (JvmOwnerKey? owner, _, string? problem) = opened.Value is { } folder ? OwnerInFiles.Read(entry, folder) : (null, null, "It is not known which folder the run is of, so it is not run.");
        return owner is null ? read with { OwnerProblem = problem } : read with { Owner = owner, KeptOwner = null };
    }

    /// <summary>A run as its file has it. What names no owner is written as it was read.</summary>
    private GradleRunConfiguration Written(GradleRunConfiguration run) => run?.Owner is not { } owner ? run!
        : run with { KeptOwner = OwnerInFiles.Entry(owner, opened.Value ?? throw new InvalidOperationException("Runs of a stated build are kept for an opened folder alone.")) };

    /// <summary>Whether a run is kept in the second file: of a linked build, or of one that is not known, which an older Wayfarer would run of the opened folder's.</summary>
    private bool IsLinks(GradleRunConfiguration run) => run?.Owner is { } owner ? opened.Value is { } folder && OwnerInFiles.IsLink(owner, folder) : run?.OwnerProblem is not null;

    public void Save(GradleRunConfiguration configuration) => Change(current =>
        current with { Configurations = [.. current.Configurations.Where(item => item.Id != configuration.Id), configuration], Selected = configuration.Id });

    public void Select(Guid? id) => Change(current => current with { Selected = id });

    public void Remove(Guid id) => Change(current =>
        current with { Configurations = [.. current.Configurations.Where(item => item.Id != id)], Selected = current.Selected == id ? null : current.Selected });

    /// <summary>Why the first file is not written over; null where it reads, and where nothing is linked.</summary>
    public string? WhyNotOwn => Guarded(current);

    /// <summary>The first file.</summary>
    public string? OwnFile => file;

    /// <summary>Gives a first file that does not read another name beside it, so that a new one is begun. It is never deleted, nor put over another.</summary>
    /// <exception cref="IOException">It could not be renamed, and is where it was.</exception>
    public void SetAside()
    {
        if (file is null) return;
        lock (StateFile.Lock(file))
        {
            using FileStream held = StateFile.Hold(file, StateFile.HeldFor);
            // Asked again under the lock: it may have been mended by now, and is left as it is then.
            if (ReadFiles().All.OwnProblem is { } problem && !StateFile.SetAside(file, new IOException(problem), "the Gradle runs of this folder begin anew"))
            {
                throw new IOException($"{file} could not be given another name.");
            }
            current = ReadFiles().All;
        }
    }

    private void Change(Func<Contents, Contents> change)
    {
        if (file is null)
        {
            current = change(current);
            return;
        }
        lock (StateFile.Lock(file))
        {
            using FileStream held = StateFile.Hold(file, StateFile.HeldFor);
            (Contents had, Linked linked) = ReadFiles();
            if (Guarded(had) is { } unread)
            {
                // Another window may have linked a build: from here on it is said here too, with the ways out.
                current = had;
                throw new IOException(unread);
            }
            Contents updated = change(had);
            ILookup<bool, GradleRunConfiguration> runs = updated.Configurations.ToLookup(IsLinks);
            byte[] own = JsonSerializer.SerializeToUtf8Bytes(updated with { Configurations = [.. runs[false].Select(Written)] }, StateFile.Options);
            // What comes to the second file is there before the first is written, and what leaves it goes after: stopped between, no run is lost.
            GradleRunConfiguration[] links = [.. runs[true]];
            HashSet<Guid> coming = [.. links.Select(run => run.Id)];
            GradleRunConfiguration[] leaving = [.. linked.Entries.Select(entry => entry.Run).OfType<GradleRunConfiguration>().Where(run => !coming.Contains(run.Id))];
            linked = WriteLinked(linked, [.. leaving, .. links]);
            AtomicFile.Write(file, own);
            FileWritten?.Invoke(file);
            current = updated with { Configurations = [.. runs[false], .. links], OwnProblem = null };
            linked = WriteLinked(linked, links);
            current = current with { HasLinked = linked.Problem is not null || linked.Entries.Count > 0 };
        }
    }

    /// <summary>Writes the second file where its runs are others now, and says what it has then.</summary>
    /// <exception cref="IOException">It does not read, or would be too long, and is left as it is.</exception>
    private Linked WriteLinked(Linked had, IReadOnlyList<GradleRunConfiguration> runs)
    {
        if (had.Entries.Select(entry => entry.Run).OfType<GradleRunConfiguration>().ToHashSet(ReferenceEqualityComparer.Instance).SetEquals(runs))
        {
            return had;
        }
        if (had.Problem is { } problem)
        {
            throw new IOException(problem);
        }
        (JsonElement Entry, GradleRunConfiguration? Run)[] entries =
        [
            .. had.Entries.Where(entry => entry.Run is null || runs.Contains(entry.Run, ReferenceEqualityComparer.Instance)),
            .. runs.Where(run => !had.Entries.Any(entry => ReferenceEquals(entry.Run, run))).Select(run => (JsonSerializer.SerializeToElement(Written(run), StateFile.Options), run)),
        ];
        if (entries.Length == 0)
        {
            File.Delete(linkedFile!);
            FileWritten?.Invoke(linkedFile!);
            return new(entries, null);
        }
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(new { Version = LinkedVersion, Configurations = entries.Select(entry => entry.Entry) }, StateFile.Options);
        if (bytes.Length > LongestLinked)
        {
            throw new IOException("The Gradle runs of linked builds would be too long to be kept.");
        }
        AtomicFile.Write(linkedFile!, bytes);
        FileWritten?.Invoke(linkedFile!);
        return new(entries, null);
    }
}
