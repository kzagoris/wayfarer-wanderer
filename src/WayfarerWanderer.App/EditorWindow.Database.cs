// From Passenger 32c967849 src/Passenger.App/MainWindow.Database.cs, MIT (notices/Passenger/LICENSE): English literals in
// place of Words; the connections a JVM project names in place of a .NET one's, an AppHost's and a compose run's, the menu
// places in MainMenuPlaces, and a found connection opened by an agent only once the person has opened it.
using System.Globalization;
using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using Passenger.Core;
using Passenger.Editor;
using Passenger.Text;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Database;
using WayfarerWanderer.App.Shell.Docking;
using WayfarerWanderer.App.Shell.Editors;
using WayfarerWanderer.App.Shell.Explorer;
using WayfarerWanderer.App.Shell.State;
using WayfarerWanderer.App.Shell.Tables;
using WayfarerWanderer.App.Shell.ToolWindows;
using WayfarerWanderer.App.Shell.Workspace;

namespace WayfarerWanderer.App;

/// <summary>DB Deck: the window's database connections in their tool window, a table's data and a schema's diagram among the
/// editors, and query consoles, SQL files that run against a connection with their results under them. Nothing connects
/// until the person opens a connection; one the folder's own files name waits for the folder's trust, and an agent opens
/// one only after the person has.</summary>
public sealed partial class EditorWindow
{
    private const string DatabaseGroup = "DB Deck";

    private DatabaseController? database;
    private DatabaseExplorer? databaseExplorer;

    /// <summary>The folder whose state the window holds for its connections; null where it keeps none.</summary>
    private string? databaseHeld;

    public DatabaseController Database => database!;
    public DatabaseExplorer DatabaseExplorer => databaseExplorer ?? (DatabaseExplorer)ToolDock[ToolWindowIds.Database].Content;

    private OpenDocument? ShownSql => ShownFile is { HoldsText: true } file && SqlConsole.Speaks(Shell.Languages.Language.ForPath(file.Path)) ? file : null;

    /// <summary>The Database window, its controller and its actions, each action registered on a line of its own: lines alike
    /// only in shape, each a different action's, so kept apart.</summary>
    private void AddDatabase()
    {
        DatabaseController controller = database = new DatabaseController(Actions.Registry.Work, said => StatusText = said, Refuse)
        {
            ByAgent = () => AgentActs,
            HoldsEdits = id => documents.Values.Any(d => d.DatabaseTable is { HoldsConnection: true } t && t.Connection == id),
            AskServer = AskLoginServerAsync,
            SignInToEntra = AskForDatabaseTokenAsync,
        };
        ToolWindow shown = new(ToolWindowIds.Database, "DB Deck", IconKeys.Database, () =>
        {
            DatabaseExplorer view = databaseExplorer = new DatabaseExplorer(controller, WhyNotOpened, source => WhyNotTrusted(source) ?? controller.WhyWaits(source), id => DatabaseItem(id),
                id => Actions.Registry.WhyNot(id, DatabaseContext()));
            view.ActionRequested += (_, action) => RequestDatabase(action);
            ActionButtons.ShowMarked(view, Actions.Registry);
            Actions.Registry.Work.Changed += (_, change) =>
            {
                if (change.Work.Id is AppActions.DatabaseImport or AppActions.DatabaseExport)
                {
                    view.GreyStop();
                }
            };
            return view;
        }, ToolAnchor.RightTop)
        {
            Action = AppActions.ShowDatabase,
            ActionTitle = "DB Deck Tool Window",
        };
        ToolDock.Add(shown);
        splits.ForEachGroup(group =>
        {
            group.Tabs.MarkOf = MarkOf;
            group.Tabs.ConnectionOf = document => ConsoleNames(controller, document);
        });
        controller.Changed += (_, _) =>
        {
            foreach (EditorGroup group in splits.Groups)
            {
                group.Console?.Refresh();
            }
            foreach (OpenDocument sql in documents.Values.Where(d => controller.ConsoleOf(d.Path) is not null))
            {
                sql.TitleChanged();
            }
            CheckConsoleMarks();
        };
        shown.PropertyChanged += (_, change) =>
        {
            if (change.PropertyName == nameof(ToolWindow.IsShown) && shown.IsShown)
            {
                UiThread.Post(DiscoverDatabasesIfShown);
            }
        };
        Activated += (_, _) => controller.LookAgain();
        Closed += (_, _) =>
        {
            controller.Stop();
            LetGoOfDatabaseState();
        };
        Actions.Registry.Add(new IdeAction(AppActions.DatabaseCancel, "Stop Database Operation", DatabaseGroup, _ => controller.CancelOperation())
        {
            WhyNot = _ => controller.CanCancel ? null : Refusals.NoDatabaseOperation,
        });
        Add(AppActions.DatabaseAdd, "New Database Connection…", () => EditDatabaseConnectionAsync(null), () => Session is null ? Refusals.NoFolder : PersonsOwn());
        Add(AppActions.DatabaseConnectionEdit, "Edit Database Connection…", () => EditDatabaseConnectionAsync(ChosenConnection()),
            () => ChosenConnection() is not { } chosen ? Refusals.NoDatabaseConnection : controller.InTransaction(chosen) ? Refusals.TransactionOpen : WhyNotChanged(chosen));
        Add(AppActions.DatabaseConnectionRename, "Rename Database Connection…", RenameDatabaseConnectionAsync,
            () => ChosenConnection() is not { } chosen ? Refusals.NoDatabaseConnection : WhyNotChanged(chosen));
        Add(AppActions.DatabaseConnectionShare, "Share Database Connection in Project…", ShareDatabaseConnectionAsync,
            () => ChosenConnection() is not { } chosen ? Refusals.NoDatabaseConnection : chosen.Shared ? Refusals.SharedAlready : controller.WhyNotShare(chosen) ?? PersonsOwn());
        Add(AppActions.DatabaseConnectionUnshare, "Stop Sharing Database Connection…", UnshareDatabaseConnectionAsync,
            () => ChosenConnection() is not { } chosen ? Refusals.NoDatabaseConnection : !chosen.Shared ? Refusals.NotSharedYet : controller.WhyNotShare(chosen) ?? PersonsOwn());
        Add(AppActions.DatabaseConnectionRemove, "Remove Database Connection…", RemoveDatabaseConnectionAsync,
            () => ChosenConnection() is not { } chosen ? Refusals.NoDatabaseConnection : controller.InTransaction(chosen) ? Refusals.TransactionOpen : WhyNotChanged(chosen));
        // Opening shows what a connection holds and asks nothing of itself: a question on the way (a tunnel's host key) is the person's.
        Add(AppActions.DatabaseOpenTable, "Open Table Data", OpenDatabaseTableAsync,
            () => databaseExplorer?.Chosen is not { Table: not null } chosen ? Refusals.NoDatabaseTable : WhyNotOpened(chosen.Source),
            // What a table holds, by the kind of its database: a Redis key's value, a collection's documents.
            titled: _ => databaseExplorer?.Chosen is { Table: not null } chosen ? chosen.Source.Engine.OpensTableAs ?? "Open Table Data" : "Open Table Data");
        Add(AppActions.DatabaseRefresh, "Refresh Database Connections", RefreshDatabasesAsync, () => Session is null ? Refusals.NoFolder : null);
        Add(AppActions.DatabaseConnect, "Open Database Connection", OpenChosenConnectionAsync,
            () => ChosenConnection() is not { } chosen ? Refusals.NoDatabaseConnection : WhyNotOpened(chosen));
        Add(AppActions.DatabaseConsole, "Open Query Console", () => OpenSqlConsoleAsync(), WhyNotConsole);
        Add(AppActions.DatabaseNewConsole, "New Query Console", () => OpenSqlConsoleAsync(fresh: true), WhyNotConsole);
        Add(AppActions.DatabaseShowDdl, "Show DDL", ShowDdlAsync, WhyNotShown);
        Add(AppActions.DatabaseScriptCreate, "Generate Create Script", () => ScriptIntoConsoleAsync(DdlScript.Create), WhyNotObject);
        Actions.Registry.Add(new IdeAction(AppActions.DatabaseScriptAlter, "Generate Alter Script", DatabaseGroup,
            context => IdeErrors.Observe(ScriptIntoConsoleAsync(DdlScript.Alter, DefinitionOf(context))))
        {
            // Of the definition shown, else of the object chosen in DB Deck.
            WhyNot = context => controller.Busy ? Refusals.DatabaseBusy : DefinitionOf(context) is not { } shown ? WhyNotObject()
                : shown.Current(controller) is { } source ? WhyNotOpened(source) ?? PersonsOwn() : Refusals.NoDatabaseConnection,
            Words = ["Edit Definition"],
        });
        Add(AppActions.DatabaseScriptDrop, "Generate Drop Script", () => ScriptIntoConsoleAsync(DdlScript.Drop), WhyNotObject);
        Add(AppActions.DatabaseDiagram, "Show Schema Diagram", ShowDiagramAsync, WhyNotSchema);
        Add(AppActions.DatabaseCompare, "Compare Schemas…", CompareSchemasAsync, WhyNotSchema);
        // The diagram as drawn, for a document: Mermaid's entity-relationship diagram, which renders where Markdown does.
        Actions.Registry.Add(new IdeAction(AppActions.DatabaseDiagramMermaid, "Copy Schema Diagram as Mermaid", DatabaseGroup, _ =>
        {
            if (ShownFile?.DatabaseTab is SchemaDiagramTab diagram)
            {
                IdeErrors.Observe(CopyDiagramAsync(diagram));
            }
        })
        {
            WhyNot = _ => ShownFile?.DatabaseTab is SchemaDiagramTab ? null : Refusals.NoSchemaDiagram,
            Words = ["Export Schema Diagram as Mermaid", "erDiagram", "ER diagram"],
        });
        Actions.Registry.Add(new IdeAction(AppActions.DatabaseRun, "Run Statement", DatabaseGroup, _ => IdeErrors.Observe(RunSqlAsync()))
        {
            WhyNot = _ => ShownSql is not { } sql ? Refusals.NoSqlFile
                : controller.ConsoleOf(sql.Path) is { Running: true } ? Refusals.SqlRunning : PersonsOwn(),
            KeysOf = () => AppActions.KeysIn(AppActions.DatabaseRun) is var keys && keys != AppActions.DatabaseRun ? keys : null,
        });
        Actions.Registry.Add(new IdeAction(AppActions.DatabaseRunFile, "Run SQL File", DatabaseGroup, context => IdeErrors.Observe(RunSqlFileAsync(SqlFileOf(context))))
        {
            WhyNot = context => SqlFileOf(context) is not { } file ? Refusals.NoSqlFile : controller.ConsoleOf(file) is { Running: true } ? Refusals.SqlRunning : PersonsOwn(),
        });
        Actions.Registry.Add(new IdeAction(AppActions.DatabaseExplain, "Explain Plan", DatabaseGroup, _ => IdeErrors.Observe(ExplainSqlAsync()))
        {
            WhyNot = _ => ShownSql is not { } sql ? Refusals.NoSqlFile
                : controller.ConsoleOf(sql.Path) is { Running: true } ? Refusals.SqlRunning
                : controller.ConsoleOf(sql.Path) is { Connection: { } id } && controller.Find(id) is { } explained && !explained.Engine.SpeaksSql
                    ? Refusals.NotSql(explained.Engine.Title) : PersonsOwn(),
        });
        Actions.Registry.Add(new IdeAction(AppActions.DatabaseHistory, "Query History", DatabaseGroup, _ => splits.Active.Console?.ShowHistory())
        {
            WhyNot = _ => ShownSql is not { } file || controller.ConsoleOf(file.Path) is not { Connection: not null }
                || splits.Active.Console is null ? Refusals.NoSqlConsole : null,
        });
        Actions.Registry.Add(new IdeAction(AppActions.DatabaseRunStop, "Stop Statement", DatabaseGroup, _ => (ShownFile is { } file ? controller.ConsoleOf(file.Path) : null)?.Stop())
        {
            WhyNot = _ => ShownFile is { } file && controller.ConsoleOf(file.Path) is { Running: true } ? null : Refusals.NoSqlRunning,
            KeysOf = () => AppActions.KeysIn(AppActions.DatabaseRunStop) is var keys && keys != AppActions.DatabaseRunStop ? keys : null,
        });
        Transaction(AppActions.DatabaseCommit, "Commit", commit: true, 2);
        Transaction(AppActions.DatabaseRollback, "Roll Back", commit: false, 3);
        Table(AppActions.DatabaseSubmit, "Submit Changes", table => IdeErrors.Observe(table.SubmitAsync()), table => table.WhyNotSubmit, 0);
        Table(AppActions.DatabaseRevert, "Revert Changes", table => table.Revert(), table => table.WhyNotRevert, 1);
        Table(AppActions.DatabaseAddRow, "Add Row", table => table.AddRow(), table => table.WhyNotAddRow, 2, noun => DatabaseText.DatabaseAddNamedRow(noun));
        Table(AppActions.DatabaseDeleteRows, "Delete Rows", table => table.DeleteRows(), table => table.WhyNotDeleteRows, 3, noun => DatabaseText.DatabaseDeleteNamedRows(noun));
        // Reading a table's rows asks the person nothing, so an agent's call runs it too.
        Reading(AppActions.DatabaseTableReadAgain, "Read Table Data Again", table => table.ReadAgain(), table => table.WhyNotRead, 0);
        Reading(AppActions.DatabaseTableFirstPage, "First Page of Table Data", table => table.FirstPage(), table => table.WhyNotFirst, 1);
        Reading(AppActions.DatabaseTablePreviousPage, "Previous Page of Table Data", table => table.PreviousPage(), table => table.WhyNotPrevious, 2);
        Reading(AppActions.DatabaseTableNextPage, "Next Page of Table Data", table => table.NextPage(), table => table.WhyNotNext, 3);
        Reading(AppActions.DatabaseTableLastPage, "Last Page of Table Data", table => table.LastPage(), table => table.WhyNotLast, 4);
        Reading(AppActions.DatabaseTableCount, "Count Matching Rows", table => table.CountRows(), table => table.WhyNotCount, 5);
        Reading(AppActions.DatabaseTableStop, "Stop Reading Table Data", table => table.Stop(), table => table.WhyNotStop, 6);
        Reading(AppActions.DatabaseTableFilter, "Apply Table Data Filter", table => table.ApplyFilter(), table => table.WhyNotFilter, 7);
        Reading(AppActions.DatabaseTableClearFilter, "Clear Table Data Filter", table => table.ClearFilter(), table => table.WhyNotFilter, 8);
        Diagram(AppActions.DatabaseDiagramReadAgain, "Read Schema Diagram Again", diagram => IdeErrors.Observe(diagram.ReadAgainAsync()), 3);
        Diagram(AppActions.DatabaseDiagramLayOut, "Lay Out Schema Diagram Again", diagram => diagram.LayOutAgain(), 4);
        Actions.Registry.Add(new IdeAction(AppActions.DatabaseExpire, "Set Time to Live…", DatabaseGroup, _ => IdeErrors.Observe(ExpireKeyAsync()))
        {
            WhyNot = _ => controller.Busy ? Refusals.DatabaseBusy : ChosenKey() is not { } chosen ? Refusals.NoRedisKey
                : chosen.Source.Mark == DatabaseMark.ReadOnly ? Refusals.ReadOnlyConnection(chosen.Source.Named) : WhyNotOpened(chosen.Source) ?? PersonsOwn(),
            Words = ["TTL", "EXPIRE", "PERSIST", "Redis"],
        });
        Actions.Registry.Add(new IdeAction(AppActions.DatabaseSignIn, "Sign In…", DatabaseGroup, _ => IdeErrors.Observe(SignInToCloudAsync()))
        {
            WhyNot = _ => ChosenConnection() is not { } chosen ? Refusals.NoDatabaseConnection
                : !CloudSignIns.SignsInToEntra(chosen) && (CloudSignIns.ProfileOf(chosen) is not { } profile || !AwsProfiles.SignsInThroughIdentityCenter(profile))
                    ? Refusals.NoBrowserSignIn
                : Actions.Registry.Work.Of(AppActions.DatabaseSignIn) is { } under ? ActionWork.Busy(under) : PersonsOwn(),
            Words = ["AWS", "IAM Identity Center", "SSO", "aws sso login", "Azure", "Microsoft Entra ID", "az login"],
        });
        Actions.Registry.Add(new IdeAction(AppActions.DatabaseSignOut, "Sign Out", DatabaseGroup, _ => IdeErrors.Observe(SignOutOfCloudAsync()))
        {
            WhyNot = _ => ChosenConnection() is not { } chosen ? Refusals.NoDatabaseConnection
                : !CloudSignIns.SignsInToEntra(chosen) && (CloudSignIns.ProfileOf(chosen) is not { } profile || !AwsProfiles.SignsInThroughIdentityCenter(profile))
                    ? Refusals.NoBrowserSignIn
                : Actions.Registry.Work.Of(AppActions.DatabaseSignIn) is { } under ? ActionWork.Busy(under) : PersonsOwn(),
            Words = ["Log Out", "Sign Off", "AWS", "IAM Identity Center", "SSO", "aws sso logout", "Azure", "Microsoft Entra ID", "az logout"],
        });
        Mark(AppActions.DatabaseReadOnly, "Read-Only Connection", DatabaseMark.ReadOnly);
        Mark(AppActions.DatabaseProduction, "Production Connection", DatabaseMark.Production);
        Actions.Registry.Add(new IdeAction(AppActions.DatabaseExport, "Export Data…", DatabaseGroup, context => IdeErrors.Observe(ExportDataAsync(context)))
        {
            WhyNot = context => WhyNotExport(context) ?? PersonsOwn(),
            Words = ["CSV", "JSON", "SQL inserts", "Save Rows"],
        });
        Actions.Registry.Add(new IdeAction(AppActions.DatabaseImport, "Import Data…", DatabaseGroup, context => IdeErrors.Observe(ImportDataAsync(context)))
        {
            WhyNot = context => WhyNotImport(context) ?? PersonsOwn(),
            Words = ["CSV", "JSON", "Load Rows"],
        });
        foreach ((string id, string _) in CellGrid.CopyFormats)
        {
            string title = id switch
            {
                AppActions.CopyAsCsv => "Copy as CSV",
                AppActions.CopyAsTsv => "Copy as Tab-Separated",
                AppActions.CopyAsJson => "Copy as JSON",
                AppActions.CopyAsInserts => "Copy as SQL Inserts",
                _ => throw new System.Diagnostics.UnreachableException($"No title for the copy {id}"),
            };
            Actions.Registry.Add(new IdeAction(id, title, "Edit", context =>
            {
                if (context.Focused is CellGrid grid)
                {
                    grid.Execute(id);
                }
            })
            {
                WhyNot = context => context.Focused is CellGrid grid ? grid.WhyNotCopy(id) : Refusals.NoTableCells,
                Words = ["Copy Rows", "Copy Cells"],
            });
        }

        void Transaction(string id, string title, bool commit, int at)
        {
            Actions.Registry.Add(new IdeAction(id, title, DatabaseGroup, _ =>
            {
                if (ShownFile is { } file && controller.ConsoleOf(file.Path) is { } console)
                {
                    IdeErrors.Observe(controller.EndTransactionAsync(console, commit));
                }
            })
            {
                WhyNot = _ => ShownSql is not { } file || controller.ConsoleOf(file.Path) is not { } console
                    ? Refusals.NoSqlFile : !console.Manual ? Refusals.AutoCommits : console.Running ? Refusals.SqlRunning : !console.InTransaction ? Refusals.NoTransaction : PersonsOwn(),
            });
        }

        // A collection's tab names its rows as the documents (DynamoDB's items) they are.
        void Table(string id, string title, Action<DatabaseTableTab> run, Func<DatabaseTableTab, string?> why, int at, Func<string, string>? named = null)
        {
            Actions.Registry.Add(new IdeAction(id, title, DatabaseGroup, _ =>
            {
                TakeTyped();
                if (ShownFile?.DatabaseTable is { } table)
                {
                    run(table);
                }
            })
            {
                WhyNot = _ => ShownFile?.DatabaseTable is not { } table ? Refusals.NoDatabaseTable : why(table) ?? PersonsOwn(),
                TitleIn = named is null ? null : context => ShownFile?.DatabaseTable is { HoldsDocuments: true } tab ? named(tab.Noun) : title,
            });
        }

        void Reading(string id, string title, Action<DatabaseTableTab> run, Func<DatabaseTableTab, string?> why, int at)
        {
            Actions.Registry.Add(new IdeAction(id, title, DatabaseGroup, _ =>
            {
                TakeTyped();
                if (ShownFile?.DatabaseTable is { } table)
                {
                    run(table);
                }
            })
            {
                WhyNot = _ => ShownFile?.DatabaseTable is not { } table ? Refusals.NoDatabaseTable : why(table),
            });
        }

        void Diagram(string id, string title, Action<SchemaDiagramTab> run, int at)
        {
            Actions.Registry.Add(new IdeAction(id, title, DatabaseGroup, _ =>
            {
                if (ShownFile?.DatabaseTab is SchemaDiagramTab diagram)
                {
                    run(diagram);
                }
            })
            {
                WhyNot = _ => ShownFile?.DatabaseTab is SchemaDiagramTab ? null : Refusals.NoSchemaDiagram,
            });
        }

        void Mark(string id, string title, DatabaseMark mark)
        {
            Actions.Registry.Add(new IdeAction(id, title, DatabaseGroup, _ =>
            {
                if (ChosenConnection() is { } chosen)
                {
                    IdeErrors.Observe(MarkAsync(controller, chosen, chosen.Mark == mark ? DatabaseMark.None : mark));
                }
            })
            {
                WhyNot = _ => ChosenConnection() is not { } chosen ? Refusals.NoDatabaseConnection : WhyNotChanged(chosen),
                IsChecked = _ => ChosenConnection()?.Mark == mark,
            });
        }

        void Add(string id, string title, Func<Task> run, Func<string?> why, Func<ActionContext, string>? titled = null)
        {
            Actions.Registry.Add(new IdeAction(id, title, DatabaseGroup, _ => IdeErrors.Observe(run()))
            {
                WhyNot = _ => controller.Busy ? Refusals.DatabaseBusy : why(),
                TitleIn = titled,
            });
        }

        string? WhyNotConsole() => ChosenConnection() is not { } chosen ? Refusals.NoDatabaseConnection : WhyNotOpened(chosen) ?? PersonsOwn();

        string? WhyNotObject() => WhyNotShown() ?? PersonsOwn();

        // An object's DDL opens read-only, asking nothing, as a table's data does.
        string? WhyNotShown() => databaseExplorer?.Chosen is not { Target: not null } chosen ? Refusals.NoDatabaseObject
            : !chosen.Source.Engine.SpeaksSql ? Refusals.NotSql(chosen.Source.Engine.Title)
            : WhyNotOpened(chosen.Source);

        string? WhyNotSchema() => databaseExplorer?.Chosen is not { Kind: not DatabaseNodeKind.Note } chosen ? Refusals.NoDatabaseConnection
            : chosen.Source.Engine is not SqlEngine { Shapes: not null }
                ? Refusals.NoSchemaReads(chosen.Source.Engine.Title)
            : WhyNotOpened(chosen.Source) ?? PersonsOwn();

        string? PersonsOwn() => AgentActs ? Refusals.AsksThePerson : null;

        // A shared connection's change is written to the project's file.
        string? WhyNotChanged(DatabaseSource source) => source.Shared && Session is { IsTrusted: false } ? Refusals.Untrusted : PersonsOwn();
    }

