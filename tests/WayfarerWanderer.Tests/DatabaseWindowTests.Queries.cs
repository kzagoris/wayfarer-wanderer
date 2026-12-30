using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.Data.Sqlite;
using Passenger.Core;
using Passenger.Editor;
using Passenger.Text;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Database;
using WayfarerWanderer.App.Shell.Editors;
using WayfarerWanderer.App.Shell.State;
using WayfarerWanderer.App.Shell.Tables;
using WayfarerWanderer.App.Shell.Workspace;

namespace WayfarerWanderer.Tests;

/// <summary>A console's own database, a table filtered by SQL, definitions opened from SQL and a result's rows narrowed.</summary>
public sealed partial class DatabaseWindowTests
{
    private static T Named<T>(EditorWindow window, string name) where T : Control =>
        window.GetVisualDescendants().OfType<T>().First(c => c.Name == name && c.IsEffectivelyVisible);

    /// <summary>The databases of the stand-in server, each with a table of its own.</summary>
    private static StandInAnswer? Shops(string database, string sql) =>
        sql.Contains("pg_database", StringComparison.Ordinal) ? new(["datname"], [["postgres"], ["shop"], ["stock"]])
        : sql.Contains("pg_attribute", StringComparison.Ordinal) ? new(["nspname", "relname", "attname", "type"],
            database == "stock" ? [["public", "bolts", "size", "text"]] : [["public", "orders", "total", "text"]])
        : sql.Contains("current_schema", StringComparison.Ordinal) ? new(["current_schema"], [["public"]])
        : sql.Contains("place", StringComparison.Ordinal) ? new(["place"], [[database]])
        : null;

    private static async Task RanAsync(EditorWindow window, SqlConsole console, string sql)
    {
        IReadOnlyList<SqlResult> before = console.Results;
        Type(window, sql);
        Assert.True(window.RunFromMenu(AppActions.DatabaseRun), window.StatusText);
        await Wait.UntilAsync(() => !console.Running && !ReferenceEquals(before, console.Results) && console.Results.Count > 0, "the statement's result", () => console.Said);
    }

