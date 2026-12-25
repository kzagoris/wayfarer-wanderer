using System.Text.Encodings.Web;
using System.Text.Json;
using Passenger.Core;

namespace WayfarerWanderer.Jvm;

/// <summary>
/// The builds linked in an opened folder, in the order they were linked, kept as one JSON file in the IDE's state of that folder (never
/// in the repository). There is no file until a build is linked and none once the last link is gone. One written by another version, too
/// long or damaged gives no links and the reason, and is never written over. An entry that does not read by itself is kept as it is.
/// Changes are made under a lock file that every Wayfarer on the same state honours, which may take seconds: never on the window's thread.
/// </summary>
/// <param name="file">The file, in the folder where <see cref="WorkspaceModelCache"/> keeps the opened folder's model.</param>
internal sealed class LinkedBuildRegistry(string file)
{
    public const int Version = 1;

    public const string FileName = "linked-builds.json";

    /// <summary>The longest file read or written, in bytes.</summary>
    public const int Longest = 1024 * 1024;

    /// <summary>How many builds may be linked in one folder.</summary>
    public const int Most = 64;

    private static readonly TimeSpan HeldFor = TimeSpan.FromSeconds(5), OpensWithin = TimeSpan.FromMilliseconds(250);

    private static readonly JsonWriterOptions Written = new() { Indented = true, NewLine = "\n" };

    private static readonly JsonSerializerOptions AsTheyAre = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>What the file holds. Makes no file, and asks nothing about the folders it names (<see cref="LinkAdmission.Restore"/> does). One that cannot
    /// be opened is tried again for a moment: another window may be putting a new one in its place.</summary>
    public KeptLinks Read()
    {
        long began = System.Diagnostics.Stopwatch.GetTimestamp();
        while (true)
        {
            if (Read(out bool isShut) is var kept && (!isShut || System.Diagnostics.Stopwatch.GetElapsedTime(began) > OpensWithin))
            {
                return kept;
            }
            Thread.Sleep(5);
        }
    }

