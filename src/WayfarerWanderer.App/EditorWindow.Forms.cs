using Avalonia.Interactivity;
using Passenger.Core;
using Passenger.Text;
using WayfarerWanderer.App.Designer;
using WayfarerWanderer.App.Forms;
using WayfarerWanderer.App.Previews;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Editors;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App;

/// <summary>How an IntelliJ GUI form's tab shows it: its XML alone, its XML beside its live preview, or the designer.</summary>
public enum FormViewMode
{
    Code,
    Split,
    Design,
}

/// <summary>An IntelliJ GUI Designer form (<c>.form</c>) in its tab: <c>Code | Split | Design</c> at the tab strip's end, on
/// the surface FXML's designer shares (<see cref="DesignerLayout"/>, <see cref="DesignerPreviewPane"/>). Design shows at
/// first, as IntelliJ shows no XML at all: the Palette and Component Tree left of the form previewer's drawing and the
/// Property editor right of it (<see cref="FormDesignerView"/>), every change one undo step of the editor's text, the
/// editor kept but given no width. Split shows the XML beside the same drawing, a click on it going to the component's element and the caret's
/// component outlined. The text is drawn again as typing pauses. The mode chosen is kept for the folder. The previewer
/// (<see cref="PreviewHost{TRequest}"/>) never runs the form's bound class, but loads the project's own components, so a folder
/// not trusted starts none and says why; it starts again after a build, so rebuilt components draw. A Maven or Gradle
/// project's forms draw too, with a notice that its build does not compile them.</summary>
public sealed partial class EditorWindow
{
    /// <summary>Why a folder not trusted draws no form preview.</summary>
    public const string FormPreviewRestricted = "The preview loads the project's own Swing components, so it draws once you trust this folder.";

    private readonly DesignerModes<FormViewMode> formModes = new(FormViewMode.Design, () => EditorApplication.State?.FormViews,
    [
        (FormViewMode.Code, "Code", "FormCode", null),
        (FormViewMode.Split, "Split", "FormSplit", "The form's XML beside its live preview"),
        (FormViewMode.Design, "Design", "FormDesign", "The designer: component tree, canvas and properties"),
    ]);

    /// <summary>The window's Swing form previewer.</summary>
    public PreviewHost<FormPreviewRequest> FormPreviews { get; } =
        new(Previewer.Form, "The preview stopped answering: it starts again as you type");

    /// <summary>What the form preview pane shows.</summary>
    public FormPreviewModel FormPreviewModel { get; private set; } = null!;

    /// <summary>A .form file's preview: beside the editor in Split, the canvas in Design.</summary>
    public DesignerPreviewPane FormPreview { get; private set; } = null!;

    /// <summary>The form designer round the preview pane, in Design.</summary>
    public FormDesignerView FormDesigner { get; private set; } = null!;

    /// <summary>A .form tab's <c>Code | Split | Design</c>, at the tab strip's end.</summary>
    public Segments<FormViewMode> FormModes => splits.Active.Tools.FormModes;

    /// <summary>How .form files are shown in this folder.</summary>
    public FormViewMode FormMode => formModes.Mode;

    /// <summary>Whether the form designer shows in the split worked in.</summary>
    public bool FormDesignShown => formGroup == splits.Active && FormDesigner is { Left.IsVisible: true };

    /// <summary>The form preview pane in the preview column, the designer's sides round it and its modes.</summary>
    private void AddFormDesigner()
    {
        FormPreviewModel = new FormPreviewModel(SendFormPreview);
        FormPreview = new DesignerPreviewPane(FormPreviewModel) { IsVisible = false, MinWidth = 220 };
        FormPreview.ElementClicked += (_, element) => GoToFormElement(element);
        FormPreviewModel.Changed += (_, _) => OutlineCaretFormElement();
        FormPreviews.Replied += (_, reply) => FormPreviewModel.Receive(reply);
        FormPreviews.Stopped += (_, why) => FormPreviewModel.Stopped(why);

        FormDesigner = new FormDesignerView(Editor, FormPreview);
        FormDesigner.Edited += (_, words) => StatusText = words;
        FormDesigner.ConfirmDelete = (title, question) => ConfirmAsync(title, question, "Delete", lasting: false);
        PlaceFormDesigner();
        AddFormBoundClass();
        Closed += (_, _) =>
        {
            FormDesigner.Follow(null);
            FormPreviews.Dispose();
            FormPreviewModel.Dispose();
        };
    }

    /// <summary>Whether a path is an IntelliJ GUI form's.</summary>
    private static bool IsForm(string? path) => path is not null && Path.GetExtension(path).Equals(".form", StringComparison.OrdinalIgnoreCase);

