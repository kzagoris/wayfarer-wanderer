using System.Text.RegularExpressions;
using Passenger.Text;
using WayfarerWanderer.App.Fxml;
using WayfarerWanderer.Jvm;
using B = WayfarerWanderer.App.Fxml.FxmlControllerBridge;

namespace WayfarerWanderer.App.Forms;

/// <summary>A method of a listener: its name and the event class it takes, with its package.</summary>
public sealed record FormListenerMethod(string Name, string EventType);

/// <summary>A listener Create Listener offers: its interface (<c>java.awt.event.MouseListener</c>), how a component takes
/// one (<c>addMouseListener</c>, or <c>getDocument().addDocumentListener</c>), the adapter IntelliJ writes for it where
/// the JDK has one (<c>java.awt.event.MouseAdapter</c>), and its methods.</summary>
public sealed record FormListener(string Interface, string Adder, string? Adapter, IReadOnlyList<FormListenerMethod> Methods)
{
    /// <summary>Its simple name, as the list shows it: <c>MouseListener</c>.</summary>
    public string Name => B.Simple(Interface);

    /// <summary>Whether it has one method, so a lambda can stand for it.</summary>
    public bool TakesLambda => Methods.Count == 1;

    public override string ToString() => Name;
}

/// <summary>What an attribute of a .form file names in its bound class: the class (<c>bind-to-class</c>) or a field
/// (<c>binding</c>), with the stretch of the value that names it.</summary>
public sealed record FormReference(FormReferenceKind Kind, string Name, TextRange Range);

public enum FormReferenceKind
{
    Class,
    Field,
}

/// <summary>The bridge between an IntelliJ GUI form and its bound class (<c>bind-to-class</c>), as IntelliJ's GUI Designer
/// keeps the two in step: a field name written as <c>private JButton runMe;</c> (and renamed with its uses), Create
/// Listener's <c>runMe.addMouseListener(new MouseAdapter() { … });</c> in the class's constructor, Code › Generate › Form
/// main()'s five lines, custom create's <c>createUIComponents()</c>; which name of the class an attribute of the form
/// refers to (Go to Declaration); and the compiler's "value of the field … is not used" left unsaid for a bound field,
/// which the form sets. Java is read by <see cref="FxmlJavaController"/> and written by the helpers of
/// <see cref="FxmlControllerBridge"/>, in the class's own indentation and line ending, imports sorted in as IntelliJ
/// lays them out (others, then <c>javax.*</c>, then <c>java.*</c>). Every edit is of a text given, so a caller applies it
/// as one undo step.</summary>
public static class FormBoundClass
{
    /// <summary>The package the GUI Designer imports whole (<c>import javax.swing.*;</c>), as IntelliJ writes it.</summary>
    public const string Swing = "javax.swing";

    /// <summary>The comment IntelliJ puts in a new <c>createUIComponents()</c>.</summary>
    public const string CreateUIComponentsTodo = "// TODO: place custom component creation code here";

    private const string AwtEvent = "java.awt.event";
    private const string SwingEvent = "javax.swing.event";

    private static readonly Regex UnusedField = new(@"^The value of the field (?<class>[\w$.]+)\.(?<field>[\w$]+) is not used$", RegexOptions.CultureInvariant);

