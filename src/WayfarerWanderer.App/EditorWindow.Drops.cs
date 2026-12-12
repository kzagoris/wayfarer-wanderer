// From Passenger d97d75a0 src/Passenger.App/MainWindow.Drops.cs, MIT (notices/Passenger/LICENSE): files dropped
// on the window from the system's file manager, through Wayfarer's own opens - a folder (or a build file Open
// accepts as a project) through the same interactive path File, Open uses, its trust question included, any
// other file in the editor of the split dropped on as Open File opens it, and on a terminal each path typed
// for its shell, quoted, never run. In-app drags (tabs, the Explorer's moves, the form designer's palette)
// carry no file data and are untouched: only DataFormat.File from outside is answered, and a drop an inner
// control handled (the Explorer's own, where it takes one) never reaches here.
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using Passenger.Core;
using Passenger.Terminal;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Editors;

namespace WayfarerWanderer.App;

/// <summary>Files dropped on the window from the system's file manager (Files, Finder, Explorer): a folder or a
/// build file that opens as a project opens as the workspace through File, Open's interactive path, any other
/// file in the editor, and on the terminal each path is typed for the shell.</summary>
public sealed partial class EditorWindow
{
    private void AcceptDrops()
    {
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, OnDragOverDrop, RoutingStrategies.Bubble);
        AddHandler(DragDrop.DropEvent, (_, e) => OnDrop(e), RoutingStrategies.Bubble);
    }

    private static void OnDragOverDrop(object? sender, DragEventArgs e) =>
        e.DragEffects = e.DataTransfer.Contains(DataFormat.File) ? DragDropEffects.Copy : DragDropEffects.None;

    private void OnDrop(DragEventArgs e)
    {
        List<string> paths = [.. (e.DataTransfer.TryGetFiles() ?? []).Select(item => item.TryGetLocalPath()).OfType<string>()];
        if (paths.Count == 0)
        {
            return;
        }
        e.Handled = true;
        e.DragEffects = DragDropEffects.Copy;
        if ((e.Source as Visual)?.FindAncestorOfType<TerminalView>(includeSelf: true) is { Session: { } shell } terminal)
        {
            // A control character in a path (a line break above all) types as keys in a terminal without
            // bracketed paste - a break runs whatever follows it as a command - and is silently dropped by a
            // paste otherwise, changing the name. The whole drop is refused, saying so, and nothing is typed.
            if (paths.Any(path => path.Any(char.IsControl)))
            {
                StatusText = "The dropped paths were not typed on the terminal: a path holds a control character";
                return;
            }
            terminal.Focus();
            shell.Paste(string.Join(' ', paths.Select(path => ShellWords.Quoted(path, shell.Shell))) + " ");
            return;
        }
        if (GroupDroppedOn(e.Source as Visual) is { } group)
        {
            WorkIn(group);
        }
        string? workspace = null;
        List<string> files = [];
        foreach (string path in paths)
        {
            if (Directory.Exists(path) || OpensAsWorkspace(path))
            {
                workspace ??= ProjectFolderOf(path);
            }
            else if (File.Exists(path))
            {
                files.Add(path);
            }
        }
        if (workspace is not null)
        {
            UnawaitedWork.Observe(DropFolderThenFilesAsync(workspace, files));
        }
        else
        {
            foreach (string file in files)
            {
                TryOpen(file);
            }
        }
    }

    /// <summary>A folder dropped with files: the folder's open first (its questions included), and the files
    /// opened only once it has settled - where it opened, in this window's new folder, or, where the person
    /// cancelled it or sent it to a new window, in this window as it stands. Files opened first would be
    /// closed by the folder's reset before opening anything.</summary>
    private async Task DropFolderThenFilesAsync(string workspace, List<string> files)
    {
        try
        {
            await OpenWorkspaceInteractiveAsync(workspace);
        }
        catch (OperationCanceledException)
        {
            // Given up on the folder: the files still open below, in this window as it stands.
        }
        foreach (string file in files)
        {
            TryOpen(file);
        }
    }

    /// <summary>Whether a file is one File, Open accepts as a project in its folder's place (a pom.xml, a
    /// build.gradle), as <see cref="ProjectFolderOf"/> decides.</summary>
    private static bool OpensAsWorkspace(string path) =>
        File.Exists(path) && ProjectFolderOf(path) != path;

    /// <summary>The split a drop fell in, where it fell in one: its dock, its tab strip or its editor.</summary>
    private EditorGroup? GroupDroppedOn(Visual? source)
    {
        for (Visual? at = source; at is not null; at = at.GetVisualParent())
        {
            foreach (EditorGroup group in splits.Groups)
            {
                if (ReferenceEquals(group.Dock, at))
                {
                    return group;
                }
            }
        }
        return null;
    }
}
