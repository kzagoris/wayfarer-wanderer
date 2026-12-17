using Avalonia.Controls;
using Avalonia.Layout;
using Passenger.Core;
using Passenger.Editor;
using Passenger.Text;
using WayfarerWanderer.App.Forms;
using WayfarerWanderer.App.Fxml;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.Jvm;
using A = WayfarerWanderer.App.Shell.AppActions;

namespace WayfarerWanderer.App;

/// <summary>A Swing form and its bound class (<c>bind-to-class</c>) kept in step, as IntelliJ's GUI Designer keeps them
/// (Step 5 of the Swing form designer): New GUI Form makes the pair; a field name set or given as a component goes in is
/// written into the class (<c>private JButton runMe;</c>), and renamed with its uses; a field name with no field is marked
/// in the Component Tree and the Property editor, with Create field; custom create writes <c>createUIComponents()</c>;
/// Create Listener (the component's menu, Ctrl+O) writes the listener in the class's constructor and shows it with the
/// caret in its method; Code › Generate › Form main() writes IntelliJ's <c>main</c>, binding the root as <c>panel1</c>
/// first where it is unbound; Class ↗ and Form ↗ jump between the two, and Go to Declaration on <c>bind-to-class</c> and
/// <c>binding</c> goes to the class and the field. The compiler's "value of the field … is not used" is left unsaid for a
/// field a form binds. The class is read from its open tab where it is open (unsaved edits and all), else from its file,
/// and edited as the FXML controller is (<see cref="EditController"/>): in place as one undo step, else written to disk.</summary>
public sealed partial class EditorWindow
{
    /// <summary>The most .form files a search for a class's form reads.</summary>
    private const int FormSearchLimit = 2000;

    /// <summary>The forms last found binding a class, kept a moment: menus ask for them at every opening.</summary>
    private (string Path, DateTime At, IReadOnlyList<(string Path, string Text)> Forms)? formsKept;

    /// <summary>Class ↗ on a .form tab (its bound class), Form ↗ on a .java tab a form binds (the form).</summary>
    public Button FormClassButton { get; } = new() { Content = "Class ↗", Classes = { StyleClasses.Caption }, VerticalAlignment = VerticalAlignment.Center, IsVisible = false };

    /// <summary>The bound class's side of the form designer, added with the designer.</summary>
    private void AddFormBoundClass()
    {
        FormDesigner.CheckBindingChange = CheckFormBindingChange;
        FormDesigner.BindingChanged += (_, change) => FollowFormBinding(change);
        FormDesigner.CustomCreateChanged += (_, changed) => FollowCustomCreate(changed.Node, changed.On);
        FormDesigner.BoundFields = model => FormBoundFieldsOf(SourcePath, model.BindToClass);
        FormDesigner.ListenerAsked += (_, node) => IdeErrors.Observe(AskFormListenerAsync(node));
        FormDesigner.FieldAsked += (_, node) => StatusText = CreateFormField(node);
        FormDesigner.MenuFor = FormComponentMenu;
        FormClassButton.Click += (_, _) => OpenFormCounterpart();
        ToolTip.SetShowOnDisabled(FormClassButton, true);
        EditorTabs.Tools.Children.Insert(EditorTabs.Tools.Children.IndexOf(FormModes) + 1, FormClassButton);

        Actions.Registry.Add(new IdeAction(A.CreateFormListener, "Create Listener…", "Swing Forms", _ => IdeErrors.Observe(AskFormListenerAsync(FormDesigner.Selected!)))
        {
            WhyNot = _ => !FormDesignShown ? "Create Listener works on a form's component in Design"
                : FormDesigner.Selected is not { } node ? "Choose a component in the form" : WhyNotFormListener(node),
            Words = ["Listener", "Event", "addActionListener", "addMouseListener"],
        });
        Actions.Registry.Add(new IdeAction(A.GenerateFormMain, "Form main()", "Code", _ => StatusText = GenerateFormMain() ?? StatusText)
        {
            WhyNot = _ => WhyNotFormMain(cached: true),
            Words = ["Generate", "main", "JFrame", "Swing"],
        });
        Actions.Registry.Add(new IdeAction(A.Generate, "Generate…", "Code", _ => ShowGenerateMenu())
        {
            WhyNot = _ => SourcePath is null || !Editor.IsVisible ? Refusals.NoFile : null,
            Words = ["Generate Code", "Form main()"],
        });
    }

    /// <summary>Code › Generate… (Alt+Insert): the generators that can run here, in a menu at the caret.</summary>
    private void ShowGenerateMenu()
    {
        ActionContext context = Actions.Registry.Context();
        MenuItem main = new() { Header = "Form main()", IsEnabled = Actions.Registry.WhyNot(A.GenerateFormMain, context) is null };
        ToolTip.SetTip(main, Actions.Registry.WhyNot(A.GenerateFormMain, context));
        ToolTip.SetShowOnDisabled(main, true);
        main.Click += (_, _) => Actions.Registry.Run(A.GenerateFormMain, context);
        ContextMenu menu = new() { ItemsSource = new Control[] { main }, Placement = Avalonia.Controls.PlacementMode.Pointer };
        menu.Open(Editor);
    }

