// From Passenger 494009d7 src/Passenger.App/Refusals.cs, MIT (notices/Passenger/LICENSE): the refusals of what Wayfarer
// has (Git's views and commands, the search, the editor's files, the tool windows, the Welcome screen's list); .NET's,
// Godot's, Aspire's, the debugger's, the agents' and the other refusals of what Wayfarer cut, cut with them.
// Taken from v0.5.1: the refusal when no tool window is open. Left at the stamp: the move to Words.
using System.Globalization;
using Passenger.Core;
using Passenger.Text;

namespace WayfarerWanderer.App.Shell;

/// <summary>Why an action cannot run here, in the words every place that refuses it uses: the action's reason (its menu
/// item's tooltip, Find Action's row) and the status bar's.</summary>
public static class Refusals
{
    /// <summary>The folder open is not trusted, so Wayfarer runs none of its code (<see cref="WorkspaceTrust"/>).</summary>
    public static string Untrusted => WorkspaceTrust.Untrusted.Shown;

    /// <summary>The window has no folder open.</summary>
    public const string NoFolder = "No folder is open";

    /// <summary>The editor shows no file.</summary>
    public const string NoFile = "No file is open";

    /// <summary>An attached agent asked to hide or replace a tool window holding the person's typing focus.</summary>
    public const string PersonsKeys = "The person has the keys in that window";

    /// <summary>Copy Path with Line on a diff's side or merge's pane whose lines belong to no file or Git version.</summary>
    public const string LinesOfNoFile = "These lines are not in a file or a Git version";

    /// <summary>Undo when nothing can be taken back.</summary>
    public const string NothingToUndo = "Nothing to undo";

    /// <summary>Redo when nothing can be done again.</summary>
    public const string NothingToRedo = "Nothing to redo";

    /// <summary>A regex stopped at its time limit, wherever that cuts an answer short (<see cref="TextSearch.RegexStopped"/>).</summary>
    public static string RegexStopped => TextSearch.RegexStopped.Shown;

    /// <summary><see cref="RegexStopped"/> naming where it stopped: a file, or what it was matching.</summary>
    public static string RegexStoppedIn(string where) => TextSearch.RegexStoppedIn(where).Shown;

    /// <summary>Why no match of a search is replaced: replacing every one would make the text longer than a replacement
    /// may (<see cref="SearchResult.TooLong"/>), worked out before any is made; null when it would not.</summary>
    public static string? TooLongReplaced(SearchResult found, string replacement) =>
        found.ReplacedLength(replacement) is var length && found.TooLong(length)
            ? string.Create(CultureInfo.InvariantCulture, $"the text replaced would be {length:N0} characters long, more than {SearchResult.MostReplaced:N0}")
            : null;

    /// <summary>Read as Text's view, the keys in it.</summary>
    public const string OnlyToRead = "The text is only to read: Escape goes back to where you were";

    /// <summary>Read as Text where the keys are in nothing it reads.</summary>
    public const string NothingToRead = "Nothing here to read as text: put the keys in the editor, the terminal, a diff or the status bar";

    /// <summary>Read as Text in the editor where its language server says nothing of what the caret is on.</summary>
    public const string NothingAtCaret = "Nothing at the caret to read as text: its language server says nothing of it";

    /// <summary>Read as Text asked again in its own view.</summary>
    public const string ReadingAlready = "Its text is open: Escape goes back to where you were";

    /// <summary>No file is open and no tool window serves the folder, for the Switcher.</summary>
    public const string NothingToSwitchTo = "No file or tool window is open to switch to";

    /// <summary>The folder open is in no Git working tree.</summary>
    public const string NoRepository = "The folder is not in a Git repository";

    /// <summary>The folder open is in a Git working tree already, which Create Git Repository would make.</summary>
    public const string InRepository = "The folder is in a Git repository already";

    /// <summary>Git has files in conflict, which no commit takes as they are.</summary>
    public const string CommitWithConflicts = "Resolve conflicts in order to commit";

    /// <summary>The Commit window has no file chosen, and no merge to finish or commit to amend.</summary>
    public const string NoFilesChosenToCommit = "No files are chosen to commit";

    /// <summary>The Commit window's message is empty or blank.</summary>
    public const string EmptyCommitMessage = "The commit message is empty";

    /// <summary>The Git log's branches panel has HEAD, a group or no row chosen, where a branch or tag is acted on.</summary>
    public const string NoRefChosen = "No branch or tag is chosen";

    /// <summary>The branches panel has no branch chosen, which alone is marked as a favourite.</summary>
    public const string NoBranchChosen = "No branch is chosen";

    /// <summary>The branches panel has no local branch chosen, which alone Update brings up to date.</summary>
    public const string NoLocalBranchChosen = "No local branch is chosen";

    /// <summary>A local branch to update that tracks no remote's branch to bring it up to.</summary>
    public static string Untracked(string branch) => $"{branch} tracks no remote's branch to update from";

    /// <summary>A remote's branch, which a fetch brings up to date where Update brings a local branch.</summary>
    public static string FetchedNotUpdated(string branch) => $"{branch} is a remote's branch, which Git › Fetch brings up to date";

    /// <summary>The branch checked out, which git deletes only once another is.</summary>
    public static string CheckedOut(string branch) => $"{branch} is checked out";

