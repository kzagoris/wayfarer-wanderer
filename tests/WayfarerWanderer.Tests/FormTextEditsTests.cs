using Avalonia;
using Passenger.Core;
using Passenger.Text;
using WayfarerWanderer.App.Designer;
using WayfarerWanderer.App.Forms;

namespace WayfarerWanderer.Tests;

/// <summary>The form designer's edits (Step 4 of the Swing form designer), each checked as the exact text IntelliJ writes:
/// two spaces a level, IntelliJ's element and attribute order, empty elements self-closing, new ids five hex digits and
/// the palette's default constraints; drops into a grid's cell or a new row or column renumbering the siblings, into
/// BorderLayout and FlowLayout; deleting and moving; field names, custom create, properties and item lists; a
/// container's layout, gaps, margins and border title; and grid constraints and sizes.</summary>
public sealed class FormTextEditsTests
{
    /// <summary>L11's form with its text field alone, as IntelliJ writes it.</summary>
    private const string OneField = """
        <?xml version="1.0" encoding="UTF-8"?>
        <form xmlns="http://www.intellij.com/uidesigner/form/" version="1" bind-to-class="Main">
          <grid id="27dc6" binding="panel1" layout-manager="GridLayoutManager" row-count="1" column-count="1" same-size-horizontally="false" same-size-vertically="false" hgap="-1" vgap="-1">
            <margin top="0" left="0" bottom="0" right="0"/>
            <constraints>
              <xy x="20" y="20" width="500" height="400"/>
            </constraints>
            <properties/>
            <border type="none"/>
            <children>
              <component id="a1b2c" class="javax.swing.JTextField" binding="results">
                <constraints>
                  <grid row="0" column="0" row-span="1" col-span="1" vsize-policy="0" hsize-policy="6" anchor="8" fill="1" indent="0" use-parent-layout="false">
                    <preferred-size width="150" height="-1"/>
                  </grid>
                </constraints>
                <properties/>
              </component>
            </children>
          </grid>
        </form>

        """;

    /// <summary>A new form as IntelliJ's New › GUI Form writes it: a root JPanel, a 1 × 1 grid and nothing in it.</summary>
    private const string Empty = """
        <?xml version="1.0" encoding="UTF-8"?>
        <form xmlns="http://www.intellij.com/uidesigner/form/" version="1" bind-to-class="Counter">
          <grid id="27dc6" binding="contentPane" layout-manager="GridLayoutManager" row-count="1" column-count="1" same-size-horizontally="false" same-size-vertically="false" hgap="-1" vgap="-1">
            <margin top="0" left="0" bottom="0" right="0"/>
            <constraints>
              <xy x="20" y="20" width="500" height="400"/>
            </constraints>
            <properties/>
            <border type="none"/>
            <children/>
          </grid>
        </form>

        """;

    private const string Main = FormDocumentModelTests.Main;

    [Fact]
    public void AButtonDroppedUnderTheTextFieldTakesANewRowWithIntelliJsDefaultsAndAFieldOfItsOwn()
    {
        FormDocumentModel model = FormDocumentModel.Parse(OneField);
        FormEdit edit = FormTextEdits.Insert(model, FormPlace.NewRow(model.Root!, 1, 0), FormCatalog.Entry("JButton")!, Ids("d3e4f"))!;
        string expected = OneField
            .Replace("row-count=\"1\"", "row-count=\"2\"", StringComparison.Ordinal)
            .Replace("""
                    <properties/>
                  </component>
                </children>
            """, """
                    <properties/>
                  </component>
                  <component id="d3e4f" class="javax.swing.JButton" binding="button1" default-binding="true">
                    <constraints>
                      <grid row="1" column="0" row-span="1" col-span="1" vsize-policy="0" hsize-policy="3" anchor="0" fill="1" indent="0" use-parent-layout="false"/>
                    </constraints>
                    <properties>
                      <text value="Button"/>
                    </properties>
                  </component>
                </children>
            """, StringComparison.Ordinal);
        string made = Apply(OneField, edit);
        Assert.Equal(expected, made);
        Assert.Equal("Drop JButton", edit.Words);
        Assert.Equal("button1", edit.Bound);
        Assert.Equal(made.IndexOf("<component id=\"d3e4f\"", StringComparison.Ordinal) + 1, edit.Select);
        Assert.Equal(["JPanel panel1", "JTextField results", "JButton button1"], FormDocumentModel.Parse(made).Nodes.Select(n => n.Label));
    }

    [Fact]
    public void TheFirstDropIntoAnEmptyPanelTakesItsFirstCellAndOpensItsChildren()
    {
        FormDocumentModel model = FormDocumentModel.Parse(Empty);
        Assert.Equal(FormPlaceKind.Cell, FormTextEdits.PlaceIn(model.Root!)!.Kind);
        FormEdit edit = FormTextEdits.Insert(model, FormTextEdits.PlaceIn(model.Root!)!, FormCatalog.Entry("JLabel")!, Ids("0c0de"))!;
        Assert.Equal(Empty.Replace("    <children/>\n", """
                <children>
                  <component id="0c0de" class="javax.swing.JLabel">
                    <constraints>
                      <grid row="0" column="0" row-span="1" col-span="1" vsize-policy="0" hsize-policy="0" anchor="8" fill="0" indent="0" use-parent-layout="false"/>
                    </constraints>
                    <properties>
                      <text value="Label"/>
                    </properties>
                  </component>
                </children>

            """, StringComparison.Ordinal), Apply(Empty, edit));
        Assert.Null(edit.Bound);
    }

    [Fact]
    public void ARowOrColumnInsertedRenumbersTheSiblingsPastItAndWidensThoseSpanningIt()
    {
        FormDocumentModel model = FormDocumentModel.Parse(Main);
        string above = Apply(Main, FormTextEdits.Insert(model, FormPlace.NewRow(model.Root!, 0, 0), FormCatalog.Entry("JLabel")!, Ids("0c0de"))!);
        Assert.Contains("row-count=\"3\" column-count=\"1\"", above, StringComparison.Ordinal);
        Assert.Contains("<grid row=\"1\" column=\"0\" row-span=\"1\" col-span=\"1\" vsize-policy=\"0\" hsize-policy=\"6\"", above, StringComparison.Ordinal);
        Assert.Contains("<grid row=\"2\" column=\"0\" row-span=\"1\" col-span=\"1\" vsize-policy=\"0\" hsize-policy=\"3\"", above, StringComparison.Ordinal);
        Assert.Contains("<grid row=\"0\" column=\"0\" row-span=\"1\" col-span=\"1\" vsize-policy=\"0\" hsize-policy=\"0\" anchor=\"8\"", above, StringComparison.Ordinal);

        // A column right of the text field; the button spanning both columns is widened.
        string spanning = Main.Replace("row=\"1\" column=\"0\" row-span=\"1\" col-span=\"1\"", "row=\"1\" column=\"0\" row-span=\"1\" col-span=\"2\"", StringComparison.Ordinal)
            .Replace("column-count=\"1\"", "column-count=\"2\"", StringComparison.Ordinal);
        model = FormDocumentModel.Parse(spanning);
        string right = Apply(spanning, FormTextEdits.Insert(model, FormPlace.NewColumn(model.Root!, 0, 1), FormCatalog.Entry("HSpacer")!, Ids("5ace1"))!);
        Assert.Equal(spanning
            .Replace("column-count=\"2\"", "column-count=\"3\"", StringComparison.Ordinal)
            .Replace("row=\"1\" column=\"0\" row-span=\"1\" col-span=\"2\"", "row=\"1\" column=\"0\" row-span=\"1\" col-span=\"3\"", StringComparison.Ordinal)
            .Replace("""
                  </component>
                </children>
            """, """
                  </component>
                  <hspacer id="5ace1">
                    <constraints>
                      <grid row="0" column="1" row-span="1" col-span="1" vsize-policy="1" hsize-policy="6" anchor="0" fill="1" indent="0" use-parent-layout="false"/>
                    </constraints>
                  </hspacer>
                </children>
            """, StringComparison.Ordinal), right);

        // A column at the left moves both on.
        model = FormDocumentModel.Parse(Main);
        string left = Apply(Main, FormTextEdits.Insert(model, FormPlace.NewColumn(model.Root!, 1, 0), FormCatalog.Entry("VSpacer")!, Ids("5ace2"))!);
        Assert.Contains("row-count=\"2\" column-count=\"2\"", left, StringComparison.Ordinal);
        Assert.Contains("<grid row=\"0\" column=\"1\" row-span=\"1\" col-span=\"1\" vsize-policy=\"0\" hsize-policy=\"6\"", left, StringComparison.Ordinal);
        Assert.Contains("<grid row=\"1\" column=\"1\" row-span=\"1\" col-span=\"1\" vsize-policy=\"0\" hsize-policy=\"3\"", left, StringComparison.Ordinal);
        Assert.Contains("<grid row=\"1\" column=\"0\" row-span=\"1\" col-span=\"1\" vsize-policy=\"6\" hsize-policy=\"1\" anchor=\"0\" fill=\"2\"", left, StringComparison.Ordinal);

        // A taken cell takes nothing.
        Assert.Null(FormTextEdits.Insert(model, FormPlace.Cell(model.Root!, 1, 0), FormCatalog.Entry("JLabel")!));
    }

    [Fact]
    public void ABorderLayoutTakesAComponentInAFreeRegionAndAFlowLayoutInItsOrder()
    {
        string border = Empty.Replace(
            "layout-manager=\"GridLayoutManager\" row-count=\"1\" column-count=\"1\" same-size-horizontally=\"false\" same-size-vertically=\"false\" hgap=\"-1\" vgap=\"-1\">\n    <margin top=\"0\" left=\"0\" bottom=\"0\" right=\"0\"/>\n",
            "layout-manager=\"BorderLayout\" hgap=\"0\" vgap=\"0\">\n", StringComparison.Ordinal);
        FormDocumentModel model = FormDocumentModel.Parse(border);
        Assert.Equal(FormHolds.Border, FormTextEdits.HoldsOf(model.Root!));
        string north = Apply(border, FormTextEdits.Insert(model, FormPlace.InRegion(model.Root!, "North"), FormCatalog.Entry("JLabel")!, Ids("10001"))!);
        Assert.Equal(border.Replace("    <children/>\n", """
                <children>
                  <component id="10001" class="javax.swing.JLabel">
                    <constraints border-constraint="North"/>
                    <properties>
                      <text value="Label"/>
                    </properties>
                  </component>
                </children>

            """, StringComparison.Ordinal), north);
        model = FormDocumentModel.Parse(north);
        Assert.Null(FormTextEdits.Insert(model, FormPlace.InRegion(model.Root!, "North"), FormCatalog.Entry("JButton")!));
        Assert.Equal("Center", FormTextEdits.FreeRegion(model.Root!));
        string center = Apply(north, FormTextEdits.Insert(model, FormTextEdits.PlaceIn(model.Root!)!, FormCatalog.Entry("JTextArea")!, Ids("10002"))!);
        Assert.Contains("""
                  <component id="10002" class="javax.swing.JTextArea" binding="textArea1" default-binding="true">
                    <constraints border-constraint="Center"/>
                    <properties/>
                  </component>
            """, center, StringComparison.Ordinal);

        // FlowLayout: before the label, by its order.
        string flow = north.Replace("layout-manager=\"BorderLayout\" hgap=\"0\" vgap=\"0\"", "layout-manager=\"FlowLayout\" hgap=\"5\" vgap=\"5\" flow-align=\"1\"", StringComparison.Ordinal)
            .Replace("<constraints border-constraint=\"North\"/>", "<constraints/>", StringComparison.Ordinal);
        model = FormDocumentModel.Parse(flow);
        string first = Apply(flow, FormTextEdits.Insert(model, FormPlace.At(model.Root!, 0), FormCatalog.Entry("JCheckBox")!, Ids("10003"))!);
        Assert.Contains("""
                <children>
                  <component id="10003" class="javax.swing.JCheckBox" binding="checkBox1" default-binding="true">
                    <constraints/>
                    <properties>
                      <text value="CheckBox"/>
                    </properties>
                  </component>
                  <component id="10001" class="javax.swing.JLabel">
            """, first, StringComparison.Ordinal);
    }

