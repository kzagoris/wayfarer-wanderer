// From Passenger 7894717d5 src/Passenger.App/Editors/HtmlPreview.cs, MIT (notices/Passenger/LICENSE): the page served from
// loopback on every system (PageServer.cs) rather than given as text with its folder's file address; a web view that is
// missing, fails or ends leaves the page's text and structure drawn by Wayfarer (Markdown.Page.cs) with the reason, where
// upstream says the reason alone; the view and the server let go with the file. English literals.
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Passenger.Core;
using Passenger.Text;

namespace WayfarerWanderer.App.Shell.Previews;

/// <summary>An HTML file's page beside its editor (.html, .htm), in the system's own web view with its styles and scripts
/// (<see cref="SystemPageViews"/>): given the text as the editor has it by a server on loopback (<see cref="PageServer"/>),
/// which gives it the open folder's files too (<see cref="ServedPage"/>), and given it again as typing pauses, at the place
/// it was scrolled to (<see cref="PagePlace"/>). The page never leaves itself: where it would go elsewhere, by a link or
/// its own script, the banner over it says where and opens it only when asked, a web page in the browser and a file in the
/// editor; it says too what was not served to it. Where no web view shows it, the page's text and structure are drawn by
/// Wayfarer itself, its scripts and styles never run or applied, saying why: a system without one, one that failed, a
/// window on no screen, and a folder not trusted, as a page's scripts are its code (<see cref="WorkspaceTrust"/>).</summary>
public sealed class HtmlPreview : PagePreview
{
    /// <summary>What the line over the page's text and structure says after why.</summary>
    public const string Unstyled = "The page's text and structure: its scripts never run and its styles are not applied.";

    /// <summary>The most characters a page given to the web view has.</summary>
    internal static int MostText { get; set; } = 32 * 1024 * 1024;

    private const string TooLong = "The page is too long for the web view";

    /// <summary>The most times in <see cref="LeavingSpan"/> a page is kept from going elsewhere before it is taken for one
    /// that does nothing else.</summary>
    internal const int MostLeaving = 50;

    private static readonly TimeSpan LeavingSpan = TimeSpan.FromSeconds(10);

    /// <summary>How long the web view may take to ask for a page it was sent to.</summary>
    internal static TimeSpan AskingLimit { get; set; } = TimeSpan.FromSeconds(20);

    /// <summary>The web views pages show in; a test stands in for the system's.</summary>
    internal static IPageViews Views { get; set; } = new SystemPageViews();

    /// <summary>Ends once every page on its way in some preview's web view has loaded or been let go. A web view is made
    /// while none is: WebKitGTK asks this thread whether a page may go on, and this thread waits for WebKitGTK to make one,
    /// so the two at once would wait for each other for good.</summary>
    private static Task quiet = Task.CompletedTask;

    private readonly Banner banner = new();
    private readonly Button open;
    private readonly Control drawn;
    private readonly DockPanel place = new() { LastChildFill = true };
    private readonly DispatcherTimer asking;

    /// <summary>What the page asked for since it was last given and was not served, each with why.</summary>
    private readonly List<string> notServed = [];

    /// <summary>Where the page last went that it was kept from since it was last given, what opening it does, or why it is
    /// never opened; null for nowhere.</summary>
    private (Uri To, Action? Open, bool Never)? wentAway;

    private int leaving;
    private long leavingSince;
    private IPageView? view;
    private PageServer? server;
    private ServedPage? serving;

    /// <summary>Where the page was scrolled to as it was last given again, put back once the new page has loaded.</summary>
    private PagePlace? scrolled;

    /// <summary>Whether a page given has yet to load, ended as it has: read meanwhile, its place would be its start.</summary>
    private TaskCompletionSource? landing;

    /// <summary>Whether a load failed since the page was last given; the page may load all the same, where the one that
    /// failed was the page's before it.</summary>
    private bool missed;

    /// <summary>Why the page is drawn rather than shown, kept until the file is shown again; null while it may show.</summary>
    private string? why;

    /// <summary>Whether the file is of a folder not trusted, its page withheld.</summary>
    private bool withheld;

    private CancellationTokenSource showing = new();

