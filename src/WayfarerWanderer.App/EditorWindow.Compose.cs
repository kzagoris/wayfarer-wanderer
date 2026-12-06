using Avalonia.Controls;
using Passenger.Core;
using Passenger.Editor;
using WayfarerWanderer.App.Compose;
using WayfarerWanderer.App.Previews;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App;

/// <summary>How a Kotlin file with <c>@Preview</c> functions is shown: its code alone, or its code beside its previews.</summary>
public enum ComposeViewMode
{
    Code,
    Split,
}

/// <summary>A Kotlin file's Compose previews beside the editor, as IntelliJ IDEA's Compose preview shows them: a file
/// with top-level <c>@Preview</c> functions offers <c>Code | Split</c> at the tab strip's end (Split at first), and
/// Split shows a card for each preview (<see cref="ComposePreviewPane"/>) drawn by the module's own Compose from its built
/// classes (<see cref="PreviewHost{TRequest}"/>). Saving a file of the module, while its previews show and nothing else
/// runs, builds the module (its <c>classes</c>), and every build that ends draws them again; Build &amp; Refresh does both
/// at once. While the module runs with Compose Hot Reload, its reload builds instead. A click on a card goes to its
/// <c>@Preview</c>, and the card whose preview holds the caret is outlined. The previewer runs the project's code, so a
/// folder not trusted starts none and says why.</summary>
public sealed partial class EditorWindow
{
    /// <summary>Why a folder not trusted draws no Compose preview.</summary>
    public const string ComposePreviewRestricted = "The preview runs the project's Compose code, so it draws once you trust this folder.";

    /// <summary>How long after a save the module is built for its previews, so a Save All builds once.</summary>
    public static readonly TimeSpan ComposeBuildPause = TimeSpan.FromMilliseconds(500);

    private ComposeViewMode composeMode = ComposeViewMode.Split;
    private Debounce composeBuild = null!;
    private string? composeBuildPath;

    /// <summary>The window's Compose previewer.</summary>
    public PreviewHost<ComposePreviewRequest> ComposePreviewer { get; } =
        new(Previewer.Compose, "The preview stopped answering: it starts again with the next build");

    /// <summary>What the Compose preview pane shows.</summary>
    public ComposePreviewModel ComposePreviewModel { get; private set; } = null!;

    /// <summary>The Compose preview pane beside the editor, shown in Split.</summary>
    public ComposePreviewPane ComposePreview { get; private set; } = null!;

    /// <summary>A Kotlin file's <c>Code | Split</c>, at the tab strip's end, where it has previews.</summary>
    public Segments<ComposeViewMode> ComposeModes { get; } = new();

    /// <summary>How Kotlin files with previews are shown in this window.</summary>
    public ComposeViewMode ComposeMode => composeMode;

    /// <summary>The Compose preview pane, in the editor area's preview column with the FXML preview, and its modes.</summary>
    private void AddComposePreview()
    {
        ComposePreviewModel = new ComposePreviewModel(SendComposePreviews);
        ComposePreview = new ComposePreviewPane(ComposePreviewModel) { IsVisible = false, MinWidth = 220 };
        ComposePreview.CardClicked += (_, card) => GoToComposePreview(card);
        ComposePreview.Refresh.Click += (_, _) => BuildComposePreviews(ComposePreviewModel.Path);
        ComposePreviewModel.Changed += (_, _) => OutlineCaretPreview();
        ComposePreviewer.Replied += (_, reply) => ComposePreviewModel.Receive(reply);
        ComposePreviewer.Stopped += (_, why) => ComposePreviewModel.Stopped(why);
        designerLayout.AddPreview(ComposePreview);
        composeBuild = new Debounce(ComposeBuildPause, () =>
        {
            BuildComposePreviews(composeBuildPath);
            return Task.CompletedTask;
        });

        ComposeModes.Add(ComposeViewMode.Code, "Code", "ComposeCode");
        ToolTip.SetTip(ComposeModes.Add(ComposeViewMode.Split, "Split", "ComposeSplit"), "The code beside its @Preview functions, drawn");
        ComposeModes.Chosen += (_, mode) => ChooseComposeMode(mode);
        ComposeModes.IsVisible = false;
        EditorTabs.Tools.Children.Insert(EditorTabs.Tools.Children.IndexOf(FormModes) + 1, ComposeModes);

        Editor.SelectionChanged += (_, _) => OutlineCaretPreview();
        Closed += (_, _) =>
        {
            composeBuild.Stop();
            ComposePreviewer.Dispose();
            ComposePreviewModel.Dispose();
        };
    }

    /// <summary>Shows Kotlin files with previews as their code alone, or beside their previews.</summary>
    public void ChooseComposeMode(ComposeViewMode mode)
    {
        bool focused = Editor.IsFocused || Editor.IsKeyboardFocusWithin || ComposeModes.IsKeyboardFocusWithin;
        composeMode = mode;
        DesignersFollowFile();
        if (focused && Editor.IsVisible)
        {
            Editor.Focus();
        }
    }

