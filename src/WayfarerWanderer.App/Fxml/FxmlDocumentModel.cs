using Passenger.Text;

namespace WayfarerWanderer.App.Fxml;

/// <summary>How an object element holds the objects inside it: as a pane's children (written straight inside it or
/// inside <c>&lt;children&gt;</c>), in a BorderPane's regions (<c>&lt;center&gt;</c>, <c>&lt;top&gt;</c>…), or not at all
/// as far as the designer drops into it.</summary>
public enum FxmlHolds
{
    Nothing,
    Children,
    Regions,
}

/// <summary>An object element of an FXML text (<c>&lt;Button&gt;</c>, <c>&lt;VBox&gt;</c>), as the designer's tree shows
/// it: its element (spans in the text it was read from), the object holding it, the property element it sits in when it
/// sits in one (<c>&lt;children&gt;</c>, <c>&lt;center&gt;</c>), and the objects it holds, in the text's order.</summary>
public sealed class FxmlNode
{
    private readonly List<FxmlNode> children = [];

    internal FxmlNode(FxmlElement element, int index, FxmlNode? parent, FxmlElement? slot, int depth)
    {
        Element = element;
        Index = index;
        Parent = parent;
        Slot = slot;
        Depth = depth;
    }

    /// <summary>Its element, with its spans in the text it was read from.</summary>
    public FxmlElement Element { get; }

    /// <summary>Its element's place among all the text's elements.</summary>
    public int Index { get; }

    /// <summary>The object holding it, or null for the root.</summary>
    public FxmlNode? Parent { get; }

    /// <summary>The property element of its parent it sits in (<c>&lt;children&gt;</c>, <c>&lt;center&gt;</c>), or null
    /// where it is written straight inside its parent.</summary>
    public FxmlElement? Slot { get; }

    /// <summary>How deep it is among the objects: 0 for the root.</summary>
    public int Depth { get; }

    /// <summary>The objects it holds, in the text's order.</summary>
    public IReadOnlyList<FxmlNode> Children => children;

    public string Name => Element.Name;

    /// <summary>The class it makes, as the catalog looks it up: its name, or for <c>&lt;fx:root type="…VBox"&gt;</c> the
    /// declared type (its tag stays <see cref="Name"/> for the text's edits).</summary>
    public string ClassName => Name == "fx:root" && Attribute("type")?.Trim() is { Length: > 0 } type ? type : Name;

    public string? Id => Element.Id;

    /// <summary>Where its name starts, where the previewer's boxes point and the designer puts the caret.</summary>
    public int NameStart => Element.NameStart;

    /// <summary>How it holds the objects dropped into it.</summary>
    public FxmlHolds Holds => FxmlCatalog.HoldsOf(ClassName);

    /// <summary>Its name and <c>fx:id</c>: <c>Button #convertBtn</c>.</summary>
    public string Label => Id is { Length: > 0 } id ? $"{Name} #{id}" : Name;

    /// <summary>Its place among its parent's children, or -1 for the root.</summary>
    public int Place => Parent?.children.IndexOf(this) ?? -1;

