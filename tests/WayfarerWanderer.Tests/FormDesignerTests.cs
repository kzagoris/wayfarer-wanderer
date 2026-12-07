using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Passenger.Core;
using Passenger.Text;
using SkiaSharp;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Designer;
using WayfarerWanderer.App.Forms;
using WayfarerWanderer.App.Previews;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>The form designer editing a form (Step 4 of the Swing form designer): the Palette dragged onto the canvas, the
/// Property editor and the Component Tree, each change one undo step of the editor's own text and the canvas drawn again
/// at once. The previewer is a stub (<see cref="StubTransport"/>) whose frame is 200 × 120, the root's box the whole
/// frame and each component under it stacked from the top: (10, 10, 180 × 30), (10, 50, 180 × 30), …</summary>
public sealed class FormDesignerTests : IDisposable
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

    private const string Main = FormDocumentModelTests.Main;

    /// <summary>A BorderLayout panel whose Center is a grid holding one button at its left.</summary>
    private const string GridInBorder = """
        <?xml version="1.0" encoding="UTF-8"?>
        <form xmlns="http://www.intellij.com/uidesigner/form/" version="1" bind-to-class="Main">
          <grid id="27dc6" binding="panel1" layout-manager="BorderLayout" hgap="0" vgap="0">
            <constraints>
              <xy x="20" y="20" width="500" height="400"/>
            </constraints>
            <properties/>
            <border type="none"/>
            <children>
              <grid id="b0b0b" layout-manager="GridLayoutManager" row-count="1" column-count="1" same-size-horizontally="false" same-size-vertically="false" hgap="-1" vgap="-1">
                <margin top="0" left="0" bottom="0" right="0"/>
                <constraints border-constraint="Center"/>
                <properties/>
                <border type="none"/>
                <children>
                  <component id="d3e4f" class="javax.swing.JButton" binding="runMe">
                    <constraints>
                      <grid row="0" column="0" row-span="1" col-span="1" vsize-policy="0" hsize-policy="3" anchor="8" fill="0" indent="0" use-parent-layout="false"/>
                    </constraints>
                    <properties>
                      <text value="Run Me"/>
                    </properties>
                  </component>
                </children>
              </grid>
            </children>
          </grid>
        </form>

        """;

    /// <summary>A grid of two rows and two columns: a short field at the left of row 0, spanning both columns, over a
    /// button spanning both columns of row 1.</summary>
    private const string SpanningField = """
        <?xml version="1.0" encoding="UTF-8"?>
        <form xmlns="http://www.intellij.com/uidesigner/form/" version="1" bind-to-class="Main">
          <grid id="27dc6" binding="panel1" layout-manager="GridLayoutManager" row-count="2" column-count="2" same-size-horizontally="false" same-size-vertically="false" hgap="-1" vgap="-1">
            <margin top="0" left="0" bottom="0" right="0"/>
            <constraints>
              <xy x="20" y="20" width="500" height="400"/>
            </constraints>
            <properties/>
            <border type="none"/>
            <children>
              <component id="a1b2c" class="javax.swing.JTextField" binding="results">
                <constraints>
                  <grid row="0" column="0" row-span="1" col-span="2" vsize-policy="0" hsize-policy="6" anchor="8" fill="0" indent="0" use-parent-layout="false"/>
                </constraints>
                <properties/>
              </component>
              <component id="d3e4f" class="javax.swing.JButton" binding="runMe">
                <constraints>
                  <grid row="1" column="0" row-span="1" col-span="2" vsize-policy="0" hsize-policy="3" anchor="0" fill="1" indent="0" use-parent-layout="false"/>
                </constraints>
                <properties>
                  <text value="Run Me"/>
                </properties>
              </component>
            </children>
          </grid>
        </form>

        """;

    /// <summary>A login grid of two rows and two columns: a label and a text field that wants to grow in row 0, a button
    /// spanning both columns of row 1.</summary>
    private const string Login = """
        <?xml version="1.0" encoding="UTF-8"?>
        <form xmlns="http://www.intellij.com/uidesigner/form/" version="1" bind-to-class="Main">
          <grid id="27dc6" binding="panel1" layout-manager="GridLayoutManager" row-count="2" column-count="2" same-size-horizontally="false" same-size-vertically="false" hgap="-1" vgap="-1">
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

    /// <summary>A grid of one row: a label in column 0, and in column 1 a panel with a grid of its own holding OK and Cancel.</summary>
    private const string TwoGrids = """
        <?xml version="1.0" encoding="UTF-8"?>
        <form xmlns="http://www.intellij.com/uidesigner/form/" version="1" bind-to-class="Main">
          <grid id="27dc6" binding="panel1" layout-manager="GridLayoutManager" row-count="1" column-count="2" same-size-horizontally="false" same-size-vertically="false" hgap="-1" vgap="-1">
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
                  <text value="Name"/>
                </properties>
              </component>
              <grid id="a0a0a" layout-manager="GridLayoutManager" row-count="1" column-count="2" same-size-horizontally="false" same-size-vertically="false" hgap="-1" vgap="-1">
                <margin top="0" left="0" bottom="0" right="0"/>
                <constraints>
                  <grid row="0" column="1" row-span="1" col-span="1" vsize-policy="3" hsize-policy="3" anchor="0" fill="3" indent="0" use-parent-layout="false"/>
                </constraints>
                <properties/>
                <border type="none"/>
                <children>
                  <component id="0b0b0" class="javax.swing.JButton" binding="ok">
                    <constraints>
                      <grid row="0" column="0" row-span="1" col-span="1" vsize-policy="0" hsize-policy="3" anchor="0" fill="1" indent="0" use-parent-layout="false"/>
                    </constraints>
                    <properties>
                      <text value="OK"/>
                    </properties>
                  </component>
                  <component id="c0c0c" class="javax.swing.JButton" binding="cancel">
                    <constraints>
                      <grid row="0" column="1" row-span="1" col-span="1" vsize-policy="0" hsize-policy="3" anchor="0" fill="1" indent="0" use-parent-layout="false"/>
                    </constraints>
                    <properties>
                      <text value="Cancel"/>
                    </properties>
                  </component>
                </children>
              </grid>
            </children>
          </grid>
        </form>

        """;

    private readonly string root = PathNames.Canonical(Directory.CreateTempSubdirectory("wayfarer-form-designer-").FullName);
    private readonly StubTransport stub = new();
    private string? trusted;

    public FormDesignerTests()
    {
        Write(Path.Combine("src", "Main.java"), "public class Main {\n    private JPanel panel1;\n}\n");
    }

    public void Dispose()
    {
        if (trusted is not null)
        {
            WorkspaceTrust.TakeBack(trusted);
        }
        try
        {
            Directory.Delete(root, recursive: true);
        }
        catch (IOException)
        {
            // A watcher still letting go: the temporary folder is the system's to clear.
        }
    }

    [AvaloniaFact]
    public async Task DraggingAButtonFromThePaletteUnderTheTextFieldAddsRowOneAndOneUndoPutsTheTextBack()
    {
        EditorWindow window = await OpenAsync(OneField);
        try
        {
            FormDesignerView designer = window.FormDesigner;
            TextDocument text = window.Editor.Document;
            designer.Ids = () => "d3e4f";
            List<FormBindingChange> bound = [];
            designer.BindingChanged += (_, change) => bound.Add(change);
            Assert.True(window.FormDesignShown);
            Assert.True(designer.Palette.IsEffectivelyVisible);
            Assert.Equal(0, window.Editor.Bounds.Width);
            Assert.Equal(["Form (Main)", "JPanel panel1", "JTextField results"], designer.Tree.Rows.Select(r => r.Node.Label));
            int asked = stub.Requests.Count;

            // Pressed on the palette's JButton, dragged on the canvas under the text field (its box ends at y 40).
            Button button = designer.Palette.Buttons["JButton"];
            button.BringIntoView();
            Settle(window);
            Point from = Center(button, window);
            Point to = OnCanvas(designer, new Point(100, 90), window);
            window.MouseDown(from, MouseButton.Left, RawInputModifiers.None);
            window.MouseMove(from + new Point(12, 0), RawInputModifiers.LeftMouseButton);
            window.MouseMove(to, RawInputModifiers.LeftMouseButton);
            Assert.True(designer.IsDragging);
            Assert.True(designer.Overlay.IsVisible);
            Point surface = window.TranslatePoint(to, (Visual)designer.Overlay.Parent!)!.Value;
            Assert.Equal("+ Drop JButton here (new row 1)", designer.TargetAt(surface, null, "JButton")?.Words);
            // The row's bar is as thin as IntelliJ's, its words in a tag beside it; on the field's right edge, a new
            // column 1 named the same way.
            Assert.Equal("+ Drop JButton here (new row 1)", designer.Overlay.Tagged);
            Point edge = OnCanvas(designer, new Point(189, 25), window);
            window.MouseMove(edge, RawInputModifiers.LeftMouseButton);
            Assert.Equal("+ Drop JButton here (new column 1)", designer.Overlay.Tagged);
            window.MouseMove(to, RawInputModifiers.LeftMouseButton);
            window.MouseUp(to, MouseButton.Left, RawInputModifiers.None);
            Settle(window);

            string dropped = OneField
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
            Assert.Equal(dropped, text.Snapshot.ToString());
            Assert.False(designer.Overlay.IsVisible);
            Assert.False(designer.IsDragging);
            Assert.True(text.IsModified);
            Assert.Equal("JButton button1", designer.Selected?.Label);
            Assert.Equal("JButton button1", designer.Tree.Selected?.Label);
            Assert.Equal("JButton button1", designer.Inspector.Node?.Label);
            Assert.Equal("Drop JButton", window.StatusText);
            Assert.Equal([(null, "button1")], bound.Select(b => (b.Was, b.Now)));
            // Drawn again at once, without waiting out typing's pause.
            Assert.True(stub.Requests.Count > asked);
            Assert.Equal(dropped, stub.Requests[^1].Xaml);
            Assert.Contains(window.FormPreviewModel.Elements, e => e.Label == "JButton button1");

            // One undo, from the designer's keys, takes the button and its row back together.
            Assert.True(designer.Tree.FocusRows());
            window.KeyPress(Key.Z, RawInputModifiers.Control, PhysicalKey.Z, "z");
            Settle(window);
            Assert.Equal(OneField, text.Snapshot.ToString());
            Assert.False(text.CanUndo);
            Assert.Equal(OneField, stub.Requests[^1].Xaml);
            Assert.Equal(["Form (Main)", "JPanel panel1", "JTextField results"], designer.Tree.Rows.Select(r => r.Node.Label));
            window.KeyPress(Key.Z, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.Z, "Z");
            Settle(window);
            Assert.Equal(dropped, text.Snapshot.ToString());

            // Code shows the same text, its edit unsaved.
            window.ChooseFormMode(FormViewMode.Code);
            Settle(window);
            Assert.False(window.FormDesignShown);
            Assert.Same(text, window.Editor.Document);
            Assert.Equal(dropped, text.Snapshot.ToString());
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task OverAComponentInAGridNothingDropsEvenWhereTheOuterPanelWouldTakeIt()
    {
        // The grid fills the BorderLayout's Center; its button sits in the outer panel's left quarter, where the outer
        // panel alone would offer its empty West.
        stub.Placed["b0b0b"] = new PreviewBox(0, 0, 0, 0, 200, 120) { Rows = [new(0, 120)], Columns = [new(0, 200)] };
        stub.Placed["d3e4f"] = new PreviewBox(0, 0, 10, 50, 30, 20);
        EditorWindow window = await OpenAsync(GridInBorder);
        try
        {
            FormDesignerView designer = window.FormDesigner;
            TextDocument text = window.Editor.Document;
            designer.Ids = () => "f5a6b";
            Button button = designer.Palette.Buttons["JButton"];
            button.BringIntoView();
            Settle(window);
            Point from = Center(button, window);
            Point over = OnCanvas(designer, new Point(25, 60), window);
            Point past = OnCanvas(designer, new Point(120, 60), window);
            Visual surfaceOf = (Visual)designer.Overlay.Parent!;

            // Over the button: no place, as in IntelliJ, not the outer panel's West; let go there, nothing changes.
            window.MouseDown(from, MouseButton.Left, RawInputModifiers.None);
            window.MouseMove(from + new Point(12, 0), RawInputModifiers.LeftMouseButton);
            window.MouseMove(over, RawInputModifiers.LeftMouseButton);
            Assert.True(designer.IsDragging);
            Assert.Null(designer.TargetAt(window.TranslatePoint(over, surfaceOf)!.Value, null, "JButton"));
            window.MouseUp(over, MouseButton.Left, RawInputModifiers.None);
            Settle(window);
            Assert.Equal(GridInBorder, text.Snapshot.ToString());
            Assert.False(text.CanUndo);

            // In the free space right of it: a new column 1 of the grid, one Undo back.
            window.MouseDown(from, MouseButton.Left, RawInputModifiers.None);
            window.MouseMove(from + new Point(12, 0), RawInputModifiers.LeftMouseButton);
            window.MouseMove(past, RawInputModifiers.LeftMouseButton);
            Assert.Equal("+ Drop JButton here (new column 1)", designer.TargetAt(window.TranslatePoint(past, surfaceOf)!.Value, null, "JButton")?.Words);
            window.MouseUp(past, MouseButton.Left, RawInputModifiers.None);
            Settle(window);
            FormDocumentModel after = FormDocumentModel.Parse(text.Snapshot.ToString());
            FormNode grid = after.All.Single(n => n.Id == "b0b0b");
            Assert.Equal(2, grid.ColumnCount);
            Assert.Equal((0, 0, 1, 1), FormTextEdits.CellOf(after.Nodes.Single(n => n.Binding == "runMe")));
            FormNode added = after.All.Single(n => n.Id == "f5a6b");
            Assert.Same(grid, added.Parent);
            Assert.Equal((0, 1, 1, 1), FormTextEdits.CellOf(added));
            Assert.Single(after.Root!.Children);
            text.Undo();
            Assert.Equal(GridInBorder, text.Snapshot.ToString());
            Assert.False(text.CanUndo);

            // The button dragged over its own body stays the grid's: its own cell, not the West.
            Point own = OnCanvas(designer, new Point(25, 60), window);
            designer.Choose(designer.Model!.Nodes.Single(n => n.Binding == "runMe"));
            Assert.Equal("+ Drop JButton here (cell 0, 0)", designer.TargetAt(window.TranslatePoint(own, surfaceOf)!.Value, designer.Selected)?.Words);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task BesideAShortFieldSpanningTwoColumnsADropAddsTheColumnPastItsSpan()
    {
        // The field spans columns 0 and 1 but is drawn at the left of column 0, free space right of it in column 0.
        stub.Placed["27dc6"] = new PreviewBox(0, 0, 0, 0, 200, 120) { Rows = [new(0, 45), new(45, 120)], Columns = [new(0, 100), new(100, 200)] };
        stub.Placed["a1b2c"] = new PreviewBox(0, 0, 10, 10, 40, 30);
        stub.Placed["d3e4f"] = new PreviewBox(0, 0, 10, 60, 180, 30);
        EditorWindow window = await OpenAsync(SpanningField);
        try
        {
            FormDesignerView designer = window.FormDesigner;
            TextDocument text = window.Editor.Document;
            designer.Ids = () => "f5a6b";
            Button button = designer.Palette.Buttons["JButton"];
            button.BringIntoView();
            Settle(window);
            Point from = Center(button, window);
            Point free = OnCanvas(designer, new Point(80, 25), window);
            Visual surfaceOf = (Visual)designer.Overlay.Parent!;

            // In column 0, more than 15 right of the field: a new column 2 past the field's span, the button below
            // spreading over it.
            window.MouseDown(from, MouseButton.Left, RawInputModifiers.None);
            window.MouseMove(from + new Point(12, 0), RawInputModifiers.LeftMouseButton);
            window.MouseMove(free, RawInputModifiers.LeftMouseButton);
            Assert.True(designer.IsDragging);
            Assert.Equal("+ Drop JButton here (new column 2)", designer.TargetAt(window.TranslatePoint(free, surfaceOf)!.Value, null, "JButton")?.Words);
            window.MouseUp(free, MouseButton.Left, RawInputModifiers.None);
            Settle(window);
            FormDocumentModel after = FormDocumentModel.Parse(text.Snapshot.ToString());
            Assert.Equal(3, after.Root!.ColumnCount);
            Assert.Equal((0, 0, 1, 2), FormTextEdits.CellOf(after.Nodes.Single(n => n.Binding == "results")));
            Assert.Equal((1, 0, 1, 3), FormTextEdits.CellOf(after.Nodes.Single(n => n.Binding == "runMe")));
            Assert.Equal((0, 2, 1, 1), FormTextEdits.CellOf(after.All.Single(n => n.Id == "f5a6b")));
            text.Undo();
            Assert.Equal(SpanningField, text.Snapshot.ToString());
            Assert.False(text.CanUndo);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ThePropertyEditorSetsTheFieldNameTheTextAndAComboBoxsItemsAsOneUndoStepEach()
    {
        EditorWindow window = await OpenAsync(Main);
        try
        {
            FormDesignerView designer = window.FormDesigner;
            TextDocument text = window.Editor.Document;
            List<FormBindingChange> bound = [];
            designer.BindingChanged += (_, change) => bound.Add(change);
            designer.Tree.List.SelectedItem = designer.Tree.Rows.First(r => r.Node.Binding == "runMe");
            Settle(window);
            FormInspector inspector = designer.Inspector;
            Assert.Equal("JButton runMe", inspector.Node?.Label);
            Assert.Equal(
                [FormInspector.FieldName, FormInspector.CustomCreate, FormInspector.HorizontalAlign, FormInspector.VerticalAlign,
                 FormInspector.HorizontalSizePolicy, FormInspector.VerticalSizePolicy, FormInspector.Indent, FormInspector.MinimumSize,
                 FormInspector.PreferredSize, FormInspector.MaximumSize, "text", "toolTipText", "enabled", "horizontalAlignment", "font"],
                inspector.FieldNames);
            Assert.Equal("Fill", Assert.IsType<FormDropDown>(inspector.Field(FormInspector.HorizontalAlign)).SelectedItem);
            Assert.Equal("Can Shrink, Can Grow", Assert.IsType<FormDropDown>(inspector.Field(FormInspector.HorizontalSizePolicy)).SelectedItem);

            // The field name, typed and taken with Enter.
            TextBox field = Assert.IsType<TextBox>(inspector.Field(FormInspector.FieldName));
            Assert.Equal("runMe", field.Text);
            field.Focus();
            field.Text = "convert";
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Settle(window);
            string renamed = Main.Replace("binding=\"runMe\"", "binding=\"convert\"", StringComparison.Ordinal);
            Assert.Equal(renamed, text.Snapshot.ToString());
            Assert.Equal("JButton convert", designer.Selected?.Label);
            Assert.Same(field, inspector.Field(FormInspector.FieldName));
            Assert.Equal([("runMe", "convert")], bound.Select(b => (b.Was, b.Now)));
            Assert.Equal(renamed, stub.Requests[^1].Xaml);

            // The text, with a non-ASCII arrow.
            TextBox words = Assert.IsType<TextBox>(inspector.Field("text"));
            Assert.Equal("Run Me", words.Text);
            words.Text = "Convert →";
            inspector.Commit("text");
            Settle(window);
            string retitled = renamed.Replace("<text value=\"Run Me\"/>", "<text value=\"Convert →\"/>", StringComparison.Ordinal);
            Assert.Equal(retitled, text.Snapshot.ToString());

            // A choice is taken at once: aligned left rather than filling.
            Assert.IsType<FormDropDown>(inspector.Field(FormInspector.HorizontalAlign)).SelectedItem = "Left";
            Settle(window);
            string left = retitled.Replace("hsize-policy=\"3\" anchor=\"0\" fill=\"1\"", "hsize-policy=\"3\" anchor=\"8\" fill=\"0\"", StringComparison.Ordinal);
            Assert.Equal(left, text.Snapshot.ToString());

            // A combo box dropped under the button (its box ends at y 80), its items one to a line.
            Point under = window.TranslatePoint(OnCanvas(designer, new Point(100, 100), window), (Visual)designer.Overlay.Parent!)!.Value;
            Assert.True(designer.Drop(FormCatalog.Entry("JComboBox")!, under));
            Settle(window);
            Assert.Equal("JComboBox comboBox1", designer.Selected?.Label);
            Assert.Contains("row-count=\"3\"", text.Snapshot.ToString(), StringComparison.Ordinal);
            TextBox items = Assert.IsType<TextBox>(inspector.Field(FormInspector.Items));
            Assert.True(items.AcceptsReturn);
            items.Text = "Celsius → Fahrenheit\nFahrenheit → Celsius";
            inspector.Commit(FormInspector.Items);
            Settle(window);
            Assert.Contains("""
                        <properties>
                          <model>
                            <item value="Celsius → Fahrenheit"/>
                            <item value="Fahrenheit → Celsius"/>
                          </model>
                        </properties>
                """, text.Snapshot.ToString(), StringComparison.Ordinal);
            Assert.Equal(["Celsius → Fahrenheit", "Fahrenheit → Celsius"], designer.Selected?.Properties.Single(p => p.Name == "model").Items);

            // Each change was its own step.
            text.Undo();
            Assert.DoesNotContain("<model>", text.Snapshot.ToString(), StringComparison.Ordinal);
            text.Undo();
            Assert.Equal(left, text.Snapshot.ToString());
            text.Undo();
            Assert.Equal(retitled, text.Snapshot.ToString());
            text.Undo();
            Assert.Equal(renamed, text.Snapshot.ToString());
            text.Undo();
            Settle(window);
            Assert.Equal(Main, text.Snapshot.ToString());
            Assert.False(text.CanUndo);
            Assert.Equal(Main, stub.Requests[^1].Xaml);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task TheTreeDeletesStepsAndDragsTheChosenComponentInOneUndoStepEach()
    {
        EditorWindow window = await OpenAsync(Main);
        try
        {
            FormDesignerView designer = window.FormDesigner;
            TextDocument text = window.Editor.Document;

            // Delete removes the button's element; the panel is chosen after. The form's row deletes nothing.
            designer.Tree.List.SelectedItem = designer.Tree.Rows.First(r => r.Node.Binding == "runMe");
            Assert.True(designer.Tree.FocusRows());
            window.KeyPress(Key.Delete, RawInputModifiers.None, PhysicalKey.Delete, null);
            Settle(window);
            Assert.Equal(["Form (Main)", "JPanel panel1", "JTextField results"], designer.Tree.Rows.Select(r => r.Node.Label));
            Assert.DoesNotContain("runMe", text.Snapshot.ToString(), StringComparison.Ordinal);
            Assert.Equal("JPanel panel1", designer.Selected?.Label);
            Assert.Equal("Delete JButton", window.StatusText);
            text.Undo();
            Settle(window);
            Assert.Equal(Main, text.Snapshot.ToString());
            designer.Tree.List.SelectedItem = designer.Tree.Rows[0];
            Assert.True(designer.Tree.FocusRows());
            window.KeyPress(Key.Delete, RawInputModifiers.None, PhysicalKey.Delete, null);
            Settle(window);
            Assert.Equal(Main, text.Snapshot.ToString());

            // Alt+Down on the text field swaps it with the button under it; Alt+Up swaps them back.
            string swapped = Main
                .Replace("<grid row=\"0\" column=\"0\" row-span=\"1\" col-span=\"1\" vsize-policy=\"0\" hsize-policy=\"6\"", "<grid row=\"1\" column=\"0\" row-span=\"1\" col-span=\"1\" vsize-policy=\"0\" hsize-policy=\"6\"", StringComparison.Ordinal)
                .Replace("<grid row=\"1\" column=\"0\" row-span=\"1\" col-span=\"1\" vsize-policy=\"0\" hsize-policy=\"3\"", "<grid row=\"0\" column=\"0\" row-span=\"1\" col-span=\"1\" vsize-policy=\"0\" hsize-policy=\"3\"", StringComparison.Ordinal);
            designer.Tree.List.SelectedItem = designer.Tree.Rows.First(r => r.Node.Binding == "results");
            Assert.True(designer.Tree.FocusRows());
            window.KeyPress(Key.Down, RawInputModifiers.Alt, PhysicalKey.ArrowDown, null);
            Settle(window);
            Assert.Equal(swapped, text.Snapshot.ToString());
            Assert.Equal("JTextField results", designer.Selected?.Label);
            Assert.True(designer.Tree.List.IsKeyboardFocusWithin);
            window.KeyPress(Key.Up, RawInputModifiers.Alt, PhysicalKey.ArrowUp, null);
            Settle(window);
            Assert.Equal(Main, text.Snapshot.ToString());
            text.Undo();
            Assert.Equal(swapped, text.Snapshot.ToString());
            text.Undo();
            Settle(window);
            Assert.Equal(Main, text.Snapshot.ToString());

            // The button's row dragged onto the top of the text field's: a new row 0 above it.
            Control buttonRow = Row(designer, "runMe");
            Control fieldRow = Row(designer, "results");
            Point from = Center(buttonRow, window);
            Point to = fieldRow.TranslatePoint(new Point(fieldRow.Bounds.Width / 2, 2), window)!.Value;
            window.MouseDown(from, MouseButton.Left, RawInputModifiers.None);
            window.MouseMove(from - new Point(0, 8), RawInputModifiers.LeftMouseButton);
            window.MouseMove(to, RawInputModifiers.LeftMouseButton);
            Assert.True(designer.IsDragging);
            window.MouseUp(to, MouseButton.Left, RawInputModifiers.None);
            Settle(window);
            FormDocumentModel moved = FormDocumentModel.Parse(text.Snapshot.ToString());
            Assert.Equal(0, moved.Nodes.Single(n => n.Binding == "runMe").Constraints!.Row);
            Assert.Equal(1, moved.Nodes.Single(n => n.Binding == "results").Constraints!.Row);
            Assert.Equal(3, moved.Root!.RowCount);
            Assert.Equal("Move JButton", window.StatusText);
            Assert.Equal(text.Snapshot.ToString(), stub.Requests[^1].Xaml);
            text.Undo();
            Assert.Equal(Main, text.Snapshot.ToString());
            Assert.False(text.CanUndo);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task AComponentDraggedOnTheCanvasMovesWhereTheDropGuidesShowInOneUndoStep()
    {
        EditorWindow window = await OpenAsync(Main);
        try
        {
            FormDesignerView designer = window.FormDesigner;
            TextDocument text = window.Editor.Document;

            // A press on the button without a drag only chooses it.
            Point button = OnCanvas(designer, new Point(100, 65), window);
            window.MouseDown(button, MouseButton.Left, RawInputModifiers.None);
            window.MouseUp(button, MouseButton.Left, RawInputModifiers.None);
            Settle(window);
            Assert.Equal("JButton runMe", designer.Selected?.Label);
            Assert.Equal(Main, text.Snapshot.ToString());

            // The panel itself (the root) is not dragged: pressed on its empty part and moved, nothing lights up.
            Point empty = OnCanvas(designer, new Point(100, 110), window);
            window.MouseDown(empty, MouseButton.Left, RawInputModifiers.None);
            window.MouseMove(empty - new Point(0, 40), RawInputModifiers.LeftMouseButton);
            Assert.False(designer.IsDragging);
            window.MouseUp(empty - new Point(0, 40), MouseButton.Left, RawInputModifiers.None);
            Settle(window);
            Assert.Equal(Main, text.Snapshot.ToString());

            // Escape lets go of a drag: nothing moves.
            Point top = OnCanvas(designer, new Point(100, 12), window);
            window.MouseDown(button, MouseButton.Left, RawInputModifiers.None);
            window.MouseMove(button - new Point(0, 8), RawInputModifiers.LeftMouseButton);
            window.MouseMove(top, RawInputModifiers.LeftMouseButton);
            Assert.True(designer.IsDragging);
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Assert.False(designer.IsDragging);
            Assert.False(designer.Overlay.IsVisible);
            window.MouseUp(top, MouseButton.Left, RawInputModifiers.None);
            Settle(window);
            Assert.Equal(Main, text.Snapshot.ToString());

            // Dragged onto the top of the text field (its box is 10, 10, 180 × 30): a new row 0 over it, lit as it would go.
            window.MouseDown(button, MouseButton.Left, RawInputModifiers.None);
            window.MouseMove(button - new Point(0, 8), RawInputModifiers.LeftMouseButton);
            window.MouseMove(top, RawInputModifiers.LeftMouseButton);
            Assert.True(designer.IsDragging);
            Assert.True(designer.Overlay.IsVisible);
            Point surface = window.TranslatePoint(top, (Visual)designer.Overlay.Parent!)!.Value;
            Assert.Equal("+ Drop JButton here (new row 0)", designer.TargetAt(surface, designer.Selected)?.Words);
            window.MouseUp(top, MouseButton.Left, RawInputModifiers.None);
            Settle(window);
            Assert.False(designer.IsDragging);
            Assert.False(designer.Overlay.IsVisible);
            FormDocumentModel moved = FormDocumentModel.Parse(text.Snapshot.ToString());
            Assert.Equal(0, moved.Nodes.Single(n => n.Binding == "runMe").Constraints!.Row);
            Assert.Equal(1, moved.Nodes.Single(n => n.Binding == "results").Constraints!.Row);
            Assert.Equal(3, moved.Root!.RowCount);
            Assert.Equal("Move JButton", window.StatusText);
            Assert.Equal("JButton runMe", designer.Selected?.Label);
            Assert.Equal(text.Snapshot.ToString(), stub.Requests[^1].Xaml);
            text.Undo();
            Assert.Equal(Main, text.Snapshot.ToString());
            Assert.False(text.CanUndo);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ThePaletteSitsOverTheTreeInIntelliJsOrderAndOnlyADragAddsFromIt()
    {
        EditorWindow window = await OpenAsync(Main);
        try
        {
            FormDesignerView designer = window.FormDesigner;
            Assert.Equal(FormCatalog.Palette.Select(e => e.Name), designer.Palette.Shown.Select(e => e.Name));
            Assert.True(designer.Palette.Bounds.Bottom <= designer.Tree.Bounds.Top);
            Assert.True(designer.Right.Bounds.Width > 0);
            Assert.DoesNotContain(designer.Palette.GetLogicalDescendants().OfType<TextBlock>(), t => t.Text?.Contains("Passenger", StringComparison.Ordinal) == true);

            // A click on an entry, a press let go without a drag, or Enter in the filter adds nothing: only a drag does.
            designer.Choose(designer.Model!.Nodes.Single(n => n.Binding == "results"));
            Button label = designer.Palette.Buttons["JLabel"];
            label.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            label.BringIntoView();
            Settle(window);
            Point at = Center(label, window);
            window.MouseDown(at, MouseButton.Left, RawInputModifiers.None);
            window.MouseUp(at, MouseButton.Left, RawInputModifiers.None);
            designer.Palette.Filter.Focus();
            designer.Palette.Filter.Text = "JLabel";
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Settle(window);
            Assert.Equal(Main, window.Editor.Document.Snapshot.ToString());
            Assert.False(window.Editor.Document.CanUndo);
            Assert.Equal("Drag JLabel onto the canvas or the tree", ToolTip.GetTip(label));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task TheChosenGridsColumnCaptionsAreChosenByClicksAndTheirMenuInsertsAndSplitsAsOneUndoStepEach()
    {
        PlaceLogin();
        EditorWindow window = await OpenAsync(Login);
        try
        {
            FormDesignerView designer = window.FormDesigner;
            TextDocument text = window.Editor.Document;
            FormGridCaptions captions = designer.Captions;
            designer.Choose(designer.Model!.Nodes.Single(n => n.Binding == "user"));
            Settle(window);

            // The field's grid is captioned: a strip of two columns along its top, two rows down its left, each as long
            // as the previewer's cells; the field's column marked as one that grows.
            Assert.Same(designer.Model!.Root, designer.CaptionedGrid);
            FormGridBands bands = Assert.IsType<FormGridBands>(captions.Bands!());
            Assert.Equal(2, bands.Columns.Count);
            Assert.Equal(2, bands.Rows.Count);
            Assert.Equal([false, true], bands.ColumnsGrow);
            Assert.Equal([false, false], bands.RowsGrow);
            Rect columnStrip = captions.ColumnStrip!.Value;
            Assert.Equal(bands.Box.Top, columnStrip.Bottom, 3);
            Assert.Equal(FormGridCaptions.Thick, columnStrip.Height, 3);
            Assert.Equal(bands.Box.Left, captions.RowStrip!.Value.Right, 3);

            // A click chooses column 1; Ctrl+click adds column 0; a click alone chooses column 0 alone; Shift+click
            // reaches to column 1. The component chosen stays chosen.
            window.MouseDown(Caption(designer, false, 1, window), MouseButton.Left, RawInputModifiers.None);
            window.MouseUp(Caption(designer, false, 1, window), MouseButton.Left, RawInputModifiers.None);
            Assert.Equal("columns 1", Chosen(designer));
            Assert.False(designer.IsDragging);
            window.MouseDown(Caption(designer, false, 0, window), MouseButton.Left, RawInputModifiers.Control);
            window.MouseUp(Caption(designer, false, 0, window), MouseButton.Left, RawInputModifiers.Control);
            Assert.Equal([0, 1], designer.ChosenCells.Indices);
            window.MouseDown(Caption(designer, false, 0, window), MouseButton.Left, RawInputModifiers.None);
            window.MouseUp(Caption(designer, false, 0, window), MouseButton.Left, RawInputModifiers.None);
            Assert.Equal([0], designer.ChosenCells.Indices);
            window.MouseDown(Caption(designer, false, 1, window), MouseButton.Left, RawInputModifiers.Shift);
            window.MouseUp(Caption(designer, false, 1, window), MouseButton.Left, RawInputModifiers.Shift);
            Assert.Equal([0, 1], designer.ChosenCells.Indices);
            Assert.Equal([0, 1], captions.Chosen);
            Assert.Equal("JTextField user", designer.Selected?.Label);
            Assert.Equal(Login, text.Snapshot.ToString());

            // A row's caption chooses rows instead.
            window.MouseDown(Caption(designer, true, 1, window), MouseButton.Left, RawInputModifiers.None);
            window.MouseUp(Caption(designer, true, 1, window), MouseButton.Left, RawInputModifiers.None);
            Assert.Equal("rows 1", Chosen(designer));

            // Right-click on column 1: chosen alone, and its menu in IntelliJ's words.
            RightClick(window, Caption(designer, false, 1, window));
            Assert.Equal("columns 1", Chosen(designer));
            ContextMenu menu = Assert.IsType<ContextMenu>(designer.OpenedMenu);
            Assert.Equal(["Insert column before this", "Insert column after this", "Split column", "Delete column"], Headers(menu));

            // Insert column before this: the field moves on, the button spanning both columns spans the new one too.
            Click(Item(menu, "Insert column before this"));
            menu.Close();
            Settle(window);
            string inserted = Login
                .Replace("row-count=\"2\" column-count=\"2\"", "row-count=\"2\" column-count=\"3\"", StringComparison.Ordinal)
                .Replace("<grid row=\"0\" column=\"1\"", "<grid row=\"0\" column=\"2\"", StringComparison.Ordinal)
                .Replace("row=\"1\" column=\"0\" row-span=\"1\" col-span=\"2\"", "row=\"1\" column=\"0\" row-span=\"1\" col-span=\"3\"", StringComparison.Ordinal);
            Assert.Equal(inserted, text.Snapshot.ToString());
            Assert.Equal("Insert column", window.StatusText);
            Assert.Equal("JTextField user", designer.Selected?.Label);
            Assert.Empty(designer.ChosenCells.Indices);
            Assert.Equal(inserted, stub.Requests[^1].Xaml);
            Assert.Equal(3, captions.Bands!()!.Columns.Count);

            // One Undo, by the keys, with the captions holding them.
            Assert.True(captions.IsFocused);
            window.KeyPress(Key.Z, RawInputModifiers.Control, PhysicalKey.Z, "z");
            Settle(window);
            Assert.Equal(Login, text.Snapshot.ToString());
            Assert.False(text.CanUndo);

            // Split column 0: the label and the button reach over the new column 1, the field moves to column 2.
            RightClick(window, Caption(designer, false, 0, window));
            menu = Assert.IsType<ContextMenu>(designer.OpenedMenu);
            Click(Item(menu, "Split column"));
            menu.Close();
            Settle(window);
            Assert.Equal(Login
                .Replace("row-count=\"2\" column-count=\"2\"", "row-count=\"2\" column-count=\"3\"", StringComparison.Ordinal)
                .Replace("row=\"0\" column=\"0\" row-span=\"1\" col-span=\"1\"", "row=\"0\" column=\"0\" row-span=\"1\" col-span=\"2\"", StringComparison.Ordinal)
                .Replace("<grid row=\"0\" column=\"1\"", "<grid row=\"0\" column=\"2\"", StringComparison.Ordinal)
                .Replace("row=\"1\" column=\"0\" row-span=\"1\" col-span=\"2\"", "row=\"1\" column=\"0\" row-span=\"1\" col-span=\"3\"", StringComparison.Ordinal),
                text.Snapshot.ToString());
            Assert.Equal("Split column", window.StatusText);
            text.Undo();
            Assert.Equal(Login, text.Snapshot.ToString());
            Assert.False(text.CanUndo);

            // Two rows chosen: Insert row after this goes after the last, Split is for one alone, Delete names both.
            window.MouseDown(Caption(designer, true, 0, window), MouseButton.Left, RawInputModifiers.None);
            window.MouseUp(Caption(designer, true, 0, window), MouseButton.Left, RawInputModifiers.None);
            window.MouseDown(Caption(designer, true, 1, window), MouseButton.Left, RawInputModifiers.Shift);
            window.MouseUp(Caption(designer, true, 1, window), MouseButton.Left, RawInputModifiers.Shift);
            RightClick(window, Caption(designer, true, 1, window));
            menu = Assert.IsType<ContextMenu>(designer.OpenedMenu);
            Assert.Equal("rows 0,1", Chosen(designer));
            Assert.Equal(["Insert row before this", "Insert row after this", "Split row", "Delete rows"], Headers(menu));
            Assert.False(Item(menu, "Split row").IsEnabled);
            Assert.False(Item(menu, "Delete rows").IsEnabled);
            Click(Item(menu, "Insert row after this"));
            menu.Close();
            Settle(window);
            Assert.Equal(Login.Replace("row-count=\"2\"", "row-count=\"3\"", StringComparison.Ordinal), text.Snapshot.ToString());
            text.Undo();
            Assert.False(text.CanUndo);

            // The form itself chosen: its root grid is captioned.
            designer.Choose(designer.Model!.Form!);
            Settle(window);
            Assert.Same(designer.Model!.Root, designer.CaptionedGrid);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task DeleteOnTheCaptionsAsksFirstWhereComponentsGoWithTheColumnAndRefusesTheLastRow()
    {
        PlaceLogin();
        EditorWindow window = await OpenAsync(Login);
        try
        {
            FormDesignerView designer = window.FormDesigner;
            TextDocument text = window.Editor.Document;
            designer.Choose(designer.Model!.Nodes.Single(n => n.Binding == "ok"));
            Settle(window);

            // Column 0 holds the label: Delete asks first, and Cancel leaves the form as it was.
            window.MouseDown(Caption(designer, false, 0, window), MouseButton.Left, RawInputModifiers.None);
            window.MouseUp(Caption(designer, false, 0, window), MouseButton.Left, RawInputModifiers.None);
            Assert.True(designer.Captions.IsFocused);
            window.KeyPress(Key.Delete, RawInputModifiers.None, PhysicalKey.Delete, null);
            Control asked = Assert.IsAssignableFrom<Control>(window.Asking);
            Assert.Contains("Delete Column", Words(asked));
            Assert.Contains("Column 0 holds JLabel. Delete the column and the component?", Words(asked));
            // The Project tool window shows, so the shared popup hands the keys to its rows as it closes: the
            // designer takes them back.
            Assert.True(window.Explorer.RowList.IsEffectivelyVisible);
            Click(Buttons(asked).First(b => Equals(b.Content, "Cancel")));
            Settle(window);
            Assert.Null(window.Asking);
            Assert.Equal(Login, text.Snapshot.ToString());
            Assert.True(designer.Captions.IsFocused);

            // Asked again and agreed: the label goes with the column, the field moves back, the button spans one.
            window.KeyPress(Key.Delete, RawInputModifiers.None, PhysicalKey.Delete, null);
            Click(Buttons(Assert.IsAssignableFrom<Control>(window.Asking)).First(b => Equals(b.Content, "Delete")));
            Settle(window);
            string deleted = Login
                .Replace("""
                          <component id="1abe1" class="javax.swing.JLabel">
                            <constraints>
                              <grid row="0" column="0" row-span="1" col-span="1" vsize-policy="0" hsize-policy="0" anchor="8" fill="0" indent="0" use-parent-layout="false"/>
                            </constraints>
                            <properties>
                              <text value="Username"/>
                            </properties>
                          </component>

                    """, string.Empty, StringComparison.Ordinal)
                .Replace("row-count=\"2\" column-count=\"2\"", "row-count=\"2\" column-count=\"1\"", StringComparison.Ordinal)
                .Replace("<grid row=\"0\" column=\"1\"", "<grid row=\"0\" column=\"0\"", StringComparison.Ordinal)
                .Replace("row=\"1\" column=\"0\" row-span=\"1\" col-span=\"2\"", "row=\"1\" column=\"0\" row-span=\"1\" col-span=\"1\"", StringComparison.Ordinal);
            Assert.Equal(deleted, text.Snapshot.ToString());
            Assert.Equal("Delete column", window.StatusText);
            Assert.Equal("JButton ok", designer.Selected?.Label);
            // Undo by the keys undoes the form's edit, not a file deletion in the Project tool window.
            Assert.True(designer.Captions.IsFocused);
            window.KeyPress(Key.Z, RawInputModifiers.Control, PhysicalKey.Z, "z");
            Settle(window);
            Assert.Equal(Login, text.Snapshot.ToString());
            Assert.False(text.CanUndo);

            // An empty column goes at once, without asking: inserted, then deleted, the text as it was.
            designer.ChooseCells(rows: false, 1);
            Assert.True(designer.InsertCells(after: true));
            Settle(window);
            Assert.Contains("column-count=\"3\"", text.Snapshot.ToString(), StringComparison.Ordinal);
            window.MouseDown(Caption(designer, false, 2, window), MouseButton.Left, RawInputModifiers.None);
            window.MouseUp(Caption(designer, false, 2, window), MouseButton.Left, RawInputModifiers.None);
            window.KeyPress(Key.Delete, RawInputModifiers.None, PhysicalKey.Delete, null);
            Settle(window);
            Assert.Null(window.Asking);
            Assert.Equal(Login, text.Snapshot.ToString());
            Assert.Equal("Delete column", window.StatusText);
            text.Undo();
            text.Undo();
            Assert.Equal(Login, text.Snapshot.ToString());
            Assert.False(text.CanUndo);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ARowSwingGivesNoHeightStillHasACaptionToChooseAndDeleteFrom()
    {
        // Once a third row goes in, the previewer gives it no height, at the grid's very bottom, as GridLayoutManager
        // lays out an empty row.
        PlaceLogin();
        stub.Placed["27dc6"] = new PreviewBox(0, 0, 0, 0, 200, 120) { Rows = [new(10, 40), new(50, 120), new(120, 120)], Columns = [new(10, 90), new(100, 190)] };
        EditorWindow window = await OpenAsync(Login);
        try
        {
            FormDesignerView designer = window.FormDesigner;
            TextDocument text = window.Editor.Document;
            designer.Choose(designer.Model!.Nodes.Single(n => n.Binding == "ok"));
            Settle(window);
            RightClick(window, Caption(designer, true, 1, window));
            ContextMenu menu = Assert.IsType<ContextMenu>(designer.OpenedMenu);
            Click(Item(menu, "Insert row after this"));
            menu.Close();
            Settle(window);
            string grown = Login.Replace("row-count=\"2\"", "row-count=\"3\"", StringComparison.Ordinal);
            Assert.Equal(grown, text.Snapshot.ToString());

            // The collapsed row still has a caption of its own, inside the strip, the one above it giving up the room.
            Rect strip = designer.Captions.RowStrip!.Value;
            Rect last = designer.Captions.CaptionOf(true, 2)!.Value;
            Assert.True(last.Height >= FormGridCaptions.Least, $"{last.Height}");
            Assert.Equal(strip.Bottom, last.Bottom, 3);
            Assert.Equal(last.Top, designer.Captions.CaptionOf(true, 1)!.Value.Bottom, 3);

            // Clicked, it is chosen; Delete takes it at once (nothing is in it), and the text is as it was.
            window.MouseDown(Caption(designer, true, 2, window), MouseButton.Left, RawInputModifiers.None);
            window.MouseUp(Caption(designer, true, 2, window), MouseButton.Left, RawInputModifiers.None);
            Assert.Equal("rows 2", Chosen(designer));
            window.KeyPress(Key.Delete, RawInputModifiers.None, PhysicalKey.Delete, null);
            Settle(window);
            Assert.Null(window.Asking);
            Assert.Equal(Login, text.Snapshot.ToString());
            window.KeyPress(Key.Z, RawInputModifiers.Control, PhysicalKey.Z, "z");
            Settle(window);
            Assert.Equal(grown, text.Snapshot.ToString());
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task CaptionsOfAGridCutOffByAViewportStayInsideWhatShows()
    {
        // The previewer clips the grid's box to what shows (a scroll pane's viewport) but gives its rows as laid out:
        // row 1 runs past the box's bottom, row 2 lies wholly beyond it.
        PlaceLogin();
        stub.Placed["27dc6"] = new PreviewBox(0, 0, 0, 0, 200, 120) { Rows = [new(0, 60), new(70, 130), new(140, 200)], Columns = [new(10, 90), new(100, 190)] };
        string tall = Login.Replace("row-count=\"2\"", "row-count=\"3\"", StringComparison.Ordinal);
        EditorWindow window = await OpenAsync(tall);
        try
        {
            FormDesignerView designer = window.FormDesigner;
            designer.Choose(designer.Model!.Nodes.Single(n => n.Binding == "ok"));
            Settle(window);
            Rect strip = designer.Captions.RowStrip!.Value;
            Assert.Equal(strip.Bottom, designer.Captions.CaptionOf(true, 1)!.Value.Bottom, 3);
            Assert.Equal(0, designer.Captions.CaptionOf(true, 2)!.Value.Height, 3);
            for (int i = 0; i < 3; i++)
            {
                Assert.True(designer.Captions.CaptionOf(true, i)!.Value.Bottom <= strip.Bottom + 0.001);
            }

            // Drawing and the pointer agree: the strip's last pixels are row 1's.
            Point bottom = designer.Captions.TranslatePoint(new Point(strip.Center.X, strip.Bottom - 1), window)!.Value;
            window.MouseDown(bottom, MouseButton.Left, RawInputModifiers.None);
            window.MouseUp(bottom, MouseButton.Left, RawInputModifiers.None);
            Assert.Equal("rows 1", Chosen(designer));
            Assert.Equal((true, 1), designer.Captions.CaptionAt(new Point(strip.Center.X, strip.Bottom)));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ADeleteAgreedToAfterTheCaptionedGridChangedDeletesNothing()
    {
        stub.Placed["27dc6"] = new PreviewBox(0, 0, 0, 0, 200, 120) { Rows = [new(10, 110)], Columns = [new(10, 60), new(70, 190)] };
        stub.Placed["1abe1"] = new PreviewBox(0, 0, 10, 40, 50, 30);
        stub.Placed["a0a0a"] = new PreviewBox(0, 0, 70, 10, 120, 100) { Rows = [new(10, 110)], Columns = [new(70, 120), new(130, 190)] };
        stub.Placed["0b0b0"] = new PreviewBox(0, 0, 70, 40, 50, 30);
        stub.Placed["c0c0c"] = new PreviewBox(0, 0, 130, 40, 60, 30);
        EditorWindow window = await OpenAsync(TwoGrids);
        try
        {
            FormDesignerView designer = window.FormDesigner;
            TextDocument text = window.Editor.Document;
            designer.Choose(designer.Model!.Nodes.Single(n => n.Id == "1abe1"));
            Settle(window);
            Assert.Same(designer.Model!.Root, designer.CaptionedGrid);

            // While Delete asks about the outer grid's column 0 (the label), the inner grid's button is chosen; the
            // answer comes yes. Nothing goes: not the label, and not the inner grid's column 0 (its OK button).
            List<string> asked = [];
            designer.ConfirmDelete = (_, question) =>
            {
                asked.Add(question);
                designer.Choose(designer.Model!.Nodes.Single(n => n.Binding == "ok"));
                return Task.FromResult(true);
            };
            window.MouseDown(Caption(designer, false, 0, window), MouseButton.Left, RawInputModifiers.None);
            window.MouseUp(Caption(designer, false, 0, window), MouseButton.Left, RawInputModifiers.None);
            window.KeyPress(Key.Delete, RawInputModifiers.None, PhysicalKey.Delete, null);
            Settle(window);
            Assert.Equal(["Column 0 holds JLabel. Delete the column and the component?"], asked);
            Assert.Equal("a0a0a", designer.CaptionedGrid?.Id);
            Assert.Equal(TwoGrids, text.Snapshot.ToString());
            Assert.False(text.CanUndo);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task DeleteIsRefusedWhereTheGridWouldBeLeftWithoutARow()
    {
        EditorWindow window = await OpenAsync(OneField);
        try
        {
            FormDesignerView designer = window.FormDesigner;
            TextDocument text = window.Editor.Document;
            designer.Choose(designer.Model!.Nodes.Single(n => n.Binding == "results"));
            Settle(window);
            window.MouseDown(Caption(designer, true, 0, window), MouseButton.Left, RawInputModifiers.None);
            window.MouseUp(Caption(designer, true, 0, window), MouseButton.Left, RawInputModifiers.None);
            Assert.Equal("rows 0", Chosen(designer));
            window.KeyPress(Key.Delete, RawInputModifiers.None, PhysicalKey.Delete, null);
            Settle(window);
            Assert.Null(window.Asking);
            Assert.Equal(OneField, text.Snapshot.ToString());
            Assert.False(text.CanUndo);
            Assert.Equal("A grid keeps at least one row", window.StatusText);
            RightClick(window, Caption(designer, true, 0, window));
            Assert.False(Item(Assert.IsType<ContextMenu>(designer.OpenedMenu), "Delete row").IsEnabled);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ANestedGridIsCaptionedRoundItsOwnBoxAndAPanelOfAnotherLayoutIsNot()
    {
        stub.Placed["b0b0b"] = new PreviewBox(0, 0, 40, 30, 150, 80) { Rows = [new(30, 110)], Columns = [new(40, 190)] };
        stub.Placed["d3e4f"] = new PreviewBox(0, 0, 50, 50, 30, 20);
        EditorWindow window = await OpenAsync(GridInBorder);
        try
        {
            FormDesignerView designer = window.FormDesigner;
            designer.Choose(designer.Model!.Nodes.Single(n => n.Binding == "runMe"));
            Settle(window);
            Assert.Equal("b0b0b", designer.CaptionedGrid?.Id);
            Rect box = designer.Captions.Bands!()!.Box;
            Rect view = designer.Canvas.ViewRectOf(new Rect(40, 30, 150, 80));
            Point at = designer.Canvas.TranslatePoint(view.TopLeft, designer.Captions)!.Value;
            Assert.Equal(at.X, box.X, 3);
            Assert.Equal(at.Y, box.Y, 3);
            Assert.Equal(at.Y - FormGridCaptions.Thick, designer.Captions.ColumnStrip!.Value.Y, 3);

            designer.Choose(designer.Model!.Root!);
            Settle(window);
            Assert.Null(designer.CaptionedGrid);
            Assert.Null(designer.Captions.ColumnStrip);
            Assert.False(designer.Captions.HitTest(new Point(at.X + 10, at.Y - 5)));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ASpanHandleDraggedIntoTheNextRowSpansItInOneUndoStepAndOneOverAnotherComponentIsRefused()
    {
        // The login grid with an empty row 2: rows 10–40, 50–80 and 85–115, columns 10–90 and 100–190.
        string tall = Login.Replace("row-count=\"2\"", "row-count=\"3\"", StringComparison.Ordinal);
        stub.Placed["27dc6"] = new PreviewBox(0, 0, 0, 0, 200, 120) { Rows = [new(10, 40), new(50, 80), new(85, 115)], Columns = [new(10, 90), new(100, 190)] };
        stub.Placed["1abe1"] = new PreviewBox(0, 0, 10, 10, 60, 30);
        stub.Placed["f1e1d"] = new PreviewBox(0, 0, 100, 10, 90, 30);
        stub.Placed["0b0b0"] = new PreviewBox(0, 0, 10, 50, 180, 30);
        EditorWindow window = await OpenAsync(tall);
        try
        {
            FormDesignerView designer = window.FormDesigner;
            TextDocument text = window.Editor.Document;

            // The panel chosen has no handles; its button has eight, round its box.
            designer.Choose(designer.Model!.Root!);
            Settle(window);
            Assert.Null(designer.Handles.HandleOf(DesignerHandle.Bottom));
            designer.Choose(designer.Model!.Nodes.Single(n => n.Binding == "ok"));
            Settle(window);
            Assert.All(DesignerHandles.All, h => Assert.NotNull(designer.Handles.HandleOf(h)));
            Point bottomMiddle = OnCanvas(designer, new Point(100, 80), window);
            Assert.Equal(bottomMiddle.X, Handle(designer, DesignerHandle.Bottom, window).X, 3);
            Assert.Equal(bottomMiddle.Y, Handle(designer, DesignerHandle.Bottom, window).Y, 3);

            // Its bottom handle dragged into row 2: the two rows lit and named, then set as one edit.
            Point from = Handle(designer, DesignerHandle.Bottom, window);
            Point to = OnCanvas(designer, new Point(100, 100), window);
            window.MouseDown(from, MouseButton.Left, RawInputModifiers.None);
            window.MouseMove(from + new Point(0, 8), RawInputModifiers.LeftMouseButton);
            window.MouseMove(to, RawInputModifiers.LeftMouseButton);
            Assert.True(designer.IsDragging);
            Assert.True(designer.Overlay.IsVisible);
            Assert.Equal("JButton: 2 rows × 2 columns", designer.SpanShown);
            Assert.False(designer.Handles.Refused);
            window.MouseUp(to, MouseButton.Left, RawInputModifiers.None);
            Settle(window);
            Assert.False(designer.IsDragging);
            Assert.False(designer.Overlay.IsVisible);
            Assert.Null(designer.SpanShown);
            string spanned = tall.Replace("row=\"1\" column=\"0\" row-span=\"1\" col-span=\"2\"", "row=\"1\" column=\"0\" row-span=\"2\" col-span=\"2\"", StringComparison.Ordinal);
            Assert.Equal(spanned, text.Snapshot.ToString());
            Assert.Equal("Resize JButton", window.StatusText);
            Assert.Equal("JButton ok", designer.Selected?.Label);
            Assert.Equal(spanned, stub.Requests[^1].Xaml);
            text.Undo();
            Assert.Equal(tall, text.Snapshot.ToString());
            Assert.False(text.CanUndo);

            // The field's bottom handle dragged into row 1, where the button is: refused, the no-drop cursor, nothing lit;
            // let go there, nothing changes.
            designer.Choose(designer.Model!.Nodes.Single(n => n.Binding == "user"));
            Settle(window);
            from = Handle(designer, DesignerHandle.Bottom, window);
            Point over = OnCanvas(designer, new Point(145, 60), window);
            window.MouseDown(from, MouseButton.Left, RawInputModifiers.None);
            window.MouseMove(from + new Point(0, 8), RawInputModifiers.LeftMouseButton);
            window.MouseMove(over, RawInputModifiers.LeftMouseButton);
            Assert.True(designer.IsDragging);
            Assert.True(designer.Handles.Refused);
            Assert.Null(designer.SpanShown);
            Assert.False(designer.Overlay.IsVisible);
            window.MouseUp(over, MouseButton.Left, RawInputModifiers.None);
            Settle(window);
            Assert.False(designer.Handles.Refused);
            Assert.Equal(tall, text.Snapshot.ToString());
            Assert.False(text.CanUndo);

            // A press on the button's body still moves it, not spans it: its handles stay out of the way.
            designer.Choose(designer.Model!.Nodes.Single(n => n.Binding == "ok"));
            Settle(window);
            Point body = OnCanvas(designer, new Point(60, 65), window);
            window.MouseDown(body, MouseButton.Left, RawInputModifiers.None);
            window.MouseMove(body + new Point(0, 8), RawInputModifiers.LeftMouseButton);
            window.MouseMove(OnCanvas(designer, new Point(100, 100), window), RawInputModifiers.LeftMouseButton);
            Assert.True(designer.IsDragging);
            Assert.Null(designer.SpanShown);
            Assert.Equal("+ Drop JButton here (cell 2, 0)", designer.TargetAt(window.TranslatePoint(OnCanvas(designer, new Point(50, 100), window), (Visual)designer.Overlay.Parent!)!.Value, designer.Selected)?.Words);
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            window.MouseUp(OnCanvas(designer, new Point(100, 100), window), MouseButton.Left, RawInputModifiers.None);
            Settle(window);
            Assert.Equal(tall, text.Snapshot.ToString());
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task CaptionsDraggedAlongTheirStripMoveTheRowsOrColumnsWithWhatIsInThemInOneUndoStep()
    {
        // The login grid with an empty row 2: rows 10–40, 50–80 and 85–115, columns 10–90 and 100–190; the captions'
        // lines between them at 45 and 82.5 down, and 95 across.
        string tall = Login.Replace("row-count=\"2\"", "row-count=\"3\"", StringComparison.Ordinal);
        stub.Placed["27dc6"] = new PreviewBox(0, 0, 0, 0, 200, 120) { Rows = [new(10, 40), new(50, 80), new(85, 115)], Columns = [new(10, 90), new(100, 190)] };
        stub.Placed["1abe1"] = new PreviewBox(0, 0, 10, 10, 60, 30);
        stub.Placed["f1e1d"] = new PreviewBox(0, 0, 100, 10, 90, 30);
        stub.Placed["0b0b0"] = new PreviewBox(0, 0, 10, 50, 180, 30);
        EditorWindow window = await OpenAsync(tall);
        try
        {
            FormDesignerView designer = window.FormDesigner;
            TextDocument text = window.Editor.Document;
            designer.Choose(designer.Model!.Nodes.Single(n => n.Binding == "user"));
            Settle(window);
            Point RowGap(double y) => new(Caption(designer, true, 0, window).X, OnCanvas(designer, new Point(0, y), window).Y);
            Point ColumnGap(double x) => new(OnCanvas(designer, new Point(x, 0), window).X, Caption(designer, false, 0, window).Y);
            void Drag(Point from, Point to, bool letGo = true)
            {
                window.MouseDown(from, MouseButton.Left, RawInputModifiers.None);
                window.MouseMove(from + new Point(0, 8), RawInputModifiers.LeftMouseButton);
                window.MouseMove(to, RawInputModifiers.LeftMouseButton);
                if (letGo)
                {
                    window.MouseUp(to, MouseButton.Left, RawInputModifiers.None);
                    Settle(window);
                }
            }

            // Row 1's caption, pressed (choosing it) and dragged up to the top: the line lit before row 0, named; let go,
            // the button goes to row 0 and the label and the field down to row 1, as one edit, row 0 then chosen.
            Drag(Caption(designer, true, 1, window), RowGap(2), letGo: false);
            Assert.True(designer.IsDragging);
            Assert.Equal("rows 1", Chosen(designer));
            Assert.Equal("Move row 1 before row 0", designer.MoveShown);
            Assert.True(designer.Overlay.IsVisible);
            Assert.False(designer.Captions.Refused);
            window.MouseUp(RowGap(2), MouseButton.Left, RawInputModifiers.None);
            Settle(window);
            Assert.False(designer.IsDragging);
            Assert.False(designer.Overlay.IsVisible);
            Assert.Null(designer.MoveShown);
            string up = tall
                .Replace("<grid row=\"0\"", "<grid row=\"9\"", StringComparison.Ordinal)
                .Replace("<grid row=\"1\"", "<grid row=\"0\"", StringComparison.Ordinal)
                .Replace("<grid row=\"9\"", "<grid row=\"1\"", StringComparison.Ordinal);
            Assert.Equal(up, text.Snapshot.ToString());
            Assert.Equal("Move row", window.StatusText);
            Assert.Equal("rows 0", Chosen(designer));
            Assert.Equal("JTextField user", designer.Selected?.Label);
            Assert.Equal(up, stub.Requests[^1].Xaml);
            text.Undo();
            Assert.Equal(tall, text.Snapshot.ToString());
            Assert.False(text.CanUndo);

            // Row 0 down past the last: the button and the empty row move up one, the label and the field go last.
            Drag(Caption(designer, true, 0, window), RowGap(118), letGo: false);
            Assert.Equal("Move row 0 after row 2", designer.MoveShown);
            window.MouseUp(RowGap(118), MouseButton.Left, RawInputModifiers.None);
            Settle(window);
            Assert.Equal(tall
                .Replace("<grid row=\"1\"", "<grid row=\"0\"", StringComparison.Ordinal)
                .Replace("<grid row=\"0\" column=\"0\" row-span=\"1\" col-span=\"1\"", "<grid row=\"2\" column=\"0\" row-span=\"1\" col-span=\"1\"", StringComparison.Ordinal)
                .Replace("<grid row=\"0\" column=\"1\"", "<grid row=\"2\" column=\"1\"", StringComparison.Ordinal),
                text.Snapshot.ToString());
            Assert.Equal("rows 2", Chosen(designer));
            text.Undo();
            Assert.False(text.CanUndo);

            // Rows 0 and 1 chosen, the press on row 0 keeping both, dragged past the last: both move down one, together.
            window.MouseDown(Caption(designer, true, 0, window), MouseButton.Left, RawInputModifiers.None);
            window.MouseUp(Caption(designer, true, 0, window), MouseButton.Left, RawInputModifiers.None);
            window.MouseDown(Caption(designer, true, 1, window), MouseButton.Left, RawInputModifiers.Shift);
            window.MouseUp(Caption(designer, true, 1, window), MouseButton.Left, RawInputModifiers.Shift);
            Assert.Equal("rows 0,1", Chosen(designer));
            Drag(Caption(designer, true, 0, window), RowGap(118), letGo: false);
            Assert.Equal("rows 0,1", Chosen(designer));
            Assert.Equal("Move rows 0, 1 after row 2", designer.MoveShown);
            window.MouseUp(RowGap(118), MouseButton.Left, RawInputModifiers.None);
            Settle(window);
            Assert.Equal(tall
                .Replace("<grid row=\"1\"", "<grid row=\"2\"", StringComparison.Ordinal)
                .Replace("<grid row=\"0\"", "<grid row=\"1\"", StringComparison.Ordinal), text.Snapshot.ToString());
            Assert.Equal("Move 2 rows", window.StatusText);
            Assert.Equal("rows 1,2", Chosen(designer));

            // A click without a drag on one of the two chosen chooses it alone, and moves nothing.
            window.MouseDown(Caption(designer, true, 2, window), MouseButton.Left, RawInputModifiers.None);
            window.MouseUp(Caption(designer, true, 2, window), MouseButton.Left, RawInputModifiers.None);
            Settle(window);
            Assert.Equal("rows 2", Chosen(designer));
            Assert.False(designer.IsDragging);
            text.Undo();
            Assert.Equal(tall, text.Snapshot.ToString());
            Assert.False(text.CanUndo);

            // Column 0 right past column 1: the label and the field change places; the button spanning both stays.
            Drag(Caption(designer, false, 0, window), ColumnGap(198), letGo: false);
            Assert.Equal("columns 0", Chosen(designer));
            Assert.Equal("Move column 0 after column 1", designer.MoveShown);
            window.MouseUp(ColumnGap(198), MouseButton.Left, RawInputModifiers.None);
            Settle(window);
            string swapped = tall
                .Replace("<grid row=\"0\" column=\"0\"", "<grid row=\"0\" column=\"9\"", StringComparison.Ordinal)
                .Replace("<grid row=\"0\" column=\"1\"", "<grid row=\"0\" column=\"0\"", StringComparison.Ordinal)
                .Replace("<grid row=\"0\" column=\"9\"", "<grid row=\"0\" column=\"1\"", StringComparison.Ordinal);
            Assert.Equal(swapped, text.Snapshot.ToString());
            Assert.Equal("Move column", window.StatusText);
            Assert.Equal("columns 1", Chosen(designer));

            // And back left, before column 0.
            Drag(Caption(designer, false, 1, window), ColumnGap(2));
            Assert.Equal(tall, text.Snapshot.ToString());
            Assert.Equal("columns 0", Chosen(designer));
            text.Undo();
            text.Undo();
            Assert.Equal(tall, text.Snapshot.ToString());
            Assert.False(text.CanUndo);

            // Column 0 to the line beside it changes nothing: refused, the no-drop cursor, nothing lit; let go, no edit.
            Drag(Caption(designer, false, 0, window), ColumnGap(95), letGo: false);
            Assert.True(designer.IsDragging);
            Assert.True(designer.Captions.Refused);
            Assert.Null(designer.MoveShown);
            Assert.False(designer.Overlay.IsVisible);
            window.MouseUp(ColumnGap(95), MouseButton.Left, RawInputModifiers.None);
            Settle(window);
            Assert.False(designer.Captions.Refused);
            Assert.Equal(tall, text.Snapshot.ToString());
            Assert.False(text.CanUndo);

            // The button spanning rows 1 and 2: row 2 dragged to the top would cut it in two, so it is refused.
            string spanned = tall.Replace("row=\"1\" column=\"0\" row-span=\"1\"", "row=\"1\" column=\"0\" row-span=\"2\"", StringComparison.Ordinal);
            Assert.True(designer.Apply(FormTextEdits.SetSpan(designer.Model!, designer.Model!.Nodes.Single(n => n.Binding == "ok"), 1, 0, 2, 2)));
            Settle(window);
            Assert.Equal(spanned, text.Snapshot.ToString());
            Drag(Caption(designer, true, 2, window), RowGap(2), letGo: false);
            Assert.True(designer.Captions.Refused);
            Assert.False(designer.Overlay.IsVisible);
            window.MouseUp(RowGap(2), MouseButton.Left, RawInputModifiers.None);
            Settle(window);
            Assert.Equal(spanned, text.Snapshot.ToString());
            Assert.Equal("rows 2", Chosen(designer));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task AGridBagPanelTakesCellEdgeDropsCaptionsSpanHandlesAndCaptionMovesWithItsWeightsKept()
    {
        // The login grid as a GridBagLayout: rows 10–40 and 50–90, columns 10–90 and 100–190; the label and the field
        // (weight x 1) in row 0, the button (weight y 0.5) in row 1, column 0, the cell beside it empty.
        string form = FormTextEditsTests.GridBagLogin;
        stub.Placed["27dc6"] = new PreviewBox(0, 0, 0, 0, 200, 120) { Rows = [new(10, 40), new(50, 90)], Columns = [new(10, 90), new(100, 190)] };
        stub.Placed["1abe1"] = new PreviewBox(0, 0, 10, 10, 60, 30);
        stub.Placed["f1e1d"] = new PreviewBox(0, 0, 100, 10, 90, 30);
        stub.Placed["0b0b0"] = new PreviewBox(0, 0, 10, 50, 80, 40);
        EditorWindow window = await OpenAsync(form);
        try
        {
            FormDesignerView designer = window.FormDesigner;
            TextDocument text = window.Editor.Document;
            designer.Ids = () => "d3e4f";

            // Captioned like a GridLayoutManager grid, its grow markers from the weights.
            designer.Choose(designer.Model!.Nodes.Single(n => n.Binding == "user"));
            Settle(window);
            Assert.Same(designer.Model!.Root, designer.CaptionedGrid);
            FormGridBands bands = Assert.IsType<FormGridBands>(designer.Captions.Bands!());
            Assert.Equal(2, bands.Columns.Count);
            Assert.Equal(2, bands.Rows.Count);
            Assert.Equal([false, true], bands.ColumnsGrow);
            Assert.Equal([false, true], bands.RowsGrow);

            // A palette button dragged onto the field's right edge: a new column 2, named as IntelliJ names it; let go,
            // the button goes in with a <gridbag> of its own and no column count is written.
            Button palette = designer.Palette.Buttons["JButton"];
            palette.BringIntoView();
            Settle(window);
            Point from = Center(palette, window);
            Point edge = OnCanvas(designer, new Point(189, 25), window);
            window.MouseDown(from, MouseButton.Left, RawInputModifiers.None);
            window.MouseMove(from + new Point(12, 0), RawInputModifiers.LeftMouseButton);
            window.MouseMove(edge, RawInputModifiers.LeftMouseButton);
            Assert.True(designer.IsDragging);
            Assert.Equal("+ Drop JButton here (new column 2)", designer.Overlay.Tagged);
            window.MouseUp(edge, MouseButton.Left, RawInputModifiers.None);
            Settle(window);
            string dropped = form.Replace("""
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
                """, StringComparison.Ordinal);
            Assert.Equal(dropped, text.Snapshot.ToString());
            text.Undo();
            Assert.Equal(form, text.Snapshot.ToString());
            Assert.False(text.CanUndo);

            // Insert column before column 1 from its caption's menu: the field moves on, its weights and ipadx kept.
            designer.Choose(designer.Model!.Nodes.Single(n => n.Binding == "user"));
            Settle(window);
            RightClick(window, Caption(designer, false, 1, window));
            ContextMenu menu = Assert.IsType<ContextMenu>(designer.OpenedMenu);
            Assert.Equal(["Insert column before this", "Insert column after this", "Split column", "Delete column"], Headers(menu));
            Click(Item(menu, "Insert column before this"));
            menu.Close();
            Settle(window);
            Assert.Equal(form.Replace("<grid row=\"0\" column=\"1\"", "<grid row=\"0\" column=\"2\"", StringComparison.Ordinal), text.Snapshot.ToString());
            Assert.Equal("Insert column", window.StatusText);
            text.Undo();
            Assert.Equal(form, text.Snapshot.ToString());
            Assert.False(text.CanUndo);

            // Delete on row 1's caption asks (the button goes with it), then deletes; one Undo by the keys puts it back.
            window.MouseDown(Caption(designer, true, 1, window), MouseButton.Left, RawInputModifiers.None);
            window.MouseUp(Caption(designer, true, 1, window), MouseButton.Left, RawInputModifiers.None);
            window.KeyPress(Key.Delete, RawInputModifiers.None, PhysicalKey.Delete, null);
            Click(Buttons(Assert.IsAssignableFrom<Control>(window.Asking)).First(b => Equals(b.Content, "Delete")));
            Settle(window);
            Assert.Equal(form.Replace(FormTextEditsTests.GridBagLoginButton, string.Empty, StringComparison.Ordinal), text.Snapshot.ToString());
            Assert.Equal("Delete row", window.StatusText);
            Assert.True(designer.Captions.IsFocused);
            window.KeyPress(Key.Z, RawInputModifiers.Control, PhysicalKey.Z, "z");
            Settle(window);
            Assert.Equal(form, text.Snapshot.ToString());
            Assert.False(text.CanUndo);

            // The button chosen has span handles; its right one dragged into column 1 spans it over the empty cell.
            designer.Choose(designer.Model!.Nodes.Single(n => n.Binding == "ok"));
            Settle(window);
            from = Handle(designer, DesignerHandle.Right, window);
            Point to = OnCanvas(designer, new Point(150, 70), window);
            window.MouseDown(from, MouseButton.Left, RawInputModifiers.None);
            window.MouseMove(from + new Point(8, 0), RawInputModifiers.LeftMouseButton);
            window.MouseMove(to, RawInputModifiers.LeftMouseButton);
            Assert.True(designer.IsDragging);
            Assert.Equal("JButton: 1 row × 2 columns", designer.SpanShown);
            Assert.False(designer.Handles.Refused);
            window.MouseUp(to, MouseButton.Left, RawInputModifiers.None);
            Settle(window);
            Assert.Equal(form.Replace("row=\"1\" column=\"0\" row-span=\"1\" col-span=\"1\"", "row=\"1\" column=\"0\" row-span=\"1\" col-span=\"2\"", StringComparison.Ordinal),
                text.Snapshot.ToString());
            Assert.Equal("Resize JButton", window.StatusText);
            text.Undo();
            Assert.Equal(form, text.Snapshot.ToString());
            Assert.False(text.CanUndo);

            // Row 1's caption dragged up before row 0: the button goes to row 0, the label and the field to row 1.
            Point top = new(Caption(designer, true, 0, window).X, OnCanvas(designer, new Point(0, 2), window).Y);
            from = Caption(designer, true, 1, window);
            window.MouseDown(from, MouseButton.Left, RawInputModifiers.None);
            window.MouseMove(from + new Point(0, 8), RawInputModifiers.LeftMouseButton);
            window.MouseMove(top, RawInputModifiers.LeftMouseButton);
            Assert.Equal("Move row 1 before row 0", designer.MoveShown);
            window.MouseUp(top, MouseButton.Left, RawInputModifiers.None);
            Settle(window);
            Assert.Equal(form
                .Replace("<grid row=\"0\"", "<grid row=\"9\"", StringComparison.Ordinal)
                .Replace("<grid row=\"1\"", "<grid row=\"0\"", StringComparison.Ordinal)
                .Replace("<grid row=\"9\"", "<grid row=\"1\"", StringComparison.Ordinal), text.Snapshot.ToString());
            Assert.Equal("Move row", window.StatusText);
            text.Undo();
            Assert.Equal(form, text.Snapshot.ToString());
            Assert.False(text.CanUndo);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ACaptionDragLetGoOffTheCanvasMovesNothing()
    {
        string tall = Login.Replace("row-count=\"2\"", "row-count=\"3\"", StringComparison.Ordinal);
        stub.Placed["27dc6"] = new PreviewBox(0, 0, 0, 0, 200, 120) { Rows = [new(10, 40), new(50, 80), new(85, 115)], Columns = [new(10, 90), new(100, 190)] };
        stub.Placed["1abe1"] = new PreviewBox(0, 0, 10, 10, 60, 30);
        stub.Placed["f1e1d"] = new PreviewBox(0, 0, 100, 10, 90, 30);
        stub.Placed["0b0b0"] = new PreviewBox(0, 0, 10, 50, 180, 30);
        EditorWindow window = await OpenAsync(tall);
        try
        {
            FormDesignerView designer = window.FormDesigner;
            TextDocument text = window.Editor.Document;
            designer.Choose(designer.Model!.Nodes.Single(n => n.Binding == "user"));
            Settle(window);

            // Row 1 dragged over the palette, level with row 0: off the canvas, refused; let go there, nothing moves.
            Point from = Caption(designer, true, 1, window);
            Point palette = new(Center(designer.Palette, window).X, Caption(designer, true, 0, window).Y - 10);
            window.MouseDown(from, MouseButton.Left, RawInputModifiers.None);
            window.MouseMove(from + new Point(0, -8), RawInputModifiers.LeftMouseButton);
            window.MouseMove(palette, RawInputModifiers.LeftMouseButton);
            Assert.True(designer.IsDragging);
            Assert.True(designer.Captions.Refused);
            Assert.Null(designer.MoveShown);
            Assert.False(designer.Overlay.IsVisible);
            window.MouseUp(palette, MouseButton.Left, RawInputModifiers.None);
            Settle(window);
            Assert.False(designer.IsDragging);
            Assert.Equal(tall, text.Snapshot.ToString());
            Assert.False(text.CanUndo);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task InAGridWhoseFirstRowsAreScrolledOutOfSightADragToTheTopGoesBeforeTheFirstRowShown()
    {
        // Four rows, the first two above the viewport's top; the label and the field in row 2, the button in row 3.
        string four = Login
            .Replace("row-count=\"2\"", "row-count=\"4\"", StringComparison.Ordinal)
            .Replace("<grid row=\"1\"", "<grid row=\"3\"", StringComparison.Ordinal)
            .Replace("<grid row=\"0\"", "<grid row=\"2\"", StringComparison.Ordinal);
        stub.Placed["27dc6"] = new PreviewBox(0, 0, 0, 0, 200, 120) { Rows = [new(-140, -80), new(-70, -10), new(0, 55), new(65, 120)], Columns = [new(10, 90), new(100, 190)] };
        stub.Placed["1abe1"] = new PreviewBox(0, 0, 10, 10, 60, 30);
        stub.Placed["f1e1d"] = new PreviewBox(0, 0, 100, 10, 90, 30);
        stub.Placed["0b0b0"] = new PreviewBox(0, 0, 10, 70, 180, 30);
        EditorWindow window = await OpenAsync(four);
        try
        {
            FormDesignerView designer = window.FormDesigner;
            TextDocument text = window.Editor.Document;
            designer.Choose(designer.Model!.Nodes.Single(n => n.Binding == "ok"));
            Settle(window);
            Assert.Equal(0, designer.Captions.CaptionOf(true, 0)!.Value.Height, 3);
            Assert.Equal(0, designer.Captions.CaptionOf(true, 1)!.Value.Height, 3);

            // Row 3 dragged to the strip's top: the bar is before row 2, the first shown, and so is the move.
            Point from = Caption(designer, true, 3, window);
            Point top = designer.Captions.TranslatePoint(new Point(designer.Captions.RowStrip!.Value.Center.X, designer.Captions.RowStrip!.Value.Top + 1), window)!.Value;
            window.MouseDown(from, MouseButton.Left, RawInputModifiers.None);
            window.MouseMove(from + new Point(0, -8), RawInputModifiers.LeftMouseButton);
            window.MouseMove(top, RawInputModifiers.LeftMouseButton);
            Assert.Equal("Move row 3 before row 2", designer.MoveShown);
            window.MouseUp(top, MouseButton.Left, RawInputModifiers.None);
            Settle(window);
            Assert.Equal(Login
                .Replace("row-count=\"2\"", "row-count=\"4\"", StringComparison.Ordinal)
                .Replace("<grid row=\"1\"", "<grid row=\"2\"", StringComparison.Ordinal)
                .Replace("<grid row=\"0\"", "<grid row=\"3\"", StringComparison.Ordinal), text.Snapshot.ToString());
            Assert.Equal("rows 2", Chosen(designer));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ACaptionDragStopsWhenTheGridChangesUnderIt()
    {
        // Row 1 empty, the button in row 2: rows 10–40, 50–80 and 85–115.
        string gapped = Login
            .Replace("row-count=\"2\"", "row-count=\"3\"", StringComparison.Ordinal)
            .Replace("<grid row=\"1\"", "<grid row=\"2\"", StringComparison.Ordinal);
        stub.Placed["27dc6"] = new PreviewBox(0, 0, 0, 0, 200, 120) { Rows = [new(10, 40), new(50, 80), new(85, 115)], Columns = [new(10, 90), new(100, 190)] };
        stub.Placed["1abe1"] = new PreviewBox(0, 0, 10, 10, 60, 30);
        stub.Placed["f1e1d"] = new PreviewBox(0, 0, 100, 10, 90, 30);
        stub.Placed["0b0b0"] = new PreviewBox(0, 0, 10, 85, 180, 30);
        EditorWindow window = await OpenAsync(gapped);
        try
        {
            FormDesignerView designer = window.FormDesigner;
            TextDocument text = window.Editor.Document;
            designer.Choose(designer.Model!.Nodes.Single(n => n.Binding == "user"));
            Settle(window);

            // The empty row 1 dragged towards the top, then deleted by its key mid-drag: the drag ends there, so the
            // release moves nothing (the button, now row 1, stays).
            Point from = Caption(designer, true, 1, window);
            Point top = OnCanvas(designer, new Point(0, 2), window).WithX(from.X);
            window.MouseDown(from, MouseButton.Left, RawInputModifiers.None);
            window.MouseMove(from + new Point(0, -8), RawInputModifiers.LeftMouseButton);
            window.MouseMove(top, RawInputModifiers.LeftMouseButton);
            Assert.Equal("Move row 1 before row 0", designer.MoveShown);
            window.KeyPress(Key.Delete, RawInputModifiers.None, PhysicalKey.Delete, null);
            Settle(window);
            string deleted = Login;
            Assert.Equal(deleted, text.Snapshot.ToString());
            Assert.False(designer.IsDragging);
            Assert.False(designer.Overlay.IsVisible);
            window.MouseMove(top + new Point(0, 1), RawInputModifiers.LeftMouseButton);
            window.MouseUp(top, MouseButton.Left, RawInputModifiers.None);
            Settle(window);
            Assert.Equal(deleted, text.Snapshot.ToString());
            Assert.False(designer.Captions.Refused);
            text.Undo();
            Assert.Equal(gapped, text.Snapshot.ToString());
            Assert.False(text.CanUndo);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task EachOfTheEightHandlesGrowsTheSpanThatWayAndShrinksItBackAsOneUndoStepEach()
    {
        // A three by three grid with the field alone in its middle cell: rows 0–40, 40–80, 80–120; columns 0–66,
        // 66–133, 133–200; the field drawn at 70, 45, 60 × 30.
        string middle = OneField
            .Replace("row-count=\"1\" column-count=\"1\"", "row-count=\"3\" column-count=\"3\"", StringComparison.Ordinal)
            .Replace("row=\"0\" column=\"0\"", "row=\"1\" column=\"1\"", StringComparison.Ordinal);
        stub.Placed["27dc6"] = new PreviewBox(0, 0, 0, 0, 200, 120) { Rows = [new(0, 40), new(40, 80), new(80, 120)], Columns = [new(0, 66), new(66, 133), new(133, 200)] };
        stub.Placed["a1b2c"] = new PreviewBox(0, 0, 70, 45, 60, 30);
        EditorWindow window = await OpenAsync(middle);
        try
        {
            FormDesignerView designer = window.FormDesigner;
            TextDocument text = window.Editor.Document;
            designer.Choose(designer.Model!.Nodes.Single(n => n.Binding == "results"));
            Settle(window);
            (DesignerHandle Handle, (int, int, int, int) Grown, string Words)[] cases =
            [
                (DesignerHandle.TopLeft, (0, 0, 2, 2), "JTextField: 2 rows × 2 columns"),
                (DesignerHandle.Top, (0, 1, 2, 1), "JTextField: 2 rows × 1 column"),
                (DesignerHandle.TopRight, (0, 1, 2, 2), "JTextField: 2 rows × 2 columns"),
                (DesignerHandle.Right, (1, 1, 1, 2), "JTextField: 1 row × 2 columns"),
                (DesignerHandle.BottomRight, (1, 1, 2, 2), "JTextField: 2 rows × 2 columns"),
                (DesignerHandle.Bottom, (1, 1, 2, 1), "JTextField: 2 rows × 1 column"),
                (DesignerHandle.BottomLeft, (1, 0, 2, 2), "JTextField: 2 rows × 2 columns"),
                (DesignerHandle.Left, (1, 0, 1, 2), "JTextField: 1 row × 2 columns"),
            ];
            foreach ((DesignerHandle handle, (int, int, int, int) grown, string words) in cases)
            {
                // Out by 45 each way the handle moves (into the outer row or column), then in by 10 (back to the middle).
                Vector Toward(double by) => new(
                    handle.HasFlag(DesignerHandle.Left) ? -by : handle.HasFlag(DesignerHandle.Right) ? by : 0,
                    handle.HasFlag(DesignerHandle.Top) ? -by : handle.HasFlag(DesignerHandle.Bottom) ? by : 0);
                Assert.Equal(words, Drag(handle, Toward(45)));
                Assert.Equal(grown, FormTextEdits.CellOf(designer.Model!.Nodes.Single(n => n.Binding == "results")));
                Assert.Equal("JTextField results", designer.Selected?.Label);
                Assert.Equal("JTextField: 1 row × 1 column", Drag(handle, Toward(-10)));
                Assert.Equal(middle, text.Snapshot.ToString());
                text.Undo();
                Assert.NotEqual(middle, text.Snapshot.ToString());
                text.Undo();
                Assert.Equal(middle, text.Snapshot.ToString());
            }
            Assert.False(text.CanUndo);

            // Dragged far past the grid, a corner stops at its last row and column.
            Assert.Equal("JTextField: 2 rows × 2 columns", Drag(DesignerHandle.BottomRight, new Vector(100, 100)));
            Assert.Equal((1, 1, 2, 2), FormTextEdits.CellOf(designer.Model!.Nodes.Single(n => n.Binding == "results")));
            Assert.Contains("row-count=\"3\" column-count=\"3\"", text.Snapshot.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            window.Close();
        }

        // A handle pressed, moved by a design's vector (past the drag's threshold first), and let go: what it lit.
        string? Drag(DesignerHandle handle, Vector by)
        {
            FormDesignerView designer = window.FormDesigner;
            Point from = Handle(designer, handle, window);
            Point to = from + (by * designer.Canvas.Zoom);
            window.MouseDown(from, MouseButton.Left, RawInputModifiers.None);
            window.MouseMove(from + (by * designer.Canvas.Zoom * 3), RawInputModifiers.LeftMouseButton);
            window.MouseMove(to, RawInputModifiers.LeftMouseButton);
            string? shown = designer.SpanShown;
            window.MouseUp(to, MouseButton.Left, RawInputModifiers.None);
            Settle(window);
            return shown;
        }
    }

    [AvaloniaFact]
    public void OnANarrowComponentEachHandlesMiddleTakesThatHandleNotACornerReachingOverIt()
    {
        // Drawn 10 wide (or 4 × 4, zoomed out): the corners' squares and reach cover the top and bottom middles.
        foreach (Rect box in new[] { new Rect(20, 20, 10, 30), new Rect(20, 20, 4, 4) })
        {
            DesignerHandles handles = new() { Box = () => box };
            Assert.All(DesignerHandles.All, h => Assert.Equal(h, handles.HandleAt(handles.HandleOf(h)!.Value.Center)));
        }
        // Off the middles, the nearest handle still wins; past every reach, none.
        DesignerHandles narrow = new() { Box = () => new Rect(20, 20, 10, 30) };
        Assert.Equal(DesignerHandle.TopLeft, narrow.HandleAt(new Point(18, 19)));
        Assert.Equal(DesignerHandle.Top, narrow.HandleAt(new Point(25.5, 21)));
        Assert.Equal(DesignerHandle.None, narrow.HandleAt(new Point(25, 28)));
    }

    /// <summary>The middle of a selection handle as the window has it.</summary>
    private static Point Handle(FormDesignerView designer, DesignerHandle handle, Visual window) =>
        designer.Handles.TranslatePoint(designer.Handles.HandleOf(handle)!.Value.Center, window)!.Value;

    /// <summary>The login form's boxes and cells: rows 10–40 and 50–90, columns 10–90 and 100–190.</summary>
    private void PlaceLogin()
    {
        stub.Placed["27dc6"] = new PreviewBox(0, 0, 0, 0, 200, 120) { Rows = [new(10, 40), new(50, 90)], Columns = [new(10, 90), new(100, 190)] };
        stub.Placed["1abe1"] = new PreviewBox(0, 0, 10, 10, 60, 30);
        stub.Placed["f1e1d"] = new PreviewBox(0, 0, 100, 10, 90, 30);
        stub.Placed["0b0b0"] = new PreviewBox(0, 0, 10, 50, 180, 40);
    }

    /// <summary>The middle of a row's (or column's) caption as the window has it.</summary>
    private static Point Caption(FormDesignerView designer, bool rows, int index, Visual window) =>
        designer.Captions.TranslatePoint(designer.Captions.CaptionOf(rows, index)!.Value.Center, window)!.Value;

    /// <summary>The rows or columns chosen on the captions: <c>columns 0,1</c>.</summary>
    private static string Chosen(FormDesignerView designer) =>
        $"{(designer.ChosenCells.Rows ? "rows" : "columns")} {string.Join(",", designer.ChosenCells.Indices)}";

    private static void RightClick(EditorWindow window, Point at)
    {
        window.MouseDown(at, MouseButton.Right, RawInputModifiers.None);
        window.MouseUp(at, MouseButton.Right, RawInputModifiers.None);
        Settle(window);
    }

    private static string[] Headers(ContextMenu menu) => [.. menu.Items.OfType<MenuItem>().Select(i => (string)i.Header!)];

    private static MenuItem Item(ContextMenu menu, string header) => menu.Items.OfType<MenuItem>().Single(i => (string?)i.Header == header);

    private static void Click(Control control) => control.RaiseEvent(new RoutedEventArgs(control is MenuItem ? MenuItem.ClickEvent : Button.ClickEvent));

    private static IEnumerable<Button> Buttons(Control asked) => asked.GetLogicalDescendants().OfType<Button>();

    private static string[] Words(Control asked) => [.. asked.GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text ?? string.Empty)];

    /// <summary>The window on the folder (trusted first, so no banner moves what is measured), the form shown in Design.</summary>
    private async Task<EditorWindow> OpenAsync(string form)
    {
        string path = Write(Path.Combine("src", "Main.form"), form);
        trusted = WorkspaceTrust.FolderToTrust(root) ?? root;
        WorkspaceTrust.Trust(root);
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Width = 1400;
        window.Height = 800;
        window.FormPreviews.Connect = _ => (stub, null);
        window.Show();
        await window.OpenWorkspaceAsync(root, TestContext.Current.CancellationToken);
        Settle(window);
        window.OpenSource(path);
        Settle(window);
        window.ChooseFormMode(FormViewMode.Design);
        Settle(window);
        Assert.True(window.FormDesignShown);
        Assert.NotNull(window.FormPreviewModel.Frame);
        return window;
    }

    private static Control Row(FormDesignerView designer, string binding) =>
        designer.Tree.List.ContainerFromItem(designer.Tree.Rows.First(r => r.Node.Binding == binding))!;

    private static Point Center(Control control, Visual window) =>
        control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;

    /// <summary>A point of the design as the window has it.</summary>
    private static Point OnCanvas(FormDesignerView designer, Point design, Visual window) =>
        designer.Canvas.TranslatePoint(designer.Canvas.ViewRectOf(new Rect(design, new Size())).TopLeft, window)!.Value;

    private static void Settle(EditorWindow window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }

    private string Write(string relative, string text)
    {
        string path = Path.Combine(root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    /// <summary>A form previewer that draws a 200 × 120 frame of each text at once: the root's box the whole frame, and
    /// each component under it stacked down from the top, 30 high and 10 apart, each pointing at its element's name;
    /// a node whose id is in <see cref="Placed"/> gets that box instead (its rows and columns too).</summary>
    private sealed class StubTransport : IPreviewTransport<FormPreviewRequest>
    {
        public List<FormPreviewRequest> Requests { get; } = [];

        public Dictionary<string, PreviewBox> Placed { get; } = [];

        public event EventHandler<PreviewReply>? Replied;

        public event EventHandler<string>? Ended;

        public void Send(FormPreviewRequest request)
        {
            Requests.Add(request);
            Replied?.Invoke(this, new PreviewReply
            {
                Kind = PreviewKinds.Frame,
                Sequence = request.Sequence,
                Scale = request.Scale,
                Png = Png((int)Math.Ceiling(200 * request.Scale), (int)Math.Ceiling(120 * request.Scale)),
                Elements = [.. Boxes(request.Xaml)],
            });
        }

        public void Dispose() => Ended?.Invoke(this, "disposed");

        private IEnumerable<PreviewBox> Boxes(string text)
        {
            FormDocumentModel model = FormDocumentModel.Parse(text);
            int i = 0;
            foreach (FormNode node in model.Nodes)
            {
                bool isRoot = ReferenceEquals(node, model.Root);
                if (node.Id is { } id && Placed.TryGetValue(id, out PreviewBox? placed))
                {
                    yield return placed with { Line = node.Span.Line, Column = node.Span.Column + 1 };
                    continue;
                }
                yield return isRoot
                    ? new PreviewBox(node.Span.Line, node.Span.Column + 1, 0, 0, 200, 120)
                    : new PreviewBox(node.Span.Line, node.Span.Column + 1, 10, 10 + (40 * i++), 180, 30);
            }
        }

        private static byte[] Png(int width, int height)
        {
            using SKBitmap bitmap = new(width, height);
            bitmap.Erase(SKColors.White);
            using SKData png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
            return png.ToArray();
        }
    }
}
