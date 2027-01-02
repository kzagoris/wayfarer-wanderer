// From Passenger 32c967849 src/Passenger.App/Database/SqlSession.cs, MIT (notices/Passenger/LICENSE): English
// literals in place of Words. How a transaction ends within a run is from Passenger 2c2801b19, with a commit PostgreSQL answers
// by rolling back, and one whose answer is lost, said as what they are.
using System.Data;
using System.Data.Common;
using Npgsql;
using Passenger.Core;

namespace WayfarerWanderer.App.Shell.Database;

/// <summary>A console's connection held open in manual commit: its statements run in a transaction begun by the first of
/// them, which stays open across runs until Commit or Rollback ends it, the connection kept for the next. Used by one run
/// at a time, off the window's thread; let go of, an open transaction is rolled back as the connection closes.</summary>
public sealed class SqlSession(DatabaseSource source, DbConnection connection) : IAsyncDisposable
{
    private DbTransaction? transaction;

    /// <summary>The connection it was opened on, its mark as it was then.</summary>
    public DatabaseSource Source { get; } = source;

    /// <summary>Whether a transaction is open, begun by a statement and not yet committed or rolled back.</summary>
    public bool InTransaction => transaction is not null;

    /// <summary>How many statements ran in the transaction open, and how many rows they changed.</summary>
    public int Statements { get; private set; }

    public int Changed { get; private set; }

    /// <summary>Whether a statement failed the transaction open, so PostgreSQL takes nothing more in it and rolls it back.</summary>
    public bool Failed { get; private set; }

    /// <summary>Whether the connection was lost, so nothing more runs on it.</summary>
    internal bool Broken => connection.State is ConnectionState.Closed or ConnectionState.Broken;

    /// <summary>The transactions that ended while the last run ran, each by what ended it (commit or rollback for the run's own
    /// COMMIT or ROLLBACK, schema for a change of schema its database commits with, prepare, undone where a statement that
    /// failed took it back whole, else lost) and the statements it held.</summary>
    private readonly List<(string By, int Statements)> ended = [];

    /// <summary>What a run came to, then what is true of its statements now: those a transaction ended with as it ran, and
    /// those the open one holds.</summary>
    internal string Said(string said) => !InTransaction ? SaidEnded(said)
        : Failed ? $"{SaidEnded(said)} · the transaction failed with it: nothing in it can be committed, roll it back to go on"
        : $"{SaidEnded(said)} · transaction open: {Plural.Of(Statements, "statement")}, {Plural.Of(Changed, "row")} changed";

    /// <summary>What a run came to, then what its transactions ended with as it ran.</summary>
    internal string SaidEnded(string said)
    {
        foreach (IGrouping<string, int> by in ended.GroupBy(e => e.By, e => e.Statements))
        {
            said = DatabaseText.EndedInRun(said, by.Key, by.Sum(), Source.Engine.Title);
        }
        return said;
    }

    /// <summary>Whether the last run lost statements its transaction held, their database having taken them back unasked.</summary>
    internal bool LostInRun => ended.Any(e => e.By is "lost" or "undone");

    internal static async Task<SqlSession> OpenAsync(DatabaseSource source, CancellationToken cancel) =>
        new(source, await DatabaseClient.OpenAsync(source, cancel, transacted: false));

    /// <summary>Whether its runs are marked read-only where the engine holds a read-only connection's reads in a read-only
    /// transaction (<see cref="SqlEngine.ReadsInReadOnlyTransaction"/>), each in one of its own, which its driver's transactions
    /// cannot begin and nothing is left in to commit.</summary>
    private bool ReadsOnly => Source is { Engine: SqlEngine { ReadsInReadOnlyTransaction: true }, Mark: DatabaseMark.ReadOnly };

    private const string Savepoint = "wayfarer_open";

    /// <summary>The database the connection stood in as it was opened.</summary>
    private readonly string opened = connection.Database;

    /// <summary>The database its next statement runs in, which a USE may have changed since it was opened; empty where it stands in none.</summary>
    internal string Standing { get; private set; } = connection.Database;

    /// <summary>Whether it stands in another database of its server than it was opened in, where a console says which.</summary>
    internal bool Moved => Source.Engine.PicksDatabase && Standing != opened;

    /// <summary>Whether the connection itself is out of the transaction begun on it: it was lost, SQLite rolls one back by itself
    /// (an INSERT OR ROLLBACK, a trigger's RAISE), and SQL Server's driver lets go of one a batch ended.</summary>
    private bool Lost => transaction is { } open && (Broken || open.Connection is null
        || connection is Microsoft.Data.Sqlite.SqliteConnection { Handle: { } handle } && SQLitePCL.raw.sqlite3_get_autocommit(handle) != 0);

