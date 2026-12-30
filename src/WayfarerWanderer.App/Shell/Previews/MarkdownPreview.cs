// From Passenger 914d39e52 src/Passenger.App/Editors/MarkdownPreview.cs, MIT (notices/Passenger/LICENSE): a page of the
// file's blocks drawn whole, drawn again as typing pauses; an HTML file's page the system's web view cannot show is drawn
// the same way (HtmlPreview.cs, read by Markdown.Page.cs). Taken from 72f86ac48: a Markdown page's scroll following the editor's top line, and the editor following the page's scroll back
// (each block kept with the source lines it was read from, for the sync). English literals.
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Passenger.Core;
using Passenger.Text;

namespace WayfarerWanderer.App.Shell.Previews;

/// <summary>A preview drawn as a page of Markdown's blocks (<see cref="Markdown"/>): its web links open in the person's
/// browser, a link to a file beside it opens that file, a <c>#heading</c> scrolls to the heading, and it draws the
/// pictures of files inside the open folder alone, the rest as their words.</summary>
public abstract class PagePreview : FilePreview
{
    private readonly ScrollViewer scroll;
    private readonly MarkdownPage links;
    private List<(Markdown.Placed Placed, Control Control)> drawnPlaced = [];
    private bool jumping;

    /// <summary>How many diagrams' drawings are kept, for the looks and texts the page comes back to.</summary>
    private const int MostDiagramsKept = 64;

    /// <summary>Each Mermaid diagram's render by its source and look, kept while the preview follows its file.</summary>
    private readonly Dictionary<(string Source, MermaidTheme Theme), Task<MermaidRender>> diagrams = [];

    /// <summary>Ends the drawings of diagrams under way as the page goes; null while none was asked for.</summary>
    private CancellationTokenSource? drawing;

    /// <summary>The source line the page was last scrolled to follow (the editor's top line), kept across redraws.</summary>
    private int? followedLine;

    /// <summary>The page scrolled: the window follows it back to the editor, where it shows a Markdown file.</summary>
    public event EventHandler? Scrolled;

    /// <summary>Raised as the preview sets a scroll: nothing inside a long block anchors it either.</summary>
    internal event EventHandler? Jumping;

    /// <summary>Whether parts in sight anchor the scroll now: not while a scroll the preview set is on its way.</summary>
    internal bool Anchoring => !jumping;

    protected PagePreview()
    {
        links = new MarkdownPage(link => Open(link, ScrollToHeading)) { LocalLinks = true, ImageFile = ImageFile, Load = LoadPicture, RenderDiagram = RenderDiagramAsync };
        Page = new StackPanel { Classes = { StyleClasses.MdPage } };
        scroll = new ScrollViewer
        {
            Classes = { StyleClasses.MarkdownPreview },
            Focusable = true,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = Page,
        };
        AutomationProperties.SetName(scroll, "Markdown preview");
        scroll.ScrollChanged += (_, _) => Scrolled?.Invoke(this, EventArgs.Empty);
        Child = scroll;
    }

    /// <summary>The scroll offset of the preview.</summary>
    public Vector Offset => scroll.Offset;

    /// <summary>The page's blocks, a control each.</summary>
    public StackPanel Page { get; }

    /// <summary>The page's blocks of words, as drawn, in order.</summary>
    public IEnumerable<MarkdownText> Blocks => Page.GetLogicalDescendants().OfType<MarkdownText>();

    /// <summary>The page's words, a block a line, a long block's whole.</summary>
    public string Text => string.Join('\n', Page.GetLogicalDescendants()
        .Select(b => b switch { MarkdownText words => words.Shown, LongMarkdownText words => words.Shown, _ => null })
        .OfType<string>());

    /// <summary>How many Mermaid diagrams were asked to be drawn, for a test of what editing other text costs.</summary>
    internal int DiagramsRendered { get; private set; }

    private Task<MermaidRender> RenderDiagramAsync(string source, MermaidTheme theme)
    {
        (string Source, MermaidTheme Theme) key = (source, theme);
        if (diagrams.TryGetValue(key, out Task<MermaidRender>? rendering) && !rendering.IsCanceled && !rendering.IsFaulted)
        {
            return rendering;
        }
        if (diagrams.Count >= MostDiagramsKept)
        {
            diagrams.Clear();
        }
        DiagramsRendered++;
        return diagrams[key] = MermaidDrawings.RenderAsync(source, theme, (drawing ??= new CancellationTokenSource()).Token);
    }

    private void EndDrawings()
    {
        drawing?.Cancel();
        drawing = null;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        EndDrawings();
    }

    /// <summary>The pictures the page draws.</summary>
    public IEnumerable<MarkdownPicture> Pictures => Page.GetLogicalDescendants().OfType<MarkdownPicture>();

