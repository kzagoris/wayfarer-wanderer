// From Passenger 494009d7 src/Passenger.App/State/StateStore.cs, MIT (notices/Passenger/LICENSE).
using System.Text.Json.Nodes;
using Passenger.Core;
using WayfarerWanderer.App.Shell.Settings;

namespace WayfarerWanderer.App.Shell.State;

/// <summary>Wayfarer's state folder: the settings and the documents every window shares, and a folder of documents for each
/// project (<see cref="ProjectState"/>). One store per root, shared by the windows that use it, written a moment after a
/// change and only through it.</summary>
public sealed class StateStore
{
    public const string SettingsFile = "settings.json";

    /// <summary>The file <see cref="Trust"/> is kept in.</summary>
    public const string TrustFile = "trust.json";

    /// <summary>The file of what New Project made for Git with the last project (<see cref="NewProject"/>).</summary>
    public const string NewProjectFile = "newProject.json";

    /// <summary>The file of how each folder's .fxml files were last shown (<see cref="FxmlViews"/>).</summary>
    public const string FxmlViewsFile = "fxmlViews.json";

    /// <summary>The file of how each folder's .form files were last shown (<see cref="FormViews"/>).</summary>
    public const string FormViewsFile = "formViews.json";

    /// <summary>The file of the agents the offer to connect them has named (<see cref="AgentOffers"/>).</summary>
    public const string AgentOffersFile = "agentOffers.json";

    /// <summary>The file of what each kind of file with a preview shows (<see cref="Previews"/>).</summary>
    public const string PreviewsFile = "previews.json";

    /// <summary>The file of what the update check keeps (<see cref="Updates"/>).</summary>
    public const string UpdatesFile = "updates.json";

    /// <summary>The file of where each database connection's login belongs (<see cref="DatabaseLogins"/>).</summary>
    public const string DatabaseLoginsFile = "databaseLogins.json";

    private static readonly Dictionary<string, StateStore> Shared = new(StringComparer.Ordinal);

    private readonly Dictionary<string, (ProjectState Documents, int Holds)> projects = new(StringComparer.Ordinal);
    private readonly string key;
    private int users;

    private StateStore(string root, string key)
    {
        Root = root;
        this.key = key;
        Settings = SettingsStore.Kept(new StateDocument<AppSettings>(Path.Combine(root, SettingsFile)));
        Layout = new(Path.Combine(root, "layout.json"));
        Placement = new(Path.Combine(root, "windowPlacement.json"));
        Recent = new(Path.Combine(root, RecentFile));
        Trust = new(Path.Combine(root, TrustFile));
        NewProject = new(Path.Combine(root, NewProjectFile));
        FxmlViews = new(Path.Combine(root, FxmlViewsFile));
        FormViews = new(Path.Combine(root, FormViewsFile));
        AgentOffers = new(Path.Combine(root, AgentOffersFile));
        Previews = new(Path.Combine(root, PreviewsFile));
        Updates = new(Path.Combine(root, UpdatesFile));
        DatabaseLogins = new(Path.Combine(root, DatabaseLoginsFile));
        // Before this process writes any: a change is written a moment after it is made, and only through this store.
        UsedBefore = new[] { Path.Combine(root, SettingsFile), Layout.Path, Recent.Path, Updates.Path }.Any(File.Exists)
            || Directory.Exists(Path.Combine(root, "workspaces"));
    }

    /// <summary>Whether an earlier run left state here: a new state folder's first start asks the look first.</summary>
    public bool UsedBefore { get; }

    /// <summary>The marker a start an agent's <c>--mcp-attach</c> made of a new state folder leaves, so the person's next
    /// start asks the first start's question that one did not (Passenger's <c>UpdatesState.FirstStartLeft</c>).</summary>
    public const string FirstStartLeftFile = "firstStartLeft";

    /// <summary>Whether a start an agent made of this state left the first start's question to the person's next start.</summary>
    public bool FirstStartLeft => File.Exists(Path.Combine(Root, FirstStartLeftFile));

