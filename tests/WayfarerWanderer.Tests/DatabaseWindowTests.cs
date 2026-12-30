using System.Xml.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.Data.Sqlite;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Passenger.Core;
using Passenger.Editor;
using Passenger.Text;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Mcp;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Database;
using WayfarerWanderer.App.Shell.State;
using WayfarerWanderer.App.Shell.Tables;
using WayfarerWanderer.App.Shell.Workspace;

namespace WayfarerWanderer.Tests;

/// <summary>DB Deck over a Spring project's SQLite database: its connection found in the project's settings and opened only
/// once the folder is trusted, its explorer, a table's rows changed and submitted, a query console run, completed and
/// marked, a transaction asked about, a schema drawn, and an agent held to reading a connection the person opened.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed partial class DatabaseWindowTests : IDisposable
{
    private readonly string root = PathNames.Canonical(TestFolders.Create("wayfarer-db-"));

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public DatabaseWindowTests()
    {
        string settings = Path.Combine(root, "src", "main", "resources");
        Directory.CreateDirectory(settings);
        File.WriteAllText(Path.Combine(settings, "application.yml"), "spring:\n  datasource:\n    url: jdbc:sqlite:shop.db\n");
        Sql("""
            CREATE TABLE customers (id INTEGER PRIMARY KEY, name TEXT NOT NULL, city TEXT);
            CREATE TABLE orders (id INTEGER PRIMARY KEY, customer INTEGER NOT NULL REFERENCES customers(id), total REAL);
            CREATE VIEW big_orders AS SELECT * FROM orders WHERE total > 100;
            INSERT INTO customers VALUES (1, 'Ada', 'London'), (2, 'Grace', 'New York'), (3, 'Linus', NULL);
            INSERT INTO orders VALUES (1, 1, 20.5), (2, 1, 250), (3, 2, 99);
            """);
    }

    public void Dispose() => SqliteConnection.ClearAllPools();

    [AvaloniaFact]
    public async Task AnUntrustedFoldersConnectionIsListedAndWaitsForItsTrust()
    {
        EditorWindow window = await OpenAsync(trusted: false);
        try
        {
            DatabaseNode connection = await ConnectionAsync(window);
            Assert.Equal(Refusals.Untrusted, connection.Waits);
            await window.DatabaseExplorer.ToggleAsync(connection);
            Assert.False(connection.IsExpanded);
            Assert.False(window.Database.IsConnected(connection.Source));
        }
        finally
        {
            await CloseAsync(window);
        }
    }

    [AvaloniaFact]
    public async Task ATablesRowsAreReadChangedAndSubmitted()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            DatabaseTableTab tab = await TableAsync(window, "customers");
            Assert.Equal(["id", "name", "city"], tab.Rows!.Columns);
            Assert.Equal(3, tab.Rows.RowCount);
            Assert.False(tab.Document.HoldsText);
            CellGrid grid = window.GetVisualDescendants().OfType<CellGrid>().Single(g => g.IsEffectivelyVisible);

            // A cell written waits in the tab until it is submitted.
            grid.Choose((2, 2), (2, 2));
            Assert.True(grid.BeginWriting());
            grid.Writing!.Text = "Helsinki";
            grid.Focus();
            await Wait.UntilAsync(() => !tab.Edits.IsEmpty, "the change to wait");
            Assert.True(tab.Document.HasPending);
            // An agent may not leave the folder over it.
            Assert.Contains("customers", window.UnsavedForAgent("elsewhere"), StringComparison.Ordinal);
            Assert.Null(Scalar("SELECT city FROM customers WHERE id = 3"));
            Assert.True(window.RunFromMenu(AppActions.DatabaseSubmit));
            await Wait.UntilAsync(() => tab.Edits.IsEmpty && !tab.Reading, "the change to be written", () => tab.Said);
            Assert.Equal("Helsinki", Scalar("SELECT city FROM customers WHERE id = 3"));

            // A read-only connection's table refuses it, saying why.
            window.Database.SetMark(window.Database.Find(tab.Connection)!, DatabaseMark.ReadOnly);
            Assert.Equal(Refusals.ReadOnlyConnection("datasource"), tab.WhyNotEdited);
        }
        finally
        {
            await CloseAsync(window);
        }
    }

    [AvaloniaFact]
    public async Task AConsoleRunsItsStatementsAndIsCompletedAndMarkedFromItsConnection()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            DatabaseNode connection = await OpenedAsync(window);
            SqlConsole console = await ConsoleAsync(window, connection);
            Type(window, "select name from customers where city is not null order by id;");
            Assert.True(window.RunFromMenu(AppActions.DatabaseRun));
            await Wait.UntilAsync(() => console.Results.Count == 1 && !console.Running, "the statement's result", () => console.Said);
            DatabaseRows rows = Assert.Single(console.Results[0].Sets);
            Assert.Equal(["Ada", "Grace"], Enumerable.Range(0, rows.RowCount).Select(r => rows.Cell(r, 0)));

            // The names the connection's schema holds, and a column it does not.
            SqlAssist assist = new(App.Shell.Languages.Language.Sql, _ => (DatabaseKind.Sqlite, window.Database.CatalogOf(window.Database.Find(connection.Source.Id)!)));
            const string asked = "select c. from customers c";
            IReadOnlyList<App.Shell.Vcs.AssistItem> items = await assist.ItemsAsync(console.Path, asked, 9, Cancel);
            Assert.Equal(["id", "name", "city"], items.Select(i => i.Label));
            IReadOnlyList<Marker> marks = await assist.MarksAsync(console.Path, TextSnapshot.From("select nickname from customers"), Cancel);
            Assert.Contains("nickname", Assert.Single(marks).Message, StringComparison.Ordinal);

            // A failure is the database's own words, and ends the run.
            Type(window, "select * from nowhere;");
            Assert.True(window.RunFromMenu(AppActions.DatabaseRun));
            await Wait.UntilAsync(() => console.Results is [{ Error: not null }] && !console.Running, "the refusal", () => console.Said);
            Assert.Contains("nowhere", console.Results[0].Error, StringComparison.Ordinal);
        }
        finally
        {
            await CloseAsync(window);
        }
    }

    [AvaloniaFact]
    public async Task TheKeymapsKeysRunAStatementAndChangeATable()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            DatabaseTableTab tab = await TableAsync(window, "customers");
            CellGrid grid = window.GetVisualDescendants().OfType<CellGrid>().Single(g => g.IsEffectivelyVisible);
            grid.Choose((0, 0), (0, 0));
            Assert.True(grid.Focus());
            Press(window, AppActions.DatabaseDeleteRows);
            Assert.Single(tab.Edits.Deleted);
            Press(window, Passenger.Editor.EditorActions.Undo);
            Assert.True(tab.Edits.IsEmpty);
            Press(window, Passenger.Editor.EditorActions.Redo);
            Assert.Single(tab.Edits.Deleted);
            tab.Discard();

            SqlConsole console = await ConsoleAsync(window, window.DatabaseExplorer.Rows.First(r => r.Kind == DatabaseNodeKind.Connection));
            Type(window, "select 42;");
            Assert.True(window.Editor.Focus());
            Press(window, AppActions.DatabaseRun);
            await Wait.UntilAsync(() => console.Results.Count == 1 && !console.Running, "the statement run by its keys", () => console.Said);
            Assert.Equal("select 42;", window.Editor.Document.Snapshot.ToString());
        }
        finally
        {
            await CloseAsync(window);
        }
    }

    /// <summary>A page is gone to once its whole number is typed, never at its first digit.</summary>
    [AvaloniaFact]
    public async Task APagesWholeNumberIsTypedBeforeItIsRead()
    {
        Sql("WITH RECURSIVE n(i) AS (SELECT 4 UNION ALL SELECT i + 1 FROM n WHERE i < 1250) INSERT INTO orders SELECT i, 1, i FROM n;");
        EditorWindow window = await OpenAsync();
        try
        {
            DatabaseTableTab tab = await TableAsync(window, "orders");
            NumericUpDown page = window.GetVisualDescendants().OfType<NumericUpDown>().Single(b => b.Name == "DatabasePageNumber" && b.IsEffectivelyVisible);
            TextBox typed = page.GetVisualDescendants().OfType<TextBox>().Single();
            Assert.True(typed.Focus());
            typed.SelectAll();
            foreach (string digit in (string[])["1", "2"])
            {
                Avalonia.Headless.HeadlessWindowExtensions.KeyTextInput(window, digit);
                Dispatcher.UIThread.RunJobs();
                Assert.False(tab.Reading);
                Assert.Equal(0, tab.Rows!.Offset);
            }
            Avalonia.Headless.HeadlessWindowExtensions.KeyPress(window, Avalonia.Input.Key.Enter, Avalonia.Input.RawInputModifiers.None, Avalonia.Input.PhysicalKey.Enter, null);
            await Wait.UntilAsync(() => !tab.Reading && tab.Rows!.Offset == 1100, "the twelfth page", () => $"{tab.Said} at {tab.Rows!.Offset}");
            Assert.Equal(12, page.Value);

            // A number left untaken gives way to the page shown.
            Assert.True(typed.Focus());
            typed.SelectAll();
            Avalonia.Headless.HeadlessWindowExtensions.KeyTextInput(window, "3");
            window.GetVisualDescendants().OfType<CellGrid>().Single(g => g.IsEffectivelyVisible).Focus();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal((12, 1100), (page.Value, tab.Rows!.Offset));
        }
        finally
        {
            await CloseAsync(window);
        }
    }

    /// <summary>The line that says changes wait comes under the grid, so the rows stay where the pointer has them.</summary>
    [AvaloniaFact]
    public async Task AChangeWaitingMovesNoRow()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            DatabaseTableTab tab = await TableAsync(window, "customers");
            CellGrid grid = window.GetVisualDescendants().OfType<CellGrid>().Single(g => g.IsEffectivelyVisible);
            Avalonia.Point? before = Avalonia.VisualExtensions.TranslatePoint(grid, default, window);
            grid.Choose((0, 0), (0, 0));
            tab.DeleteRows();
            window.UpdateLayout();
            Assert.True(window.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "DatabaseTabSummary").IsEffectivelyVisible);
            Assert.Equal(before, Avalonia.VisualExtensions.TranslatePoint(grid, default, window));
            tab.Discard();
        }
        finally
        {
            await CloseAsync(window);
        }
    }

    /// <summary>Whatever a run fails with ends it: a console left running took no Stop, no Commit and no Roll Back, and held
    /// its window open.</summary>
    [AvaloniaFact]
    public async Task ARunThatFailsAsNoneForesawStillEnds()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            SqlConsole console = new(Path.Combine(root, "failing.sql"));
            DatabaseController controller = new(window.Actions.Registry.Work, _ => { }, _ => { })
            {
                ByAgent = () => console.Running ? throw new NotSupportedException("a value no driver reads") : false,
            };
            DatabaseSource source = new("shop", DatabaseKind.Sqlite, root) { ConnectionString = $"Data Source={Path.Combine(root, "shop.db")};Pooling=False" };
            controller.Add(source);
            DatabaseSource added = controller.Find(source.Id)!;
            console = controller.Bind(console.Path, added)!;
            await controller.RunAsync(console, added, ["select 1"]);
            Assert.False(console.Running);
            Assert.Contains("a value no driver reads", console.Said, StringComparison.Ordinal);
            controller.Stop();
        }
        finally
        {
            await CloseAsync(window);
        }
    }

    /// <summary>Connections of one name are told apart where a console chooses among them.</summary>
    [AvaloniaFact]
    public async Task AConsolesConnectionsOfOneNameAreToldApart()
    {
        string other = Path.Combine(root, "stock", "src", "main", "resources");
        Directory.CreateDirectory(other);
        File.WriteAllText(Path.Combine(other, "application.yml"), "spring:\n  datasource:\n    url: jdbc:mysql://127.0.0.1:1/stock\n");
        EditorWindow window = await OpenAsync();
        try
        {
            window.ToolDock.Show(ToolWindowIds.Database);
            await Wait.UntilAsync(() => window.Database is { Discovered: true, Busy: false } && window.DatabaseExplorer.Rows.Count > 1, "both connections", () => window.Database.Said);
            await ConsoleAsync(window, window.DatabaseExplorer.Rows.Single(r => r.Source.Kind == DatabaseKind.MySql));
            window.UpdateLayout();
            ComboBox chosen = window.GetVisualDescendants().OfType<ComboBox>().Single(b => b.Name == "ConsoleConnection" && b.IsEffectivelyVisible);
            string shown = Assert.Single(chosen.GetVisualDescendants().OfType<TextBlock>(), t => t.IsEffectivelyVisible && t.Text?.StartsWith("datasource", StringComparison.Ordinal) == true).Text!;
            Assert.Contains("stock/src/main/resources/application.yml", shown, StringComparison.Ordinal);
            Assert.EndsWith(DatabaseKind.MySql.Engine.Title, shown, StringComparison.Ordinal);
        }
        finally
        {
            await CloseAsync(window);
        }
    }

    [AvaloniaFact]
    public async Task ReformatCodeLaysOutAConsole()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            await ConsoleAsync(window, await OpenedAsync(window));
            Type(window, "select name from customers where id=1;");
            await window.ReformatAsync();
            string laid = window.Editor.Document.Snapshot.ToString();
            Assert.Contains("SELECT", laid, StringComparison.Ordinal);
            Assert.Contains("\nFROM customers", laid, StringComparison.Ordinal);
            window.Editor.Document.Undo();
            Assert.Equal("select name from customers where id=1;", window.Editor.Document.Snapshot.ToString());
        }
        finally
        {
            await CloseAsync(window);
        }
    }

    [AvaloniaFact]
    public async Task ADatabaseFileOpenedFromTheProjectShowsItsTables()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            await window.ShowDatabaseFileAsync(Path.Combine(root, "shop.db"));
            Assert.True(window.ToolDock[ToolWindowIds.Database].IsShown);
            Assert.Contains(window.DatabaseExplorer.Rows, r => r.Table?.Name == "customers");
        }
        finally
        {
            await CloseAsync(window);
        }
    }

    [AvaloniaFact]
    public async Task AManualTransactionIsRolledBackOrCommittedAsAsked()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            SqlConsole console = await ConsoleAsync(window, await OpenedAsync(window));
            Assert.Null(window.Database.SetManual(console, true));
            foreach ((string action, long left) in new[] { (AppActions.DatabaseRollback, 3L), (AppActions.DatabaseCommit, 2L) })
            {
                Type(window, "delete from orders where id = 3;");
                Assert.True(window.RunFromMenu(AppActions.DatabaseRun));
                await Wait.UntilAsync(() => console.InTransaction && !console.Running, "the transaction to open", () => console.Said);
                Assert.True(window.RunFromMenu(action));
                await Wait.UntilAsync(() => !console.InTransaction && !console.Running, "the transaction to end", () => console.Said);
                Assert.Equal(left, Scalar("SELECT count(*) FROM orders"));
            }
        }
        finally
        {
            await CloseAsync(window);
        }
    }

    [AvaloniaFact]
    public async Task RefreshListsATableMadeSinceAndLeavesTheTreeOpen()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            await TableAsync(window, "customers");
            Sql("CREATE TABLE added (id INTEGER PRIMARY KEY); DROP TABLE orders;");
            Assert.DoesNotContain(window.DatabaseExplorer.Rows, r => r.Table?.Name == "added");
            Assert.True(window.RunFromMenu(AppActions.DatabaseRefresh));
            await Wait.UntilAsync(() => window.DatabaseExplorer.Rows.Any(r => r.Table?.Name == "added"), "the table made since", () => window.Database.Said);
            await Wait.UntilAsync(() => window.DatabaseExplorer.Chosen?.Table?.Name == "customers", "the chosen row, chosen again", () => window.DatabaseExplorer.Chosen?.Title ?? "none");
            Assert.DoesNotContain(window.DatabaseExplorer.Rows, r => r.Table?.Name == "orders");
        }
        finally
        {
            await CloseAsync(window);
        }
    }

    [AvaloniaFact]
    public async Task ATunnelsFailureIsReadWholeInTheDialog()
    {
        int port;
        using (System.Net.Sockets.TcpListener closed = new(System.Net.IPAddress.Loopback, 0))
        {
            closed.Start();
            port = ((System.Net.IPEndPoint)closed.LocalEndpoint).Port;
        }
        DatabaseConnectionDialog dialog = new(root, new DatabaseSource("far", DatabaseKind.Postgres, "")
        {
            ConnectionString = "Host=db.internal;Username=shop;Database=shop",
            Tunnel = new SshTunnel("127.0.0.1", port, "tunnel"),
        });
        dialog.Show();
        try
        {
            Button test = dialog.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "DatabaseConnectionTest");
            test.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            TextBlock error = dialog.GetLogicalDescendants().OfType<TextBlock>().Single(t => t.Name == "DatabaseConnectionError");
            await Wait.UntilAsync(() => error.IsVisible, "why the tunnel can't be opened");
            Dispatcher.UIThread.RunJobs();
            Assert.Contains("127.0.0.1", error.Text, StringComparison.Ordinal);
            // The page's whole width, not what the buttons leave of the footer.
            Assert.True(((Control)error.Parent!).Bounds.Width - error.Bounds.Width < 1, $"{error.Bounds.Width} of {((Control)error.Parent!).Bounds.Width}");
            Assert.True(error.Bounds.Width > 2 * test.Bounds.Width, $"{error.Bounds.Width} by a button of {test.Bounds.Width}");
            Assert.True(error.TranslatePoint(new Avalonia.Point(0, error.Bounds.Height), dialog)!.Value.Y <= test.TranslatePoint(default, dialog)!.Value.Y, "over the buttons");
        }
        finally
        {
            dialog.Close();
        }
    }

    [Fact]
    public void AStateFolderIsNamedOneWay()
    {
        string folder = Path.Combine(root, "state");
        Assert.Equal(folder, StateStore.Whole(folder));
        Assert.Equal(folder, StateStore.Whole(folder.Replace(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)));
        Assert.Equal(folder, StateStore.Whole(Path.Combine(root, "other", "..", "state")));
    }

    [AvaloniaFact]
    public async Task ASchemasDiagramDrawsItsTablesAndKeys()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            window.DatabaseExplorer.Choose(await OpenedAsync(window));
            Assert.True(window.RunFromMenu(AppActions.DatabaseDiagram));
            await Wait.UntilAsync(() => Shown(window)?.DatabaseTab is SchemaDiagramTab, "the diagram");
            SchemaDiagramTab diagram = (SchemaDiagramTab)Shown(window)!.DatabaseTab!;
            Assert.Equal(["customers", "orders"], diagram.Schema.Tables.Select(t => t.Name).Order(StringComparer.Ordinal));
            Assert.Contains("erDiagram", DiagramLayout.MermaidOf(diagram.Schema), StringComparison.Ordinal);
        }
        finally
        {
            await CloseAsync(window);
        }
    }

    [AvaloniaFact]
    public async Task AnAgentReadsADatabaseAndChangesNothing()
    {
        EditorWindow window = await OpenAsync();
        window.AgentsUnattended = true;
        try
        {
            await using McpClient agent = await McpWindowTests.ConnectAsync(window);
            string listed = McpWindowTests.Text(await agent.CallToolAsync(McpTools.Database, new Dictionary<string, object?>(), cancellationToken: Cancel));
            Assert.Contains("datasource", listed, StringComparison.Ordinal);
            string rows = McpWindowTests.Text(await agent.CallToolAsync(McpTools.Database,
                new Dictionary<string, object?> { ["connection"] = "datasource", ["sql"] = "select name from customers order by id" }, cancellationToken: Cancel));
            Assert.Contains("Grace", rows, StringComparison.Ordinal);
            foreach (string write in (string[])["delete from orders", "select 1; drop table orders", "begin"])
            {
                await McpWindowTests.Refused(agent, McpTools.Database, new() { ["connection"] = "datasource", ["sql"] = write });
            }
            Assert.Equal(3L, Scalar("SELECT count(*) FROM orders"));
        }
        finally
        {
            await CloseAsync(window);
        }
    }

    [AvaloniaFact]
    public async Task AnAgentOpensAServerTheFoldersFilesNameOnlyOnceThePersonHas()
    {
        File.WriteAllText(Path.Combine(root, "src", "main", "resources", "application-far.properties"),
            "spring.datasource.url=jdbc:postgresql://127.0.0.1:1/shop\nspring.datasource.username=app\nspring.datasource.password=a-made-up-secret\n");
        EditorWindow window = await OpenAsync();
        window.AgentsUnattended = true;
        try
        {
            await window.DatabasesFoundAsync();
            DatabaseSource far = window.Database.Sources.Single(s => s.Kind == DatabaseKind.Postgres);
            string name = far.Named;
            await using McpClient agent = await McpWindowTests.ConnectAsync(window);
            string listed = McpWindowTests.Text(await agent.CallToolAsync(McpTools.Database, new Dictionary<string, object?>(), cancellationToken: Cancel));
            Assert.DoesNotContain("a-made-up-secret", listed, StringComparison.Ordinal);
            CallToolResult refused = await McpWindowTests.Refused(agent, McpTools.Database, new() { ["connection"] = name });
            Assert.Equal(Refusals.AgentConnectsFound(far.Named), McpWindowTests.Text(refused));
        }
        finally
        {
            await CloseAsync(window);
        }
    }

    /// <summary>A command of the person's ssh configuration runs in their home, its program theirs: never one of that name in
    /// the folder the IDE was started in.</summary>
    [Fact]
    public void AnSshCommandsProgramIsNeverTheWorkingFolders()
    {
        System.Diagnostics.ProcessStartInfo start = SshFiles.Shell("wayfarer-test-no-such-program -W host:22");
        Assert.True(Path.IsPathFullyQualified(start.FileName), start.FileName);
        Assert.Equal(SshFiles.Home, start.WorkingDirectory);
    }

    [Fact]
    public void AKeptConnectionHoldsNoSecret()
    {
        (string kept, string secret) = KeptConnection.Split(DatabaseKind.Postgres, "Host=db;Database=shop;Username=app;Password=a-made-up-secret");
        Assert.DoesNotContain("a-made-up-secret", kept, StringComparison.Ordinal);
        Assert.Contains("a-made-up-secret", KeptConnection.Joined(DatabaseKind.Postgres, kept, secret), StringComparison.Ordinal);
    }

    [Fact]
    public void EveryDatabaseKindIsOneEngineInItsPlace()
    {
        DatabaseKind[] kinds = Enum.GetValues<DatabaseKind>();
        Assert.Equal(kinds.Length, DatabaseEngines.All.Count);
        Assert.All(kinds, kind => Assert.Equal(kind, kind.Engine.Kind));
    }

    /// <summary>An agent's read leans on what each driver does with a text of two statements, proven in one version: a move of
    /// its pin proves it again first.</summary>
    [AvaloniaFact]
    public async Task DbDeckPicture()
    {
        if (Environment.GetEnvironmentVariable("WAYFARER_RELEASE_PICTURES") is null)
        {
            return;
        }
        EditorWindow window = await OpenAsync();
        try
        {
            window.Width = 1360;
            window.Height = 800;
            window.OpenSource(Path.Combine(root, "src", "main", "resources", "application.yml"));
            if (ReleasePictures.Recording)
            {
                window.Editor.Focus();
                await ReleasePictures.CaptureAsync("db-deck-0", window, window.Editor);
                await ReleasePictures.ChooseAsync("db-deck", window, AppActions.ShowDatabase, "DB Deck");
            }
            DatabaseTableTab tab = await TableAsync(window, "customers");
            Assert.Equal(3, tab.Rows!.RowCount);
            CellGrid grid = window.GetVisualDescendants().OfType<CellGrid>().Single(g => g.IsEffectivelyVisible);
            DockPanel page = grid.FindAncestorOfType<DockPanel>()!;
            await ReleasePictures.CaptureAsync("db-deck", window, page);
        }
        finally
        {
            await CloseAsync(window);
        }
    }

    [Fact]
    public void EveryDriverAnAgentsReadLeansOnIsPinnedWhereItWasProven()
    {
        Dictionary<string, string?> pinned = XDocument.Load(Path.Combine(Repo.Root, "vendor", "passenger", "Directory.Packages.props")).Descendants("PackageVersion")
            .Where(p => p.Attribute("Include") is not null).ToDictionary(p => (string)p.Attribute("Include")!, p => (string?)p.Attribute("Version"));
        Assert.All(HeldReads.Drivers, driver => Assert.Equal(driver.Value, pinned.GetValueOrDefault(driver.Key)));
    }

    private static OpenDocument? Shown(EditorWindow window) => window.EditorTabs.Active;

    private async Task<EditorWindow> OpenAsync(bool trusted = true, string? stateRoot = null)
    {
        if (trusted)
        {
            WorkspaceTrust.Trust(root);
        }
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.KeptStateRoot = stateRoot ?? window.KeptStateRoot;
        window.Width = 1200;
        window.Height = 800;
        window.Show();
        await window.OpenWorkspaceAsync(root, Cancel);
        return window;
    }

    private static async Task CloseAsync(EditorWindow window)
    {
        window.Close();
        await Wait.UntilAsync(() => !window.IsVisible, "the window to close");
    }

    /// <summary>DB Deck shown, and its one connection's row once the folder's are found.</summary>
    private static async Task<DatabaseNode> ConnectionAsync(EditorWindow window)
    {
        window.ToolDock.Show(ToolWindowIds.Database);
        await Wait.UntilAsync(() => window.Database is { Discovered: true, Busy: false } && window.DatabaseExplorer.Rows.Count > 0, "the folder's connections", () => window.Database.Said);
        return window.DatabaseExplorer.Rows.Single(r => r.Source.Found?.Contains("application.yml", StringComparison.Ordinal) == true);
    }

    private static async Task<DatabaseNode> OpenedAsync(EditorWindow window)
    {
        DatabaseNode connection = await ConnectionAsync(window);
        await window.DatabaseExplorer.ToggleAsync(connection);
        Assert.True(connection.IsExpanded, window.Database.Said);
        return connection;
    }

    private static async Task<DatabaseTableTab> TableAsync(EditorWindow window, string name)
    {
        await OpenedAsync(window);
        DatabaseNode tables = window.DatabaseExplorer.Rows.Single(r => r.Kind == DatabaseNodeKind.Group && r.Said == "Tables");
        if (!tables.IsExpanded)
        {
            await window.DatabaseExplorer.ToggleAsync(tables);
        }
        window.DatabaseExplorer.Choose(window.DatabaseExplorer.Rows.Single(r => r.Table?.Name == name));
        Assert.True(window.RunFromMenu(AppActions.DatabaseOpenTable));
        await Wait.UntilAsync(() => Shown(window)?.DatabaseTable is { Rows: not null, Reading: false }, "the table's rows", () => window.StatusText ?? string.Empty);
        window.UpdateLayout();
        return Shown(window)!.DatabaseTable!;
    }

    private static async Task<SqlConsole> ConsoleAsync(EditorWindow window, DatabaseNode connection)
    {
        window.DatabaseExplorer.Choose(connection);
        Assert.True(window.RunFromMenu(AppActions.DatabaseConsole));
        await Wait.UntilAsync(() => Shown(window) is { HoldsText: true } file && window.Database.ConsoleOf(file.Path) is not null, "the console", () => window.StatusText ?? string.Empty);
        return window.Database.ConsoleOf(Shown(window)!.Path)!;
    }

    /// <summary>The keys the keymap gives an action where it runs, pressed.</summary>
    private static void Press(EditorWindow window, string action)
    {
        Keystroke pressed = AppActions.Keymap().ShortcutsFor(AppActions.KeysIn(action)).First(s => s.Second is null).First;
        Avalonia.Headless.HeadlessWindowExtensions.KeyPress(window, pressed.Key, Raw(pressed.Modifiers), Avalonia.Input.PhysicalKey.None, null);
        Dispatcher.UIThread.RunJobs();
    }

    private static Avalonia.Input.RawInputModifiers Raw(Avalonia.Input.KeyModifiers modifiers) =>
        (modifiers.HasFlag(Avalonia.Input.KeyModifiers.Control) ? Avalonia.Input.RawInputModifiers.Control : 0)
        | (modifiers.HasFlag(Avalonia.Input.KeyModifiers.Shift) ? Avalonia.Input.RawInputModifiers.Shift : 0)
        | (modifiers.HasFlag(Avalonia.Input.KeyModifiers.Alt) ? Avalonia.Input.RawInputModifiers.Alt : 0)
        | (modifiers.HasFlag(Avalonia.Input.KeyModifiers.Meta) ? Avalonia.Input.RawInputModifiers.Meta : 0);

    private static void Type(EditorWindow window, string sql)
    {
        window.Editor.Document.SetText(sql, SelectionSet.Single(3));
        Dispatcher.UIThread.RunJobs();
        window.Editor.GoTo(new TextPosition(0, 3));
    }

    private void Sql(string script)
    {
        using SqliteConnection connection = new($"Data Source={Path.Combine(root, "shop.db")};Pooling=False");
        connection.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = script;
        command.ExecuteNonQuery();
    }

    private object? Scalar(string sql)
    {
        using SqliteConnection connection = new($"Data Source={Path.Combine(root, "shop.db")};Pooling=False");
        connection.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar() is var value and not DBNull ? value : null;
    }
}
