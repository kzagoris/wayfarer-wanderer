using System.Data.Common;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Passenger.Core;

namespace WayfarerWanderer.App.Shell.Database;

/// <summary>A connection as the project folder's shared file has it: where it goes and as which user, a file of the project by
/// its path from the project's root. Nothing of a secret, a key file, a trusted host key or a cloud sign-in is in it.</summary>
internal sealed record SharedConnection(Guid Id, string Name, DatabaseKind Kind, string ConnectionString, DatabaseMark Mark = DatabaseMark.None, SharedTunnel? Tunnel = null);

/// <summary>A shared connection's SSH host, its port (0 for ssh's configuration's) and user (empty for it).</summary>
internal sealed record SharedTunnel(string Host, int Port, string User);

/// <summary>What the person alone has of a shared connection, by its id: the options its file does not take (<paramref name="Options"/>,
/// of a connection of this <paramref name="Kind"/>), its tunnel's key file and trusted host keys, and its cloud sign-in.</summary>
public sealed record SharedOwn(DatabaseKind Kind, string Options, string? KeyFile, IReadOnlyList<TrustedHostKey> HostKeys, CloudSignIn? SignIn);

/// <summary>The shared file as read: its connections in its order, why each other entry of it was left out, and why it did not
/// read at all (<paramref name="Unread"/>), its connections then unknown rather than none.</summary>
internal sealed record SharedRead(IReadOnlyList<SharedConnection> Connections, IReadOnlyList<string> LeftOut, string? Unread = null);

/// <summary>The connections a project folder shares, in its <c>.wayfarer/databases.json</c>, which travels with the project.
/// Others write it, so it is read bounded and entry by entry, and only options known to say where a connection goes are taken
/// from it or written to it: a list of what may be there, not of what may not. One that does not read is never written over.</summary>
internal static class SharedConnections
{
    public const string Folder = ".wayfarer";
    public const string FileName = "databases.json";

    /// <summary>The file as it is said to the person.</summary>
    public const string Said = Folder + "/" + FileName;

    private const int Version = 1;
    private const int Longest = 1024 * 1024;
    private const int Most = 200;
    private const int LongestName = 200;
    private const int LongestString = 4000;

    private static readonly Lock Writing = new();
    private static readonly JsonSerializerOptions Written = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private static readonly JsonDocumentOptions Reading = new() { MaxDepth = 16, AllowDuplicateProperties = false };

    /// <summary>The options a shared connection may hold beside those <see cref="LoginServers"/> knows, as it writes names: the
    /// database it opens, and how a driver speaks to its server.</summary>
    private static readonly HashSet<string> Taken =
    [
        "database", "initialcatalog", "db", "schema", "warehouse", "role", "account", "region", "keyspace", "defaultkeyspace", "uri", "configuration", "serviceurl", "accountendpoint", "endpoint",
        "protocol", "compression", "usecompression", "multipleactiveresultsets", "searchpath", "clientencoding", "encoding", "timezone", "charset", "characterset", "multisubnetfailover",
        "applicationintent", "targetsessionattributes", "servercompatibilitymode", "integratedsecurity", "trustedconnection", "convertzerodatetime", "allowzerodatetime", "treattinyasboolean",
        "allowuservariables", "datetimekind", "mode", "cache", "foreignkeys", "recursivetriggers", "accessmode", "localdatacenter", "clustername", "usehttps", "ssl", "securitylevel",
        "hostnameincertificate", "persistsecurityinfo", "guidformat", "oldguids",
    ];

    /// <summary>The options of a MongoDB URI's query and of a Redis configuration that may be shared, by the same rule.</summary>
    private static readonly HashSet<string> InUri =
    [
        "replicaset", "authsource", "tls", "ssl", "retrywrites", "retryreads", "w", "wtimeoutms", "journal", "readpreference", "readconcernlevel", "directconnection", "loadbalanced", "appname",
        "maxpoolsize", "minpoolsize", "connecttimeoutms", "sockettimeoutms", "serverselectiontimeoutms", "compressors", "srvservicename", "srvmaxhosts",
    ];

