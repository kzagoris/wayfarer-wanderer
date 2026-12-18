// From Passenger ebfb2ddc0514 src/Passenger.App/Profiling/Labels.cs, MIT (notices/Passenger/LICENSE): a chart's
// words laid out once and drawn as one glyph run; LabelCache keeps a bounded number of them.
using System.Globalization;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Utilities;

namespace WayfarerWanderer.App.Shell.Profiling;

/// <summary>A chart's words laid out once, to be drawn as they are frame after frame: on one line, trimmed to their
/// room with an ellipsis.</summary>
internal static class Labels
{
    /// <summary>Words on one line, trimmed to the room given (none: as long as they are).</summary>
    public static TextLayout Of(string words, Typeface face, double size, IBrush brush, double? room) =>
        new(words, face, size, brush, textTrimming: room is null ? null : TextTrimming.CharacterEllipsis, maxWidth: room ?? double.PositiveInfinity, maxLines: 1,
            textStyleOverrides: [new ValueSpan<TextRunProperties>(0, words.Length, new GenericTextRunProperties(face, size, foregroundBrush: brush, cultureInfo: CultureInfo.CurrentCulture))]);

    /// <summary>A one-line layout's glyphs as one run, placed from the layout's origin. Null where its runs differ in
    /// font, size or direction, for the layout to draw itself.</summary>
    public static GlyphRun? Run(TextLayout layout)
    {
        if (layout.TextLines is not [TextLine line])
        {
            return null;
        }
        ShapedTextRun? first = null;
        int glyphs = 0;
        int characters = 0;
        foreach (TextRun run in line.TextRuns)
        {
            if (run is not DrawableTextRun)
            {
                continue;
            }
            if (run is not ShapedTextRun { GlyphRun.IsLeftToRight: true, Properties.BaselineAlignment: BaselineAlignment.Baseline } shaped
                || (first is not null && (shaped.GlyphRun.GlyphTypeface != first.GlyphRun.GlyphTypeface
                    || shaped.GlyphRun.FontRenderingEmSize != first.GlyphRun.FontRenderingEmSize || shaped.Baseline != first.Baseline)))
            {
                return null;
            }
            first ??= shaped;
            glyphs += shaped.GlyphRun.GlyphInfos.Count;
            characters += shaped.Text.Length;
        }
        if (first is null)
        {
            return null;
        }
        GlyphInfo[] infos = new GlyphInfo[glyphs];
        char[] text = new char[characters];
        int glyph = 0;
        int character = 0;
        foreach (TextRun run in line.TextRuns)
        {
            if (run is not ShapedTextRun shaped)
            {
                continue;
            }
            IReadOnlyList<GlyphInfo> own = shaped.GlyphRun.GlyphInfos;
            int start = own.Count > 0 ? own[0].GlyphCluster : 0;
            for (int i = 0; i < own.Count; i++)
            {
                infos[glyph++] = new GlyphInfo(own[i].GlyphIndex, own[i].GlyphCluster - start + character, own[i].GlyphAdvance, own[i].GlyphOffset);
            }
            shaped.Text.Span.CopyTo(text.AsSpan(character));
            character += shaped.Text.Length;
        }
        return new GlyphRun(first.GlyphRun.GlyphTypeface, first.GlyphRun.FontRenderingEmSize, text, infos,
            new Point(line.Start, line.Baseline - first.Baseline + first.GlyphRun.BaselineOrigin.Y));
    }
}

/// <summary>A chart's words as they were last laid out, kept from frame to frame: at most <see cref="Most"/> of them, let
/// go of together past that, and when the font or the ink changes. Disposed, it holds nothing, and can be used again.</summary>
internal sealed class LabelCache : IDisposable
{
    public const int Most = 2048;

    private readonly Dictionary<(string Words, int Room), (GlyphRun? Run, TextLayout? Layout)> kept = [];
    private (Typeface Face, double Size, IBrush Ink)? made;

    public int Count => kept.Count;

    /// <summary>Draws words on one line at a place, ending in an ellipsis where they are longer than their room.</summary>
    public void Draw(DrawingContext context, string words, Typeface face, double size, IBrush ink, double room, Point at)
    {
        if (made != (face, size, ink))
        {
            Dispose();
            made = (face, size, ink);
        }
        (string, int) key = (words, (int)room);
        if (!kept.TryGetValue(key, out (GlyphRun? Run, TextLayout? Layout) label))
        {
            if (kept.Count >= Most)
            {
                Dispose();
                made = (face, size, ink);
            }
            TextLayout layout = Labels.Of(words, face, size, ink, (int)room);
            if (Labels.Run(layout) is { } run)
            {
                layout.Dispose();
                label = (run, null);
            }
            else
            {
                label = (null, layout);
            }
            kept[key] = label;
        }
        if (label.Run is { } glyphs)
        {
            using (context.PushTransform(Matrix.CreateTranslation(at.X, at.Y)))
            {
                context.DrawGlyphRun(ink, glyphs);
            }
        }
        else
        {
            label.Layout?.Draw(context, at);
        }
    }

    public void Dispose()
    {
        foreach ((GlyphRun? run, TextLayout? layout) in kept.Values)
        {
            run?.Dispose();
            layout?.Dispose();
        }
        kept.Clear();
        made = null;
    }
}