    /// <summary>A file shown read-only (a commit's side of a diff), which nothing edits or saves.</summary>
    public static string ReadOnly(string name) => $"{name} is read-only";

    /// <summary>A file of a language tabs can't indent, which a conversion to them would break.</summary>
    public static string SpacesAlone(string name, string language) => $"{language} takes no tabs in its indentation, so {name} would no longer read as {language}";

    /// <summary>A file of a language whose blocks are its indentation, a line of which a conversion could move to another block
    /// or leave the file refused.</summary>
    public static string BlockAtRisk(string name, string language, int line) =>
        $"Converted, line {line} of {name} could read as another block, as {language} counts tabs and spaces apart";

    /// <summary>A file whose grammar has yet to read it whole, so the lines inside its strings are not yet known.</summary>
    public static string ReadingStrings(string name) => $"{name} is still being read, to tell the lines inside its strings";

    /// <summary>A file whose grammar failed as it read it, and stopped, so the lines inside its strings will never be known.</summary>
    public static string GrammarFailed(string name, string language, string why) =>
        $"{Product.Name} can't tell which lines of {name} begin inside a string: its {language} grammar failed reading it ({why})";

    /// <summary>A file in a language with no parse or grammar here, whose lines may begin inside a string that converting
    /// their indentation would change.</summary>
    public static string UnreadStrings(string name) => $"{Product.Name} can't tell which lines of {name} begin inside a string, whose text a conversion would change";

    /// <summary>A merge's own sides, which it takes changes from into the result between them.</summary>
    public const string MergeSideReadOnly = "A merge's sides are read-only: edit the result between them";

    /// <summary>A few lines shown of a file (a usage's, a search's match, a place gone to), not the file itself.</summary>
    public const string PreviewReadOnly = "The preview is read-only: open its file to change it";

    /// <summary>A text box shown to read and copy from (an error's details, a log, a response, a licence).</summary>
    public const string TextReadOnly = "The text is read-only";

    /// <summary>A refusal's clause said alone, as a sentence of its own.</summary>
    public static string Sentence(string clause) => clause.Length == 0 ? clause : char.ToUpperInvariant(clause[0]) + clause[1..];

    /// <summary>Why an edit left files as they were: each was edited after the edit was worked out, so its places no longer
    /// stand where it was made for.</summary>
    public static string EditedMeanwhile(int files) => $"{Plural.Agreeing(files, "it was", "they were")} edited meanwhile";

    /// <summary>What an edit did, and the files it left as they were for being edited meanwhile: "Renamed in 3 files, but not
    /// in A.java and B.java: they were edited meanwhile"; what it did alone where it left none.</summary>
    public static string EditedMeanwhile(string done, IReadOnlyList<string> files) =>
        files.Count == 0 ? done : $"{done}, but not in {Plural.Listed(files)}: {EditedMeanwhile(files.Count)}";

    /// <summary>A changed file's Go to Source or Delete where the change deleted it.</summary>
    public const string FileDeleted = "The file is deleted";

    /// <summary>Add to .gitignore on a file Git tracks, where only an unversioned one is ignored.</summary>
    public const string Tracked = "Git tracks this file: only an unversioned file is added to .gitignore";

    /// <summary>Add to .gitignore on what the Commit window does not list as unversioned: tracked, or ignored already.</summary>
    public const string NotUnversioned = "Git tracks it or ignores it already: only an unversioned file or folder is added to .gitignore";

    /// <summary>Compare with Local on a file the commit deleted.</summary>
    public const string DeletedByCommit = "The commit deleted this file, so it holds none to compare";

    /// <summary>A rebase on a branch while HEAD is detached, with no branch of its own.</summary>
    public const string Detached = "HEAD is detached: no branch is checked out";

    /// <summary>A menu's list (the recent folders) while it lists nothing.</summary>
    public const string NothingListed = "Nothing is listed here yet";

    /// <summary>Copy where no text is selected.</summary>
    public const string NothingSelected = "No text is selected";

    /// <summary>Copy or Select All in a table with no cells.</summary>
    public const string NoCells = "The table has no cells";

    /// <summary>Show in the file manager of a recent folder gone from disk.</summary>
    public const string RecentGone = "It is gone from disk";

    /// <summary>Clear Filters while the list is shown whole as at first.</summary>
    public const string NotNarrowed = "The list is neither narrowed nor ordered otherwise";

    /// <summary>No tool window's view has had the keys yet, for Jump to Last Tool Window.</summary>
    public const string NoToolWindowHadKeys = "No tool window has had the keys yet";

    /// <summary>What has the keys holds no tabs, for Close Tool Window Tab.</summary>
    public const string NoToolTabs = "No tool window with tabs has the keys";

    /// <summary>The tab shown has no ×, for Close Tool Window Tab.</summary>
    public const string ToolTabStays = "The tab shown has no close: it stays open";

    /// <summary>The window's scale is at the end of Settings' Display scale, for Zoom In and Zoom Out.</summary>
    public static string ZoomedAsFarAsItGoes(bool up) => up ? "The window is as large as it goes" : "The window is as small as it goes";

    /// <summary>Maximize of a tool window that floats or is shown over the editors for a moment.</summary>
    public const string Unmaximized = "Only a docked tool window is maximized";

    /// <summary>Maximize Tool Window with every tool window hidden.</summary>
    public const string NoToolWindowOpen = "No tool window is open";

