using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Passenger.Core;
using Passenger.Editor;
using Passenger.Text;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Fxml;
using WayfarerWanderer.App.Shell;

namespace WayfarerWanderer.Tests;

/// <summary>A view and its controller kept in step (Step 5 of the JavaFX designer), in a real window over a folder with
/// the Temperature Converter's view and <c>TempConverterController.java</c>: the Inspector's Bind @FXML adds the field
/// (to the file on disk, or the open tab's unsaved text as one undo step), Create Handler sets <c>#onConvert</c> in the
/// view and makes the method, a second click going to it, and Go to Declaration on <c>fx:controller</c>, <c>fx:id</c> and
/// <c>#onConvert</c> goes to the class, field and method. The previewer is <see cref="FxmlPreviewPaneTests.StubTransport"/>.</summary>
public sealed class FxmlControllerSyncTests : IDisposable
{
    private const string View = """
        <?xml version="1.0" encoding="UTF-8"?>
        <?import javafx.scene.control.Button?>
        <?import javafx.scene.control.Label?>
        <?import javafx.scene.layout.VBox?>
        <VBox xmlns="http://javafx.com/javafx/21" xmlns:fx="http://javafx.com/fxml/1"
              fx:controller="app.TempConverterController" spacing="12">
            <Button text="Convert"/>
            <Label fx:id="resultLabel" text="—"/>
        </VBox>

        """;

    private const string Controller = """
        package app;

        import javafx.fxml.FXML;
        import javafx.scene.control.Label;

        public class TempConverterController {
            @FXML
            private Label resultLabel;

            public void initialize() {
                resultLabel.setText("Ready");
            }
        }

        """;

    /// <summary>The controller once <c>convertBtn</c> is bound.</summary>
    private const string Bound = """
        package app;

        import javafx.fxml.FXML;
        import javafx.scene.control.Button;
        import javafx.scene.control.Label;

        public class TempConverterController {
            @FXML
            private Label resultLabel;
            @FXML
            private Button convertBtn;

            public void initialize() {
                resultLabel.setText("Ready");
            }
        }

        """;

    private readonly string root = TestFolders.Create("wayfarer-controller-");
    private readonly string view;
    private readonly string controller;
    private readonly FxmlPreviewPaneTests.StubTransport stub = new();
    private string? trusted;

    public FxmlControllerSyncTests()
    {
        Write("pom.xml", "<project />");
        view = Write(Path.Combine("src", "main", "resources", "app", "temp-converter.fxml"), View);
        controller = Write(Path.Combine("src", "main", "java", "app", "TempConverterController.java"), Controller);
    }

    public void Dispose()
    {
        if (trusted is not null)
        {
            WorkspaceTrust.TakeBack(trusted);
        }
        try
        {
            TestFolders.Delete(root);
        }
        catch (IOException)
        {
            // A watcher still letting go: the temporary folder is the system's to clear.
        }
    }

