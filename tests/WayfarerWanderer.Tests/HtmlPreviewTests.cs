using System.Net;
using System.Net.Sockets;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Passenger.Core;
using Passenger.Editor;
using Passenger.Text;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Previews;

namespace WayfarerWanderer.Tests;

/// <summary>An HTML file's preview in a web view, a stand-in for the system's here: given the editor's text again as it
/// changes, at the place it was scrolled to; none in a folder not trusted; its text and structure drawn with the reason
/// where the web view is missing, fails or ends; kept from leaving its page; and let go, its port with it, once closed.
/// </summary>
public sealed class HtmlPreviewTests : IDisposable
{
    private const string Html = "<html><head><title>Home</title></head><body><h1>Welcome</h1><script>document.write('<p>ran</p>')</script></body></html>";
    private readonly string root = TestFolders.Create("wayfarer-html-");
    private readonly string state = TestFolders.Create("wayfarer-html-state-");
    private readonly string page;
    private readonly Standing views = new();
    private readonly HttpClient http = new(new HttpClientHandler { UseProxy = false });
    private readonly IPageViews were = HtmlPreview.Views;
    private readonly TimeSpan limit = HtmlPreview.AskingLimit;

    public HtmlPreviewTests()
    {
        page = Path.Join(root, "index.html");
        File.WriteAllText(page, Html);
        File.WriteAllText(Path.Join(root, "other.html"), "<h1>Other</h1>");
        File.WriteAllText(Path.Join(root, ".env"), "SECRET=1");
        HtmlPreview.Views = views;
    }

    public void Dispose()
    {
        HtmlPreview.Views = were;
        HtmlPreview.AskingLimit = limit;
        WorkspaceTrust.TakeBack(root);
        http.Dispose();
        TestFolders.Delete(root);
        TestFolders.Delete(state);
    }