    /// <summary>An agent's settings_set trying to turn Enable MCP server on or off.</summary>
    public const string McpServerIsThePersons = "Enable MCP server is the person's to change in Settings, never an agent's";

    /// <summary>An agent's settings_set trying to change the folders agents join unasked.</summary>
    public const string AgentFoldersAreThePersons = "The folders agents join unasked are the person's to change, by the window's question and in Settings, never an agent's";

    /// <summary>An agent's settings_set of the tools agents use without asking the person.</summary>
    public const string AgentToolsAreThePersons = "The tools agents use unasked are the person's to allow, in a tool's question, and to take back in Settings, never an agent's";

    /// <summary>An agent's settings_set trying to turn Check for updates on or off.</summary>
    public static readonly string UpdateChecksAreThePersons =
        $"Check for updates automatically is the person's to change in Settings, never an agent's: turned off, {Product.Name} hears of no newer release, a security release included";

    /// <summary>An agent's settings_set trying to change a setting naming a program the IDE runs.</summary>
    public static string SettingNamesProgram(string name) => $"{name} names a program {Product.Name} runs, so only the person changes it in Settings";

    /// <summary>Why a call asked about a folder the window has left did nothing.</summary>
    public static string FolderChanged(string? left) =>
        $"The folder changed while the person was asked: the {Product.Name} window left {left ?? "the folder it had open"} before they answered, so nothing "
        + "was done. A later call is asked about the folder open now";

    /// <summary>An AWS profile Wayfarer signs in with names something it cannot sign in by.</summary>
    public static string AwsProfileUnusable(string profile, string what) =>
        $"AWS profile {profile} signs in by {what}, which Wayfarer cannot sign in with";

    /// <summary>A DynamoDB connection naming an AWS profile the person's AWS files hold none of.</summary>
    public static string NoAwsProfile(string profile) =>
        $"No AWS profile {profile} in your AWS credentials or config files";

    /// <summary>An AWS profile's credential_process failed or answered what AWS's credentials are not.</summary>
    public static string AwsProcessFailed(string profile, string said) =>
        $"AWS profile {profile}'s credential_process gave no credentials: {said}";

    /// <summary>IAM Identity Center's device sign-in was refused, or ran out before the person approved it.</summary>
    public static string AwsSignInNotApproved(string profile) =>
        $"AWS profile {profile}'s sign-in was not approved in the browser before its code ran out";

    /// <summary>An AWS profile that signs in through IAM Identity Center has no sign-in that holds.</summary>
    public static string AwsSignInNeeded(string profile) =>
        $"AWS profile {profile} signs in through IAM Identity Center and has no sign-in that holds: choose Sign In… on its connection's menu";

    /// <summary>Microsoft Entra ID's sign-in failed, or Azure refused what was asked of it.</summary>
    public static string AzureRefused(string what, string said) =>
        $"Azure refused {what}: {said}";

    /// <summary>A connection that names no Microsoft Entra ID account, with several signed in.</summary>
    public const string AzureAccountUnchosen = "Several Microsoft Entra ID accounts are signed in: choose the connection's account in its settings";

    /// <summary>A kind of database no Azure server signs in to by Microsoft Entra ID.</summary>
    public static string NoEntraSignIn(string kind) =>
        $"{kind} takes no Microsoft Entra ID sign-in: Azure's SQL databases, PostgreSQL and MySQL servers do";

    /// <summary>A kind of database a cloud sign-in does not sign in to.</summary>
    public static string NoCloudSignIn(string kind) =>
        $"{kind} on AWS takes no IAM authentication: sign in by a Secrets Manager secret or a password";

    /// <summary>A cloud sign-in that names no region, to a host that names none either.</summary>
    public static string NoAwsRegion(string host) =>
        $"{host} names no AWS region, nor does the profile: give the region in the connection's settings";

    /// <summary>IAM authentication signs in as the connection's own user, which it names none of.</summary>
    public const string NoIamUser = "IAM authentication signs in as the database user the connection names: give its user";

    /// <summary>A Secrets Manager secret that could not be read, or held no sign-in.</summary>
    public static string SecretUnread(string secret, string said) =>
        $"Secrets Manager's secret {secret} gave no sign-in: {said}";

    /// <summary>Redshift's IAM sign-in to a host that names no cluster or workgroup, with none given.</summary>
    public static string NoRedshiftCluster(string host) =>
        $"{host} names no Redshift cluster or workgroup: give its name in the connection's cloud sign-in";

    /// <summary>Redshift refused the credentials an IAM sign-in asked of it.</summary>
    public static string RedshiftRefusedIam(string cluster, string said) =>
        $"Redshift gave no credentials for {cluster}: {said}";

    /// <summary>A statement, or a table's changes, that would change data or schema on a connection marked read-only.</summary>
    public static string ReadOnlyConnection(string connection) =>
        $"{connection} is marked read-only: nothing that changes its data or schema runs there";

    /// <summary>Explain Plan of a statement that is no query or change of rows (DDL, a session's SET), or an EXPLAIN already.</summary>
    public const string NoPlan = "Only a query or a change of rows has a plan to explain";

    /// <summary>A change asked of a table or view with no primary key, by which a row is found again to write it.</summary>
    public static string NoPrimaryKey(string table) =>
        $"{table} has no primary key, so none of its rows can be found again to change";

