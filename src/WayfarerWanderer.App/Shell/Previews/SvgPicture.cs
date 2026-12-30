// From Passenger 7894717d5 src/Passenger.App/Editors/SvgPicture.cs, MIT (notices/Passenger/LICENSE): the document bounded
// and made to name nothing outside itself before Svg.Skia reads it (SvgGuard.cs), where upstream has Svg.Skia read the files
// of its folder; drawn once apart, and given up past a time; no icon's look (a theme's icons are SvgDrawing's). English
// literals.
using System.Diagnostics;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using Passenger.Core;
using SkiaSharp;
using Svg;
using Svg.Model;
using Svg.Skia;
using Svg.Skia.TypefaceProviders;

namespace WayfarerWanderer.App.Shell.Previews;

/// <summary>An SVG document drawn by Svg.Skia as a picture of its own size, which a frame draws again at whatever size it is
/// given, so it stays sharp at every zoom. Read off the window's thread; what it draws is never let go while a frame may
/// still draw it, the collector freeing it once nothing holds it. The pictures it names are read from the open folder
/// alone, never from elsewhere on the disk or over the network, which it says it left out (<see cref="SvgGuard"/>).</summary>
public sealed class SvgPicture : IImage
{
    /// <summary>The most units a side of a drawing may measure, beyond which it is no picture to show.</summary>
    internal const float Largest = 1 << 16;

    /// <summary>How long one frame's drawing may take, which every frame would take of the window again.</summary>
    private static readonly TimeSpan FrameLimit = TimeSpan.FromSeconds(1);

    /// <summary>The SVGs read at once, one given up among them until its thread ends: Svg.Skia is never told to stop.</summary>
    private static readonly SemaphoreSlim Places = new(2);

    private readonly SKSvg svg;
    private readonly SKPicture picture;

    static SvgPicture()
    {
        // The guard leaves nothing for these to read; were anything left, they refuse it.
        SvgDocument.ResolveExternalXmlEntites = ExternalType.None;
        SvgDocument.ResolveExternalImages = ExternalType.None;
        SvgDocument.ResolveExternalElements = ExternalType.None;
    }

    private SvgPicture(SKSvg svg, SKPicture picture, string? leftOut, double mostZoom)
    {
        this.svg = svg;
        this.picture = picture;
        LeftOut = leftOut;
        MostZoom = mostZoom;
        Size = new Size(picture.CullRect.Width, picture.CullRect.Height);
    }

