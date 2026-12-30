using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ModelContextProtocol.Client;
using Passenger.Core;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Mcp;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Database;
using WayfarerWanderer.App.Shell.State;

namespace WayfarerWanderer.Tests;

/// <summary>A connection shared in the project folder from DB Deck, what is written shown first, and one a teammate shared:
/// greyed until the folder is trusted, asked about as it first opens and no agent's before.</summary>
public sealed partial class DatabaseWindowTests
{
    private string SharedFile => SharedConnections.FileOf(root);

    private static string? Said(EditorWindow window, string banner) =>
        window.GetVisualDescendants().OfType<Banner>().FirstOrDefault(b => b.Name == banner && b.IsEffectivelyVisible)?.Said;

    private static async Task<T> AskedAsync<T>(EditorWindow window, string title)
        where T : Window
    {
        await Wait.UntilAsync(() => window.OwnedWindows.OfType<T>().Any(d => d.IsVisible && d.Title == title), title,
            () => $"{window.StatusText} {string.Join(", ", window.OwnedWindows.Select(w => w.Title))}");
        Dispatcher.UIThread.RunJobs();
        return window.OwnedWindows.OfType<T>().Single(d => d.IsVisible);
    }

    private static void Answer(Window dialog, string label)
    {
        dialog.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == label).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public async Task AConnectionIsSharedOnceThePersonReadWhatIsWrittenAndTakenBack()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            DatabaseNode found = await ConnectionAsync(window);
            window.DatabaseExplorer.Choose(found);
            Assert.Equal(Refusals.SharesFound, window.Actions.Registry.WhyNot(AppActions.DatabaseConnectionShare, window.Actions.Registry.Context()));
            window.Database.Add(new DatabaseSource("Orders", DatabaseKind.Postgres, root) { ConnectionString = "Host=db.example.com;Username=ann;Password=a-made-up-secret;Database=orders" });
            DatabaseNode Row() => window.DatabaseExplorer.Rows.Single(r => r.Source.Name == "Orders");
            window.DatabaseExplorer.Choose(Row());
            Assert.Equal(Refusals.NotSharedYet, window.Actions.Registry.WhyNot(AppActions.DatabaseConnectionUnshare, window.Actions.Registry.Context()));

            Assert.True(window.RunFromMenu(AppActions.DatabaseConnectionShare));
            ConfirmDialog asked = await AskedAsync<ConfirmDialog>(window, "Share Database Connection in Project");
            string written = asked.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "SharedConnectionText").Text!;
            Assert.Contains("db.example.com", written, StringComparison.Ordinal);
            Assert.DoesNotContain("a-made-up-secret", written, StringComparison.Ordinal);
            Answer(asked, "Cancel");
            Assert.False(File.Exists(SharedFile));

            Assert.True(window.RunFromMenu(AppActions.DatabaseConnectionShare));
            Answer(await AskedAsync<ConfirmDialog>(window, "Share Database Connection in Project"), "Share");
            await Wait.UntilAsync(() => Row().Source.Shared, "the connection shared", () => window.StatusText ?? string.Empty);
            Assert.DoesNotContain("a-made-up-secret", File.ReadAllText(SharedFile), StringComparison.Ordinal);
            Assert.EndsWith("shared", Row().Detail, StringComparison.Ordinal);
            window.DatabaseExplorer.Choose(Row());
            Assert.Equal(Refusals.SharedAlready, window.Actions.Registry.WhyNot(AppActions.DatabaseConnectionShare, window.Actions.Registry.Context()));

            Assert.True(window.RunFromMenu(AppActions.DatabaseConnectionUnshare));
            Answer(await AskedAsync<ConfirmDialog>(window, "Stop Sharing Database Connection"), "Stop Sharing");
            await Wait.UntilAsync(() => !Row().Source.Shared, "the connection taken back", () => window.StatusText ?? string.Empty);
            Assert.False(File.Exists(SharedFile));
        }
        finally
        {
            await CloseAsync(window);
        }
    }

    [AvaloniaFact]
    public async Task ATeammatesConnectionWaitsForTrustThenForThePersonAndForNoAgent()
    {
        using PostgresStandIn server = DatabaseDeck.Server();
        Guid id = Guid.NewGuid();
        void Teammate(string mark)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SharedFile)!);
            File.WriteAllText(SharedFile, $$"""{"version": 1, "connections": [{"id": "{{id}}", "name": "Theirs", "kind": "Postgres", "connectionString": "{{server.ConnectionString("shop")}}"{{mark}}}, 7]}""");
        }
        Teammate(", \"mark\": \"ReadOnly\"");
        EditorWindow window = await OpenAsync(trusted: false);
        string folder = TestFolders.Create("wayfarer-db-state-");
        window.Database.Keep(new StateDocument<DatabaseState>(Path.Combine(folder, "databases.json")), new StateDocument<LoginServersState>(Path.Combine(folder, "logins.json")));
        window.AgentsUnattended = true;
        try
        {
            await ConnectionAsync(window);
            DatabaseNode Row() => window.DatabaseExplorer.Rows.Single(r => r.Source.Name == "Theirs");
            await Wait.UntilAsync(() => window.DatabaseExplorer.Rows.Any(r => r.Source.Name == "Theirs"), "the shared connection's row", () => window.Database.Said);
            Assert.Equal(Refusals.Untrusted, Row().Waits);
            window.DatabaseExplorer.Choose(Row());
            foreach (string action in new[] { AppActions.DatabaseConnect, AppActions.DatabaseConnectionEdit, AppActions.DatabaseConnectionRename, AppActions.DatabaseConnectionRemove, AppActions.DatabaseReadOnly, AppActions.DatabaseConnectionUnshare })
            {
                Assert.Equal(Refusals.Untrusted, window.Actions.Registry.WhyNot(action, window.Actions.Registry.Context()));
            }
            Assert.Contains("entry 2", Said(window, "DatabaseSharedProblem"), StringComparison.Ordinal);

            WorkspaceTrust.Trust(root);
            Teammate(string.Empty);
            window.Database.LookAgain();
            await Wait.UntilAsync(() => Said(window, "DatabaseMarkGone") is not null, "the mark said to be gone", () => window.Database.Said);
            await using McpClient agent = await McpWindowTests.ConnectAsync(window);
            string listed = McpWindowTests.Text(await agent.CallToolAsync(McpTools.Database, new Dictionary<string, object?>(), cancellationToken: Cancel));
            Assert.Contains(SharedConnections.Said, listed, StringComparison.Ordinal);
            Assert.Contains("no longer read-only", listed, StringComparison.Ordinal);
            Assert.Equal(Refusals.AgentConnectsFound("Theirs"), McpWindowTests.Text(await McpWindowTests.Refused(agent, McpTools.Database, new() { ["connection"] = "Theirs" })));
            Assert.Equal(0, server.Came);

            Task opening = window.DatabaseExplorer.ToggleAsync(Row());
            ConfirmDialog asked = await AskedAsync<ConfirmDialog>(window, "Connect to This Server?");
            Assert.Equal(0, server.Came);
            Answer(asked, "Cancel");
            await opening;
            Assert.Equal(0, server.Came);
            Assert.NotNull(Row().Waits);
        }
        finally
        {
            await CloseAsync(window);
        }
    }
}
