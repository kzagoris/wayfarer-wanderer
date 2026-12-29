using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;

namespace WayfarerWanderer.App.Shell.Previews;

/// <summary>An HTML file's page read into Markdown's blocks, which Markdown.Drawing.cs draws: Wayfarer's own reading of a
/// whole page with the reader of a README's HTML (Markdown.Html.cs), shown where the system's web view does not show the page
/// (<see cref="HtmlPreview"/> says when). Its text and structure alone: headings, paragraphs, lists, tables, preformatted code, quotes, rules,
/// links and pictures, the containers round them (a <c>section</c>, a <c>nav</c>) passed through; a tag read neither way
/// is its words. Nothing the page names is run or fetched: its <c>script</c>, <c>style</c>, <c>head</c>, <c>template</c>,
/// <c>noscript</c> and inline <c>svg</c> are left out unread, and a picture is drawn only from a file of the open folder,
/// as a Markdown file's preview draws one.</summary>
internal static partial class Markdown
{
    /// <summary>The containers a page's blocks are passed through, as a <c>div</c>.</summary>
    private static readonly HashSet<string> PageContainers = new(StringComparer.Ordinal)
    {
        "html", "body", "main", "section", "article", "header", "footer", "nav", "aside", "form", "figure", "figcaption",
        "center", "address", "fieldset", "dl", "dd", "dt", "hgroup", "search", "dialog", "legend", "caption",
    };

    /// <summary>The page's blocks: its body's, what it runs and how it is styled left out.</summary>
    public static IReadOnlyList<Block> HtmlPage(string html) => PageBlocks(HtmlNodes(Unrun(html)), 0);

    /// <summary>The page's <c>title</c>, its words, or null where it gives none.</summary>
    public static string? HtmlTitle(string html)
    {
        Match title = PageTitle().Match(html);
        return title.Success && Collapsed(WebUtility.HtmlDecode(title.Groups[1].Value)).Trim() is { Length: > 0 } words ? words : null;
    }

    /// <summary>The page with the elements read for no words cut whole (a doctype, a processing instruction, the
    /// <c>head</c>, every <c>script</c>, <c>style</c>, <c>template</c>, <c>noscript</c> and inline <c>svg</c>), so no tag
    /// written in a script's text is taken for the page's.</summary>
    private static string Unrun(string html) => Unread().Replace(Declarations().Replace(html, string.Empty), string.Empty);

    /// <summary>Nodes of a page as blocks: those of a README's HTML (Markdown.Html.cs) and a page's lists, tables, code,
    /// quotes and containers, the words between them a paragraph's.</summary>
    private static List<Block> PageBlocks(IReadOnlyList<HtmlNode> nodes, int depth)
    {
        List<Block> blocks = [];
        List<Inline> words = [];
        bool deeper = depth < DeepestNesting && RuntimeHelpers.TryEnsureSufficientExecutionStack();
        Walk(nodes);
        Flush();
        return blocks;

        void Walk(IReadOnlyList<HtmlNode> walked)
        {
            foreach (HtmlNode node in walked)
            {
                if (node is HtmlStray)
                {
                    continue;
                }
                if (node is not HtmlElement element)
                {
                    words.AddRange(PageWords([node]));
                    continue;
                }
                switch (element.Name)
                {
                    case "p":
                        Flush();
                        if (Trimmed(PageWords(element.Children)) is { Count: > 0 } said)
                        {
                            blocks.Add(new Phrase(said, AlignOf(element)));
                        }
                        break;
                    case "h1" or "h2" or "h3" or "h4" or "h5" or "h6":
                        Flush();
                        blocks.Add(new Phrase(Trimmed(PageWords(element.Children)), AlignOf(element), element.Name[1] - '0'));
                        break;
                    case "hr":
                        Flush();
                        blocks.Add(new Rule());
                        break;
                    case "pre":
                        Flush();
                        blocks.Add(new Code(WebUtility.HtmlDecode(TextOf(element)).Trim('\n'), CodeInfo(element)));
                        break;
                    case "ul" or "ol" when deeper:
                        Flush();
                        blocks.Add(ListOf(element, depth));
                        break;
                    case "blockquote" when deeper:
                        Flush();
                        blocks.Add(new Quote(PageBlocks(element.Children, depth + 1)));
                        break;
                    case "table":
                        Flush();
                        if (TableOf(element) is { } table)
                        {
                            blocks.Add(table);
                        }
                        break;
                    case "details" when deeper:
                        Flush();
                        HtmlElement? summary = element.Children.OfType<HtmlElement>().FirstOrDefault(e => e.Name == "summary");
                        IReadOnlyList<Inline> title = summary is null ? [new Words("Details")] : Trimmed(PageWords(summary.Children));
                        blocks.Add(new Details(title, PageBlocks([.. element.Children.Where(c => c != summary)], depth + 1), element.Attributes.ContainsKey("open")));
                        break;
                    case "div" or "li" when deeper:
                    case var container when PageContainers.Contains(container) && deeper:
                        Flush();
                        List<Block> held = PageBlocks(element.Children, depth + 1);
                        if (AlignOf(element) is { } aligned && held.Count > 0)
                        {
                            blocks.Add(new Division(held, aligned));
                        }
                        else
                        {
                            blocks.AddRange(held);
                        }
                        break;
                    default:
                        words.AddRange(PageWords([element]));
                        break;
                }
            }
        }

        void Flush()
        {
            IReadOnlyList<Inline> said = Trimmed(words);
            if (said.Count > 0)
            {
                blocks.Add(new Phrase(said));
            }
            words.Clear();
        }
    }

