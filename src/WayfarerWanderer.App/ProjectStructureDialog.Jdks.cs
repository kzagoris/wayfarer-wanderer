using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Passenger.Core;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App;

/// <summary>The JDKs page: the JDK table in a list, each JDK with its Java version (missing ones marked, the project's
/// tagged, those found but not kept in a group of their own), beside the chosen JDK's name, home, version, sources, where
/// it came from, who uses it and whether Wayfarer's tools run on it, with what can be done to it.</summary>
public sealed partial class ProjectStructureDialog
{
    /// <summary>A row of the JDK list: a group's heading, a JDK, or a kept JDK whose folder is gone.</summary>
    private sealed record JdkRow(string Name, string? Heading = null, Jdk? Jdk = null, MissingKeptJdk? Missing = null);

    /// <summary>The JDK table as the page lists it: each JDK's name, version, distribution, home and what it lacks.</summary>
    public IReadOnlyList<string> JdkRows() =>
        [
            .. JdkRegistry.Current.All().Select(jdk =>
                $"{jdk.Name}{(jdk.Name == JdkRegistry.Current.ToolingName ? " (Wayfarer's tools)" : string.Empty)}    {jdk.Version}    {JdkRegistry.Distribution(jdk.Vendor)}    {jdk.Home}    {jdk.Origin}{(jdk.Sources is null ? "    no sources" : string.Empty)}"),
            .. JdkRegistry.Current.MissingKept().Select(jdk => $"{jdk.Name}    missing    {jdk.Home}"),
        ];

    private List<JdkRow> JdkList()
    {
        IReadOnlyList<Jdk> jdks = JdkRegistry.Current.All();
        List<JdkRow> rows = [.. jdks.Where(j => j.Origin != JdkOrigin.Detected).OrderByDescending(j => j.Feature).ThenBy(j => j.Name, StringComparer.OrdinalIgnoreCase).Select(j => new JdkRow(j.Name, Jdk: j))];
        rows.AddRange(JdkRegistry.Current.MissingKept().Select(m => new JdkRow(m.Name, Missing: m)));
        List<Jdk> detected = [.. jdks.Where(j => j.Origin == JdkOrigin.Detected).OrderByDescending(j => j.Feature)];
        if (detected.Count > 0)
        {
            rows.Add(new JdkRow("Found on this machine", Heading: "Found on this machine"));
            rows.AddRange(detected.Select(j => new JdkRow(j.Name, Jdk: j)));
        }
        return rows;
    }

    private void ShowJdks()
    {
        List<JdkRow> rows = JdkList();
        ListBox list = new() { Classes = { StyleClasses.Tree }, [Avalonia.Automation.AutomationProperties.NameProperty] = "JDKs" };
        ReusedRows.Use(list, JdkItem);
        ListRow.Headings(list, item => item is JdkRow { Heading: not null });
        list.ItemsSource = rows;
        ContentControl detail = new();
        list.SelectionChanged += (_, _) =>
        {
            if (list.SelectedItem is JdkRow { Heading: null } row)
            {
                selectedJdk = row.Name;
                problem.IsVisible = false;
                detail.Content = new ScrollViewer { Content = JdkDetail(row) };
            }
        };
        Button add = new() { Content = "Add…" };
        ToolTip.SetTip(add, "Add a JDK from a folder on disk");
        add.Click += (_, _) => UnawaitedWork.Observe(AddJdkFromDiskAsync());
        Button download = new() { Content = "Download…" };
        ToolTip.SetTip(download, "Download a JDK");
        download.Click += (_, _) => UnawaitedWork.Observe(DownloadJdkAsync(null));
        StackPanel actions = new() { Orientation = Orientation.Horizontal, Spacing = Gaps.Normal, Margin = new Thickness(0, 0, Gaps.Normal, Gaps.Normal), Children = { add, download } };
        DockPanel.SetDock(actions, Dock.Top);
        Border column = new() { BorderThickness = Hairlines.After, Margin = new Thickness(0, 0, Gaps.Page, 0), Child = new DockPanel { Children = { actions, list } } };
        column.Bind(Border.BorderBrushProperty, column.GetResourceObservable(TokenKeys.Divider));
        Grid page = new() { ColumnDefinitions = new ColumnDefinitions("230,*"), Children = { column, detail } };
        Grid.SetColumn(detail, 1);
        pageHost.Content = page;
        JdkRow? chosen = rows.FirstOrDefault(r => r.Heading is null && r.Name == selectedJdk) ?? rows.FirstOrDefault(r => r.Heading is null && r.Name == ProjectJdkName()) ?? rows.FirstOrDefault(r => r.Heading is null);
        if (chosen is null)
        {
            detail.Content = MutedText.Wrapped("No JDK is on this machine yet. Download one, or add one from a folder on disk.");
            return;
        }
        list.SelectedItem = chosen;
    }

    private Control JdkItem()
    {
        TextBlock group = ListRow.Heading();
        TextBlock name = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        Border project = FactTag("project");
        Border version = FactTag(string.Empty);
        Border missing = ProblemTag("missing");
        StackPanel tags = new() { Orientation = Orientation.Horizontal, Spacing = Gaps.Tight, Margin = new Thickness(Gaps.Normal, 0, Gaps.Tight, 0), Children = { project, version, missing } };
        DockPanel.SetDock(tags, Dock.Right);
        DockPanel item = new() { Children = { tags, name } };
        Panel shown = new() { Children = { group, item } };
        return shown.Showing<JdkRow>(row =>
        {
            group.IsVisible = row.Heading is not null;
            item.IsVisible = row.Heading is null;
            group.Text = row.Heading;
            name.Text = row.Name;
            project.IsVisible = row.Heading is null && row.Name == ProjectJdkName();
            version.IsVisible = row.Jdk is not null;
            Tags.WordsOf(version).Text = row.Jdk?.Feature.ToString(CultureInfo.InvariantCulture);
            missing.IsVisible = row.Missing is not null;
            ToolTip.SetTip(item, row.Jdk is { } jdk ? $"{jdk.Name}: Java {jdk.Version}, {jdk.Home}" : row.Missing is { } gone ? $"{gone.Name}: its folder {gone.Home} is gone" : null);
        });
    }

    private Control JdkDetail(JdkRow row)
    {
        StackPanel detail = new() { Spacing = Gaps.Normal, Margin = new Thickness(0, 0, Gaps.Group, Gaps.Group) };
        Jdk? jdk = row.Jdk;
        bool kept = jdk is null || jdk.Origin != JdkOrigin.Detected;
        // The name: renamed in place where Wayfarer keeps the JDK; a JDK only found is kept first.
        if (kept)
        {
            TextBox name = new() { Text = row.Name, MinWidth = 260, [Avalonia.Automation.AutomationProperties.NameProperty] = "JDK name" };
            void Commit()
            {
                if (name.Text?.Trim() is { Length: > 0 } newName && newName != row.Name)
                {
                    Try(() => RenameJdk(row.Name, newName));
                }
            }
            name.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter)
                {
                    Commit();
                    e.Handled = true;
                }
            };
            name.LostFocus += (_, _) => Commit();
            detail.Children.Add(FormRows.Of("Name", new StackPanel { Children = { name } }, [FormRows.Note("Renaming changes this machine's choices and Wayfarer's tools; a project's own files keep the name they hold.")]));
        }
        else
        {
            Button keep = new() { Content = "Keep" };
            keep.Click += (_, _) => Try(() =>
            {
                selectedJdk = JdkRegistry.Current.Add(jdk!.Home).Name;
                Changed = true;
                ShowPage();
            });
            detail.Children.Add(FormRows.Of("Name", new StackPanel { Orientation = Orientation.Horizontal, Spacing = Gaps.Normal, Children = { new TextBlock { Text = row.Name, VerticalAlignment = VerticalAlignment.Center }, keep } },
                [FormRows.Note("Found where JDKs are installed. Keep it to rename it or to remember it if it moves.")]));
        }
        string home = jdk?.Home ?? row.Missing!.Home;
        SelectableTextBlock path = new() { Text = home, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
        path.Classes.Add(StyleClasses.Muted);
        StackPanel homeField = new() { Orientation = Orientation.Horizontal, Spacing = Gaps.Normal };
        if (row.Missing is not null)
        {
            homeField.Children.Add(ProblemTag("missing"));
            Button locate = new() { Content = "Locate…" };
            locate.Click += (_, _) => UnawaitedWork.Observe(LocateAsync());
            homeField.Children.Add(locate);
            detail.Children.Add(FormRows.Of("Home", new StackPanel { Spacing = Gaps.Tight, Children = { path, homeField } }, [FormRows.Note("Its folder is gone. Locate… points it at the folder it moved to.")]));
        }
        else
        {
            detail.Children.Add(FormRows.Of("Home", path));
        }
        if (jdk is not null)
        {
            detail.Children.Add(FormRows.Of("Version", Words($"Java {jdk.Version} · {JdkRegistry.Distribution(jdk.Vendor)}")));
            detail.Children.Add(FormRows.Of("Sources", Words(jdk.Sources is null ? "Not included" : "Included"),
                jdk.Sources is null ? [FormRows.Note("Go to Declaration into JDK classes has no sources to show.")] : []));
        }
        detail.Children.Add(FormRows.Of("Origin", Words(OriginWords(jdk?.Origin ?? row.Missing!.Origin))));
        IReadOnlyList<string> users = JdkRegistry.Current.Users(row.Name, ProjectJdkChoices.Current);
        StackPanel usedBy = new() { Orientation = Orientation.Horizontal, Spacing = Gaps.Normal, Children = { Words(users.Count > 0 ? string.Join(", ", users) : "No project on this machine") } };
        if (row.Name == ProjectJdkName())
        {
            usedBy.Children.Add(FactTag("this project's JDK"));
        }
        detail.Children.Add(FormRows.Of("Used by", usedBy));
        if (jdk is not null)
        {
            detail.Children.Add(FormRows.Of("Wayfarer's tools", ToolsField(jdk), [FormRows.Note("The JDK the language servers and Wayfarer's own tools run on.")]));
        }
        if (kept)
        {
            Button remove = new() { Content = "Remove…", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, Gaps.Wide, 0, 0) };
            remove.Click += (_, _) => UnawaitedWork.Observe(RemoveJdkAsync());
            detail.Children.Add(FormRows.Of(null, remove));
        }
        return detail;
    }