    private static readonly HashSet<string> InConfiguration =
    [
        "ssl", "user", "name", "abortconnect", "connecttimeout", "connectretry", "synctimeout", "asynctimeout", "keepalive", "defaultdatabase", "allowadmin", "servicename", "protocol", "sslhost",
    ];

    /// <summary>The shared file of a project folder. Its real place is the folder's own (<see cref="Place"/>).</summary>
    public static string FileOf(string root) => Path.Combine(root, Folder, FileName);

    /// <summary>The file with its links followed, refused where they lead out of the project folder.</summary>
    private static string Place(string root)
    {
        string place = PathNames.Canonical(FileOf(root));
        return PathNames.IsUnder(place, PathNames.Canonical(root)) ? place : throw new IOException($"{Said} leads outside the project folder");
    }

    /// <summary>Reads a project folder's shared connections, off the window's thread; a file not there shares none.</summary>
    public static SharedRead Read(string root)
    {
        try
        {
            return File.Exists(FileOf(root)) || Directory.Exists(FileOf(root)) ? Parsed(Bytes(Place(root)), root) : new SharedRead([], []);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or ArgumentException or InvalidOperationException or FormatException)
        {
            return new SharedRead([], [], $"{Said} does not read, so its connections stay as they were: {error.Message}");
        }
    }

    private static byte[] Bytes(string place)
    {
        using FileStream stream = new(place, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (stream.Length > Longest)
        {
            throw new IOException("it is larger than 1 MB");
        }
        byte[] bytes = new byte[Longest + 1];
        int length = stream.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
        return length > Longest ? throw new IOException("it is larger than 1 MB") : bytes[..length];
    }

    private static JsonObject Document(byte[] bytes)
    {
        ReadOnlySpan<byte> text = bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble) ? bytes.AsSpan(Encoding.UTF8.Preamble.Length) : bytes;
        JsonObject document = JsonNode.Parse(text, documentOptions: Reading) as JsonObject ?? throw new JsonException("it is not a JSON object");
        if (document["version"] is not JsonValue version || !version.TryGetValue(out int number) || number < 1)
        {
            throw new JsonException("it names no version");
        }
        if (number > Version)
        {
            throw new JsonException("a newer Wayfarer wrote it");
        }
        return document["connections"] is JsonArray ? document : throw new JsonException("it lists no connections");
    }

    private static SharedRead Parsed(byte[] bytes, string root)
    {
        List<SharedConnection> connections = [];
        List<string> leftOut = [];
        int at = 0;
        foreach (JsonNode? entry in (JsonArray)Document(bytes)["connections"]!)
        {
            at++;
            string called = entry is JsonObject named && Text(named, "name") is { Length: > 0 } name ? ContainerSecrets.InSaid(name.Length > 60 ? name[..60] + "…" : name)
                : string.Create(CultureInfo.InvariantCulture, $"entry {at}");
            try
            {
                SharedConnection read = connections.Count < Most ? Entry(entry, root) : throw new FormatException(string.Create(CultureInfo.InvariantCulture, $"only the first {Most} are taken"));
                if (connections.Any(c => c.Id == read.Id))
                {
                    throw new FormatException("another has its id");
                }
                connections.Add(read);
            }
            catch (Exception refused) when (refused is FormatException or ArgumentException or InvalidOperationException or OverflowException or RefusedException or IOException)
            {
                // A driver's own words may quote the string it refused.
                leftOut.Add($"{called}: {(refused is FormatException or RefusedException ? refused.Message : "its connection string does not read")}");
            }
        }
        return new SharedRead(connections, leftOut);
    }

    private static string? Text(JsonObject of, string key) => of[key] is JsonValue value && value.TryGetValue(out string? text) ? text : null;

