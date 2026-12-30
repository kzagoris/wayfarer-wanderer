using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.Layout;
using Passenger.Core;
using Passenger.Editor;
using Passenger.Text;
using WayfarerWanderer.App.Fxml;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Workspace;

namespace WayfarerWanderer.App;

/// <summary>A .fxml view and its <c>fx:controller</c> kept in step (Step 5 of the JavaFX designer): the Inspector's Bind
/// @FXML adds the <c>fx:id</c>'s <c>@FXML</c> field to the controller, its Create Handler sets the event's
/// <c>#handler</c> in the view and makes the <c>@FXML</c> method in the controller (or goes to the one there), and Go to
/// Declaration on <c>fx:controller</c>, <c>fx:id</c> or <c>onAction="#…"</c> goes to the class, field or method. The
/// controller is read from its open tab where it is open (unsaved edits and all), else from its file; an open one is
/// edited in place as one undo step, a closed one written as it was stored. FXML ↗ on a controller opens its view.</summary>
public sealed partial class EditorWindow
{
    /// <summary>The folders a search for a controller's view passes over.</summary>
    private static readonly HashSet<string> NotViewFolders = new(StringComparer.OrdinalIgnoreCase) { ".git", ".gradle", ".idea", "target", "build", "out", "node_modules", "bin", "obj" };

    /// <summary>Controllers read from disk, kept while their file is unchanged: the Inspector asks at every caret move.</summary>
    private readonly Dictionary<string, (DateTime Written, long Length, string Text)> controllerTexts = new(PathNames.Comparer);

    /// <summary>A view's controller as it stands, or null where the view names none.</summary>
    private FxmlControllerState? FxmlControllerOf(string? viewPath, string viewText)
    {
        string? path = FxmlControllerPath(viewPath, viewText, out string? named, out string why);
        if (named is null)
        {
            return null;
        }
        string simple = FxmlControllerBridge.Simple(named);
        if (path is null)
        {
            return new FxmlControllerState(simple, named, null, null, why);
        }
        if (!Path.GetExtension(path).Equals(".java", StringComparison.OrdinalIgnoreCase))
        {
            return new FxmlControllerState(simple, named, path, null, $"@FXML binding is for Java controllers: {Path.GetFileName(path)} is not one");
        }
        if (ControllerText(path) is not { } text)
        {
            return new FxmlControllerState(simple, named, path, null, $"{Path.GetFileName(path)} could not be read");
        }
        FxmlJavaController read = FxmlJavaController.Parse(text, simple);
        // Only the class named: a helper class left in the file (the controller being renamed) is never edited.
        return read.ClassName == simple
            ? new FxmlControllerState(simple, named, path, read, null)
            : new FxmlControllerState(simple, named, path, null, $"{Path.GetFileName(path)} declares no class {simple}");
    }

    /// <summary>A view's Java controller as read, for completion and marks; null where there is none to read.</summary>
    private FxmlJavaController? FxmlJavaControllerFor(string viewPath, string viewText) => FxmlControllerOf(viewPath, viewText)?.Source;

