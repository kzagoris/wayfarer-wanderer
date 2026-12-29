using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Passenger.Core;
using Passenger.Text;
using WayfarerWanderer.App.Designer;
using WayfarerWanderer.App.Fxml;
using WayfarerWanderer.App.Previews;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Editors;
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

    /// <summary>The splits whose surfaces have the FXML designer and its preview, the form designer and its, and the Compose
    /// previews: one of each for the window, over the file of the split that shows one (<see cref="HolderOf"/>).</summary>
    private EditorGroup fxmlGroup = null!;
    private EditorGroup formGroup = null!;
    private EditorGroup composeGroup = null!;

    /// <summary>The window closed, its designers and previews let go of with it.</summary>
    private bool designersGone;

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
    public Segments<FxmlViewMode> FxmlModes => splits.Active.Tools.FxmlModes;

    /// <summary>A .fxml tab's jump to its <c>fx:controller</c>'s source.</summary>
    public Button FxmlControllerButton => splits.Active.Tools.FxmlControllerButton;

    /// <summary>How .fxml files are shown in this folder.</summary>
    public FxmlViewMode FxmlMode => fxmlModes.Mode;

    /// <summary>Whether the visual designer shows in the split worked in.</summary>
    public bool FxmlDesignShown => fxmlGroup == splits.Active && FxmlDesigner is { Left.IsVisible: true };

    /// <summary>What every split's tab strip offers at its end: the previews' layouts, the designers' modes and the jumps
    /// between a view or form and its class.</summary>
    private DesignerTools NewDesignerTools()
    {
        DesignerTools tools = new()
        {
            PreviewLayouts = new Segments<Shell.State.PaneView> { IsVisible = false },
            FxmlModes = fxmlModes.NewSegments(),
            FormModes = formModes.NewSegments(),
            ComposeModes = new Segments<ComposeViewMode> { IsVisible = false },
        };
        ToolTip.SetTip(tools.PreviewLayouts.Add(Shell.State.PaneView.Editor, "Editor", "PreviewEditorOnly"), "Editor Only");
        ToolTip.SetTip(tools.PreviewLayouts.Add(Shell.State.PaneView.Split, "Split", "PreviewEditorAndPreview"), "Editor and Preview");
        ToolTip.SetTip(tools.PreviewLayouts.Add(Shell.State.PaneView.Preview, "Preview", "PreviewOnly"), "Preview Only");
        tools.ComposeModes.Add(ComposeViewMode.Code, "Code", "ComposeCode");
        ToolTip.SetTip(tools.ComposeModes.Add(ComposeViewMode.Split, "Split", "ComposeSplit"), "The code beside its @Preview functions, drawn");
        ToolTip.SetShowOnDisabled(tools.FormClassButton, true);
        return tools;
    }

    /// <summary>The designers and previews beside or round a split's editor: in Split a designer file's preview (a .fxml
    /// file's, a .form file's, a Kotlin file's Compose previews), in Design a designer's sides round its preview
    /// (<see cref="DesignerLayout"/>); and each split's own file previews.</summary>
    private void AddDesigners()
    {
        fxmlGroup = formGroup = composeGroup = splits.Active;
        FxmlPreviewModel = new FxmlPreviewModel(SendFxmlPreview);
        FxmlPreview = new FxmlPreviewPane(FxmlPreviewModel) { IsVisible = false, MinWidth = 220 };
        FxmlPreview.ElementClicked += (_, element) => GoToFxmlElement(element);
        FxmlPreviewModel.Changed += (_, _) => OutlineCaretElement();
        FxmlPreviews.Replied += (_, reply) => FxmlPreviewModel.Receive(reply);
        FxmlPreviews.Stopped += (_, why) => FxmlPreviewModel.Stopped(why);

        FxmlDesigner = new FxmlDesignerView(Editor, FxmlPreview);
        FxmlDesigner.Edited += (_, words) => StatusText = words;
        FxmlDesigner.Controllers = model => FxmlControllerOf(PathIn(fxmlGroup), model.Text);
        FxmlDesigner.Inspector.ClassExists = qualified => ClassSource(PathIn(fxmlGroup), qualified) is not null;
        FxmlDesigner.PropertySet += (_, set) => FollowFxmlRename(set.Name, set.Was, set.Value);
        FxmlDesigner.Inspector.BindAsked += (_, node) => BindFxmlField(node);
        FxmlDesigner.Inspector.HandlerAsked += (_, asked) => CreateFxmlHandler(asked.Node, asked.Event);
        PlaceFxmlDesigner();
        Closed += (_, _) =>
        {
            FxmlDesigner.Follow(null);
            FxmlPreviews.Dispose();
            FxmlPreviewModel.Dispose();
        };
        AddFormDesigner();
        AddComposePreview();
        AddFilePreviews();
        AddTables();
        splits.ForEachGroup(group =>
        {
            DesignerTools tools = group.Tools;
            tools.FxmlModes.Chosen += (_, mode) =>
            {
                WorkIn(group);
                ChooseFxmlMode(mode);
            };
            tools.FormModes.Chosen += (_, mode) =>
            {
                WorkIn(group);
                ChooseFormMode(mode);
            };
            tools.ComposeModes.Chosen += (_, mode) =>
            {
                WorkIn(group);
                ChooseComposeMode(mode);
            };
            tools.FxmlControllerButton.Click += (_, _) =>
            {
                WorkIn(group);
                OpenFxmlController();
            };
            tools.FormClassButton.Click += (_, _) =>
            {
                WorkIn(group);
                OpenFormCounterpart();
            };
            group.Editor.SelectionChanged += (_, _) =>
            {
                if (group == fxmlGroup)
                {
                    OutlineCaretElement();
                }
                if (group == formGroup)
                {
                    OutlineCaretFormElement();
                }
                if (group == composeGroup)
                {
                    OutlineCaretPreview();
                }
            };
            // In Design the editor has no width but would still take typing: whatever hands it the keys (a tab chosen, a
            // dialog closed) hands them to the component tree instead.
            group.Editor.GotFocus += (_, _) =>
            {
                if (group == splits.Active)
                {
                    FocusDesignerTree();
                }
            };
            group.Editor.PropertyChanged += (_, e) =>
            {
                if (e.Property == Visual.IsVisibleProperty && group == splits.Active)
                {
                    DesignersFollowFile();
                }
            };
        });
    }

    /// <summary>The FXML preview and the designer's sides and overlay put on their split's surface.</summary>
    private void PlaceFxmlDesigner()
    {
        fxmlGroup.Layout.AddPreview(FxmlPreview);
        fxmlGroup.Layout.AddSides(FxmlDesigner.Left, FxmlDesigner.Right);
        fxmlGroup.Layout.AddOverlay(FxmlDesigner.Overlay);
    }

    /// <summary>The FXML designer and its preview taken from the split that had them to another's surface and editor.</summary>
    private void HandFxmlDesignerTo(EditorGroup group)
    {
        if (group == fxmlGroup)
        {
            return;
        }
        fxmlGroup.Layout.RemovePreview(FxmlPreview);
        fxmlGroup.Layout.RemoveSides(FxmlDesigner.Left, FxmlDesigner.Right, FxmlDesigner.Overlay);
        fxmlGroup = group;
        FxmlDesigner.Attach(group.Editor);
        PlaceFxmlDesigner();
    }

    /// <summary>The designers and previews a group that goes has, handed to the one worked in.</summary>
    private void HandDesignersOn(EditorGroup group)
    {
        if (group == fxmlGroup)
        {
            HandFxmlDesignerTo(splits.Active);
        }
        if (group == formGroup)
        {
            HandFormDesignerTo(splits.Active);
        }
        if (group == composeGroup)
        {
            HandComposePreviewTo(splits.Active);
        }
    }

    /// <summary>Which split one of the window's designers stands in: the one worked in where its file is of that kind, else
    /// the one it stands in while that shows one, else another that does; null where none does.</summary>
    private EditorGroup? HolderOf(EditorGroup now, Func<EditorGroup, bool> shows) =>
        shows(splits.Active) ? splits.Active
        : splits.Groups.Contains(now) && shows(now) ? now
        : splits.Groups.FirstOrDefault(shows);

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

    /// <summary>The file a group's previews and designer are of: the one its editor shows, with no diff over it.</summary>
    private string? DesignedPath(EditorGroup group) =>
        group.Editor.IsVisible && !(group == splits.Active && inlineDiffHost.IsVisible) ? PathIn(group) : null;

    /// <summary>A file shown changed, or an editor was hidden or shown: each split's tools and previews follow its file, and
    /// the designers the split they now stand in (a .fxml file's here, a .form file's in <c>EditorWindow.Forms.cs</c>, a
    /// Kotlin file's Compose previews in <c>EditorWindow.Compose.cs</c>), laid out by <see cref="DesignerLayout"/>. A second
    /// split showing a designer's kind of file shows its code.</summary>
    private void DesignersFollowFile()
    {
        if (designersGone || FxmlPreview is null || ComposePreview is null || FormPreview is null)
        {
            return;
        }
        fxmlModes.Follow(Session?.Root);
        formModes.Follow(Session?.Root);
        IReadOnlyList<EditorGroup> groups = splits.Groups;
        // A Kotlin file with @Preview functions shows them in the same column, in Split (EditorWindow.Compose.cs).
        HashSet<EditorGroup> composed = [.. groups.Where(HasComposePreviews)];
        EditorGroup? fxml = fxmlModes.Mode == FxmlViewMode.Code ? null : HolderOf(fxmlGroup, g => IsFxml(DesignedPath(g)));
        EditorGroup? form = formModes.Mode == FormViewMode.Code ? null : HolderOf(formGroup, g => IsForm(DesignedPath(g)));
        EditorGroup? compose = composeMode == ComposeViewMode.Split ? HolderOf(composeGroup, composed.Contains) : null;
        HandFxmlDesignerTo(fxml ?? fxmlGroup);
        HandFormDesignerTo(form ?? formGroup);
        HandComposePreviewTo(compose ?? composeGroup);
        foreach (EditorGroup group in groups)
        {
            LayOut(group, group == fxml, group == form, composed.Contains(group), group == compose);
        }
        FxmlFollowsFile(fxml);
        FormFollowsFile(form);
        if (Editor.IsKeyboardFocusWithin && (FxmlDesignShown || FormDesignShown))
        {
            // Another file shown in Design while the editor had the keys (a tab chosen from a .java file): the editor keeps
            // its focus without being focused again, so the keys go to the tree here.
            FocusDesignerTree();
        }
        PreviewersFollowOpenFiles();
        ComposeFollowsFile(compose);
    }

    /// <summary>A split laid out for its file: its tools at its tab strip's end, and its editor beside, under or without the
    /// previews and the designers standing there.</summary>
    private void LayOut(EditorGroup group, bool fxmlHeld, bool formHeld, bool composed, bool composeHeld)
    {
        string? path = DesignedPath(group);
        DesignerTools tools = group.Tools;
        bool fxml = IsFxml(path);
        bool form = IsForm(path);
        // A controller's .java (it has @FXML) jumps the other way, to the view naming it.
        bool controllerShown = !fxml && path is not null && Path.GetExtension(path).Equals(".java", StringComparison.OrdinalIgnoreCase)
            && group.Editor.Document.Snapshot.ToString().Contains("@FXML", StringComparison.Ordinal);
        tools.FxmlModes.IsVisible = fxml;
        tools.FxmlModes.Choice = fxmlModes.Mode;
        tools.FormModes.IsVisible = form;
        tools.FormModes.Choice = formModes.Mode;
        tools.ComposeModes.IsVisible = composed;
        tools.ComposeModes.Choice = composeMode;
        tools.FxmlControllerButton.IsVisible = fxml || controllerShown;
        tools.FxmlControllerButton.Content = fxml ? "Controller ↗" : "FXML ↗";
        if (controllerShown)
        {
            tools.FxmlControllerButton.IsEnabled = true;
            ToolTip.SetTip(tools.FxmlControllerButton, "Open the view whose fx:controller is this class");
        }
        else if (fxml)
        {
            ShowFxmlController(group);
        }
        FormClassButtonFollowsFile(group, path, form);
        bool design = (fxmlHeld && fxmlModes.Mode == FxmlViewMode.Design) || (formHeld && formModes.Mode == FormViewMode.Design);
        bool split = !design && (fxmlHeld || formHeld || composeHeld);
        // A Markdown file's, an SVG's or an HTML file's preview beside the editor or alone (EditorWindow.Previews.cs).
        (bool code, bool divider, bool preview, bool stacked) = PreviewsFollowFile(group, path) ?? (!design, split, split || design, false);
        // Design keeps the editor (its text, caret and undo are the designer's) but gives it no width, as does a preview alone.
        group.Layout.Arrange(code: code, divider: divider, preview: preview, designing: design, stacked: stacked);
        group.Editor.MinWidth = code ? 160 : 0;
    }

    /// <summary>The .fxml preview and designer follow the file of the split they stand in; null where no split shows them.</summary>
    private void FxmlFollowsFile(EditorGroup? group)
    {
        bool design = group is not null && fxmlModes.Mode == FxmlViewMode.Design;
        FxmlPreview.IsVisible = group is not null;
        FxmlPreview.Designing = design;
        FxmlDesigner.Left.IsVisible = FxmlDesigner.Right.IsVisible = design;
        FxmlDesigner.Follow(design ? group!.Editor.Document : null);
        if (group is null)
        {
            FxmlPreviewModel.Follow(null, null);
            FxmlPreview.Outlined = null;
            return;
        }
        string? path = DesignedPath(group);
        bool followed = FxmlPreviewModel.Path == path;
        FxmlPreviewModel.Follow(group.Editor.Document, path);
        if (!followed || (FxmlPreviewModel.Frame is null && FxmlPreviewModel.Empty is null && !FxmlPreviewModel.Typing.IsWaiting && !FxmlPreviewModel.IsDrawing))
        {
            FxmlPreviewModel.DrawNow();
        }
        OutlineCaretElement();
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
        if ((ComposePreviewer.IsRunning || composeBuildPath is not null)
            && !documents.Any(file => IsKotlin(file.Key) && ComposePreviews.MayHavePreviews(file.Value.Document.Snapshot.ToString())))
        {
            EndComposePreviews();
        }
    }

    /// <summary>A split's Controller ↗ follows its file's <c>fx:controller</c>: as the file is shown, and as its editing pauses.</summary>
    private void ShowFxmlController(EditorGroup group)
    {
        Button button = group.Tools.FxmlControllerButton;
        string? controller = FxmlControllerPath(PathIn(group), group.Editor.Document.Snapshot.ToString(), out _, out string why);
        button.IsEnabled = controller is not null;
        ToolTip.SetTip(button, controller is not null ? $"Open {Path.GetFileName(controller)}" : why);
        ToolTip.SetShowOnDisabled(button, true);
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
        session.BuildRan += () =>
        {
            if (Session == session) UnawaitedWork.Observe(TakeKotlinBuiltAsync());
        };
        session.SnapshotChanged += () =>
        {
            if (Session == session) UnawaitedWork.Observe(PreviewsFollowModelAsync(session));
        };
    }

    /// <summary>The project was read again: a previewer starts again on another model, or where the classes on disk are not those it started on. One that runs on the same ones is left alone.</summary>
    private async Task PreviewsFollowModelAsync(ProjectSession session)
    {
        bool IsCurrent(JvmModule module) => session.Linked.Builds.Any(build => build.Snapshot.Modules.Any(one => ReferenceEquals(one, module)));
        async Task FollowAsync(Task<bool> isBehind, Action follow)
        {
            if (await isBehind && Session == session && !closing) follow();
        }
        await Task.WhenAll(FollowAsync(FxmlPreviews.IsBehindAsync(IsCurrent), FxmlFollowsBuild), FollowAsync(FormPreviews.IsBehindAsync(IsCurrent), FormFollowsBuild),
            FollowAsync(ComposePreviewer.IsBehindAsync(IsCurrent), () => FollowComposeBuild(true)));
    }

    /// <summary>A build ended: the FXML and form previewers start again on the new classes,
    /// drawing again where they show; the Compose previews follow too (EditorWindow.Compose.cs), drawn again, or kept as
    /// they were after a failed build.</summary>
    internal void PreviewsFollowBuild(bool succeeded)
    {
        FxmlFollowsBuild();
        FormFollowsBuild();
        FollowComposeBuild(succeeded);
    }

    private void FxmlFollowsBuild()
    {
        FxmlPreviews.Restart();
        if (FxmlPreview is { IsVisible: true } && FxmlPreviewModel.Path is not null)
        {
            FxmlPreviewModel.DrawNow();
        }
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
        JvmTarget? held = OfFile(session, request.Path);
        PreviewTarget target = DrawnOf(session, request.Path, held);
        return FxmlPreviews.Send(target, held is null ? request : request with { ResourceRoots = FxmlPreviewer.ResourceRoots(held.Of, held.In) });
    }

    /// <summary>A click on the preview: the caret to the element's name in its start tag, the keys to the editor (to the
    /// component tree in Design, where the element is chosen).</summary>
    private void GoToFxmlElement(DesignerElement element)
    {
        WorkIn(fxmlGroup);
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
        if (FxmlPreview is not { IsVisible: true } || FxmlPreviewModel.Path != PathIn(fxmlGroup))
        {
            return;
        }
        int at = FxmlPreviewModel.ElementHolding(fxmlGroup.Editor.Selections.Primary.Caret);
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

    /// <summary>The source folders a view's classes are looked up in: the Java and Kotlin roots its set is compiled with (its own, then main's); for one of
    /// no module, and before the project is read, the folder's <c>src/main/java</c>, <c>src/main/kotlin</c> and <c>src</c>.</summary>
    private List<string> ClassRoots(string? viewPath)
    {
        List<string> roots = [];
        if (viewPath is not null && OwnersOf(viewPath) is { Module: not null } owners)
        {
            // What the build says is all there is: a folder by custom may be another module's, or none's.
            return [.. owners.Lookup(kind => kind is JvmSourceKind.MainJava or JvmSourceKind.MainKotlin or JvmSourceKind.TestJava or JvmSourceKind.TestKotlin)];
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
                if (PathNames.IsUnder(candidate, inside) && File.Exists(candidate) && WhyOutside(candidate) is null)
                {
                    return candidate;
                }
            }
        }
        return null;
    }

    /// <summary>Why a file that a designer found is not read or written, as a link leads it out of the open folder; null where it is in it. Asked as it is found and
    /// again as it is changed: a link may have been made since.</summary>
    private string? WhyOutside(string path) => Session?.Root is { } inside && !PathNames.IsUnder(PathNames.Canonical(path), PathNames.Canonical(inside))
        ? $"{Path.GetFileName(path)} leads out of {inside}, so it was left as it is" : null;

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
