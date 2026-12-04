using Passenger.Text;
using WayfarerWanderer.App.Fxml;

namespace WayfarerWanderer.Tests;

/// <summary>The designer's edits to an FXML text (Step 4 of the JavaFX designer), as pure functions of the text: each
/// changes the fewest characters it can, keeps the file's own layout, comments and imports, and adds an import only where
/// none covers the class.</summary>
public sealed class FxmlTextEditsTests
{
    private const string View = """
        <?xml version="1.0" encoding="UTF-8"?>
        <?import javafx.scene.control.Button?>
        <?import javafx.scene.control.Label?>
        <?import javafx.scene.layout.VBox?>
        <!-- CS121 Lecture 12: Temperature Converter -->
        <VBox xmlns="http://javafx.com/javafx/21" xmlns:fx="http://javafx.com/fxml/1"
              spacing="12">
            <Label text="Μετατροπέας Θερμοκρασίας"/>
            <Button fx:id="convertBtn" text="Convert" onAction="#onConvert"/>
            <Label fx:id="resultLabel" text="—"/>
        </VBox>

        """;

    private static readonly FxmlEditStyle Style = FxmlEditStyle.Default;

    [Fact]
    public void AnAttributeIsUpdatedInsideItsQuotesAddedAfterTheLastAndRemovedWithItsSpace()
    {
        FxmlDocumentModel model = FxmlDocumentModel.Parse(View);
        FxmlNode button = Node(model, "Button");

        string updated = Apply(View, FxmlTextEdits.SetAttribute(model, button, "text", "Μετατροπή & go"));
        Assert.Contains("<Button fx:id=\"convertBtn\" text=\"Μετατροπή &amp; go\" onAction=\"#onConvert\"/>", updated, StringComparison.Ordinal);
        Assert.Equal("Μετατροπή & go", Node(FxmlDocumentModel.Parse(updated), "Button").Attribute("text"));

        string added = Apply(View, FxmlTextEdits.SetAttribute(model, button, "defaultButton", "true"));
        Assert.Contains("onAction=\"#onConvert\" defaultButton=\"true\"/>", added, StringComparison.Ordinal);

        string removed = Apply(View, FxmlTextEdits.RemoveAttribute(model, button, "onAction"));
        Assert.Contains("<Button fx:id=\"convertBtn\" text=\"Convert\"/>", removed, StringComparison.Ordinal);

        // An attribute on a line of its own goes with its line break; the tag goes on from the line before.
        string spacing = Apply(View, FxmlTextEdits.RemoveAttribute(model, model.Root!, "spacing"));
        Assert.Contains("xmlns:fx=\"http://javafx.com/fxml/1\">\n    <Label", spacing, StringComparison.Ordinal);

        Assert.Null(FxmlTextEdits.SetAttribute(model, button, "text", "Convert"));
        Assert.Null(FxmlTextEdits.RemoveAttribute(model, button, "promptText"));
        // Single quotes stay single quotes.
        FxmlDocumentModel quoted = FxmlDocumentModel.Parse("<VBox><Label text='a'/></VBox>");
        Assert.Equal("<VBox><Label text='it&apos;s'/></VBox>", Apply(quoted.Text, FxmlTextEdits.SetAttribute(quoted, Node(quoted, "Label"), "text", "it's")));
    }

