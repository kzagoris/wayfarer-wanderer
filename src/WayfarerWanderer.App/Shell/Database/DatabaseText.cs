// After Passenger 32c967849 src/Passenger.App/Database/DatabaseWords.resx, MIT (notices/Passenger/LICENSE): the words that count or choose, in English.
using Passenger.Core;

namespace WayfarerWanderer.App.Shell.Database;

/// <summary>What the databases says where a count or a kind chooses its words.</summary>
internal static class DatabaseText
{
    /// <summary>Said in a table's header line where its rows were read only so far of all {whole}, its filter and sort holding among those read; {noun} is rows, items (DynamoDB's) or elements (a Redis key's).</summary>
    public static string ReadFirstOf(string noun, long read, long whole) =>
        $"the first {(noun == "items" ? Plural.Of(read, "item") : noun == "elements" ? Plural.Of(read, "element") : Plural.Of(read, "row"))} of {Numbers.Said(whole)} read, filtered and sorted among them alone";

    /// <summary>Said in a table's header line where its rows were read only so far, its filter and sort holding among those read; {noun} is rows, items (DynamoDB's) or elements (a Redis key's).</summary>
    public static string ReadFirst(string noun, long read) =>
        $"the first {(noun == "items" ? Plural.Of(read, "item") : noun == "elements" ? Plural.Of(read, "element") : Plural.Of(read, "row"))} read, filtered and sorted among them alone";

    /// <summary>The question as an SSH host gives another key than the one trusted; {kind} is the key's type (ED25519).</summary>
    public static string HostKeyChanged(string place, string kind, string fingerprint) =>
        $"{place} now gives a {kind} host key whose fingerprint is {fingerprint}, not the key trusted or known for it. Trust the new key only if the server's administrator says it changed.";

    /// <summary>The question as an SSH host gives a key no one trusted yet; {kind} is the key's type (ED25519).</summary>
    public static string HostKeyNew(string place, string kind, string fingerprint) =>
        $"{place} gives its {kind} host key, whose fingerprint is {fingerprint}. Trust it for this connection? Compare it with the fingerprint the server's administrator gives first.";

    /// <summary>The connection dialog's Entra ID sign-in once the account's servers are listed: how many of the chosen provider's kind ({kind}, a product's name such as PostgreSQL) its subscriptions hold.</summary>
    public static string ServersFound(long count, string kind) =>
        (count == 0 ? $"Your subscriptions hold no {kind} server." : count == 1 ? $"Your subscriptions hold one {kind} server." : $"Your subscriptions hold {Numbers.Said(count)} {kind} servers.");

    /// <summary>What Import Data came to, into a table it made.</summary>
    public static string ImportedNew(long rows, string file, string table) =>
        $"Imported {Plural.Of(rows, "row")} of {file} into the new table {table}";

    /// <summary>What Import Data came to.</summary>
    public static string Imported(long rows, string file, string table) =>
        $"Imported {Plural.Of(rows, "row")} of {file} into {table}";

    /// <summary>A console's transaction committed: the statements it held and the rows they changed.</summary>
    public static string Committed(long statements, long rows) =>
        $"Committed: {Plural.Of(statements, "statement")}, {Plural.Of(rows, "row")} changed.";

    /// <summary>A console's transaction rolled back: the statements it held and the rows they had changed.</summary>
    public static string RolledBack(long statements, long rows) =>
        $"Rolled back: {Plural.Of(statements, "statement")}, {Plural.Of(rows, "row")} changed.";

    /// <summary>A console's run in manual commit, then how many of its statements are in no transaction any more and what
    /// ended it: the run's own COMMIT or ROLLBACK, a change of schema, PostgreSQL's PREPARE TRANSACTION, the database undoing
    /// them all as a statement failed, or something not known.</summary>
    public static string EndedInRun(string said, string by, long statements, string database)
    {
        string held = Plural.Of(statements, "statement");
        return $"{said} · " + by switch
        {
            "commit" => $"{held} committed by the script",
            "rollback" => $"{held} rolled back by the script",
            "schema" => $"{held} committed: {database} commits with a change of schema, which can't be taken back",
            "prepare" => $"{held} prepared, waiting for COMMIT PREPARED",
            "undone" => $"{database} rolled back {held}",
            _ => $"the transaction of {held} ended by itself",
        };
    }

    /// <summary>A connection's password kept only until Wayfarer ends, as the system's credential store refused it.</summary>
    public static string SecretsRefused(string connection) =>
        $"{connection}'s secrets are kept for this session alone: the system's credential store refused them, so give them again after Wayfarer restarts";

