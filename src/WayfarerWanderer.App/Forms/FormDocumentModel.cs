using System.Globalization;
using System.Net;
using Passenger.Text;
using WayfarerWanderer.App.Fxml;

namespace WayfarerWanderer.App.Forms;

/// <summary>What an element of an IntelliJ GUI form is: the <c>&lt;form&gt;</c> itself, a container (<c>&lt;grid&gt;</c>,
/// <c>&lt;xy&gt;</c>, <c>&lt;scrollpane&gt;</c>, <c>&lt;tabbedpane&gt;</c>, <c>&lt;splitpane&gt;</c>, <c>&lt;toolbar&gt;</c>), a
/// component, a spacer, or a nested form.</summary>
public enum FormNodeKind
{
    Form,
    Grid,
    Xy,
    ScrollPane,
    TabbedPane,
    SplitPane,
    ToolBar,
    Component,
    HSpacer,
    VSpacer,
    NestedForm,
}

/// <summary>Where an element of a form's text is: its start tag's <c>&lt;</c>, its name, past its start tag, and its end
/// (past its end tag, or the text's end for one not closed yet); and the line and column of its <c>&lt;</c>, from 1.</summary>
public sealed record FormSpan(int Start, int NameStart, int StartTagEnd, int End, int Line, int Column)
{
    /// <summary>The whole element, its start tag to its end tag.</summary>
    public TextRange Whole => TextRange.FromBounds(Start, End);

    /// <summary>Its start tag.</summary>
    public TextRange StartTag => TextRange.FromBounds(Start, StartTagEnd);
}

/// <summary>An attribute of a form's element: its name, its value with XML's entities read (<c>&amp;quot;</c> as
/// <c>"</c>), where its name starts, where its value starts inside the quotes (-1 for one given none) and where it ends.</summary>
public sealed record FormAttribute(string Name, string Value, int Start, int ValueStart, int End);

/// <summary>A size of a component's constraints (<c>&lt;preferred-size width="150" height="-1"/&gt;</c>); -1 for a side not set.</summary>
public sealed record FormSize(int Width, int Height);

/// <summary>A container's inner margin (<c>&lt;margin top left bottom right/&gt;</c>).</summary>
public sealed record FormMargin(int Top, int Left, int Bottom, int Right);

/// <summary>A container's border (<c>&lt;border type="etched" title="Login"/&gt;</c>), with its attributes as written.</summary>
public sealed record FormBorder(string Type, string? Title, IReadOnlyList<FormAttribute> Attributes, FormSpan Span);

/// <summary>One of a component's constraints, by the element it is written as: <c>grid</c> (GridLayoutManager's row,
/// column, spans, size policies, anchor, fill and indent, with its minimum, preferred and maximum sizes), <c>xy</c>
/// (the root's place and design size, or a place in an XY layout), <c>tabbedpane</c> (a tab's title), <c>splitpane</c> (a
/// side), <c>card</c>, <c>gridbag</c> or <c>forms</c>.</summary>
public sealed record FormConstraint(string Kind, IReadOnlyList<FormAttribute> Attributes, FormSpan Span)
{
    public FormSize? MinimumSize { get; init; }

    public FormSize? PreferredSize { get; init; }

    public FormSize? MaximumSize { get; init; }

    /// <summary>An attribute's value, or null.</summary>
    public string? Attribute(string name) => Attributes.FirstOrDefault(a => a.Name == name)?.Value;

    /// <summary>An attribute's value as a whole number, or null where it is not one.</summary>
    public int? Number(string name) => FormNode.Number(Attribute(name));
}

/// <summary>A component's constraints (<c>&lt;constraints&gt;</c>): the BorderLayout region written on the element itself
/// (<c>border-constraint="North"</c>), and each constraint inside it.</summary>
public sealed record FormConstraints(string? BorderConstraint, IReadOnlyList<FormConstraint> Items, FormSpan Span)
{
    /// <summary>The GridLayoutManager cell, or null.</summary>
    public FormConstraint? Grid => Of("grid");

    /// <summary>The place in an XY layout, or the root's design size.</summary>
    public FormConstraint? Xy => Of("xy");

    public int? Row => Grid?.Number("row");

    public int? Column => Grid?.Number("column");

    public int? RowSpan => Grid?.Number("row-span");

    public int? ColumnSpan => Grid?.Number("col-span");

    /// <summary>A constraint by the element it is written as, or null.</summary>
    public FormConstraint? Of(string kind) => Items.FirstOrDefault(c => c.Kind == kind);
}

