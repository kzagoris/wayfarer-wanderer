// From Passenger 494009d7 src/Passenger.App/MainWindow.ActiveEditor.cs and MainWindow.Settings.cs's ApplyTo, MIT
// (notices/Passenger/LICENSE): over Wayfarer's one editor, each file's soft wrap and whitespace kept with its view. Taken from
// 12fd7db14: a diff's and a merge's panes take the editor's settings (TakeLookOfCode) and Soft-Wrap turns theirs.
using Avalonia.Threading;
using Passenger.Editor;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Settings;
using WayfarerWanderer.App.Shell.Workspace;
using A = WayfarerWanderer.App.Shell.AppActions;

namespace WayfarerWanderer.App;

/// <summary>The editor as Settings' Editor page has it: its font's size and line spacing, ligatures, line numbers, rainbow
/// braces, closing tags, parameter and type name hints, wrapped fragments' indent and Ctrl+wheel zoom, followed as Settings previews or applies them. View,
/// Active Editor: Soft-Wrap (with the keys in a diff or a merge, for that view's panes) and Show Whitespaces for the file shown, and Increase, Decrease and Reset Font Size, which
/// Ctrl+wheel (Cmd+wheel on macOS) also does while Settings allows it. A file opens soft-wrapped when Settings' masks match
/// its name and with whitespace shown when Settings shows it; the font size is Settings' own, so a zoom is kept as
/// Settings keeps it.</summary>
public sealed partial class EditorWindow
{
    private const string EditorGroup = "Editor";

    /// <summary>The settings the editor's look last followed.</summary>
    private AppSettings? editorLook;

    private void AddActiveEditor()
    {
        FollowEditorLook(SettingsKept.Effective);
        SettingsKept.PreviewChanged += EditorLookChanged;
        Themes.FontsChanged += EditorLookChanged;
        Closed += (_, _) =>
        {
            SettingsKept.PreviewChanged -= EditorLookChanged;
            Themes.FontsChanged -= EditorLookChanged;
        };
        Editor.ZoomRequested += (_, points) => Zoom(SettingsKept.Value.CodeSize() + points);

        Actions.Registry.Add(new IdeAction(A.SoftWrap, "Soft-Wrap", EditorGroup, context =>
        {
            if (DiffWithKeys(context) is { } diff)
            {
                diff.SoftWrap = !diff.SoftWrap;
                return;
            }
            if (MergeWithKeys(context) is { } merge)
            {
                merge.SoftWrap = !merge.SoftWrap;
                return;
            }
            Shown view = ShownView!;
            view.SoftWrap = !view.SoftWrap;
            Editor.SoftWrap = view.SoftWrap;
            FollowViewInSplits();
        })
        {
            WhyNot = context => DiffWithKeys(context) is null && MergeWithKeys(context) is null && ShownView is null ? Refusals.NoFile : null,
            IsChecked = context => DiffWithKeys(context)?.SoftWrap ?? MergeWithKeys(context)?.SoftWrap ?? ShownView?.SoftWrap == true,
            Words = ["Wrap Lines", "Word Wrap"],
        });
        Actions.Registry.Add(new IdeAction(A.ShowWhitespaces, "Show Whitespaces", EditorGroup, _ =>
        {
            Shown view = ShownView!;
            view.ShowWhitespaces = !view.ShowWhitespaces;
            Editor.ShowWhitespaces = view.ShowWhitespaces;
            FollowViewInSplits();
        })
        {
            WhyNot = _ => ShownView is null ? Refusals.NoFile : null,
            IsChecked = _ => ShownView?.ShowWhitespaces == true,
            Words = ["Render Whitespace", "Invisible Characters"],
        });
        Actions.Registry.Add(new IdeAction(A.IncreaseFontSize, "Increase Font Size", EditorGroup, _ => Zoom(SettingsKept.Value.CodeSize() + 1))
        {
            WhyNot = _ => ShownView is null ? Refusals.NoFile
                : SettingsKept.Value.CodeSize() >= AppSettings.MaxFontSize ? "The editor's font is as large as it goes" : null,
            Words = ["Zoom In"],
        });
        Actions.Registry.Add(new IdeAction(A.DecreaseFontSize, "Decrease Font Size", EditorGroup, _ => Zoom(SettingsKept.Value.CodeSize() - 1))
        {
            WhyNot = _ => ShownView is null ? Refusals.NoFile
                : SettingsKept.Value.CodeSize() <= AppSettings.MinFontSize ? "The editor's font is as small as it goes" : null,
            Words = ["Zoom Out"],
        });
        // Back to the size the theme gives, or Wayfarer's own: set by nobody.
        Actions.Registry.Add(new IdeAction(A.ResetFontSize, "Reset Font Size", EditorGroup, _ => SettingsKept.Update(s => s with { EditorFontSize = null }))
        {
            WhyNot = _ => ShownView is null ? Refusals.NoFile : null,
            Words = ["Reset Zoom"],
        });
    }

    private void EditorLookChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(() => FollowEditorLook(SettingsKept.Effective));

    /// <summary>The editors' font at a size, within what Settings allows, kept as Settings keeps it.</summary>
    private void Zoom(double size)
    {
        double next = Math.Clamp(Math.Round(size), AppSettings.MinFontSize, AppSettings.MaxFontSize);
        if (next != SettingsKept.Value.CodeSize())
        {
            SettingsKept.Update(s => s with { EditorFontSize = next });
        }
    }

