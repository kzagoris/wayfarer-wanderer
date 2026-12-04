using System.Globalization;
using WayfarerWanderer.App.Designer;
using WayfarerWanderer.App.Fxml;

namespace WayfarerWanderer.App.Forms;

/// <summary>A component the form palette offers, as IntelliJ's palette (<c>.idea/uiDesigner.xml</c>) has it: its name, the
/// element a drop writes (<c>component</c>, or a container's or spacer's own), its class, its
/// <c>&lt;default-constraints&gt;</c> (size policies, anchor, fill and preferred size), the <c>text</c> it starts with, whether
/// it is bound to a field as it goes in (<c>auto-create-binding</c>), and its icon.</summary>
public sealed record FormPaletteEntry(
    string Name,
    string Element,
    string ClassName,
    int VSizePolicy,
    int HSizePolicy,
    int Anchor,
    int Fill,
    FormSize? PreferredSize,
    string? Text,
    bool AutoBinding,
    string Icon) : IDesignerPaletteEntry
{
    public string Group => FormCatalog.Swing;

    public override string ToString() => Name;
}

/// <summary>What the form designer knows of Swing: the palette (IntelliJ's Swing group, in IntelliJ's order and with its
/// default constraints), the layout managers the Property editor offers, the values of GridLayoutManager's constraints,
/// and which properties it lists for each class.</summary>
public static class FormCatalog
{
    public const string Swing = "Swing";

    public const string GridLayoutManager = "GridLayoutManager";
    public const string BorderLayout = "BorderLayout";
    public const string FlowLayout = "FlowLayout";
    public const string GridBagLayout = "GridBagLayout";
    public const string CardLayout = "CardLayout";

    /// <summary>The layout managers a container is given here: IntelliJ's, but FormLayout (JGoodies), which needs a jar to run.</summary>
    public static readonly IReadOnlyList<string> LayoutManagers = [GridLayoutManager, BorderLayout, FlowLayout, GridBagLayout, CardLayout];

    /// <summary>BorderLayout's regions, in the order a drop on the tree fills them.</summary>
    public static readonly IReadOnlyList<string> Regions = ["Center", "North", "South", "West", "East"];