    /// <summary>Leaves the first start's question to the next start (<paramref name="left"/>), or takes the marker away as
    /// the question is asked; a marker the system cannot write or take away is logged and passed over.</summary>
    public void LeaveFirstStart(bool left)
    {
        string marker = Path.Combine(Root, FirstStartLeftFile);
        try
        {
            if (left)
            {
                Directory.CreateDirectory(Root);
                AtomicFile.Write(marker, []);
            }
            else
            {
                File.Delete(marker);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            IdeErrors.Write($"First start: the marker {marker} could not be {(left ? "written" : "taken away")}: {error.Message}");
        }
    }

    /// <summary>The file <see cref="Recent"/> is kept in.</summary>
    public const string RecentFile = "recentFolders.json";

    /// <summary>A state folder other than the person's, for a test or a second, separate setup.</summary>
    public const string Variable = "WAYFARER_SETTINGS";

    /// <summary>The folder: WAYFARER_SETTINGS names it, else a portable copy's data folder (<see cref="ThisCopy.Data"/>),
    /// else the user's local application data, as the start found it: on Linux XDG_DATA_HOME moves that, and the login
    /// shell's may come while Wayfarer runs.</summary>
    public static string DefaultRoot => Named ?? ThisCopy.Data ?? (personsRoot ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Passenger.Core.Product.Name));

    private static string? personsRoot;

    /// <summary>A folder or file of the state's cache, which holds only what can be made again.</summary>
    public static string Cache(params ReadOnlySpan<string> parts) => CacheIn(DefaultRoot, parts);

    /// <summary>A folder or file of the cache of the state folder <paramref name="stateFolder"/> (a window's).</summary>
    public static string CacheIn(string stateFolder, params ReadOnlySpan<string> parts) => Path.Combine([stateFolder, "cache", .. parts]);

    /// <summary>The folder WAYFARER_SETTINGS names, or null where it names none or this portable copy's own data folder,
    /// which it gave the programs it starts (<see cref="NameWhole"/>).</summary>
    public static string? Named => Environment.GetEnvironmentVariable(Variable) is { Length: > 0 } folder
        && !(ThisCopy.Data is { } data && PathNames.Same(folder, data)) ? folder : null;

    /// <summary>The one way to write a folder: from the folder Wayfarer was started in, and with this system's separators and
    /// no "..", so a file's path under it is the path its tab has.</summary>
    internal static string Whole(string named) => Path.GetFullPath(named);

    /// <summary>Makes the folder WAYFARER_SETTINGS names whole (<see cref="Whole"/>), and names a portable copy's data
    /// folder where it names none: this process and every program it starts (a terminal's shell, another Wayfarer) then
    /// take the same folder.</summary>
    public static void NameWhole()
    {
        // Settled here, before the login shell's environment is read.
        _ = DefaultRoot;
        if (Named is { } named && Whole(named) is var whole && whole != named)
        {
            OwnEnvironment.Set(Variable, whole);
        }
        else if (Named is null && ThisCopy.Data is { } data)
        {
            OwnEnvironment.Set(Variable, data);
        }
    }

    public string Root { get; }

    public SettingsStore Settings { get; }

    /// <summary>The person's one layout of the tool windows, which every folder opens on, each window's change merged in.</summary>
    public StateDocument<Docking.DockLayout> Layout { get; }

    public StateDocument<WindowPlacementState> Placement { get; }

    /// <summary>The folders opened lately, which the Welcome screen and File, Recent Folders list.</summary>
    public StateDocument<Welcome.RecentFoldersState> Recent { get; }

    /// <summary>The folders the person trusted, or opened without trusting, every window alike.</summary>
    public StateDocument<TrustState> Trust { get; }

    /// <summary>What New Project made for Git with the last project, which it offers next.</summary>
    public StateDocument<RepositoryChoices> NewProject { get; }

