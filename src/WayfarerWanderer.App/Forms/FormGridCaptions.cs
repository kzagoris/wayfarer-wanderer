using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Rendering;
using Passenger.Editor;

namespace WayfarerWanderer.App.Forms;

/// <summary>The chosen grid laid out as its captions draw it, in the captions' own coordinates: the grid's box, each row's
/// and column's stretch, which of them grow, and which are chosen (rows or columns, never both).</summary>
public sealed record FormGridBands(
    Rect Box,
    IReadOnlyList<(double Start, double End)> Rows,
    IReadOnlyList<(double Start, double End)> Columns,
    IReadOnlyList<bool> RowsGrow,
    IReadOnlyList<bool> ColumnsGrow);

/// <summary>A caption pressed: a row's (or column's) index, with the keys held, whether it was the menu's button, and the
/// press itself (a drag of the chosen rows or columns begins from it).</summary>
public sealed record FormCaptionPress(bool Rows, int Index, KeyModifiers Keys, bool Menu, PointerPressedEventArgs? Press = null);

/// <summary>The row and column captions of the chosen grid container, over the form designer's canvas, as
/// IntelliJ's GUI Designer shows them (<c>GridCaptionPanel</c>): a strip of column captions along the top of the grid's
/// real box and one of row captions down its left, each caption as long as its row or column, numbered from 0, marked ↔
/// (or ↕) where it can grow. The chosen captions are lit, and so are their rows or columns across the grid. Only the
/// strips take the pointer: a press on one is <see cref="Pressed"/>, the menu's key or button <see cref="MenuAsked"/>,
/// and Delete while they have the keys <see cref="DeleteAsked"/>. A press dragged along a strip moves the chosen rows or
/// columns to the gap between two captions nearest the pointer (<see cref="GapAt"/>, lit by <see cref="GapLine"/>), the
/// cursor the no-drop one where the move would be refused (<see cref="Refused"/>).</summary>
public sealed class FormGridCaptions : Control, ICustomHitTest
{
    /// <summary>How thick a strip is: as much as the room the canvas leaves round the frame.</summary>
    public const double Thick = 16;

    /// <summary>How short a caption may get: a row or column Swing gives no room still has this much to be clicked.</summary>
    public const double Least = 8;

    /// <summary>A row's caption at least this tall stacks its grow mark under its number.</summary>
    private const double Stacked = 28;

    private const double FontSize = 11;

    public FormGridCaptions()
    {
        // The keys come with a click on a caption (Delete, Undo); Tab passes over the strips.
        Focusable = true;
        IsTabStop = false;
        ClipToBounds = true;
        // Its colours are the theme's as it draws, so a change of theme draws it again.
        Tokens.Follow(this, InvalidateVisual);
        SetValue(Shell.MenuKeys.MakesMenuProperty, true);
        ContextRequested += (_, e) =>
        {
            if (Bands?.Invoke() is not null && MenuAsked is { } asked)
            {
                asked(this, EventArgs.Empty);
                e.Handled = true;
            }
        };
    }

    /// <summary>The chosen grid as it is laid out now, or null where no grid is chosen (or drawn): asked at every
    /// drawing and press, so the strips follow the frame's zoom and the text without being told.</summary>
    public Func<FormGridBands?>? Bands { get; set; }

    /// <summary>Whether the move dragged would be refused: the cursor is then the no-drop one.</summary>
    public bool Refused
    {
        get => refused;
        set
        {
            refused = value;
            Cursor = value ? new Cursor(StandardCursorType.No) : null;
        }
    }

    private bool refused;

    /// <summary>Whether the chosen captions are rows (else columns).</summary>
    public bool ChosenRows { get; private set; }

    /// <summary>The chosen captions' indices.</summary>
    public IReadOnlyList<int> Chosen { get; private set; } = [];

    /// <summary>A caption pressed (the left button, or the menu's to choose it first).</summary>
    public event EventHandler<FormCaptionPress>? Pressed;

    /// <summary>The menu asked for over the strips (the menu's button let go, or its key).</summary>
    public event EventHandler? MenuAsked;