    /// <summary>A table's changes reaching a row deleted since it was read.</summary>
    public static string RowGone(string key, string table) =>
        $"The row {key} of {table} was deleted since it was read, so nothing was written: read the table again";

    /// <summary>A table's changes reaching a row changed elsewhere since it was read.</summary>
    public static string RowChanged(string key, string table) =>
        $"The row {key} of {table} changed since it was read, so nothing was written: read the table again";

    /// <summary>A cell of a column read as true or false written with other words.</summary>
    public static string NotTrueOrFalse(string text) =>
        $"'{text}' is neither true nor false";

    /// <summary>A commit asked of a transaction a statement had failed, which PostgreSQL rolls back instead.</summary>
    public static string TransactionRolledBack(string database, long statements) =>
        $"Not committed: a statement had failed, so {database} rolled the transaction back"
        + (statements == 0 ? "" : $", {Plural.Of(statements, "statement")} before it included");

    /// <summary>A commit asked once the connection was lost.</summary>
    public const string CommitNotSent = "Not committed: the connection was lost before the commit was sent, so the database rolls the transaction back";

    /// <summary>A connection lost, or its wait ended, between a commit and its answer.</summary>
    public const string CommitUnknown = "The connection was lost while committing, so it is not known whether the changes were saved: check the data before running them again";

    /// <summary>A date and time written with no offset in a form that could be read in more than one way.</summary>
    public static string MomentNotRead(string text) =>
        $"'{text}' was not saved: write the date and time as 2026-03-29 14:30, or with its offset as 2026-03-29 14:30+02:00";

    /// <summary>A time the clocks pass over as they go forward.</summary>
    public static string MomentSkipped(string text, string zone) =>
        $"'{text}' was not saved: the clocks skip this time in {zone}. Write another time, or add its offset";

    /// <summary>A time the clocks show twice as they go back.</summary>
    public static string MomentTwice(string text, string zone, IReadOnlyList<string> offsets) =>
        $"'{text}' was not saved: the clocks show this time twice in {zone}. Add the offset you mean: {string.Join(" or ", offsets)}";

    /// <summary>A connection through an SSH tunnel with no bastion, or no user on it, named.</summary>
    public const string NoSshHost = "Name the SSH host and its user";

    /// <summary>A connection's SSH tunnel refused before ssh sees it, its host holding what no host has.</summary>
    public static string NotSshHost(string host) => $"\"{host}\" can't be an SSH host, so nothing was connected: edit the connection's tunnel";

    public static string NotSshPort(int port) => string.Create(CultureInfo.InvariantCulture, $"{port} can't be an SSH port, so nothing was connected: edit the connection's tunnel");

    public static string NotSshUser(string user) => $"\"{user}\" can't be an SSH user, so nothing was connected: edit the connection's tunnel";

    /// <summary>Why a button is greyed while what it does runs already (Connect while connecting, Refresh while refreshing), after its name in its tip: "Refresh: Already under way".</summary>
    public const string UnderWay = "Already under way";

    /// <summary>Why only the person answers whether to trust an SSH host key.</summary>
    public const string SshHostKeyByThePerson = "Only the person answers whether to trust an SSH host key: no agent's input reaches the question";

    /// <summary>Why an AI agent's input cannot answer whether a connection's cloud sign-in goes to the server it names.</summary>
    public const string SignInServerByThePerson = "Only the person chooses which server a sign-in goes to, never an agent";

    /// <summary>A connection the project folder shares that the person has not agreed to yet; "yourself" is the person, as an agent is told this too.</summary>
    public static string SharedNotOpened(string connection, string server) => $"The project shares {connection}, which connects to {server}: open it in DB Deck yourself first";

    public static string SharedFileOutside(string connection) => $"{connection}'s file is not in the project folder, so it isn't opened";

    /// <summary>Why a connection can't be written to the project folder's shared file.</summary>
    public static string NotShared(string connection, string why) => $"{connection} can't be shared: {why}";

    public const string SharesFound = "The project's own files name this connection already";

    public const string NotSharedYet = "This connection isn't shared";

    public const string SharedAlready = "This connection is shared already";

    public static string ConnectionInUse(string connection) => $"{connection} is in use: finish or stop what runs on it first";

    public static string SharedWriting(string connection) => $"{connection} is being written to the project's shared connections: try again in a moment";

    /// <summary>Why an AI agent can't answer that a shared connection is no longer marked read-only or production.</summary>
    public const string MarkByThePerson = "Only the person marks a connection again or closes that notice, never an agent";

    /// <summary>A connection refused, its server the same but its user, encryption or another setting changed since its login was
    /// saved; "yourself" is the person, as an agent is told this too.</summary>
    public static string LoginChanged(string connection) => $"How {connection} signs in was changed, so its sign-in wasn't sent: confirm the change in DB Deck yourself";

    /// <summary>A change of a console's commit, or of its connection, while its transaction is open.</summary>
    public const string TransactionOpen = "Commit or roll back the open transaction first";

    /// <summary>Commit or Rollback in a console in manual commit with no transaction open.</summary>
    public const string NoTransaction = "No transaction is open in this console";

    /// <summary>SQL's own reading of a database that speaks no SQL (its DDL, a plan, an import of rows, a whole table's export): a document database's documents and Redis's keys are read through their own clients, in their own queries.</summary>
    public static string NotSql(string kind) =>
        $"{kind} is read in its own queries, in a console of it, not as SQL's tables";

