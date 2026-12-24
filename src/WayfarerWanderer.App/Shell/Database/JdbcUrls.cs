using System.Globalization;
using Passenger.Core;

namespace WayfarerWanderer.App.Shell.Database;

/// <summary>JDBC's URLs as the connection strings DB Deck's drivers read, for the databases it opens: a JVM project names
/// its database by one (<c>jdbc:postgresql://localhost:5432/shop</c>), with the user and password beside it or in its
/// query. A URL of a database DB Deck opens none of (H2, Oracle, Derby), and one that does not read, gives none.</summary>
public static class JdbcUrls
{
    private const string Scheme = "jdbc:";

    /// <summary>Whether text is a JDBC URL, of any database.</summary>
    public static bool Is(string text) => text.TrimStart().StartsWith(Scheme, StringComparison.OrdinalIgnoreCase);

    /// <summary>The database a JDBC URL names and its connection string, with the <paramref name="user"/> and
    /// <paramref name="password"/> written beside it where the URL gives none of its own; null for one DB Deck does not open.</summary>
    public static (DatabaseKind Kind, string Connection)? Read(string url, string? user = null, string? password = null)
    {
        string written = url.Trim();
        if (!Is(written))
        {
            return null;
        }
        written = written[Scheme.Length..];
        int colon = written.IndexOf(':', StringComparison.Ordinal);
        if (colon <= 0)
        {
            return null;
        }
        string product = written[..colon].ToLowerInvariant();
        string rest = written[(colon + 1)..];
        return product switch
        {
            "postgresql" => Server(DatabaseKind.Postgres, rest, "Host", "Username", ("currentSchema", "Search Path")),
            "redshift" => Server(DatabaseKind.Redshift, rest.StartsWith("iam:", StringComparison.OrdinalIgnoreCase) ? rest["iam:".Length..] : rest, "Host", "Username"),
            "mysql" or "mariadb" => Server(DatabaseKind.MySql, rest, "Server", "User ID"),
            "clickhouse" or "ch" => ClickHouse(rest),
            "netezza" => Server(DatabaseKind.Netezza, rest, "Host", "UserName"),
            "sqlserver" => SqlServer(rest),
            "snowflake" => Snowflake(rest),
            "sqlite" => File(DatabaseKind.Sqlite, rest),
            "duckdb" => File(DatabaseKind.DuckDb, rest),
            _ => null,
        };

        (DatabaseKind, string)? Server(DatabaseKind kind, string at, string hostKey, string userKey, params ReadOnlySpan<(string Asked, string Key)> options)
        {
            if (!at.StartsWith("//", StringComparison.Ordinal))
            {
                return null;
            }
            (string place, Dictionary<string, string> query) = Query(at[2..], '?', '&');
            int slash = place.IndexOf('/', StringComparison.Ordinal);
            string database = slash < 0 ? string.Empty : Uri.UnescapeDataString(place[(slash + 1)..]);
            // The first of several hosts: DB Deck opens one.
            if (HostPort((slash < 0 ? place : place[..slash]).Split(',')[0]) is not { } endpoint)
            {
                return null;
            }
            string kept = With(string.Empty, hostKey, endpoint.Host);
            kept = endpoint.Port is { } port ? With(kept, "Port", port.ToString(CultureInfo.InvariantCulture)) : kept;
            kept = With(kept, "Database", database);
            kept = SignedIn(kept, userKey, query.GetValueOrDefault("user"), query.GetValueOrDefault("password"));
            foreach ((string asked, string key) in options)
            {
                kept = With(kept, key, query.GetValueOrDefault(asked));
            }
            SslChoice ssl = SslOf(product, query);
            return (kind, ssl != SslChoice.Driver && kind.Engine.SslOffered ? DatabaseSsl.With(kind, kept, new SslSettings(ssl, query.GetValueOrDefault("sslrootcert"))) : kept);
        }

        (DatabaseKind, string)? ClickHouse(string at)
        {
            if (Server(DatabaseKind.ClickHouse, WithoutTransport(at), "Host", "Username") is not (var kind, var kept))
            {
                return null;
            }
            int slashes = at.IndexOf("//", StringComparison.Ordinal);
            // Its sslmode says only how the certificate is checked, never whether there is SSL.
            bool secured = at[..slashes].Contains("https", StringComparison.OrdinalIgnoreCase) || On(Query(at[(slashes + 2)..], '?', '&').Options, "ssl") == true;
            return (kind, secured ? With(kept, "Protocol", "https") : kept);
        }

        (DatabaseKind, string)? SqlServer(string at)
        {
            if (!at.StartsWith("//", StringComparison.Ordinal))
            {
                return null;
            }
            (string place, Dictionary<string, string> query) = Query(at[2..], ';', ';');
            string server = query.GetValueOrDefault("serverName") ?? place;
            if (HostPort(server) is not { } endpoint)
            {
                return null;
            }
            string host = query.GetValueOrDefault("instanceName") is { Length: > 0 } instance ? $"{endpoint.Host}\\{instance}" : endpoint.Host;
            string? port = endpoint.Port?.ToString(CultureInfo.InvariantCulture) ?? query.GetValueOrDefault("portNumber") ?? query.GetValueOrDefault("port");
            string kept = With(string.Empty, "Data Source", port is null ? host : $"{host},{port}");
            kept = With(kept, "Initial Catalog", query.GetValueOrDefault("databaseName") ?? query.GetValueOrDefault("database"));
            kept = query.GetValueOrDefault("integratedSecurity") is "true" ? With(kept, "Integrated Security", "true")
                : SignedIn(kept, "User ID", query.GetValueOrDefault("user") ?? query.GetValueOrDefault("userName"), query.GetValueOrDefault("password"));
            kept = query.GetValueOrDefault("encrypt")?.ToLowerInvariant() is "true" or "false" or "strict" ? With(kept, "Encrypt", query["encrypt"]) : kept;
            kept = query.GetValueOrDefault("trustServerCertificate")?.ToLowerInvariant() is "true" or "false"
                ? With(kept, "TrustServerCertificate", query["trustServerCertificate"]) : kept;
            return (DatabaseKind.SqlServer, kept);
        }

        (DatabaseKind, string)? Snowflake(string at)
        {
            if (!at.StartsWith("//", StringComparison.Ordinal))
            {
                return null;
            }
            (string place, Dictionary<string, string> query) = Query(at[2..], '?', '&');
            if (HostPort(place.TrimEnd('/')) is not { } endpoint)
            {
                return null;
            }
            const string cloud = ".snowflakecomputing.com";
            string account = endpoint.Host.EndsWith(cloud, StringComparison.OrdinalIgnoreCase) ? endpoint.Host[..^cloud.Length] : endpoint.Host;
            string kept = With(With(string.Empty, "account", account), "host", endpoint.Host);
            foreach (string key in (string[])["db", "schema", "warehouse", "role"])
            {
                kept = With(kept, key, query.GetValueOrDefault(key));
            }
            return (DatabaseKind.Snowflake, SignedIn(kept, "user", query.GetValueOrDefault("user"), query.GetValueOrDefault("password")));
        }

        static (DatabaseKind, string)? File(DatabaseKind kind, string at)
        {
            string file = at.Split('?')[0];
            return file.Length == 0 || file.StartsWith(":memory:", StringComparison.OrdinalIgnoreCase) || file.StartsWith(":resource:", StringComparison.OrdinalIgnoreCase)
                || file.StartsWith("file:", StringComparison.OrdinalIgnoreCase) || file.StartsWith("md:", StringComparison.OrdinalIgnoreCase)
                    ? null : (kind, With(string.Empty, "Data Source", file));
        }

        string SignedIn(string kept, string userKey, string? own, string? secret) =>
            With(With(kept, userKey, own ?? user), "Password", secret ?? password);
    }

