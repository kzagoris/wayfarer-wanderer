// After Passenger 7894717d5 src/Passenger.App/Editors/HtmlPreview.cs (MIT, notices/Passenger/LICENSE): the system's web
// view as upstream sets it up (private, its ground white), apart from the preview so a test stands in for it; what fails
// in it is told rather than left an empty page.
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;
using Passenger.Core;
using WayfarerWanderer.App.Shell.State;

namespace WayfarerWanderer.App.Shell.Previews;

/// <summary>A web view that shows an HTML preview's page, on the window's thread. Taken out of the window and disposed, it
/// has ended with its processes.</summary>
public interface IPageView : IDisposable
{
    /// <summary>What stands in the preview.</summary>
    Control Control { get; }

    /// <summary>Whether the page may go to an address: asked before it goes, by a link or its own script.</summary>
    Func<Uri, bool>? MayGo { get; set; }

    /// <summary>A page navigated to has loaded.</summary>
    event EventHandler? Landed;

    /// <summary>A load failed: the page's, or one of another address it was kept from.</summary>
    event EventHandler? Missed;

    /// <summary>The view could not start, or its page's process ended: why.</summary>
    event EventHandler<string>? Failed;

    void Navigate(Uri address);

    /// <summary>Runs a script in the page, answering what it comes to.</summary>
    Task<string?> InvokeScript(string script);
}

/// <summary>The web views there are to show a page in: the system's, or a test's.</summary>
public interface IPageViews
{
    /// <summary>Why this system, or the window a preview is in, shows no page; null where one shows.</summary>
    Task<string?> WhyNoneAsync(TopLevel? window, CancellationToken cancel);

    IPageView Make();
}

/// <summary>The system's own web views: WebView2, WKWebView, WebKitGTK (or WPE WebKit where it alone is there).</summary>
public sealed class SystemPageViews : IPageViews
{
    /// <summary>Said of a window drawn on no screen (an agent's, a test's).</summary>
    public const string Unseen = "This window is on no screen, so the page is not given to the system's web view";

    private const string NoWebKitGtk =
        "The page needs WebKitGTK 4.1, which this system lacks: install it (libwebkit2gtk-4.1-0 on Ubuntu and Debian, webkit2gtk4.1 on Fedora, webkit2gtk-4.1 on Arch) and open the file again";

    private const string NoWebView2 = "The page needs Microsoft's WebView2 Runtime, which this system lacks: install it and open the file again";

    /// <summary>The views taken, the first there is: WebKitGTK ahead of WPE WebKit, which keeps what a page leaves on disk,
    /// and never Windows' own old web view (EdgeHTML).</summary>
    internal static readonly IReadOnlyList<WebViewAdapterType> Taken = [WebViewAdapterType.WebView2, WebViewAdapterType.WebKitGtk, WebViewAdapterType.WpeWebKit];

    public async Task<string?> WhyNoneAsync(TopLevel? window, CancellationToken cancel) =>
        window?.TryGetPlatformHandle() is not { Handle: not 0, HandleDescriptor: "XID" or "HWND" or "NSWindow" } ? Unseen
            : await BackgroundWork.Run(Lacking, cancel);

    /// <summary>Why the system shows no page, asked again each time, so a web view installed meanwhile is found.</summary>
    private static string? Lacking()
    {
        try
        {
            return OperatingSystem.IsLinux() ? Installed(WebViewAdapterType.WebKitGtk) || Installed(WebViewAdapterType.WpeWebKit) ? null : NoWebKitGtk
                : OperatingSystem.IsWindows() ? Installed(WebViewAdapterType.WebView2) ? null : NoWebView2
                : null;
        }
        catch (Exception error)
        {
            // Each system's web view throws its own.
            IdeErrors.Write($"The HTML preview could not look for the system's web view: {error}");
            return $"The system's web view could not be found: {error.Message}";
        }
    }

    private static bool Installed(WebViewAdapterType type) => WebViewAdapterInfo.GetAdapterInfo(type).IsInstalled;

    public IPageView Make()
    {
        if (OperatingSystem.IsLinux())
        {
            WebKitGtk.Prepare();
        }
        return new SystemPageView();
    }

    private sealed class SystemPageView : IPageView
    {
        private readonly NativeWebView web = new() { Background = Brushes.White, AdapterPreference = Taken };

        /// <summary>The window it stands in, whose scale its page has.</summary>
        private TopLevel? window;

        /// <summary>Whether the page is kept from saving files to the person's Downloads folder; until it is, it goes
        /// nowhere.</summary>
        private bool saves = true;

        public SystemPageView()
        {
            web.EnvironmentRequested += (_, e) => Private(e);
            web.AdapterCreated += OnAdapter;
            web.NavigationStarted += OnNavigating;
            web.NavigationCompleted += OnNavigated;
            web.NewWindowRequested += OnNewWindow;
            web.ProcessTerminated += OnEnded;
            web.PropertyChanged += OnProperty;
        }

        public Control Control => web;

        public Func<Uri, bool>? MayGo { get; set; }

        public event EventHandler? Landed;

        public event EventHandler? Missed;

        public event EventHandler<string>? Failed;

        public void Navigate(Uri address) => web.Navigate(address);

        public Task<string?> InvokeScript(string script) => web.InvokeScript(script);