    /// <summary>Delete pressed while the strips have the keys.</summary>
    public event EventHandler? DeleteAsked;

    /// <summary>Lights captions (rows or columns) as chosen.</summary>
    public void Show(bool rows, IReadOnlyList<int> chosen)
    {
        ArgumentNullException.ThrowIfNull(chosen);
        ChosenRows = rows;
        Chosen = chosen;
        InvalidateVisual();
    }

    /// <summary>The column strip's rectangle, or null where no grid is chosen.</summary>
    public Rect? ColumnStrip => Bands?.Invoke() is { } bands ? ColumnStripOf(bands) : null;

    /// <summary>The row strip's rectangle, or null where no grid is chosen.</summary>
    public Rect? RowStrip => Bands?.Invoke() is { } bands ? RowStripOf(bands) : null;

    /// <summary>A row's (or column's) caption, in the captions' coordinates, or null where there is none.</summary>
    public Rect? CaptionOf(bool rows, int index)
    {
        if (Bands?.Invoke() is not { } bands)
        {
            return null;
        }
        double[] edges = Edges(bands, rows);
        if (index < 0 || index >= edges.Length - 1)
        {
            return null;
        }
        Rect strip = rows ? RowStripOf(bands) : ColumnStripOf(bands);
        return rows
            ? new Rect(strip.X, edges[index], strip.Width, edges[index + 1] - edges[index])
            : new Rect(edges[index], strip.Y, edges[index + 1] - edges[index], strip.Height);
    }

    /// <summary>The caption under a point of the captions, or null off the strips.</summary>
    public (bool Rows, int Index)? CaptionAt(Point at)
    {
        if (Bands?.Invoke() is not { } bands)
        {
            return null;
        }
        foreach (bool rows in new[] { false, true })
        {
            Rect strip = rows ? RowStripOf(bands) : ColumnStripOf(bands);
            if (!strip.Contains(at))
            {
                continue;
            }
            double[] edges = Edges(bands, rows);
            double along = rows ? at.Y : at.X;
            int found = -1;
            for (int i = 0; i < edges.Length - 1; i++)
            {
                // The last caption starting at or before the point (on the line between two, the later; at the strip's
                // end, the last); a row out of sight has no caption to be in.
                if (edges[i + 1] <= edges[i])
                {
                    continue;
                }
                if (along < edges[i])
                {
                    break;
                }
                found = i;
                if (along < edges[i + 1])
                {
                    break;
                }
            }
            if (found >= 0)
            {
                return (rows, found);
            }
        }
        return null;
    }

    /// <summary>The gap between two rows (or columns) nearest a point along the strip, as a caption drag drops at it: 0
    /// before the first, the count after the last; null where no grid is chosen. Only the point's place along the strip
    /// counts, so it may be off the strip. Of the lines of rows out of sight before the first one shown, the one before that
    /// row is taken.</summary>
    public int? GapAt(bool rows, Point at)
    {
        if (Bands?.Invoke() is not { } bands)
        {
            return null;
        }
        double[] edges = Edges(bands, rows);
        if (edges.Length < 2)
        {
            return null;
        }
        double along = rows ? at.Y : at.X;
        int nearest = 0;
        for (int i = 1; i < edges.Length; i++)
        {
            if (Math.Abs(along - edges[i]) < Math.Abs(along - edges[nearest]))
            {
                nearest = i;
            }
        }
        // Rows scrolled out of sight before the first shown have no length, so their lines are all at the strip's start:
        // that line is the one before the first row shown, as the bar is drawn there.
        int first = Enumerable.Range(0, edges.Length - 1).FirstOrDefault(i => edges[i + 1] > edges[i]);
        return nearest < first && edges[nearest] == edges[first] ? first : nearest;
    }