/// <summary>A property of a component (<c>&lt;properties&gt;</c>'s child): its name, its <c>value</c> (null for one written
/// otherwise, a font or a bundle's key), its attributes, the items of a <c>model</c>
/// (<c>&lt;model&gt;&lt;item value="…"/&gt;&lt;/model&gt;</c>) and where it is.</summary>
public sealed record FormProperty(string Name, string? Value, IReadOnlyList<FormAttribute> Attributes, IReadOnlyList<string> Items, FormSpan Span)
{
    /// <summary>The property in one line: its value, its items, else its attributes.</summary>
    public string Shown => Value ?? (Items.Count > 0
        ? string.Join(", ", Items)
        : string.Join(" ", Attributes.Select(a => $"{a.Name}={a.Value}")));
}

/// <summary>An element of a form that makes something (<see cref="FormNodeKind"/>), as the text was read: where it is, its
/// <c>id</c>, class (a container's standard class where it names none), <c>binding</c> and <c>custom-create</c>; a
/// container's layout manager and grid (<c>row-count</c>, <c>column-count</c>, gaps, same sizes, margin, border); its
/// constraints and properties; and the nodes inside it. The <c>&lt;form&gt;</c> is a node too, its class the bound
/// class.</summary>
public sealed class FormNode
{
    private readonly List<FormNode> children = [];

    internal FormNode(FormNodeKind kind, string element, FormSpan span, IReadOnlyList<FormAttribute> attributes, FormNode? parent)
    {
        Kind = kind;
        Element = element;
        Span = span;
        Attributes = attributes;
        Parent = parent;
        Depth = parent is null ? 0 : parent.Depth + 1;
        Place = parent?.children.Count ?? 0;
        parent?.children.Add(this);
    }

    public FormNodeKind Kind { get; }

    /// <summary>The element's name as written (<c>component</c>, <c>grid</c>).</summary>
    public string Element { get; }

    public FormSpan Span { get; }

    /// <summary>Its start tag's attributes, as written.</summary>
    public IReadOnlyList<FormAttribute> Attributes { get; }

    public FormNode? Parent { get; }

    public IReadOnlyList<FormNode> Children => children;

    /// <summary>How deep it is: 0 for the <c>&lt;form&gt;</c> (or a top element where the text has none).</summary>
    public int Depth { get; }

    /// <summary>Its place among its parent's children.</summary>
    public int Place { get; }

    /// <summary>Its <c>id</c> (five hex digits as IntelliJ writes them), or null.</summary>
    public string? Id => Attribute("id");

    /// <summary>Its class, qualified: a component's <c>class</c>; a container's, else its standard class
    /// (<c>javax.swing.JPanel</c> for a grid); a spacer's <c>Spacer</c>; a nested form's file; the form's bound class.</summary>
    public string ClassName => Kind switch
    {
        FormNodeKind.Form => Attribute("bind-to-class") ?? string.Empty,
        FormNodeKind.Grid or FormNodeKind.Xy => Attribute("class") ?? "javax.swing.JPanel",
        FormNodeKind.ScrollPane => Attribute("class") ?? "javax.swing.JScrollPane",
        FormNodeKind.TabbedPane => Attribute("class") ?? "javax.swing.JTabbedPane",
        FormNodeKind.SplitPane => Attribute("class") ?? "javax.swing.JSplitPane",
        FormNodeKind.ToolBar => Attribute("class") ?? "javax.swing.JToolBar",
        FormNodeKind.HSpacer or FormNodeKind.VSpacer => "com.intellij.uiDesigner.core.Spacer",
        FormNodeKind.NestedForm => Attribute("form-file") ?? string.Empty,
        _ => Attribute("class") ?? string.Empty,
    };

    /// <summary>Its class as the tree names it: <c>JButton</c>, <c>HSpacer</c>, a nested form's file without its folder and
    /// extension, the form as <c>Form</c>.</summary>
    public string SimpleName => Kind switch
    {
        FormNodeKind.Form => "Form",
        FormNodeKind.HSpacer => "HSpacer",
        FormNodeKind.VSpacer => "VSpacer",
        FormNodeKind.NestedForm => Path.GetFileNameWithoutExtension(ClassName.Replace('\\', '/').Split('/')[^1]),
        _ => ClassName[(ClassName.LastIndexOfAny(['.', '$']) + 1)..],
    };

    /// <summary>The field it is bound to, or null.</summary>
    public string? Binding => Attribute("binding") is { Length: > 0 } binding ? binding : null;

    /// <summary>Whether the bound class makes it (<c>custom-create="true"</c>, in <c>createUIComponents()</c>).</summary>
    public bool CustomCreate => string.Equals(Attribute("custom-create"), "true", StringComparison.OrdinalIgnoreCase);