    /// <summary>Import Data into a database with no transaction, where a row refused could not leave the rows before it unwritten.</summary>
    public static string NoImport(string kind) =>
        $"{kind} writes each statement alone, so an import refused partway could not write nothing: import with its own tools";

    /// <summary>An import stopped by a row the database or its column's type refused.</summary>
    public static string RowRefused(long row, string file, string why) =>
        $"Row {Numbers.Said(row)} of {file} was refused, so nothing was written: {why}";

    /// <summary>Run Statement while the console runs one.</summary>
    public const string SqlRunning = "A statement is running in this console";

    /// <summary>Manual commit on a database whose statements each stand alone.</summary>
    public static string NoTransactions(string kind) =>
        $"{kind} runs each statement alone, with no transaction to commit or roll back";

    /// <summary>Show DDL, or a script made from it, of an object its database gives no definition of (dropped since it was read). DB Deck is the databases' tool window, named as its title is.</summary>
    public static string NoDefinition(string name) =>
        $"The database gives no definition of {name}: read it again in DB Deck";

    /// <summary>A database action while DB Deck, the databases' tool window, reads a connection.</summary>
    public const string DatabaseBusy = "A database operation is under way";

    /// <summary>Export Data with no file named to write.</summary>
    public const string NoExportFile = "Name the file to write";

    /// <summary>Export Data as SQL inserts with no table named for them to go into.</summary>
    public const string NoInsertTableNamed = "Name the table the inserts go into";

    /// <summary>Import Data with no file named to read.</summary>
    public const string NoImportFile = "Name the file to read";

    /// <summary>Import Data while what was asked to import into is no longer read (its database's tables not read yet).</summary>
    public const string ImportNotRead = "The file or the tables are still being read";

    /// <summary>Import Data into a new table with no name for it.</summary>
    public const string NoNewTableNamed = "Name the new table";

    /// <summary>Import Data with none of the file's columns going into the table.</summary>
    public const string NoColumnImported = "Choose a column of the table for at least one of the file's columns";

    /// <summary>A DuckDB connection in DB Deck, the databases' tool window, not opened because its connection string gives a setting of DuckDB's that Wayfarer sets itself, holding what DuckDB may reach. {setting} the setting's name as written (log_query_path).</summary>
    public static string DuckDbSettingRefused(string setting) =>
        $"DuckDB was not opened with its {setting} setting, which Wayfarer holds itself: take it out of the connection string";

    /// <summary>A DuckDB connection in DB Deck, the databases' tool window, not opened because another window of Wayfarer holds the same DuckDB database open, reaching files of another folder (or of this one where this one is no longer trusted). {database} the database file's name.</summary>
    public static string DuckDbHeldWider(string database) =>
        $"{database} is open in another window, reaching files of another folder: close its consoles and tables there first";

    /// <summary>A DuckDB statement in DB Deck, the databases' tool window, refused because the file it names lies in the open folder by its path but is a link (or lies under one) leading to a file or folder outside it. {file} the file's full path as written.</summary>
    public static string DuckDbLinkOutside(string file) =>
        $"{file} leads out of the open folder through a link, and DuckDB reads and writes files only inside it";

    /// <summary>A statement in DB Deck, the databases' tool window, refused because DuckDB, which runs inside Wayfarer, was asked for a file or address outside the open folder (or a path not written in full, or any file while the folder is not trusted). {file} the file or address as the statement wrote it.</summary>
    public static string DuckDbFileOutside(string file) =>
        $"DuckDB reads and writes files only inside the open folder, once it is trusted, each named by its full path: {file} is not one";

    /// <summary>A statement in DB Deck, the databases' tool window, refused because SQLite, which runs inside Wayfarer, would attach or write a database outside the open folder (or any while the folder is not trusted), or move where it writes its temporary files.</summary>
    public const string SqliteReachOutside = "SQLite attaches and writes databases only inside the open folder, once it is trusted, and keeps where it writes as it is";

    /// <summary>Enter, F2 or a double click on a cell of a table in DB Deck, the databases' tool window, that no cell writes, where nothing more says why: a query's result, or a row its key does not find again.</summary>
    public const string CellNotWritten = "This cell is not written in place: change it in a query console";

    /// <summary>Enter, F2 or a double click on a cell of a primary key's column of a table in DB Deck, the databases' tool window. {column} the column's name.</summary>
    public static string KeyCellNotWritten(string column) =>
        $"{column} is in the primary key, by which the row is found again: change it in a query console";

    /// <summary>Enter, F2 or a double click on a cell of an identity or computed column of a table in DB Deck, the databases' tool window. {column} the column's name.</summary>
    public static string GeneratedCellNotWritten(string column) =>
        $"{column} is generated by the database, which writes its values";

    /// <summary>Enter, F2 or a double click on a cell of a table in DB Deck, the databases' tool window, whose value is of a kind no cell writes (bytes, a date, a vector, an array). {type} the column's type as its database names it (vector(3, float32), integer[], bytea).</summary>
    public static string CellOfTypeNotWritten(string type) =>
        $"A {type} value is not written in a cell: change it in a query console";

    /// <summary>A connection that signs in through a cloud (AWS, Microsoft Entra ID), its server taking no SSL: {host} is the server's host.</summary>
    public static string ServerNotEncrypted(string host) =>
        $"{host} takes no encrypted connection, so your sign-in wasn't sent: turn on SSL at the server";

