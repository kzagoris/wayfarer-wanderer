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
using WayfarerWanderer.App;
using WayfarerWanderer.App.Fxml;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>The visual designer (Step 4 of the JavaFX designer): Design shows the palette and component tree, the real
/// previewer's canvas and the Inspector, and every change they make is one undo step of the editor's own text. The
/// previewer is <see cref="FxmlPreviewPaneTests.StubTransport"/>, whose frame has the VBox's box over the whole frame
/// (200 × 120), the Button's at (10, 10, 80 × 30) and the Label's at (10, 50, 120 × 20).</summary>
public sealed class FxmlDesignerTests : IDisposable
{
    private const string View = """
        <?xml version="1.0" encoding="UTF-8"?>
        <?import javafx.scene.control.Button?>
        <?import javafx.scene.control.Label?>
        <?import javafx.scene.layout.VBox?>
        <!-- CS121: a temperature converter -->
        <VBox xmlns="http://javafx.com/javafx/21" xmlns:fx="http://javafx.com/fxml/1"
              fx:controller="app.MainController" spacing="12">
            <Button fx:id="convertBtn" text="Convert" onAction="#onConvert"/>
            <Label fx:id="resultLabel" text="—"/>
        </VBox>

        """;

    private readonly string root = PathNames.Canonical(Directory.CreateTempSubdirectory("wayfarer-designer-").FullName);
    private readonly string view;
    private readonly FxmlPreviewPaneTests.StubTransport stub = new();
    private string? trusted;

