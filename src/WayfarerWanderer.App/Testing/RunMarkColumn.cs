using Avalonia;
using Avalonia.Input;
using Avalonia.Media;
using Passenger.Editor;
using Passenger.Text;
using WayfarerWanderer.App.Shell.Http;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App.Testing;

/// <summary>What a gutter run mark stands beside: a test method, a test class, a <c>main</c> method, or a request of an
/// .http file, which it sends.</summary>
public enum RunMarkKind
{
    TestMethod,
    TestClass,
    Main,
    Request,
}

/// <summary>One run mark beside a line of the file shown: the class (and method, for a method mark) it runs, in the
/// module that holds the file.</summary>
public sealed record RunMark(int Line, RunMarkKind Kind, string ClassName, string? MethodName, string ModuleId, string Path)
{
    /// <summary>The first line (from zero) of this declaration's range: its leading annotations for a test method,
    /// else its declaration line.</summary>
    public int StartLine { get; init; } = Line;

    /// <summary>The last line (from zero) of this declaration's range, its body's closing brace included.</summary>
    public int EndLine { get; init; } = Line;

    /// <summary>The class's own name, its package and any nesting aside (<c>Outer$Inner</c> reads <c>Inner</c>).</summary>
    public string SimpleClassName
    {
        get
        {
            string afterPackage = ClassName[(ClassName.LastIndexOf('.') + 1)..];
            int nested = afterPackage.LastIndexOf('$');
            return nested >= 0 ? afterPackage[(nested + 1)..] : afterPackage;
        }
    }

    /// <summary>What Run and Debug name for this mark, as the menus write it: <c>GreetingTest.message()</c> for a
    /// method, <c>GreetingTest</c> for a class, <c>App.main()</c> for a main.</summary>
    public string Label => Kind switch
    {
        RunMarkKind.TestMethod => $"{SimpleClassName}.{MethodName}()",
        RunMarkKind.Main => $"{SimpleClassName}.main()",
        RunMarkKind.Request => ClassName,
        _ => SimpleClassName,
    };
}