    /// <summary>A connection that signs in through a cloud (AWS, Microsoft Entra ID), its server's certificate not verified: {host} is the server's host.</summary>
    public static string ServerNotVerified(string host) =>
        $"{host}'s certificate couldn't be verified, so your sign-in wasn't sent: check the host, or give its certificate file under SSL in the connection's settings";

    /// <summary>A table's changes, or an import, on a database that writes no row by its key.</summary>
    public static string NoRowEdits(string kind) =>
        $"{kind} changes rows by statements, not one by one: change them in a query console";

    /// <summary>Submit or Revert with a table's changes all written or reverted.</summary>
    public const string NoPendingChanges = "No changes are pending";

    /// <summary>Add Row or Delete Rows in a table whose one value is written in place alone: a Redis string's.</summary>
    public const string RowsFixed = "A string's one value is written in place: delete or add a key in a console";

    /// <summary>Delete Rows with no row chosen in a table that may change.</summary>
    public const string NoRowChosen = "Choose a row first";

    /// <summary>A table's Redo with no change of it taken back.</summary>
    public const string NoPendingRedo = "No change of this table to redo";

    /// <summary>A table's Undo with no change of it to take back.</summary>
    public const string NoPendingUndo = "No change of this table to undo";

    /// <summary>Another page, filter or sort of a document database's table while its changes wait, which stand by the fields of the page shown.</summary>
    public const string DocumentChangesPending = "Submit or revert the changes first: another page's documents may hold other fields";

    /// <summary>A table's Previous Page on its first page.</summary>
    public const string NoPreviousPage = "This is the first page";

    /// <summary>A table's Next Page on its last page.</summary>
    public const string NoNextPage = "This is the last page";

    /// <summary>Last Page cannot run until the person asks for an exact count.</summary>
    public const string CountRowsFirst = "Count matching rows first to find the last page";

    /// <summary>A table's Stop with nothing of it being read or written.</summary>
    public const string DatabaseNotReading = "Nothing of this table is being read or written";

    /// <summary>The page number entered in a table tab is invalid or past the end.</summary>
    public const string InvalidTablePage = "Enter a valid page number starting at 1";

    /// <summary>A cell written over its text shown masked, a mask added or taken out, so what each hid cannot be put back.</summary>
    public const string MaskedPartChanged = "Write the value whole: a part of it shown masked was changed";

    /// <summary>A Cosmos DB console of a connection that names no database, whose containers it would query.</summary>
    public static string NoCosmosDatabase(string connection) =>
        $"{connection} names no database: add Database=… to its connection string to query its containers";

    /// <summary>A DynamoDB table's changes, refused whole as an item they change no longer stands as it was read.</summary>
    public static string ItemChanged(string table) =>
        $"An item of {table} changed since it was read, so nothing was written: read the table again";

    /// <summary>A DynamoDB item added without its table's key, which every item holds.</summary>
    public static string ItemLacksKey(string key) =>
        $"An item added needs its key, {key}";

    /// <summary>Enter, F2 or a double click on a cell of a row of a table in DB Deck, the databases' tool window, marked to be deleted when its changes are submitted.</summary>
    public const string DeletedRowNotWritten = "This row is marked to be deleted: undo that to write in it";

    /// <summary>A stream's entry changed, which Redis never does: its entries are added and deleted alone.</summary>
    public const string StreamEntriesFixed = "A stream's entries are only added and deleted, never changed";

    /// <summary>A Redis key's changes, refused whole as a value they change no longer stands as it was read.</summary>
    public static string KeyChanged(string key) =>
        $"{key} changed since it was read, so nothing was written: read it again";

    /// <summary>A schema diagram or comparison of a database whose keys and constraints these read in no way of its own.</summary>
    public static string NoSchemaReads(string kind) =>
        $"Schema diagrams and comparisons read SQLite, PostgreSQL, SQL Server and MySQL, not {kind}";

    /// <summary>A statement in DB Deck, the databases' tool window, stopped because the database's server asked Wayfarer to send it a file of this machine or to write one here, as a statement of some databases does (IBM Netezza's external tables, MySQL's LOAD DATA LOCAL). {database} the kind of database, as IBM Netezza; {import} and {export} the actions Import Data and Export Data, as their menu items are named.</summary>
    public static string ServerAskedFile(string database, string import, string export) =>
        $"{database} asked to read or write a file on this machine, which Wayfarer lets no server do: {import} and {export} move rows from and to a file";

    /// <summary>A database connection refused, its cloud sign-in (AWS, Microsoft Entra ID) chosen for another server than the connection names now: {connection} is its name, {server} the host and port it names now, {chosen} those the sign-in was chosen for. Also what an AI agent is told, "yourself" being the person.</summary>
    public static string SignInForAnotherServer(string connection, string server, string chosen) =>
        $"{connection} now points to {server}, not {chosen}, so its sign-in wasn't sent: confirm the server in DB Deck yourself";

    /// <summary>A database connection refused, its cloud sign-in (AWS, Microsoft Entra ID) not yet chosen for any server: {connection} is its name, {server} the host and port it names. Also what an AI agent is told, "yourself" being the person.</summary>
    public static string SignInForNoServer(string connection, string server) =>
        $"{connection}'s sign-in wasn't sent to {server}: confirm the server in DB Deck yourself";

