using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Avalonia.Threading;
using Passenger.Core;

namespace WayfarerWanderer.App.Shell.Previews;

/// <summary>What Avalonia's web view leaves for WebKitGTK to be told on Linux: it sizes GTK's window in the screen's pixels,
/// which GTK takes for its own units, each as many pixels as GDK_SCALE (2 on a sharp screen) says, so a page stood twice as
/// large as its place and was cut; the frames WebKitGTK hands an X11 window through the graphics card come with red and
/// blue changed for each other; and what a page downloads, which WebKitGTK saves to the person's Downloads folder where
/// nothing tells it not to, is told to nobody.</summary>
[SupportedOSPlatform("linux")]
internal static partial class WebKitGtk
{
    /// <summary>How long the application's end waits for GTK's thread to let its pages go.</summary>
    private static readonly TimeSpan Leaving = TimeSpan.FromSeconds(3);

    /// <summary>The libraries a WebKitWebView may be of, in the order Avalonia's web view looks for them, the first there
    /// being its own.</summary>
    private static readonly string[] Gtk = ["libwebkit2gtk-4.1.so.0", "libwebkit2gtk-4.1.so", "libwebkit2gtk-4.0.so.37", "libwebkit2gtk-4.0.so"];

    private static readonly string[] Wpe = ["libWPEWebKit-2.0.so.1"];

    private static bool prepared;

    /// <summary>Set in this process's own native environment, which GTK reads as it starts and the page's processes inherit;
    /// .NET's copy, which every other program Wayfarer starts is given, keeps the person's. Called before the first web
    /// view, on the window's thread.</summary>
    public static void Prepare()
    {
        if (prepared)
        {
            return;
        }
        prepared = true;
        // One pixel a unit; the page is as large as the window's scale makes it by its zoom (Zoom).
        if (SetEnv("GDK_SCALE", "1", 1) != 0 || SetEnv("WEBKIT_DMABUF_RENDERER_FORCE_SHM", "1", 0) != 0)
        {
            IdeErrors.Write("The HTML preview could not set WebKitGTK's environment: its page may be cut, or its colours changed");
        }
        Dispatcher.UIThread.ShutdownStarted += (_, _) => LetGo();
    }

