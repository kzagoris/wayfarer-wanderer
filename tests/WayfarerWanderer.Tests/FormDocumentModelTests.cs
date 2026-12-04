using WayfarerWanderer.App.Forms;
using WayfarerWanderer.App.Shell.Languages;

namespace WayfarerWanderer.Tests;

/// <summary>An IntelliJ GUI form's text read into its nodes (Step 3 of the Swing form designer): each element on its exact
/// span, line and column, with its id, class (a container's standard one where it names none), binding, custom-create,
/// layout and grid, constraints and properties; and a half typed or broken text read without throwing.</summary>
public sealed class FormDocumentModelTests
{
    /// <summary>L11's Hello World form, as IntelliJ writes it.</summary>
    internal const string Main = """
        <?xml version="1.0" encoding="UTF-8"?>
        <form xmlns="http://www.intellij.com/uidesigner/form/" version="1" bind-to-class="Main">
          <grid id="27dc6" binding="panel1" layout-manager="GridLayoutManager" row-count="2" column-count="1" same-size-horizontally="false" same-size-vertically="false" hgap="-1" vgap="-1">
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
              <component id="d3e4f" class="javax.swing.JButton" binding="runMe">
                <constraints>
                  <grid row="1" column="0" row-span="1" col-span="1" vsize-policy="0" hsize-policy="3" anchor="0" fill="1" indent="0" use-parent-layout="false"/>
                </constraints>
                <properties>
                  <text value="Run Me"/>
                </properties>
              </component>
            </children>
          </grid>
        </form>

        """;

    /// <summary>Every container and component element IntelliJ writes, with each kind of constraint.</summary>
    private const string Everything = """
        <?xml version="1.0" encoding="UTF-8"?>
        <form xmlns="http://www.intellij.com/uidesigner/form/" version="1" bind-to-class="app.Everything">
          <grid id="10001" binding="contentPane" layout-manager="BorderLayout" hgap="4" vgap="6">
            <constraints>
              <xy x="20" y="20" width="400" height="300"/>
            </constraints>
            <properties/>
            <border type="etched" title="Login &amp; &quot;more&quot;"/>
            <children>
              <toolbar id="10002" binding="bar">
                <constraints border-constraint="North"/>
                <properties/>
                <border type="none"/>
                <children>
                  <component id="10003" class="javax.swing.JToolBar$Separator"/>
                </children>
              </toolbar>
              <splitpane id="10004">
                <constraints border-constraint="Center"/>
                <properties/>
                <border type="none"/>
                <children>
                  <scrollpane id="10005" binding="scroll">
                    <constraints>
                      <splitpane position="left"/>
                    </constraints>
                    <properties/>
                    <border type="none"/>
                    <children>
                      <component id="10006" class="javax.swing.JList" binding="names" custom-create="true">
                        <constraints/>
                        <properties>
                          <model>
                            <item value="Ada"/>
                            <item value="Grace → Hopper"/>
                          </model>
                        </properties>
                      </component>
                    </children>
                  </scrollpane>
                  <tabbedpane id="10007" binding="tabs">
                    <constraints>
                      <splitpane position="right"/>
                    </constraints>
                    <properties/>
                    <border type="none"/>
                    <children>
                      <grid id="10008" layout-manager="GridLayoutManager" row-count="1" column-count="3" same-size-horizontally="true" same-size-vertically="false" hgap="-1" vgap="-1">
                        <margin top="1" left="2" bottom="3" right="4"/>
                        <constraints>
                          <tabbedpane title="General"/>
                        </constraints>
                        <properties/>
                        <border type="none"/>
                        <children>
                          <hspacer id="10009">
                            <constraints>
                              <grid row="0" column="0" row-span="1" col-span="1" vsize-policy="1" hsize-policy="6" anchor="0" fill="1" indent="0" use-parent-layout="false"/>
                            </constraints>
                          </hspacer>
                          <vspacer id="1000a">
                            <constraints>
                              <grid row="0" column="1" row-span="1" col-span="2" vsize-policy="6" hsize-policy="1" anchor="0" fill="2" indent="0" use-parent-layout="false"/>
                            </constraints>
                          </vspacer>
                        </children>
                      </grid>
                      <xy id="1000b" binding="free">
                        <constraints>
                          <tabbedpane title="Free"/>
                        </constraints>
                        <properties/>
                        <border type="none"/>
                        <children>
                          <nested-form id="1000c" form-file="app/inner/Inner.form" binding="inner">
                            <constraints>
                              <xy x="5" y="6" width="70" height="80"/>
                            </constraints>
                          </nested-form>
                          <component id="1000d" class="javax.swing.JLabel">
                            <constraints>
                              <xy x="1" y="2" width="-1" height="-1"/>
                            </constraints>
                            <properties>
                              <font name="Dialog" size="14" style="1"/>
                              <text value="a &lt; b"/>
                            </properties>
                          </component>
                        </children>
                      </xy>
                    </children>
                  </tabbedpane>
                </children>
              </splitpane>
            </children>
          </grid>
        </form>

        """;

