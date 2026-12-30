using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Passenger.Core;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Database;
using WayfarerWanderer.App.Shell.State;

namespace WayfarerWanderer.Tests;

/// <summary>What DB Deck has under way and who ends it, a found connection's own name, and a console's commit mode.</summary>
public sealed partial class DatabaseWindowTests
{
    private static string? WhyNot(EditorWindow window, string action) => window.Actions.Registry.WhyNot(action, window.Actions.Registry.Context());

    /// <summary>Stop is for programs and builds: an export is ended by the bar's own Stop, by the Database menu's, or by leaving
    /// the folder, which asks first.</summary>
    [AvaloniaTheory]
    [InlineData("bar")]
    [InlineData("database")]
    [InlineData("leaving")]
    public async Task AnExportIsEndedByItsOwnStopOrByLeavingWhichAsks(string by)
    {
        EditorWindow window = await OpenAsync();
        TaskCompletionSource until = new(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            window.UnsavedChangesPromptRunner = _ => Task.FromResult(UnsavedChoice.Cancel);
            DatabaseNode connection = await OpenedAsync(window);
            await Wait.UntilAsync(() => window.Session is { IsImporting: false, HasRunning: false }, "the project's own import to end");
            Button stop = window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "StopWorkButton");
            Assert.False(stop.IsVisible);
            Assert.Equal(Refusals.NoBackgroundWork, WhyNot(window, AppActions.StopWork));
            Assert.Equal(Refusals.NoDatabaseOperation, WhyNot(window, AppActions.DatabaseCancel));

            string file = Path.Combine(root, "customers.csv");
            await File.WriteAllTextAsync(file, "as it was", Cancel);
            Task held = window.Database.HoldExport(1, until.Task);
            Task<string?> export = window.Database.ExportAsync(
                new ExportSource(connection.Source, "customers", new InsertTarget(connection.Source.Kind, "customers")) { Sql = "SELECT * FROM customers" },
                new ExportChoice(ExportFormat.Csv, ',', true, "customers", file),
                async fill =>
                {
                    await BackgroundWork.Run(() => Passenger.Text.FileText.WriteAsync(file, RowExport.Encoding, fill, (_, put) =>
                    {
                        put(null);
                        return Task.CompletedTask;
                    }));
                    return null;
                });
            await Wait.ForTaskAsync(held, TimeSpan.FromSeconds(20));
            Working exporting = window.Actions.Registry.Work.Of(AppActions.DatabaseExport)!;

            Assert.False(window.Actions.TryExecute(WayfarerWanderer.App.EditorActions.Stop));
            Assert.False(window.Actions.TryExecute(AppActions.StopAll));
            Assert.False(exporting.IsStopped);
            Assert.True(stop.IsEffectivelyVisible);
            Assert.Null(WhyNot(window, AppActions.StopWork));
            Assert.Null(WhyNot(window, AppActions.DatabaseCancel));

            if (by == "leaving")
            {
                foreach ((string answer, bool goes) in new[] { ("Cancel", false), ("Stop It", true) })
                {
                    window.Close();
                    ConfirmDialog asked = await AskedAsync<ConfirmDialog>(window, "Database Work Under Way");
                    Assert.StartsWith("The export is still under way, and would be stopped before closing", asked.Text, StringComparison.Ordinal);
                    Assert.False(exporting.IsStopped);
                    Answer(asked, answer);
                    await Wait.UntilAsync(() => !asked.IsVisible, "the question to close");
                    Dispatcher.UIThread.RunJobs();
                    Assert.True(window.IsVisible);
                    Assert.Equal(goes, exporting.IsStopped);
                }
            }
            else if (by == "bar")
            {
                stop.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            else
            {
                Assert.True(window.RunFromMenu(AppActions.DatabaseCancel));
            }
            Assert.True(exporting.IsStopped);
            Assert.False(stop.IsVisible);
            until.SetResult();
            Assert.Equal("Export stopped: customers.csv is as it was", await export);
            Assert.Equal("as it was", await File.ReadAllTextAsync(file, Cancel));
            if (by == "leaving")
            {
                await Wait.UntilAsync(() => !window.IsVisible, "the window to close once its export ended");
            }
        }
        finally
        {
            until.TrySetResult();
            window.UnsavedChangesPromptRunner = null;
            await CloseAsync(window);
        }
    }