    /// <summary>A connection's SSH tunnel whose bastion gave another host key than the one the person trusted.</summary>
    public static string SshHostKeyChanged(string host, string seen) =>
        $"{host}'s SSH host key changed to {seen} since it was trusted, so nothing was sent: edit the connection to trust the new key if its administrator changed it";

    /// <summary>A connection's SSH tunnel whose bastion gave a host key the person has not trusted.</summary>
    public static string SshHostKeyUnknown(string host) =>
        $"{host}'s SSH host key is not trusted yet: edit the connection to see and trust it";

    /// <summary>A tunnel's host that would open no way to the database's server, by RFC 4254's reason.</summary>
    public static string SshForwardRefused(string host, string server, uint reason, string said)
    {
        string detail = said.Length > 0 ? $" ({said})" : string.Empty;
        return reason switch
        {
            1 => $"The SSH server {host} does not allow a tunnel to {server}{detail}: its administrator decides that (AllowTcpForwarding, PermitOpen)",
            2 => $"The SSH server {host} could not reach {server}{detail}: check the database's host and port as that server sees them, and that the database is running",
            _ => $"The SSH server {host} opened no tunnel to {server}{detail}",
        };
    }

    /// <summary>An encrypted key file with no passphrase given.</summary>
    public const string SshPassphraseNeeded = "the key is encrypted: enter its passphrase";

    /// <summary>An encrypted key file its passphrase does not open.</summary>
    public const string SshPassphraseWrong = "the passphrase does not open this key";

    /// <summary>A server that asks for its password again once it was answered.</summary>
    public const string SshPasswordRefused = "the server did not take the password";

    /// <summary>A server whose sign-in asks for something other than the password (a one-time code).</summary>
    public static string SshAsksOther(string prompt) =>
        $"the server asks \"{prompt}\", which is not a password prompt, so nothing was sent: only a password or a key can sign in here";

    /// <summary>A connection's SSH tunnel that could not be opened.</summary>
    public static string SshUnreachable(string host, string why) =>
        $"The SSH tunnel through {host} could not be opened: {why}";

    /// <summary>Copy as SQL Inserts of cells that are no database's (a CSV file's), whose table and SQL none says.</summary>
    public const string NoInsertTable = "Only a database's rows are copied as SQL inserts";

    /// <summary>Stop Database Operation with none running.</summary>
    public const string NoDatabaseOperation = "No database operation is running";

    /// <summary>Stop Background Work with nothing for it to end.</summary>
    public const string NoBackgroundWork = "No background work that can be stopped is under way";

    /// <summary>A database action with none of the explorer's connections chosen.</summary>
    public const string NoDatabaseConnection = "Choose a database connection first";

    /// <summary>Open Table Data with no table or view chosen in DB Deck, the databases' tool window.</summary>
    public const string NoDatabaseTable = "Choose a table or view first";

    /// <summary>Copy Schema Diagram as Mermaid asked where no schema's diagram is the editor shown.</summary>
    public const string NoSchemaDiagram = "No schema's diagram is shown: Show Schema Diagram draws one";

    /// <summary>Run Statement with no SQL file shown.</summary>
    public const string NoSqlFile = "Open a SQL file or console first";

    /// <summary>Query History, Explain Plan or a console's own action with no console of a connection shown.</summary>
    public const string NoSqlConsole = "Open a query console of a connection first";

    /// <summary>Stop Statement with none running in the file shown.</summary>
    public const string NoSqlRunning = "No statement is running in this console";

    /// <summary>Set Time to Live with no Redis key chosen in the explorer or shown among the editors.</summary>
    public const string NoRedisKey = "Choose a Redis key first";

    /// <summary>Sign In or Sign Out asked of a connection that signs in by none of the sign-ins the person makes in their browser.</summary>
    public const string NoBrowserSignIn = "The chosen connection signs in through neither Microsoft Entra ID nor an AWS profile's IAM Identity Center";

    /// <summary>Copy As with no table's cells having the keys.</summary>
    public const string NoTableCells = "Choose a table's cells first";

    /// <summary>Commit or Rollback in a console that commits each statement as it runs.</summary>
    public const string AutoCommits = "This console commits each statement as it runs";

    /// <summary>Show DDL or a script with no table, view, routine, trigger, index or column chosen in DB Deck, the databases' tool window.</summary>
    public const string NoDatabaseObject = "Choose a table, view, routine, trigger, index or column first";

    /// <summary>The HTTP client's: a request, or a secret of one, asked for by an agent.</summary>
    public const string HttpByThePerson = "Sending a request is the person's alone";
    public const string HttpSecretsByThePerson = "Showing a request's secrets is the person's alone";
    public const string NoHttpFile = "Open an .http or .rest file first";
    public const string NoHttpRequestHere = "Put the caret in a request first";
    public const string NoHttpRequest = "No request is being sent";
    public const string NoHttpSent = "No request was sent";
    public const string NoHttpChosen = "Choose a request sent in the HTTP Client window first";
    public const string NoHttpBody = "The response has no body to save";
    public const string HttpBodyLetGo = "This body is no longer held: send the request again first";

    public static string HttpBodyCut(string read) => $"Only the first {read} of the body were read";

    public static string HttpFileOutside(string file) => $"{file} is outside the open folder: only the folder's own requests are sent";

