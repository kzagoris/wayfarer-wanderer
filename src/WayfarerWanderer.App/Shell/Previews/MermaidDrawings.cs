// From Passenger 601183cde src/Passenger.App/Editors/MermaidDrawings.cs, MIT (notices/Passenger/LICENSE): English
// literals in place of Words; a layout given up past a time, its SVG read through SvgGuard; without a language.
using Meziantou.Framework.Diagrams;
using Meziantou.Framework.Mermaid;
using Meziantou.Framework.VectorGraphics;
using Passenger.Core;
using WayfarerWanderer.App.Shell.Database;

namespace WayfarerWanderer.App.Shell.Previews;

/// <summary>A Mermaid block drawn: its picture with its words in the order drawn, for a screen reader, and the size of its
/// smallest, or why its code is shown instead.</summary>
internal sealed record MermaidRender(SvgPicture? Picture, string Said, double SmallestWords, string? Problem)
{
    /// <summary>A block that is not drawn, and why.</summary>
    public static MermaidRender Undrawn(string why) => new(null, string.Empty, 0, why);
}

/// <summary>Mermaid's text drawn as a picture in a look (<see cref="MermaidTheme"/>), off the window's thread. A text is
/// a repository's: nothing it names is fetched, opened or run, its length, what it asks to measure
/// (<see cref="MermaidMeasurer"/>) and its time are bounded, and one that asks more says so.</summary>
internal static class MermaidDrawings
{
    /// <summary>The most characters of a diagram's words a screen reader is told.</summary>
    private const int MostSaid = 1000;

    /// <summary>The most characters of the reader's words on a text that does not read, which may quote it whole.</summary>
    private const int LongestWhy = 200;

    /// <summary>The most characters a diagram's text has, Mermaid's own limit.</summary>
    internal const int MostText = 50_000;

    /// <summary>How many layouts given up may still run, past which no more begin until one ends.</summary>
    private const int MostGivenUp = 2;

    public const string TooLarge = "This diagram is too large to draw here";

    /// <summary>One diagram is drawn at a time, however many a page has.</summary>
    private static readonly SemaphoreSlim Turn = new(1);

    private static int givenUp;

