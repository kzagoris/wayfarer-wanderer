using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Passenger.Core;
using Passenger.Text;
using WayfarerWanderer.App.Designer;
using WayfarerWanderer.App.Fxml;
using WayfarerWanderer.App.Previews;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Navigation;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App;

/// <summary>How a .fxml file's tab shows it: its code alone, its code beside its live preview, or the visual designer.</summary>
public enum FxmlViewMode
{
    Code,
    Split,
    Design,
}

/// <summary>A .fxml file's live preview beside the editor: its tab offers <c>Code | Split | Design</c> and a jump to its
/// controller at the tab strip's end; Split shows the real JavaFX drawing of the text as it stands beside the code
/// (<see cref="FxmlPreviewPane"/>), drawn again as typing pauses, a click on it going to the element's tag and the caret's
/// element outlined in it. Design puts the palette and component tree left of the same drawing and the Inspector right of
/// it (<see cref="FxmlDesignerView"/>), the editor kept but given no width, so every designer change is an edit of its text
/// with its undo. The mode chosen is kept for the folder. The previewer (<see cref="PreviewHost{TRequest}"/>) runs the project's
/// JavaFX code, so a folder not trusted starts none and says why.</summary>
public sealed partial class EditorWindow
{
    /// <summary>Why a folder not trusted draws no preview.</summary>
    public const string FxmlPreviewRestricted = "The preview runs the project's JavaFX code, so it draws once you trust this folder.";

    private readonly DesignerModes<FxmlViewMode> fxmlModes = new(FxmlViewMode.Code, () => EditorApplication.State?.FxmlViews,
    [
        (FxmlViewMode.Code, "Code", "FxmlCode", null),
        (FxmlViewMode.Split, "Split", "FxmlSplit", null),
        (FxmlViewMode.Design, "Design", "FxmlDesign", "The visual designer: palette, component tree, canvas and Inspector"),
    ]);
    private DesignerLayout designerLayout = null!;

    /// <summary>The window's FXML previewer.</summary>
    public PreviewHost<FxmlPreviewRequest> FxmlPreviews { get; } =
        new(Previewer.Fxml, "The preview stopped answering: it starts again as you type");

    /// <summary>What the preview pane shows.</summary>
    public FxmlPreviewModel FxmlPreviewModel { get; private set; } = null!;

    /// <summary>The preview pane beside the editor, shown in Split.</summary>
    public FxmlPreviewPane FxmlPreview { get; private set; } = null!;

    /// <summary>The visual designer round the preview pane, in Design.</summary>
    public FxmlDesignerView FxmlDesigner { get; private set; } = null!;

    /// <summary>A .fxml tab's <c>Code | Split | Design</c>, at the tab strip's end.</summary>
    public Segments<FxmlViewMode> FxmlModes => fxmlModes.Segments;

    /// <summary>A .fxml tab's jump to its <c>fx:controller</c>'s source.</summary>
    public Button FxmlControllerButton { get; } = new() { Content = "Controller ↗", Classes = { StyleClasses.Caption }, VerticalAlignment = VerticalAlignment.Center };

    /// <summary>How .fxml files are shown in this folder.</summary>
    public FxmlViewMode FxmlMode => fxmlModes.Mode;

    /// <summary>Whether the visual designer shows.</summary>
    public bool FxmlDesignShown => FxmlDesigner is { Left.IsVisible: true };