    private static readonly FormListener Action = Listener(AwtEvent, "ActionListener", null, "ActionEvent", "actionPerformed");
    private static readonly FormListener Adjustment = Listener(AwtEvent, "AdjustmentListener", null, "AdjustmentEvent", "adjustmentValueChanged");
    private static readonly FormListener Ancestor = Listener(SwingEvent, "AncestorListener", null, "AncestorEvent", "ancestorAdded", "ancestorRemoved", "ancestorMoved");
    private static readonly FormListener Caret = Listener(SwingEvent, "CaretListener", null, "CaretEvent", "caretUpdate");
    private static readonly FormListener Change = Listener(SwingEvent, "ChangeListener", null, "ChangeEvent", "stateChanged");
    private static readonly FormListener Component = Listener(AwtEvent, "ComponentListener", "ComponentAdapter", "ComponentEvent", "componentResized", "componentMoved", "componentShown", "componentHidden");
    private static readonly FormListener Container = Listener(AwtEvent, "ContainerListener", "ContainerAdapter", "ContainerEvent", "componentAdded", "componentRemoved");
    private static readonly FormListener Document = Listener(SwingEvent, "DocumentListener", null, "DocumentEvent", "insertUpdate", "removeUpdate", "changedUpdate") with
    {
        Adder = "getDocument().addDocumentListener",
    };
    private static readonly FormListener Focus = Listener(AwtEvent, "FocusListener", "FocusAdapter", "FocusEvent", "focusGained", "focusLost");
    private static readonly FormListener Hyperlink = Listener(SwingEvent, "HyperlinkListener", null, "HyperlinkEvent", "hyperlinkUpdate");
    private static readonly FormListener Item = Listener(AwtEvent, "ItemListener", null, "ItemEvent", "itemStateChanged");
    private static readonly FormListener Key = Listener(AwtEvent, "KeyListener", "KeyAdapter", "KeyEvent", "keyTyped", "keyPressed", "keyReleased");
    private static readonly FormListener ListSelection = Listener(SwingEvent, "ListSelectionListener", null, "ListSelectionEvent", "valueChanged");
    private static readonly FormListener Mouse = Listener(AwtEvent, "MouseListener", "MouseAdapter", "MouseEvent", "mouseClicked", "mousePressed", "mouseReleased", "mouseEntered", "mouseExited");
    private static readonly FormListener MouseMotion = Listener(AwtEvent, "MouseMotionListener", "MouseMotionAdapter", "MouseEvent", "mouseDragged", "mouseMoved");
    private static readonly FormListener MouseWheel = Listener(AwtEvent, "MouseWheelListener", null, "MouseWheelEvent", "mouseWheelMoved");
    private static readonly FormListener PopupMenu = Listener(SwingEvent, "PopupMenuListener", null, "PopupMenuEvent", "popupMenuWillBecomeVisible", "popupMenuWillBecomeInvisible", "popupMenuCanceled");
    private static readonly FormListener PropertyChange = Listener("java.beans", "PropertyChangeListener", null, "PropertyChangeEvent", "propertyChange");
    private static readonly FormListener TreeExpansion = Listener(SwingEvent, "TreeExpansionListener", null, "TreeExpansionEvent", "treeExpanded", "treeCollapsed");
    private static readonly FormListener TreeSelection = Listener(SwingEvent, "TreeSelectionListener", null, "TreeSelectionEvent", "valueChanged");

    /// <summary>What every Swing component takes (<c>JComponent</c>'s and <c>Component</c>'s <c>add…Listener</c>).</summary>
    private static readonly FormListener[] Common = [Ancestor, Component, Focus, Key, Mouse, MouseMotion, MouseWheel, PropertyChange];

    private static FormListener Listener(string package, string name, string? adapter, string eventName, params string[] methods) =>
        new($"{package}.{name}", $"add{name}", adapter is null ? null : $"{package}.{adapter}",
            [.. methods.Select(m => new FormListenerMethod(m, $"{package}.{eventName}"))]);