    /// <summary>IntelliJ's Swing palette group, in its order.</summary>
    public static readonly IReadOnlyList<FormPaletteEntry> Palette =
    [
        new("HSpacer", "hspacer", "com.intellij.uiDesigner.core.Spacer", 1, 6, 0, 1, null, null, false, "M2 8H14M4.5 5.5L2 8L4.5 10.5M11.5 5.5L14 8L11.5 10.5"),
        new("VSpacer", "vspacer", "com.intellij.uiDesigner.core.Spacer", 6, 1, 0, 2, null, null, false, "M8 2V14M5.5 4.5L8 2L10.5 4.5M5.5 11.5L8 14L10.5 11.5"),
        new("JPanel", "grid", "javax.swing.JPanel", 3, 3, 0, 3, null, null, false, FxmlCatalog.Box(2.5, 2.5, 11, 11, 1.5)),
        new("JScrollPane", "scrollpane", "javax.swing.JScrollPane", 7, 7, 0, 3, null, null, false, FxmlCatalog.Box(2.5, 2.5, 11, 11, 1.5) + "M10.5 2.5V13.5M10.5 5H13.5"),
        Of("JButton", 0, 3, 0, 1, null, "Button", true, FxmlCatalog.Box(1.5, 4.5, 13, 7, 3.5)),
        Of("JRadioButton", 0, 3, 8, 0, null, "RadioButton", true, FxmlCatalog.Ring(8, 8, 5.5) + FxmlCatalog.Ring(8, 8, 2)),
        Of("JCheckBox", 0, 3, 8, 0, null, "CheckBox", true, FxmlCatalog.Box(2.5, 2.5, 11, 11, 2) + "M5.2 8.2L7.2 10.2L11 6"),
        Of("JLabel", 0, 0, 8, 0, null, "Label", false, "M4 13L8 3L12 13M5.6 9.2H10.4"),
        Of("JTextField", 0, 6, 8, 1, new FormSize(150, -1), null, true, FxmlCatalog.Box(1.5, 4.5, 13, 7, 1.5) + "M4.5 6.5V9.5"),
        Of("JPasswordField", 0, 6, 8, 1, new FormSize(150, -1), null, true, FxmlCatalog.Box(1.5, 4.5, 13, 7, 1.5) + FxmlCatalog.Ring(5, 8, 0.5) + FxmlCatalog.Ring(8, 8, 0.5) + FxmlCatalog.Ring(11, 8, 0.5)),
        Of("JFormattedTextField", 0, 6, 8, 1, new FormSize(150, -1), null, true, FxmlCatalog.Box(1.5, 4.5, 13, 7, 1.5) + "M4.5 9.5L6 6.5M7 9.5H11"),
        Of("JTextArea", 6, 6, 0, 3, new FormSize(150, 50), null, true, FxmlCatalog.Box(1.5, 2.5, 13, 11, 1.5) + "M4.5 6H11.5M4.5 8.5H11.5M4.5 11H8.5"),
        Of("JTextPane", 6, 6, 0, 3, new FormSize(150, 50), null, true, FxmlCatalog.Box(1.5, 2.5, 13, 11, 1.5) + "M4.5 6H11.5M4.5 8.5H9.5"),
        Of("JEditorPane", 6, 6, 0, 3, new FormSize(150, 50), null, true, FxmlCatalog.Box(1.5, 2.5, 13, 11, 1.5) + "M4.5 6H7.5M4.5 8.5H11.5M4.5 11H10"),
        Of("JComboBox", 0, 2, 8, 1, null, null, true, FxmlCatalog.Box(1.5, 4.5, 13, 7, 1.5) + "M9.5 4.5V11.5M11 7.3L12 8.3L13 7.3"),
        Of("JTable", 6, 6, 0, 3, new FormSize(150, 50), null, true, FxmlCatalog.Box(1.5, 2.5, 13, 11, 1.5) + "M1.5 6.2H14.5M1.5 9.8H14.5M8 2.5V13.5"),
        Of("JList", 6, 2, 0, 3, new FormSize(150, 50), null, true, FxmlCatalog.Box(1.5, 2.5, 13, 11, 1.5) + "M1.5 6.2H14.5M1.5 9.8H14.5"),
        Of("JTree", 6, 6, 0, 3, new FormSize(150, 50), null, true, "M3 2.5V11.5H7M3 6.5H7M8.5 5H13M8.5 10H13"),
        Of("JTabbedPane", 3, 3, 0, 3, new FormSize(200, 200), null, true, FxmlCatalog.Box(1.5, 5.5, 13, 8, 1.5) + "M2.5 5.5V3H7V5.5M7 3.5H11V5.5", "tabbedpane"),
        Of("JSplitPane", 3, 3, 0, 3, new FormSize(200, 200), null, false, FxmlCatalog.Box(1.5, 2.5, 13, 11, 1.5) + "M8 2.5V13.5", "splitpane"),
        Of("JSpinner", 0, 6, 8, 1, null, null, true, FxmlCatalog.Box(1.5, 4.5, 13, 7, 1.5) + "M10.5 4.5V11.5M11.5 7L12.3 6.2L13.1 7M11.5 9L12.3 9.8L13.1 9"),
        Of("JSlider", 0, 6, 8, 1, null, null, true, "M2 8H14" + FxmlCatalog.Ring(6, 8, 1.8)),
        Of("JSeparator", 6, 6, 0, 3, null, null, false, "M2 8H14"),
        Of("JProgressBar", 0, 6, 0, 1, null, null, true, FxmlCatalog.Box(1.5, 5.5, 13, 5, 1.5) + "M3.5 8H8.5"),
        Of("JToolBar", 0, 6, 0, 1, new FormSize(-1, 20), null, false, FxmlCatalog.Box(1.5, 4.5, 13, 7, 1.5) + "M5 6.5V9.5M8 6.5V9.5M11 6.5V9.5", "toolbar"),
        new("JToolBar.Separator", "component", "javax.swing.JToolBar$Separator", 0, 0, 0, 1, null, null, false, "M8 3V13"),
        Of("JScrollBar", 6, 0, 0, 2, null, null, true, FxmlCatalog.Box(5.5, 1.5, 5, 13, 1.5) + "M5.5 5.5H10.5M5.5 9H10.5"),
    ];

    /// <summary>GridLayoutManager's size policies by their bits (can shrink 1, can grow 2, want grow 4), as the Property
    /// editor names them.</summary>
    public static readonly IReadOnlyList<string> SizePolicies =
    [
        "Fixed", "Can Shrink", "Can Grow", "Can Shrink, Can Grow", "Want Grow", "Can Shrink, Want Grow", "Can Grow, Want Grow", "Can Shrink, Can Grow, Want Grow",
    ];

    /// <summary>A component's horizontal align, from its anchor (west 8, east 4) and fill (horizontal 1).</summary>
    public static readonly IReadOnlyList<string> HorizontalAligns = ["Left", "Center", "Right", "Fill"];

    /// <summary>A component's vertical align, from its anchor (north 1, south 2) and fill (vertical 2).</summary>
    public static readonly IReadOnlyList<string> VerticalAligns = ["Top", "Center", "Bottom", "Fill"];

    /// <summary><c>horizontalAlignment</c>'s <c>SwingConstants</c>, by name.</summary>
    public static readonly IReadOnlyList<(string Name, int Value)> Alignments = [("Left", 2), ("Center", 0), ("Right", 4), ("Leading", 10), ("Trailing", 11)];

