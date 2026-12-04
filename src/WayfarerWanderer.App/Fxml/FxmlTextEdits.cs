using System.Globalization;
using System.Text;
using Passenger.Text;

namespace WayfarerWanderer.App.Fxml;

/// <summary>A change the designer makes to an FXML text: its edits (in the text's coordinates, sorted, none overlapping,
/// applied as one undo step), where the element it is about has its name once they are made (-1 where none is left),
/// and the words that name it (<c>Drop CheckBox</c>).</summary>
public sealed record FxmlEdit(IReadOnlyList<TextEdit> Edits, int Select, string Words);

/// <summary>How the text the designer writes is laid out: the file's line ending, and the indentation one level in where
/// the file shows none to copy.</summary>
public readonly record struct FxmlEditStyle(string NewLine, string Indent)
{
    public static readonly FxmlEditStyle Default = new("\n", "    ");
}

/// <summary>The designer's edits to an FXML text, each made of the fewest characters it can change so the rest of the
/// file (its comments, its own layout, its imports) stays as written: an attribute set or removed in its start tag, an
/// element inserted among its container's children at the indentation of the lines round it (with the class's
/// <c>&lt;?import?&gt;</c> where none covers it, and a self-closing container opened to hold it), an element deleted with
/// its lines, or moved to another place. Each reads a <see cref="FxmlDocumentModel"/> of the text as it stands and
/// returns null where there is nothing to change or the change cannot be made.</summary>
public static class FxmlTextEdits
{
    /// <summary>The Inspector's name for the <c>&lt;padding&gt;&lt;Insets/&gt;&lt;/padding&gt;</c> property element.</summary>
    public const string Padding = "padding";

    private const string InsetsClass = "javafx.geometry.Insets";

    private const string FxNamespace = "http://javafx.com/fxml/1";

    /// <summary>Sets an attribute in an element's start tag: its value replaced inside its own quotes, or the attribute
    /// added after the last one; null where it already holds the value. An <c>fx:</c> attribute brings the root's
    /// <c>xmlns:fx</c> where nothing round the element declares it, and a parent's constraint (<c>VBox.vgrow</c>) its
    /// class's <c>&lt;?import?&gt;</c> where the parent is written by its full name and nothing imports the short one, so
    /// <c>FXMLLoader</c> can read what is written.</summary>
    public static FxmlEdit? SetAttribute(FxmlDocumentModel model, FxmlNode node, string name, string value, FxmlEditStyle? style = null)
    {
        string text = model.Text;
        FxmlElement element = node.Element;
        FxmlAttribute? attribute = element.Attributes.FirstOrDefault(a => a.Name == name);
        string? declared = name.StartsWith("fx:", StringComparison.Ordinal) && !DeclaresFx(node) && model.Root is not null
            ? $" xmlns:fx=\"{FxNamespace}\"" : null;
        List<TextEdit> edits = [];
        if (attribute is { ValueStart: >= 0 })
        {
            char quote = text[attribute.ValueStart - 1];
            int close = attribute.End > attribute.ValueStart && attribute.End <= text.Length && text[attribute.End - 1] == quote ? attribute.End - 1 : attribute.End;
            if (Unescape(attribute.Value) == value)
            {
                return null;
            }
            edits.Add(new TextEdit(attribute.ValueStart, close - attribute.ValueStart, Escape(value, quote)));
        }
        else if (attribute is not null)
        {
            edits.Add(new TextEdit(attribute.Start, attribute.End - attribute.Start, $"{name}=\"{Escape(value)}\""));
        }
        else
        {
            int at = AfterAttributes(element);
            // On the root, the namespace goes in the same insertion, before the attribute that needs it.
            bool together = declared is not null && node == model.Root;
            edits.Add(new TextEdit(at, 0, (together ? declared : null) + $" {name}=\"{Escape(value)}\""));
            if (together)
            {
                declared = null;
            }
        }
        if (declared is not null)
        {
            edits.Add(new TextEdit(AfterAttributes(model.Root!.Element), 0, declared));
        }
        if (OwnerImport(model, node, name) is { } owner && ImportEdit(model, owner, style ?? FxmlEditStyle.Default) is { } import)
        {
            edits.Add(import);
        }
        return Made(edits, null, 0, $"Set {name}", node.NameStart);
    }