    /// <summary>The listeners a Swing component class takes, as IntelliJ's Create Listener lists its <c>add…Listener</c>
    /// methods: by name. Curated per class (buttons, text fields and areas, combo boxes, lists, trees, sliders and
    /// spinners, scroll bars, containers), every component taking the common ones (mouse, keys, focus…).</summary>
    public static IReadOnlyList<FormListener> ListenersOf(string className)
    {
        string simple = B.Simple((className ?? string.Empty).Replace('$', '.'));
        IEnumerable<FormListener> own = simple switch
        {
            "JButton" or "JToggleButton" or "JRadioButton" or "JCheckBox" or "JMenuItem" or "JCheckBoxMenuItem" or "JRadioButtonMenuItem" => [Action, Change, Item],
            "JTextField" or "JPasswordField" or "JFormattedTextField" => [Action, Caret, Document],
            "JTextArea" => [Caret, Document],
            "JTextPane" or "JEditorPane" => [Caret, Document, Hyperlink],
            "JComboBox" => [Action, Item, PopupMenu],
            "JList" => [ListSelection],
            "JTree" => [TreeExpansion, TreeSelection],
            "JSlider" or "JSpinner" or "JTabbedPane" or "JProgressBar" or "JViewport" => [Change],
            "JScrollBar" => [Adjustment],
            "JPanel" or "JScrollPane" or "JSplitPane" or "JToolBar" or "JLayeredPane" or "JDesktopPane" => [Container],
            _ => [],
        };
        return [.. own.Concat(Common).DistinctBy(l => l.Interface).OrderBy(l => l.Name, StringComparer.Ordinal)];
    }

    /// <summary>A listener by its simple or full name among those a class takes, or null.</summary>
    public static FormListener? ListenerOf(string className, string name) =>
        ListenersOf(className).FirstOrDefault(l => l.Name == name || l.Interface == name);

    /// <summary>The class a component's field is written as (<c>javax.swing.JButton</c>; a container's standard class; an
    /// inner class's <c>$</c> as a dot); null for what is bound to no field of its own (a spacer, a nested form, the form).</summary>
    public static string? FieldTypeOf(FormNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return node.Kind is FormNodeKind.Form or FormNodeKind.HSpacer or FormNodeKind.VSpacer or FormNodeKind.NestedForm
            || node.ClassName.Length == 0 ? null : node.ClassName.Replace('$', '.');
    }

    /// <summary>IntelliJ's order of imports: every other package first, then <c>javax.*</c>, then <c>java.*</c>; by name
    /// within each.</summary>
    public static int ImportOrder(string a, string b)
    {
        int byGroup = Group(a).CompareTo(Group(b));
        return byGroup != 0 ? byGroup : string.CompareOrdinal(a, b);

        static int Group(string name) =>
            name.StartsWith("javax.", StringComparison.Ordinal) ? 1 : name.StartsWith("java.", StringComparison.Ordinal) ? 2 : 0;
    }

    /// <summary>Adds a bound field to the class as IntelliJ does: <c>private JButton runMe;</c> after its last field (else
    /// at the top of its body, a blank line after it), the type imported as the class imports Swing (by name where it
    /// names Swing's classes one by one, else <c>import javax.swing.*;</c>), others by name. A field of that name there
    /// already is left as it is. Null where the text declares no body of the class named.</summary>
    public static FxmlControllerEdit? EnsureField(string text, string? className, string type, string field, string newLine)
    {
        FxmlJavaController? read = Read(text, className);
        if (read is null)
        {
            return null;
        }
        if (read.Field(field) is { } there)
        {
            return new FxmlControllerEdit([], there.NameStart, false, $"{field} is in {read.ClassName}");
        }
        List<string> imports = [];
        string written = TypeIn(read, type, imports);
        (string indent, _) = B.Indents(read);
        string declaration = $"{indent}private {written} ";
        JavaMember? last = read.Fields.LastOrDefault();
        int at;
        string before = string.Empty, after = string.Empty;
        if (last is not null)
        {
            int lineEnd = B.LineEndAfter(text, last.End);
            bool trailingCode = lineEnd > last.End && !text.AsSpan(last.End, lineEnd - last.End).IsWhiteSpace();
            if ((read.BodyClose >= 0 && lineEnd > read.BodyClose) || trailingCode)
            {
                // The field shares its line with the class's closing brace or another member: insert right after its ';'.
                at = last.End;
                before = newLine;
            }
            else
            {
                at = lineEnd;
                if (at == last.End && (at == text.Length || text[at] is not ('\n' or '\r')))
                {
                    before = newLine;
                }
            }
        }
        else
        {
            at = B.AfterBodyOpen(text, read.BodyOpen, newLine, out before);
            if (!B.BlankLineAt(text, at) && !B.ClosingLineAt(text, at, read.BodyClose))
            {
                after = newLine;
            }
        }
        string inserted = before + declaration + field + ";" + newLine + after;
        List<TextEdit> edits = [.. Imports(read, imports, newLine), new TextEdit(at, 0, inserted)];
        int caret = B.Shifted(edits, at) + before.Length + declaration.Length;
        return new FxmlControllerEdit(edits, caret, true, $"Added private {B.Simple(type)} {field} to {read.ClassName}");
    }