/// <summary>The gutter column of run marks beside the breakpoints: a play mark beside each test method and test class
/// the shown Java or Kotlin file declares, coloured by how each last ran in this session (green passed, red failed,
/// grey not run or skipped), and beside each <c>main</c>. The file is scanned as it opens and again after a typing
/// pause; a press on a mark raises <see cref="Pressed"/> with the mark and where it was pressed, for the window to
/// offer Run and Debug there.</summary>
public sealed class RunMarkColumn(
    Func<(string? Path, string? Text, string ModuleId)> shown,
    Func<RunMark, TestOutcome?> outcomeOf) : IGutterColumn
{
    /// <summary>How long typing pauses before the shown file is scanned again.</summary>
    private static readonly TimeSpan TypingPause = TimeSpan.FromMilliseconds(350);

    private Debounce? typingAgain;
    private TextDocument? followed;
    private int? activeLine;

    /// <summary>The marks of the file shown as it was last scanned, by line from zero.</summary>
    public IReadOnlyList<RunMark> Marks { get; private set; } = [];

    /// <summary>The line (from zero) whose run menu is currently open, kept highlighted until it closes; null when none.</summary>
    public int? ActiveLine
    {
        get => activeLine;
        set
        {
            if (activeLine != value)
            {
                activeLine = value;
                Changed?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    /// <summary>Raised when the marks change, or their outcomes do: the editor draws the column again.</summary>
    public event EventHandler? Changed;

    /// <summary>Raised on the UI thread when a mark is pressed, with the press's point in the editor's coordinates.</summary>
    public event Action<RunMark, Point>? Pressed;

    /// <summary>Reads the shown file again now: on open, and after each typing pause.</summary>
    public void Rescan()
    {
        (string? path, string? text, string moduleId) = shown();
        List<RunMark> marks = [];
        if (path is not null && text is not null
            && Path.GetExtension(path).ToLowerInvariant() is ".java" or ".kt" or ".kts")
        {
            bool kotlin = Path.GetExtension(path).ToLowerInvariant() is ".kt" or ".kts";
            foreach (JunitTestClassSource cls in JunitTestDiscovery.ScanClasses(moduleId, path, text, kotlin))
            {
                marks.Add(new RunMark(cls.Line - 1, RunMarkKind.TestClass, cls.ClassName, null, moduleId, path)
                {
                    StartLine = cls.Line - 1,
                    EndLine = Math.Max(cls.Line - 1, cls.EndLine - 1),
                });
            }
            foreach (JunitTestSource method in JunitTestDiscovery.Scan(moduleId, path, text, kotlin))
            {
                marks.Add(new RunMark(method.Line - 1, RunMarkKind.TestMethod, method.ClassName, method.MethodName, moduleId, path)
                {
                    StartLine = Math.Min(method.Line - 1, method.StartLine - 1),
                    EndLine = Math.Max(method.Line - 1, method.EndLine - 1),
                });
            }
            foreach (JunitMainSource main in JunitTestDiscovery.ScanMains(moduleId, path, text, kotlin))
            {
                marks.Add(new RunMark(main.Line - 1, RunMarkKind.Main, main.ClassName, main.MethodName, moduleId, path)
                {
                    StartLine = Math.Min(main.Line - 1, main.StartLine - 1),
                    EndLine = Math.Max(main.Line - 1, main.EndLine - 1),
                });
            }
            marks.Sort((a, b) => a.Line != b.Line ? a.Line.CompareTo(b.Line) : ((int)b.Kind).CompareTo((int)a.Kind));
        }
        else if (path is not null && text is not null && HttpFile.Is(path))
        {
            marks.AddRange(HttpFile.Parse(path, text).Requests.Select(r => new RunMark(r.Line, RunMarkKind.Request, r.Title, null, string.Empty, path) { StartLine = r.From, EndLine = r.To }));
        }
        if (!marks.SequenceEqual(Marks))
        {
            Marks = marks;
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>The file shown changed: its text's typing followed in place of the last one's (null for none), and its marks
    /// read now.</summary>
    public void Follow(TextDocument? text)
    {
        if (!ReferenceEquals(text, followed))
        {
            followed?.Changed -= OnTyped;
            typingAgain?.Stop();
            followed = text;
            text?.Changed += OnTyped;
        }
        Rescan();
    }

    private void OnTyped(object? sender, DocumentChangedEventArgs e) => TypingChanged();

    /// <summary>Typing in the shown file: scan it again once the pause reaches <see cref="TypingPause"/>.</summary>
    public void TypingChanged() =>
        (typingAgain ??= new Debounce(TypingPause, () =>
        {
            Rescan();
            return Task.CompletedTask;
        })).Restart();

    /// <summary>The outcomes changed: draw the marks in their new colours.</summary>
    public void RefreshOutcomes() => Changed?.Invoke(this, EventArgs.Empty);

    /// <summary>The mark on a line (from zero), or null when the line has none.</summary>
    public RunMark? MarkAt(int line) => Marks.FirstOrDefault(mark => mark.Line == line);

    /// <summary>The mark a caret on <paramref name="line"/> runs: the innermost declaration whose range
    /// (<see cref="RunMark.StartLine"/> to <see cref="RunMark.EndLine"/>, leading annotations and closing brace
    /// included) contains the line — a test method inside its class, the class around a non-test helper between
    /// two tests, a <c>main</c> of its own. Where no declaration contains the caret (before the first, or past
    /// the last), the file's first test class, else its first test method, else its first mark; null when the
    /// file declares neither.</summary>
    public RunMark? AtCaret(int line)
    {
        RunMark? innermost = null;
        foreach (RunMark mark in Marks)
        {
            if (mark.StartLine > line || mark.EndLine < line)
            {
                continue;
            }
            if (innermost is null
                || mark.EndLine - mark.StartLine < innermost.EndLine - innermost.StartLine
                || (mark.EndLine - mark.StartLine == innermost.EndLine - innermost.StartLine
                    && (mark.StartLine > innermost.StartLine
                        || (mark.StartLine == innermost.StartLine && (int)mark.Kind < (int)innermost.Kind))))
            {
                innermost = mark;
            }
        }
        if (innermost is not null)
        {
            return innermost;
        }
        return Marks.FirstOrDefault(mark => mark.Kind == RunMarkKind.TestClass)
            ?? Marks.FirstOrDefault(mark => mark.Kind == RunMarkKind.TestMethod)
            ?? Marks.FirstOrDefault();
    }

    public double Width(GutterFont font) => Marks.Count == 0 ? 0 : font.LineHeight;

    public bool IsInteractive(int line) => MarkAt(line) is not null;

    public void Draw(GutterFrame frame)
    {
        foreach (GutterLine line in frame.Lines)
        {
            RunMark? mark = MarkAt(line.Line);
            if (mark is null)
            {
                continue;
            }
            double size = Math.Min(9, frame.LineHeight * 0.55);
            bool highlighted = frame.IsHovered(line.Line) || activeLine == line.Line;
            if (highlighted)
            {
                Rect pill = new(frame.Left + 1, line.Top + 1, Math.Max(0, frame.Width - 2), Math.Max(0, frame.LineHeight - 2));
                frame.Context.DrawRectangle(frame.Brush(TokenKeys.Hover), null, pill, 4, 4);
            }
            double x = frame.Left + (frame.Width - size) / 2;
            double y = line.Top + (frame.LineHeight - size) / 2;
            GutterShape key = new(nameof(RunMarkColumn), size);
            if (!frame.TryShape(key, out StreamGeometry? play))
            {
                play = frame.AddShape(key);
                using StreamGeometryContext path = play.Open();
                path.BeginFigure(new Point(0, 0), true);
                path.LineTo(new Point(0, size));
                path.LineTo(new Point(size * 0.85, size / 2));
                path.EndFigure(true);
            }
            string token = OutcomeToken(mark, highlighted);
            frame.DrawShape(play, frame.Brush(token), frame.Pen(token, 1), x, y);
        }
    }

    private string OutcomeToken(RunMark mark, bool highlighted) => mark.Kind is RunMarkKind.Main or RunMarkKind.Request
        ? (highlighted ? TokenKeys.Accent : TokenKeys.Editor_LineNumber)
        : outcomeOf(mark) switch
        {
            TestOutcome.Passed => TokenKeys.Test_Passed,
            TestOutcome.Failed => TokenKeys.Test_Failed,
            TestOutcome.Skipped => TokenKeys.Test_Skipped,
            _ => highlighted ? TokenKeys.Accent : TokenKeys.Editor_LineNumber,
        };

    public GutterAnswer Press(GutterPress press)
    {
        if (!press.OnStrip || MarkAt(press.Click.Line) is not { } mark)
        {
            return GutterAnswer.Passed;
        }
        Pressed?.Invoke(mark, press.Click.Position);
        return GutterAnswer.Taken;
    }
}