    /// <summary>Whether a path is a Kotlin file's.</summary>
    private static bool IsKotlin(string? path) => path is not null && Path.GetExtension(path).Equals(".kt", StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether the file shown has top-level <c>@Preview</c> functions (or its previews already show).</summary>
    private bool HasComposePreviews(string? path)
    {
        if (!IsKotlin(path))
        {
            return false;
        }
        if (ComposePreviewModel.Path == path && ComposePreviewModel.Cards.Count > 0)
        {
            return true;
        }
        string text = Editor.Document.Snapshot.ToString();
        return ComposePreviews.MayHavePreviews(text) && ComposePreviews.Scan(text, path!).Previews.Count > 0;
    }

    /// <summary>The file shown changed: a Kotlin file's modes and previews follow it. <paramref name="shown"/> says whether
    /// its previews are beside it now.</summary>
    private void ComposeFollowsFile(string? path, bool previewed, bool shown)
    {
        ComposeModes.IsVisible = previewed;
        ComposeModes.Choice = composeMode;
        ComposePreview.IsVisible = shown;
        if (!shown)
        {
            ComposePreviewModel.Follow(null, null);
            ComposePreview.Outlined = null;
            return;
        }
        bool followed = ComposePreviewModel.Path == path;
        ComposePreviewModel.Follow(Editor.Document, path);
        if (!followed)
        {
            ComposePreviewModel.DrawNow();
        }
        OutlineCaretPreview();
    }

    /// <summary>Draws the previews again where they show: the folder trusted or read since, a build done.</summary>
    private void RedrawComposePreview()
    {
        if (ComposePreview is { IsVisible: true } && ComposePreviewModel.Path is not null)
        {
            ComposePreviewModel.DrawNow();
        }
    }

    /// <summary>A build ended: the previewer starts again on the new classes and draws them; one that failed keeps the
    /// frames drawn and says so.</summary>
    private void FollowComposeBuild(bool succeeded)
    {
        ComposePreviewer.Restart();
        if (succeeded)
        {
            RedrawComposePreview();
        }
        else if (ComposePreview is { IsVisible: true })
        {
            ComposePreviewModel.BuildFailed();
        }
    }

    /// <summary>A file was saved: where the shown previews' module holds it, their module is built again after a pause
    /// (while it runs with Hot Reload, the reload builds instead).</summary>
    private void ComposeFileSaved(string path)
    {
        if (ComposePreview is not { IsVisible: true } || ComposePreviewModel.Path is not { } previewed
            || Session is not { IsTrusted: true } session || ModuleOf(session, previewed) is not { } module
            || !PathNames.IsUnder(path, module.Root) || session.HotReloading is not null)
        {
            return;
        }
        composeBuildPath = previewed;
        composeBuild.Restart();
    }

    /// <summary>Builds the module of a Kotlin file for its previews; the build's end draws them. Nothing while something
    /// else runs (a build, a program): its end draws them instead, or the next save builds.</summary>
    private void BuildComposePreviews(string? path)
    {
        if (path is null || Session is not { } session)
        {
            return;
        }
        if (!session.IsTrusted)
        {
            ComposePreviewModel.Show(ComposePreviewRestricted);
            return;
        }
        if (ModuleOf(session, path) is not { } module)
        {
            ComposePreviewModel.Show("The preview draws once the project is read");
            return;
        }
        if (session.IsRunning)
        {
            if (session.HotReloading is not null)
            {
                RedrawComposePreview();
            }
            return;
        }
        if (SaveAllModified() is { } unsaved)
        {
            ComposePreviewModel.Show(unsaved);
            return;
        }
        // The files saved just now are built here, not again after a pause.
        composeBuild.Stop();
        ComposePreviewModel.Building();
        UnawaitedWork.Observe(BuildForComposeAsync(session, module));
    }

    private static async Task BuildForComposeAsync(ProjectSession session, JvmModule module)
    {
        try
        {
            await session.BuildModuleAsync(module.Id);
        }
        catch (OperationCanceledException)
        {
            // Stopped, or replaced by another operation: its own end draws.
        }
    }

    /// <summary>The module holding a file: the deepest whose folder holds it.</summary>
    private static JvmModule? ModuleOf(ProjectSession session, string path) =>
        session.Snapshot?.Modules
            .Where(m => PathNames.IsUnder(path, m.Root))
            .OrderByDescending(m => m.Root.Length)
            .FirstOrDefault();

    /// <summary>Sends a file's previews to the previewer of its module; why not where the folder is not trusted (no
    /// previewer is started), not open, or does not hold the file.</summary>
    private string? SendComposePreviews(IReadOnlyList<ComposePreviewRequest> requests)
    {
        if (Session is not { } session)
        {
            return "Open the project's folder to preview its Compose code";
        }
        if (!session.IsTrusted)
        {
            return ComposePreviewRestricted;
        }
        if (requests.Count == 0)
        {
            return null;
        }
        string path = requests[0].Path;
        if (!PathNames.IsUnder(path, session.Root))
        {
            return $"{Path.GetFileName(path)} is outside the open folder";
        }
        PreviewTarget target = new(path, session.Root, ModuleOf(session, path));
        foreach (ComposePreviewRequest request in requests)
        {
            if (ComposePreviewer.Send(target, request) is { } whyNot)
            {
                return whyNot;
            }
        }
        return null;
    }

    /// <summary>A click on a card: the caret to its <c>@Preview</c>, the keys to the editor.</summary>
    private void GoToComposePreview(ComposePreviewCard card)
    {
        Passenger.Text.TextSnapshot text = Editor.Document.Snapshot;
        Editor.GoTo(text.GetPosition(Math.Clamp(card.Preview.Start, 0, text.Length)));
        ComposePreview.Outlined = card;
        Editor.Focus();
    }

    /// <summary>The card whose preview holds the caret is outlined.</summary>
    private void OutlineCaretPreview()
    {
        if (ComposePreview is not { IsVisible: true } || ComposePreviewModel.Path != SourcePath)
        {
            return;
        }
        ComposePreview.Outlined = ComposePreviewModel.CardHolding(Editor.Selections.Primary.Caret);
    }
}