    /// <summary>A field name changed from <paramref name="oldName"/> to <paramref name="newName"/>: the class's field of the
    /// old name renamed with its uses (<see cref="FxmlControllerBridge.RenameMember"/>); if the old field does not exist,
    /// adds a field of the new name (<see cref="EnsureField"/>); if the new field already exists while the old field is
    /// still declared, refuses rather than colliding silently.</summary>
    public static FxmlControllerEdit? RenameField(string text, string? className, string type, string oldName, string newName, string newLine)
    {
        FxmlJavaController? read = Read(text, className);
        if (read is null)
        {
            return null;
        }
        if (read.Field(oldName) is { } oldField && oldName != newName && read.Field(newName) is not null)
        {
            return new FxmlControllerEdit([], oldField.NameStart, false, $"{read.ClassName} already declares field {newName}, so {oldName} was kept");
        }
        return B.RenameMember(text, className, FxmlReferenceKind.Field, oldName, newName) ?? EnsureField(text, className, type, newName, newLine);
    }

    /// <summary>Custom create turned on: IntelliJ's <c>private void createUIComponents() { // TODO… }</c> at the end of the
    /// class, where it has no no-arg <c>createUIComponents()</c> already.</summary>
    public static FxmlControllerEdit? EnsureCreateUIComponents(string text, string? className, string newLine)
    {
        FxmlJavaController? read = Read(text, className, closed: true);
        if (read is null)
        {
            return null;
        }
        if (read.Methods.FirstOrDefault(m => m.Name == "createUIComponents" && !m.IsConstructor && m.Parameters == 0) is { } there)
        {
            return new FxmlControllerEdit([], there.NameStart, false, $"createUIComponents() is in {read.ClassName}");
        }
        (string indent, string classIndent) = B.Indents(read);
        string body = B.BodyIndent(indent, classIndent);
        (int at, string before, string after) = B.AtBodyClose(read, classIndent, newLine);
        string head = $"{before}{indent}private void createUIComponents() {{{newLine}{body}{CreateUIComponentsTodo}";
        string inserted = $"{head}{newLine}{indent}}}{newLine}{after}";
        return new FxmlControllerEdit([new TextEdit(at, 0, inserted)], at + head.Length, true, $"Added createUIComponents() to {read.ClassName}");
    }

    /// <summary>Code › Generate › Form main(): IntelliJ's five lines at the end of the class (<c>JFrame frame = new
    /// JFrame("Main"); frame.setContentPane(new Main().panel1); …</c>), with the root's field added first where the class
    /// lacks it and <c>javax.swing</c> imported; the caret on <c>main</c>. Refused when the class has only parameterized
    /// constructors or already declares <c>static void main(String[] args)</c>.</summary>
    public static FxmlControllerEdit? FormMain(string text, string? className, string rootField, string rootType, string newLine)
    {
        if (Read(text, className, closed: true) is not { } read)
        {
            return null;
        }
        if (read.Methods.FirstOrDefault(m => m.Name == "main" && !m.IsConstructor && m.Modifiers.Contains("static") && m.Parameters == 1) is { } main)
        {
            return new FxmlControllerEdit([], main.NameStart, false, $"{read.ClassName} has a main method already");
        }
        List<JavaMember> constructors = [.. read.Methods.Where(m => m.IsConstructor)];
        if (constructors.Count > 0 && !constructors.Any(c => c.Parameters == 0))
        {
            return new FxmlControllerEdit([], read.ClassNameStart, false, $"{read.ClassName} has no no-arg constructor: Form main() needs new {read.ClassName}()");
        }
        return Chain(text, [t => EnsureField(t, className, rootType, rootField, newLine), t => MainMethod(t, className, rootField, newLine)]);
    }