    [Fact]
    public void AChildIsInsertedOnItsOwnLineWithItsImportAndOneUndoPutsTheTextBack()
    {
        FxmlDocumentModel model = FxmlDocumentModel.Parse(View);
        FxmlEdit edit = FxmlTextEdits.InsertChild(model, model.Root!, 2, FxmlCatalog.Entry("CheckBox")!, Style)!;
        string done = Apply(View, edit);
        Assert.Equal(View
            .Replace("<?import javafx.scene.layout.VBox?>", "<?import javafx.scene.layout.VBox?>\n<?import javafx.scene.control.CheckBox?>", StringComparison.Ordinal)
            .Replace("    <Label fx:id=\"resultLabel\"", "    <CheckBox text=\"CheckBox\"/>\n    <Label fx:id=\"resultLabel\"", StringComparison.Ordinal), done);
        Assert.Equal("CheckBox", done[edit.Select..(edit.Select + 8)]);
        Assert.Equal("Drop CheckBox", edit.Words);

        TextDocument document = new(View);
        document.Edit(edit.Edits, SelectionSet.Single(0), SelectionSet.Single(edit.Select));
        Assert.Equal(done, document.Snapshot.ToString());
        document.Undo();
        Assert.Equal(View, document.Snapshot.ToString());
        Assert.False(document.CanUndo);

        // Appending goes after the last child; an import a wildcard covers is not added.
        FxmlDocumentModel wild = FxmlDocumentModel.Parse(View.Replace("<?import javafx.scene.control.Button?>", "<?import javafx.scene.control.*?>", StringComparison.Ordinal));
        string appended = Apply(wild.Text, FxmlTextEdits.InsertChild(wild, wild.Root!, 99, FxmlCatalog.Entry("CheckBox")!, Style));
        Assert.DoesNotContain("import javafx.scene.control.CheckBox", appended, StringComparison.Ordinal);
        Assert.Contains("<Label fx:id=\"resultLabel\" text=\"—\"/>\n    <CheckBox text=\"CheckBox\"/>\n</VBox>", appended, StringComparison.Ordinal);
    }

    [Fact]
    public void ASelfClosingContainerOpensToHoldItsFirstChild()
    {
        const string text = "<?import javafx.scene.layout.*?>\n<VBox>\n    <HBox spacing=\"8\" />\n</VBox>\n";
        FxmlDocumentModel model = FxmlDocumentModel.Parse(text);
        FxmlEdit edit = FxmlTextEdits.InsertChild(model, Node(model, "HBox"), 0, FxmlCatalog.Entry("Button")!, Style)!;
        Assert.Equal("<?import javafx.scene.layout.*?>\n<?import javafx.scene.control.Button?>\n<VBox>\n    <HBox spacing=\"8\">\n        <Button text=\"Button\"/>\n    </HBox>\n</VBox>\n", Apply(text, edit));

        // An empty container written open takes it before its end tag; a file without imports gets one after its declaration.
        const string open = "<?xml version=\"1.0\"?>\n<VBox></VBox>";
        FxmlDocumentModel opened = FxmlDocumentModel.Parse(open);
        Assert.Equal("<?xml version=\"1.0\"?>\n<?import javafx.scene.control.Label?>\n<VBox>\n    <Label text=\"Label\"/>\n</VBox>",
            Apply(open, FxmlTextEdits.InsertChild(opened, opened.Root!, 0, FxmlCatalog.Entry("Label")!, Style)));

        // Children written inside <children> go there, at the file's own indentation (tabs, CRLF).
        const string wrapped = "<?import javafx.scene.control.*?>\r\n<VBox>\r\n\t<children>\r\n\t\t<Label/>\r\n\t</children>\r\n</VBox>\r\n";
        FxmlDocumentModel inside = FxmlDocumentModel.Parse(wrapped);
        Assert.Equal("<?import javafx.scene.control.*?>\r\n<VBox>\r\n\t<children>\r\n\t\t<Label/>\r\n\t\t<Button text=\"Button\"/>\r\n\t</children>\r\n</VBox>\r\n",
            Apply(wrapped, FxmlTextEdits.InsertChild(inside, inside.Root!, 1, FxmlCatalog.Entry("Button")!, new FxmlEditStyle("\r\n", "\t"))));
    }

