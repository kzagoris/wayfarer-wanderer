using Avalonia;
using Passenger.Editor;
using Passenger.Text;
using WayfarerWanderer.App.Shell;

namespace WayfarerWanderer.App;

/// <summary>A squiggle's message read where it is, as IntelliJ IDEA and VS Code show it: the problems under the pointer or
/// the caret head the Quick Documentation card, a problem's message after a line's code (Settings' Show problems at the end
/// of the line) opens them all on hover, and Next and Previous Highlighted Error (F2 and Shift+F2 in IntelliJ IDEA's
/// keymap, Alt+F8 and Shift+Alt+F8 in VS Code's) take the caret from one problem of the file shown to the next, wrapping,
/// each shown in the card under its line until the caret leaves it.</summary>
public sealed partial class EditorWindow
{
    /// <summary>Where Next or Previous Highlighted Error put the caret, while the card it opened shows.</summary>
    private int? problemCaret;

    private void AddProblemNavigation()
    {
        Actions.Registry.Add(new IdeAction(AppActions.NextError, "Next Highlighted Error", "Navigate", _ => GoToProblem(forward: true))
        {
            WhyNot = _ => SourcePath is null || !Editor.IsVisible ? "No file is open" : null,
            Words = ["Next Problem", "Next Error", "Next Warning", "Diagnostics", "F8"],
        });
        Actions.Registry.Add(new IdeAction(AppActions.PreviousError, "Previous Highlighted Error", "Navigate", _ => GoToProblem(forward: false))
        {
            WhyNot = _ => SourcePath is null || !Editor.IsVisible ? "No file is open" : null,
            Words = ["Previous Problem", "Previous Error", "Previous Warning", "Diagnostics"],
        });
        Editor.SelectionChanged += (_, _) =>
        {
            if (problemCaret is { } at && Editor.Selections.Primary.Caret != at)
            {
                problemCaret = null;
                CloseQuickDoc();
            }
        };
    }

    /// <summary>The problems of the file shown at an offset, worst first: those it is in or at either end of.</summary>
    public IReadOnlyList<Marker> ProblemsAt(int offset) => Worst(Editor.Markers.Where(m => m.Range.Start <= offset && offset <= m.Range.End));

    /// <summary>Problems worst first, each followed by those it stands for (<see cref="Marker.Also"/>).</summary>
    private static IReadOnlyList<Marker> Worst(IEnumerable<Marker> markers) =>
        [.. markers.OrderBy(m => m.Kind switch { MarkerKind.Error => 0, MarkerKind.Warning => 1, MarkerKind.Unnecessary => 2, _ => 3 })
            .ThenBy(m => m.Range.Start).SelectMany(m => (IEnumerable<Marker>)[m, .. m.Also ?? []])];

    /// <summary>The problems starting on a line (from zero), in the card under it at the pointer: what its message after
    /// the code stands for, all of them in full.</summary>
    private void ShowLineProblems(int line, Point point)
    {
        TextSnapshot text = Editor.Document.Snapshot;
        if (line >= text.LineCount)
        {
            return;
        }
        LineSpan span = text.GetLine(line);
        IReadOnlyList<Marker> problems = Worst(Editor.Markers.Where(m => m.Range.Start >= span.Start && m.Range.Start <= span.End));
        if (problems.Count == 0)
        {
            return;
        }
        quickDocAsk?.Cancel();
        quickDocAsk = null;
        quickDocTarget = null;
        CloseHintCard();
        double lineTop = Editor.PointOf(span.Start).Y;
        QuickDocCard.Show(QuickDocParser.Parse(string.Empty), new Point(point.X, lineTop + Editor.LineHeight + 4), lineTop, problems: problems);
        OfferFixesInCard();
    }

    /// <summary>Next (or Previous) Highlighted Error: the caret to the start of the file's next problem after it (or the
    /// last before it), wrapping, the card under its line saying what is wrong there and which of the file's problems it
    /// is, its message in the status bar too. Errors and warnings; where the file has neither, its hints and unused code.</summary>
    public void GoToProblem(bool forward)
    {
        if (SourcePath is null || !Editor.IsVisible)
        {
            return;
        }
        MarkerList markers = Editor.Markers;
        List<Marker> problems = [.. markers.Where(m => m.Kind is MarkerKind.Error or MarkerKind.Warning)];
        if (problems.Count == 0)
        {
            problems = [.. markers];
        }
        if (problems.Count == 0)
        {
            CloseQuickDoc();
            StatusText = "No problems in this file";
            return;
        }
        List<int> starts = [.. problems.Select(m => m.Range.Start).Distinct().Order()];
        int caret = Editor.Selections.Primary.Caret;
        int index = forward ? starts.FindIndex(s => s > caret) : starts.FindLastIndex(s => s < caret);
        if (index < 0)
        {
            index = forward ? 0 : starts.Count - 1;
        }
        int start = starts[index];
        CloseCompletion();
        CloseHintCard();
        CloseQuickDoc();
        problemCaret = null;
        Editor.Select(new TextRange(start, 0));
        Editor.Focus();

        string? next = ActionTips.Keys(AppActions.NextError);
        string? previous = ActionTips.Keys(AppActions.PreviousError);
        string keys = string.Join(" · ", new[] { next is null ? null : $"{next} next", previous is null ? null : $"{previous} previous" }.OfType<string>());
        string note = keys.Length > 0 ? $"Problem {index + 1} of {starts.Count} · {keys}" : $"Problem {index + 1} of {starts.Count}";
        IReadOnlyList<Marker> here = Worst(problems.Where(m => m.Range.Start == start));
        StatusText = here[0].Said;
        Point at = Editor.PointOf(start);
        QuickDocCard.Show(QuickDocParser.Parse(string.Empty), new Point(at.X, at.Y + Editor.LineHeight + 4), at.Y, sticky: true,
            problems: here, problemsNote: note);
        problemCaret = QuickDocCard.IsOpen ? start : null;
        OfferFixesInCard();
    }
}