    // Reading the bound class.

    /// <summary>A form's bound class as it stands, by its <c>bind-to-class</c> (null where the form names none): its
    /// source under the form's module's source folders, read from its tab or file, or why there is none to read.</summary>
    private FxmlControllerState? FormBoundClassOf(string? formPath, string? bindToClass)
    {
        if (bindToClass?.Trim() is not { Length: > 0 } named)
        {
            return null;
        }
        string simple = FxmlControllerBridge.Simple(named);
        if (!FxmlControllerBridge.IsClassName(named))
        {
            return new FxmlControllerState(simple, named, null, null, $"bind-to-class=\"{named}\" is not a class name");
        }
        if (FormClassSource(formPath, named) is not { } path)
        {
            return new FxmlControllerState(simple, named, null, null, $"{simple} is not found under the source folders");
        }
        if (ControllerText(path) is not { } text)
        {
            return new FxmlControllerState(simple, named, path, null, $"{Path.GetFileName(path)} could not be read");
        }
        FxmlJavaController read = FxmlJavaController.Parse(text, simple);
        return read.ClassName == simple
            ? new FxmlControllerState(simple, named, path, read, null)
            : new FxmlControllerState(simple, named, path, null, $"{Path.GetFileName(path)} declares no class {simple}");
    }

    /// <summary>The .java file of a form's bound class: under its module's Java source folders, else the folders a view's
    /// classes are looked up in (<see cref="ClassRoots"/>), inside the open folder; null where none is found.</summary>
    private string? FormClassSource(string? formPath, string qualified)
    {
        if (Session?.Root is not { } inside)
        {
            return null;
        }
        string relative = qualified.Replace('.', Path.DirectorySeparatorChar) + ".java";
        IEnumerable<string> roots = (formPath is null ? null : FormModuleOf(Session.Snapshot, formPath))?.SourceRoots
            .Where(r => r.Kind is JvmSourceKind.MainJava or JvmSourceKind.TestJava)
            .Select(r => r.Path) ?? [];
        string canonicalRoot = PathNames.Canonical(inside);
        foreach (string folder in roots.Concat(ClassRoots(formPath)))
        {
            string candidate = Path.GetFullPath(Path.Combine(folder, relative));
            if (PathNames.IsUnder(candidate, inside) && File.Exists(candidate) && PathNames.Within(PathNames.Canonical(candidate), canonicalRoot))
            {
                return candidate;
            }
        }
        return null;
    }

    /// <summary>Preflights a field-name rename against the bound Java class before editing the `.form`, so a refused
    /// rename (shadowed use, destination field collision, or read-only Java file) leaves both files untouched.</summary>
    private string? CheckFormBindingChange(FormNode node, string? was, string? now)
    {
        if (was is null || now is null || was == now || !FormTextEdits.IsIdentifier(now) || FormBoundClass.FieldTypeOf(node) is not { } type)
        {
            return null;
        }
        if (ShownFormClass(out _) is not { Path: { } path } bound || ControllerText(path) is not { } text)
        {
            return null;
        }
        FxmlJavaController? parsed = FxmlJavaController.Parse(text, bound.Name);
        if (parsed.Field(was) is null)
        {
            return null;
        }
        if (ControllerReadOnly(path))
        {
            return $"{Path.GetFileName(path)} is read-only, so {was} was kept";
        }
        FxmlControllerEdit? planned = FormBoundClass.RenameField(text, bound.Name, type, was, now, TextDocument.DetectLineEnding(text));
        return planned is { Added: false } ? planned.Words : null;
    }

    /// <summary>The bound class's fields, for the marks: null where the form names no class or it cannot be read.</summary>
    private FormBoundFields? FormBoundFieldsOf(string? formPath, string? bindToClass) =>
        FormBoundClassOf(formPath, bindToClass) is { Source: { } source } bound
            ? new FormBoundFields(bound.Name, source.Fields.Select(f => f.Name).ToHashSet(StringComparer.Ordinal))
            : null;

    /// <summary>The form shown's bound class, or why there is none to edit.</summary>
    private FxmlControllerState? ShownFormClass(out string why)
    {
        why = "This form names no bound class: set bind-to-class first";
        if (FormDesigner.Model is not { } model || SourcePath is not { } form)
        {
            why = "No form is shown in Design";
            return null;
        }
        FxmlControllerState? bound = FormBoundClassOf(form, model.BindToClass);
        if (bound is { Path: not null, Source: not null })
        {
            return bound;
        }
        why = bound?.Why ?? why;
        return null;
    }