    [Fact]
    public void ABorderPaneTakesADropInItsFirstEmptyRegion()
    {
        const string text = "<?import javafx.scene.control.*?>\n<?import javafx.scene.layout.*?>\n<BorderPane>\n    <center>\n        <Label/>\n    </center>\n</BorderPane>\n";
        FxmlDocumentModel model = FxmlDocumentModel.Parse(text);
        string done = Apply(text, FxmlTextEdits.InsertChild(model, model.Root!, 0, FxmlCatalog.Entry("Button")!, Style));
        Assert.Equal("<?import javafx.scene.control.*?>\n<?import javafx.scene.layout.*?>\n<BorderPane>\n    <center>\n        <Label/>\n    </center>\n    <top>\n        <Button text=\"Button\"/>\n    </top>\n</BorderPane>\n", done);
        Assert.Equal(["Label", "Button"], FxmlDocumentModel.Parse(done).Root!.Children.Select(c => c.Name));

        // Deleting a region's only child takes the region with it.
        FxmlDocumentModel after = FxmlDocumentModel.Parse(done);
        Assert.Equal(text, Apply(done, FxmlTextEdits.DeleteNode(after, Node(after, "Button"))));
        // A Label holds nothing.
        Assert.Null(FxmlTextEdits.InsertChild(model, Node(model, "Label"), 0, FxmlCatalog.Entry("Button")!, Style));
    }

    [Fact]
    public void ABorderPaneWithAllRegionAttributesRefusesADrop()
    {
        const string text = """<BorderPane center="$c" top="$t" bottom="$b" left="$l" right="$r"><center/></BorderPane>""";
        FxmlDocumentModel model = FxmlDocumentModel.Parse(text);
        Assert.Null(FxmlTextEdits.InsertChild(model, model.Root!, 0, FxmlCatalog.Entry("Button")!, Style));
    }

    [Fact]
    public void ANodeIsDeletedWithItsLinesAndTheRootIsNot()
    {
        FxmlDocumentModel model = FxmlDocumentModel.Parse(View);
        string done = Apply(View, FxmlTextEdits.DeleteNode(model, Node(model, "Button")));
        Assert.Equal(View.Replace("    <Button fx:id=\"convertBtn\" text=\"Convert\" onAction=\"#onConvert\"/>\n", string.Empty, StringComparison.Ordinal), done);
        Assert.Null(FxmlTextEdits.DeleteNode(model, model.Root!));

        // Two on one line: only the element goes.
        FxmlDocumentModel inline = FxmlDocumentModel.Parse("<HBox><Label/><Button/></HBox>");
        Assert.Equal("<HBox><Label/></HBox>", Apply(inline.Text, FxmlTextEdits.DeleteNode(inline, Node(inline, "Button"))));
    }

    [Fact]
    public void ANodeMovesWithItsLinesIndentedForItsNewPlace()
    {
        const string text = """
            <VBox>
                <HBox spacing="8">
                    <TextField fx:id="inputField"/>
                </HBox>
                <Button fx:id="convertBtn"
                        text="Convert"/>
                <Label fx:id="resultLabel"/>
            </VBox>
            """;
        FxmlDocumentModel model = FxmlDocumentModel.Parse(text);
        FxmlNode button = Node(model, "Button");

        FxmlEdit into = FxmlTextEdits.MoveNode(model, button, Node(model, "HBox"), 1, Style)!;
        string moved = Apply(text, into);
        Assert.Equal("""
            <VBox>
                <HBox spacing="8">
                    <TextField fx:id="inputField"/>
                    <Button fx:id="convertBtn"
                            text="Convert"/>
                </HBox>
                <Label fx:id="resultLabel"/>
            </VBox>
            """, moved);
        Assert.Equal("Button", moved[into.Select..(into.Select + 6)]);

        // Down past the Label, among its own siblings.
        string down = Apply(text, FxmlTextEdits.MoveNode(model, button, model.Root!, 3, Style));
        Assert.EndsWith("    <Label fx:id=\"resultLabel\"/>\n    <Button fx:id=\"convertBtn\"\n            text=\"Convert\"/>\n</VBox>", down, StringComparison.Ordinal);

        // Up before the HBox.
        FxmlEdit up = FxmlTextEdits.MoveNode(model, Node(model, "Label"), model.Root!, 0, Style)!;
        Assert.StartsWith("<VBox>\n    <Label fx:id=\"resultLabel\"/>\n    <HBox", Apply(text, up), StringComparison.Ordinal);
        Assert.Equal("Label", Apply(text, up)[up.Select..(up.Select + 5)]);

        // Already there, or into itself: nothing to do.
        Assert.Null(FxmlTextEdits.MoveNode(model, button, model.Root!, 1, Style));
        Assert.Null(FxmlTextEdits.MoveNode(model, button, model.Root!, 2, Style));
        Assert.Null(FxmlTextEdits.MoveNode(model, Node(model, "HBox"), Node(model, "HBox"), 0, Style));
    }