    /// <summary>Whether it is a node or lies inside one.</summary>
    public bool IsWithin(FxmlNode node)
    {
        for (FxmlNode? at = this; at is not null; at = at.Parent)
        {
            if (at == node)
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>An attribute's value as written, its entities read (<c>&amp;amp;</c> as <c>&amp;</c>), or null.</summary>
    public string? Attribute(string name) => Element.Attribute(name) is { } value ? FxmlTextEdits.Unescape(value) : null;

    internal void Add(FxmlNode child) => children.Add(child);

    public override string ToString() => Label;
}

/// <summary>An FXML text read as the designer edits it: every element (<see cref="FxmlElements"/>), the object elements
/// as a tree under the root, and the imports. Read again from the text after every change, so its spans are always the
/// text's own; it holds no reference to the document.</summary>
public sealed class FxmlDocumentModel
{
    /// <summary>The property elements whose objects are parts of the form the tree shows: a pane's children, a
    /// BorderPane's regions, a ScrollPane's or Tab's content, a Labeled's graphic.</summary>
    private static readonly HashSet<string> HoldsComponents = ["children", "center", "top", "bottom", "left", "right", "content", "graphic", "tabs", "panes"];

    private FxmlDocumentModel(string text, IReadOnlyList<FxmlElement> elements, FxmlNode? root, IReadOnlyList<FxmlNode> nodes)
    {
        Text = text;
        Elements = elements;
        Root = root;
        Nodes = nodes;
    }

    /// <summary>The text it was read from.</summary>
    public string Text { get; }

    /// <summary>Every element, parents before their children.</summary>
    public IReadOnlyList<FxmlElement> Elements { get; }

    /// <summary>The first object element at the top, or null for a text with none.</summary>
    public FxmlNode? Root { get; }

    /// <summary>Every object under the root, the root first, parents before their children.</summary>
    public IReadOnlyList<FxmlNode> Nodes { get; }

    public static FxmlDocumentModel Parse(string text)
    {
        IReadOnlyList<FxmlElement> elements = FxmlElements.Scan(text);
        FxmlNode?[] byIndex = new FxmlNode?[elements.Count];
        bool[] passed = new bool[elements.Count];
        List<FxmlNode> nodes = [];
        FxmlNode? root = null;
        for (int i = 0; i < elements.Count; i++)
        {
            FxmlElement element = elements[i];
            if (!element.IsInstance)
            {
                continue;
            }
            // The nearest object holding it, through the property elements between them.
            int parent = element.Parent;
            while (parent >= 0 && byIndex[parent] is null && !passed[parent])
            {
                parent = elements[parent].Parent;
            }
            if (parent >= 0 && passed[parent])
            {
                passed[i] = true;
                continue;
            }
            if (parent < 0)
            {
                if (root is not null || element.Parent >= 0)
                {
                    // A second object at the top, or one inside a property element at the top: not the view's.
                    continue;
                }
                root = new FxmlNode(element, i, null, null, 0);
                byIndex[i] = root;
                nodes.Add(root);
                continue;
            }
            FxmlNode holder = byIndex[parent]!;
            // Only the property element straight under the parent names the slot (<children>, <center>).
            FxmlElement? direct = element.Parent == parent ? null : SlotUnder(elements, element, parent);
            if (direct is not null && !HoldsComponents.Contains(direct.Name))
            {
                // A value of a property (<padding><Insets/>, <font><Font/>), not a part of the form: passed over, with all inside it.
                passed[i] = true;
                continue;
            }
            FxmlNode node = new(element, i, holder, direct, holder.Depth + 1);
            holder.Add(node);
            byIndex[i] = node;
            nodes.Add(node);
        }
        return new FxmlDocumentModel(text, elements, root, nodes);
    }

    /// <summary>The object whose element's name starts at an offset, or null.</summary>
    public FxmlNode? NodeNamedAt(int nameStart) => Nodes.FirstOrDefault(n => n.NameStart == nameStart);

    /// <summary>The deepest object whose element holds an offset (the caret's), or null.</summary>
    public FxmlNode? NodeHolding(int offset)
    {
        FxmlNode? found = null;
        foreach (FxmlNode node in Nodes)
        {
            FxmlElement element = node.Element;
            if (element.Start <= offset && offset < Math.Max(element.End, element.Start + 1))
            {
                found = node;
            }
        }
        return found;
    }

    /// <summary>The property elements straight inside an object (<c>&lt;padding&gt;</c>, <c>&lt;children&gt;</c>).</summary>
    public IEnumerable<FxmlElement> PropertiesOf(FxmlNode node) =>
        Elements.Where(e => e.Parent == node.Index && !e.IsInstance);

    /// <summary>The first BorderPane region available for a drop, in palette order.</summary>
    public string? FirstEmptyRegion(FxmlNode pane) =>
        FxmlCatalog.Regions.FirstOrDefault(region => pane.Attribute(region) is null
            && !PropertiesOf(pane).Any(e => e.Name == region && ContentOf(e).Any()));

    /// <summary>The elements straight inside an object, object and property elements both, in the text's order.</summary>
    public IEnumerable<FxmlElement> ContentOf(FxmlElement element)
    {
        int index = IndexOf(element);
        return index < 0 ? [] : Elements.Where(e => e.Parent == index);
    }

    /// <summary>An element's place among all the text's elements, or -1.</summary>
    public int IndexOf(FxmlElement element)
    {
        for (int i = 0; i < Elements.Count; i++)
        {
            if (Elements[i].Start == element.Start)
            {
                return i;
            }
        }
        return -1;
    }

    /// <summary>The imports the text declares: <c>javafx.scene.control.Button</c>, <c>javafx.scene.control.*</c>, with
    /// where each instruction ends. Only real <c>import</c> instructions count: one inside a comment or CDATA, or another
    /// instruction whose target merely starts with <c>import</c>, does not.</summary>
    public IReadOnlyList<(string Name, TextRange At)> Imports
    {
        get
        {
            List<(string, TextRange)> imports = [];
            int at = 0;
            while ((at = Text.IndexOf('<', at)) >= 0)
            {
                ReadOnlySpan<char> rest = Text.AsSpan(at);
                (string? close, int opener) = rest.StartsWith("<!--") ? ("-->", 4) : rest.StartsWith("<![CDATA[") ? ("]]>", 9) : rest.StartsWith("<?") ? ("?>", 2) : (null, 1);
                if (close is null)
                {
                    at++;
                    continue;
                }
                int end = Text.IndexOf(close, at + opener, StringComparison.Ordinal);
                if (end < 0)
                {
                    break;
                }
                const string target = "<?import";
                if (close == "?>" && Text.AsSpan(at).StartsWith(target) && at + target.Length < end && char.IsWhiteSpace(Text[at + target.Length]))
                {
                    imports.Add((Text[(at + target.Length)..end].Trim(), TextRange.FromBounds(at, end + 2)));
                }
                at = end + close.Length;
            }
            return imports;
        }
    }

    /// <summary>Whether a class is imported, by its own name or by its package's <c>*</c>.</summary>
    public bool Imported(string className)
    {
        string package = className[..Math.Max(0, className.LastIndexOf('.'))];
        return Imports.Any(i => i.Name == className || i.Name == package + ".*");
    }

    private static FxmlElement? SlotUnder(IReadOnlyList<FxmlElement> elements, FxmlElement element, int parent)
    {
        FxmlElement at = element;
        while (at.Parent >= 0 && at.Parent != parent)
        {
            at = elements[at.Parent];
        }
        return at == element ? null : at;
    }
}