    // Field names.

    /// <summary>A field name set, renamed or given as a component went in: the bound class's field added (or the old
    /// one renamed with its uses). A name removed leaves the field as it is, as IntelliJ does.</summary>
    private void FollowFormBinding(FormBindingChange change)
    {
        formsKept = null;
        if (change.Now is not { } now || !FxmlControllerBridge.IsIdentifier(now) || FormBoundClass.FieldTypeOf(change.Node) is not { } type)
        {
            FormDesigner.Refresh();
            return;
        }
        if (ShownFormClass(out _) is not { Path: { } path } bound)
        {
            return;
        }
        string? said = EditController(path, (text, newLine) => change.Was is { } was && FxmlControllerBridge.IsIdentifier(was) && was != now
            ? FormBoundClass.RenameField(text, bound.Name, type, was, now, newLine)
            : FormBoundClass.EnsureField(text, bound.Name, type, now, newLine));
        // A drop says what went in; the field written with it is shown by the tree.
        if (said is not null && !change.Dropped)
        {
            StatusText = said;
        }
        formsKept = null;
        FormDesigner.Refresh();
    }

    /// <summary>Create field: the field of a component's field name added to the bound class; what the status line says.</summary>
    public string CreateFormField(FormNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (node.Binding is not { } binding || FormBoundClass.FieldTypeOf(node) is not { } type)
        {
            return $"Give the {node.SimpleName} a field name first";
        }
        if (ShownFormClass(out string why) is not { Path: { } path } bound)
        {
            return why;
        }
        string said = EditController(path, (text, newLine) => FormBoundClass.EnsureField(text, bound.Name, type, binding, newLine))
            ?? $"{Path.GetFileName(path)} declares no class to add {binding} to";
        FormDesigner.Refresh();
        return said;
    }

    /// <summary>Custom create turned on: <c>createUIComponents()</c> added to the bound class where it has none.</summary>
    private void FollowCustomCreate(FormNode node, bool on)
    {
        if (!on || ShownFormClass(out _) is not { Path: { } path } bound)
        {
            return;
        }
        if (EditController(path, (text, newLine) => FormBoundClass.EnsureCreateUIComponents(text, bound.Name, newLine)) is { } said)
        {
            StatusText = $"{node.Label} is made by createUIComponents(): {said}";
        }
    }

    // Create Listener.

    /// <summary>Why Create Listener cannot run on a component, or null.</summary>
    private string? WhyNotFormListener(FormNode node)
    {
        if (node.Kind == FormNodeKind.Form || FormBoundClass.FieldTypeOf(node) is null)
        {
            return $"A {node.SimpleName} takes no listener";
        }
        if (node.Binding is null)
        {
            return $"Give the {node.SimpleName} a field name first: the listener is added through its field";
        }
        return ShownFormClass(out string why) is null ? why : null;
    }

    /// <summary>Create Listener on a component: the listener and its methods asked for, then written
    /// (<see cref="CreateFormListener"/>).</summary>
    private async Task AskFormListenerAsync(FormNode node)
    {
        if (WhyNotFormListener(node) is { } why)
        {
            StatusText = why;
            return;
        }
        FormListenerDialog dialog = new(node.Label, FormBoundClass.ListenersOf(node.ClassName));
        if (await dialog.ShowDialog<FormListenerChoice?>(this) is not { } choice)
        {
            return;
        }
        if (CreateFormListener(node, choice.Listener.Name, choice.Methods, choice.Lambda) is { } refused)
        {
            StatusText = refused;
        }
    }

    /// <summary>Writes a listener of a component into the bound class's constructor (<see cref="FormBoundClass.CreateListener"/>):
    /// the class shown, as one undo step, with the caret in the listener's method. Null where it was written, else why not.</summary>
    public string? CreateFormListener(FormNode asked, string listener, IReadOnlyList<string> methods, bool lambda)
    {
        ArgumentNullException.ThrowIfNull(asked);
        FormNode node = FormDesigner.Model is { } model ? (asked.Id is { Length: > 0 } id ? model.NodeById(id) : model.NodeNamedAt(asked.NameStart)) ?? asked : asked;
        if (WhyNotFormListener(node) is { } why)
        {
            return why;
        }
        FxmlControllerState bound = ShownFormClass(out _)!;
        string path = bound.Path!;
        string field = node.Binding!;
        string type = FormBoundClass.FieldTypeOf(node)!;
        if (FormBoundClass.ListenerOf(node.ClassName, listener) is not { } chosen)
        {
            return $"A {node.SimpleName} takes no {listener}";
        }
        string classText = ControllerText(path) ?? string.Empty;
        if (FormBoundClass.CreateListener(classText, bound.Name, field, type, chosen, methods, lambda, TextDocument.DetectLineEnding(classText)) is null)
        {
            return $"{Path.GetFileName(path)} declares no class {bound.Name} to add the listener to";
        }
        if (ControllerReadOnly(path))
        {
            return $"{Path.GetFileName(path)} is read-only, so the listener was not added";
        }
        if (!TryOpen(path))
        {
            return StatusText;
        }
        // Laid out at the class's width first: Design gave the editor none, and a caret moved into a zero-width editor
        // scrolls it sideways to keep the caret in view.
        UpdateLayout();
        TextDocument document = Editor.Document;
        if (FormBoundClass.CreateListener(document.Snapshot.ToString(), bound.Name, field, type, chosen, methods, lambda, document.LineEnding) is not { } edit)
        {
            Editor.Focus();
            return $"{Path.GetFileName(path)} declares no class {bound.Name} to add the listener to";
        }
        Editor.ApplyEdits(edit.Edits, SelectionSet.Single(edit.Caret));
        Editor.Focus();
        StatusText = edit.Words;
        return null;
    }

