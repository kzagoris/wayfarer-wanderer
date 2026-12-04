using Passenger.Text;
using WayfarerWanderer.App.Forms;
using WayfarerWanderer.App.Fxml;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>The bridge between a Swing form and its bound class (Step 5 of the Swing form designer), as pure edits of the
/// class's text, each checked against what IntelliJ writes in CS121 L11: a field name as <c>private JButton runMe;</c>
/// with <c>import javax.swing.*;</c>, renamed with its uses; Create Listener's <c>MouseAdapter</c> in a constructor made
/// for it, an <c>ActionListener</c> as an anonymous class or a lambda; Form main()'s five lines; custom create's
/// <c>createUIComponents()</c>; the compiler's unused-field warning left unsaid for a bound field; and what an
/// attribute of the form names in the class.</summary>
public sealed class FormBoundClassTests
{
    /// <summary>The class New GUI Form makes for L11's <c>Main</c>.</summary>
    private const string Made = "public class Main {\n}\n";

    /// <summary>L11's <c>Main.java</c> once the fields, Form main() and Create Listener are done, as its screenshot shows.</summary>
    private const string Lecture = """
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

            public static void main(String[] args) {
                JFrame frame = new JFrame("Main");
                frame.setContentPane(new Main().panel1);
                frame.setDefaultCloseOperation(JFrame.EXIT_ON_CLOSE);
                frame.pack();
                frame.setVisible(true);
            }
        }

        """;

    private static readonly FormListener Mouse = FormBoundClass.ListenerOf("javax.swing.JButton", "MouseListener")!;
    private static readonly FormListener Action = FormBoundClass.ListenerOf("javax.swing.JButton", "ActionListener")!;

