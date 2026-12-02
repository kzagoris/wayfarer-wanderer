using Passenger.Editor;
using Passenger.Text;
using WayfarerWanderer.App.Fxml;

namespace WayfarerWanderer.Tests;

/// <summary>The bridge between a .fxml view and its Java controller (Step 5 of the JavaFX designer), as pure edits of
/// the controller's text: an <c>fx:id</c> bound as an <c>@FXML</c> field, an event's handler made as an <c>@FXML</c>
/// method, each with its imports and in the file's own indentation and line ending; the controller read past comments,
/// strings, initializers and nested classes; and what an attribute of the view names in it. FXML completion and marks
/// (<see cref="FxmlAssist"/>) are checked here too.</summary>
public sealed class FxmlControllerBridgeTests
{
    private const string Starter = "package app;\n\npublic class MainController {\n}\n";

    private const string Converter = """
        package app;

        import javafx.fxml.FXML;
        import javafx.scene.control.Label;

        public class TempConverterController {
            @FXML
            private Label resultLabel;

            @FXML
            private void onConvert() {
                resultLabel.setText("{ } // not code");
            }
        }

        """;

    private const string View = """
        <?xml version="1.0" encoding="UTF-8"?>
        <?import javafx.scene.control.Button?>
        <?import javafx.scene.layout.*?>
        <VBox xmlns="http://javafx.com/javafx/21" xmlns:fx="http://javafx.com/fxml/1"
              fx:controller="app.TempConverterController" spacing="12">
            <Button fx:id="convertBtn" text="Convert" onAction="#onConvert"/>
            <Label fx:id="resultLabel" text="—" onMouseClicked="#onMissing"/>
            <FlowPane/>
        </VBox>

        """;

    [Fact]
    public void BindingAnIdInTheStarterControllerAddsTheFieldAndBothImports()
    {
        FxmlControllerEdit edit = FxmlControllerBridge.EnsureFxmlField(Starter, "MainController", "javafx.scene.control.Button", "convertBtn", "\n")!;
        string after = Applied(Starter, edit);
        Assert.Equal("""
            package app;

            import javafx.fxml.FXML;
            import javafx.scene.control.Button;

            public class MainController {
                @FXML
                private Button convertBtn;
            }

            """, after);
        Assert.True(edit.Added);
        Assert.Equal(after.IndexOf("convertBtn;", StringComparison.Ordinal), edit.Caret);
        Assert.Equal("Bound convertBtn as @FXML private Button convertBtn", edit.Words);
    }

    [Fact]
    public void BindingGoesAfterTheLastBoundFieldAndLeavesTheMethodsAsWritten()
    {
        FxmlControllerEdit edit = FxmlControllerBridge.EnsureFxmlField(Converter, "TempConverterController", "javafx.scene.control.Button", "convertBtn", "\n")!;
        Assert.Equal(Converter
            .Replace("import javafx.scene.control.Label;\n", "import javafx.scene.control.Button;\nimport javafx.scene.control.Label;\n", StringComparison.Ordinal)
            .Replace("private Label resultLabel;\n", "private Label resultLabel;\n    @FXML\n    private Button convertBtn;\n", StringComparison.Ordinal),
            Applied(Converter, edit));
    }

    [Fact]
    public void FieldsWrittenABlankLineApartGetTheNewOneABlankLineApartToo()
    {
        const string spaced = "package app;\n\nimport javafx.fxml.FXML;\nimport javafx.scene.control.Label;\n\npublic class C {\n\n    @FXML\n    private Label a;\n\n    @FXML\n    private Label b;\n\n    void go() {\n    }\n}\n";
        Assert.Equal(spaced.Replace("private Label b;\n", "private Label b;\n\n    @FXML\n    private Label c;\n", StringComparison.Ordinal),
            Applied(spaced, FxmlControllerBridge.EnsureFxmlField(spaced, "C", "javafx.scene.control.Label", "c", "\n")!));
    }