    /// <summary>A component's menu on its tree row or the canvas: Create Listener…, and Create field where the bound class
    /// lacks its field, else Go to Field.</summary>
    private IReadOnlyList<Control>? FormComponentMenu(FormNode node)
    {
        List<Control> items = [];
        MenuItem listener = new() { Header = "Create Listener…", Tag = A.CreateFormListener, InputGesture = new Avalonia.Input.KeyGesture(Avalonia.Input.Key.O,
            OperatingSystem.IsMacOS() ? Avalonia.Input.KeyModifiers.Meta : Avalonia.Input.KeyModifiers.Control) };
        string? why = WhyNotFormListener(node);
        listener.IsEnabled = why is null;
        ToolTip.SetTip(listener, why);
        ToolTip.SetShowOnDisabled(listener, true);
        listener.Click += (_, _) => IdeErrors.Observe(AskFormListenerAsync(node));
        items.Add(listener);
        if (node.Binding is { } binding && FormDesigner.Fields is { } fields && FormBoundClass.FieldTypeOf(node) is not null)
        {
            if (fields.Lacks(node))
            {
                MenuItem create = new() { Header = $"Create Field {binding}" };
                create.Click += (_, _) => StatusText = CreateFormField(node);
                items.Add(create);
            }
            else
            {
                MenuItem go = new() { Header = $"Go to Field {binding}" };
                go.Click += (_, _) => GoToFormField(binding);
                items.Add(go);
            }
        }
        return items;
    }

    /// <summary>The bound class's field of a name shown, or the status line says why not.</summary>
    private void GoToFormField(string field)
    {
        if (ShownFormClass(out string why) is not { Path: { } path, Source: { } source })
        {
            StatusText = why;
            return;
        }
        if (source.Field(field) is { } declared)
        {
            NavigateTo(path, FxmlControllerBridge.PositionOf(source.Text, declared.NameStart));
            return;
        }
        StatusText = $"{source.ClassName} has no field {field}";
    }

    // Form main().

    /// <summary>Why Form main() cannot run on the file shown, or null: it runs in a .java class a form binds.</summary>
    private string? WhyNotFormMain(bool cached = false)
    {
        if (SourcePath is not { } path || !Editor.IsVisible || !Path.GetExtension(path).Equals(".java", StringComparison.OrdinalIgnoreCase))
        {
            return "Form main() is for a class bound to a GUI form: open its .java file";
        }
        return FormsBinding(path, Editor.Document.Snapshot.ToString(), cached).Count == 0 ? $"No GUI form binds {Path.GetFileNameWithoutExtension(path)}" : null;
    }

