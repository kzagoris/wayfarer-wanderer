using Passenger.Core;
using Passenger.Text;
using WayfarerWanderer.App.Designer;
using WayfarerWanderer.App.Forms;
using WayfarerWanderer.App.Shell;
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
/// first, as IntelliJ shows no XML at all: the Component Tree left of the form previewer's drawing and the chosen
/// component's properties right of it (<see cref="FormDesignerView"/>, read only for now), the editor kept but given no
/// width. Split shows the XML beside the same drawing, a click on it going to the component's element and the caret's
/// component outlined. The text is drawn again as typing pauses. The mode chosen is kept for the folder. The previewer
/// (<see cref="FormPreviewHost"/>) never runs the form's bound class, but loads the project's own components, so a folder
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
    public FormPreviewHost FormPreviews { get; } = new();

    /// <summary>What the form preview pane shows.</summary>
    public FormPreviewModel FormPreviewModel { get; private set; } = null!;

    /// <summary>A .form file's preview: beside the editor in Split, the canvas in Design.</summary>
    public DesignerPreviewPane FormPreview { get; private set; } = null!;

    /// <summary>The form designer round the preview pane, in Design.</summary>
    public FormDesignerView FormDesigner { get; private set; } = null!;

    /// <summary>A .form tab's <c>Code | Split | Design</c>, at the tab strip's end.</summary>
    public Segments<FormViewMode> FormModes => formModes.Segments;

    /// <summary>How .form files are shown in this folder.</summary>
    public FormViewMode FormMode => formModes.Mode;

    /// <summary>Whether the form designer shows.</summary>
    public bool FormDesignShown => FormDesigner is { Left.IsVisible: true };

    /// <summary>The form preview pane in the preview column, the designer's sides round it and its modes.</summary>
    private void AddFormDesigner()
    {
        FormPreviewModel = new FormPreviewModel(SendFormPreview);
        FormPreview = new DesignerPreviewPane(FormPreviewModel) { IsVisible = false, MinWidth = 220 };
        FormPreview.ElementClicked += (_, element) => GoToFormElement(element);
        FormPreviewModel.Changed += (_, _) => OutlineCaretFormElement();
        FormPreviews.Replied += (_, reply) => FormPreviewModel.Receive(reply);
        FormPreviews.Stopped += (_, why) => FormPreviewModel.Stopped(why);
        designerLayout.AddPreview(FormPreview);

        FormDesigner = new FormDesignerView(Editor, FormPreview);
        designerLayout.AddSides(FormDesigner.Left, FormDesigner.Right);

        FormModes.Chosen += (_, mode) => ChooseFormMode(mode);
        EditorTabs.Tools.Children.Insert(EditorTabs.Tools.Children.IndexOf(FxmlModes) + 1, FormModes);
        Editor.SelectionChanged += (_, _) => OutlineCaretFormElement();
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

    /// <summary>The segments follow the file shown: shown for a .form file, at the folder's mode; whether it shows Split
    /// or Design.</summary>
    private (bool Split, bool Design) FormModesFollowFile(bool form)
    {
        formModes.Follow(Session?.Root);
        FormModes.IsVisible = form;
        FormModes.Choice = formModes.Mode;
        return (form && formModes.Mode == FormViewMode.Split, form && formModes.Mode == FormViewMode.Design);
    }

    /// <summary>A .form file's preview and designer follow the file shown (null for none, or one that is not a form).</summary>
    private void FormFollowsFile(string? path, bool split, bool design)
    {
        bool previewed = split || design;
        FormPreview.IsVisible = previewed;
        FormPreview.Designing = design;
        FormDesigner.Left.IsVisible = FormDesigner.Right.IsVisible = design;
        FormDesigner.Follow(design ? Editor.Document : null);
        if (previewed)
        {
            FormPreview.Notice = FormBuildNotice();
            bool followed = FormPreviewModel.Path == path;
            FormPreviewModel.Follow(Editor.Document, path);
            if (!followed || (FormPreviewModel.Frame is null && FormPreviewModel.Empty is null && !FormPreviewModel.Typing.IsWaiting && !FormPreviewModel.IsDrawing))
            {
                FormPreviewModel.DrawNow();
            }
            OutlineCaretFormElement();
        }
        else
        {
            FormPreviewModel.Follow(null, null);
            FormPreview.Outlined = null;
        }
    }

    /// <summary>Draws the form preview again where it shows: the folder trusted or read since.</summary>
    private void RedrawFormPreview()
    {
        if (FormPreview is { IsVisible: true } && FormPreviewModel.Path is not null)
        {
            FormPreview.Notice = FormBuildNotice();
            FormPreviewModel.DrawNow();
        }
    }

    /// <summary>A build ended or the project was read again: the previewer's system class loader holds the module's
    /// components as they were built, so it starts again, and the form shown draws the rebuilt ones.</summary>
    private void FormFollowsBuild()
    {
        FormPreviews.Restart();
        RedrawFormPreview();
    }

    /// <summary>What the preview's header says of the folder's build: a Maven or Gradle build does not compile forms (as
    /// IntelliJ itself does not when its build is delegated), so the form draws but its fields stay null when run; null
    /// for an IntelliJ project, which compiles them.</summary>
    private string? FormBuildNotice()
    {
        JvmBuildSystem? system = Session?.Snapshot?.BuildSystem ?? BuildSystemByFiles(Session?.Root);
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

    /// <summary>A folder's build by its build files where its project has not been read: Maven's POM, Gradle's scripts,
    /// else none (an IntelliJ project).</summary>
    private static JvmBuildSystem? BuildSystemByFiles(string? root)
    {
        if (root is null)
        {
            return null;
        }
        if (File.Exists(Path.Combine(root, "pom.xml")))
        {
            return JvmBuildSystem.Maven;
        }
        string[] gradle = ["build.gradle", "build.gradle.kts", "settings.gradle", "settings.gradle.kts"];
        return gradle.Any(name => File.Exists(Path.Combine(root, name))) ? JvmBuildSystem.Gradle : null;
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
        JvmModule? module = snapshot?.Modules
            .Where(m => PathNames.IsUnder(request.Path, m.Root))
            .OrderByDescending(m => m.Root.Length)
            .FirstOrDefault();
        FormPreviewTarget target = new(request.Path, session.Root, module);
        return FormPreviews.Send(target, snapshot is null || module is null
            ? request
            : request with { ResourceRoots = FormPreviewer.ResourceRoots(snapshot, module) });
    }

    /// <summary>A click on the form's preview: the caret to the component's element, the keys to the editor (to the
    /// Component Tree in Design, where the component is chosen).</summary>
    private void GoToFormElement(DesignerElement element)
    {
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
        if (FormPreview is not { IsVisible: true } || FormPreviewModel.Path != SourcePath)
        {
            return;
        }
        int at = FormPreviewModel.ElementHolding(Editor.Selections.Primary.Caret);
        FormPreview.Outlined = at >= 0 ? FormPreviewModel.Elements[at] : null;
    }
}