    [AvaloniaFact]
    public async Task AConsoleRunsInTheDatabaseItChoseAndWhatItLeavesSaysWhich()
    {
        TaskCompletionSource slow = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource? listing = null;
        using PostgresStandIn server = new(async (database, sql) =>
        {
            if (listing is { } held && sql.Contains("relkind", StringComparison.Ordinal) && !sql.Contains("pg_attribute", StringComparison.Ordinal))
            {
                await held.Task;
            }
            if (sql.Contains("slow", StringComparison.Ordinal))
            {
                await slow.Task;
            }
            return Shops(database, sql);
        });
        string stateRoot = PathNames.Canonical(TestFolders.Create("wayfarer-db-state-"));
        string path;
        StateStore kept = StateStore.Open(stateRoot);
        EditorWindow window = await OpenAsync(stateRoot: stateRoot);
        try
        {
            window.Database.Keep(kept.Hold(root).Database, kept.DatabaseLogins);
            DatabaseNode sqlite = await ConnectionAsync(window);
            DatabaseSource added = new("Shops", DatabaseKind.Postgres, root) { ConnectionString = server.ConnectionString("shop") };
            window.Database.Add(added);
            DatabaseSource source = window.Database.Find(added.Id)!;
            DatabaseNode node = window.DatabaseExplorer.Rows.Single(r => r.Source.Id == added.Id);
            await window.DatabaseExplorer.ToggleAsync(node);
            Assert.True(node.IsExpanded, window.Database.Said);
            SqlConsole console = await ConsoleAsync(window, node);
            path = console.Path;
            await RanAsync(window, console, "select place;");
            Assert.Equal("shop", console.Results[0].Sets[0].Cell(0, 0));
            Assert.Null(console.Results[0].Within);

            // The drop-down reads the server's databases as it is opened, the connection's own first.
            ComboBox databases = Named<ComboBox>(window, "ConsoleDatabase");
            Assert.Equal(["shop (default)"], databases.Items.Select(i => i!.ToString()));
            databases.IsDropDownOpen = true;
            await Wait.UntilAsync(() => databases.ItemCount == 3, "the server's databases", () => window.Database.Said);
            databases.IsDropDownOpen = false;
            Assert.Equal(["shop (default)", "postgres", "stock"], databases.Items.Select(i => i!.ToString()));
            databases.SelectedIndex = 2;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("stock", console.Database);

            // Its runs and its completion follow; the other database's names stay the other's.
            await RanAsync(window, console, "select place;");
            Assert.Equal("stock", console.Results[0].Sets[0].Cell(0, 0));
            Assert.Equal("stock", console.Results[0].Within);
            Assert.Contains("stock", console.Said, StringComparison.Ordinal);
            Assert.Equal("bolts", Assert.Single((await window.Database.CatalogOf(console, source))!.Tables).Name);
            Assert.Equal("orders", Assert.Single((await window.Database.CatalogOf(source))!.Tables).Name);
            Assert.Equal(["stock", null], window.Database.HistoryOf(source).Select(r => r.Within));

            // A definition asked for is dropped where the text, or the database it was asked in, has changed by the time it is found.
            foreach (Action change in new Action[] { () => window.Editor.Document.SetText("select 1", SelectionSet.Single(1)), () => Assert.Null(window.Database.SetDatabase(console, null)) })
            {
                Type(window, "select * from bolts");
                window.Editor.GoTo(new TextPosition(0, 16));
                TaskCompletionSource found = listing = new(TaskCreationOptions.RunContinuationsAsynchronously);
                int asked = server.Asked.Count;
                Assert.True(window.RunFromMenu(AppActions.GoToDeclaration));
                await Wait.UntilAsync(() => server.Asked.Skip(asked).Any(a => a.Database == "stock" && a.Sql.Contains("relkind", StringComparison.Ordinal)), "the definition to be looked for", () => window.StatusText ?? string.Empty);
                change();
                listing = null;
                found.SetResult();
                await Wait.UntilAsync(() => !window.Database.Busy, "the lookup to end");
                Dispatcher.UIThread.RunJobs();
                Assert.Same(console, window.Database.ConsoleOf(Shown(window)!.Path));
                Assert.NotEqual(Refusals.NoDefinition("bolts"), window.StatusText);
                Assert.Null(window.Database.SetDatabase(console, "stock"));
            }

            // A statement under way ends where it began, and holds the console there.
            Type(window, "select slow_place;");
            Assert.True(window.RunFromMenu(AppActions.DatabaseRun));
            await Wait.UntilAsync(() => server.Asked.Any(a => a.Sql.Contains("slow", StringComparison.Ordinal)), "the slow statement to be asked");
            Assert.Equal(Refusals.SqlRunning, window.Database.SetDatabase(console, null));
            Assert.Equal("stock", console.Database);
            slow.TrySetResult();
            await Wait.UntilAsync(() => !console.Running, "the slow statement", () => console.Said);
            Assert.Equal("stock", console.Results[0].Sets[0].Cell(0, 0));

            // So does a transaction, until it ends.
            Assert.Null(window.Database.SetManual(console, true));
            await RanAsync(window, console, "select place;");
            Assert.True(console.InTransaction, $"{console.Said} | {console.Results[0].Error} | {string.Join("; ", server.Asked.TakeLast(6))}");
            databases.SelectedIndex = 0;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(Refusals.TransactionOpen, window.StatusText);
            Assert.Equal("stock", console.Database);
            Assert.Equal("stock", databases.SelectedItem!.ToString());
            Assert.True(window.RunFromMenu(AppActions.DatabaseRollback));
            await Wait.UntilAsync(() => !console.InTransaction && !console.Running, "the transaction to end", () => console.Said);
            Assert.Null(window.Database.SetDatabase(console, null));
            await RanAsync(window, console, "select place;");
            Assert.Equal("shop", console.Results[0].Sets[0].Cell(0, 0));
            Assert.True(window.RunFromMenu(AppActions.DatabaseRollback));
            await Wait.UntilAsync(() => !console.InTransaction && !console.Running, "the transaction to end", () => console.Said);

            // Another connection's console has no such database; put back, it chooses anew.
            Assert.Null(window.Database.SetDatabase(console, "stock"));
            Assert.NotNull(window.Database.Bind(console.Path, window.Database.Find(sqlite.Source.Id)!));
            Assert.Null(console.Database);
            Dispatcher.UIThread.RunJobs();
            Assert.DoesNotContain(window.GetVisualDescendants().OfType<ComboBox>(), c => c.Name == "ConsoleDatabase" && c.IsEffectivelyVisible);
            Assert.NotNull(window.Database.Bind(console.Path, window.Database.Find(added.Id)!));
            Assert.Null(console.Database);
            Assert.Null(window.Database.SetDatabase(console, "stock"));
        }
        finally
        {
            slow.TrySetResult();
            listing?.TrySetResult();
            await CloseAsync(window);
        }

        // The choice is kept with the folder.
        kept.Release();
        kept = StateStore.Open(stateRoot);
        EditorWindow again = await OpenAsync(stateRoot: stateRoot);
        try
        {
            again.Database.Keep(kept.Hold(root).Database, kept.DatabaseLogins);
            Assert.Equal("stock", again.Database.ConsoleOf(path)?.Database);
        }
        finally
        {
            await CloseAsync(again);
            kept.Release();
        }
    }