    [Fact]
    public void FormFilesAreColouredAsXml() => Assert.Same(Language.Xml, Language.ForPath("/p/src/Main.form"));

    [Fact]
    public void L11sFormIsReadWithExactSpansLinesAndColumns()
    {
        FormDocumentModel model = FormDocumentModel.Parse(Main);
        Assert.True(model.IsIntelliJForm);
        Assert.Equal("Main", model.BindToClass);
        Assert.Equal("1", model.Version);
        Assert.Equal(["Form (Main)", "JPanel panel1", "JTextField results", "JButton runMe"], model.All.Select(n => n.Label));
        Assert.Equal([0, 1, 2, 2], model.All.Select(n => n.Depth));
        Assert.Equal(["JPanel panel1", "JTextField results", "JButton runMe"], model.Nodes.Select(n => n.Label));

        FormNode form = model.Form!;
        Assert.Equal(FormNodeKind.Form, form.Kind);
        Assert.Equal(Main.IndexOf("<form", StringComparison.Ordinal), form.Span.Start);
        Assert.Equal(Main.IndexOf("</form>", StringComparison.Ordinal) + "</form>".Length, form.Span.End);
        Assert.Equal((2, 1), (form.Span.Line, form.Span.Column));

        FormNode panel = model.Root!;
        Assert.Same(panel, form.Children[0]);
        Assert.Equal(FormNodeKind.Grid, panel.Kind);
        Assert.Equal("javax.swing.JPanel", panel.ClassName);
        Assert.Equal("27dc6", panel.Id);
        Assert.Equal("panel1", panel.Binding);
        Assert.Equal("GridLayoutManager", panel.LayoutManager);
        Assert.Equal((2, 1, -1, -1), (panel.RowCount, panel.ColumnCount, panel.HGap, panel.VGap));
        Assert.Equal((false, false), (panel.SameSizeHorizontally, panel.SameSizeVertically));
        Assert.Equal(new FormMargin(0, 0, 0, 0), panel.Margin);
        Assert.Equal("none", panel.Border?.Type);
        Assert.Equal(("20", "20", "500", "400"), (panel.Constraints!.Xy!.Attribute("x"), panel.Constraints.Xy.Attribute("y"), panel.Constraints.Xy.Attribute("width"), panel.Constraints.Xy.Attribute("height")));
        Assert.Equal((3, 3), (panel.Span.Line, panel.Span.Column));
        Assert.Equal(Main.IndexOf("<grid id", StringComparison.Ordinal) + 1, panel.NameStart);
        Assert.Equal(Main.IndexOf("</grid>\n</form>", StringComparison.Ordinal) + "</grid>".Length, panel.Span.End);

        FormNode button = model.NodeById("d3e4f")!;
        int buttonAt = Main.IndexOf("<component id=\"d3e4f\"", StringComparison.Ordinal);
        Assert.Equal(buttonAt, button.Span.Start);
        Assert.Equal(buttonAt + 1, button.NameStart);
        Assert.Equal(Main.IndexOf('>', buttonAt) + 1, button.Span.StartTagEnd);
        Assert.Equal(Main.IndexOf("</component>", buttonAt, StringComparison.Ordinal) + "</component>".Length, button.Span.End);
        Assert.Equal((Line(Main, buttonAt), 7), (button.Span.Line, button.Span.Column));
        Assert.Equal("javax.swing.JButton", button.ClassName);
        Assert.Equal("JButton", button.SimpleName);
        Assert.Equal("Run Me", button.Property("text"));
        Assert.Equal((1, 0, 1, 1), (button.Constraints!.Row, button.Constraints.Column, button.Constraints.RowSpan, button.Constraints.ColumnSpan));
        Assert.Equal("3", button.Constraints.Grid!.Attribute("hsize-policy"));
        Assert.Equal(1, button.Place);
        Assert.Same(panel, button.Parent);
        Assert.Null(button.LayoutManager);
        Assert.False(button.CustomCreate);

        FormNode results = model.NodeById("a1b2c")!;
        Assert.Equal(new FormSize(150, -1), results.Constraints!.Grid!.PreferredSize);
        Assert.Null(results.Constraints.Grid.MinimumSize);
        Assert.Empty(results.Properties);

        // The caret's node: the deepest holding it; its name and the text's start find it too.
        Assert.Same(button, model.NodeHolding(Main.IndexOf("Run Me", StringComparison.Ordinal)));
        Assert.Same(panel, model.NodeHolding(Main.IndexOf("<margin", StringComparison.Ordinal)));
        Assert.Same(form, model.NodeHolding(Main.IndexOf("bind-to-class", StringComparison.Ordinal)));
        Assert.Null(model.NodeHolding(0));
        Assert.Same(button, model.NodeNamedAt(button.NameStart));
    }