    /// <summary>Why a connection may not be opened: one the folder's own files name waits for the folder to be trusted
    /// (<see cref="WhyNotTrusted"/>), and an agent connects one only where <see cref="WhyNotAgentsConnection"/> lets it.</summary>
    internal string? WhyNotOpened(DatabaseSource source) => WhyNotTrusted(source) ?? (AgentActs ? WhyNotAgentsConnection(source) : null);

    /// <summary>Why a connection the folder's own files name (its settings, a database file it holds) waits: the folder is
    /// not trusted yet, which DB Deck's row says greyed.</summary>
    private string? WhyNotTrusted(DatabaseSource source) => (source.Found is not null || source.Shared) && Session is { IsTrusted: false } ? Refusals.Untrusted : null;

    /// <summary>Why an agent may not connect a connection: one a file of the folder names may reach a server an agent chose,
    /// as agents write the folder's files, with the person's credentials, so it waits for the person to have connected it
    /// (<see cref="DatabaseController.PersonConnected"/>); a database file reaches no server.</summary>
    internal string? WhyNotAgentsConnection(DatabaseSource source) =>
        !source.Engine.IsFile && (source.FoundAs is not null || source.Shared) && !Database.PersonConnected(source) ? Refusals.AgentConnectsFound(source.Named) : null;

    /// <summary>Whether the work in this flow is an agent's: its tool call, or an action it runs.</summary>
    private static bool AgentActs => Mcp.AgentCall.Current is not null;

    /// <summary>Opens the chosen row's connection in the explorer, reading its databases, as its chevron does.</summary>
    private async Task OpenChosenConnectionAsync()
    {
        if (ChosenConnection() is { } source && DatabaseExplorer.Rows.FirstOrDefault(r => r.Kind == DatabaseNodeKind.Connection && r.Source.Id == source.Id) is { IsExpanded: false } row)
        {
            DatabaseExplorer.Choose(row);
            await DatabaseExplorer.ToggleAsync(row);
        }
    }

    /// <summary>Sign In: an account signed in to Microsoft Entra ID for a connection that signs in by it, else the chosen
    /// connection's AWS profile signed in through IAM Identity Center, each page opened in the browser for the person there
    /// and any code it shows said meanwhile; then the connections read again.</summary>
    private async Task SignInToCloudAsync()
    {
        if (ChosenConnection() is { } entra && CloudSignIns.SignsInToEntra(entra))
        {
            await SignInToEntraAsync();
            return;
        }
        if (ChosenConnection() is not { } source || CloudSignIns.ProfileOf(source) is not { } profile || database is not { } controller
            || Actions.Registry.Work.Begin(AppActions.DatabaseSignIn, $"Signing in to AWS profile {profile}…") is not { } work)
        {
            return;
        }
        using (work)
        {
            try
            {
                await AwsSso.SignInAsync(profile, Browse, code => UiThread.Post(() => SayCode(work, $"Approve the sign-in in your browser: it shows the code {code}", code)), work.Stopping);
                work.Tell(true, $"Signed in to AWS profile {profile}");
            }
            catch (Exception failed) when (failed is InvalidOperationException or IOException or Amazon.Runtime.AmazonServiceException or Amazon.Runtime.AmazonClientException)
            {
                work.Tell(false, Failures.Of(failed));
                return;
            }
            catch (OperationCanceledException) when (work.IsStopped)
            {
                work.Tell(false, $"Stopped signing in to AWS profile {profile}");
                return;
            }
            finally
            {
                databaseExplorer?.SayCode(null, null);
            }
        }
        await controller.RefreshAsync();
    }

