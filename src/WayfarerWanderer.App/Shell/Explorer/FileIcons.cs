// From Passenger 494009d7 src/Passenger.App/Explorer/FileIcons.cs, MIT (notices/Passenger/LICENSE): the solution and project
// kinds cut, a JVM module's folder drawn filled in their place.
// Taken from v0.5.1: plain folders' icons filled where Settings says. Left at the stamp: VS Code icon themes and named
// icons (Phase 4), and the .NET kinds.
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace WayfarerWanderer.App.Shell.Explorer;

/// <summary>The icon and tint a file or folder is drawn with: <see cref="FileIconSet"/>'s shape and colour for its name, a
/// folder the set draws nothing apart for as a folder, and a module's folder in the other of a folder's two looks,
/// outlined and filled, so it stands out from the folders it holds (<see cref="FolderLook"/>; Settings fills plain
/// folders, <see cref="FillPlainFolders"/>). A tint is a theme key, which the icon looks up as it is drawn (RowIcon's
/// ForegroundKey, RowGlyphs' IconTint), so it follows the theme as it changes.</summary>
public static class FileIcons
{
    /// <summary>Whether a plain folder's icon is drawn filled rather than outlined, a module's folder's then outlined.</summary>
    public static bool FillsPlainFolders { get; private set; }

    /// <summary>Whether a plain folder, one the set draws nothing apart for, shows a folder's icon beside its chevron, or
    /// its chevron alone.</summary>
    public static bool ShowsPlainFolders { get; private set; } = true;

    /// <summary>Told as plain folders' look changes, for the icons shown to be drawn again.</summary>
    public static event EventHandler? FoldersRestyled;

    /// <summary>Draws plain folders' icons filled or outlined in every window, each folder's icon drawn again.</summary>
    public static void FillPlainFolders(bool filled) => ShowPlainFolders(ShowsPlainFolders, filled);

    /// <summary>Shows plain folders' icons or their chevrons alone, filled or outlined, in every window, each folder's
    /// icon drawn again.</summary>
    public static void ShowPlainFolders(bool shown, bool filled)
    {
        if (shown != ShowsPlainFolders || filled != FillsPlainFolders)
        {
            ShowsPlainFolders = shown;
            FillsPlainFolders = filled;
            FoldersRestyled?.Invoke(null, EventArgs.Empty);
        }
    }

    /// <summary>The theme's VS Code file icon theme laid for the variant in force, or null for none.</summary>
    private static IconThemeIcons? ThemedIcons() =>
        Application.Current is { } app && app.TryFindResource(IconThemeIcons.Key, app.ActualThemeVariant, out object? value) && value is IconThemeIcons icons
            ? icons : null;

    /// <summary>A node's icon: the theme's file icon theme's where it names the file or folder, else the set's shape, a plain
    /// folder's folder icon where Settings shows plain folders' icons (null, its chevron alone, where it does not).</summary>
    public static Geometry? For(ExplorerNode node)
    {
        if (node.Kind == NodeKind.Folder)
        {
            if (ThemedIcons()?.Folder(node.Name, node.IsExpanded) is { Icon: { } folderPicture })
            {
                return folderPicture;
            }
            if (Look(node) is { } look)
            {
                return Find<Geometry>(Shaped(look));
            }
            return ShowsPlainFolders
                ? Find<Geometry>(FolderLook(node.IsExpanded, filled: (node.JvmFolder == JvmFolder.Module) != FillsPlainFolders))
                : null;
        }
        return FileIconOf(node.Path ?? node.Name);
    }

    /// <summary>A file's icon by its path: the theme's file icon theme's where it names the file, else the set's shape.</summary>
    private static Geometry FileIconOf(string path)
    {
        string name = Path.GetFileName(path);
        string? folder = Path.GetDirectoryName(path) is { } dir ? Path.GetFileName(dir) : null;
        return ThemedIcons()?.File(name, folder) is { Icon: { } picture } ? picture : ForFile(path);
    }

    /// <summary>A folder's icon in one of its two looks, outlined (a plain folder's, unless Settings fills them) or filled
    /// (a module's folder's, unless Settings fills plain ones).</summary>
    private static string FolderLook(bool open, bool filled) => (open, filled) switch
    {
        (false, false) => IconKeys.Explorer,
        (true, false) => IconKeys.FolderOpen,
        (false, true) => IconKeys.SolutionFolder,
        (true, true) => IconKeys.SolutionFolderOpen,
    };

    public static string TintFor(ExplorerNode node) => Look(node) is { } look
        ? Tint(look)
        : node.JvmFolder == JvmFolder.Module ? TokenKeys.File_SolutionFolder : TokenKeys.File_Folder;

    /// <summary>The resource of a shape of the file icons.</summary>
    private static string Shaped(FileIconLook look) => $"FileIcon.{look.Shape}";

    /// <summary>A folder's icon by its name, as the Explorer draws a folder on disk.</summary>
    public static Geometry ForFolder(string name, bool open) =>
        ThemedIcons()?.Folder(name, open) is { Icon: { } picture } ? picture
        : FileIconSet.ForFolder(name) is { } look
            ? Find<Geometry>(Shaped(look))
            : Find<Geometry>(FolderLook(open, FillsPlainFolders));

    public static string TintForFolder(string name) => FileIconSet.ForFolder(name) is { } look ? Tint(look) : TokenKeys.File_Folder;

    public static Geometry ForFile(string path) => Find<Geometry>(Shaped(FileIconSet.ForFile(Path.GetFileName(path))));

    public static string TintForFile(string path) => Tint(FileIconSet.ForFile(Path.GetFileName(path)));

    /// <summary>A row's look in the set, or null for what it draws as a folder: a plain folder or a module's.</summary>
    private static FileIconLook? Look(ExplorerNode node) => node.Kind switch
    {
        NodeKind.Folder => node.JvmFolder == JvmFolder.Module ? null : FileIconSet.ForFolder(node.Name),
        _ => FileIconSet.ForFile(node.Name),
    };

    private static string Tint(FileIconLook look) => look.Colour is { } colour ? $"Passenger.FileIcon.{colour}" : TokenKeys.File_Plain;

    private static T Find<T>(string key) where T : class =>
        Application.Current is { } app && app.TryFindResource(key, app.ActualThemeVariant, out object? value) && value is T found
            ? found
            : throw new InvalidOperationException($"The theme has no {key}.");
}