    [Fact]
    public void AFieldAlreadyBoundIsLeftAndOneWithoutFxmlGetsIt()
    {
        FxmlControllerEdit bound = FxmlControllerBridge.EnsureFxmlField(Converter, null, "javafx.scene.control.Label", "resultLabel", "\n")!;
        Assert.False(bound.Added);
        Assert.Empty(bound.Edits);
        Assert.Equal(Converter.IndexOf("resultLabel;", StringComparison.Ordinal), bound.Caret);

        string plain = Converter.Replace("    @FXML\n    private Label", "    private Label", StringComparison.Ordinal);
        FxmlControllerEdit marked = FxmlControllerBridge.EnsureFxmlField(plain, null, "javafx.scene.control.Label", "resultLabel", "\n")!;
        Assert.True(marked.Added);
        Assert.Equal(Converter, Applied(plain, marked));
    }

    [Fact]
    public void BindingKeepsTheFilesTabsAndCrlf()
    {
        const string text = "package app;\r\n\r\npublic class C {\r\n\tpublic void initialize() {\r\n\t}\r\n}\r\n";
        FxmlControllerEdit edit = FxmlControllerBridge.EnsureFxmlField(text, "C", "javafx.scene.control.TextField", "name", "\r\n")!;
        Assert.Equal(
            "package app;\r\n\r\nimport javafx.fxml.FXML;\r\nimport javafx.scene.control.TextField;\r\n\r\npublic class C {\r\n\t@FXML\r\n\tprivate TextField name;\r\n\r\n\tpublic void initialize() {\r\n\t}\r\n}\r\n",
            Applied(text, edit));
    }

    [Fact]
    public void AHandlerGoesBeforeTheClosingBraceWithItsEventImportAndTheCaretInItsBody()
    {
        FxmlControllerEdit edit = FxmlControllerBridge.EnsureEventHandler(Converter, "TempConverterController", "onClear", "javafx.event.ActionEvent", "\n")!;
        string after = Applied(Converter, edit);
        string body = "    private void onClear(ActionEvent event) {\n        ";
        Assert.Equal(Converter
            .Replace("import javafx.fxml.FXML;\n", "import javafx.event.ActionEvent;\nimport javafx.fxml.FXML;\n", StringComparison.Ordinal)
            .Replace("\n    }\n}\n", "\n    }\n\n    @FXML\n" + body + "\n    }\n}\n", StringComparison.Ordinal), after);
        Assert.Equal(after.IndexOf(body, StringComparison.Ordinal) + body.Length, edit.Caret);
        Assert.Equal("Created onClear(ActionEvent) in TempConverterController", edit.Words);

        // A handler of that name already there: nothing added, the caret on its name.
        FxmlControllerEdit again = FxmlControllerBridge.EnsureEventHandler(after, "TempConverterController", "onClear", "javafx.event.ActionEvent", "\n")!;
        Assert.False(again.Added);
        Assert.Empty(again.Edits);
        Assert.Equal(after.IndexOf("onClear(", StringComparison.Ordinal), again.Caret);
    }

    [Fact]
    public void AHandlerInAnEmptyClassAndAClassClosedOnOneLine()
    {
        FxmlControllerEdit edit = FxmlControllerBridge.EnsureEventHandler(Starter, "MainController", "onKey", "javafx.scene.input.KeyEvent", "\n")!;
        Assert.Equal(
            "package app;\n\nimport javafx.fxml.FXML;\nimport javafx.scene.input.KeyEvent;\n\npublic class MainController {\n" +
            "    @FXML\n    private void onKey(KeyEvent event) {\n        \n    }\n}\n", Applied(Starter, edit));

        const string oneLine = "class A {}\n";
        Assert.Equal("import javafx.event.ActionEvent;\nimport javafx.fxml.FXML;\n\nclass A {\n    @FXML\n    private void go(ActionEvent event) {\n        \n    }\n}\n",
            Applied(oneLine, FxmlControllerBridge.EnsureEventHandler(oneLine, "A", "go", "javafx.event.ActionEvent", "\n")!));
        Assert.Null(FxmlControllerBridge.EnsureEventHandler("interface I {}", "I", "go", "javafx.event.ActionEvent", "\n"));
        Assert.Null(FxmlControllerBridge.EnsureEventHandler("class Open {\n", "Open", "go", "javafx.event.ActionEvent", "\n"));
    }