    [AvaloniaFact]
    public async Task ATableIsFilteredByASqlConditionPagedAndEdited()
    {
        Sql("WITH RECURSIVE n(i) AS (SELECT 4 UNION ALL SELECT i + 1 FROM n WHERE i < 250) INSERT INTO customers SELECT i, 'c' || i, NULL FROM n");
        EditorWindow window = await OpenAsync();
        try
        {
            DatabaseTableTab tab = await TableAsync(window, "customers");
            ComboBox mode = Named<ComboBox>(window, "DatabaseFilterMode");
            mode.SelectedIndex = 1;
            window.UpdateLayout();
            TextBox condition = Named<TextBox>(window, "DatabaseFilterSql");
            TextBlock error = window.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "DatabaseFilterError");
            CellGrid grid = window.GetVisualDescendants().OfType<CellGrid>().Single(g => g.IsEffectivelyVisible);

            // The table's columns are offered as they are typed, and by completion's keys.
            condition.Focus();
            window.KeyTextInput("na");
            Dispatcher.UIThread.RunJobs();
            window.KeyPress(Avalonia.Input.Key.Tab, Avalonia.Input.RawInputModifiers.None, Avalonia.Input.PhysicalKey.Tab, null);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("name", condition.Text, ignoreCase: true);
            condition.Text = string.Empty;
            Press(window, AppActions.Complete);
            Assert.Equal(["id", "name", "city"], Offered(window).Items.Cast<string>());
            window.KeyPress(Avalonia.Input.Key.Escape, Avalonia.Input.RawInputModifiers.None, Avalonia.Input.PhysicalKey.Escape, null);

            condition.Text = "id > 2 AND (city IS NULL OR id = 5)";
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("1", tab.Rows!.Cell(0, 0));
            await AppliedAsync();
            Assert.Equal("3", tab.Rows!.Cell(0, 0));
            Click(window, "DatabaseNextPage");
            await Wait.UntilAsync(() => tab is { Reading: false, Rows.Offset: 100 }, "the second page", () => tab.Said);
            Assert.Equal("103", tab.Rows!.Cell(0, 0));

            // A row written reaches the row it names, wherever the filter shows it.
            grid.Choose((0, 2), (0, 2));
            Assert.True(grid.BeginWriting());
            grid.Writing!.Text = "Helsinki";
            grid.Focus();
            await Wait.UntilAsync(() => !tab.Edits.IsEmpty, "the change to wait");

            // What ends the statement or names no column is refused beside the filter, the rows and the change left as they were.
            DatabaseRows before = tab.Rows;
            foreach ((string wrong, string why) in new[]
            {
                ("id = 1; DELETE FROM customers", "Enter a single read-only SQL condition"), ("id = 1) OR (1 = 1", "Enter a single read-only SQL condition"),
                ("id = 1 --", "Enter a single read-only SQL condition"), ("missing = 7", "missing"),
            })
            {
                condition.Text = wrong;
                Click(window, "DatabaseApplyFilter");
                await Wait.UntilAsync(() => !tab.Reading && error.Text?.Contains(why, StringComparison.Ordinal) == true, wrong, () => error.Text ?? tab.Said);
                Assert.Same(before, tab.Rows);
                Assert.False(tab.Edits.IsEmpty);
            }
            Assert.Equal(250L, Scalar("SELECT count(*) FROM customers"));
            Assert.True(window.RunFromMenu(AppActions.DatabaseSubmit));
            await Wait.UntilAsync(() => tab.Edits.IsEmpty && !tab.Reading, "the change to be written", () => tab.Said);
            Assert.Equal("103", Scalar("SELECT group_concat(id) FROM customers WHERE city = 'Helsinki'"));

            condition.Text = "city = 'Helsinki'";
            await AppliedAsync();
            Assert.Equal((1, "103"), (tab.Rows!.RowCount, tab.Rows.Cell(0, 0)));

            // A tab closed while its filter is read shows nothing after.
            condition.Text = "id < 3";
            Click(window, "DatabaseApplyFilter");
            DatabaseRows last = tab.Rows;
            Assert.True(window.RunFromMenu(AppActions.CloseTab));
            await Wait.UntilAsync(() => Shown(window)?.DatabaseTable is null && !window.Database.Busy, "the tab to close");
            Assert.Same(last, tab.Rows);

            async Task AppliedAsync()
            {
                DatabaseRows was = tab.Rows!;
                Click(window, "DatabaseApplyFilter");
                await Wait.UntilAsync(() => !tab.Reading && !ReferenceEquals(was, tab.Rows), "the filter's rows", () => $"{tab.Said} {error.Text}");
            }
        }
        finally
        {
            await CloseAsync(window);
        }
    }

    /// <summary>The columns offered under the SQL condition.</summary>
    private static ListBox Offered(EditorWindow window) => window.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.Popup>().Where(p => p.IsOpen)
        .Select(p => (p.Child as Border)?.Child).OfType<ListBox>().Single(l => l.Name == "DatabaseFilterColumns");

    private static void Click(EditorWindow window, string name)
    {
        Named<Button>(window, name).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public async Task GoToDeclarationInSqlShowsADefinitionAndItsAlterScriptOpensAFreshConsole()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            SqlConsole console = await ConsoleAsync(window, await OpenedAsync(window));
            OpenDocument asked = Shown(window)!;
            const string query = "SELECT c.name FROM customers c JOIN main.[big_orders] b ON b.customer = c.id";
            Type(window, query);
            At(query.IndexOf("big_orders", StringComparison.Ordinal) + 1);
            Assert.False(window.Actions.Registry.WhyNot(AppActions.DatabaseScriptAlter, window.Actions.Registry.Context()) is null);
            Press(window, AppActions.GoToDeclaration);
            await ShownAsync("big_orders");
            OpenDocument definition = Shown(window)!;
            Assert.True(window.Editor.IsReadOnly);

            // Its own names are followed in the same database, and Back keeps both places.
            string made = definition.Text.Snapshot.ToString();
            int orders = made.IndexOf("FROM orders", StringComparison.Ordinal) + 6;
            At(orders);
            Press(window, AppActions.GoToDeclaration);
            await ShownAsync("orders");
            Assert.Contains("CREATE TABLE orders", window.Editor.Document.Snapshot.ToString(), StringComparison.Ordinal);
            Assert.True(window.RunFromMenu(AppActions.Back));
            await Wait.UntilAsync(() => Shown(window) == definition, "Back to the view");
            Assert.Equal(orders, window.Editor.Selections.Primary.Caret);

            // Its alter script goes into a fresh console, never run, and the one it came from is left alone.
            Assert.True(window.RunFromMenu(AppActions.DatabaseScriptAlter));
            await Wait.UntilAsync(() => Shown(window) is { } now && window.Database.ConsoleOf(now.Path) is { } fresh && fresh != console && !window.Database.Busy
                && now.Text.Snapshot.ToString().Contains("CREATE VIEW", StringComparison.Ordinal), "the script's console", () => window.StatusText ?? string.Empty);
            SqlConsole script = window.Database.ConsoleOf(Shown(window)!.Path)!;
            Assert.Equal(console.Connection, script.Connection);
            Assert.Empty(script.Results);
            Assert.Equal(query, asked.Text.Snapshot.ToString());
            Assert.Equal(1L, Scalar("SELECT count(*) FROM sqlite_schema WHERE name = 'big_orders'"));

            // What the database lacks, and what names nothing, is said.
            Type(window, "SELECT * FROM missing");
            At(16);
            Press(window, AppActions.GoToDeclaration);
            await Wait.UntilAsync(() => window.StatusText == Refusals.NoDefinition("MISSING") || window.StatusText == Refusals.NoDefinition("missing"), "the refusal", () => window.StatusText ?? string.Empty);
            At(1);
            Press(window, AppActions.GoToDeclaration);
            await Wait.UntilAsync(() => window.StatusText == "No table, view or routine is named at the caret", "the refusal", () => window.StatusText ?? string.Empty);

            void At(int offset) => window.Editor.GoTo(window.Editor.Document.Snapshot.GetPosition(offset));

            Task ShownAsync(string name) => Wait.UntilAsync(() => Shown(window) is { } now && Path.GetFileNameWithoutExtension(now.Path) == name && !window.Database.Busy,
                $"{name}'s definition", () => $"{Shown(window)?.Path}: {window.StatusText}");
        }
        finally
        {
            await CloseAsync(window);
        }
    }

    [AvaloniaFact]
    public async Task AResultIsNarrowedAsTypingPausesAndALateSearchIsDropped()
    {
        Sql("CREATE VIEW wide AS WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n WHERE i < 500) SELECT i, 'value ' || i || '-' AS a, 'other ' || i AS b FROM n");
        EditorWindow window = await OpenAsync();
        try
        {
            SqlConsole console = await ConsoleAsync(window, await OpenedAsync(window));
            await RanAsync(window, console, "SELECT * FROM wide");
            SqlConsoleView view = window.GetVisualDescendants().OfType<SqlConsoleView>().Single(v => v.IsEffectivelyVisible);
            CellGrid grid = Named<CellGrid>(window, "ConsoleResults");
            TextBox filter = Named<TextBox>(window, "ConsoleFilter");
            double[] wide = Widths();
            DatabaseRows whole = console.Results[0].Sets[0];

            filter.Text = "VALUE 77-";
            await Wait.UntilAsync(() => grid.Table?.RowCount == 1, "the one row of value 77");
            Assert.Equal(wide, Widths());
            Assert.Same(whole, grid.Table!.Unsorted.NarrowedFrom);
            using (view.HoldTyping())
            {
                filter.Text = string.Empty;
                Dispatcher.UIThread.RunJobs();
                Assert.Same(whole, grid.Table);
                filter.Text = "value 78-";
                Dispatcher.UIThread.RunJobs();
                Assert.Same(whole, grid.Table);
                filter.Focus();
                window.KeyPress(Avalonia.Input.Key.Enter, Avalonia.Input.RawInputModifiers.None, Avalonia.Input.PhysicalKey.Enter, null);
                await Wait.UntilAsync(() => grid.Table?.RowCount == 1, "the row of value 78, no pause waited for");
            }

            // A search landing late shows nothing over newer words, no words, a new run, or a console closed.
            await LateAsync(() => filter.Text = "value 17-", () => grid.Table?.RowCount == 1);
            await LateAsync(() => filter.Text = string.Empty, () => ReferenceEquals(grid.Table, whole));
            await LateAsync(() => Assert.True(window.RunFromMenu(AppActions.DatabaseRun)), () => !console.Running && !ReferenceEquals(console.Results[0].Sets[0], whole)
                && ReferenceEquals(grid.Table?.Unsorted.NarrowedFrom, console.Results[0].Sets[0]) && grid.Table.RowCount == 111);
            whole = console.Results[0].Sets[0];

            // A split closed lets go of its search and its console, which stays open beside it.
            SqlConsoleView kept = view;
            Assert.True(window.RunFromMenu(AppActions.SplitRight));
            window.UpdateLayout();
            SqlConsoleView split = window.GetVisualDescendants().OfType<SqlConsoleView>().Single(v => v != kept && v.IsEffectivelyVisible);
            TextBox beside = split.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "ConsoleFilter");
            using (split.HoldTyping())
            {
                beside.Text = "value 1";
                Dispatcher.UIThread.RunJobs();
                Assert.True(split.Searches);
                Assert.True(window.RunFromMenu(AppActions.CloseTab));
                await Wait.UntilAsync(() => split.Console is null, "the split to let go of its console");
                Assert.False(split.Searches);
            }
            Assert.Same(console, kept.Console);
            window.UpdateLayout();

            await LateAsync(() => Assert.True(window.RunFromMenu(AppActions.CloseTab)), () => grid.Table is null, () => $"{window.StatusText} {string.Join(",", window.OwnedWindows.Select(w => w.Title))} {Shown(window)?.Path}");

            double[] Widths() => [.. Enumerable.Range(0, 3).Select(c => grid.SortArrow(c).X)];

            async Task LateAsync(Action meanwhile, Func<bool> shown, Func<string>? why = null)
            {
                filter.Text = string.Empty;
                Dispatcher.UIThread.RunJobs();
                TaskCompletionSource late = new(TaskCreationOptions.RunContinuationsAsynchronously);
                view.HoldSearch(late.Task);
                // Held open, so that a pause ending before Enter starts no search that takes the hold with it.
                using (view.HoldTyping())
                {
                    filter.Text = "value 1";
                    filter.Focus();
                    window.KeyPress(Avalonia.Input.Key.Enter, Avalonia.Input.RawInputModifiers.None, Avalonia.Input.PhysicalKey.Enter, null);
                    Assert.True(view.Searches);
                }
                window.Editor.Focus();
                meanwhile();
                await Wait.UntilAsync(shown, "what came meanwhile", () => $"{grid.Table?.RowCount} rows {why?.Invoke()}");
                late.SetResult();
                await Wait.UntilAsync(() => !view.Searches, "the search to end");
                Dispatcher.UIThread.RunJobs();
                Assert.True(shown(), $"The late search came over it: {grid.Table?.RowCount} rows");
            }
        }
        finally
        {
            await CloseAsync(window);
        }
    }
}