    [Fact]
    public void PaddingIsWrittenAsItsInsetsElement()
    {
        FxmlDocumentModel model = FxmlDocumentModel.Parse(View);
        string padded = Apply(View, FxmlTextEdits.SetPadding(model, model.Root!, "16 18 18 18", Style));
        Assert.Contains("<?import javafx.geometry.Insets?>", padded, StringComparison.Ordinal);
        Assert.Contains("spacing=\"12\">\n    <padding><Insets top=\"16\" right=\"18\" bottom=\"18\" left=\"18\"/></padding>\n    <Label text=", padded, StringComparison.Ordinal);
        FxmlDocumentModel after = FxmlDocumentModel.Parse(padded);
        Assert.Equal("16 18 18 18", FxmlTextEdits.PaddingOf(after, after.Root!));
        // The children are still the VBox's three.
        Assert.Equal(3, after.Root!.Children.Count);

        string even = Apply(padded, FxmlTextEdits.SetPadding(after, after.Root!, "12", Style));
        Assert.Contains("<padding><Insets topRightBottomLeft=\"12\"/></padding>", even, StringComparison.Ordinal);
        FxmlDocumentModel evened = FxmlDocumentModel.Parse(even);
        Assert.Equal("12", FxmlTextEdits.PaddingOf(evened, evened.Root!));
        Assert.Null(FxmlTextEdits.SetPadding(evened, evened.Root!, "12", Style));
        Assert.Null(FxmlTextEdits.SetPadding(evened, evened.Root!, "wide", Style));

        string cleared = Apply(even, FxmlTextEdits.SetPadding(evened, evened.Root!, "", Style));
        Assert.DoesNotContain("<padding>", cleared, StringComparison.Ordinal);
        Assert.Equal(View.Replace("<?import javafx.scene.layout.VBox?>", "<?import javafx.scene.layout.VBox?>\n<?import javafx.geometry.Insets?>", StringComparison.Ordinal), cleared);
    }

    [Fact]
    public void TheTreeReadsObjectsThroughPropertyElements()
    {
        const string text = "<BorderPane><padding><Insets/></padding><top><HBox><children><Label/><Button/></children></HBox></top><center><TextArea/></center></BorderPane>";
        FxmlDocumentModel model = FxmlDocumentModel.Parse(text);
        Assert.Equal(["BorderPane", "HBox", "Label", "Button", "TextArea"], model.Nodes.Select(n => n.Name));
        Assert.Equal([0, 1, 2, 2, 1], model.Nodes.Select(n => n.Depth));
        Assert.Equal("top", Node(model, "HBox").Slot?.Name);
        Assert.Equal("children", Node(model, "Button").Slot?.Name);
        Assert.Equal(1, Node(model, "Button").Place);
        Assert.Equal(FxmlHolds.Regions, model.Root!.Holds);
        Assert.Same(Node(model, "Label"), model.NodeHolding(text.IndexOf("<Label", StringComparison.Ordinal) + 2));
    }