    [Fact]
    public void TheControllerIsReadPastCommentsStringsInitializersAndNestedClasses()
    {
        const string text = """
            package app;
            // class Fake {
            import java.util.*;
            import static java.lang.Math.max;
            public class MainController {
                /* private int notAField; */
                private final String text = "a; b { c";
                private List<String> items = List.of("x"), more;
                private Runnable r = () -> { int inner = 1; };
                @SuppressWarnings("unused") @FXML private Button go;
                static class Nested { int nestedField; void nestedMethod() {} }
                MainController() {}
                @FXML void handle(ActionEvent e) { if (true) { } }
                private <T> T pick(T a, T b) { return a; }
            }
            """;
        FxmlJavaController read = FxmlJavaController.Parse(text, "MainController");
        Assert.Equal("app", read.Package);
        Assert.Equal(["java.util.*"], read.Imports);
        Assert.Equal("app.MainController", read.QualifiedName);
        Assert.Equal(["text", "items", "more", "r", "go"], read.Fields.Select(f => f.Name));
        Assert.Equal(["String", "List<String>", "List<String>", "Runnable", "Button"], read.Fields.Select(f => f.Type));
        Assert.True(read.Field("go")!.Fxml);
        Assert.False(read.Field("text")!.Fxml);
        Assert.Equal(["MainController", "handle", "pick"], read.Methods.Select(m => m.Name));
        Assert.Equal([0, 1, 2], read.Methods.Select(m => m.Parameters));
        Assert.True(read.Method("handle")!.Fxml);
        Assert.Equal(["handle"], read.Handlers.Select(m => m.Name));
        Assert.Equal(text.LastIndexOf('}'), read.BodyClose);
        Assert.True(read.Sees("java.util.List"));
        Assert.True(read.Sees("app.Other"));
        Assert.True(read.Sees("java.lang.String"));
        Assert.False(read.Sees("javafx.fxml.FXML"));
    }

    [Fact]
    public void AnAttributeNamesTheControllersClassFieldOrHandler()
    {
        FxmlReference? Of(string at, int into = 1) => FxmlControllerBridge.ReferenceAt(View, View.IndexOf(at, StringComparison.Ordinal) + into);

        Assert.Equal(new FxmlReference(FxmlReferenceKind.Controller, "app.TempConverterController", Range("app.TempConverterController")), Of("app.Temp"));
        Assert.Equal(new FxmlReference(FxmlReferenceKind.Field, "convertBtn", Range("convertBtn")), Of("fx:id=\"convertBtn"));
        Assert.Equal(new FxmlReference(FxmlReferenceKind.Handler, "onConvert", Range("onConvert")), Of("#onConvert", 4));
        Assert.Null(Of("text=\"Convert"));
        Assert.Null(Of("<Button", 2));
    }

    [Fact]
    public void HandlerNamesAndFieldTypesComeFromTheView()
    {
        FxmlDocumentModel model = FxmlDocumentModel.Parse(View);
        FxmlNode button = model.Nodes.Single(n => n.Name == "Button");
        FxmlNode label = model.Nodes.Single(n => n.Name == "Label");
        FxmlNode flow = model.Nodes.Single(n => n.Name == "FlowPane");
        Assert.Equal("onConvert", FxmlControllerBridge.HandlerNameFor(button, "onAction"));
        Assert.Equal("onMissing", FxmlControllerBridge.HandlerNameFor(label, "onMouseClicked"));
        Assert.Equal("onResultLabelKeyPressed", FxmlControllerBridge.HandlerNameFor(label, "onKeyPressed"));
        Assert.Equal("onFlowPaneAction", FxmlControllerBridge.HandlerNameFor(flow, "onAction"));
        Assert.Equal("javafx.scene.control.Button", FxmlControllerBridge.QualifiedType(model, button));
        Assert.Equal("javafx.scene.control.Label", FxmlControllerBridge.QualifiedType(model, label));
        Assert.Equal("javafx.scene.layout.FlowPane", FxmlControllerBridge.QualifiedType(model, flow));
        Assert.Equal("javafx.scene.input.MouseEvent", FxmlControllerBridge.EventTypeOf("onMouseClicked"));
        Assert.False(FxmlControllerBridge.IsIdentifier("class"));
        Assert.False(FxmlControllerBridge.IsIdentifier("convert-btn"));
    }