    /// <summary>Code › Generate › Form main() in the class shown: IntelliJ's <c>main</c> written (<see cref="FormBoundClass.FormMain"/>),
    /// the form's root bound as <c>panel1</c> first where it is unbound (in the form, then the field in the class). Null
    /// where it was written, else why not.</summary>
    public string? GenerateFormMain()
    {
        if (WhyNotFormMain() is { } why)
        {
            return why;
        }
        string path = SourcePath!;
        TextDocument document = Editor.Document;
        (string formPath, string formText) = FormsBinding(path, document.Snapshot.ToString(), cached: false)[0];
        FormDocumentModel model = FormDocumentModel.Parse(formText);
        if (model.Root is not { } root)
        {
            return $"{Path.GetFileName(formPath)} has no root component";
        }
        string rootType = FormBoundClass.FieldTypeOf(root) ?? $"{FormBoundClass.Swing}.JPanel";
        string? rootField = root.Binding;
        string simple = Path.GetFileNameWithoutExtension(path);
        if (FormBoundClass.FormMain(document.Snapshot.ToString(), simple, rootField ?? "panel1", rootType, document.LineEnding) is not { } planned)
        {
            return $"{Path.GetFileName(path)} declares no class {simple}";
        }
        if (!planned.Added)
        {
            NavigateTo(path, FxmlControllerBridge.PositionOf(document.Snapshot.ToString(), planned.Caret));
            return planned.Words;
        }
        if (document.IsReadOnly)
        {
            return $"{Path.GetFileName(path)} is read-only";
        }
        string? bound = null;
        if (rootField is null)
        {
            // The root bound first, as IntelliJ asks: main() reaches the form through the root's field.
            // Pick a name unused by both the form and existing Java fields so an unrelated `int panel1` is not reused.
            HashSet<string> javaFields = [.. FxmlJavaController.Parse(document.Snapshot.ToString(), simple).Fields.Select(f => f.Name)];
            string named = SuggestFreeRootBinding(model, root.ClassName, javaFields);
            if (ControllerReadOnly(formPath))
            {
                return $"{Path.GetFileName(formPath)} is read-only, so its root could not be bound";
            }
            if (!TryEditBoundFile(formPath, (text, _) =>
            {
                FormDocumentModel now = FormDocumentModel.Parse(text);
                return now.Root is { } top && FormTextEdits.SetBinding(now, top, named) is { } edit
                    ? new FxmlControllerEdit(edit.Edits, edit.Select, true, $"Bound the root of {Path.GetFileName(formPath)} as {named}")
                    : null;
            }, out string? formResult))
            {
                return formResult ?? $"The root of {Path.GetFileName(formPath)} could not be bound";
            }
            bound = formResult;
            rootField = named;
            formsKept = null;
        }
        FxmlControllerEdit made = FormBoundClass.FormMain(document.Snapshot.ToString(), simple, rootField, rootType, document.LineEnding)!;
        Editor.ApplyEdits(made.Edits, SelectionSet.Single(made.Caret));
        Editor.Focus();
        StatusText = bound is null ? made.Words : $"{bound}; {made.Words}";
        return null;
    }

    private static string SuggestFreeRootBinding(FormDocumentModel model, string className, HashSet<string> javaFields)
    {
        string stem = FormCatalog.FieldStem(className);
        HashSet<string> formFields = [.. model.Nodes.Select(n => n.Binding).OfType<string>()];
        for (int n = 1; ; n++)
        {
            string candidate = $"{stem}{n}";
            if (!formFields.Contains(candidate) && !javaFields.Contains(candidate))
            {
                return candidate;
            }
        }
    }

    /// <summary>Edits an open tab or closed file, returning true only when the edit actually applied and saved.</summary>
    private bool TryEditBoundFile(string path, Func<string, string, FxmlControllerEdit?> make, out string? message)
    {
        string full = Path.GetFullPath(path);
        if (documents.TryGetValue(full, out var open))
        {
            if (open.Document.IsReadOnly)
            {
                message = $"{Path.GetFileName(path)} is read-only";
                return false;
            }
            string text = open.Document.Snapshot.ToString();
            if (make(text, open.Document.LineEnding) is not { } edit)
            {
                message = null;
                return false;
            }
            if (!edit.Added)
            {
                message = edit.Words;
                return false;
            }
            SelectionSet after = SelectionSet.Single(edit.Caret);
            if (ReferenceEquals(open.Document, Editor.Document))
            {
                Editor.ApplyEdits(edit.Edits, after);
            }
            else
            {
                open.Document.Edit(edit.Edits, EditorTabs.ViewOf(open).Selections, after);
                EditorTabs.Remember(open, after, EditorTabs.ViewOf(open).Scroll);
            }
            message = edit.Words;
            return true;
        }
        try
        {
            if (FileText.Load(full) is not { } file)
            {
                message = $"{Path.GetFileName(path)} could not be read";
                return false;
            }
            if (make(file.Text, TextDocument.DetectLineEnding(file.Text)) is not { } edit)
            {
                message = null;
                return false;
            }
            if (!edit.Added)
            {
                message = edit.Words;
                return false;
            }
            string changed = file.Text;
            foreach (TextEdit change in edit.Edits.OrderByDescending(e => e.Start))
            {
                changed = changed.Remove(change.Start, change.Length).Insert(change.Start, change.Text);
            }
            FileText.SaveOver(full, file, changed);
            controllerTexts.Remove(path);
            message = $"{edit.Words} ({Path.GetFileName(path)} saved)";
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            message = $"{Path.GetFileName(path)} could not be written: {error.Message}";
            return false;
        }
    }

    // Navigation.