    /// <summary>How a URL's options hold its server to SSL, as the product's own JDBC driver reads them; as DB Deck's driver
    /// does where they say nothing. One that is not known asks for the most, so a connection is never held to less than its
    /// URL asks.</summary>
    private static SslChoice SslOf(string product, Dictionary<string, string> options)
    {
        if (options.GetValueOrDefault("sslmode") is { Length: > 0 } mode)
        {
            return mode.Replace("_", "-", StringComparison.Ordinal).ToLowerInvariant() switch
            {
                "disable" or "disabled" or "none" => SslChoice.Off,
                "allow" or "prefer" or "preferred" => SslChoice.Driver,
                "require" or "required" or "trust" => SslChoice.Required,
                "verify-ca" => SslChoice.VerifyAuthority,
                _ => SslChoice.VerifyHost,
            };
        }
        if (options.GetValueOrDefault("securityLevel") is { Length: > 0 } level)
        {
            return level.ToLowerInvariant() switch
            {
                "onlyunsecured" => SslChoice.Off,
                "preferredunsecured" or "preferredsecured" => SslChoice.Driver,
                _ => SslChoice.Required,
            };
        }
        bool? asked = On(options, "ssl") ?? On(options, "useSSL");
        if (asked == false)
        {
            return SslChoice.Off;
        }
        if (product == "mysql")
        {
            // Its driver uses SSL unless told not to, so what asks it to verify or require stands without useSSL.
            return On(options, "verifyServerCertificate") == true ? SslChoice.VerifyAuthority
                : asked == true || On(options, "requireSSL") == true ? SslChoice.Required : SslChoice.Driver;
        }
        // PostgreSQL's and MariaDB's drivers verify the host once told to use SSL, Redshift's the authority.
        return asked is null ? SslChoice.Driver : product == "redshift" ? SslChoice.VerifyAuthority : SslChoice.VerifyHost;
    }

