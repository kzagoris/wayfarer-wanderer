using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using Passenger.Core;
using WayfarerWanderer.App.Shell;

namespace WayfarerWanderer.App;

/// <summary>What Add Library from Disk closes with: the library's name and its jars and folders.</summary>
public sealed record DiskLibrary(string Name, IReadOnlyList<string> Paths);

/// <summary>
/// Add Library from Disk: a name, and a list filled with jars and folders in any mix, each picker on a button of its own
/// (Windows' pickers take files or folders, not both), so Cancel in a picker only closes it. The name follows the first
/// jar or folder until the person types one. Closes with the library, or null.
/// </summary>
public sealed class DiskLibraryDialog : IdeWindow
{
    private readonly string root;
    private readonly TextBox name = new() { Classes = { StyleClasses.Form }, [Avalonia.Automation.AutomationProperties.NameProperty] = "Library name" };
    private readonly ListBox list = new() { Classes = { StyleClasses.Tree }, Height = 5 * ListRow.Height + 2 * Gaps.Tight,
        [Avalonia.Automation.AutomationProperties.NameProperty] = "Jars and folders" };
    private readonly List<string> paths = [];
    private readonly Button add = DialogFooter.Default("Add");
    private readonly Button remove = new() { Content = "Remove", HorizontalAlignment = HorizontalAlignment.Stretch };
    private bool named;

    /// <param name="root">The project's folder: paths inside it are listed from it.</param>
    public DiskLibraryDialog(string root)
    {
        this.root = root;
        Button jars = new() { Content = "Add Jars…", HorizontalAlignment = HorizontalAlignment.Stretch };
        jars.Click += (_, _) => UnawaitedWork.Observe(PickJarsAsync());
        Button folder = new() { Content = "Add Folder…", HorizontalAlignment = HorizontalAlignment.Stretch };
        folder.Click += (_, _) => UnawaitedWork.Observe(PickFolderAsync());
        remove.Click += (_, _) =>
        {
            if (list.SelectedIndex is int at and >= 0)
            {
                paths.RemoveAt(at);
                Refresh();
            }
        };
        list.SelectionChanged += (_, _) => remove.IsEnabled = list.SelectedIndex >= 0;
        name.TextChanged += (_, _) =>
        {
            named = name.IsFocused || named;
            add.IsEnabled = Ready;
        };
        add.Click += (_, _) => Close(new DiskLibrary(name.Text!.Trim(), [.. paths]));
        Border box = new() { BorderThickness = new Avalonia.Thickness(1), CornerRadius = new Avalonia.CornerRadius(4), Child = list };
        box.Bind(Border.BorderBrushProperty, box.GetResourceObservable(TokenKeys.Divider));
        StackPanel buttons = new() { Spacing = Gaps.Tight, Children = { jars, folder, remove } };
        DockPanel.SetDock(buttons, Dock.Right);
        buttons.Margin = new Avalonia.Thickness(Gaps.Normal, 0, 0, 0);
        StackPanel form = new()
        {
            Spacing = Gaps.Normal,
            Children =
            {
                FormRows.Of("Name", name),
                new TextBlock { Text = "Jars and folders" },
                new DockPanel { Children = { buttons, box } },
                FormRows.Note("A jar goes on the classpath as it is. A folder adds the .class files and the jars in it."),
            },
        };
        FormRows.Scope(form);
        DialogFooter.Question(this, "Add Library from Disk", [form], DialogFooter.Of(add, DialogFooter.Cancel(() => Close(null))));
        Width = 560;
        // The name follows the first jar until the person types one in its field.
        FirstKeys = jars;
        Refresh();
    }

    /// <summary>The jars and folders listed, in order.</summary>
    public IReadOnlyList<string> Paths => paths;

    /// <summary>Adds jars and folders to the list, each once; the name follows the first unless the person typed one.</summary>
    public void Add(IEnumerable<string> picked)
    {
        foreach (string path in picked.Select(Path.GetFullPath))
        {
            if (!paths.Any(known => PathNames.Same(known, path)))
            {
                paths.Add(path);
            }
        }
        Refresh();
    }

    private bool Ready => paths.Count > 0 && !string.IsNullOrWhiteSpace(name.Text);

    private void Refresh()
    {
        list.ItemsSource = paths.Select(p => PathNames.Within(p, root) ? Path.GetRelativePath(root, p).Replace('\\', '/') + (Directory.Exists(p) ? "/" : string.Empty) : p).ToList();
        if (!named)
        {
            name.Text = paths.Count > 0 ? Path.GetFileNameWithoutExtension(paths[0].TrimEnd('\\', '/')) : string.Empty;
        }
        remove.IsEnabled = list.SelectedIndex >= 0;
        add.IsEnabled = Ready;
    }

    private async Task PickJarsAsync()
    {
        IReadOnlyList<IStorageFile> files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Add Jars",
            AllowMultiple = true,
            SuggestedStartLocation = await StorageProvider.TryGetFolderFromPathAsync(root),
            FileTypeFilter = [new FilePickerFileType("Jars") { Patterns = ["*.jar"] }],
        });
        Add(files.Select(f => f.TryGetLocalPath()).OfType<string>());
    }

    private async Task PickFolderAsync()
    {
        IReadOnlyList<IStorageFolder> folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Add Folder of Classes or Jars",
            AllowMultiple = true,
            SuggestedStartLocation = await StorageProvider.TryGetFolderFromPathAsync(root),
        });
        Add(folders.Select(f => f.TryGetLocalPath()).OfType<string>());
    }
}