    /// <summary>Shows a .form mode, kept for the folder, the keys left with the editor (with the component tree in Design).</summary>
    public void ChooseFormMode(FormViewMode mode)
    {
        bool focused = Editor.IsFocused || Editor.IsKeyboardFocusWithin || FormModes.IsKeyboardFocusWithin
            || FormDesigner.Left.IsKeyboardFocusWithin || FormDesigner.Right.IsKeyboardFocusWithin;
        formModes.Choose(Session?.Root, mode);
        DesignersFollowFile();
        if (!focused)
        {
            return;
        }
        if (FormDesignShown)
        {
            FormDesigner.Tree.FocusRows();
        }
        else if (Editor.IsVisible)
        {
            Editor.Focus();
        }
    }

    /// <summary>The form preview and the designer's sides and overlay put on their split's surface, which hears the designer's
    /// keys.</summary>
    private void PlaceFormDesigner()
    {
        formGroup.Layout.AddPreview(FormPreview);
        formGroup.Layout.AddSides(FormDesigner.Left, FormDesigner.Right);
        formGroup.Layout.AddOverlay(FormDesigner.Overlay);
        formGroup.Layout.Area.AddHandler(KeyDownEvent, FormDesigner.OnSurfaceKeyDown, RoutingStrategies.Tunnel);
    }

    /// <summary>The form designer and its preview taken from the split that had them to another's surface and editor.</summary>
    private void HandFormDesignerTo(EditorGroup group)
    {
        if (group == formGroup)
        {
            return;
        }
        formGroup.Layout.RemovePreview(FormPreview);
        formGroup.Layout.RemoveSides(FormDesigner.Left, FormDesigner.Right, FormDesigner.Overlay);
        formGroup.Layout.Area.RemoveHandler(KeyDownEvent, FormDesigner.OnSurfaceKeyDown);
        formGroup = group;
        FormDesigner.Attach(group.Editor);
        PlaceFormDesigner();
    }

    /// <summary>The .form preview and designer follow the file of the split they stand in; null where no split shows them.</summary>
    private void FormFollowsFile(EditorGroup? group)
    {
        bool design = group is not null && formModes.Mode == FormViewMode.Design;
        FormPreview.IsVisible = group is not null;
        FormPreview.Designing = design;
        FormDesigner.Left.IsVisible = FormDesigner.Right.IsVisible = design;
        FormDesigner.Follow(design ? group!.Editor.Document : null);
        if (group is null)
        {
            FormPreview.Notice = null;
            FormPreviewModel.Follow(null, null);
            FormPreview.Outlined = null;
            return;
        }
        string? path = DesignedPath(group);
        FormPreview.Notice = FormBuildNotice(path);
        bool followed = FormPreviewModel.Path == path;
        FormPreviewModel.Follow(group.Editor.Document, path);
        if (!followed || (FormPreviewModel.Frame is null && FormPreviewModel.Empty is null && !FormPreviewModel.Typing.IsWaiting && !FormPreviewModel.IsDrawing))
        {
            FormPreviewModel.DrawNow();
        }
        OutlineCaretFormElement();
    }

    /// <summary>Draws the form preview again where it shows: the folder trusted or read since.</summary>
    private void RedrawFormPreview()
    {
        if (FormPreview is { IsVisible: true } && FormPreviewModel.Path is { } path)
        {
            FormPreview.Notice = FormBuildNotice(path);
            FormPreviewModel.DrawNow();
        }
    }

    /// <summary>Trust was taken back: stop every previewer JVM at once (even when hidden behind another tab) and drop any
    /// in-flight replies so a late frame can never replace the restriction message.</summary>
    private void StopPreviewsForUntrustedFolder()
    {
        FormPreviews.Restart();
        FxmlPreviews.Restart();
        if (FormPreviewModel.Path is not null)
        {
            FormPreviewModel.Show(FormPreviewRestricted);
        }
        if (FxmlPreviewModel.Path is not null)
        {
            FxmlPreviewModel.Show(FxmlPreviewRestricted);
        }
    }

    /// <summary>A build ended or the project was read again: the previewer's system class loader holds the module's
    /// components as they were built, so it starts again, and the form shown draws the rebuilt ones.</summary>
    private void FormFollowsBuild()
    {
        FormPreviews.Restart();
        RedrawFormPreview();
    }