    private static FxmlControllerEdit? MainMethod(string text, string? className, string rootField, string newLine)
    {
        if (Read(text, className, closed: true) is not { } read)
        {
            return null;
        }
        List<string> imports = [];
        string frame = TypeIn(read, $"{Swing}.JFrame", imports);
        (string indent, string classIndent) = B.Indents(read);
        string body = B.BodyIndent(indent, classIndent);
        (int at, string before, string after) = B.AtBodyClose(read, classIndent, newLine);
        string name = read.ClassName!;
        string head = $"{before}{indent}public static void ";
        string[] lines =
        [
            $"{indent}public static void main(String[] args) {{",
            $"{body}{frame} frame = new {frame}(\"{name}\");",
            $"{body}frame.setContentPane(new {name}().{rootField});",
            $"{body}frame.setDefaultCloseOperation({frame}.EXIT_ON_CLOSE);",
            $"{body}frame.pack();",
            $"{body}frame.setVisible(true);",
            $"{indent}}}",
        ];
        string inserted = before + string.Join(newLine, lines) + newLine + after;
        List<TextEdit> edits = [.. Imports(read, imports, newLine), new TextEdit(at, 0, inserted)];
        return new FxmlControllerEdit(edits, B.Shifted(edits, at) + head.Length, true, $"Generated main() in {name}");
    }

    /// <summary>Create Listener: <c>runMe.addMouseListener(new MouseAdapter() { @Override public void mouseClicked(MouseEvent
    /// e) { super.mouseClicked(e); } });</c> at the end of the class's constructor (made after its fields where it has
    /// none), the field added first where the class lacks it. An adapter implements the methods chosen, each calling
    /// <c>super</c>, as L11 shows; an interface without one has every method, empty; <paramref name="lambda"/> writes a
    /// one-method listener as <c>e -> { }</c>. The caret goes into the first method chosen: before its <c>super</c>
    /// call, else on its empty line.</summary>
    public static FxmlControllerEdit? CreateListener(string text, string? className, string field, string fieldType, FormListener listener,
        IReadOnlyList<string> methods, bool lambda, string newLine)
    {
        ArgumentNullException.ThrowIfNull(listener);
        ArgumentNullException.ThrowIfNull(methods);
        if (Read(text, className, closed: true) is null)
        {
            return null;
        }
        return Chain(text,
            [t => EnsureField(t, className, fieldType, field, newLine), t => ListenerCall(t, className, field, listener, methods, lambda, newLine)]);
    }