    /// <summary>Removes an attribute from an element's start tag with the space before it, or the line it has to itself;
    /// null where the tag has none of that name.</summary>
    public static FxmlEdit? RemoveAttribute(FxmlDocumentModel model, FxmlNode node, string name)
    {
        string text = model.Text;
        if (node.Element.Attributes.FirstOrDefault(a => a.Name == name) is not { } attribute)
        {
            return null;
        }
        int start = attribute.Start;
        while (start > 0 && text[start - 1] is ' ' or '\t')
        {
            start--;
        }
        if (start > 0 && text[start - 1] == '\n')
        {
            // On a line of its own: the line break before it goes with it, and the tag goes on from the line before.
            start--;
            if (start > 0 && text[start - 1] == '\r')
            {
                start--;
            }
        }
        return new FxmlEdit([new TextEdit(start, attribute.End - start, string.Empty)], node.NameStart, $"Remove {name}");
    }

    /// <summary>Inserts a palette entry's element as a container's child at a place among its children (a BorderPane's
    /// first empty region, whatever the place), on a line of its own at its siblings' indentation, with its class's
    /// <c>&lt;?import?&gt;</c> after the last import where none covers it; null where the container takes no child there.</summary>
    public static FxmlEdit? InsertChild(FxmlDocumentModel model, FxmlNode container, int index, FxmlPaletteEntry entry, FxmlEditStyle style)
    {
        if (SpotIn(model, container, index, style) is not { } spot)
        {
            return null;
        }
        List<TextEdit> edits = [];
        if (ImportEdit(model, entry.Import, style) is { } import)
        {
            edits.Add(import);
        }
        string[] lines = spot.Region is { } region ? [$"<{region}>", style.Indent + entry.Snippet, $"</{region}>"] : [entry.Snippet];
        (TextEdit insert, int local) = spot.Insert(lines, style, "<" + entry.Name);
        edits.Add(insert);
        return Made(edits, insert, local, $"Drop {entry.Name}");
    }

    /// <summary>Deletes an element with the lines it has to itself (and a BorderPane region it alone filled); null for the
    /// root, which the view cannot be without.</summary>
    public static FxmlEdit? DeleteNode(FxmlDocumentModel model, FxmlNode node)
    {
        if (node.Parent is null)
        {
            return null;
        }
        TextRange gone = Taken(model, node);
        return new FxmlEdit([new TextEdit(gone.Start, gone.Length, string.Empty)], -1, $"Delete {node.Name}");
    }

    /// <summary>Moves an element, its text kept and its lines indented again, to a place among another container's
    /// children (or its own); null where it would land inside itself, the container takes no child, or it is already
    /// there.</summary>
    public static FxmlEdit? MoveNode(FxmlDocumentModel model, FxmlNode node, FxmlNode target, int index, FxmlEditStyle style)
    {
        if (node.Parent is null || target.IsWithin(node))
        {
            return null;
        }
        if (target == node.Parent && target.Holds == FxmlHolds.Children && (index == node.Place || index == node.Place + 1))
        {
            return null;
        }
        if (SpotIn(model, target, index, style) is not { } spot)
        {
            return null;
        }
        TextRange gone = Taken(model, node);
        if ((spot.At > gone.Start && spot.At < gone.End) || (spot.Length > 0 && spot.At < gone.End && gone.Start < spot.At + spot.Length))
        {
            return null;
        }
        string[] own = Reindented(model.Text, node.Element);
        string[] lines = spot.Region is { } region ? [$"<{region}>", .. own.Select(l => style.Indent + l), $"</{region}>"] : own;
        (TextEdit insert, int local) = spot.Insert(lines, style, "<" + node.Name);
        return Made([insert, new TextEdit(gone.Start, gone.Length, string.Empty)], insert, local, $"Move {node.Name}");
    }