    /// <summary>An entry of the file as a connection; a FormatException says why it is none.</summary>
    private static SharedConnection Entry(JsonNode? node, string root)
    {
        if (node is not JsonObject entry)
        {
            throw new FormatException("it is no connection");
        }
        if (!Guid.TryParseExact(Text(entry, "id"), "D", out Guid id) || id == Guid.Empty)
        {
            throw new FormatException("it has no id");
        }
        if (Text(entry, "name")?.Trim() is not { Length: > 0 and <= LongestName } name || name.Any(char.IsControl))
        {
            throw new FormatException("its name can't be one");
        }
        DatabaseKind kind = Named<DatabaseKind>(Text(entry, "kind"), "its kind of database is not known");
        DatabaseMark mark = entry.ContainsKey("mark") ? Named<DatabaseMark>(Text(entry, "mark"), "its mark is not known") : DatabaseMark.None;
        if (Text(entry, "connectionString") is not { Length: <= LongestString } given)
        {
            throw new FormatException("it has no connection string");
        }
        (string connection, string held, IReadOnlyList<string> names) = Vetted(kind, given);
        if (held.Length > 0)
        {
            throw new FormatException($"{string.Join(", ", names)} can't be taken from a shared file");
        }
        SharedTunnel? tunnel = null;
        if (entry["tunnel"] is { } through)
        {
            if (through is not JsonObject told || Text(told, "host") is not { } host)
            {
                throw new FormatException("its SSH tunnel names no host");
            }
            int port = told["port"] switch
            {
                null => 0,
                JsonValue number when number.TryGetValue(out int read) => read,
                _ => throw new FormatException("its SSH tunnel's port is no number"),
            };
            tunnel = new SharedTunnel(host, port, Text(told, "user") ?? string.Empty);
            if (!kind.Engine.Tunnels || SshTunnels.WhyNotNamed(new SshTunnel(host, port, tunnel.User)) is not null)
            {
                throw new FormatException("its SSH tunnel's host, port or user can't be one");
            }
        }
        // Refused here where it leads out of the project folder.
        Resolved(kind, connection, root);
        return new SharedConnection(id, name, kind, connection, mark, tunnel);
    }

    private static T Named<T>(string? name, string why)
        where T : struct, Enum => Enum.GetNames<T>().Contains(name) ? Enum.Parse<T>(name!) : throw new FormatException(why);

    /// <summary>A connection string in two: what may be shared, and the rest, each option of it named. Throws a FormatException
    /// for one a value of which may not be shared and can't be taken apart (a URI's option, a login inside an address).</summary>
    private static (string Shared, string Held, IReadOnlyList<string> Names) Vetted(DatabaseKind kind, string connection)
    {
        DatabaseEngine engine = kind.Engine;
        (string rest, string secret) = KeptConnection.Split(kind, connection);
        DbConnectionStringBuilder shared = new() { ConnectionString = rest };
        DbConnectionStringBuilder held = new() { ConnectionString = secret };
        List<string> names = [.. held.Keys.Cast<string>()];
        string? authority = engine.SslOffered ? engine.SslOf(rest).Authority : null;
        foreach (string key in shared.Keys.Cast<string>().ToList())
        {
            string value = Convert.ToString(shared[key], CultureInfo.InvariantCulture) ?? string.Empty;
            string name = LoginServers.Name(key);
            if (ContainerSecrets.Secret(key) || !(Taken.Contains(name) || LoginServers.SaysWhere(name) || value.Length > 0 && value == authority))
            {
                held[key] = shared[key];
                names.Add(key);
                shared.Remove(key);
                continue;
            }
            Check(key, name, value);
        }
        return (engine.Builder(shared.ConnectionString).ConnectionString, held.ConnectionString, names);
    }

