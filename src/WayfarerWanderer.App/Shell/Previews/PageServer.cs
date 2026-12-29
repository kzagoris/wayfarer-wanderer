using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Passenger.Core;

namespace WayfarerWanderer.App.Shell.Previews;

/// <summary>What gives an HTML preview's web view its page: a server on this machine's loopback alone, at a port of the
/// system's choosing, answering with the page last given (<see cref="ServedPage"/>) and nothing without its secret. It
/// takes GET and HEAD of its own host's name only, so no name pointed at loopback reaches it, reads no more than a request's
/// head, and holds a bounded number of connections, each closed once answered. Disposed, its port and every connection
/// are let go.</summary>
public sealed class PageServer : IDisposable
{
    /// <summary>The most a request's head may be.</summary>
    private const int MostHead = 16 * 1024;

    /// <summary>The most connections answered at once; the next wait for one to end.</summary>
    private const int MostConnections = 32;

    /// <summary>How long a connection may take to say what it asks.</summary>
    private static readonly TimeSpan Asking = TimeSpan.FromSeconds(10);

    private readonly TcpListener listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource closing = new();
    private readonly SemaphoreSlim places = new(MostConnections);
    private volatile ServedPage? serving;

    public PageServer()
    {
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        // macOS lets a program's web view load plain HTTP of an unqualified name of this machine (Info.plist's
        // NSAllowsLocalNetworking), which an address in numbers is not.
        Host = new Uri(string.Create(CultureInfo.InvariantCulture, $"http://{(OperatingSystem.IsMacOS() ? "localhost" : "127.0.0.1")}:{port}/"));
        Ended = BackgroundWork.Unheld(AcceptAsync);
    }

    /// <summary>Its scheme, name and port.</summary>
    public Uri Host { get; }

    /// <summary>Ends once it takes no more connections.</summary>
    public Task Ended { get; }

    /// <summary>Answers with a page from now on, and the one before it no more.</summary>
    public void Serve(ServedPage page)
    {
        serving?.End();
        serving = page;
    }

    private async Task AcceptAsync()
    {
        CancellationToken closed = closing.Token;
        try
        {
            while (true)
            {
                await places.WaitAsync(closed);
                TcpClient client = await listener.AcceptTcpClientAsync(closed);
                IdeErrors.Observe(AnswerAsync(client, closed));
            }
        }
        catch (Exception error) when (closed.IsCancellationRequested && error is OperationCanceledException or ObjectDisposedException or SocketException)
        {
        }
        catch (SocketException error)
        {
            IdeErrors.Write($"The HTML preview's server takes no more requests: {error.Message}");
        }
        finally
        {
            listener.Stop();
        }
    }