    /// <summary>What the preview's header says of the form's build: a Maven or Gradle build does not compile forms (as
    /// IntelliJ itself does not when its build is delegated), so the form draws but its fields stay null when run; null
    /// for an IntelliJ project, which compiles them, or for a form outside the open folder.</summary>
    private string? FormBuildNotice(string? path)
    {
        if (path is null || Session is not { } session || !PathNames.IsUnder(path, session.Root))
        {
            return null;
        }
        JvmBuildSystem? system = session.Snapshot?.BuildSystem ?? BuildSystemByFiles(path, session.Root);
        string? build = system switch
        {
            JvmBuildSystem.Maven => "Maven",
            JvmBuildSystem.Gradle => "Gradle",
            _ => null,
        };
        return build is null
            ? null
            : $"{build} builds do not compile IntelliJ GUI Designer forms: this form draws here, but its bound fields stay null when the program runs. IntelliJ projects (.iml) compile them.";
    }

    /// <summary>A form's build by its enclosing build files (walking from the form's folder up to the workspace root) where
    /// its project has not been read yet: Maven's POM, Gradle's scripts, else none (an IntelliJ project).</summary>
    private static JvmBuildSystem? BuildSystemByFiles(string path, string root)
    {
        string[] gradle = ["build.gradle", "build.gradle.kts", "settings.gradle", "settings.gradle.kts"];
        for (string? dir = Path.GetDirectoryName(path); dir is not null && PathNames.Within(dir, root); dir = Path.GetDirectoryName(dir))
        {
            if (File.Exists(Path.Combine(dir, "pom.xml")))
            {
                return JvmBuildSystem.Maven;
            }
            if (gradle.Any(name => File.Exists(Path.Combine(dir, name))))
            {
                return JvmBuildSystem.Gradle;
            }
            if (PathNames.Same(dir, root))
            {
                break;
            }
        }
        return null;
    }

    /// <summary>Sends a drawing to the previewer of the form's module; why not where the folder is not trusted (no previewer
    /// is started), not open, or does not hold the file.</summary>
    private string? SendFormPreview(FormPreviewRequest request)
    {
        if (Session is not { } session)
        {
            return "Open the project's folder to preview its forms";
        }
        if (!session.IsTrusted)
        {
            return FormPreviewRestricted;
        }
        if (!PathNames.IsUnder(request.Path, session.Root))
        {
            return $"{Path.GetFileName(request.Path)} is outside the open folder";
        }
        WorkspaceSnapshot? snapshot = session.Snapshot;
        JvmModule? module = FormModuleOf(snapshot, request.Path);
        PreviewTarget target = new(request.Path, session.Root, module);
        return FormPreviews.Send(target, snapshot is null || module is null
            ? request
            : request with { ResourceRoots = FormPreviewer.ResourceRoots(snapshot, module) });
    }

    /// <summary>The module owning a form: prefers the module with the most specific matching declared source root (since
    /// IntelliJ <c>.iml</c> files can sit in a different folder from their source roots), falling back to longest module
    /// directory containment.</summary>
    internal static JvmModule? FormModuleOf(WorkspaceSnapshot? snapshot, string formPath)
    {
        if (snapshot is null)
        {
            return null;
        }
        JvmModule? byRoot = snapshot.Modules
            .SelectMany(m => m.SourceRoots.Select(r => (Module: m, Root: r.Path)))
            .Where(pair => PathNames.Within(formPath, pair.Root))
            .OrderByDescending(pair => pair.Root.Length)
            .Select(pair => pair.Module)
            .FirstOrDefault();
        return byRoot ?? snapshot.Modules
            .Where(m => PathNames.Within(formPath, m.Root))
            .OrderByDescending(m => m.Root.Length)
            .FirstOrDefault();
    }

    /// <summary>A click on the form's preview: the caret to the component's element, the keys to the editor (to the
    /// Component Tree in Design, where the component is chosen).</summary>
    private void GoToFormElement(DesignerElement element)
    {
        WorkIn(formGroup);
        TextSnapshot text = Editor.Document.Snapshot;
        Editor.GoTo(text.GetPosition(Math.Clamp(element.NameStart, 0, text.Length)));
        FormPreview.Outlined = element;
        if (FormDesignShown)
        {
            FormDesigner.Tree.FocusRows();
            return;
        }
        Editor.Focus();
    }

    /// <summary>The form's preview outlines the component the caret is in.</summary>
    private void OutlineCaretFormElement()
    {
        if (FormPreview is not { IsVisible: true } || FormPreviewModel.Path != PathIn(formGroup))
        {
            return;
        }
        int at = FormPreviewModel.ElementHolding(formGroup.Editor.Selections.Primary.Caret);
        FormPreview.Outlined = at >= 0 ? FormPreviewModel.Elements[at] : null;
    }
}