    [AvaloniaFact]
    public async Task ThePageIsShownAgainAsItIsTypedAndLetGoWithItsPort()
    {
        WorkspaceTrust.Trust(root);
        (Window window, HtmlPreview preview, TextDocument text) = Open();
        try
        {
            View view = await ShownAsync(preview);
            Assert.Null(preview.Why);
            Assert.Null(preview.Refused);
            Assert.Equal(Html, await http.GetStringAsync(preview.Address, TestContext.Current.CancellationToken));
            view.Land();
            await Wait.UntilAsync(() => preview.Landed == 1);
            Assert.DoesNotContain(view.Scripts, script => script.Contains("scrollTo", StringComparison.Ordinal));

            // Typed into: the same view, another address, put back where it was.
            view.Place = "0,500";
            Uri before = preview.Address!;
            text.Edit([new TextEdit(text.Snapshot.Length, 0, "<p>Later</p>")], SelectionSet.Single(0), SelectionSet.Single(0));
            await Wait.UntilAsync(() => view.Went.Count == 2);
            Assert.NotEqual(before, preview.Address);
            Assert.EndsWith("<p>Later</p>", await http.GetStringAsync(preview.Address, TestContext.Current.CancellationToken), StringComparison.Ordinal);
            view.Land();
            await Wait.UntilAsync(() => preview.Landed == 2);
            Assert.Contains(view.Scripts, script => script.EndsWith("(0, 500);", StringComparison.Ordinal));

            // Grown too long it is drawn, and shown again once it is not.
            int most = HtmlPreview.MostText;
            HtmlPreview.MostText = text.Snapshot.Length;
            try
            {
                text.Edit([new TextEdit(0, 0, " ")], SelectionSet.Single(0), SelectionSet.Single(0));
                await Wait.UntilAsync(() => view.Disposed && preview.Blocks.Any());
                Assert.Equal("The page is too long for the web view", preview.Why);
                text.Edit([new TextEdit(0, 1, "")], SelectionSet.Single(0), SelectionSet.Single(0));
                view = await ShownAsync(preview, 2);
            }
            finally
            {
                HtmlPreview.MostText = most;
            }

            // Trust taken back takes the page and its scripts away at once; given again, another view shows it.
            Uri served = preview.Address!;
            WorkspaceTrust.TakeBack(root);
            await Wait.UntilAsync(() => view.Disposed && !preview.Shows && preview.Blocks.Any());
            Assert.Equal(Refusals.Untrusted, preview.Why);
            await LetGoAsync(served);
            Assert.Equal(2, views.Made.Count);
            WorkspaceTrust.Trust(root);
            await Wait.UntilAsync(() => views.Made.Count == 3 && preview.Shows && preview.Address is not null);

            served = preview.Address!;
            preview.Follow(null, null, null);
            Assert.False(preview.Shows);
            Assert.True(views.Made[2].Disposed);
            await LetGoAsync(served);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task NoWebViewIsMadeForAFolderNotTrustedNorALinkOutOfOneThatIs()
    {
        (Window window, HtmlPreview preview, _) = Open();
        try
        {
            await Wait.UntilAsync(() => preview.Drawn > 0);
            Drawn(preview, Refusals.Untrusted);

            string apart = Path.Join(state, "page.html");
            File.WriteAllText(apart, Html);
            if (!OperatingSystem.IsWindows())
            {
                WorkspaceTrust.Trust(root);
                string link = Path.Join(root, "link.html");
                File.CreateSymbolicLink(link, apart);
                await Wait.UntilAsync(() => preview.Shows);
                int made = views.Made.Count;
                int drawn = preview.Drawn;
                preview.Follow(new TextDocument(Html), link, root);
                await Wait.UntilAsync(() => preview.Drawn > drawn && preview.Blocks.Any());
                Assert.Equal(Refusals.Untrusted, preview.Why);
                Assert.Equal(made, views.Made.Count);
            }
        }
        finally
        {
            window.Close();
        }

        void Drawn(HtmlPreview shown, string why)
        {
            Assert.Equal(why, shown.Why);
            Assert.False(shown.Shows);
            Assert.Null(shown.Address);
            Assert.Empty(views.Made);
            Assert.Equal(0, views.Asked);
        }
    }

    /// <summary>The page is let go as soon as any place its trust rests on is trusted no more: its own path, where its links
    /// lead, and the open folder.</summary>
    [AvaloniaTheory]
    [InlineData("where its link leads")]
    [InlineData("the open folder")]
    [InlineData("while it is on its way")]
    public async Task APageStaysWhileEveryPlaceItsTrustRestsOnIsTrusted(string which)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "a link needs Developer Mode there");
        string site = Directory.CreateDirectory(Path.Join(root, "site")).FullName;
        string shown = Path.Join(site, "page.html");
        string apart = Path.Join(state, "page.html");
        File.WriteAllText(which == "where its link leads" ? apart : shown, Html);
        if (which == "where its link leads")
        {
            File.CreateSymbolicLink(shown, apart);
        }
        string lost = PathNames.Canonical(which == "where its link leads" ? state : root);
        WorkspaceTrust.TrustAlone(PathNames.Canonical(root));
        WorkspaceTrust.TrustAlone(PathNames.Canonical(state));
        HtmlPreview preview = new();
        Window window = new() { Width = 600, Height = 400, Content = preview };
        window.Show();
        try
        {
            if (which == "while it is on its way")
            {
                views.OnAsked = () => WorkspaceTrust.TakeBack(lost);
                preview.Follow(new TextDocument(Html), shown, root);
            }
            else
            {
                preview.Follow(new TextDocument(Html), shown, root);
                View view = await ShownAsync(preview);
                Uri served = preview.Address!;
                WorkspaceTrust.TakeBack(lost);
                if (which == "the open folder")
                {
                    // The page's own folder stays trusted.
                    WorkspaceTrust.TrustAlone(PathNames.Canonical(site));
                }
                await Wait.UntilAsync(() => view.Disposed);
                await LetGoAsync(served);
            }
            await Wait.UntilAsync(() => preview.Why is not null && preview.Blocks.Any());
            Assert.Equal(Refusals.Untrusted, preview.Why);
            Assert.False(preview.Shows);
            Assert.Null(preview.Address);
            Assert.Equal(which == "while it is on its way" ? 0 : 1, views.Made.Count);

            views.OnAsked = null;
            WorkspaceTrust.TrustAlone(lost);
            await Wait.UntilAsync(() => preview.Shows && preview.Address is not null);
        }
        finally
        {
            window.Close();
            WorkspaceTrust.TakeBack(PathNames.Canonical(site));
            WorkspaceTrust.TakeBack(PathNames.Canonical(state));
        }
    }

