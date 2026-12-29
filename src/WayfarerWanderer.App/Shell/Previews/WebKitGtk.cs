using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Avalonia.Threading;
using Passenger.Core;

namespace WayfarerWanderer.App.Shell.Previews;

/// <summary>What Avalonia's web view leaves for WebKitGTK to be told on Linux: it sizes GTK's window in the screen's pixels,
/// which GTK takes for its own units, each as many pixels as GDK_SCALE (2 on a sharp screen) says, so a page stood twice as
/// large as its place and was cut; and the frames WebKitGTK hands an X11 window through the graphics card come with red and
/// blue changed for each other.</summary>
[SupportedOSPlatform("linux")]
internal static partial class WebKitGtk
{
    /// <summary>How long the application's end waits for GTK's thread to let its pages go.</summary>
    private static readonly TimeSpan Leaving = TimeSpan.FromSeconds(3);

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
        DispatcherFrame frame = (DispatcherFrame)handle.Target!;
        handle.Free();
        // Behind all it was told of the pages before: a message left when the window's thread ends throws where nothing
        // catches it.
        Dispatcher.UIThread.Post(() => frame.Continue = false, DispatcherPriority.SystemIdle);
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
    private static int ZoomNow(nint asked)
    {
        GCHandle handle = GCHandle.FromIntPtr(asked);
        (nint webView, double scale) = ((nint, double))handle.Target!;
        handle.Free();
        SetZoomLevel(webView, scale);
        GObjectUnref(webView);
        // Once.
        return 0;
    }

    [LibraryImport("libc", EntryPoint = "setenv", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int SetEnv(string name, string value, int overwrite);

    [LibraryImport("libgobject-2.0.so.0", EntryPoint = "g_object_ref")]
    private static partial nint GObjectRef(nint instance);

    [LibraryImport("libgobject-2.0.so.0", EntryPoint = "g_object_unref")]
    private static partial void GObjectUnref(nint instance);

    [LibraryImport("libglib-2.0.so.0", EntryPoint = "g_timeout_add")]
    private static unsafe partial uint GTimeoutAdd(uint interval, delegate* unmanaged[Cdecl]<nint, int> function, nint data);

    [LibraryImport("libwebkit2gtk-4.1.so.0", EntryPoint = "webkit_web_view_set_zoom_level")]
    private static partial void SetZoomLevel(nint webView, double level);
}
