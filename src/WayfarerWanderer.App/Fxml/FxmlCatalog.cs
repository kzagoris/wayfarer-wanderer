using WayfarerWanderer.App.Designer;

namespace WayfarerWanderer.App.Fxml;

/// <summary>A control the designer's palette offers: its name, the group it is listed in, the class it imports, the
/// element a drop writes (one line, self-closing) and its icon: path data in a 16 × 16 box, drawn as a stroke.</summary>
public sealed record FxmlPaletteEntry(string Name, string Group, string Import, string Snippet, string Icon) : IDesignerPaletteEntry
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

/// <summary>A property the Inspector edits: the attribute's name, its tab, the section heading it sits under, the
/// values it is chosen from (null for one typed), and the value JavaFX gives it where it is not written (null where the
/// catalog does not say), which a choice's empty entry shows.</summary>
public sealed record FxmlProperty(string Name, FxmlInspectorTab Tab, string Section, IReadOnlyList<string>? Choices = null, string? Default = null)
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
        Layout("VBox", "<VBox spacing=\"8\"/>", Box(2.5, 2.5, 11, 11, 1.5) + "M2.5 6.2H13.5M2.5 9.8H13.5"),
        Layout("HBox", "<HBox spacing=\"8\"/>", Box(2.5, 2.5, 11, 11, 1.5) + "M6.2 2.5V13.5M9.8 2.5V13.5"),
        Layout("GridPane", "<GridPane hgap=\"8\" vgap=\"8\"/>", Box(2.5, 2.5, 11, 11, 1.5) + "M8 2.5V13.5M2.5 8H13.5"),
        Layout("BorderPane", "<BorderPane/>", Box(2.5, 2.5, 11, 11, 1.5) + "M2.5 5.5H13.5M2.5 10.5H13.5M5.5 5.5V10.5M10.5 5.5V10.5"),
        Layout("StackPane", "<StackPane/>", Box(4.5, 4.5, 9, 9, 1.5) + "M2.5 11V4A1.5 1.5 0 0 1 4 2.5H11"),
        Layout("AnchorPane", "<AnchorPane/>", Box(2.5, 2.5, 11, 11, 1.5) + "M8 5V11M5 8H11"),
        Control("Label", "<Label text=\"Label\"/>", "M4 13L8 3L12 13M5.6 9.2H10.4"),
        Control("TextField", "<TextField promptText=\"Text\"/>", Box(1.5, 4.5, 13, 7, 1.5) + "M4.5 6.5V9.5"),
        Control("PasswordField", "<PasswordField/>", Box(1.5, 4.5, 13, 7, 1.5) + Ring(5, 8, 0.5) + Ring(8, 8, 0.5) + Ring(11, 8, 0.5)),
        Control("Button", "<Button text=\"Button\"/>", Box(1.5, 4.5, 13, 7, 3.5)),
        Control("ComboBox", "<ComboBox prefWidth=\"150\"/>", Box(1.5, 4.5, 13, 7, 1.5) + "M9.5 4.5V11.5M11 7.3L12 8.3L13 7.3"),
        Control("CheckBox", "<CheckBox text=\"CheckBox\"/>", Box(2.5, 2.5, 11, 11, 2) + "M5.2 8.2L7.2 10.2L11 6"),
        Control("RadioButton", "<RadioButton text=\"RadioButton\"/>", Ring(8, 8, 5.5) + Ring(8, 8, 2)),
        Control("TextArea", "<TextArea prefRowCount=\"3\"/>", Box(1.5, 2.5, 13, 11, 1.5) + "M4.5 6H11.5M4.5 8.5H11.5M4.5 11H8.5"),
        Control("ListView", "<ListView prefHeight=\"120\"/>", Box(1.5, 2.5, 13, 11, 1.5) + "M1.5 6.2H14.5M1.5 9.8H14.5"),
        Control("Separator", "<Separator/>", "M2 8H14"),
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
            all.Add(new("defaultButton", FxmlInspectorTab.Properties, "Behaviour", Booleans, "false"));
            all.Add(new("cancelButton", FxmlInspectorTab.Properties, "Behaviour", Booleans, "false"));
        }
        if (simple is "CheckBox" or "RadioButton" or "ToggleButton")
        {
            all.Add(new("selected", FxmlInspectorTab.Properties, "Behaviour", Booleans, "false"));
        }
        if (TextInputs.Contains(simple) || simple == "ComboBox")
        {
            // A text input is editable unless told not to be; a ComboBox is not unless told to be.
            all.Add(new("editable", FxmlInspectorTab.Properties, "Behaviour", Booleans, simple == "ComboBox" ? "false" : "true"));
        }
        if (simple is "Label" or "TextArea")
        {
            all.Add(new("wrapText", FxmlInspectorTab.Properties, "Behaviour", Booleans, "false"));
        }
        all.Add(new("disable", FxmlInspectorTab.Properties, "Behaviour", Booleans, "false"));
        all.Add(new("visible", FxmlInspectorTab.Properties, "Behaviour", Booleans, "true"));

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

    private static FxmlPaletteEntry Layout(string name, string snippet, string icon) => new(name, Containers, "javafx.scene.layout." + name, snippet, icon);

    private static FxmlPaletteEntry Control(string name, string snippet, string icon) => new(name, Controls, "javafx.scene.control." + name, snippet, icon);

    /// <summary>An icon's rounded rectangle, as path data.</summary>
    internal static string Box(double x, double y, double w, double h, double r) => FormattableString.Invariant(
        $"M{x + r} {y}H{x + w - r}A{r} {r} 0 0 1 {x + w} {y + r}V{y + h - r}A{r} {r} 0 0 1 {x + w - r} {y + h}H{x + r}A{r} {r} 0 0 1 {x} {y + h - r}V{y + r}A{r} {r} 0 0 1 {x + r} {y}Z");

    /// <summary>An icon's circle, as path data.</summary>
    internal static string Ring(double cx, double cy, double r) => FormattableString.Invariant(
        $"M{cx - r} {cy}A{r} {r} 0 1 0 {cx + r} {cy}A{r} {r} 0 1 0 {cx - r} {cy}Z");
}