    /// <summary>The editor and, beside it in Split, a designer file's preview (a .fxml file's, a .form file's, a Kotlin
    /// file's Compose previews), with the inline diff over both; in Design a designer's sides round its preview
    /// (<see cref="DesignerLayout"/>).</summary>
    private Grid EditorArea()
    {
        designerLayout = new DesignerLayout(Editor);
        FxmlPreviewModel = new FxmlPreviewModel(SendFxmlPreview);
        FxmlPreview = new FxmlPreviewPane(FxmlPreviewModel) { IsVisible = false, MinWidth = 220 };
        FxmlPreview.ElementClicked += (_, element) => GoToFxmlElement(element);
        FxmlPreviewModel.Changed += (_, _) => OutlineCaretElement();
        FxmlPreviews.Replied += (_, reply) => FxmlPreviewModel.Receive(reply);
        FxmlPreviews.Stopped += (_, why) => FxmlPreviewModel.Stopped(why);
        Editor.MinWidth = 160;
        designerLayout.AddPreview(FxmlPreview);

        FxmlDesigner = new FxmlDesignerView(Editor, FxmlPreview, designerLayout.Area);
        FxmlDesigner.Edited += (_, words) => StatusText = words;
        FxmlDesigner.Controllers = model => FxmlControllerOf(SourcePath, model.Text);
        FxmlDesigner.Inspector.ClassExists = qualified => ClassSource(SourcePath, qualified) is not null;
        FxmlDesigner.PropertySet += (_, set) => FollowFxmlRename(set.Name, set.Was, set.Value);
        FxmlDesigner.Inspector.BindAsked += (_, node) => BindFxmlField(node);
        FxmlDesigner.Inspector.HandlerAsked += (_, asked) => CreateFxmlHandler(asked.Node, asked.Event);
        designerLayout.AddSides(FxmlDesigner.Left, FxmlDesigner.Right);
        designerLayout.AddOverlay(FxmlDesigner.Overlay);

        FxmlModes.Chosen += (_, mode) => ChooseFxmlMode(mode);
        FxmlControllerButton.IsVisible = false;
        FxmlControllerButton.Click += (_, _) => OpenFxmlController();
        EditorTabs.Tools.Children.Add(FxmlModes);
        EditorTabs.Tools.Children.Add(FxmlControllerButton);

        Editor.SelectionChanged += (_, _) => OutlineCaretElement();
        // In Design the editor has no width but would still take typing: whatever hands it the keys (a tab chosen, a
        // dialog closed) hands them to the component tree instead.
        Editor.GotFocus += (_, _) => FocusDesignerTree();
        Editor.PropertyChanged += (_, e) =>
        {
            if (e.Property == Visual.IsVisibleProperty)
            {
                DesignersFollowFile();
            }
        };
        Closed += (_, _) =>
        {
            FxmlDesigner.Follow(null);
            FxmlPreviews.Dispose();
            FxmlPreviewModel.Dispose();
        };
        AddFormDesigner();
        AddComposePreview();
        AddFilePreviews();
        Grid.SetColumnSpan(inlineDiffHost, 3);
        designerLayout.EditorArea.Children.Add(inlineDiffHost);
        Grid.SetColumn(releaseNotesHost, 2);
        designerLayout.Area.Children.Add(releaseNotesHost);
        return designerLayout.Area;
    }

    /// <summary>Whether a path is a .fxml file's.</summary>
    private static bool IsFxml(string? path) => path is not null && Path.GetExtension(path).Equals(".fxml", StringComparison.OrdinalIgnoreCase);

    /// <summary>Shows a .fxml mode, kept for the folder, the keys left with the editor (with the component tree in Design).</summary>
    public void ChooseFxmlMode(FxmlViewMode mode)
    {
        bool focused = Editor.IsFocused || Editor.IsKeyboardFocusWithin || FxmlModes.IsKeyboardFocusWithin
            || FxmlDesigner.Left.IsKeyboardFocusWithin || FxmlDesigner.Right.IsKeyboardFocusWithin;
        fxmlModes.Choose(Session?.Root, mode);
        DesignersFollowFile();
        if (!focused)
        {
            return;
        }
        if (FxmlDesignShown)
        {
            FxmlDesigner.Tree.FocusRows();
        }
        else if (Editor.IsVisible)
        {
            Editor.Focus();
        }
    }

    /// <summary>In Design, the keys go to the designer's component tree rather than to the editor that has no width.</summary>
    private void FocusDesignerTree()
    {
        if (FxmlDesignShown)
        {
            FxmlDesigner.Tree.FocusRows();
        }
        else if (FormDesignShown)
        {
            FormDesigner.Tree.FocusRows();
        }
        else if (PreviewAlone is { } alone)
        {
            alone.Focus();
        }
    }

