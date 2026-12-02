namespace WayfarerWanderer.App.Fxml;

/// <summary>A control the designer's palette offers: its name, the group it is listed in, the class it imports, the
/// element a drop writes (one line, self-closing) and the glyph its button shows.</summary>
public sealed record FxmlPaletteEntry(string Name, string Group, string Import, string Snippet, string Glyph)
{
    public override string ToString() => Name;
}

/// <summary>Which tab of the Inspector a property is edited on.</summary>
public enum FxmlInspectorTab
{
    Properties,
    Layout,
    Events,
}

/// <summary>A property the Inspector edits: the attribute's name, its tab, the section heading it sits under, and the
/// values it is chosen from (null for one typed).</summary>
public sealed record FxmlProperty(string Name, FxmlInspectorTab Tab, string Section, IReadOnlyList<string>? Choices = null)
{
    /// <summary>Whether it names a controller method (<c>onAction="#onConvert"</c>).</summary>
    public bool IsEvent => Tab == FxmlInspectorTab.Events;
}

/// <summary>What the designer knows of JavaFX's classes: the palette (the containers and controls a CS121 form is built
/// from), which classes hold children and how, and the properties the Inspector offers for each.</summary>
public static class FxmlCatalog
{
    public const string Containers = "Containers";
    public const string Controls = "Controls";

    /// <summary>The palette, its containers first.</summary>
    public static readonly IReadOnlyList<FxmlPaletteEntry> Palette =
    [
        Layout("VBox", "<VBox spacing=\"8\"/>", "≡"),
        Layout("HBox", "<HBox spacing=\"8\"/>", "‖"),
        Layout("GridPane", "<GridPane hgap=\"8\" vgap=\"8\"/>", "⊞"),
        Layout("BorderPane", "<BorderPane/>", "▣"),
        Layout("StackPane", "<StackPane/>", "▤"),
        Layout("AnchorPane", "<AnchorPane/>", "+"),
        Control("Label", "<Label text=\"Label\"/>", "A"),
        Control("TextField", "<TextField promptText=\"Text\"/>", "▭"),
        Control("PasswordField", "<PasswordField/>", "•"),
        Control("Button", "<Button text=\"Button\"/>", "○"),
        Control("ComboBox", "<ComboBox prefWidth=\"150\"/>", "▾"),
        Control("CheckBox", "<CheckBox text=\"CheckBox\"/>", "☑"),
        Control("RadioButton", "<RadioButton text=\"RadioButton\"/>", "◉"),
        Control("TextArea", "<TextArea prefRowCount=\"3\"/>", "¶"),
        Control("ListView", "<ListView prefHeight=\"120\"/>", "☰"),
        Control("Separator", "<Separator/>", "—"),
    ];

    /// <summary>A BorderPane's regions, in the order a drop fills them.</summary>
    public static readonly IReadOnlyList<string> Regions = ["center", "top", "bottom", "left", "right"];

    private static readonly HashSet<string> Panes = ["VBox", "HBox", "StackPane", "AnchorPane", "FlowPane", "TilePane", "GridPane", "Pane", "Group"];
    private static readonly HashSet<string> Labeled = ["Label", "Button", "CheckBox", "RadioButton", "ToggleButton", "Hyperlink", "TitledPane", "MenuButton"];
    private static readonly HashSet<string> TextInputs = ["TextField", "PasswordField", "TextArea"];
    private static readonly HashSet<string> Actions = ["Button", "CheckBox", "RadioButton", "ToggleButton", "Hyperlink", "MenuButton", "TextField", "PasswordField", "ComboBox", "ChoiceBox", "DatePicker", "ColorPicker"];
    /// <summary>Nodes that are no Region: no padding, no pref/min/max sizes.</summary>
    private static readonly HashSet<string> NotRegions = ["Group", "Text", "ImageView", "MediaView", "Canvas", "SubScene", "Rectangle", "Circle", "Ellipse", "Line", "Polygon", "Polyline", "Path", "Arc", "CubicCurve", "QuadCurve", "SVGPath", "fx:include", "fx:reference", "fx:copy"];
    private static readonly string[] Booleans = ["true", "false"];
    private static readonly string[] Positions = ["TOP_LEFT", "TOP_CENTER", "TOP_RIGHT", "CENTER_LEFT", "CENTER", "CENTER_RIGHT", "BOTTOM_LEFT", "BOTTOM_CENTER", "BOTTOM_RIGHT", "BASELINE_LEFT", "BASELINE_CENTER", "BASELINE_RIGHT"];
    private static readonly string[] Priorities = ["ALWAYS", "SOMETIMES", "NEVER"];

    /// <summary>The palette entry of a name, or null.</summary>
    public static FxmlPaletteEntry? Entry(string name) => Palette.FirstOrDefault(e => e.Name == name);

    /// <summary>How an element of a class holds the objects dropped into it.</summary>
    public static FxmlHolds HoldsOf(string name)
    {
        string simple = name[(name.LastIndexOf('.') + 1)..];
        return Panes.Contains(simple) ? FxmlHolds.Children : simple == "BorderPane" ? FxmlHolds.Regions : FxmlHolds.Nothing;
    }

    /// <summary>Whether a container lays its children out across (an HBox), so a drop slot is found left to right.</summary>
    public static bool LaysOutAcross(string name) => name[(name.LastIndexOf('.') + 1)..] is "HBox" or "FlowPane" or "TilePane";