    [AvaloniaFact]
    public async Task BindFxmlAddsTheFieldAndItsImportToTheClosedControllerWithoutTouchingItsMethods()
    {
        EditorWindow window = await OpenDesignAsync();
        try
        {
            FxmlDesignerView designer = window.FxmlDesigner;
            FxmlInspector inspector = designer.Inspector;
            Choose(window, "Label");
            // The Label's fx:id is bound already: the green badge, no button.
            Assert.True(inspector.BoundBadge!.IsVisible);
            Assert.Equal("@FXML ✓", inspector.BoundBadge.Text);
            Assert.False(inspector.BindButton!.IsVisible);

            // The Button has no fx:id: neither shows until it has one.
            Choose(window, "Button");
            Assert.False(inspector.BoundBadge!.IsVisible);
            Assert.False(inspector.BindButton!.IsVisible);
            TextBox id = Assert.IsType<TextBox>(inspector.Field("fx:id"));
            id.Text = "convertBtn";
            inspector.Commit("fx:id");
            Settle(window);
            Assert.Contains("<Button text=\"Convert\" fx:id=\"convertBtn\"/>", window.Editor.Document.Snapshot.ToString(), StringComparison.Ordinal);
            Assert.True(inspector.BindButton!.IsVisible);
            Assert.False(inspector.BoundBadge!.IsVisible);

            Click(inspector.BindButton);
            Settle(window);
            Assert.Equal(Bound, File.ReadAllText(controller));
            Assert.Equal("Bound convertBtn as @FXML private Button convertBtn (TempConverterController.java saved)", window.StatusText);
            Assert.True(inspector.BoundBadge!.IsVisible);
            Assert.False(inspector.BindButton!.IsVisible);
            // The view stays shown, in Design.
            Assert.Equal(view, window.SourcePath);
            Assert.True(window.FxmlDesignShown);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task BindFxmlEditsTheOpenControllersUnsavedTextAsOneUndoStep()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            // The controller open with an unsaved edit of the student's.
            window.OpenSource(controller);
            TextDocument java = window.Editor.Document;
            window.Editor.ApplyEdits([new TextEdit(java.Snapshot.ToString().IndexOf("public void", StringComparison.Ordinal), 0, "// mine\n    ")]);
            string unsaved = java.Snapshot.ToString();
            window.OpenSource(view);
            window.ChooseFxmlMode(FxmlViewMode.Design);
            Settle(window);
            Choose(window, "Button");
            FxmlInspector inspector = window.FxmlDesigner.Inspector;
            Assert.IsType<TextBox>(inspector.Field("fx:id")).Text = "convertBtn";
            inspector.Commit("fx:id");
            Settle(window);

            Click(inspector.BindButton!);
            Settle(window);
            Assert.Equal(Bound.Replace("    public void", "    // mine\n    public void", StringComparison.Ordinal), java.Snapshot.ToString());
            Assert.True(java.IsModified);
            Assert.Equal(Controller, File.ReadAllText(controller));
            Assert.True(inspector.BoundBadge!.IsVisible);
            java.Undo();
            Assert.Equal(unsaved, java.Snapshot.ToString());
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task CreateHandlerSetsTheEventMakesTheMethodAndASecondClickGoesToIt()
    {
        EditorWindow window = await OpenDesignAsync();
        try
        {
            FxmlDesignerView designer = window.FxmlDesigner;
            FxmlInspector inspector = designer.Inspector;
            TextDocument fxml = window.Editor.Document;
            Choose(window, "Button");
            Assert.IsType<TextBox>(inspector.Field("fx:id")).Text = "convertBtn";
            inspector.Commit("fx:id");
            Settle(window);
            ShowEvents(window);
            Button create = inspector.HandlerButton("onAction")!;
            Assert.True(create.IsVisible);
            Assert.Equal("Create Handler", create.Content);

            Click(create);
            Settle(window);
            Assert.Contains("<Button text=\"Convert\" fx:id=\"convertBtn\" onAction=\"#onConvert\"/>", fxml.Snapshot.ToString(), StringComparison.Ordinal);
            Assert.Equal(controller, window.SourcePath);
            TextDocument java = window.Editor.Document;
            string body = "    private void onConvert(ActionEvent event) {\n        ";
            string created = Controller
                .Replace("import javafx.fxml.FXML;\n", "import javafx.event.ActionEvent;\nimport javafx.fxml.FXML;\n", StringComparison.Ordinal)
                .Replace("        resultLabel.setText(\"Ready\");\n    }\n", "        resultLabel.setText(\"Ready\");\n    }\n\n    @FXML\n" + body + "\n    }\n", StringComparison.Ordinal);
            Assert.Equal(created, java.Snapshot.ToString());
            // The caret in the new method's body, the keys in the editor, one undo step.
            Assert.Equal(created.IndexOf(body, StringComparison.Ordinal) + body.Length, window.Editor.Selections.Primary.Caret);
            Assert.True(window.Editor.IsKeyboardFocusWithin);
            // Laid out at its width before the caret moved: not scrolled sideways as Design's zero-width editor would be.
            Assert.Equal(0, window.Editor.ScrollOffset.X);
            Assert.Equal("Created onConvert(ActionEvent) in TempConverterController", window.StatusText);
            Assert.False(window.FxmlDesignShown);

            // Back to the view: the button now goes to the handler, and a click adds nothing.
            window.OpenSource(view);
            Settle(window);
            Assert.True(window.FxmlDesignShown);
            Choose(window, "Button");
            ShowEvents(window);
            Assert.Equal("Go to Handler", inspector.HandlerButton("onAction")!.Content);
            Click(inspector.HandlerButton("onAction")!);
            Settle(window);
            Assert.Equal(controller, window.SourcePath);
            Assert.Equal(created, java.Snapshot.ToString());
            Assert.Equal(FxmlControllerBridge.PositionOf(created, created.IndexOf("onConvert(", StringComparison.Ordinal)), window.Editor.CaretPosition);
            Assert.Equal(0, window.Editor.ScrollOffset.X);
            java.Undo();
            Assert.Equal(Controller, java.Snapshot.ToString());
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task GoToDeclarationOnTheViewsControllerIdAndHandlerGoesToTheJava()
    {
        File.WriteAllText(view, View.Replace("<Button text=\"Convert\"/>", "<Button fx:id=\"convertBtn\" text=\"Convert\" onAction=\"#onConvert\" onMouseClicked=\"#onGone\"/>", StringComparison.Ordinal));
        string java = Bound.Replace("    public void initialize", "    @FXML\n    private void onConvert(ActionEvent event) {\n    }\n\n    public void initialize", StringComparison.Ordinal);
        File.WriteAllText(controller, java);
        EditorWindow window = await OpenAsync();
        try
        {
            // IntelliJ IDEA's keymap gives Go to Declaration Ctrl+B (Cmd+B on the Mac); the keymap in force here is pressed.
            Assert.Equal(AppActions.GoToDeclaration, AppActions.Keymap(KeymapPreset.IntelliJ, new Dictionary<string, string[]>())
                .ActionFor(new Shortcut(new Keystroke(Key.B, OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control))));
            (Key key, KeyModifiers modifiers) = KeyOf(window, AppActions.GoToDeclaration);

            void GoFrom(string at, int into)
            {
                window.OpenSource(view);
                Settle(window);
                window.Editor.GoTo(window.Editor.Document.Snapshot.GetPosition(window.Editor.Document.Snapshot.ToString().IndexOf(at, StringComparison.Ordinal) + into));
                window.Editor.Focus();
                window.KeyPress(key, (RawInputModifiers)modifiers, PhysicalKey.None, null);
                Settle(window);
            }

            GoFrom("#onConvert", 3);
            Assert.Equal(controller, window.SourcePath);
            Assert.Equal(FxmlControllerBridge.PositionOf(java, java.IndexOf("onConvert(", StringComparison.Ordinal)), window.Editor.CaretPosition);

            GoFrom("fx:id=\"convertBtn", 10);
            Assert.Equal(controller, window.SourcePath);
            Assert.Equal(FxmlControllerBridge.PositionOf(java, java.IndexOf("convertBtn;", StringComparison.Ordinal)), window.Editor.CaretPosition);

            GoFrom("app.TempConverterController", 6);
            Assert.Equal(FxmlControllerBridge.PositionOf(java, java.IndexOf("TempConverterController {", StringComparison.Ordinal)), window.Editor.CaretPosition);

            // A handler the controller does not declare: the status line says how to add it.
            GoFrom("#onGone", 3);
            Assert.Equal(view, window.SourcePath);
            Assert.Equal("TempConverterController has no method onGone: Create Handler in the Inspector adds it", window.StatusText);

            // On the controller, FXML ↗ opens the view naming it.
            window.OpenSource(controller);
            Settle(window);
            Assert.True(window.FxmlControllerButton.IsVisible);
            Assert.Equal("FXML ↗", window.FxmlControllerButton.Content);
            Click(window.FxmlControllerButton);
            await Until(window, () => window.SourcePath == view);
            Assert.Equal("Controller ↗", window.FxmlControllerButton.Content);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task AReadOnlyControllerLeavesTheViewUnchanged()
    {
        File.SetAttributes(controller, FileAttributes.ReadOnly);
        EditorWindow window = await OpenDesignAsync();
        try
        {
            TextDocument fxml = window.Editor.Document;
            Choose(window, "Button");
            ShowEvents(window);
            Click(window.FxmlDesigner.Inspector.HandlerButton("onAction")!);
            Settle(window);
            Assert.Equal(View, fxml.Snapshot.ToString());
            Assert.False(fxml.CanUndo);
            Assert.Equal(view, window.SourcePath);
            Assert.Equal("TempConverterController.java is read-only, so onButtonAction was not added", window.StatusText);
            Assert.Equal(Controller, File.ReadAllText(controller));
        }
        finally
        {
            window.Close();
            File.SetAttributes(controller, FileAttributes.Normal);
        }
    }

    [AvaloniaFact]
    public async Task AControllerValueThatIsNoClassNameIsNeverLookedUp()
    {
        File.WriteAllText(view, View.Replace("app.TempConverterController", "../../../../outside/Evil", StringComparison.Ordinal));
        EditorWindow window = await OpenDesignAsync();
        try
        {
            Choose(window, "Label");
            Button bind = window.FxmlDesigner.Inspector.BindButton!;
            Assert.True(bind.IsVisible);
            Assert.False(bind.IsEnabled);
            Assert.Equal("fx:controller=\"../../../../outside/Evil\" is not a class name", ToolTip.GetTip(bind));
            Assert.False(window.FxmlControllerButton.IsEnabled);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task RenamingAnIdInTheInspectorRenamesTheFieldAndItsUses()
    {
        EditorWindow window = await OpenDesignAsync();
        try
        {
            FxmlInspector inspector = window.FxmlDesigner.Inspector;
            Choose(window, "Label");
            Assert.IsType<TextBox>(inspector.Field("fx:id")).Text = "outputLabel";
            inspector.Commit("fx:id");
            Settle(window);
            Assert.Contains("<Label fx:id=\"outputLabel\"", window.Editor.Document.Snapshot.ToString(), StringComparison.Ordinal);
            Assert.Equal(Controller.Replace("resultLabel", "outputLabel", StringComparison.Ordinal), File.ReadAllText(controller));
            Assert.Equal("Renamed TempConverterController.resultLabel to outputLabel (2 places) (TempConverterController.java saved)", window.StatusText);
            Assert.True(inspector.BoundBadge!.IsVisible);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task RenamingAHandlerInTheInspectorRenamesTheMethodUnlessAnotherElementStillNamesIt()
    {
        File.WriteAllText(view, View.Replace("<Button text=\"Convert\"/>", "<Button text=\"Convert\" onAction=\"#onConvert\"/>\n    <Button text=\"Again\" onAction=\"#onConvert\"/>", StringComparison.Ordinal));
        string java = Controller.Replace("    public void initialize", "    @FXML\n    private void onConvert(ActionEvent event) {\n    }\n\n    public void initialize", StringComparison.Ordinal);
        File.WriteAllText(controller, java);
        EditorWindow window = await OpenDesignAsync();
        try
        {
            FxmlInspector inspector = window.FxmlDesigner.Inspector;
            Choose(window, "Button");
            ShowEvents(window);
            Assert.IsType<TextBox>(inspector.Field("onAction")).Text = "#onCompute";
            inspector.Commit("onAction");
            Settle(window);
            // The other Button still names #onConvert: the method stays.
            Assert.Equal(java, File.ReadAllText(controller));

            window.FxmlDesigner.Choose(window.FxmlDesigner.Model!.Nodes.Last(n => n.Name == "Button"));
            Settle(window);
            ShowEvents(window);
            Assert.IsType<TextBox>(inspector.Field("onAction")).Text = "#onCompute";
            inspector.Commit("onAction");
            Settle(window);
            // Now none does: it is renamed to the name both use.
            Assert.Equal(java.Replace("onConvert", "onCompute", StringComparison.Ordinal), File.ReadAllText(controller));
            Assert.Equal("Renamed TempConverterController.onConvert to onCompute (TempConverterController.java saved)", window.StatusText);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task RenameInTheViewsCodeRenamesTheIdItsReferencesAndTheFieldAsOneUndoStepEach()
    {
        File.WriteAllText(view, View.Replace("<Button text=\"Convert\"/>", "<Button text=\"Convert\" disable=\"${resultLabel.visible}\"/>", StringComparison.Ordinal));
        File.WriteAllText(controller, Controller);
        EditorWindow window = await OpenAsync();
        try
        {
            TextDocument fxml = window.Editor.Document;
            string before = fxml.Snapshot.ToString();
            window.Editor.GoTo(fxml.Snapshot.GetPosition(before.IndexOf("fx:id=\"resultLabel", StringComparison.Ordinal) + 10));
            Assert.True(window.Actions["app.jvm.rename"].Available());

            // A name the controller cannot take safely leaves both as they are.
            File.WriteAllText(controller, Controller.Replace("resultLabel.setText(\"Ready\");", "String title = \"Ready\";\n        resultLabel.setText(title);", StringComparison.Ordinal));
            Assert.Equal("The field resultLabel was kept: TempConverterController already uses the name title. Rename it with Rename Symbol", window.RenameFxmlReference("title"));
            Assert.Equal(before, fxml.Snapshot.ToString());
            File.WriteAllText(controller, Controller);

            Assert.Null(window.RenameFxmlReference("outputLabel"));
            Settle(window);
            Assert.Equal(before.Replace("resultLabel", "outputLabel", StringComparison.Ordinal), fxml.Snapshot.ToString());
            Assert.Equal(Controller.Replace("resultLabel", "outputLabel", StringComparison.Ordinal), File.ReadAllText(controller));
            fxml.Undo();
            Assert.Equal(before, fxml.Snapshot.ToString());
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task TheMissingHandlerMarkClearsAsTheControllerIsEditedInItsTab()
    {
        File.WriteAllText(view, View.Replace("<Button text=\"Convert\"/>", "<Button text=\"Convert\" onAction=\"#onConvert\"/>", StringComparison.Ordinal));
        EditorWindow window = await OpenAsync();
        try
        {
            await Until(window, () => window.Editor.Decorations.Markers.Count == 1);
            window.OpenSource(controller);
            Settle(window);
            TextDocument java = window.Editor.Document;
            string text = java.Snapshot.ToString();
            int at = text.IndexOf("    public void initialize", StringComparison.Ordinal);
            window.Editor.ApplyEdits([new TextEdit(at, 0, "    @FXML\n    private void onConvert() {\n    }\n\n")]);
            window.OpenSource(view);
            // Unsaved, in the other tab: the view's mark goes once typing pauses.
            await Until(window, () => window.Editor.Decorations.Markers.Count == 0);
            Assert.True(java.IsModified);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ACustomControlUnderSeveralStarImportsIsBoundByTheProjectsClass()
    {
        Write(Path.Combine("src", "main", "java", "com", "acme", "Gauge.java"), "package com.acme;\n\npublic class Gauge extends javafx.scene.layout.Pane {\n}\n");
        File.WriteAllText(view, View
            .Replace("<?import javafx.scene.layout.VBox?>", "<?import javafx.scene.layout.*?>\n<?import com.acme.*?>", StringComparison.Ordinal)
            .Replace("<Button text=\"Convert\"/>", "<Button text=\"Convert\"/>\n    <Gauge fx:id=\"gauge\"/>", StringComparison.Ordinal));
        EditorWindow window = await OpenDesignAsync();
        try
        {
            FxmlInspector inspector = window.FxmlDesigner.Inspector;
            Choose(window, "Gauge");
            Assert.True(inspector.BindButton!.IsEnabled);
            Click(inspector.BindButton);
            Settle(window);
            string java = File.ReadAllText(controller);
            Assert.Contains("import com.acme.Gauge;\nimport javafx.fxml.FXML;\n", java, StringComparison.Ordinal);
            Assert.Contains("    @FXML\n    private Gauge gauge;\n", java, StringComparison.Ordinal);
        }
        finally
        {
            window.Close();
        }
    }

    private async Task<EditorWindow> OpenDesignAsync()
    {
        EditorWindow window = await OpenAsync();
        window.ChooseFxmlMode(FxmlViewMode.Design);
        Settle(window);
        Assert.True(window.FxmlDesignShown);
        return window;
    }

    private async Task<EditorWindow> OpenAsync()
    {
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Width = 1400;
        window.Height = 800;
        window.FxmlPreviews.Connect = _ => (stub, null);
        window.Show();
        await window.OpenWorkspaceAsync(root, TestContext.Current.CancellationToken);
        // Trusting the folder imports it, and an import tells the status bar of its steps and its end (a failure: the pom
        // is a stub). It is over before a test acts, so the status a test reads is the one its own step left.
        bool imported = false;
        window.Session!.ImportEnded += _ => imported = true;
        trusted = WorkspaceTrust.FolderToTrust(root) ?? root;
        WorkspaceTrust.Trust(root);
        await Wait.UntilAsync(() => imported && window.ImportShown is null, "the import trust began to end", each: () => Settle(window));
        window.ChooseFxmlMode(FxmlViewMode.Code);
        window.OpenSource(view);
        Settle(window);
        return window;
    }

    /// <summary>The element of a tag chosen, as a tree row's click chooses it.</summary>
    private static void Choose(EditorWindow window, string tag)
    {
        FxmlDesignerView designer = window.FxmlDesigner;
        designer.Choose(designer.Model!.Nodes.First(n => n.Name == tag));
        Settle(window);
    }

    private static void ShowEvents(EditorWindow window)
    {
        window.FxmlDesigner.Inspector.Tabs.Choice = FxmlInspectorTab.Events;
        window.FxmlDesigner.Refresh();
        Settle(window);
    }

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    /// <summary>The first key the keymap in force gives an action.</summary>
    private static (Key Key, KeyModifiers Modifiers) KeyOf(EditorWindow window, string action)
    {
        foreach (Key key in new[] { Key.F12, Key.B })
        {
            foreach (KeyModifiers modifiers in new[] { KeyModifiers.None, KeyModifiers.Control, KeyModifiers.Meta })
            {
                if (window.Editor.Keymap?.ActionFor(new Shortcut(new Keystroke(key, modifiers))) == action
                    || AppActions.Keymap().ActionFor(new Shortcut(new Keystroke(key, modifiers))) == action)
                {
                    return (key, modifiers);
                }
            }
        }
        throw new InvalidOperationException($"No key goes to {action}");
    }

    private static async Task Until(EditorWindow window, Func<bool> done)
    {
        Settle(window);
        await Wait.UntilAsync(done, "the view and its controller to settle", each: () => Settle(window));
    }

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