    /// <summary>The editor as the settings shown give it, and the open files' soft wrap and whitespace where those changed
    /// what Settings says of them.</summary>
    private void FollowEditorLook(AppSettings next)
    {
        AppSettings? before = editorLook;
        editorLook = next;
        bool hinted = ShowsHints;
        Look(Editor, next);
        // The other splits' editors look as the one worked in does.
        if (splits is not null)
        {
            foreach (CodeEditor resting in RestingEditors)
            {
                Look(resting, next);
            }
        }
        foreach (CodeEditor pane in diffPanes)
        {
            LookOfCode(pane, next);
        }
        FollowDiagnosticsDelay(next.DiagnosticsDelay);
        FollowEditedLineHold(next.ProblemsHeldUntil, next.EditedLineDiagnosticsDelay);
        FollowProblemHolds(next.ProblemsHeldIn, next.ProblemsHeldPart);
        if (!hinted && ShowsHints)
        {
            // Nothing was asked while neither kind showed.
            AskHintsNow();
        }
        FollowUsageCounts(next);
        FollowLightBulb(next);
        if (before is not null)
        {
            FollowViewSettings(before, next);
            FollowEditorTabs(next);
            FollowToolDock(next);
        }
        Editor.InvalidateMeasure();
        Editor.InvalidateVisual();
    }

    /// <summary>An editor's look as Settings gives it: its font, spacing, line numbers, braces, tags, hints, wheel and
    /// middle click, and the problems at a line's end.</summary>
    private static void Look(CodeEditor editor, AppSettings next)
    {
        LookOfCode(editor, next);
        editor.LineNumbers = next.ShowLineNumbers ? LineNumbering.On : LineNumbering.Off;
        editor.ClosesTags = next.CloseTags;
        editor.TabStepsOverClosers = next.TabStepsOverClosers;
        editor.ShowParameterHints = next.ParameterHints;
        editor.ShowTypeHints = next.TypeHints;
        editor.LineEndMessages = next.ProblemsAtLineEnd;
        editor.LineEndMessageOpacity = next.ProblemsAtLineEndOpacity / 100.0;
    }

    /// <summary>How an editor's code looks and is read, a diff's and a merge's panes as the editor's: its font's size and
    /// spacing, ligatures, brace colours and wrapped lines' indent, the wheel's zoom and the middle button's scroll.</summary>
    private static void LookOfCode(CodeEditor editor, AppSettings next)
    {
        editor.FontSize = next.CodeSize();
        editor.LineSpacing = next.EditorLineSpacing;
        editor.Ligatures = next.Ligatures;
        editor.RainbowBraces = next.RainbowBraces;
        editor.WrapIndent = next.SoftWrapIndent;
        editor.ZoomsWithWheel = next.WheelZoom;
        editor.MiddleClickScrolls = next.MiddleClick == MiddleClick.Autoscroll;
        editor.InvalidateVisual();
    }

    /// <summary>The panes of diffs and merges shown now, which follow the editor's settings.</summary>
    private readonly HashSet<CodeEditor> diffPanes = [];

    /// <summary>A diff's or a merge's pane takes the editor's settings for code: now, again each time it is shown, and as they
    /// change while it is; a turn of the wheel over it zooms every editor.</summary>
    private void TakeLookOfCode(CodeEditor pane)
    {
        LookOfCode(pane, SettingsKept.Effective);
        pane.AttachedToVisualTree += (_, _) =>
        {
            diffPanes.Add(pane);
            LookOfCode(pane, SettingsKept.Effective);
        };
        pane.DetachedFromVisualTree += (_, _) => diffPanes.Remove(pane);
        pane.ZoomRequested += (_, points) => Zoom(SettingsKept.Value.CodeSize() + points);
    }

    /// <summary>The open files take a change to Settings' soft wrap or whitespace where it changes what Settings says of
    /// them, so a file turned on or off from View, Active Editor stays so otherwise.</summary>
    private void FollowViewSettings(AppSettings before, AppSettings next)
    {
        foreach ((string path, OpenDocument document) in documents)
        {
            if (shown.GetValueOrDefault(document.Document) is not { } view)
            {
                continue;
            }
            bool wraps = next.WrapsFile(path);
            if (wraps != before.WrapsFile(path))
            {
                view.SoftWrap = wraps;
            }
            if (next.ShowWhitespaces != before.ShowWhitespaces)
            {
                view.ShowWhitespaces = next.ShowWhitespaces;
            }
        }
        if (ShownView is { } current)
        {
            Editor.SoftWrap = current.SoftWrap;
            Editor.ShowWhitespaces = current.ShowWhitespaces;
        }
        FollowViewInSplits();
    }

    /// <summary>The other splits' editors wrap and show whitespace as their file now does.</summary>
    private void FollowViewInSplits()
    {
        foreach (CodeEditor resting in RestingEditors)
        {
            if (shown.GetValueOrDefault(resting.Document) is { } view)
            {
                resting.SoftWrap = view.SoftWrap;
                resting.ShowWhitespaces = view.ShowWhitespaces;
            }
        }
    }
}
