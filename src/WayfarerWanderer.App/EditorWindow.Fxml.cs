using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Passenger.Core;
using Passenger.Text;
using WayfarerWanderer.App.Fxml;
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
/// with its undo. The mode chosen is kept for the folder. The previewer (<see cref="FxmlPreviewHost"/>) runs the project's
/// JavaFX code, so a folder not trusted starts none and says why.</summary>
public sealed partial class EditorWindow
{
    /// <summary>Why a folder not trusted draws no preview.</summary>
    public const string FxmlPreviewRestricted = "The preview runs the project's JavaFX code, so it draws once you trust this folder.";

    /// <summary>How wide the designer's sides start.</summary>
    private const double DesignLeftWidth = 250;
    private const double DesignRightWidth = 300;

    private readonly Grid editorArea = new() { ColumnDefinitions = new ColumnDefinitions("*,0,0") };
    private readonly Grid designArea = new() { ColumnDefinitions = new ColumnDefinitions("0,0,*,0,0") };
    private HairlineDivider fxmlDivider = null!;
    private HairlineDivider designLeftDivider = null!;
    private HairlineDivider designRightDivider = null!;
    private FxmlViewMode fxmlMode = FxmlViewMode.Code;
    private string? fxmlModeRoot;

    /// <summary>The window's FXML previewer.</summary>
    public FxmlPreviewHost FxmlPreviews { get; } = new();

    /// <summary>What the preview pane shows.</summary>
    public FxmlPreviewModel FxmlPreviewModel { get; private set; } = null!;

    /// <summary>The preview pane beside the editor, shown in Split.</summary>
    public FxmlPreviewPane FxmlPreview { get; private set; } = null!;

    /// <summary>The visual designer round the preview pane, in Design.</summary>
    public FxmlDesignerView FxmlDesigner { get; private set; } = null!;

    /// <summary>A .fxml tab's <c>Code | Split | Design</c>, at the tab strip's end.</summary>
    public Segments<FxmlViewMode> FxmlModes { get; } = new();

    /// <summary>A .fxml tab's jump to its <c>fx:controller</c>'s source.</summary>
    public Button FxmlControllerButton { get; } = new() { Content = "Controller ↗", Classes = { StyleClasses.Caption }, VerticalAlignment = VerticalAlignment.Center };

    /// <summary>How .fxml files are shown in this folder.</summary>
    public FxmlViewMode FxmlMode => fxmlMode;

    /// <summary>Whether the visual designer shows.</summary>
    public bool FxmlDesignShown => FxmlDesigner is { Left.IsVisible: true };