    private Control ToolsField(Jdk jdk)
    {
        if (jdk.Name == JdkRegistry.Current.ToolingName)
        {
            return Words("Runs Wayfarer's tools");
        }
        Button use = new() { Content = "Use for Wayfarer's Tools" };
        if (jdk.Feature < ToolingJvms.Minimum)
        {
            ToolButtons.Grey(use, $"Wayfarer's tools need Java {ToolingJvms.Minimum} or later");
        }
        use.Click += (_, _) => Try(() => UseForTools(jdk));
        return new StackPanel { Orientation = Orientation.Horizontal, Children = { use } };
    }

    private static TextBlock Words(string text) => new() { Text = text, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };

    private static string OriginWords(JdkOrigin origin) => origin switch
    {
        JdkOrigin.Added => "Added from disk",
        JdkOrigin.Downloaded => "Downloaded by Wayfarer",
        JdkOrigin.IntelliJ => "IntelliJ IDEA's JDK table",
        _ => "Found where JDKs are installed, not kept",
    };

    public void UseForTools(Jdk jdk)
    {
        if (jdk.Feature < ToolingJvms.Minimum)
        {
            throw new ArgumentException($"Wayfarer's tools need Java {ToolingJvms.Minimum} or later; {jdk.Name} is Java {jdk.Feature}.");
        }
        JdkRegistry.Current.ToolingName = (jdk.Origin == JdkOrigin.Detected ? JdkRegistry.Current.Add(jdk.Home) : jdk).Name;
        ShowPage();
    }