    [Fact]
    public void FormMainInTheNewClassBindsThePanelAndWritesIntelliJsFiveLines()
    {
        FxmlControllerEdit edit = FormBoundClass.FormMain(Made, "Main", "panel1", "javax.swing.JPanel", "\n")!;
        string after = Applied(Made, edit);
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

            """, after);
        Assert.True(edit.Added);
        Assert.Single(edit.Edits);
        Assert.Equal("main(String[] args)", after[edit.Caret..(edit.Caret + 19)]);
        Assert.Equal("Added private JPanel panel1 to Main; Generated main() in Main", edit.Words);

        // A second time it goes to the one there.
        FxmlControllerEdit again = FormBoundClass.FormMain(after, "Main", "panel1", "javax.swing.JPanel", "\n")!;
        Assert.False(again.Added);
        Assert.Empty(again.Edits);
        Assert.Equal("Main has a main method already", again.Words);
    }

    [Fact]
    public void L11FromTheNewClassToCreateListenerIsTheLecturesMainJava()
    {
        string text = Applied(Made, FormBoundClass.FormMain(Made, "Main", "panel1", "javax.swing.JPanel", "\n")!);
        // Field names typed in the Property editor, in turn.
        FxmlControllerEdit results = FormBoundClass.EnsureField(text, "Main", "javax.swing.JTextField", "results", "\n")!;
        Assert.Equal("Added private JTextField results to Main", results.Words);
        // javax.swing.* is there already: the field alone.
        Assert.Single(results.Edits);
        text = Applied(text, results);
        text = Applied(text, FormBoundClass.EnsureField(text, "Main", "javax.swing.JButton", "runMe", "\n")!);

        // Create Listener › MouseListener › mouseClicked.
        FxmlControllerEdit listener = FormBoundClass.CreateListener(text, "Main", "runMe", "javax.swing.JButton", Mouse, ["mouseClicked"], lambda: false, "\n")!;
        string after = Applied(text, listener);
        Assert.Equal(Lecture, after);
        // The caret in mouseClicked's body, before its super call.
        Assert.StartsWith("super.mouseClicked(e);", after[listener.Caret..], StringComparison.Ordinal);
        Assert.Equal("Added runMe.addMouseListener(…) with a MouseAdapter to Main in a new constructor", listener.Words);
    }

    [Fact]
    public void AFieldIsImportedAsTheClassImportsSwing()
    {
        // Swing's classes named one by one: the new one by name too, sorted in.
        string named = "package app;\n\nimport javax.swing.JButton;\nimport javax.swing.JPanel;\n\npublic class Login {\n    private JPanel contentPane;\n}\n";
        string after = Applied(named, FormBoundClass.EnsureField(named, "Login", "javax.swing.JLabel", "userLabel", "\n")!);
        Assert.Equal("package app;\n\nimport javax.swing.JButton;\nimport javax.swing.JLabel;\nimport javax.swing.JPanel;\n\npublic class Login {\n    private JPanel contentPane;\n    private JLabel userLabel;\n}\n", after);

        // Swing imported whole, and the class's own package: nothing to import.
        string whole = "package app;\n\nimport javax.swing.*;\n\npublic class Login {\n    public Login() {\n    }\n}\n";
        Assert.Equal("package app;\n\nimport javax.swing.*;\n\npublic class Login {\n    private JPasswordField password;\n\n    public Login() {\n    }\n}\n",
            Applied(whole, FormBoundClass.EnsureField(whole, "Login", "javax.swing.JPasswordField", "password", "\n")!));
        Assert.Equal("package app;\n\nimport javax.swing.*;\n\npublic class Login {\n    private Gauge gauge;\n\n    public Login() {\n    }\n}\n",
            Applied(whole, FormBoundClass.EnsureField(whole, "Login", "app.Gauge", "gauge", "\n")!));

        // A field there already is left as it is, the caret on its name.
        FxmlControllerEdit there = FormBoundClass.EnsureField(Lecture, "Main", "javax.swing.JButton", "runMe", "\n")!;
        Assert.False(there.Added);
        Assert.Equal("runMe", Lecture.Substring(there.Caret, 5));

        // CRLF and tabs are the file's own.
        string windows = "public class Main {\r\n\tprivate JPanel panel1;\r\n}\r\n";
        Assert.Equal("import javax.swing.*;\r\n\r\npublic class Main {\r\n\tprivate JPanel panel1;\r\n\tprivate JButton ok;\r\n}\r\n",
            Applied(windows, FormBoundClass.EnsureField(windows, "Main", "javax.swing.JButton", "ok", "\r\n")!));

        // Another class named in the text is never edited.
        Assert.Null(FormBoundClass.EnsureField("public class Helper {\n}\n", "Main", "javax.swing.JButton", "ok", "\n"));
    }

    [Fact]
    public void RenamingAFieldNameRenamesTheFieldAndItsUsesElseAddsTheNewOne()
    {
        string text = """
            import javax.swing.*;

            public class Main {
                private JTextField results;
                private JButton runMe;

                public Main() {
                    runMe.addActionListener(e -> results.setText("runMe"));
                    this.runMe.setEnabled(true);
                }
            }

            """;
        FxmlControllerEdit renamed = FormBoundClass.RenameField(text, "Main", "javax.swing.JButton", "runMe", "convert", "\n")!;
        Assert.Equal(text.Replace("runMe;", "convert;", StringComparison.Ordinal)
            .Replace("runMe.add", "convert.add", StringComparison.Ordinal)
            .Replace("this.runMe", "this.convert", StringComparison.Ordinal), Applied(text, renamed));
        Assert.Equal("Renamed Main.runMe to convert (3 places)", renamed.Words);

        // No field of the old name: the new one is added.
        FxmlControllerEdit added = FormBoundClass.RenameField(text, "Main", "javax.swing.JLabel", "label1", "status", "\n")!;
        Assert.Contains("    private JButton runMe;\n    private JLabel status;\n", Applied(text, added), StringComparison.Ordinal);

        // A use that cannot be told apart keeps the class as it is, saying why.
        string shadowed = text.Replace("this.runMe.setEnabled(true);", "JButton convert = runMe;", StringComparison.Ordinal);
        FxmlControllerEdit refused = FormBoundClass.RenameField(shadowed, "Main", "javax.swing.JButton", "runMe", "convert", "\n")!;
        Assert.False(refused.Added);
        Assert.Empty(refused.Edits);
    }

    [Fact]
    public void AnActionListenerIsAnAnonymousClassOrALambdaInTheConstructorThere()
    {
        string text = """
            package app;

            import javax.swing.*;

            public class CounterGUI {
                private JPanel contentPane;
                private JButton plusButton;

                public CounterGUI() {
                    contentPane.setOpaque(true);
                }
            }

            """;
        FxmlControllerEdit anonymous = FormBoundClass.CreateListener(text, "CounterGUI", "plusButton", "javax.swing.JButton", Action, ["actionPerformed"], lambda: false, "\n")!;
        string after = Applied(text, anonymous);
        Assert.Equal("""
            package app;

            import javax.swing.*;
            import java.awt.event.ActionEvent;
            import java.awt.event.ActionListener;

            public class CounterGUI {
                private JPanel contentPane;
                private JButton plusButton;

                public CounterGUI() {
                    contentPane.setOpaque(true);
                    plusButton.addActionListener(new ActionListener() {
                        @Override
                        public void actionPerformed(ActionEvent e) {
                            ‸
                        }
                    });
                }
            }

            """.Replace("‸", string.Empty, StringComparison.Ordinal), after);
        // The caret on the method's empty line.
        Assert.Equal("                ", after[(after.LastIndexOf('\n', anonymous.Caret - 1) + 1)..anonymous.Caret]);
        Assert.Equal('\n', after[anonymous.Caret]);
        Assert.Equal("Added plusButton.addActionListener(…) with an anonymous ActionListener to CounterGUI", anonymous.Words);

        // As L12's solutions write it: a lambda, which needs no import.
        FxmlControllerEdit lambda = FormBoundClass.CreateListener(text, "CounterGUI", "plusButton", "javax.swing.JButton", Action, ["actionPerformed"], lambda: true, "\n")!;
        string written = Applied(text, lambda);
        Assert.Equal(text.Replace("        contentPane.setOpaque(true);\n", "        contentPane.setOpaque(true);\n        plusButton.addActionListener(e -> {\n            \n        });\n", StringComparison.Ordinal), written);
        Assert.Equal("            ", written[(written.LastIndexOf('\n', lambda.Caret - 1) + 1)..lambda.Caret]);
        Assert.Equal("Added plusButton.addActionListener(…) with a lambda to CounterGUI", lambda.Words);
    }

    [Fact]
    public void AnAdapterWritesTheMethodsChosenAndAnInterfaceWithoutOneWritesThemAll()
    {
        string text = "import javax.swing.*;\nimport java.awt.event.*;\n\npublic class Main {\n    private JTextField results;\n\n    public Main() {}\n}\n";
        FormListener key = FormBoundClass.ListenerOf("javax.swing.JTextField", "KeyListener")!;
        string after = Applied(text, FormBoundClass.CreateListener(text, "Main", "results", "javax.swing.JTextField", key, ["keyPressed", "keyReleased"], lambda: false, "\n")!);
        Assert.Equal("""
            import javax.swing.*;
            import java.awt.event.*;

            public class Main {
                private JTextField results;

                public Main() {
                    results.addKeyListener(new KeyAdapter() {
                        @Override
                        public void keyPressed(KeyEvent e) {
                            super.keyPressed(e);
                        }

                        @Override
                        public void keyReleased(KeyEvent e) {
                            super.keyReleased(e);
                        }
                    });
                }
            }

            """, after);

        FormListener document = FormBoundClass.ListenerOf("javax.swing.JTextField", "DocumentListener")!;
        string all = Applied(text, FormBoundClass.CreateListener(text, "Main", "results", "javax.swing.JTextField", document, ["removeUpdate"], lambda: false, "\n")!);
        Assert.Contains("import javax.swing.event.DocumentEvent;\nimport javax.swing.event.DocumentListener;\nimport java.awt.event.*;\n", all, StringComparison.Ordinal);
        Assert.Contains("        results.getDocument().addDocumentListener(new DocumentListener() {\n", all, StringComparison.Ordinal);
        Assert.Equal(3, all.Split("@Override").Length - 1);
        Assert.Contains("public void changedUpdate(DocumentEvent e) {\n                \n            }\n        });", all, StringComparison.Ordinal);
    }

    [Fact]
    public void TheListenersOfAClassAreItsOwnAndEveryComponentsByName()
    {
        Assert.Equal(["ActionListener", "AncestorListener", "ChangeListener", "ComponentListener", "FocusListener", "ItemListener", "KeyListener",
            "MouseListener", "MouseMotionListener", "MouseWheelListener", "PropertyChangeListener"],
            FormBoundClass.ListenersOf("javax.swing.JButton").Select(l => l.Name));
        Assert.Contains(FormBoundClass.ListenersOf("javax.swing.JList"), l => l.Name == "ListSelectionListener");
        Assert.Contains(FormBoundClass.ListenersOf("javax.swing.JTree"), l => l.Name == "TreeSelectionListener");
        Assert.Contains(FormBoundClass.ListenersOf("javax.swing.JPanel"), l => l.Name == "ContainerListener");
        Assert.DoesNotContain(FormBoundClass.ListenersOf("javax.swing.JLabel"), l => l.Name == "ActionListener");
        Assert.Equal("java.awt.event.MouseAdapter", Mouse.Adapter);
        Assert.False(Mouse.TakesLambda);
        Assert.True(Action.TakesLambda);
    }

    [Fact]
    public void CustomCreateAddsIntelliJsCreateUIComponentsOnce()
    {
        string text = "public class Main {\n    private JPanel panel1;\n}\n";
        FxmlControllerEdit edit = FormBoundClass.EnsureCreateUIComponents(text, "Main", "\n")!;
        string after = Applied(text, edit);
        Assert.Equal("public class Main {\n    private JPanel panel1;\n\n    private void createUIComponents() {\n        // TODO: place custom component creation code here\n    }\n}\n", after);
        Assert.Equal("Added createUIComponents() to Main", edit.Words);
        FxmlControllerEdit again = FormBoundClass.EnsureCreateUIComponents(after, "Main", "\n")!;
        Assert.False(again.Added);
        Assert.Equal("createUIComponents() is in Main", again.Words);
    }

    [Fact]
    public void TheUnusedFieldWarningOfABoundFieldIsLeftUnsaid()
    {
        JvmDiagnostic results = Warning("The value of the field Main.results is not used");
        JvmDiagnostic other = Warning("The value of the field Main.counter is not used");
        JvmDiagnostic local = Warning("The value of the local variable x is not used");
        HashSet<string> bound = ["panel1", "results", "runMe"];
        Assert.True(FormBoundClass.IsUnusedBoundField(results, "Main", bound));
        Assert.False(FormBoundClass.IsUnusedBoundField(results, "Other", bound));
        Assert.Equal([other, local], FormBoundClass.WithoutUnusedBound([results, other, local], "Main", bound));
        Assert.Equal("results", FormBoundClass.UnusedFieldNamed(results));
        Assert.Null(FormBoundClass.UnusedFieldNamed(local));

        static JvmDiagnostic Warning(string message) => new("/p/Main.java", 3, 21, 3, 28, JvmDiagnosticSeverity.Warning, message, "570425421", "Java");
    }

    [Fact]
    public void ReviewRegressionChecksOnConstructorsShadowingOverloadsImportsAndEntities()
    {
        // 1. Same-line trailing method after field: field & constructor insert after ';', not inside method body.
        string sameLine = "import javax.swing.*;\npublic class Main {\n    private JButton runMe; void setup() {\n    }\n}\n";
        string withField = Applied(sameLine, FormBoundClass.EnsureField(sameLine, "Main", "javax.swing.JLabel", "title", "\n")!);
        Assert.Contains("private JButton runMe;\n    private JLabel title;\n void setup()", withField, StringComparison.Ordinal);
        string withCtor = Applied(sameLine, FormBoundClass.CreateListener(sameLine, "Main", "runMe", "javax.swing.JButton", Action, ["actionPerformed"], lambda: true, "\n")!);
        Assert.Contains("private JButton runMe;\n\n    public Main() {", withCtor, StringComparison.Ordinal);

        // 2. RenameField refuses destination collision instead of silently reusing an existing field.
        string twoFields = "import javax.swing.*;\npublic class Main {\n    private JButton oldBtn;\n    private JButton existingBtn;\n}\n";
        FxmlControllerEdit collision = FormBoundClass.RenameField(twoFields, "Main", "javax.swing.JButton", "oldBtn", "existingBtn", "\n")!;
        Assert.False(collision.Added);
        Assert.Contains("already declares field existingBtn", collision.Words, StringComparison.Ordinal);

        // 3. FormMain refuses a class with only parameterized constructors, and handles explicit import clash with wildcard.
        string paramOnly = "import javax.swing.*;\npublic class Main {\n    private JPanel panel1;\n    public Main(int x) {}\n}\n";
        FxmlControllerEdit noNoArg = FormBoundClass.FormMain(paramOnly, "Main", "panel1", "javax.swing.JPanel", "\n")!;
        Assert.False(noNoArg.Added);
        Assert.Contains("no-arg constructor", noNoArg.Words, StringComparison.Ordinal);

        string clash = "import app.JFrame;\nimport javax.swing.*;\npublic class Main {\n    private JPanel panel1;\n}\n";
        string mainClash = Applied(clash, FormBoundClass.FormMain(clash, "Main", "panel1", "javax.swing.JPanel", "\n")!);
        Assert.Contains("javax.swing.JFrame frame = new javax.swing.JFrame(\"Main\");", mainClash, StringComparison.Ordinal);

        // 4. CreateListener skips void Main(), prefers 0-arg constructor, qualifies shadowed field and avoids shadowed lambda param.
        string ctors = "import javax.swing.*;\npublic class Main {\n    private JButton runMe;\n    void Main() {}\n    public Main(JButton runMe, int e) {}\n    public Main() {}\n}\n";
        string inNoArg = Applied(ctors, FormBoundClass.CreateListener(ctors, "Main", "runMe", "javax.swing.JButton", Action, ["actionPerformed"], lambda: true, "\n")!);
        Assert.Contains("public Main() {\n        runMe.addActionListener(e -> {", inNoArg, StringComparison.Ordinal);

        string shadowed = "import javax.swing.*;\npublic class Main {\n    private JButton runMe;\n    public Main(JButton runMe, int e) {}\n}\n";
        string inShadowed = Applied(shadowed, FormBoundClass.CreateListener(shadowed, "Main", "runMe", "javax.swing.JButton", Action, ["actionPerformed"], lambda: true, "\n")!);
        Assert.Contains("this.runMe.addActionListener(ev -> {", inShadowed, StringComparison.Ordinal);

        // 5. Overloads main(int) and createUIComponents(int) do not suppress generated methods.
        string overloaded = "import javax.swing.*;\npublic class Main {\n    private JPanel panel1;\n    static void main() {}\n    private void createUIComponents(int x) {}\n}\n";
        Assert.True(FormBoundClass.FormMain(overloaded, "Main", "panel1", "javax.swing.JPanel", "\n")!.Added);
        Assert.True(FormBoundClass.EnsureCreateUIComponents(overloaded, "Main", "\n")!.Added);

        // 6. XML-escaped binding identifier in ReferenceAt decodes cleanly.
        string escapedForm = "<form bind-to-class=\"Main\"><component id=\"1\" class=\"javax.swing.JButton\" binding=\"run&#77;e\"/></form>";
        int at = escapedForm.IndexOf("run&#77;e", StringComparison.Ordinal) + 2;
        FormReference? reference = FormBoundClass.ReferenceAt(escapedForm, at);
        Assert.NotNull(reference);
        Assert.Equal("runMe", reference!.Name);
    }

    [Fact]
    public void BindToClassAndBindingNameTheClassAndAField()
    {
        string form = FormDocumentModelTests.Main;
        int bind = form.IndexOf("bind-to-class=\"Main\"", StringComparison.Ordinal);
        FormReference type = FormBoundClass.ReferenceAt(form, bind + 16)!;
        Assert.Equal((FormReferenceKind.Class, "Main"), (type.Kind, type.Name));
        Assert.Equal("Main", form.Substring(type.Range.Start, type.Range.Length));

        int field = form.IndexOf("binding=\"runMe\"", StringComparison.Ordinal);
        FormReference runMe = FormBoundClass.ReferenceAt(form, field + 2)!;
        Assert.Equal((FormReferenceKind.Field, "runMe"), (runMe.Kind, runMe.Name));
        Assert.Equal("runMe", form.Substring(runMe.Range.Start, runMe.Range.Length));
        Assert.Null(FormBoundClass.ReferenceAt(form, form.IndexOf("class=\"javax.swing.JButton\"", StringComparison.Ordinal) + 3));
    }

    [Fact]
    public void ANewFormIsIntelliJsRootPanelWithTheBaseLayoutManager()
    {
        Assert.Equal("""
            <?xml version="1.0" encoding="UTF-8"?>
            <form xmlns="http://www.intellij.com/uidesigner/form/" version="1" bind-to-class="app.Main">
              <grid id="27dc6" layout-manager="GridLayoutManager" row-count="1" column-count="1" same-size-horizontally="false" same-size-vertically="false" hgap="-1" vgap="-1">
                <margin top="0" left="0" bottom="0" right="0"/>
                <constraints>
                  <xy x="20" y="20" width="500" height="400"/>
                </constraints>
                <properties/>
                <border type="none"/>
                <children/>
              </grid>
            </form>

            """, FormTextEdits.NewForm("app.Main", FormCatalog.GridLayoutManager, "27dc6"));
        string border = FormTextEdits.NewForm(null, FormCatalog.BorderLayout, "10001");
        Assert.Contains("<form xmlns=\"http://www.intellij.com/uidesigner/form/\" version=\"1\">\n", border, StringComparison.Ordinal);
        Assert.Contains("<grid id=\"10001\" layout-manager=\"BorderLayout\" hgap=\"0\" vgap=\"0\">\n    <constraints>", border, StringComparison.Ordinal);
        FormDocumentModel read = FormDocumentModel.Parse(border);
        Assert.Equal(FormCatalog.BorderLayout, read.Root?.LayoutManager);
        Assert.Null(read.BindToClass);
    }

    private static string Applied(string text, FxmlControllerEdit edit) => FormBoundClass.Applied(text, edit.Edits);
}