    /// <summary>A container's layout manager (GridLayoutManager where a grid names none, XYLayout for an <c>&lt;xy&gt;</c>),
    /// or null for what lays out no children of its own.</summary>
    public string? LayoutManager => Kind switch
    {
        FormNodeKind.Grid => Attribute("layout-manager") is { Length: > 0 } manager ? manager : "GridLayoutManager",
        FormNodeKind.Xy => Attribute("layout-manager") is { Length: > 0 } manager ? manager : "XYLayout",
        _ => null,
    };

    public int? RowCount => Number(Attribute("row-count"));

    public int? ColumnCount => Number(Attribute("column-count"));

    public int? HGap => Number(Attribute("hgap"));

    public int? VGap => Number(Attribute("vgap"));

    public bool? SameSizeHorizontally => Flag(Attribute("same-size-horizontally"));

    public bool? SameSizeVertically => Flag(Attribute("same-size-vertically"));

    /// <summary>A container's <c>&lt;margin&gt;</c>, or null.</summary>
    public FormMargin? Margin { get; internal set; }

    /// <summary>A container's <c>&lt;border&gt;</c>, or null.</summary>
    public FormBorder? Border { get; internal set; }

    /// <summary>Its <c>&lt;constraints&gt;</c>, or null.</summary>
    public FormConstraints? Constraints { get; internal set; }

    /// <summary>Its <c>&lt;properties&gt;</c>' children, in order.</summary>
    public IReadOnlyList<FormProperty> Properties { get; internal set; } = [];

    /// <summary>Whether it holds nodes of its own (a container, the form).</summary>
    public bool IsContainer => Kind is FormNodeKind.Form or FormNodeKind.Grid or FormNodeKind.Xy or FormNodeKind.ScrollPane
        or FormNodeKind.TabbedPane or FormNodeKind.SplitPane or FormNodeKind.ToolBar;

    /// <summary>Where its name starts in the text: where the previewer's boxes point.</summary>
    public int NameStart => Span.NameStart;

    /// <summary>As the Component Tree names it: <c>JButton runMe</c>, <c>Form (Main)</c>.</summary>
    public string Label => Kind == FormNodeKind.Form
        ? ClassName is { Length: > 0 } bound ? $"Form ({bound[(bound.LastIndexOf('.') + 1)..]})" : "Form"
        : Binding is { } binding ? $"{SimpleName} {binding}" : SimpleName;

    /// <summary>An attribute's value, or null.</summary>
    public string? Attribute(string name) => Attributes.FirstOrDefault(a => a.Name == name)?.Value;

    /// <summary>A property's <c>value</c>, or null.</summary>
    public string? Property(string name) => Properties.FirstOrDefault(p => p.Name == name)?.Value;

    /// <summary>Whether it is this node or inside it.</summary>
    public bool IsWithin(FormNode node)
    {
        for (FormNode? at = this; at is not null; at = at.Parent)
        {
            if (ReferenceEquals(at, node))
            {
                return true;
            }
        }
        return false;
    }

    public override string ToString() => Label;

    internal static int? Number(string? text) =>
        int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) ? value : null;

    private static bool? Flag(string? text) => bool.TryParse(text, out bool value) ? value : null;
}

/// <summary>An IntelliJ GUI Designer form's text (<c>.form</c>) read into its nodes, each on its exact place in the text:
/// the <c>&lt;form&gt;</c> (its <c>bind-to-class</c>), its root container and every container, component, spacer and nested
/// form under it, parents before their children (<see cref="FormNode"/>). It is read as XML is written though the text be
/// half typed or broken (an element left open ends where the text does; a stray end tag is passed over), and never throws.
/// It is the form's own model, apart from FXML's: a form is grid cells with explicit rows, columns and spans.</summary>
public sealed class FormDocumentModel
{
    /// <summary>IntelliJ's namespace for forms.</summary>
    public const string Namespace = "http://www.intellij.com/uidesigner/form/";

    private static readonly Dictionary<string, FormNodeKind> Kinds = new(StringComparer.Ordinal)
    {
        ["grid"] = FormNodeKind.Grid,
        ["xy"] = FormNodeKind.Xy,
        ["scrollpane"] = FormNodeKind.ScrollPane,
        ["tabbedpane"] = FormNodeKind.TabbedPane,
        ["splitpane"] = FormNodeKind.SplitPane,
        ["toolbar"] = FormNodeKind.ToolBar,
        ["component"] = FormNodeKind.Component,
        ["hspacer"] = FormNodeKind.HSpacer,
        ["vspacer"] = FormNodeKind.VSpacer,
        ["nested-form"] = FormNodeKind.NestedForm,
    };