    [AvaloniaTheory]
    [InlineData("missing", "The page needs WebKitGTK")]
    [InlineData("making", "The page could not be given to the system's web view: no display")]
    [InlineData("going", "The page could not be given to the system's web view: no such view")]
    [InlineData("starting", "The system's web view did not start")]
    [InlineData("loading", "The system's web view did not load the page")]
    [InlineData("never asking", "The system's web view did not load the page")]
    [InlineData("leaving for good", "The page kept going elsewhere by itself")]
    public async Task AWebViewMissingOrFailingLeavesThePageDrawnSayingWhy(string how, string why)
    {
        WorkspaceTrust.Trust(root);
        views.None = how == "missing" ? why : null;
        views.MakingFails = how == "making" ? "no display" : null;
        views.GoingFails = how == "going" ? "no such view" : null;
        if (how is "never asking" or "loading")
        {
            HtmlPreview.AskingLimit = TimeSpan.FromSeconds(how == "loading" ? 2 : 0.05);
        }
        (Window window, HtmlPreview preview, TextDocument text) = Open();
        try
        {
            if (how is "starting" or "leaving for good" or "loading")
            {
                View view = await ShownAsync(preview);
                if (how == "loading")
                {
                    // Given to it, and lost on its way.
                    await http.GetStringAsync(preview.Address, TestContext.Current.CancellationToken);
                    view.Miss();
                }
                if (how == "starting")
                {
                    view.Fail(why);
                }
                for (int i = 0; how == "leaving for good" && i <= HtmlPreview.MostLeaving; i++)
                {
                    Assert.False(view.MayGo!(new Uri($"https://example.com/{i}")));
                }
            }
            await Wait.UntilAsync(() => preview.Why is not null && !preview.Shows && preview.Blocks.Any());
            Assert.Equal(why, preview.Why);
            Assert.Equal("Home", preview.Title);
            Assert.Equal(["Welcome"], preview.Blocks.Select(b => b.Shown));
            Assert.Contains(preview.GetVisualDescendants().OfType<TextBlock>(), said => said.Text == $"{why}. {HtmlPreview.Unstyled}");
            Assert.All(views.Made, made => Assert.True(made.Disposed));
            Assert.Null(preview.Address);

            // It follows the text as drawn, trying no web view again until the file is shown anew.
            int tried = views.Made.Count;
            text.Edit([new TextEdit(0, 0, "<p>Typed</p>")], SelectionSet.Single(0), SelectionSet.Single(0));
            await Wait.UntilAsync(() => preview.Text.Contains("Typed", StringComparison.Ordinal));
            Assert.Equal(tried, views.Made.Count);
            (views.None, views.MakingFails, views.GoingFails, HtmlPreview.AskingLimit) = (null, null, null, limit);
            preview.Follow(null, null, null);
            preview.Follow(text, page, root);
            await Wait.UntilAsync(() => preview.Shows);
            Assert.Null(preview.Why);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ThePageIsKeptFromLeavingAndTheBannerOpensWhereItWent()
    {
        WorkspaceTrust.Trust(root);
        (Window window, HtmlPreview preview, _) = Open();
        List<string> opened = [];
        preview.WebLinkClicked += (_, to) => opened.Add(to.AbsoluteUri);
        preview.FileLinkClicked += (_, file) => opened.Add(file);
        try
        {
            View view = await ShownAsync(preview);
            Uri at = preview.Address!;
            Assert.True(view.MayGo!(at));
            Assert.True(view.MayGo(new Uri(at, "#part")));
            Assert.True(view.MayGo(new Uri("about:blank")));
            Assert.Null(preview.Refused);

            Assert.False(view.MayGo(new Uri("https://example.com/a")));
            Assert.Equal("The page was kept from going to https://example.com/a", preview.Refused);
            Assert.Equal("Open in Browser", preview.Opens);
            Click();
            Assert.False(view.MayGo(new Uri(at, "other.html")));
            Assert.Equal("The page was kept from going to other.html", preview.Refused);
            Assert.Equal("Open in Editor", preview.Opens);
            Click();
            Assert.Equal(["https://example.com/a", Path.Join(root, "other.html")], opened);

            // A share's path would send the person's name to its machine: never opened. Nor is any other scheme.
            Assert.False(view.MayGo(new Uri("file://server/share/a.html")));
            Assert.EndsWith("another machine's or a device's, which is never opened", preview.Refused, StringComparison.Ordinal);
            Assert.Null(preview.Opens);
            Assert.False(view.MayGo(new Uri("mailto:a@example.com")));
            Assert.Null(preview.Opens);
            Assert.False(view.MayGo(new Uri(at, "../../a%20b?c")));
            Assert.DoesNotContain(at.Segments[1].TrimEnd('/'), preview.Refused, StringComparison.Ordinal);

            // What is not served to it is said too.
            using HttpResponseMessage hidden = await http.GetAsync(new Uri(at, ".env"), TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.Forbidden, hidden.StatusCode);
            await Wait.UntilAsync(() => preview.Refused!.EndsWith("Not served to the page: .env as its name begins with a dot", StringComparison.Ordinal));
        }
        finally
        {
            window.Close();
        }

        void Click() => preview.OpenLink.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
    }

    [AvaloniaFact]
    public async Task ClosingTheTabOrTheWindowLetsTheWebViewAndItsPortGo()
    {
        WorkspaceTrust.Trust(root);
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.KeptStateRoot = state;
        window.Show();
        try
        {
            await window.OpenWorkspaceAsync(root, TestContext.Current.CancellationToken);
            window.OpenSource(page);
            Assert.Null(window.Actions.Registry.Run(AppActions.HtmlPreview));
            View first = await ShownAsync(window.HtmlPreview);
            Uri served = window.HtmlPreview.Address!;
            // Hidden, its scripts end too.
            Assert.Null(window.Actions.Registry.Run(AppActions.HtmlPreview));
            Assert.True(first.Disposed);
            await LetGoAsync(served);

            Assert.Null(window.Actions.Registry.Run(AppActions.HtmlPreview));
            await Wait.UntilAsync(() => views.Made.Count == 2 && window.HtmlPreview.Address is not null);
            served = window.HtmlPreview.Address!;
            window.Close();
            await Wait.UntilAsync(() => views.Made[1].Disposed);
            await LetGoAsync(served);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ThisTestsOwnWindowIsOnNoScreen()
    {
        Window window = new();
        window.Show();
        Assert.Equal(SystemPageViews.Unseen, await new SystemPageViews().WhyNoneAsync(window, TestContext.Current.CancellationToken));
        Assert.Equal(SystemPageViews.Unseen, await new SystemPageViews().WhyNoneAsync(null, TestContext.Current.CancellationToken));
        window.Close();
    }

    private (Window Window, HtmlPreview Preview, TextDocument Text) Open()
    {
        HtmlPreview preview = new();
        TextDocument text = new(Html);
        Window window = new() { Width = 600, Height = 400, Content = preview };
        window.Show();
        preview.Follow(text, page, root);
        return (window, preview, text);
    }

    private async Task<View> ShownAsync(HtmlPreview preview, int made = 1)
    {
        await Wait.UntilAsync(() => preview.Shows && views.Made.Count >= made && views.Made[^1].Went.Count > 0);
        return views.Made[^1];
    }

    private static async Task LetGoAsync(Uri served) => await Wait.UntilAsync(() =>
    {
        using Socket asks = new(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        try
        {
            asks.Connect(IPAddress.Loopback, served.Port);
            return false;
        }
        catch (SocketException)
        {
            return true;
        }
    }, "the preview's port let go");

    private sealed class Standing : IPageViews
    {
        public string? None { get; set; }

        public string? MakingFails { get; set; }

        public string? GoingFails { get; set; }

        public int Asked { get; private set; }

        public Action? OnAsked { get; set; }

        public List<View> Made { get; } = [];

        public Task<string?> WhyNoneAsync(TopLevel? window, CancellationToken cancel)
        {
            Asked++;
            OnAsked?.Invoke();
            return Task.FromResult(None);
        }

        public IPageView Make()
        {
            if (MakingFails is { } why)
            {
                throw new InvalidOperationException(why);
            }
            Made.Add(new View(GoingFails));
            return Made[^1];
        }
    }

    private sealed class View(string? goingFails) : IPageView
    {
        public Control Control { get; } = new Border();

        public Func<Uri, bool>? MayGo { get; set; }

        public event EventHandler? Landed;

        public event EventHandler? Missed;

        public event EventHandler<string>? Failed;

        public List<Uri> Went { get; } = [];

        public List<string> Scripts { get; } = [];

        public string Place { get; set; } = "0,0";

        public bool Disposed { get; private set; }

        public void Land() => Landed?.Invoke(this, EventArgs.Empty);

        public void Miss() => Missed?.Invoke(this, EventArgs.Empty);

        public void Fail(string why) => Failed?.Invoke(this, why);

        public void Navigate(Uri address)
        {
            if (goingFails is not null)
            {
                throw new InvalidOperationException(goingFails);
            }
            Went.Add(address);
        }

        public Task<string?> InvokeScript(string script)
        {
            Scripts.Add(script);
            return Task.FromResult<string?>(Place);
        }

        public void Dispose() => Disposed = true;
    }
}
