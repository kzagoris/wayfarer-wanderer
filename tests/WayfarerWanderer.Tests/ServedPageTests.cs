using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using Passenger.Core;
using WayfarerWanderer.App.Shell.Previews;

namespace WayfarerWanderer.Tests;

/// <summary>What an HTML preview's server gives its web view: the editor's text and the open folder's files under the
/// page's secret, on loopback alone; never a hidden or ignored file, one outside the folder however it is named or linked,
/// nor anything once the folder is trusted no more. And where a page was scrolled to, read and put back.</summary>
public sealed class ServedPageTests : IDisposable
{
    private const string Html = "<h1>As typed — ünsaved</h1>";
    private readonly string root = TestFolders.Create("wayfarer-served-");
    private readonly string outside = TestFolders.Create("wayfarer-served-outside-");
    private readonly HttpClient http = new(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false });
    private readonly string index;

    public ServedPageTests()
    {
        index = Write(root, "site/index.html", "<h1>As saved</h1>");
        Write(root, "site/site.css", "h1 { color: green }");
        Write(root, "shared/words.txt", "0123456789");
        Write(outside, "secret.txt", "secret");
        WorkspaceTrust.Trust(root);
    }

    public void Dispose()
    {
        http.Dispose();
        WorkspaceTrust.TakeBack(root);
        TestFolders.Delete(root);
        TestFolders.Delete(outside);
    }

    [Fact]
    public async Task ThePageAndTheOpenFoldersFilesAreServedUnderItsSecretAlone()
    {
        using PageServer server = new();
        Assert.True(server.Host.IsLoopback);
        ServedPage page = new(index, Html, root, server.Host);
        server.Serve(page);
        Assert.Equal((200, Html), await AskAsync(page.Address));
        Assert.True(page.Given);
        Assert.Equal((200, "h1 { color: green }"), await AskAsync(new Uri(page.Address, "site.css?v=2")));
        Assert.Equal((200, "0123456789"), await AskAsync(new Uri(page.Address, "../shared/words.txt")));
        Assert.Equal((404, string.Empty), await AskAsync(new Uri(page.Address, "none.css")));
        Assert.Equal((404, string.Empty), await AskAsync(new Uri(page.Address, "../shared")));

        // Read as it is now, never kept.
        Write(root, "site/site.css", "h1 { color: blue }");
        using (HttpResponseMessage style = await http.GetAsync(new Uri(page.Address, "site.css"), TestContext.Current.CancellationToken))
        {
            Assert.Equal("h1 { color: blue }", await style.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
            Assert.Equal("text/css", style.Content.Headers.ContentType?.MediaType);
            Assert.True(style.Headers.CacheControl?.NoStore);
            Assert.Equal("same-origin", style.Headers.GetValues("Referrer-Policy").Single());
            Assert.Equal("same-origin", style.Headers.GetValues("Cross-Origin-Resource-Policy").Single());
            Assert.Equal("nosniff", style.Headers.GetValues("X-Content-Type-Options").Single());
        }
        // Nor is one of no known kind, or one refused, left to be guessed.
        Write(root, "site/data.unknown", "<script>");
        foreach ((string named, string? type) in ((string, string?)[])[("data.unknown", "application/octet-stream"), ("none.css", null)])
        {
            using HttpResponseMessage answer = await http.GetAsync(new Uri(page.Address, named), TestContext.Current.CancellationToken);
            Assert.Equal(type, answer.Content.Headers.ContentType?.MediaType);
            Assert.Equal("nosniff", answer.Headers.GetValues("X-Content-Type-Options").Single());
        }

        // Nothing answers without the secret, but the page itself naming a file from its site's root.
        Uri bare = new(server.Host, "/site.css");
        Assert.Equal(404, (await AskAsync(bare)).Status);
        Assert.Equal(404, (await AskAsync(new Uri(server.Host, $"/{new string('0', 64)}/site/index.html"))).Status);
        Assert.Equal(404, (await AskAsync(bare, r => r.Headers.Referrer = new Uri("http://example.com/"))).Status);
        using (HttpRequestMessage named = new(HttpMethod.Get, bare) { Headers = { Referrer = page.Address } })
        using (HttpResponseMessage moved = await http.SendAsync(named, TestContext.Current.CancellationToken))
        {
            Assert.Equal(307, (int)moved.StatusCode);
            Assert.Equal(new Uri(page.Address, "site.css"), moved.Headers.Location);
        }

        // Neither a name pointed at loopback nor another method reaches it.
        Assert.Equal(400, (await AskAsync(page.Address, r => r.Headers.Host = "example.com")).Status);
        Assert.Equal(405, (await AskAsync(page.Address, r => r.Method = HttpMethod.Post)).Status);
        Assert.Equal((200, string.Empty), await AskAsync(page.Address, r => r.Method = HttpMethod.Head));
        Assert.Equal(400, (await AskAsync(page.Address, r => r.Headers.Add("X-Long", new string('a', 20_000)))).Status);

        // A part of a file, as a video is sought.
        Uri words = new(page.Address, "../shared/words.txt");
        Assert.Equal((206, "234"), await AskAsync(words, r => r.Headers.Range = new RangeHeaderValue(2, 4)));
        Assert.Equal((206, "89"), await AskAsync(words, r => r.Headers.Range = new RangeHeaderValue(null, 2)));
        Assert.Equal((200, "0123456789"), await AskAsync(words, r => r.Headers.Range = new RangeHeaderValue(20, 30)));

        // The page given again has another secret, and the one before it none.
        ServedPage again = new(index, "<p>Again", root, server.Host);
        server.Serve(again);
        Assert.NotEqual(page.Address, again.Address);
        Assert.Equal(404, (await AskAsync(page.Address)).Status);
        Assert.Equal((200, "<p>Again"), await AskAsync(again.Address));

        // Every name is found at its own address.
        foreach (string name in OperatingSystem.IsWindows() ? (string[])["my page.html", "été #1.html"] : ["my page.html", "été #1.html", "50% off?.html", "a\\b.html"])
        {
            ServedPage odd = new(Path.Join(root, name), Html, root, server.Host);
            server.Serve(odd);
            Assert.Equal((200, Html), await AskAsync(odd.Address));
        }

        server.Dispose();
        await Wait.ForTaskAsync(server.Ended, TimeSpan.FromSeconds(10));
        using TcpClient late = new();
        await Assert.ThrowsAnyAsync<SocketException>(async () => await late.ConnectAsync(IPAddress.Loopback, server.Host.Port, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task NothingHiddenIgnoredOrOutsideTheOpenFolderIsServed()
    {
        Git(root, "init", "-q");
        Write(root, ".gitignore", "build/\n*.key\n");
        Write(root, ".env", "SECRET=1");
        Write(root, "site/.cache/a.txt", "a");
        Write(root, "build/out.js", "out");
        Write(root, "site/my.key", "key");
        // A repository inside it has its own .gitignore.
        Write(root, "inner/.gitignore", "own.txt\n");
        Write(root, "inner/own.txt", "own");
        Write(root, "inner/open.txt", "open");
        Git(Path.Join(root, "inner"), "init", "-q");
        using PageServer server = new();
        ServedPage page = new(index, Html, root, server.Host);
        server.Serve(page);
        List<string> refused = [];
        page.Refused += (_, said) =>
        {
            lock (refused)
            {
                refused.Add(said);
            }
        };
        Assert.Equal((200, "h1 { color: green }"), await AskAsync(new Uri(page.Address, "site.css")));
        Assert.Equal((200, "open"), await AskAsync(new Uri(page.Address, "../inner/open.txt")));

        await Refused("../.env", ".env as its name begins with a dot");
        await Refused("../%2Eenv", ".env as its name begins with a dot");
        await Refused("../.git/config", ".git/config as it is in .git, whose name begins with a dot");
        await Refused(".cache/a.txt", "site/.cache/a.txt as it is in site/.cache, whose name begins with a dot");
        await Refused("../build/out.js", "build/out.js as .gitignore leaves it out");
        await Refused("my.key", "site/my.key as .gitignore leaves it out");
        await Refused("../inner/own.txt", "inner/own.txt as .gitignore leaves it out");
        string climbing = $"..%2F..%2F{Path.GetFileName(outside)}%2Fsecret.txt";
        await Refused(climbing, $"site/../../{Path.GetFileName(outside)}/secret.txt as it is outside the open folder");
        if (!OperatingSystem.IsWindows())
        {
            File.CreateSymbolicLink(Path.Join(root, "site", "link.txt"), Path.Join(outside, "secret.txt"));
            Directory.CreateSymbolicLink(Path.Join(root, "site", "linked"), outside);
            File.CreateSymbolicLink(Path.Join(root, "site", "env.txt"), Path.Join(root, ".env"));
            File.CreateSymbolicLink(Path.Join(root, "site", "words.txt"), Path.Join(root, "shared", "words.txt"));
            await Refused("link.txt", "site/link.txt as it is outside the open folder");
            await Refused("linked/secret.txt", "site/linked/secret.txt as it is outside the open folder");
            await Refused("env.txt", ".env as its name begins with a dot");
            Assert.Equal((200, "0123456789"), await AskAsync(new Uri(page.Address, "words.txt")));
        }

        // One made after git was asked, once what it said is old.
        Write(root, "site/late.key", "late");
        await Wait.UntilAsync(() =>
        {
            using HttpRequestMessage request = new(HttpMethod.Get, new Uri(page.Address, "late.key"));
            using HttpResponseMessage answer = http.Send(request);
            return answer.StatusCode == HttpStatusCode.Forbidden;
        });

        // A page of a file outside the open folder has none beside it, not even its own folder's.
        ServedPage apart = new(Path.Join(outside, "page.html"), Html, root, server.Host);
        WorkspaceTrust.Trust(outside);
        try
        {
            server.Serve(apart);
            Assert.Equal((200, Html), await AskAsync(apart.Address));
            Assert.Equal(403, (await AskAsync(new Uri(apart.Address, "secret.txt"))).Status);
        }
        finally
        {
            WorkspaceTrust.TakeBack(outside);
        }

        // Trust taken back while the page is up: not even the page.
        server.Serve(page);
        WorkspaceTrust.TakeBack(root);
        Assert.Equal(403, (await AskAsync(page.Address)).Status);
        Assert.Equal(403, (await AskAsync(new Uri(page.Address, "site.css"))).Status);

        async Task Refused(string named, string said)
        {
            Assert.Equal((403, string.Empty), await AskAsync(new Uri(page.Address, named)));
            lock (refused)
            {
                Assert.Equal(said, refused[^1]);
            }
        }
    }

    [Fact]
    public async Task TheOpenFolderAndTheFileServedAreTrustedToo()
    {
        Write(root, "site/apart/app.js", "apart");
        using PageServer server = new();
        ServedPage page = new(index, Html, root, server.Host);
        server.Serve(page);
        string? refused = null;
        page.Refused += (_, said) => refused = said;
        Assert.Equal((200, "apart"), await AskAsync(new Uri(page.Address, "apart/app.js")));

        // A folder the person said not to trust, in the one that is.
        string apart = PathNames.Canonical(Path.Join(root, "site", "apart"));
        WorkspaceTrust.DeclineAlone(apart);
        try
        {
            Assert.Equal((403, string.Empty), await AskAsync(new Uri(page.Address, "apart/app.js")));
            Assert.Equal("site/apart/app.js as its folder is not trusted", refused);
            Assert.Equal((200, Html), await AskAsync(page.Address));
        }
        finally
        {
            WorkspaceTrust.ForgetAlone(apart);
        }

        // The page's own folder trusted, in an open one that is not.
        WorkspaceTrust.TakeBack(root);
        string site = PathNames.Canonical(Path.Join(root, "site"));
        WorkspaceTrust.TrustAlone(site);
        try
        {
            Assert.False(ServedPage.Trusted(index, root));
            Assert.True(ServedPage.Trusted(index, null));
            Assert.Equal(403, (await AskAsync(page.Address)).Status);
            Assert.Equal(403, (await AskAsync(new Uri(page.Address, "site.css"))).Status);
        }
        finally
        {
            WorkspaceTrust.TakeBack(site);
        }
    }

    [Fact]
    public async Task AnAddressOfAnotherMachinesIsNeverAskedOfTheDisk()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "/net is mounted as it is named elsewhere alone");
        File.CreateSymbolicLink(Path.Join(root, "site", "away"), "/net/example.invalid");
        using PageServer server = new();
        ServedPage page = new(index, Html, root, server.Host);
        server.Serve(page);
        Uri climbing = new(page.Address, string.Concat(Enumerable.Repeat("..%2F", 40)) + "net%2Fexample.invalid%2Fa.js");
        foreach (Uri named in (Uri[])[climbing, new Uri(page.Address, "away/a.js")])
        {
            Assert.Null(page.FileOf(named));
            // Nothing is there: where it leads was never looked at, or it would be said to lie outside.
            Assert.Equal((404, string.Empty), await AskAsync(named));
        }
    }

    [Fact]
    public async Task ARepositoryGitCannotReadServesNothingButThePage()
    {
        Git(root, "init", "-q");
        File.WriteAllText(Path.Join(root, ".git", "config"), "[not a config");
        using PageServer server = new();
        ServedPage page = new(index, Html, root, server.Host);
        server.Serve(page);
        Assert.Equal((200, Html), await AskAsync(page.Address));
        Assert.Equal(403, (await AskAsync(new Uri(page.Address, "site.css"))).Status);
    }

    [Theory]
    [InlineData("0,1500", 0d, 1500d)]
    [InlineData(" \"12.5,1500.75\" ", 12.5, 1500.75)]
    [InlineData("-240,30", -240d, 30d)]
    public void APagesPlaceIsReadFromEachWebViewsAnswerAndPutBack(string answer, double x, double y)
    {
        CultureInfo was = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            PagePlace place = PagePlace.Of(answer)!.Value;
            Assert.Equal(new PagePlace(x, y), place);
            Assert.Contains(string.Create(CultureInfo.InvariantCulture, $"}})({x}, {y});"), place.Restore, StringComparison.Ordinal);
        }
        finally
        {
            CultureInfo.CurrentCulture = was;
        }
        Assert.All((string?[])[null, "null", "1500", ",1500", "NaN,0"], none => Assert.Null(PagePlace.Of(none)));
    }

    private async Task<(int Status, string Text)> AskAsync(Uri address, Action<HttpRequestMessage>? with = null)
    {
        using HttpRequestMessage request = new(HttpMethod.Get, address);
        with?.Invoke(request);
        using HttpResponseMessage answer = await http.SendAsync(request, TestContext.Current.CancellationToken);
        return ((int)answer.StatusCode, await answer.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    private static void Git(string folder, params string[] args)
    {
        using Process git = Process.Start(new ProcessStartInfo("git", args) { WorkingDirectory = folder, UseShellExecute = false })!;
        git.WaitForExit();
        Assert.Equal(0, git.ExitCode);
    }

    private static string Write(string folder, string relative, string text)
    {
        string file = Path.Join(folder, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, text);
        return file;
    }
}