    public HtmlPreview()
    {
        open = banner.Link("Open", () => wentAway?.Open?.Invoke());
        drawn = Child!;
        Child = null;
        place.Children.Add(banner);
        place.Children.Add(drawn);
        Child = place;
        asking = new DispatcherTimer(DispatcherPriority.Background) { Interval = AskingLimit };
        asking.Tick += (_, _) =>
        {
            asking.Stop();
            // One kept from going elsewhere stands as it was.
            if (serving is { Given: false } || missed && landing is not null && wentAway is null)
            {
                Fail("The system's web view did not load the page");
            }
        };
    }

    /// <summary>The page's title, null where it gives none or the web view shows it.</summary>
    public string? Title { get; private set; }

    /// <summary>Whether the system's web view has the page, rather than Wayfarer drawing it.</summary>
    public bool Shows => view is not null;

    /// <summary>Why the page is drawn by Wayfarer rather than shown in the web view; null while it is shown.</summary>
    public string? Why => withheld ? Refusals.Untrusted : why;

    /// <summary>Where the page last given is served, null while none is.</summary>
    public Uri? Address => serving?.Address;

    /// <summary>How many pages given have loaded in the web view, each then put back at the place it was given at.</summary>
    public int Landed { get; private set; }

    /// <summary>What the banner over the page says of where it went and what it was not served; null for nothing.</summary>
    public string? Refused => banner.Said;

    /// <summary>What the banner's link says, null while it shows none.</summary>
    public string? Opens => open.IsVisible ? open.Content as string : null;