    /// <summary>How long an SVG may take to read and draw once.</summary>
    internal static TimeSpan Limit { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>Its size in units: the SVG's own width and height, else its view box's.</summary>
    public Size Size { get; }

    /// <summary>The most it is enlarged: past it a filter of its would hold the window for each frame.</summary>
    public double MostZoom { get; }

    /// <summary>What the picture leaves out of what its text names, and why; null where it leaves out nothing.</summary>
    public string? LeftOut { get; }

    /// <summary>An SVG's text drawn off the window's thread, the pictures it names read from <paramref name="root"/>, the open
    /// folder, or why it cannot be: XML that does not read, another root than <c>&lt;svg&gt;</c>, more than is drawn, or
    /// nothing of a size to draw. One that takes longer than <see cref="Limit"/> is given up, its thread ending by itself. Its
    /// families are asked of <paramref name="faces"/> before the platform.</summary>
    public static async Task<(SvgPicture? Picture, string? Why)> ReadAsync(string text, string? file, string? root, CancellationToken cancel = default,
        ITypefaceProvider? faces = null)
    {
        if (text.Length > SvgGuard.MostText)
        {
            return (null, "The SVG is too large to draw");
        }
        // Held as work the window waits for, which the reading of one given up is not.
        return await BackgroundWork.Run(async () =>
        {
            if (!await Places.WaitAsync(Limit, cancel))
            {
                return ((SvgPicture?)null, (string?)"The SVG is not drawn while others are still being given up");
            }
            CancellationTokenSource ended = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            Task<(SvgPicture?, string?)> reading = BackgroundWork.Unheld(() => DeepText.Read(text.Length, () => Read(text, file, root, faces, ended.Token)));
            UnawaitedWork.Dismiss(reading.ContinueWith(done =>
            {
                // Seen, whatever it threw once nobody waits for it.
                _ = done.Exception;
                Places.Release();
                ended.Dispose();
            }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default));
            try
            {
                return await reading.WaitAsync(Limit, cancel);
            }
            catch (TimeoutException)
            {
                Stop(ended);
                return (null, "The SVG takes too long to draw");
            }
        });

        static void Stop(CancellationTokenSource ended)
        {
            try
            {
                ended.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // It ended just now.
            }
        }
    }

    /// <summary>The renderer's settings with families asked of <paramref name="faces"/> before the platform.</summary>
    internal static SKSvgSettings SettingsWith(ITypefaceProvider? faces) => With(new SKSvgSettings(), faces);

    private static SKSvgSettings With(SKSvgSettings settings, ITypefaceProvider? faces)
    {
        if (faces is not null)
        {
            settings.TypefaceProviders?.Insert(0, faces);
        }
        return settings;
    }

    private static (SvgPicture? Picture, string? Why) Read(string text, string? file, string? root, ITypefaceProvider? faces, CancellationToken cancel)
    {
        SvgGuard guard = new(file, root, cancel);
        (XDocument? document, string? why) = guard.Read(text);
        if (document is null)
        {
            return (null, why);
        }
        SKSvg svg = new();
        With(svg.Settings, faces);
        bool drawn = false;
        try
        {
            (SvgPicture? picture, why) = Read(svg, document, guard, cancel);
            drawn = picture is not null;
            return (picture, why);
        }
        finally
        {
            if (!drawn)
            {
                svg.Dispose();
            }
        }
    }

    private static (SvgPicture? Picture, string? Why) Read(SKSvg svg, XDocument document, SvgGuard guard, CancellationToken cancel)
    {
        try
        {
            using MemoryStream bytes = new(SvgGuard.Written(document));
            cancel.ThrowIfCancellationRequested();
            svg.Load(bytes, new SvgParameters(null, null, null, SvgDocumentLoadOptions.ForUntrustedContent()), null);
        }
        catch (Exception error) when (error is not (OutOfMemoryException or OperationCanceledException))
        {
            // Svg.Skia throws as its readers do, whatever a text makes them trip on.
            return (null, $"The SVG could not be drawn: {error.Message}");
        }
        cancel.ThrowIfCancellationRequested();
        if (svg.Picture is not { } drawn || drawn.CullRect is not { Width: > 0, Height: > 0 } size)
        {
            return (null, "The SVG has nothing of a size to draw");
        }
        if (size.Width > Largest || size.Height > Largest)
        {
            return (null, FormattableString.Invariant($"The SVG is too large to draw: {size.Width:0} × {size.Height:0}, where {Largest:0} is the most a side measures"));
        }
        return MostZoomOf(drawn, guard.HasFilter, cancel) is { } most ? (new SvgPicture(svg, drawn, guard.LeftOut, most), null) : (null, "The SVG takes too long to draw");
    }

    /// <summary>The most the picture is enlarged with a frame still drawn in the time a window can give it, drawn here to see:
    /// small first, where the slowest is found out soonest, then as large as a window; and, where it has a filter, whose
    /// cost grows with its size on the screen, by parts at a few zooms up to the most. Null for one slow at any size.</summary>
    private static double? MostZoomOf(SKPicture picture, bool filtered, CancellationToken cancel)
    {
        const float side = 1024;
        const float part = side / 2;
        SKRect size = picture.CullRect;
        float whole = Math.Max(size.Width, size.Height);
        foreach (float small in (float[])[side / 8, side])
        {
            float scale = Math.Min(1, small / whole);
            if (TooSlow(picture, scale, size.Left, size.Top, size.Width * scale, size.Height * scale, FrameLimit, cancel))
            {
                return null;
            }
        }
        double? most = filtered ? null : ZoomBar.Most;
        foreach (double zoom in filtered ? (double[])[1, 4, ZoomBar.Most] : [])
        {
            float scale = (float)zoom;
            (float width, float height) = (Math.Min(part, size.Width * scale), Math.Min(part, size.Height * scale));
            for (int i = 0; i < 9; i++)
            {
                // The middle first, where a drawing's shapes most often are; a part's share of a window's time.
                (int across, int down) = ((i + 4) % 9 % 3, (i + 4) % 9 / 3);
                (float left, float top) = (size.Left + (size.Width - width / scale) * across / 2, size.Top + (size.Height - height / scale) * down / 2);
                if (TooSlow(picture, scale, left, top, width, height, FrameLimit / 4, cancel))
                {
                    return most;
                }
            }
            most = zoom;
        }
        return most;
    }

    /// <summary>Whether a part of the picture takes longer than <paramref name="limit"/> to draw, or there is no room to
    /// try.</summary>
    private static bool TooSlow(SKPicture picture, float scale, float left, float top, float width, float height, TimeSpan limit, CancellationToken cancel)
    {
        using SKSurface? surface = SKSurface.Create(new SKImageInfo(Math.Max(1, (int)width), Math.Max(1, (int)height)));
        if (surface is null)
        {
            return true;
        }
        // The first drawing decodes its pictures and reads its typefaces, which those after it do not.
        for (int turn = 0; turn < 2; turn++)
        {
            cancel.ThrowIfCancellationRequested();
            long started = Stopwatch.GetTimestamp();
            surface.Canvas.Save();
            surface.Canvas.Scale(scale);
            surface.Canvas.Translate(-left, -top);
            surface.Canvas.DrawPicture(picture);
            surface.Canvas.Restore();
            surface.Flush();
            if (Stopwatch.GetElapsedTime(started) < limit)
            {
                return false;
            }
        }
        return true;
    }

    /// <inheritdoc/>
    public void Draw(DrawingContext context, Rect sourceRect, Rect destRect) => context.Custom(new Drawing(this, sourceRect, destRect));

    /// <summary>The picture drawn into a frame's place, the part of it asked for scaled to fill it.</summary>
    private sealed class Drawing(SvgPicture owner, Rect source, Rect dest) : ICustomDrawOperation
    {
        public Rect Bounds => dest;

        public bool HitTest(Point p) => dest.Contains(p);

        public bool Equals(ICustomDrawOperation? other) =>
            other is Drawing drawn && drawn.Owner == owner && drawn.Source == source && drawn.Dest == dest;

        private SvgPicture Owner => owner;

        private Rect Source => source;

        private Rect Dest => dest;

        public void Render(ImmediateDrawingContext context)
        {
            if (context.TryGetFeature<ISkiaSharpApiLeaseFeature>() is not { } feature || source.Width <= 0 || source.Height <= 0)
            {
                return;
            }
            using ISkiaSharpApiLease lease = feature.Lease();
            SKCanvas canvas = lease.SkCanvas;
            SKRect cull = owner.picture.CullRect;
            canvas.Save();
            canvas.ClipRect(new SKRect((float)dest.Left, (float)dest.Top, (float)dest.Right, (float)dest.Bottom));
            canvas.Translate((float)dest.X, (float)dest.Y);
            canvas.Scale((float)(dest.Width / source.Width), (float)(dest.Height / source.Height));
            canvas.Translate((float)-source.X - cull.Left, (float)-source.Y - cull.Top);
            canvas.DrawPicture(owner.picture);
            canvas.Restore();
            GC.KeepAlive(owner.svg);
        }

        public void Dispose()
        {
        }
    }
}