    [Fact]
    public void EveryContainerComponentConstraintAndPropertyIsRead()
    {
        FormDocumentModel model = FormDocumentModel.Parse(Everything);
        Assert.Equal(
        [
            "Form (Everything)", "JPanel contentPane", "JToolBar bar", "Separator", "JSplitPane", "JScrollPane scroll", "JList names",
            "JTabbedPane tabs", "JPanel", "HSpacer", "VSpacer", "JPanel free", "Inner inner", "JLabel",
        ], model.All.Select(n => n.Label));
        Assert.Equal(
        [
            FormNodeKind.Form, FormNodeKind.Grid, FormNodeKind.ToolBar, FormNodeKind.Component, FormNodeKind.SplitPane, FormNodeKind.ScrollPane,
            FormNodeKind.Component, FormNodeKind.TabbedPane, FormNodeKind.Grid, FormNodeKind.HSpacer, FormNodeKind.VSpacer, FormNodeKind.Xy,
            FormNodeKind.NestedForm, FormNodeKind.Component,
        ], model.All.Select(n => n.Kind));
        Assert.Equal([0, 1, 2, 3, 2, 3, 4, 3, 4, 5, 5, 4, 5, 5], model.All.Select(n => n.Depth));

        FormNode root = model.Root!;
        Assert.Equal("BorderLayout", root.LayoutManager);
        Assert.Equal((4, 6), (root.HGap, root.VGap));
        Assert.Equal(("etched", "Login & \"more\""), (root.Border!.Type, root.Border.Title));
        Assert.Equal(["North", "Center"], root.Children.Select(c => c.Constraints!.BorderConstraint));

        FormNode bar = model.NodeById("10002")!;
        Assert.Equal("javax.swing.JToolBar", bar.ClassName);
        Assert.Equal("javax.swing.JToolBar$Separator", bar.Children[0].ClassName);
        Assert.True(bar.IsContainer);
        Assert.Equal("javax.swing.JSplitPane", model.NodeById("10004")!.ClassName);
        Assert.Equal("javax.swing.JScrollPane", model.NodeById("10005")!.ClassName);
        Assert.Equal("left", model.NodeById("10005")!.Constraints!.Of("splitpane")!.Attribute("position"));
        Assert.Equal("javax.swing.JTabbedPane", model.NodeById("10007")!.ClassName);

        FormNode names = model.NodeById("10006")!;
        Assert.True(names.CustomCreate);
        Assert.Empty(names.Constraints!.Items);
        FormProperty items = Assert.Single(names.Properties);
        Assert.Equal("model", items.Name);
        Assert.Null(items.Value);
        Assert.Equal(["Ada", "Grace → Hopper"], items.Items);
        Assert.Equal("Ada, Grace → Hopper", items.Shown);
        Assert.Equal(Everything.IndexOf("<model>", StringComparison.Ordinal), items.Span.Start);

        FormNode general = model.NodeById("10008")!;
        Assert.Equal("General", general.Constraints!.Of("tabbedpane")!.Attribute("title"));
        Assert.Equal((1, 3, true, false), (general.RowCount, general.ColumnCount, general.SameSizeHorizontally, general.SameSizeVertically));
        Assert.Equal(new FormMargin(1, 2, 3, 4), general.Margin);
        FormNode vspacer = model.NodeById("1000a")!;
        Assert.Equal("com.intellij.uiDesigner.core.Spacer", vspacer.ClassName);
        Assert.Equal((0, 1, 1, 2), (vspacer.Constraints!.Row, vspacer.Constraints.Column, vspacer.Constraints.RowSpan, vspacer.Constraints.ColumnSpan));

        FormNode free = model.NodeById("1000b")!;
        Assert.Equal("XYLayout", free.LayoutManager);
        Assert.Equal("javax.swing.JPanel", free.ClassName);
        FormNode inner = model.NodeById("1000c")!;
        Assert.Equal("app/inner/Inner.form", inner.ClassName);
        Assert.Equal("70", inner.Constraints!.Xy!.Attribute("width"));
        FormNode label = model.NodeById("1000d")!;
        Assert.Equal("a < b", label.Property("text"));
        FormProperty font = label.Properties[0];
        Assert.Equal(("font", null), (font.Name, font.Value));
        Assert.Equal("name=Dialog size=14 style=1", font.Shown);
        Assert.True(inner.IsWithin(free));
        Assert.False(free.IsWithin(inner));

        // The strip and the Property side list a node's class, binding, constraints, layout and properties.
        IReadOnlyList<(string Name, string Value)> shown = FormPreviewModel.Shown(model.NodeById("10006")!);
        Assert.Contains(("class", "javax.swing.JList"), shown);
        Assert.Contains(("field name", "names"), shown);
        Assert.Contains(("custom create", "true"), shown);
        Assert.Contains(("model", "Ada, Grace → Hopper"), shown);
        Assert.Contains(("region", "North"), FormPreviewModel.Shown(bar));
        Assert.Contains(("preferred size", "150 × -1"), FormPreviewModel.Shown(FormDocumentModel.Parse(Main).NodeById("a1b2c")!));
        Assert.Contains(("border", "etched “Login & \"more\"”"), FormPreviewModel.Shown(root));
        Assert.Equal([("bind to class", "app.Everything")], FormPreviewModel.Shown(model.Form!));
    }

