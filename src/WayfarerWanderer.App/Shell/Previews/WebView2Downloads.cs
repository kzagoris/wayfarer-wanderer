using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using System.Runtime.Versioning;
using Passenger.Core;

namespace WayfarerWanderer.App.Shell.Previews;

/// <summary>Keeps a WebView2's page from saving a file: WebView2 writes what a page downloads to the person's Downloads
/// folder unless told not to, and Avalonia's web view tells it nothing. Slots and ids as WebView2.h numbers them.</summary>
[SupportedOSPlatform("windows")]
internal static class WebView2Downloads
{
    /// <summary>ICoreWebView2_4, the first with a download's event, and the event's slot in it.</summary>
    private static readonly Guid WithDownloads = new("20d02d59-6df2-42dc-bd06-f98a694b1302");

    private const int AddDownloadStarting = 75;

    private static readonly StrategyBasedComWrappers Wrappers = new();

    /// <summary>Has every download of the view cancelled from now on.</summary>
    /// <param name="view">Its ICoreWebView2.</param>
    /// <exception cref="COMException">WebView2 would not be told.</exception>
    public static unsafe void Refuse(nint view)
    {
        Marshal.ThrowExceptionForHR(Marshal.QueryInterface(view, in WithDownloads, out nint events));
        try
        {
            nint made = Wrappers.GetOrCreateComInterfaceForObject(new Refusing(), CreateComInterfaceFlags.None);
            nint handler = 0;
            try
            {
                Marshal.ThrowExceptionForHR(Marshal.QueryInterface(made, typeof(IDownloadStarting).GUID, out handler));
                long token;
                Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<nint, nint, long*, int>)ComCalls.Slot(events, AddDownloadStarting))(events, handler, &token));
            }
            finally
            {
                // WebView2 holds its own.
                ComCalls.Release(handler);
                ComCalls.Release(made);
            }
        }
        finally
        {
            ComCalls.Release(events);
        }
    }

    /// <summary>Cancels a download as it starts, by ICoreWebView2DownloadStartingEventArgs.</summary>
    internal static unsafe int Cancel(nint started)
    {
        const int putCancel = 5;
        const int putHandled = 9;
        int done = ((delegate* unmanaged[Stdcall]<nint, int, int>)ComCalls.Slot(started, putCancel))(started, 1);
        // Nor is its list of downloads shown.
        ((delegate* unmanaged[Stdcall]<nint, int, int>)ComCalls.Slot(started, putHandled))(started, 1);
        return done;
    }
}

/// <summary>ICoreWebView2DownloadStartingEventHandler.</summary>
[GeneratedComInterface(Options = ComInterfaceOptions.ManagedObjectWrapper)]
[Guid("efedc989-c396-41ca-83f7-07f845a55724")]
internal partial interface IDownloadStarting
{
    [PreserveSig]
    int Invoke(nint view, nint started);
}

[GeneratedComClass]
[SupportedOSPlatform("windows")]
internal sealed partial class Refusing : IDownloadStarting
{
    public int Invoke(nint view, nint started)
    {
        int done = WebView2Downloads.Cancel(started);
        if (done < 0)
        {
            IdeErrors.Write($"The HTML preview could not cancel a download its page started: 0x{done:X8}");
        }
        return done;
    }
}