    /// <summary>The file shown changed, or the editor was hidden or shown: a designer file's tools, preview and designer
    /// follow it (a .fxml file's here, a .form file's in <c>EditorWindow.Forms.cs</c>, a Kotlin file's Compose previews in
    /// <c>EditorWindow.Compose.cs</c>), laid out by <see cref="DesignerLayout"/>.</summary>
    private void DesignersFollowFile()
    {
        if (FxmlPreview is null || ComposePreview is null || FormPreview is null)
        {
            return;
        }
        fxmlModes.Follow(Session?.Root);
        string? path = Editor.IsVisible && !inlineDiffHost.IsVisible ? SourcePath : null;
        bool fxml = IsFxml(path);
        bool form = IsForm(path);
        // A Kotlin file with @Preview functions shows them in the same column, in Split (EditorWindow.Compose.cs).
        bool composed = !fxml && !form && HasComposePreviews(path);
        bool composeShown = composed && composeMode == ComposeViewMode.Split;
        // A controller's .java (it has @FXML) jumps the other way, to the view naming it.
        bool controllerShown = !fxml && path is not null && Path.GetExtension(path).Equals(".java", StringComparison.OrdinalIgnoreCase)
            && Editor.Document.Snapshot.ToString().Contains("@FXML", StringComparison.Ordinal);
        FxmlModes.IsVisible = fxml;
        FxmlControllerButton.IsVisible = fxml || controllerShown;
        FxmlControllerButton.Content = fxml ? "Controller ↗" : "FXML ↗";
        if (controllerShown)
        {
            FxmlControllerButton.IsEnabled = true;
            ToolTip.SetTip(FxmlControllerButton, "Open the view whose fx:controller is this class");
        }
        FxmlModes.Choice = fxmlModes.Mode;
        bool fxmlSplit = fxml && fxmlModes.Mode == FxmlViewMode.Split;
        bool fxmlDesign = fxml && fxmlModes.Mode == FxmlViewMode.Design;
        (bool formSplit, bool formDesign) = FormModesFollowFile(form);
        bool split = fxmlSplit || formSplit || composeShown;
        bool design = fxmlDesign || formDesign;
        // A Markdown file's, an SVG's or an HTML file's preview beside the editor or alone (EditorWindow.Previews.cs).
        (bool code, bool divider, bool preview, bool stacked) = PreviewsFollowFile(path) ?? (!design, split, split || design, false);
        // Design keeps the editor (its text, caret and undo are the designer's) but gives it no width, as does a preview alone.
        designerLayout.Arrange(code: code, divider: divider, preview: preview, designing: design, stacked: stacked);
        Editor.MinWidth = code ? 160 : 0;
        FxmlPreview.IsVisible = fxmlSplit || fxmlDesign;
        FxmlPreview.Designing = fxmlDesign;
        FxmlDesigner.Left.IsVisible = FxmlDesigner.Right.IsVisible = fxmlDesign;
        FxmlDesigner.Follow(fxmlDesign ? Editor.Document : null);
        FormFollowsFile(path, formSplit, formDesign);
        FormClassButtonFollowsFile(path, form);
        if (design && Editor.IsKeyboardFocusWithin)
        {
            // Another file shown in Design while the editor had the keys (a tab chosen from a .java file): the editor keeps
            // its focus without being focused again, so the keys go to the tree here.
            FocusDesignerTree();
        }
        if (fxml)
        {
            ShowFxmlController();
        }
        if (fxmlSplit || fxmlDesign)
        {
            bool followed = FxmlPreviewModel.Path == path;
            FxmlPreviewModel.Follow(Editor.Document, path);
            if (!followed || (FxmlPreviewModel.Frame is null && FxmlPreviewModel.Empty is null && !FxmlPreviewModel.Typing.IsWaiting && !FxmlPreviewModel.IsDrawing))
            {
                FxmlPreviewModel.DrawNow();
            }
        }
        else
        {
            FxmlPreviewModel.Follow(null, null);
            FxmlPreview.Outlined = null;
        }
        PreviewersFollowOpenFiles();
        ComposeFollowsFile(path, composed, composeShown);
    }

    /// <summary>No .fxml (or .form) file left open (the last one closed, shown or not): the previewer kept hidden goes
    /// with it.</summary>
    private void PreviewersFollowOpenFiles()
    {
        if (!documents.Keys.Any(IsFxml))
        {
            FxmlPreviews.Restart();
        }
        if (!documents.Keys.Any(IsForm))
        {
            FormPreviews.Restart();
        }
    }

    /// <summary>Controller ↗ follows the shown file's <c>fx:controller</c>: as the file is shown, and as its editing pauses.</summary>
    private void ShowFxmlController()
    {
        string? controller = FxmlControllerPath(out string why);
        FxmlControllerButton.IsEnabled = controller is not null;
        ToolTip.SetTip(FxmlControllerButton, controller is not null ? $"Open {Path.GetFileName(controller)}" : why);
        ToolTip.SetShowOnDisabled(FxmlControllerButton, true);
    }