    private FormDocumentModel(string text, FormNode? form, IReadOnlyList<FormNode> all)
    {
        Text = text;
        Form = form;
        All = all;
        Nodes = [.. all.Where(n => n.Kind != FormNodeKind.Form)];
        Root = form is not null ? form.Children.FirstOrDefault() : Nodes.FirstOrDefault(n => n.Parent is null);
    }

    /// <summary>The text read.</summary>
    public string Text { get; }

    /// <summary>The <c>&lt;form&gt;</c>, or null where the text has none.</summary>
    public FormNode? Form { get; }

    /// <summary>The form's root container (its first node), or null.</summary>
    public FormNode? Root { get; }

    /// <summary>The form's bound class (<c>bind-to-class</c>), or null.</summary>
    public string? BindToClass => Form?.Attribute("bind-to-class") is { Length: > 0 } bound ? bound : null;

    /// <summary>The form's format version (<c>version="1"</c>), or null.</summary>
    public string? Version => Form?.Attribute("version");

    /// <summary>Whether the <c>&lt;form&gt;</c> is in IntelliJ's namespace.</summary>
    public bool IsIntelliJForm => Form?.Attribute("xmlns") == Namespace;

    /// <summary>The form and every node under it, parents before their children: the Component Tree's rows.</summary>
    public IReadOnlyList<FormNode> All { get; }

    /// <summary>Every node but the form: what the previewer draws a box for.</summary>
    public IReadOnlyList<FormNode> Nodes { get; }