    /// <summary>Sets an element's padding, written as its <c>&lt;padding&gt;&lt;Insets …/&gt;&lt;/padding&gt;</c> property
    /// element (one length for all four sides, two for top and bottom then the sides, or four from the top round), or
    /// removes it for an empty value; null where nothing changes or the value is no padding.</summary>
    public static FxmlEdit? SetPadding(FxmlDocumentModel model, FxmlNode node, string value, FxmlEditStyle style)
    {
        if (node.Attribute(Padding) is not null)
        {
            return null;
        }
        FxmlElement? existing = model.PropertiesOf(node).FirstOrDefault(e => e.Name == Padding);
        if (value.Trim().Length == 0)
        {
            if (existing is null)
            {
                return null;
            }
            TextRange gone = WithLines(model.Text, existing.Whole);
            return new FxmlEdit([new TextEdit(gone.Start, gone.Length, string.Empty)], node.NameStart, "Remove padding");
        }
        if (Insets(value) is not { } insets)
        {
            return null;
        }
        if (PaddingOf(model, node) == Said(insets))
        {
            return null;
        }
        string written = $"<{Padding}>{InsetsElement(insets)}</{Padding}>";
        List<TextEdit> edits = [];
        if (ImportEdit(model, InsetsClass, style) is { } import)
        {
            edits.Add(import);
        }
        if (existing is not null)
        {
            edits.Add(new TextEdit(existing.Start, existing.End - existing.Start, written));
            return Made(edits, null, 0, "Set padding", node.NameStart);
        }
        if (SpotAmong(model.Text, node.Element, [.. model.ContentOf(node.Element)], 0, style, null) is not { } spot)
        {
            return null;
        }
        (TextEdit insert, _) = spot.Insert([written], style, "<");
        edits.Add(insert);
        return Made(edits, null, 0, "Set padding", node.NameStart);
    }

    /// <summary>An element's padding as the Inspector shows it (<c>12</c>, <c>8 16</c>, <c>16 18 18 18</c>), or an empty
    /// string for none.</summary>
    public static string PaddingOf(FxmlDocumentModel model, FxmlNode node)
    {
        if (node.Attribute(Padding) is { } attribute)
        {
            return $"set by {attribute}";
        }
        if (model.PropertiesOf(node).FirstOrDefault(e => e.Name == Padding) is not { } padding
            || model.ContentOf(padding).FirstOrDefault(e => e.Name is "Insets" or "javafx.geometry.Insets") is not { } insets)
        {
            return string.Empty;
        }
        if (insets.Attribute("topRightBottomLeft") is { } all)
        {
            return all.Trim();
        }
        string Side(string name) => insets.Attribute(name)?.Trim() is { Length: > 0 } side ? side : "0";
        return Said([Side("top"), Side("right"), Side("bottom"), Side("left")]);
    }

    /// <summary>A value as an attribute writes it between quotes of a kind.</summary>
    public static string Escape(string value, char quote = '"')
    {
        StringBuilder written = new(value.Length);
        foreach (char c in value)
        {
            written.Append(c switch
            {
                '&' => "&amp;",
                '<' => "&lt;",
                '"' when quote == '"' => "&quot;",
                '\'' when quote == '\'' => "&apos;",
                '\n' => "&#10;",
                _ => c.ToString(),
            });
        }
        return written.ToString();
    }

    /// <summary>A value as written with its entities read.</summary>
    public static string Unescape(string written) =>
        !written.Contains('&', StringComparison.Ordinal) ? written : written
            .Replace("&lt;", "<", StringComparison.Ordinal)
            .Replace("&gt;", ">", StringComparison.Ordinal)
            .Replace("&quot;", "\"", StringComparison.Ordinal)
            .Replace("&apos;", "'", StringComparison.Ordinal)
            .Replace("&#10;", "\n", StringComparison.Ordinal)
            .Replace("&amp;", "&", StringComparison.Ordinal);