    /// <summary>The transaction a statement about to run is held in, begun where none is open or the last was lost, so none is
    /// ever written for good unasked.</summary>
    internal async Task<DbTransaction> HeldAsync(CancellationToken cancel)
    {
        if (Lost)
        {
            await LetGoInRunAsync("lost");
        }
        // SQLite's transaction locks the file for writing only once a statement writes, as the others' do their rows.
        return transaction ??= connection is Microsoft.Data.Sqlite.SqliteConnection sqlite ? sqlite.BeginTransaction(deferred: true) : await connection.BeginTransactionAsync(cancel);
    }

    /// <summary>Takes a BEGIN, COMMIT or ROLLBACK among a run's statements as the console's own: null where the run is none, else
    /// why it did not end as asked, empty where it did. A BEGIN has nothing to open, as every statement stands in a transaction.</summary>
    internal async Task<string?> EndsAsync(string run, CancellationToken cancel)
    {
        if (SqlText.TransactionOf(run, Source.Kind) is not { } asked)
        {
            return null;
        }
        if (asked == SqlTransaction.Begin)
        {
            return string.Empty;
        }
        int statements = Statements;
        bool commit = asked == SqlTransaction.Commit;
        if (!await EndAsync(commit, cancel))
        {
            return Refusals.TransactionRolledBack(Source.Engine.Title, statements);
        }
        Ended(commit ? "commit" : "rollback", statements);
        return string.Empty;
    }

    /// <summary>Lets go of the transaction where the statement just run ended it on the server, whatever the driver has seen of
    /// it and whether or not it <paramref name="ran"/>: MySQL commits before a change of schema that then fails, and rolls the
    /// whole transaction back where any statement loses a deadlock.</summary>
    internal async Task SettleAsync(string run, bool ran)
    {
        if (transaction is null)
        {
            return;
        }
        bool prepares = ran && SqlText.Prepares(run, Source.Kind);
        bool mayCommit = SqlText.MayCommit(run, Source.Kind);
        if (prepares || Lost || (mayCommit || !ran && Source.Engine.SchemaChangesCommit) && !await RunsOnAsync())
        {
            await LetGoInRunAsync(prepares ? "prepare" : Broken ? "lost" : mayCommit && SqlText.EffectOf(run, Source.Kind) == SqlEffect.ChangesSchema ? "schema"
                : ran || mayCommit || SqlText.HoldsCommit(run, Source.Kind) ? "lost" : "undone");
            return;
        }
        Failed = !ran && await FailedAsync(CancellationToken.None);
    }

    /// <summary>Whether PostgreSQL takes nothing more in the transaction open but its end, since a statement in it failed.</summary>
    private async Task<bool> FailedAsync(CancellationToken cancel)
    {
        if (!Source.Engine.SpeaksPostgres)
        {
            return false;
        }
        try
        {
            await AnswerAsync("SELECT 1", cancel);
            return false;
        }
        catch (PostgresException refused) when (refused.SqlState == PostgresErrorCodes.InFailedSqlTransaction)
        {
            return true;
        }
        catch (Exception gone) when (gone is DbException or InvalidOperationException or IOException && Broken)
        {
            return false;
        }
    }

    /// <summary>Whether the transaction is still open on the server: MySQL keeps a savepoint in one alone, so releasing one just
    /// set fails where none is open, and those the person set stand; Snowflake is asked. One that can't be asked counts as
    /// ended, so the next statement begins one.</summary>
    private async Task<bool> RunsOnAsync()
    {
        try
        {
            if (Source.Engine.OpenTransactionQuery is { } query)
            {
                return await AnswerAsync(query, CancellationToken.None) is not (null or DBNull);
            }
            await transaction!.SaveAsync(Savepoint, CancellationToken.None);
            await transaction.ReleaseAsync(Savepoint, CancellationToken.None);
            return true;
        }
        catch (Exception gone) when (gone is DbException or InvalidOperationException or NotSupportedException)
        {
            IdeLog.Write(IdeLog.Ide, $"Database: a console's transaction ended with its statement: {gone.Message}");
            return false;
        }
    }

    private async Task<object?> AnswerAsync(string query, CancellationToken cancel)
    {
        await using DbCommand command = connection.CreateCommand();
        command.CommandText = query;
        command.Transaction = transaction;
        return await command.ExecuteScalarAsync(cancel);
    }

    private void Ended(string by, int statements)
    {
        if (statements > 0)
        {
            ended.Add((by, statements));
        }
    }

    /// <summary>Lets go of a transaction the server has ended already, so nothing is left to tell it.</summary>
    private async Task LetGoInRunAsync(string by)
    {
        DbTransaction gone = transaction!;
        Ended(by, Statements);
        Forget();
        try
        {
            await gone.DisposeAsync();
        }
        catch (Exception over) when (over is DbException or InvalidOperationException or IOException)
        {
            IdeLog.Write(IdeLog.Ide, $"Database: a transaction had ended already: {over.Message}");
        }
    }

    private void Forget()
    {
        transaction = null;
        Statements = 0;
        Changed = 0;
        Failed = false;
    }