    [Fact]
    public async Task FxmlCompletionOffersTagsAttributesAndTheControllersHandlers()
    {
        FxmlJavaController controller = FxmlJavaController.Parse(Converter, "TempConverterController");
        FxmlAssist assist = new((_, _) => controller);
        CancellationToken cancel = TestContext.Current.CancellationToken;

        string tag = View.Replace("    <FlowPane/>", "    <Che", StringComparison.Ordinal);
        int afterChe = tag.IndexOf("<Che", StringComparison.Ordinal) + 4;
        Assert.Equal((afterChe - 3, afterChe), assist.Spot(tag, afterChe));
        Assert.Contains("CheckBox", (await assist.ItemsAsync("v.fxml", tag, afterChe, cancel)).Select(i => i.Label));

        string attribute = View.Replace("<Button fx:id", "<Button pro fx:id", StringComparison.Ordinal);
        int afterPro = attribute.IndexOf(" pro ", StringComparison.Ordinal) + 4;
        Assert.True(assist.Opens(attribute.Remove(afterPro - 2, 2), afterPro - 2, 'p'));
        List<string> attributes = [.. (await assist.ItemsAsync("v.fxml", attribute, afterPro, cancel)).Select(i => i.Label)];
        Assert.Contains("prefWidth", attributes);
        Assert.Contains("defaultButton", attributes);
        Assert.DoesNotContain("onAction", attributes);
        Assert.DoesNotContain("fx:id", attributes);
        Assert.DoesNotContain("text", attributes);

        int inHandler = View.IndexOf("#onConvert", StringComparison.Ordinal) + 3;
        Assert.Equal((inHandler - 2, inHandler + 7), assist.Spot(View, inHandler));
        Assert.Equal(["onConvert"], (await assist.ItemsAsync("v.fxml", View, inHandler, cancel)).Select(i => i.Label));
        Assert.Null(assist.Spot(View, View.IndexOf("Convert\"", StringComparison.Ordinal) + 2));

        // The handler the controller does not declare is marked.
        Marker mark = Assert.Single(await assist.MarksAsync("v.fxml", new TextDocument(View).Snapshot, cancel));
        Assert.Equal(Range("onMissing"), mark.Range);
        Assert.Equal(MarkerKind.Warning, mark.Kind);
    }

    // The Codex review's cases (gpt-6.2-sol, high).

    [Fact]
    public void FieldsAreBoundInsideTheBodyOfCompactClasses()
    {
        // An existing field on the class's line gets its @FXML before it, not before the class.
        const string inline = "class C { private Label label; }\n";
        Assert.Equal("import javafx.fxml.FXML;\n\nclass C { @FXML private Label label; }\n",
            Applied(inline, FxmlControllerBridge.EnsureFxmlField(inline, "C", "javafx.scene.control.Label", "label", "\n")!));

        // A new field after a bound one on the closing brace's line stays inside the class.
        const string closing = "import javafx.fxml.FXML;\nclass C { @FXML Label label; }\n";
        string after = Applied(closing, FxmlControllerBridge.EnsureFxmlField(closing, "C", "javafx.scene.control.Button", "go", "\n")!);
        FxmlJavaController read = FxmlJavaController.Parse(after, "C");
        Assert.Equal(["label", "go"], read.Fields.Select(f => f.Name));
        Assert.True(read.Field("go")!.Fxml);
        Assert.EndsWith("}\n", after, StringComparison.Ordinal);

        // A package statement and the class on one line: the imports go between them.
        const string oneLine = "package app; class C {}\n";
        Assert.Equal("package app;\n\nimport javafx.fxml.FXML;\nimport javafx.scene.control.Button;\n class C {\n    @FXML\n    private Button go;\n}\n",
            Applied(oneLine, FxmlControllerBridge.EnsureFxmlField(oneLine, "C", "javafx.scene.control.Button", "go", "\n")!));
    }

    [Fact]
    public void ATypeWhoseNameAnotherImportTakesIsWrittenWithItsPackage()
    {
        const string awt = "import java.awt.Button;\nimport java.awt.event.ActionEvent;\n\nclass C {\n}\n";
        string bound = Applied(awt, FxmlControllerBridge.EnsureFxmlField(awt, "C", "javafx.scene.control.Button", "go", "\n")!);
        Assert.Contains("    private javafx.scene.control.Button go;\n", bound, StringComparison.Ordinal);
        Assert.DoesNotContain("import javafx.scene.control.Button;", bound, StringComparison.Ordinal);
        string handled = Applied(awt, FxmlControllerBridge.EnsureEventHandler(awt, "C", "onGo", "javafx.event.ActionEvent", "\n")!);
        Assert.Contains("private void onGo(javafx.event.ActionEvent event) {", handled, StringComparison.Ordinal);
        Assert.DoesNotContain("import javafx.event.ActionEvent;", handled, StringComparison.Ordinal);
    }