    /// <summary>The blocks of a file's text, read off the window's thread.</summary>
    private protected abstract IReadOnlyList<Markdown.Block> Read(string text);

    /// <summary>The blocks with the source lines each was read from, for following the editor's scroll; null
    /// where the page's blocks carry none (an HTML page's).</summary>
    private protected virtual IReadOnlyList<Markdown.Placed>? ReadPlaced(TextDocument document, TextSnapshot text) => null;

    /// <summary>What the page says above its blocks, null for nothing.</summary>
    private protected virtual Control? Head(string text) => null;

    protected override async Task DrawAsync(TextSnapshot text, string path, Func<bool> current)
    {
        IReadOnlyList<Markdown.Placed>? placed = Document is { } doc ? await BackgroundWork.Run(() => ReadPlaced(doc, text)) : null;
        if (placed is not null)
        {
            if (!current())
            {
                return;
            }
            // A page left as it was asks for no layout, whose restore would come with a later scroll of the person's own.
            if (ApplyPlaced(placed) && followedLine is not null)
            {
                RestoreScrollAfterLayout();
            }
            return;
        }
        string written = await BackgroundWork.Run(text.ToString);
        IReadOnlyList<Markdown.Block> blocks = await BackgroundWork.Run(() => Read(written));
        if (!current())
        {
            return;
        }
        drawnPlaced.Clear();
        Page.Children.Clear();
        if (Head(written) is { } head)
        {
            Page.Children.Add(head);
        }
        Markdown.Render(blocks, Page, links);
        if (followedLine is not null)
        {
            RestoreScrollAfterLayout();
        }
    }

    /// <summary>Updates the page's top-level controls for <paramref name="placed"/>: unchanged blocks keep their control
    /// in place, changed blocks retake theirs where they can (a long paragraph's parts, a list's items, a quote's blocks),
    /// and the rest are drawn anew; false where every block was as drawn.</summary>
    private bool ApplyPlaced(IReadOnlyList<Markdown.Placed> placed)
    {
        Dictionary<string, Queue<(int Index, Control Control)>> byLines = new(StringComparer.Ordinal);
        for (int i = 0; i < drawnPlaced.Count; i++)
        {
            string source = drawnPlaced[i].Placed.Source;
            if (!byLines.TryGetValue(source, out Queue<(int Index, Control Control)>? same))
            {
                byLines[source] = same = [];
            }
            same.Enqueue((i, drawnPlaced[i].Control));
        }
        (int Index, Control Control)?[] kept = new (int, Control)?[placed.Count];
        bool[] taken = new bool[drawnPlaced.Count];
        for (int i = 0; i < placed.Count; i++)
        {
            if (byLines.TryGetValue(placed[i].Source, out Queue<(int Index, Control Control)>? same) && same.TryDequeue(out (int Index, Control Control) at))
            {
                kept[i] = at;
                taken[at.Index] = true;
            }
        }
        List<(Markdown.Placed Placed, Control Control)> next = new(placed.Count);
        bool changed = placed.Count != drawnPlaced.Count || kept.Any(k => k is null);
        int before = -1;
        for (int i = 0; i < placed.Count; i++)
        {
            Control control;
            if (kept[i] is { } same)
            {
                before = same.Index;
                control = same.Control;
            }
            else if (before + 1 < drawnPlaced.Count && !taken[before + 1]
                && drawnPlaced[before + 1].Placed.Block.GetType() == placed[i].Block.GetType()
                && Markdown.Retake(drawnPlaced[before + 1].Control, drawnPlaced[before + 1].Placed.Block, placed[i].Block, links))
            {
                before++;
                taken[before] = true;
                control = drawnPlaced[before].Control;
            }
            else
            {
                if (before + 1 < drawnPlaced.Count && !taken[before + 1]
                    && drawnPlaced[before + 1].Placed.Block.GetType() == placed[i].Block.GetType())
                {
                    before++;
                    taken[before] = true;
                }
                control = Markdown.Control(placed[i].Block, links);
            }
            control.Tag = placed[i].Line;
            next.Add((placed[i], control));
        }
        drawnPlaced = next;
        SyncChildren(next);
        return changed;
    }

