using System.Diagnostics;
using System.Globalization;
using Avalonia;
using Avalonia.Media.Imaging;
using Passenger.Core;
using Passenger.Editor;
using Passenger.Text;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App.Compose;

/// <summary>One <c>@Preview</c>'s card: the preview as the text now has it, and what was drawn of it last (its frame and
/// the scale it was drawn at, or why it did not draw).</summary>
public sealed class ComposePreviewCard
{
    internal ComposePreviewCard(ComposePreviewFunction preview, string key)
    {
        Preview = preview;
        Key = key;
    }

    /// <summary>The preview as the text now has it.</summary>
    public ComposePreviewFunction Preview { get; internal set; }

    /// <summary>What keeps a card's frame across a scan: its label and how many cards before it have the same.</summary>
    internal string Key { get; }

    /// <summary>The frame drawn last, or null.</summary>
    public Bitmap? Frame { get; internal set; }

    /// <summary>The scale the frame was drawn at.</summary>
    public double FrameScale { get; internal set; } = 1;

    /// <summary>The frame's size in dp.</summary>
    public Size FrameSize => Frame is { } frame ? new Size(frame.PixelSize.Width / FrameScale, frame.PixelSize.Height / FrameScale) : default;

    /// <summary>Why it did not draw (what it threw, a preview with parameters), or null.</summary>
    public string? Error { get; internal set; }

    /// <summary>Whether its newest drawing is still unanswered.</summary>
    public bool Waiting { get; internal set; }
}

/// <summary>What a Kotlin file's preview shows (Split): a card for each of its top-level <c>@Preview</c> functions
/// (<see cref="ComposePreviews"/>), in the order the text has them, each with the frame the Compose previewer drew of it
/// from the module's built classes, or why it did not draw; and what the pane's header says. The cards follow the text as
/// typing pauses (<see cref="TypingPause"/>), keeping their frames; frames are drawn again only when asked
/// (<see cref="DrawNow"/>: the file shown, a build ended), since the previewer draws what was built, not the text, and the
/// header says so while the text has changed since. A UI-thread object.</summary>
public sealed class ComposePreviewModel : IDisposable
{
    /// <summary>How long typing pauses before the cards follow the text.</summary>
    public static readonly TimeSpan TypingPause = TimeSpan.FromMilliseconds(400);

    /// <summary>What the header says while the text has changed since its previews were built.</summary>
    public const string SaveToDraw = "Edited: save to build and draw again";

    private readonly Func<IReadOnlyList<ComposePreviewRequest>, string?> send;
    private readonly Dictionary<int, (ComposePreviewCard Card, long At)> sent = [];
    private List<ComposePreviewCard> cards = [];
    private TextDocument? document;
    private int sequence;
    private int batch;
    private long drawnAt;
    private bool edited;
    private double scale = 1;

    /// <param name="send">Sends a file's previews to the previewer: null once sent, else why they could not be.</param>
    public ComposePreviewModel(Func<IReadOnlyList<ComposePreviewRequest>, string?> send)
    {
        this.send = send;
        Typing = new Debounce(TypingPause, () =>
        {
            Rescan();
            Changed?.Invoke(this, EventArgs.Empty);
            return Task.CompletedTask;
        });
    }

    /// <summary>The wait for typing to pause.</summary>
    public Debounce Typing { get; }

    /// <summary>The file followed, or null.</summary>
    public string? Path { get; private set; }

    /// <summary>The class the file's previews are on (its facade), or null.</summary>
    public string? ClassName { get; private set; }

    /// <summary>The cards, in the order the text has their previews.</summary>
    public IReadOnlyList<ComposePreviewCard> Cards => cards;

    /// <summary>What the pane's header says: drawing, live with how long the drawing took, or that the text was edited.</summary>
    public string Status { get; private set; } = string.Empty;

    /// <summary>Why there is nothing to draw (a folder not trusted, no previewer, no module), or null.</summary>
    public string? Empty { get; private set; }

    /// <summary>How many frames have been shown: for tests.</summary>
    public int Frames { get; private set; }

    /// <summary>The scale the frames are drawn at (the window's).</summary>
    public double Scale
    {
        get => scale;
        set => scale = Math.Clamp(value, 0.5, 4);
    }

    /// <summary>Something the pane shows changed.</summary>
    public event EventHandler? Changed;

