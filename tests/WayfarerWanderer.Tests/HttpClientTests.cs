using System.Text;
using Passenger.Core;
using Passenger.Editor;
using Passenger.Text;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Http;
using WayfarerWanderer.App.Shell.Vcs;

namespace WayfarerWanderer.Tests;

/// <summary>The HTTP client under its window: how an .http file is read, its variables filled in, a request sent and its
/// answer read, against a server on the loopback address alone.</summary>
public sealed class HttpClientTests : IDisposable
{
    private readonly string outside = TestFolders.Create("wayfarer-http-");
    private readonly string root;

    public HttpClientTests() => root = Directory.CreateDirectory(Path.Combine(outside, "shop")).FullName;

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public void Dispose() => TestFolders.Delete(outside);

    private string Write(string name, string text)
    {
        string path = Path.Combine(root, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    private (HttpCall? Call, string? Problem) Prepare(string text, string? environment = null, int request = 0, IReadOnlyDictionary<string, SentExchange>? sent = null)
    {
        HttpFile file = HttpFile.Parse(Path.Combine(root, "api.http"), text);
        return HttpCall.Prepare(file.Requests[request], HttpVariables.For(file, environment, root).Values, root,
            new FileRequests([.. file.Requests.Select(r => r.Name).Where(n => n.Length > 0)], sent ?? FileRequests.None.Sent));
    }

    private HttpCall Call(string text, string? environment = null)
    {
        (HttpCall? call, string? problem) = Prepare(text, environment);
        Assert.Null(problem);
        return call!;
    }

    private Task<HttpAnswer> SendAsync(string text) => HttpSender.SendAsync(Call(text), (_, _) => false, Cancel);

    // Reading a file.

    [Fact]
    public void AFileHoldsItsRequestsInTurn()
    {
        HttpFile file = HttpFile.Parse("/x/api.http", """
            @host = localhost:8080

            ### List orders
            GET http://{{host}}/orders
                ?page=2
                &size=10 HTTP/1.1
            Accept: application/json

            ###
            # @name create
            # @no-redirect
            # @timeout 5
            POST http://{{host}}/orders
            Content-Type: application/json

            { "id": 1 }

            > {% client.log("x"); %}
            ###
            http://{{host}}/health
            """);
        Assert.Equal(["GET", "POST", "GET"], file.Requests.Select(r => r.Method));
        Assert.Equal("http://{{host}}/orders?page=2&size=10", file.Requests[0].Url);
        Assert.Equal("List orders", file.Requests[0].Title);
        Assert.Equal("application/json", Assert.Single(file.Requests[0].Headers).Value);
        Assert.Equal("create", file.Requests[1].Name);
        Assert.False(file.Requests[1].FollowsRedirects);
        Assert.Equal(TimeSpan.FromSeconds(5), file.Requests[1].Timeout);
        Assert.Equal("{ \"id\": 1 }", file.Requests[1].Body);
        Assert.Equal("localhost:8080", file.Variables["host"]);
        Assert.Same(file.Requests[1], file.At(file.Requests[1].Line + 3));
    }

    [Fact]
    public void AFileTooLongIsNotRead()
    {
        HttpFile file = HttpFile.Parse("/x/api.http", "GET http://localhost\n" + new string('#', HttpFile.MostRead));
        Assert.Empty(file.Requests);
        Assert.Single(file.Problems);
    }

    // Variables.

    [Fact]
    public void AnEnvironmentsVariablesWinOverTheSharedOnesAndTheFilesOverBoth()
    {
        Write("http-client.env.json", """{ "$shared": { "a": "shared", "b": "shared", "c": "shared" }, "dev": { "b": "dev", "c": "dev" }, "prod": {} }""");
        const string Text = "@c = file\nGET http://localhost/{{a}}/{{b}}/{{c}}";
        Assert.Equal("http://localhost/shared/dev/file", Call(Text, "dev").Url.AbsoluteUri);
        Assert.Equal("http://localhost/shared/shared/file", Call(Text).Url.AbsoluteUri);
        Assert.Equal(["dev", "prod"], HttpVariables.Environments(Path.Combine(root, "api.http"), root));
    }

    [Fact]
    public void AVariableWithNoValueStopsTheRequestAndIsNamed()
    {
        (HttpCall? call, string? problem) = Prepare("GET http://localhost/{{missing}}");
        Assert.Null(call);
        Assert.Contains("{{missing}}", problem, StringComparison.Ordinal);
    }

    [Fact]
    public void VariablesThatNameEachOtherOverAndOverEnd()
    {
        string text = string.Concat(Enumerable.Range(0, 9).Select(i => $"@v{i} = {string.Concat(Enumerable.Repeat($"{{{{v{i + 1}}}}}", 10))}\n")) + "@v9 = xxxxxxxxxx\nGET http://localhost/{{v0}}";
        Assert.Contains("over and over", Prepare(text).Problem, StringComparison.Ordinal);
        Assert.NotNull(Prepare("@a = {{a}}\nGET http://localhost/{{a}}").Problem);
    }

    [Fact]
    public void AnEnvironmentFileOutsideTheFolderIsNotRead()
    {
        string secret = Path.Combine(outside, "real.json");
        File.WriteAllText(secret, """{ "dev": { "a": "leaked" } }""");
        try
        {
            File.CreateSymbolicLink(Path.Combine(root, "http-client.env.json"), secret);
        }
        catch (IOException) when (OperatingSystem.IsWindows())
        {
            return;
        }
        Assert.Contains("{{a}}", Prepare("GET http://localhost/{{a}}", "dev").Problem, StringComparison.Ordinal);
        File.Delete(Path.Combine(root, "http-client.env.json"));
        File.Move(secret, Path.Combine(outside, "http-client.env.json"));
        Assert.Empty(HttpVariables.Environments(Path.Combine(root, "api.http"), root));
    }

    [Fact]
    public async Task ALaterRequestTakesWhatAnEarlierOneWasAnswered()
    {
        await using LoopbackHttp server = new(r => LoopbackHttp.Answer("""{ "token": "abc123", "user": { "id": 7 } }""", headers: "X-Next: two"));
        string text = $$$"""
            # @name login
            POST {{{server.Url}}}/login

            ###
            GET {{{server.Url}}}/{{login.response.body.$.user.id}}/{{login.response.headers.X-Next}}
            Authorization: Bearer {{login.response.body.$.token}}
            """;
        Assert.Contains("send login first", Prepare(text, request: 1).Problem, StringComparison.Ordinal);
        HttpCall login = Call(text);
        HttpAnswer answer = await HttpSender.SendAsync(login, (_, _) => false, Cancel);
        HttpCall next = Prepare(text, request: 1, sent: new Dictionary<string, SentExchange> { ["login"] = new(login, answer) }).Call!;
        Assert.EndsWith("/7/two", next.Url.AbsoluteUri, StringComparison.Ordinal);
        Assert.Equal("Bearer abc123", next.Headers[0].Value);
        Assert.Equal(ContainerSecrets.Masked, next.Headers[0].Shown);
    }

    [Fact]
    public void AnEditorsTextIsNoWayRoundWhereItsFileIs()
    {
        string inside = Write("http-client.env.json", """{ "dev": { "a": "disk" } }""");
        HttpFile file = HttpFile.Parse(Path.Combine(root, "api.http"), "GET http://localhost");
        Dictionary<string, string> typed = new() { [inside] = """{ "dev": { "a": "typed" } }""" };
        Assert.Equal("typed", HttpVariables.For(file, "dev", root, typed).Values["a"].Value);
        if (OperatingSystem.IsWindows())
        {
            return;
        }
        File.Delete(inside);
        File.WriteAllText(Path.Combine(outside, "real.json"), "{}");
        File.CreateSymbolicLink(inside, Path.Combine(outside, "real.json"));
        HttpVariableSet refused = HttpVariables.For(file, "dev", root, typed);
        Assert.Empty(refused.Values);
        Assert.Single(refused.Problems);
        // A folder reached through a link is still the folder.
        File.Delete(inside);
        Write("http-client.env.json", """{ "dev": { "a": "disk" } }""");
        string linked = Path.Combine(outside, "linked");
        Directory.CreateSymbolicLink(linked, root);
        Assert.Equal(["dev"], HttpVariables.Environments(Path.Combine(linked, "api.http"), root));
    }

    // Secrets.

    [Fact]
    public void ASecretTakenFromARequestSentStaysOne()
    {
        HttpCall first = Call("GET http://localhost") with { Headers = [new HttpCallHeader("X-Who", "pr1vate", ContainerSecrets.Masked)] };
        HttpCall next = Prepare("# @name first\nGET http://localhost\n\n###\nGET http://localhost/{{first.request.headers.X-Who}}", request: 1,
            sent: new Dictionary<string, SentExchange> { ["first"] = new(first, new HttpAnswer { Status = 200 }) }).Call!;
        Assert.EndsWith("/pr1vate", next.Url.AbsoluteUri, StringComparison.Ordinal);
        Assert.DoesNotContain("pr1vate", next.ShownUrl + next.Title, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("password", null, "l0velace")]
    [InlineData("host", "example", null)]
    [InlineData("own", "http-client.private.env.json", "pr1vate")]
    [InlineData("$env.HOME", "asked", null)]
    public async Task TheHoverSaysWhereAVariableIsSetAndNoSecret(string name, string? says, string? never)
    {
        Write("http-client.private.env.json", """{ "dev": { "own": "pr1vate" } }""");
        HttpAssist assist = new(() => root, _ => FileRequests.None.Sent, () => new Dictionary<string, string>());
        string text = $"@password = l0velace\n@host = example\nGET http://x/{{{{{name}}}}}";
        string? card = await assist.HoverAsync(Path.Combine(root, "api.http"), TextSnapshot.From(text), false, text.Length - 4, Cancel);
        Assert.Contains($"`{name}`", card, StringComparison.Ordinal);
        Assert.Contains(says ?? string.Empty, card, StringComparison.Ordinal);
        if (never is not null)
        {
            Assert.DoesNotContain(never, card, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void ASecretIsSentButNeverShown()
    {
        Write("http-client.private.env.json", """{ "dev": { "who": "pr1vate-value" } }""");
        Environment.SetEnvironmentVariable("WAYFARER_HTTP_TEST", "fr0m-environment");
        try
        {
            HttpCall call = Call("""
                @password = hunter22
                POST http://ada:l0velace@localhost/{{who}}?api_key=k3yk3yk3y
                X-Api-Key: typed-0ut
                X-Env: {{$processEnv WAYFARER_HTTP_TEST}}

                { "p": "{{password}}", "w": "{{who}}" }
                """, "dev");
            Assert.Equal("http://localhost/pr1vate-value?api_key=k3yk3yk3y", call.Url.AbsoluteUri);
            Assert.Equal("Basic " + Convert.ToBase64String("ada:l0velace"u8), call.Headers.Single(h => h.Name == "Authorization").Value);
            Assert.Equal("fr0m-environment", call.Headers.Single(h => h.Name == "X-Env").Value);
            Assert.Contains("hunter22", call.WrittenBody, StringComparison.Ordinal);
            Assert.Equal(["WAYFARER_HTTP_TEST"], call.Environment);
            string shown = string.Join('\n', [call.Title, call.ShownUrl, call.ShownBody, .. call.Headers.Select(h => h.Shown)]);
            foreach (string secret in new[] { "pr1vate-value", "l0velace", "k3yk3yk3y", "typed-0ut", "fr0m-environment", "hunter22" })
            {
                Assert.DoesNotContain(secret, shown, StringComparison.Ordinal);
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("WAYFARER_HTTP_TEST", null);
        }
    }

    [Fact]
    public async Task ASecretTypedOutIsMarkedAndOneInAVariableIsNot()
    {
        HttpAssist assist = new(() => root, _ => FileRequests.None.Sent, () => new Dictionary<string, string>());
        TextSnapshot text = TextSnapshot.From("@token = s3cret-value\nGET http://localhost\nAuthorization: Bearer abcdefgh\nCookie: {{cookie}}\nnot a header\n");
        IReadOnlyList<Marker> marks = await assist.MarksAsync(Path.Combine(root, "api.http"), text, Cancel);
        Assert.Equal(["s3cret-value", "Bearer abcdefgh", "not a header"], marks.OrderBy(m => m.Range.Start).Select(m => text.GetText(m.Range.Start, m.Range.Length)));
        Assert.All(marks, m => Assert.Equal(MarkerKind.Warning, m.Kind));
    }

    // Sending.

    [Fact]
    public async Task ARequestGoesAsWrittenAndItsAnswerIsRead()
    {
        await using LoopbackHttp server = new(r => LoopbackHttp.Answer("""{"ok":true}""", "201 Created", "Content-Type: application/json", "Set-Cookie: sid=1"));
        HttpAnswer answer = await SendAsync($$"""
            PUT {{server.Url}}/orders?x=1
            Content-Type: application/json
            Content-Length: 999
            Authorization: Basic ada lovelace

            {"id":1}
            """);
        LoopbackRequest sent = Assert.Single(server.Requests);
        Assert.Equal(("PUT", "/orders?x=1", """{"id":1}"""), (sent.Method, sent.Path, sent.Text));
        Assert.Equal("8", sent.Headers["Content-Length"]);
        Assert.Equal("Basic " + Convert.ToBase64String("ada:lovelace"u8), sent.Headers["Authorization"]);
        Assert.False(sent.Headers.ContainsKey("traceparent"));
        Assert.Equal((201, "Created", true), (answer.Status, answer.Reason, answer.Succeeded));
        Assert.Equal("{\n  \"ok\": true\n}", answer.Pretty);
        Assert.Equal("body.json", answer.PrettyAs);
        Assert.Contains(answer.Headers, h => h.Key == "Set-Cookie");
    }

    [Fact]
    public async Task AHeaderCannotCarryAnother()
    {
        Assert.Contains("X-One", Prepare("@v = a\nGET http://localhost\nX-One: {{r.response.body.*}}\n\n###\n# @name r\nGET http://localhost", sent: new Dictionary<string, SentExchange>
        {
            ["r"] = new(Call("GET http://localhost"), new HttpAnswer { Status = 200, Bytes = "a\r\nX-Two: b"u8.ToArray() }),
        }).Problem, StringComparison.Ordinal);
        Assert.Contains("no http or https", Prepare("GET file:///etc/passwd").Problem, StringComparison.Ordinal);
        await Task.CompletedTask;
    }

    [Fact]
    public async Task ACancelledRequestEndsItsConnection()
    {
        TaskCompletionSource asked = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await using LoopbackHttp server = new(async (_, stream, stop) =>
        {
            asked.SetResult();
            // Read until the client lets go.
            await LoopbackHttp.GoneAsync(stream, stop);
            ended.SetResult();
        });
        using CancellationTokenSource cancel = CancellationTokenSource.CreateLinkedTokenSource(Cancel);
        Task<HttpAnswer> sending = HttpSender.SendAsync(Call($"GET {server.Url}/slow"), (_, _) => false, cancel.Token);
        await asked.Task.WaitAsync(Cancel);
        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sending);
        await ended.Task.WaitAsync(TimeSpan.FromSeconds(20), Cancel);
    }

    [Fact]
    public async Task ATimeoutHoldsTheWholeExchange()
    {
        await using LoopbackHttp silent = new((_, stream, stop) => LoopbackHttp.GoneAsync(stream, stop));
        HttpAnswer none = await HttpSender.SendAsync(Call($"GET {silent.Url}") with { Timeout = TimeSpan.FromMilliseconds(300) }, (_, _) => false, Cancel);
        Assert.StartsWith("No answer within", none.Error, StringComparison.Ordinal);

        await using LoopbackHttp endless = new(async (_, stream, stop) =>
        {
            await stream.WriteAsync("HTTP/1.1 200 OK\r\nContent-Type: text/plain\r\n\r\nfirst"u8.ToArray(), stop);
            await stream.FlushAsync(stop);
            await LoopbackHttp.GoneAsync(stream, stop);
        });
        HttpAnswer part = await HttpSender.SendAsync(Call($"GET {endless.Url}") with { Timeout = TimeSpan.FromSeconds(2) }, (_, _) => false, Cancel);
        Assert.Equal(("first", true, null), (part.Text(), part.Cut, part.Error));
        Assert.Contains("did not end", Assert.Single(part.Notes), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ALargeAnswerIsReadOnlyInPart()
    {
        await using LoopbackHttp server = new(async (_, stream, stop) =>
        {
            await stream.WriteAsync("HTTP/1.1 200 OK\r\nContent-Type: text/plain\r\n\r\n"u8.ToArray(), stop);
            byte[] block = Encoding.ASCII.GetBytes(new string('x', 1024 * 1024));
            while (true)
            {
                await stream.WriteAsync(block, stop);
            }
        });
        HttpAnswer answer = await SendAsync($"GET {server.Url}/endless");
        Assert.True(answer.Cut);
        Assert.Equal(HttpSender.MostRead, answer.Bytes.Length);
        Assert.InRange(answer.Pretty.Length, HttpAnswer.MostShown, HttpAnswer.MostShown + 200);
        await Wait.UntilAsync(() => server.Dropped == 1, "the client to let go of the rest");
    }

    [Fact]
    public async Task ACompressedAnswerIsBoundedByWhatItUnpacksTo()
    {
        using MemoryStream packed = new();
        await using (System.IO.Compression.GZipStream zip = new(packed, System.IO.Compression.CompressionLevel.Fastest, leaveOpen: true))
        {
            byte[] block = new byte[1024 * 1024];
            for (int i = 0; i < 40; i++)
            {
                await zip.WriteAsync(block, Cancel);
            }
        }
        await using LoopbackHttp server = new(async (_, stream, stop) =>
        {
            await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Encoding: gzip\r\nContent-Length: {packed.Length}\r\n\r\n"), stop);
            await stream.WriteAsync(packed.ToArray(), stop);
        });
        HttpAnswer answer = await SendAsync($"GET {server.Url}");
        Assert.True(answer.Cut);
        Assert.Equal(HttpSender.MostRead, answer.Bytes.Length);
    }

    [Fact]
    public async Task ABinaryAnswerIsKeptAsItCame()
    {
        byte[] picture = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 1, 0xFF, 0xFE];
        await using LoopbackHttp server = new(async (_, stream, stop) =>
        {
            await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: image/png\r\nContent-Disposition: attachment; filename=\"../../evil/logo.png\"\r\nContent-Length: {picture.Length}\r\n\r\n"), stop);
            await stream.WriteAsync(picture, stop);
        });
        HttpAnswer answer = await SendAsync($"GET {server.Url}/logo");
        Assert.Equal(picture, answer.Bytes);
        Assert.Contains("image/png", answer.Pretty, StringComparison.Ordinal);
        Assert.Equal("logo.png", answer.FileName);
        string saved = Path.Combine(root, "saved.png");
        await WayfarerWanderer.App.EditorWindow.SaveHttpBodyAsync(answer, saved);
        Assert.Equal(picture, await File.ReadAllBytesAsync(saved, Cancel));
    }

    [Fact]
    public async Task XmlIsIndentedUnlessItIsTooDeep()
    {
        string deep = string.Concat(Enumerable.Repeat("<a>", 30_000)) + string.Concat(Enumerable.Repeat("</a>", 30_000));
        await using LoopbackHttp server = new(r => LoopbackHttp.Answer(r.Path == "/deep" ? deep : "<a><b>1</b></a>", headers: "Content-Type: application/xml"));
        HttpAnswer answer = await SendAsync($"GET {server.Url}/");
        Assert.Equal("<a>\n  <b>1</b>\n</a>", answer.Pretty.ReplaceLineEndings("\n"));
        Assert.Equal("body.xml", answer.PrettyAs);
        Assert.Equal(deep, (await SendAsync($"GET {server.Url}/deep")).Pretty);
    }

    // Redirects.

    [Fact]
    public async Task ARedirectNeverLeavesHttps()
    {
        await using LoopbackHttp plain = new(r => LoopbackHttp.Answer("never"));
        await using LoopbackHttp secure = new(r => LoopbackHttp.Answer("", "302 Found", $"Location: {plain.Url}/"), tls: true);
        HttpAnswer answer = await HttpSender.SendAsync(Call($"GET {secure.Url}"), (_, _) => true, Cancel);
        Assert.Equal(302, answer.Status);
        Assert.Contains("leaves HTTPS", Assert.Single(answer.Notes), StringComparison.Ordinal);
        Assert.Empty(plain.Requests);
    }

    [Fact]
    public async Task ARedirectThatDropsTheBodyDropsItsHeaders()
    {
        await using LoopbackHttp server = new(r => r.Method == "POST" ? LoopbackHttp.Answer("", "303 See Other", "Location: /seen") : LoopbackHttp.Answer("ok"));
        await SendAsync($"POST {server.Url}/\nContent-Type: text/plain\nX-Tenant: one\n\nhello");
        LoopbackRequest seen = server.Requests.Last();
        Assert.Equal("one", seen.Headers["X-Tenant"]);
        Assert.False(seen.Headers.ContainsKey("Content-Type"));
    }

    [Fact]
    public async Task ARedirectTakesNoHeadersToAnotherServerNorBack()
    {
        LoopbackHttp? first = null;
        await using LoopbackHttp second = new(r => LoopbackHttp.Answer("", "302 Found", $"Location: {first!.Url}/back"));
        await using LoopbackHttp server = first = new(r => r.Path == "/start" ? LoopbackHttp.Answer("", "302 Found", "Location: /same")
            : r.Path == "/same" ? LoopbackHttp.Answer("", "302 Found", $"Location: {second.Url}/other") : LoopbackHttp.Answer("done"));
        HttpAnswer answer = await SendAsync($"GET {server.Url}/start\nAuthorization: Bearer abc\nX-Tenant: one");
        Assert.Equal(("done", 200), (answer.Text(), answer.Status));
        LoopbackRequest[] own = [.. server.Requests];
        Assert.Equal(["/start", "/same", "/back"], own.Select(r => r.Path));
        Assert.Equal([true, true, false], own.Select(r => r.Headers.ContainsKey("Authorization")));
        LoopbackRequest other = Assert.Single(second.Requests);
        Assert.False(other.Headers.ContainsKey("Authorization"));
        Assert.False(other.Headers.ContainsKey("X-Tenant"));
        Assert.Contains("without the request's headers", Assert.Single(answer.Notes), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ARedirectTakesNoBodyToAnotherServer()
    {
        await using LoopbackHttp second = new(r => LoopbackHttp.Answer("never"));
        await using LoopbackHttp server = new(r => r.Path == "/get" ? LoopbackHttp.Answer("", "303 See Other", $"Location: {second.Url}/seen") : LoopbackHttp.Answer("", "307 Temporary Redirect", $"Location: {second.Url}/other"));
        HttpAnswer answer = await SendAsync($"POST {server.Url}/keep\n\nsecret body");
        Assert.Equal(307, answer.Status);
        Assert.Empty(second.Requests);
        Assert.Contains("body", Assert.Single(answer.Notes), StringComparison.Ordinal);

        Assert.Equal("never", (await SendAsync($"POST {server.Url}/get\n\nsecret body")).Text());
        LoopbackRequest seen = Assert.Single(second.Requests);
        Assert.Equal(("GET", ""), (seen.Method, seen.Text));
    }

    [Fact]
    public async Task RedirectsEndAndCanBeTurnedOff()
    {
        await using LoopbackHttp server = new(r => LoopbackHttp.Answer("", "302 Found", "Location: /again"));
        HttpAnswer round = await SendAsync($"GET {server.Url}/");
        Assert.Equal(302, round.Status);
        Assert.Equal(HttpSender.MostRedirects + 1, server.Requests.Count);
        server.Requests.Clear();
        await SendAsync($"# @no-redirect\nGET {server.Url}/");
        Assert.Single(server.Requests);
    }

    // Certificates.

    [Fact]
    public async Task ACertificateNobodyGaveIsRefusedUntilThatOneIsTrusted()
    {
        await using LoopbackHttp server = new(r => LoopbackHttp.Answer("secure"), tls: true);
        HttpCall call = Call($"GET {server.Url}\nAuthorization: Bearer abc");
        HttpAnswer refused = await HttpSender.SendAsync(call, (_, _) => false, Cancel);
        Assert.Contains("not trusted", refused.Error, StringComparison.Ordinal);
        Assert.Equal("CN=loopback test", refused.Certificate!.Subject);
        Assert.Empty(server.Requests);
        HttpAnswer other = await HttpSender.SendAsync(call, (origin, print) => origin == refused.Certificate.Origin && print == "00", Cancel);
        Assert.NotNull(other.Error);
        HttpAnswer trusted = await HttpSender.SendAsync(call, (origin, print) => (origin, print) == (refused.Certificate.Origin, refused.Certificate.Fingerprint), Cancel);
        Assert.Equal("secure", trusted.Text());
    }

    // Bodies.

    [Fact]
    public async Task FilesGoInABodyAsTheirBytes()
    {
        byte[] bytes = [0, 1, 2, 0xFF, 13, 10];
        await File.WriteAllBytesAsync(Path.Combine(root, "data.bin"), bytes, Cancel);
        await using LoopbackHttp server = new(r => LoopbackHttp.Answer("ok"));
        await SendAsync($"POST {server.Url}\n\n< ./data.bin");
        Assert.Equal(bytes, server.Requests.Single().Body);

        server.Requests.Clear();
        await SendAsync($"""
            POST {server.Url}
            Content-Type: multipart/form-data; boundary=XX

            --XX
            Content-Disposition: form-data; name="note"

            hello
            --XX
            Content-Disposition: form-data; name="file"; filename="data.bin"

            < ./data.bin
            --XX--
            """);
        byte[] head = Encoding.UTF8.GetBytes("--XX\r\nContent-Disposition: form-data; name=\"note\"\r\n\r\nhello\r\n--XX\r\nContent-Disposition: form-data; name=\"file\"; filename=\"data.bin\"\r\n\r\n");
        byte[] body = server.Requests.Single().Body;
        Assert.Equal(head, body[..head.Length]);
        Assert.Equal([.. bytes, .. "\r\n--XX--"u8], body[head.Length..(head.Length + bytes.Length + 8)]);
    }

    [Fact]
    public async Task ABodysFileOutsideTheFolderIsRefused()
    {
        File.WriteAllText(Path.Combine(outside, "secret.txt"), "secret");
        Assert.Contains("outside the open folder", Prepare("POST http://localhost\n\n< ../secret.txt").Problem, StringComparison.Ordinal);
        // Named by a value, and so by no line that names a file: it goes as text.
        Assert.Equal("< ../secret.txt", Call("@v = < ../secret.txt\nPOST http://localhost\n\n{{v}}").WrittenBody);
        if (!OperatingSystem.IsWindows())
        {
            string link = Path.Combine(root, "link.txt");
            File.WriteAllText(link, "own");
            await using LoopbackHttp server = new(r => LoopbackHttp.Answer("ok"));
            HttpCall call = Call($"POST {server.Url}\n\n< link.txt");
            // Made a link after it was looked at: it is looked at again as it is read.
            File.Delete(link);
            File.CreateSymbolicLink(link, Path.Combine(outside, "secret.txt"));
            Assert.Contains("was not read", (await HttpSender.SendAsync(call, (_, _) => false, Cancel)).Error, StringComparison.Ordinal);
            Assert.Empty(server.Requests);
        }
    }

    [Theory]
    [InlineData("@file =\nPOST http://localhost\n\n< {{file}}", "is no path")]
    [InlineData("POST http://localhost\n\n< {{$processEnv WAYFARER_NEVER_SET}}", "is no path")]
    [InlineData("POST http://localhost\n\n<@ ./a.json", "<@")]
    [InlineData("POST http://localhost\nContent-Type: multipart/form-data; boundary=X\n\n--X\n\n<@ ./a.json\n--X--", "<@")]
    public void ABodysFileThatCannotBeNamedSaysSo(string text, string why) => Assert.Contains(why, Prepare(text).Problem, StringComparison.Ordinal);

    // What is kept.

    [Avalonia.Headless.XUnit.AvaloniaFact]
    public void OnlySoManyAndSoMuchOfWhatWasSentIsKept()
    {
        HttpCall call = Call("# @name big\nGET http://localhost");
        SentRequests sent = new();
        for (int i = 0; i < 6; i++)
        {
            sent.Answered(sent.Add(call), new HttpAnswer { Status = 200, Bytes = new byte[HttpSender.MostRead] });
        }
        Assert.Equal([false, false, false], sent.Entries.Take(3).Select(e => e.Answer!.LetGo));
        Assert.True(sent.Entries[^1].Answer!.LetGo);
        Assert.False(sent.Of(call.File)["big"].Answer.LetGo);
        for (int i = 0; i < SentRequests.Most; i++)
        {
            sent.Add(call);
        }
        Assert.Equal(SentRequests.Most, sent.Entries.Count);
    }

    // Help while writing.

    [Theory]
    [InlineData("@host = x\n###\n# @name login\nGET http://{{|", "host", "host}}")]
    [InlineData("@host = x\n###\n# @name login\nGET http://{{|}}", "host", "host")]
    [InlineData("@a = x\n###\n# @name login\nGET http://{{lo|", "login", "login.")]
    [InlineData("###\n# @name login\nGET http://{{login.|", "response", "response.")]
    [InlineData("###\n# @name login\nGET http://{{login.response.|", "body", "body.")]
    [InlineData("P|", "POST", "POST ")]
    [InlineData("GET http://x\nAu|", "Authorization", "Authorization: ")]
    [InlineData("GET http://x\nContent-Type: |", "application/json", "application/json")]
    public async Task CompletionOffersWhatGoesThere(string marked, string label, string insert)
    {
        HttpAssist assist = new(() => root, _ => FileRequests.None.Sent, () => new Dictionary<string, string>());
        int caret = marked.IndexOf('|');
        string text = marked.Remove(caret, 1);
        Assert.NotNull(assist.Spot(text, caret));
        AssistItem item = Assert.Single(await assist.ItemsAsync(Path.Combine(root, "api.http"), text, caret, Cancel), i => i.Label == label);
        Assert.Equal(insert, item.Insert ?? item.Label);
    }

    [Fact]
    public void NothingIsCompletedInABody()
    {
        HttpAssist assist = new(() => root, _ => FileRequests.None.Sent, () => new Dictionary<string, string>());
        const string Text = "POST http://x\n\nAu";
        Assert.Null(assist.Spot(Text, Text.Length));
    }
}