    /// <summary>The banner's link, which opens where the page went.</summary>
    public Button OpenLink => open;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        WorkspaceTrust.Changed += OnTrustChanged;
        FollowTrust();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        WorkspaceTrust.Changed -= OnTrustChanged;
        base.OnDetachedFromVisualTree(e);
    }

    private void OnTrustChanged(object? sender, EventArgs e) => UiThread.Post(FollowTrust);

    /// <summary>The file's page given again where its folder's trust no longer stands as it did when last given: shown once
    /// trusted, and taken away with its scripts where its trust is taken back, or the open folder's.</summary>
    private void FollowTrust()
    {
        if (Path is { } path)
        {
            IdeErrors.Observe(FollowTrustAsync(path, Root));
        }
    }

    private async Task FollowTrustAsync(string path, string? root)
    {
        bool trusted = await BackgroundWork.Run(() => ServedPage.Trusted(path, root));
        if (Path != path || Root != root)
        {
            // Another file is shown, which was asked about before this change perhaps.
            FollowTrust();
        }
        else if (trusted == withheld)
        {
            if (!withheld)
            {
                TakeAway();
            }
            await DrawNowAsync();
        }
    }

    protected override async Task DrawAsync(TextSnapshot text, string path, Func<bool> current)
    {
        CancellationToken shown = showing.Token;
        string? root = Root;
        // A link in a trusted folder may lead to a file of one that is not, and the page is served the open folder's files.
        bool trusted = await BackgroundWork.Run(() => ServedPage.Trusted(path, root));
        if (!current())
        {
            return;
        }
        withheld = !trusted;
        // Asked of every text: it may grow past what is given, and shrink again.
        if (text.Length > MostText)
        {
            why ??= TooLong;
        }
        else if (why == TooLong)
        {
            why = null;
        }
        if (trusted && view is null && why is null)
        {
            string? none = await WhyNoneAsync(shown);
            if (!current())
            {
                return;
            }
            why = none;
        }
        if (Why is null)
        {
            try
            {
                if (await GiveAsync(text, path, root, current, shown))
                {
                    return;
                }
                withheld = true;
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                // Each system's web view throws its own.
                IdeErrors.Write($"The HTML preview could not give its page to the system's web view: {error}");
                if (!current())
                {
                    return;
                }
                why = $"The page could not be given to the system's web view: {error.Message}";
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
        TakeAway();
        await base.DrawAsync(text, path, current);
    }

    private async Task<string?> WhyNoneAsync(CancellationToken shown)
    {
        try
        {
            return await Views.WhyNoneAsync(TopLevel.GetTopLevel(this), shown);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
    }

    /// <summary>The web view given the page, made as it is first needed; the page it holds is read first for where it was
    /// scrolled to, unless that has yet to load. False where it is trusted no more, the page and the server then to be let
    /// go.</summary>
    private async Task<bool> GiveAsync(TextSnapshot text, string path, string? root, Func<bool> current, CancellationToken shown)
    {
        if (view is { } holding && landing is null)
        {
            PagePlace? at = await PlaceOf(holding);
            if (!current())
            {
                return true;
            }
            scrolled = at;
        }
        if (view is null && !quiet.IsCompleted)
        {
            try
            {
                await quiet.WaitAsync(TimeSpan.FromSeconds(3), shown);
            }
            catch (TimeoutException)
            {
                // A page that takes that long to load is waiting for the network, not for this thread.
            }
        }
        // Its trust may have been taken back meanwhile, here and as the page is made.
        bool trusted = await BackgroundWork.Run(() => ServedPage.Trusted(path, root));
        if (!current() || !trusted)
        {
            return !current();
        }
        Uri host = (server ??= new PageServer()).Host;
        (ServedPage page, trusted) = await BackgroundWork.Run(() => (new ServedPage(path, text.ToString(), root, host), ServedPage.Trusted(path, root)));
        if (!current() || !trusted)
        {
            return !current();
        }
        if (server is not { } serves)
        {
            return true;
        }
        page.Refused += (_, file) => UiThread.Post(() => NotServed(page, file));
        serves.Serve(page);
        serving = page;
        notServed.Clear();
        wentAway = null;
        leaving = 0;
        missed = false;
        Tell();
        Land();
        landing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        quiet = quiet.IsCompleted ? landing.Task : Task.WhenAll(quiet, landing.Task);
        if (view is null)
        {
            Title = null;
            Page.Children.Clear();
            drawn.IsVisible = false;
            view = Views.Make();
            view.MayGo = to => !Leaving(to);
            view.Landed += OnLanded;
            view.Missed += OnMissed;
            view.Failed += OnFailed;
            place.Children.Add(view.Control);
        }
        view.Navigate(page.Address);
        asking.Stop();
        asking.Interval = AskingLimit;
        asking.Start();
        return true;
    }

    /// <summary>Ends the wait for a page on its way, loaded or let go.</summary>
    private void Land()
    {
        landing?.TrySetResult();
        landing = null;
    }

    /// <summary>Where the page in the web view is scrolled to; null where the web view cannot say.</summary>
    private static async Task<PagePlace?> PlaceOf(IPageView web)
    {
        try
        {
            // A page whose script never ends answers nothing.
            return PagePlace.Of(await web.InvokeScript(PagePlace.Read).WaitAsync(TimeSpan.FromSeconds(2)));
        }
        catch (Exception error)
        {
            // Each system's web view throws its own; the page is given at its start.
            IdeErrors.Write($"The HTML preview could not read where its page was scrolled to: {error.Message}");
            return null;
        }
    }

    private void OnLanded(object? sender, EventArgs e)
    {
        if (landing is not null && serving is { Given: true } && sender is IPageView web && web == view)
        {
            Land();
            IdeErrors.Observe(PutBackAsync(web, scrolled));
        }
    }

    private async Task PutBackAsync(IPageView web, PagePlace? at)
    {
        if (at is { Away: true } back)
        {
            try
            {
                await web.InvokeScript(back.Restore);
            }
            catch (Exception error)
            {
                // Each system's web view throws its own; the page stays at its start.
                IdeErrors.Write($"The HTML preview could not put its page back where it was scrolled to: {error.Message}");
            }
        }
        Landed++;
    }

    private void OnMissed(object? sender, EventArgs e) => missed |= sender == view;

    private void OnFailed(object? sender, string reason)
    {
        if (sender == view)
        {
            Fail(reason);
        }
    }

    /// <summary>The web view given up, why said over the page's text and structure drawn in its place, until the file is
    /// shown again.</summary>
    private void Fail(string reason)
    {
        IdeErrors.Write($"The HTML preview draws its page itself: {reason}");
        why = reason;
        // Told from within the web view's own event, which is let end first.
        UiThread.Post(() =>
        {
            if (why is not null && Document is not null)
            {
                TakeAway();
                IdeErrors.Observe(DrawNowAsync());
            }
        });
    }

    /// <summary>The web view and the server let go, with the page they held and its scripts; the page drawn may show.</summary>
    private void TakeAway()
    {
        asking.Stop();
        showing.Cancel();
        showing.Dispose();
        showing = new CancellationTokenSource();
        Land();
        scrolled = null;
        serving = null;
        server?.Dispose();
        server = null;
        if (view is { } gone)
        {
            view = null;
            gone.Landed -= OnLanded;
            gone.Missed -= OnMissed;
            gone.Failed -= OnFailed;
            place.Children.Remove(gone.Control);
            gone.Dispose();
        }
        notServed.Clear();
        wentAway = null;
        Tell();
        drawn.IsVisible = true;
    }

    protected override void Clear()
    {
        TakeAway();
        base.Clear();
        Title = null;
        why = null;
        withheld = false;
    }

    /// <summary>Whether the web view's going to <paramref name="to"/> leaves the page, which it never does: the page's own
    /// load goes on, as does a jump within it; anywhere else the page is kept from, the banner saying where.</summary>
    public bool Leaving(Uri to)
    {
        if (!to.IsAbsoluteUri || to.Scheme is "about" or "data" or "blob" || serving is { } page && SamePage(to, page.Address))
        {
            return false;
        }
        if (leaving == 0 || Stopwatch.GetElapsedTime(leavingSince) > LeavingSpan)
        {
            (leaving, leavingSince) = (0, Stopwatch.GetTimestamp());
        }
        if (++leaving > MostLeaving)
        {
            if (why is null)
            {
                Fail("The page kept going elsewhere by itself");
            }
            return true;
        }
        KeptFrom(to);
        return true;
    }

    private static bool SamePage(Uri to, Uri page) =>
        string.Equals(to.GetLeftPart(UriPartial.Path), page.GetLeftPart(UriPartial.Path), StringComparison.Ordinal);

    /// <summary>Where the page would have gone, by a link or by its own script, said over it and opened only when asked: a
    /// web page in the browser, a file of the open folder or of this machine in the editor, and a share's or a device's path
    /// never (<see cref="FoundPaths.OfFileAddress"/>).</summary>
    private void KeptFrom(Uri to)
    {
        Action? opens = null;
        bool never = false;
        if (serving is { } page && page.Serves(to))
        {
            if (page.FileOf(to) is { } file)
            {
                (opens, open.Content) = (() => OpenFile(file), "Open in Editor");
                // The file's path, never the secret of the page's address.
                wentAway = (new Uri(file), opens, false);
                Tell();
                return;
            }
            to = new Uri(page.Shown(to), UriKind.Relative);
        }
        else if (to.Scheme is "http" or "https")
        {
            Uri web = to;
            (opens, open.Content) = (() => Open(web), "Open in Browser");
        }
        else if (to.IsFile)
        {
            if (FoundPaths.OfFileAddress(to) is { } local)
            {
                (opens, open.Content) = (() => OpenFile(local), "Open in Editor");
            }
            else
            {
                never = true;
            }
        }
        wentAway = (to, opens, never);
        Tell();
    }

    /// <summary>A file a page served asked for and was refused, said over the page while that page is the one shown.</summary>
    private void NotServed(ServedPage page, string file)
    {
        if (page == serving && !notServed.Contains(file) && notServed.Count < 20)
        {
            notServed.Add(file);
            Tell();
        }
    }

    /// <summary>The banner over the page: where it was kept from going, its link opening it where it opens, and what was
    /// not served to it; hidden for neither.</summary>
    private void Tell()
    {
        List<string> parts = [];
        if (wentAway is { } went)
        {
            string to = went.To is { IsAbsoluteUri: true, IsFile: true, Host: "" } ? PathNames.Shown(went.To.LocalPath, Root) : went.To.OriginalString;
            parts.Add($"The page was kept from going to {to}{(went.Never ? ", another machine's or a device's, which is never opened" : string.Empty)}");
        }
        if (notServed.Count > 0)
        {
            parts.Add($"Not served to the page: {string.Join("; ", notServed)}");
        }
        banner.Say(parts.Count == 0 ? null : string.Join(". ", parts));
        open.IsVisible = wentAway is { Open: not null };
    }

    private protected override IReadOnlyList<Markdown.Block> Read(string text) => Markdown.HtmlPage(text);

    private protected override Control? Head(string text)
    {
        Title = Markdown.HtmlTitle(text);
        StackPanel head = new() { Spacing = Gaps.Tight };
        if (Title is { } title)
        {
            head.Children.Add(new TextBlock { Classes = { StyleClasses.NotesTitle }, Text = title, TextWrapping = TextWrapping.Wrap });
        }
        head.Children.Add(new TextBlock
        {
            Classes = { StyleClasses.Caption, StyleClasses.Muted },
            Text = Why is { } reason ? $"{reason}. {Unstyled}" : Unstyled,
            TextWrapping = TextWrapping.Wrap,
            HorizontalAlignment = HorizontalAlignment.Left,
        });
        return head;
    }
}