    /// <summary>Class ↗ follows the shown .form's bound class; Form ↗ shows on a .java class a form next to it binds (or an
    /// open form does).</summary>
    private void FormClassButtonFollowsFile(string? path, bool form)
    {
        if (form)
        {
            FormClassButton.Content = "Class ↗";
            FormClassButton.IsVisible = true;
            FxmlControllerState? bound = FormBoundClassOf(path, FormDocumentModel.Parse(Editor.Document.Snapshot.ToString()).BindToClass);
            FormClassButton.IsEnabled = bound?.Path is not null;
            ToolTip.SetTip(FormClassButton, bound?.Path is { } source ? $"Open {Path.GetFileName(source)}" : bound?.Why ?? "This form names no bound class");
            return;
        }
        bool java = path is not null && Path.GetExtension(path).Equals(".java", StringComparison.OrdinalIgnoreCase);
        string? beside = java ? FormBesides(path!, Editor.Document.Snapshot.ToString()) : null;
        FormClassButton.Content = "Form ↗";
        FormClassButton.IsVisible = beside is not null;
        FormClassButton.IsEnabled = true;
        ToolTip.SetTip(FormClassButton, beside is null ? null : $"Open {Path.GetFileName(beside)}");
    }

    /// <summary>Class ↗: the bound class opened; Form ↗: the form binding the class shown.</summary>
    private void OpenFormCounterpart()
    {
        if (SourcePath is not { } path)
        {
            return;
        }
        if (IsForm(path))
        {
            FxmlControllerState? bound = FormBoundClassOf(path, FormDocumentModel.Parse(Editor.Document.Snapshot.ToString()).BindToClass);
            if (bound?.Path is { } source && TryOpen(source))
            {
                Editor.Focus();
                return;
            }
            StatusText = bound?.Why ?? "This form names no bound class";
            return;
        }
        if (FormsBinding(path, Editor.Document.Snapshot.ToString(), cached: false) is [{ } found, ..])
        {
            TryOpen(found.Path);
            return;
        }
        StatusText = $"No GUI form binds {Path.GetFileNameWithoutExtension(path)}";
    }

    /// <summary>What Go to Declaration reaches at an offset of a form: the stretch of <c>bind-to-class</c>'s or a
    /// <c>binding</c>'s value, with where its class or field is declared (null, with why, where it is not found); null
    /// where the offset is in neither.</summary>
    private (TextRange Range, (string Path, TextPosition At)? Target, string Why)? FormReferenceAt(string formPath, string formText, int offset)
    {
        if (FormBoundClass.ReferenceAt(formText, offset) is not { } reference)
        {
            return null;
        }
        FormDocumentModel model = FormDocumentModel.Parse(formText);
        FxmlControllerState? bound = FormBoundClassOf(formPath, model.BindToClass);
        if (bound is not { Path: { } path, Source: { } source })
        {
            return (reference.Range, null, bound?.Why ?? "This form names no bound class");
        }
        int? at = reference.Kind == FormReferenceKind.Class
            ? Math.Max(0, source.ClassNameStart)
            : source.Field(reference.Name)?.NameStart;
        return at is { } found
            ? (reference.Range, (path, FxmlControllerBridge.PositionOf(source.Text, found)), string.Empty)
            : (reference.Range, null, $"{bound.Name} has no field {reference.Name}: Create field in the Property editor adds it");
    }

    // Finding a class's forms.

    /// <summary>The class a .java file declares, with its package (its file's name the class's), or null.</summary>
    private static string? QualifiedClassOf(string javaPath, string text) =>
        FxmlJavaController.Parse(text, Path.GetFileNameWithoutExtension(javaPath)) is { ClassName: { } name, QualifiedName: { } qualified }
            && name == Path.GetFileNameWithoutExtension(javaPath) ? qualified : null;

    /// <summary>A form binding a .java file's class (using the same module-aware lookup as Form ↗ navigation, with open
    /// forms taking precedence over disk).</summary>
    private string? FormBesides(string javaPath, string javaText) =>
        FormsBinding(javaPath, javaText, cached: true) is [{ Path: var form }, ..] ? form : null;

