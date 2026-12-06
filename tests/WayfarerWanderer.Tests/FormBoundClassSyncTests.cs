using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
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

/// <summary>The bound class following its form in the window (Step 5 of the Swing form designer): New GUI Form making the
/// pair, a field name written into the class (on disk, or in its open tab as one undo step), the missing field marked,
/// Create Listener, Form main(), custom create's stub, Class ↗ / Form ↗ and Go to Declaration, each as CS121 L11 shows.
/// The previewer is a stub drawing a 200 × 120 frame.</summary>
public sealed class FormBoundClassSyncTests : IDisposable
{
    private const string Form = FormDocumentModelTests.Main;

    /// <summary>L11's class once its three fields are written.</summary>
    private const string Fields = "import javax.swing.*;\n\npublic class Main {\n    private JPanel panel1;\n    private JTextField results;\n    private JButton runMe;\n}\n";

    private readonly string root = PathNames.Canonical(Directory.CreateTempSubdirectory("wayfarer-form-bound-").FullName);
    private readonly StubTransport stub = new();
    private readonly string form;
    private readonly string java;
    private string? trusted;

    public FormBoundClassSyncTests()
    {
        form = Path.Combine(root, "src", "Main.form");
        java = Path.Combine(root, "src", "Main.java");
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
    public async Task GuiFormFromTheExplorerMakesTheFormAndItsBoundClassAndOpensItInDesign()
    {
        Write(Path.Combine("src", "app", "Start.java"), "package app;\n\npublic class Start {\n}\n");
        EditorWindow window = await OpenAsync(null);
        try
        {
            string into = Path.Combine(root, "src", "app");
            window.ToolDock.Show(ToolWindowIds.Explorer);
            window.Explorer.Reveal(into);
            Settle(window);
            IReadOnlyList<Control> add = Sub(window.Explorer.MenuFor!(window.Explorer.Selected!)!, "Add");
            Assert.Contains("GUI Form…", add.OfType<MenuItem>().Select(i => (string?)i.Header));

            // The dialog: the class's name follows the form's until it is typed, and a name already there is refused.
            NewGuiFormDialog dialog = new(asked => asked.FormName == "Start" ? "Start.java is already there" : null);
            dialog.FormName.Text = "Login";
            Assert.Equal("Login", dialog.ClassName.Text);
            Assert.Equal(new NewGuiForm("Login", "GridLayoutManager", true, "Login"), dialog.Asked);
            dialog.ClassName.Text = "LoginForm";
            dialog.FormName.Text = "Start";
            Assert.Equal("LoginForm", dialog.ClassName.Text);
            dialog.Submit();
            Assert.Equal("Start.java is already there", dialog.Problem);

            Assert.Null(window.CreateGuiForm(into, new NewGuiForm("Login", "GridLayoutManager", true, "Login")));
            Settle(window);
            string made = Path.Combine(into, "Login.form");
            Assert.Equal("package app;\n\npublic class Login {\n}\n", File.ReadAllText(Path.Combine(into, "Login.java")));
            FormDocumentModel model = FormDocumentModel.Parse(File.ReadAllText(made));
            Assert.Equal("app.Login", model.BindToClass);
            Assert.Equal("javax.swing.JPanel", model.Root?.ClassName);
            Assert.Equal("GridLayoutManager", model.Root?.LayoutManager);
            Assert.Contains("row-count=\"1\" column-count=\"1\"", File.ReadAllText(made), StringComparison.Ordinal);
            Assert.Equal(made, window.SourcePath);
            Assert.True(window.FormDesignShown);
            Assert.Equal("Class ↗", window.FormClassButton.Content);
            Assert.True(window.FormClassButton.IsVisible && window.FormClassButton.IsEnabled);

            // Never over a file there: the form, or the class asked for.
            Assert.Equal("Login.form is already there", window.CreateGuiForm(into, new NewGuiForm("Login", "GridLayoutManager", true, "Other")));
            Assert.Equal("Start.java is already there", window.CreateGuiForm(into, new NewGuiForm("Welcome", "GridLayoutManager", true, "Start")));
            Assert.False(File.Exists(Path.Combine(into, "Welcome.form")));
            Assert.Equal("1x is not a class name", window.CreateGuiForm(into, new NewGuiForm("Welcome", "GridLayoutManager", true, "1x")));

            // Unbound, on BorderLayout: the form alone.
            Assert.Null(window.CreateGuiForm(into, new NewGuiForm("Plain", "BorderLayout", false, string.Empty)));
            string plain = File.ReadAllText(Path.Combine(into, "Plain.form"));
            Assert.DoesNotContain("bind-to-class", plain, StringComparison.Ordinal);
            Assert.Contains("layout-manager=\"BorderLayout\"", plain, StringComparison.Ordinal);
            Assert.False(File.Exists(Path.Combine(into, "Plain.java")));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task AFieldNameIsWrittenIntoTheClassOnDiskOrItsOpenTabAndAMissingFieldIsMarked()
    {
        Write(java, "public class Main {\n    private JPanel panel1;\n}\n");
        EditorWindow window = await OpenAsync(Form);
        try
        {
            FormDesignerView designer = window.FormDesigner;
            FormInspector inspector = designer.Inspector;
            // results and runMe have no field in Main yet: marked in the tree and the inspector.
            Assert.Equal([("panel1", false), ("results", true), ("runMe", true)],
                designer.Tree.Rows.Where(r => r.Node.Binding is not null).Select(r => (r.Node.Binding!, r.Missing)));
            Choose(designer, "results");
            Assert.Equal("Main has no field results", inspector.FieldNoteShown);
            Assert.True(inspector.CreateFieldButton.IsEffectivelyVisible);
            Click(inspector.CreateFieldButton);
            Settle(window);
            Assert.Equal("import javax.swing.*;\n\npublic class Main {\n    private JPanel panel1;\n    private JTextField results;\n}\n", File.ReadAllText(java));
            Assert.Null(inspector.FieldNoteShown);
            Assert.False(designer.Tree.Rows.Single(r => r.Node.Binding == "results").Missing);

            // A field name typed: the class on disk takes the field.
            Choose(designer, "runMe");
            Assert.Equal(["Create Listener…", "Create Field runMe"], Headers(designer.MenuFor!(designer.Selected!)!));
            TextBox name = Assert.IsType<TextBox>(inspector.Field(FormInspector.FieldName));
            name.Text = "runButton";
            inspector.Commit(FormInspector.FieldName);
            Settle(window);
            Assert.Equal(Fields.Replace("runMe", "runButton", StringComparison.Ordinal), File.ReadAllText(java));
            Assert.Equal("Added private JButton runButton to Main (Main.java saved)", window.StatusText);
            Assert.All(designer.Tree.Rows, r => Assert.False(r.Missing));
            Assert.Equal(["Create Listener…", "Go to Field runButton"], Headers(designer.MenuFor!(designer.Selected!)!));

            // With the class open and a use of the field unsaved, a rename edits the tab as one undo step.
            window.OpenSource(java);
            TextDocument text = window.Editor.Document;
            int close = text.Snapshot.ToString().LastIndexOf('}');
            window.Editor.ApplyEdits([new TextEdit(close, 0, "\n    void go() {\n        runButton.doClick();\n    }\n")]);
            string unsaved = text.Snapshot.ToString();
            window.OpenSource(form);
            window.ChooseFormMode(FormViewMode.Design);
            Settle(window);
            Choose(designer, "runButton");
            name = Assert.IsType<TextBox>(inspector.Field(FormInspector.FieldName));
            name.Text = "runMe";
            inspector.Commit(FormInspector.FieldName);
            Settle(window);
            Assert.Equal(unsaved.Replace("runButton", "runMe", StringComparison.Ordinal), text.Snapshot.ToString());
            Assert.Equal(Fields.Replace("runMe", "runButton", StringComparison.Ordinal), File.ReadAllText(java));
            text.Undo();
            Assert.Equal(unsaved, text.Snapshot.ToString());
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task CreateListenerWritesL11sMouseAdapterInANewConstructorWithTheCaretInMouseClicked()
    {
        Write(java, Fields);
        EditorWindow window = await OpenAsync(Form);
        try
        {
            FormDesignerView designer = window.FormDesigner;
            Choose(designer, "runMe");
            Assert.Null(window.Actions.Registry.WhyNot(AppActions.CreateFormListener, window.Actions.Registry.Context()));
            Assert.Contains("MouseListener", FormBoundClass.ListenersOf("javax.swing.JButton").Select(l => l.Name));

            // The dialog: ActionListener chosen first; MouseListener's adapter ticks mouseClicked alone.
            FormListenerDialog dialog = new("JButton runMe", FormBoundClass.ListenersOf("javax.swing.JButton"));
            Assert.Equal("ActionListener", dialog.Chosen?.Listener.Name);
            Assert.True(dialog.Lambda.IsVisible);
            dialog.Listeners.SelectedItem = FormBoundClass.ListenerOf("javax.swing.JButton", "MouseListener");
            Assert.False(dialog.Lambda.IsVisible);
            Assert.Equal(["mouseClicked"], dialog.Chosen!.Methods);
            Assert.Equal(5, dialog.MethodBoxes.Count);

            Assert.Null(window.CreateFormListener(designer.Selected!, "MouseListener", ["mouseClicked"], false));
            Settle(window);
            Assert.Equal(java, window.SourcePath);
            TextDocument text = window.Editor.Document;
            Assert.Equal("""
                import javax.swing.*;
                import java.awt.event.MouseAdapter;
                import java.awt.event.MouseEvent;

                public class Main {
                    private JPanel panel1;
                    private JTextField results;
                    private JButton runMe;

                    public Main() {
                        runMe.addMouseListener(new MouseAdapter() {
                            @Override
                            public void mouseClicked(MouseEvent e) {
                                super.mouseClicked(e);
                            }
                        });
                    }
                }

                """, text.Snapshot.ToString());
            Assert.Equal(text.Snapshot.ToString().IndexOf("super.mouseClicked", StringComparison.Ordinal), window.Editor.Selections.Primary.Caret);
            Assert.Equal("Added runMe.addMouseListener(…) with a MouseAdapter to Main in a new constructor", window.StatusText);
            text.Undo();
            Assert.Equal(Fields, text.Snapshot.ToString());
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task FormMainBindsAnUnboundRootAsPanel1AndWritesL11sMain()
    {
        Write(java, "public class Main {\n}\n");
        string unbound = Form.Replace(" binding=\"panel1\"", string.Empty, StringComparison.Ordinal);
        EditorWindow window = await OpenAsync(unbound);
        try
        {
            TextDocument formText = window.Editor.Document;
            Assert.Equal("Form main() is for a class bound to a GUI form: open its .java file", window.Actions.Registry.WhyNot(AppActions.GenerateFormMain, window.Actions.Registry.Context()));
            window.OpenSource(java);
            Settle(window);
            Assert.Equal("Form ↗", window.FormClassButton.Content);
            Assert.True(window.FormClassButton.IsVisible);
            Assert.Null(window.Actions.Registry.WhyNot(AppActions.GenerateFormMain, window.Actions.Registry.Context()));

            Assert.Null(window.GenerateFormMain());
            Settle(window);
            Assert.Equal("""
                import javax.swing.*;

                public class Main {
                    private JPanel panel1;

                    public static void main(String[] args) {
                        JFrame frame = new JFrame("Main");
                        frame.setContentPane(new Main().panel1);
                        frame.setDefaultCloseOperation(JFrame.EXIT_ON_CLOSE);
                        frame.pack();
                        frame.setVisible(true);
                    }
                }

                """, window.Editor.Document.Snapshot.ToString());
            Assert.Equal(Form, formText.Snapshot.ToString());
            Assert.Equal("Bound the root of Main.form as panel1; Added private JPanel panel1 to Main; Generated main() in Main", window.StatusText);

            // Again: the main there is gone to, not written twice.
            string once = window.Editor.Document.Snapshot.ToString();
            Assert.Equal("Main has a main method already", window.GenerateFormMain());
            Assert.Equal(once, window.Editor.Document.Snapshot.ToString());
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task CustomCreateAddsTheCreateUIComponentsStub()
    {
        Write(java, Fields);
        EditorWindow window = await OpenAsync(Form);
        try
        {
            FormDesignerView designer = window.FormDesigner;
            Choose(designer, "results");
            Assert.IsType<FormDropDown>(designer.Inspector.Field(FormInspector.CustomCreate)).SelectedItem = "true";
            Settle(window);
            Assert.Contains("custom-create=\"true\"", window.Editor.Document.Snapshot.ToString(), StringComparison.Ordinal);
            Assert.Equal(Fields.Replace("    private JButton runMe;\n", "    private JButton runMe;\n\n    private void createUIComponents() {\n        // TODO: place custom component creation code here\n    }\n", StringComparison.Ordinal),
                File.ReadAllText(java));
            Assert.Equal("JTextField results is made by createUIComponents(): Added createUIComponents() to Main (Main.java saved)", window.StatusText);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ClassAndFormButtonsAndGoToDeclarationGoBetweenTheFormAndItsClass()
    {
        Write(java, Fields);
        EditorWindow window = await OpenAsync(Form);
        try
        {
            Assert.Equal("Class ↗", window.FormClassButton.Content);
            Click(window.FormClassButton);
            Settle(window);
            Assert.Equal(java, window.SourcePath);
            Assert.Equal("Form ↗", window.FormClassButton.Content);
            Assert.True(window.FormClassButton.IsVisible);
            Click(window.FormClassButton);
            Settle(window);
            Assert.Equal(form, window.SourcePath);

            void GoFrom(string at, int into)
            {
                window.OpenSource(form);
                window.ChooseFormMode(FormViewMode.Code);
                Settle(window);
                window.Editor.GoTo(window.Editor.Document.Snapshot.GetPosition(window.Editor.Document.Snapshot.ToString().IndexOf(at, StringComparison.Ordinal) + into));
                Assert.Null(window.Actions.Registry.Run(AppActions.GoToDeclaration, window.Actions.Registry.Context()));
                Settle(window);
            }

            GoFrom("bind-to-class=\"Main\"", 16);
            Assert.Equal(java, window.SourcePath);
            Assert.Equal(Fields.IndexOf("class Main", StringComparison.Ordinal) + 6, window.Editor.Selections.Primary.Caret);
            GoFrom("binding=\"runMe\"", 10);
            Assert.Equal(java, window.SourcePath);
            Assert.Equal(Fields.IndexOf("runMe;", StringComparison.Ordinal), window.Editor.Selections.Primary.Caret);
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>The window on the folder (trusted first, so no banner moves what is measured), a form shown in Design
    /// where one is given.</summary>
    private async Task<EditorWindow> OpenAsync(string? text)
    {
        if (text is not null)
        {
            Write(form, text);
        }
        trusted = WorkspaceTrust.FolderToTrust(root) ?? root;
        WorkspaceTrust.Trust(root);
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Width = 1400;
        window.Height = 800;
        window.FormPreviews.Connect = _ => (stub, null);
        window.Show();
        await window.OpenWorkspaceAsync(root, TestContext.Current.CancellationToken);
        Settle(window);
        if (text is not null)
        {
            window.OpenSource(form);
            Settle(window);
            window.ChooseFormMode(FormViewMode.Design);
            Settle(window);
            Assert.True(window.FormDesignShown);
        }
        return window;
    }

    private static void Choose(FormDesignerView designer, string binding)
    {
        designer.Tree.List.SelectedItem = designer.Tree.Rows.First(r => r.Node.Binding == binding);
        Dispatcher.UIThread.RunJobs();
    }

    private static IReadOnlyList<string> Headers(IEnumerable<Control> items) => [.. items.OfType<MenuItem>().Select(i => (string)i.Header!)];

    private static IReadOnlyList<Control> Sub(IEnumerable<Control> items, string header) =>
        [.. ((IEnumerable<object>)items.OfType<MenuItem>().Single(i => (string?)i.Header == header).ItemsSource!).OfType<Control>()];

    private static void Click(Control control) => control.RaiseEvent(new RoutedEventArgs(control is MenuItem ? MenuItem.ClickEvent : Button.ClickEvent));

    private static void Settle(EditorWindow window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }

    private void Write(string path, string text)
    {
        path = Path.Combine(root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    /// <summary>A form previewer that draws a blank 200 × 120 frame of each text at once.</summary>
    private sealed class StubTransport : IPreviewTransport<FormPreviewRequest>
    {
        public event EventHandler<PreviewReply>? Replied;

        public event EventHandler<string>? Ended;

        public void Send(FormPreviewRequest request)
        {
            using SKBitmap bitmap = new((int)Math.Ceiling(200 * request.Scale), (int)Math.Ceiling(120 * request.Scale));
            bitmap.Erase(SKColors.White);
            using SKData png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
            Replied?.Invoke(this, new PreviewReply { Kind = PreviewKinds.Frame, Sequence = request.Sequence, Scale = request.Scale, Png = png.ToArray(), Elements = [] });
        }

        public void Dispose() => Ended?.Invoke(this, "disposed");
    }
}
