using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace WayfarerWanderer.Tests;

/// <summary>What a statement answers: its columns and rows, each value as text; or a failure's words.</summary>
internal sealed record StandInAnswer(string[] Columns, string[][] Rows, string? Error = null);

/// <summary>A PostgreSQL server of several databases as far as its driver sees one, on this computer's loopback: it takes any
/// login, reads each statement and answers what <paramref name="answer"/> says of it in the database connected to, every
/// column text. One that <c>asksPassword</c> has each client's in clear first and keeps it. For what a console asks of a server's databases where no server is there to ask.</summary>
internal sealed class PostgresStandIn : IDisposable
{
    private readonly TcpListener listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource stop = new();
    private readonly Func<string, string, Task<StandInAnswer?>> answer;
    private readonly bool asksPassword;
    private int came;

    public PostgresStandIn(Func<string, string, Task<StandInAnswer?>> answer, bool asksPassword = false)
    {
        this.asksPassword = asksPassword;
        this.answer = answer;
        listener.Start();
        _ = AcceptAsync();
    }

    /// <summary>Every statement asked, with the database it was asked in.</summary>
    public ConcurrentQueue<(string Database, string Sql)> Asked { get; } = [];

    /// <summary>Every password given, where it asks for one, and how many connections came at all.</summary>
    public ConcurrentQueue<string> Passwords { get; } = [];

    public int Came => Volatile.Read(ref came);

    public int Port => ((IPEndPoint)listener.LocalEndpoint).Port;

    public string ConnectionString(string database) =>
        $"Host=127.0.0.1;Port={Port};Username=ada;Database={database};SSL Mode=Disable;Pooling=False;Server Compatibility Mode=NoTypeLoading";

    public void Dispose()
    {
        stop.Cancel();
        listener.Stop();
        stop.Dispose();
    }

    private async Task AcceptAsync()
    {
        CancellationToken cancel = stop.Token;
        try
        {
            while (true)
            {
                _ = ServeAsync(await listener.AcceptTcpClientAsync(cancel), cancel);
            }
        }
        catch (Exception ended) when (ended is OperationCanceledException or SocketException or ObjectDisposedException)
        {
        }
    }

    private async Task ServeAsync(TcpClient client, CancellationToken cancel)
    {
        using TcpClient held = client;
        Interlocked.Increment(ref came);
        NetworkStream stream = client.GetStream();
        try
        {
            string? database = null;
            while (database is null)
            {
                byte[] opening = await BodyAsync(stream, cancel);
                int code = BinaryPrimitives.ReadInt32BigEndian(opening);
                if (code == 196608)
                {
                    string[] told = Encoding.UTF8.GetString(opening, 4, opening.Length - 4).Split('\0');
                    database = told[Array.IndexOf(told, "database") + 1];
                }
                else if (code == 80877102)
                {
                    // A cancel request ends with its connection.
                    return;
                }
                else
                {
                    await stream.WriteAsync("N"u8.ToArray(), cancel);
                }
            }
            using MemoryStream said = new();
            if (asksPassword)
            {
                Say(said, 'R', Int(3));
                await stream.WriteAsync(said.ToArray(), cancel);
                said.SetLength(0);
                await stream.ReadExactlyAsync(new byte[1], cancel);
                Passwords.Enqueue(Encoding.UTF8.GetString(await BodyAsync(stream, cancel)).TrimEnd('\0'));
            }
            Say(said, 'R', Int(0));
            foreach ((string name, string value) in new[] { ("server_version", "16.0"), ("client_encoding", "UTF8"), ("standard_conforming_strings", "on"), ("integer_datetimes", "on"), ("TimeZone", "UTC"), ("DateStyle", "ISO, MDY") })
            {
                Say(said, 'S', [.. Text(name), .. Text(value)]);
            }
            Say(said, 'K', [.. Int(1), .. Int(2)]);
            char state = 'I';
            Say(said, 'Z', [(byte)state]);
            string statement = string.Empty;
            StandInAnswer? now = null;
            bool failed = false;
            byte[] type = new byte[1];
            while (true)
            {
                await stream.WriteAsync(said.ToArray(), cancel);
                said.SetLength(0);
                await stream.ReadExactlyAsync(type, cancel);
                byte[] body = await BodyAsync(stream, cancel);
                switch ((char)type[0])
                {
                    case 'P':
                        int named = Array.IndexOf(body, (byte)0) + 1;
                        statement = Encoding.UTF8.GetString(body, named, Array.IndexOf(body, (byte)0, named) - named);
                        Say(said, '1', []);
                        break;
                    case 'B':
                        Say(said, '2', []);
                        break;
                    case 'D' when !failed:
                        now = await AnswerAsync(statement);
                        failed = Describe(said, now);
                        break;
                    case 'E' when !failed:
                        Finish(said, now, statement);
                        break;
                    case 'S':
                        failed = false;
                        Say(said, 'Z', [(byte)state]);
                        break;
                    case 'Q':
                        statement = Encoding.UTF8.GetString(body, 0, body.Length - 1);
                        now = await AnswerAsync(statement);
                        if (!Describe(said, now, simple: true))
                        {
                            Finish(said, now, statement);
                        }
                        Say(said, 'Z', [(byte)state]);
                        break;
                    case 'X':
                        return;
                }
            }

            async Task<StandInAnswer?> AnswerAsync(string sql)
            {
                Asked.Enqueue((database, sql));
                string first = sql.TrimStart().Split(' ', ';', '\n')[0].ToUpperInvariant();
                state = first is "BEGIN" or "START" ? 'T' : first is "COMMIT" or "ROLLBACK" ? 'I' : state;
                return first is "SELECT" ? await answer(database, sql) ?? new StandInAnswer(["none"], []) : null;
            }
        }
        catch (Exception ended) when (ended is IOException or OperationCanceledException or ObjectDisposedException or SocketException)
        {
        }
    }