    private static FxmlControllerEdit? ListenerCall(string text, string? className, string field, FormListener listener, IReadOnlyList<string> methods,
        bool lambda, string newLine)
    {
        if (Read(text, className, closed: true) is not { } read)
        {
            return null;
        }
        lambda &= listener.TakesLambda;
        List<FormListenerMethod> written = listener.Adapter is null || lambda
            ? [.. listener.Methods]
            : [.. listener.Methods.Where(m => methods.Contains(m.Name))];
        if (written.Count == 0)
        {
            written = [listener.Methods[0]];
        }
        FormListenerMethod first = written.FirstOrDefault(m => methods.Contains(m.Name)) ?? written[0];
        List<string> imports = [];
        (string memberIndent, string classIndent) = B.Indents(read);
        string step = B.BodyIndent(memberIndent, classIndent)[memberIndent.Length..];
        // Prefer an actual 0-arg constructor; fall back to any other real constructor (never a regular method named like the class).
        JavaMember? constructor = read.Methods.FirstOrDefault(m => m.IsConstructor && m.Parameters == 0 && m.Open >= 0 && m.End > m.Open && text[m.End - 1] == '}')
            ?? read.Methods.FirstOrDefault(m => m.IsConstructor && m.Open >= 0 && m.End > m.Open && text[m.End - 1] == '}');
        // The statement's indentation: the constructor's body's.
        string statementIndent = (constructor is null ? memberIndent : LineIndent(text, constructor.Start)) + step;
        IReadOnlyList<string> ctorParams = constructor?.ParameterNames ?? [];
        (string statement, int caretIn) = Statement(read, field, ctorParams, listener, written, first, lambda, statementIndent, step, newLine, imports);
        string verb = lambda ? "a lambda" : listener.Adapter is { } adapter ? $"a {B.Simple(adapter)}" : $"an anonymous {listener.Name}";
        string words = $"Added {field}.{listener.Adder[(listener.Adder.LastIndexOf('.') + 1)..]}(…) with {verb} to {read.ClassName}";
        int at;
        string inserted;
        int caret;
        if (constructor is not null)
        {
            int close = constructor.End - 1;
            int closeLine = B.LineStart(text, close);
            if (text.AsSpan(closeLine, close - closeLine).IsWhiteSpace() && closeLine > constructor.Open)
            {
                at = closeLine;
                inserted = statement + newLine;
                caret = caretIn;
            }
            else
            {
                // public Main() {} on one line: the statement on a line of its own, the brace on the next.
                at = close;
                inserted = newLine + statement + newLine + LineIndent(text, constructor.Start);
                caret = newLine.Length + caretIn;
            }
        }
        else
        {
            // A constructor made after the fields (else at the top of the body), a blank line before it where a field is.
            string head = $"{memberIndent}public {read.ClassName}() {{{newLine}";
            string made = head + statement + newLine + memberIndent + "}" + newLine;
            JavaMember? last = read.Fields.LastOrDefault();
            string before, after = string.Empty;
            if (last is not null)
            {
                int lineEnd = B.LineEndAfter(text, last.End);
                bool trailingCode = lineEnd > last.End && !text.AsSpan(last.End, lineEnd - last.End).IsWhiteSpace();
                if (lineEnd <= read.BodyClose && !trailingCode)
                {
                    at = lineEnd;
                    before = at == last.End ? newLine + newLine : newLine;
                }
                else
                {
                    at = last.End;
                    before = newLine + newLine;
                }
            }
            else
            {
                at = B.AfterBodyOpen(text, read.BodyOpen, newLine, out before);
            }
            if (!B.BlankLineAt(text, at) && !B.ClosingLineAt(text, at, read.BodyClose))
            {
                after = newLine;
            }
            inserted = before + made + after;
            caret = before.Length + head.Length + caretIn;
            words += " in a new constructor";
        }
        List<TextEdit> edits = [.. Imports(read, imports, newLine), new TextEdit(at, 0, inserted)];
        return new FxmlControllerEdit(edits, B.Shifted(edits, at) + caret, true, words);
    }

    /// <summary>The listener's statement, its lines indented from <paramref name="indent"/>, and where the caret goes in it.</summary>
    private static (string Text, int Caret) Statement(FxmlJavaController read, string field, IReadOnlyList<string> ctorParams, FormListener listener, List<FormListenerMethod> written,
        FormListenerMethod first, bool lambda, string indent, string step, string newLine, List<string> imports)
    {
        string receiver = ctorParams.Contains(field) ? $"this.{field}" : field;
        string call = $"{indent}{receiver}.{listener.Adder}(";
        if (lambda)
        {
            string param = FreeLambdaParameter(ctorParams, field);
            string head = $"{call}{param} -> {{{newLine}{indent}{step}";
            return ($"{head}{newLine}{indent}}});", head.Length);
        }
        string type = TypeIn(read, listener.Adapter ?? listener.Interface, imports);
        System.Text.StringBuilder made = new($"{call}new {type}() {{{newLine}");
        int caret = -1;
        string inner = indent + step;
        for (int i = 0; i < written.Count; i++)
        {
            FormListenerMethod method = written[i];
            string eventType = TypeIn(read, method.EventType, imports);
            if (i > 0)
            {
                made.Append(newLine);
            }
            made.Append($"{inner}@Override{newLine}{inner}public void {method.Name}({eventType} e) {{{newLine}{inner}{step}");
            if (method == first)
            {
                caret = made.Length;
            }
            made.Append(listener.Adapter is null ? string.Empty : $"super.{method.Name}(e);");
            made.Append($"{newLine}{inner}}}{newLine}");
        }
        made.Append($"{indent}}});");
        return (made.ToString(), caret);
    }