    /// <summary>A code a sign-in's page asks of the person, said as the work's stage and over DB Deck's tree, to copy.</summary>
    private void SayCode(Working work, string asked, string code)
    {
        work.Say(asked);
        if (!work.IsStopped)
        {
            ToolDock.Show(ToolWindowIds.Database);
            DatabaseExplorer.SayCode(asked, code);
        }
    }

    /// <summary>A database's token asked of the person by the work opening it, which says so as its stage and whose Stop ends
    /// the sign-in.</summary>
    private async Task<string> AskForDatabaseTokenAsync(Working working, string? account, string? tenant, string scope, CancellationToken cancel)
    {
        try
        {
            return await AzureSignIn.SignInTokenAsync(account, tenant, scope, page =>
            {
                working.Say("Sign in on the page your browser opened…");
                Browse(page);
            }, code => SayCode(working, $"Sign in on the page your browser opened: enter the code {code}", code), cancel);
        }
        finally
        {
            UiThread.Post(() => databaseExplorer?.SayCode(null, null));
        }
    }

    /// <summary>Sign In for an Entra ID connection: Entra's page opened in the browser for the person to sign in there, a
    /// device's code said where that page cannot answer this machine; then the connections read again.</summary>
    private async Task SignInToEntraAsync()
    {
        if (database is not { } controller || Actions.Registry.Work.Begin(AppActions.DatabaseSignIn, "Signing in to Microsoft Entra ID…") is not { } work)
        {
            return;
        }
        using (work)
        {
            try
            {
                DatabaseSource source = ChosenConnection()!;
                CloudSignIn signIn = source.SignIn!;
                // Not held: it waits on the person at Entra's page, for as long as they take.
                string account = await BackgroundWork.Unheld(() => AzureSignIn.SignInAsync(signIn.Account, signIn.Tenant, AzureSignIn.ScopeOf(source.Kind), Browse,
                    code => SayCode(work, $"Sign in on the page your browser opened: enter the code {code}", code), work.Stopping), work.Stopping);
                work.Tell(true, $"Signed in to Microsoft Entra ID as {account}");
            }
            catch (IOException failed)
            {
                work.Tell(false, Failures.Of(failed));
                return;
            }
            catch (OperationCanceledException)
            {
                work.Tell(false, "Stopped signing in to Microsoft Entra ID");
                return;
            }
            finally
            {
                databaseExplorer?.SayCode(null, null);
            }
        }
        await controller.RefreshAsync();
    }

    /// <summary>Where DB Deck's buttons, row menu and keys ask for an action: on its chosen row, wherever the keys are.</summary>
    private ActionContext DatabaseContext() => Actions.Registry.Context().In(ToolDock[ToolWindowIds.Database]);

    /// <summary>An action asked for by DB Deck, a table's bar or a console's, refused in the status bar where it cannot run.</summary>
    private void RequestDatabase(string action)
    {
        if (Actions.Registry.Run(action, databaseExplorer?.IsKeyboardFocusWithin == true ? DatabaseContext() : Actions.Registry.Context()) is { } why)
        {
            Refuse(why);
        }
    }

    /// <summary>A menu item running an action on DB Deck's chosen row, greyed with why where it cannot run.</summary>
    private MenuItem DatabaseItem(string id)
    {
        ActionContext context = DatabaseContext();
        IdeAction action = Actions.Registry[id]!;
        string? why = Actions.Registry.WhyNot(id, context);
        MenuItem item = new() { Header = action.TitleWhere(context), Tag = id, IsEnabled = why is null };
        if (action.IsChecked is { } isChecked)
        {
            item.ToggleType = MenuItemToggleType.CheckBox;
            item.IsChecked = isChecked(context);
        }
        Actions.Registry.ShowKeys(item, id);
        ToolTip.SetTip(item, why);
        ToolTip.SetShowOnDisabled(item, true);
        item.Click += (_, _) => Actions.Registry.Run(id, context);
        return item;
    }

    private void Refuse(string why) => StatusText = why;

    /// <summary>A file opened in the split worked in, or the tab already showing it; why not where it cannot be.</summary>
    private string? OpenSqlFile(string path)
    {
        try
        {
            OpenSource(path);
            FocusEditor();
            return null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return $"{Path.GetFileName(path)} was not opened: {error.Message}";
        }
    }

    /// <summary>A table's or a diagram's tab shown in the split worked in, added where it is on none.</summary>
    private void OpenDatabaseTab(OpenDocument document)
    {
        documents.TryAdd(document.Path, document);
        if (splits.Groups.FirstOrDefault(g => g.Tabs.Has(document)) is { } holding)
        {
            WorkIn(holding);
        }
        OpenSource(document.Path);
        FocusEditor();
    }

    /// <summary>Shows a database tab's view in a group's editor's place.</summary>
    private static void ShowDatabaseTab(EditorGroup group, OpenDocument document)
    {
        group.Editor.IsVisible = false;
        group.Editor.Document = new TextDocument();
        group.Editor.Highlighter = null;
        if (group.DatabaseShown != document)
        {
            group.DatabasePlace.Content = document.DatabaseTab!.Make();
            group.DatabaseShown = document;
        }
        group.DatabasePlace.IsVisible = true;
    }

    private static void HideDatabase(EditorGroup group)
    {
        group.DatabasePlace.IsVisible = false;
        group.DatabasePlace.Content = null;
        group.DatabaseShown = null;
    }

    /// <summary>Gives the keys to a table's cells, else to the view the split worked in shows.</summary>
    private bool FocusDatabase(NavigationMethod method) => splits.Active.DatabasePlace.Content is Control view
        && (view.GetVisualDescendants().OfType<CellGrid>().FirstOrDefault(g => g.IsVisible) is { } cells ? cells.Focus(method) : view.Focus(method));

    /// <summary>What a console DB Deck made says of its connection beside its file's name: what tells that apart from another of
    /// its name, or its name where the file is called otherwise, as one renamed since; null where the file's name says it.</summary>
    private static string? ConsoleNames(DatabaseController controller, OpenDocument document) =>
        SqlConsole.Speaks(Shell.Languages.Language.ForPath(document.Path)) && controller.IsOwnConsole(document.Path)
        && controller.ConsoleOf(document.Path)?.Connection is { } id && controller.Find(id) is { } source
            ? source.Apart ?? (SqlConsole.IsNamedFor(document.Path, source) ? null : source.Named) : null;

    /// <summary>Whether the person is currently typing in a table cell.</summary>
    internal bool HasTypedCell() =>
        !AgentActs && (FocusManager?.GetFocusedElement() as Avalonia.Visual)?.FindAncestorOfType<CellGrid>(includeSelf: true)?.Writing is not null;

    /// <summary>Commits any table cell currently being typed, for a person's Save, Build, Run, Submit or close; never for an agent.</summary>
    internal void TakeTyped()
    {
        if (!AgentActs && (FocusManager?.GetFocusedElement() as Avalonia.Visual)?.FindAncestorOfType<CellGrid>(includeSelf: true) is { } cells)
        {
            cells.TakeTyped();
        }
    }

    /// <summary>The mark of the connection a tab works on: a table's, or a console's.</summary>
    private DatabaseMark MarkOf(OpenDocument document) =>
        (document.DatabaseTab?.Connection ?? database?.ConsoleOf(document.Path)?.Connection) is { } id ? database?.Find(id)?.Mark ?? DatabaseMark.None : DatabaseMark.None;

    /// <summary>A group's results follow its file: a console's under its SQL, none under any other.</summary>
    private void FollowConsole(EditorGroup group)
    {
        ShowUnsavedTextBanners();
        if (database is not { } controller)
        {
            return;
        }
        SqlConsole? console = group.Tabs.Active is { HoldsText: true } file && SqlConsole.Speaks(Shell.Languages.Language.ForPath(file.Path)) ? controller.ConsoleOf(file.Path) : null;
        if (console is null)
        {
            group.ConsoleMade?.Show(null);
            group.ShowConsole(null);
            return;
        }
        SqlConsoleView view = group.ConsoleMade ?? MakeConsoleView(controller);
        view.Show(console);
        group.ShowConsole(view);
        controller.UsedConsole(console.Path);
    }

    private SqlConsoleView MakeConsoleView(DatabaseController controller)
    {
        SqlConsoleView view = new(() => controller.Sources, console => console.Connection is { } id && controller.Find(id) is { } source ? controller.HistoryOf(source) : [],
            RequestDatabase, new MarkNotice(controller, "ConsoleMarkGone"))
        {
            DatabasesOf = controller.DatabasesOf,
        };
        view.DatabasesWanted += (_, source) =>
        {
            if (WhyNotOpened(source) is null)
            {
                IdeErrors.Observe(controller.LoadDatabasesAsync(source));
            }
        };
        view.FileWanted += (_, console) =>
        {
            if (documents.TryGetValue(console.Path, out OpenDocument? document))
            {
                TakeUnsavedOnceGone(document);
                IdeErrors.Observe(SaveAskingAsync(document));
            }
        };
        view.DatabaseChosen += (_, chosen) =>
        {
            if (controller.SetDatabase(chosen.Console, chosen.Database) is { } why)
            {
                Refuse(why);
                view.Refresh();
            }
        };
        view.HistoryChosen += (_, chosen) => WriteIntoConsole(chosen.Console, SqlConsole.Ended(chosen.Ran.Statement));
        view.ConnectionChosen += (_, chosen) =>
        {
            if (WhyNotConsoleOf(chosen.Console.Path, chosen.Source) is { } other)
            {
                Refuse(other);
                view.Refresh();
            }
            else if (controller.Bind(chosen.Console.Path, chosen.Source) is null)
            {
                view.Refresh();
            }
        };
        view.CommitChosen += (_, chosen) =>
        {
            if (controller.SetManual(chosen.Console, chosen.Manual) is { } why)
            {
                Refuse(why);
            }
        };
        ActionButtons.ShowMarked(view, Actions.Registry);
        return view;
    }

    /// <summary>A console's database and what its connection holds, for its completion and marks (<see cref="SqlAssist"/>); null
    /// for a file of no connection. Opens none.</summary>
    private (DatabaseKind Kind, Task<SqlCatalog?> Catalog)? LiveSql(string path) =>
        database?.ConsoleOf(path) is { Connection: { } id } console && database.Find(id) is { } source ? (source.Kind, database.CatalogOf(console, source)) : null;

    /// <summary>The definition a tab shows: whose, and in which database.</summary>
    private sealed record DdlTab(DatabaseSource Source, string Database, DatabaseObjectRef Target)
    {
        /// <summary>Its connection with the protections it has now; null once it leads to another server or login, where the
        /// definition is not followed.</summary>
        public DatabaseSource? Current(DatabaseController controller) =>
            controller.Find(Source.Id) is { } source && source.GoesAs(Source) ? source : null;
    }

    /// <summary>The definitions shown, each let go with its document.</summary>
    private readonly ConditionalWeakTable<OpenDocument, DdlTab> definitions = [];

    private DdlTab? DefinitionOf(OpenDocument? document) => document is not null && definitions.TryGetValue(document, out DdlTab? tab) ? tab : null;

    /// <summary>The definition an action asked in the editor is about; null where DB Deck asks it, of its own row.</summary>
    private DdlTab? DefinitionOf(ActionContext context) => context.ToolWindow?.Id != ToolWindowIds.Database ? DefinitionOf(ShownFile) : null;

    /// <summary>The connection whose objects a SQL file's names are followed to: a definition's own, or its console's; null
    /// for a file of none. Opens none.</summary>
    private DatabaseSource? SqlSource(OpenDocument document) => database is not { } controller
        || Shell.Languages.Language.ForPath(document.Path) != Shell.Languages.Language.Sql ? null
        : (DefinitionOf(document) is { } tab ? tab.Current(controller)
            : controller.ConsoleOf(document.Path)?.Connection is { } id ? controller.Find(id) : null) is { Engine.SpeaksSql: true } source ? source : null;

    /// <summary>The table, view or routine named at a place of the SQL file shown, read off the window's thread; null for none.</summary>
    private Task<SqlChecks.ObjectName?> SqlObjectAtAsync(TextSnapshot text, int offset, DatabaseSource source, CancellationToken cancel) =>
        BackgroundWork.Run(() => SqlChecks.ObjectAt(text.ToString(), offset, source.Kind), cancel);