    private static void Check(string key, string name, string value)
    {
        if (value.Any(char.IsControl) || value.Length > LongestString)
        {
            throw new FormatException($"{key} holds what no address or name has");
        }
        if (name == "configuration")
        {
            // Its driver takes no URL, and of an option written twice the last.
            HashSet<string> once = [];
            foreach (string option in value.Split(','))
            {
                int equals = option.IndexOf('=');
                string named = equals < 0 ? string.Empty : option[..equals].Trim();
                if (equals < 0 ? option.Contains('@') || option.Contains("://", StringComparison.Ordinal) : !InConfiguration.Contains(LoginServers.Name(named)) || !once.Add(LoginServers.Name(named)))
                {
                    throw new FormatException(equals < 0 ? "a server in its configuration can't be shared" : $"{named} in its configuration can't be shared");
                }
            }
            return;
        }
        int scheme = value.IndexOf("://", StringComparison.Ordinal);
        if (scheme < 0)
        {
            // A login written into an address, as ann:secret@host.
            if (value.Contains('@') && !LoginServers.IsUser(name) && !(name is "host" or "server" && value.StartsWith('@')))
            {
                throw new FormatException($"{key} holds a login, which can't be shared");
            }
            return;
        }
        string rest = value[(scheme + 3)..];
        // A MongoDB URI's user alone is no secret; of another's (Redis's) it is the password.
        bool isMongo = name == "uri" && value[..scheme].ToLowerInvariant() is "mongodb" or "mongodb+srv";
        int query = rest.IndexOf('?');
        int end = rest.IndexOfAny(['/', '?', '#']) is var stop and >= 0 ? stop : rest.Length;
        // After its authority an @ may be a password's, its / not encoded.
        if (rest.LastIndexOf('@') is var at and >= 0 && (at > end || rest[..at].Contains(':') || !isMongo))
        {
            throw new FormatException($"{key} holds a login, which can't be shared");
        }
        if (rest.Contains('#') || query >= 0 && name is not "uri")
        {
            throw new FormatException($"{key} holds options that can't be shared");
        }
        HashSet<string> given = [];
        foreach (string option in query < 0 ? [] : rest[(query + 1)..].Split('&', ';'))
        {
            string named = Uri.UnescapeDataString(option.Split('=', 2)[0]);
            if (named.Length > 0 && (!InUri.Contains(LoginServers.Name(named)) || !given.Add(LoginServers.Name(named))))
            {
                throw new FormatException($"{named} in its URI can't be shared");
            }
        }
    }

    /// <summary>A shared connection string with its project's files (a database file, a certificate) by their whole paths here;
    /// a FormatException for one that leads out of the project folder, its links followed.</summary>
    private static string Resolved(DatabaseKind kind, string connection, string root)
    {
        return OverPaths(kind, connection, written =>
        {
            string top = FoundPaths.Canonical(root);
            if (Path.IsPathRooted(written) || written.AsSpan().ContainsAny(['\\', ':', '|', '\0']))
            {
                throw new FormatException("a file it names is not in the project folder");
            }
            string candidate = Path.GetFullPath(written, top);
            if (!FoundPaths.Askable(candidate, [top]) || LinksAway.Is(candidate))
            {
                throw new FormatException("a file it names is not in the project folder");
            }
            string full = PathNames.Canonical(candidate);
            return PathNames.IsUnder(full, top) ? full : throw new FormatException("a file it names is not in the project folder");
        });
    }

    /// <summary>A connection string with each path of its files written anew, a database in memory left as it is.</summary>
    private static string OverPaths(DatabaseKind kind, string connection, Func<string, string> anew)
    {
        DatabaseEngine engine = kind.Engine;
        string file = engine.IsFile ? engine.FileOf(connection) : string.Empty;
        string? authority = engine.SslOffered ? engine.SslOf(connection).Authority : null;
        DbConnectionStringBuilder paths = new() { ConnectionString = engine.Builder(connection).ConnectionString };
        foreach (string key in paths.Keys.Cast<string>().ToList())
        {
            string value = Convert.ToString(paths[key], CultureInfo.InvariantCulture) ?? string.Empty;
            if (value.Length > 0 && (value == file && file != ":memory:" || value == authority))
            {
                paths[key] = anew(value);
            }
        }
        return engine.Builder(paths.ConnectionString).ConnectionString;
    }