    private static readonly HashSet<string> Buttons = ["javax.swing.JButton", "javax.swing.JRadioButton", "javax.swing.JCheckBox", "javax.swing.JToggleButton"];
    private static readonly HashSet<string> Fields = ["javax.swing.JTextField", "javax.swing.JPasswordField", "javax.swing.JFormattedTextField"];
    private static readonly HashSet<string> Panes = ["javax.swing.JTextArea", "javax.swing.JTextPane", "javax.swing.JEditorPane"];

    /// <summary>The palette entry of a name (<c>JButton</c>), or null.</summary>
    public static FormPaletteEntry? Entry(string name) => Palette.FirstOrDefault(e => e.Name == name);

    /// <summary>The palette entry of a class (<c>javax.swing.JButton</c>), or null.</summary>
    public static FormPaletteEntry? EntryOf(string className) => Palette.FirstOrDefault(e => e.ClassName == className && e.Element is not ("hspacer" or "vspacer"));

    /// <summary>The <c>&lt;properties&gt;</c> the Property editor lists for a class, curated: its text where it shows one,
    /// its items for a combo box or list, then what most components share.</summary>
    public static IReadOnlyList<string> PropertiesOf(string className)
    {
        if (Buttons.Contains(className))
        {
            return className == "javax.swing.JButton"
                ? ["text", "toolTipText", "enabled", "horizontalAlignment", "font"]
                : ["text", "selected", "toolTipText", "enabled", "horizontalAlignment", "font"];
        }
        return className switch
        {
            "javax.swing.JLabel" => ["text", "toolTipText", "enabled", "horizontalAlignment", "font"],
            _ when Fields.Contains(className) => ["text", "toolTipText", "enabled", "editable", "horizontalAlignment", "columns", "font"],
            "javax.swing.JTextArea" => ["text", "toolTipText", "enabled", "editable", "columns", "font"],
            _ when Panes.Contains(className) => ["text", "toolTipText", "enabled", "editable", "font"],
            "javax.swing.JComboBox" => ["model", "toolTipText", "enabled", "editable", "font"],
            "javax.swing.JList" => ["model", "toolTipText", "enabled", "font"],
            _ => ["toolTipText", "enabled", "font"],
        };
    }

    /// <summary>Whether a property is on or off (<c>enabled</c>, <c>editable</c>, <c>selected</c>).</summary>
    public static bool IsFlag(string property) => property is "enabled" or "editable" or "selected";

    /// <summary>A horizontal align from a component's anchor and fill.</summary>
    public static string HorizontalAlign(int anchor, int fill) =>
        (fill & 1) != 0 ? "Fill" : (anchor & 8) != 0 ? "Left" : (anchor & 4) != 0 ? "Right" : "Center";

    /// <summary>A vertical align from a component's anchor and fill.</summary>
    public static string VerticalAlign(int anchor, int fill) =>
        (fill & 2) != 0 ? "Fill" : (anchor & 1) != 0 ? "Top" : (anchor & 2) != 0 ? "Bottom" : "Center";

    /// <summary>The anchor and fill a horizontal align gives, the vertical bits kept.</summary>
    public static (int Anchor, int Fill) WithHorizontalAlign(int anchor, int fill, string align)
    {
        anchor &= ~(8 | 4);
        fill &= ~1;
        return align switch
        {
            "Left" => (anchor | 8, fill),
            "Right" => (anchor | 4, fill),
            "Fill" => (anchor, fill | 1),
            _ => (anchor, fill),
        };
    }

    /// <summary>The anchor and fill a vertical align gives, the horizontal bits kept.</summary>
    public static (int Anchor, int Fill) WithVerticalAlign(int anchor, int fill, string align)
    {
        anchor &= ~(1 | 2);
        fill &= ~2;
        return align switch
        {
            "Top" => (anchor | 1, fill),
            "Bottom" => (anchor | 2, fill),
            "Fill" => (anchor, fill | 2),
            _ => (anchor, fill),
        };
    }

    /// <summary>A size policy's words, or its number where it has none.</summary>
    public static string SizePolicy(int policy) =>
        policy >= 0 && policy < SizePolicies.Count ? SizePolicies[policy] : policy.ToString(CultureInfo.InvariantCulture);

    /// <summary>A field named for a class as IntelliJ names it on a drop (<c>JButton</c> → <c>button</c>), before its number.</summary>
    public static string FieldStem(string className)
    {
        string simple = className[(className.LastIndexOfAny(['.', '$']) + 1)..];
        if (simple.Length > 1 && simple[0] == 'J' && char.IsUpper(simple[1]))
        {
            simple = simple[1..];
        }
        return simple.Length == 0 ? "component" : char.ToLowerInvariant(simple[0]) + simple[1..];
    }

    private static FormPaletteEntry Of(string name, int v, int h, int anchor, int fill, FormSize? preferred, string? text, bool bound, string icon, string element = "component") =>
        new(name, element, "javax.swing." + name, v, h, anchor, fill, preferred, text, bound, icon);
}