    /// <summary>Whether a URL turns an option on, one written with no value too (<c>?ssl</c>); null where it does not say.</summary>
    private static bool? On(Dictionary<string, string> options, string option) =>
        options.GetValueOrDefault(option) is { } value ? !value.Equals("false", StringComparison.OrdinalIgnoreCase) && value != "0" : null;

    /// <summary>ClickHouse's URL without the transport it may name first (<c>clickhouse:http://…</c>).</summary>
    private static string WithoutTransport(string at) => at.IndexOf("//", StringComparison.Ordinal) is > 0 and var slashes ? at[slashes..] : at;

    private static string With(string connection, string key, string? value) => value is { Length: > 0 } ? DatabaseKinds.With(connection, key, value) : connection;

    /// <summary>A URL's place and the options after it, by their names whatever their case, each unescaped where a query
    /// (<c>?a=b&amp;c=d</c>) writes them.</summary>
    private static (string Place, Dictionary<string, string> Options) Query(string at, char from, char between)
    {
        Dictionary<string, string> options = new(StringComparer.OrdinalIgnoreCase);
        int start = at.IndexOf(from, StringComparison.Ordinal);
        if (start < 0)
        {
            return (at, options);
        }
        foreach (string option in at[(start + 1)..].Split(between, StringSplitOptions.RemoveEmptyEntries))
        {
            int equals = option.IndexOf('=', StringComparison.Ordinal);
            if (equals > 0)
            {
                string value = option[(equals + 1)..];
                options[option[..equals].Trim()] = from == '?' ? Uri.UnescapeDataString(value) : value.Trim('{', '}');
            }
            else if (equals < 0 && from == '?')
            {
                options.TryAdd(option.Trim(), string.Empty);
            }
        }
        return (at[..start], options);
    }

    /// <summary>A host and the port after it, an IPv6 address in its brackets; null where there is no host or no port reads.</summary>
    private static (string Host, int? Port)? HostPort(string at)
    {
        string place = at[(at.LastIndexOf('@') + 1)..].Trim();
        int colon = place.LastIndexOf(':');
        if (colon < 0 || place.EndsWith(']'))
        {
            return place.Length == 0 ? null : (place, null);
        }
        return colon > 0 && int.TryParse(place[(colon + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out int port) && port is > 0 and < 65536
            ? (place[..colon], port) : null;
    }
}