    [Fact]
    public void TheFirstFxIdBringsTheFxNamespaceInTheSameEdit()
    {
        const string bare = "<VBox xmlns=\"http://javafx.com/javafx/21\" spacing=\"8\">\n    <Label text=\"a\"/>\n</VBox>\n";
        FxmlDocumentModel model = FxmlDocumentModel.Parse(bare);
        FxmlEdit edit = FxmlTextEdits.SetAttribute(model, Node(model, "Label"), "fx:id", "title")!;
        Assert.Equal("<VBox xmlns=\"http://javafx.com/javafx/21\" spacing=\"8\" xmlns:fx=\"http://javafx.com/fxml/1\">\n    <Label text=\"a\" fx:id=\"title\"/>\n</VBox>\n", Apply(bare, edit));
        Assert.Equal("Label", Apply(bare, edit)[edit.Select..(edit.Select + 5)]);

        // On the root, the namespace goes before the attribute in one insertion; where it is declared, nothing is added.
        Assert.Equal("<VBox xmlns=\"http://javafx.com/javafx/21\" spacing=\"8\" xmlns:fx=\"http://javafx.com/fxml/1\" fx:id=\"root\">\n    <Label text=\"a\"/>\n</VBox>\n",
            Apply(bare, FxmlTextEdits.SetAttribute(model, model.Root!, "fx:id", "root")));
        FxmlDocumentModel declared = FxmlDocumentModel.Parse(View);
        Assert.Single(FxmlTextEdits.SetAttribute(declared, Node(declared, "Label"), "fx:id", "title")!.Edits);
    }

    [Fact]
    public void AnImportInACommentIsNoImport()
    {
        string commented = View.Replace("<!-- CS121 Lecture 12: Temperature Converter -->", "<!-- <?import javafx.scene.control.CheckBox?> -->", StringComparison.Ordinal);
        FxmlDocumentModel model = FxmlDocumentModel.Parse(commented);
        Assert.Equal(["javafx.scene.control.Button", "javafx.scene.control.Label", "javafx.scene.layout.VBox"], model.Imports.Select(i => i.Name));
        Assert.False(model.Imported("javafx.scene.control.CheckBox"));
        string dropped = Apply(commented, FxmlTextEdits.InsertChild(model, model.Root!, 0, FxmlCatalog.Entry("CheckBox")!, Style));
        Assert.Contains("<?import javafx.scene.layout.VBox?>\n<?import javafx.scene.control.CheckBox?>\n<!-- <?import", dropped, StringComparison.Ordinal);

        // A comment after the last real import is no place for a new one either.
        const string trailing = "<?import javafx.scene.layout.VBox?>\n<!-- <?import javafx.scene.control.Label?> -->\n<VBox/>\n";
        FxmlDocumentModel late = FxmlDocumentModel.Parse(trailing);
        Assert.StartsWith("<?import javafx.scene.layout.VBox?>\n<?import javafx.scene.control.CheckBox?>\n<!--",
            Apply(trailing, FxmlTextEdits.InsertChild(late, late.Root!, 0, FxmlCatalog.Entry("CheckBox")!, Style)), StringComparison.Ordinal);
    }

    [Fact]
    public void ACommentInARegionStaysWhenItsOnlyChildMovesOut()
    {
        const string text = "<BorderPane>\n    <top>\n        <!-- the title bar -->\n        <Label text=\"Title\"/>\n    </top>\n    <center>\n        <VBox/>\n    </center>\n</BorderPane>\n";
        FxmlDocumentModel model = FxmlDocumentModel.Parse(text);
        string moved = Apply(text, FxmlTextEdits.MoveNode(model, Node(model, "Label"), Node(model, "VBox"), 0, Style));
        Assert.Contains("<!-- the title bar -->", moved, StringComparison.Ordinal);
        Assert.Contains("<VBox>\n            <Label text=\"Title\"/>\n        </VBox>", moved, StringComparison.Ordinal);
        string deleted = Apply(text, FxmlTextEdits.DeleteNode(model, Node(model, "Label")));
        Assert.Contains("<top>\n        <!-- the title bar -->\n    </top>", deleted, StringComparison.Ordinal);
    }

