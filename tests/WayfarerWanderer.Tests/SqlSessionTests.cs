using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using Npgsql;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Database;

namespace WayfarerWanderer.Tests;

/// <summary>How a console's transaction ends on PostgreSQL, over a stand-in connection that answers as its server does: a
/// COMMIT after an error rolls back and says no error, and a connection may be lost before a commit or while it is answered.</summary>
public sealed class SqlSessionTests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static readonly DatabaseSource Source = new("shop", DatabaseKind.Postgres, "") { ConnectionString = "Host=shop" };

    [Fact]
    public async Task ACommitAfterAnErrorIsSaidRolledBack()
    {
        StandIn server = new();
        await using SqlSession session = new(Source, server);
        await session.RunAsync(["insert into t values (1)", "select broken"], 10, _ => { }, Cancel);
        Assert.True(session is { InTransaction: true, Failed: true, Statements: 1 });
        Assert.Contains("roll it back", session.Said(""), StringComparison.Ordinal);
        Assert.False(await session.EndAsync(true, Cancel));
        Assert.False(session.InTransaction);
        Assert.Equal(["BEGIN", "insert into t values (1)", "select broken", "SELECT 1", "SELECT 1", "ROLLBACK"], server.Heard);
    }

    [Fact]
    public async Task ACommitInTheScriptIsTheConsolesOwn()
    {
        StandIn server = new();
        await using SqlSession session = new(Source, server);
        List<SqlResult> results = [];
        await session.RunAsync(["insert into t values (1)", "commit", "insert into t values (2)"], 10, results.Add, Cancel);
        Assert.All(results, r => Assert.Null(r.Error));
        Assert.True(session is { InTransaction: true, Statements: 1 });
        Assert.Contains("1 statement committed by the script", session.Said(""), StringComparison.Ordinal);
        Assert.True(await session.EndAsync(true, Cancel));
        Assert.Equal(2, server.Heard.Count(h => h == "COMMIT"));
        Assert.DoesNotContain("commit", server.Heard);

        // One written after an error stops the script, nothing after it running as if it had been saved.
        await session.RunAsync(["select broken"], 10, _ => { }, Cancel);
        results.Clear();
        Assert.False(await session.RunAsync(["commit", "insert into t values (3)"], 10, results.Add, Cancel));
        Assert.StartsWith("Not committed", Assert.Single(results).Error, StringComparison.Ordinal);
        Assert.False(session.InTransaction);
    }

    [Fact]
    public async Task AConnectionLostSaysWhetherTheCommitWasSent()
    {
        StandIn before = new();
        await using (SqlSession session = new(Source, before))
        {
            await session.RunAsync(["insert into t values (1)"], 10, _ => { }, Cancel);
            before.Lose();
            Assert.Equal(Refusals.CommitNotSent, (await Assert.ThrowsAsync<DatabaseClientException>(() => session.EndAsync(true, Cancel))).Message);
        }
        StandIn during = new() { LosesCommit = true };
        await using (SqlSession session = new(Source, during))
        {
            await session.RunAsync(["insert into t values (1)"], 10, _ => { }, Cancel);
            Assert.Equal(Refusals.CommitUnknown, (await Assert.ThrowsAsync<DatabaseClientException>(() => session.EndAsync(true, Cancel))).Message);
        }
    }

    private sealed class StandIn : DbConnection
    {
        private ConnectionState state = ConnectionState.Open;
        private bool failed;

        public List<string> Heard { get; } = [];
        public bool LosesCommit { get; init; }

        public void Lose() => state = ConnectionState.Closed;

        public int Answer(string sql)
        {
            Check();
            Heard.Add(sql);
            if (failed)
            {
                throw new PostgresException("current transaction is aborted", "ERROR", "ERROR", PostgresErrorCodes.InFailedSqlTransaction);
            }
            if (sql.Contains("broken", StringComparison.Ordinal))
            {
                failed = true;
                throw new PostgresException("no such column", "ERROR", "ERROR", PostgresErrorCodes.UndefinedColumn);
            }
            return 1;
        }

        public void End(string how)
        {
            if (how == "COMMIT" && LosesCommit)
            {
                Lose();
            }
            Check();
            Heard.Add(how);
            failed = false;
        }

        private void Check()
        {
            if (state != ConnectionState.Open)
            {
                throw new NpgsqlException("Exception while reading from stream");
            }
        }

        [AllowNull]
        public override string ConnectionString { get; set; } = string.Empty;
        public override string Database => "shop";
        public override string DataSource => "shop";
        public override string ServerVersion => "17";
        public override ConnectionState State => state;
        public override void ChangeDatabase(string databaseName) => throw new NotSupportedException();
        public override void Close() => state = ConnectionState.Closed;
        public override void Open() => state = ConnectionState.Open;

        protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel)
        {
            Heard.Add("BEGIN");
            return new Held(this);
        }

        protected override DbCommand CreateDbCommand() => new Command(this);
    }

    private sealed class Held(StandIn server) : DbTransaction
    {
        public override IsolationLevel IsolationLevel => IsolationLevel.ReadCommitted;
        protected override DbConnection DbConnection => server;
        public override void Commit() => server.End("COMMIT");
        public override void Rollback() => server.End("ROLLBACK");
    }

    private sealed class Command(StandIn server) : DbCommand
    {
        [AllowNull]
        public override string CommandText { get; set; } = string.Empty;
        public override int CommandTimeout { get; set; }
        public override CommandType CommandType { get; set; }
        public override bool DesignTimeVisible { get; set; }
        public override UpdateRowSource UpdatedRowSource { get; set; }
        protected override DbConnection? DbConnection { get; set; } = server;
        protected override DbParameterCollection DbParameterCollection => throw new NotSupportedException();
        protected override DbTransaction? DbTransaction { get; set; }
        public override void Cancel()
        {
        }
        public override int ExecuteNonQuery() => server.Answer(CommandText);
        public override object ExecuteScalar() => server.Answer(CommandText);
        public override void Prepare()
        {
        }
        protected override DbParameter CreateDbParameter() => throw new NotSupportedException();
        protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior)
        {
            server.Answer(CommandText);
            return new DataTable().CreateDataReader();
        }
    }
}