    /// <summary>Where an attribute added to a start tag goes: after its last attribute, else after its name.</summary>
    private static int AfterAttributes(FxmlElement element) =>
        element.Attributes.Count > 0 ? element.Attributes[^1].End : element.NameStart + element.Name.Length;

    /// <summary>Whether the element or an object round it declares the <c>fx</c> prefix.</summary>
    private static bool DeclaresFx(FxmlNode node)
    {
        for (FxmlNode? at = node; at is not null; at = at.Parent)
        {
            if (at.Element.Attribute("xmlns:fx") is not null)
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>The class a parent's constraint (<c>VBox.vgrow</c>) names, where the parent is written by its full name
    /// (<c>&lt;javafx.scene.layout.VBox&gt;</c>) and so the short name may be imported by nothing; else null.</summary>
    private static string? OwnerImport(FxmlDocumentModel model, FxmlNode node, string name)
    {
        int dot = name.LastIndexOf('.');
        if (dot <= 0 || name.Contains(':', StringComparison.Ordinal) || node.Parent?.ClassName is not { } parent)
        {
            return null;
        }
        string owner = name[..dot];
        return !owner.Contains('.', StringComparison.Ordinal) && parent.Contains('.', StringComparison.Ordinal)
            && parent[(parent.LastIndexOf('.') + 1)..] == owner && !model.Imported(parent) ? parent : null;
    }

    /// <summary>The edits sorted (an insertion before a deletion at the same place, as the document takes them), with where
    /// the inserted element's name ends up once all are made.</summary>
    private static FxmlEdit Made(List<TextEdit> edits, TextEdit? insert, int local, string words, int fixedSelect = -1)
    {
        TextEdit[] sorted = [.. edits.OrderBy(e => e.Start).ThenBy(e => e.Length)];
        if (insert is not { } inserted)
        {
            int shifted = fixedSelect;
            foreach (TextEdit edit in sorted.Where(e => e.Start < fixedSelect))
            {
                shifted += edit.Text.Length - edit.Length;
            }
            return new FxmlEdit(sorted, shifted, words);
        }
        int select = inserted.Start + local;
        foreach (TextEdit edit in sorted.Where(e => e != inserted && e.Start <= inserted.Start && (e.Start < inserted.Start || e.Length == 0)))
        {
            select += edit.Text.Length - edit.Length;
        }
        return new FxmlEdit(sorted, select, words);
    }

    /// <summary>The class's <c>&lt;?import?&gt;</c> after the last import (else after the XML declaration, else at the
    /// top), or null where one covers it already.</summary>
    private static TextEdit? ImportEdit(FxmlDocumentModel model, string className, FxmlEditStyle style)
    {
        if (model.Imported(className))
        {
            return null;
        }
        string import = $"<?import {className}?>";
        IReadOnlyList<(string Name, TextRange At)> imports = model.Imports;
        if (imports.Count > 0)
        {
            return new TextEdit(imports[^1].At.End, 0, style.NewLine + import);
        }
        string text = model.Text;
        int declaration = text.IndexOf("<?xml", StringComparison.Ordinal);
        if (declaration >= 0 && text.IndexOf("?>", declaration, StringComparison.Ordinal) is var end and >= 0
            && (model.Root is null || end < model.Root.Element.Start))
        {
            return new TextEdit(end + 2, 0, style.NewLine + import);
        }
        return new TextEdit(0, 0, import + style.NewLine);
    }

    /// <summary>Where a container takes a child at a place: among its children (inside its <c>&lt;children&gt;</c> where
    /// it writes one), or for a BorderPane in its first empty region, wrapped in that region's element.</summary>
    private static Spot? SpotIn(FxmlDocumentModel model, FxmlNode container, int index, FxmlEditStyle style)
    {
        switch (container.Holds)
        {
            case FxmlHolds.Children:
                FxmlElement holder = model.PropertiesOf(container).FirstOrDefault(e => e.Name == "children") ?? container.Element;
                List<FxmlElement> children = [.. container.Children.Select(c => c.Element)];
                return SpotAmong(model.Text, holder, children, Math.Clamp(index, 0, children.Count), style, null);
            case FxmlHolds.Regions:
                if (model.FirstEmptyRegion(container) is not { } empty)
                {
                    return null;
                }
                List<FxmlElement> regions = [.. model.PropertiesOf(container)];
                if (regions.FirstOrDefault(e => e.Name == empty) is { } written)
                {
                    // Written but empty (<center/>, <center></center>): the child goes inside it.
                    return SpotAmong(model.Text, written, [], 0, style, null);
                }
                return SpotAmong(model.Text, container.Element, regions, regions.Count, style, empty);
            default:
                return null;
        }
    }

    /// <summary>Where an element takes new content at a place among the elements written inside it: on a line of its own
    /// before the one at that place, after the last, inside it before its end tag, or with its self-closing tag opened.</summary>
    private static Spot? SpotAmong(string text, FxmlElement holder, IReadOnlyList<FxmlElement> content, int index, FxmlEditStyle style, string? region)
    {
        string holderIndent = IndentOf(text, holder.Start);
        if (content.Count > 0)
        {
            string indent = IsLineLead(text, content[0].Start) ? IndentOf(text, content[0].Start) : holderIndent + style.Indent;
            if (index < content.Count)
            {
                int before = content[index].Start;
                return IsLineLead(text, before)
                    ? new Spot(LineStart(text, before), 0, indent, style.NewLine, indent, region)
                    : new Spot(before, 0, string.Empty, " ", indent, region);
            }
            return new Spot(content[^1].End, 0, style.NewLine + indent, string.Empty, indent, region);
        }
        string inner = holderIndent + style.Indent;
        if (holder.SelfClosing)
        {
            int close = holder.StartTagEnd - 2;
            int from = close;
            while (from > holder.NameStart && text[from - 1] is ' ' or '\t' or '\r' or '\n')
            {
                from--;
            }
            return new Spot(from, holder.StartTagEnd - from, ">" + style.NewLine + inner, style.NewLine + holderIndent + $"</{holder.Name}>", inner, region);
        }
        int endTag = holder.EndTagStart;
        if (endTag < 0 || endTag >= text.Length || string.CompareOrdinal(text, endTag, "</" + holder.Name, 0, holder.Name.Length + 2) != 0)
        {
            // Not closed yet: half typed, so nothing goes in.
            return null;
        }
        return IsLineLead(text, endTag) && LineStart(text, endTag) >= holder.StartTagEnd
            ? new Spot(LineStart(text, endTag), 0, inner, style.NewLine, inner, region)
            : new Spot(endTag, 0, style.NewLine + inner, style.NewLine + holderIndent, inner, region);
    }

    /// <summary>What deleting or moving a node takes out: its element, or the BorderPane region it alone fills (holding
    /// nothing else, not even a comment, which stays where it was written), with the lines it has to itself.</summary>
    private static TextRange Taken(FxmlDocumentModel model, FxmlNode node)
    {
        TextRange range = node.Element.Whole;
        if (node.Slot is { } slot && slot.Name != "children" && model.ContentOf(slot).Count() == 1 && HoldsOnly(model.Text, slot, range))
        {
            range = slot.Whole;
        }
        return WithLines(model.Text, range);
    }

    /// <summary>Whether a property element holds nothing but one range and white space.</summary>
    private static bool HoldsOnly(string text, FxmlElement holder, TextRange range)
    {
        if (holder.SelfClosing || holder.EndTagStart < holder.StartTagEnd)
        {
            return false;
        }
        return string.IsNullOrWhiteSpace(text[holder.StartTagEnd..range.Start]) && string.IsNullOrWhiteSpace(text[range.End..holder.EndTagStart]);
    }

    /// <summary>A range grown to the whole lines it has to itself, with the line break after them.</summary>
    private static TextRange WithLines(string text, TextRange range)
    {
        int start = range.Start;
        int end = range.End;
        if (!IsLineLead(text, start))
        {
            return range;
        }
        int after = end;
        while (after < text.Length && text[after] is ' ' or '\t' or '\r')
        {
            after++;
        }
        if (after < text.Length && text[after] != '\n')
        {
            return range;
        }
        return TextRange.FromBounds(LineStart(text, start), Math.Min(text.Length, after + 1));
    }

    /// <summary>An element's lines, the indentation of the line it starts on taken off each after the first.</summary>
    private static string[] Reindented(string text, FxmlElement element)
    {
        string own = IsLineLead(text, element.Start) ? IndentOf(text, element.Start) : string.Empty;
        string[] lines = text[element.Start..element.End].Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i].TrimEnd('\r');
            lines[i] = i > 0 && line.StartsWith(own, StringComparison.Ordinal) ? line[own.Length..] : line;
        }
        return lines;
    }

