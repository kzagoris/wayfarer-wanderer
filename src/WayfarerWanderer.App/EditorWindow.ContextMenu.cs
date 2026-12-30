// After Passenger 72f86ac4 MainWindow.ContextMenus.cs (MIT, notices/Passenger/LICENSE): the editor's
// right-click menu for what is under the click (the caret goes there first, unless the click is in the
// selection), built from the window's actions with the keymap's shortcuts, items that cannot run disabled;
// and Show Context Menu, opening the menu of what has the keys (MenuKeys). An editor of a split not worked in has its
// group worked in first, as a press on it does.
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
        splits.ForEachEditor(editor => editor.ContextMenuRequested += (_, at) => ShowEditorMenu(editor, at));
        Actions.Registry.Add(new IdeAction(A.ShowContextMenu, "Show Context Menu", "Editor", context =>
        {
            // With the keys nowhere, the file shown is what a menu is asked for.
            if (!MenuKeys.Open(context.Focused ?? Editor))
            {
                StatusText = MenuKeys.NoMenu;
            }
        })
        {
            WhyNot = context => context.Focused is Control and not CodeEditor
                ? MenuKeys.Offers(context.Focused) ? null : MenuKeys.NoMenu
                : Editor.IsVisible ? null : Refusals.NoFile,
            FromTerminal = true,
        });
    }

    /// <summary>The editor's menu: what can run read from where the menu opened, before it takes the keys. An
    /// editor of a split not worked in has its group worked in first, so its file is the one the items act on.</summary>
    private void ShowEditorMenu(CodeEditor editor, Point? at)
    {
        if (editor != Editor)
        {
            if (splits.Groups.FirstOrDefault(g => g.Editor == editor) is not { } group)
            {
                return;
            }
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

        Add(Item(A.QuickFix), Separator(), Clipboard(E.Cut, "Cut"), Clipboard(E.Copy, "Copy"), Clipboard(E.Paste, "Paste"), Item(A.CopyPathWithLine), Separator(),
            Item(A.FindUsages), DefinitionOf(context) is not null ? Item(A.DatabaseScriptAlter) : null,
            Sub("Go To", Item(A.GoToDeclaration), Item(A.DerivedSymbols), Item(A.GoToImplementation), Item(A.GoToTypeDeclaration), Item(A.BaseSymbols),
                Separator(), Item(A.CallHierarchy), Item(A.TypeHierarchy)),
            Sub("Refactor", Item(RenameAction), Item(A.RefactorThis), Separator(), Item(A.ChangeSignature), Item(A.Move), Item(A.SafeDelete), Separator(),
                Item(A.ExtractInterface), Item(A.PullMembersUp), Item(A.PushMembersDown), Separator(), Item(A.ExtractMethod), Item(A.IntroduceVariable), Item(A.IntroduceConstant),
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

        OpenEditorMenu(new ContextMenu { ItemsSource = items }, Editor, at);
    }

    /// <summary>A diff's side's menu, its actions on the side with the keys: Copy Path with Line, Jump to Source and Rollback
    /// Lines.</summary>
    private void ShowDiffSideMenu(CodeEditor side, Point? at)
    {
        side.Focus();
        ActionContext context = new(Editor, side);
        List<Control> items = [.. ((MenuEntry[])[new(A.CopyPathWithLine), new(null), new(A.DiffJumpToSource), new(A.RollbackLines)]).Select(entry => FlyoutEntry(entry, context))];
        OpenEditorMenu(new ContextMenu { ItemsSource = items }, side, at);
    }

    private void OpenEditorMenu(ContextMenu menu, CodeEditor editor, Point? at)
    {
        OpenContextMenu = menu;
        menu.Closed += (_, _) =>
        {
            if (OpenContextMenu == menu)
            {
                OpenContextMenu = null;
            }
        };
        menu.PlacementTarget = editor;
        if (at is { } point)
        {
            menu.Placement = PlacementMode.Pointer;
            menu.PlacementRect = new Rect(point, new Size(1, 1));
        }
        else
        {
            Point caret = editor.PointOf(editor.Selections.Primary.Caret);
            menu.Placement = PlacementMode.BottomEdgeAlignedLeft;
            menu.PlacementRect = new Rect(caret, new Size(1, editor.LineHeight));
        }
        menu.Open(editor);
    }
}