    /// <summary>Brings <see cref="Page"/>'s children into <paramref name="next"/>'s order without detaching controls that
    /// stay in place.</summary>
    private void SyncChildren(IReadOnlyList<(Markdown.Placed Placed, Control Control)> next)
    {
        if (Page.Children.Count == next.Count)
        {
            bool identical = true;
            for (int i = 0; i < next.Count; i++)
            {
                if (!ReferenceEquals(Page.Children[i], next[i].Control))
                {
                    identical = false;
                    break;
                }
            }
            if (identical)
            {
                return;
            }
        }
        HashSet<Control> keeping = new(ReferenceEqualityComparer.Instance);
        foreach ((_, Control control) in next)
        {
            keeping.Add(control);
        }
        for (int i = Page.Children.Count - 1; i >= 0; i--)
        {
            if (!keeping.Contains(Page.Children[i]))
            {
                Page.Children.RemoveAt(i);
            }
        }
        for (int i = 0; i < next.Count; i++)
        {
            Control want = next[i].Control;
            if (i < Page.Children.Count && ReferenceEquals(Page.Children[i], want))
            {
                continue;
            }
            int existing = Page.Children.IndexOf(want);
            if (existing >= 0)
            {
                Page.Children.RemoveAt(existing);
            }
            Page.Children.Insert(i, want);
        }
    }

    /// <summary>Whether a redrawn page's scroll restore waits for its next layout.</summary>
    private bool restorePending;

    /// <summary>Restores the followed line's scroll once the redrawn blocks are laid out and arranged: reading
    /// their places before that would stand them where the last page left them (or nowhere), and the restore
    /// would land wrong. The latest followed line wins where several redraws come.</summary>
    private void RestoreScrollAfterLayout()
    {
        if (restorePending)
        {
            return;
        }
        restorePending = true;
        Page.LayoutUpdated += Restored;

        void Restored(object? sender, EventArgs e)
        {
            Page.LayoutUpdated -= Restored;
            restorePending = false;
            if (followedLine is { } now)
            {
                SyncToLine(now);
            }
        }
    }

    /// <summary>Scrolls so the block holding <paramref name="line"/> (or the last before it) stands at the top,
    /// as the editor's top line asks; kept across redraws, so a redrawn page follows it again.</summary>
    public void SyncToLine(int line)
    {
        followedLine = line;
        Control? chosen = null;
        int chosenLine = int.MinValue;
        foreach (Control child in Page.Children.OfType<Control>())
        {
            if (child.Tag is int blockLine && blockLine <= line && blockLine >= chosenLine)
            {
                (chosen, chosenLine) = (child, blockLine);
            }
        }
        chosen ??= Page.Children.OfType<Control>().FirstOrDefault(c => c.Tag is int);
        if (chosen?.TranslatePoint(new Point(0, 0), Page) is { } at)
        {
            JumpTo(Math.Max(0, at.Y + Page.Margin.Top - 8));
        }
    }

    private void JumpTo(double y)
    {
        jumping = true;
        try
        {
            Jumping?.Invoke(this, EventArgs.Empty);
            scroll.Offset = new Vector(scroll.Offset.X, y);
        }
        finally
        {
            jumping = false;
        }
    }

    /// <summary>The source line of the block at the page's top, where the page's blocks carry lines; null where
    /// they carry none or none is drawn yet.</summary>
    public int? TopLine()
    {
        int? top = null;
        foreach (Control child in Page.Children.OfType<Control>())
        {
            if (child.Tag is not int at)
            {
                continue;
            }
            if (child.TranslatePoint(new Point(0, 0), Page) is not { } point)
            {
                continue;
            }
            if (point.Y + Page.Margin.Top <= scroll.Offset.Y + 8)
            {
                top = at;
            }
            else if (top is null)
            {
                top = at;
            }
        }
        return top;
    }

    protected override void Clear()
    {
        EndDrawings();
        diagrams.Clear();
        drawnPlaced.Clear();
        Page.Children.Clear();
    }

    /// <summary>Scrolls to the heading a <c>#heading</c> link names, as GitHub names its anchor.</summary>
    public void ScrollToHeading(string anchor)
    {
        string slug = Markdown.Slug(anchor.Replace('-', ' '));
        foreach (MarkdownText block in Blocks)
        {
            bool heading = block.Classes.Any(c => c.StartsWith("mdHeading", StringComparison.Ordinal));
            if (heading && (Markdown.Slug(block.Shown) == anchor || Markdown.Slug(block.Shown) == slug))
            {
                if (block.TranslatePoint(new Point(0, 0), Page) is { } at)
                {
                    JumpTo(Math.Max(0, at.Y + Page.Margin.Top - 8));
                }
                return;
            }
        }
    }
}

/// <summary>A Markdown file's preview beside its editor (.md, .markdown).</summary>
public sealed class MarkdownPreview : PagePreview
{
    private protected override IReadOnlyList<Markdown.Block> Read(string text) => Markdown.Parse(text);

    private protected override IReadOnlyList<Markdown.Placed> ReadPlaced(TextDocument document, TextSnapshot text) => Markdown.ReadOf(document, text).Placed;
}
