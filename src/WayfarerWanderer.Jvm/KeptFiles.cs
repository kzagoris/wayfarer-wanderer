using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Passenger.Core;

namespace WayfarerWanderer.Jvm;

/// <summary>The small JSON files that Wayfarer keeps and a person may edit: the JDK tables, a project's <c>project.json</c> and its
/// launch configurations. One that does not read is never written over: it is told of, and given another name beside it before a new one is
/// begun. Each change reads, changes and writes the file with every other window kept out, so what another saved stands.</summary>
public static class KeptFiles
{
    /// <summary>The longest file that is read, in bytes. They are a few lines each, and some come with the project.</summary>
    public const int Longest = 1024 * 1024;

    /// <summary>How long a change waits for another window's.</summary>
    private static readonly TimeSpan WaitFor = TimeSpan.FromSeconds(5);

    private static readonly Lock saidGate = new();

    /// <summary>What was said last of a file that does not read, so that it is said once.</summary>
    private static readonly Dictionary<string, string> said = new(PathNames.Comparer);

    /// <summary>Told, on any thread, of a file that did not read or was set aside: the file, what to say of it, and the file to show. The app has a
    /// window say it; null says it nowhere.</summary>
    public static Action<string, string, string>? Told { get; set; }

    /// <summary>What the file holds; null where there is none.</summary>
    /// <exception cref="JsonException">It is damaged, no object, or too long.</exception>
    /// <exception cref="IOException">It cannot be opened.</exception>
    /// <exception cref="UnauthorizedAccessException">It may not be opened.</exception>
    internal static JsonObject? Read(string file)
    {
        byte[] bytes;
        try
        {
            using FileStream stream = new(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            bytes = new byte[Math.Min(stream.Length, Longest) + 1];
            int length = stream.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
            if (length > Longest)
            {
                throw new JsonException("it is too long");
            }
            Array.Resize(ref bytes, length);
        }
        catch (Exception none) when (none is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
        // Decoded as a text editor may have saved it: a byte-order mark is no part of it.
        using StreamReader text = new(new MemoryStream(bytes), Encoding.UTF8);
        return JsonNode.Parse(text.ReadToEnd(), documentOptions: new JsonDocumentOptions { AllowDuplicateProperties = false }) as JsonObject
            ?? throw new JsonException("it holds no object");
    }

    /// <summary>The <c>schema</c> of a file where that is newer than <paramref name="known"/>, which is then not written; null where it is not.</summary>
    internal static long? NewerSchema(JsonObject document, int known) =>
        document["schema"] is JsonValue value && value.GetValueKind() == JsonValueKind.Number && value.TryGetValue(out double schema) && schema > known ? (long)schema : null;

    /// <summary>Runs a change of the file with no other change of it, in this process or another, under way.</summary>
    /// <exception cref="IOException">Another holds it for too long.</exception>
    internal static void Change(string file, Action change)
    {
        string full = Path.GetFullPath(file);
        string named = Path.Combine(PathNames.Canonical(Path.GetDirectoryName(full)!), Path.GetFileName(full));
        string name = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{Environment.UserName}\n{(OperatingSystem.IsWindows() ? named.ToUpperInvariant() : named)}")))[..32];
        Mutex? others = null;
        try
        {
            others = new Mutex(false, $@"Global\wayfarer-kept-{name}");
        }
        catch (Exception refused) when (refused is IOException or UnauthorizedAccessException or WaitHandleCannotBeOpenedException or PlatformNotSupportedException)
        {
            // A system that has none for it: this process's own changes are still one at a time.
        }
        using (others)
        {
            lock (InProcess.GetOrAdd(name, _ => new object()))
            {
                bool held = false;
                try
                {
                    try
                    {
                        held = others?.WaitOne(WaitFor) ?? false;
                        if (others is not null && !held)
                        {
                            throw new IOException($"Another Wayfarer is changing {full}. Try again.");
                        }
                    }
                    catch (AbandonedMutexException)
                    {
                        // One that ended within its change: the file was put in place whole or not at all.
                        held = true;
                    }
                    change();
                }
                finally
                {
                    if (held)
                    {
                        others!.ReleaseMutex();
                    }
                }
            }
        }
    }

    /// <summary>A lock a file, so that one waited for keeps no other from being changed.</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, object> InProcess = new(StringComparer.Ordinal);

    /// <summary>Puts the file in place whole, its folder made.</summary>
    internal static void Write(string file, JsonObject document, JsonSerializerOptions options)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
        byte[] bytes = Encoding.UTF8.GetBytes(document.ToJsonString(options));
        if (bytes.Length > Longest)
        {
            throw new IOException($"{Path.GetFileName(file)} would be too long to be read again, so it was not written.");
        }
        AtomicFile.Write(file, bytes);
        Reads(file);
    }

    /// <summary>Gives a file that does not read another name beside it, never one that is taken, and tells of it.</summary>
    /// <param name="file">The file.</param>
    /// <param name="why">Why it does not read.</param>
    /// <param name="stands">What stands in its place, as "a new one is begun".</param>
    /// <exception cref="IOException">It could not be renamed, and is where it was, so it is not to be written.</exception>
    internal static void SetAside(string file, Exception why, string stands)
    {
        string aside = file + ".bad";
        for (int n = 2; File.Exists(aside); n++)
        {
            aside = $"{file}.{n}.bad";
        }
        try
        {
            File.Move(file, aside);
        }
        catch (Exception refused) when (refused is IOException or UnauthorizedAccessException)
        {
            throw new IOException($"{Path.GetFileName(file)} does not read ({Words(why)}) and could not be set aside, so it was not written over: {refused.Message}", refused);
        }
        lock (saidGate) said.Remove(file);
        Told?.Invoke(file, $"{Path.GetFileName(file)} did not read ({Words(why)}), so {stands}. What it held is kept as {aside}", aside);
    }

    /// <summary>Tells of a file that does not read, or is not written, once until it does or for another reason.</summary>
    internal static void Say(string file, string words)
    {
        lock (saidGate)
        {
            if (said.GetValueOrDefault(file) == words) return;
            said[file] = words;
        }
        Told?.Invoke(file, words, file);
    }

    /// <summary>The file reads: what is said next of it is news again.</summary>
    internal static void Reads(string file)
    {
        lock (saidGate) said.Remove(file);
    }

    /// <summary>Why a file does not read, for a person: where it stops, and nothing of what it holds.</summary>
    internal static string Words(Exception why) => why switch
    {
        JsonException { LineNumber: { } line } => $"line {line + 1} is no JSON of its kind",
        JsonException { InnerException: null, Path: null } damaged when damaged.Message.StartsWith("it ", StringComparison.Ordinal) => damaged.Message,
        JsonException or InvalidOperationException or ArgumentException or FormatException => "it is damaged",
        _ => why.Message.TrimEnd('.'),
    };
}

/// <summary>One of Wayfarer's own tables kept in a file that more than one window reads and writes. A change starts from the file as it is then. A
/// file that does not read counts as what was last known of it, and is set aside as the next change is written; one of a newer Wayfarer, or that
/// cannot be opened, is left alone, and changes hold for this run.</summary>
internal sealed class KeptTable<T> where T : class
{
    private readonly Lock gate = new();
    private readonly string? file;
    private readonly bool keeps;
    private readonly int schema;
    private readonly JsonSerializerOptions options;
    private readonly Func<JsonObject, T> read;
    private readonly Action<T, JsonObject> write;
    private T value;
    private (DateTime Written, long Length) loaded;