    /// <summary>Follows another file's text (null for none): its cards are read from it, its frames drawn when asked.</summary>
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
        Forget();
        foreach (ComposePreviewCard card in cards)
        {
            card.Frame?.Dispose();
        }
        cards = [];
        Empty = null;
        Status = string.Empty;
        edited = false;
        document = text;
        Path = path;
        if (document is not null)
        {
            document.Changed += OnTextChanged;
            Rescan();
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The previews of the text as it stands, each drawn from the module's built classes.</summary>
    public void DrawNow()
    {
        Typing.Stop();
        if (document is null || Path is null)
        {
            return;
        }
        Rescan();
        Forget();
        edited = false;
        batch++;
        drawnAt = Stopwatch.GetTimestamp();
        List<ComposePreviewRequest> requests = [];
        foreach (ComposePreviewCard card in cards)
        {
            if (card.Preview.TakesParameters)
            {
                card.Waiting = false;
                card.Frame?.Dispose();
                card.Frame = null;
                card.Error = $"{card.Preview.Function} takes parameters: only previews without parameters are drawn";
                continue;
            }
            ComposePreviewRequest request = new()
            {
                Sequence = ++sequence,
                Batch = batch,
                Path = Path,
                Xaml = string.Empty,
                Scale = scale,
                ClassName = ClassName!,
                Function = card.Preview.Function,
                WidthDp = card.Preview.WidthDp,
                HeightDp = card.Preview.HeightDp,
                Background = card.Preview.Background,
            };
            requests.Add(request);
            sent[request.Sequence] = (card, drawnAt);
            card.Waiting = true;
        }
        if (requests.Count == 0)
        {
            Status = cards.Count == 0 ? string.Empty : "Nothing to draw";
            Changed?.Invoke(this, EventArgs.Empty);
            return;
        }
        if (send(requests) is { } whyNot)
        {
            Show(whyNot);
            return;
        }
        Empty = null;
        Status = "Drawing…";
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The previewer's answer to one preview: its frame, or why it did not draw. An answer to a drawing since
    /// replaced is passed over.</summary>
    public void Receive(PreviewReply reply)
    {
        if (!sent.Remove(reply.Sequence, out (ComposePreviewCard Card, long At) asked))
        {
            return;
        }
        ComposePreviewCard card = asked.Card;
        card.Waiting = false;
        switch (reply.Kind)
        {
            case PreviewKinds.Frame when reply.Png is { Length: > 0 } png:
                try
                {
                    using MemoryStream stream = new(png);
                    Bitmap frame = new(stream);
                    card.Frame?.Dispose();
                    card.Frame = frame;
                    card.FrameScale = reply.Scale > 0 ? reply.Scale : 1;
                    card.Error = null;
                    Frames++;
                }
                catch (Exception unreadable) when (unreadable is ArgumentException or InvalidOperationException or IOException or NotSupportedException)
                {
                    card.Error = "The preview sent a frame that does not read";
                }
                break;
            case PreviewKinds.Error:
                card.Error = reply.Message ?? "The preview did not draw";
                break;
            default:
                // Nothing can draw (no Compose on the classpath): said once, for the whole pane.
                Show(reply.Message ?? "There is nothing to draw");
                return;
        }
        if (!sent.Values.Any(waiting => waiting.At == asked.At))
        {
            double took = Stopwatch.GetElapsedTime(asked.At).TotalMilliseconds;
            Status = edited ? SaveToDraw : string.Create(CultureInfo.InvariantCulture, $"Live ({took:0} ms)");
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The module is being built for its previews: the frames drawn stay until the build's end draws again.</summary>
    public void Building()
    {
        Status = "Building…";
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The module's build failed: the frames drawn stay, and the header says so.</summary>
    public void BuildFailed()
    {
        Forget();
        foreach (ComposePreviewCard card in cards)
        {
            card.Waiting = false;
        }
        Status = BuildFailedWords;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>What the header says after a build that failed.</summary>
    public const string BuildFailedWords = "Build failed: see the Build window";

    /// <summary>The previewer ended or could not start: why, in place of the cards' frames, until the next drawing.</summary>
    public void Stopped(string why) => Show(why);

    /// <summary>Nothing drawn, with why (a folder not trusted, a build that failed).</summary>
    public void Show(string why)
    {
        Typing.Stop();
        Forget();
        foreach (ComposePreviewCard card in cards)
        {
            card.Waiting = false;
        }
        Empty = why;
        Status = string.Empty;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The card whose preview holds an offset of the text (the caret's), or null.</summary>
    public ComposePreviewCard? CardHolding(int offset) =>
        cards.LastOrDefault(card => card.Preview.Start <= offset && offset < Math.Max(card.Preview.End, card.Preview.Start + 1));

    public void Dispose()
    {
        Follow(null, null);
        Typing.Stop();
    }

    private void OnTextChanged(object? sender, DocumentChangedEventArgs e)
    {
        if (!edited && cards.Count > 0)
        {
            edited = true;
            Status = SaveToDraw;
            Changed?.Invoke(this, EventArgs.Empty);
        }
        Typing.Restart();
    }

    /// <summary>The cards read again from the text: a card of the same label (and place among those) keeps its frame.</summary>
    private void Rescan()
    {
        if (document is null || Path is null)
        {
            return;
        }
        ComposePreviewFile file = ComposePreviews.Scan(document.Snapshot.ToString(), Path);
        ClassName = file.ClassName;
        Dictionary<string, ComposePreviewCard> kept = cards.ToDictionary(card => card.Key, StringComparer.Ordinal);
        Dictionary<string, int> seen = new(StringComparer.Ordinal);
        List<ComposePreviewCard> next = [];
        foreach (ComposePreviewFunction preview in file.Previews)
        {
            int count = seen.GetValueOrDefault(preview.Label);
            seen[preview.Label] = count + 1;
            string key = $"{preview.Label}#{count}";
            if (kept.Remove(key, out ComposePreviewCard? card))
            {
                card.Preview = preview;
            }
            else
            {
                card = new ComposePreviewCard(preview, key);
            }
            next.Add(card);
        }
        foreach (ComposePreviewCard gone in kept.Values)
        {
            gone.Frame?.Dispose();
            foreach (int key in sent.Where(pair => pair.Value.Card == gone).Select(pair => pair.Key).ToList())
            {
                sent.Remove(key);
            }
        }
        cards = next;
    }

    /// <summary>Lets go of every drawing sent; their answers are passed over.</summary>
    private void Forget() => sent.Clear();
}