    /// <summary>A controller's text: its open tab's, else its file's (kept while the file is unchanged); null where it
    /// cannot be read.</summary>
    private string? ControllerText(string path)
    {
        if (FindOpenDocument(Path.GetFullPath(path)) is { } open)
        {
            return open.Snapshot.ToString();
        }
        try
        {
            FileInfo file = new(path);
            if (controllerTexts.TryGetValue(path, out var kept) && kept.Written == file.LastWriteTimeUtc && kept.Length == file.Length)
            {
                return kept.Text;
            }
            if (FileText.Load(path) is not { } read)
            {
                return null;
            }
            controllerTexts[path] = (file.LastWriteTimeUtc, file.Length, read.Text);
            return read.Text;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Bind @FXML: the element's <c>fx:id</c> added to the controller as <c>@FXML private Type id;</c> (or the
    /// field there marked <c>@FXML</c>), the view left shown.</summary>
    public void BindFxmlField(FxmlNode asked)
    {
        if (FxmlDesigner.Model is not { } model || SourcePath is not { } view)
        {
            return;
        }
        FxmlNode node = model.NodeNamedAt(asked.NameStart) ?? asked;
        string? id = node.Id?.Trim();
        if (!FxmlControllerBridge.IsIdentifier(id))
        {
            StatusText = "Give the element an fx:id that is a Java name first";
            return;
        }
        if (FxmlControllerOf(view, model.Text) is not { Path: { } path, Source: not null } controller)
        {
            StatusText = FxmlControllerOf(view, model.Text)?.Why ?? "This view names no fx:controller";
            return;
        }
        string? type = FxmlControllerBridge.QualifiedType(model, node, qualified => ClassSource(view, qualified) is not null);
        if (type is null && controller.Source.Field(id!) is null)
        {
            StatusText = $"Which class {node.ClassName} makes is not known: import it by name in the view";
            return;
        }
        StatusText = EditController(path, (text, newLine) => FxmlControllerBridge.EnsureFxmlField(text, controller.Name, type ?? node.ClassName, id!, newLine))
            ?? $"{Path.GetFileName(path)} declares no class to add {id} to";
        FxmlDesigner.Refresh();
    }

    /// <summary>Create Handler: the event set to its handler in the view (<c>onAction="#onConvert"</c>), the handler made
    /// in the controller where it is not there, and the controller shown with the caret in it (in the new method's body,
    /// or on the name of the one there).</summary>
    public void CreateFxmlHandler(FxmlNode asked, string attribute)
    {
        if (FxmlDesigner.Model is not { } model || SourcePath is not { } view)
        {
            return;
        }
        FxmlNode node = model.NodeNamedAt(asked.NameStart) ?? asked;
        if (FxmlControllerOf(view, model.Text) is not { Path: { } path, Source: not null } controller)
        {
            StatusText = FxmlControllerOf(view, model.Text)?.Why ?? "This view names no fx:controller";
            return;
        }
        string handler = FxmlControllerBridge.HandlerNameFor(model, node, attribute, controller.Source);
        // The controller must take the handler before the view names it: a #handler left without its method fails to load.
        string eventType = FxmlControllerBridge.EventTypeOf(attribute);
        string controllerText = ControllerText(path) ?? string.Empty;
        FxmlControllerEdit? planned = FxmlControllerBridge.EnsureEventHandler(controllerText, controller.Name, handler, eventType, TextDocument.DetectLineEnding(controllerText));
        if (planned is null)
        {
            StatusText = $"{Path.GetFileName(path)} declares no class to add {handler} to";
            return;
        }
        if (planned.Added && ControllerReadOnly(path))
        {
            StatusText = $"{Path.GetFileName(path)} is read-only, so {handler} was not added";
            return;
        }
        if (node.Attribute(attribute)?.Trim() != "#" + handler && !FxmlDesigner.SetProperty(node, attribute, "#" + handler))
        {
            StatusText = $"{Path.GetFileName(view)} could not be changed";
            return;
        }
        if (!TryOpen(path))
        {
            return;
        }
        // Laid out at the controller's width first: Design gave the editor none, and a caret moved into a zero-width
        // editor scrolls it sideways to keep the caret in view.
        UpdateLayout();
        TextDocument document = Editor.Document;
        string text = document.Snapshot.ToString();
        if (FxmlControllerBridge.EnsureEventHandler(text, controller.Name, handler, eventType, document.LineEnding) is not { } edit)
        {
            StatusText = $"{Path.GetFileName(path)} declares no class to add {handler} to";
            Editor.Focus();
            return;
        }
        if (!edit.Added)
        {
            NavigateTo(path, FxmlControllerBridge.PositionOf(text, edit.Caret));
            StatusText = edit.Words;
            return;
        }
        if (document.IsReadOnly)
        {
            StatusText = $"{Path.GetFileName(path)} is read-only, so {handler} was not added";
            Editor.Focus();
            return;
        }
        Editor.ApplyEdits(edit.Edits, SelectionSet.Single(edit.Caret));
        Editor.Focus();
        StatusText = edit.Words;
    }

    /// <summary>An <c>fx:id</c> or an event's <c>#handler</c> changed in the Inspector from one Java name to another: the
    /// controller's field or method of the old name renamed with its uses, where nothing else in the view still names
    /// it and the controller has none of the new name already (the view then names that one).</summary>
    private void FollowFxmlRename(string name, string? was, string value)
    {
        FxmlReferenceKind kind;
        string? old, now;
        if (name == "fx:id")
        {
            (kind, old, now) = (FxmlReferenceKind.Field, was?.Trim(), value.Trim());
        }
        else if (name.StartsWith("on", StringComparison.Ordinal) && was?.Trim() is ['#', ..] before && value.Trim() is ['#', ..] after)
        {
            (kind, old, now) = (FxmlReferenceKind.Handler, before[1..].Trim(), after[1..].Trim());
        }
        else
        {
            return;
        }
        if (!FxmlControllerBridge.IsIdentifier(old) || !FxmlControllerBridge.IsIdentifier(now) || old == now || SourcePath is not { } view)
        {
            return;
        }
        string text = Editor.Document.Snapshot.ToString();
        if (FxmlElements.Scan(text).SelectMany(e => e.Attributes).Select(FxmlControllerBridge.ReferenceOf).Any(r => r is not null && r.Kind == kind && r.Name == old))
        {
            // Another element still names it (a shared handler): it stays.
            return;
        }
        if (RenameInController(view, text, kind, old!, now!) is { } said)
        {
            StatusText = said;
        }
        FxmlDesigner.Refresh();
    }

    /// <summary>The view's controller's field or method renamed (<see cref="FxmlControllerBridge.RenameMember"/>), the
    /// open .fxml files' marks checked again; what the status line says of it, or null where there was nothing to rename
    /// (no Java controller read, no such member, or one of the new name there already).</summary>
    private string? RenameInController(string view, string viewText, FxmlReferenceKind kind, string old, string now)
    {
        if (FxmlControllerOf(view, viewText) is not { Path: { } path, Source: not null } controller)
        {
            return null;
        }
        if (Session?.WhyNotWhole() is { } older)
        {
            return $"{old} was left as it is in {Path.GetFileName(path)}. {older}";
        }
        string? said = EditController(path, (text, _) => FxmlControllerBridge.RenameMember(text, controller.Name, kind, old, now));
        CheckFxmlMarks();
        return said;
    }

    /// <summary>Whether Rename at the caret of a .fxml file in the editor reaches an <c>fx:id</c> or a <c>#handler</c>.</summary>
    private bool FxmlRenameAvailable() =>
        Session?.WhyNotWhole() is null && IsFxml(SourcePath) && Editor.IsVisible && !FxmlDesignShown
        && FxmlControllerBridge.ReferenceAt(Editor.Document.Snapshot.ToString(), Editor.Selections.Primary.Caret) is { Kind: not FxmlReferenceKind.Controller };

    /// <summary>Rename on a .fxml file's <c>fx:id</c> or <c>#handler</c>: the new name asked for, then
    /// <see cref="RenameFxmlReference"/>.</summary>
    private async Task RenameFxmlAsync()
    {
        string text = Editor.Document.Snapshot.ToString();
        if (FxmlControllerBridge.ReferenceAt(text, Editor.Selections.Primary.Caret) is not { Kind: not FxmlReferenceKind.Controller } reference)
        {
            return;
        }
        TextBox name = new() { Text = reference.Name, VerticalAlignment = VerticalAlignment.Top, [Avalonia.Automation.AutomationProperties.NameProperty] = "New name" };
        Window prompt = ChoiceDialog(reference.Kind == FxmlReferenceKind.Field ? $"Rename fx:id {reference.Name}" : $"Rename Handler {reference.Name}", name, "Rename", out Button rename);
        prompt.Height = 150;
        name.TextChanged += (_, _) => rename.IsEnabled = FxmlControllerBridge.IsIdentifier(name.Text?.Trim());
        name.AttachedToVisualTree += (_, _) => { name.Focus(); name.SelectAll(); };
        if (!await prompt.ShowDialog<bool>(this) || name.Text?.Trim() is not { Length: > 0 } typed)
        {
            return;
        }
        if (RenameFxmlReference(typed) is { } why)
        {
            StatusText = why;
        }
        Editor.Focus();
    }

    /// <summary>Renames the <c>fx:id</c> or <c>#handler</c> at the caret of the .fxml file shown: in the view (the
    /// <c>fx:id</c> with each <c>$name</c> referring to it, or every event naming the handler) as one undo step, and the
    /// controller's field or method with its uses. Where the controller's member cannot be renamed safely, nothing is
    /// changed. Null where it was renamed, else why not.</summary>
    public string? RenameFxmlReference(string newName)
    {
        if (!IsFxml(SourcePath) || SourcePath is not { } view)
        {
            return "Rename an fx:id or a #handler in a .fxml file";
        }
        TextDocument document = Editor.Document;
        string text = document.Snapshot.ToString();
        if (FxmlControllerBridge.ReferenceAt(text, Editor.Selections.Primary.Caret) is not { Kind: not FxmlReferenceKind.Controller } reference)
        {
            return "The caret is on no fx:id or #handler";
        }
        newName = newName.Trim();
        if (!FxmlControllerBridge.IsIdentifier(newName))
        {
            return $"{newName} is not a Java name";
        }
        if (newName == reference.Name)
        {
            return null;
        }
        if (document.IsReadOnly)
        {
            return $"{Path.GetFileName(view)} is read-only";
        }
        // The view and its controller are changed together, and which class that is the model says.
        if (Session?.WhyNotWhole() is { } older)
        {
            return older;
        }
        // The controller is checked first: where its member cannot be renamed, the view is left as it is too.
        FxmlControllerState? controller = FxmlControllerOf(view, text);
        if (controller is { Path: { } path, Source: not null }
            && FxmlControllerBridge.RenameMember(ControllerText(path) ?? string.Empty, controller.Name, reference.Kind, reference.Name, newName) is { } planned)
        {
            if (!planned.Added)
            {
                return planned.Words;
            }
            if (ControllerReadOnly(path))
            {
                return $"{Path.GetFileName(path)} is read-only, so {reference.Name} was not renamed";
            }
        }
        Editor.ApplyEdits(FxmlControllerBridge.ViewRenameEdits(text, reference.Kind, reference.Name, newName));
        string renamed = $"Renamed {reference.Name} to {newName} in {Path.GetFileName(view)}";
        StatusText = RenameInController(view, document.Snapshot.ToString(), reference.Kind, reference.Name, newName)
            ?? (controller is { Source: null, Why: { } why } ? $"{renamed}; {controller.Name} was left as it is: {why}" : renamed);
        return null;
    }

    /// <summary>Every open .fxml file's marks checked again: its controller may have changed under them.</summary>
    private void CheckFxmlMarks()
    {
        foreach (OpenDocument open in documents.Values.Where(d => IsFxml(d.Path)).ToList())
        {
            IdeErrors.Observe(CheckMarksAsync(open));
        }
    }

    /// <summary>The classes under a view's source folders (<c>app.MainController</c>), for <c>fx:controller</c>
    /// completion: the module's main roots where it has them, else the folder's <c>src/main/java</c> and
    /// <c>src/main/kotlin</c>, else its <c>src</c>.</summary>
    private async Task<IReadOnlyList<string>> FxmlClassNamesAsync(string viewPath, CancellationToken cancel)
    {
        List<string> asked = ClassRoots(viewPath);
        string? src = Session?.Root is { } root ? Path.Combine(root, "src") : null;
        return await BackgroundWork.Run(() =>
        {
            List<string> roots = [.. asked.Where(Directory.Exists).Distinct(PathNames.Comparer)];
            if (roots.Count > 1 && src is not null)
            {
                // The folder's src only where nothing more exact is there: its main/java would read as main.java.app.
                roots.RemoveAll(r => PathNames.Comparer.Equals(Path.GetFullPath(r), Path.GetFullPath(src)));
            }
            return ClassNamesUnder(roots);
        }, cancel);
    }

    /// <summary>The classes whose .java or .kt files are under folders, by their path from the folder (links and tool
    /// folders passed over), the first 5000.</summary>
    private static IReadOnlyList<string> ClassNamesUnder(IEnumerable<string> roots)
    {
        SortedSet<string> names = new(StringComparer.Ordinal);
        foreach (string root in roots)
        {
            Stack<string> folders = new([root]);
            while (folders.Count > 0 && names.Count < 5000)
            {
                string folder = folders.Pop();
                try
                {
                    foreach (string file in Directory.EnumerateFiles(folder))
                    {
                        if (Path.GetExtension(file) is ".java" or ".kt" && Path.GetFileNameWithoutExtension(file) is not ("module-info" or "package-info"))
                        {
                            string relative = Path.GetRelativePath(root, file);
                            string name = relative[..^Path.GetExtension(file).Length].Replace(Path.DirectorySeparatorChar, '.').Replace('/', '.');
                            if (FxmlControllerBridge.IsClassName(name))
                            {
                                names.Add(name);
                            }
                        }
                    }
                    foreach (string inner in Directory.EnumerateDirectories(folder))
                    {
                        if (!NotViewFolders.Contains(Path.GetFileName(inner)) && !new DirectoryInfo(inner).Attributes.HasFlag(FileAttributes.ReparsePoint))
                        {
                            folders.Push(inner);
                        }
                    }
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    // A folder that cannot be read is passed over.
                }
            }
        }
        return [.. names];
    }

    /// <summary>Whether a controller cannot be changed: its open tab read-only, else its file.</summary>
    private bool ControllerReadOnly(string path)
    {
        if (FindOpenDocument(Path.GetFullPath(path)) is { } open)
        {
            return open.IsReadOnly;
        }
        try
        {
            return File.GetAttributes(path).HasFlag(FileAttributes.ReadOnly);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    /// <summary>Edits a controller as <paramref name="make"/> says of its text and line ending: an open one in place as
    /// one undo step (its view kept where it was), a closed one written as it was stored. What the status line says of
    /// it, or null where <paramref name="make"/> made nothing.</summary>
    private string? EditController(string path, Func<string, string, FxmlControllerEdit?> make)
    {
        string full = Path.GetFullPath(path);
        if (WhyOutside(full) is { } outside)
        {
            return outside;
        }
        if (documents.TryGetValue(full, out OpenDocument? open))
        {
            TextDocument document = open.Document;
            if (make(document.Snapshot.ToString(), document.LineEnding) is not { } edit)
            {
                return null;
            }
            if (!edit.Added)
            {
                return edit.Words;
            }
            if (document.IsReadOnly)
            {
                return $"{Path.GetFileName(path)} is read-only";
            }
            SelectionSet before = CaretsIn(open);
            SelectionSet after = TextEditing.MapThrough(before, edit.Edits);
            document.BreakUndoGroup();
            document.Edit(edit.Edits, before, after);
            document.BreakUndoGroup();
            if (EditorShowing(document) is null)
            {
                EditorTabs.Remember(open, after, EditorTabs.ViewOf(open).Scroll);
            }
            return edit.Words;
        }
        try
        {
            if (FileText.Load(full) is not { } file)
            {
                return $"{Path.GetFileName(path)} could not be read";
            }
            if (make(file.Text, TextDocument.DetectLineEnding(file.Text)) is not { } edit)
            {
                return null;
            }
            if (!edit.Added)
            {
                return edit.Words;
            }
            string changed = file.Text;
            foreach (TextEdit change in edit.Edits.OrderByDescending(e => e.Start))
            {
                changed = changed.Remove(change.Start, change.Length).Insert(change.Start, change.Text);
            }
            if (WhyOutside(full) is { } since)
            {
                return since;
            }
            FileText.SaveOver(full, file, changed, stands: file);
            controllerTexts.Remove(path);
            return $"{edit.Words} ({Path.GetFileName(path)} saved)";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return $"{Path.GetFileName(path)} could not be written: {error.Message}";
        }
    }

    /// <summary>What Go to Declaration reaches at an offset of a view: the stretch of the attribute's value that names
    /// the controller's class, field or method, with where that is declared (null, with why, where it is not found);
    /// null where the offset is in no such attribute.</summary>
    private (TextRange Range, (string Path, TextPosition At)? Target, string Why)? FxmlReferenceAt(string viewPath, string viewText, int offset)
    {
        if (FxmlControllerBridge.ReferenceAt(viewText, offset) is not { } reference)
        {
            return null;
        }
        FxmlControllerState? controller = FxmlControllerOf(viewPath, viewText);
        if (controller is not { Path: { } path })
        {
            return (reference.Range, null, controller?.Why ?? "This view names no fx:controller");
        }
        string text = ControllerText(path) ?? string.Empty;
        int? at;
        string missing;
        if (controller.Source is { } source)
        {
            (at, missing) = reference.Kind switch
            {
                FxmlReferenceKind.Controller => (source.ClassNameStart >= 0 ? source.ClassNameStart : 0, string.Empty),
                FxmlReferenceKind.Field => (source.Field(reference.Name)?.NameStart, $"{controller.Name} has no field {reference.Name}: Bind @FXML in the Inspector adds it"),
                _ => (source.Method(reference.Name)?.NameStart, $"{controller.Name} has no method {reference.Name}: Create Handler in the Inspector adds it"),
            };
        }
        else
        {
            // A Kotlin controller: its class, or the name declared by fun, val or var.
            Match declared = Regex.Match(text, reference.Kind == FxmlReferenceKind.Controller
                ? $@"\bclass\s+({Regex.Escape(controller.Name)})\b"
                : $@"\b(?:fun|val|var)\s+({Regex.Escape(reference.Name)})\b");
            at = declared.Success ? declared.Groups[1].Index : reference.Kind == FxmlReferenceKind.Controller ? 0 : null;
            missing = $"{reference.Name} is not declared in {Path.GetFileName(path)}";
        }
        return at is { } offsetIn
            ? (reference.Range, (path, FxmlControllerBridge.PositionOf(text, offsetIn)), string.Empty)
            : (reference.Range, null, missing);
    }

    /// <summary>FXML ↗ on a controller: the view under the folder whose <c>fx:controller</c> names its class opened (the
    /// first found), else the status line says none does.</summary>
    private async Task OpenFxmlViewAsync()
    {
        if (SourcePath is not { } path || Session?.Root is not { } root)
        {
            return;
        }
        FxmlJavaController read = FxmlJavaController.Parse(Editor.Document.Snapshot.ToString(), Path.GetFileNameWithoutExtension(path));
        if (read.QualifiedName is not { } named)
        {
            StatusText = $"{Path.GetFileName(path)} declares no class";
            return;
        }
        string? view = await BackgroundWork.Run(() => ViewNaming(root, named));
        if (SourcePath != path)
        {
            return;
        }
        if (view is null)
        {
            StatusText = $"No .fxml view in the folder names {named} as its fx:controller";
            return;
        }
        if (TryOpen(view) && !FxmlDesignShown)
        {
            Editor.Focus();
        }
    }

    /// <summary>The first .fxml file under a folder (build output and tool folders passed over) whose root names a class
    /// as its <c>fx:controller</c>, or null.</summary>
    private static string? ViewNaming(string root, string qualified) =>
        ViewNamings(root, qualified).FirstOrDefault();

    /// <summary>Every .fxml file under a folder (build output and tool folders passed over) whose root names a class
    /// as its <c>fx:controller</c>, in the order found.</summary>
    private static IReadOnlyList<string> ViewNamings(string root, string qualified)
    {
        List<string> views = [];
        Stack<string> folders = new([root]);
        while (folders.Count > 0)
        {
            string folder = folders.Pop();
            try
            {
                foreach (string file in Directory.EnumerateFiles(folder, "*.fxml"))
                {
                    string text = File.ReadAllText(file);
                    if (FxmlElements.Scan(text).FirstOrDefault(e => e.Depth == 0)?.Attribute("fx:controller")?.Trim() == qualified)
                    {
                        views.Add(file);
                    }
                }
                foreach (string inner in Directory.EnumerateDirectories(folder).OrderByDescending(d => d, StringComparer.Ordinal))
                {
                    // Links and junctions are not followed: they can lead out of the folder or round in a loop.
                    if (!NotViewFolders.Contains(Path.GetFileName(inner)) && !FreedesktopTrash.IsDriveTrash(inner) && !new DirectoryInfo(inner).Attributes.HasFlag(FileAttributes.ReparsePoint))
                    {
                        folders.Push(inner);
                    }
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // A folder that cannot be read is passed over.
            }
        }
        return views;
    }
}
