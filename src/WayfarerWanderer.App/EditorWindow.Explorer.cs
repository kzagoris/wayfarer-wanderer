// The Explorer's row menu, its keys and its drags, after Passenger 494009d7 src/Passenger.App/MainWindow.ExplorerActions.cs,
// MainWindow.Files.cs and MainWindow.FileMoves.cs, MIT (notices/Passenger/LICENSE): the solution, project, NuGet, Docker,
// Aspire, Godot, nesting and Local History parts cut, Git's kept to Add to .gitignore and Go to Ignoring Line, Undo kept
// for a Delete and (from 914d39e52) an Add Existing Item (EditorWindow.ExistingItems.cs), and C#'s Class/Interface made
// Java's and Kotlin's.
// Cross-disk Trash adapted from Passenger 873631443 src/Passenger.App/MainWindow.Files.cs and
// src/Passenger.App/Editors/CommandHistory.cs, MIT (notices/Passenger/LICENSE), using the Explorer's own undo steps.
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Primitives.PopupPositioning;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using Passenger.Core;
using Passenger.Editor;
using Passenger.Text;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Docking;
using WayfarerWanderer.App.Shell.Explorer;
using WayfarerWanderer.Jvm;
using A = WayfarerWanderer.App.Shell.AppActions;
using E = Passenger.Editor.EditorActions;

namespace WayfarerWanderer.App;

public sealed partial class EditorWindow
{
    /// <summary>The group Find Action lists the Explorer's actions under.</summary>
    private const string ExplorerGroup = "Project";

    private const string SelectOpenedFileTitle = "Select Opened File";

    private const string NoRow = "Choose a file or folder in the Project tool window";

    private const string NothingHeld = "Nothing to paste: no files or folders were cut or copied";

    /// <summary>The kinds New Java/Kotlin Class makes, in the order its popup lists them.</summary>
    public static IReadOnlyList<string> TypeKinds { get; } =
        ["Java Class", "Java Interface", "Java Enum", "Java Record", "Kotlin Class", "Kotlin Interface", "Kotlin Object", "Kotlin File"];

    /// <summary>The actions a row's keys run while the Explorer has them, those the editor shares (the clipboard's, Delete)
    /// taken from it there.</summary>
    private static readonly HashSet<string> ExplorerKeys =
        [E.Cut, E.Copy, E.Paste, E.Delete, E.Backspace, E.Undo, E.Redo, A.Rename, A.CopyPath, A.RevealInFileManager, A.NewFile, A.NewFolder, A.NewType, A.OpenModuleSettings];

    /// <summary>The Explorer's steps Undo takes back, the last on top: each Delete's, which Undo brings back out of the Trash,
    /// and each Add Existing Item's, whose files Undo moves to the Trash and whose files it replaced it brings back.</summary>
    private readonly Stack<ExplorerStep> stepsDone = [];

    /// <summary>The steps Undo took back, which Redo does again; cleared by the next step.</summary>
    private readonly Stack<ExplorerStep> stepsUndone = [];

    /// <summary>One step of the Explorer's Undo, by what undoing it does: what it brings back out of the Trash and what it
    /// moves there, then (moved first, so a file put back may stand where one taken stood). Undone, its opposite is Redo's.</summary>
    private sealed record ExplorerStep(IReadOnlyList<Trashed> PutBack, IReadOnlyList<ExplorerItem> ToTrash);

    /// <summary>A file a step made or put back, by its path and what stood there then (its size, its time written, the
    /// target of a link): Undo moves to the Trash only what still is that file, never another made at its path since. A
    /// folder is known by its path alone.</summary>
    private sealed record ExplorerItem(string Path, long Length, DateTime Written, string? LinkTarget, bool Folder)
    {
        public static ExplorerItem Of(string path)
        {
            if (Directory.Exists(path) && new FileInfo(path).LinkTarget is null)
            {
                return new ExplorerItem(path, 0, default, null, Folder: true);
            }
            FileInfo file = new(path);
            return new ExplorerItem(path, file.Exists ? file.Length : -1, file.Exists ? file.LastWriteTimeUtc : default, file.LinkTarget, Folder: false);
        }

        /// <summary>Whether what stands at the path is still this item.</summary>
        public bool StillThere() => Folder ? Directory.Exists(Path) : Of(Path) == this;
    }

    /// <summary>A step done, which Undo takes back; what was undone before is no longer Redo's.</summary>
    private void Did(ExplorerStep step)
    {
        if (step.PutBack.Count > 0 || step.ToTrash.Count > 0)
        {
            stepsDone.Push(step);
            stepsUndone.Clear();
        }
    }

    /// <summary>What Cut or Copy last put on the clipboard, whose text is their paths: a Paste finds them only while the
    /// clipboard still holds that text, so text copied since is never taken for them.</summary>
    private (IReadOnlyList<string> Paths, bool Cut, string Text)? held;

    /// <summary>The popup over the window asking for a name or a yes, one at a time.</summary>
    private readonly Popup asking = new()
    {
        IsLightDismissEnabled = true,
        Placement = PlacementMode.AnchorAndGravity,
        PlacementAnchor = PopupAnchor.Top,
        PlacementGravity = PopupGravity.Bottom,
        VerticalOffset = 72,
    };

    /// <summary>The file the Project tree last followed automatically, so a row clicked there manually stays chosen until
    /// the active editor switches to another file.</summary>
    private string? followed;

    /// <summary>The Explorer's tool window, whose chosen row the actions run on.</summary>
    private ToolWindow ExplorerWindow => ToolDock[ToolWindowIds.Explorer];

    /// <summary>The popup open over the window, if any: for tests.</summary>
    public Control? Asking => asking.IsOpen ? asking.Child : null;

    /// <summary>The window holds the system's watcher's beat (<see cref="Shell.Workspace.WatchLag.Hold"/>) while it is in
    /// front, so a Mac whose watcher falls behind under a load of changes has the Explorer and watched files look for
    /// themselves; in the background the look as it comes in front finds what went unheard.</summary>
    private void HoldWatchBeat()
    {
        IDisposable? beat = null;
        // A window's coming in front the system posted before it closed may land after: it holds nothing then.
        bool closed = false;
        Activated += (_, _) => beat ??= closed ? null : Shell.Workspace.WatchLag.Hold();
        Deactivated += (_, _) =>
        {
            beat?.Dispose();
            beat = null;
        };
        Closed += (_, _) =>
        {
            closed = true;
            beat?.Dispose();
            beat = null;
        };
    }