    /// <summary>Shows the definition of what the SQL file shown names, read in the database of the file it stands in even
    /// where DB Deck shows another; several of the name are listed for the person to choose from.</summary>
    private async Task ShowSqlDefinitionAsync(OpenDocument document, DatabaseSource source, SqlChecks.ObjectName name, TextSnapshot asked)
    {
        if (database is not { } controller)
        {
            return;
        }
        if (WhyNotOpened(source) is { } why)
        {
            Refuse(why);
            return;
        }
        DdlTab? from = DefinitionOf(document);
        string? chosen = from is null ? controller.ConsoleOf(document.Path)?.Database : null;
        string within = from?.Database ?? DatabaseController.Within(chosen, source).Database;
        if (name.OtherDatabase(within, source.Kind) is { } other)
        {
            // An alter script of the definition must be able to run in that database too, from a fresh console.
            if (other != source.Database && source.Engine.UsingDatabase(other) is null)
            {
                Refuse(Refusals.DefinitionInAnotherDatabase(other));
                return;
            }
            within = other;
        }
        SqlCatalog? catalog = controller.KnownCatalog(source, within);
        bool Current() => ShownFile == document && ReferenceEquals(document.Text.Snapshot, asked) && SqlSource(document)?.OpensAs(source) == true
            && (from is not null || controller.ConsoleOf(document.Path)?.Database == chosen);
        if (await controller.ReadAsync(source, $"Reading {name.Name}'s definition…",
            cancel => DatabaseDdl.MatchesAsync(source.In(within), name, catalog, cancel)) is not { } matches || !Current())
        {
            return;
        }
        if (matches.Count == 0)
        {
            Refuse(Refusals.NoDefinition(name.Name));
            return;
        }
        if (matches.Count == 1)
        {
            await ShowDefinitionAsync(controller, new DdlTab(source, within, matches[0]), Current);
            return;
        }
        if (AgentActs)
        {
            Refuse(Refusals.AsksThePerson);
            return;
        }
        DefinitionsPopup popup = new(matches);
        ShowSearch(popup, popup, picked =>
        {
            if (picked is not null && Current())
            {
                IdeErrors.Observe(ShowDefinitionAsync(controller, new DdlTab(source, within, picked), Current));
            }
        });
    }

    /// <summary>Each open SQL file checked again, its connection's schema read anew or its connection changed.</summary>
    private void CheckConsoleMarks()
    {
        foreach (OpenDocument open in documents.Values.Where(d => d.HoldsText && Shell.Languages.Language.ForPath(d.Path) == Shell.Languages.Language.Sql).ToList())
        {
            IdeErrors.Observe(CheckMarksAsync(open));
        }
    }

    /// <summary>Sign Out: the sign-in Wayfarer keeps for the chosen connection forgotten, its Entra ID account's (every
    /// account's where it names none) or its AWS profile's IAM Identity Center session's, so it asks the person again; the
    /// connections read again, those found through the sign-in going with it, and what came of it said.</summary>
    private async Task SignOutOfCloudAsync()
    {
        if (ChosenConnection() is not { } source || database is not { } controller)
        {
            return;
        }
        string said;
        if (CloudSignIns.SignsInToEntra(source))
        {
            IReadOnlyList<string> forgot = await BackgroundWork.Run(() => AzureSignIn.SignOutAsync(source.SignIn?.Account));
            said = forgot.Count == 0 ? "Wayfarer keeps no Microsoft Entra ID sign-in for this connection's account" : $"Signed out of Microsoft Entra ID as {Plural.Listed(forgot)}: a connection signing in by it asks you to sign in again";
        }
        else if (CloudSignIns.ProfileOf(source) is { } profile && AwsProfiles.IdentityCenterOf(profile) is { } session)
        {
            (bool forgot, bool cliStays) = AwsSso.SignOut(profile, session);
            string own = forgot ? $"Signed out of AWS profile {profile}'s IAM Identity Center session: a connection signing in by it asks you to sign in again" : $"Wayfarer keeps no IAM Identity Center sign-in for AWS profile {profile}";
            said = cliStays ? $"{own}. The AWS CLI's own sign-in to it stays until aws sso logout" : own;
        }
        else
        {
            return;
        }
        await controller.RefreshAsync();
        controller.Tell(said);
    }

    /// <summary>The connection of the explorer's chosen row.</summary>
    private DatabaseSource? ChosenConnection() => databaseExplorer?.Chosen?.Source is { } source ? database?.Find(source.Id) : null;

    /// <summary>The Redis key Set Time to Live acts on: the explorer's key chosen, else the value shown among the editors; its
    /// connection as it stands, opening the key's database.</summary>
    private (DatabaseSource Source, string Key)? ChosenKey() =>
        databaseExplorer?.Chosen is { Table: { } table, Source.Engine.HoldsKeys: true } node && database?.Find(node.Source.Id) is { } source
            ? (source.In(node.Database), table.Name)
        : ShownFile?.DatabaseTable is { } tab && tab.Source.Engine.HoldsKeys ? (tab.Source, tab.Table.Name) : null;