    /// <summary>Runs statements each in the transaction open then (<see cref="HeldAsync"/>), each saying it ran in the
    /// database <paramref name="asked"/>'s console chooses now, which a USE may have changed since the session opened, and learns where the session stands after them, however they ended.</summary>
    internal async Task<bool> RunAsync(IReadOnlyList<string> runs, int limit, Action<SqlResult> told, CancellationToken cancel, IReadOnlyDictionary<string, string>? values = null,
        DatabaseSource? asked = null)
    {
        try
        {
            return await RunHeldAsync(runs, limit, told, cancel, values, asked);
        }
        finally
        {
            Standing = await StandingNowAsync();
        }
    }

    /// <summary>The session's database, asked of the server where its driver may not know.</summary>
    private async Task<string> StandingNowAsync()
    {
        try
        {
            return Source.Engine.StandingQuery is { } query ? await AnswerAsync(query, CancellationToken.None) as string ?? string.Empty : connection.Database;
        }
        catch (Exception gone) when (gone is DbException or InvalidOperationException)
        {
            IdeLog.Write(IdeLog.Ide, $"Database: a console's session could not be asked its database: {gone.Message}");
            return connection.Database;
        }
    }

    private async Task<bool> RunHeldAsync(IReadOnlyList<string> runs, int limit, Action<SqlResult> told, CancellationToken cancel, IReadOnlyDictionary<string, string>? values,
        DatabaseSource? asked)
    {
        DatabaseSource source = asked is null ? Source : Source with { Chosen = asked.Chosen };
        ended.Clear();
        if (ReadsOnly)
        {
            await DatabaseClient.BeginReadOnlyAsync(connection, cancel);
            try
            {
                return await DatabaseClient.RunOnAsync(source, connection, null, runs, limit, told, cancel, values);
            }
            finally
            {
                await EndReadOnlyAsync();
            }
        }
        return await DatabaseClient.RunOnAsync(source, connection, null, runs, limit, result =>
        {
            if (InTransaction && result.Error is null && SqlText.TransactionOf(result.Statement, Source.Kind) is null)
            {
                Statements++;
                Changed += Math.Max(0, result.Affected);
            }
            told(result);
        }, cancel, values, held: this);
    }

    /// <summary>Commits the transaction open, or rolls it back, the connection kept for the next statement: false where a commit
    /// was asked and PostgreSQL rolled back instead, as a statement of it had failed. A connection lost before the commit was
    /// sent saved nothing; one lost before its answer came may have, which is said as not known.</summary>
    internal async Task<bool> EndAsync(bool commit, CancellationToken cancel)
    {
        if (transaction is not { } open)
        {
            return true;
        }
        bool sent = false;
        try
        {
            // PostgreSQL answers the COMMIT of a failed transaction by rolling it back, with no error: it is asked first.
            if (commit && await FailedAsync(cancel))
            {
                await open.RollbackAsync(cancel);
                return false;
            }
            if (commit && Broken)
            {
                throw new DatabaseClientException(Refusals.CommitNotSent);
            }
            if (commit)
            {
                sent = true;
                if (Source.Engine.NestedCommit is { } nested)
                {
                    await AnswerAsync(nested, cancel);
                }
                await DatabaseClient.CommitAsync(Source, connection, open);
            }
            else if (!Broken)
            {
                await open.RollbackAsync(cancel);
            }
            return true;
        }
        catch (Exception lost) when (sent && lost is not PostgresException && (Broken || lost is OperationCanceledException))
        {
            throw new DatabaseClientException(Refusals.CommitUnknown, lost);
        }
        catch (Exception lost) when (!commit && Broken && lost is DbException or InvalidOperationException or IOException)
        {
            // The server rolls back what a lost connection left open.
            IdeLog.Write(IdeLog.Ide, $"Database: the connection was lost as its transaction was rolled back: {lost.Message}");
            return true;
        }
        finally
        {
            Forget();
            try
            {
                await open.DisposeAsync();
            }
            catch (Exception over) when (over is DbException or InvalidOperationException or IOException)
            {
                IdeLog.Write(IdeLog.Ide, $"Database: a transaction had ended already: {over.Message}");
            }
        }
    }

    /// <summary>Ends a run's read-only transaction, so the next reads what was written since; one a statement of the run
    /// ended itself (its COMMIT) has none left to end.</summary>
    private async Task EndReadOnlyAsync()
    {
        try
        {
            await using DbCommand end = connection.CreateCommand();
            end.CommandText = "ROLLBACK";
            await end.ExecuteNonQueryAsync(CancellationToken.None);
        }
        catch (DbException ended)
        {
            IdeLog.Write(IdeLog.Ide, $"Database: a read-only run's transaction had ended already: {ended.Message}");
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (transaction is { } open)
        {
            transaction = null;
            await open.DisposeAsync();
        }
        await connection.DisposeAsync();
    }
}