    /// <summary>Steps made one after another, each on the text the one before left, as one edit of the first text (the
    /// stretch from the first change to the last replaced), the caret where the last step that changed anything put it.</summary>
    private static FxmlControllerEdit? Chain(string text, IReadOnlyList<Func<string, FxmlControllerEdit?>> steps)
    {
        string now = text;
        int caret = -1;
        List<string> words = [];
        foreach (Func<string, FxmlControllerEdit?> step in steps)
        {
            if (step(now) is not { } edit)
            {
                return null;
            }
            if (!edit.Added)
            {
                continue;
            }
            now = Applied(now, edit.Edits);
            caret = edit.Caret;
            words.Add(edit.Words);
        }
        if (caret < 0)
        {
            return null;
        }
        int prefix = 0;
        while (prefix < text.Length && prefix < now.Length && text[prefix] == now[prefix])
        {
            prefix++;
        }
        int suffix = 0;
        while (suffix < text.Length - prefix && suffix < now.Length - prefix && text[^(suffix + 1)] == now[^(suffix + 1)])
        {
            suffix++;
        }
        TextEdit whole = new(prefix, text.Length - prefix - suffix, now.Substring(prefix, now.Length - prefix - suffix));
        return new FxmlControllerEdit([whole], caret, true, string.Join("; ", words));
    }