        private void OnAdapter(object? sender, WebViewAdapterEventArgs e)
        {
            if (window is not null)
            {
                window.ScalingChanged -= OnScaling;
            }
            window = TopLevel.GetTopLevel(web);
            if (window is not null)
            {
                window.ScalingChanged += OnScaling;
            }
            RefuseDownloads(e.TryGetPlatformHandle());
            Scale(e.TryGetPlatformHandle());
            // A WKWebView left to draw no ground shows the window through a page setting no background.
            if (OperatingSystem.IsMacOS() && e.TryGetPlatformHandle() is IAppleWKWebViewPlatformHandle apple)
            {
                nint key = MacObjC.Send(MacObjC.Class("NSString"), MacObjC.Selector("stringWithUTF8String:"), "drawsBackground");
                nint yes = MacObjC.Send(MacObjC.Class("NSNumber"), MacObjC.Selector("numberWithBool:"), true);
                MacObjC.Send(apple.WKWebView, MacObjC.Selector("setValue:forKey:"), yes, key);
            }
        }

        /// <summary>Has what a page downloads cancelled, which each system's web view but WKWebView saves unasked: that one
        /// starts a download only where its navigation is answered with one, and Avalonia's never is. The page is not
        /// loaded before: whether it may go on is asked of this thread.</summary>
        private void RefuseDownloads(IPlatformHandle? handle)
        {
            saves = true;
            try
            {
                if (OperatingSystem.IsLinux() && handle is IGtkWebViewPlatformHandle { WebKitWebView: not 0 } gtk)
                {
                    WebKitGtk.RefuseDownloads(gtk.WebKitWebView);
                }
                else if (OperatingSystem.IsLinux() && handle is ILinuxWpePlatformHandle { WebKitWebView: not 0 } wpe)
                {
                    WebKitGtk.RefuseWpeDownloads(wpe.WebKitWebView);
                }
                else if (OperatingSystem.IsWindows() && handle is IWindowsWebView2PlatformHandle { CoreWebView2: not 0 } windows)
                {
                    WebView2Downloads.Refuse(windows.CoreWebView2);
                }
                else if (!OperatingSystem.IsMacOS())
                {
                    throw new InvalidOperationException("The web view gives no handle");
                }
                saves = false;
            }
            catch (Exception error)
            {
                // Each system's web view throws its own.
                IdeErrors.Write($"The HTML preview could not keep its page from downloading files: {error}");
                Failed?.Invoke(this, "The system's web view could not be kept from saving files the page downloads");
            }
        }

        private void OnScaling(object? sender, EventArgs e) => Scale(web.TryGetPlatformHandle());

        private void Scale(IPlatformHandle? handle)
        {
            if (OperatingSystem.IsLinux() && handle is IGtkWebViewPlatformHandle { WebKitWebView: not 0 } gtk && window is { } shown)
            {
                WebKitGtk.Zoom(gtk.WebKitWebView, shown.RenderScaling);
            }
        }

        private void OnNavigating(object? sender, WebViewNavigationStartingEventArgs e)
        {
            // Where it goes is said of every load; one that is not is kept from.
            if (saves || e.Request is not { } to || MayGo?.Invoke(to) == false)
            {
                e.Cancel = true;
            }
        }

        private void OnNavigated(object? sender, WebViewNavigationCompletedEventArgs e)
        {
            (e.IsSuccess ? Landed : Missed)?.Invoke(this, EventArgs.Empty);
        }

        private void OnNewWindow(object? sender, WebViewNewWindowRequestedEventArgs e)
        {
            e.Handled = true;
            if (e.Request is { IsAbsoluteUri: true } to)
            {
                MayGo?.Invoke(to);
            }
        }

        private void OnEnded(object? sender, WebViewProcessTerminatedEventArgs e) => Failed?.Invoke(this, "The page's process in the system's web view ended");

        private void OnProperty(object? sender, AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property == NativeWebView.AdapterInfoProperty && web.AdapterInfo is DetailedWebViewAdapterInfo { UnavailableReason: { } why })
            {
                Failed?.Invoke(this, $"The system's web view did not start: {why.TrimEnd('.')}");
            }
        }

        /// <summary>The web view keeps nothing a page leaves (cookies, storage), its folders the state's cache, never the
        /// app's.</summary>
        private static void Private(WebViewEnvironmentRequestedEventArgs e)
        {
            string folder = StateStore.Cache("webview");
            Directory.CreateDirectory(folder);
            switch (e)
            {
                case WindowsWebView2EnvironmentRequestedEventArgs windows:
                    windows.UserDataFolder = folder;
                    windows.IsInPrivateModeEnabled = true;
                    break;
                case AppleWKWebViewEnvironmentRequestedEventArgs apple:
                    apple.NonPersistentDataStore = true;
                    break;
                case GtkWebViewEnvironmentRequestedEventArgs gtk:
                    gtk.BaseDataDirectory = Path.Combine(folder, "data");
                    gtk.BaseCacheDirectory = Path.Combine(folder, "cache");
                    gtk.EphemeralDataManager = true;
                    break;
                case LinuxWpeWebViewEnvironmentRequestedEventArgs wpe:
                    wpe.DataDirectory = Path.Combine(folder, "data");
                    wpe.CacheDirectory = Path.Combine(folder, "cache");
                    break;
            }
        }

        public void Dispose()
        {
            MayGo = null;
            if (window is not null)
            {
                window.ScalingChanged -= OnScaling;
                window = null;
            }
            web.AdapterCreated -= OnAdapter;
            web.NavigationStarted -= OnNavigating;
            web.NavigationCompleted -= OnNavigated;
            web.NewWindowRequested -= OnNewWindow;
            web.ProcessTerminated -= OnEnded;
            web.PropertyChanged -= OnProperty;
        }
    }
}