    [Fact]
    public void ContainersFromThePaletteAreWrittenAsIntelliJWritesThem()
    {
        FormDocumentModel model = FormDocumentModel.Parse(Empty);
        string panel = Apply(Empty, FormTextEdits.Insert(model, FormPlace.Cell(model.Root!, 0, 0), FormCatalog.Entry("JPanel")!, Ids("20001"))!);
        Assert.Contains("""
                <children>
                  <grid id="20001" layout-manager="GridLayoutManager" row-count="1" column-count="1" same-size-horizontally="false" same-size-vertically="false" hgap="-1" vgap="-1">
                    <margin top="0" left="0" bottom="0" right="0"/>
                    <constraints>
                      <grid row="0" column="0" row-span="1" col-span="1" vsize-policy="3" hsize-policy="3" anchor="0" fill="3" indent="0" use-parent-layout="false"/>
                    </constraints>
                    <properties/>
                    <border type="none"/>
                    <children/>
                  </grid>
                </children>
            """, panel, StringComparison.Ordinal);

        // A scroll pane, then a list dropped into it; and a tabbed pane whose tab is named.
        model = FormDocumentModel.Parse(panel);
        FormNode inner = model.Nodes.Single(n => n.Id == "20001");
        string scroll = Apply(panel, FormTextEdits.Insert(model, FormPlace.Cell(inner, 0, 0), FormCatalog.Entry("JScrollPane")!, Ids("20002"))!);
        model = FormDocumentModel.Parse(scroll);
        FormNode pane = model.Nodes.Single(n => n.Id == "20002");
        Assert.Equal(FormHolds.ScrollPane, FormTextEdits.HoldsOf(pane));
        string list = Apply(scroll, FormTextEdits.Insert(model, FormTextEdits.PlaceIn(pane)!, FormCatalog.Entry("JList")!, Ids("20003"))!);
        Assert.Contains("""
                      <scrollpane id="20002">
                        <constraints>
                          <grid row="0" column="0" row-span="1" col-span="1" vsize-policy="7" hsize-policy="7" anchor="0" fill="3" indent="0" use-parent-layout="false"/>
                        </constraints>
                        <properties/>
                        <border type="none"/>
                        <children>
                          <component id="20003" class="javax.swing.JList" binding="list1" default-binding="true">
                            <constraints/>
                            <properties/>
                          </component>
                        </children>
                      </scrollpane>
            """, list, StringComparison.Ordinal);
        Assert.Null(FormTextEdits.PlaceIn(FormDocumentModel.Parse(list).Nodes.Single(n => n.Id == "20002")));

        model = FormDocumentModel.Parse(Empty);
        string tabs = Apply(Empty, FormTextEdits.Insert(model, FormPlace.Cell(model.Root!, 0, 0), FormCatalog.Entry("JTabbedPane")!, Ids("30001"))!);
        Assert.Contains("""
                  <tabbedpane id="30001" binding="tabbedPane1" default-binding="true">
                    <constraints>
                      <grid row="0" column="0" row-span="1" col-span="1" vsize-policy="3" hsize-policy="3" anchor="0" fill="3" indent="0" use-parent-layout="false">
                        <preferred-size width="200" height="200"/>
                      </grid>
                    </constraints>
                    <properties/>
                    <border type="none"/>
                    <children/>
                  </tabbedpane>
            """, tabs, StringComparison.Ordinal);
        model = FormDocumentModel.Parse(tabs);
        string tab = Apply(tabs, FormTextEdits.Insert(model, FormTextEdits.PlaceIn(model.Nodes.Single(n => n.Id == "30001"))!, FormCatalog.Entry("JPanel")!, Ids("30002"))!);
        Assert.Contains("""
                      <grid id="30002" layout-manager="GridLayoutManager" row-count="1" column-count="1" same-size-horizontally="false" same-size-vertically="false" hgap="-1" vgap="-1">
                        <margin top="0" left="0" bottom="0" right="0"/>
                        <constraints>
                          <tabbedpane title="Untitled"/>
                        </constraints>
            """, tab, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("HSpacer", "vsize-policy=\"1\" hsize-policy=\"6\" anchor=\"0\" fill=\"1\"", null)]
    [InlineData("VSpacer", "vsize-policy=\"6\" hsize-policy=\"1\" anchor=\"0\" fill=\"2\"", null)]
    [InlineData("JPanel", "vsize-policy=\"3\" hsize-policy=\"3\" anchor=\"0\" fill=\"3\"", null)]
    [InlineData("JScrollPane", "vsize-policy=\"7\" hsize-policy=\"7\" anchor=\"0\" fill=\"3\"", null)]
    [InlineData("JButton", "vsize-policy=\"0\" hsize-policy=\"3\" anchor=\"0\" fill=\"1\"", null)]
    [InlineData("JRadioButton", "vsize-policy=\"0\" hsize-policy=\"3\" anchor=\"8\" fill=\"0\"", null)]
    [InlineData("JCheckBox", "vsize-policy=\"0\" hsize-policy=\"3\" anchor=\"8\" fill=\"0\"", null)]
    [InlineData("JLabel", "vsize-policy=\"0\" hsize-policy=\"0\" anchor=\"8\" fill=\"0\"", null)]
    [InlineData("JTextField", "vsize-policy=\"0\" hsize-policy=\"6\" anchor=\"8\" fill=\"1\"", "<preferred-size width=\"150\" height=\"-1\"/>")]
    [InlineData("JPasswordField", "vsize-policy=\"0\" hsize-policy=\"6\" anchor=\"8\" fill=\"1\"", "<preferred-size width=\"150\" height=\"-1\"/>")]
    [InlineData("JFormattedTextField", "vsize-policy=\"0\" hsize-policy=\"6\" anchor=\"8\" fill=\"1\"", "<preferred-size width=\"150\" height=\"-1\"/>")]
    [InlineData("JTextArea", "vsize-policy=\"6\" hsize-policy=\"6\" anchor=\"0\" fill=\"3\"", "<preferred-size width=\"150\" height=\"50\"/>")]
    [InlineData("JTextPane", "vsize-policy=\"6\" hsize-policy=\"6\" anchor=\"0\" fill=\"3\"", "<preferred-size width=\"150\" height=\"50\"/>")]
    [InlineData("JEditorPane", "vsize-policy=\"6\" hsize-policy=\"6\" anchor=\"0\" fill=\"3\"", "<preferred-size width=\"150\" height=\"50\"/>")]
    [InlineData("JComboBox", "vsize-policy=\"0\" hsize-policy=\"2\" anchor=\"8\" fill=\"1\"", null)]
    [InlineData("JTable", "vsize-policy=\"6\" hsize-policy=\"6\" anchor=\"0\" fill=\"3\"", "<preferred-size width=\"150\" height=\"50\"/>")]
    [InlineData("JList", "vsize-policy=\"6\" hsize-policy=\"2\" anchor=\"0\" fill=\"3\"", "<preferred-size width=\"150\" height=\"50\"/>")]
    [InlineData("JTree", "vsize-policy=\"6\" hsize-policy=\"6\" anchor=\"0\" fill=\"3\"", "<preferred-size width=\"150\" height=\"50\"/>")]
    [InlineData("JTabbedPane", "vsize-policy=\"3\" hsize-policy=\"3\" anchor=\"0\" fill=\"3\"", "<preferred-size width=\"200\" height=\"200\"/>")]
    [InlineData("JSplitPane", "vsize-policy=\"3\" hsize-policy=\"3\" anchor=\"0\" fill=\"3\"", "<preferred-size width=\"200\" height=\"200\"/>")]
    [InlineData("JSpinner", "vsize-policy=\"0\" hsize-policy=\"6\" anchor=\"8\" fill=\"1\"", null)]
    [InlineData("JSlider", "vsize-policy=\"0\" hsize-policy=\"6\" anchor=\"8\" fill=\"1\"", null)]
    [InlineData("JSeparator", "vsize-policy=\"6\" hsize-policy=\"6\" anchor=\"0\" fill=\"3\"", null)]
    [InlineData("JProgressBar", "vsize-policy=\"0\" hsize-policy=\"6\" anchor=\"0\" fill=\"1\"", null)]
    [InlineData("JToolBar", "vsize-policy=\"0\" hsize-policy=\"6\" anchor=\"0\" fill=\"1\"", "<preferred-size width=\"-1\" height=\"20\"/>")]
    [InlineData("JToolBar.Separator", "vsize-policy=\"0\" hsize-policy=\"0\" anchor=\"0\" fill=\"1\"", null)]
    [InlineData("JScrollBar", "vsize-policy=\"6\" hsize-policy=\"0\" anchor=\"0\" fill=\"2\"", null)]
    public void EveryPaletteEntryGoesInWithIntelliJsDefaultConstraints(string name, string policies, string? preferred)
    {
        FormDocumentModel model = FormDocumentModel.Parse(Empty);
        string made = Apply(Empty, FormTextEdits.Insert(model, FormPlace.Cell(model.Root!, 0, 0), FormCatalog.Entry(name)!, Ids("4a4a4"))!);
        string grid = $"<grid row=\"0\" column=\"0\" row-span=\"1\" col-span=\"1\" {policies} indent=\"0\" use-parent-layout=\"false\"";
        Assert.Contains(preferred is null ? grid + "/>" : $"{grid}>\n            {preferred}\n          </grid>", made, StringComparison.Ordinal);
        FormNode node = FormDocumentModel.Parse(made).Nodes.Single(n => n.Id == "4a4a4");
        Assert.Equal(FormCatalog.Entry(name)!.ClassName, node.ClassName);
    }

    [Fact]
    public void ThePaletteIsIntelliJsSwingGroupInItsOrder()
    {
        Assert.Equal(
            ["HSpacer", "VSpacer", "JPanel", "JScrollPane", "JButton", "JRadioButton", "JCheckBox", "JLabel", "JTextField", "JPasswordField",
             "JFormattedTextField", "JTextArea", "JTextPane", "JEditorPane", "JComboBox", "JTable", "JList", "JTree", "JTabbedPane",
             "JSplitPane", "JSpinner", "JSlider", "JSeparator", "JProgressBar", "JToolBar", "JToolBar.Separator", "JScrollBar"],
            FormCatalog.Palette.Select(e => e.Name));
        Assert.All(FormCatalog.Palette, e => Assert.Equal(FormCatalog.Swing, e.Group));
        Assert.DoesNotContain("FormLayout", FormCatalog.LayoutManagers);
    }

    /// <summary>A login grid of two rows and two columns: a label and a text field that wants to grow in row 0, a button
    /// spanning both columns of row 1.</summary>
    private const string Login = """
        <?xml version="1.0" encoding="UTF-8"?>
        <form xmlns="http://www.intellij.com/uidesigner/form/" version="1" bind-to-class="Login">
          <grid id="27dc6" binding="contentPane" layout-manager="GridLayoutManager" row-count="2" column-count="2" same-size-horizontally="false" same-size-vertically="false" hgap="-1" vgap="-1">
            <margin top="0" left="0" bottom="0" right="0"/>
            <constraints>
              <xy x="20" y="20" width="500" height="400"/>
            </constraints>
            <properties/>
            <border type="none"/>
            <children>
              <component id="1abe1" class="javax.swing.JLabel">
                <constraints>
                  <grid row="0" column="0" row-span="1" col-span="1" vsize-policy="0" hsize-policy="0" anchor="8" fill="0" indent="0" use-parent-layout="false"/>
                </constraints>
                <properties>
                  <text value="Username"/>
                </properties>
              </component>
              <component id="f1e1d" class="javax.swing.JTextField" binding="user">
                <constraints>
                  <grid row="0" column="1" row-span="1" col-span="1" vsize-policy="0" hsize-policy="6" anchor="8" fill="1" indent="0" use-parent-layout="false">
                    <preferred-size width="150" height="-1"/>
                  </grid>
                </constraints>
                <properties/>
              </component>
              <component id="0b0b0" class="javax.swing.JButton" binding="ok">
                <constraints>
                  <grid row="1" column="0" row-span="1" col-span="2" vsize-policy="0" hsize-policy="3" anchor="0" fill="1" indent="0" use-parent-layout="false"/>
                </constraints>
                <properties>
                  <text value="OK"/>
                </properties>
              </component>
            </children>
          </grid>
        </form>

        """;

    private const string LoginLabel = """
              <component id="1abe1" class="javax.swing.JLabel">
                <constraints>
                  <grid row="0" column="0" row-span="1" col-span="1" vsize-policy="0" hsize-policy="0" anchor="8" fill="0" indent="0" use-parent-layout="false"/>
                </constraints>
                <properties>
                  <text value="Username"/>
                </properties>
              </component>

        """;

    private const string LoginButton = """
              <component id="0b0b0" class="javax.swing.JButton" binding="ok">
                <constraints>
                  <grid row="1" column="0" row-span="1" col-span="2" vsize-policy="0" hsize-policy="3" anchor="0" fill="1" indent="0" use-parent-layout="false"/>
                </constraints>
                <properties>
                  <text value="OK"/>
                </properties>
              </component>

        """;

    [Fact]
    public void AnEmptyRowOrColumnInsertedShiftsWhatIsAtOrPastItAndWidensWhatSpansAcrossIt()
    {
        FormDocumentModel model = FormDocumentModel.Parse(Login);
        FormNode grid = model.Root!;

        // Before column 1: the field moves on, the button spanning both columns spans the new one too.
        FormEdit before = FormTextEdits.InsertCells(model, grid, rows: false, 1)!;
        Assert.Equal(Login
            .Replace("row-count=\"2\" column-count=\"2\"", "row-count=\"2\" column-count=\"3\"", StringComparison.Ordinal)
            .Replace("<grid row=\"0\" column=\"1\"", "<grid row=\"0\" column=\"2\"", StringComparison.Ordinal)
            .Replace("row=\"1\" column=\"0\" row-span=\"1\" col-span=\"2\"", "row=\"1\" column=\"0\" row-span=\"1\" col-span=\"3\"", StringComparison.Ordinal),
            Apply(Login, before));
        Assert.Equal("Insert column", before.Words);
        Assert.Equal(grid.NameStart, before.Select);

        // After the last row: an empty row, nothing else moves.
        FormEdit after = FormTextEdits.InsertCells(model, grid, rows: true, 2)!;
        Assert.Equal(Login.Replace("row-count=\"2\"", "row-count=\"3\"", StringComparison.Ordinal), Apply(Login, after));
        Assert.Equal("Insert row", after.Words);

        // Before row 0: everything moves down.
        string top = Apply(Login, FormTextEdits.InsertCells(model, grid, rows: true, 0)!);
        Assert.Equal(Login
            .Replace("row-count=\"2\"", "row-count=\"3\"", StringComparison.Ordinal)
            .Replace("<grid row=\"1\"", "<grid row=\"2\"", StringComparison.Ordinal)
            .Replace("<grid row=\"0\"", "<grid row=\"1\"", StringComparison.Ordinal), top);

        // Not past the end, and not into a panel that is no GridLayoutManager.
        Assert.Null(FormTextEdits.InsertCells(model, grid, rows: true, 3));
        Assert.Null(FormTextEdits.InsertCells(model, grid, rows: false, -1));
        Assert.Null(FormTextEdits.InsertCells(model, model.Nodes.Single(n => n.Binding == "user"), rows: true, 0));
    }

    [Fact]
    public void SplittingAColumnInsertsOneAfterItAndWidensWhateverEndsInIt()
    {
        FormDocumentModel model = FormDocumentModel.Parse(Login);
        FormNode grid = model.Root!;

        // Column 0: the label ends in it and spans the new column 1; the field moves to 2; the button spanning both
        // reaches over the new one too.
        FormEdit first = FormTextEdits.SplitCell(model, grid, rows: false, 0)!;
        Assert.Equal(Login
            .Replace("row-count=\"2\" column-count=\"2\"", "row-count=\"2\" column-count=\"3\"", StringComparison.Ordinal)
            .Replace("row=\"0\" column=\"0\" row-span=\"1\" col-span=\"1\"", "row=\"0\" column=\"0\" row-span=\"1\" col-span=\"2\"", StringComparison.Ordinal)
            .Replace("<grid row=\"0\" column=\"1\"", "<grid row=\"0\" column=\"2\"", StringComparison.Ordinal)
            .Replace("row=\"1\" column=\"0\" row-span=\"1\" col-span=\"2\"", "row=\"1\" column=\"0\" row-span=\"1\" col-span=\"3\"", StringComparison.Ordinal),
            Apply(Login, first));
        Assert.Equal("Split column", first.Words);
        Assert.Equal(grid.NameStart, first.Select);

        // Column 1: the field and the button end in it; the label does not move.
        string second = Apply(Login, FormTextEdits.SplitCell(model, grid, rows: false, 1)!);
        Assert.Equal(Login
            .Replace("row-count=\"2\" column-count=\"2\"", "row-count=\"2\" column-count=\"3\"", StringComparison.Ordinal)
            .Replace("row=\"0\" column=\"1\" row-span=\"1\" col-span=\"1\"", "row=\"0\" column=\"1\" row-span=\"1\" col-span=\"2\"", StringComparison.Ordinal)
            .Replace("row=\"1\" column=\"0\" row-span=\"1\" col-span=\"2\"", "row=\"1\" column=\"0\" row-span=\"1\" col-span=\"3\"", StringComparison.Ordinal),
            second);

        // Row 0: the label and the field span the new row 1, the button moves to row 2.
        string row = Apply(Login, FormTextEdits.SplitCell(model, grid, rows: true, 0)!);
        Assert.Equal(Login
            .Replace("row-count=\"2\"", "row-count=\"3\"", StringComparison.Ordinal)
            .Replace("row=\"0\" column=\"0\" row-span=\"1\"", "row=\"0\" column=\"0\" row-span=\"2\"", StringComparison.Ordinal)
            .Replace("row=\"0\" column=\"1\" row-span=\"1\"", "row=\"0\" column=\"1\" row-span=\"2\"", StringComparison.Ordinal)
            .Replace("<grid row=\"1\"", "<grid row=\"2\"", StringComparison.Ordinal), row);
        Assert.Null(FormTextEdits.SplitCell(model, grid, rows: true, 2));
    }

    [Fact]
    public void DeletingRowsOrColumnsTakesTheComponentsInThemShrinksThoseSpanningAndKeepsOneAtLeast()
    {
        FormDocumentModel model = FormDocumentModel.Parse(Login);
        FormNode grid = model.Root!;

        // Column 0 holds the label alone: it goes with it, the field moves back, the button spans one column.
        Assert.Equal(["JLabel"], FormTextEdits.HeldIn(grid, rows: false, [0]).Select(n => n.Label));
        FormEdit column = FormTextEdits.DeleteCells(model, grid, rows: false, [0])!;
        Assert.Equal(Login
            .Replace(LoginLabel, string.Empty, StringComparison.Ordinal)
            .Replace("row-count=\"2\" column-count=\"2\"", "row-count=\"2\" column-count=\"1\"", StringComparison.Ordinal)
            .Replace("<grid row=\"0\" column=\"1\"", "<grid row=\"0\" column=\"0\"", StringComparison.Ordinal)
            .Replace("row=\"1\" column=\"0\" row-span=\"1\" col-span=\"2\"", "row=\"1\" column=\"0\" row-span=\"1\" col-span=\"1\"", StringComparison.Ordinal),
            Apply(Login, column));
        Assert.Equal("Delete column", column.Words);
        Assert.Equal(grid.NameStart, column.Select);

        // Row 1 holds the button, which spans the row's whole width.
        Assert.Equal(["JButton ok"], FormTextEdits.HeldIn(grid, rows: true, [1]).Select(n => n.Label));
        Assert.Equal(Login
            .Replace(LoginButton, string.Empty, StringComparison.Ordinal)
            .Replace("row-count=\"2\"", "row-count=\"1\"", StringComparison.Ordinal),
            Apply(Login, FormTextEdits.DeleteCells(model, grid, rows: true, [1])!));

        // An empty row, inserted then deleted, gives the text back; nothing is held in it.
        string grown = Apply(Login, FormTextEdits.InsertCells(model, grid, rows: true, 1)!);
        model = FormDocumentModel.Parse(grown);
        Assert.Empty(FormTextEdits.HeldIn(model.Root!, rows: true, [1]));
        FormEdit empty = FormTextEdits.DeleteCells(model, model.Root!, rows: true, [1])!;
        Assert.Equal(Login, Apply(grown, empty));
        Assert.Equal("Delete row", empty.Words);

        // Two rows, taking every child: the panel's children written empty, one row left.
        grown = Apply(Login, FormTextEdits.InsertCells(FormDocumentModel.Parse(Login), grid, rows: true, 2)!);
        model = FormDocumentModel.Parse(grown);
        FormEdit both = FormTextEdits.DeleteCells(model, model.Root!, rows: true, [0, 1])!;
        string bare = Apply(grown, both);
        Assert.Contains("row-count=\"1\" column-count=\"2\"", bare, StringComparison.Ordinal);
        Assert.Contains("    <border type=\"none\"/>\n    <children/>\n  </grid>\n</form>\n", bare, StringComparison.Ordinal);
        Assert.Equal("Delete 2 rows", both.Words);

        // A grid keeps one row and one column.
        model = FormDocumentModel.Parse(Login);
        Assert.Null(FormTextEdits.DeleteCells(model, model.Root!, rows: true, [0, 1]));
        Assert.Null(FormTextEdits.DeleteCells(model, model.Root!, rows: false, [1, 0]));
        Assert.Null(FormTextEdits.DeleteCells(model, model.Root!, rows: false, [2]));
        Assert.Null(FormTextEdits.DeleteCells(FormDocumentModel.Parse(OneField), FormDocumentModel.Parse(OneField).Root!, rows: true, [0]));
    }

    [Fact]
    public void ARowOrColumnGrowsWhereAComponentInItAloneWantsToGrow()
    {
        FormDocumentModel model = FormDocumentModel.Parse(Login);
        // The field (hsize-policy 6: can and want grow) is alone in column 1; the button spanning both counts for neither.
        Assert.Equal([false, true], FormTextEdits.CellsGrow(model.Root!, rows: false));
        Assert.Equal([false, false], FormTextEdits.CellsGrow(model.Root!, rows: true));
        string tall = Login.Replace("row=\"1\" column=\"0\" row-span=\"1\" col-span=\"2\" vsize-policy=\"0\"", "row=\"1\" column=\"0\" row-span=\"1\" col-span=\"2\" vsize-policy=\"7\"", StringComparison.Ordinal);
        Assert.Equal([false, true], FormTextEdits.CellsGrow(FormDocumentModel.Parse(tall).Root!, rows: true));
    }

    [Fact]
    public void RowsAndColumnsMovedToAGapRenumberWhatIsInThemAndWhatTheyPassOver()
    {
        FormDocumentModel model = FormDocumentModel.Parse(Login);
        FormNode grid = model.Root!;
        string swapped = Login
            .Replace("<grid row=\"0\"", "<grid row=\"9\"", StringComparison.Ordinal)
            .Replace("<grid row=\"1\"", "<grid row=\"0\"", StringComparison.Ordinal)
            .Replace("<grid row=\"9\"", "<grid row=\"1\"", StringComparison.Ordinal);

        // Row 1 up before row 0, and row 0 down past row 1, come to the same text.
        FormEdit up = FormTextEdits.MoveCells(model, grid, rows: true, [1], 0)!;
        Assert.Equal(swapped, Apply(Login, up));
        Assert.Equal("Move row", up.Words);
        Assert.Equal(grid.NameStart, up.Select);
        Assert.Equal(swapped, Apply(Login, FormTextEdits.MoveCells(model, grid, rows: true, [0], 2)!));

        // Column 0 right past column 1: the label and the field change places, the button spanning both stays.
        FormEdit right = FormTextEdits.MoveCells(model, grid, rows: false, [0], 2)!;
        Assert.Equal(Login
            .Replace("<grid row=\"0\" column=\"0\"", "<grid row=\"0\" column=\"9\"", StringComparison.Ordinal)
            .Replace("<grid row=\"0\" column=\"1\"", "<grid row=\"0\" column=\"0\"", StringComparison.Ordinal)
            .Replace("<grid row=\"0\" column=\"9\"", "<grid row=\"0\" column=\"1\"", StringComparison.Ordinal),
            Apply(Login, right));
        Assert.Equal("Move column", right.Words);

        // A gap beside the moved row changes nothing.
        Assert.Null(FormTextEdits.MoveCells(model, grid, rows: true, [0], 0));
        Assert.Null(FormTextEdits.MoveCells(model, grid, rows: true, [0], 1));
        Assert.Null(FormTextEdits.MoveCells(model, grid, rows: true, [0, 1], 2));
        Assert.Null(FormTextEdits.MoveCells(model, grid, rows: true, [2], 0));
        Assert.Null(FormTextEdits.MoveCells(model, grid, rows: true, [0], 3));
    }

    [Fact]
    public void SeveralRowsMoveSideBySideAndAMoveCuttingAComponentInTwoIsRefused()
    {
        // Two rows down past an empty third: everything moves down one.
        string grown = Apply(Login, FormTextEdits.InsertCells(FormDocumentModel.Parse(Login), FormDocumentModel.Parse(Login).Root!, rows: true, 2)!);
        FormDocumentModel model = FormDocumentModel.Parse(grown);
        FormEdit both = FormTextEdits.MoveCells(model, model.Root!, rows: true, [1, 0], 3)!;
        Assert.Equal(grown
            .Replace("<grid row=\"1\"", "<grid row=\"2\"", StringComparison.Ordinal)
            .Replace("<grid row=\"0\"", "<grid row=\"1\"", StringComparison.Ordinal), Apply(grown, both));
        Assert.Equal("Move 2 rows", both.Words);

        // Rows 0 and 2 apart, moved to the end: side by side after row 1, in their order (row 1 first, then 0, then 2).
        Assert.Equal(new[] { 1, 0, 2 }, FormTextEdits.CellsMoved(3, [2, 0], 3));
        Assert.Equal(new[] { 0, 2, 1 }, FormTextEdits.CellsMoved(3, [1], 3));
        Assert.Equal(new[] { 1, 2, 0 }, FormTextEdits.CellsMoved(3, [0, 1], 3));
        Assert.Null(FormTextEdits.CellsMoved(3, [0, 1], 0));

        // Column 1 split: the field spans columns 1 and 2, the button all three.
        string split = Apply(Login, FormTextEdits.SplitCell(FormDocumentModel.Parse(Login), FormDocumentModel.Parse(Login).Root!, rows: false, 1)!);
        model = FormDocumentModel.Parse(split);
        FormNode grid = model.Root!;
        // Column 0 to between 1 and 2 cuts the field; column 2 to the start takes half of it.
        Assert.Null(FormTextEdits.MoveCells(model, grid, rows: false, [0], 2));
        Assert.Null(FormTextEdits.MoveCells(model, grid, rows: false, [2], 0));
        // Column 0 to the end passes over the field whole, and the button keeps all three.
        Assert.Equal(split
            .Replace("<grid row=\"0\" column=\"0\"", "<grid row=\"0\" column=\"2\"", StringComparison.Ordinal)
            .Replace("<grid row=\"0\" column=\"1\"", "<grid row=\"0\" column=\"0\"", StringComparison.Ordinal),
            Apply(split, FormTextEdits.MoveCells(model, grid, rows: false, [0], 3)!));
        // Not a GridLayoutManager's.
        Assert.Null(FormTextEdits.MoveCells(model, model.Nodes.Single(n => n.Binding == "user"), rows: true, [0], 1));
    }

    [Fact]
    public void DeletingTakesTheElementsLinesAndTheLastChildLeavesEmptyChildren()
    {
        FormDocumentModel model = FormDocumentModel.Parse(Main);
        FormNode button = model.Nodes.Single(n => n.Binding == "runMe");
        FormEdit edit = FormTextEdits.Delete(model, button)!;
        string one = Apply(Main, edit);
        Assert.Equal(Main.Replace("""
                  <component id="d3e4f" class="javax.swing.JButton" binding="runMe">
                    <constraints>
                      <grid row="1" column="0" row-span="1" col-span="1" vsize-policy="0" hsize-policy="3" anchor="0" fill="1" indent="0" use-parent-layout="false"/>
                    </constraints>
                    <properties>
                      <text value="Run Me"/>
                    </properties>
                  </component>

            """, string.Empty, StringComparison.Ordinal), one);
        Assert.Equal("Delete JButton", edit.Words);
        Assert.Equal(model.Root!.NameStart, edit.Select);

        model = FormDocumentModel.Parse(one);
        string none = Apply(one, FormTextEdits.Delete(model, model.Nodes.Single(n => n.Binding == "results"))!);
        Assert.Contains("    <border type=\"none\"/>\n    <children/>\n  </grid>\n</form>\n", none, StringComparison.Ordinal);
        Assert.Null(FormTextEdits.Delete(model, model.Root!));
        Assert.Null(FormTextEdits.Delete(model, model.Form!));
    }

    [Fact]
    public void MovingInAGridChangesOnlyConstraintsAndAStepSwapsWithTheNeighbour()
    {
        FormDocumentModel model = FormDocumentModel.Parse(Main);
        FormNode button = model.Nodes.Single(n => n.Binding == "runMe");
        FormNode field = model.Nodes.Single(n => n.Binding == "results");
        string beside = Apply(Main, FormTextEdits.Move(model, button, FormPlace.Cell(model.Root!, 0, 1))!);
        Assert.Equal(Main
            .Replace("row-count=\"2\" column-count=\"1\"", "row-count=\"2\" column-count=\"2\"", StringComparison.Ordinal)
            .Replace("<grid row=\"1\" column=\"0\" row-span=\"1\" col-span=\"1\" vsize-policy=\"0\" hsize-policy=\"3\"", "<grid row=\"0\" column=\"1\" row-span=\"1\" col-span=\"1\" vsize-policy=\"0\" hsize-policy=\"3\"", StringComparison.Ordinal), beside);
        Assert.Null(FormTextEdits.Move(model, button, FormPlace.Cell(model.Root!, 0, 0)));
        Assert.Null(FormTextEdits.Move(model, button, FormPlace.Cell(model.Root!, 1, 0)));

        // Above the text field: a new row 0, the field renumbered, the button's old row left empty.
        string above = Apply(Main, FormTextEdits.Move(model, button, FormPlace.NewRow(model.Root!, 0, 0))!);
        Assert.Contains("row-count=\"3\"", above, StringComparison.Ordinal);
        Assert.Equal(1, FormDocumentModel.Parse(above).Nodes.Single(n => n.Binding == "results").Constraints!.Row);
        Assert.Equal(0, FormDocumentModel.Parse(above).Nodes.Single(n => n.Binding == "runMe").Constraints!.Row);

        // Alt+Down on the text field swaps it with the button below; Alt+Up on the top row does nothing.
        FormEdit step = FormTextEdits.Step(model, field, 1)!;
        string swapped = Apply(Main, step);
        Assert.Equal(Main
            .Replace("<grid row=\"0\" column=\"0\" row-span=\"1\" col-span=\"1\" vsize-policy=\"0\" hsize-policy=\"6\"", "<grid row=\"1\" column=\"0\" row-span=\"1\" col-span=\"1\" vsize-policy=\"0\" hsize-policy=\"6\"", StringComparison.Ordinal)
            .Replace("<grid row=\"1\" column=\"0\" row-span=\"1\" col-span=\"1\" vsize-policy=\"0\" hsize-policy=\"3\"", "<grid row=\"0\" column=\"0\" row-span=\"1\" col-span=\"1\" vsize-policy=\"0\" hsize-policy=\"3\"", StringComparison.Ordinal), swapped);
        Assert.Equal(field.NameStart, step.Select);
        Assert.Null(FormTextEdits.Step(model, field, -1));
        Assert.Null(FormTextEdits.Step(model, button, 1));
    }

    [Fact]
    public void MovingIntoAnotherContainerRewritesItsConstraintsForThatLayoutAndReordersAFlow()
    {
        FormDocumentModel model = FormDocumentModel.Parse(Main);
        string withPanel = Apply(Main, FormTextEdits.Insert(model, FormPlace.Cell(model.Root!, 0, 1), FormCatalog.Entry("JPanel")!, Ids("50001"))!);
        model = FormDocumentModel.Parse(withPanel);
        FormNode panel = model.Nodes.Single(n => n.Id == "50001");
        string bordered = Apply(withPanel, FormTextEdits.SetLayoutManager(model, panel, FormCatalog.BorderLayout)!);
        Assert.Contains("<grid id=\"50001\" layout-manager=\"BorderLayout\" hgap=\"0\" vgap=\"0\">\n        <constraints>", bordered, StringComparison.Ordinal);
        model = FormDocumentModel.Parse(bordered);
        panel = model.Nodes.Single(n => n.Id == "50001");
        FormNode button = model.Nodes.Single(n => n.Binding == "runMe");
        FormEdit moved = FormTextEdits.Move(model, button, FormPlace.InRegion(panel, "South"))!;
        string inside = Apply(bordered, moved);
        Assert.Contains("""
                    <border type="none"/>
                    <children>
                      <component id="d3e4f" class="javax.swing.JButton" binding="runMe">
                        <constraints border-constraint="South"/>
                        <properties>
                          <text value="Run Me"/>
                        </properties>
                      </component>
                    </children>
                  </grid>
            """, inside, StringComparison.Ordinal);
        Assert.DoesNotContain("<grid row=\"1\"", inside, StringComparison.Ordinal);
        Assert.Equal(inside.IndexOf("<component id=\"d3e4f\"", StringComparison.Ordinal) + 1, moved.Select);
        Assert.Equal("Move JButton", moved.Words);

        // Back out into the outer grid's row 1: a grid constraint with its palette defaults.
        model = FormDocumentModel.Parse(inside);
        string back = Apply(inside, FormTextEdits.Move(model, model.Nodes.Single(n => n.Binding == "runMe"), FormPlace.Cell(model.Root!, 1, 0))!);
        Assert.Contains("<grid id=\"50001\" layout-manager=\"BorderLayout\" hgap=\"0\" vgap=\"0\">", back, StringComparison.Ordinal);
        Assert.Contains("        <children/>\n      </grid>", back, StringComparison.Ordinal);
        Assert.Contains("""
                  <component id="d3e4f" class="javax.swing.JButton" binding="runMe">
                    <constraints>
                      <grid row="1" column="0" row-span="1" col-span="1" vsize-policy="0" hsize-policy="3" anchor="0" fill="1" indent="0" use-parent-layout="false"/>
                    </constraints>
            """, back, StringComparison.Ordinal);
        Assert.Null(FormTextEdits.Move(model, model.Nodes.Single(n => n.Id == "50001"), FormPlace.InRegion(model.Nodes.Single(n => n.Id == "50001"), "North")));
    }

    [Fact]
    public void FieldNamesAndCustomCreateAreSetInIntelliJsAttributeOrder()
    {
        FormDocumentModel model = FormDocumentModel.Parse(OneField);
        string dropped = Apply(OneField, FormTextEdits.Insert(model, FormPlace.NewRow(model.Root!, 1, 0), FormCatalog.Entry("JButton")!, Ids("d3e4f"))!);
        model = FormDocumentModel.Parse(dropped);
        FormNode button = model.Nodes.Single(n => n.Id == "d3e4f");
        FormEdit named = FormTextEdits.SetBinding(model, button, "runMe")!;
        string runMe = Apply(dropped, named);
        Assert.Contains("<component id=\"d3e4f\" class=\"javax.swing.JButton\" binding=\"runMe\">", runMe, StringComparison.Ordinal);
        Assert.Equal("Set field name", named.Words);
        Assert.Null(FormTextEdits.SetBinding(model, button, "results"));
        Assert.Null(FormTextEdits.SetBinding(model, button, "2fast"));
        Assert.Null(FormTextEdits.SetBinding(model, button, "class"));

        model = FormDocumentModel.Parse(runMe);
        FormNode field = model.Nodes.Single(n => n.Binding == "results");
        string custom = Apply(runMe, FormTextEdits.SetCustomCreate(model, field, true)!);
        Assert.Contains("<component id=\"a1b2c\" class=\"javax.swing.JTextField\" binding=\"results\" custom-create=\"true\">", custom, StringComparison.Ordinal);
        model = FormDocumentModel.Parse(custom);
        string unbound = Apply(custom, FormTextEdits.SetBinding(model, model.Nodes.Single(n => n.Binding == "results"), null)!);
        Assert.Contains("<component id=\"a1b2c\" class=\"javax.swing.JTextField\">", unbound, StringComparison.Ordinal);
        model = FormDocumentModel.Parse(unbound);
        Assert.Null(FormTextEdits.SetCustomCreate(model, model.Nodes.Single(n => n.Id == "a1b2c"), true));
        string rebound = Apply(unbound, FormTextEdits.SetBinding(model, model.Nodes.Single(n => n.Id == "a1b2c"), "results")!);
        Assert.Equal(runMe, rebound);
        model = FormDocumentModel.Parse(custom);
        Assert.Equal(runMe, Apply(custom, FormTextEdits.SetCustomCreate(model, model.Nodes.Single(n => n.Id == "a1b2c"), false)!));
        Assert.Null(FormTextEdits.SetCustomCreate(FormDocumentModel.Parse(runMe), FormDocumentModel.Parse(runMe).Nodes.Single(n => n.Id == "a1b2c"), false));
    }

    [Fact]
    public void PropertiesGoInByNameAndTheLastGoneLeavesEmptyProperties()
    {
        FormDocumentModel model = FormDocumentModel.Parse(Main);
        FormNode button = model.Nodes.Single(n => n.Binding == "runMe");
        string renamed = Apply(Main, FormTextEdits.SetProperty(model, button, "text", "Μετατροπή → \"go\" & <run>")!);
        Assert.Contains("<text value=\"Μετατροπή → &quot;go&quot; &amp; &lt;run&gt;\"/>", renamed, StringComparison.Ordinal);
        Assert.Equal("Μετατροπή → \"go\" & <run>", FormDocumentModel.Parse(renamed).Nodes.Single(n => n.Binding == "runMe").Property("text"));
        Assert.Null(FormTextEdits.SetProperty(model, button, "text", "Run Me"));

        // Into empty properties, then in name order around it.
        FormNode field = model.Nodes.Single(n => n.Binding == "results");
        string one = Apply(Main, FormTextEdits.SetProperty(model, field, "text", "Hello")!);
        Assert.Contains("""
                    </constraints>
                    <properties>
                      <text value="Hello"/>
                    </properties>
                  </component>
            """, one, StringComparison.Ordinal);
        model = FormDocumentModel.Parse(one);
        string two = Apply(one, FormTextEdits.SetProperty(model, model.Nodes.Single(n => n.Binding == "results"), "toolTipText", "Result")!);
        model = FormDocumentModel.Parse(two);
        string three = Apply(two, FormTextEdits.SetProperty(model, model.Nodes.Single(n => n.Binding == "results"), "editable", "false")!);
        model = FormDocumentModel.Parse(three);
        string four = Apply(three, FormTextEdits.SetFont(model, model.Nodes.Single(n => n.Binding == "results"), "Dialog", 14, 1)!);
        Assert.Contains("""
                    <properties>
                      <editable value="false"/>
                      <font name="Dialog" size="14" style="1"/>
                      <text value="Hello"/>
                      <toolTipText value="Result"/>
                    </properties>
            """, four, StringComparison.Ordinal);

        // Removed one by one, back to <properties/> and the text as it was.
        string text = four;
        foreach (string name in new[] { "toolTipText", "font", "editable", "text" })
        {
            model = FormDocumentModel.Parse(text);
            text = Apply(text, FormTextEdits.SetProperty(model, model.Nodes.Single(n => n.Binding == "results"), name, null)!);
        }
        Assert.Equal(Main, text);
        Assert.Null(FormTextEdits.SetProperty(FormDocumentModel.Parse(Main), FormDocumentModel.Parse(Main).Nodes.Single(n => n.Binding == "results"), "text", null));
    }

    [Fact]
    public void AComboBoxsItemsAreWrittenAsItsModel()
    {
        FormDocumentModel model = FormDocumentModel.Parse(Empty);
        string combo = Apply(Empty, FormTextEdits.Insert(model, FormPlace.Cell(model.Root!, 0, 0), FormCatalog.Entry("JComboBox")!, Ids("60001"))!);
        model = FormDocumentModel.Parse(combo);
        FormNode box = model.Nodes.Single(n => n.Id == "60001");
        FormEdit edit = FormTextEdits.SetItems(model, box, ["Celsius → Fahrenheit", "Fahrenheit → Celsius", "a & \"b\""])!;
        string items = Apply(combo, edit);
        Assert.Contains("""
                  <component id="60001" class="javax.swing.JComboBox" binding="comboBox1" default-binding="true">
                    <constraints>
                      <grid row="0" column="0" row-span="1" col-span="1" vsize-policy="0" hsize-policy="2" anchor="8" fill="1" indent="0" use-parent-layout="false"/>
                    </constraints>
                    <properties>
                      <model>
                        <item value="Celsius → Fahrenheit"/>
                        <item value="Fahrenheit → Celsius"/>
                        <item value="a &amp; &quot;b&quot;"/>
                      </model>
                    </properties>
                  </component>
            """, items, StringComparison.Ordinal);
        Assert.Equal("Set model", edit.Words);
        Assert.Equal(["Celsius → Fahrenheit", "Fahrenheit → Celsius", "a & \"b\""], FormDocumentModel.Parse(items).Nodes.Single(n => n.Id == "60001").Properties.Single().Items);

        // Replaced whole, then taken out.
        model = FormDocumentModel.Parse(items);
        string fewer = Apply(items, FormTextEdits.SetItems(model, model.Nodes.Single(n => n.Id == "60001"), ["Celsius → Kelvin"])!);
        Assert.Contains("<model>\n            <item value=\"Celsius → Kelvin\"/>\n          </model>", fewer, StringComparison.Ordinal);
        model = FormDocumentModel.Parse(fewer);
        Assert.Equal(combo, Apply(fewer, FormTextEdits.SetItems(model, model.Nodes.Single(n => n.Id == "60001"), [])!));
    }

    [Fact]
    public void AContainersLayoutGapsMarginsAndBorderTitleAreSet()
    {
        FormDocumentModel model = FormDocumentModel.Parse(Main);
        FormNode root = model.Root!;
        string border = Apply(Main, FormTextEdits.SetLayoutManager(model, root, FormCatalog.BorderLayout)!);
        Assert.Equal(Main
            .Replace("layout-manager=\"GridLayoutManager\" row-count=\"2\" column-count=\"1\" same-size-horizontally=\"false\" same-size-vertically=\"false\" hgap=\"-1\" vgap=\"-1\">\n    <margin top=\"0\" left=\"0\" bottom=\"0\" right=\"0\"/>\n", "layout-manager=\"BorderLayout\" hgap=\"0\" vgap=\"0\">\n", StringComparison.Ordinal)
            .Replace("""
                    <constraints>
                      <grid row="0" column="0" row-span="1" col-span="1" vsize-policy="0" hsize-policy="6" anchor="8" fill="1" indent="0" use-parent-layout="false">
                        <preferred-size width="150" height="-1"/>
                      </grid>
                    </constraints>
            """, """
                    <constraints border-constraint="Center"/>
            """, StringComparison.Ordinal)
            .Replace("""
                    <constraints>
                      <grid row="1" column="0" row-span="1" col-span="1" vsize-policy="0" hsize-policy="3" anchor="0" fill="1" indent="0" use-parent-layout="false"/>
                    </constraints>
            """, """
                    <constraints border-constraint="North"/>
            """, StringComparison.Ordinal), border);

        // And back to a grid: one column of rows, each with its palette defaults and IntelliJ's empty margin.
        model = FormDocumentModel.Parse(border);
        string grid = Apply(border, FormTextEdits.SetLayoutManager(model, model.Root!, FormCatalog.GridLayoutManager)!);
        Assert.Equal(Main, grid);
        Assert.Null(FormTextEdits.SetLayoutManager(model, model.Root!, "FormLayout"));

        model = FormDocumentModel.Parse(Main);
        string gaps = Apply(Main, FormTextEdits.SetContainerAttribute(model, model.Root!, "hgap", "4")!);
        Assert.Contains("same-size-vertically=\"false\" hgap=\"4\" vgap=\"-1\">", gaps, StringComparison.Ordinal);
        model = FormDocumentModel.Parse(gaps);
        string margins = Apply(gaps, FormTextEdits.SetMargin(model, model.Root!, new FormMargin(10, 12, 10, 12))!);
        Assert.Contains("<margin top=\"10\" left=\"12\" bottom=\"10\" right=\"12\"/>", margins, StringComparison.Ordinal);
        model = FormDocumentModel.Parse(margins);
        string titled = Apply(margins, FormTextEdits.SetBorderTitle(model, model.Root!, "Login")!);
        Assert.Contains("<border type=\"none\" title=\"Login\"/>", titled, StringComparison.Ordinal);
        model = FormDocumentModel.Parse(titled);
        Assert.Equal(margins, Apply(titled, FormTextEdits.SetBorderTitle(model, model.Root!, null)!));
        model = FormDocumentModel.Parse(titled);
        string same = Apply(titled, FormTextEdits.SetContainerAttribute(model, model.Root!, "same-size-horizontally", "true")!);
        Assert.Contains("same-size-horizontally=\"true\" same-size-vertically=\"false\"", same, StringComparison.Ordinal);
    }

    [Fact]
    public void GridConstraintsAndSizesAreSetInPlace()
    {
        FormDocumentModel model = FormDocumentModel.Parse(Main);
        FormNode button = model.Nodes.Single(n => n.Binding == "runMe");
        (int anchor, int fill) = FormCatalog.WithHorizontalAlign(0, 1, "Right");
        string right = Apply(Main, FormTextEdits.SetGrid(model, button, ("anchor", anchor.ToString(System.Globalization.CultureInfo.InvariantCulture)), ("fill", fill.ToString(System.Globalization.CultureInfo.InvariantCulture)))!);
        Assert.Contains("<grid row=\"1\" column=\"0\" row-span=\"1\" col-span=\"1\" vsize-policy=\"0\" hsize-policy=\"3\" anchor=\"4\" fill=\"0\" indent=\"0\" use-parent-layout=\"false\"/>", right, StringComparison.Ordinal);
        Assert.Equal("Right", FormCatalog.HorizontalAlign(4, 0));
        Assert.Equal("Center", FormCatalog.VerticalAlign(4, 0));
        Assert.Equal("Fill", FormCatalog.HorizontalAlign(8, 1));
        Assert.Equal((9, 1), FormCatalog.WithVerticalAlign(8, 1, "Top"));

        // A column-span past the grid's columns widens the grid too.
        model = FormDocumentModel.Parse(right);
        string wide = Apply(right, FormTextEdits.SetGrid(model, model.Nodes.Single(n => n.Binding == "runMe"), ("col-span", "2"), ("hsize-policy", "7"))!);
        Assert.Contains("row-count=\"2\" column-count=\"2\"", wide, StringComparison.Ordinal);
        Assert.Contains("col-span=\"2\" vsize-policy=\"0\" hsize-policy=\"7\"", wide, StringComparison.Ordinal);

        // A size goes in a self-closing grid (opened for it), in IntelliJ's order, and out again.
        model = FormDocumentModel.Parse(Main);
        button = model.Nodes.Single(n => n.Binding == "runMe");
        string minimum = Apply(Main, FormTextEdits.SetSize(model, button, "minimum-size", new FormSize(80, -1))!);
        Assert.Contains("""
                      <grid row="1" column="0" row-span="1" col-span="1" vsize-policy="0" hsize-policy="3" anchor="0" fill="1" indent="0" use-parent-layout="false">
                        <minimum-size width="80" height="-1"/>
                      </grid>
            """, minimum, StringComparison.Ordinal);
        model = FormDocumentModel.Parse(minimum);
        Assert.Equal(Main, Apply(minimum, FormTextEdits.SetSize(model, model.Nodes.Single(n => n.Binding == "runMe"), "minimum-size", null)!));
        model = FormDocumentModel.Parse(Main);
        FormNode field = model.Nodes.Single(n => n.Binding == "results");
        string sizes = Apply(Main, FormTextEdits.SetSize(model, field, "maximum-size", new FormSize(300, 40))!);
        model = FormDocumentModel.Parse(sizes);
        sizes = Apply(sizes, FormTextEdits.SetSize(model, model.Nodes.Single(n => n.Binding == "results"), "minimum-size", new FormSize(100, -1))!);
        Assert.Contains("""
                        <minimum-size width="100" height="-1"/>
                        <preferred-size width="150" height="-1"/>
                        <maximum-size width="300" height="40"/>
            """, sizes, StringComparison.Ordinal);
        model = FormDocumentModel.Parse(Main);
        string unset = Apply(Main, FormTextEdits.SetSize(model, model.Nodes.Single(n => n.Binding == "results"), "preferred-size", new FormSize(-1, -1))!);
        Assert.Contains("indent=\"0\" use-parent-layout=\"false\"/>\n        </constraints>\n        <properties/>", unset, StringComparison.Ordinal);
    }

    [Fact]
    public void NewIdsAreFiveHexDigitsNoElementHasAndBindingsAreNumbered()
    {
        FormDocumentModel model = FormDocumentModel.Parse(Main);
        Assert.Equal("0beef", FormTextEdits.NewId(model, Ids("27dc6", "a1b2c", "xyz12", "123", "0beef")));
        for (int i = 0; i < 200; i++)
        {
            string id = FormTextEdits.NewId(model);
            Assert.Matches("^[0-9a-f]{5}$", id);
            Assert.DoesNotContain(id, model.All.Select(n => n.Id));
        }
        Assert.Equal("button1", FormTextEdits.SuggestBinding(model, "javax.swing.JButton"));
        Assert.Equal("textField1", FormTextEdits.SuggestBinding(model, "javax.swing.JTextField"));
        Assert.Equal("separator1", FormTextEdits.SuggestBinding(model, "javax.swing.JToolBar$Separator"));
        string two = Apply(Main, FormTextEdits.Insert(model, FormPlace.NewRow(model.Root!, 2, 0), FormCatalog.Entry("JButton")!, Ids("00001"))!);
        Assert.Equal("button2", FormTextEdits.SuggestBinding(FormDocumentModel.Parse(two.Replace("binding=\"runMe\"", "binding=\"button1\"", StringComparison.Ordinal)), "javax.swing.JButton"));

        // No bound class, no field made up.
        string unbound = Empty.Replace(" bind-to-class=\"Counter\"", string.Empty, StringComparison.Ordinal);
        model = FormDocumentModel.Parse(unbound);
        Assert.Null(FormTextEdits.Insert(model, FormPlace.Cell(model.Root!, 0, 0), FormCatalog.Entry("JButton")!, Ids("00002"))!.Bound);
    }

    [Fact]
    public void DropTargetsInAGridComeFromTheRealBoxes()
    {
        FormDocumentModel model = FormDocumentModel.Parse(Main);
        FormNode root = model.Root!;
        Dictionary<string, Rect> boxes = new() { ["a1b2c"] = new Rect(10, 10, 180, 30), ["d3e4f"] = new Rect(10, 50, 180, 30) };
        Rect? BoxOf(FormNode node) => node.Id is { } id && boxes.TryGetValue(id, out Rect box) ? box : null;
        Rect all = new(0, 0, 200, 120);

        // Below the last row: a new row 2.
        (FormPlace below, Rect line, FormZoneKind kind) = FormDropTargets.InGrid(root, all, BoxOf, new Point(100, 100), null)!.Value;
        Assert.Equal((FormPlaceKind.NewRow, 2, 0), (below.Kind, below.Row, below.Column));
        Assert.Equal(FormZoneKind.RowLine, kind);
        Assert.Equal(80, line.Y);

        // Near the button's top edge: a new row 1, between the two; near its right edge: a new column 1.
        (FormPlace between, line, _) = FormDropTargets.InGrid(root, all, BoxOf, new Point(100, 52), null)!.Value;
        Assert.Equal((FormPlaceKind.NewRow, 1), (between.Kind, between.Row));
        Assert.Equal(45, line.Y);
        (FormPlace column, _, kind) = FormDropTargets.InGrid(root, all, BoxOf, new Point(188, 65), null)!.Value;
        Assert.Equal((FormPlaceKind.NewColumn, 1, 1), (column.Kind, column.Row, column.Column));
        Assert.Equal(FormZoneKind.ColumnLine, kind);

        // The button dragged over its own cell finds it empty; an empty panel's first cell wherever it lands.
        FormNode button = model.Nodes.Single(n => n.Binding == "runMe");
        (FormPlace own, _, kind) = FormDropTargets.InGrid(root, all, BoxOf, new Point(100, 65), button)!.Value;
        Assert.Equal((FormPlaceKind.Cell, 1, 0), (own.Kind, own.Row, own.Column));
        Assert.Equal(FormZoneKind.Area, kind);
        FormDocumentModel empty = FormDocumentModel.Parse(Empty);
        (FormPlace first, Rect zone, _) = FormDropTargets.InGrid(empty.Root!, all, _ => null, new Point(150, 90), null)!.Value;
        Assert.Equal((FormPlaceKind.Cell, 0, 0), (first.Kind, first.Row, first.Column));
        Assert.Equal(all, zone);

        // A BorderLayout by the part of its box; a taken region takes nothing.
        string border = Empty.Replace("layout-manager=\"GridLayoutManager\" row-count=\"1\" column-count=\"1\" same-size-horizontally=\"false\" same-size-vertically=\"false\" hgap=\"-1\" vgap=\"-1\"", "layout-manager=\"BorderLayout\" hgap=\"0\" vgap=\"0\"", StringComparison.Ordinal);
        FormNode borderRoot = FormDocumentModel.Parse(border).Root!;
        Assert.Equal("North", FormDropTargets.InBorder(borderRoot, all, new Point(100, 10), null)?.Place.Region);
        Assert.Equal("East", FormDropTargets.InBorder(borderRoot, all, new Point(190, 60), null)?.Place.Region);
        Assert.Equal("Center", FormDropTargets.InBorder(borderRoot, all, new Point(100, 60), null)?.Place.Region);
    }

    [Fact]
    public void DropTargetsInAGridFollowIntelliJsCellEdges()
    {
        // panel1's two rows and one column as the previewer gives them, a gap between the rows; the field fills its row's
        // width, the button sits at the left of its row.
        FormDocumentModel model = FormDocumentModel.Parse(Main);
        FormNode root = model.Root!;
        Dictionary<string, Rect> boxes = new() { ["a1b2c"] = new Rect(0, 10, 500, 20), ["d3e4f"] = new Rect(0, 50, 80, 25) };
        Rect? BoxOf(FormNode node) => node.Id is { } id && boxes.TryGetValue(id, out Rect box) ? box : null;
        Rect all = new(0, 0, 500, 120);
        PreviewBand[] rows = [new(0, 40), new(45, 120)];
        PreviewBand[] columns = [new(0, 500)];
        (FormPlace Place, Rect Zone, FormZoneKind Kind)? At(double x, double y, FormNode? moving = null, double zoom = 1) =>
            FormDropTargets.InGrid(root, all, BoxOf, new Point(x, y), moving, rows, columns, zoom);

        // Within 4 of a cell's top or bottom: a new row there, the line as long as the cell is wide.
        (FormPlace place, Rect zone, FormZoneKind kind) = At(250, 2)!.Value;
        Assert.Equal((FormPlaceKind.NewRow, 0, FormZoneKind.RowLine), (place.Kind, place.Row, kind));
        Assert.Equal(new Rect(0, 0, 500, 0), zone);
        Assert.Equal((FormPlaceKind.NewRow, 1), (At(250, 38)!.Value.Place.Kind, At(250, 38)!.Value.Place.Row));
        // In the gap between two rows: the next row's top edge, so the same new row 1, its line in the gap's middle.
        (place, zone, _) = At(250, 42)!.Value;
        Assert.Equal((FormPlaceKind.NewRow, 1, 42.5), (place.Kind, place.Row, zone.Y));

        // Within 4 of a cell's left or right: a new column in that row, the line as tall as the cell.
        (place, zone, kind) = At(2, 30)!.Value;
        Assert.Equal((FormPlaceKind.NewColumn, 0, 0, FormZoneKind.ColumnLine), (place.Kind, place.Row, place.Column, kind));
        Assert.Equal(new Rect(0, 0, 0, 40), zone);
        // In a corner the column wins, as in IntelliJ.
        (place, _, kind) = At(498, 38)!.Value;
        Assert.Equal((FormPlaceKind.NewColumn, 0, 1, FormZoneKind.ColumnLine), (place.Kind, place.Row, place.Column, kind));

        // Over a component away from its cell's edges: no place. Its own cell, as it is dragged: the cell.
        Assert.Null(At(250, 20));
        Assert.Null(At(40, 62));
        FormNode field = model.Nodes.Single(n => n.Binding == "results");
        (place, _, kind) = At(250, 20, field)!.Value;
        Assert.Equal((FormPlaceKind.Cell, 0, 0, FormZoneKind.Area), (place.Kind, place.Row, place.Column, kind));

        // The edge is 4 screen pixels: at twice the size, 3 units from the edge is no longer on it.
        Assert.Equal(FormPlaceKind.NewRow, At(250, 37)!.Value.Place.Kind);
        Assert.Null(At(250, 37, zoom: 2));
    }

    [Fact]
    public void ADropOnARowOrColumnLaidOutWithNoRoomFillsItsCellInsteadOfInsertingAnother()
    {
        // The GridBag login with an empty row 1 (the button moved down to row 2) and an empty column 1 (the field moved
        // on to column 2): GridBagLayout gives both no room, so each is a band of no height (or width) on the line
        // between its neighbours.
        string empty = GridBagLogin
            .Replace("<grid row=\"1\"", "<grid row=\"2\"", StringComparison.Ordinal)
            .Replace("<grid row=\"0\" column=\"1\"", "<grid row=\"0\" column=\"2\"", StringComparison.Ordinal);
        FormDocumentModel model = FormDocumentModel.Parse(empty);
        FormNode root = model.Root!;
        Assert.Equal((3, 3), FormTextEdits.CountsOf(root));
        Dictionary<string, Rect> boxes = new() { ["1abe1"] = new Rect(10, 10, 60, 30), ["f1e1d"] = new Rect(100, 10, 90, 30), ["0b0b0"] = new Rect(10, 45, 80, 40) };
        Rect? BoxOf(FormNode node) => node.Id is { } id && boxes.TryGetValue(id, out Rect box) ? box : null;
        PreviewBand[] rows = [new(10, 40), new(40, 40), new(40, 90)];
        PreviewBand[] columns = [new(10, 90), new(90, 90), new(90, 190)];
        (FormPlace Place, Rect Zone, FormZoneKind Kind)? At(double x, double y) =>
            FormDropTargets.InGrid(root, new Rect(0, 0, 200, 120), BoxOf, new Point(x, y), null, rows, columns);

        // On the line where row 1 lies, from either side: its empty cell, lit as a strip across the line, not another
        // new row beside it.
        foreach (double y in new[] { 37.0, 40, 43 })
        {
            (FormPlace place, Rect zone, FormZoneKind kind) = At(50, y)!.Value;
            Assert.Equal((FormPlaceKind.Cell, 1, 0, FormZoneKind.Area), (place.Kind, place.Row, place.Column, kind));
            Assert.Equal(new Rect(10, 36, 80, 8), zone);
        }
        Assert.Equal(FormPlace.Cell(root, 1, 2), At(150, 41)!.Value.Place);

        // The same for column 1, on the line between the label's column and the field's.
        Assert.Equal(FormPlace.Cell(root, 0, 1), At(91, 25)!.Value.Place);
        Assert.Equal(new Rect(86, 10, 8, 30), At(89, 25)!.Value.Zone);

        // Away from the empty bands the rule is as before: over the label nothing, at its top a new row 0.
        Assert.Null(At(40, 25));
        Assert.Equal((FormPlaceKind.NewRow, 0), (At(40, 12)!.Value.Place.Kind, At(40, 12)!.Value.Place.Row));
    }

    [Fact]
    public void ASpanInsertBesideAComponentSpreadsItsNeighboursOverTheNewColumn()
    {
        FormDocumentModel model = FormDocumentModel.Parse(Main);
        FormNode root = model.Root!;
        FormNode field = model.Nodes.Single(n => n.Binding == "results");
        FormNode button = model.Nodes.Single(n => n.Binding == "runMe");
        Dictionary<string, Rect> boxes = new() { ["a1b2c"] = new Rect(0, 10, 500, 20), ["d3e4f"] = new Rect(0, 50, 80, 25) };
        Rect? BoxOf(FormNode node) => node.Id is { } id && boxes.TryGetValue(id, out Rect box) ? box : null;
        Rect all = new(0, 0, 500, 120);
        PreviewBand[] rows = [new(0, 40), new(45, 120)];
        PreviewBand[] columns = [new(0, 500)];

        // More than 15 right of the button, in its cell: a new column 1 in its row, lit as the free space there.
        (FormPlace place, Rect zone, FormZoneKind kind) = FormDropTargets.InGrid(root, all, BoxOf, new Point(300, 62), null, rows, columns)!.Value;
        Assert.Equal((FormPlaceKind.NewColumn, 1, 1, FormZoneKind.Area), (place.Kind, place.Row, place.Column, kind));
        Assert.Same(button, place.Beside);
        Assert.Equal(new Rect(80, 45, 420, 75), zone);
        Assert.Equal([field], FormTextEdits.SpreadOf(root, place));

        // Dropped: the field spans the new column over the button's, the button stays, nothing else moves.
        FormDocumentModel after = FormDocumentModel.Parse(Apply(Main, FormTextEdits.Insert(model, place, FormCatalog.Entry("JLabel")!, Ids("00001"))!));
        Assert.Equal(2, after.Root!.ColumnCount);
        Assert.Equal((0, 0, 1, 2), FormTextEdits.CellOf(after.Nodes.Single(n => n.Binding == "results")));
        Assert.Equal((1, 0, 1, 1), FormTextEdits.CellOf(after.Nodes.Single(n => n.Binding == "runMe")));
        Assert.Equal((1, 1, 1, 1), FormTextEdits.CellOf(after.All.Single(n => n.Id == "00001")));

        // Free space under the button, with nothing else in its column but it: a plain new row, drawn as a line.
        (place, _, kind) = FormDropTargets.InGrid(root, all, BoxOf, new Point(40, 110), null, rows, columns)!.Value;
        Assert.Equal((FormPlaceKind.NewRow, 2, FormZoneKind.RowLine), (place.Kind, place.Row, kind));
        Assert.Null(place.Beside);

        // Left of a button at its row's right end: a new column 0 before it, the field staying in column 0 and spanning
        // both, the button moving to column 1.
        boxes["d3e4f"] = new Rect(420, 50, 80, 25);
        (place, zone, kind) = FormDropTargets.InGrid(root, all, BoxOf, new Point(100, 62), null, rows, columns)!.Value;
        Assert.Equal((FormPlaceKind.NewColumn, 1, 0, FormZoneKind.Area), (place.Kind, place.Row, place.Column, kind));
        Assert.Equal(new Rect(0, 45, 420, 75), zone);
        after = FormDocumentModel.Parse(Apply(Main, FormTextEdits.Insert(model, place, FormCatalog.Entry("JLabel")!, Ids("00002"))!));
        Assert.Equal((0, 0, 1, 2), FormTextEdits.CellOf(after.Nodes.Single(n => n.Binding == "results")));
        Assert.Equal((1, 1, 1, 1), FormTextEdits.CellOf(after.Nodes.Single(n => n.Binding == "runMe")));
        Assert.Equal((1, 0, 1, 1), FormTextEdits.CellOf(after.All.Single(n => n.Id == "00002")));

        // A field spanning rows 0 and 1 but drawn at the top of row 0, the button beside it in column 1 of row 1: below
        // the field, still in row 0, the new row goes in past the field's span (row 2), not inside it (row 1).
        string tall = Main
            .Replace("""<grid row="0" column="0" row-span="1" """, """<grid row="0" column="0" row-span="2" """, StringComparison.Ordinal)
            .Replace("""<grid row="1" column="0" """, """<grid row="1" column="1" """, StringComparison.Ordinal)
            .Replace("""column-count="1" """, """column-count="2" """, StringComparison.Ordinal);
        FormDocumentModel tallModel = FormDocumentModel.Parse(tall);
        FormNode tallRoot = tallModel.Root!;
        boxes["a1b2c"] = new Rect(0, 0, 100, 30);
        boxes["d3e4f"] = new Rect(100, 80, 100, 30);
        PreviewBand[] tallRows = [new(0, 80), new(80, 120)];
        PreviewBand[] tallColumns = [new(0, 100), new(100, 200)];
        (place, zone, kind) = FormDropTargets.InGrid(tallRoot, new Rect(0, 0, 200, 120), BoxOf, new Point(50, 60), null, tallRows, tallColumns)!.Value;
        Assert.Equal((FormPlaceKind.NewRow, 2, 0, FormZoneKind.Area), (place.Kind, place.Row, place.Column, kind));
        Assert.Same(tallModel.Nodes.Single(n => n.Binding == "results"), place.Beside);
        Assert.Equal(new Rect(0, 30, 100, 90), zone);
        after = FormDocumentModel.Parse(Apply(tall, FormTextEdits.Insert(tallModel, place, FormCatalog.Entry("JLabel")!, Ids("00003"))!));
        Assert.Equal(3, after.Root!.RowCount);
        Assert.Equal((0, 0, 2, 1), FormTextEdits.CellOf(after.Nodes.Single(n => n.Binding == "results")));
        Assert.Equal((1, 1, 2, 1), FormTextEdits.CellOf(after.Nodes.Single(n => n.Binding == "runMe")));
        Assert.Equal((2, 0, 1, 1), FormTextEdits.CellOf(after.All.Single(n => n.Id == "00003")));

        // The button itself moved beside the field: it leaves the row it would have spread over, so nothing spreads.
        FormDocumentModel moved = FormDocumentModel.Parse(Apply(Main, FormTextEdits.Move(model, button, FormPlace.NewColumn(root, 0, 1) with { Beside = field })!));
        Assert.Equal((0, 0, 1, 1), FormTextEdits.CellOf(moved.Nodes.Single(n => n.Binding == "results")));
        Assert.Equal((0, 1, 1, 1), FormTextEdits.CellOf(moved.Nodes.Single(n => n.Binding == "runMe")));
    }

    [Fact]
    public void ReviewRegressionChecksOnXmlEscapingSpansCustomCreateCommentsAndIdentifiers()
    {
        // 1. Single-quoted attribute escapes apostrophe.
        string singleQuoted = Empty.Replace("<border type=\"none\"/>", "<border type='none' title='Old'/>", StringComparison.Ordinal);
        FormDocumentModel sqModel = FormDocumentModel.Parse(singleQuoted);
        FormEdit sqEdit = FormTextEdits.SetBorderTitle(sqModel, sqModel.Root!, "Student's name")!;
        Assert.Contains("title='Student&apos;s name'", Apply(singleQuoted, sqEdit), StringComparison.Ordinal);

        // 2. Compact single-line grid conversion still inserts <margin>.
        string compact = "<?xml version=\"1.0\" encoding=\"UTF-8\"?><form xmlns=\"http://www.intellij.com/uidesigner/form/\" version=\"1\"><grid id=\"g1\" layout-manager=\"BorderLayout\"><constraints><xy x=\"0\" y=\"0\" width=\"100\" height=\"100\"/></constraints><properties/><border type=\"none\"/><children/></grid></form>";
        FormDocumentModel cModel = FormDocumentModel.Parse(compact);
        FormEdit cEdit = FormTextEdits.SetLayoutManager(cModel, cModel.Root!, FormCatalog.GridLayoutManager)!;
        Assert.Contains("<margin top=\"0\" left=\"0\" bottom=\"0\" right=\"0\"/>", Apply(compact, cEdit), StringComparison.Ordinal);

        // 3. Inserting a row through a spanning sibling in the same column is rejected.
        string spanned = """
            <?xml version="1.0" encoding="UTF-8"?>
            <form xmlns="http://www.intellij.com/uidesigner/form/" version="1">
              <grid id="sp001" layout-manager="GridLayoutManager" row-count="2" column-count="2" same-size-horizontally="false" same-size-vertically="false" hgap="-1" vgap="-1">
                <margin top="0" left="0" bottom="0" right="0"/>
                <constraints><xy x="0" y="0" width="200" height="100"/></constraints>
                <properties/>
                <border type="none"/>
                <children>
                  <component id="sp002" class="javax.swing.JLabel">
                    <constraints><grid row="0" column="0" row-span="2" col-span="1" vsize-policy="0" hsize-policy="0" anchor="8" fill="0" indent="0" use-parent-layout="false"/></constraints>
                    <properties/>
                  </component>
                  <component id="sp003" class="javax.swing.JButton">
                    <constraints><grid row="0" column="1" row-span="1" col-span="1" vsize-policy="0" hsize-policy="3" anchor="0" fill="1" indent="0" use-parent-layout="false"/></constraints>
                    <properties/>
                  </component>
                </children>
              </grid>
            </form>
            """;
        FormDocumentModel spModel = FormDocumentModel.Parse(spanned);
        Assert.Null(FormTextEdits.Insert(spModel, FormPlace.NewRow(spModel.Root!, 1, 0), FormCatalog.Entry("JButton")!, Ids("aa111")));
        Assert.NotNull(FormTextEdits.Insert(spModel, FormPlace.NewRow(spModel.Root!, 1, 1), FormCatalog.Entry("JButton")!, Ids("aa112")));
        // Direct SetGrid into an occupied cell is rejected.
        FormNode spBtn = spModel.NodeById("sp003")!;
        Assert.Null(FormTextEdits.SetGrid(spModel, spBtn, ("column", "0")));

        // 4. Custom create requires a binding, and clearing a binding also clears custom-create.
        Assert.Null(FormTextEdits.SetCustomCreate(spModel, spModel.NodeById("sp002")!, true));
        FormDocumentModel oneModel = FormDocumentModel.Parse(OneField);
        FormNode boundField = oneModel.NodeById("a1b2c")!;
        string withCustom = Apply(OneField, FormTextEdits.SetCustomCreate(oneModel, boundField, true)!);
        Assert.Contains("custom-create=\"true\"", withCustom, StringComparison.Ordinal);
        FormDocumentModel customModel = FormDocumentModel.Parse(withCustom);
        string cleared = Apply(withCustom, FormTextEdits.SetBinding(customModel, customModel.NodeById("a1b2c")!, null)!);
        Assert.DoesNotContain("custom-create=", cleared, StringComparison.Ordinal);

        // 5. Missing <properties> is created on first property edit; comments in <children> are preserved.
        string noProps = """
            <?xml version="1.0" encoding="UTF-8"?>
            <form xmlns="http://www.intellij.com/uidesigner/form/" version="1">
              <grid id="np001" layout-manager="GridLayoutManager" row-count="1" column-count="1" same-size-horizontally="false" same-size-vertically="false" hgap="-1" vgap="-1">
                <margin top="0" left="0" bottom="0" right="0"/>
                <constraints><xy x="0" y="0" width="200" height="100"/></constraints>
                <properties/>
                <border type="none"/>
                <children>
                  <!-- keep note -->
                  <component id="np002" class="javax.swing.JButton">
                    <constraints><grid row="0" column="0" row-span="1" col-span="1" vsize-policy="0" hsize-policy="3" anchor="0" fill="1" indent="0" use-parent-layout="false"/></constraints>
                  </component>
                </children>
              </grid>
            </form>
            """;
        FormDocumentModel npModel = FormDocumentModel.Parse(noProps);
        string addedProp = Apply(noProps, FormTextEdits.SetProperty(npModel, npModel.NodeById("np002")!, "text", "Go")!);
        Assert.Contains("<properties>", addedProp, StringComparison.Ordinal);
        Assert.Contains("<text value=\"Go\"/>", addedProp, StringComparison.Ordinal);
        string deletedKeepingComment = Apply(noProps, FormTextEdits.Delete(npModel, npModel.NodeById("np002")!)!);
        Assert.Contains("<!-- keep note -->", deletedKeepingComment, StringComparison.Ordinal);

        // 6. Java identifier rules: "_" rejected, contextual keywords record/yield/var allowed as field names.
        Assert.False(FormTextEdits.IsIdentifier("_"));
        Assert.True(FormTextEdits.IsIdentifier("record"));
        Assert.True(FormTextEdits.IsIdentifier("yield"));
        Assert.True(FormTextEdits.IsIdentifier("var"));
    }

    /// <summary>Gives the ids given, in turn.</summary>
    [Fact]
    public void ASpanSetsRowColumnAndBothSpansInOneEditInsideTheGridAndOverNoOtherComponent()
    {
        string tall = Login.Replace("row-count=\"2\"", "row-count=\"3\"", StringComparison.Ordinal);
        FormDocumentModel model = FormDocumentModel.Parse(tall);
        FormNode button = model.Nodes.Single(n => n.Binding == "ok");
        FormNode field = model.Nodes.Single(n => n.Binding == "user");

        // The button grown into the empty row 2: its row span alone changes, the count stays.
        FormEdit grown = FormTextEdits.SetSpan(model, button, 1, 0, 2, 2)!;
        Assert.Equal(tall.Replace("row=\"1\" column=\"0\" row-span=\"1\" col-span=\"2\"", "row=\"1\" column=\"0\" row-span=\"2\" col-span=\"2\"", StringComparison.Ordinal),
            Apply(tall, grown));
        Assert.Equal("Resize JButton", grown.Words);
        Assert.Equal(button.NameStart, grown.Select);

        // Moved and shrunk at once (a top left handle): row, column and both spans in the one edit.
        Assert.Equal(tall.Replace("row=\"1\" column=\"0\" row-span=\"1\" col-span=\"2\"", "row=\"2\" column=\"1\" row-span=\"1\" col-span=\"1\"", StringComparison.Ordinal),
            Apply(tall, FormTextEdits.SetSpan(model, button, 2, 1, 1, 1)!));

        // Over another component, out of the grid, unchanged, or not in a GridLayoutManager: nothing.
        Assert.Null(FormTextEdits.SetSpan(model, field, 0, 1, 2, 1));
        Assert.False(FormTextEdits.SpanIsFree(model.Root!, 0, 1, 2, 1, field));
        Assert.Null(FormTextEdits.SetSpan(model, button, 1, 0, 3, 2));
        Assert.Null(FormTextEdits.SetSpan(model, button, 1, 1, 1, 2));
        Assert.Null(FormTextEdits.SetSpan(model, button, 1, 0, 1, 2));
        Assert.Null(FormTextEdits.SetSpan(model, button, -1, 0, 1, 2));
        Assert.Null(FormTextEdits.SetSpan(model, model.Root!, 0, 0, 1, 1));
    }

    [Fact]
    public void AHandleDraggedSnapsItsEdgesToTheRowsAndColumnsTheyReachAndNeverLeavesTheGrid()
    {
        // Rows 10–40, 50–90 and 100–110; columns 10–90 and 100–190; the button in row 1 spanning both columns.
        (double, double)[] rows = [(10, 40), (50, 90), (100, 110)];
        (double, double)[] columns = [(10, 90), (100, 190)];
        (int, int, int, int) button = (1, 0, 1, 2);
        Rect box = new(10, 50, 180, 40);
        (int, int, int, int) Dragged(DesignerHandle handle, double x, double y) =>
            FormDropTargets.SpanDragged(button, box, handle, new Vector(x, y), rows, columns);

        // Each edge to the row or column it reaches: grown, shrunk.
        Assert.Equal((1, 0, 2, 2), Dragged(DesignerHandle.Bottom, 0, 15));
        Assert.Equal((1, 0, 1, 2), Dragged(DesignerHandle.Bottom, 0, 5));
        Assert.Equal((0, 0, 2, 2), Dragged(DesignerHandle.Top, 0, -45));
        Assert.Equal((1, 0, 1, 1), Dragged(DesignerHandle.Right, -100, 0));
        Assert.Equal((1, 1, 1, 1), Dragged(DesignerHandle.Left, 95, 0));
        Assert.Equal((1, 0, 2, 1), Dragged(DesignerHandle.BottomRight, -100, 55));
        Assert.Equal((0, 1, 2, 1), Dragged(DesignerHandle.TopLeft, 95, -45));
        // A start edge in the gap before a column is still that column's; an end edge in the gap past one, that one's.
        Assert.Equal((1, 0, 1, 2), Dragged(DesignerHandle.Left, 75, 0));
        Assert.Equal((1, 1, 1, 1), Dragged(DesignerHandle.Left, 85, 0));
        Assert.Equal((1, 0, 1, 1), Dragged(DesignerHandle.Right, -95, 0));
        // Never past the far edge (one cell at least) nor out of the grid.
        Assert.Equal((1, 1, 1, 1), Dragged(DesignerHandle.Left, 500, 0));
        Assert.Equal((1, 0, 1, 2), Dragged(DesignerHandle.Top, 0, 500));
        Assert.Equal((1, 0, 1, 2), Dragged(DesignerHandle.Bottom, 0, -500));
        Assert.Equal((0, 0, 2, 2), Dragged(DesignerHandle.Top, 0, -500));
        Assert.Equal((1, 0, 2, 2), Dragged(DesignerHandle.Bottom, 0, 500));
        Assert.Equal((1, 0, 1, 2), Dragged(DesignerHandle.Right, 500, 0));
        Assert.Equal(new Rect(10, 50, 180, 60), FormDropTargets.RangeBox((1, 0, 2, 2), rows, columns));
    }

    [Fact]
    public void ACornerDraggedAlongOneAxisKeepsTheSpanOfTheOtherWhereThePaintedComponentDoesNotFillItsCells()
    {
        // A top-aligned button spanning rows 0–1 and columns 0–1, painted only in the top of row 0.
        (double, double)[] rows = [(10, 40), (50, 90)];
        (double, double)[] columns = [(10, 60), (70, 120), (130, 190)];
        Rect painted = new(10, 10, 100, 25);

        // Straight right (or with a hand's wobble under the slop): the columns grow, the two rows stay.
        Assert.Equal((0, 0, 2, 3), FormDropTargets.SpanDragged((0, 0, 2, 2), painted, DesignerHandle.BottomRight, new Vector(40, 0), rows, columns));
        Assert.Equal((0, 0, 2, 3), FormDropTargets.SpanDragged((0, 0, 2, 2), painted, DesignerHandle.BottomRight, new Vector(40, 1.5), rows, columns, slop: 4));
        Assert.Equal((0, 0, 2, 3), FormDropTargets.SpanDragged((0, 0, 2, 2), painted, DesignerHandle.TopRight, new Vector(40, -1.5), rows, columns, slop: 4));
        // Straight down from a corner: the rows follow the pointer, the columns stay.
        Assert.Equal((0, 0, 1, 2), FormDropTargets.SpanDragged((0, 0, 2, 2), painted, DesignerHandle.BottomRight, new Vector(0, 5), rows, columns));
        // A side handle moved across its axis changes nothing.
        Assert.Equal((0, 0, 2, 2), FormDropTargets.SpanDragged((0, 0, 2, 2), painted, DesignerHandle.Bottom, new Vector(60, 0), rows, columns));
    }

    /// <summary>The login grid as a GridBagLayout of two rows and two columns, as IntelliJ writes it (no counts): a label
    /// and a field with weight x 1 (and an ipadx of its own) in row 0, a button with weight y 0.5 in row 1, column 0;
    /// row 1, column 1 empty.</summary>
    internal const string GridBagLogin = """
        <?xml version="1.0" encoding="UTF-8"?>
        <form xmlns="http://www.intellij.com/uidesigner/form/" version="1" bind-to-class="Main">
          <grid id="27dc6" binding="panel1" layout-manager="GridBagLayout">
            <constraints>
              <xy x="20" y="20" width="500" height="400"/>
            </constraints>
            <properties/>
            <border type="none"/>
            <children>
              <component id="1abe1" class="javax.swing.JLabel">
                <constraints>
                  <grid row="0" column="0" row-span="1" col-span="1" vsize-policy="0" hsize-policy="0" anchor="8" fill="0" indent="0" use-parent-layout="false"/>
                  <gridbag weightx="0.0" weighty="0.0"/>
                </constraints>
                <properties>
                  <text value="Username"/>
                </properties>
              </component>
              <component id="f1e1d" class="javax.swing.JTextField" binding="user">
                <constraints>
                  <grid row="0" column="1" row-span="1" col-span="1" vsize-policy="0" hsize-policy="6" anchor="8" fill="1" indent="0" use-parent-layout="false"/>
                  <gridbag ipadx="4" weightx="1.0" weighty="0.0"/>
                </constraints>
                <properties/>
              </component>
              <component id="0b0b0" class="javax.swing.JButton" binding="ok">
                <constraints>
                  <grid row="1" column="0" row-span="1" col-span="1" vsize-policy="0" hsize-policy="3" anchor="0" fill="1" indent="0" use-parent-layout="false"/>
                  <gridbag weightx="0.0" weighty="0.5"/>
                </constraints>
                <properties>
                  <text value="OK"/>
                </properties>
              </component>
            </children>
          </grid>
        </form>

        """;

    /// <summary>The GridBag login's button, with the lines it has to itself.</summary>
    internal const string GridBagLoginButton = """
              <component id="0b0b0" class="javax.swing.JButton" binding="ok">
                <constraints>
                  <grid row="1" column="0" row-span="1" col-span="1" vsize-policy="0" hsize-policy="3" anchor="0" fill="1" indent="0" use-parent-layout="false"/>
                  <gridbag weightx="0.0" weighty="0.5"/>
                </constraints>
                <properties>
                  <text value="OK"/>
                </properties>
              </component>

        """;

    [Fact]
    public void AGridBagLayoutIsEditedAsAGridItsWeightsKeptAndNoCountsWritten()
    {
        FormDocumentModel model = FormDocumentModel.Parse(GridBagLogin);
        FormNode grid = model.Root!;
        FormNode button = model.Nodes.Single(n => n.Binding == "ok");
        Assert.True(FormTextEdits.IsGrid(grid));
        Assert.Equal((2, 2), FormTextEdits.CountsOf(grid));

        // Its rows and columns grow by weight, as IntelliJ's RadGridBagLayoutManager reads them: the field's column
        // (weight x 1) and the button's row (weight y 0.5).
        Assert.Equal([false, true], FormTextEdits.CellsGrow(grid, rows: false));
        Assert.Equal([false, true], FormTextEdits.CellsGrow(grid, rows: true));

        // A palette drop goes to the first empty cell, and a new column past the field's edge renumbers nothing and
        // writes no column count: the new button has IntelliJ's <gridbag> for a new GridBag child.
        Assert.Equal(FormPlace.Cell(grid, 1, 1), FormTextEdits.PlaceIn(grid));
        FormEdit dropped = FormTextEdits.Insert(model, FormPlace.NewColumn(grid, 0, 2), FormCatalog.Entry("JButton")!, Ids("d3e4f"))!;
        Assert.Equal(GridBagLogin.Replace("""
                  </component>
                </children>
            """, """
                  </component>
                  <component id="d3e4f" class="javax.swing.JButton" binding="button1" default-binding="true">
                    <constraints>
                      <grid row="0" column="2" row-span="1" col-span="1" vsize-policy="0" hsize-policy="3" anchor="0" fill="1" indent="0" use-parent-layout="false"/>
                      <gridbag weightx="0.0" weighty="0.0"/>
                    </constraints>
                    <properties>
                      <text value="Button"/>
                    </properties>
                  </component>
                </children>
            """, StringComparison.Ordinal), Apply(GridBagLogin, dropped));

        // A new column before column 1: the field moves on, its weights and ipadx as they were.
        Assert.Equal(GridBagLogin.Replace("<grid row=\"0\" column=\"1\"", "<grid row=\"0\" column=\"2\"", StringComparison.Ordinal),
            Apply(GridBagLogin, FormTextEdits.InsertCells(model, grid, rows: false, 1)!));

        // Row 0 split: the label and the field span the new row 1, the button moves to row 2.
        Assert.Equal(GridBagLogin
            .Replace("row=\"0\" column=\"0\" row-span=\"1\"", "row=\"0\" column=\"0\" row-span=\"2\"", StringComparison.Ordinal)
            .Replace("row=\"0\" column=\"1\" row-span=\"1\"", "row=\"0\" column=\"1\" row-span=\"2\"", StringComparison.Ordinal)
            .Replace("<grid row=\"1\"", "<grid row=\"2\"", StringComparison.Ordinal),
            Apply(GridBagLogin, FormTextEdits.SplitCell(model, grid, rows: true, 0)!));

        // Row 1 deleted takes the button with it, and writes no row count.
        Assert.Equal(GridBagLogin.Replace(GridBagLoginButton, string.Empty, StringComparison.Ordinal),
            Apply(GridBagLogin, FormTextEdits.DeleteCells(model, grid, rows: true, [1])!));

        // Row 1 moved up before row 0.
        Assert.Equal(GridBagLogin
            .Replace("<grid row=\"0\"", "<grid row=\"9\"", StringComparison.Ordinal)
            .Replace("<grid row=\"1\"", "<grid row=\"0\"", StringComparison.Ordinal)
            .Replace("<grid row=\"9\"", "<grid row=\"1\"", StringComparison.Ordinal),
            Apply(GridBagLogin, FormTextEdits.MoveCells(model, grid, rows: true, [1], 0)!));

        // The button spanned over the empty cell beside it; the label over the field is refused, and so is a span past
        // the grid.
        FormEdit spanned = FormTextEdits.SetSpan(model, button, 1, 0, 1, 2)!;
        Assert.Equal(GridBagLogin.Replace("row=\"1\" column=\"0\" row-span=\"1\" col-span=\"1\"", "row=\"1\" column=\"0\" row-span=\"1\" col-span=\"2\"", StringComparison.Ordinal),
            Apply(GridBagLogin, spanned));
        Assert.Equal("Resize JButton", spanned.Words);
        Assert.Null(FormTextEdits.SetSpan(model, model.Nodes.Single(n => n.Label == "JLabel"), 0, 0, 1, 2));
        Assert.Null(FormTextEdits.SetSpan(model, button, 1, 0, 2, 1));

        // A grid constraint set by the Property editor writes no counts either.
        Assert.Equal(GridBagLogin.Replace("<grid row=\"1\" column=\"0\" row-span=\"1\" col-span=\"1\"", "<grid row=\"1\" column=\"1\" row-span=\"1\" col-span=\"1\"", StringComparison.Ordinal),
            Apply(GridBagLogin, FormTextEdits.SetGrid(model, button, ("column", "1"))!));
    }

    [Fact]
    public void AGridBagColumnGrowsByTheWeightItsLayoutGaveItASpanningChildsIncluded()
    {
        // The button spans both columns with weight x 1; the label and the field weigh nothing. GridBagLayout gives the
        // button's weight to column 1 (the last it spans, none of them weighing anything), so column 1 grows.
        string spanning = GridBagLogin
            .Replace("<gridbag ipadx=\"4\" weightx=\"1.0\" weighty=\"0.0\"/>", "<gridbag ipadx=\"4\" weightx=\"0.0\" weighty=\"0.0\"/>", StringComparison.Ordinal)
            .Replace("row=\"1\" column=\"0\" row-span=\"1\" col-span=\"1\"", "row=\"1\" column=\"0\" row-span=\"1\" col-span=\"2\"", StringComparison.Ordinal)
            .Replace("<gridbag weightx=\"0.0\" weighty=\"0.5\"/>", "<gridbag weightx=\"1.0\" weighty=\"0.5\"/>", StringComparison.Ordinal);
        FormNode grid = FormDocumentModel.Parse(spanning).Root!;

        // Without the previewer's weights, the rule from the text alone (span-1 children) marks no column.
        Assert.Equal([false, false], FormTextEdits.CellsGrow(grid, rows: false));
        // With the weights the layout gave each column, as the previewer sends them, column 1 grows.
        PreviewBand[] columns = [new(10, 90) { Weight = 0 }, new(90, 190) { Weight = 1 }];
        Assert.Equal([false, true], FormTextEdits.CellsGrow(grid, rows: false, columns));
        // Bands without weights, or not as many as the grid has, fall back to the text.
        Assert.Equal([false, false], FormTextEdits.CellsGrow(grid, rows: false, [new(10, 90), new(90, 190)]));
        Assert.Equal([false, false], FormTextEdits.CellsGrow(grid, rows: false, [new(10, 190) { Weight = 1 }]));
        // GridLayoutManager's markers stay with its size policies, whatever the bands say.
        Assert.Equal([false, true], FormTextEdits.CellsGrow(FormDocumentModel.Parse(Login).Root!, rows: false, [new(0, 1) { Weight = 1 }, new(1, 2) { Weight = 0 }]));
    }

    [Fact]
    public void AnAnchorSetOnAGridBagChildSharingItsCellIsKeptWhileACellMoveOntoAnotherIsRefused()
    {
        // Swing lets two GridBag children share a cell: the label moved onto the field's.
        string shared = GridBagLogin.Replace("<grid row=\"0\" column=\"0\" row-span=\"1\" col-span=\"1\" vsize-policy=\"0\" hsize-policy=\"0\" anchor=\"8\"",
            "<grid row=\"0\" column=\"1\" row-span=\"1\" col-span=\"1\" vsize-policy=\"0\" hsize-policy=\"0\" anchor=\"8\"", StringComparison.Ordinal);
        FormDocumentModel model = FormDocumentModel.Parse(shared);
        FormNode label = model.Nodes.Single(n => n.Label == "JLabel");

        // An edit that leaves its cells as they are goes through.
        FormEdit anchor = FormTextEdits.SetGrid(model, label, ("anchor", "0"))!;
        Assert.Equal(shared.Replace("hsize-policy=\"0\" anchor=\"8\"", "hsize-policy=\"0\" anchor=\"0\"", StringComparison.Ordinal), Apply(shared, anchor));

        // One that moves it onto another component's cell is still refused.
        FormNode button = model.Nodes.Single(n => n.Binding == "ok");
        Assert.Null(FormTextEdits.SetGrid(model, button, ("row", "0"), ("column", "1")));
    }

    private static Func<string> Ids(params string[] ids)
    {
        Queue<string> left = new(ids);
        return () => left.Count > 0 ? left.Dequeue() : "fffff";
    }

    /// <summary>A text with an edit's edits made, each in the text's coordinates as the document takes them.</summary>
    private static string Apply(string text, FormEdit edit)
    {
        string made = text;
        foreach (TextEdit change in edit.Edits.OrderByDescending(e => e.Start).ThenByDescending(e => e.Length))
        {
            made = made[..change.Start] + change.Text + made[(change.Start + change.Length)..];
        }
        return made;
    }
}
