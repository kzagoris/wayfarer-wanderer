using System.Diagnostics;
using Avalonia;
using Avalonia.Media.Imaging;
using Passenger.Core;
using Passenger.Editor;
using Passenger.Text;

namespace WayfarerWanderer.App.Designer;

/// <summary>An element of a designer file's text as it was read for a drawing (an FXML element, a form's component): where
/// its start tag begins, where its name begins (where the previewer's boxes point) and where it ends, its name, what tells
/// it apart (an <c>fx:id</c>, a form's binding), its label as the frame shows it and the attributes the preview's strip
/// lists.</summary>
public sealed record DesignerScanned(int Start, int NameStart, int End, string Name, string? Id, string Label, IReadOnlyList<(string Name, string Value)> Attributes)
{
    /// <summary>The whole element, its start tag to its end tag.</summary>
    public TextRange Whole => TextRange.FromBounds(Start, End);
}

/// <summary>An element the frame draws: its box in the design's units, the element's range in the text as it stands (its
/// start tag to its end tag), where its name is in that range, and its name, what tells it apart, its label and attributes
/// as they were when drawn.</summary>
public sealed record DesignerElement(PreviewBox Box, TextRange Whole, int NameOffset, string Name, string? Id, string Label, IReadOnlyList<(string Name, string Value)> Attributes)
{
    /// <summary>Where its name starts in the text as it stands.</summary>
    public int NameStart => Whole.Start + NameOffset;
}

/// <summary>The design size a preview lays its root out at: the root's own (null sides), or one of a few window sizes.</summary>
public sealed record DesignSize(string Words, double? Width, double? Height)
{
    public static readonly DesignSize Own = new("Design size", null, null);

    /// <summary>The sizes the pane's chooser offers, the root's own first.</summary>
    public static readonly IReadOnlyList<DesignSize> Offered =
    [
        Own,
        new("380 × 260", 380, 260),
        new("640 × 480", 640, 480),
        new("800 × 600", 800, 600),
    ];

    public override string ToString() => Words;
}

/// <summary>A drawing asked of a designer's previewer: the file's path and text as they stand, the scale to draw at and the
/// design size (null sides for the root's own). Each designer turns it into its previewer's request.</summary>
public sealed record DesignerDrawing(int Sequence, string Path, string Text, double Scale, double? Width, double? Height);

/// <summary>What a designer file's preview shows (FXML's, a Swing form's): the frame the previewer drew last
/// (<see cref="Frame"/>, its size in the design's units), what the pane's header says of it, the error that kept the newest
/// text from drawing (shown over the last frame, which stays), the notes of what it was drawn without, or why there is
/// nothing to draw; and the elements it drew, each kept on its range of the text as editing moves it
/// (<see cref="AnchoredList{T}"/>), which the pane hit-tests and the caret outlines. The text is drawn again once typing
/// pauses (<see cref="TypingPause"/>), and at the window's new scale once resizing does (<see cref="ResizePause"/>). What
/// the text's elements are is the designer's own (<c>scan</c>), as is the request sent. A UI-thread object.</summary>
public class DesignerPreviewModel : IDisposable
{
    /// <summary>How long typing pauses before the text is drawn again.</summary>
    public static readonly TimeSpan TypingPause = TimeSpan.FromMilliseconds(400);

    /// <summary>How long resizing (or a change of the window's scale) pauses before the frame is drawn at the new scale.</summary>
    public static readonly TimeSpan ResizePause = TimeSpan.FromMilliseconds(150);

    /// <summary>How many sent texts are kept, with their elements marked, waiting for their answer.</summary>
    private const int SentKept = 4;

    private readonly Func<DesignerDrawing, string?> send;
    private readonly Func<string, IReadOnlyList<DesignerScanned>> scan;
    private readonly string failedWords;
    private readonly AnchoredList<DesignerElement> elements = new(e => e.Whole, (e, range) => e with { Whole = range });
    private readonly Dictionary<int, Sent> sent = [];
    private int sequence;
    private int answered;
    private TextDocument? document;
    private DesignSize designSize = DesignSize.Own;
    private double scale = 1;