    private KeptLinks Read(out bool isShut)
    {
        isShut = false;
        byte[] bytes;
        try
        {
            using FileStream stream = new(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            bytes = new byte[Math.Min(stream.Length, Longest) + 1];
            int length = stream.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
            if (length > Longest)
            {
                return Unread("is too long");
            }
            Array.Resize(ref bytes, length);
        }
        catch (Exception none) when (none is FileNotFoundException or DirectoryNotFoundException)
        {
            return KeptLinks.None;
        }
        catch (Exception unreadable) when (unreadable is IOException or UnauthorizedAccessException)
        {
            isShut = true;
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
            if (!said.TryGetInt32(out int version) || version != Version)
            {
                return Unread("was written by another version of Wayfarer");
            }
            if (!root.TryGetProperty("links", out JsonElement links) || links.ValueKind != JsonValueKind.Array)
            {
                return Unread("is damaged");
            }
            if (links.GetArrayLength() > Most)
            {
                return Unread($"has more than {Most} links");
            }
            return new([.. links.EnumerateArray().Select((entry, at) => Kept(entry.Clone(), at))], null);
        }
        catch (Exception damaged) when (damaged is JsonException or InvalidOperationException)
        {
            // Its message has some of what the file holds.
            return Unread("is damaged");
        }
    }

    /// <summary>Links a folder after those there are, or says why not. It is judged once before the file is touched, and again with the
    /// links, trust and models of the moment before it is written.</summary>
    public LinkDecision Add(LinkScope scope, string folder, JvmBuildSystem? stated = null, CancellationToken cancellationToken = default)
    {
        LinkDecision Judge(KeptLinks kept) => Judged(kept, scope, folder, stated);

        LinkDecision first = Judge(Read());
        if (first.Refusal is not null)
        {
            return first;
        }
        LinkDecision last = first;
        string? failed = Changing(kept => (last = Judge(kept)).Link is { } link ? [.. kept.Links.Select(one => one.Entry), Entry(link)] : null, cancellationToken);
        return last.Refusal is null && failed is not null ? new(null, new(LinkRefusalKind.Registry, failed)) : last;
    }

    /// <summary>What <see cref="Add"/> would come to now. Nothing is written.</summary>
    public LinkDecision Judged(LinkScope scope, string folder) => Judged(Read(), scope, folder, null);

    private static LinkDecision Judged(KeptLinks kept, LinkScope scope, string folder, JvmBuildSystem? stated)
    {
        if (kept.Problem is { } problem)
        {
            return new(null, new(LinkRefusalKind.Registry, problem));
        }
        LinkDecision decision = LinkAdmission.Admit(scope, folder, stated, [.. kept.Links.Select(link => link.Build).OfType<LinkedBuild>()]);
        return decision.Link is null || kept.Links.Count < Most ? decision : new(null, new(LinkRefusalKind.TooMany, $"{Most} builds are linked, which is as many as a folder may have."));
    }

    /// <summary>Takes a link out, read or not, and leaves its folder as it is. The reason where that could not be written; null where the
    /// link is gone, whoever took it out.</summary>
    public string? Remove(KeptLink link, CancellationToken cancellationToken = default)
    {
        int At(KeptLinks kept) => kept.Links.ToList().FindIndex(one => one.Entry.GetRawText() == link.Entry.GetRawText());

        KeptLinks now = Read();
        return now.Problem is not null || At(now) < 0 ? now.Problem
            : Changing(kept => At(kept) is >= 0 and int gone ? [.. kept.Links.Where((_, at) => at != gone).Select(one => one.Entry)] : null, cancellationToken);
    }

    /// <summary>For tests: run just before the file is written, with the lock held.</summary>
    internal Action? Writing { get; set; }

    /// <summary>Whether there is a file, without reading it.</summary>
    public bool Exists => File.Exists(file);

    /// <summary>Does something while no Wayfarer changes the list, if a build is still linked as it was; else nothing. Waits as a change does, and throws
    /// where the lock is not had in time.</summary>
    public void While(LinkedBuild build, Action act, CancellationToken cancellationToken)
    {
        using FileStream held = Hold(cancellationToken);
        if (Read().Links.Any(one => one.Build == build))
        {
            act();
        }
    }

    /// <summary>Writes what <paramref name="change"/> makes of the links the file has now, unless it makes nothing or the file does not
    /// read. The reason where the file is not as asked.</summary>
    private string? Changing(Func<KeptLinks, IReadOnlyList<JsonElement>?> change, CancellationToken cancellationToken)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
            using FileStream held = Hold(cancellationToken);
            KeptLinks kept = Read();
            if (kept.Problem is not null)
            {
                return kept.Problem;
            }
            if (change(kept) is not { } links)
            {
                return null;
            }
            // The wait for the lock was long enough for the folder to close.
            cancellationToken.ThrowIfCancellationRequested();
            if (links.Count == 0)
            {
                File.Delete(file);
                return null;
            }
            byte[] bytes = Bytes(links);
            if (bytes.Length > Longest)
            {
                return "The list of linked builds would be too long to be kept.";
            }
            Writing?.Invoke();
            cancellationToken.ThrowIfCancellationRequested();
            AtomicFile.Write(file, bytes);
            return null;
        }
        catch (Exception failed) when (failed is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return $"The list of linked builds could not be written ({failed.GetType().Name}).";
        }
    }

    /// <summary>The lock file beside the registry, open sharing nothing, as the IDE's other state is held.</summary>
    private FileStream Hold(CancellationToken cancellationToken)
    {
        long began = System.Diagnostics.Stopwatch.GetTimestamp();
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                return new FileStream(file + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException) when (System.Diagnostics.Stopwatch.GetElapsedTime(began) < HeldFor)
            {
                cancellationToken.WaitHandle.WaitOne(5);
            }
        }
    }

    private static KeptLinks Unread(string why) => new([], $"The list of linked builds {why}. No build is linked until it is repaired or deleted.");

    private static KeptLink Kept(JsonElement entry, int at)
    {
        string? path = Text(entry, "path"), root = Text(entry, "root"), file = Text(entry, "entryFile");
        string name = path is null ? $"number {at + 1}" : LinkAdmission.Shown(path);
        JvmBuildSystem? system = SystemOf(Text(entry, "buildSystem"));
        string? problem = path is null || Path.IsPathRooted(path) ? "has no path inside the opened folder"
            : root is null || !Path.IsPathFullyQualified(root) ? "does not say which folder it was"
            : system is null ? "has no build system that is known here"
            : file is null || Path.IsPathRooted(file) ? "does not say which file it starts at"
            : null;
        return new(problem is null ? new(root!, path!, system!.Value, file!) : null, name, problem, entry);
    }

    /// <summary>What a build system is called in a file.</summary>
    internal static string Word(JvmBuildSystem system) => system switch { JvmBuildSystem.Maven => "maven", JvmBuildSystem.Gradle => "gradle", _ => "idea" };

    /// <summary>The build system a file's word is for; null for none that is known here.</summary>
    internal static JvmBuildSystem? SystemOf(string? word) => word switch
    {
        "maven" => JvmBuildSystem.Maven,
        "gradle" => JvmBuildSystem.Gradle,
        "idea" => JvmBuildSystem.Idea,
        _ => null,
    };

    /// <summary>A text of an entry that may be a path; null where it has none.</summary>
    internal static string? Text(JsonElement entry, string name)
    {
        if (entry.ValueKind != JsonValueKind.Object || !entry.TryGetProperty(name, out JsonElement value) || value.ValueKind != JsonValueKind.String)
        {
            return null;
        }
        try
        {
            string text = value.GetString()!;
            return string.IsNullOrWhiteSpace(text) || text.Length > LinkAdmission.LongestPath || text.Contains('\0', StringComparison.Ordinal) ? null : text;
        }
        catch (InvalidOperationException)
        {
            // Half of a surrogate pair, which is no text.
            return null;
        }
    }

    private static JsonElement Entry(LinkedBuild link) => JsonSerializer.SerializeToElement(new Dictionary<string, string>
    {
        ["root"] = link.Root,
        ["path"] = link.Path,
        ["buildSystem"] = Word(link.System),
        ["entryFile"] = link.EntryFile,
    }, AsTheyAre);

    private static byte[] Bytes(IReadOnlyList<JsonElement> links)
    {
        using MemoryStream stream = new();
        using (Utf8JsonWriter writer = new(stream, Written))
        {
            writer.WriteStartObject();
            writer.WriteNumber("version", Version);
            writer.WriteStartArray("links");
            foreach (JsonElement link in links)
            {
                // As it was written: an entry that does not read may hold what cannot be written anew.
                writer.WriteRawValue(link.GetRawText());
            }
            writer.WriteEndArray();
            writer.WriteEndObject();
        }
        return stream.ToArray();
    }
}