    /// <summary>A <c>ul</c> or <c>ol</c>: each <c>li</c> an item of its blocks, an <c>ol</c> numbered from its <c>start</c>.</summary>
    private static Listing ListOf(HtmlElement list, int depth)
    {
        List<IReadOnlyList<Block>> items = [];
        foreach (HtmlElement item in list.Children.OfType<HtmlElement>().Where(e => e.Name == "li"))
        {
            items.Add(PageBlocks(item.Children, depth + 1));
        }
        int start = list.Attributes.TryGetValue("start", out string? from) && int.TryParse(from, out int first) ? first : 1;
        return new Listing(list.Name == "ol", start, items);
    }

    /// <summary>A <c>table</c>'s rows (those of its <c>thead</c>, <c>tbody</c> and <c>tfoot</c> too), the first its header,
    /// each cell's words as Markdown writes them; null for one with no cell.</summary>
    private static Table? TableOf(HtmlElement table)
    {
        List<IReadOnlyList<string>> rows = [];
        foreach (HtmlElement row in Rows(table.Children))
        {
            rows.Add([.. row.Children.OfType<HtmlElement>().Where(c => c.Name is "td" or "th").Select(c => Escaped(Plain(Trimmed(PageWords(c.Children)))))]);
        }
        int columns = rows.Count == 0 ? 0 : rows.Max(r => r.Count);
        if (columns == 0)
        {
            return null;
        }
        return new Table([.. Enumerable.Repeat<Align?>(null, columns)], rows[0], rows.Skip(1).ToList());

        static IEnumerable<HtmlElement> Rows(IEnumerable<HtmlNode> nodes)
        {
            foreach (HtmlElement element in nodes.OfType<HtmlElement>())
            {
                if (element.Name == "tr")
                {
                    yield return element;
                }
                else if (element.Name is "thead" or "tbody" or "tfoot")
                {
                    foreach (HtmlElement row in element.Children.OfType<HtmlElement>().Where(e => e.Name == "tr"))
                    {
                        yield return row;
                    }
                }
            }
        }
    }

    /// <summary>A <c>pre</c>'s language, as a <c>code</c> inside it names it (<c>class="language-java"</c>), empty for none.</summary>
    private static string CodeInfo(HtmlElement pre)
    {
        HtmlElement? code = pre.Children.OfType<HtmlElement>().FirstOrDefault(e => e.Name == "code");
        string classes = (code ?? pre).Attributes.GetValueOrDefault("class", "");
        return classes.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault(c => c.StartsWith("language-", StringComparison.Ordinal))?["language-".Length..] ?? "";
    }

    /// <summary>A page's nodes as words: text with its references decoded and its white space a space, the tags read in
    /// words as what they are, and every other tag its words alone (a <c>span</c>'s, a <c>label</c>'s).</summary>
    private static List<Inline> PageWords(IReadOnlyList<HtmlNode> nodes)
    {
        List<Inline> parts = [];
        foreach (HtmlNode node in nodes)
        {
            switch (node)
            {
                case HtmlText text:
                    parts.Add(new Words(Collapsed(WebUtility.HtmlDecode(text.Written))));
                    break;
                case HtmlElement { Name: "img" } img:
                    if (ImageOf(img, null, null) is { } image)
                    {
                        parts.Add(image);
                    }
                    break;
                case HtmlElement { Name: "picture" } picture:
                    if (PictureOf(picture) is { } pictured)
                    {
                        parts.Add(pictured);
                    }
                    break;
                case HtmlElement { Name: "br" }:
                    parts.Add(new Break());
                    break;
                case HtmlElement { Name: "input" or "select" or "textarea" or "iframe" or "object" or "embed" or "video" or "audio" or "canvas" }:
                    break;
                case HtmlElement element when WordTags.Contains(element.Name):
                    parts.AddRange(Element(element, PageWords(element.Children)));
                    break;
                case HtmlElement other:
                    parts.AddRange(PageWords(other.Children));
                    break;
            }
        }
        return parts;
    }

    /// <summary>Words as Markdown writes them in a table's cell, each of its marks kept as written.</summary>
    private static string Escaped(string words)
    {
        StringBuilder written = new(words.Length);
        foreach (char c in words)
        {
            if (c is '\\' or '*' or '_' or '`' or '[' or ']' or '<' or '>' or '|' or '!' or '&' or '~')
            {
                written.Append('\\');
            }
            written.Append(c);
        }
        return written.ToString();
    }

    [GeneratedRegex(@"<!DOCTYPE[^>]*>|<\?[^>]*\?>", RegexOptions.IgnoreCase)]
    private static partial Regex Declarations();

    [GeneratedRegex(@"<(head|script|style|template|noscript|svg)\b[^>]*>.*?</\1\s*>|<(script|style|template|noscript|svg)\b[^>]*/>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex Unread();

    [GeneratedRegex(@"<title\b[^>]*>(.*?)</title\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex PageTitle();
}
