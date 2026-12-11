// From Passenger 213a9ba5 src/Passenger.App/Vcs/BlameColumn.cs, MIT (notices/Passenger/LICENSE): following Wayfarer's OpenDocument's event in place of FollowedDocument, and its labels are a plain list (no BlameLabels/CarriedBlame).
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using WayfarerWanderer.App.Shell.Workspace;
using Passenger.Editor;

namespace WayfarerWanderer.App.Shell.Vcs;

/// <summary>The gutter's annotations column at its left edge (Git blame): each line's commit muted, on a ground of its own
/// with a rule after it, as wide as the widest label of the file's commits drawn in the editor's font, each label held to its
/// ground; none while the file shows none. Read from the file shown as it changes them. A click on a line is
/// <see cref="Pressed"/>'s.</summary>
public sealed class BlameColumn : IGutterColumn
{
    /// <summary>The room on a label's ground before it and after it, and the room left bare after the ground.</summary>
    private const double Before = Gaps.Normal;
    private const double After = Gaps.Tight;
    private const double Bare = Gaps.Small;

    /// <summary>How many widths are kept beside those of the labels shown before all are let go.</summary>
    private const int MostKeptBeside = 256;

    private OpenDocument? document;

    /// <summary>How wide each label draws in <see cref="measuredFont"/>, so a label is laid out once for a font.</summary>
    private readonly Dictionary<string, double> widths = new(StringComparer.Ordinal);
    private IReadOnlyList<string?>? measured;
    private GutterFont measuredFont;
    private double width;
    private string[]? distinct;

    public event EventHandler? Changed;

    /// <summary>A click on a line's annotation (from zero).</summary>
    public event EventHandler<int>? Pressed;

    /// <summary>Text per line, null for a line with none; empty for no column.</summary>
    public IReadOnlyList<string?> Labels => document?.GutterAnnotations ?? [];

    /// <summary>Shows a file's annotations, followed as it changes them; none for no file.</summary>
    public void Show(OpenDocument? next)
    {
        if (ReferenceEquals(document, next))
        {
            return;
        }
        if (document is not null)
        {
            document.GutterAnnotationsChanged -= OnAnnotationsChanged;
        }
        document = next;
        if (next is not null)
        {
            next.GutterAnnotationsChanged += OnAnnotationsChanged;
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void OnAnnotationsChanged(object? sender, EventArgs e) => Changed?.Invoke(this, EventArgs.Empty);

    /// <summary>The label of each commit the lines hold, each once, kept while those labels are the same list.</summary>
    private string[] Distinct()
    {
        IReadOnlyList<string?> labels = Labels;
        if (distinct is null || !ReferenceEquals(labels, measured))
        {
            HashSet<string> seen = new(StringComparer.Ordinal);
            foreach (string? label in labels)
            {
                if (!string.IsNullOrEmpty(label))
                {
                    seen.Add(label);
                }
            }
            distinct = [.. seen];
            measured = labels;
        }
        return distinct;
    }

    /// <summary>As wide as the widest label of the commits shown, each measured once for a font: a pause in typing with
    /// Annotate open measures no label again.</summary>
    public double Width(GutterFont font)
    {
        string[] labels = Distinct();
        if (labels.Length == 0)
        {
            return 0;
        }
        if (font != measuredFont)
        {
            // Another font's widths are let go.
            widths.Clear();
            measuredFont = font;
        }
        else if (widths.Count > labels.Length + MostKeptBeside)
        {
            // Those of labels long gone (another file's) are let go.
            widths.Clear();
        }
        double widest = 0;
        foreach (string label in labels)
        {
            if (!widths.TryGetValue(label, out double wide))
            {
                widths[label] = wide = font.Measure(label);
            }
            widest = Math.Max(widest, wide);
        }
        width = Before + Math.Ceiling(widest) + After + Bare;
        return width;
    }

    public void Draw(GutterFrame frame)
    {
        if (frame.Width <= 0)
        {
            return;
        }
        Rect strip = new(frame.Left, 0, Math.Max(0, frame.Width - Bare), frame.Height);
        frame.Context.FillRectangle(frame.Brush(TokenKeys.Editor_CurrentLine), strip);
        using DrawingContext.PushedState clip = frame.Context.PushClip(strip);
        foreach (GutterLine shown in frame.Lines)
        {
            if (shown.Line >= Labels.Count || Labels[shown.Line] is not { Length: > 0 } label)
            {
                continue;
            }
            TextLine text = frame.Label(label, TokenKeys.Editor_LineNumber);
            text.Draw(frame.Context, new Point(frame.Left + Before, shown.Top + (frame.LineHeight - text.Height) / 2));
        }
    }

    public GutterAnswer Press(GutterPress press)
    {
        if (press.Click.Context || !press.OnStrip || Pressed is null)
        {
            return GutterAnswer.Passed;
        }
        Pressed(this, press.Click.Line);
        return GutterAnswer.Taken;
    }
}
