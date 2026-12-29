using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace WayfarerWanderer.Tests;

/// <summary>A request as the loopback server read it.</summary>
public sealed record LoopbackRequest(string Method, string Path, IReadOnlyDictionary<string, string> Headers, byte[] Body)
{
    public string Text => Encoding.UTF8.GetString(Body);
}

/// <summary>An HTTP/1.1 server on the loopback address alone, whose answers a test writes byte for byte; with TLS, under a
/// certificate it signed itself.</summary>
public sealed class LoopbackHttp : IAsyncDisposable
{
    private readonly TcpListener listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource stop = new();
    private readonly Func<LoopbackRequest, Stream, CancellationToken, Task> answer;
    private readonly X509Certificate2? certificate;
    private readonly ConcurrentBag<Task> serving = [];
    private readonly Task accepting;

    public LoopbackHttp(Func<LoopbackRequest, Stream, CancellationToken, Task> answer, bool tls = false)
    {
        this.answer = answer;
        certificate = tls ? SelfSigned() : null;
        listener.Start();
        accepting = AcceptAsync();
    }

    public LoopbackHttp(Func<LoopbackRequest, string> answer, bool tls = false)
        : this((request, stream, cancel) => stream.WriteAsync(Encoding.UTF8.GetBytes(answer(request)), cancel).AsTask(), tls)
    {
    }

    public ConcurrentQueue<LoopbackRequest> Requests { get; } = [];

    /// <summary>How many exchanges the client ended before the answer was written whole.</summary>
    public int Dropped => dropped;
    private int dropped;

    public string Url => $"{(certificate is null ? "http" : "https")}://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}";

    /// <summary>An answer with its length and the connection closed after it.</summary>
    public static string Answer(string body, string status = "200 OK", params string[] headers) =>
        $"HTTP/1.1 {status}\r\n{string.Concat(headers.Select(h => h + "\r\n"))}Content-Length: {Encoding.UTF8.GetByteCount(body)}\r\nConnection: close\r\n\r\n{body}";

    /// <summary>Answers nothing more until the client lets the connection go.</summary>
    public static async Task GoneAsync(Stream stream, CancellationToken stop)
    {
        try
        {
            await stream.ReadAtLeastAsync(new byte[1], 1, throwOnEndOfStream: false, stop);
        }
        catch (IOException)
        {
            // Let go of with a reset.
        }
    }

    private async Task AcceptAsync()
    {
        try
        {
            while (true)
            {
                serving.Add(ServeAsync(await listener.AcceptTcpClientAsync(stop.Token)));
            }
        }
        catch (Exception ended) when (ended is OperationCanceledException or SocketException or InvalidOperationException)
        {
        }
    }

    private async Task ServeAsync(TcpClient client)
    {
        using (client)
        {
            try
            {
                Stream stream = client.GetStream();
                if (certificate is not null)
                {
                    SslStream secure = new(stream);
                    await secure.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = certificate }, stop.Token);
                    stream = secure;
                }
                await using (stream)
                {
                    LoopbackRequest request = await ReadAsync(stream);
                    Requests.Enqueue(request);
                    await answer(request, stream, stop.Token);
                    await stream.FlushAsync(stop.Token);
                }
            }
            catch (Exception ended) when (ended is OperationCanceledException or IOException or SocketException or System.Security.Authentication.AuthenticationException)
            {
                Interlocked.Increment(ref dropped);
            }
        }
    }

    private async Task<LoopbackRequest> ReadAsync(Stream stream)
    {
        List<byte> head = [];
        byte[] one = new byte[1];
        while (head.Count < 4 || !head[^4..].SequenceEqual("\r\n\r\n"u8.ToArray()))
        {
            await stream.ReadExactlyAsync(one, stop.Token);
            head.Add(one[0]);
        }
        string[] lines = Encoding.UTF8.GetString([.. head]).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Dictionary<string, string> headers = lines[1..].Select(l => l.Split(':', 2)).GroupBy(p => p[0], StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => string.Join(", ", g.Select(p => p[1].Trim())), StringComparer.OrdinalIgnoreCase);
        byte[] body = new byte[headers.TryGetValue("Content-Length", out string? length) ? int.Parse(length, System.Globalization.CultureInfo.InvariantCulture) : 0];
        await stream.ReadExactlyAsync(body, stop.Token);
        string[] asked = lines[0].Split(' ');
        return new LoopbackRequest(asked[0], asked[1], headers, body);
    }

    private static X509Certificate2 SelfSigned()
    {
        using RSA key = RSA.Create(2048);
        CertificateRequest request = new("CN=loopback test", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        SubjectAlternativeNameBuilder names = new();
        names.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(names.Build());
        using X509Certificate2 made = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        return X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pkcs12), null);
    }

    public async ValueTask DisposeAsync()
    {
        await stop.CancelAsync();
        listener.Stop();
        await accepting;
        await Task.WhenAll(serving);
        certificate?.Dispose();
        stop.Dispose();
    }
}