    [Fact]
    public void AnnotationsAreReadAfterModifiersAndWithArguments()
    {
        const string text = """
            class C {
                private @FXML Label label;
                @Deprecated(since = "21") @FXML private void onGo(ActionEvent e) { }
            }
            """;
        FxmlJavaController read = FxmlJavaController.Parse(text, "C");
        Assert.True(read.Field("label")!.Injectable);
        Assert.NotNull(read.Handler("onGo"));
        Assert.False(FxmlControllerBridge.EnsureFxmlField(text, "C", "javafx.scene.control.Label", "label", "\n")!.Added);
        Assert.False(FxmlControllerBridge.EnsureEventHandler(text, "C", "onGo", "javafx.event.ActionEvent", "\n")!.Added);
    }

    [Fact]
    public void OnlyMembersFxmlLoaderCanReachCountAsBound()
    {
        const string text = """
            import javafx.fxml.FXML;

            class C {
                @FXML private static Label shared;
                @FXML private final Label fixed = null;
                private void onSave() { }
                private void onTwo(int a, int b) { }
                public void onOpen() { }
            }
            """;
        FxmlJavaController read = FxmlJavaController.Parse(text, "C");
        Assert.False(read.Field("shared")!.Injectable);
        FxmlControllerEdit staticField = FxmlControllerBridge.EnsureFxmlField(text, "C", "javafx.scene.control.Label", "shared", "\n")!;
        Assert.False(staticField.Added);
        Assert.Equal("shared is static in C, so FXMLLoader cannot set it", staticField.Words);
        Assert.Contains("final", FxmlControllerBridge.EnsureFxmlField(text, "C", "javafx.scene.control.Label", "fixed", "\n")!.Words, StringComparison.Ordinal);

        // A private method without @FXML is no handler until marked; one taking two parameters gets one beside it.
        Assert.Equal(["onOpen"], read.Handlers.Select(m => m.Name));
        FxmlControllerEdit marked = FxmlControllerBridge.EnsureEventHandler(text, "C", "onSave", "javafx.event.ActionEvent", "\n")!;
        Assert.True(marked.Added);
        Assert.Contains("    @FXML\n    private void onSave() { }", Applied(text, marked), StringComparison.Ordinal);
        string overload = Applied(text, FxmlControllerBridge.EnsureEventHandler(text, "C", "onTwo", "javafx.event.ActionEvent", "\n")!);
        Assert.Contains("private void onTwo(ActionEvent event) {", overload, StringComparison.Ordinal);
        Assert.False(FxmlControllerBridge.EnsureEventHandler(text, "C", "onOpen", "javafx.event.ActionEvent", "\n")!.Added);
    }

    [Fact]
    public void AHelperClassIsNeverEditedForAMissingController()
    {
        const string helper = "package app;\n\nclass Helper {\n}\n";
        Assert.Null(FxmlControllerBridge.EnsureFxmlField(helper, "MainController", "javafx.scene.control.Button", "go", "\n"));
        Assert.Null(FxmlControllerBridge.EnsureEventHandler(helper, "MainController", "onGo", "javafx.event.ActionEvent", "\n"));
    }