    /// <summary>Waits, as the application ends, until GTK's thread has let the pages closed go, answering meanwhile what it
    /// asks: asked whether a page may load by a window's thread that is no more, it would end the process with an
    /// error.</summary>
    private static unsafe void LetGo()
    {
        DispatcherFrame frame = new(exitWhenRequested: false);
        nint asked = GCHandle.ToIntPtr(GCHandle.Alloc(frame));
        // After every page's end, each asked of the same thread before.
        if (GTimeoutAdd(0, &LetGoNow, asked) == 0)
        {
            GCHandle.FromIntPtr(asked).Free();
            return;
        }
        using IDisposable late = DispatcherTimer.RunOnce(() => frame.Continue = false, Leaving, DispatcherPriority.Send);
        Dispatcher.UIThread.PushFrame(frame);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int LetGoNow(nint asked)
    {
        GCHandle handle = GCHandle.FromIntPtr(asked);
        try
        {
            DispatcherFrame frame = (DispatcherFrame)handle.Target!;
            // Behind all it was told of the pages before: a message left when the window's thread ends throws where nothing
            // catches it.
            Dispatcher.UIThread.Post(() => frame.Continue = false, DispatcherPriority.SystemIdle);
        }
        catch (Exception error)
        {
            // Thrown into GTK it would end the process; the application's end waits no longer than Leaving.
            Log("could not say that its pages were let go", error);
        }
        finally
        {
            handle.Free();
        }
        return 0;
    }

    /// <summary>Makes a page as large as the window's scale makes the window's own text, on GTK's thread.</summary>
    /// <param name="webView">The WebKitWebView, alive as this is called.</param>
    /// <param name="scale">The window's pixels to a unit.</param>
    public static unsafe void Zoom(nint webView, double scale)
    {
        // Held until it is done: the view may be let go first.
        GObjectRef(webView);
        nint asked = GCHandle.ToIntPtr(GCHandle.Alloc((webView, scale)));
        if (GTimeoutAdd(0, &ZoomNow, asked) == 0)
        {
            GCHandle.FromIntPtr(asked).Free();
            GObjectUnref(webView);
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static unsafe int ZoomNow(nint asked)
    {
        GCHandle handle = GCHandle.FromIntPtr(asked);
        nint held = 0;
        try
        {
            (held, double scale) = ((nint, double))handle.Target!;
            ((delegate* unmanaged[Cdecl]<nint, double, void>)Export(Gtk, "webkit_web_view_set_zoom_level"))(held, scale);
        }
        catch (Exception error)
        {
            // Thrown into GTK it would end the process.
            Log("could not make its page as large as the window's text", error);
        }
        finally
        {
            handle.Free();
            if (held != 0)
            {
                GObjectUnref(held);
            }
        }
        // Once.
        return 0;
    }

    /// <summary>Has every download of a WebKitWebView of WebKitGTK cancelled as it starts, from now on: WebKitGTK tells its
    /// web context of them.</summary>
    /// <exception cref="InvalidOperationException">WebKitGTK would not be told.</exception>
    public static unsafe void RefuseDownloads(nint webView) =>
        Refuse(((delegate* unmanaged[Cdecl]<nint, nint>)Export(Gtk, "webkit_web_view_get_context"))(webView), &CancelGtk);

    /// <summary><see cref="RefuseDownloads"/> of WPE WebKit's, which tells its network session.</summary>
    /// <exception cref="InvalidOperationException">WPE WebKit would not be told.</exception>
    public static unsafe void RefuseWpeDownloads(nint webView) =>
        Refuse(((delegate* unmanaged[Cdecl]<nint, nint>)Export(Wpe, "webkit_web_view_get_network_session"))(webView), &CancelWpe);

    private static unsafe void Refuse(nint teller, delegate* unmanaged[Cdecl]<nint, nint, nint, void> cancel)
    {
        if (teller == 0 || GSignalConnectData(teller, "download-started", cancel, 0, 0, 0) == 0)
        {
            throw new InvalidOperationException("WebKit tells of no download");
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void CancelGtk(nint teller, nint download, nint data) => Cancel(Gtk, download);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void CancelWpe(nint teller, nint download, nint data) => Cancel(Wpe, download);

    private static unsafe void Cancel(string[] library, nint download)
    {
        try
        {
            ((delegate* unmanaged[Cdecl]<nint, void>)Export(library, "webkit_download_cancel"))(download);
        }
        catch (Exception error)
        {
            Log("could not cancel a download its page started", error);
        }
    }

    /// <summary>A function of the first of some libraries there is, loaded already by the web view.</summary>
    /// <exception cref="InvalidOperationException">None is there, or it has no such function.</exception>
    private static nint Export(string[] libraries, string name)
    {
        foreach (string library in libraries)
        {
            if (NativeLibrary.TryLoad(library, out nint loaded))
            {
                return NativeLibrary.TryGetExport(loaded, name, out nint found) ? found : throw new InvalidOperationException($"{library} has no {name}");
            }
        }
        throw new InvalidOperationException($"{libraries[0]} is not there");
    }

    private static void Log(string what, Exception error) => IdeErrors.Write($"The HTML preview {what}: {error}");

    [LibraryImport("libc", EntryPoint = "setenv", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int SetEnv(string name, string value, int overwrite);

    [LibraryImport("libgobject-2.0.so.0", EntryPoint = "g_object_ref")]
    private static partial nint GObjectRef(nint instance);

    [LibraryImport("libgobject-2.0.so.0", EntryPoint = "g_object_unref")]
    private static partial void GObjectUnref(nint instance);

    [LibraryImport("libglib-2.0.so.0", EntryPoint = "g_timeout_add")]
    private static unsafe partial uint GTimeoutAdd(uint interval, delegate* unmanaged[Cdecl]<nint, int> function, nint data);

    [LibraryImport("libgobject-2.0.so.0", EntryPoint = "g_signal_connect_data", StringMarshalling = StringMarshalling.Utf8)]
    private static unsafe partial nuint GSignalConnectData(nint instance, string signal, delegate* unmanaged[Cdecl]<nint, nint, nint, void> handler, nint data, nint destroyed, int flags);
}