    /// <param name="file">The file; null keeps the table in memory.</param>
    /// <param name="keeps">Whether changes are written; false reads the file once and tells nothing of it.</param>
    /// <param name="schema">The newest <c>schema</c> that is known, and written.</param>
    /// <param name="none">The table where there is no file.</param>
    /// <param name="read">The table that a file holds; what it throws of its shape is a damaged file.</param>
    /// <param name="write">Puts the table into the file's document, which keeps whatever else it holds.</param>
    /// <param name="options">How the document is written.</param>
    public KeptTable(string? file, bool keeps, int schema, T none, Func<JsonObject, T> read, Action<T, JsonObject> write, JsonSerializerOptions options)
    {
        (this.file, this.keeps, this.schema, this.read, this.write, this.options) = (file, keeps, schema, read, write, options);
        value = none;
        Load();
    }

    /// <summary>The table as it is now, read again where another window changed the file.</summary>
    public T Value
    {
        get
        {
            lock (gate)
            {
                if (keeps && file is not null && Stamp() is var stamp && stamp != default && stamp != loaded) Load();
                return value;
            }
        }
    }

    /// <summary>Changes the table as the file has it now and writes it; a <paramref name="change"/> that gives null changes nothing.</summary>
    /// <returns>Whether it changed anything.</returns>
    /// <exception cref="IOException">It could not be written. The change holds for this run.</exception>
    public bool Change(Func<T, T?> change)
    {
        lock (gate)
        {
            if (!keeps || file is null)
            {
                return Take(change(value));
            }
            bool changed = false;
            KeptFiles.Change(file, () =>
            {
                JsonObject? document = null;
                Exception? damaged = null;
                string? leave = null;
                try
                {
                    document = KeptFiles.Read(file);
                    leave = Newer(document);
                    // Left alone, the file has not what was changed for this run.
                    if (document is not null && (leave is null || Stamp() != loaded)) value = read(document);
                }
                catch (Exception error) when (IsDamage(error))
                {
                    damaged = error;
                }
                catch (Exception refused) when (refused is IOException or UnauthorizedAccessException)
                {
                    leave = Unopened(refused);
                }
                changed = Take(change(value));
                if (!changed) return;
                if (leave is not null)
                {
                    loaded = Stamp();
                    KeptFiles.Say(file, leave);
                    return;
                }
                if (damaged is not null)
                {
                    KeptFiles.SetAside(file, damaged, "a new one is begun");
                    document = null;
                }
                document ??= [];
                document["schema"] = schema;
                write(value, document);
                KeptFiles.Write(file, document, options);
                loaded = Stamp();
            });
            return changed;
        }
    }