    [Fact]
    public void AnFxRootHoldsChildrenAsItsDeclaredType()
    {
        const string text = "<fx:root type=\"javafx.scene.layout.VBox\" xmlns:fx=\"http://javafx.com/fxml/1\">\n    <Label text=\"a\"/>\n</fx:root>\n";
        FxmlDocumentModel model = FxmlDocumentModel.Parse(text);
        Assert.Equal("javafx.scene.layout.VBox", model.Root!.ClassName);
        Assert.Equal(FxmlHolds.Children, model.Root.Holds);
        string dropped = Apply(text, FxmlTextEdits.InsertChild(model, model.Root, 1, FxmlCatalog.Entry("Button")!, Style));
        Assert.Contains("<Label text=\"a\"/>\n    <Button text=\"Button\"/>\n</fx:root>", dropped, StringComparison.Ordinal);
        Assert.Contains("spacing", FxmlCatalog.PropertiesOf(model.Root.ClassName, null).Select(p => p.Name));
    }

    [Fact]
    public void AConstraintOfAParentWrittenByItsFullNameImportsItsClass()
    {
        const string text = "<?import javafx.scene.control.Label?>\n<javafx.scene.layout.VBox>\n    <Label text=\"a\"/>\n</javafx.scene.layout.VBox>\n";
        FxmlDocumentModel model = FxmlDocumentModel.Parse(text);
        string grown = Apply(text, FxmlTextEdits.SetAttribute(model, Node(model, "Label"), "VBox.vgrow", "ALWAYS", Style));
        Assert.Equal("<?import javafx.scene.control.Label?>\n<?import javafx.scene.layout.VBox?>\n<javafx.scene.layout.VBox>\n    <Label text=\"a\" VBox.vgrow=\"ALWAYS\"/>\n</javafx.scene.layout.VBox>\n", grown);
        // A parent written by its short name is imported already: nothing more is added.
        FxmlDocumentModel plain = FxmlDocumentModel.Parse(View);
        Assert.Single(FxmlTextEdits.SetAttribute(plain, Node(plain, "Label"), "VBox.vgrow", "ALWAYS", Style)!.Edits);
    }

    [Fact]
    public void OnlyARegionIsOfferedPaddingAndSizes()
    {
        Assert.DoesNotContain("prefWidth", FxmlCatalog.PropertiesOf("Group", null).Select(p => p.Name));
        Assert.DoesNotContain(FxmlTextEdits.Padding, FxmlCatalog.PropertiesOf("javafx.scene.Group", null).Select(p => p.Name));
        Assert.DoesNotContain("prefHeight", FxmlCatalog.PropertiesOf("ImageView", "VBox").Select(p => p.Name));
        Assert.Contains("prefWidth", FxmlCatalog.PropertiesOf("Button", "VBox").Select(p => p.Name));
        Assert.Contains(FxmlTextEdits.Padding, FxmlCatalog.PropertiesOf("VBox", null).Select(p => p.Name));
    }

    [Fact]
    public void AnOnOffPropertyKnowsWhatJavaFxGivesItUnwritten()
    {
        static string? DefaultOf(string type, string name) => FxmlCatalog.PropertiesOf(type, "VBox").Single(p => p.Name == name).Default;
        Assert.Equal("true", DefaultOf("Button", "visible"));
        Assert.Equal("false", DefaultOf("Button", "disable"));
        Assert.Equal("false", DefaultOf("Button", "defaultButton"));
        Assert.Equal("true", DefaultOf("TextField", "editable"));
        Assert.Equal("false", DefaultOf("ComboBox", "editable"));
        Assert.Equal("false", DefaultOf("CheckBox", "selected"));
        Assert.Equal("false", DefaultOf("Label", "wrapText"));
        Assert.Null(DefaultOf("Button", "text"));
    }

    private static FxmlNode Node(FxmlDocumentModel model, string name) => model.Nodes.First(n => n.Name == name);

    private static string Apply(string text, FxmlEdit? edit)
    {
        Assert.NotNull(edit);
        TextSnapshot snapshot = TextSnapshot.From(text);
        return snapshot.Apply([.. edit.Edits]).ToString();
    }
}