    private void AddExplorerActions()
    {
        Explorer.MenuFor = ExplorerMenu;
        Explorer.Dropped += (_, dropped) => IdeErrors.Observe(DropAsync(dropped));
        Explorer.RowList.AddHandler(KeyDownEvent, OnExplorerKey);
        asking.PlacementTarget = ToolDock;
        asking.Closed += (_, _) => asking.Child = null;
        HoldWatchBeat();

        Row(A.NewFile, "New File…", row => AskName("New File", string.Empty, name => CreateFile(row.Into!, name, string.Empty)), Holds);
        Row(A.NewFolder, "New Folder…", row => AskName("New Folder", string.Empty, name => CreateFolder(row.Into!, name)), Holds);
        Row(A.NewType, "Java/Kotlin Class…", row => AskType(row.Into!), Holds);
        Row(A.NewFxmlView, "JavaFX View…", row => AskName("New JavaFX View", string.Empty, name => CreateFxmlView(row.Into!, name)),
            row => row.Into is null ? $"Nothing new goes in {row.Name}" : FxmlViewFolders(row.Into) is null ? $"{row.Name} is no package of main sources or resources" : null);
        Row(A.NewGuiForm, "GUI Form…", row => IdeErrors.Observe(AskGuiFormAsync(row.Into!)),
            row => row.Into is null ? $"Nothing new goes in {row.Name}" : GuiFormPackage(row.Into) is null ? $"{row.Name} is no Java source folder" : null);
        ClipboardAction(E.Cut, "Cut", row => IdeErrors.Observe(HoldAsync(row, cut: true)), Movable, box => box.Cut());
        ClipboardAction(E.Copy, "Copy", row => IdeErrors.Observe(HoldAsync(row, cut: false)), Movable, box => box.Copy());
        ClipboardAction(E.Paste, "Paste", row => IdeErrors.Observe(PasteAsync(row)),
            row => row.Into is null ? $"Nothing can be pasted into {row.Name}" : held is null ? NothingHeld : null, box => box.Paste());
        Row(E.Delete, "Delete…", row => IdeErrors.Observe(DeleteRowsAsync(row)), row => TrashBusy ?? Movable(row));
        Row(A.Rename, "Rename…", row => AskRename(row.Path!), Movable);
        Row(A.CopyPath, "Copy Path", row => IdeErrors.Observe(CopyPathAsync(row.Path!)), row => row.Path is null ? $"{row.Name} is in no folder on disk" : null);
        Row(A.RevealInFileManager, FileManager.Showing, row => FileManager.Show(this, row.Path!), row => row.Path is null ? $"{row.Name} is in no folder on disk" : null);
        Row(A.BuildSelected, "Build Module", row =>
            {
                ToolDock.ShowBehind(ToolWindowIds.Build);
                if (SaveAllModified() is { } unsaved)
                {
                    BuildTool.Reset();
                    BuildTool.AppendError(unsaved);
                    return;
                }
                IdeErrors.Observe(Session!.BuildModuleAsync(ModuleOf(row)!.Id, "classes", owner: BuildAt(row)!.Value.Of.Owner));
            },
            row => ModuleOf(row) is null ? $"{row.Name} is no module" : Session is not { IsTrusted: true } ? "The folder is not trusted"
                : Session.IsRunning ? "A build or run is under way" : null);
        Row(A.OpenModuleSettings, "Open Module Settings",
            row => UnawaitedWork.Observe(ShowProjectStructureAsync(ProjectStructureDialog.ModulesPage, ModuleOf(row)!.Id, ModuleOf(row)!.Key, BuildAt(row)!.Value.Of)),
            row => ModuleOf(row) is null ? $"{row.Name} is no module" : null);
        AddExistingItemActions();
        Actions.Registry.Add(new IdeAction(A.SelectOpenedFile, SelectOpenedFileTitle, ExplorerGroup, SelectOpenedFile)
        {
            WhyNot = _ => SourcePath is null ? Refusals.NoFile : Explorer.Tree.Root is null ? Refusals.NoFolder : null,
            Words = ["Locate in Project", "Track Current File", "Sync with Active Document", "Scroll from Source", "Autoscroll from Source"],
        });
        Actions.Registry.Add(new IdeAction(A.ExpandAll, "Expand All Nodes", "Tool Windows", c => (c.ToolWindow ?? ToolDock.Active)!.ExpandAll!())
        {
            WhyNot = c => (c.ToolWindow ?? ToolDock.Active) is not { } tool ? "No tool window has focus"
                : tool.ExpandAll is null || tool.TreeShown?.Invoke() == false ? $"{tool.Title} has no tree to open" : null,
            Words = ["Expand All", "Expand Tree"],
        });
        Actions.Registry.Add(new IdeAction(A.CollapseAll, "Collapse All Nodes", "Tool Windows", c => (c.ToolWindow ?? ToolDock.Active)!.CollapseAll!())
        {
            WhyNot = c => (c.ToolWindow ?? ToolDock.Active) is not { } tool ? "No tool window has focus"
                : tool.CollapseAll is null || tool.TreeShown?.Invoke() == false ? $"{tool.Title} has no tree to close" : null,
            Words = ["Collapse All", "Collapse Tree"],
        });

        static string? Holds(ExplorerNode row) => row.Into is null ? $"Nothing new goes in {row.Name}" : null;
        static string? Movable(ExplorerNode row) => row.IsMovable ? null : $"{row.Name} is the folder opened";
    }

    /// <summary>Chooses the active file in the Project tree as another is opened or switched to while Always Select Opened
    /// File is on; a row chosen there meanwhile stays chosen until the active file changes.</summary>
    private void FollowInExplorer(bool force = false)
    {
        string? shown = SourcePath;
        if (Explorer.Tree.Root is null)
        {
            followed = null;
            return;
        }
        if (shown is not null && (force || followed is null || !PathNames.Same(shown, followed)) && SettingsKept.Value.AlwaysSelectOpenedFile)
        {
            Explorer.Follow(shown);
        }
        followed = shown;
    }

    /// <summary>Select Opened File: shows the Project tool window with the active file selected, taking keyboard focus
    /// unless invoked from its header while focus was elsewhere.</summary>
    private void SelectOpenedFile(ActionContext context)
    {
        string path = SourcePath!;
        bool takeFocus = context.ToolWindow?.Id != ToolWindowIds.Explorer || Explorer.IsKeyboardFocusWithin;
        ToolDock.Show(ToolWindowIds.Explorer);
        // A view just shown is laid out before its row is scrolled to.
        ToolDock.UpdateLayout();
        if (!Explorer.Locate(path))
        {
            string name = Path.GetFileName(path) is { Length: > 0 } file ? file : path;
            StatusText = $"{name} is not in the opened folder";
            return;
        }
        followed = path;
        if (takeFocus)
        {
            Explorer.FocusRows();
        }
    }

    /// <summary>The Project tool window's own items atop its header's options menu.</summary>
    private IReadOnlyList<Control> ExplorerOptions() =>
        [Shell.ToolWindows.ListMenus.Toggle("Always Select Opened File", SettingsKept.Value.AlwaysSelectOpenedFile,
            on => SettingsKept.Update(s => s with { AlwaysSelectOpenedFile = on }))];

    /// <summary>One of the Explorer's own actions, on its row.</summary>
    private void Row(string id, string title, Action<ExplorerNode> run, Func<ExplorerNode, string?> whyNot) =>
        Actions.Registry.Add(new IdeAction(id, title, ExplorerGroup, c => run(RowOf(c)!))
        {
            WhyNot = c => RowOf(c) is { } row ? whyNot(row) : NoRow,
        });

    /// <summary>One of the clipboard's actions, Edit's and the Explorer's alike: on the Explorer's chosen rows while its menu
    /// asks or its rows have the keys, else on the text box with the keys or the editor shown (<see cref="EditText"/>).</summary>
    private void ClipboardAction(string id, string title, Action<ExplorerNode> run, Func<ExplorerNode, string?> whyNot, Action<TextBox> inBox) =>
        Actions.Registry.Add(new IdeAction(id, title, "Edit", c =>
        {
            if (InExplorer(c))
            {
                run(RowOf(c)!);
            }
            else
            {
                EditText(c, id, inBox);
            }
        })
        {
            WhyNot = c => InExplorer(c) ? RowOf(c) is { } row ? whyNot(row) : NoRow : WhyNotEditText(c, id),
            InEditor = true,
        });

    /// <summary>Whether an action asked for here acts on the Explorer's rows: its menu asks, or its rows had the keys as it
    /// was asked. What has them now does not count: Find Action's popup gives them to the editor before its action runs.</summary>
    private bool InExplorer(ActionContext context) =>
        context.ToolWindow?.Id == ToolWindowIds.Explorer
        || KeysAt(context) is { } keys and not TextBox && (keys == Explorer.RowList || Explorer.RowList.IsVisualAncestorOf(keys));

    /// <summary>The Explorer's row an action acts on: the one chosen while its menu asks or its rows have the keys.</summary>
    private ExplorerNode? RowOf(ActionContext context) => InExplorer(context) ? Explorer.Selected : null;

    /// <summary>Where the Explorer's actions run as its menu or its keys ask: on its chosen row.</summary>
    private ActionContext ExplorerContext() => Actions.Registry.Context().In(ExplorerWindow);

    /// <summary>The module whose folder a row is, if the import named one there.</summary>
    private JvmModule? ModuleOf(ExplorerNode row) => BuildAt(row)?.Module;

    /// <summary>The module whose folder a row is, with the build that has it: the opened folder's own or a linked one.</summary>
    private (SelectedBuild Of, JvmModule Module)? BuildAt(ExplorerNode row)
    {
        if (row is not { JvmFolder: JvmFolder.Module, Path: { } folder } || Explorer.Tree.ModuleAt(folder) is not { } key) return null;
        foreach (SelectedBuild build in Session?.Linked.Builds ?? [])
        {
            if (build.Snapshot.Module(key) is { } module) return (build, module);
        }
        return null;
    }

    /// <summary>The tree's marks made anew, of the opened folder's own build and of each one linked in it.</summary>
    private Task MarkExplorerAsync(ProjectSession session) =>
        Explorer.UpdateAsync(session.Snapshot, LinkedModels(session));

    private static IReadOnlyList<WorkspaceSnapshot> LinkedModels(ProjectSession session) => [.. session.Linked.Builds.Where(build => build.IsLink).Select(build => build.Snapshot)];

    /// <summary>The keys the Explorer's rows take while they have them, by the keymap in force: the clipboard's and Delete
    /// (Backspace too) on the chosen rows, Rename, Copy Path and New.</summary>
    private void OnExplorerKey(object? sender, KeyEventArgs e)
    {
        if (e.Handled || Explorer.Selected is null)
        {
            return;
        }
        Shortcut pressed = new(Keystroke.From(e));
        string? keyed = AppActions.Keymap().ActionFor(pressed);
        string? action = keyed is { } id && ExplorerKeys.Contains(id) ? id
            : Actions.Registry.Keymap.ActionFor(pressed) is { } own && ExplorerKeys.Contains(own) ? own
            // Compare Files takes the editor's Duplicate keys on a row (AppActions.KeysIn).
            : keyed is not null && keyed == AppActions.KeysIn(A.CompareFiles) && keyed != A.CompareFiles ? A.CompareFiles
            : null;
        if (action is null)
        {
            return;
        }
        Actions.Registry.Run(action == E.Backspace ? E.Delete : action, ExplorerContext());
        e.Handled = true;
    }