    [Fact]
    public void HandlerNamesMadeAreUnusedAndTypesAreNotGuessed()
    {
        const string two = """
            <VBox xmlns:fx="http://javafx.com/fxml/1" fx:controller="app.C">
                <Button text="A" onAction="#onButtonAction"/>
                <Button text="B"/>
                <fx:include fx:id="footer" source="footer.fxml"/>
            </VBox>
            """;
        FxmlDocumentModel model = FxmlDocumentModel.Parse(two);
        FxmlNode second = model.Nodes.Where(n => n.Name == "Button").Last();
        Assert.Equal("onButtonAction2", FxmlControllerBridge.HandlerNameFor(model, second, "onAction", null));
        Assert.Equal("onButtonAction3", FxmlControllerBridge.HandlerNameFor(model, second, "onAction",
            FxmlJavaController.Parse("class C { @FXML void onButtonAction2() {} }", "C")));
        // The first keeps the handler it names.
        Assert.Equal("onButtonAction", FxmlControllerBridge.HandlerNameFor(model, model.Nodes.First(n => n.Name == "Button"), "onAction", null));
        Assert.Null(FxmlControllerBridge.QualifiedType(model, model.Nodes.Single(n => n.Name == "fx:include")));

        // A custom control under several * imports: no package guessed.
        FxmlDocumentModel custom = FxmlDocumentModel.Parse("<?import com.acme.*?>\n<?import javafx.scene.control.*?>\n<VBox><Gauge/></VBox>\n");
        Assert.Null(FxmlControllerBridge.QualifiedType(custom, custom.Nodes.Single(n => n.Name == "Gauge")));

        // A root half typed names no class: still a handler name, no throw.
        FxmlDocumentModel half = FxmlDocumentModel.Parse("<fx:root type=\"app.\" xmlns:fx=\"http://javafx.com/fxml/1\" fx:controller=\"app.C\"/>\n");
        Assert.Equal("onElementAction", FxmlControllerBridge.HandlerNameFor(half.Root!, "onAction"));
        Assert.Null(FxmlControllerBridge.QualifiedType(half, half.Root!));

        Assert.True(FxmlControllerBridge.IsClassName("app.MainController"));
        Assert.False(FxmlControllerBridge.IsClassName(@"C:\outside\Evil"));
        Assert.False(FxmlControllerBridge.IsClassName("../../outside/Evil"));
    }

    // Step 5's gaps, closed.

    [Fact]
    public void NewImportsAreSortedInAmongTheImportsThere()
    {
        // Into one group: each before the first import that sorts after it.
        const string text = "package app;\n\nimport javafx.fxml.FXML;\nimport javafx.scene.control.Label;\n\nclass C {\n}\n";
        string handled = Applied(text, FxmlControllerBridge.EnsureEventHandler(text, "C", "onGo", "javafx.scene.input.MouseEvent", "\n")!);
        Assert.StartsWith("package app;\n\nimport javafx.fxml.FXML;\nimport javafx.scene.control.Label;\nimport javafx.scene.input.MouseEvent;\n\nclass C {", handled, StringComparison.Ordinal);
        string bound = Applied(text, FxmlControllerBridge.EnsureFxmlField(text, "C", "javafx.scene.control.Button", "go", "\n")!);
        Assert.StartsWith("package app;\n\nimport javafx.fxml.FXML;\nimport javafx.scene.control.Button;\nimport javafx.scene.control.Label;\n\nclass C {", bound, StringComparison.Ordinal);

        // Groups a blank line apart: each joins the group whose names it shares more of.
        const string grouped = "import java.util.List;\n\nimport javafx.scene.control.Label;\n\nclass C {\n}\n";
        string both = Applied(grouped, FxmlControllerBridge.EnsureFxmlField(grouped, "C", "java.util.Map", "map", "\n")!);
        Assert.StartsWith("import java.util.List;\nimport java.util.Map;\n\nimport javafx.fxml.FXML;\nimport javafx.scene.control.Label;\n\nclass C {", both, StringComparison.Ordinal);

        // Static imports stay last; CRLF kept.
        const string statics = "import javafx.scene.control.Label;\r\nimport static java.lang.Math.max;\r\n\r\nclass C {\r\n}\r\n";
        string crlf = Applied(statics, FxmlControllerBridge.EnsureEventHandler(statics, "C", "onGo", "javafx.event.ActionEvent", "\r\n")!);
        Assert.StartsWith("import javafx.event.ActionEvent;\r\nimport javafx.fxml.FXML;\r\nimport javafx.scene.control.Label;\r\nimport static java.lang.Math.max;\r\n", crlf, StringComparison.Ordinal);
    }