    /// <summary>The editor and, beside it in Split, a .fxml file's preview, with the inline diff over both; in Design the
    /// designer's sides round the preview.</summary>
    private Grid EditorArea()
    {
        FxmlPreviewModel = new FxmlPreviewModel(SendFxmlPreview);
        FxmlPreview = new FxmlPreviewPane(FxmlPreviewModel) { IsVisible = false, MinWidth = 220 };
        FxmlPreview.ElementClicked += (_, element) => GoToFxmlElement(element);
        FxmlPreviewModel.Changed += (_, _) => OutlineCaretElement();
        FxmlPreviews.Replied += (_, reply) => FxmlPreviewModel.Receive(reply);
        FxmlPreviews.Stopped += (_, why) => FxmlPreviewModel.Stopped(why);
        fxmlDivider = new HairlineDivider(GridResizeDirection.Columns) { IsVisible = false };
        Editor.MinWidth = 160;
        Grid.SetColumn(fxmlDivider, 1);
        Grid.SetColumn(FxmlPreview, 2);
        Grid.SetColumnSpan(inlineDiffHost, 3);
        editorArea.Children.Add(Editor);
        editorArea.Children.Add(fxmlDivider);
        editorArea.Children.Add(FxmlPreview);
        editorArea.Children.Add(inlineDiffHost);

        FxmlDesigner = new FxmlDesignerView(Editor, FxmlPreview, designArea);
        FxmlDesigner.Left.IsVisible = FxmlDesigner.Right.IsVisible = false;
        FxmlDesigner.Edited += (_, words) => StatusText = words;
        FxmlDesigner.Controllers = model => FxmlControllerOf(SourcePath, model.Text);
        FxmlDesigner.Inspector.ClassExists = qualified => ClassSource(SourcePath, qualified) is not null;
        FxmlDesigner.PropertySet += (_, set) => FollowFxmlRename(set.Name, set.Was, set.Value);
        FxmlDesigner.Inspector.BindAsked += (_, node) => BindFxmlField(node);
        FxmlDesigner.Inspector.HandlerAsked += (_, asked) => CreateFxmlHandler(asked.Node, asked.Event);
        designLeftDivider = new HairlineDivider(GridResizeDirection.Columns) { IsVisible = false };
        designRightDivider = new HairlineDivider(GridResizeDirection.Columns) { IsVisible = false };
        Grid.SetColumn(designLeftDivider, 1);
        Grid.SetColumn(editorArea, 2);
        Grid.SetColumn(designRightDivider, 3);
        Grid.SetColumn(FxmlDesigner.Right, 4);
        Grid.SetColumnSpan(FxmlDesigner.Overlay, 5);
        designArea.Children.Add(FxmlDesigner.Left);
        designArea.Children.Add(designLeftDivider);
        designArea.Children.Add(editorArea);
        designArea.Children.Add(designRightDivider);
        designArea.Children.Add(FxmlDesigner.Right);
        designArea.Children.Add(FxmlDesigner.Overlay);

        FxmlModes.Add(FxmlViewMode.Code, "Code", "FxmlCode");
        FxmlModes.Add(FxmlViewMode.Split, "Split", "FxmlSplit");
        ToolTip.SetTip(FxmlModes.Add(FxmlViewMode.Design, "Design", "FxmlDesign"), "The visual designer: palette, component tree, canvas and Inspector");
        FxmlModes.Chosen += (_, mode) => ChooseFxmlMode(mode);
        FxmlModes.IsVisible = false;
        FxmlControllerButton.IsVisible = false;
        FxmlControllerButton.Click += (_, _) => OpenFxmlController();
        EditorTabs.Tools.Children.Add(FxmlModes);
        EditorTabs.Tools.Children.Add(FxmlControllerButton);

        Editor.SelectionChanged += (_, _) => OutlineCaretElement();
        // In Design the editor has no width but would still take typing: whatever hands it the keys (a tab chosen, a
        // dialog closed) hands them to the component tree instead.
        Editor.GotFocus += (_, _) =>
        {
            if (FxmlDesignShown)
            {
                FxmlDesigner.Tree.FocusRows();
            }
        };
        Editor.PropertyChanged += (_, e) =>
        {
            if (e.Property == Visual.IsVisibleProperty)
            {
                FxmlFollowsFile();
            }
        };
        Closed += (_, _) =>
        {
            FxmlDesigner.Follow(null);
            FxmlPreviews.Dispose();
            FxmlPreviewModel.Dispose();
        };
        AddComposePreview();
        return designArea;
    }

    /// <summary>Whether a path is a .fxml file's.</summary>
    private static bool IsFxml(string? path) => path is not null && Path.GetExtension(path).Equals(".fxml", StringComparison.OrdinalIgnoreCase);