    /// <summary>A row's menu, as Passenger's Explorer makes it for a folder on disk: a module's Build, Add (with a folder's
    /// .editorconfig, .gitignore and .gitattributes), Edit (the clipboard's actions, Delete and Rename), the path, Open In,
    /// and in a repository Git's Add to .gitignore and Go to Ignoring Line.</summary>
    private IReadOnlyList<Control>? ExplorerMenu(ExplorerNode node)
    {
        ActionContext context = ExplorerContext();
        List<Control> items = [];
        if (ModuleOf(node) is not null)
        {
            items.AddRange([Item(A.BuildSelected), Item(A.OpenModuleSettings)]);
            if (BuildAt(node) is { Of.IsLink: true })
            {
                items.AddRange([Item(A.ProjectStructure), new Separator(), Item(A.ReloadLinkedBuild), Item(A.UnlinkBuild)]);
            }
            items.Add(new Separator());
        }
        if (node.Into is not null)
        {
            // A JavaFX view is offered only in a package of main sources or resources, where it can be made.
            Control[] fxml = FxmlViewFolders(node.Into) is null ? [] : [Item(A.NewFxmlView)];
            // A Swing GUI form, in a Java source folder, as IntelliJ's Swing UI Designer offers it there.
            Control[] form = GuiFormPackage(node.Into) is null ? [] : [Item(A.NewGuiForm)];
            items.AddRange([Sub("Add", [Item(A.NewFile), Item(A.NewFolder), Item(A.NewType), .. fxml, .. form, new Separator(), Item(A.AddExistingItem), new Separator(),
                Item(A.NewEditorConfig), Item(A.NewGitIgnore), Item(A.NewGitAttributes)]), new Separator()]);
        }
        List<Control> edit = [];
        if (node.IsMovable)
        {
            edit.AddRange([Item(E.Cut), Item(E.Copy)]);
        }
        edit.Add(Item(E.Paste));
        if (node.IsMovable)
        {
            edit.AddRange([new Separator(), Item(E.Delete), Item(A.Rename)]);
        }
        items.Add(Sub("Edit", [.. edit]));
        if (node.Path is { } java && (node.Kind == NodeKind.Folder || Language(java) == "java"))
        {
            items.Add(Sub("Refactor", [Item(A.Move), .. node.Kind == NodeKind.Folder ? Array.Empty<Control>() : [Item(A.SafeDelete)]]));
        }
        if (node is { Kind: NodeKind.File, Path: { } sql } && Shell.Database.SqlConsole.Speaks(Shell.Languages.Language.ForPath(sql)))
        {
            items.AddRange([Item(A.DatabaseRunFile), new Separator()]);
        }
        if (node.Kind == NodeKind.File)
        {
            items.Add(Item(A.CompareFiles));
        }
        if (node.Kind == NodeKind.Folder)
        {
            items.Add(Item(A.FindInFiles));
        }
        MenuItem openTerminal = Shell.ToolWindows.ListMenus.Item("Terminal", () =>
        {
            string? dir = node.Path is { } p ? (Directory.Exists(p) ? p : Path.GetDirectoryName(p)) : Session?.Root;
            if (dir is not null)
            {
                IdeErrors.Observe(OpenTerminalAt(dir));
            }
        });
        if (node is { Kind: NodeKind.File, Path: { } file } && Shell.Containers.ComposeFiles.IsCompose(file))
        {
            items.AddRange([Item(A.ComposeUp), Item(A.ComposeDown)]);
        }
        items.AddRange([Item(A.CopyPath), Sub("Open In", Item(A.RevealInFileManager), openTerminal)]);
        if (node.Path is not null && LocalHistory is not null)
        {
            items.AddRange([new Separator(), Sub("Local History", Item(A.ShowLocalHistory))]);
        }
        if (node.Path is { } versioned && Vcs.Repository?.IsInside(versioned) == true)
        {
            Control[] versions = node.Kind == NodeKind.File
                ? [Item(A.CompareWithRevision), Item(A.CompareWithBranch), Item(A.GetFromBranch), new Separator(), Item(A.ShowHistory), new Separator()]
                : [Item(A.ShowHistory), new Separator()];
            items.AddRange([new Separator(), Sub("Git", [.. versions, Item(A.AddToGitIgnore), Item(A.GoToIgnoringLine)])]);
        }
        return items;

        MenuItem Item(string id)
        {
            IdeAction action = Actions.Registry[id]!;
            MenuItem item = new()
            {
                Header = action.TitleWhere(context),
                Tag = id,
                IsEnabled = Actions.Registry.WhyNot(id, context) is null,
                InputGesture = Gesture(id),
            };
            // Greyed, it says why on hover, as running it would.
            ToolTip.SetTip(item, Actions.Registry.WhyNot(id, context));
            ToolTip.SetShowOnDisabled(item, true);
            item.Click += (_, _) => Actions.Registry.Run(id, context);
            return item;
        }

        static MenuItem Sub(string header, params Control[] entries) => new() { Header = header, ItemsSource = entries };
    }

    /// <summary>An action's one-keystroke shortcut in the keymap in force, else in the window's own.</summary>
    private KeyGesture? Gesture(string id)
    {
        foreach (Keymap keymap in (Keymap[])[AppActions.Keymap(), Actions.Registry.Keymap])
        {
            if (keymap.ShortcutsFor(AppActions.KeysIn(id)).FirstOrDefault(s => s.Second is null) is { } shortcut)
            {
                return new KeyGesture(shortcut.First.Key, shortcut.First.Modifiers);
            }
        }
        return null;
    }

    // Asking.

    /// <summary>Asks for a name in a popup, which stays open saying why while <paramref name="attempt"/> refuses it, the
    /// first <paramref name="selected"/> characters of the initial name selected (all of it when null).</summary>
    private NamePopup AskName(string title, string initial, Func<string, string?> attempt, int? selected = null,
        IReadOnlyList<(string Name, Control Icon)>? kinds = null)
    {
        NamePopup popup = new(title, initial, name => Task.FromResult(attempt(name)), kinds, selected: selected);
        popup.Done += (_, _) => CloseAsking();
        Ask(popup);
        return popup;
    }

    /// <summary>Asks for a name as <see cref="AskName"/> does, answering with the one taken, or null once the popup closes
    /// without one (Escape, a click outside it).</summary>
    private Task<string?> AskNameAsync(string title, string initial, Func<string, string?> refuse, int? selected = null)
    {
        TaskCompletionSource<string?> answer = new();
        string? taken = null;
        AskName(title, initial, name =>
        {
            string? why = refuse(name);
            taken = why is null ? name : null;
            return why;
        }, selected);
        asking.Closed += Closed;
        return answer.Task;

        void Closed(object? sender, EventArgs e)
        {
            asking.Closed -= Closed;
            answer.TrySetResult(taken);
        }
    }