    /// <summary>How long a diagram may take to lay out.</summary>
    internal static TimeSpan Limit { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>Whether a fenced code block's info string names Mermaid.</summary>
    public static bool IsMermaid(string info) => info.Equals("mermaid", StringComparison.OrdinalIgnoreCase);

    /// <summary>A block's height before it is drawn, from its lines.</summary>
    public static double Estimate(string source) => Math.Clamp(120 + (12 * source.AsSpan().Count('\n')), 160, 360);

    /// <summary>A diagram's text drawn: laid out here, then read as any SVG of the repository's is (<see cref="SvgPicture"/>),
    /// which bounds what it holds and lets it name nothing outside itself. One that takes too long is given up, its layout
    /// ending at the next word it measures.</summary>
    public static Task<MermaidRender> RenderAsync(string source, MermaidTheme theme, CancellationToken cancel = default) => BackgroundWork.Run(async () =>
    {
        if (source.Length > MostText)
        {
            return MermaidRender.Undrawn(TooLarge);
        }
        await Turn.WaitAsync(cancel);
        try
        {
            (string? svg, string said, double smallest, string? why) = await LaidOutAsync(source, theme, cancel);
            if (svg is null)
            {
                return MermaidRender.Undrawn(why!);
            }
            (SvgPicture? picture, why) = await SvgPicture.ReadAsync(svg, file: null, root: null, cancel, theme.Faces);
            return picture is not null ? new MermaidRender(picture, said, smallest, null) : MermaidRender.Undrawn($"This diagram isn't drawn: {why}");
        }
        finally
        {
            Turn.Release();
        }
    }, cancel);

    private static async Task<(string? Svg, string Said, double SmallestWords, string? Why)> LaidOutAsync(string source, MermaidTheme theme, CancellationToken cancel)
    {
        if (Volatile.Read(ref givenUp) >= MostGivenUp)
        {
            return Not("This diagram isn't drawn while others are still being given up");
        }
        CancellationTokenSource ended = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        // Not held as work the window waits for: nothing but its own measuring stops the library.
        Task<(string?, string, double, string?)> laying = BackgroundWork.Unheld(() => DeepText.Read(source.Length, () => LaidOut(source, theme, ended.Token)));
        try
        {
            return await laying.WaitAsync(Limit, cancel);
        }
        catch (TimeoutException)
        {
            return Not("This diagram takes too long to draw");
        }
        finally
        {
            if (laying.IsCompleted)
            {
                ended.Dispose();
            }
            else
            {
                Interlocked.Increment(ref givenUp);
                // Before what disposes of it: the layout may end at any moment.
                await ended.CancelAsync();
                UnawaitedWork.Dismiss(laying.ContinueWith(done =>
                {
                    // Seen, whatever it threw once nobody waits for it.
                    _ = done.Exception;
                    Interlocked.Decrement(ref givenUp);
                    ended.Dispose();
                }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default));
            }
        }
    }

    private static (string? Svg, string Said, double SmallestWords, string? Why) Not(string why) => (null, string.Empty, 0, why);

    private static (string? Svg, string Said, double SmallestWords, string? Why) LaidOut(string source, MermaidTheme theme, CancellationToken cancel)
    {
        try
        {
            if (!MermaidDocument.TryParse(source, new MermaidParseOptions { DefaultTheme = theme.Value, MaxTextSize = MostText }, out MermaidDocument? document, out MermaidParseError error))
            {
                return Not($"This diagram doesn't read. Line {error.Line}, column {error.Column}: {TextCuts.To(error.Message, LongestWhy)}");
            }
            InPagesLook(document.Content, theme);
            cancel.ThrowIfCancellationRequested();
            Scene scene = document.Content.CreateScene(new MermaidMeasurer(theme, cancel));
            if (!(scene.Width <= SvgPicture.Largest && scene.Height <= SvgPicture.Largest))
            {
                return Not(TooLarge);
            }
            double smallest = MermaidTheme.WordsSize;
            int elements = 0;
            foreach (SceneElement element in MermaidContrast.Elements(scene.Root))
            {
                if (++elements > SvgGuard.MostElements)
                {
                    return Not(TooLarge);
                }
                // Where a click on it would lead is no part of a picture, and nothing here opens it.
                element.Hyperlink = null;
                smallest = element is SceneText { Font.Size: > 0 and var size } ? Math.Min(smallest, size) : smallest;
            }
            MermaidContrast.Hold(scene, theme.Ground, cancel);
            return (SvgSceneRenderer.Render(scene), SaidOf(scene), smallest, null);
        }
        catch (RefusedException refused)
        {
            return Not(refused.Message);
        }
        catch (Exception failure) when (failure is not (OperationCanceledException or OutOfMemoryException))
        {
            // Whatever a repository's text makes the library throw is why this block shows its code.
            return Not($"This diagram isn't drawn: {TextCuts.To(failure.Message, LongestWhy)}");
        }
    }

    /// <summary>A diagram's words in the window's font, whichever one its text asks for, as every other block's are, and a
    /// chart's parts in the theme's colours for lines and slices where its text chose neither a theme nor their own.</summary>
    private static void InPagesLook(ISceneSource content, MermaidTheme theme)
    {
        if (content is Diagram diagram)
        {
            diagram.Theme = diagram.Theme with { FontFamily = null };
        }
        else if (content is MermaidChart chart)
        {
            chart.Theme = chart.Theme with { FontFamily = null };
            if (chart.Theme.Palette.SequenceEqual(theme.Value.Palette))
            {
                Colour(chart, theme.Value);
            }
        }
    }

    private static void Colour(MermaidChart chart, DiagramTheme theme)
    {
        switch (chart)
        {
            case PieChart pie:
                for (int slice = 0; slice < pie.Slices.Count; slice++)
                {
                    pie.SliceColors.TryAdd(slice, theme.GetPaletteColor(slice));
                }
                break;
            case XyChart { PlotColors: { Count: 0 } plots }:
                foreach (SceneColor colour in theme.Palette)
                {
                    plots.Add(colour);
                }
                break;
            case SankeyChart sankey:
                foreach (string node in sankey.Links.SelectMany(link => (string[])[link.Source, link.Target]))
                {
                    sankey.NodeColors.TryAdd(node, theme.GetPaletteColor(sankey.NodeColors.Count));
                }
                break;
            case RadarChart radar:
                radar.GraticuleColor ??= theme.SecondaryBorderColor;
                break;
        }
    }

    /// <summary>A diagram's words in the order drawn, each once, as far as a reader is told them.</summary>
    private static string SaidOf(Scene scene)
    {
        List<string> said = [];
        HashSet<string> heard = new(StringComparer.Ordinal);
        int length = 0;
        foreach (SceneText text in MermaidContrast.Elements(scene.Root).OfType<SceneText>())
        {
            string words = text.Text.Trim();
            if (words.Length > 0 && heard.Add(words))
            {
                said.Add(words);
                length += words.Length + 2;
            }
            if (length > MostSaid)
            {
                break;
            }
        }
        return TextCuts.To(string.Join(", ", said), MostSaid);
    }
}