    /// <summary>A name given to a connection the project's files name is the folder's own: it stands through a refresh and in a
    /// later window, an open transaction goes on under it, the file is not touched, and the file's name again takes it back.</summary>
    [AvaloniaFact]
    public async Task AFoundConnectionsNameIsKeptAndItsTransactionGoesOn()
    {
        string settings = Path.Combine(root, "src", "main", "resources", "application.yml");
        string written = await File.ReadAllTextAsync(settings, Cancel);
        string stateRoot = PathNames.Canonical(TestFolders.Create("wayfarer-db-state-"));
        StateStore kept = StateStore.Open(stateRoot);
        string found;
        EditorWindow window = await OpenAsync(stateRoot: stateRoot);
        try
        {
            window.Database.Keep(kept.Hold(root).Database, kept.DatabaseLogins);
            DatabaseNode connection = await OpenedAsync(window);
            found = connection.Source.Name;
            SqlConsole console = await ConsoleAsync(window, connection);
            Assert.Null(window.Database.SetManual(console, true));
            Type(window, "delete from orders where id = 3;");
            Assert.True(window.RunFromMenu(AppActions.DatabaseRun));
            await Wait.UntilAsync(() => console.InTransaction && !console.Running, "the transaction to open", () => console.Said);

            Assert.True(await window.Database.ReplaceAsync(connection.Source, connection.Source with { Name = "Mine" }));
            Assert.True(console.InTransaction);
            Assert.True(window.Database.IsConnected(window.Database.Find(connection.Source.Id)!));
            Assert.Equal("Mine", window.Database.Find(connection.Source.Id)!.Name);
            Assert.True(window.RunFromMenu(AppActions.DatabaseRollback));
            await Wait.UntilAsync(() => !console.InTransaction && !console.Running, "the transaction to end", () => console.Said);
            await window.Database.RefreshAsync();
            Assert.Equal("Mine", (await ConnectionAsync(window)).Source.Name);
            Assert.Equal(written, await File.ReadAllTextAsync(settings, Cancel));
        }
        finally
        {
            await CloseAsync(window);
        }
        window = await OpenAsync(stateRoot: stateRoot);
        try
        {
            window.Database.Keep(kept.Hold(root).Database, kept.DatabaseLogins);
            DatabaseNode connection = await ConnectionAsync(window);
            Assert.Equal("Mine", connection.Source.Name);
            Assert.True(await window.Database.ReplaceAsync(connection.Source, connection.Source with { Name = found }));
            await window.Database.RefreshAsync();
            Assert.Equal(found, (await ConnectionAsync(window)).Source.Name);
        }
        finally
        {
            await CloseAsync(window);
        }
    }

    /// <summary>Nothing runs while a console's drop-down shows another commit mode than it is in, and the log says why a console
    /// changed its mode and let go of its connection.</summary>
    [AvaloniaFact]
    public async Task NothingRunsWhileTheCommitDropDownSaysOtherwise()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            SqlConsole console = await ConsoleAsync(window, await OpenedAsync(window));
            // The console's bar is shown after its file.
            await Wait.UntilAsync(() => window.GetVisualDescendants().OfType<ComboBox>().Any(c => c.Name == "ConsoleCommit" && c.IsEffectivelyVisible), "the console's bar");
            ComboBox commits = Named<ComboBox>(window, "ConsoleCommit");
            commits.SelectedIndex = 1;
            Dispatcher.UIThread.RunJobs();
            Assert.True(console.Manual);
            // No way is known for the two to part, so the console is changed under its drop-down.
            typeof(SqlConsole).GetProperty(nameof(SqlConsole.Manual))!.SetValue(console, false);
            Type(window, "delete from orders;");
            console.ReachesEveryRow = true;
            Assert.True(window.RunFromMenu(AppActions.DatabaseRun));
            await Wait.UntilAsync(() => console.Said == Refusals.CommitShownOtherwise("Auto-commit"), "the run refused", () => console.Said);
            Assert.Equal(0, commits.SelectedIndex);
            Assert.Equal(3L, Scalar("SELECT count(*) FROM orders"));

            commits.SelectedIndex = 1;
            Dispatcher.UIThread.RunJobs();
            await RanAsync(window, console, "delete from orders where id = 3;");
            Assert.True(console.InTransaction);
            window.Database.Close(console);
            IdeLog.Flush();
            using StreamReader log = new(new FileStream(IdeLog.PathOf(IdeLog.Ide), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
            string logged = await log.ReadToEndAsync(Cancel);
            string name = Path.GetFileName(console.Path);
            Assert.Contains($"the console {name} goes to manual commit, as asked", logged, StringComparison.Ordinal);
            Assert.Contains($"the console {name} lets go of its connection, a transaction open: its tab closed", logged, StringComparison.Ordinal);
        }
        finally
        {
            await CloseAsync(window);
        }
    }
}