    /// <summary>A connection's password kept only until Wayfarer ends, as the system has no credential store Wayfarer reaches.</summary>
    public static string SecretsNoStore(string connection) =>
        $"{connection}'s secrets are kept for this session alone: this system has no credential store Wayfarer reaches, so give them again after Wayfarer restarts";

    /// <summary>After a column's name in DB Deck's tree: its type ({type}, the database's own), whether it may hold NULL (SQL's word), whether it is a primary key and generated.</summary>
    public static string ColumnDetail(string type, string nullable, string primary, string generated) =>
        $"{type}{(nullable == "no" ? " not null" : "")}{(primary == "yes" ? ", primary key" : "")}{(generated == "yes" ? ", generated" : "")}";

    /// <summary>Over a table tab's rows: the page shown where the table has more rows after it, {first} and {last} its first and last rows' numbers.</summary>
    public static string RowsShownMore(long first, long last) =>
        $"Rows {Numbers.Said(first)}–{Numbers.Said(last)} · more available";

    /// <summary>Over a table tab's rows: the page shown, {first} and {last} its first and last rows' numbers.</summary>
    public static string RowsShown(long first, long last) =>
        $"Rows {Numbers.Said(first)}–{Numbers.Said(last)}";

    /// <summary>The status bar as a table tab's page is read: the page read, with more after it.</summary>
    public static string TablePageMore(string table, long first, long last) =>
        $"{table} · rows {Numbers.Said(first)}–{Numbers.Said(last)} · more available";

    /// <summary>The status bar as a table tab's page is read: the page read, {first} and {last} its first and last rows' numbers.</summary>
    public static string TablePage(string table, long first, long last) =>
        $"{table} · rows {Numbers.Said(first)}–{Numbers.Said(last)}";

    /// <summary>Add Row's title on a table of documents; {noun} is document (a collection's) or item (DynamoDB's).</summary>
    public static string DatabaseAddNamedRow(string noun) =>
        $"Add {(noun == "document" ? "Document" : noun == "item" ? "Item" : "Row")}";

    /// <summary>Delete Rows' title on a table of documents; {noun} is document (a collection's) or item (DynamoDB's).</summary>
    public static string DatabaseDeleteNamedRows(string noun) =>
        $"Delete {(noun == "document" ? "Documents" : noun == "item" ? "Items" : "Rows")}";

    /// <summary>A table's rows (a collection's documents, DynamoDB's items) changed and not yet written; {noun} is row, document or item. Listed with the deleted and added after commas.</summary>
    public static string RowsChanged(string noun, long count) =>
        $"{(noun == "document" ? Plural.Of(count, "document") : noun == "item" ? Plural.Of(count, "item") : Plural.Of(count, "row"))} changed";

    /// <summary>A table's rows (a collection's documents, DynamoDB's items) deleted and not yet written; {noun} is row, document or item.</summary>
    public static string RowsDeleted(string noun, long count) =>
        $"{(noun == "document" ? Plural.Of(count, "document") : noun == "item" ? Plural.Of(count, "item") : Plural.Of(count, "row"))} deleted";

    /// <summary>A table's rows (a collection's documents, DynamoDB's items) added and not yet written; {noun} is row, document or item.</summary>
    public static string RowsAdded(string noun, long count) =>
        $"{(noun == "document" ? Plural.Of(count, "document") : noun == "item" ? Plural.Of(count, "item") : Plural.Of(count, "row"))} added";

    /// <summary>The grid's menu item deleting the rows chosen; {noun} is row, document or item.</summary>
    public static string DeleteRows(string noun, long rows) =>
        $"Delete {(noun == "document" ? Plural.Agreeing(rows, "Document", "Documents") : noun == "item" ? Plural.Agreeing(rows, "Item", "Items") : Plural.Agreeing(rows, "Row", "Rows"))}";

    /// <summary>A table's tip in a schema's diagram: its name as the database names it, how many columns it has, how many foreign keys it has to other tables, and how many of other tables' foreign keys refer to it.</summary>
    public static string DiagramTableTip(string table, long columns, long keys, long referred) =>
        $"{table}: {Plural.Of(columns, "column")}, {(keys == 0 ? "no foreign keys" : keys == 1 ? $"{Numbers.Said(keys)} foreign key" : $"{Numbers.Said(keys)} foreign keys")}; {(referred == 0 ? "no foreign key refers to it" : referred == 1 ? $"{Numbers.Said(referred)} foreign key refers to it" : $"{Numbers.Said(referred)} foreign keys refer to it")}";

