// After Passenger 72f86ac4 MainWindow.ContextMenus.cs (MIT, notices/Passenger/LICENSE): the editor's
// right-click menu for what is under the click (the caret goes there first, unless the click is in the
// selection), built from the window's actions with the keymap's shortcuts, items that cannot run disabled;
// and the menu key (Shift+F10) opening it at the caret. A split's resting editor switches its group active
// first, as a press on it does.
using Avalonia;
using Avalonia.Controls;
using Passenger.Editor;
using WayfarerWanderer.App.Shell;
using A = WayfarerWanderer.App.Shell.AppActions;
using E = Passenger.Editor.EditorActions;

namespace WayfarerWanderer.App;

/// <summary>The editor's context menu: context actions and the clipboard, Find Usages, Go To, Refactor,
/// Generate and Folding, Reformat, Copy Reference and Surround With, breakpoints, Local History and Git,
/// as IntelliJ IDEA lists them.</summary>
public sealed partial class EditorWindow
{
    /// <summary>The context menu open now, if any.</summary>
    public ContextMenu? OpenContextMenu { get; private set; }

    private void AddContextMenus()
    {
        Editor.ContextMenuRequested += (_, at) => ShowEditorMenu(Editor, at);
        Actions.Registry.Add(new IdeAction(A.ShowContextMenu, "Show Context Menu", "Editor", context => ShowFocusedContextMenu(context))
        {
            WhyNot = _ => Editor.IsVisible ? null : Refusals.NoFile,
        });
    }

    /// <summary>The menu key (Shift+F10): the editor's menu at its caret, where the editor has the keys or
    /// shows its file.</summary>
    private void ShowFocusedContextMenu(ActionContext context)
    {
        if (context.Focused is CodeEditor editor && editor != Editor)
        {
            ShowEditorMenu(editor, null);
            return;
        }
        if (Editor.IsVisible)
        {
            ShowEditorMenu(Editor, null);
        }
    }

    /// <summary>The editor's menu: what can run read from where the menu opened, before it takes the keys. A
    /// resting split editor's group is made active first, so its file is the one the items act on.</summary>
    private void ShowEditorMenu(CodeEditor editor, Point? at)
    {
        if (editor != Editor)
        {
            Shell.Editors.EditorGroup? group = splits.Groups.FirstOrDefault(g => g.Resting == editor);
            if (group is null)
            {
                return;
            }
            // Work in its group (the editor, its bars and its file move there, at the carets the resting
            // editor was left at — the click's, where it was a click), then open the menu at the place asked,
            // in the editor now active there: the point is in the resting editor's own coordinates, which the
            // editor worked in shares (same text, scroll and gutter), so it stands at the click there too.
            WorkIn(group);
            Editor.Focus();
        }
        if (!Editor.IsVisible || SourcePath is null)
        {
            return;
        }
        ActionContext context = Actions.Registry.Context();
        List<Control> items = [];
        void Add(params Control?[] entries) => items.AddRange(entries.OfType<Control>());
        MenuItem? Item(string id)
        {
            if (Actions.Registry[id] is not { } action)
            {
                return null;
            }
            string? why = Actions.Registry.WhyNot(id, context);
            MenuItem item = new() { Header = action.TitleWhere(context), Tag = id, IsEnabled = why is null };
            Actions.Registry.ShowKeys(item, id);
            if (why is not null)
            {
                ToolTip.SetTip(item, why);
                ToolTip.SetShowOnDisabled(item, true);
            }
            item.Click += (_, _) => RunFromMenu(id, context);
            return item;
        }
        MenuItem? Clipboard(string id, string title)
        {
            bool enabled = id == E.Paste ? !Editor.IsReadOnly : Editor.Selections.Primary is { IsEmpty: false } && !Editor.IsReadOnly || id == E.Copy && Editor.Selections.Primary is { IsEmpty: false };
            MenuItem item = new() { Header = title, Tag = id, IsEnabled = enabled };
            Actions.Registry.ShowKeys(item, id);
            item.Click += (_, _) =>
            {
                Editor.Focus();
                Editor.TryExecute(id);
            };
            return item;
        }
        static MenuItem Sub(string title, params Control?[] entries)
        {
            MenuItem sub = new() { Header = title };
            foreach (Control? entry in entries.OfType<Control>())
            {
                sub.Items.Add(entry);
            }
            return sub;
        }
        Separator Separator() => new();

        Add(Item(A.QuickFix), Separator(), Clipboard(E.Cut, "Cut"), Clipboard(E.Copy, "Copy"), Clipboard(E.Paste, "Paste"), Separator(),
            Item(A.FindUsages),
            Sub("Go To", Item(A.GoToDeclaration), Item(A.DerivedSymbols), Item(A.GoToImplementation), Item(A.GoToTypeDeclaration), Item(A.BaseSymbols),
                Separator(), Item(A.CallHierarchy), Item(A.TypeHierarchy)),
            Sub("Refactor", Item(RenameAction), Item(A.RefactorThis), Separator(), Item(A.ExtractMethod), Item(A.IntroduceVariable), Item(A.IntroduceConstant),
                Item(A.IntroduceField), Item(A.IntroduceParameter), Item(A.Inline), Separator(), Item(A.Unwrap), Item(A.SurroundWith)),
            Item(A.Generate),
            Sub("Folding", Item(E.Unfold), Item(E.UnfoldAll), Separator(), Item(E.Fold), Item(E.FoldToDefinitions), Item(E.FoldAll), Separator(),
                Item(E.ToggleFold), Separator(), Item(A.CollapseBlock), Item(A.CollapseSelection)),
            Separator(),
            Item(A.Reformat), Item(A.CodeCleanup), Item(A.OptimizeUsings), Item(A.ParameterInfo), Item(A.CopyReference));
        if (Vcs.Repository is not null)
        {
            Add(Separator(),
                Sub("Git", Item(A.Annotate), Item(A.ShowDiff), Item(A.CompareWithRevision), Item(A.CompareWithBranch), Item(A.GetFromBranch), Separator(),
                    Item(A.ShowHistory), Item(A.ShowHistoryForSelection), Separator(), Item(A.NextChange), Item(A.PreviousChange), Separator(), Item(A.RollbackLines)));
        }
        Add(Separator(), Item(A.ToggleBreakpoint),
            Sub("Local History", Item(A.ShowLocalHistory), Separator(), Item(A.ShowProjectHistory), Item(A.RecentChanges), Item(A.PutLabel)));

        ContextMenu menu = new() { ItemsSource = items };
        OpenContextMenu = menu;
        menu.Closed += (_, _) =>
        {
            if (OpenContextMenu == menu)
            {
                OpenContextMenu = null;
            }
        };
        menu.PlacementTarget = Editor;
        if (at is { } point)
        {
            menu.Placement = PlacementMode.Pointer;
            menu.PlacementRect = new Rect(point, new Size(1, 1));
        }
        else
        {
            Point caret = Editor.PointOf(Editor.Selections.Primary.Caret);
            menu.Placement = PlacementMode.BottomEdgeAlignedLeft;
            menu.PlacementRect = new Rect(caret, new Size(1, Editor.LineHeight));
        }
        menu.Open(Editor);
    }
}