    /// <param name="send">Sends a drawing to the previewer: null once sent, else why it could not be.</param>
    /// <param name="scan">The elements of a text, parents before their children, which the previewer's boxes point at.</param>
    /// <param name="failedWords">What is said of an error the previewer gave no words for.</param>
    public DesignerPreviewModel(Func<DesignerDrawing, string?> send, Func<string, IReadOnlyList<DesignerScanned>> scan, string failedWords)
    {
        this.send = send;
        this.scan = scan;
        this.failedWords = failedWords;
        Typing = new Debounce(TypingPause, () =>
        {
            DrawNow();
            return Task.CompletedTask;
        });
        Resizing = new Debounce(ResizePause, () =>
        {
            if (Frame is not null && Math.Abs(FrameScale - scale) > 0.01)
            {
                DrawNow();
            }
            return Task.CompletedTask;
        });
    }

    /// <summary>The wait for typing to pause.</summary>
    public Debounce Typing { get; }

    /// <summary>The wait for resizing to pause.</summary>
    public Debounce Resizing { get; }

    /// <summary>The file followed, or null.</summary>
    public string? Path { get; private set; }

    /// <summary>The frame drawn last, or null.</summary>
    public Bitmap? Frame { get; private set; }

    /// <summary>The frame's size in the design's units.</summary>
    public Size FrameSize { get; private set; }

    /// <summary>The scale the frame was drawn at.</summary>
    public double FrameScale { get; private set; } = 1;

    /// <summary>What the pane's header says: drawing, live with how long the last drawing took, or the error.</summary>
    public string Status { get; private set; } = string.Empty;

    /// <summary>Why the newest text did not draw, with its line and column, or null; the last frame stays under it.</summary>
    public string? Error { get; private set; }

    /// <summary>The line (from 1) the error is on, or null.</summary>
    public int? ErrorLine { get; private set; }

    /// <summary>Why there is nothing to draw (no previewer, an empty file, a folder not trusted), or null.</summary>
    public string? Empty { get; private set; }

    /// <summary>What the frame was drawn without.</summary>
    public IReadOnlyList<PreviewNote> Notes { get; private set; } = [];

    /// <summary>The elements the frame draws, parents before their children, each on its range of the text as it stands.</summary>
    public IReadOnlyList<DesignerElement> Elements => elements.Items;

    /// <summary>Whether the newest drawing sent is still unanswered, so following the same file again need not send
    /// another.</summary>
    public bool IsDrawing => sequence > answered && sent.ContainsKey(sequence);

    /// <summary>How many frames have been shown: for tests.</summary>
    public int Frames { get; private set; }

    /// <summary>The size the root is laid out at; changing it draws again at once.</summary>
    public DesignSize DesignSize
    {
        get => designSize;
        set
        {
            if (value == designSize)
            {
                return;
            }
            designSize = value;
            if (document is not null)
            {
                DrawNow();
            }
        }
    }

    /// <summary>The scale the frame should be drawn at (the window's, by how much the pane shrinks it); a change draws again
    /// once resizing pauses.</summary>
    public double Scale
    {
        get => scale;
        set
        {
            double clamped = Math.Clamp(value, 0.25, 4);
            if (Math.Abs(clamped - scale) < 0.001)
            {
                return;
            }
            scale = clamped;
            if (Frame is not null)
            {
                Resizing.Restart();
            }
        }
    }

    /// <summary>Something the pane shows changed.</summary>
    public event EventHandler? Changed;

