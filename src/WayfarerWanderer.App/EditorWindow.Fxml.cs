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

/// <summary>How a .fxml file's tab shows it: its code alone, its code beside its live preview, or (to come) the visual
/// designer.</summary>
public enum FxmlViewMode
{
    Code,
    Split,
    Design,
}

/// <summary>A .fxml file's live preview beside the editor: its tab offers <c>Code | Split | Design</c> and a jump to its
/// controller at the tab strip's end; Split shows the real JavaFX drawing of the text as it stands beside the code
/// (<see cref="FxmlPreviewPane"/>), drawn again as typing pauses, a click on it going to the element's tag and the caret's
/// element outlined in it. The mode chosen is kept for the folder. The previewer (<see cref="FxmlPreviewHost"/>) runs the
/// project's JavaFX code, so a folder not trusted starts none and says why.</summary>
public sealed partial class EditorWindow
{
    /// <summary>Why a folder not trusted draws no preview.</summary>
    public const string FxmlPreviewRestricted = "The preview runs the project's JavaFX code, so it draws once you trust this folder.";

    private readonly Grid editorArea = new() { ColumnDefinitions = new ColumnDefinitions("*,0,0") };
    private HairlineDivider fxmlDivider = null!;
    private FxmlViewMode fxmlMode = FxmlViewMode.Code;
    private string? fxmlModeRoot;

    /// <summary>The window's FXML previewer.</summary>
    public FxmlPreviewHost FxmlPreviews { get; } = new();

    /// <summary>What the preview pane shows.</summary>
    public FxmlPreviewModel FxmlPreviewModel { get; private set; } = null!;

    /// <summary>The preview pane beside the editor, shown in Split.</summary>
    public FxmlPreviewPane FxmlPreview { get; private set; } = null!;

    /// <summary>A .fxml tab's <c>Code | Split | Design</c>, at the tab strip's end.</summary>
    public Segments<FxmlViewMode> FxmlModes { get; } = new();

    /// <summary>A .fxml tab's jump to its <c>fx:controller</c>'s source.</summary>
    public Button FxmlControllerButton { get; } = new() { Content = "Controller ↗", Classes = { StyleClasses.Caption }, VerticalAlignment = VerticalAlignment.Center };

    /// <summary>How .fxml files are shown in this folder.</summary>
    public FxmlViewMode FxmlMode => fxmlMode;

    /// <summary>The editor and, beside it in Split, a .fxml file's preview, with the inline diff over both.</summary>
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

        FxmlModes.Add(FxmlViewMode.Code, "Code", "FxmlCode");
        FxmlModes.Add(FxmlViewMode.Split, "Split", "FxmlSplit");
        var design = FxmlModes.Add(FxmlViewMode.Design, "Design", "FxmlDesign");
        design.IsEnabled = false;
        ToolTip.SetTip(design, "The visual designer isn't available yet");
        ToolTip.SetShowOnDisabled(design, true);
        FxmlModes.Chosen += (_, mode) => ChooseFxmlMode(mode);
        FxmlModes.IsVisible = false;
        FxmlControllerButton.IsVisible = false;
        FxmlControllerButton.Click += (_, _) => OpenFxmlController();
        EditorTabs.Tools.Children.Add(FxmlModes);
        EditorTabs.Tools.Children.Add(FxmlControllerButton);