    [Fact]
    public void RenamingAFieldRenamesItsUsesInTheClassOnly()
    {
        const string text = """
            class C {
                @FXML
                private Label resultLabel;
                private Other other;

                public void initialize() {
                    resultLabel.setText("resultLabel");
                    this.resultLabel.setVisible(true);
                    other.resultLabel.setText("x");
                    show(resultLabel);
                }
            }
            """;
        FxmlControllerEdit edit = FxmlControllerBridge.RenameMember(text, "C", FxmlReferenceKind.Field, "resultLabel", "outputLabel")!;
        Assert.True(edit.Added);
        string after = Applied(text, edit);
        Assert.Equal(text
            .Replace("private Label resultLabel;", "private Label outputLabel;", StringComparison.Ordinal)
            .Replace("        resultLabel.setText", "        outputLabel.setText", StringComparison.Ordinal)
            .Replace("this.resultLabel", "this.outputLabel", StringComparison.Ordinal)
            .Replace("show(resultLabel)", "show(outputLabel)", StringComparison.Ordinal), after);
        Assert.Equal("Renamed C.resultLabel to outputLabel (4 places)", edit.Words);
        Assert.Equal(after.IndexOf("outputLabel;", StringComparison.Ordinal), edit.Caret);

        // Nothing bound to rename, or the new name declared already: nothing to do.
        Assert.Null(FxmlControllerBridge.RenameMember(text, "C", FxmlReferenceKind.Field, "missing", "x"));
        Assert.Null(FxmlControllerBridge.RenameMember(text, "C", FxmlReferenceKind.Field, "resultLabel", "other"));
    }

    [Fact]
    public void RenamingAHandlerRenamesItsCallsAndMethodReferences()
    {
        const string text = """
            class C {
                @FXML
                private void onConvert(ActionEvent event) {
                }

                void go() {
                    onConvert(null);
                    Runnable r = () -> this.onConvert(null);
                    button.setOnAction(this::onConvert);
                    int onConvertCount = 0;
                }
            }
            """;
        FxmlControllerEdit edit = FxmlControllerBridge.RenameMember(text, "C", FxmlReferenceKind.Handler, "onConvert", "onCompute")!;
        Assert.Equal(text.Replace("onConvert(", "onCompute(", StringComparison.Ordinal).Replace("::onConvert", "::onCompute", StringComparison.Ordinal),
            Applied(text, edit));
    }

    [Fact]
    public void ARenameIsRefusedWhereAUseCannotBeToldApart()
    {
        const string local = "class C {\n    @FXML private Label label;\n    void go() {\n        Label label = new Label();\n        label.setText(\"\");\n    }\n}\n";
        FxmlControllerEdit shadowed = FxmlControllerBridge.RenameMember(local, "C", FxmlReferenceKind.Field, "label", "title")!;
        Assert.False(shadowed.Added);
        Assert.Empty(shadowed.Edits);
        Assert.Equal("The field label was kept: label is declared again inside C, so its uses cannot be told apart. Rename it with Rename Symbol", shadowed.Words);

        const string lambda = "class C {\n    @FXML private Label label;\n    void go() {\n        list.forEach(label -> label.hide());\n    }\n}\n";
        Assert.False(FxmlControllerBridge.RenameMember(lambda, "C", FxmlReferenceKind.Field, "label", "title")!.Added);
        const string lambdas = "class C {\n    @FXML private Label label;\n    void go() {\n        map.forEach((key, label) -> label.hide());\n    }\n}\n";
        Assert.False(FxmlControllerBridge.RenameMember(lambdas, "C", FxmlReferenceKind.Field, "label", "title")!.Added);

        // The new name written in the class already (a local would take the renamed uses).
        const string taken = "class C {\n    @FXML private Label label;\n    void go() {\n        String title = label.getText();\n    }\n}\n";
        Assert.Equal("The field label was kept: C already uses the name title. Rename it with Rename Symbol",
            FxmlControllerBridge.RenameMember(taken, "C", FxmlReferenceKind.Field, "label", "title")!.Words);

        // A lambda's body using the field is no declaration of it.
        const string body = "class C {\n    @FXML private Label label;\n    void go() {\n        Supplier<Label> s = () -> label;\n    }\n}\n";
        Assert.True(FxmlControllerBridge.RenameMember(body, "C", FxmlReferenceKind.Field, "label", "title")!.Added);
    }