    /// <summary>Two figures of one row set apart, as a plan step's cost beside its rows.</summary>
    public static string Apart(string first, string then) =>
        $"{first} · {then}";

    /// <summary>Two parts of a console's output, each statement's apart by an empty line.</summary>
    public static string Paragraphs(string first, string then) =>
        $"{first}\n\n{then}";

    /// <summary>A step of a statement's query plan in a console's Plan tab, its detail of several parts, each after the one before (on orders o using orders_pkey).</summary>
    public static string PlanDetail(string first, string then) =>
        $"{first} {then}";

    /// <summary>The question whether a connection's cloud sign-in goes to a server that is none of the cloud's own: {asked} is the question's first sentence (Orders now points to a different server.), {cloud} is Azure or AWS.</summary>
    public static string SignInServerNotClouds(string asked, string cloud) =>
        $"{asked} It isn't one of {cloud}'s, so whoever runs it gets your sign-in, which may work on your other {cloud} databases.";

    /// <summary>The question before statements that change data run on a connection marked production; {statements} are the statements themselves.</summary>
    public static string RunOnProductionAsked(string connection, long count, string statements) =>
        $"{connection} is marked production. {(count == 1 ? "This statement changes" : $"These {Numbers.Said(count)} statements change")} its data or schema:\n\n{statements}";

    /// <summary>Run with Parameters: what a query asks before it runs; 'quoted text' and NULL are SQL's own.</summary>
    public static string ParametersAsked(long statements, long parameters) =>
        $"{Plural.Agreeing(statements, "The statement takes", "The statements take")} {(parameters == 1 ? "a parameter" : $"{Numbers.Said(parameters)} parameters")}. Give each a value: a number, text, 'quoted text' or NULL.";

    /// <summary>The question before a file's rows are written into a new table on a connection marked production.</summary>
    public static string ImportOnProductionNewAsked(string connection, string file, string table) =>
        $"{connection} is marked production. Write the rows of {file} into a new table {table}?";

    /// <summary>The question before a file's rows are written into a table on a connection marked production.</summary>
    public static string ImportOnProductionAsked(string connection, string file, string table) =>
        $"{connection} is marked production. Write the rows of {file} into {table}?";

    /// <summary>Two counts said together.</summary>
    public static string Beside(string first, string then) => $"{first}, {then}";

    /// <summary>What one statement came to, and then the next.</summary>
    public static string Then(string first, string then) => $"{first}; {then}";

    /// <summary>The title of the question before a query console's UPDATE or DELETE with no WHERE runs.</summary>
    public static string EveryRowTitle(bool deletes) => deletes ? "Delete Every Row" : "Change Every Row";

    /// <summary>The question before a statement reaching every row of a table runs.</summary>
    public static string EveryRowAsked(string said) => $"{said} Once run, it can't be taken back.";

    /// <summary>A statement's place in a console's output where it changed rows in manual commit and its transaction is still open.</summary>
    public static string OutputRollsBack(string ran) => $"{ran}. Until it is committed, Roll Back takes it back";

    /// <summary>Asked before a table's changes are submitted to a database that keeps any value in any column (SQLite).</summary>
    public static string SubmitUnfitAsked(int count, string first, string database) =>
        $"{(count == 1 ? first : $"{Numbers.Said(count)} values don't fit their columns. The first: {first}")}. {database} would keep {(count == 1 ? "it" : "them")} as text, which may break what reads the column.";

    /// <summary>What Import Data came to where it left out rows holding values that don't fit their columns.</summary>
    public static string ImportedLeavingOut(string imported, long rows) =>
        $"{imported}, {Plural.Of(rows, "row")} left out";

    /// <summary>Asked before an import holding values that don't fit their columns.</summary>
    public static string ImportUnfitAsked(long rows, string file, bool keeps, string database) =>
        $"{(rows == 1 ? $"1 row of {file} holds" : $"{Numbers.Said(rows)} rows of {file} hold")} a value that doesn't fit its column. "
        + (keeps
            ? $"{(rows == 1 ? $"Written as it is, {database} keeps such a value" : $"Written as they are, {database} keeps such values")} as text, which may break what reads the column."
            : $"{(rows == 1 ? $"Written as it is, such a value is for {database} to judge: where it refuses it, nothing is written." : $"Written as they are, such values are for {database} to judge: where it refuses one, nothing is written.")}");

    public static string LeaveRowsOut(long rows) => rows == 1 ? "Leave This Row Out" : "Leave These Rows Out";

    public static string WriteAsTheyAre(long rows) => rows == 1 ? "Write It as It Is" : "Write Them as They Are";
}