    /// <summary>Draws the previews again where they show: the folder trusted or read since, a build done, a new model.</summary>
    private void RedrawFxmlPreview()
    {
        if (FxmlPreview is { IsVisible: true } && FxmlPreviewModel.Path is not null)
        {
            FxmlPreviewModel.DrawNow();
        }
        RedrawFormPreview();
        RedrawComposePreview();
    }

    /// <summary>A build ended or the project was read again: the previewer starts again on the new classes and classpath.
    /// After a build the Java server also takes the sources it generated.</summary>
    private void FollowFxmlBuilds(ProjectSession session)
    {
        void Built(bool succeeded)
        {
            if (Session == session)
            {
                PreviewsFollowBuild(succeeded);
            }
        }
        session.BuildEnded += succeeded => UiThread.Post(() =>
        {
            Built(succeeded);
            // A build that failed has generated and compiled the modules before the one it stopped at.
            if (Session == session && languageClients.GetValueOrDefault("java") is { HasExited: false } java)
            {
                UnawaitedWork.Observe(java.TakeGeneratedSourcesAsync());
            }
        });
        session.SnapshotChanged += () => Built(true);
    }

    /// <summary>A build ended (or the project was read again): the FXML and form previewers start again on the new classes,
    /// drawing again where they show; the Compose previews follow too (EditorWindow.Compose.cs), drawn again, or kept as
    /// they were after a failed build.</summary>
    internal void PreviewsFollowBuild(bool succeeded)
    {
        FxmlPreviews.Restart();
        if (FxmlPreview is { IsVisible: true } && FxmlPreviewModel.Path is not null)
        {
            FxmlPreviewModel.DrawNow();
        }
        FormFollowsBuild();
        FollowComposeBuild(succeeded);
    }

    /// <summary>Sends a drawing to the previewer of the file's module; why not where the folder is not trusted (no
    /// previewer is started), not open, or does not hold the file.</summary>
    private string? SendFxmlPreview(FxmlPreviewRequest request)
    {
        if (Session is not { } session)
        {
            return "Open the project's folder to preview its FXML";
        }
        if (!session.IsTrusted)
        {
            return FxmlPreviewRestricted;
        }
        if (!PathNames.IsUnder(request.Path, session.Root))
        {
            return $"{Path.GetFileName(request.Path)} is outside the open folder";
        }
        JvmModule? module = session.Snapshot?.Modules
            .Where(m => PathNames.IsUnder(request.Path, m.Root))
            .OrderByDescending(m => m.Root.Length)
            .FirstOrDefault();
        PreviewTarget target = new(request.Path, session.Root, module);
        return FxmlPreviews.Send(target, module is null ? request : request with { ResourceRoots = FxmlPreviewer.ResourceRoots(module) });
    }

    /// <summary>A click on the preview: the caret to the element's name in its start tag, the keys to the editor (to the
    /// component tree in Design, where the element is chosen).</summary>
    private void GoToFxmlElement(DesignerElement element)
    {
        TextSnapshot text = Editor.Document.Snapshot;
        Editor.GoTo(text.GetPosition(Math.Clamp(element.NameStart, 0, text.Length)));
        FxmlPreview.Outlined = element;
        if (FxmlDesignShown)
        {
            FxmlDesigner.Tree.FocusRows();
            return;
        }
        Editor.Focus();
    }

    /// <summary>The preview outlines the element the caret is in.</summary>
    private void OutlineCaretElement()
    {
        if (FxmlPreview is not { IsVisible: true } || FxmlPreviewModel.Path != SourcePath)
        {
            return;
        }
        int at = FxmlPreviewModel.ElementHolding(Editor.Selections.Primary.Caret);
        FxmlPreview.Outlined = at >= 0 ? FxmlPreviewModel.Elements[at] : null;
    }

    /// <summary>The source of the shown file's <c>fx:controller</c>; null, with why, where it names none or none is found.</summary>
    private string? FxmlControllerPath(out string why) =>
        FxmlControllerPath(SourcePath, Editor.Document.Snapshot.ToString(), out _, out why);