    public void RenameJdk(string name, string newName)
    {
        JdkRegistry.Current.Rename(name, newName, ProjectJdkChoices.Current);
        selectedJdk = newName;
        Changed = true;
        ShowPage();
    }

    /// <summary>Removes a JDK from the table, and its folder when <paramref name="deleteFiles"/> and Wayfarer downloaded
    /// it under <c>~/.jdks</c>.</summary>
    public void RemoveJdk(string name, bool deleteFiles)
    {
        Jdk? jdk = JdkRegistry.Current.Named(name);
        if (!JdkRegistry.Current.Remove(name, ProjectJdkChoices.Current))
        {
            throw new ArgumentException($"{name} was found where JDKs are installed and is not kept; there is nothing to remove from the table.");
        }
        if (deleteFiles && jdk is not null && JdkRegistry.DeletableFolder(jdk) is { } folder)
        {
            Directory.Delete(folder, recursive: true);
        }
        selectedJdk = null;
        Changed = true;
        ShowPage();
    }

    public void LocateJdk(string name, string home)
    {
        JdkRegistry.Current.Locate(name, home);
        Changed = true;
        ShowPage();
    }

    private async Task RemoveJdkAsync()
    {
        if (selectedJdk is not { } name)
        {
            return;
        }
        Jdk? jdk = JdkRegistry.Current.Named(name);
        CheckBox delete = new() { Content = "Also delete its files", IsVisible = jdk is not null && JdkRegistry.DeletableFolder(jdk) is not null };
        IReadOnlyList<string> users = JdkRegistry.Current.Users(name, ProjectJdkChoices.Current);
        string text = users.Count == 0 ? $"Remove {name} from the JDK table?"
            : $"Remove {name} from the JDK table? These fall back to their own requirement: {string.Join(", ", users)}.";
        if (await Confirm("Remove JDK", text, delete))
        {
            Try(() => RemoveJdk(name, delete.IsChecked == true));
        }
    }

    private async Task LocateAsync()
    {
        if (selectedJdk is not { } name)
        {
            return;
        }
        IReadOnlyList<IStorageFolder> folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = $"Locate {name}" });
        if (folders.FirstOrDefault()?.TryGetLocalPath() is { } home)
        {
            Try(() => LocateJdk(name, home));
        }
    }

    private async Task AddJdkFromDiskAsync()
    {
        IReadOnlyList<IStorageFolder> folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Add JDK from Disk" });
        if (folders.FirstOrDefault()?.TryGetLocalPath() is { } home)
        {
            Try(() =>
            {
                selectedJdk = JdkRegistry.Current.Add(home).Name;
                Changed = true;
                ShowPage();
            });
        }
    }

    private async Task DownloadJdkAsync(JdkRequirement? wanted)
    {
        if (await new JdkDownloadDialog(wanted).ShowDialog<Jdk?>(this) is { } jdk)
        {
            selectedJdk = jdk.Name;
            Changed = true;
            ShowPage();
        }
    }
}