    /// <summary>The bar lit across the strip and the grid where rows (or columns) dragged would go in at a gap, in the
    /// captions' coordinates: <paramref name="thick"/> across, centred on the line between the two captions.</summary>
    public Rect? GapLine(bool rows, int gap, double thick)
    {
        if (Bands?.Invoke() is not { } bands)
        {
            return null;
        }
        double[] edges = Edges(bands, rows);
        if (gap < 0 || gap >= edges.Length)
        {
            return null;
        }
        Rect strip = rows ? RowStripOf(bands) : ColumnStripOf(bands);
        double at = edges[gap] - (thick / 2);
        return rows
            ? new Rect(strip.X, at, bands.Box.Right - strip.X, thick)
            : new Rect(at, strip.Y, thick, bands.Box.Bottom - strip.Y);
    }

    public bool HitTest(Point point) => CaptionAt(point) is not null;

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        PointerPointProperties pressed = e.GetCurrentPoint(this).Properties;
        if ((!pressed.IsLeftButtonPressed && !pressed.IsRightButtonPressed) || CaptionAt(e.GetPosition(this)) is not { } caption)
        {
            return;
        }
        Focus();
        Pressed?.Invoke(this, new FormCaptionPress(caption.Rows, caption.Index, e.KeyModifiers, pressed.IsRightButtonPressed, e));
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!e.Handled && e.Key == Key.Delete && e.KeyModifiers == KeyModifiers.None && Chosen.Count > 0)
        {
            DeleteAsked?.Invoke(this, EventArgs.Empty);
            e.Handled = true;
        }
    }

    public override void Render(DrawingContext context)
    {
        if (Bands?.Invoke() is not { } bands)
        {
            return;
        }
        IBrush? ground = Resource(TokenKeys.Button) as IBrush;
        IBrush? chosenGround = Resource(TokenKeys.RowSelected) as IBrush;
        IBrush? text = Resource(TokenKeys.TextMuted) as IBrush;
        IBrush? chosenText = Resource(TokenKeys.Text) as IBrush;
        IBrush? wash = Resource(TokenKeys.DropZone) as IBrush;
        Pen line = new(Resource(TokenKeys.Separator) as IBrush ?? Brushes.Gray, 1);
        Pen mark = new(Resource(TokenKeys.ChosenMark) as IBrush ?? Brushes.CornflowerBlue, 1);
        Typeface typeface = new(TextElement.GetFontFamily(this));

        // The chosen rows or columns lit across the grid, under the strips.
        double[] chosenEdges = Edges(bands, ChosenRows);
        foreach (int index in Chosen.Where(i => i >= 0 && i < chosenEdges.Length - 1))
        {
            Rect lit = ChosenRows
                ? new Rect(bands.Box.X, chosenEdges[index], bands.Box.Width, chosenEdges[index + 1] - chosenEdges[index])
                : new Rect(chosenEdges[index], bands.Box.Y, chosenEdges[index + 1] - chosenEdges[index], bands.Box.Height);
            context.FillRectangle(wash ?? Brushes.Transparent, lit);
            context.DrawRectangle(null, mark, lit.Deflate(0.5));
        }

        foreach (bool rows in new[] { false, true })
        {
            Rect strip = rows ? RowStripOf(bands) : ColumnStripOf(bands);
            context.FillRectangle(ground ?? Brushes.LightGray, strip);
            double[] edges = Edges(bands, rows);
            IReadOnlyList<bool> grows = rows ? bands.RowsGrow : bands.ColumnsGrow;
            for (int i = 0; i < edges.Length - 1; i++)
            {
                Rect caption = rows
                    ? new Rect(strip.X, edges[i], strip.Width, edges[i + 1] - edges[i])
                    : new Rect(edges[i], strip.Y, edges[i + 1] - edges[i], strip.Height);
                bool chosen = rows == ChosenRows && Chosen.Contains(i);
                if (chosen)
                {
                    context.FillRectangle(chosenGround ?? Brushes.SteelBlue, caption);
                }
                context.DrawRectangle(null, line, caption.Deflate(0.5));
                bool grow = i < grows.Count && grows[i];
                string number = i.ToString(CultureInfo.InvariantCulture);
                IBrush? brush = chosen ? chosenText : text;
                if (rows && grow && caption.Height >= Stacked)
                {
                    FormattedText numberText = Words(number, typeface, brush, FontSize);
                    FormattedText growText = Words("↕", typeface, brush, FontSize);
                    double top = caption.Center.Y - ((numberText.Height + growText.Height) / 2);
                    context.DrawText(numberText, new Point(caption.Center.X - (numberText.Width / 2), top));
                    context.DrawText(growText, new Point(caption.Center.X - (growText.Width / 2), top + numberText.Height));
                    continue;
                }
                string words = !grow ? number : rows ? number + "↕" : number + " ↔";
                FormattedText shown = Words(words, typeface, brush, rows && grow ? FontSize - 1 : FontSize);
                if (shown.Width > caption.Width - 2 || shown.Height > caption.Height)
                {
                    // Too small for its number: the caption stays, unlabelled.
                    continue;
                }
                context.DrawText(shown, new Point(caption.Center.X - (shown.Width / 2), caption.Center.Y - (shown.Height / 2)));
            }
        }
    }

    private static FormattedText Words(string words, Typeface typeface, IBrush? brush, double size) =>
        new(words, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, size, brush ?? Brushes.Gray);

    private static Rect ColumnStripOf(FormGridBands bands) =>
        new(bands.Box.X, Math.Max(0, bands.Box.Y - Thick), bands.Box.Width, Thick);

    private static Rect RowStripOf(FormGridBands bands) =>
        new(Math.Max(0, bands.Box.X - Thick), bands.Box.Y, Thick, bands.Box.Height);

    /// <summary>Where each caption starts and the last ends along a strip, inside the grid's box as it shows: the box's
    /// edges at either end and, between two rows (or columns), the middle of the gap between them, so the captions meet.
    /// A row (or column) lying wholly outside the box (cut off by a scroll pane's viewport) gets no length; one inside it
    /// that Swing gives little or no room (an empty row) gets <see cref="Least"/>, taken from the longer ones beside it,
    /// so every row that shows can be clicked.</summary>
    private static double[] Edges(FormGridBands bands, bool rows)
    {
        IReadOnlyList<(double Start, double End)> along = rows ? bands.Rows : bands.Columns;
        double low = rows ? bands.Box.Top : bands.Box.Left;
        double high = Math.Max(low, rows ? bands.Box.Bottom : bands.Box.Right);
        if (along.Count == 0)
        {
            return [low];
        }
        double[] edges = new double[along.Count + 1];
        edges[0] = low;
        for (int i = 1; i < along.Count; i++)
        {
            edges[i] = Math.Clamp((along[i - 1].End + along[i].Start) / 2, edges[i - 1], high);
        }
        edges[^1] = high;

        const double Slack = 0.5;
        bool[] shown = [.. along.Select(b => b.Start <= high + Slack && b.End >= low - Slack)];
        int first = Array.IndexOf(shown, true);
        if (first < 0)
        {
            return [.. edges.Select(_ => low)];
        }
        double[] lengths = [.. Enumerable.Range(0, along.Count).Select(i => shown[i] ? edges[i + 1] - edges[i] : 0)];
        // Room a row out of sight would have had (one cut off at the box's start) is the first shown row's.
        lengths[first] += (high - low) - lengths.Sum();
        int count = shown.Count(s => s);
        double room = high - low;
        if (Enumerable.Range(0, along.Count).Any(i => shown[i] && lengths[i] < Least))
        {
            double owed = Enumerable.Range(0, along.Count).Where(i => shown[i] && lengths[i] < Least).Sum(i => Least - lengths[i]);
            double spare = lengths.Where(l => l > Least).Sum(l => l - Least);
            for (int i = 0; i < along.Count; i++)
            {
                lengths[i] = !shown[i] ? 0
                    : room < count * Least ? room / count
                    : lengths[i] < Least ? Least
                    : lengths[i] - (owed * (lengths[i] - Least) / spare);
            }
        }
        double at = low;
        for (int i = 0; i < along.Count; i++)
        {
            edges[i] = at;
            at += lengths[i];
        }
        edges[^1] = high;
        return edges;
    }

    private object? Resource(string key) => this.TryFindResource(key, ActualThemeVariant, out object? value) ? value : null;
}
