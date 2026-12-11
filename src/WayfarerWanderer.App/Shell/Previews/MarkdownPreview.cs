// From Passenger 914d39e52 src/Passenger.App/Editors/MarkdownPreview.cs and HtmlPreview.cs, MIT (notices/Passenger/LICENSE):
// a page of the file's blocks drawn whole, drawn again as typing pauses; an HTML file's page read by Markdown.Page.cs and
// drawn the same way, where upstream gives it to the system's web view, so no script of the page ever runs. Taken from
// 72f86ac48: a Markdown page's scroll following the editor's top line, and the editor following the page's scroll back
// (each block kept with the source lines it was read from, for the sync). English literals.
using Avalonia;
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

    /// <summary>The source line the page was last scrolled to follow (the editor's top line), kept across redraws.</summary>
    private int? followedLine;

    /// <summary>The page scrolled: the window follows it back to the editor, where it shows a Markdown file.</summary>
    public event EventHandler? Scrolled;

    protected PagePreview()
    {
        Page = new StackPanel { Classes = { StyleClasses.MdPage } };
        scroll = new ScrollViewer
        {
            Classes = { StyleClasses.MarkdownPreview },
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = Page,
        };
        scroll.ScrollChanged += (_, _) => Scrolled?.Invoke(this, EventArgs.Empty);
        Child = scroll;
    }

    /// <summary>The page's blocks, a control each.</summary>
    public StackPanel Page { get; }

    /// <summary>The page's blocks of words, as drawn, in order.</summary>
    public IEnumerable<MarkdownText> Blocks => Page.GetLogicalDescendants().OfType<MarkdownText>();

    /// <summary>The page's words, a block a line.</summary>
    public string Text => string.Join('\n', Blocks.Select(b => b.Shown));

    /// <summary>The pictures the page draws.</summary>
    public IEnumerable<MarkdownPicture> Pictures => Page.GetLogicalDescendants().OfType<MarkdownPicture>();

    /// <summary>The blocks of a file's text, read off the window's thread.</summary>
    private protected abstract IReadOnlyList<Markdown.Block> Read(string text);

    /// <summary>The blocks with the source lines each was read from, for following the editor's scroll; null
    /// where the page's blocks carry none (an HTML page's).</summary>
    private protected virtual IReadOnlyList<Markdown.Placed>? ReadPlaced(string text) => null;

    /// <summary>What the page says above its blocks, null for nothing.</summary>
    private protected virtual Control? Head(string text) => null;

    protected override async Task DrawAsync(TextSnapshot text, string path, Func<bool> current)
    {
        string written = await BackgroundWork.Run(text.ToString);
        IReadOnlyList<Markdown.Placed>? placed = await BackgroundWork.Run(() => ReadPlaced(written));
        IReadOnlyList<Markdown.Block> blocks = placed?.Select(p => p.Block).ToList() ?? await BackgroundWork.Run(() => Read(written));
        if (!current())
        {
            return;
        }
        MarkdownPage page = new(link => Open(link, ScrollToHeading)) { LocalLinks = true, ImageFile = ImageFile, Load = LoadPicture };
        Page.Children.Clear();
        int first = 0;
        if (Head(written) is { } head)
        {
            Page.Children.Add(head);
            first = 1;
        }
        Markdown.Render(blocks, Page, page);
        if (placed is not null)
        {
            // Each top-level block kept with the source lines it was read from, for the scroll sync.
            for (int i = 0; i < placed.Count && first + i < Page.Children.Count; i++)
            {
                ((Control)Page.Children[first + i]).Tag = placed[i].Line;
            }
        }
        if (followedLine is not null)
        {
            RestoreScrollAfterLayout();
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
            scroll.Offset = new Vector(scroll.Offset.X, Math.Max(0, at.Y + Page.Margin.Top - 8));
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

    protected override void Clear() => Page.Children.Clear();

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
                    scroll.Offset = new Vector(scroll.Offset.X, Math.Max(0, at.Y + Page.Margin.Top - 8));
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

    private protected override IReadOnlyList<Markdown.Placed> ReadPlaced(string text) => Markdown.ParsePlaced(text);
}

/// <summary>An HTML file's page beside its editor (.html, .htm): its text and structure drawn by Wayfarer itself, its
/// scripts and styles never run or applied, which a line over the page says, so a folder not trusted is shown as one
/// trusted is.</summary>
public sealed class HtmlPreview : PagePreview
{
    /// <summary>What the line over the page says.</summary>
    public const string Unstyled = "The page's text and structure: its scripts never run and its styles are not applied.";

    /// <summary>The page's title, null where it gives none.</summary>
    public string? Title { get; private set; }

    private protected override IReadOnlyList<Markdown.Block> Read(string text) => Markdown.HtmlPage(text);

    private protected override Control? Head(string text)
    {
        Title = Markdown.HtmlTitle(text);
        StackPanel head = new() { Spacing = Gaps.Tight };
        if (Title is { } title)
        {
            head.Children.Add(new TextBlock { Classes = { StyleClasses.NotesTitle }, Text = title, TextWrapping = TextWrapping.Wrap });
        }
        head.Children.Add(new TextBlock
        {
            Classes = { StyleClasses.Caption, StyleClasses.Muted },
            Text = Unstyled,
            TextWrapping = TextWrapping.Wrap,
            HorizontalAlignment = HorizontalAlignment.Left,
        });
        return head;
    }
}