    /// <summary>How each folder's .fxml files were last shown, code alone or with their preview.</summary>
    public StateDocument<DesignerViewState> FxmlViews { get; }

    /// <summary>How each folder's IntelliJ GUI forms were last shown: in the designer (at first), as code, or both.</summary>
    public StateDocument<DesignerViewState> FormViews { get; }

    /// <summary>The agents the offer to connect them has named, and whether the person answered Don't Ask Again.</summary>
    public StateDocument<Agents.AgentOffersState> AgentOffers { get; }

    /// <summary>What a Markdown file, an SVG and an HTML file show: the editor, the preview, or both, every folder alike.</summary>
    public StateDocument<PreviewsState> Previews { get; }

    /// <summary>What the update check keeps: the version whose release notes What's New showed last.</summary>
    public StateDocument<UpdatesState> Updates { get; }

    /// <summary>Where each database connection's login belongs, every folder's together, as the system's store keeps their secrets.</summary>
    public StateDocument<Database.LoginServersState> DatabaseLogins { get; }

    public static StateStore Open(string root)
    {
        UiThread.Check();
        string key = Path.GetFullPath(root);
        if (!Shared.TryGetValue(key, out StateStore? store))
        {
            store = new StateStore(root, key);
            Shared[key] = store;
        }
        store.users++;
        return store;
    }

    public void Release()
    {
        UiThread.Check();
        if (--users > 0)
        {
            return;
        }
        Flush();
        Settings.Dispose();
        if (Shared.TryGetValue(key, out StateStore? open) && open == this)
        {
            Shared.Remove(key);
        }
    }

    public ProjectState Hold(string folder)
    {
        UiThread.Check();
        ProjectState documents = projects.TryGetValue(folder, out (ProjectState Documents, int Holds) held) ? held.Documents : new ProjectState(Root, folder);
        projects[folder] = (documents, held.Holds + 1);
        return documents;
    }

    public void LetGo(string folder)
    {
        UiThread.Check();
        if (!projects.TryGetValue(folder, out (ProjectState Documents, int Holds) held))
        {
            return;
        }
        if (held.Holds > 1)
        {
            projects[folder] = (held.Documents, held.Holds - 1);
            return;
        }
        projects.Remove(folder);
        held.Documents.Flush();
    }

    public IReadOnlyCollection<string> Folders => projects.Keys;

    public void Flush()
    {
        Settings.Flush();
        Layout.Flush();
        Placement.Flush();
        Recent.Flush();
        Trust.Flush();
        NewProject.Flush();
        FxmlViews.Flush();
        FormViews.Flush();
        AgentOffers.Flush();
        Previews.Flush();
        Updates.Flush();
        DatabaseLogins.Flush();
        foreach ((ProjectState documents, _) in projects.Values)
        {
            documents.Flush();
        }
    }

    public static void LandWaiting() => StateFile.LandWaiting();

    /// <summary>A document written before versions were: nothing to move yet.</summary>
    public static void Unversioned(JsonObject document)
    {
    }
}

/// <summary>A project's own documents, in a folder of the state named for the project's folder.</summary>
public sealed class ProjectState
{
    internal ProjectState(string root, string folder)
    {
        Folder = FolderOf(root, folder);
        Database = new StateDocument<Database.DatabaseState>(Path.Combine(Folder, DatabaseFile));
    }

    /// <summary>The file <see cref="Database"/> is kept in.</summary>
    public const string DatabaseFile = "database.json";

    public string Folder { get; }

    /// <summary>The database connections made by hand, without their secrets, and each console's connection and history.</summary>
    public StateDocument<Database.DatabaseState> Database { get; }

    public static string FolderOf(string root, string folder)
    {
        string hash = FileNames.Hash(folder, 12);
        return Path.Combine(root, "workspaces", $"{Path.GetFileName(folder)}-{hash}");
    }

    public Task ReadAsync() => Task.CompletedTask;

    public void Flush() => Database.Flush();
}