    /// <summary>The properties the Inspector offers for an object of a class, held by a parent of a class (null for the
    /// root), on every tab.</summary>
    public static IReadOnlyList<FxmlProperty> PropertiesOf(string name, string? parent)
    {
        string simple = name[(name.LastIndexOf('.') + 1)..];
        List<FxmlProperty> all = [new("fx:id", FxmlInspectorTab.Properties, "Identity")];
        if (Labeled.Contains(simple) || TextInputs.Contains(simple))
        {
            all.Add(new("text", FxmlInspectorTab.Properties, "Identity"));
        }
        if (TextInputs.Contains(simple) || simple == "ComboBox")
        {
            all.Add(new("promptText", FxmlInspectorTab.Properties, "Identity"));
        }
        all.Add(new("styleClass", FxmlInspectorTab.Properties, "Style"));
        all.Add(new("style", FxmlInspectorTab.Properties, "Style"));
        if (simple == "Button")
        {
            all.Add(new("defaultButton", FxmlInspectorTab.Properties, "Behaviour", Booleans));
            all.Add(new("cancelButton", FxmlInspectorTab.Properties, "Behaviour", Booleans));
        }
        if (simple is "CheckBox" or "RadioButton" or "ToggleButton")
        {
            all.Add(new("selected", FxmlInspectorTab.Properties, "Behaviour", Booleans));
        }
        if (TextInputs.Contains(simple) || simple == "ComboBox")
        {
            all.Add(new("editable", FxmlInspectorTab.Properties, "Behaviour", Booleans));
        }
        if (simple is "Label" or "TextArea")
        {
            all.Add(new("wrapText", FxmlInspectorTab.Properties, "Behaviour", Booleans));
        }
        all.Add(new("disable", FxmlInspectorTab.Properties, "Behaviour", Booleans));
        all.Add(new("visible", FxmlInspectorTab.Properties, "Behaviour", Booleans));

        if (simple is "VBox" or "HBox")
        {
            all.Add(new("spacing", FxmlInspectorTab.Layout, "Container"));
        }
        if (simple is "GridPane" or "FlowPane" or "TilePane")
        {
            all.Add(new("hgap", FxmlInspectorTab.Layout, "Container"));
            all.Add(new("vgap", FxmlInspectorTab.Layout, "Container"));
        }
        if (simple is "VBox" or "HBox" or "StackPane" or "GridPane" or "FlowPane" or "TilePane")
        {
            all.Add(new("alignment", FxmlInspectorTab.Layout, "Container", Positions));
        }
        if (!NotRegions.Contains(simple))
        {
            // Padding and the sizes are a Region's: a Group, a shape or an ImageView has none, and FXMLLoader refuses them.
            all.Add(new(FxmlTextEdits.Padding, FxmlInspectorTab.Layout, "Size"));
            all.Add(new("prefWidth", FxmlInspectorTab.Layout, "Size"));
            all.Add(new("prefHeight", FxmlInspectorTab.Layout, "Size"));
            all.Add(new("minWidth", FxmlInspectorTab.Layout, "Size"));
            all.Add(new("maxWidth", FxmlInspectorTab.Layout, "Size"));
            all.Add(new("maxHeight", FxmlInspectorTab.Layout, "Size"));
        }
        string? holder = parent?[(parent.LastIndexOf('.') + 1)..];
        switch (holder)
        {
            case "GridPane":
                all.Add(new("GridPane.rowIndex", FxmlInspectorTab.Layout, "In GridPane"));
                all.Add(new("GridPane.columnIndex", FxmlInspectorTab.Layout, "In GridPane"));
                all.Add(new("GridPane.columnSpan", FxmlInspectorTab.Layout, "In GridPane"));
                break;
            case "HBox":
                all.Add(new("HBox.hgrow", FxmlInspectorTab.Layout, "In HBox", Priorities));
                break;
            case "VBox":
                all.Add(new("VBox.vgrow", FxmlInspectorTab.Layout, "In VBox", Priorities));
                break;
            case "BorderPane":
                all.Add(new("BorderPane.alignment", FxmlInspectorTab.Layout, "In BorderPane", Positions));
                break;
            case "StackPane":
                all.Add(new("StackPane.alignment", FxmlInspectorTab.Layout, "In StackPane", Positions));
                break;
            case "AnchorPane":
                all.Add(new("AnchorPane.topAnchor", FxmlInspectorTab.Layout, "In AnchorPane"));
                all.Add(new("AnchorPane.leftAnchor", FxmlInspectorTab.Layout, "In AnchorPane"));
                all.Add(new("AnchorPane.rightAnchor", FxmlInspectorTab.Layout, "In AnchorPane"));
                all.Add(new("AnchorPane.bottomAnchor", FxmlInspectorTab.Layout, "In AnchorPane"));
                break;
        }

        if (Actions.Contains(simple))
        {
            all.Add(new("onAction", FxmlInspectorTab.Events, "Events"));
        }
        all.Add(new("onMouseClicked", FxmlInspectorTab.Events, "Events"));
        all.Add(new("onKeyPressed", FxmlInspectorTab.Events, "Events"));
        return all;
    }

    private static FxmlPaletteEntry Layout(string name, string snippet, string glyph) => new(name, Containers, "javafx.scene.layout." + name, snippet, glyph);

    private static FxmlPaletteEntry Control(string name, string snippet, string glyph) => new(name, Controls, "javafx.scene.control." + name, snippet, glyph);
}