    /// <summary>The source of a view's <c>fx:controller</c> (the class it names given in <paramref name="controller"/>,
    /// null where it names none), under its module's source roots (else the folder's <c>src/main/java</c> and
    /// <c>src/main/kotlin</c>); null, with why, where it names none or none is found.</summary>
    private string? FxmlControllerPath(string? viewPath, string viewText, out string? controller, out string why)
    {
        IReadOnlyList<FxmlElement> elements = FxmlElements.Scan(viewText);
        controller = elements.FirstOrDefault(e => e.Depth == 0)?.Attribute("fx:controller")?.Trim();
        if (controller is not { Length: > 0 })
        {
            controller = null;
            why = "This view names no fx:controller";
            return null;
        }
        if (!FxmlControllerBridge.IsClassName(controller))
        {
            // Not a class name (a path, a half-typed value): never looked up, so never a file outside the folder.
            why = $"fx:controller=\"{controller}\" is not a class name";
            return null;
        }
        if (ClassSource(viewPath, controller) is { } found)
        {
            why = string.Empty;
            return found;
        }
        why = $"{controller[(controller.LastIndexOf('.') + 1)..]} is not found under the source folders";
        return null;
    }

    /// <summary>The source folders a view's classes are looked up in: its module's main Java and Kotlin roots, then the
    /// folder's <c>src/main/java</c>, <c>src/main/kotlin</c> and <c>src</c>.</summary>
    private List<string> ClassRoots(string? viewPath)
    {
        List<string> roots = [];
        if (Session?.Snapshot is { } snapshot && viewPath is { } path)
        {
            roots.AddRange(snapshot.Modules
                .Where(m => PathNames.IsUnder(path, m.Root))
                .OrderByDescending(m => m.Root.Length)
                .Take(1)
                .SelectMany(m => m.SourceRoots)
                .Where(r => r.Kind is JvmSourceKind.MainJava or JvmSourceKind.MainKotlin)
                .Select(r => r.Path));
        }
        if (Session?.Root is { } root)
        {
            roots.Add(Path.Combine(root, "src", "main", "java"));
            roots.Add(Path.Combine(root, "src", "main", "kotlin"));
            roots.Add(Path.Combine(root, "src"));
        }
        return roots;
    }

    /// <summary>The .java or .kt file of a class (<c>app.MainController</c>) under a view's source folders and inside the
    /// open folder, or null.</summary>
    private string? ClassSource(string? viewPath, string qualified)
    {
        if (!FxmlControllerBridge.IsClassName(qualified) || Session?.Root is not { } inside)
        {
            return null;
        }
        string relative = qualified.Replace('.', Path.DirectorySeparatorChar);
        foreach (string folder in ClassRoots(viewPath))
        {
            foreach (string extension in new[] { ".java", ".kt" })
            {
                string candidate = Path.GetFullPath(Path.Combine(folder, relative + extension));
                if (PathNames.IsUnder(candidate, inside) && File.Exists(candidate))
                {
                    return candidate;
                }
            }
        }
        return null;
    }

    /// <summary>Controller ↗: the view's controller opened; on a controller, FXML ↗: the view naming it.</summary>
    private void OpenFxmlController()
    {
        if (!IsFxml(SourcePath))
        {
            IdeErrors.Observe(OpenFxmlViewAsync());
            return;
        }
        if (FxmlControllerPath(out string why) is { } controller)
        {
            OpenSource(controller);
            Editor.Focus();
        }
        else
        {
            StatusText = why;
        }
    }

    /// <summary>A .fxml file's outline for the navigation bar: its objects, each under the one holding it
    /// (<c>VBox › Button#convertBtn</c>).</summary>
    private IReadOnlyList<SymbolRow> FxmlOutline(string path) => FxmlOutline(path, Editor.Document.Snapshot);

    /// <summary>A .fxml file's outline read from one text of it (a resting group's).</summary>
    private static IReadOnlyList<SymbolRow> FxmlOutline(string path, TextSnapshot text)
    {
        return [.. FxmlElements.Instances(FxmlElements.Scan(text.ToString())).Select(row =>
        {
            TextPosition at = text.GetPosition(row.Element.Start);
            int endLine = text.GetPosition(Math.Max(row.Element.Start, Math.Min(text.Length, row.Element.End) - 1)).Line;
            return new SymbolRow(row.Element.Label, null, null, SymbolKind.Object, path, at, row.Depth, endLine);
        })];
    }
}
