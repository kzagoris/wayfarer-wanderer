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