    [Fact]
    public void HalfTypedAndBrokenTextIsReadWithoutThrowing()
    {
        // Every prefix of a form, as typing makes it, and the form with each character dropped.
        for (int length = 0; length <= Everything.Length; length++)
        {
            FormDocumentModel model = FormDocumentModel.Parse(Everything[..length]);
            Assert.All(model.All, n => Assert.InRange(n.Span.End, n.Span.Start, length));
        }
        for (int at = 0; at < Main.Length; at += 3)
        {
            _ = FormDocumentModel.Parse(Main.Remove(at, 1)).All.Select(n => (n.Label, n.Constraints?.Row, n.Properties.Count)).ToList();
        }

        // A component left open ends where the text does, its parents with it.
        string half = Main[..(Main.IndexOf("<text value", StringComparison.Ordinal) + 8)];
        FormDocumentModel open = FormDocumentModel.Parse(half);
        Assert.Equal(["Form (Main)", "JPanel panel1", "JTextField results", "JButton runMe"], open.All.Select(n => n.Label));
        Assert.All(open.All.Where(n => n.Kind != FormNodeKind.Component || n.Binding == "runMe"), n => Assert.Equal(half.Length, n.Span.End));

        // A stray end tag, numbers that are not numbers, and no <form> at all.
        FormDocumentModel odd = FormDocumentModel.Parse("</nothing><grid id=\"1\" row-count=\"two\"><children><component class=\"javax.swing.JLabel\" binding=\"x\"/></children></grid>");
        Assert.Null(odd.Form);
        Assert.Equal("JPanel", odd.Root?.Label);
        Assert.Null(odd.Root?.RowCount);
        Assert.Equal(["JPanel", "JLabel x"], odd.All.Select(n => n.Label));
        Assert.False(odd.IsIntelliJForm);
        Assert.Empty(FormDocumentModel.Parse(string.Empty).All);
        Assert.Empty(FormDocumentModel.Parse("<form><properties><component class=\"X\"/></properties>").Nodes);
    }

    private static int Line(string text, int offset) => text[..offset].Count(c => c == '\n') + 1;
}