    /// <summary>Whether a shared connection's database file and certificate, where it has them, still lie in its project folder, their links followed:
    /// asked as it opens, as a link may have been put in its place since the file was read.</summary>
    public static bool IsContained(DatabaseSource source)
    {
        string top = FoundPaths.Canonical(source.Folder);
        string? authority = source.Engine.SslOffered ? source.Engine.SslOf(source.ConnectionString).Authority : null;
        return (string.IsNullOrEmpty(authority) || InsideLocally(Path.GetFullPath(authority, top), top))
            && (source.FileOpened is { } file ? InsideLocally(file, top)
                : !source.Engine.IsFile || source.Engine.FileOf(source.ConnectionString) is "" or ":memory:");

        static bool InsideLocally(string candidate, string top) =>
            FoundPaths.Askable(candidate, [top]) && !LinksAway.Is(candidate) && PathNames.IsUnder(PathNames.Canonical(candidate), top);
    }

    /// <summary>A connection as its shared entry and the person's own part of it make it here.</summary>
    public static DatabaseSource AsMade(SharedConnection entry, SharedOwn? own, string root)
    {
        string connection = Resolved(entry.Kind, entry.ConnectionString, root);
        if (own is { Options.Length: > 0 } laid && laid.Kind == entry.Kind)
        {
            try
            {
                connection = DatabaseKinds.LaidOver(entry.Kind, connection, laid.Options);
            }
            catch (Exception unread) when (unread is ArgumentException or FormatException)
            {
                IdeErrors.Write($"Database: options kept for {ContainerSecrets.InSaid(entry.Name)} no longer fit it: {string.Join(", ", new DbConnectionStringBuilder { ConnectionString = laid.Options }.Keys.Cast<string>())}");
            }
        }
        return new DatabaseSource(entry.Name, entry.Kind, root)
        {
            Id = entry.Id,
            ConnectionString = connection,
            SecretKept = true,
            Shared = true,
            Mark = entry.Mark,
            Tunnel = entry.Tunnel is { } through ? new SshTunnel(through.Host, through.Port, through.User) { KeyFile = own?.KeyFile, HostKeys = own?.HostKeys ?? [] } : null,
            SignIn = own?.SignIn,
        };
    }

    /// <summary>A connection as its project would share it, what stays the person's own, and the names of what stays theirs;
    /// a FormatException says why it can't be shared.</summary>
    public static (SharedConnection Entry, SharedOwn Own, IReadOnlyList<string> Stays) Of(DatabaseSource source, string root)
    {
        (string connection, string held, IReadOnlyList<string> names) = Vetted(source.Kind, source.ConnectionString);
        string top = PathNames.Canonical(root);
        connection = OverPaths(source.Kind, connection, path => PathNames.Canonical(Path.GetFullPath(path, top)) is var full && PathNames.IsUnder(full, top)
            ? Path.GetRelativePath(top, full).Replace('\\', '/') : throw new FormatException($"{Path.GetFileName(path)} is not in the project folder, so nobody else would have it"));
        // A secret never put in the system's store stays out of the state too.
        string options = KeptConnection.Split(source.Kind, held).Kept;
        if (source.Name.Trim() is not { Length: > 0 and <= LongestName } name || name.Any(char.IsControl))
        {
            throw new FormatException("its name can't be shared");
        }
        SharedTunnel? tunnel = null;
        if (source.Tunnel is { } through)
        {
            tunnel = SshTunnels.WhyNotNamed(through) is { } why ? throw new FormatException(why) : new SharedTunnel(through.Host, through.Port, through.User);
        }
        SharedConnection entry = new(source.Id, name, source.Kind, connection, source.Mark, tunnel);
        // What its file would be read back as, so nothing is written that a teammate's Wayfarer refuses.
        Entry(Node(entry, null), root);
        List<string> stays = [.. names];
        if (source.Tunnel?.KeyFile is { Length: > 0 })
        {
            stays.Add("SSH key file");
        }
        if (source.SignIn is not null)
        {
            stays.Add("cloud sign-in");
        }
        return (entry, new SharedOwn(source.Kind, options, source.Tunnel?.KeyFile, source.Tunnel?.HostKeys ?? [], source.SignIn), stays);
    }