    private async Task AnswerAsync(TcpClient client, CancellationToken closed)
    {
        try
        {
            using (client)
            {
                client.NoDelay = true;
                await using NetworkStream stream = client.GetStream();
                await AnswerAsync(stream, closed);
            }
        }
        catch (Exception error) when (error is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
        {
            // The web view went on to another page, or the preview closed.
        }
        finally
        {
            places.Release();
        }
    }

    private async Task AnswerAsync(NetworkStream stream, CancellationToken closed)
    {
        string? head;
        using (CancellationTokenSource asking = CancellationTokenSource.CreateLinkedTokenSource(closed))
        {
            asking.CancelAfter(Asking);
            head = await HeadAsync(stream, asking.Token);
        }
        string[] lines = head?.Split("\r\n") ?? [];
        string[] asked = lines.Length > 0 ? lines[0].Split(' ') : [];
        if (asked.Length != 3 || !asked[1].StartsWith('/') || HeaderOf(lines, "Host") is not { } host
            || !string.Equals(host, Host.Authority, StringComparison.OrdinalIgnoreCase)
            || !Uri.TryCreate(Host.GetLeftPart(UriPartial.Authority) + asked[1], UriKind.Absolute, out Uri? address))
        {
            await SayAsync(stream, 400, "Bad Request", null, closed);
            return;
        }
        if (asked[0] is not ("GET" or "HEAD"))
        {
            await SayAsync(stream, 405, "Method Not Allowed", "Allow: GET, HEAD", closed);
            return;
        }
        ServedPage? page = serving;
        if (page?.Moved(address, Uri.TryCreate(HeaderOf(lines, "Referer"), UriKind.Absolute, out Uri? referrer) ? referrer : null) is { } moved)
        {
            await SayAsync(stream, 307, "Temporary Redirect", $"Location: {moved.AbsoluteUri}", closed);
            return;
        }
        PageAnswer answer = page is null ? PageAnswer.Missing : await page.AnswerAsync(address, closed);
        await using Stream? sent = Open(ref answer);
        if (sent is null)
        {
            await SayAsync(stream, answer.Status, answer.Reason, null, closed);
            return;
        }
        long length = sent.Length;
        (long from, long to)? part = HeaderOf(lines, "Range") is { } range ? PartOf(range, length) : null;
        long start = part?.from ?? 0;
        long count = part is { } wanted ? wanted.to - wanted.from + 1 : length;
        StringBuilder headers = new(answer.Headers);
        headers.Append("\r\nAccept-Ranges: bytes");
        if (part is { } said)
        {
            headers.Append(CultureInfo.InvariantCulture, $"\r\nContent-Range: bytes {said.from}-{said.to}/{length}");
        }
        await HeadersAsync(stream, part is null ? 200 : 206, part is null ? "OK" : "Partial Content", headers.ToString(), count, closed);
        if (asked[0] == "GET" && count > 0)
        {
            sent.Position = start;
            await CopyAsync(sent, stream, count, closed);
        }
    }

    /// <summary>The bytes an answer sends; null, the answer then that nothing is there, where its file cannot be read.</summary>
    private static Stream? Open(ref PageAnswer answer)
    {
        try
        {
            return answer.Open();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            answer = PageAnswer.Missing;
            return null;
        }
    }

    /// <summary>A request's head, up to its empty line; null for one too long or cut short.</summary>
    private static async Task<string?> HeadAsync(NetworkStream stream, CancellationToken cancel)
    {
        byte[] read = new byte[MostHead];
        int length = 0;
        while (length < read.Length)
        {
            int more = await stream.ReadAsync(read.AsMemory(length), cancel);
            if (more == 0)
            {
                return null;
            }
            int before = Math.Max(0, length - 3);
            length += more;
            int end = read.AsSpan(before, length - before).IndexOf("\r\n\r\n"u8);
            if (end >= 0)
            {
                return Encoding.Latin1.GetString(read, 0, before + end);
            }
        }
        return null;
    }

    private static string? HeaderOf(string[] lines, string name)
    {
        foreach (string line in lines.AsSpan(1))
        {
            if (line.Length > name.Length && line[name.Length] == ':' && line.StartsWith(name, StringComparison.OrdinalIgnoreCase))
            {
                return line[(name.Length + 1)..].Trim();
            }
        }
        return null;
    }

    /// <summary>The one part of a file a request asks for (a video's, as it is sought), or null to send it whole.</summary>
    internal static (long From, long To)? PartOf(string range, long length)
    {
        if (!range.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase) || range.Contains(',') || length == 0)
        {
            return null;
        }
        string[] ends = range[6..].Split('-');
        if (ends.Length != 2)
        {
            return null;
        }
        bool starts = long.TryParse(ends[0], NumberStyles.None, CultureInfo.InvariantCulture, out long from);
        bool stops = long.TryParse(ends[1], NumberStyles.None, CultureInfo.InvariantCulture, out long to);
        if (!starts)
        {
            return stops && to > 0 && ends[0].Length == 0 ? (Math.Max(0, length - to), length - 1) : null;
        }
        if (!stops && ends[1].Length > 0 || from >= length || stops && to < from)
        {
            return null;
        }
        return (from, stops ? Math.Min(to, length - 1) : length - 1);
    }

    private static async Task CopyAsync(Stream from, NetworkStream to, long count, CancellationToken cancel)
    {
        byte[] some = new byte[64 * 1024];
        while (count > 0)
        {
            int read = await from.ReadAsync(some.AsMemory(0, (int)Math.Min(some.Length, count)), cancel);
            if (read == 0)
            {
                return;
            }
            await to.WriteAsync(some.AsMemory(0, read), cancel);
            count -= read;
        }
    }

    private static Task SayAsync(NetworkStream stream, int status, string reason, string? header, CancellationToken cancel) =>
        HeadersAsync(stream, status, reason, header is null ? "Cache-Control: no-store" : $"Cache-Control: no-store\r\n{header}", 0, cancel);

    private static async Task HeadersAsync(NetworkStream stream, int status, string reason, string headers, long length, CancellationToken cancel) =>
        await stream.WriteAsync(Encoding.Latin1.GetBytes(string.Create(CultureInfo.InvariantCulture,
            // The secret in the page's address is told to nothing but this server, and a file is what it is said to be: none is
            // read as a script or a page for what its text looks like.
            $"HTTP/1.1 {status} {reason}\r\n{headers}\r\nContent-Length: {length}\r\nReferrer-Policy: same-origin\r\nX-Content-Type-Options: nosniff\r\nCross-Origin-Resource-Policy: same-origin\r\nConnection: close\r\n\r\n")), cancel);

    public void Dispose()
    {
        if (closing.IsCancellationRequested)
        {
            return;
        }
        serving?.End();
        serving = null;
        closing.Cancel();
        listener.Stop();
    }
}