    /// <summary>The forms binding a .java file's class, with their texts (an open form's as it stands): the open forms, then
    /// those under the class's module's source folders and the folders classes are looked up in. Kept a moment where
    /// <paramref name="cached"/>, as menus ask at every opening.</summary>
    private IReadOnlyList<(string Path, string Text)> FormsBinding(string javaPath, string javaText, bool cached)
    {
        if (cached && formsKept is { } kept && PathNames.Same(kept.Path, javaPath) && DateTime.UtcNow - kept.At < TimeSpan.FromSeconds(3))
        {
            return kept.Forms;
        }
        List<(string Path, string Text)> found = [];
        if (QualifiedClassOf(javaPath, javaText) is { } qualified)
        {
            HashSet<string> seen = new(PathNames.Comparer);
            foreach (string open in documents.Keys.Where(IsForm))
            {
                string text = documents[open].Document.Snapshot.ToString();
                seen.Add(PathNames.Canonical(open));
                if (BindsThisJavaFile(open, text, qualified, javaPath))
                {
                    found.Add((open, text));
                }
            }
            IEnumerable<string> roots = FormModuleOf(Session?.Snapshot, javaPath)?.SourceRoots.Select(r => r.Path) ?? [];
            int read = 0;
            bool capped = false;
            foreach (string root in roots.Concat(ClassRoots(javaPath)).Append(Path.GetDirectoryName(javaPath)!).Where(Directory.Exists).Distinct(PathNames.Comparer))
            {
                if (capped)
                {
                    break;
                }
                foreach (string form in FormFilesUnder(root))
                {
                    if (!seen.Add(PathNames.Canonical(form)))
                    {
                        continue;
                    }
                    if (++read > FormSearchLimit)
                    {
                        capped = true;
                        break;
                    }
                    try
                    {
                        string text = File.ReadAllText(form);
                        if (BindsThisJavaFile(form, text, qualified, javaPath))
                        {
                            found.Add((form, text));
                        }
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                    {
                        // A form that cannot be read binds nothing here.
                    }
                }
            }
        }
        formsKept = (javaPath, DateTime.UtcNow, found);
        return found;
    }

    private bool BindsThisJavaFile(string formPath, string formText, string qualified, string javaPath)
    {
        if (!BindsClass(formText, qualified))
        {
            return false;
        }
        // In multi-module workspaces, ensure the form's module resolves this class name to THIS .java file, not another module's.
        return FormClassSource(formPath, qualified) is not { } resolved || PathNames.SameFile(resolved, javaPath);
    }

    /// <summary>The .form files under a folder, build output, tool folders and links passed over.</summary>
    private static IEnumerable<string> FormFilesUnder(string root)
    {
        Stack<string> folders = new([root]);
        while (folders.Count > 0)
        {
            string folder = folders.Pop();
            string[] forms, inner;
            try
            {
                forms = Directory.GetFiles(folder, "*.form");
                inner = Directory.GetDirectories(folder);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                continue;
            }
            foreach (string form in forms)
            {
                yield return form;
            }
            foreach (string next in inner.OrderByDescending(d => d, StringComparer.Ordinal))
            {
                if (!NotViewFolders.Contains(Path.GetFileName(next)) && !FreedesktopTrash.IsDriveTrash(next) && !new DirectoryInfo(next).Attributes.HasFlag(FileAttributes.ReparsePoint))
                {
                    folders.Push(next);
                }
            }
        }
    }

    /// <summary>Whether a form's text binds a class (its <c>bind-to-class</c>).</summary>
    private static bool BindsClass(string formText, string qualified) =>
        formText.Contains("bind-to-class", StringComparison.Ordinal) && FormDocumentModel.Parse(formText).BindToClass?.Trim() == qualified;

    /// <summary>A .java file's diagnostics less the "value of the field … is not used" warnings of the fields a form binds
    /// (IntelliJ leaves them unsaid: the form sets those fields).</summary>
    private IReadOnlyList<JvmDiagnostic> WithoutFormBoundWarnings(string path, IReadOnlyList<JvmDiagnostic> list)
    {
        if (!Path.GetExtension(path).Equals(".java", StringComparison.OrdinalIgnoreCase) || !list.Any(d => FormBoundClass.UnusedFieldNamed(d) is not null)
            || ControllerText(path) is not { } text)
        {
            return list;
        }
        HashSet<string> bound = new(StringComparer.Ordinal);
        foreach ((_, string form) in FormsBinding(path, text, cached: true))
        {
            bound.UnionWith(FormDocumentModel.Parse(form).Nodes.Select(n => n.Binding).OfType<string>());
        }
        return bound.Count == 0 ? list : FormBoundClass.WithoutUnusedBound(list, Path.GetFileNameWithoutExtension(path), bound);
    }

    // New GUI Form.

    /// <summary>The package a GUI form made in a folder goes in: the folder's path under the Java source folder holding
    /// it (main or test); before the project is read, under a conventional root or the open folder's <c>src</c>. Null
    /// outside a Java source folder, or for a folder whose path is no package.</summary>
    private string? GuiFormPackage(string folder)
    {
        string canonical = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        string? root = Session?.Snapshot?.Modules.SelectMany(m => m.SourceRoots)
            .Where(r => r.Kind is JvmSourceKind.MainJava or JvmSourceKind.TestJava)
            .Select(r => Path.TrimEndingDirectorySeparator(Path.GetFullPath(r.Path)))
            .Where(r => PathNames.Within(canonical, r))
            .OrderByDescending(r => r.Length)
            .FirstOrDefault();
        if (root is null && Session?.Snapshot is null)
        {
            root = ConventionalRoot(canonical);
            if (root is null && Session?.Root is { } open && Path.Combine(open, "src") is var src && PathNames.Within(canonical, src))
            {
                root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(src));
            }
        }
        if (root is null)
        {
            return null;
        }
        string below = Path.GetRelativePath(root, canonical);
        string[] parts = below == "." ? [] : below.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return parts.All(FxmlControllerBridge.IsIdentifier) ? string.Join('.', parts) : null;
    }

