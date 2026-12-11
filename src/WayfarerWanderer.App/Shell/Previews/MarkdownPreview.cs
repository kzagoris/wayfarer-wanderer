// From Passenger 914d39e52 src/Passenger.App/Editors/MarkdownPreview.cs and HtmlPreview.cs, MIT (notices/Passenger/LICENSE):
// a page of the file's blocks drawn whole (MarkdownBlocks' drawing of the blocks in sight alone, and the editor's scroll
// followed both ways, left out), drawn again as typing pauses; an HTML file's page read by Markdown.Page.cs and drawn the
// same way, where upstream gives it to the system's web view, so no script of the page ever runs. English literals.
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

    protected PagePreview()
    {
        Page = new StackPanel { Classes = { StyleClasses.MdPage } };
        scroll = new ScrollViewer
        {
            Classes = { StyleClasses.MarkdownPreview },
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = Page,
        };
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

    /// <summary>What the page says above its blocks, null for nothing.</summary>
    private protected virtual Control? Head(string text) => null;

    protected override async Task DrawAsync(TextSnapshot text, string path, Func<bool> current)
    {
        string written = await BackgroundWork.Run(text.ToString);
        IReadOnlyList<Markdown.Block> blocks = await BackgroundWork.Run(() => Read(written));
        if (!current())
        {
            return;
        }
        MarkdownPage page = new(link => Open(link, ScrollToHeading)) { LocalLinks = true, ImageFile = ImageFile, Load = LoadPicture };
        Page.Children.Clear();
        if (Head(written) is { } head)
        {
            Page.Children.Add(head);
        }
        Markdown.Render(blocks, Page, page);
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