    /// <summary>A text with edits (in its coordinates, none overlapping) made.</summary>
    public static string Applied(string text, IEnumerable<TextEdit> edits)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(edits);
        string changed = text;
        foreach (TextEdit edit in edits.OrderByDescending(e => e.Start))
        {
            changed = changed.Remove(edit.Start, edit.Length).Insert(edit.Start, edit.Text);
        }
        return changed;
    }

    /// <summary>Whether a compiler warning is the "value of the field … is not used" of a field a form binds: the form sets
    /// it, so IntelliJ leaves it unsaid. <paramref name="className"/> is the class's simple name.</summary>
    public static bool IsUnusedBoundField(JvmDiagnostic diagnostic, string className, IReadOnlySet<string> bound)
    {
        ArgumentNullException.ThrowIfNull(diagnostic);
        ArgumentNullException.ThrowIfNull(bound);
        if (UnusedField.Match(diagnostic.Message) is not { Success: true } said)
        {
            return false;
        }
        string named = said.Groups["class"].Value;
        return named[(named.LastIndexOf('.') + 1)..] == className && bound.Contains(said.Groups["field"].Value);
    }

    /// <summary>The field an "is not used" warning names, or null for any other diagnostic.</summary>
    public static string? UnusedFieldNamed(JvmDiagnostic diagnostic) =>
        UnusedField.Match(diagnostic?.Message ?? string.Empty) is { Success: true } said ? said.Groups["field"].Value : null;

    /// <summary>A form's diagnostics less the unused-field warnings of the fields it binds (<see cref="IsUnusedBoundField"/>).</summary>
    public static IReadOnlyList<JvmDiagnostic> WithoutUnusedBound(IReadOnlyList<JvmDiagnostic> list, string className, IReadOnlySet<string> bound)
    {
        ArgumentNullException.ThrowIfNull(list);
        return list.Any(d => IsUnusedBoundField(d, className, bound)) ? [.. list.Where(d => !IsUnusedBoundField(d, className, bound))] : list;
    }

    /// <summary>What the attribute of a .form text at an offset names in its bound class (its name or its value holding
    /// the offset): <c>bind-to-class</c> the class, <c>binding</c> a field; null for any other place.</summary>
    public static FormReference? ReferenceAt(string text, int offset)
    {
        foreach (FxmlElement element in FxmlElements.Scan(text))
        {
            if (offset < element.Start || offset > element.StartTagEnd)
            {
                continue;
            }
            foreach (FxmlAttribute attribute in element.Attributes)
            {
                if (offset < attribute.Start || offset > Math.Max(attribute.End, attribute.Start + attribute.Name.Length) || attribute.ValueStart < 0)
                {
                    continue;
                }
                string value = attribute.Value;
                string trimmed = value.Trim();
                string decoded = System.Net.WebUtility.HtmlDecode(trimmed);
                TextRange range = new(attribute.ValueStart + (value.Length - value.TrimStart().Length), trimmed.Length);
                return attribute.Name switch
                {
                    "bind-to-class" when element.Name == "form" && B.IsClassName(decoded) => new FormReference(FormReferenceKind.Class, decoded, range),
                    "binding" when FormTextEdits.IsIdentifier(decoded) => new FormReference(FormReferenceKind.Field, decoded, range),
                    _ => null,
                };
            }
        }
        return null;
    }

    /// <summary>The class read where it is the one named (its simple name; the first class where none is named) and has a
    /// body (closed, where <paramref name="closed"/>), else null.</summary>
    private static FxmlJavaController? Read(string text, string? className, bool closed = false)
    {
        FxmlJavaController read = FxmlJavaController.Parse(text, className);
        return read.BodyOpen < 0 || (closed && read.BodyClose < 0) || (className is not null && read.ClassName != className) ? null : read;
    }

    /// <summary>How a class is written in the bound class: its simple name where it is seen, or once imported (added to
    /// <paramref name="imports"/>); with its package where another import takes the simple name. Swing's classes are
    /// imported as <c>javax.swing.*</c> unless the class already names Swing's classes one by one.</summary>
    private static string TypeIn(FxmlJavaController read, string qualified, List<string> imports)
    {
        int dot = qualified.LastIndexOf('.');
        if (dot < 0)
        {
            return qualified;
        }
        string simple = qualified[(dot + 1)..];
        string package = qualified[..dot];
        // Explicit import clashes (e.g. import app.JFrame) shadow wildcards (import javax.swing.*), so check Clashes first.
        if (read.Clashes(qualified) || imports.Any(i => i != qualified && !i.EndsWith(".*", StringComparison.Ordinal) && B.Simple(i) == simple))
        {
            return qualified;
        }
        if (read.Sees(qualified) || imports.Contains(qualified) || imports.Contains(package + ".*"))
        {
            return simple;
        }
        bool oneByOne = read.Imports.Any(i => i.StartsWith(package + ".", StringComparison.Ordinal) && i.LastIndexOf('.') == dot && !i.EndsWith(".*", StringComparison.Ordinal));
        imports.Add(package == Swing && !oneByOne ? Swing + ".*" : qualified);
        return simple;
    }

    private static string FreeLambdaParameter(IReadOnlyList<string> taken, string field)
    {
        foreach (string candidate in new[] { "e", "ev", "event" })
        {
            if (candidate != field && !taken.Contains(candidate))
            {
                return candidate;
            }
        }
        for (int n = 1; ; n++)
        {
            string candidate = $"e{n}";
            if (candidate != field && !taken.Contains(candidate))
            {
                return candidate;
            }
        }
    }

    private static IEnumerable<TextEdit> Imports(FxmlJavaController read, List<string> imports, string newLine) =>
        B.ImportEdits(read, imports, newLine, ImportOrder);

    /// <summary>The indentation of the line an offset is on.</summary>
    private static string LineIndent(string text, int offset)
    {
        int line = B.LineStart(text, offset);
        return text[line..B.Indented(text, line)];
    }
}
