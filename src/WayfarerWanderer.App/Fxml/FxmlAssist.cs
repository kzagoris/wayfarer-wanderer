using Passenger.Editor;
using Passenger.Text;
using WayfarerWanderer.App.Shell.Vcs;

namespace WayfarerWanderer.App.Fxml;

/// <summary>A .fxml file's own help (no language server reads FXML): completion of JavaFX's common tags after <c>&lt;</c>,
/// of an element's attributes as the Inspector offers them for its class and its parent's (<see
/// cref="FxmlCatalog.PropertiesOf"/>) with <c>fx:id</c>, of an event's <c>#handler</c> from the methods of the view's
/// controller, and of <c>fx:controller</c>'s class from the project's (<paramref name="classes"/>, controllers first); and a
/// warning on a <c>#handler</c> the controller does not declare as one FXMLLoader can call.</summary>
public sealed class FxmlAssist(Func<string, string, FxmlJavaController?> controller,
    Func<string, CancellationToken, Task<IReadOnlyList<string>>>? classes = null) : IFileAssist
{
    /// <summary>The tags offered beyond the palette's: other common controls and panes, and the property elements a
    /// form is written with.</summary>
    private static readonly string[] MoreTags =
    [
        "FlowPane", "TilePane", "Pane", "ScrollPane", "SplitPane", "TabPane", "Tab", "TitledPane", "Accordion", "Group",
        "ToggleButton", "Hyperlink", "ChoiceBox", "DatePicker", "ColorPicker", "Slider", "Spinner", "ProgressBar",
        "ProgressIndicator", "TableView", "TableColumn", "TreeView", "MenuBar", "Menu", "MenuItem", "ImageView", "Text",
        "Insets", "Font", "ToggleGroup", "fx:include", "fx:define",
    ];

    private static readonly string[] PropertyTags = ["children", "padding", "center", "top", "bottom", "left", "right", "content", "graphic", "tabs", "items", "columns", "font"];

    public string WordCharacters => ":.";

    public bool Owns(string path) => Path.GetExtension(path).Equals(".fxml", StringComparison.OrdinalIgnoreCase);

    public bool Opens(string text, int caret, char typed) => Where(text, caret) is { } spot && spot.Kind switch
    {
        Kind.Tag => typed == '<' || (spot.Start == caret - 1 && char.IsLetter(typed)),
        Kind.Handler => typed == '#' || spot.Start == caret - 1,
        Kind.Controller => typed is '"' or '\'' or '.' || (spot.Start == caret - 1 && char.IsLetter(typed)),
        _ => spot.Start == caret - 1 && char.IsLetter(typed),
    };

    public (int Start, int End)? Spot(string text, int caret) => Where(text, caret) is { } spot ? (spot.Start, spot.End) : null;

    public async Task<IReadOnlyList<AssistItem>> ItemsAsync(string path, string text, int caret, CancellationToken cancel)
    {
        if (Where(text, caret) is not { } spot)
        {
            return [];
        }
        if (spot.Kind == Kind.Controller)
        {
            if (classes is null)
            {
                return [];
            }
            IReadOnlyList<string> named = await classes(path, cancel);
            // Controllers first (the classes named so), then the rest, each by name.
            return [.. named
                .OrderBy(n => n.EndsWith("Controller", StringComparison.Ordinal) ? 0 : 1)
                .ThenBy(n => n, StringComparer.Ordinal)
                .Select(n => new AssistItem(n, 7, n.Contains('.', StringComparison.Ordinal) ? n[..n.LastIndexOf('.')] : null,
                    $"{FxmlControllerBridge.Simple(n)}, a class of the project, as this view's controller"))];
        }
        return Items(path, text, spot);
    }

    private List<AssistItem> Items(string path, string text, Place spot)
    {
        List<AssistItem> items = [];
        switch (spot.Kind)
        {
            case Kind.Tag:
                items.AddRange(FxmlCatalog.Palette.Select(e => new AssistItem(e.Name, 7, e.Group == FxmlCatalog.Containers ? "container" : "control", $"A JavaFX {e.Name} ({e.Import})")));
                items.AddRange(MoreTags.Select(t => new AssistItem(t, 7, null, $"JavaFX's {t}")));
                items.AddRange(PropertyTags.Select(t => new AssistItem(t, 10, "property element", $"The {t} property of the element it is in, written as an element")));
                break;
            case Kind.Attribute:
                HashSet<string> written = [.. spot.Element!.Attributes.Where(a => a.Start != spot.Start).Select(a => a.Name)];
                IEnumerable<FxmlProperty> offered = FxmlCatalog.PropertiesOf(spot.Element.Name == "fx:root" ? spot.Element.Attribute("type") ?? "Node" : spot.Element.Name, spot.Parent?.Name)
                    .Where(p => p.Name != FxmlTextEdits.Padding);
                items.AddRange(offered.Where(p => !written.Contains(p.Name)).Select(p => new AssistItem(p.Name, 10, p.Section, p.IsEvent ? $"Names the controller's method run on {p.Name[2..]}: #handlerName" : $"The {p.Name} property")));
                if (spot.Element.Depth == 0)
                {
                    foreach ((string name, string said) in new[] { ("fx:controller", "The controller class this view's fx:id fields and #handlers are in"), ("xmlns:fx", "Declares the fx: namespace (http://javafx.com/fxml/1)") })
                    {
                        if (!written.Contains(name))
                        {
                            items.Add(new AssistItem(name, 10, "view", said));
                        }
                    }
                }
                break;
            case Kind.Handler:
                if (controller(path, text) is { ClassName: { } owner } read)
                {
                    items.AddRange(read.Handlers.Select(m => new AssistItem(m.Name, 2, owner, $"{owner}.{m.Name}, a method of the view's controller")));
                }
                break;
        }
        return items;
    }

    public Task<string?> HoverAsync(string path, TextSnapshot text, bool modified, int offset, CancellationToken cancel) => Task.FromResult<string?>(null);

    /// <summary>A warning on each <c>#handler</c> the view's controller does not declare (where its controller is read).</summary>
    public Task<IReadOnlyList<Marker>> MarksAsync(string path, TextSnapshot snapshot, CancellationToken cancel)
    {
        string text = snapshot.ToString();
        List<Marker> marks = [];
        if (controller(path, text) is { BodyOpen: >= 0, ClassName: { } owner } read)
        {
            foreach (FxmlElement element in FxmlElements.Scan(text))
            {
                foreach (FxmlAttribute attribute in element.Attributes)
                {
                    if (FxmlControllerBridge.ReferenceOf(attribute) is { Kind: FxmlReferenceKind.Handler } handler && read.Handler(handler.Name) is null)
                    {
                        marks.Add(new Marker(handler.Range, MarkerKind.Warning, read.Method(handler.Name) is null
                            ? $"{owner} has no method {handler.Name}: Create Handler in the Inspector adds it"
                            : $"FXMLLoader cannot call {owner}.{handler.Name}: it needs @FXML (or public) and at most one parameter"));
                    }
                }
            }
        }
        return Task.FromResult<IReadOnlyList<Marker>>(marks);
    }

    private enum Kind
    {
        Tag,
        Attribute,
        Handler,
        Controller,
    }

    private sealed record Place(Kind Kind, int Start, int End, FxmlElement? Element, FxmlElement? Parent);

    /// <summary>What goes at an offset: a tag's name (after <c>&lt;</c>), an attribute's name (in a start tag, after a
    /// space), or a handler's name (in an event's value, after its <c>#</c>); null anywhere else.</summary>
    private static Place? Where(string text, int caret)
    {
        caret = Math.Clamp(caret, 0, text.Length);
        int start = caret;
        while (start > 0 && IsNameCharacter(text[start - 1]))
        {
            start--;
        }
        int end = caret;
        while (end < text.Length && IsNameCharacter(text[end]))
        {
            end++;
        }
        IReadOnlyList<FxmlElement> elements = FxmlElements.Scan(text);
        int index = FxmlElements.Innermost(elements, Math.Max(0, start - 1), e => start > e.Start && start <= e.StartTagEnd && e.NameStart <= start);
        FxmlElement? element = index >= 0 ? elements[index] : null;
        if (start > 0 && text[start - 1] == '<' && (element is null || element.NameStart == start))
        {
            return InComment(text, start) ? null : new Place(Kind.Tag, start, end, null, null);
        }
        if (element is null || start <= element.NameStart + element.Name.Length)
        {
            return null;
        }
        foreach (FxmlAttribute attribute in element.Attributes)
        {
            if (attribute.ValueStart < 0 || caret < attribute.ValueStart || caret > attribute.ValueStart + attribute.Value.Length)
            {
                continue;
            }
            // In a value: fx:controller's class name (all of it, from its first letter), an event's handler after its
            // '#', nothing else.
            if (attribute.Name == "fx:controller")
            {
                string value = attribute.Value;
                int from = attribute.ValueStart + (value.Length - value.TrimStart().Length);
                int to = Math.Max(caret, attribute.ValueStart + value.TrimEnd().Length);
                return caret >= from ? new Place(Kind.Controller, from, Math.Max(from, to), element, null) : null;
            }
            if (attribute.Name.StartsWith("on", StringComparison.Ordinal) && attribute.Value.Length > 0 && attribute.Value.TrimStart().StartsWith('#'))
            {
                int hash = text.IndexOf('#', attribute.ValueStart);
                if (caret > hash)
                {
                    int nameEnd = hash + 1;
                    while (nameEnd < attribute.ValueStart + attribute.Value.Length && IsJavaCharacter(text[nameEnd]))
                    {
                        nameEnd++;
                    }
                    return caret <= nameEnd ? new Place(Kind.Handler, hash + 1, nameEnd, element, null) : null;
                }
            }
            return null;
        }
        if (start == 0 || !char.IsWhiteSpace(text[start - 1]))
        {
            return null;
        }
        FxmlElement? parent = null;
        for (int at = element.Parent; at >= 0; at = elements[at].Parent)
        {
            if (elements[at].IsInstance)
            {
                parent = elements[at];
                break;
            }
        }
        return new Place(Kind.Attribute, start, end, element, parent);
    }

    private static bool InComment(string text, int at)
    {
        int open = text.LastIndexOf("<!--", Math.Max(0, at - 1), StringComparison.Ordinal);
        return open >= 0 && text.IndexOf("-->", open, StringComparison.Ordinal) is var close && (close < 0 || close >= at);
    }

    private static bool IsNameCharacter(char c) => char.IsLetterOrDigit(c) || c is '_' or ':' or '.' or '-';

    private static bool IsJavaCharacter(char c) => char.IsLetterOrDigit(c) || c is '_' or '$';
}