    [Fact]
    public void ARenameInTheViewTakesTheIdItsReferencesAndEveryEventNamingTheHandler()
    {
        const string text = """
            <VBox xmlns:fx="http://javafx.com/fxml/1" fx:controller="app.C">
                <TextField fx:id="name"/>
                <Label labelFor="$name" text="${name.text}"/>
                <fx:reference source="name"/>
                <Button onAction="#onGo"/>
                <Button text="name" onAction="#onGo"/>
            </VBox>
            """;
        string ids = Applied(text, FxmlControllerBridge.ViewRenameEdits(text, FxmlReferenceKind.Field, "name", "title"));
        Assert.Equal(text.Replace("\"name\"/>", "\"title\"/>", StringComparison.Ordinal).Replace("$name", "$title", StringComparison.Ordinal)
            .Replace("${name.", "${title.", StringComparison.Ordinal), ids);
        Assert.Equal(text.Replace("#onGo", "#onRun", StringComparison.Ordinal),
            Applied(text, FxmlControllerBridge.ViewRenameEdits(text, FxmlReferenceKind.Handler, "onGo", "onRun")));
    }

    [Fact]
    public void ControlTypesUnderSeveralStarImportsAreFoundInJavaFxOrTheProject()
    {
        FxmlDocumentModel model = FxmlDocumentModel.Parse("<?import com.acme.*?>\n<?import javafx.scene.control.*?>\n<?import javafx.scene.layout.*?>\n<VBox><Slider/><Gauge/><TilePane/></VBox>\n");
        Assert.Equal("javafx.scene.control.Slider", FxmlControllerBridge.QualifiedType(model, model.Nodes.Single(n => n.Name == "Slider")));
        Assert.Equal("javafx.scene.layout.TilePane", FxmlControllerBridge.QualifiedType(model, model.Nodes.Single(n => n.Name == "TilePane")));
        FxmlNode gauge = model.Nodes.Single(n => n.Name == "Gauge");
        Assert.Null(FxmlControllerBridge.QualifiedType(model, gauge));
        Assert.Equal("com.acme.Gauge", FxmlControllerBridge.QualifiedType(model, gauge, qualified => qualified == "com.acme.Gauge"));
        // A project class that shadows JavaFX's under its own * import is the project's.
        FxmlDocumentModel own = FxmlDocumentModel.Parse("<?import com.acme.*?>\n<VBox><Slider/></VBox>\n");
        Assert.Equal("com.acme.Slider", FxmlControllerBridge.QualifiedType(own, own.Nodes.Single(n => n.Name == "Slider"), qualified => qualified == "com.acme.Slider"));
    }

    [Fact]
    public async Task FxControllerCompletesTheProjectsClassesControllersFirst()
    {
        FxmlAssist assist = new((_, _) => null, (_, _) => Task.FromResult<IReadOnlyList<string>>(["app.App", "app.Launcher", "app.TempConverterController", "app.MainController"]));
        CancellationToken cancel = TestContext.Current.CancellationToken;
        string text = View.Replace("app.TempConverterController", "app.Te", StringComparison.Ordinal);
        int caret = text.IndexOf("app.Te", StringComparison.Ordinal) + 6;
        Assert.Equal((caret - 6, caret), assist.Spot(text, caret));
        Assert.Equal(["app.MainController", "app.TempConverterController", "app.App", "app.Launcher"],
            (await assist.ItemsAsync("v.fxml", text, caret, cancel)).Select(i => i.Label));

        // An empty value is a spot too.
        string empty = View.Replace("app.TempConverterController", string.Empty, StringComparison.Ordinal);
        int inEmpty = empty.IndexOf("fx:controller=\"", StringComparison.Ordinal) + 15;
        Assert.Equal((inEmpty, inEmpty), assist.Spot(empty, inEmpty));
        Assert.True(assist.Opens(empty, inEmpty, '"'));
    }

    private static string Applied(string text, IReadOnlyList<TextEdit> edits)
    {
        string changed = text;
        foreach (TextEdit change in edits.OrderByDescending(e => e.Start))
        {
            changed = changed.Remove(change.Start, change.Length).Insert(change.Start, change.Text);
        }
        return changed;
    }

    private static TextRange Range(string of) => new(View.IndexOf(of, StringComparison.Ordinal), of.Length);

    private static string Applied(string text, FxmlControllerEdit edit)
    {
        string changed = text;
        foreach (TextEdit change in edit.Edits.OrderByDescending(e => e.Start))
        {
            changed = changed.Remove(change.Start, change.Length).Insert(change.Start, change.Text);
        }
        return changed;
    }
}