    /// <summary>Shows a .fxml mode, kept for the folder, the keys left with the editor (with the component tree in Design).</summary>
    public void ChooseFxmlMode(FxmlViewMode mode)
    {
        bool focused = Editor.IsFocused || Editor.IsKeyboardFocusWithin || FxmlModes.IsKeyboardFocusWithin
            || FxmlDesigner.Left.IsKeyboardFocusWithin || FxmlDesigner.Right.IsKeyboardFocusWithin;
        fxmlMode = mode;
        if (Session?.Root is { } root && EditorApplication.State?.FxmlViews is { } kept)
        {
            kept.Set(kept.Value.Chosen(root, mode.ToString()));
        }
        FxmlFollowsFile();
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

    /// <summary>The file shown changed, or the editor was hidden or shown: a .fxml file's tools and preview follow it.</summary>
    private void FxmlFollowsFile()
    {
        if (FxmlPreview is null || ComposePreview is null)
        {
            return;
        }
        if (Session?.Root != fxmlModeRoot)
        {
            fxmlModeRoot = Session?.Root;
            fxmlMode = fxmlModeRoot is { } root && EditorApplication.State?.FxmlViews.Value.ModeOf(root) is { } kept
                && Enum.TryParse(kept, out FxmlViewMode mode) ? mode : FxmlViewMode.Code;
        }
        string? path = Editor.IsVisible && !inlineDiffHost.IsVisible ? SourcePath : null;
        bool fxml = IsFxml(path);
        // A Kotlin file with @Preview functions shows them in the same column, in Split (EditorWindow.Compose.cs).
        bool composed = !fxml && HasComposePreviews(path);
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
        FxmlModes.Choice = fxmlMode;
        bool split = fxml && fxmlMode == FxmlViewMode.Split;
        bool design = fxml && fxmlMode == FxmlViewMode.Design;
        bool previewed = split || design;
        // Design keeps the editor (its text, caret and undo are the designer's) but gives it no width.
        editorArea.ColumnDefinitions[0].Width = design ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        Editor.MinWidth = design ? 0 : 160;
        editorArea.ColumnDefinitions[1].Width = split || composeShown ? new GridLength(1) : new GridLength(0);
        editorArea.ColumnDefinitions[2].Width = previewed || composeShown ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        fxmlDivider.IsVisible = split || composeShown;
        FxmlPreview.IsVisible = previewed;
        FxmlPreview.Designing = design;
        if (design != FxmlDesigner.Left.IsVisible)
        {
            designArea.ColumnDefinitions[0].Width = design ? new GridLength(DesignLeftWidth) : new GridLength(0);
            designArea.ColumnDefinitions[1].Width = design ? new GridLength(1) : new GridLength(0);
            designArea.ColumnDefinitions[3].Width = design ? new GridLength(1) : new GridLength(0);
            designArea.ColumnDefinitions[4].Width = design ? new GridLength(DesignRightWidth) : new GridLength(0);
        }
        FxmlDesigner.Left.IsVisible = FxmlDesigner.Right.IsVisible = designLeftDivider.IsVisible = designRightDivider.IsVisible = design;
        FxmlDesigner.Follow(design ? Editor.Document : null);
        if (design && Editor.IsKeyboardFocusWithin)
        {
            // Another file shown in Design while the editor had the keys (a tab chosen from a .java file): the editor keeps
            // its focus without being focused again, so the keys go to the tree here.
            FxmlDesigner.Tree.FocusRows();
        }
        if (fxml)
        {
            ShowFxmlController();
        }
        if (previewed)
        {
            bool followed = FxmlPreviewModel.Path == path;
            FxmlPreviewModel.Follow(Editor.Document, path);
            if (!followed || (FxmlPreviewModel.Frame is null && FxmlPreviewModel.Empty is null && !FxmlPreviewModel.Typing.IsWaiting))
            {
                FxmlPreviewModel.DrawNow();
            }
        }
        else
        {
            FxmlPreviewModel.Follow(null, null);
            FxmlPreview.Outlined = null;
        }
        FxmlPreviewerFollowsOpenFiles();
        ComposeFollowsFile(path, composed, composeShown);
    }

    /// <summary>No .fxml file left open (the last one closed, shown or not): the previewer kept hidden goes with it.</summary>
    private void FxmlPreviewerFollowsOpenFiles()
    {
        if (!documents.Keys.Any(IsFxml))
        {
            FxmlPreviews.Restart();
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

    /// <summary>Draws the preview again where it shows: the folder trusted or read since, a build done, a new model.</summary>
    private void RedrawFxmlPreview()
    {
        if (FxmlPreview is { IsVisible: true } && FxmlPreviewModel.Path is not null)
        {
            FxmlPreviewModel.DrawNow();
        }
        RedrawComposePreview();
    }

    /// <summary>A build ended or the project was read again: the previewer starts again on the new classes and classpath.</summary>
    private void FollowFxmlBuilds(ProjectSession session)
    {
        // The Compose previews follow too (EditorWindow.Compose.cs): drawn again, or kept as they were after a failed build.
        void Built(bool succeeded)
        {
            if (Session != session)
            {
                return;
            }
            FxmlPreviews.Restart();
            if (FxmlPreview is { IsVisible: true } && FxmlPreviewModel.Path is not null)
            {
                FxmlPreviewModel.DrawNow();
            }
            FollowComposeBuild(succeeded);
        }
        session.BuildEnded += succeeded => UiThread.Post(() => Built(succeeded));
        session.SnapshotChanged += () => Built(true);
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
        FxmlPreviewTarget target = new(request.Path, session.Root, module);
        return FxmlPreviews.Send(target, module is null ? request : request with { ResourceRoots = FxmlPreviewer.ResourceRoots(module) });
    }

    /// <summary>A click on the preview: the caret to the element's name in its start tag, the keys to the editor (to the
    /// component tree in Design, where the element is chosen).</summary>
    private void GoToFxmlElement(FxmlPreviewElement element)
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
    private IReadOnlyList<SymbolRow> FxmlOutline(string path)
    {
        TextSnapshot text = Editor.Document.Snapshot;
        return [.. FxmlElements.Instances(FxmlElements.Scan(text.ToString())).Select(row =>
        {
            TextPosition at = text.GetPosition(row.Element.Start);
            int endLine = text.GetPosition(Math.Max(row.Element.Start, Math.Min(text.Length, row.Element.End) - 1)).Line;
            return new SymbolRow(row.Element.Label, null, null, SymbolKind.Object, path, at, row.Depth, endLine);
        })];
    }
}