    /// <summary>Reads a form's text, whole or half typed.</summary>
    public static FormDocumentModel Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        IReadOnlyList<FxmlElement> elements = FxmlElements.Scan(text);
        List<int>[] inside = new List<int>[elements.Count];
        for (int i = 0; i < elements.Count; i++)
        {
            inside[i] = [];
            if (elements[i].Parent >= 0)
            {
                inside[elements[i].Parent].Add(i);
            }
        }
        int[] lineStarts = LineStarts(text);
        FormNode?[] nodeOf = new FormNode?[elements.Count];
        List<FormNode> all = [];
        FormNode? form = null;
        for (int i = 0; i < elements.Count; i++)
        {
            FxmlElement element = elements[i];
            string name = LocalName(element.Name);
            bool isForm = name == "form" && form is null && Holder(elements, nodeOf, i) is null;
            if (!isForm && !Kinds.ContainsKey(name))
            {
                continue;
            }
            FormNode? parent = Holder(elements, nodeOf, i);
            if (!isForm && !InChildren(elements, nodeOf, i))
            {
                // A component element outside a container's <children> (inside <properties>, say) is not one.
                continue;
            }
            FormNode node = new(isForm ? FormNodeKind.Form : Kinds[name], name, SpanOf(element, lineStarts), AttributesOf(element), parent);
            nodeOf[i] = node;
            form ??= isForm ? node : null;
            all.Add(node);
            foreach (int child in inside[i])
            {
                Read(node, elements, inside, child, lineStarts);
            }
        }
        return new FormDocumentModel(text, form, all);
    }

    /// <summary>The deepest node whose element holds an offset (the caret's), the form included, or null.</summary>
    public FormNode? NodeHolding(int offset)
    {
        FormNode? found = null;
        foreach (FormNode node in All)
        {
            bool inside = node.Span.Start <= offset
                && (offset < node.Span.End || (offset == node.Span.End && (offset == Text.Length || node.Span.Start == node.Span.End)));
            if (inside && (found is null || node.Depth >= found.Depth))
            {
                found = node;
            }
        }
        return found;
    }

    /// <summary>The node whose name starts at an offset, or null.</summary>
    public FormNode? NodeNamedAt(int nameStart) => All.FirstOrDefault(n => n.NameStart == nameStart);

    /// <summary>The node of an <c>id</c>, or null.</summary>
    public FormNode? NodeById(string id) => All.FirstOrDefault(n => n.Id == id);

    /// <summary>A node's start tag's line and column, from 1.</summary>
    private static FormSpan SpanOf(FxmlElement element, int[] lineStarts)
    {
        int line = Array.BinarySearch(lineStarts, element.Start);
        line = line >= 0 ? line : ~line - 1;
        return new FormSpan(element.Start, element.NameStart, element.StartTagEnd, element.End, line + 1, element.Start - lineStarts[line] + 1);
    }

    private static int[] LineStarts(string text)
    {
        List<int> starts = [0];
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '\n')
            {
                starts.Add(i + 1);
            }
        }
        return [.. starts];
    }

    /// <summary>The node holding an element: that of the nearest element above it that is one.</summary>
    private static FormNode? Holder(IReadOnlyList<FxmlElement> elements, FormNode?[] nodeOf, int index)
    {
        for (int at = elements[index].Parent; at >= 0; at = elements[at].Parent)
        {
            if (nodeOf[at] is { } node)
            {
                return node;
            }
        }
        return null;
    }

    /// <summary>Whether an element stands where a node may: in a container's <c>&lt;children&gt;</c>, right in the form, or
    /// at the top of a text that has no form.</summary>
    private static bool InChildren(IReadOnlyList<FxmlElement> elements, FormNode?[] nodeOf, int index)
    {
        int parent = elements[index].Parent;
        if (parent < 0)
        {
            return true;
        }
        if (nodeOf[parent] is { Kind: FormNodeKind.Form })
        {
            return true;
        }
        return LocalName(elements[parent].Name) == "children" && elements[parent].Parent is int holder && holder >= 0 && nodeOf[holder] is not null;
    }

    /// <summary>Reads a node's own child element: its constraints, properties, margin or border.</summary>
    private static void Read(FormNode node, IReadOnlyList<FxmlElement> elements, List<int>[] inside, int index, int[] lineStarts)
    {
        FxmlElement element = elements[index];
        switch (LocalName(element.Name))
        {
            case "constraints":
                node.Constraints = new FormConstraints(
                    AttributesOf(element).FirstOrDefault(a => a.Name == "border-constraint")?.Value,
                    [.. inside[index].Select(i => Constraint(elements, inside, i, lineStarts))],
                    SpanOf(element, lineStarts));
                break;
            case "properties":
                node.Properties = [.. inside[index].Select(i => Property(elements, inside, i, lineStarts))];
                break;
            case "margin":
                IReadOnlyList<FormAttribute> sides = AttributesOf(element);
                node.Margin = new FormMargin(Side(sides, "top"), Side(sides, "left"), Side(sides, "bottom"), Side(sides, "right"));
                break;
            case "border":
                IReadOnlyList<FormAttribute> border = AttributesOf(element);
                node.Border = new FormBorder(
                    border.FirstOrDefault(a => a.Name == "type")?.Value ?? "none",
                    border.FirstOrDefault(a => a.Name == "title")?.Value,
                    border,
                    SpanOf(element, lineStarts));
                break;
            default:
                break;
        }
    }

    private static FormConstraint Constraint(IReadOnlyList<FxmlElement> elements, List<int>[] inside, int index, int[] lineStarts)
    {
        FxmlElement element = elements[index];
        FormSize? Size(string name) => inside[index].Select(i => elements[i]).FirstOrDefault(e => LocalName(e.Name) == name) is { } size
            && AttributesOf(size) is var attributes
            ? new FormSize(Side(attributes, "width", -1), Side(attributes, "height", -1))
            : null;
        return new FormConstraint(LocalName(element.Name), AttributesOf(element), SpanOf(element, lineStarts))
        {
            MinimumSize = Size("minimum-size"),
            PreferredSize = Size("preferred-size"),
            MaximumSize = Size("maximum-size"),
        };
    }

    private static FormProperty Property(IReadOnlyList<FxmlElement> elements, List<int>[] inside, int index, int[] lineStarts)
    {
        FxmlElement element = elements[index];
        IReadOnlyList<FormAttribute> attributes = AttributesOf(element);
        List<string> items = [];
        foreach (int child in inside[index].Where(i => LocalName(elements[i].Name) == "item"))
        {
            items.Add(AttributesOf(elements[child]).FirstOrDefault(a => a.Name == "value")?.Value ?? string.Empty);
        }
        return new FormProperty(LocalName(element.Name), attributes.FirstOrDefault(a => a.Name == "value")?.Value, attributes, items, SpanOf(element, lineStarts));
    }

    private static int Side(IReadOnlyList<FormAttribute> attributes, string name, int otherwise = 0) =>
        FormNode.Number(attributes.FirstOrDefault(a => a.Name == name)?.Value) ?? otherwise;

    private static IReadOnlyList<FormAttribute> AttributesOf(FxmlElement element) =>
        [.. element.Attributes.Select(a => new FormAttribute(a.Name, WebUtility.HtmlDecode(a.Value), a.Start, a.ValueStart, a.End))];

    /// <summary>An element's name without a namespace prefix.</summary>
    private static string LocalName(string name) => name[(name.IndexOf(':', StringComparison.Ordinal) + 1)..];
}
