using Avalonia;
using Avalonia.Media;
using Passenger.Editor;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.State;
using WayfarerWanderer.Jvm.Coverage;

namespace WayfarerWanderer.App.Testing;

/// <summary>The stripe beside the line numbers that says which lines the tests ran, by its shape as well as its colour: whole where all
/// of a line ran, half as wide where some of it or of its branches did, and an outline where none did.</summary>
public sealed class CoverageColumn : IGutterColumn
{
    private const double Stripe = 6;

    private CoverageMarks? marks;

    public event EventHandler? Changed;

    /// <summary>A line's stripe was pressed, at a point of the editor's.</summary>
    public event Action<int, CoverageLine, Point>? Pressed;

    public CoverageMarks? Marks => marks;

    /// <summary>Shows a file's coverage, or none.</summary>
    public void Show(CoverageMarks? shown)
    {
        if (ReferenceEquals(marks, shown))
        {
            return;
        }
        marks?.Changed -= Redraw;
        marks = shown;
        marks?.Changed += Redraw;
        Redraw();
    }

    public double Width(GutterFont font) => marks is null ? 0 : Stripe + 2;

    public void Draw(GutterFrame frame)
    {
        foreach (GutterLine line in frame.Lines)
        {
            if (marks?.At(line.Line) is not { } of)
            {
                continue;
            }
            Rect whole = new(frame.Left + 1, line.Top, Stripe, frame.LineHeight);
            string token = TokenOf(of.State);
            switch (of.State)
            {
                case LineCoverage.Covered:
                    frame.Context.FillRectangle(frame.Brush(token), whole);
                    break;
                case LineCoverage.Partial:
                    frame.Context.FillRectangle(frame.Brush(token), whole.WithWidth(Stripe / 2));
                    break;
                default:
                    frame.Context.DrawRectangle(null, frame.Pen(token, 1), whole.Deflate(new Thickness(0.5, 1)));
                    break;
            }
        }
    }

    public bool IsInteractive(int line) => marks?.At(line) is not null;

    public GutterAnswer Press(GutterPress press)
    {
        if (!press.OnStrip || marks?.At(press.Click.Line) is not { } of)
        {
            return GutterAnswer.Passed;
        }
        Pressed?.Invoke(press.Click.Line, of, press.Click.Position);
        return GutterAnswer.Taken;
    }

    /// <summary>What came of a line, in words.</summary>
    public static string Said(CoverageLine line)
    {
        string branches = line.Branches.Total == 0 ? string.Empty : $", {line.Branches.Covered} of {line.Branches.Total} branches";
        return line.State switch
        {
            LineCoverage.Covered => "Covered" + branches,
            LineCoverage.Partial => "Partly covered" + branches,
            _ => "Not covered",
        };
    }

    private static string TokenOf(LineCoverage state) => state switch
    {
        LineCoverage.Covered => TokenKeys.Test_Passed,
        LineCoverage.Partial => TokenKeys.Editor_Warning,
        _ => TokenKeys.Test_Failed,
    };

    private void Redraw() => Changed?.Invoke(this, EventArgs.Empty);
}