    private bool Take(T? next)
    {
        if (next is null) return false;
        value = next;
        return true;
    }

    private void Load()
    {
        if (file is null) return;
        loaded = Stamp();
        string? problem = null;
        try
        {
            if (KeptFiles.Read(file) is { } document)
            {
                // Of a newer one, what this one makes nothing of is no damage.
                problem = Newer(document);
                value = read(document);
            }
        }
        catch (Exception error) when (IsDamage(error))
        {
            problem ??= $"{Path.GetFileName(file)} does not read ({KeptFiles.Words(error)}), so what it holds is not in use. It is left as it is until something is changed here, and is then set aside, not written over: {file}";
        }
        catch (Exception refused) when (refused is IOException or UnauthorizedAccessException)
        {
            problem = Unopened(refused);
        }
        if (!keeps) return;
        if (problem is null) KeptFiles.Reads(file);
        else KeptFiles.Say(file, problem);
    }

    private string? Newer(JsonObject? document) => document is not null && KeptFiles.NewerSchema(document, schema) is { } newer
        ? $"{Path.GetFileName(file)} was written by a newer Wayfarer (schema {newer}). It is left as it is: what is changed here holds until this Wayfarer ends" : null;

    private string Unopened(Exception refused) =>
        $"{Path.GetFileName(file)} cannot be opened ({refused.Message.TrimEnd('.')}). It is left as it is: what is changed here holds until this Wayfarer ends";

    private static bool IsDamage(Exception error) => error is JsonException or InvalidOperationException or ArgumentException or FormatException or NotSupportedException;

    private (DateTime, long) Stamp()
    {
        try
        {
            return new FileInfo(file!) is { Exists: true } info ? (info.LastWriteTimeUtc, info.Length) : default;
        }
        catch (Exception unreadable) when (unreadable is IOException or UnauthorizedAccessException)
        {
            return default;
        }
    }
}