        Editor.SelectionChanged += (_, _) => OutlineCaretElement();
        Editor.PropertyChanged += (_, e) =>
        {
            if (e.Property == Visual.IsVisibleProperty)
            {
                FxmlFollowsFile();
            }
        };
        Closed += (_, _) =>
        {
            FxmlPreviews.Dispose();
            FxmlPreviewModel.Dispose();
        };
        return editorArea;
    }

    /// <summary>Whether a path is a .fxml file's.</summary>
    private static bool IsFxml(string? path) => path is not null && Path.GetExtension(path).Equals(".fxml", StringComparison.OrdinalIgnoreCase);

    /// <summary>Shows a .fxml mode (Design waits for the designer), kept for the folder, the keys left with the editor.</summary>
    public void ChooseFxmlMode(FxmlViewMode mode)
    {
        if (mode == FxmlViewMode.Design)
        {
            FxmlModes.Choice = fxmlMode;
            return;
        }
        bool focused = Editor.IsFocused || Editor.IsKeyboardFocusWithin || FxmlModes.IsKeyboardFocusWithin;
        fxmlMode = mode;
        if (Session?.Root is { } root && EditorApplication.State?.FxmlViews is { } kept)
        {
            kept.Set(kept.Value.Chosen(root, mode.ToString()));
        }
        FxmlFollowsFile();
        if (focused && Editor.IsVisible)
        {
            Editor.Focus();
        }
    }

    /// <summary>The file shown changed, or the editor was hidden or shown: a .fxml file's tools and preview follow it.</summary>
    private void FxmlFollowsFile()
    {
        if (FxmlPreview is null)
        {
            return;
        }
        if (Session?.Root != fxmlModeRoot)
        {
            fxmlModeRoot = Session?.Root;
            fxmlMode = fxmlModeRoot is { } root && EditorApplication.State?.FxmlViews.Value.ModeOf(root) is { } kept
                && Enum.TryParse(kept, out FxmlViewMode mode) && mode != FxmlViewMode.Design ? mode : FxmlViewMode.Code;
        }
        string? path = Editor.IsVisible && !inlineDiffHost.IsVisible ? SourcePath : null;
        bool fxml = IsFxml(path);
        FxmlModes.IsVisible = FxmlControllerButton.IsVisible = fxml;
        FxmlModes.Choice = fxmlMode;
        bool split = fxml && fxmlMode == FxmlViewMode.Split;
        editorArea.ColumnDefinitions[1].Width = split ? new GridLength(1) : new GridLength(0);
        editorArea.ColumnDefinitions[2].Width = split ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        fxmlDivider.IsVisible = FxmlPreview.IsVisible = split;
        if (fxml)
        {
            ShowFxmlController();
        }
        if (split)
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
    }

    /// <summary>A build ended or the project was read again: the previewer starts again on the new classes and classpath.</summary>
    private void FollowFxmlBuilds(ProjectSession session)
    {
        void Restart()
        {
            if (Session != session)
            {
                return;
            }
            FxmlPreviews.Restart();
            RedrawFxmlPreview();
        }
        session.BuildEnded += _ => UiThread.Post(Restart);
        session.SnapshotChanged += Restart;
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

    /// <summary>A click on the preview: the caret to the element's name in its start tag, the keys to the editor.</summary>
    private void GoToFxmlElement(FxmlPreviewElement element)
    {
        TextSnapshot text = Editor.Document.Snapshot;
        Editor.GoTo(text.GetPosition(Math.Clamp(element.NameStart, 0, text.Length)));
        FxmlPreview.Outlined = element;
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

    /// <summary>The source of the shown file's <c>fx:controller</c>, under its module's source roots (else the folder's
    /// <c>src/main/java</c> and <c>src/main/kotlin</c>); null, with why, where it names none or none is found.</summary>
    private string? FxmlControllerPath(out string why)
    {
        IReadOnlyList<FxmlElement> elements = FxmlElements.Scan(Editor.Document.Snapshot.ToString());
        string? controller = elements.FirstOrDefault(e => e.Depth == 0)?.Attribute("fx:controller")?.Trim();
        if (controller is not { Length: > 0 })
        {
            why = "This view names no fx:controller";
            return null;
        }
        string relative = controller.Replace('.', Path.DirectorySeparatorChar);
        List<string> roots = [];
        if (Session?.Snapshot is { } snapshot && SourcePath is { } path)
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
        foreach (string folder in roots)
        {
            foreach (string extension in new[] { ".java", ".kt" })
            {
                string candidate = Path.Combine(folder, relative + extension);
                if (File.Exists(candidate))
                {
                    why = string.Empty;
                    return candidate;
                }
            }
        }
        why = $"{controller[(controller.LastIndexOf('.') + 1)..]} is not found under the source folders";
        return null;
    }

    /// <summary>Controller ↗: the view's controller opened.</summary>
    private void OpenFxmlController()
    {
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