    /// <summary>An entry as the file has it, for the person to read before it is written.</summary>
    public static string Shown(SharedConnection entry) => Node(entry, null).ToJsonString(Written);

    /// <summary>An entry written over the one the file has, whose other parts stand.</summary>
    private static JsonObject Node(SharedConnection entry, JsonObject? over)
    {
        JsonObject node = over ?? [];
        node["id"] = entry.Id.ToString("D");
        node["name"] = entry.Name;
        node["kind"] = entry.Kind.ToString();
        node["connectionString"] = entry.ConnectionString;
        Put("mark", entry.Mark == DatabaseMark.None ? null : JsonValue.Create(entry.Mark.ToString()));
        if (entry.Tunnel is not { } through)
        {
            node.Remove("tunnel");
            return node;
        }
        JsonObject tunnel = node["tunnel"] as JsonObject ?? [];
        tunnel["host"] = through.Host;
        tunnel["port"] = through.Port;
        tunnel["user"] = through.User;
        if (tunnel.Parent is null)
        {
            node["tunnel"] = tunnel;
        }
        return node;

        void Put(string key, JsonNode? value)
        {
            if (value is null)
            {
                node.Remove(key);
            }
            else
            {
                node[key] = value;
            }
        }
    }

    /// <summary>Puts one connection in the file, changes it or takes it out (<paramref name="next"/> null), every other entry left
    /// as it is written, off the window's thread. Null once written, else why not: the file does not read, or holds another
    /// than <paramref name="was"/> (null for none), as somebody changed it meanwhile.</summary>
    public static string? Change(string root, Guid id, SharedConnection? was, SharedConnection? next)
    {
        lock (Writing)
        {
            try
            {
                string place = Place(root);
                byte[]? before = File.Exists(place) ? Bytes(place) : null;
                JsonObject document = before is null ? new JsonObject { ["version"] = Version, ["connections"] = new JsonArray() } : Document(before);
                JsonArray connections = (JsonArray)document["connections"]!;
                JsonObject? there = connections.OfType<JsonObject>().FirstOrDefault(e => Guid.TryParseExact(Text(e, "id"), "D", out Guid named) && named == id);
                if (there is null && next is null)
                {
                    // Somebody took it out already.
                    return null;
                }
                if (there is null ? was is not null : !Same(there, was))
                {
                    return $"{Said} was changed meanwhile, so nothing was written";
                }
                if (next is null)
                {
                    connections.Remove(there);
                }
                else if (there is null)
                {
                    connections.Add((JsonNode)Node(next, null));
                }
                else
                {
                    Node(next, there);
                }
                // Looked at once more just before, so another's change that came meanwhile is not written over.
                byte[]? now = File.Exists(place) ? Bytes(place) : null;
                if ((now is null) != (before is null) || now is not null && !now.AsSpan().SequenceEqual(before))
                {
                    return $"{Said} was changed meanwhile, so nothing was written";
                }
                if (connections.Count == 0 && document.Count == 2)
                {
                    File.Delete(place);
                    return null;
                }
                string ending = before is not null && before.AsSpan().IndexOf("\r\n"u8) >= 0 ? "\r\n" : "\n";
                string text = document.ToJsonString(Written).ReplaceLineEndings(ending) + ending;
                Directory.CreateDirectory(Path.GetDirectoryName(place)!);
                AtomicFile.Write(place, Encoding.UTF8.GetBytes(text));
                return null;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or ArgumentException or InvalidOperationException or FormatException)
            {
                return $"{Said} was not written: {error.Message}";
            }
        }

        bool Same(JsonObject there, SharedConnection? expected)
        {
            try
            {
                return expected is not null && Entry(there, root) == expected;
            }
            catch (Exception unread) when (unread is FormatException or ArgumentException or InvalidOperationException or OverflowException or RefusedException)
            {
                return false;
            }
        }
    }
}
