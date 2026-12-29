// From Passenger 72381699e src/Passenger.App/Endpoints/EndpointClient.cs, MIT (notices/Passenger/LICENSE): one request sent
// on a client of its own. Wayfarer's own: a certificate this computer does not trust is refused unless the person trusted
// that very one for that server, a body that never ends is shown as far as it came, and files of a body go as their bytes.
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Passenger.Core;

namespace WayfarerWanderer.App.Shell.Http;

/// <summary>Sends one request on a client of its own, which it disposes of before it answers, so no connection or cookie
/// outlives the request and one never sees another's state. Any thread.</summary>
public static class HttpSender
{
    /// <summary>The most of an answer's body read, decompressed: the rest is left unread, so a huge, endless or highly
    /// compressed answer neither fills memory nor holds the request.</summary>
    public const int MostRead = 16 * 1024 * 1024;

    /// <summary>The most of a body sent, its files' bytes among it.</summary>
    public const int MostSent = 16 * 1024 * 1024;

    /// <summary>The most redirects followed, as a browser stops after twenty.</summary>
    public const int MostRedirects = 20;

    /// <summary>The headers .NET keeps on a request's content rather than on the request.</summary>
    private static readonly HashSet<string> ContentHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Allow", "Content-Disposition", "Content-Encoding", "Content-Language", "Content-Location",
        "Content-MD5", "Content-Range", "Content-Type", "Expires", "Last-Modified",
    };

    /// <summary>Sends the call, its body's files read first, within its timeout and the stop. A redirect is followed with the
    /// request's headers only to the same origin (scheme, host and port): to another it goes without them, and not at all
    /// when it would carry the body there or leave HTTPS; each such turn is one of the answer's <see cref="HttpAnswer.Notes"/>.
    /// Throws only where <paramref name="cancel"/> stopped it.</summary>
    /// <param name="trusted">Whether the person trusts a certificate, by its fingerprint, for an origin, which this computer
    /// does not.</param>
    public static async Task<HttpAnswer> SendAsync(HttpCall call, Func<string, string, bool> trusted, CancellationToken cancel)
    {
        Stopwatch clock = Stopwatch.StartNew();
        // The timeout holds the whole exchange, the files' and the answer's reading included, which HttpClient's own does not.
        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(call.Timeout);
        RefusedCertificate? refused = null;
        Uri at = call.Url;
        try
        {
            (byte[]? body, string? unread) = await BodyAsync(call, limit.Token).ConfigureAwait(false);
            if (body is null)
            {
                return Failed(unread!);
            }
            using SocketsHttpHandler handler = new()
            {
                // Followed here, since .NET's own takes every header but Authorization to whatever host it is sent to.
                AllowAutoRedirect = false,
                UseCookies = false,
                ActivityHeadersPropagator = null,
                AutomaticDecompression = DecompressionMethods.All,
                ConnectTimeout = call.Timeout,
                // What is left unread is dropped with its connection, never read to its end first.
                MaxResponseDrainSize = 0,
                Proxy = OutboundHttp.Proxy,
            };
            handler.SslOptions.RemoteCertificateValidationCallback = (_, certificate, chain, errors) =>
            {
                if (errors == SslPolicyErrors.None)
                {
                    return true;
                }
                if (certificate is null)
                {
                    return false;
                }
                RefusedCertificate shown = new(HttpCall.OriginOf(at), Convert.ToHexString(SHA256.HashData(certificate.GetRawCertData())), certificate.Subject, certificate.Issuer, Why(errors, chain));
                if (trusted(shown.Origin, shown.Fingerprint))
                {
                    return true;
                }
                refused = shown;
                return false;
            };
            using HttpClient client = new(handler, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan };
            string method = call.Method;
            IReadOnlyList<HttpCallHeader> headers = call.Headers;
            List<string> notes = [];
            HttpResponseMessage response;
            for (int redirects = 0; ; redirects++)
            {
                using (HttpRequestMessage message = Message(method, at, headers, body, out string? unsent))
                {
                    if (unsent is not null)
                    {
                        return Failed($"The header {unsent} could not be sent as it is written");
                    }
                    response = await client.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, limit.Token).ConfigureAwait(false);
                }
                if (!call.FollowsRedirects || Redirect(response, at) is not { } next)
                {
                    break;
                }
                int status = (int)response.StatusCode;
                // A 303, and a 301 or 302 after a POST, goes on as a GET with no body; the rest keep both.
                bool asGet = status == 303 ? method != "HEAD" : status is 301 or 302 && method == "POST";
                // By origin: another port of the same host is another server.
                bool sameOrigin = HttpCall.OriginOf(next).Equals(call.Origin, StringComparison.OrdinalIgnoreCase);
                string? stop = redirects == MostRedirects ? $"Not followed to {HttpCall.OriginOf(next)}: {MostRedirects} redirects were followed already"
                    : at.Scheme == Uri.UriSchemeHttps && next.Scheme != Uri.UriSchemeHttps ? $"Not followed to {HttpCall.OriginOf(next)}: it leaves HTTPS"
                    : !sameOrigin && !asGet && body.Length > 0 ? $"Not followed to {HttpCall.OriginOf(next)}: a {status.ToString(CultureInfo.InvariantCulture)} would send the request's body there"
                    : null;
                if (stop is not null)
                {
                    notes.Add(stop);
                    break;
                }
                if (!sameOrigin && headers.Count > 0)
                {
                    // For good: an origin that sends it back again is not given them either.
                    notes.Add($"Redirected to {HttpCall.OriginOf(next)}, another server, without the request's headers");
                    headers = [];
                }
                if (asGet)
                {
                    method = "GET";
                    body = [];
                    // They were the body's.
                    headers = [.. headers.Where(h => !ContentHeaders.Contains(h.Name))];
                }
                response.Dispose();
                at = next;
            }
            using (response)
            {
                (byte[] bytes, bool cut, bool late) = await ReadAtMostAsync(response.Content, limit.Token, cancel).ConfigureAwait(false);
                if (late)
                {
                    notes.Add($"The body did not end within {Durations.Said(call.Timeout)}: the rest was left unread");
                }
                else if (cut)
                {
                    notes.Add($"Only the first {Sizes.Said(MostRead)} were read");
                }
                return new HttpAnswer
                {
                    Status = (int)response.StatusCode,
                    Reason = response.ReasonPhrase ?? string.Empty,
                    Version = $"HTTP/{response.Version}",
                    Headers = [.. Flatten(response.Headers), .. Flatten(response.Content.Headers)],
                    Bytes = bytes,
                    Size = bytes.LongLength,
                    Url = at,
                    Cut = cut,
                    Notes = notes,
                    Elapsed = clock.Elapsed,
                }.Shown();
            }
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
        {
            return Failed($"No answer within {Durations.Said(call.Timeout)}");
        }
        catch (Exception error) when (error is HttpRequestException or InvalidOperationException or NotSupportedException or FormatException or IOException or ArgumentException)
        {
            cancel.ThrowIfCancellationRequested();
            return refused is { } certificate
                ? Failed($"The certificate of {certificate.Origin} is not trusted: {certificate.Why}") with { Certificate = certificate }
                : Failed(RequestSecrets.Shown(SystemFailures.Of(error is HttpRequestException { InnerException: { } inner } ? inner : error).Shown));
        }

        HttpAnswer Failed(string why) => new() { Error = why, Url = at, Elapsed = clock.Elapsed };
    }

    /// <summary>What is wrong with a certificate, in words.</summary>
    private static string Why(SslPolicyErrors errors, X509Chain? chain)
    {
        List<string> why = [];
        if (errors.HasFlag(SslPolicyErrors.RemoteCertificateNameMismatch))
        {
            why.Add("it is another host's");
        }
        if (errors.HasFlag(SslPolicyErrors.RemoteCertificateChainErrors))
        {
            X509ChainStatusFlags flags = chain?.ChainStatus.Aggregate(X509ChainStatusFlags.NoError, (all, one) => all | one.Status) ?? X509ChainStatusFlags.NoError;
            why.Add(flags.HasFlag(X509ChainStatusFlags.NotTimeValid) ? "it has expired, or is not valid yet"
                : flags.HasFlag(X509ChainStatusFlags.Revoked) ? "it was revoked"
                : "nobody this computer trusts gave it");
        }
        return why.Count > 0 ? string.Join(" and ", why) : "it could not be checked";
    }

    /// <summary>The body's bytes, its files read; or which could not be, and why.</summary>
    private static async Task<(byte[]? Bytes, string? Why)> BodyAsync(HttpCall call, CancellationToken cancel)
    {
        using MemoryStream body = new();
        foreach (HttpBodyPiece piece in call.Body)
        {
            byte[]? bytes = Encoding.UTF8.GetBytes(piece.Text);
            if (piece.File is { } file)
            {
                // Not held, on a thread of its own: opening or reading a file of a share that never answers waits for good.
                (bytes, string? why) = await BackgroundWork.UnheldThread(() => ContainedFile.Read(file, call.Root, MostSent)).WaitAsync(cancel).ConfigureAwait(false);
                if (bytes is null)
                {
                    return (null, $"The body's file {piece.Shown} was not read: {why}");
                }
            }
            if (body.Length + bytes.Length > MostSent)
            {
                return (null, $"The body is over {Sizes.Said(MostSent)}, the most that is sent");
            }
            body.Write(bytes);
        }
        return (body.ToArray(), null);
    }

    /// <summary>One request of the exchange, and the first of its headers that cannot be sent, if one cannot.</summary>
    private static HttpRequestMessage Message(string method, Uri url, IReadOnlyList<HttpCallHeader> headers, byte[] body, out string? unsent)
    {
        unsent = null;
        HttpRequestMessage message = new(new HttpMethod(method), url);
        if (body.Length > 0 || headers.Any(h => ContentHeaders.Contains(h.Name)))
        {
            message.Content = new ByteArrayContent(body);
        }
        foreach (HttpCallHeader header in headers)
        {
            // The length is the body's own, whatever a request copied from elsewhere says.
            if (header.Name.Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            bool added = ContentHeaders.Contains(header.Name) && message.Content is not null
                ? message.Content.Headers.TryAddWithoutValidation(header.Name, header.Value)
                : message.Headers.TryAddWithoutValidation(header.Name, header.Value);
            if (!added)
            {
                unsent = header.Name;
            }
        }
        return message;
    }

    /// <summary>Where a redirect answer sends the request next, any credentials in it left out; null for an answer that is
    /// none.</summary>
    private static Uri? Redirect(HttpResponseMessage response, Uri from) =>
        (int)response.StatusCode is 301 or 302 or 303 or 307 or 308 && response.Headers.Location is { } location
            && Uri.TryCreate(from, location, out Uri? next) && next.Scheme is ("http" or "https")
            ? next.UserInfo.Length == 0 ? next : new UriBuilder(next) { UserName = string.Empty, Password = string.Empty }.Uri
            : null;

    /// <summary>A body's bytes, whether they are only its start, and whether that is for want of time.</summary>
    private static async Task<(byte[] Bytes, bool Cut, bool Late)> ReadAtMostAsync(HttpContent content, CancellationToken limit, CancellationToken cancel)
    {
        using MemoryStream read = new();
        try
        {
            Stream stream = await content.ReadAsStreamAsync(limit).ConfigureAwait(false);
            await using (stream.ConfigureAwait(false))
            {
                byte[] buffer = new byte[81920];
                while (read.Length <= MostRead)
                {
                    int count = await stream.ReadAsync(buffer, limit).ConfigureAwait(false);
                    if (count == 0)
                    {
                        return (read.ToArray(), false, false);
                    }
                    read.Write(buffer, 0, count);
                }
            }
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
        {
            return (read.ToArray(), true, true);
        }
        return (read.GetBuffer()[..MostRead], true, false);
    }

    private static IEnumerable<KeyValuePair<string, string>> Flatten(HttpHeaders headers) =>
        headers.NonValidated.Select(h => new KeyValuePair<string, string>(h.Key, string.Join(", ", h.Value)));
}
