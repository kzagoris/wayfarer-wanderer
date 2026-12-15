using System.Buffers.Binary;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Passenger.Core;
using Passenger.Text;
using SkiaSharp;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Designer;
using WayfarerWanderer.App.Forms;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>CS121's Swing lectures done in Wayfarer alone, end to end (Step 6 of the Swing form designer): a new IntelliJ
/// project, New GUI Form, Palette drops on the canvas at points of the boxes the <b>real</b> form previewer drew, field
/// names and properties in the Property editor (each writing the bound class), Create Listener, Code › Generate › Form
/// main(), Save All, then the real build (javac and the form compiler) and the program run headless by a probe that
/// clicks its buttons. L11's Hello World, L11-lab's hand-written Swing, L12's Login form, and Exercises 1–3 of L12 and its
/// lab (CounterGUI, GreetApp, TempConverter). Each drawing is checked as a picture (its PNG's size, painted content) and
/// as boxes, and the boxes the previewer drew are the bounds the program lays its components out at. Skipped where the
/// form previewer or compiler is not staged, or no JDK 17 or later is here. Set <c>WAYFARER_LECTURE_PICTURES</c> to a
/// folder to keep the previewer's last drawing of each form there.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed class FormLectureWalkthroughTests
{
    /// <summary>Runs all five CS121 Swing lecture walkthroughs (L11 Hello World, L12 Login, CounterGUI, GreetApp,
    /// TempConverter) in one shared window, project, previewer JVM, build pass, and headless probe JVM.</summary>
    [AvaloniaFact]
    public async Task AllSwingLectureWalkthroughsDesignBuildAndRun()
    {
        await using Lecture lecture = await Lecture.StartAsync("SwingLectures");

        Dictionary<string, Rect> l11Boxes = await DesignL11HelloWorldAsync(lecture);
        Dictionary<string, Rect> loginBoxes = await DesignL12LoginFormAsync(lecture);
        Dictionary<string, Rect> counterBoxes = await DesignL12CounterGuiAsync(lecture);
        Dictionary<string, Rect> greetBoxes = await DesignL12GreetAppAsync(lecture);
        (PreviewReply drawnTemp, Dictionary<string, Rect> tempBoxes) = await DesignL12TempConverterAsync(lecture);

        lecture.WriteProbe("AllLecturesProbe", """
                System.out.println("=== L11 ===");
                {
                    Main main = new Main();
                    JPanel panel1 = (JPanel) Probe.field(main, "panel1");
                    JTextField results = (JTextField) Probe.field(main, "results");
                    JButton runMe = (JButton) Probe.field(main, "runMe");
                    Probe.boxes(panel1, 500, 400, main, "results", "runMe");
                    System.out.println("before [" + results.getText() + "]");
                    Probe.click(runMe);
                    System.out.println("runMe " + runMe.getText());
                    System.out.println("results " + results.getText());
                    System.out.println("layout " + panel1.getLayout().getClass().getName());
                }
                System.out.println("=== LOGIN ===");
                {
                    LoginForm form = new LoginForm();
                    JPanel panel = (JPanel) Probe.field(form, "panel");
                    JTextField user = (JTextField) Probe.field(form, "usernameField");
                    JPasswordField password = (JPasswordField) Probe.field(form, "passwordField");
                    JButton login = (JButton) Probe.field(form, "loginButton");
                    JButton reset = (JButton) Probe.field(form, "resetButton");
                    Probe.boxes(panel, 500, 400, form, "usernameField", "passwordField", "loginButton", "resetButton");
                    System.out.println("cells " + Probe.cell(user) + " " + Probe.cell(password) + " " + Probe.cell(login) + " " + Probe.cell(reset));
                    System.out.println("echo " + (password.getEchoChar() != 0));
                    user.setText("admin");
                    password.setText("1234");
                    System.out.println("check " + LoginForm.check(user.getText(), new String(password.getPassword())));
                    System.out.println("wrong " + LoginForm.check("admin", "0000"));
                    try {
                        login.doClick();
                    } catch (java.awt.HeadlessException dialog) {
                        System.out.println("login shows a dialog");
                    }
                    reset.doClick();
                    System.out.println("reset [" + user.getText() + "][" + new String(password.getPassword()) + "]");
                }
                System.out.println("=== COUNTER ===");
                {
                    CounterGUI gui = new CounterGUI();
                    JPanel contentPane = (JPanel) Probe.field(gui, "contentPane");
                    JLabel display = (JLabel) Probe.field(gui, "displayLabel");
                    JButton plus = (JButton) Probe.field(gui, "plusButton");
                    JButton minus = (JButton) Probe.field(gui, "minusButton");
                    JButton reset = (JButton) Probe.field(gui, "resetButton");
                    Probe.boxes(contentPane, 500, 400, gui, "displayLabel", "plusButton", "minusButton", "resetButton");
                    System.out.println("start " + display.getText());
                    plus.doClick();
                    plus.doClick();
                    plus.doClick();
                    System.out.println("plus " + display.getText());
                    minus.doClick();
                    System.out.println("minus " + display.getText());
                    reset.doClick();
                    System.out.println("reset " + display.getText());
                    minus.doClick();
                    System.out.println("below " + display.getText());
                }
                System.out.println("=== GREET ===");
                {
                    GreetApp app = new GreetApp();
                    JPanel contentPane = (JPanel) Probe.field(app, "contentPane");
                    JTextField name = (JTextField) Probe.field(app, "nameField");
                    JButton greet = (JButton) Probe.field(app, "greetBtn");
                    JButton clear = (JButton) Probe.field(app, "clearBtn");
                    JLabel message = (JLabel) Probe.field(app, "messageLabel");
                    Probe.boxes(contentPane, 500, 400, app, "nameField", "greetBtn", "clearBtn", "messageLabel");
                    System.out.println("start [" + message.getText() + "] " + greet.getText() + " " + clear.getText());
                    name.setText("  Μαρία ");
                    greet.doClick();
                    System.out.println("greet " + message.getText());
                    clear.doClick();
                    System.out.println("clear [" + name.getText() + "][" + message.getText() + "]");
                    name.setText("Νίκος");
                    name.postActionEvent();
                    System.out.println("enter " + message.getText());
                    name.setText("");
                    greet.doClick();
                    System.out.println("empty [" + message.getText() + "]");
                }
                System.out.println("=== TEMP ===");
                {
                    TempConverter converter = new TempConverter();
                    JPanel contentPane = (JPanel) Probe.field(converter, "contentPane");
                    JTextField input = (JTextField) Probe.field(converter, "inputField");
                    JComboBox<?> direction = (JComboBox<?>) Probe.field(converter, "directionBox");
                    JButton convert = (JButton) Probe.field(converter, "convertBtn");
                    JLabel result = (JLabel) Probe.field(converter, "resultLabel");
                    Probe.boxes(contentPane, 500, 400, converter, "inputField", "directionBox", "convertBtn", "resultLabel");
                    System.out.println("items " + direction.getItemCount() + " " + direction.getItemAt(0) + " | " + direction.getItemAt(1));
                    System.out.println("start " + result.getText() + "|" + convert.getText());
                    input.setText("100");
                    direction.setSelectedIndex(0);
                    convert.doClick();
                    System.out.println("c2f " + result.getText());
                    input.setText("32");
                    direction.setSelectedIndex(1);
                    convert.doClick();
                    System.out.println("f2c " + result.getText());
                    input.setText("abc");
                    try {
                        convert.doClick();
                        System.out.println("invalid no-dialog");
                    } catch (java.awt.HeadlessException ex) {
                        boolean dialog = false;
                        for (StackTraceElement frame : ex.getStackTrace()) {
                            if (frame.getClassName().equals("javax.swing.JOptionPane")) {
                                dialog = true;
                                break;
                            }
                        }
                        System.out.println("invalid dialog " + dialog);
                    }
                }
                """);

        // Build Project in the window once over all five forms: compiles Java + forms, copies the form runtime,
        // restarts the previewer on the built classes, and redraws the open TempConverter form identically.
        await lecture.BuildInWindowAsync(boxes: 5);
        Assert.Equal(drawnTemp.Elements, lecture.Last!.Elements);
        Assert.True(File.Exists(Path.Combine(lecture.Output(), "com", "intellij", "uiDesigner", "core", "GridLayoutManager.class")), "the form runtime was not copied");

        (int exit, IReadOnlyList<string> allSaid) = await lecture.RunAsync("AllLecturesProbe");
        Assert.True(exit == 0, string.Join("\n", allSaid));
        Assert.DoesNotContain(allSaid, line => line.Contains("Exception", StringComparison.Ordinal));

        IReadOnlyList<string> l11 = Section(allSaid, "L11");
        Assert.Contains("before []", l11);
        Assert.Contains("runMe Run Me", l11);
        Assert.Contains("results Hello World", l11);
        Assert.Contains("layout com.intellij.uiDesigner.core.GridLayoutManager", l11);
        Lecture.AssertLaidOutAsDrawn(l11, l11Boxes);

        IReadOnlyList<string> login = Section(allSaid, "LOGIN");
        Assert.Contains("cells 0,1 1,1 2,0 2,1", login);
        Assert.Contains("echo true", login);
        Assert.Contains("check Επιτυχής σύνδεση", login);
        Assert.Contains("wrong Αποτυχία σύνδεσης", login);
        Assert.Contains("login shows a dialog", login);
        Assert.Contains("reset [][]", login);
        Lecture.AssertLaidOutAsDrawn(login, loginBoxes);

        IReadOnlyList<string> counter = Section(allSaid, "COUNTER");
        Assert.Equal(["start 0", "plus 3", "minus 2", "reset 0", "below -1"], counter.Where(l => !l.StartsWith("box ", StringComparison.Ordinal)));
        Lecture.AssertLaidOutAsDrawn(counter, counterBoxes);

        IReadOnlyList<string> greet = Section(allSaid, "GREET");
        Assert.Equal(["start [ ] Χαιρετισμός Καθαρισμός", "greet Γεια σου, Μαρία!", "clear [][ ]", "enter Γεια σου, Νίκος!", "empty [ ]"],
            greet.Where(l => !l.StartsWith("box ", StringComparison.Ordinal)));
        Lecture.AssertLaidOutAsDrawn(greet, greetBoxes);

        IReadOnlyList<string> temp = Section(allSaid, "TEMP");
        Assert.Equal(["items 2 Celsius → Fahrenheit | Fahrenheit → Celsius", "start Αποτέλεσμα: |Μετατροπή", "c2f 100.00 °C = 212.00 °F", "f2c 32.00 °F = 0.00 °C", "invalid dialog true"],
            temp.Where(l => !l.StartsWith("box ", StringComparison.Ordinal)));
        Lecture.AssertLaidOutAsDrawn(temp, tempBoxes);
    }

    private static IReadOnlyList<string> Section(IReadOnlyList<string> all, string name)
    {
        string header = $"=== {name} ===";
        int start = -1;
        for (int i = 0; i < all.Count; i++)
        {
            if (all[i] == header)
            {
                start = i + 1;
                break;
            }
        }
        Assert.True(start >= 0, $"Missing probe section {header}");
        List<string> lines = [];
        for (int i = start; i < all.Count && !all[i].StartsWith("=== ", StringComparison.Ordinal); i++)
        {
            lines.Add(all[i]);
        }
        return lines;
    }

    /// <summary>L11 "Hello World": Main.form with a JTextField <c>results</c> and a JButton <c>runMe</c> ("Run Me"), a
    /// MouseListener's <c>mouseClicked</c> setting "Hello World", and Form main(); the class reads as the slides show it.</summary>
    private static async Task<Dictionary<string, Rect>> DesignL11HelloWorldAsync(Lecture lecture)
    {
        FormDesignerView designer = lecture.Designer;

        // Right-click src › New › Swing UI Designer › GUI Form "Main": the form opens in Design, its empty panel drawn.
        await lecture.NewFormAsync("Main");
        Assert.Equal("public class Main {\n}\n", lecture.Read("Main.java"));
        PreviewReply empty = lecture.Last!;
        Assert.Equal(new Rect(0, 0, 500, 400), Lecture.Rect(Assert.Single(empty.Elements!)));

        // "Run Application": Code › Generate › Form main() in Main.java binds the root as panel1 first.
        lecture.OpenJava("Main.java");
        Assert.Null(lecture.Window.GenerateFormMain());
        Assert.StartsWith("Bound the root of Main.form as panel1; Added private JPanel panel1 to Main; Generated main() in Main", lecture.Window.StatusText, StringComparison.Ordinal);
        await lecture.OpenFormAsync("Main.form", boxes: 1);
        Assert.Equal("panel1", designer.Model!.Root!.Binding);

        // "Hello World": a JTextField dropped on the empty panel, then a JButton dropped under it (a new row).
        FormNode panel = designer.Model.Root;
        FormNode field = await lecture.DropAsync("JTextField", Lecture.Center(lecture.BoxOf(panel)), "cell 0, 0", boxes: 2);
        lecture.Type(field, FormInspector.FieldName, "results");
        FormNode button = await lecture.DropAsync("JButton", lecture.Under(lecture.Node("results")), "new row 1", boxes: 3);
        lecture.Type(button, FormInspector.FieldName, "runMe");
        lecture.Type(lecture.Node("runMe"), "text", "Run Me");
        await lecture.DrawnAsync(boxes: 3);
        Assert.Equal(["Form (Main)", "JPanel panel1", "JTextField results", "JButton runMe"], designer.Tree.Rows.Select(r => r.Node.Label));
        Assert.All(designer.Tree.Rows, row => Assert.False(row.Missing));

        // Right-click the button › Create Listener › MouseListener › mouseClicked, then the line typed where the caret is.
        Assert.Null(lecture.Window.CreateFormListener(lecture.Node("runMe"), "MouseListener", ["mouseClicked"], lambda: false));
        lecture.Settle();
        lecture.TypeLineAfter("super.mouseClicked(e);", "results.setText(\"Hello World\");");
        lecture.SaveAll();
        Assert.Equal(L11Main, lecture.Read("Main.java"));

        // The picture: the panel at its design size, a text field across the top and the button under it, painted.
        await lecture.OpenFormAsync("Main.form", boxes: 3);
        PreviewReply drawn = lecture.Last!;
        lecture.AssertPainted(drawn, 500, 400, "Main");
        Rect results = lecture.BoxOf(lecture.Node("results"));
        Rect runMe = lecture.BoxOf(lecture.Node("runMe"));
        Assert.Equal((0, 500.0), (results.X, results.Width));
        Assert.Equal((0, 500.0), (runMe.X, runMe.Width));
        Assert.True(runMe.Y >= results.Bottom, $"runMe {runMe} is not under results {results}");
        Assert.True(lecture.PaintedIn(drawn, runMe), "the button is not painted");
        return lecture.CaptureBoxes(drawn, "results", "runMe");
    }

    /// <summary>L12's Login form: labels, a JTextField and a JPasswordField in a two-column grid with Login and Reset
    /// under them, a Create Listener ActionListener for Login and a lambda for Reset.</summary>
    private static async Task<Dictionary<string, Rect>> DesignL12LoginFormAsync(Lecture lecture)
    {
        FormDesignerView designer = lecture.Designer;
        await lecture.NewFormAsync("LoginForm");
        lecture.Type(designer.Model!.Root!, FormInspector.FieldName, "panel");
        await lecture.DrawnAsync(boxes: 1);

        // Username's label in the first cell, its field in a new column to its right.
        FormNode user = await lecture.DropAsync("JLabel", Lecture.Center(lecture.BoxOf(designer.Model.Root!)), "cell 0, 0", boxes: 2);
        lecture.Type(user, "text", "Username:");
        await lecture.DrawnAsync(boxes: 2);
        FormNode name = await lecture.DropAsync("JTextField", lecture.RightOf(lecture.Labelled("Username:")), "new column 1", boxes: 3);
        lecture.Type(name, FormInspector.FieldName, "usernameField");

        // Password's label in a new row under it, its field in the empty cell beside it.
        FormNode pass = await lecture.DropAsync("JLabel", lecture.Under(lecture.Labelled("Username:")), "new row 1", boxes: 4);
        lecture.Type(pass, "text", "Password:");
        await lecture.DrawnAsync(boxes: 4);
        Rect passBox = lecture.BoxOf(lecture.Labelled("Password:"));
        Rect nameBox = lecture.BoxOf(lecture.Node("usernameField"));
        FormNode secret = await lecture.DropAsync("JPasswordField", new Point(nameBox.Center.X, passBox.Center.Y), "cell 1, 1", boxes: 5);
        lecture.Type(secret, FormInspector.FieldName, "passwordField");

        // Login under the password's label (a new row), Reset in the empty cell beside it.
        FormNode login = await lecture.DropAsync("JButton", lecture.Under(lecture.Labelled("Password:")), "new row 2", boxes: 6);
        lecture.Type(login, FormInspector.FieldName, "loginButton");
        lecture.Type(lecture.Node("loginButton"), "text", "Login");
        await lecture.DrawnAsync(boxes: 6);
        Rect loginBox = lecture.BoxOf(lecture.Node("loginButton"));
        nameBox = lecture.BoxOf(lecture.Node("usernameField"));
        FormNode reset = await lecture.DropAsync("JButton", new Point(nameBox.Center.X, loginBox.Center.Y), "cell 2, 1", boxes: 7);
        lecture.Type(reset, FormInspector.FieldName, "resetButton");
        lecture.Type(lecture.Node("resetButton"), "text", "Reset");
        await lecture.DrawnAsync(boxes: 7);
        FormNode grid = designer.Model!.Root!;
        Assert.Equal(((int?)3, (int?)2), (grid.RowCount, grid.ColumnCount));
        Assert.Equal(["Form (LoginForm)", "JPanel panel", "JLabel", "JTextField usernameField", "JLabel", "JPasswordField passwordField", "JButton loginButton", "JButton resetButton"],
            designer.Tree.Rows.Select(r => r.Node.Label));
        Assert.All(designer.Tree.Rows, row => Assert.False(row.Missing));

        // Two listeners: Login's as an anonymous ActionListener, Reset's as a lambda.
        Assert.Null(lecture.Window.CreateFormListener(lecture.Node("loginButton"), "ActionListener", ["actionPerformed"], lambda: false));
        lecture.Settle();
        lecture.TypeLineAfter("public void actionPerformed(ActionEvent e) {", """
            JOptionPane.showMessageDialog(panel, check(usernameField.getText(), new String(passwordField.getPassword())));
            """);
        await lecture.OpenFormAsync("LoginForm.form", boxes: 7);
        Assert.Null(lecture.Window.CreateFormListener(lecture.Node("resetButton"), "ActionListener", ["actionPerformed"], lambda: true));
        lecture.Settle();
        lecture.TypeLineAfter("resetButton.addActionListener(e -> {", "usernameField.setText(\"\");\npasswordField.setText(\"\");");
        lecture.Edit("LoginForm.java", text => text.Replace("\n}\n", """


                static String check(String user, String password) {
                    return user.equals("admin") && password.equals("1234") ? "Επιτυχής σύνδεση" : "Αποτυχία σύνδεσης";
                }
            }

            """, StringComparison.Ordinal));
        lecture.OpenJava("LoginForm.java");
        Assert.Null(lecture.Window.GenerateFormMain());
        lecture.SaveAll();
        Assert.Equal("""
            import javax.swing.*;
            import java.awt.event.ActionEvent;
            import java.awt.event.ActionListener;

            public class LoginForm {
                private JPanel panel;
                private JTextField usernameField;
                private JPasswordField passwordField;
                private JButton loginButton;
                private JButton resetButton;

                public LoginForm() {
                    loginButton.addActionListener(new ActionListener() {
                        @Override
                        public void actionPerformed(ActionEvent e) {
                            JOptionPane.showMessageDialog(panel, check(usernameField.getText(), new String(passwordField.getPassword())));
                        }
                    });
                    resetButton.addActionListener(e -> {
                        usernameField.setText("");
                        passwordField.setText("");
                    });
                }

                static String check(String user, String password) {
                    return user.equals("admin") && password.equals("1234") ? "Επιτυχής σύνδεση" : "Αποτυχία σύνδεσης";
                }

                public static void main(String[] args) {
                    JFrame frame = new JFrame("LoginForm");
                    frame.setContentPane(new LoginForm().panel);
                    frame.setDefaultCloseOperation(JFrame.EXIT_ON_CLOSE);
                    frame.pack();
                    frame.setVisible(true);
                }
            }

            """, lecture.Read("LoginForm.java"));

        await lecture.OpenFormAsync("LoginForm.form", boxes: 7);
        PreviewReply drawn = lecture.Last!;
        lecture.AssertPainted(drawn, 500, 400, "LoginForm");
        Rect password = lecture.BoxOf(lecture.Node("passwordField"));
        Assert.True(lecture.BoxOf(lecture.Labelled("Password:")).Right <= password.X, "the password field is not right of its label");
        Assert.True(lecture.PaintedIn(drawn, password), "the password field is not painted");
        return lecture.CaptureBoxes(drawn, "usernameField", "passwordField", "loginButton", "resetButton");
    }

    /// <summary>L12 Exercise 1 and L12-lab: CounterGUI, its root bound as <c>contentPane</c>, a JLabel <c>displayLabel</c>
    /// ("0") and buttons <c>plusButton</c> ("+") and <c>minusButton</c> ("-") wired to a CounterModel by lambdas, plus a
    /// Reset button; Form main() through <c>new CounterGUI().contentPane</c>.</summary>
    private static async Task<Dictionary<string, Rect>> DesignL12CounterGuiAsync(Lecture lecture)
    {
        FormDesignerView designer = lecture.Designer;
        lecture.Write("CounterModel.java", """
            public class CounterModel {
                private int count = 0;

                public void increment() { count++; }
                public void decrement() { count--; }
                public int getCount() { return count; }
            }

            """);
        await lecture.NewFormAsync("CounterGUI");
        lecture.Type(designer.Model!.Root!, FormInspector.FieldName, "contentPane");
        await lecture.DrawnAsync(boxes: 1);

        FormNode label = await lecture.DropAsync("JLabel", Lecture.Center(lecture.BoxOf(designer.Model.Root!)), "cell 0, 0", boxes: 2);
        lecture.Type(label, FormInspector.FieldName, "displayLabel");
        lecture.Type(lecture.Node("displayLabel"), "text", "0");
        await lecture.DrawnAsync(boxes: 2);
        FormNode plus = await lecture.DropAsync("JButton", lecture.Under(lecture.Node("displayLabel")), "new row 1", boxes: 3);
        lecture.Type(plus, FormInspector.FieldName, "plusButton");
        lecture.Type(lecture.Node("plusButton"), "text", "+");
        await lecture.DrawnAsync(boxes: 3);
        FormNode minus = await lecture.DropAsync("JButton", lecture.Under(lecture.Node("plusButton")), "new row 2", boxes: 4);
        lecture.Type(minus, FormInspector.FieldName, "minusButton");
        lecture.Type(lecture.Node("minusButton"), "text", "-");
        await lecture.DrawnAsync(boxes: 4);
        FormNode reset = await lecture.DropAsync("JButton", lecture.Under(lecture.Node("minusButton")), "new row 3", boxes: 5);
        lecture.Type(reset, FormInspector.FieldName, "resetButton");
        lecture.Type(lecture.Node("resetButton"), "text", "Reset");
        await lecture.DrawnAsync(boxes: 5);

        // The listeners as the solution writes them: lambdas (Create Listener › ActionListener › Use a lambda).
        foreach ((string button, string body) in new[]
        {
            ("plusButton", "model.increment();"),
            ("minusButton", "model.decrement();"),
            ("resetButton", "model.reset();"),
        })
        {
            await lecture.OpenFormAsync("CounterGUI.form", boxes: 5);
            Assert.Null(lecture.Window.CreateFormListener(lecture.Node(button), "ActionListener", ["actionPerformed"], lambda: true));
            lecture.Settle();
            lecture.TypeLineAfter($"{button}.addActionListener(e -> {{", $"{body}\ndisplayLabel.setText(String.valueOf(model.getCount()));");
        }
        lecture.Edit("CounterModel.java", text => text.Replace("    public int getCount()", "    public void reset() { count = 0; }\n    public int getCount()", StringComparison.Ordinal));
        lecture.Edit("CounterGUI.java", text => text.Replace("    private JButton resetButton;\n", "    private JButton resetButton;\n\n    private CounterModel model = new CounterModel();\n", StringComparison.Ordinal));
        lecture.OpenJava("CounterGUI.java");
        Assert.Null(lecture.Window.GenerateFormMain());
        Assert.Equal("Generated main() in CounterGUI", lecture.Window.StatusText);
        lecture.SaveAll();
        string source = lecture.Read("CounterGUI.java");
        Assert.Contains("    private JPanel contentPane;\n    private JLabel displayLabel;\n    private JButton plusButton;\n    private JButton minusButton;\n", source, StringComparison.Ordinal);
        Assert.Contains("        plusButton.addActionListener(e -> {\n            model.increment();\n            displayLabel.setText(String.valueOf(model.getCount()));\n", source, StringComparison.Ordinal);
        Assert.Contains("        frame.setContentPane(new CounterGUI().contentPane);\n", source, StringComparison.Ordinal);
        Assert.Equal(2, source.Split("contentPane;").Length);
        Assert.Contains("binding=\"contentPane\"", lecture.Read("CounterGUI.form"), StringComparison.Ordinal);

        await lecture.OpenFormAsync("CounterGUI.form", boxes: 5);
        PreviewReply drawn = lecture.Last!;
        lecture.AssertPainted(drawn, 500, 400, "CounterGUI");
        return lecture.CaptureBoxes(drawn, "displayLabel", "plusButton", "minusButton", "resetButton");
    }

    /// <summary>L12 Exercise 2 and L12-lab: GreetApp, a JTextField <c>nameField</c>, buttons "Χαιρετισμός" and
    /// "Καθαρισμός" and a JLabel <c>messageLabel</c> (" "); one ActionListener for the button and Enter in the field.</summary>
    private static async Task<Dictionary<string, Rect>> DesignL12GreetAppAsync(Lecture lecture)
    {
        FormDesignerView designer = lecture.Designer;
        await lecture.NewFormAsync("GreetApp");
        lecture.Type(designer.Model!.Root!, FormInspector.FieldName, "contentPane");
        await lecture.DrawnAsync(boxes: 1);

        FormNode name = await lecture.DropAsync("JTextField", Lecture.Center(lecture.BoxOf(designer.Model.Root!)), "cell 0, 0", boxes: 2);
        lecture.Type(name, FormInspector.FieldName, "nameField");
        await lecture.DrawnAsync(boxes: 2);
        FormNode greet = await lecture.DropAsync("JButton", lecture.Under(lecture.Node("nameField")), "new row 1", boxes: 3);
        lecture.Type(greet, FormInspector.FieldName, "greetBtn");
        lecture.Type(lecture.Node("greetBtn"), "text", "Χαιρετισμός");
        await lecture.DrawnAsync(boxes: 3);
        FormNode clear = await lecture.DropAsync("JButton", lecture.Under(lecture.Node("greetBtn")), "new row 2", boxes: 4);
        lecture.Type(clear, FormInspector.FieldName, "clearBtn");
        lecture.Type(lecture.Node("clearBtn"), "text", "Καθαρισμός");
        await lecture.DrawnAsync(boxes: 4);
        FormNode message = await lecture.DropAsync("JLabel", lecture.Under(lecture.Node("clearBtn")), "new row 3", boxes: 5);
        lecture.Type(message, FormInspector.FieldName, "messageLabel");
        lecture.Type(lecture.Node("messageLabel"), "text", " ");
        await lecture.DrawnAsync(boxes: 5);
        Assert.Equal(" ", lecture.Node("messageLabel").Property("text"));

        // The listeners: Create Listener's lambda for Clear; the shared greetAction written by hand, as the solution does.
        Assert.Null(lecture.Window.CreateFormListener(lecture.Node("clearBtn"), "ActionListener", ["actionPerformed"], lambda: true));
        lecture.Settle();
        lecture.TypeLineAfter("clearBtn.addActionListener(e -> {", "nameField.setText(\"\");\nmessageLabel.setText(\" \");");
        lecture.Edit("GreetApp.java", text => text
            .Replace("import javax.swing.*;\n", "import javax.swing.*;\nimport java.awt.event.ActionListener;\n", StringComparison.Ordinal)
            .Replace("    public GreetApp() {\n", """
                    public GreetApp() {
                        ActionListener greetAction = e -> {
                            String name = nameField.getText().trim();
                            messageLabel.setText(name.isEmpty() ? " " : "Γεια σου, " + name + "!");
                        };
                        greetBtn.addActionListener(greetAction);
                        nameField.addActionListener(greetAction); // Enter στο field

                """, StringComparison.Ordinal));
        lecture.OpenJava("GreetApp.java");
        Assert.Null(lecture.Window.GenerateFormMain());
        lecture.SaveAll();
        string source = lecture.Read("GreetApp.java");
        Assert.Contains("    private JPanel contentPane;\n    private JTextField nameField;\n    private JButton greetBtn;\n    private JButton clearBtn;\n    private JLabel messageLabel;\n", source, StringComparison.Ordinal);
        Assert.Contains("frame.setContentPane(new GreetApp().contentPane);", source, StringComparison.Ordinal);

        await lecture.OpenFormAsync("GreetApp.form", boxes: 5);
        PreviewReply drawn = lecture.Last!;
        lecture.AssertPainted(drawn, 500, 400, "GreetApp");
        Assert.True(lecture.PaintedIn(drawn, lecture.BoxOf(lecture.Node("greetBtn"))), "the Greek button is not painted");
        return lecture.CaptureBoxes(drawn, "nameField", "greetBtn", "clearBtn", "messageLabel");
    }

    /// <summary>L12 Exercise 3 and L12-lab: TempConverter, a JTextField <c>inputField</c>, a JComboBox <c>directionBox</c>
    /// with the items "Celsius → Fahrenheit" and "Fahrenheit → Celsius" (typed in the Property editor's <c>model</c>, and
    /// declared <c>JComboBox&lt;String&gt;</c> as the solution does), a JButton <c>convertBtn</c> and a JLabel
    /// <c>resultLabel</c>; 100 °C is 212 °F and 32 °F is 0 °C.</summary>
    private static async Task<(PreviewReply Drawn, Dictionary<string, Rect> Boxes)> DesignL12TempConverterAsync(Lecture lecture)
    {
        FormDesignerView designer = lecture.Designer;
        await lecture.NewFormAsync("TempConverter");
        lecture.Type(designer.Model!.Root!, FormInspector.FieldName, "contentPane");
        await lecture.DrawnAsync(boxes: 1);

        FormNode input = await lecture.DropAsync("JTextField", Lecture.Center(lecture.BoxOf(designer.Model.Root!)), "cell 0, 0", boxes: 2);
        lecture.Type(input, FormInspector.FieldName, "inputField");
        await lecture.DrawnAsync(boxes: 2);
        FormNode box = await lecture.DropAsync("JComboBox", lecture.Under(lecture.Node("inputField")), "new row 1", boxes: 3);
        Assert.Equal("comboBox1", box.Binding);
        Assert.Contains("    private JComboBox comboBox1;\n", lecture.Text("TempConverter.java"), StringComparison.Ordinal);
        lecture.Type(box, FormInspector.FieldName, "directionBox");
        lecture.Type(lecture.Node("directionBox"), FormInspector.Items, "Celsius → Fahrenheit\nFahrenheit → Celsius");
        await lecture.DrawnAsync(boxes: 3);
        Assert.Equal(["Celsius → Fahrenheit", "Fahrenheit → Celsius"], lecture.Node("directionBox").Properties.Single(p => p.Name == "model").Items);
        FormNode convert = await lecture.DropAsync("JButton", lecture.Under(lecture.Node("directionBox")), "new row 2", boxes: 4);
        lecture.Type(convert, FormInspector.FieldName, "convertBtn");
        lecture.Type(lecture.Node("convertBtn"), "text", "Μετατροπή");
        await lecture.DrawnAsync(boxes: 4);
        FormNode result = await lecture.DropAsync("JLabel", lecture.Under(lecture.Node("convertBtn")), "new row 3", boxes: 5);
        lecture.Type(result, FormInspector.FieldName, "resultLabel");
        lecture.Type(lecture.Node("resultLabel"), "text", "Αποτέλεσμα: ");
        await lecture.DrawnAsync(boxes: 5);

        // The solution's field is JComboBox<String>: the student types the type argument, and the form still finds its field.
        lecture.Edit("TempConverter.java", text => text.Replace("private JComboBox directionBox;", "private JComboBox<String> directionBox;", StringComparison.Ordinal));
        await lecture.OpenFormAsync("TempConverter.form", boxes: 5);
        designer.Refresh();
        Assert.All(designer.Tree.Rows, row => Assert.False(row.Missing, $"{row.Node.Label} is marked missing"));

        Assert.Null(lecture.Window.CreateFormListener(lecture.Node("convertBtn"), "ActionListener", ["actionPerformed"], lambda: true));
        lecture.Settle();
        lecture.TypeLineAfter("convertBtn.addActionListener(e -> {", "convert();");
        lecture.Edit("TempConverter.java", text => text[..text.LastIndexOf('}')] + """

                private void convert() {
                    try {
                        double value = Double.parseDouble(inputField.getText().trim());
                        double result;
                        if (directionBox.getSelectedIndex() == 0) {
                            result = value * 9.0 / 5.0 + 32;
                            resultLabel.setText(String.format("%.2f °C = %.2f °F", value, result));
                        } else {
                            result = (value - 32) * 5.0 / 9.0;
                            resultLabel.setText(String.format("%.2f °F = %.2f °C", value, result));
                        }
                    } catch (NumberFormatException ex) {
                        JOptionPane.showMessageDialog(contentPane,
                            "Εισάγετε έγκυρο αριθμό!", "Σφάλμα", JOptionPane.ERROR_MESSAGE);
                    }
                }
            }

            """);
        lecture.OpenJava("TempConverter.java");
        Assert.Null(lecture.Window.GenerateFormMain());
        lecture.SaveAll();
        string source = lecture.Read("TempConverter.java");
        Assert.Contains("    private JComboBox<String> directionBox;\n", source, StringComparison.Ordinal);
        Assert.Contains("frame.setContentPane(new TempConverter().contentPane);", source, StringComparison.Ordinal);
        string form = lecture.Read("TempConverter.form");
        Assert.Contains("<item value=\"Celsius → Fahrenheit\"/>", form, StringComparison.Ordinal);
        Assert.Contains("<item value=\"Fahrenheit → Celsius\"/>", form, StringComparison.Ordinal);

        await lecture.OpenFormAsync("TempConverter.form", boxes: 5);
        PreviewReply drawn = lecture.Last!;
        lecture.AssertPainted(drawn, 500, 400, "TempConverter");
        Assert.True(lecture.PaintedIn(drawn, lecture.BoxOf(lecture.Node("directionBox"))), "the combo box is not painted");
        return (drawn, lecture.CaptureBoxes(drawn, "inputField", "directionBox", "convertBtn", "resultLabel"));
    }

    /// <summary>L11's Main.java as the slides show it: fields, the constructor's MouseAdapter, and Form main().</summary>
    private const string L11Main = """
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
                        results.setText("Hello World");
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

    /// <summary>What every probe shares: a private field read, a click as the mouse makes one, a component's grid cell,
    /// and the boxes of fields laid out at the design size (printed <c>box name x y w h</c>). The form runtime is not on
    /// the compile classpath (it is copied into the output by the form compiler), so it is reached by reflection.</summary>
    private const string ProbeSupport = """
        import java.awt.Component;
        import java.awt.Container;
        import java.awt.Rectangle;
        import java.awt.event.MouseEvent;
        import java.awt.event.MouseListener;
        import java.lang.reflect.Field;
        import javax.swing.JButton;
        import javax.swing.JComponent;
        import javax.swing.SwingUtilities;

        public final class Probe {
            private Probe() {
            }

            public static Object field(Object target, String name) throws ReflectiveOperationException {
                Field field = target.getClass().getDeclaredField(name);
                field.setAccessible(true);
                return field.get(target);
            }

            public static void click(JButton button) {
                for (MouseListener listener : button.getMouseListeners()) {
                    listener.mouseClicked(new MouseEvent(button, MouseEvent.MOUSE_CLICKED, 0, 0, 1, 1, 1, false));
                }
            }

            public static String cell(Component component) throws ReflectiveOperationException {
                Object layout = component.getParent().getLayout();
                Object constraints = layout.getClass().getMethod("getConstraintsForComponent", Component.class).invoke(layout, component);
                return constraints.getClass().getMethod("getRow").invoke(constraints) + "," + constraints.getClass().getMethod("getColumn").invoke(constraints);
            }

            public static void boxes(JComponent root, int width, int height, Object form, String... names) throws ReflectiveOperationException {
                root.setSize(width, height);
                layOut(root);
                layOut(root);
                for (String name : names) {
                    Component component = (Component) field(form, name);
                    Rectangle box = SwingUtilities.convertRectangle(component.getParent(), component.getBounds(), root);
                    System.out.println("box " + name + " " + box.x + " " + box.y + " " + box.width + " " + box.height);
                }
            }

            private static void layOut(Container container) {
                container.doLayout();
                for (Component child : container.getComponents()) {
                    if (child instanceof Container) {
                        layOut((Container) child);
                    }
                }
            }
        }

        """;

    /// <summary>A lecture in a window of its own: a new IntelliJ project (as New Project makes it) open and read, the form
    /// previewer the window's own (the staged process), every drawing it answered kept.</summary>
    private sealed class Lecture : IAsyncDisposable
    {
        private readonly string parent;
        private readonly List<PreviewReply> replies = [];

        private Lecture(string parent, string root, Jdk jdk, EditorWindow window)
        {
            this.parent = parent;
            Root = root;
            Src = Path.Combine(root, "src");
            Jdk = jdk;
            Window = window;
            window.FormPreviews.Replied += (_, reply) => replies.Add(reply);
        }

        public string Root { get; }

        public string Src { get; }

        public Jdk Jdk { get; }

        public EditorWindow Window { get; }

        public FormDesignerView Designer => Window.FormDesigner;

        /// <summary>The previewer's last answer.</summary>
        public PreviewReply? Last => replies.LastOrDefault();

        public static async Task<Lecture> StartAsync(string name, bool needsFormTools = true)
        {
            CancellationToken cancel = TestContext.Current.CancellationToken;
            if (needsFormTools)
            {
                Assert.SkipWhen(FormPreviewer.Locate() is null, "The form previewer is not staged (build with the JVM host).");
                Assert.SkipWhen(FormCompiler.Locate() is null, "The form compiler is not staged (build with the JVM host).");
            }
            Jdk? jdk = JdkEnvironment.Current.Registry.All().Where(candidate => candidate.Feature >= 17).OrderBy(candidate => candidate.Feature).FirstOrDefault();
            Assert.SkipWhen(jdk is null, "No JDK 17 or later here to build and draw with.");
            string parent = TestFolders.Create("wayfarer lecture ");
            string? root = null;
            EditorWindow? window = null;
            Lecture? lecture = null;
            try
            {
                ProjectGenerationResult made = await ProjectGenerator.GenerateAsync(new ProjectGenerationOptions
                {
                    ProjectName = name, Destination = Path.Combine(parent, name), GroupId = "gr.cs121", ArtifactId = name.ToLowerInvariant(),
                    PackageName = "gr.cs121", JdkHome = jdk!.Home, Kind = NewProjectKind.Application, Language = NewProjectLanguage.Java,
                    Build = NewProjectBuild.IntelliJ, LaunchName = "Run",
                }, cancel);
                root = PathNames.Canonical(made.Destination);
                WorkspaceTrust.Trust(root);
                window = EditorApplication.CreateWindow(null);
                window.Width = 1400;
                window.Height = 800;
                window.Show();
                lecture = new(parent, root, jdk, window);
                await window.OpenWorkspaceAsync(root, cancel);
                lecture.Settle();
                Assert.True(window.Session?.Snapshot is not null, $"{name} was not read: {string.Join("\n", window.BuildTool.Output)}");
                return lecture;
            }
            catch
            {
                if (lecture is not null)
                {
                    await lecture.DisposeAsync();
                }
                else
                {
                    window?.Close();
                    if (root is not null)
                    {
                        await ProjectHosts.ReleaseAsync(root);
                        WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root) ?? root);
                    }
                    try
                    {
                        TestFolders.Delete(parent);
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                    {
                    }
                }
                throw;
            }
        }

        /// <summary>Right-click src › New › Swing UI Designer › GUI Form: the form and its bound class, opened in Design and
        /// drawn by the previewer.</summary>
        public async Task NewFormAsync(string name)
        {
            Assert.Null(Window.CreateGuiForm(Src, new NewGuiForm(name, FormCatalog.GridLayoutManager, true, name)));
            Settle();
            Assert.True(Window.FormDesignShown);
            Assert.Equal(Path.Combine(Src, name + ".form"), Window.SourcePath);
            await DrawnAsync(boxes: 1);
        }

        /// <summary>A form opened again in Design and drawn.</summary>
        public async Task OpenFormAsync(string file, int boxes)
        {
            Window.OpenSource(Path.Combine(Src, file));
            Settle();
            Window.ChooseFormMode(FormViewMode.Design);
            Settle();
            Assert.True(Window.FormDesignShown);
            Window.FormPreviewModel.DrawNow();
            await DrawnAsync(boxes);
        }

        public void OpenJava(string file)
        {
            Window.OpenSource(Path.Combine(Src, file));
            Settle();
            Assert.Equal(Path.Combine(Src, file), Window.SourcePath);
        }

        /// <summary>Waits for the previewer to answer the text shown with a frame of so many boxes.</summary>
        public async Task<PreviewReply> DrawnAsync(int boxes)
        {
            Stopwatch waited = Stopwatch.StartNew();
            while (true)
            {
                Settle();
                DesignerPreviewModel model = Window.FormPreviewModel;
                if (!model.IsDrawing && Last is { Kind: PreviewKinds.Frame } frame && frame.Elements?.Count == boxes && model.Elements.Count == boxes)
                {
                    Assert.Null(model.Error);
                    return frame;
                }
                if (waited.Elapsed > TimeSpan.FromSeconds(90))
                {
                    Assert.Fail($"No drawing of {boxes} boxes: {model.Status} {model.Error} {model.Empty} (last {Last?.Kind} {Last?.Message} {Last?.Elements?.Count})");
                }
                await Wait.ForAsync(TimeSpan.FromMilliseconds(50), "between looks at the drawing");
            }
        }

        /// <summary>A palette entry dropped at a point of the design (of the boxes drawn), where the designer says it
        /// goes; the component made, once drawn.</summary>
        public async Task<FormNode> DropAsync(string entry, Point design, string place, int boxes)
        {
            FormPaletteEntry palette = FormCatalog.Entry(entry)!;
            Point at = Surface(design);
            FormDropTarget? target = Designer.TargetAt(at, null, entry);
            Assert.True(target is not null, $"Nothing takes {entry} at {design}");
            Assert.Equal($"+ Drop {entry} here ({place})", target!.Words);
            Assert.True(Designer.Drop(palette, at));
            Settle();
            await DrawnAsync(boxes);
            FormNode made = Designer.Selected!;
            Assert.Equal(palette.ClassName, made.ClassName);
            return made;
        }

        /// <summary>A point of the design as the designer's surface (its drop overlay's parent) has it.</summary>
        public Point Surface(Point design)
        {
            DesignerPreviewPane canvas = Designer.Canvas;
            return canvas.TranslatePoint(canvas.ViewRectOf(new Rect(design, new Size())).TopLeft, (Visual)Designer.Overlay.Parent!)!.Value;
        }

        /// <summary>A Property editor field typed as the student types it: the component chosen (in the Component Tree), its
        /// box filled in, then Enter.</summary>
        public void Type(FormNode node, string field, string value)
        {
            FormNode now = node.Id is { Length: > 0 } id ? Designer.Model!.NodeById(id)! : node;
            Designer.Choose(now);
            Settle();
            Assert.Equal(now.Id, Designer.Inspector.Node?.Id);
            TextBox box = Assert.IsType<TextBox>(Designer.Inspector.Field(field));
            box.Text = value;
            Designer.Inspector.Commit(field);
            Settle();
        }

        public FormNode Node(string binding) => Designer.Model!.Nodes.Single(n => n.Binding == binding);

        public FormNode Labelled(string text) => Designer.Model!.Nodes.Single(n => n.Property("text") == text);

        /// <summary>A node's box in the previewer's last drawing, in design units.</summary>
        public Rect BoxOf(FormNode node)
        {
            PreviewBox box = Assert.Single(Last!.Elements!, b => b.Line == node.Span.Line && b.Column == node.Span.Column + 1);
            return Rect(box);
        }

        public static Rect Rect(PreviewBox box) => new(box.X, box.Y, box.Width, box.Height);

        /// <summary>Just inside the middle of the bottom edge of a component's cell: where IntelliJ puts a new row under
        /// it.</summary>
        public Point Under(FormNode node) => new(CellOf(node).Center.X, CellOf(node).Bottom - 1);

        /// <summary>Just inside the middle of the right edge of a component's cell: where IntelliJ puts a new column right
        /// of it.</summary>
        public Point RightOf(FormNode node) => new(CellOf(node).Right - 1, CellOf(node).Center.Y);

        /// <summary>A grid child's cells, as the previewer's frame gives its grid's rows and columns.</summary>
        public Rect CellOf(FormNode node)
        {
            FormNode grid = node.Parent!;
            PreviewBox drawn = Assert.Single(Last!.Elements!, b => b.Line == grid.Span.Line && b.Column == grid.Span.Column + 1);
            Assert.True(drawn.Rows is not null && drawn.Columns is not null, "the previewer gave the grid no cells");
            (int r, int c, int rs, int cs) = FormTextEdits.CellOf(node);
            return new Rect(drawn.Columns![c].Start, drawn.Rows![r].Start, drawn.Columns[c + cs - 1].End - drawn.Columns[c].Start, drawn.Rows[r + rs - 1].End - drawn.Rows[r].Start);
        }

        public static Point Center(Rect box) => box.Center;

        /// <summary>Lines typed where Create Listener left the caret (verifying the editor caret actually landed on the
        /// generated line under <paramref name="after"/>).</summary>
        public void TypeLineAfter(string after, string lines)
        {
            TextDocument document = Window.Editor.Document;
            string text = document.Snapshot.ToString();
            int at = text.IndexOf(after, StringComparison.Ordinal);
            Assert.True(at >= 0, $"{after} is not in {Window.SourcePath}:\n{text}");
            int lineStart = text.LastIndexOf('\n', at) + 1;
            string indent = text[lineStart..at];
            if (after.EndsWith('{'))
            {
                indent += "    ";
            }
            int end = text.IndexOf('\n', at);
            // Assert Create Listener actually placed the caret at the generated body (on `after` itself for super.…, or on the blank line below `{`).
            int caret = Window.Editor.Selections.Primary.Caret;
            int next = text.IndexOf('\n', end + 1);
            int expectedEnd = after.EndsWith('{') && next > end ? next : end;
            Assert.True(caret >= lineStart && caret <= expectedEnd,
                $"Expected caret between {lineStart} and {expectedEnd} near `{after}`, was {caret}.");
            string typed = string.Concat(lines.Trim('\n').Split('\n').Select(line => "\n" + indent + line));
            // Where the caret's line is empty (an interface's method, a lambda), the lines are typed on it.
            int blank = next > end && text.AsSpan(end + 1, next - end - 1).IsWhiteSpace() ? next - end : 0;
            Window.Editor.ApplyEdits([new TextEdit(end, blank, typed)]);
            Settle();
        }

        /// <summary>A file's text as the window has it: its open tab's, else on disk.</summary>
        public string Text(string file)
        {
            string path = Path.Combine(Src, file);
            return Window.SourcePath == path ? Window.Editor.Document.Snapshot.ToString() : Read(file);
        }

        /// <summary>A .java file changed as the student types: in its tab (opened), saved by Save All later.</summary>
        public void Edit(string file, Func<string, string> change)
        {
            OpenJava(file);
            string text = Window.Editor.Document.Snapshot.ToString();
            string changed = change(text);
            Assert.NotEqual(text, changed);
            Window.Editor.ApplyEdits([new TextEdit(0, text.Length, changed)]);
            Settle();
        }

        public void SaveAll()
        {
            Assert.Null(Window.Actions.Registry.Run(AppActions.SaveAll));
            Settle();
        }

        public string Read(string file) => File.ReadAllText(Path.Combine(Src, file)).ReplaceLineEndings("\n");

        public void Write(string file, string text) => File.WriteAllText(Path.Combine(Src, file), text);

        /// <summary>A probe class in src (with <c>Probe</c>, its support): <c>main</c> runs <paramref name="body"/>.</summary>
        public void WriteProbe(string name, string body, params string[] imports)
        {
            Write("Probe.java", ProbeSupport);
            string imported = string.Concat(imports.Select(i => $"import {i};\n"));
            Write(name + ".java", $"{imported}import javax.swing.*;\n\npublic class {name} {{\n    public static void main(String[] args) throws Exception {{\n{body.TrimEnd()}\n    }}\n}}\n");
        }

        /// <summary>The module built as Build does (javac, then the form compiler), then a class of it run headless; what it
        /// printed.</summary>
        public async Task<IReadOnlyList<string>> BuildAndRunAsync(string mainClass, bool forms = true)
        {
            CancellationToken cancel = TestContext.Current.CancellationToken;
            WorkspaceSnapshot snapshot = Window.Session!.Snapshot!;
            JvmModule module = Assert.Single(snapshot.Modules);
            Assert.Equal(forms, FormCompiler.HasForms(module));
            List<string> lines = [];
            ProcessResult built = await new JvmBuild().RunAsync(snapshot, new JvmBuildRequest(Root, module.Id, "classes", []), line => lines.Add(line.Line), cancel);
            Assert.True(built.ExitCode == 0, string.Join(Environment.NewLine, lines));
            Assert.True(forms == File.Exists(Path.Combine(Output(), "com", "intellij", "uiDesigner", "core", "GridLayoutManager.class")),
                forms ? "the form runtime was not copied" : "a module without forms got the form runtime");
            (int exit, IReadOnlyList<string> said) = await RunAsync(mainClass);
            Assert.True(exit == 0, string.Join("\n", said));
            Assert.DoesNotContain(said, line => line.Contains("Exception", StringComparison.Ordinal));
            return said;
        }

        /// <summary>Build › Build Project, as the student runs it before Run: the window's build ends, and the form previewer
        /// is started again on the built classes and draws the form shown.</summary>
        public async Task BuildInWindowAsync(int boxes)
        {
            ProjectSession session = Window.Session!;
            TaskCompletionSource<bool> ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
            void End(bool succeeded) => ended.TrySetResult(succeeded);
            session.BuildEnded += End;
            int startedBefore = Window.FormPreviews.Started;
            int before = replies.Count;
            try
            {
                Assert.True(Window.Actions.TryExecute(EditorActions.Build));
                Stopwatch waited = Stopwatch.StartNew();
                while (!ended.Task.IsCompleted || (ended.Task.Result && (replies.Count == before || Window.FormPreviews.Started <= startedBefore)))
                {
                    if (ended.Task.IsCompleted && !ended.Task.Result)
                    {
                        break;
                    }
                    Assert.True(waited.Elapsed < TimeSpan.FromMinutes(3), $"Build Project did not end, restart previewer, and redraw: {string.Join("\n", Window.BuildTool.Output)}");
                    Settle();
                    await Wait.ForAsync(TimeSpan.FromMilliseconds(50), "between looks at the drawing");
                }
            }
            finally
            {
                session.BuildEnded -= End;
            }
            Assert.True(await ended.Task, string.Join("\n", Window.BuildTool.Output));
            Assert.True(Window.FormPreviews.Started > startedBefore, "Build Project did not restart the form previewer");
            await DrawnAsync(boxes);
        }

        /// <summary>A class of the built module run as <c>java -cp out/production/Module</c> runs it, headless, in English.</summary>
        public async Task<(int Exit, IReadOnlyList<string> Said)> RunAsync(string mainClass)
        {
            string java = Path.Combine(Jdk.Home, "bin", OperatingSystem.IsWindows() ? "java.exe" : "java");
            ProcessStartInfo start = ChildProcesses.Command(java,
                ["-Djava.awt.headless=true", "-Duser.language=en", "-Duser.country=US", "-Dfile.encoding=UTF-8", "-Dstdout.encoding=UTF-8", "-Dstderr.encoding=UTF-8", "-cp", Output(), mainClass], Root);
            start.Environment.Remove("DISPLAY");
            start.Environment.Remove("WAYLAND_DISPLAY");
            ProcessResult ran = await new ChildProcessRunner().RunAsync(start, cancellationToken: TestContext.Current.CancellationToken);
            return (ran.ExitCode, [.. ran.Output.Select(line => line.Line)]);
        }

        public string Output()
        {
            JvmModule module = Assert.Single(Window.Session!.Snapshot!.Modules);
            string output = Path.Combine(Root, "out", "production", module.Name);
            Assert.True(Directory.Exists(output), $"{output} is not there");
            return output;
        }

        /// <summary>The drawing is a PNG of the design at its scale, with more painted on it than a blank panel; kept where
        /// <c>WAYFARER_LECTURE_PICTURES</c> names a folder.</summary>
        public void AssertPainted(PreviewReply reply, int width, int height, string name)
        {
            byte[] png = reply.Png!;
            Assert.Equal("IHDR"u8.ToArray(), png[12..16]);
            Assert.Equal((int)Math.Ceiling(width * reply.Scale), BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16)));
            Assert.Equal((int)Math.Ceiling(height * reply.Scale), BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20)));
            using SKBitmap bitmap = SKBitmap.Decode(png);
            HashSet<SKColor> colours = [];
            for (int y = 0; y < bitmap.Height; y += 2)
            {
                for (int x = 0; x < bitmap.Width; x += 2)
                {
                    colours.Add(bitmap.GetPixel(x, y));
                }
            }
            Assert.True(colours.Count > 8, $"{name}'s drawing has {colours.Count} colours");
            if (Environment.GetEnvironmentVariable("WAYFARER_LECTURE_PICTURES") is { Length: > 0 } folder)
            {
                Directory.CreateDirectory(folder);
                File.WriteAllBytes(Path.Combine(folder, name + ".png"), png);
            }
        }

        /// <summary>Whether a box of the design holds more than one colour in the drawing: something is painted there.</summary>
        public bool PaintedIn(PreviewReply reply, Rect box)
        {
            using SKBitmap bitmap = SKBitmap.Decode(reply.Png!);
            double scale = reply.Scale;
            HashSet<SKColor> colours = [];
            for (int y = (int)(box.Top * scale); y < Math.Min(bitmap.Height, (int)(box.Bottom * scale)); y++)
            {
                for (int x = (int)(box.Left * scale); x < Math.Min(bitmap.Width, (int)(box.Right * scale)); x++)
                {
                    colours.Add(bitmap.GetPixel(x, y));
                }
            }
            return colours.Count > 1;
        }

        /// <summary>Captures each named field's previewer box while its form is open.</summary>
        public Dictionary<string, Rect> CaptureBoxes(PreviewReply drawn, params string[] fields)
        {
            Dictionary<string, Rect> boxes = [];
            foreach (string field in fields)
            {
                FormNode node = Node(field);
                PreviewBox box = Assert.Single(drawn.Elements!, b => b.Line == node.Span.Line && b.Column == node.Span.Column + 1);
                boxes[field] = Rect(box);
            }
            return boxes;
        }

        /// <summary>The program laid its fields out where the previewer drew them: one layout, the form compiler's.</summary>
        public static void AssertLaidOutAsDrawn(IReadOnlyList<string> said, Dictionary<string, Rect> expected)
        {
            foreach ((string field, Rect box) in expected)
            {
                string line = Assert.Single(said, l => l.StartsWith($"box {field} ", StringComparison.Ordinal));
                double[] ran = [.. line.Split(' ')[2..].Select(n => double.Parse(n, System.Globalization.CultureInfo.InvariantCulture))];
                Assert.Equal((box.X, box.Y, box.Width, box.Height), (ran[0], ran[1], ran[2], ran[3]));
            }
        }

        public void Settle()
        {
            Dispatcher.UIThread.RunJobs();
            Window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
        }

        public async ValueTask DisposeAsync()
        {
            try
            {
                if (Window.Session is { } session)
                {
                    await session.CancelAsync();
                }
                TaskCompletionSource closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
                void OnClosed(object? sender, EventArgs args) => closed.TrySetResult();
                Window.Closed += OnClosed;
                try
                {
                    Window.Close();
                    Stopwatch waited = Stopwatch.StartNew();
                    while (!closed.Task.IsCompleted && waited.Elapsed < TimeSpan.FromSeconds(5))
                    {
                        Settle();
                        await Wait.ForAsync(TimeSpan.FromMilliseconds(25), "between looks at the window's close");
                    }
                }
                finally
                {
                    Window.Closed -= OnClosed;
                }
            }
            finally
            {
                await ProjectHosts.ReleaseAsync(Root);
                WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(Root) ?? Root);
                try
                {
                    TestFolders.Delete(parent);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    // A watcher or the language server still letting go: the temporary folder is the system's to clear.
                }
            }
        }
    }
}