    /// <summary>New GUI Form: IntelliJ's dialog, then the pair made (<see cref="CreateGuiForm"/>).</summary>
    private async Task AskGuiFormAsync(string into)
    {
        NewGuiFormDialog dialog = new(asked => WhyNotGuiForm(into, asked, out _, out _));
        if (await dialog.ShowDialog<NewGuiForm?>(this) is { } asked && CreateGuiForm(into, asked) is { } problem)
        {
            StatusText = problem;
        }
    }

    /// <summary>Why a GUI form cannot be made in a folder as asked, or null; the form's file and the class's (null where
    /// none is made) where it can.</summary>
    private string? WhyNotGuiForm(string into, NewGuiForm asked, out string formPath, out string? classPath)
    {
        formPath = string.Empty;
        classPath = null;
        string name = asked.FormName.Trim();
        if (name.EndsWith(".form", StringComparison.OrdinalIgnoreCase))
        {
            name = name[..^".form".Length];
        }
        if (name.Length == 0)
        {
            return "A form name is needed";
        }
        if (Invalid(name) is { } problem)
        {
            return problem;
        }
        if (name.Contains('/', StringComparison.Ordinal) || name.Contains('\\', StringComparison.Ordinal))
        {
            return $"{name} is not a form name";
        }
        if (GuiFormPackage(into) is null)
        {
            return $"{Path.GetFileName(Path.TrimEndingDirectorySeparator(into))} is no Java source folder";
        }
        if (Session?.Root is { } workspace && !PathNames.Within(PathNames.Canonical(into), PathNames.Canonical(workspace)))
        {
            return $"{Path.GetFileName(Path.TrimEndingDirectorySeparator(into))} is outside the open folder";
        }
        formPath = Path.GetFullPath(Path.Combine(into, name + ".form"));
        if (Stands(formPath))
        {
            return $"{name}.form is already there";
        }
        if (!asked.BoundClass)
        {
            return null;
        }
        string type = asked.ClassName.Trim();
        if (!IsJavaTypeName(type))
        {
            return $"{(type.Length == 0 ? "A class name" : type)} is {(type.Length == 0 ? "needed" : "not a class name")}";
        }
        classPath = Path.GetFullPath(Path.Combine(into, type + ".java"));
        return Stands(classPath) ? $"{type}.java is already there" : null;
    }

    private static readonly HashSet<string> RestrictedTypeNames = ["_", "var", "record", "yield", "sealed", "permits"];

    private static bool IsJavaTypeName(string name) =>
        FormTextEdits.IsIdentifier(name) && !RestrictedTypeNames.Contains(name);

    /// <summary>New GUI Form: <c>Name.form</c> (a root JPanel with the base layout manager, a 1 × 1 grid for
    /// GridLayoutManager) and, where asked, its bound class <c>public class Name { }</c> in the folder's package, the
    /// form opened in Design. A file there already is never written over. Null when made, else why not.</summary>
    public string? CreateGuiForm(string into, NewGuiForm asked)
    {
        ArgumentNullException.ThrowIfNull(asked);
        if (WhyNotGuiForm(into, asked, out string formPath, out string? classPath) is { } why)
        {
            return why;
        }
        string package = GuiFormPackage(into)!;
        string? bindToClass = classPath is null ? null : package.Length == 0 ? asked.ClassName.Trim() : $"{package}.{asked.ClassName.Trim()}";
        string formText = FormTextEdits.NewForm(bindToClass, asked.LayoutManager, FormTextEdits.NewId(FormDocumentModel.Parse(string.Empty)));
        string? classText = classPath is null ? null
            : (package.Length == 0 ? string.Empty : $"package {package};\n\n") + $"public class {asked.ClassName.Trim()} {{\n}}\n";
        try
        {
            Directory.CreateDirectory(into);
            if (classPath is not null && FileText.SaveNewOnly(classPath, classText!) is null)
            {
                return $"{Path.GetFileName(classPath)} is already there";
            }
            if (FileText.SaveNewOnly(formPath, formText) is null)
            {
                TakeBack(classPath, classText);
                return $"{Path.GetFileName(formPath)} is already there";
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            TakeBack(classPath, classText);
            return NotMade(Path.GetFileName(formPath), error);
        }
        CameOrWent(classPath is null ? [formPath] : [classPath, formPath]);
        formsKept = null;
        OpenFromExplorer(formPath);
        Explorer.Reveal(formPath);
        if (IsForm(SourcePath))
        {
            ChooseFormMode(FormViewMode.Design);
        }
        return null;

        // The pair is made whole or not at all: a class made for a form that could not be is taken back, while it is
        // still the file written here.
        void TakeBack(string? made, string? text)
        {
            try
            {
                if (made is not null && FileText.Load(made)?.Text.ReplaceLineEndings("\n") == text)
                {
                    File.Delete(made);
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
            }
        }
    }
}
