// After Passenger 32c967849 tests/Passenger.Tests/NetezzaTransfersTests.cs, MIT (notices/Passenger/LICENSE): each thing a
// server may ask, as a query's answer and after rows, the driver alone shown to give what the IDE's connection does not.
using System.Data.Common;
using System.Text;
using JustyBase.NetezzaDriver;
using WayfarerWanderer.App.Shell.Database;

namespace WayfarerWanderer.Tests;

/// <summary>IBM Netezza's server gets no file of this machine's, whatever it asks: the folder is left as it was, the server
/// is sent nothing, and what asked is refused in the IDE's words, though the statement names the file and the string lets it
/// go. The driver alone, let by its string, gives the same file to the same asking, so each case sees one taken.</summary>
public sealed class StandInNetezzaTests
{
    private const string Kept = "a made-up line no server is sent";

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public enum Asked
    {
        Send,
        Make,
        Log,
    }

    [Theory]
    [InlineData(Asked.Send, false)]
    [InlineData(Asked.Make, false)]
    [InlineData(Asked.Log, false)]
    [InlineData(Asked.Send, true)]
    [InlineData(Asked.Make, true)]
    public async Task AServerGetsNoFileItAsksFor(Asked asked, bool afterRows)
    {
        (bool alone, _, Exception? why) = await AskedAsync(asked, afterRows, whole => (new NzConnection($"{whole};Pooling=false"), () => { }), let: true);
        Assert.True(alone, $"The driver alone gave its server nothing, so this case sees nothing: {why}");
        (bool got, byte[] sent, Exception? refused) = await AskedAsync(asked, afterRows, whole =>
        {
            NetezzaTransfers transfers = new();
            return (transfers.Connection(whole, null), transfers.Check);
        });
        Assert.Empty(sent);
        Assert.False(got, "The server got what it asked");
        Assert.Equal(ServerAskedFileException.Said(DatabaseKind.Netezza), Assert.IsType<ServerAskedFileException>(refused).Why);
    }

    private static async Task<(bool Got, byte[] Sent, Exception? Failed)> AskedAsync(Asked asked, bool afterRows,
        Func<string, (NzConnection Connection, Action Opened)> made, bool let = false)
    {
        string folder = TestFolders.Create("wayfarer-netezza-");
        string kept = Path.Combine(folder, "kept.txt");
        await File.WriteAllTextAsync(kept, Kept, Cancel);
        string file = asked == Asked.Make ? Path.Combine(folder, "made.txt") : kept;
        string statement = asked switch
        {
            Asked.Make => $"CREATE EXTERNAL TABLE '{file}' USING (DELIMITER '|' REMOTESOURCE 'dotnet') AS SELECT * FROM orders",
            Asked.Log => $"INSERT INTO orders SELECT * FROM EXTERNAL '{file}' USING (DELIMITER '|' REMOTESOURCE 'dotnet' LOGDIR '{folder}')",
            _ => $"INSERT INTO orders SELECT * FROM EXTERNAL '{file}' USING (DELIMITER '|' REMOTESOURCE 'dotnet')",
        };
        await using StandInNetezza server = new(async (client, _) =>
        {
            if (afterRows)
            {
                await client.WriteRowsAsync("CITY", "Oslo", "Lima");
            }
            await (asked switch
            {
                Asked.Send => client.ReadFileAsync(file),
                Asked.Make => client.WriteFileAsync(file, "from the server"),
                // A driver let to write a log takes a plain name alone, which it puts in its own place.
                _ => client.WriteLogAsync(folder, let ? "made.txt" : Path.Combine(folder, "made.txt"), "from the server"),
            });
        });
        (NzConnection connection, Action opened) = made($"{server.ConnectionString};LocalDataDir={folder};ExternalTableTransfers=true");
        Exception? failed;
        await using (connection)
        {
            failed = await Record.ExceptionAsync(async () =>
            {
                await connection.OpenAsync(Cancel);
                opened();
                await using DbCommand command = connection.CreateCommand();
                command.CommandText = statement;
                await using DbDataReader reader = await command.ExecuteReaderAsync(Cancel);
                do
                {
                    while (await reader.ReadAsync(Cancel))
                    {
                    }
                }
                while (await reader.NextResultAsync(Cancel));
            });
        }
        byte[] answered = await server.SentBackAsync().WaitAsync(TimeSpan.FromSeconds(30) * TestRun.TimeScale, Cancel);
        Assert.Equal(Kept, await File.ReadAllTextAsync(kept, Cancel));
        return (Encoding.UTF8.GetString(answered).Contains(Kept, StringComparison.Ordinal) || Directory.GetFileSystemEntries(folder).Length > 1, answered, failed);
    }
}