    /// <summary>An action that asks the person in a popup or dialog (Go to File, Rename, Settings), asked for by an agent, whose own tools do what those ask for.</summary>
    public const string AsksThePerson = "It asks the person in a popup or dialog, which would take their keys: the agent's own tools do its work";

    /// <summary>An agent opening a connection the folder's files name, which the person has not opened: an agent writes those
    /// files, so it may reach a server the agent chose.</summary>
    public static string AgentConnectsFound(string connection) =>
        $"{connection} was found in the folder's files, which an agent may write, so it may reach a server the agent chose with your credentials: an agent connects it only once you have connected it in DB Deck yourself";

    /// <summary>A time to live that is no whole number of seconds above 0 (none keeps the key for good).</summary>
    public const string NoTimeToLive = "Seconds, a whole number above 0, or none to keep the key for good";

    /// <summary>A Redis key's time to live set where the key is gone (it expired, or another deleted it).</summary>
    public static string KeyGone(string key) =>
        $"{key} is gone: read its database again";

    /// <summary>Run Statement with the caret where no statement stands.</summary>
    public const string NoSqlStatement = "No statement here to run";

    /// <summary>A console's file run against a connection whose queries are in another language: MongoDB's shell or Redis's commands on SQL's databases, or SQL on MongoDB or Redis.</summary>
    public static string ConsoleOfAnother(string language, string kind) =>
        $"A {language} file does not run against {kind}: open a console of the connection";

    /// <summary>Export Data with no table or view chosen, no table shown and no result of a console's shown.</summary>
    public const string NothingToExport = "Choose a table or view, or show a table's data or a console's result, first";

    /// <summary>Import Data with nothing chosen to import into: no connection, database, schema or table.</summary>
    public const string NothingToImportInto = "Choose a connection, database, schema or table to import into first";

    /// <summary>What a start or an action under way was working in has ended: its folder was left or closed.</summary>
    public const string SolutionClosed = "The solution was closed";

    /// <summary>An agent's database query holding a statement that would change something, which its reads never do.</summary>
    public static string AgentsQueryWrites(string statement, string what) =>
        $"\"{statement}\" {what}: an agent's database queries only read, so nothing ran";

    /// <summary>A Microsoft Entra ID account a connection signs in as, with no sign-in that holds; or none signed in.</summary>
    public static string AzureSignInNeeded(string? account) => account is null ? "No Microsoft Entra ID account is signed in: choose Sign In… on the connection's menu" : $"Microsoft Entra ID account {account} has no sign-in that holds: choose Sign In… on its connection's menu";

    /// <summary>A DynamoDB table's changes past the most one transaction writes, refused before any is written.</summary>
    public static string TooManyItemChanges(int changes, int most) =>
        string.Create(CultureInfo.InvariantCulture, $"DynamoDB writes at most {most} changes in one transaction, and these are {changes}: submit them in parts, so none is written apart from the rest");

    /// <summary>A DynamoDB attribute of bytes written with text that is no Base64.</summary>
    public static string NotAValue(string text, string kind, string column) => $"'{TextCuts.To(text, 61)}' is no {kind} for {column}";

    /// <summary>Why a value doesn't fit a database column, the tip of its marked cell: Height is a number (REAL), not 'tall'.</summary>
    public static string UnfitValue(string column, string takes, string type, bool empty, string text) =>
        $"{column} is {takes} ({type}), not {(empty ? "empty text: NULL stands for no value" : $"'{text}'")}";

    /// <summary>A cell of a database table written with a value that doesn't fit its column, said in the status bar.</summary>
    public static string UnfitAt(long row, string why) => $"Row {Numbers.Said(row)}: {why}";

    /// <summary>As <see cref="UnfitAt"/>, of a row not on the page shown.</summary>
    public static string UnfitAtKey(string key, string why) => $"The row {key}, on another page: {why}";

    /// <summary>A character typed, Enter or F2 in a table with whole rows, whole columns or all of it chosen.</summary>
    public const string OneCellToWrite = "Choose one cell to write in it";

    /// <summary>The Delete or Backspace key in a table with whole rows or all of it chosen.</summary>
    public static string DeleteClearsOneCell(string title) =>
        $"Delete clears one cell. To delete the rows, choose {title} in the cells' menu";

    /// <summary>A query console's run stopped because its connection opens another database, or is marked otherwise, than as
    /// the run was asked.</summary>
    public static string ConnectionMoved(string connection) =>
        $"Nothing ran: {connection} changed since this was asked. Check it, then run again";

    /// <summary>A run asked while its console's drop-down named another database than it runs in.</summary>
    public static string DatabaseShownOtherwise(string held) =>
        $"Nothing ran: the console runs in the database {ContainerSecrets.InSaid(held)}, and its drop-down said otherwise. It shows {ContainerSecrets.InSaid(held)} now";

    /// <summary>A run asked while its console's commit drop-down showed another mode than <paramref name="held"/>, the one the
    /// console is in, as the drop-down names it.</summary>
    public static string CommitShownOtherwise(string held) => $"Nothing ran: the console is in {held}, and its drop-down said otherwise. It shows {held} now";

    /// <summary>A definition of another database than the connection opens, where no statement can go there.</summary>
    public static string DefinitionInAnotherDatabase(string database) =>
        $"The definition is in the database {ContainerSecrets.InSaid(database)}, which this connection does not open. Choose a connection to that database";
}