    public FxmlDesignerTests()
    {
        Write("pom.xml", "<project />");
        view = Write(Path.Combine("src", "main", "resources", "app", "main-view.fxml"), View);
        Write(Path.Combine("src", "main", "java", "app", "MainController.java"), "package app;\n\npublic class MainController {\n}\n");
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
    public async Task DraggingACheckBoxOntoTheVBoxInsertsItWithItsImportAndOneUndoPutsTheTextBack()
    {
        EditorWindow window = await OpenDesignAsync();
        try
        {
            FxmlDesignerView designer = window.FxmlDesigner;
            TextDocument text = window.Editor.Document;
            Assert.True(window.FxmlDesignShown);
            Assert.True(designer.Canvas.IsVisible);
            Assert.True(designer.Canvas.Designing);
            Assert.Equal(0, window.Editor.Bounds.Width);
            Assert.Equal(["VBox", "Button", "Label"], designer.Tree.Rows.Select(r => r.Node.Name));
            Assert.Equal("spacing=12", designer.Tree.Rows[0].Hint);
            Assert.Equal("3 nodes", CountShown(designer));

            // Pressed on the palette's CheckBox, dragged below the Label on the canvas (the VBox's third slot).
            Button checkBox = designer.Palette.Buttons["CheckBox"];
            checkBox.BringIntoView();
            Settle(window);
            Point from = Center(checkBox, window);
            Point to = OnCanvas(designer, new Point(100, 100), window);
            window.MouseDown(from, MouseButton.Left, RawInputModifiers.None);
            window.MouseMove(from + new Point(12, 0), RawInputModifiers.LeftMouseButton);
            window.MouseMove(to, RawInputModifiers.LeftMouseButton);
            Assert.True(designer.IsDragging);
            Assert.True(designer.Overlay.IsVisible);
            Assert.Equal("+ Drop <CheckBox> here (VBox child #3)", designer.TargetAt(designer.Canvas.TranslatePoint(designer.Canvas.ViewRectOf(new Rect(100, 100, 0, 0)).TopLeft, (Visual)designer.Overlay.Parent!)!.Value, null, "CheckBox")?.Words);
            window.MouseUp(to, MouseButton.Left, RawInputModifiers.None);
            Settle(window);

            string dropped = View
                .Replace("<?import javafx.scene.layout.VBox?>", "<?import javafx.scene.layout.VBox?>\n<?import javafx.scene.control.CheckBox?>", StringComparison.Ordinal)
                .Replace("text=\"—\"/>\n", "text=\"—\"/>\n    <CheckBox text=\"CheckBox\"/>\n", StringComparison.Ordinal);
            Assert.Equal(dropped, text.Snapshot.ToString());
            Assert.False(designer.Overlay.IsVisible);
            Assert.True(text.IsModified);
            Assert.Equal("CheckBox", designer.Selected?.Name);
            Assert.Equal("CheckBox", designer.Tree.Selected?.Name);
            Assert.Equal("Drop CheckBox", window.StatusText);
            // Drawn again at once, without waiting out typing's pause.
            Assert.Equal(dropped, stub.Requests[^1].Xaml);

            // One undo, from the designer's keys, takes back the element and its import together.
            Assert.True(designer.Tree.FocusRows());
            window.KeyPress(Key.Z, RawInputModifiers.Control, PhysicalKey.Z, "z");
            Settle(window);
            Assert.Equal(View, text.Snapshot.ToString());
            Assert.False(text.CanUndo);
            Assert.Equal(["VBox", "Button", "Label"], designer.Tree.Rows.Select(r => r.Node.Name));
            window.KeyPress(Key.Z, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.Z, "Z");
            Settle(window);
            Assert.Equal(dropped, text.Snapshot.ToString());

            // Code shows the same text, its edit unsaved, the caret where the designer left it.
            window.ChooseFxmlMode(FxmlViewMode.Code);
            Settle(window);
            Assert.False(window.FxmlDesignShown);
            Assert.True(window.Editor.Bounds.Width > 0);
            Assert.Same(text, window.Editor.Document);
            Assert.Equal(dropped, text.Snapshot.ToString());
            if (EditorApplication.State is { } state)
            {
                Assert.Equal("Code", state.FxmlViews.Value.ModeOf(root));
            }
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task EditingTheInspectorUpdatesTheTextAsOneUndoStepEach()
    {
        EditorWindow window = await OpenDesignAsync();
        try
        {
            FxmlDesignerView designer = window.FxmlDesigner;
            TextDocument text = window.Editor.Document;
            designer.Tree.List.SelectedItem = designer.Tree.Rows.First(r => r.Node.Name == "Button");
            Settle(window);
            Assert.Equal("Button", designer.Selected?.Name);
            Assert.Equal("Button #convertBtn", designer.Canvas.Outlined?.Label);
            FxmlInspector inspector = designer.Inspector;
            Assert.Equal("Button", inspector.Node?.Name);
            Assert.Contains("defaultButton", inspector.FieldNames);
            TextBox field = Assert.IsType<TextBox>(inspector.Field("text"));
            Assert.Equal("Convert", field.Text);

            field.Focus();
            field.Text = "Μετατροπή";
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Settle(window);
            string renamed = View.Replace("text=\"Convert\"", "text=\"Μετατροπή\"", StringComparison.Ordinal);
            Assert.Equal(renamed, text.Snapshot.ToString());
            Assert.Equal("Button", designer.Selected?.Name);
            Assert.Same(field, inspector.Field("text"));
            Assert.Equal(renamed, stub.Requests[^1].Xaml);

            // An on/off property not written says what JavaFX gives it.
            FormDropDown disable = Assert.IsType<FormDropDown>(inspector.Field("disable"));
            Assert.Equal(string.Empty, disable.SelectedItem);
            Assert.Equal("false (default)", Assert.IsType<TextBlock>(disable.ItemTemplate!.Build(string.Empty)).Text);
            Assert.Equal("true", Assert.IsType<TextBlock>(disable.ItemTemplate!.Build("true")).Text);

            // A choice is taken at once; the Events tab names the controller and adds the handler's #.
            Assert.IsType<FormDropDown>(inspector.Field("defaultButton")).SelectedItem = "true";
            Settle(window);
            Assert.Contains("onAction=\"#onConvert\" defaultButton=\"true\"/>", text.Snapshot.ToString(), StringComparison.Ordinal);
            inspector.Tabs.Choice = FxmlInspectorTab.Events;
            designer.Inspector.Show(designer.Model, designer.Selected, "MainController");
            TextBox onAction = Assert.IsType<TextBox>(inspector.Field("onAction"));
            Assert.Equal("#onConvert", onAction.Text);
            onAction.Text = "onGo";
            inspector.Commit("onAction");
            Settle(window);
            Assert.Contains("onAction=\"#onGo\"", text.Snapshot.ToString(), StringComparison.Ordinal);

            // Emptied, a property goes; each change was its own step.
            onAction.Text = string.Empty;
            inspector.Commit("onAction");
            Settle(window);
            Assert.DoesNotContain("onAction", text.Snapshot.ToString(), StringComparison.Ordinal);
            text.Undo();
            text.Undo();
            text.Undo();
            Assert.Equal(renamed, text.Snapshot.ToString());
            text.Undo();
            Assert.Equal(View, text.Snapshot.ToString());
            Assert.False(text.CanUndo);

            // Padding, on the VBox's Layout tab, is written as its Insets element.
            designer.Choose(designer.Model!.Root!);
            inspector.Tabs.Choice = FxmlInspectorTab.Layout;
            designer.Inspector.Show(designer.Model, designer.Selected, null);
            TextBox padding = Assert.IsType<TextBox>(inspector.Field(FxmlTextEdits.Padding));
            padding.Text = "16 18";
            inspector.Commit(FxmlTextEdits.Padding);
            Settle(window);
            Assert.Contains("<padding><Insets top=\"16\" right=\"18\" bottom=\"16\" left=\"18\"/></padding>", text.Snapshot.ToString(), StringComparison.Ordinal);
            Assert.Contains("<?import javafx.geometry.Insets?>", text.Snapshot.ToString(), StringComparison.Ordinal);
            Assert.Equal(["VBox", "Button", "Label"], designer.Tree.Rows.Select(r => r.Node.Name));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task TheTreeDeletesAndMovesTheChosenNodeInOneUndoStepEach()
    {
        EditorWindow window = await OpenDesignAsync();
        try
        {
            FxmlDesignerView designer = window.FxmlDesigner;
            TextDocument text = window.Editor.Document;
            designer.Tree.List.SelectedItem = designer.Tree.Rows.First(r => r.Node.Name == "Label");
            Assert.True(designer.Tree.FocusRows());
            Assert.Equal("Label", designer.Tree.Selected?.Name);
            window.KeyPress(Key.Delete, RawInputModifiers.None, PhysicalKey.Delete, null);
            Settle(window);
            Assert.Equal(View.Replace("    <Label fx:id=\"resultLabel\" text=\"—\"/>\n", string.Empty, StringComparison.Ordinal), text.Snapshot.ToString());
            Assert.Equal("VBox", designer.Selected?.Name);
            text.Undo();
            Settle(window);
            Assert.Equal(View, text.Snapshot.ToString());

            // Alt+Down moves the Button past the Label.
            designer.Tree.List.SelectedItem = designer.Tree.Rows.First(r => r.Node.Name == "Button");
            Assert.True(designer.Tree.FocusRows());
            window.KeyPress(Key.Down, RawInputModifiers.Alt, PhysicalKey.ArrowDown, null);
            Settle(window);
            Assert.Equal(["VBox", "Label", "Button"], designer.Tree.Rows.Select(r => r.Node.Name));
            Assert.Equal("Button", designer.Selected?.Name);
            text.Undo();
            Settle(window);
            Assert.Equal(View, text.Snapshot.ToString());

            // A row dragged above another moves its element there.
            Control labelRow = Row(designer, "Label");
            Control buttonRow = Row(designer, "Button");
            Point from = Center(labelRow, window);
            Point to = buttonRow.TranslatePoint(new Point(buttonRow.Bounds.Width / 2, 2), window)!.Value;
            window.MouseDown(from, MouseButton.Left, RawInputModifiers.None);
            window.MouseMove(from - new Point(0, 8), RawInputModifiers.LeftMouseButton);
            window.MouseMove(to, RawInputModifiers.LeftMouseButton);
            Assert.True(designer.IsDragging);
            window.MouseUp(to, MouseButton.Left, RawInputModifiers.None);
            Settle(window);
            Assert.Equal(["VBox", "Label", "Button"], designer.Tree.Rows.Select(r => r.Node.Name));
            text.Undo();
            Assert.Equal(View, text.Snapshot.ToString());

            // A palette entry clicked, not dragged, goes in after the element chosen.
            designer.Choose(designer.Model!.Nodes.First(n => n.Name == "Button"));
            designer.Palette.Buttons["TextField"].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Settle(window);
            Assert.Equal(["VBox", "Button", "TextField", "Label"], designer.Tree.Rows.Select(r => r.Node.Name));
            Assert.Contains("<?import javafx.scene.control.TextField?>", text.Snapshot.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task DesignIsKeptForTheFolderAndARestrictedFolderStillStartsNoPreviewer()
    {
        EditorWindow window = await OpenAsync(trust: false);
        try
        {
            window.ChooseFxmlMode(FxmlViewMode.Design);
            Settle(window);
            Assert.True(window.FxmlDesignShown);
            Assert.Equal(EditorWindow.FxmlPreviewRestricted, window.FxmlDesigner.Canvas.EmptyShown);
            Assert.Equal(0, window.FxmlPreviews.Started);
            // The tree and Inspector read the text, which needs no previewer.
            Assert.Equal(["VBox", "Button", "Label"], window.FxmlDesigner.Tree.Rows.Select(r => r.Node.Name));
            Assert.True(window.FxmlDesigner.InsertAfterChosen(FxmlCatalog.Entry("Separator")!));
            Assert.Contains("<Separator/>", window.Editor.Document.Snapshot.ToString(), StringComparison.Ordinal);
            if (EditorApplication.State is { } state)
            {
                Assert.Equal("Design", state.FxmlViews.Value.ModeOf(root));
            }
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task TextTypedInTheInspectorGoesToItsOwnElementWhenAnotherIsClickedOnTheCanvas()
    {
        EditorWindow window = await OpenDesignAsync();
        try
        {
            FxmlDesignerView designer = window.FxmlDesigner;
            TextDocument text = window.Editor.Document;
            designer.Choose(designer.Model!.Nodes.First(n => n.Name == "Button"));
            Settle(window);
            TextBox field = Assert.IsType<TextBox>(designer.Inspector.Field("text"));
            field.Focus();
            field.Text = "Go";

            // No Enter: the Label clicked on the canvas (its box at 10, 50, 120 × 20) takes the choice.
            Point label = OnCanvas(designer, new Point(70, 60), window);
            window.MouseDown(label, MouseButton.Left, RawInputModifiers.None);
            window.MouseUp(label, MouseButton.Left, RawInputModifiers.None);
            Settle(window);
            Assert.Equal(View.Replace("text=\"Convert\"", "text=\"Go\"", StringComparison.Ordinal), text.Snapshot.ToString());
            Assert.Equal("Label", designer.Selected?.Name);
            Assert.Equal("—", Assert.IsType<TextBox>(designer.Inspector.Field("text")).Text);
            text.Undo();
            Assert.Equal(View, text.Snapshot.ToString());
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task AFieldLeftAsItWasChangesNothingAndFreeTextKeepsItsSpaces()
    {
        EditorWindow window = await OpenDesignAsync();
        try
        {
            FxmlDesignerView designer = window.FxmlDesigner;
            TextDocument text = window.Editor.Document;
            window.Editor.ApplyEdits([Replace(text, "text=\"Convert\"", "text=\"  Convert  \"")], null);
            Settle(window);
            string spaced = text.Snapshot.ToString();
            designer.Choose(designer.Model!.Nodes.First(n => n.Name == "Button"));
            Settle(window);
            TextBox field = Assert.IsType<TextBox>(designer.Inspector.Field("text"));
            Assert.Equal("  Convert  ", field.Text);
            field.Focus();
            Assert.True(designer.Tree.FocusRows());
            Settle(window);
            Assert.Equal(spaced, text.Snapshot.ToString());

            field.Focus();
            field.Text = " Go ";
            designer.Inspector.Commit("text");
            Settle(window);
            Assert.Contains("text=\" Go \"", text.Snapshot.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ChoosingTheTabAgainInDesignGivesTheKeysToTheTreeNotTheHiddenEditor()
    {
        EditorWindow window = await OpenDesignAsync();
        try
        {
            TextDocument text = window.Editor.Document;
            string controller = Path.Combine(root, "src", "main", "java", "app", "MainController.java");
            window.OpenSource(controller);
            window.Editor.Focus();
            Settle(window);
            Assert.False(window.FxmlDesignShown);

            // As the tab strip does: the file shown, then the editor focused.
            window.OpenSource(view);
            window.Editor.Focus();
            Settle(window);
            Assert.True(window.FxmlDesignShown);
            Assert.False(window.Editor.IsKeyboardFocusWithin);
            Assert.True(window.FxmlDesigner.Tree.List.IsKeyboardFocusWithin);
            window.KeyTextInput("x");
            Settle(window);
            Assert.Equal(View, text.Snapshot.ToString());
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task TheDesignerFollowsTheKeymapForUndoAndRedo()
    {
        EditorWindow window = await OpenDesignAsync();
        try
        {
            FxmlDesignerView designer = window.FxmlDesigner;
            TextDocument text = window.Editor.Document;
            window.Editor.Keymap = new Passenger.Editor.Keymap("test")
                .Bind(Passenger.Editor.EditorActions.Undo, "alt U")
                .Bind(Passenger.Editor.EditorActions.Redo, "alt R");
            Assert.True(designer.InsertAfterChosen(FxmlCatalog.Entry("Separator")!));
            Settle(window);
            string inserted = text.Snapshot.ToString();
            Assert.True(designer.Tree.FocusRows());
            window.KeyPress(Key.Z, RawInputModifiers.Control, PhysicalKey.Z, "z");
            Settle(window);
            Assert.Equal(inserted, text.Snapshot.ToString());
            window.KeyPress(Key.U, RawInputModifiers.Alt, PhysicalKey.U, "u");
            Settle(window);
            Assert.Equal(View, text.Snapshot.ToString());
            window.KeyPress(Key.R, RawInputModifiers.Alt, PhysicalKey.R, "r");
            Settle(window);
            Assert.Equal(inserted, text.Snapshot.ToString());
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ReferencedPropertiesGuideDropsAndShowReadOnlyPadding()
    {
        EditorWindow window = await OpenDesignAsync();
        try
        {
            FxmlDesignerView designer = window.FxmlDesigner;
            TextDocument text = window.Editor.Document;
            const string view = """
                <BorderPane xmlns:fx="http://javafx.com/fxml/1" center="$header" padding="$insets">
                    <fx:define><Label fx:id="header"/><Insets fx:id="insets" topRightBottomLeft="8"/></fx:define>
                    <top><VBox/></top>
                </BorderPane>
                """;
            window.Editor.ApplyEdits([new TextEdit(0, text.Snapshot.Length, view)], null);
            Settle(window);
            designer.Choose(designer.Model!.Root!);
            designer.Inspector.Tabs.Choice = FxmlInspectorTab.Layout;
            designer.Inspector.Show(designer.Model, designer.Selected, null);
            TextBox padding = Assert.IsType<TextBox>(designer.Inspector.Field(FxmlTextEdits.Padding));
            Assert.True(padding.IsReadOnly);
            Assert.Equal("set by $insets", padding.Text);
            Assert.Null(FxmlTextEdits.SetPadding(designer.Model, designer.Model.Root!, "12", new FxmlEditStyle("\n", "    ")));

            Point at = Center(Row(designer, "BorderPane"), (Visual)designer.Overlay.Parent!);
            Assert.Equal("+ Drop <Button> here (bottom)", designer.TargetAt(at, null, "Button")?.Words);
            Assert.True(designer.Drop(FxmlCatalog.Entry("Button")!, at));
            Settle(window);
            FxmlNode button = designer.Model!.Nodes.Single(n => n.Name == "Button");
            Assert.Equal("bottom", designer.Model.Elements[button.Element.Parent].Name);

            designer.Choose(designer.Model.Nodes.Single(n => n.Name == "VBox"));
            padding = Assert.IsType<TextBox>(designer.Inspector.Field(FxmlTextEdits.Padding));
            Assert.False(padding.IsReadOnly);
            Assert.Equal(string.Empty, padding.Text);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ADesignWithRegionsAndHiddenChildrenMovesAndGuidesWhereThingsLand()
    {
        EditorWindow window = await OpenDesignAsync();
        try
        {
            FxmlDesignerView designer = window.FxmlDesigner;
            TextDocument text = window.Editor.Document;

            // Alt+Down among a BorderPane's regions is no step: it would move the child into another region.
            const string regions = "<BorderPane xmlns:fx=\"http://javafx.com/fxml/1\">\n    <top>\n        <Label text=\"a\"/>\n    </top>\n    <bottom>\n        <Button text=\"b\"/>\n    </bottom>\n</BorderPane>\n";
            window.Editor.ApplyEdits([new TextEdit(0, text.Snapshot.Length, regions)], null);
            Settle(window);
            Assert.False(designer.Move(designer.Model!.Nodes.First(n => n.Name == "Label"), 1));
            Assert.Equal(regions, text.Snapshot.ToString());

            // A child the frame has no box for (first, before the Button): the guide between the Button and the Label is
            // drawn between them, not after the Label.
            string hidden = View.Replace("    <Button fx:id", "    <Separator visible=\"false\"/>\n    <Button fx:id", StringComparison.Ordinal);
            window.Editor.ApplyEdits([new TextEdit(0, text.Snapshot.Length, hidden)], null);
            Settle(window);
            Visual surface = (Visual)designer.Overlay.Parent!;
            Point between = designer.Canvas.TranslatePoint(designer.Canvas.ViewRectOf(new Rect(100, 45, 0, 0)).TopLeft, surface)!.Value;
            FxmlDropTarget target = designer.TargetAt(between, null, "CheckBox")!;
            Assert.Equal(2, target.Index);
            Assert.Equal(between.Y, target.Zone.Center.Y, 1);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task APaletteDragEscapeCancelledInsertsNothingOnRelease()
    {
        EditorWindow window = await OpenDesignAsync();
        try
        {
            FxmlDesignerView designer = window.FxmlDesigner;
            TextDocument text = window.Editor.Document;
            Button checkBox = designer.Palette.Buttons["CheckBox"];
            checkBox.BringIntoView();
            Settle(window);
            Point from = Center(checkBox, window);
            window.MouseDown(from, MouseButton.Left, RawInputModifiers.None);
            window.MouseMove(from + new Point(12, 0), RawInputModifiers.LeftMouseButton);
            Assert.True(designer.IsDragging);
            window.KeyPress(Key.Escape, RawInputModifiers.LeftMouseButton, PhysicalKey.Escape, null);
            Assert.False(designer.IsDragging);
            window.MouseMove(from, RawInputModifiers.LeftMouseButton);
            window.MouseUp(from, MouseButton.Left, RawInputModifiers.None);
            Settle(window);
            Assert.Equal(View, text.Snapshot.ToString());

            // The next plain click inserts as before.
            window.MouseDown(from, MouseButton.Left, RawInputModifiers.None);
            window.MouseUp(from, MouseButton.Left, RawInputModifiers.None);
            Settle(window);
            Assert.Contains("<CheckBox text=\"CheckBox\"/>", text.Snapshot.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task SelectAllIsOffInDesignUnlessATextBoxHasTheKeys()
    {
        EditorWindow window = await OpenDesignAsync();
        try
        {
            FxmlDesignerView designer = window.FxmlDesigner;
            Assert.True(designer.Tree.FocusRows());
            Assert.NotNull(window.Actions.Registry.WhyNot(Passenger.Editor.EditorActions.SelectAll, window.Actions.Registry.Context()));
            Assert.Null(window.Actions.Registry.WhyNot(Passenger.Editor.EditorActions.Undo, window.Actions.Registry.Context()));
            designer.Choose(designer.Model!.Nodes.First(n => n.Name == "Button"));
            Settle(window);
            Assert.IsType<TextBox>(designer.Inspector.Field("text")).Focus();
            Assert.Null(window.Actions.Registry.WhyNot(Passenger.Editor.EditorActions.SelectAll, window.Actions.Registry.Context()));
        }
        finally
        {
            window.Close();
        }
    }

    private static TextEdit Replace(TextDocument text, string what, string with)
    {
        int at = text.Snapshot.ToString().IndexOf(what, StringComparison.Ordinal);
        Assert.True(at >= 0);
        return new TextEdit(at, what.Length, with);
    }

    [AvaloniaFact]
    public void ThePaletteListsOneEntryARowAndFoldsAGroupAway()
    {
        FxmlPalette palette = new();
        Window window = new() { Content = palette, Width = 180, Height = 700 };
        window.Show();
        try
        {
            window.UpdateLayout();
            // One column at the side's narrowest: every entry at one left edge, its name whole.
            Button first = palette.Buttons["VBox"];
            foreach (Button button in palette.Buttons.Values)
            {
                Assert.Equal(first.Bounds.X, button.Bounds.X);
                TextBlock name = button.GetLogicalDescendants().OfType<TextBlock>().Single();
                Assert.True(name.DesiredSize.Width <= name.Bounds.Width + 0.5, $"{name.Text} is cut short");
            }

            palette.Headings[FxmlCatalog.Containers].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.UpdateLayout();
            Assert.False(palette.Buttons["VBox"].IsEffectivelyVisible);
            Assert.True(palette.Buttons["Label"].IsEffectivelyVisible);
            palette.Headings[FxmlCatalog.Containers].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.UpdateLayout();
            Assert.True(palette.Buttons["VBox"].IsEffectivelyVisible);

            // The filter keeps the names holding what is typed, in order, a folded group open while it does; Enter adds
            // the first, Escape empties it and the fold comes back.
            palette.Headings[FxmlCatalog.Containers].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            FxmlPaletteEntry? chosen = null;
            palette.Chosen += (_, entry) => chosen = entry;
            palette.Filter.Text = "pane";
            window.UpdateLayout();
            Assert.Equal(["GridPane", "BorderPane", "StackPane", "AnchorPane"], palette.Shown.Select(e => e.Name));
            Assert.True(palette.Buttons["GridPane"].IsEffectivelyVisible);
            Assert.False(palette.Headings[FxmlCatalog.Controls].IsVisible);
            palette.Filter.Text = "PASS";
            Assert.True(palette.Filter.Focus());
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Assert.Equal("PasswordField", chosen?.Name);
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            window.UpdateLayout();
            Assert.Equal(string.Empty, palette.Filter.Text);
            Assert.False(palette.Buttons["VBox"].IsEffectivelyVisible);
            Assert.True(palette.Buttons["Label"].IsEffectivelyVisible);
            palette.Filter.Text = "zzz";
            Assert.Empty(palette.Shown);
        }
        finally
        {
            window.Close();
        }
    }

    private async Task<EditorWindow> OpenDesignAsync()
    {
        EditorWindow window = await OpenAsync(trust: true);
        window.ChooseFxmlMode(FxmlViewMode.Design);
        Settle(window);
        Assert.Equal(1, window.FxmlPreviewModel.Frames);
        return window;
    }

    private async Task<EditorWindow> OpenAsync(bool trust)
    {
        // Trusted before it opens, the folder's import (a real one, of a pom.xml that does not evaluate) ends inside
        // OpenWorkspaceAsync, its banner up before any point is measured. An import left running puts the banner in
        // whenever it ends, and the palette and the canvas move down under a point already measured.
        if (trust)
        {
            trusted = WorkspaceTrust.FolderToTrust(root) ?? root;
            WorkspaceTrust.Trust(root);
        }
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Width = 1400;
        window.Height = 800;
        window.FxmlPreviews.Connect = _ => (stub, null);
        window.Show();
        await window.OpenWorkspaceAsync(root, TestContext.Current.CancellationToken);
        Dispatcher.UIThread.RunJobs();
        Assert.False(window.Session!.IsImporting);
        window.ChooseFxmlMode(FxmlViewMode.Code);
        window.OpenSource(view);
        Settle(window);
        return window;
    }

    private static string CountShown(FxmlDesignerView designer) =>
        designer.Tree.GetLogicalDescendants().OfType<TextBlock>().First(t => t.Text?.EndsWith("nodes", StringComparison.Ordinal) == true).Text!;

    private static Control Row(FxmlDesignerView designer, string name) =>
        designer.Tree.List.ContainerFromItem(designer.Tree.Rows.First(r => r.Node.Name == name))!;

    private static Point Center(Control control, Visual window) =>
        control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;

    /// <summary>A point of the design as the window has it.</summary>
    private static Point OnCanvas(FxmlDesignerView designer, Point design, Visual window) =>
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
}