    /// <summary>Follows another file's text (null for none): what was drawn of the last one goes, and the new one is drawn
    /// at once.</summary>
    public void Follow(TextDocument? text, string? path)
    {
        if (ReferenceEquals(text, document) && path == Path)
        {
            return;
        }
        if (document is not null)
        {
            document.Changed -= OnTextChanged;
        }
        Typing.Stop();
        Resizing.Stop();
        Forget();
        ShowEmpty(string.Empty);
        Empty = null;
        document = text;
        Path = path;
        if (document is not null)
        {
            document.Changed += OnTextChanged;
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Draws the text as it stands now, waiting for no pause.</summary>
    public void DrawNow()
    {
        Typing.Stop();
        if (document is null || Path is null)
        {
            return;
        }
        TextSnapshot snapshot = document.Snapshot;
        string text = snapshot.ToString();
        DesignerDrawing drawing = new(++sequence, Path, text, scale, designSize.Width, designSize.Height);
        IReadOnlyList<DesignerScanned> scanned = scan(text);
        AnchoredList<DesignerScanned> marked = new(e => e.Whole, Moved);
        marked.Set(document, scanned);
        sent[drawing.Sequence] = new Sent(snapshot, scanned, marked, Stopwatch.GetTimestamp());
        foreach (int old in sent.Keys.Where(key => key <= drawing.Sequence - SentKept).ToList())
        {
            Drop(old);
        }
        if (send(drawing) is { } whyNot)
        {
            Forget();
            ShowEmpty(whyNot);
            Changed?.Invoke(this, EventArgs.Empty);
            return;
        }
        Status = Frame is null && Empty is null ? "Starting…" : "Drawing…";
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The previewer's answer: the newest frame shown, an error laid over the last frame, or why nothing draws.
    /// An answer older than one already shown is passed over.</summary>
    public void Receive(PreviewReply reply)
    {
        ArgumentNullException.ThrowIfNull(reply);
        if (reply.Sequence <= answered || !sent.TryGetValue(reply.Sequence, out Sent? asked))
        {
            return;
        }
        answered = reply.Sequence;
        foreach (int old in sent.Keys.Where(key => key < reply.Sequence).ToList())
        {
            Drop(old);
        }
        double took = Stopwatch.GetElapsedTime(asked.At).TotalMilliseconds;
        switch (reply.Kind)
        {
            case PreviewKinds.Frame when reply.Png is { Length: > 0 } png:
                Bitmap frame;
                try
                {
                    using MemoryStream stream = new(png);
                    frame = new Bitmap(stream);
                }
                catch (Exception unreadable) when (unreadable is ArgumentException or InvalidOperationException or IOException or NotSupportedException)
                {
                    ShowError("The preview sent a frame that does not read", null, null);
                    break;
                }
                Frame?.Dispose();
                Frame = frame;
                FrameScale = reply.Scale > 0 ? reply.Scale : 1;
                FrameSize = new Size(frame.PixelSize.Width / FrameScale, frame.PixelSize.Height / FrameScale);
                Error = null;
                ErrorLine = null;
                Empty = null;
                Notes = reply.Notes ?? [];
                elements.Set(document!, Placed(asked, reply.Elements ?? []));
                Frames++;
                Status = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"Live ({took:0} ms)");
                if (Math.Abs(FrameScale - scale) >= 0.001)
                {
                    Resizing.Restart();
                }
                break;
            case PreviewKinds.Error:
                ShowError(reply.Message ?? failedWords, reply.Line, reply.Column);
                break;
            default:
                ShowEmpty(reply.Message ?? "There is nothing to draw");
                break;
        }
        if (reply.Sequence == sequence)
        {
            Drop(reply.Sequence);
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The previewer ended or could not start: why, in place of the frame, until the next drawing.</summary>
    public void Stopped(string why)
    {
        Forget();
        ShowEmpty(why);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Nothing drawn, with why (a folder not trusted).</summary>
    public void Show(string why)
    {
        Typing.Stop();
        Forget();
        ShowEmpty(why);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The deepest element whose box holds a point in the design's units (the smallest box, the latest drawn of
    /// equals), or -1.</summary>
    public int ElementAt(Point point)
    {
        IReadOnlyList<DesignerElement> now = Elements;
        int found = -1;
        double area = double.PositiveInfinity;
        for (int i = 0; i < now.Count; i++)
        {
            PreviewBox box = now[i].Box;
            if (point.X >= box.X && point.X <= box.X + box.Width && point.Y >= box.Y && point.Y <= box.Y + box.Height && box.Width * box.Height <= area)
            {
                found = i;
                area = box.Width * box.Height;
            }
        }
        return found;
    }

    /// <summary>The deepest element drawn whose range holds an offset of the text (the caret's), or -1.</summary>
    public int ElementHolding(int offset)
    {
        IReadOnlyList<DesignerElement> now = Elements;
        int found = -1;
        int length = int.MaxValue;
        for (int i = 0; i < now.Count; i++)
        {
            TextRange whole = now[i].Whole;
            if (whole.Start <= offset && offset <= whole.End && whole.Length <= length)
            {
                found = i;
                length = whole.Length;
            }
        }
        return found;
    }

    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    protected virtual void Dispose(bool disposing)
    {
        if (!disposing)
        {
            return;
        }
        Follow(null, null);
        Frame?.Dispose();
        Frame = null;
    }

    private void OnTextChanged(object? sender, DocumentChangedEventArgs e) => Typing.Restart();

    /// <summary>The boxes of a frame on the elements of the text that was sent, each on that element's range as the text
    /// now stands: a box points at its element's name, as the text was sent.</summary>
    private static List<DesignerElement> Placed(Sent asked, IReadOnlyList<PreviewBox> boxes)
    {
        IReadOnlyList<DesignerScanned> now = asked.Marked.Items;
        Dictionary<int, int> byName = [];
        for (int i = 0; i < asked.Elements.Count; i++)
        {
            byName.TryAdd(asked.Elements[i].NameStart, i);
        }
        List<DesignerElement> placed = [];
        foreach (PreviewBox box in boxes)
        {
            if (box.Line < 1 || box.Line > asked.Snapshot.LineCount)
            {
                continue;
            }
            int lineStart = asked.Snapshot.GetLineStart(box.Line - 1);
            int offset = Math.Min(asked.Snapshot.Length, lineStart + Math.Max(0, box.Column - 1));
            int index = byName.TryGetValue(offset, out int named) ? named : Innermost(asked.Elements, offset);
            if (index < 0 || index >= now.Count)
            {
                continue;
            }
            DesignerScanned was = asked.Elements[index];
            DesignerScanned moved = now[index];
            placed.Add(new DesignerElement(box, moved.Whole, Math.Min(was.NameStart - was.Start, moved.Whole.Length), was.Name, was.Id, was.Label, was.Attributes));
        }
        return placed;
    }

    /// <summary>The deepest element whose range holds an offset (its start tag's first character to its end), or -1.</summary>
    private static int Innermost(IReadOnlyList<DesignerScanned> scanned, int offset)
    {
        int found = -1;
        for (int i = 0; i < scanned.Count; i++)
        {
            DesignerScanned element = scanned[i];
            if (element.Start <= offset && offset < Math.Max(element.End, element.Start + 1))
            {
                found = i;
            }
        }
        return found;
    }

    private static DesignerScanned Moved(DesignerScanned element, TextRange range) => element with
    {
        Start = range.Start,
        NameStart = Math.Min(element.NameStart + (range.Start - element.Start), range.End),
        End = range.End,
    };

    private void ShowError(string message, int? line, int? column)
    {
        Error = line is { } at ? column is { } col ? $"Line {at}, column {col}: {message}" : $"Line {at}: {message}" : message;
        ErrorLine = line;
        // An error replaces why nothing drew (an empty file now being typed): it alone shows where no frame is.
        Empty = null;
        Status = "Error";
    }

    private void ShowEmpty(string why)
    {
        Frame?.Dispose();
        Frame = null;
        FrameSize = default;
        elements.Clear();
        Error = null;
        ErrorLine = null;
        Notes = [];
        Empty = why;
        Status = string.Empty;
    }

    /// <summary>Lets go of every sent text's marks; their answers are passed over.</summary>
    private void Forget()
    {
        foreach (int key in sent.Keys.ToList())
        {
            Drop(key);
        }
        answered = sequence;
    }

    private void Drop(int key)
    {
        if (sent.Remove(key, out Sent? gone))
        {
            gone.Marked.Clear();
        }
    }

    /// <summary>A text sent to draw: as it was, its elements then, those elements marked in the text as it moves, and when.</summary>
    private sealed record Sent(TextSnapshot Snapshot, IReadOnlyList<DesignerScanned> Elements, AnchoredList<DesignerScanned> Marked, long At);
}
