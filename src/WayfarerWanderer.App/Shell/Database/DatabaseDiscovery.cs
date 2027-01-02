// After Passenger 32c967849 src/Passenger.App/Database/DatabaseDiscovery.cs, MIT (notices/Passenger/LICENSE): its database
// files found and kinds told alike; the connections a folder names are a JVM project's (ConfiguredDatabases, JdbcUrls) in
// place of a .NET project's settings, user secrets, launch profiles, compose runs and AppHosts.
using System.Data.Common;
using Passenger.Core;
using WayfarerWanderer.App.Shell.Navigation;

namespace WayfarerWanderer.App.Shell.Database;

/// <summary>Finds the open folder's database connections by reading its files alone: nothing is connected to, and nothing of
/// the project's runs.</summary>
internal static class DatabaseDiscovery
{
    /// <summary>The most settings files read in a folder, the nearest first.</summary>
    private const int MostSettings = 500;

    /// <summary>The folder's connections, none opened: those its applications' settings name, then its own database files, one
    /// that cannot be read now taken as <paramref name="known"/> has it (by its canonical path).</summary>
    internal static async Task<IReadOnlyList<DatabaseSource>> ReadAsync(string folder, IReadOnlyDictionary<string, DatabaseKind> known, CancellationToken cancel) =>
        await BackgroundWork.Run(() => Read(folder, known, cancel), cancel);

    private static List<DatabaseSource> Read(string folder, IReadOnlyDictionary<string, DatabaseKind> known, CancellationToken cancel)
    {
        string root = PathNames.Canonical(folder);
        List<string> listed = [.. FileIndex.Walk(root, cancel)];
        List<DatabaseSource> found = [];
        foreach (string relative in listed.Where(ConfiguredDatabases.Is).Take(MostSettings))
        {
            cancel.ThrowIfCancellationRequested();
            // A link leading out of the folder names nothing of it, and one to another computer is never followed.
            string candidate = Path.Join(root, relative);
            if (!FoundPaths.Askable(candidate, [root]) || (!WorkspaceTrust.Trusts(root) && LinksAway.Is(candidate)))
            {
                continue;
            }
            string file = PathNames.Canonical(candidate);
            if (!PathNames.IsUnder(file, root))
            {
                continue;
            }
            foreach (ConfiguredDatabases.Named named in ConfiguredDatabases.In(file))
            {
                if (Source(named, relative, root, ModuleOf(root, relative)) is { } source && !found.Any(s => s.Kind == source.Kind && s.ConnectionString == source.ConnectionString))
                {
                    found.Add(source with { FoundAs = new FoundString(source.ConnectionString, [file]) });
                }
            }
        }
        (IReadOnlyList<(string Path, DatabaseKind Kind)> databases, bool files) = DatabaseFiles.In(root, listed, known);
        found.AddRange(databases.Where(d => !found.Any(s => s.FileOpened is { } opened && PathNames.Same(opened, d.Path))).Select(d => DatabaseFiles.Source(root, d.Path, d.Kind)));
        // The folder's Parquet and CSV files, which a DuckDB in memory reads where none is there.
        if (files && !found.Any(s => s.Engine.ReadsFolderFiles))
        {
            found.Add(new DatabaseSource(DuckDbFiles.Schema, DatabaseKind.DuckDb, root)
            {
                ConnectionString = "Data Source=:memory:", FoundWhere = DatabaseSource.InFolderFiles,
            });
        }
        cancel.ThrowIfCancellationRequested();
        return found;
    }

    /// <summary>The folder a module runs in, which a file it names stands under: the one its <c>src</c> is in, else the settings
    /// file's own.</summary>
    private static string ModuleOf(string root, string relative)
    {
        string[] parts = relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        int source = Array.IndexOf(parts, "src");
        return Path.Join([root, .. source >= 0 ? parts[..source] : parts[..^1]]);
    }

    /// <summary>A database settings name as a connection of its kind, its secrets marked
    /// (<see cref="DatabaseKinds.MarkFound"/>), a file's path made whole from <paramref name="module"/>, the folder it
    /// runs in; null for one that names no database DB Deck opens.</summary>
    internal static DatabaseSource? Source(ConfiguredDatabases.Named named, string where, string folder, string module)
    {
        string from = $"found in {where.Replace('\\', '/')}";
        ContainerSecrets.Mark(named.Password ?? string.Empty);
        if (JdbcUrls.Is(named.Url))
        {
            if (JdbcUrls.Read(named.Url, named.User, named.Password) is not (DatabaseKind kind, string connection))
            {
                return null;
            }
            DatabaseKinds.MarkFound(connection);
            return kind.Engine.Found(new FoundConnection(connection, new DbConnectionStringBuilder { ConnectionString = connection }, []), module) is { } kept
                ? new DatabaseSource(named.Name, kind, folder) { ConnectionString = kept, FoundWhere = from } : null;
        }
        DatabaseKinds.MarkFound(named.Url);
        return DatabaseEngines.All.Select(e => (Engine: e, Recognized: e.Recognized(named.Url, []))).Where(e => e.Recognized is not null)
            .OrderBy(e => e.Recognized!.Value.Rank).FirstOrDefault() is { Engine: { } engine, Recognized: { } given }
                ? new DatabaseSource(named.Name, engine.Kind, folder) { ConnectionString = given.Connection, FoundWhere = from } : null;
    }
}