    /// <summary>Set Time to Live: a Redis key's seconds to live asked of the person, its own given first, none taking its
    /// time away; asked first on a production connection; the explorer then reads the key's database again.</summary>
    private async Task ExpireKeyAsync()
    {
        if (ChosenKey() is not { } chosen || database is not { } controller)
        {
            return;
        }
        (DatabaseSource source, string key) = chosen;
        if (await controller.ReadAsync(source, $"Reading {key}'s time to live…", async cancel => (object)(await RedisClient.LifeAsync(source, key, cancel) ?? TimeSpan.Zero))
            is not TimeSpan now)
        {
            return;
        }
        string? asked = await AskNameAsync($"Time to Live of {key} (seconds; none keeps it)",
            now > TimeSpan.Zero ? ((long)Math.Ceiling(now.TotalSeconds)).ToString(CultureInfo.InvariantCulture) : string.Empty,
            text => (text.Trim().Length == 0 || long.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out long seconds)
                && seconds > 0 ? null : Refusals.NoTimeToLive));
        if (asked is null)
        {
            return;
        }
        TimeSpan? life = asked.Trim().Length == 0 ? null : TimeSpan.FromSeconds(long.Parse(asked.Trim(), CultureInfo.InvariantCulture));
        if (source.Mark == DatabaseMark.Production && !await AskProductionAsync("Set Time to Live on Production",
            life is null ? $"{source.Named} is marked production. {key} is kept for good." : $"{source.Named} is marked production. {key} expires in {Durations.Said(life.Value)}.", "Set"))
        {
            return;
        }
        if (await controller.ReadAsync(source, $"Setting {key}'s time to live…", async cancel => (object)await RedisClient.ExpireAsync(source, key, life, cancel)) is bool done)
        {
            if (done)
            {
                controller.Tell($"{key}: {RedisClient.LifeSaid(life)}.");
                // The key's own tab reads it again, its header saying its time to live as it now stands.
                foreach (DatabaseTableTab tab in documents.Values.Select(d => d.DatabaseTable).OfType<DatabaseTableTab>()
                    .Where(t => t.Connection == source.Id && t.Database == source.Database && t.Table.Name == key).ToList())
                {
                    await tab.ReadAgainAsync();
                }
            }
            else
            {
                controller.Refuse(Refusals.KeyGone(key));
            }
            if (databaseExplorer is { } explorer)
            {
                await explorer.ReadAgainAsync(source, source.Database);
            }
        }
    }

    /// <summary>Asks the person whether a connection's login goes where it names now: its server listed over the one the login
    /// belongs to where that is another, then each other thing that changed, as it is and as it was.</summary>
    private Task<bool> AskLoginServerAsync(LoginElsewhere asked)
    {
        (DatabaseSource source, LoginServer now, LoginServer? was, _) = asked;
        // Each server whole, as its name's end says whose it is: the one it would go to strong, the one before muted.
        bool moved = was is not null && !was.SameServer(now);
        List<AskedRow> rows = [new(moved ? "New" : "Server", now.Shown, StyleClasses.Strong)];
        if (moved)
        {
            rows.Add(new("You chose", was!.Shown, StyleClasses.Muted));
        }
        rows.AddRange((was?.Changes(now) ?? []).Select(change => new AskedRow(change.Label, $"{change.Now} (was {change.Was})", null)));
        bool first = source.Shared && was is null;
        if (first)
        {
            // Others wrote it, so all it uses is said, not only its server.
            rows.AddRange(now.Uses.Select(use => new AskedRow(use.Label, use.Now, null)));
        }
        (string title, string question) = first ? ("Connect to This Server?", $"The project shares {source.Named}, and you haven't connected to it before.")
            : was is null ? ("Send Your Sign-In to This Server?", $"You haven't confirmed the server {source.Named} signs in to.")
            : moved ? ("Send Your Sign-In to a Different Server?", $"{source.Named} now points to a different server.")
            : ("Send Your Sign-In After This Change?", $"{source.Named} now signs in another way.");
        return new ConfirmDialog(title, source.SignIn is not { } cloud || LoginServers.IsClouds(source) ? question : DatabaseText.SignInServerNotClouds(question, LoginServers.CloudOf(cloud)),
            first ? "Connect" : "Send Sign-In", detail: FormRows.Asked(rows))
        {
            EnterAgrees = false, PersonsAlone = Refusals.SignInServerByThePerson,
        }.ShowDialog<bool>(OwnedWindows.OfType<DatabaseConnectionDialog>().FirstOrDefault() as Window ?? this);
    }

    private async Task EditDatabaseConnectionAsync(DatabaseSource? original)
    {
        if (Session is not { Root: var folder } current)
        {
            return;
        }
        DatabaseConnectionDialog dialog = new(folder, original, Browse, WhyNotOpened, AskLoginServerAsync);
        if (await dialog.ShowDialog<DatabaseSource?>(this) is not { } source || Session != current)
        {
            return;
        }
        if (original is null)
        {
            database!.Add(source);
        }
        else
        {
            if (!await database!.ReplaceAsync(original, source) || Session != current)
            {
                return;
            }
            DatabaseExplorer.Forget(original);
        }
        ToolDock.Show(ToolWindowIds.Database);
        if (DatabaseExplorer.Rows.FirstOrDefault(r => r.Kind == DatabaseNodeKind.Connection && r.Source.Id == source.Id) is { } root)
        {
            DatabaseExplorer.Choose(root);
            await DatabaseExplorer.ToggleAsync(root);
        }
    }

    /// <summary>Rename Database Connection…: the chosen connection named anew in the naming popup every rename of a name in
    /// place takes, as the connection stands once the name is taken.</summary>
    private Task RenameDatabaseConnectionAsync()
    {
        if (ChosenConnection() is { } source)
        {
            AskName("Rename Database Connection", source.Name, name =>
            {
                if (name.Trim().Length == 0)
                {
                    return "A name is needed";
                }
                if (database?.Find(source.Id) is { } now)
                {
                    database.Replace(now, now with { Name = name.Trim() });
                }
                return null;
            });
        }
        return Task.CompletedTask;
    }

    /// <summary>Shares the chosen connection in the project folder, once the person read what of it is written there.</summary>
    private async Task ShareDatabaseConnectionAsync()
    {
        if (ChosenConnection() is not { } source || database is not { } controller)
        {
            return;
        }
        (string? written, IReadOnlyList<string> stays, string? why) = controller.SharedAs(source);
        if (written is null)
        {
            Refuse(why!);
            return;
        }
        string asked = $"This is written to {SharedConnections.Said}, for everyone who has the project. Your password is never written."
            + (stays.Count > 0 ? $" This also stays yours alone: {string.Join(", ", stays)}." : string.Empty)
            + "\n\nThe connection then comes and goes with that file, as on another branch. Stop Sharing Database Connection takes it out again.";
        if (await new ConfirmDialog("Share Database Connection in Project", asked, "Share", detail: ReadOnlyText(written)).ShowDialog<bool>(this))
        {
            await controller.ShareAsync(source);
        }
    }

    private static TextBox ReadOnlyText(string text) => new() { Name = "SharedConnectionText", Text = text, IsReadOnly = true, AcceptsReturn = true, TextWrapping = Avalonia.Media.TextWrapping.Wrap, MaxHeight = 220 };

    private async Task UnshareDatabaseConnectionAsync()
    {
        if (ChosenConnection() is { } source && database is { } controller && await new ConfirmDialog("Stop Sharing Database Connection",
            $"Take {source.Named} out of {SharedConnections.Said}? You keep it as your own connection. Others lose it once they get the changed file.", "Stop Sharing").ShowDialog<bool>(this))
        {
            await controller.UnshareAsync(source);
        }
    }

    private async Task RemoveDatabaseConnectionAsync()
    {
        if (ChosenConnection() is not { } source)
        {
            return;
        }
        string asked = source.Shared ? $"Remove {source.Named}? It is taken out of {SharedConnections.Said} too, so others lose it once they get the changed file. Your password is taken out of the system's credential store."
            : source.Found is null ? $"Remove {source.Named}? Its password is taken out of the system's credential store." : $"Remove {source.Named}? It is found again as the folder's settings name it.";
        if (await new ConfirmDialog("Remove Database Connection", asked, "Remove") .ShowDialog<bool>(this))
        {
            database!.Remove(source);
        }
    }

    private Task OpenDatabaseTableAsync() =>
        databaseExplorer?.Chosen is { Table: { } table } node ? OpenTableAsync(node.Source, node.Database, table) : Task.CompletedTask;

    /// <summary>Opens a table's rows among the editors, or the tab already showing them.</summary>
    private async Task OpenTableAsync(DatabaseSource source, string within, DatabaseTable table)
    {
        if (database is not { } controller)
        {
            return;
        }
        OpenDocument? existing = documents.Values
            .FirstOrDefault(d => d.DatabaseTable?.Matches(source, within, table) == true);
        if (existing is not null)
        {
            OpenDatabaseTab(existing);
            return;
        }
        DatabaseTableTab tab = new(controller, Actions.Registry.Work, source, within, table, action => RequestDatabase(action), AskProductionAsync, said => StatusText = said, Refuse);
        OpenDatabaseTab(tab.Document);
        await tab.LoadAsync();
    }

    /// <summary>Shows the chosen object's definition, as its database gives it, in a read-only tab of its own, read anew each time.</summary>
    private async Task ShowDdlAsync()
    {
        if (databaseExplorer?.Chosen is not { Target: { } chosen } node || database is not { } controller)
        {
            return;
        }
        // A column's definition is its table's.
        DatabaseObjectRef target = chosen.Kind == DatabaseObjectKind.Column ? chosen with { Kind = DatabaseObjectKind.Table, Name = chosen.Table, Table = string.Empty } : chosen;
        await ShowDefinitionAsync(controller, new DdlTab(node.Source, node.Database, target));
    }

    /// <param name="current">Whether it is still wanted, asked as its text comes; null where it always is.</param>
    private async Task ShowDefinitionAsync(DatabaseController controller, DdlTab tab, Func<bool>? current = null)
    {
        DatabaseSource within = tab.Source.In(tab.Database);
        if (await controller.ReadAsync(tab.Source, $"Reading {tab.Target.ToString()}'s definition…",
            cancel => DatabaseDdl.ReadAsync(within, tab.Target, cancel)) is not { } text || current?.Invoke() == false)
        {
            return;
        }
        string path = DatabaseDdl.CopyOf(tab.Source, tab.Database, tab.Target);
        if (await OpenSqlCopyAsync(path, text, tab.Target.ToString(), current) && documents.GetValueOrDefault(Path.GetFullPath(path)) is { } shown)
        {
            definitions.AddOrUpdate(shown, tab);
        }
    }

    /// <summary>SQL opened whole in a read-only tab from its copy in the state's cache (a definition's, a running program's
    /// command's), written off the window's thread as a file only the person may read, a tab showing the copy read again;
    /// why it was not written or opened said, and false.</summary>
    private async Task<bool> OpenSqlCopyAsync(string path, string text, string what, Func<bool>? current = null)
    {
        try
        {
            await BackgroundWork.Run(() =>
            {
                OwnFiles.Made(Path.GetDirectoryName(path)!);
                OwnFiles.Write(path, text);
            });
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Refuse($"{what} could not be opened: {Failures.Of(error)}");
            return false;
        }
        if (current?.Invoke() == false)
        {
            return false;
        }
        documents.GetValueOrDefault(Path.GetFullPath(path))?.Reload(overUnsaved: true);
        if (current is not null)
        {
            // Followed from a name in the text, so Back returns to it.
            NavigateTo(path, default);
            return true;
        }
        if (OpenSqlFile(path) is { } failed)
        {
            Refuse(failed);
            return false;
        }
        return true;
    }

    /// <summary>Writes a script that makes, changes or drops the chosen object at the end of its connection's console,
    /// chosen there and never run, so the person reads it before running it; one of a definition shown goes into a fresh
    /// console.</summary>
    private async Task ScriptIntoConsoleAsync(DdlScript script, DdlTab? from = null)
    {
        DdlTab? tab = from ?? (databaseExplorer?.Chosen is { Target: { } selected } node ? new DdlTab(node.Source, node.Database, selected) : null);
        if (tab is null || database is not { } controller || tab.Current(controller) is not { } source)
        {
            return;
        }
        DatabaseObjectRef target = tab.Target;
        DatabaseSource within = source.In(tab.Database);
        string writing = script switch
        {
            DdlScript.Create => $"Writing create script of {target.ToString()}…",
            DdlScript.Alter => $"Writing alter script of {target.ToString()}…",
            _ => $"Writing drop script of {target.ToString()}…",
        };
        if (await controller.ReadAsync(source, writing,
            cancel => DatabaseDdl.ScriptAsync(within, target, script, cancel)) is not { } text)
        {
            return;
        }
        await IntoConsoleAsync(source, tab.Database, text, fresh: from is not null);
    }

    /// <summary>Writes a script at the end of a connection's console, opened, chosen there and never run, so the person reads
    /// it before running it: into another database than the connection's after its USE, or a comment saying so.</summary>
    private async Task IntoConsoleAsync(DatabaseSource source, string within, string text, bool fresh = false)
    {
        // Where it was not opened, or the person went on to another file, no other console takes the script.
        if (await OpenSqlConsoleAsync(source, fresh) is not { } shown || ShownFile is not { } file || database?.ConsoleOf(file.Path) != shown || shown.Connection != source.Id)
        {
            return;
        }
        if (fresh && within != source.Database && source.Engine.PicksDatabase)
        {
            // The console, made for the script, is given its database, which a USE run alone would not keep.
            database.SetDatabase(shown, within);
        }
        string elsewhere = within == DatabaseController.Within(shown, source).Database || source.Engine.IsFile ? string.Empty
            : source.Engine.UsingDatabase(within) ?? $"-- Of database {within}, which this console's connection does not open\n";
        WriteIntoConsole(shown, elsewhere + text);
    }

    /// <summary>The database and schema a chosen row stands in: its own, else its connection's database and that database's
    /// usual schema (PostgreSQL's public, SQL Server's dbo, MySQL's the database itself, SQLite's file its one schema).</summary>
    private static (string Database, string Schema) SchemaOf(DatabaseNode node)
    {
        string within = node.Database is { Length: > 0 } named ? named : node.Source.Database;
        string schema = node.Source.Engine.SchemaOf(within) ?? (node.Schema is { Length: > 0 } own ? own : node.Source.Engine.UsualSchema);
        return (within, schema);
    }

    private async Task CopyDiagramAsync(SchemaDiagramTab diagram)
    {
        if (await ClipboardText.CopyAsync(this, DiagramLayout.MermaidOf(diagram.Schema)))
        {
            StatusText = $"Copied the diagram of {Plural.Of(diagram.Schema.Tables.Count, "table")} as a Mermaid entity-relationship diagram";
        }
    }

    /// <summary>Shows the chosen schema's tables and foreign keys as a diagram among the editors, read anew each time.</summary>
    private async Task ShowDiagramAsync()
    {
        if (databaseExplorer?.Chosen is not { } node || database is not { } controller)
        {
            return;
        }
        (string within, string schema) = SchemaOf(node);
        DatabaseSource source = node.Source;
        string named = schema.Length > 0 ? schema : within;
        Func<Task<SchemaShape?>> read = () => controller.ReadAsync(source, $"Reading {named}'s tables…", cancel => SchemaReads.ReadAsync(source.In(within), schema, cancel));
        if (documents.Values.FirstOrDefault(d => d.DatabaseTab is SchemaDiagramTab diagram && diagram.Matches(source, within, source.Engine.NamesSchemas ? schema : string.Empty))
            is { DatabaseTab: SchemaDiagramTab open })
        {
            OpenDatabaseTab(open.Document);
            await open.ReadAgainAsync();
            return;
        }
        if (await read() is not { } shape)
        {
            return;
        }
        string key = DatabaseController.DiagramKey(source, within, shape.Schema);
        SchemaDiagramTab tab = new(source, within, shape, read, table => IdeErrors.Observe(OpenTableAsync(source, within, new DatabaseTable(shape.Schema, table.Name))),
            () => controller.DiagramPlaces(source, within, shape.Schema), places => controller.KeepDiagramPlaces(key, places), action => RequestDatabase(action));
        OpenDatabaseTab(tab.Document);
    }

    /// <summary>Finds the folder's connections again, then reads again what those opened hold: a table made since is listed.</summary>
    private async Task RefreshDatabasesAsync()
    {
        if (database is not { } controller)
        {
            return;
        }
        await controller.RefreshAsync();
        if (databaseExplorer is { } explorer && database == controller)
        {
            await explorer.ReadAgainAsync();
        }
    }

    /// <summary>Compares the chosen schema with one the person picks of the same kind of database, and writes the script that
    /// makes that one as the chosen one is into its connection's console, chosen and never run.</summary>
    private async Task CompareSchemasAsync()
    {
        if (databaseExplorer?.Chosen is not { } node || database is not { } controller)
        {
            return;
        }
        (string within, string schema) = SchemaOf(node);
        DatabaseSource source = node.Source;
        SchemaCompareDialog dialog = new(source, within, schema, [.. controller.Sources.Where(s => s.Kind == source.Kind)]);
        if (await dialog.ShowDialog<SchemaCompareDialog.Answer?>(this) is not { } answer
            || await controller.CompareAsync(source.In(within), schema, answer.Target.In(answer.Database), answer.Schema) is not { Count: > 0 } differences)
        {
            return;
        }
        string from = $"{(schema.Length > 0 && schema != within ? $"{within}.{schema}" : within)} of {source.Named}";
        string to = $"{(answer.Schema.Length > 0 && answer.Schema != answer.Database ? $"{answer.Database}.{answer.Schema}" : answer.Database)} of {answer.Target.Named}";
        await IntoConsoleAsync(answer.Target, answer.Database, SchemaCompare.Script(source.Kind, differences, from, to, answer.Schema));
    }

    /// <summary>Opens the chosen connection's last console, or a fresh one, kept with the folder's state; null where it was not.</summary>
    private async Task<SqlConsole?> OpenSqlConsoleAsync(DatabaseSource? of = null, bool fresh = false)
    {
        if ((of ?? ChosenConnection()) is not { } source || database is not { } controller || await controller.OpenConsoleAsync(source, fresh) is not { } console)
        {
            return null;
        }
        if (OpenSqlFile(console.Path) is { } failed)
        {
            Refuse(failed);
            return null;
        }
        FollowConsole(splits.Active);
        return console;
    }

    /// <summary>Runs the SQL file's chosen statements, or the one the caret stands in, or <paramref name="whole"/> every
    /// statement in turn, against its console's connection, asking which connection where it has none yet, and the
    /// values of their parameters where they have any.</summary>
    private async Task RunSqlAsync(bool whole = false)
    {
        if (await ConsoleToRunAsync() is not ({ } console, { } source, { } controller, { } text, Selection chosen))
        {
            return;
        }
        IReadOnlyList<string> runs = whole ? SqlText.Runs(text, source.Kind)
            : !chosen.IsEmpty ? SqlText.Runs(text[chosen.Start..chosen.End], source.Kind)
            : SqlText.At(text, source.Kind, chosen.Caret) is { } at ? SqlText.Runs(text[at.Start..at.End], source.Kind) : [];
        if (runs.Count == 0)
        {
            Refuse(Refusals.NoSqlStatement);
            return;
        }
        if (splits.Groups.Select(g => g.Console).OfType<SqlConsoleView>().FirstOrDefault(v => v.Console == console && !v.SaysConnection) is { } another)
        {
            another.Refresh();
            string why = Refusals.ConnectionMoved(source.Named);
            console.Ran(console.Results, why);
            Refuse(why);
            return;
        }
        if (splits.Groups.Select(g => g.Console).OfType<SqlConsoleView>().FirstOrDefault(v => v.Console == console && !v.SaysDatabase) is { } elsewhere)
        {
            elsewhere.Refresh();
            string why = Refusals.DatabaseShownOtherwise(source.Database);
            console.Ran(console.Results, why);
            Refuse(why);
            return;
        }
        // A read-only MySQL connection's text is read in the usual mode, its session held to it as it runs (DatabaseClient.RunOnAsync).
        bool usual = source is { Engine: SqlEngine { HasSqlModes: true }, Mark: DatabaseMark.ReadOnly };
        string[] changing = [.. runs.Where(r => SqlText.EffectOf(r, source.Kind, usual) >= SqlEffect.ChangesData)];
        if (changing.Length > 0 && source.Mark == DatabaseMark.ReadOnly)
        {
            console.Ran(console.Results, Refusals.ReadOnlyConnection(source.Named));
            Refuse(Refusals.ReadOnlyConnection(source.Named));
            return;
        }
        bool manual = console.Manual;
        if (!manual && SqlText.Unheld(runs, source.Kind) is { } unheld && !await HoldsAskedAsync(console, controller, runs, unheld, source.Kind))
        {
            return;
        }
        bool production = source.Mark == DatabaseMark.Production;
        (string Said, bool Deletes)? every = changing.Length > 0 && (production || !console.ReachesEveryRow) ? await EveryRowSaidAsync(console, source, controller, runs) : null;
        if (changing.Length > 0 && production)
        {
            string asked = DatabaseText.RunOnProductionAsked(source.Named, changing.Length, string.Join("\n\n", changing.Select(Shortened)));
            if (!await AskProductionAsync("Run on Production", every is null ? asked : $"{asked}\n\n{every.Value.Said}", "Run"))
            {
                console.Ran(console.Results, "Not run.");
                return;
            }
        }
        else if (every is { } reached && !await AskEveryRowAsync(console, source, controller, reached.Said, reached.Deletes))
        {
            console.Ran(console.Results, "Not run.");
            return;
        }
        if (await ValuesAsync(console, runs, source.Kind) is not { } values)
        {
            console.Ran(console.Results, "Not run.");
            return;
        }
        if (!controller.RunsStill(console, source) || manual && !console.Manual && changing.Length > 0)
        {
            string moved = Refusals.ConnectionMoved(source.Named);
            console.Ran(console.Results, moved);
            Refuse(moved);
            return;
        }
        if (splits.Groups.Select(g => g.Console).OfType<SqlConsoleView>().FirstOrDefault(v => v.Console == console && v.SaysManual != console.Manual) is { } otherwise)
        {
            // What the person reads there says whether a statement can be taken back: nothing runs while it is not so.
            otherwise.Refresh();
            string why = Refusals.CommitShownOtherwise(SqlConsoleView.ModeNamed(console.Manual));
            console.Ran(console.Results, why);
            Refuse(why);
            return;
        }
        await controller.RunAsync(console, source, runs, values.Count == 0 ? null : values);

        static string Shortened(string statement) => ContainerSecrets.InSaid(TextCuts.To(statement, 401));
    }

    /// <summary>Asks before a run in automatic commit whose transaction would hold nothing (<see cref="SqlText.Unheld"/>) whether it
    /// goes in manual commit, which the console then stays in, or as it is; true to run it. A lone BEGIN has nothing to run, and a lone ROLLBACK
    /// nothing to take back in either. Never run for an agent, which is told why.</summary>
    private async Task<bool> HoldsAskedAsync(SqlConsole console, DatabaseController controller, IReadOnlyList<string> runs, SqlTransaction unheld, DatabaseKind kind)
    {
        bool begins = unheld == SqlTransaction.Begin;
        bool lone = runs is [string one] && SqlText.TransactionOf(one, kind) is not null;
        string why = begins ? "In auto-commit, a BEGIN without a COMMIT is rolled back when the run ends. Switch to manual commit to keep the transaction open until Commit or Roll Back."
            : lone ? "In auto-commit, each statement commits as it runs, so there is no open transaction to roll back."
            : "In auto-commit, a ROLLBACK without a preceding BEGIN has no transaction to roll back. Switch to manual commit to hold statements in a transaction.";
        if (lone && !begins || !AnswersUnsaved || AgentActs)
        {
            console.Ran(console.Results, why);
            Refuse(why);
            return false;
        }
        string toManual = "Switch to Manual Commit";
        string runInManual = "Run in Manual Commit";
        string runAsItIs = "Run as It Is";
        string? chosen = await new ChoiceDialog("Auto-Commit", why, lone ? [toManual] : [runInManual, runAsItIs], null).ShowDialog<string?>(this);
        if (chosen is null)
        {
            console.Ran(console.Results, "Not run.");
            return false;
        }
        if (chosen == runAsItIs)
        {
            return true;
        }
        if (controller.SetManual(console, true) is { } refused)
        {
            Refuse(refused);
            return false;
        }
        if (lone)
        {
            console.Ran(console.Results, "Switched to manual commit.");
        }
        return !lone;
    }

    /// <summary>The most tables a question names whose every row a run reaches.</summary>
    private const int MostTablesNamed = 5;

    /// <summary>What of a run's statements reaches every row of a table and lasts as it runs, a line each, with the number of
    /// rows where one alone is asked about, it is surely that table's and known at once; null for none: a table with no rows, or
    /// console in manual commit whose run doesn't commit, which Roll Back takes back.</summary>
    private async Task<(string Said, bool Deletes)?> EveryRowSaidAsync(SqlConsole console, DatabaseSource source, DatabaseController controller, IReadOnlyList<string> runs)
    {
        if (console.Manual && !runs.Any(run => SqlText.Commits(run, source.Kind)))
        {
            return null;
        }
        SqlWholeTable[] whole = [.. runs.SelectMany(run => SqlWholeTables.Of(run, source.Kind))];
        // What ran before a statement may change its table, or which one its name means, in a session held from an earlier run too.
        long? rows = whole is [{ Counts: true } one] && runs.Count == 1 && console.Session is null ? await controller.RowsAtOnceAsync(source, one.Named) : null;
        return whole.Length == 0 || rows == 0 ? null : (string.Join("\n", whole.Take(MostTablesNamed).Select(w => w.Said(rows))), whole.All(w => w.Deletes));
    }

    /// <summary>Asks before a console's run reaches every row of a table, Cancel the default; never for an agent. An answer that
    /// is to hold does for the console only if its connection did not change while the dialog stood.</summary>
    private async Task<bool> AskEveryRowAsync(SqlConsole console, DatabaseSource source, DatabaseController controller, string said, bool deletes)
    {
        if (AgentActs)
        {
            return false;
        }
        if (source.Chosen is { } within)
        {
            said = $"{said} It runs in the database {ContainerSecrets.InSaid(within)}.";
        }
        ConfirmDialog dialog = new(DatabaseText.EveryRowTitle(deletes), DatabaseText.EveryRowAsked(said), "Run", lasting: true, notAgainHere: "Don't ask again in this console");
        bool agreed = await dialog.ShowDialog<bool>(this);
        if (agreed && dialog.NotAgain && controller.RunsStill(console, source))
        {
            console.ReachesEveryRow = true;
        }
        return agreed;
    }

    /// <summary>The SQL file Run SQL File runs where it is asked: the Explorer's row (its menu's, or the row chosen while it
    /// has the keys), else the file shown; null where that is no SQL file.</summary>
    private string? SqlFileOf(ActionContext context) => RowOf(context) is { } row
        ? row is { Kind: NodeKind.File, Path: { } path } && SqlConsole.Speaks(Shell.Languages.Language.ForPath(path)) ? path : null
        : ShownSql?.Path;

    /// <summary>Run SQL File: the file opened where it is not shown, then every statement of it run in turn.</summary>
    private async Task RunSqlFileAsync(string? path)
    {
        if (path is null)
        {
            return;
        }
        if (ShownFile is not { } shown || !PathNames.Same(shown.Path, path))
        {
            if (OpenSqlFile(path) is { } failed)
            {
                Refuse(failed);
                return;
            }
            FollowConsole(splits.Active);
        }
        await RunSqlAsync(whole: true);
    }

    /// <summary>Explains the SQL file's statement the caret stands in, or the first chosen, as a plan's tree under it, never
    /// running it, asking its parameters' values where it has any.</summary>
    private async Task ExplainSqlAsync()
    {
        if (await ConsoleToRunAsync() is not ({ } console, { } source, { } controller, { } text, Selection chosen))
        {
            return;
        }
        (int Start, int End)? at = SqlText.At(text, source.Kind, chosen.IsEmpty ? chosen.Caret : chosen.Start);
        string? statement = at is { } found ? SqlText.Runs(text[found.Start..found.End], source.Kind).FirstOrDefault() : null;
        if (statement is null || !SqlPlans.Explains(statement, source.Kind))
        {
            Refuse(statement is null ? Refusals.NoSqlStatement : Refusals.NoPlan);
            return;
        }
        if (await ValuesAsync(console, [statement], source.Kind) is not { } values)
        {
            return;
        }
        await controller.ExplainAsync(console, source, statement, values.Count == 0 ? null : values);
    }

    /// <summary>The values of what runs' parameters, asked of the person; empty where it has none, null where the person
    /// cancelled.</summary>
    private async Task<IReadOnlyDictionary<string, string>?> ValuesAsync(SqlConsole console, IReadOnlyList<string> runs, DatabaseKind kind) =>
        SqlParameters.Asked(SqlParameters.Of(runs, kind)) is { Count: > 0 } asked ? await AskParametersAsync(console, asked, runs.Count) : new Dictionary<string, string>();

    /// <summary>Why a file may not run against a connection (<see cref="SqlConsole.RunsOn"/>).</summary>
    private static string? WhyNotConsoleOf(string path, DatabaseSource source) =>
        SqlConsole.RunsOn(path, source.Kind) ? null
            : Refusals.ConsoleOfAnother(Shell.Languages.Language.ForPath(path).Name, source.Engine.Title);

    /// <summary>The SQL file shown as a console and its connection, asking which connection where it has none yet, with the
    /// file's text and its editor's selection; null where none is chosen or it may not be opened, said.</summary>
    private async Task<(SqlConsole Console, DatabaseSource Source, DatabaseController Controller, string Text, Selection Chosen)?> ConsoleToRunAsync()
    {
        if (ShownSql is not { } file || database is not { } controller)
        {
            return null;
        }
        SqlConsole? console = controller.ConsoleOf(file.Path);
        if (console?.Connection is not { } id || controller.Find(id) is not { } bound || WhyNotConsoleOf(file.Path, bound) is not null)
        {
            IReadOnlyList<DatabaseSource> sources = [.. controller.Sources.Where(s => WhyNotConsoleOf(file.Path, s) is null)];
            if (sources.Count == 0)
            {
                Refuse(Refusals.NoDatabaseConnection);
                return null;
            }
            string[] labels = [.. sources.Select(s => s.Choice)];
            TextSnapshot before = file.Text.Snapshot;
            Selection selection = Editor.Selections.Primary;
            string? name = await new ChoiceDialog("Run Statement", $"Which database does {file.Name} run against?", labels, null).ShowDialog<string?>(this);
            if (closing || closed || database != controller || ShownSql != file ||
                file.Text.Snapshot != before || !selection.Equals(Editor.Selections.Primary))
            {
                return null;
            }
            if (name is null || Array.IndexOf(labels, name) is not (>= 0 and int at))
            {
                return null;
            }
            if (controller.Find(sources[at].Id) is not { } chosen || !chosen.GoesAs(sources[at]))
            {
                Refuse(Refusals.ConnectionMoved(sources[at].Named));
                return null;
            }
            if (controller.Bind(file.Path, chosen) is not { } picked)
            {
                return null;
            }
            console = picked;
            FollowConsole(splits.Active);
        }
        DatabaseSource opening = controller.Find(console.Connection!.Value)!;
        if (WhyNotOpened(opening) is { } why)
        {
            Refuse(why);
            return null;
        }
        DatabaseSource source = DatabaseController.Within(console, opening);
        CodeEditor editor = Editor;
        return (console, source, controller, editor.Document.Snapshot.ToString(), editor.Selections.Primary);
    }

    /// <summary>Asks the values of a run's parameters, each given the value the console last gave it, and keeps them for
    /// the console; null where the person cancelled, or an agent asked, which the person alone answers.</summary>
    private async Task<IReadOnlyDictionary<string, string>?> AskParametersAsync(SqlConsole console, IReadOnlyList<string> asked, int statements)
    {
        if (AgentActs || database is not { } controller)
        {
            Refuse(Refusals.AsksThePerson);
            return null;
        }
        IReadOnlyDictionary<string, string> last = controller.ParametersOf(console);
        StackPanel rows = new() { Spacing = FormRows.Between };
        FormRows.Scope(rows);
        List<(string Name, TextBox Box)> boxes = [];
        foreach (string name in asked)
        {
            TextBox box = new() { Name = $"SqlParameter{boxes.Count.ToString(CultureInfo.InvariantCulture)}", Text = last.GetValueOrDefault(name, string.Empty) };
            boxes.Add((name, box));
            rows.Children.Add(FormRows.Of(name, box));
        }
        ConfirmDialog dialog = new("Run with Parameters", DatabaseText.ParametersAsked(statements, asked.Count), "Run", detail: rows, lasting: false);
        if (!await dialog.ShowDialog<bool>(this))
        {
            return null;
        }
        Dictionary<string, string> values = boxes.ToDictionary(b => b.Name, b => b.Box.Text ?? string.Empty, StringComparer.Ordinal);
        controller.KeepParameters(console, values);
        return values;
    }

    /// <summary>What Export Data writes, by where it is asked: a table or view DB Deck chooses (while it has the
    /// keys, or nothing else is shown), the table shown, or the console's result shown.</summary>
    private sealed record ExportFrom(DatabaseNode? Node, DatabaseTableTab? Table, SqlConsoleView? Console);

    /// <summary>The choice the last export of the window made, which the next one offers again.</summary>
    private ExportChoice? lastExport;

    private ExportFrom? ExportOf(ActionContext context)
    {
        DatabaseNode? chosen = databaseExplorer?.Chosen is { Table: not null } node ? node : null;
        if (context.ToolWindow?.Id == ToolWindowIds.Database && chosen is not null)
        {
            return new ExportFrom(chosen, null, null);
        }
        if (ShownFile?.DatabaseTable is { } table)
        {
            return new ExportFrom(null, table, null);
        }
        if (ShownSql is not null && splits.Active.Console is { ChosenResult: not null, Console.RanOn: not null } console)
        {
            return new ExportFrom(null, null, console);
        }
        return chosen is null ? null : new ExportFrom(chosen, null, null);
    }

    private string? WhyNotExport(ActionContext context) => ExportOf(context) switch
    {
        null => Refusals.NothingToExport,
        { Table: { } table } => !table.Source.Engine.SpeaksSql ? Refusals.NotSql(table.Source.Engine.Title)
            : table.Exported() is null ? Refusals.DatabaseBusy : null,
        { Node: { } node } => !node.Source.Engine.SpeaksSql ? Refusals.NotSql(node.Source.Engine.Title)
            : WhyNotOpened(node.Source) ?? (database?.Busy == true ? Refusals.DatabaseBusy : null),
        { Console.Console.RanOn: { } ranOn } => database?.Find(ranOn.Id) is { } source ? WhyNotOpened(source) : Refusals.NoDatabaseConnection,
        _ => null,
    };

    /// <summary>Export Data: what it writes asked of the person with the format and file (<see cref="DatabaseExportDialog"/>),
    /// then written there row by row (<see cref="DatabaseController.ExportAsync"/>), once the file may be written.</summary>
    private async Task ExportDataAsync(ActionContext context)
    {
        TakeTyped();
        if (ExportOf(context) is not { } from || database is not { } controller || Session?.Root is not { } folder)
        {
            return;
        }
        ExportSource? source = null;
        string stem = "result";
        if (from.Node is { Table: { } table } node)
        {
            DatabaseSource within = node.Source.In(node.Database);
            if (await controller.ReadAsync(node.Source, $"Reading {table.ToString()}…", cancel => DatabaseClient.SchemaAsync(within, table, cancel)) is not { } schema)
            {
                return;
            }
            (string sql, List<(string Name, object? Value)> parameters) = DatabaseClient.Selecting(within, schema, null, null);
            source = new ExportSource(within, table.ToString(), new InsertTarget(within.Kind, DatabaseClient.Full(within, table)))
            {
                Sql = sql,
                Parameters = parameters,
                Said = $"Writes every row of {table.ToString()} to a file, reading them from {within.Named} a row at a time.",
            };
            stem = table.Name;
        }
        else if (from.Table is { } shown)
        {
            source = shown.Exported();
            stem = shown.Table.Name;
        }
        else if (from.Console is { ChosenResult: { } result, Console: { RanOn: { } ranOn } console })
        {
            source = Exported(console, ranOn, result.Result, result.Rows, result.Title);
            stem = source.Into.Table == "result" ? "result" : string.Concat(source.Into.Table.Where(c => c is not ('"' or '`' or '[' or ']')));
        }
        if (source is null)
        {
            return;
        }
        if (await new DatabaseExportDialog(source, folder, stem, lastExport).ShowDialog<ExportChoice?>(this) is not { } choice)
        {
            return;
        }
        lastExport = choice;
        await controller.ExportAsync(source, choice, async fill =>
        {
            // Written whole beside it, then put in its place, off the window's thread.
            await BackgroundWork.Run(() => FileText.WriteAsync(choice.Path, RowExport.Encoding, fill, (_, put) =>
            {
                put(null);
                return Task.CompletedTask;
            }));
            return null;
        });

        // A result read whole is written as held; one cut short is run again where its statement only reads and its connection opens what it did.
        ExportSource Exported(SqlConsole console, DatabaseSource ran, SqlResult run, DatabaseRows rows, string title)
        {
            DatabaseSource connection = run.Within is { } moved && moved != ran.Chosen ? DatabaseController.Within(moved, ran) : ran;
            bool again = rows.More && SqlText.EffectOf(run.Statement, connection.Kind) == SqlEffect.Reads
                && controller.Find(connection.Id) is { } now && DatabaseController.Within(connection.Chosen, now).GoesAs(connection);
            bool asks = SqlParameters.Of([run.Statement], connection.Kind)[0].Count > 0;
            string said = !rows.More ? $"Writes the {Plural.Of(rows.RowCount, "row")} of {title} to a file."
                : again ? $"Writes every row its statement returns to a file, running it again on {connection.Named}: {ContainerSecrets.InSaid(Shortened(run.Statement))}"
                : $"Writes the first {Plural.Of(rows.RowCount, "row")} {title} holds to a file: its statement changes data, so it is not run again.";
            return new ExportSource(connection, title, rows.Into ?? new InsertTarget(connection.Kind, SqlInserts.TableOf(run.Statement, connection.Kind)))
            {
                Sql = run.Statement,
                Held = again ? null : rows,
                Values = again && asks ? controller.ParametersOf(console) : null,
                Said = said,
            };
        }

        static string Shortened(string statement) => TextCuts.To(statement, 201);
    }

    /// <summary>Where Import Data writes, by where it is asked: the table shown (unless DB Deck has the keys), else
    /// the database of the window's chosen row, into its table or schema where it is one or under one.</summary>
    private sealed record ImportTo(DatabaseSource Source, string Database, string Schema, DatabaseTable? Table);

    private ImportTo? ImportOf(ActionContext context)
    {
        if (context.ToolWindow?.Id != ToolWindowIds.Database && ShownFile?.DatabaseTable is { } shown && database?.Find(shown.Connection) is { } connection)
        {
            return new ImportTo(connection, shown.Database, shown.Table.Schema, shown.Table);
        }
        return databaseExplorer?.Chosen is { Kind: not DatabaseNodeKind.Note } node && database?.Find(node.Source.Id) is { } source
            ? new ImportTo(source, node.Database, node.Schema, node.Kind == DatabaseNodeKind.Table ? node.Table : null) : null;
    }

    private string? WhyNotImport(ActionContext context) => ImportOf(context) is not { } to ? Refusals.NothingToImportInto
        : DatabaseController.WhyNotImport(to.Source) ?? WhyNotOpened(to.Source) ?? (database?.Busy == true ? Refusals.DatabaseBusy : null);

    /// <summary>Import Data: the database's tables read, the file, the table and the columns asked of the person
    /// (<see cref="DatabaseImportDialog"/>), asking first on a production connection, then the rows written
    /// (<see cref="DatabaseController.ImportAsync"/>), the tree reading a new table and a tab of the table its rows again.</summary>
    private async Task ImportDataAsync(ActionContext context)
    {
        if (ImportOf(context) is not { } to || database is not { } controller || Session?.Root is not { } folder)
        {
            return;
        }
        DatabaseSource within = to.Source.In(to.Database);
        if (await controller.ReadAsync(to.Source, $"Reading {to.Database}'s tables…", cancel => DatabaseClient.TablesAsync(within, cancel)) is not { } tables)
        {
            return;
        }
        DatabaseImportDialog dialog = new(within.Kind, folder, to.Schema, tables, to.Table,
            (table, cancel) => BackgroundWork.Run(() => DatabaseClient.SchemaAsync(within, table, cancel), cancel),
            path => documents.TryGetValue(PathNames.Canonical(path), out OpenDocument? open) && open.HoldsText ? open.Encoding : null);
        if (await dialog.ShowDialog<ImportChoice?>(this) is not { } choice)
        {
            return;
        }
        string file = Path.GetFileName(choice.File.Path);
        if (to.Source.Mark == DatabaseMark.Production && !await AskProductionAsync("Import into Production",
            (choice.Made ? (Func<string, string, string, string>)DatabaseText.ImportOnProductionNewAsked : DatabaseText.ImportOnProductionAsked)(to.Source.Named, file, choice.Table.ToString()),
            "Import"))
        {
            return;
        }
        if (await controller.ImportAsync(within, choice) is not null)
        {
            return;
        }
        if (choice.Made)
        {
            await DatabaseExplorer.ReadAgainAsync(to.Source, to.Database);
        }
        foreach (DatabaseTableTab tab in documents.Values.Select(d => d.DatabaseTable).OfType<DatabaseTableTab>()
            .Where(t => t.Connection == to.Source.Id && t.Database == to.Database && t.Table == choice.Table && t.Edits.IsEmpty))
        {
            await tab.ReadAgainAsync();
        }
    }

    /// <summary>Writes a statement at the end of a console's file shown, on a line of its own, chosen there and not run.</summary>
    private void WriteIntoConsole(SqlConsole console, string statement)
    {
        if (ShownFile is not { } file || !PathNames.Same(file.Path, console.Path))
        {
            return;
        }
        CodeEditor editor = Editor;
        string now = editor.Document.Snapshot.ToString();
        string lead = now.Length == 0 ? string.Empty : now.EndsWith('\n') ? "\n" : "\n\n";
        int start = now.Length + lead.Length;
        editor.Focus();
        editor.ApplyEdits([new TextEdit(now.Length, 0, lead + statement)], SelectionSet.Single(new Selection(start, start + statement.TrimEnd().Length)));
    }

    /// <summary>Asks before a change on a connection marked production, Cancel taking Enter so no stray key runs it; never
    /// for an agent, which may not change a production database.</summary>
    private async Task<bool> AskProductionAsync(string title, string question, string yes) =>
        !AgentActs && await new ConfirmDialog(title, question, yes) .ShowDialog<bool>(this);

    /// <summary>Marks a connection, one to be read-only once its consoles' open transactions, whose sessions could still write, are ended as the person says; left
    /// as it was where that is called off or one could not end.</summary>
    private async Task MarkAsync(DatabaseController controller, DatabaseSource source, DatabaseMark mark)
    {
        SqlConsole[] open = [.. controller.OpenTransactions.Where(c => mark == DatabaseMark.ReadOnly && c.Connection == source.Id)];
        if (open.Length > 0)
        {
            if (!AnswersUnsaved || AgentActs)
            {
                Refuse(Refusals.TransactionOpen);
                return;
            }
            string held = Plural.Listed([.. open.Select(c => $"the transaction open in {ContainerSecrets.InSaid(Path.GetFileName(c.Path))}")]);
            string? chosen = await new ChoiceDialog("Mark Read-Only",
                $"{source.Named} still has {held}, whose session could write. Commit or roll back before marking it read-only?",
                ["Commit", "Roll Back"], null).ShowDialog<string?>(this);
            if (chosen is null)
            {
                return;
            }
            foreach (SqlConsole console in open)
            {
                if (!await controller.EndTransactionAsync(console, commit: chosen == "Commit") || console.InTransaction)
                {
                    return;
                }
            }
        }
        controller.SetMark(source, mark);
    }

    /// <summary>A console's text is unsaved once its file is gone, for the person's Save to write it, changed or not.</summary>
    private void TakeUnsavedOnceGone(OpenDocument document)
    {
        if (SavesGone(document))
        {
            document.Text.MarkUnsaved();
        }
    }

    /// <summary>Whether Save writes a file with no changes, as the console it shows has lost it.</summary>
    private bool SavesGone(OpenDocument? shown) => shown is { HoldsText: true, Document.IsModified: false } file && database?.ConsoleOf(file.Path) is { FileGone: true };

    private void FollowConsoles(string from, string to)
    {
        if (database?.FollowMove(from, to) == true)
        {
            splits.ForEachGroup(group => group.Console?.Refresh());
        }
    }

    /// <summary>Whether leaving the folder asks first about what it holds of its databases unwritten: a table's changes not
    /// submitted, a console's transaction open, an import, an export or a running statement under way, and a person there to answer.</summary>
    private bool AsksOfDatabase => AnswersUnsaved && database is { } controller
        && (controller.Moving.Count > 0 || controller.StopsLosing.Count > 0 || PendingTables().Count > 0 || controller.OpenTransactions.Count > 0);

    /// <summary>Asks, <paramref name="leaving"/> the folder, whether to stop its import, export and running statements under way, and waits for
    /// their end: true to go on, false for Cancel, which is the default.</summary>
    private async Task<bool> DatabaseWorkAskedAsync(string leaving)
    {
        ProjectSession? asked = Session;
        IReadOnlyList<Working> under = database?.Moving ?? [];
        IReadOnlyList<SqlConsole> running = database?.StopsLosing ?? [];
        if (under.Count == 0 && running.Count == 0)
        {
            return true;
        }
        string named = Plural.Listed([.. under.Select(work => work.Id == AppActions.DatabaseImport ? "the import" : "the export"),
            .. running.Select(c => $"the statement running in {ContainerSecrets.InSaid(Path.GetFileName(c.Path))}")]);
        int count = under.Count + running.Count;
        string text = $"{char.ToUpperInvariant(named[0])}{named[1..]} {(count == 1 ? "is" : "are")} still under way, and would be stopped {leaving}.\n\nAn import stopped writes no rows, and an export stopped leaves its file as it was.";
        if (!await new ConfirmDialog("Database Work Under Way", text, count == 1 ? "Stop It" : "Stop Them").ShowDialog<bool>(this) || Session != asked)
        {
            return false;
        }
        Task<bool[]> consoles = Task.WhenAll(running.Select(c => c.StoppedAsync()));
        foreach (Working work in under)
        {
            work.Cancel();
        }
        await Task.WhenAll(under.Select(work => work.Ended));
        // A transaction its database took back with the statement stopped is the person's to read of first.
        return (await consoles).All(kept => kept) && Session == asked;
    }

    private List<DatabaseTableTab> PendingTables() => [.. documents.Values.Select(d => d.DatabaseTable).OfType<DatabaseTableTab>().Where(t => !t.Edits.IsEmpty)];

    /// <summary>Asks, <paramref name="leaving"/> the folder, whether to submit its tables' changes and commit its consoles'
    /// transactions, or discard and roll them back: true to go on once that is done, false for Cancel or a write refused
    /// (said where it was refused); what is under way is asked about first (<see cref="DatabaseWorkAskedAsync"/>).</summary>
    private async Task<bool> DatabaseAskedAsync(string leaving)
    {
        if (!await DatabaseWorkAskedAsync(leaving))
        {
            return false;
        }
        ProjectSession? asked = Session;
        List<DatabaseTableTab> tables = PendingTables();
        IReadOnlyList<SqlConsole> consoles = database?.OpenTransactions ?? [];
        if (tables.Count == 0 && consoles.Count == 0)
        {
            return true;
        }
        string held = Plural.Listed([.. tables.Select(t => $"{ContainerSecrets.InSaid(t.Table.ToString())}'s {t.Edits.Counted(t.Noun)}"),
            .. consoles.Select(c => $"the transaction open in {ContainerSecrets.InSaid(Path.GetFileName(c.Path))}")]);
        string? answer = await new ChoiceDialog("Database Changes Not Written", $"{held} would be lost {leaving}.\n\nWrite and Commit submits the tables' changes and commits the transactions; Discard drops the changes and rolls the transactions back.",
            ["Write and Commit", "Discard"], null).ShowDialog<string?>(this);
        if (answer is null || Session != asked || database is not { } controller)
        {
            return false;
        }
        bool write = answer == "Write and Commit";
        foreach (DatabaseTableTab table in tables)
        {
            if (write)
            {
                await table.SubmitAsync();
            }
            else
            {
                table.Discard();
            }
        }
        bool ended = true;
        foreach (SqlConsole console in consoles)
        {
            // A commit that failed lost its transaction's changes: the person stays at what it said.
            ended &= await controller.EndTransactionAsync(console, write);
        }
        return ended && Session == asked && tables.All(t => t.Edits.IsEmpty) && consoles.All(c => !c.InTransaction);
    }

    /// <summary>Asks before a tab that holds what its close would lose (a table's changes not submitted, a console's open
    /// transaction) closes, closing it once answered, as leaving the folder asks (<see cref="DatabaseAskedAsync"/>); false
    /// where the tab may close now, a console letting go of its connection as it does.</summary>
    private bool AsksBeforeClosingDatabase(EditorGroup group, OpenDocument document)
    {
        if (database is not { } controller)
        {
            return false;
        }
        // Nobody is at a headless window to answer: what the tab holds goes with it.
        bool asks = AnswersUnsaved;
        if (asks && document.DatabaseTable is { Edits.IsEmpty: false } table)
        {
            IdeErrors.Observe(CloseTableAsync(group, document, table));
            return true;
        }
        // One renamed to a file that is no console's holds its transaction still.
        if (controller.ConsoleOf(document.Path) is { } console)
        {
            if (asks && (console.InTransaction || console.StopLoses is not null))
            {
                IdeErrors.Observe(CloseConsoleAsync(group, document, console));
                return true;
            }
            controller.Close(console);
        }
        return false;
    }

    private async Task CloseTableAsync(EditorGroup group, OpenDocument document, DatabaseTableTab table)
    {
        string? chosen = await new ChoiceDialog("Close Table", $"{table.Table.ToString()} has changes not yet written: {table.Edits.Counted(table.Noun)}. Submit them before it closes, or discard them?",
            ["Submit", "Discard"], null).ShowDialog<string?>(this);
        if (chosen == "Submit")
        {
            await table.SubmitAsync();
        }
        else if (chosen == "Discard")
        {
            table.Discard();
        }
        if (chosen is not null && table.Edits.IsEmpty && group.Tabs.Has(document))
        {
            CloseTab(group, document);
        }
    }

    private async Task CloseConsoleAsync(EditorGroup group, OpenDocument document, SqlConsole console)
    {
        if (await EndAskedAsync(console) && group.Tabs.Has(document))
        {
            CloseTab(group, document);
        }
    }

    /// <summary>Asks whether a console about to close commits its open transaction or rolls it back, a statement running in it stopped first: true once
    /// it ended, false for Cancel or where it could not, said.</summary>
    private async Task<bool> EndAskedAsync(SqlConsole console)
    {
        string named = Path.GetFileName(console.Path);
        bool running = console.StopLoses is not null;
        string commit = running ? "Stop and Commit" : "Commit";
        string rollback = running ? "Stop and Roll Back" : "Roll Back";
        string stopAndGoOn = "Stop and Close";
        string question = !running ? $"A transaction is open in {named}. Commit it or roll it back before the console closes?"
            : console.InTransaction ? $"A statement is running in {named} and a transaction is open. Stop it, then commit or roll back the transaction?"
            : $"A statement is running in {named}. Stop it before the console closes?";
        string? chosen = await new ChoiceDialog("Close Console", question,
            running && !console.InTransaction ? [stopAndGoOn] : [commit, rollback], null).ShowDialog<string?>(this);
        if (chosen is null || !await console.StoppedAsync() && chosen == commit)
        {
            return false;
        }
        return database is { } controller && await controller.EndTransactionAsync(console, commit: chosen == commit) && !console.InTransaction;
    }

    /// <summary>Asks about each open transaction of the consoles at or under paths about to be deleted, as their tabs' close would: null once all ended, else
    /// why the paths stay, one left open or nobody there to ask.</summary>
    private async Task<string?> TransactionsEndedAsync(IReadOnlyList<string> paths)
    {
        foreach (SqlConsole console in (database?.OpenTransactions ?? []).Where(c => paths.Any(path => PathNames.Within(c.Path, path))).ToList())
        {
            if (!AnswersUnsaved || AgentActs || !await EndAskedAsync(console))
            {
                return $"{Path.GetFileName(console.Path)} has an open transaction";
            }
        }
        return null;
    }

    /// <summary>A connection listed in DB Deck chosen, and its row opened as a click would; why not once refused, said.</summary>
    private async Task<string?> OpenConnectionRowAsync(DatabaseSource source)
    {
        DatabaseNode? row = DatabaseExplorer.Rows.FirstOrDefault(r => r.Kind == DatabaseNodeKind.Connection && r.Source.Id == source.Id);
        if (row is not null)
        {
            DatabaseExplorer.Choose(row);
        }
        if (WhyNotOpened(source) is { } why)
        {
            Refuse(why);
            return why;
        }
        if (row is { IsExpanded: false })
        {
            await DatabaseExplorer.ToggleAsync(row);
        }
        return null;
    }

    /// <summary>Whether a file opened from the Project window may be a database file of the open folder,
    /// which DB Deck shows (<see cref="ShowDatabaseFileAsync"/>), its header read first.</summary>
    private bool MayShowInDatabase(string file) => database is not null && Session?.Root is { } folder && PathNames.IsUnder(file, folder)
        && DatabaseFiles.MayBe(PathNames.Below(file, folder));

    /// <summary>A file of the folder opened whole shown in DB Deck where a connection listed opens it or its header says it is
    /// a database (else in the editor, as any other file): the connection that opens it chosen, a configuration's where one
    /// names it, else the folder's own, and opened down to its tables, as a click on each row would; why not, said.</summary>
    internal async Task ShowDatabaseFileAsync(string file)
    {
        ProjectSession? asked = Session;
        DatabaseController controller = Database;
        DatabaseKind? kind = controller.Opening(file)?.Kind ?? await BackgroundWork.Run(() => DatabaseFiles.KindOf(file));
        if (Session != asked || Session?.Root is not { } folder)
        {
            return;
        }
        if (kind is not { } read)
        {
            OpenWhole(file);
            return;
        }
        ToolDock.Show(ToolWindowIds.Database);
        await DatabasesFoundAsync();
        if (Session != asked)
        {
            return;
        }
        DatabaseSource source = controller.Opening(file) ?? controller.Use(DatabaseFiles.Source(folder, file, read), lasting: false);
        if (await OpenConnectionRowAsync(source) is not null
            || DatabaseExplorer.Rows.FirstOrDefault(r => r.Kind == DatabaseNodeKind.Connection && r.Source.Id == source.Id) is not { IsExpanded: true } row)
        {
            return;
        }
        // A DuckDB file's tables stand in its schema, the one beside the folder's files; SQLite's under the file itself.
        DatabaseNode within = row.Children?.FirstOrDefault(c => c.Kind == DatabaseNodeKind.Schema && c.Schema != DuckDbFiles.Schema) ?? row;
        foreach (DatabaseNode? down in (DatabaseNode?[])[within == row ? null : within, within.Children?.FirstOrDefault(c => c.Kind == DatabaseNodeKind.Group && c.Said == "Tables")])
        {
            if (down is { IsExpanded: false })
            {
                await DatabaseExplorer.ToggleAsync(down);
            }
        }
        if (DatabaseExplorer.Rows.Contains(row))
        {
            DatabaseExplorer.Choose(row);
        }
    }

    /// <summary>Reformat Code on the SQL or CQL file shown: the statements chosen, else every one, laid out by its connection's
    /// database, as one undo step.</summary>
    private async Task ReformatSqlAsync(OpenDocument file)
    {
        if (file.ReadOnlyWhy is { } readOnly)
        {
            Refuse(readOnly);
            return;
        }
        TextSnapshot asked = file.Text.Snapshot;
        Selection chosen = Editor.Selections.Primary;
        TextRange? within = chosen.IsEmpty ? null : chosen.Range;
        SqlFormatOptions options = new(file.Indentation.Options);
        DatabaseKind kind = LiveSql(file.Path)?.Kind ?? (Shell.Languages.Language.ForPath(file.Path) == Shell.Languages.Language.Cql ? DatabaseKind.Cassandra : DatabaseKind.Sqlite);
        TextEdit? edit = await BackgroundWork.Run(() => SqlAssist.Format(asked.ToString(), file.Text.LineEnding, within, kind, options));
        if (!ReferenceEquals(file.Text.Snapshot, asked) || ShownFile != file)
        {
            StatusText = $"Reformat Code was not applied: {file.Name} changed meanwhile";
        }
        else if (edit is not { } laid)
        {
            StatusText = $"{file.Name} is laid out already";
        }
        else
        {
            SelectionSet carets = Editor.Selections;
            Editor.ApplyEdits([laid], TextEditing.MapThrough(carets, [laid]).Clamp(asked.Length + laid.Text.Length - laid.Length));
            StatusText = $"{file.Name} was reformatted";
        }
    }

    /// <summary>The keys a console and a table take for their own actions, which the keymap gives the editor's
    /// (<see cref="AppActions.KeysIn"/>): Run Statement in a query's text; Submit, Add Row, Delete Rows, Undo and Redo over a
    /// table's cells.</summary>
    private void HearDatabaseKeys(object? sender, KeyEventArgs e)
    {
        if (e.Handled || FirstStart is not null)
        {
            return;
        }
        if (ShownSql is not null && Editor.IsKeyboardFocusWithin)
        {
            e.Handled = AppActions.Presses(AppActions.DatabaseRun, e) && Actions.TryExecute(AppActions.DatabaseRun);
            return;
        }
        if (ShownFile?.DatabaseTable is not { } table)
        {
            return;
        }
        IInputElement? focused = FocusManager?.GetFocusedElement();
        if ((focused as Avalonia.Visual)?.FindAncestorOfType<CellGrid>(includeSelf: true) is not { } cells)
        {
            return;
        }
        if (cells != focused)
        {
            // A cell being written takes Submit's keys alone, committing what was typed before submitting.
            if (AppActions.Presses(AppActions.DatabaseSubmit, e))
            {
                cells.TakeTyped();
                RequestDatabase(AppActions.DatabaseSubmit);
                e.Handled = true;
            }
            return;
        }
        foreach (string action in (string[])[AppActions.DatabaseSubmit, AppActions.DatabaseAddRow, AppActions.DatabaseDeleteRows])
        {
            if (AppActions.Presses(action, e))
            {
                RequestDatabase(action);
                e.Handled = true;
                return;
            }
        }
        foreach ((string action, bool redo) in new[] { (Passenger.Editor.EditorActions.Undo, false), (Passenger.Editor.EditorActions.Redo, true) })
        {
            if (AppActions.Presses(action, e))
            {
                if (table.WhyNotStep(redo) is { } why)
                {
                    Refuse(why);
                }
                else
                {
                    table.Step(redo);
                }
                e.Handled = true;
                return;
            }
        }
    }

    /// <summary>Ends once the folder's connections are found as the folder now stands: found first where they never were, or
    /// again where what runs changed since, shown or not (an agent's read, another window's ask).</summary>
    internal async Task DatabasesFoundAsync()
    {
        DatabaseController controller = Database;
        await controller.Idle;
        if (Session is not null && (!controller.Discovered || databasesMoved))
        {
            databasesMoved = false;
            await controller.RefreshAsync();
        }
        await controller.Idle;
    }

    /// <summary>Whether files the connections are found in changed since they were last found.</summary>
    private bool databasesMoved;

    /// <summary>DB Deck follows the folder now open: its connections kept for it are taken in, those its files name found once
    /// its window shows.</summary>
    private void BindDatabase(ProjectSession next)
    {
        LetGoOfDatabaseState();
        definitions.Clear();
        string stateRoot = KeptStateRoot ?? StateStore.DefaultRoot;
        database?.Bind(next, stateRoot);
        databasesMoved = false;
        if (EditorApplication.State is { } state)
        {
            databaseHeld = next.Root;
            database?.Keep(state.Hold(next.Root).Database, state.DatabaseLogins);
        }
        UiThread.Post(DiscoverDatabasesIfShown);
    }

    /// <summary>DB Deck lists no connection: the folder closed.</summary>
    private void UnbindDatabase()
    {
        LetGoOfDatabaseState();
        definitions.Clear();
        database?.Unbind();
        databasesMoved = false;
    }

    private void LetGoOfDatabaseState()
    {
        if (databaseHeld is { } held)
        {
            databaseHeld = null;
            EditorApplication.State?.LetGo(held);
        }
    }

    /// <summary>What DB Deck found its connections in may have changed: found again now, quietly, where its window shows (first
    /// found where they never were), else once it shows or an agent asks.</summary>
    private void DatabasesMayHaveMoved()
    {
        if (Session is null || database is not { } controller)
        {
            return;
        }
        if (ToolDock.IsShown(ToolWindowIds.Database))
        {
            if (!controller.Follow())
            {
                DiscoverDatabasesIfShown();
            }
        }
        else if (controller.Discovered)
        {
            databasesMoved = true;
        }
    }

    /// <summary>Files changed in the folder (all of them where <paramref name="paths"/> is null): the connections are found again
    /// where one is an application's settings, a database file or a file one was read from.</summary>
    private void DatabaseFilesChanged(IReadOnlyList<string>? paths)
    {
        if (database is { } controller && Session is { Root: var root }
            && (paths is null || paths.Any(p => ConfiguredDatabases.Is(p) || controller.ReadFrom(p) || DatabaseFiles.Concerns(Path.GetRelativePath(root, p)))))
        {
            DatabasesMayHaveMoved();
        }
    }

    private void DiscoverDatabasesIfShown()
    {
        if (Session is not null && database is { Busy: false } controller && (!controller.Discovered || databasesMoved) && ToolDock.IsShown(ToolWindowIds.Database))
        {
            databasesMoved = false;
            RequestDatabase(AppActions.DatabaseRefresh);
        }
    }
}