    /// <summary>Asks a yes or no in a popup: Enter cancels a permanent replacement, but accepts an undoable delete.</summary>
    private Task<bool> ConfirmAsync(string title, string question, string verb, bool lasting = true)
    {
        TaskCompletionSource<bool> answer = new();
        Button yes = new() { Content = verb, IsDefault = !lasting };
        Button no = new() { Content = "Cancel", IsCancel = true, IsDefault = lasting };
        Button primary = lasting ? no : yes;
        primary.Classes.Add("accent");
        yes.Click += (_, _) => { answer.TrySetResult(true); CloseAsking(); };
        no.Click += (_, _) => { answer.TrySetResult(false); CloseAsking(); };
        Border frame = new()
        {
            Classes = { StyleClasses.Popup },
            Padding = new Thickness(12, 10),
            Width = 360,
            Child = new StackPanel
            {
                Spacing = 8,
                Children =
                {
                    new TextBlock { Classes = { ShellClasses.PopupTitle }, Text = title },
                    new TextBlock { Text = question, TextWrapping = TextWrapping.Wrap },
                    new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Children = { no, yes } },
                },
            },
        };
        frame.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key is Key.Enter or Key.Escape)
            {
                answer.TrySetResult(!lasting && e.Key == Key.Enter);
                CloseAsking();
                e.Handled = true;
            }
        }, RoutingStrategies.Tunnel);
        asking.Closed += Closed;
        Ask(frame);
        primary.Focus();
        return answer.Task;

        void Closed(object? sender, EventArgs e)
        {
            asking.Closed -= Closed;
            answer.TrySetResult(false);
        }
    }

    private void Ask(Control popup)
    {
        CloseAsking();
        PopupFrame.HoldKeys(popup);
        asking.Child = popup;
        asking.IsOpen = true;
    }

    private void CloseAsking()
    {
        if (asking.IsOpen)
        {
            asking.IsOpen = false;
            Explorer.FocusRows();
        }
    }

    /// <summary>New Java/Kotlin Class: a name, and the kind of type chosen under it with Up and Down.</summary>
    private void AskType(string into)
    {
        NamePopup? popup = null;
        popup = AskName("New Java/Kotlin Class", string.Empty, name => CreateType(into, name, popup?.Kind ?? TypeKinds[0]),
            kinds: [.. TypeKinds.Select(kind => (kind, TypeBadge(kind)))]);
    }

    /// <summary>A kind's icon: Java's or Kotlin's file icon.</summary>
    private static Control TypeBadge(string kind)
    {
        string file = kind.StartsWith("Java", StringComparison.Ordinal) ? "A.java" : "A.kt";
        PathIcon icon = new() { Width = 14, Height = 14, Data = FileIcons.ForFile(file) };
        icon.Bind(PathIcon.ForegroundProperty, icon.GetResourceObservable(FileIcons.TintForFile(file)));
        return icon;
    }

    // Making and renaming.

    /// <summary>Makes a file in a folder (folders in its name made too) and opens it; null when it worked, else why not.</summary>
    public string? CreateFile(string into, string name, string text)
    {
        if (Invalid(name) is { } problem)
        {
            return problem;
        }
        string path = Path.GetFullPath(Path.Combine(into, name));
        if (Stands(path))
        {
            return $"{name} is already there";
        }
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            FileText.SaveNew(path, text);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return NotMade(name, error);
        }
        CameOrWent([path]);
        OpenFromExplorer(path);
        Explorer.Reveal(path);
        return null;
    }

    public string? CreateFolder(string into, string name)
    {
        if (Invalid(name) is { } problem)
        {
            return problem;
        }
        string path = Path.GetFullPath(Path.Combine(into, name));
        if (Stands(path))
        {
            return $"{name} is already there";
        }
        try
        {
            Directory.CreateDirectory(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return NotMade(name, error);
        }
        CameOrWent([path]);
        Explorer.Reveal(path);
        return null;
    }

    /// <summary>New Java/Kotlin Class: a file of its name holding a type of the kind chosen (<see cref="TypeKinds"/>), in
    /// the package its folder gives under its source root. Folders before the name ("shapes/Circle") are made and the type
    /// goes in their package.</summary>
    public string? CreateType(string into, string name, string kind)
    {
        string typed = name.Trim().Replace('\\', '/');
        string type = Path.GetFileName(typed);
        string folders = Path.GetDirectoryName(typed) ?? string.Empty;
        if (!IsIdentifier(type))
        {
            return $"{type} is not a type name";
        }
        bool kotlin = kind.StartsWith("Kotlin", StringComparison.Ordinal);
        string folder = Path.GetFullPath(Path.Combine(into, folders));
        string package = PackageOf(folder);
        string declared = kind switch
        {
            "Java Class" => $"public class {type} {{\n}}\n",
            "Java Interface" => $"public interface {type} {{\n}}\n",
            "Java Enum" => $"public enum {type} {{\n}}\n",
            "Java Record" => $"public record {type}() {{\n}}\n",
            "Kotlin Class" => $"class {type} {{\n}}\n",
            "Kotlin Interface" => $"interface {type} {{\n}}\n",
            "Kotlin Object" => $"object {type} {{\n}}\n",
            _ => string.Empty,
        };
        string head = package.Length == 0 ? string.Empty : kotlin ? $"package {package}\n\n" : $"package {package};\n\n";
        return CreateFile(into, Path.Combine(folders, type + (kotlin ? ".kt" : ".java")), head + declared);
    }

    /// <summary>The package a folder's types are in: its path under the source root that holds it, dotted; none outside one.
    /// Before the import has named the source roots (a folder not yet trusted), Maven's and Gradle's own are taken.</summary>
    private string PackageOf(string folder)
    {
        string canonical = Path.TrimEndingDirectorySeparator(folder);
        if (OwnersOf(canonical)?.RootOf((_, _) => true) is { } held)
        {
            return held.Package;
        }
        string? root = ConventionalRoot(canonical);
        if (root is null)
        {
            return string.Empty;
        }
        string below = Path.GetRelativePath(root, canonical);
        return below == "." ? string.Empty : string.Join('.', below.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
    }

    /// <summary>The nearest folder above (or at) one that is a conventional source root: src/main/java, src/test/kotlin
    /// and the like.</summary>
    private static string? ConventionalRoot(string folder)
    {
        for (string? at = folder; at is not null; at = Path.GetDirectoryName(at))
        {
            if (Path.GetFileName(at) is "java" or "kotlin"
                && Path.GetFileName(Path.GetDirectoryName(at)) is "main" or "test"
                && Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(at))) == "src")
            {
                return at;
            }
        }
        return null;
    }

    /// <summary>New JavaFX View: <c>NameController.java</c> in the folder's package under the module's main Java root,
    /// and <c>name.fxml</c> naming it as its <c>fx:controller</c> in the same package under the resources root, the view
    /// opened. A name typed with "Controller" at its end is taken without it. Null when made, else why not.</summary>
    public string? CreateFxmlView(string into, string name)
    {
        const string Suffix = "Controller";
        string typed = name.Trim();
        string view = typed.Length > Suffix.Length && typed.EndsWith(Suffix, StringComparison.Ordinal) ? typed[..^Suffix.Length] : typed;
        // A name of '_' and '$' alone would leave the view's file nothing but its extension.
        if (!IsIdentifier(view) || KebabCase(view).Length == 0)
        {
            return $"{typed} is not a view name";
        }
        if (FxmlViewFolders(into) is not { } folders)
        {
            return $"{Path.GetFileName(Path.TrimEndingDirectorySeparator(into))} is no package of main sources or resources";
        }
        string controller = view + Suffix;
        string below = folders.Package.Replace('.', Path.DirectorySeparatorChar);
        string javaFolder = Path.Combine(folders.Java, below);
        string viewFolder = Path.Combine(folders.Resources, below);
        string fxml = KebabCase(view) + ".fxml";
        string controllerPath = Path.GetFullPath(Path.Combine(javaFolder, controller + ".java"));
        if (Stands(controllerPath))
        {
            return $"{controller}.java is already there";
        }
        if (Stands(Path.Combine(viewFolder, fxml)))
        {
            return $"{fxml} is already there";
        }
        string qualified = folders.Package.Length == 0 ? controller : $"{folders.Package}.{controller}";
        string head = folders.Package.Length == 0 ? string.Empty : $"package {folders.Package};\n\n";
        string controllerText = $"{head}import javafx.fxml.FXML;\n\npublic class {controller} {{\n\n    @FXML\n    private void initialize() {{\n    }}\n}}\n";
        try
        {
            Directory.CreateDirectory(javaFolder);
            // Only where no file is there yet: one another program made since the check above is left as it is.
            if (FileText.SaveNewOnly(controllerPath, controllerText) is null)
            {
                return $"{controller}.java is already there";
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return NotMade(controller + ".java", error);
        }
        CameOrWent([controllerPath]);
        string? problem = CreateFile(viewFolder, fxml,
            "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n\n" +
            "<?import javafx.geometry.Insets?>\n" +
            "<?import javafx.scene.layout.VBox?>\n\n" +
            "<VBox xmlns=\"http://javafx.com/javafx\" xmlns:fx=\"http://javafx.com/fxml\"\n" +
            $"      fx:controller=\"{qualified}\" spacing=\"12\">\n" +
            "    <padding>\n" +
            "        <Insets top=\"16\" right=\"16\" bottom=\"16\" left=\"16\"/>\n" +
            "    </padding>\n" +
            "</VBox>\n");
        if (problem is not null)
        {
            // The pair is made whole or not at all: the controller made for a view that could not be is taken back, while
            // it is still the file written here.
            try
            {
                if (FileText.Load(controllerPath)?.Text.ReplaceLineEndings("\n") == controllerText)
                {
                    File.Delete(controllerPath);
                    CameOrWent([controllerPath]);
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
            }
        }
        return problem;
    }

    /// <summary>Where a JavaFX view made in a folder goes: the main source or resources root of the module's main source
    /// set that holds the folder, with the first root of the other kind in that set (Maven's and Gradle's own where it has
    /// none), and the package the folder is under it; null outside one, or for a folder whose path is no package. Before
    /// the import has named the roots, Maven's and Gradle's own are taken.</summary>
    internal (string Java, string Resources, string Package)? FxmlViewFolders(string folder)
    {
        string canonical = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        string? root = null;
        string? java = null;
        string? resources = null;
        string? package = null;
        if (OwnersOf(canonical)?.RootOf((owner, kind) => owner.Set.Key.Name == "main" && kind is JvmSourceKind.MainJava or JvmSourceKind.MainResources) is { } held)
        {
            IReadOnlyList<JvmSourceRoot> roots = held.Set.Roots;
            string main = Path.Combine(held.Module.Root, "src", "main");
            root = held.Folder;
            package = held.Package;
            java = held.Kind == JvmSourceKind.MainJava ? root : roots.FirstOrDefault(r => r.Kind == JvmSourceKind.MainJava)?.Path ?? Path.Combine(main, "java");
            resources = held.Kind == JvmSourceKind.MainResources ? root : roots.FirstOrDefault(r => r.Kind == JvmSourceKind.MainResources)?.Path ?? Path.Combine(main, "resources");
        }
        // The convention stands in only until the import names the roots: a folder the build leaves out takes no view.
        if (root is null && ModelAt(canonical) is null)
        {
            for (string? at = canonical; at is not null; at = Path.GetDirectoryName(at))
            {
                if (Path.GetFileName(at) is "java" or "resources" && Path.GetDirectoryName(at) is { } main
                    && Path.GetFileName(main) == "main" && Path.GetFileName(Path.GetDirectoryName(main)) == "src")
                {
                    (root, java, resources) = (at, Path.Combine(main, "java"), Path.Combine(main, "resources"));
                    break;
                }
            }
        }
        if (root is null)
        {
            return null;
        }
        package ??= Path.GetRelativePath(root, canonical) is var below && below == "." ? string.Empty : below.Replace(Path.DirectorySeparatorChar, '.').Replace(Path.AltDirectorySeparatorChar, '.');
        return package.Length == 0 || package.Split('.').All(IsIdentifier) ? (java!, resources!, package) : null;
    }

    /// <summary>A type's name as an FXML file's: its words in lower case joined by '-' (TempConverter, temp-converter;
    /// HTTPStatus, http-status).</summary>
    public static string KebabCase(string name)
    {
        System.Text.StringBuilder made = new(name.Length + 4);
        for (int i = 0; i < name.Length; i++)
        {
            char c = name[i];
            if (c is '_' or '$')
            {
                if (made.Length > 0 && made[^1] != '-')
                {
                    made.Append('-');
                }
                continue;
            }
            bool wordStarts = char.IsUpper(c) && i > 0 && made.Length > 0 && made[^1] != '-' &&
                (!char.IsUpper(name[i - 1]) || (i + 1 < name.Length && char.IsLower(name[i + 1])));
            if (wordStarts)
            {
                made.Append('-');
            }
            made.Append(char.ToLowerInvariant(c));
        }
        return made.ToString().Trim('-');
    }

    private static bool IsIdentifier(string name) =>
        name.Length > 0 && (char.IsLetter(name[0]) || name[0] is '_' or '$') && name.All(c => char.IsLetterOrDigit(c) || c is '_' or '$');

    /// <summary>Rename on a row: the name chosen up to its extension, the file or folder renamed on disk, its open files
    /// following it.</summary>
    private void AskRename(string path)
    {
        string name = Path.GetFileName(path);
        bool file = File.Exists(path);
        int? before = file && Path.GetFileNameWithoutExtension(name) is { Length: > 0 } stem && stem.Length < name.Length ? stem.Length : null;
        AskName(file ? "Rename File" : "Rename Folder", name, typed => Rename(path, typed), before);
    }

    /// <summary>Renames a file or folder in its folder; null when it worked (or the name is the same), else why not.</summary>
    public string? Rename(string path, string name)
    {
        if (Invalid(name) is { } problem)
        {
            return problem;
        }
        if (name.Contains('/') || name.Contains('\\'))
        {
            return $"{name} is not a file name";
        }
        string folder = Path.GetDirectoryName(path)!;
        string target = Path.Combine(folder, name);
        if (string.Equals(Path.GetFileName(path), name, StringComparison.Ordinal))
        {
            return null;
        }
        // A change of case alone is the same file where the folder ignores case.
        if (Stands(target) && !PathNames.Same(PathNames.Canonical(target), PathNames.Canonical(path)))
        {
            return $"{name} is already there";
        }
        using Shell.Editors.CommandHistory.Recording recording = Commands.Record($"Rename {Path.GetFileName(path)} to {name}");
        if (MoveOnDisk(path, target) is { } unmoved)
        {
            return $"{Path.GetFileName(path)} could not be renamed: {unmoved}";
        }
        CameOrWent([path, target]);
        Explorer.Reveal(target);
        Explorer.Say($"Renamed {Path.GetFileName(path)} to {name}");
        return null;
    }

    private static string NotMade(string name, Exception error) =>
        $"{name} could not be made: {(error is UnauthorizedAccessException ? "access denied" : error.Message)}";

    /// <summary>Why a name given a new or renamed file or folder is none: empty, holding a character no name may, or with a
    /// part that climbs out of its folder (".."), where two dots inside a name (release..notes.txt) are its own.</summary>
    private static string? Invalid(string name) =>
        name.Trim().Length == 0 ? "A name is needed"
        : name.IndexOfAny(Path.GetInvalidFileNameChars().Where(c => c is not '/' and not '\\').ToArray()) >= 0 || name.Split(['/', '\\']).Contains("..") ? $"{name} is not a file name"
        : null;

    private static bool Stands(string path) => File.Exists(path) || Directory.Exists(path);

    // Deleting.

    private Working? TrashWork => Actions.Registry.Work.Of(Shell.Editors.MadeFolders.Carrying);

    private string? TrashBusy => TrashWork is { } work ? ActionWork.Busy(work) : null;

    private Working CarryFolder(string stage) =>
        Actions.Registry.Work.Begin(Shell.Editors.MadeFolders.Carrying, stage)
        ?? throw new IOException(TrashBusy);

    private bool LeftExplorer(long generation) => closing || closed || generation != WorkspaceGeneration;

    private bool UnsavedUnder(string path) =>
        documents.Values.Any(open => PathNames.Within(open.Path, path) && (open.IsModified || !open.Landing.IsCompleted));

    private sealed record ClosedCarryTab(string Path, WeakReference<Shell.Editors.EditorGroup> Group, int Index,
        SelectionSet Selections, Vector Scroll, bool Pinned, bool WasGroupActive, bool WasWindowActive);

    private sealed record CarryTabState(IReadOnlyList<ClosedCarryTab> Tabs,
        WeakReference<Shell.Editors.EditorGroup> PostForgetGroup,
        string? PostForgetSourcePath,
        int? PostForgetSourceVersion,
        IReadOnlyList<string> PostForgetActiveGroupTabs,
        IReadOnlyList<(WeakReference<Shell.Editors.EditorGroup> Group, string? ActivePath)> PostForgetOtherActives);

    private IReadOnlyList<ClosedCarryTab> SnapshotCarryTabs(string path)
    {
        foreach (Shell.Editors.EditorGroup group in splits.Groups)
        {
            group.Tabs.Keep(group.Editor);
        }
        string full = Path.GetFullPath(path);
        List<ClosedCarryTab> snapshot = [];
        foreach (Shell.Editors.EditorGroup group in splits.Groups)
        {
            IReadOnlyList<Shell.Editors.EditorTab> tabs = group.Tabs.Tabs;
            for (int i = 0; i < tabs.Count; i++)
            {
                Shell.Editors.EditorTab tab = tabs[i];
                if (!tab.Document.HoldsText || !PathNames.Within(tab.Document.Path, full))
                {
                    continue;
                }
                (SelectionSet selections, Vector scroll) = group.Tabs.ViewOf(tab.Document);
                bool wasGroupActive = group.Tabs.Active == tab.Document;
                bool wasWindowActive = group == splits.Active && SourcePath is not null && PathNames.Same(SourcePath, tab.Document.Path);
                snapshot.Add(new ClosedCarryTab(tab.Document.Path, new WeakReference<Shell.Editors.EditorGroup>(group),
                    i, selections, scroll, tab.IsPinned, wasGroupActive, wasWindowActive));
            }
        }
        return snapshot;
    }

    private CarryTabState CapturePostForgetState(IReadOnlyList<ClosedCarryTab> closed)
    {
        int? sourceVersion = SourcePath is { } p && documents.TryGetValue(p, out Shell.Workspace.OpenDocument? activeDoc)
            ? activeDoc.Document.Version
            : null;
        List<string> activeGroupTabs = [.. splits.Active.Tabs.Tabs.Select(t => t.Document.Path)];
        List<(WeakReference<Shell.Editors.EditorGroup> Group, string? ActivePath)> otherActives = [];
        foreach (Shell.Editors.EditorGroup group in splits.Groups)
        {
            if (group != splits.Active)
            {
                otherActives.Add((new WeakReference<Shell.Editors.EditorGroup>(group), group.Tabs.Active?.Path));
            }
        }
        return new CarryTabState(closed, new WeakReference<Shell.Editors.EditorGroup>(splits.Active),
            SourcePath, sourceVersion, activeGroupTabs, otherActives);
    }

    private void RestoreCarryTabs(CarryTabState state)
    {
        UiThread.Check();
        bool groupChanged = !state.PostForgetGroup.TryGetTarget(out Shell.Editors.EditorGroup? postGroup)
            || !splits.Groups.Contains(postGroup) || splits.Active != postGroup;
        bool sourceChanged = !SamePathOrBothNull(SourcePath, state.PostForgetSourcePath);
        bool fallbackEdited = state.PostForgetSourcePath is { } p && state.PostForgetSourceVersion is { } v
            && documents.TryGetValue(p, out Shell.Workspace.OpenDocument? fallbackDoc) && fallbackDoc.Document.Version != v;
        bool tabStripChanged = !ActiveGroupTabsMatch(state.PostForgetActiveGroupTabs);
        bool userIntervened = groupChanged || sourceChanged || fallbackEdited || tabStripChanged;

        HashSet<string> openedDuringCarry = new(documents.Keys.Where(path => HasTab(documents[path])), PathNames.Comparer);
        ClosedCarryTab? toActivate = null;
        ClosedCarryTab? firstRestoredInActive = null;
        List<(Shell.Editors.EditorGroup Group, Shell.Workspace.OpenDocument Document)> othersToShow = [];

        foreach (ClosedCarryTab tab in state.Tabs)
        {
            if (openedDuringCarry.Contains(tab.Path) || !File.Exists(tab.Path))
            {
                continue;
            }
            Shell.Editors.EditorGroup targetGroup = tab.Group.TryGetTarget(out Shell.Editors.EditorGroup? orig) && splits.Groups.Contains(orig)
                ? orig
                : splits.Active;
            if (!documents.TryGetValue(tab.Path, out Shell.Workspace.OpenDocument? doc))
            {
                FileText? file;
                try
                {
                    file = FileText.Load(tab.Path);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
                {
                    continue;
                }
                if (file is null)
                {
                    continue;
                }
                doc = new Shell.Workspace.OpenDocument(tab.Path, new TextDocument(file.Text), file);
                documents[tab.Path] = doc;
                FileOpened(doc);
                doc.Decorations = Decorated(doc.Document);
                ApplyKnownDiagnostics(doc);
                DocumentOpened(doc);
                EnsureLanguageServerStarted(tab.Path);
            }
            if (!targetGroup.Tabs.Has(doc))
            {
                targetGroup.Tabs.Add(doc, tab.Index, tab.Pinned);
                targetGroup.Tabs.Remember(doc, tab.Selections.Clamp(doc.Text.Snapshot.Length), tab.Scroll);
                targetGroup.Tabs.TabStrip.IsVisible = true;
            }
            if (targetGroup == splits.Active && firstRestoredInActive is null)
            {
                firstRestoredInActive = tab;
            }
            if (tab.WasWindowActive)
            {
                toActivate = tab;
            }
            if (targetGroup != splits.Active && tab.WasGroupActive && OtherActiveUnchanged(state.PostForgetOtherActives, targetGroup))
            {
                othersToShow.Add((targetGroup, doc));
            }
        }

        foreach ((Shell.Editors.EditorGroup group, Shell.Workspace.OpenDocument doc) in othersToShow)
        {
            if (splits.Groups.Contains(group) && group != splits.Active && group.Tabs.Has(doc))
            {
                ShowIn(group, doc);
            }
        }
        if (!userIntervened && toActivate is not null)
        {
            Shell.Editors.EditorGroup target = toActivate.Group.TryGetTarget(out Shell.Editors.EditorGroup? orig) && splits.Groups.Contains(orig)
                ? orig
                : splits.Active;
            if (target != splits.Active)
            {
                WorkIn(target);
            }
            if (documents.TryGetValue(toActivate.Path, out Shell.Workspace.OpenDocument? doc) && target.Tabs.Has(doc))
            {
                OpenSource(toActivate.Path);
            }
        }
        else if (SourcePath is null && splits.Active.Tabs.Tabs.Count > 0)
        {
            ClosedCarryTab? fallback = toActivate ?? firstRestoredInActive;
            string path = fallback is not null && documents.TryGetValue(fallback.Path, out Shell.Workspace.OpenDocument? doc) && splits.Active.Tabs.Has(doc)
                ? fallback.Path
                : splits.Active.Tabs.Tabs[0].Document.Path;
            OpenSource(path);
        }

        static bool SamePathOrBothNull(string? a, string? b) =>
            a is null ? b is null : b is not null && PathNames.Same(a, b);

        bool ActiveGroupTabsMatch(IReadOnlyList<string> expected)
        {
            IReadOnlyList<Shell.Editors.EditorTab> current = splits.Active.Tabs.Tabs;
            if (current.Count != expected.Count)
            {
                return false;
            }
            for (int i = 0; i < current.Count; i++)
            {
                if (!PathNames.Same(current[i].Document.Path, expected[i]))
                {
                    return false;
                }
            }
            return true;
        }

        static bool OtherActiveUnchanged(IReadOnlyList<(WeakReference<Shell.Editors.EditorGroup> Group, string? ActivePath)> actives,
            Shell.Editors.EditorGroup group)
        {
            foreach ((WeakReference<Shell.Editors.EditorGroup> weak, string? expected) in actives)
            {
                if (weak.TryGetTarget(out Shell.Editors.EditorGroup? candidate) && ReferenceEquals(candidate, group))
                {
                    return SamePathOrBothNull(group.Tabs.Active?.Path, expected);
                }
            }
            return false;
        }
    }

    private async Task<Trashed?> ToTrashAsync(string path, long generation)
    {
        CaptureForHistory(path);
        bool carrying = false;
        CarryTabState? closedTabs = null;
        Trashed? went;
        try
        {
            went = await Trash.MoveAsync(path, () =>
            {
                // A save must not recreate the source folder while its contents are on their way.
                if (UnsavedUnder(path))
                {
                    throw new IOException("Save or close the files with unsaved changes first");
                }
                if (TrashBusy is { } busy)
                {
                    throw new IOException(busy);
                }
                IReadOnlyList<ClosedCarryTab> beforeForget = SnapshotCarryTabs(path);
                carrying = true;
                Forget(path);
                closedTabs = CapturePostForgetState(beforeForget);
                return CarryFolder($"Moving {Path.GetFileName(path)} to the Trash: copying it to another disk…");
            });
        }
        catch (Exception error) when (error is OperationCanceledException or IOException or UnauthorizedAccessException)
        {
            if (carrying && closedTabs is { Tabs.Count: > 0 } && error is not FolderNotCarriedException && !LeftExplorer(generation))
            {
                RestoreCarryTabs(closedTabs);
            }
            throw;
        }
        if (!carrying)
        {
            Forget(path);
        }
        return went;
    }

    private static string StoppedToTrash(string path) => $"Stopped moving {Path.GetFileName(path)} to the Trash: it stays where it was";

    /// <summary>The rows an action on a row takes: it, or every row chosen with it, but the folder opened.</summary>
    private IReadOnlyList<ExplorerNode> RowsWith(ExplorerNode row)
    {
        IReadOnlyList<ExplorerNode> chosen = Explorer.SelectedNodes;
        return [.. (chosen.Contains(row) ? chosen : [row]).Where(n => n.IsMovable)];
    }

    /// <summary>Delete on a row: it, or every row chosen with it, to the Trash once asked, those inside another taken with it.</summary>
    private async Task DeleteRowsAsync(ExplorerNode row)
    {
        long generation = WorkspaceGeneration;
        IReadOnlyList<string> paths = Outermost([.. RowsWith(row).Select(n => n.Path!)]);
        if (paths.Count == 0 || !await ConfirmAsync("Delete", DeleteQuestion(paths), "Delete", lasting: false) || LeftExplorer(generation))
        {
            return;
        }
        await DeleteAsync(paths);
    }

    /// <summary>Moves files and folders to the Trash, closing what of them is open; true once all are gone. Where it is
    /// <paramref name="undoable"/> (a Delete of its own, not a paste's replacing), it is one step of Undo, which brings back
    /// out of the Trash what it moved there, and Redo moves it there again.</summary>
    public async Task<bool> DeleteAsync(IReadOnlyList<string> paths, bool undoable = true)
    {
        long generation = WorkspaceGeneration;
        if (TrashWork is not null || LeftExplorer(generation))
        {
            return false;
        }
        if (await TransactionsEndedAsync(paths) is { } open)
        {
            Explorer.Say($"Not deleted: {open}");
            return false;
        }
        List<string> gone = [];
        List<string> refused = [];
        List<Trashed> trashed = [];
        foreach (string path in paths)
        {
            try
            {
                if (await ToTrashAsync(path, generation) is { } went)
                {
                    trashed.Add(went);
                }
                if (LeftExplorer(generation)) return false;
                gone.Add(path);
            }
            catch (OperationCanceledException)
            {
                refused.Add(StoppedToTrash(path));
                break;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
            {
                if (LeftExplorer(generation)) return false;
                refused.Add($"{Path.GetFileName(path)} could not be deleted: {error.Message}");
            }
        }
        if (LeftExplorer(generation)) return false;
        if (gone.Count > 0)
        {
            CameOrWent(gone);
        }
        if (undoable && trashed.Count > 0)
        {
            Did(new ExplorerStep(trashed, []));
        }
        Explorer.Say(string.Join("; ", [.. gone.Count > 0 ? [$"Deleted {Plural.Listed([.. gone.Select(Path.GetFileName).OfType<string>()])}"] : Array.Empty<string>(), .. refused]));
        StatusText = Explorer.Said;
        return refused.Count == 0;
    }

    /// <summary>Undo or Redo where the Explorer's rows have the keys or its menu asks: its last step taken back (a Delete's
    /// files brought back out of the Trash, an Add Existing Item's moved there), or the last one undone done again; false
    /// where it is not the Explorer's to do, the editor's or a text box's then.</summary>
    private bool UndoInExplorer(ActionContext context, bool redo)
    {
        if (!InExplorer(context) || (redo ? stepsUndone : stepsDone).Count == 0)
        {
            return false;
        }
        IdeErrors.Observe(UndoInExplorerAsync(redo));
        return true;
    }

    private async Task UndoInExplorerAsync(bool redo)
    {
        long generation = WorkspaceGeneration;
        Stack<ExplorerStep> source = redo ? stepsUndone : stepsDone;
        ExplorerStep step = source.Pop();
        List<string> trashedNow = [];
        List<string> putBack = [];
        List<string> refused = [];
        List<Trashed> again = [];
        // On Stop the unfinished part stays on this stack for a retry. Only completed moves change sides.
        int remaining = step.PutBack.Count;
        for (int i = step.ToTrash.Count - 1; i >= 0; i--)
        {
            ExplorerItem item = step.ToTrash[i];
            string path = item.Path;
            if (!item.StillThere())
            {
                refused.Add($"{Path.GetFileName(path)} has changed or gone since, so it was left as it is");
                continue;
            }
            if (UnsavedUnder(path))
            {
                refused.Add($"{Path.GetFileName(path)} has unsaved changes, so it was left as it is");
                continue;
            }
            try
            {
                if (await ToTrashAsync(path, generation) is { } went)
                {
                    again.Add(went);
                }
                if (LeftExplorer(generation)) return;
                trashedNow.Add(path);
            }
            catch (OperationCanceledException)
            {
                if (LeftExplorer(generation)) return;
                source.Push(new ExplorerStep(step.PutBack, [.. step.ToTrash.Take(i + 1)]));
                refused.Add(StoppedToTrash(path));
                remaining = 0;
                break;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
            {
                if (LeftExplorer(generation)) return;
                refused.Add($"{Path.GetFileName(path)} could not be deleted: {error.Message}");
            }
        }
        for (int i = remaining - 1; i >= 0; i--)
        {
            Trashed item = step.PutBack[i];
            string name = Path.GetFileName(item.From);
            try
            {
                await Trash.PutBackAsync(item, () => CarryFolder($"Putting {name} back from the Trash: copying it from another disk…"));
                if (LeftExplorer(generation)) return;
                putBack.Add(item.From);
            }
            catch (OperationCanceledException)
            {
                if (LeftExplorer(generation)) return;
                source.Push(new ExplorerStep([.. step.PutBack.Take(i + 1)], []));
                refused.Add($"Stopped putting {name} back: it stays in the Trash");
                break;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
            {
                if (LeftExplorer(generation)) return;
                refused.Add($"{name} could not be brought back: {error.Message}");
            }
        }
        if (again.Count > 0 || putBack.Count > 0)
        {
            (redo ? stepsDone : stepsUndone).Push(new ExplorerStep(again, [.. putBack.Select(ExplorerItem.Of)]));
        }
        if (trashedNow.Count > 0 || putBack.Count > 0)
        {
            CameOrWent([.. trashedNow, .. putBack]);
            if (putBack.Count > 0)
            {
                Explorer.Reveal(putBack[^1]);
            }
        }
        static string Names(IEnumerable<string> paths) => Plural.Listed([.. paths.Select(Path.GetFileName).OfType<string>()]);
        Explorer.Say(string.Join("; ", [.. trashedNow.Count > 0 ? [$"Deleted {Names(trashedNow)}"] : Array.Empty<string>(),
            .. putBack.Count > 0 ? [$"Brought {Names(putBack)} back from the {TrashName}"] : Array.Empty<string>(), .. refused]));
        StatusText = Explorer.Said;
    }

    /// <summary>Why Undo or Redo does nothing in the Explorer, or null where it has a step to take back or do again; null
    /// too where it is not the Explorer's, for the editor or text box to say.</summary>
    private string? WhyNotUndoInExplorer(ActionContext context, bool redo) =>
        !InExplorer(context) ? null : TrashBusy ?? ((redo ? stepsUndone : stepsDone).Count == 0 ? $"Nothing to {(redo ? "redo" : "undo")} in the Explorer" : null);

    private static string DeleteQuestion(IReadOnlyList<string> paths) => paths.Count == 1
        ? $"Delete {(Directory.Exists(paths[0]) ? "the folder " : string.Empty)}{Path.GetFileName(paths[0])}{(Directory.Exists(paths[0]) ? " with all it holds" : string.Empty)}? It goes to the {TrashName}."
        : $"Delete these {paths.Count} files and folders? They go to the {TrashName}.";

    private static string TrashName => OperatingSystem.IsWindows() ? "Recycle Bin" : "Trash";

    // Cut, Copy, Paste and drops.

    /// <summary>Cut or Copy on a row: it, or every file and folder chosen with it, but those inside another of them.</summary>
    private async Task HoldAsync(ExplorerNode node, bool cut)
    {
        IReadOnlyList<string> paths = Outermost([.. RowsWith(node).Select(n => n.Path!)]);
        if (paths.Count == 0)
        {
            return;
        }
        string text = string.Join(Environment.NewLine, paths);
        held = (paths, cut, text);
        Explorer.Tree.SetCut(cut ? paths : []);
        if (Clipboard is { } clipboard)
        {
            await clipboard.SetTextAsync(text);
        }
        Explorer.Say($"{(cut ? "Cut" : "Copied")} {Plural.Listed([.. paths.Select(Path.GetFileName).OfType<string>()])}");
    }

    /// <summary>Paste on a row: what was cut or copied goes into the folder the row stands for (<see cref="ExplorerNode.Into"/>).</summary>
    private async Task PasteAsync(ExplorerNode node)
    {
        if (node.Into is not { } into)
        {
            return;
        }
        string? text = Clipboard is { } clipboard ? await clipboard.TryGetTextAsync() : null;
        if (held is not { } what || text != what.Text)
        {
            ForgetHeld();
            Explorer.Say(NothingHeld);
            return;
        }
        if (what.Cut)
        {
            // A cut is pasted once.
            ForgetHeld();
        }
        await PutAsync(what.Paths, into, copy: !what.Cut);
    }

    private void ForgetHeld()
    {
        held = null;
        Explorer.Tree.SetCut([]);
    }

    private async Task DropAsync(ExplorerDrop drop)
    {
        if (drop.Target.Into is { } into)
        {
            await PutAsync(Outermost([.. drop.Items.Select(i => i.Path!)]), into, drop.Copy);
        }
    }

    /// <summary>The paths, each once, but those inside a folder among them.</summary>
    private static IReadOnlyList<string> Outermost(IReadOnlyList<string> paths)
    {
        HashSet<string> chosen = new(paths, PathNames.Comparer);
        return [.. paths.Where(path => !Above(path).Any(chosen.Contains)).Distinct(PathNames.Comparer)];

        static IEnumerable<string> Above(string path)
        {
            for (string? folder = Path.GetDirectoryName(path); folder is not null; folder = Path.GetDirectoryName(folder))
            {
                yield return folder;
            }
        }
    }

    /// <summary>Moves or copies files and folders into a folder: what is there already stays put, a folder never goes
    /// inside itself nor replaces one holding it, two of one name never go at all, a copy into its own folder is named by the person, and a name taken
    /// there is replaced (to the Trash) only once they agree. The line under the Explorer's rows says what went where and
    /// what could not; the last one put is chosen. Answers with where each went.</summary>
    public async Task<IReadOnlyList<string>> PutAsync(IReadOnlyList<string> paths, string into, bool copy)
    {
        long generation = WorkspaceGeneration;
        into = PathNames.Canonical(into);
        StringComparer names = PathNames.NamesIn(into);
        if (paths.GroupBy(Path.GetFileName, names).FirstOrDefault(g => g.Count() > 1) is { } clash)
        {
            Explorer.Say($"Nothing was {(copy ? "copied" : "moved")}: {Plural.Listed([.. clash.Select(c => $"{clash.Key} from {Path.GetFileName(Path.GetDirectoryName(c))}")])} would each be {clash.Key} in {Path.GetFileName(into)}");
            return [];
        }
        List<string> put = [];
        List<string> refused = [];
        List<string> changed = [];
        // A move of several files is one command Undo in an editor reaches, asked; a copy is not undone so.
        using Shell.Editors.CommandHistory.Recording? recording = copy ? null : Commands.Record($"Move to {Path.GetFileName(into)}");
        foreach (string source in paths)
        {
            string name = Path.GetFileName(source);
            // One whose name there is a folder holding it would go to the Trash with what it replaced: it stays, said, unasked.
            if (PathNames.IsUnder(source, Path.Combine(into, name)))
            {
                refused.Add($"{name} would replace the folder holding it");
                continue;
            }
            if (!Stands(source))
            {
                refused.Add($"{name} is no longer there");
                continue;
            }
            if (Directory.Exists(source) && PathNames.Within(into, source))
            {
                refused.Add($"{name} cannot go inside itself");
                continue;
            }
            string target = Path.Combine(into, name);
            if (PathNames.Same(PathNames.Canonical(target), PathNames.Canonical(source)))
            {
                if (!copy || await AskNameAsync($"Duplicate {name}", name, other => Invalid(other) ?? (Stands(Path.Combine(into, other)) ? $"{other} is already there" : null),
                    File.Exists(source) && Path.GetFileNameWithoutExtension(name).Length is > 0 and var stem && stem < name.Length ? stem : null) is not { } other)
                {
                    continue;
                }
                target = Path.Combine(into, other);
            }
            else if (Stands(target))
            {
                if (!await ConfirmAsync("Files Already Exist", $"{name} with the same name already exists in '{Path.GetFileName(into)}'. Replace?", "Replace"))
                {
                    continue;
                }
                bool deleted = !LeftExplorer(generation) && await DeleteAsync([target], undoable: false);
                if (LeftExplorer(generation))
                {
                    recording?.Abort();
                    return put;
                }
                if (!deleted)
                {
                    break;
                }
            }
            string? problem = copy ? CopyOnDisk(source, target) : MoveOnDisk(source, target);
            if (problem is not null)
            {
                refused.Add($"{name} could not be {(copy ? "copied" : "moved")}: {problem}");
                continue;
            }
            put.Add(target);
            changed.AddRange(copy ? [target] : [source, target]);
        }
        if (changed.Count > 0)
        {
            CameOrWent(changed);
        }
        if (put.Count > 0)
        {
            Explorer.Reveal(put[^1]);
            // The keys go with the choice to the row revealed, for the next Paste.
            Explorer.FocusRows();
            refused.Insert(0, $"{(copy ? "Copied" : "Moved")} {Plural.Listed([.. put.Select(Path.GetFileName).OfType<string>()])} to {Path.GetFileName(into)}");
        }
        Explorer.Say(string.Join("; ", refused));
        return put;
    }

    /// <summary>Moves a file or folder, its open files following it; null once moved, else why not.</summary>
    private string? MoveOnDisk(string source, string target)
    {
        CaptureForHistory(source);
        try
        {
            // A package moved to a new name has no folder yet, and one emptied by a move is gone when that is undone.
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(target))!);
            if (Directory.Exists(source))
            {
                Directory.Move(source, target);
            }
            else
            {
                File.Move(source, target);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return error.Message;
        }
        FollowMoved(Path.GetFullPath(source), Path.GetFullPath(target));
        Commands.NoteMove(Path.GetFullPath(source), Path.GetFullPath(target));
        return null;
    }

    /// <summary>Copies a file or a folder with all it holds, the open files among them saved first, so the copy is what the
    /// editor shows; null once copied, else why not.</summary>
    private string? CopyOnDisk(string source, string target)
    {
        string full = Path.GetFullPath(source);
        foreach (string open in documents.Keys.Where(p => PathNames.Within(p, full) && documents[p].Document.IsModified).ToList())
        {
            if (SourcePath == open && TrySaveDocument(documents[open]) is { } unsaved)
            {
                return unsaved;
            }
        }
        try
        {
            if (Directory.Exists(source))
            {
                CopyFolder(source, target);
            }
            else
            {
                HeldFiles.Copy(source, target);
            }
            return null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return error.Message;
        }
    }

    /// <summary>A folder's copy, a link inside it copied as the link it is rather than followed (it may loop).</summary>
    private static void CopyFolder(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (FileSystemInfo entry in new DirectoryInfo(from).EnumerateFileSystemInfos())
        {
            string target = Path.Combine(to, entry.Name);
            if (entry.LinkTarget is { } link)
            {
                if (entry is DirectoryInfo)
                {
                    Directory.CreateSymbolicLink(target, link);
                }
                else
                {
                    File.CreateSymbolicLink(target, link);
                }
            }
            else if (entry is DirectoryInfo)
            {
                CopyFolder(entry.FullName, target);
            }
            else
            {
                HeldFiles.Copy(entry.FullName, target);
            }
        }
    }

    private async Task CopyPathAsync(string path)
    {
        if (Clipboard is { } clipboard)
        {
            await clipboard.SetTextAsync(path);
            Explorer.Say($"Copied {path}");
        }
    }

    // Following the files.

    /// <summary>The open files a move took elsewhere known by their new paths, the one shown too.</summary>
    private void FollowMoved(string from, string to)
    {
        Session?.KeptRuns.Moved(from, to, Session.Root);
        foreach (string open in documents.Keys.Where(p => PathNames.Within(p, from)).ToList())
        {
            string now = PathNames.Moved(open, from, to);
            documents[now] = documents[open];
            documents[now].Path = now;
            documents.Remove(open);
            Vcs.Moved(open, now);
            FollowLanguage(now, documents[now].Document);
            FollowTableMoved(documents[now]);
            database?.FileBack(now);
            if (SourcePath == open)
            {
                SourcePath = now;
                Title = $"Wayfarer Wanderer - {now}";
            }
            foreach (Shell.Editors.EditorGroup group in splits.Groups.Where(g => g.Tabs.Active?.Path == now))
            {
                group.Breakpoints.Select(now);
                if (group != splits.Active)
                {
                    FollowInBack(group);
                }
            }
        }
        FollowConsoles(from, to);
        DesignersFollowFile();
        // Its bookmarks, its folds and its Local History follow it.
        Session?.Bookmarks.Move(from, to);
        KeptFolds.Move(from, to);
        Session?.LocalHistory?.Moved(from, to);
        history.Moved(from, to);
    }

    /// <summary>The open files a delete took away let go of: the one shown gives way to the next tab, or leaves the editor empty.</summary>
    internal void Forget(string path)
    {
        string full = Path.GetFullPath(path);
        bool activeGone = false;
        Shell.Workspace.OpenDocument? next = null;
        List<Shell.Workspace.OpenDocument> gone = [];
        foreach (string open in documents.Keys.Where(p => PathNames.Within(p, full)).ToList())
        {
            if (database?.StaysWithoutFile(open) == true)
            {
                continue;
            }
            bool wasShown = SourcePath == open;
            if (documents.Remove(open, out var closed))
            {
                gone.Add(closed);
                ForgetCoverageOf(closed.Document);
                heldFiles.Remove(closed);
                TakeFromOtherGroups(closed);
                Shell.Workspace.OpenDocument? candidate = EditorTabs.Remove(closed);
                if (wasShown)
                {
                    activeGone = true;
                    next = candidate;
                }
                if (shown.TryGetValue(closed.Document, out Shown? held))
                {
                    RememberFolds(held);
                }
                ForgetOutline(closed.Document);
                ForgetLanguage(closed.Document);
                DocumentClosed(closed);
            }
            else if (wasShown)
            {
                activeGone = true;
            }
        }
        CloseDiffsOf(gone.Contains);
        PreviewersFollowOpenFiles();
        if (activeGone)
        {
            if (next is not null && documents.ContainsKey(next.Path))
            {
                OpenSource(next.Path);
            }
            else if (splits.IsSplit && EditorTabs.Tabs.Count == 0)
            {
                // The split worked in has no tab left: it goes, as one whose last tab closes.
                Collapse(splits.Active);
            }
            else
            {
                ClearEditor();
            }
        }
    }

    /// <summary>The Explorer's rows follow files that came or went at once, rather than when the folder's watcher hears.</summary>
    private void CameOrWent(IReadOnlyCollection<string> paths) =>
        Explorer.RefreshFolders(paths.Select(p => Path.GetDirectoryName(Path.GetFullPath(p))).OfType<string>().Select(PathNames.Canonical).Distinct(PathNames.Comparer));
}