    private static bool Describe(MemoryStream said, StandInAnswer? now, bool simple = false)
    {
        if (now?.Error is { } error)
        {
            Say(said, 'E', [(byte)'S', .. Text("ERROR"), (byte)'V', .. Text("ERROR"), (byte)'C', .. Text("42P01"), (byte)'M', .. Text(error), 0]);
            return true;
        }
        if (now is null)
        {
            if (!simple)
            {
                Say(said, 'n', []);
            }
            return false;
        }
        // Each column text, whose bytes are the same whichever form the driver asks for.
        Say(said, 'T', [.. Short(now.Columns.Length), .. now.Columns.SelectMany(c => (byte[])[.. Text(c), .. Int(0), .. Short(0), .. Int(25), .. Short(-1), .. Int(-1), .. Short(1)])]);
        return false;
    }

    private static void Finish(MemoryStream said, StandInAnswer? now, string statement)
    {
        foreach (string[] row in now?.Rows ?? [])
        {
            Say(said, 'D', [.. Short(row.Length), .. row.SelectMany(v => (byte[])[.. Int(Encoding.UTF8.GetByteCount(v)), .. Encoding.UTF8.GetBytes(v)])]);
        }
        Say(said, 'C', Text(now is null ? statement.TrimStart().Split(' ', ';')[0].ToUpperInvariant() : $"SELECT {now.Rows.Length}"));
    }

    private static async Task<byte[]> BodyAsync(NetworkStream stream, CancellationToken cancel)
    {
        byte[] length = new byte[4];
        await stream.ReadExactlyAsync(length, cancel);
        byte[] body = new byte[BinaryPrimitives.ReadInt32BigEndian(length) - 4];
        await stream.ReadExactlyAsync(body, cancel);
        return body;
    }

    private static void Say(MemoryStream into, char type, byte[] body)
    {
        into.WriteByte((byte)type);
        into.Write(Int(body.Length + 4));
        into.Write(body);
    }

    private static byte[] Text(string text) => [.. Encoding.UTF8.GetBytes(text), 0];

    private static byte[] Int(int value)
    {
        byte[] bytes = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(bytes, value);
        return bytes;
    }

    private static byte[] Short(int value) => Int(value)[2..];
}