    private static double[]? Insets(string value)
    {
        string[] parts = value.Split([' ', ',', '\t'], StringSplitOptions.RemoveEmptyEntries);
        double[] read = new double[parts.Length];
        for (int i = 0; i < parts.Length; i++)
        {
            if (!double.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out read[i]) || read[i] < 0)
            {
                return null;
            }
        }
        return read.Length switch
        {
            1 => [read[0], read[0], read[0], read[0]],
            2 => [read[0], read[1], read[0], read[1]],
            3 => [read[0], read[1], read[2], read[1]],
            4 => read,
            _ => null,
        };
    }

    private static string InsetsElement(double[] sides) =>
        sides.Distinct().Count() == 1
            ? $"<Insets topRightBottomLeft=\"{Number(sides[0])}\"/>"
            : $"<Insets top=\"{Number(sides[0])}\" right=\"{Number(sides[1])}\" bottom=\"{Number(sides[2])}\" left=\"{Number(sides[3])}\"/>";

    private static string Said(double[] sides) => Said([.. sides.Select(Number)]);

    /// <summary>Four sides in as few lengths as say them.</summary>
    private static string Said(string[] sides) =>
        sides.Distinct().Count() == 1 ? sides[0]
        : sides[0] == sides[2] && sides[1] == sides[3] ? $"{sides[0]} {sides[1]}"
        : string.Join(' ', sides);

    private static string Number(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    private static int LineStart(string text, int at) => at <= 0 ? 0 : text.LastIndexOf('\n', at - 1) + 1;

    /// <summary>Whether only spaces and tabs come before an offset on its line.</summary>
    private static bool IsLineLead(string text, int at)
    {
        for (int i = at - 1; i >= 0; i--)
        {
            if (text[i] == '\n')
            {
                return true;
            }
            if (text[i] is not (' ' or '\t'))
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>The spaces and tabs a line starts with.</summary>
    private static string IndentOf(string text, int at)
    {
        int start = LineStart(text, at);
        int end = start;
        while (end < text.Length && text[end] is ' ' or '\t')
        {
            end++;
        }
        return text[start..end];
    }

    /// <summary>A place new lines go: the text before them (a line break and indentation, or a self-closing tag's
    /// <c>/&gt;</c> opened), the text after, the indentation of every line after the first, and the BorderPane region the
    /// lines are wrapped in, if any.</summary>
    private sealed record Spot(int At, int Length, string Before, string After, string Indent, string? Region)
    {
        /// <summary>The edit putting lines here, and where in its text the first of <paramref name="find"/> is (+1, its name).</summary>
        public (TextEdit Edit, int Local) Insert(string[] lines, FxmlEditStyle style, string find)
        {
            string body = string.Join(style.NewLine + Indent, lines);
            string inserted = Before + body + After;
            int found = inserted.IndexOf(find, Before.Length, StringComparison.Ordinal);
            return (new TextEdit(At, Length, inserted), (found < 0 ? Before.Length : found) + 1);
        }
    }
}
