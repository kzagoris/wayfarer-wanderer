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

    /// <summary>The most SVGs still being read past their time before another is refused.</summary>
    private const int MostLate = 2;

    private static int late;

    private readonly SKSvg svg;
    private readonly SKPicture picture;

    static SvgPicture()
    {
        // The guard leaves nothing for these to read; were anything left, they refuse it.
        SvgDocument.ResolveExternalXmlEntites = ExternalType.None;
        SvgDocument.ResolveExternalImages = ExternalType.None;
        SvgDocument.ResolveExternalElements = ExternalType.None;
    }

    private SvgPicture(SKSvg svg, SKPicture picture, string? leftOut)
    {
        this.svg = svg;
        this.picture = picture;
        LeftOut = leftOut;
        Size = new Size(picture.CullRect.Width, picture.CullRect.Height);
    }

    /// <summary>How long an SVG may take to read and draw once.</summary>
    internal static TimeSpan Limit { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>Its size in units: the SVG's own width and height, else its view box's.</summary>
    public Size Size { get; }

    /// <summary>What the picture leaves out of what its text names, and why; null where it leaves out nothing.</summary>
    public string? LeftOut { get; }

    /// <summary>An SVG's text drawn off the window's thread, the pictures it names read from <paramref name="root"/>, the open
    /// folder, or why it cannot be: XML that does not read, another root than <c>&lt;svg&gt;</c>, more than is drawn, or
    /// nothing of a size to draw. One that takes longer than <see cref="Limit"/> is given up, its thread ending by itself.</summary>
    public static async Task<(SvgPicture? Picture, string? Why)> ReadAsync(string text, string? file, string? root)
    {
        if (text.Length > SvgGuard.MostText)
        {
            return (null, "The SVG is too large to draw");
        }
        if (Volatile.Read(ref late) >= MostLate)
        {
            return (null, "The SVG is not drawn while others are still being given up");
        }
        Task<(SvgPicture?, string?)> reading = BackgroundWork.Unheld(() => DeepText.Read(text.Length, () => Read(text, file, root)));
        try
        {
            return await BackgroundWork.Run(() => reading.WaitAsync(Limit));
        }
        catch (TimeoutException)
        {
            Interlocked.Increment(ref late);
            UnawaitedWork.Dismiss(reading.ContinueWith(_ => Interlocked.Decrement(ref late), TaskScheduler.Default));
            return (null, "The SVG takes too long to draw");
        }
    }

    private static (SvgPicture? Picture, string? Why) Read(string text, string? file, string? root)
    {
        SvgGuard guard = new(file, root);
        (XDocument? document, string? why) = guard.Read(text);
        if (document is null)
        {
            return (null, why);
        }
        SKSvg svg = new();
        try
        {
            using MemoryStream bytes = new(SvgGuard.Written(document));
            svg.Load(bytes, new SvgParameters(null, null, null, SvgDocumentLoadOptions.ForUntrustedContent()), null);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            // Svg.Skia throws as its readers do, whatever a text makes them trip on.
            return (null, $"The SVG could not be drawn: {error.Message}");
        }
        if (svg.Picture is not { } drawn || drawn.CullRect is not { Width: > 0, Height: > 0 } size)
        {
            return (null, "The SVG has nothing of a size to draw");
        }
        if (size.Width > Largest || size.Height > Largest)
        {
            return (null, FormattableString.Invariant($"The SVG is too large to draw: {size.Width:0} × {size.Height:0}, where {Largest:0} is the most a side measures"));
        }
        return TooSlow(drawn) ? (null, "The SVG takes too long to draw") : (new SvgPicture(svg, drawn, guard.LeftOut), null);
    }

    /// <summary>Whether a frame's worth of the picture takes longer than a window can give it, drawn once here to see.</summary>
    private static bool TooSlow(SKPicture picture)
    {
        const float side = 1024;
        SKRect size = picture.CullRect;
        float scale = Math.Min(1, side / Math.Max(size.Width, size.Height));
        using SKSurface? surface = SKSurface.Create(new SKImageInfo(Math.Max(1, (int)(size.Width * scale)), Math.Max(1, (int)(size.Height * scale))));
        if (surface is null)
        {
            return false;
        }
        // The first drawing decodes its pictures and reads its typefaces, which those after it do not.
        for (int turn = 0; turn < 2; turn++)
        {
            long started = Stopwatch.GetTimestamp();
            surface.Canvas.Save();
            surface.Canvas.Scale(scale);
            surface.Canvas.Translate(-size.Left, -size.Top);
            surface.Canvas.DrawPicture(picture);
            surface.Canvas.Restore();
            surface.Flush();
            if (Stopwatch.GetElapsedTime(started) < FrameLimit)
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
