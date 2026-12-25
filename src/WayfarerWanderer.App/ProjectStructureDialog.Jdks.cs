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

/// <summary>The JDKs page, as IntelliJ's Platform SDKs: the JDK Wayfarer itself runs on, in one box over the page; then
/// the JDKs kept in the table in a list, each with its Java version (missing ones marked, the project's tagged), beside
/// the chosen JDK's name, home, version, sources, where it came from and who uses it, with what can be done to it. The
/// JDKs found in the usual install folders but not kept are offered under Add, where choosing one keeps it.</summary>
public sealed partial class ProjectStructureDialog
{
    /// <summary>A row of the JDK list: a JDK, or a kept JDK whose folder is gone.</summary>
    private sealed record JdkRow(string Name, Jdk? Jdk = null, MissingKeptJdk? Missing = null);

    /// <summary>A choice of the Wayfarer runs on box: a JDK by name, or none to let Wayfarer pick.</summary>
    private sealed record ToolingChoice(string Text, Jdk? Jdk)
    {
        public override string ToString() => Text;
    }

    /// <summary>The JDK table as the page lists it: each JDK's name, version, distribution, home and what it lacks.</summary>
    public IReadOnlyList<string> JdkRows() =>
        [
            .. JdkEnvironment.Current.Registry.All().Select(jdk =>
                $"{jdk.Name}{(jdk.Name == JdkEnvironment.Current.Registry.ToolingName ? " (Wayfarer's tools)" : string.Empty)}    {jdk.Version}    {JdkRegistry.Distribution(jdk.Vendor)}    {jdk.Home}    {jdk.Origin}{(jdk.Sources is null ? "    no sources" : string.Empty)}"),
            .. JdkEnvironment.Current.Registry.MissingKept().Select(jdk => $"{jdk.Name}    missing    {jdk.Home}"),
        ];

    /// <summary>The JDKs the page lists: those kept in the table, newest first, then kept ones whose folder is gone.</summary>
    private static List<JdkRow> JdkList()
    {
        List<JdkRow> rows = [.. JdkEnvironment.Current.Registry.All().Where(j => j.Origin != JdkOrigin.Detected).OrderByDescending(j => j.Feature).ThenBy(j => j.Name, StringComparer.OrdinalIgnoreCase).Select(j => new JdkRow(j.Name, Jdk: j))];
        rows.AddRange(JdkEnvironment.Current.Registry.MissingKept().Select(m => new JdkRow(m.Name, Missing: m)));
        return rows;
    }

    /// <summary>The JDKs found in the usual install folders and not kept, newest first, which Add offers.</summary>
    public static IReadOnlyList<Jdk> FoundJdks() => [.. JdkEnvironment.Current.Registry.All().Where(j => j.Origin == JdkOrigin.Detected).OrderByDescending(j => j.Feature)];

    private void ShowJdks()
    {
        List<JdkRow> rows = JdkList();
        ListBox list = new() { Classes = { StyleClasses.Tree }, [Avalonia.Automation.AutomationProperties.NameProperty] = "JDKs" };
        ReusedRows.Use(list, JdkItem);
        list.ItemsSource = rows;
        ContentControl detail = new();
        list.SelectionChanged += (_, _) =>
        {
            if (list.SelectedItem is JdkRow row)
            {
                selectedJdk = row.Name;
                problem.IsVisible = false;
                detail.Content = new ScrollViewer { Content = JdkDetail(row) };
            }
        };
        Button add = new() { Content = "Add ▾" };
        ToolTip.SetTip(add, "Download a JDK, add one from disk, or keep one found on this machine");
        add.Click += (_, _) => AddMenu().ShowAt(add);
        StackPanel actions = new() { Orientation = Orientation.Horizontal, Spacing = Gaps.Normal, Margin = new Thickness(0, 0, Gaps.Normal, Gaps.Normal), Children = { add } };
        DockPanel.SetDock(actions, Dock.Top);
        Border column = new() { BorderThickness = Hairlines.After, Margin = new Thickness(0, 0, Gaps.Page, 0), Child = new DockPanel { Children = { actions, list } } };
        column.Bind(Border.BorderBrushProperty, column.GetResourceObservable(TokenKeys.Divider));
        Grid lists = new() { ColumnDefinitions = new ColumnDefinitions("230,*"), Children = { column, detail } };
        Grid.SetColumn(detail, 1);
        Control tooling = ToolingBand();
        DockPanel.SetDock(tooling, Dock.Top);
        pageHost.Content = new DockPanel { Children = { tooling, lists } };
        JdkRow? chosen = rows.FirstOrDefault(r => r.Name == selectedJdk) ?? rows.FirstOrDefault(r => r.Name == ProjectJdkName()) ?? rows.FirstOrDefault();
        if (chosen is null)
        {
            detail.Content = MutedText.Wrapped(FoundJdks().Count > 0
                ? "No JDK is kept yet. Add offers the ones found on this machine, or downloads one."
                : "No JDK is on this machine yet. Add downloads one, or adds one from a folder on disk.");
            return;
        }
        list.SelectedItem = chosen;
    }

    /// <summary>Add's menu: Download JDK…, Add JDK from Disk…, then each JDK found on this machine, which choosing keeps.</summary>
    private MenuFlyout AddMenu()
    {
        MenuFlyout menu = new() { Placement = Avalonia.Controls.PlacementMode.BottomEdgeAlignedLeft };
        MenuItem download = new() { Header = "Download JDK…" };
        download.Click += (_, _) => UnawaitedWork.Observe(DownloadJdkAsync(null));
        MenuItem disk = new() { Header = "Add JDK from Disk…" };
        disk.Click += (_, _) => UnawaitedWork.Observe(AddJdkFromDiskAsync());
        menu.Items.Add(download);
        menu.Items.Add(disk);
        IReadOnlyList<Jdk> found = FoundJdks();
        if (found.Count > 0)
        {
            menu.Items.Add(new Separator());
            menu.Items.Add(new MenuItem { Header = "Found on this machine", IsEnabled = false });
            foreach (Jdk jdk in found)
            {
                MenuItem keep = new() { Header = $"{jdk.Name}    Java {jdk.Feature}" };
                ToolTip.SetTip(keep, $"Keep {jdk.Home} in the JDK list");
                keep.Click += (_, _) => Try(() => KeepJdk(jdk.Home));
                menu.Items.Add(keep);
            }
        }
        return menu;
    }

    /// <summary>Keeps a JDK found on this machine in the table, and shows it.</summary>
    public void KeepJdk(string home)
    {
        selectedJdk = JdkEnvironment.Current.Registry.Add(home).Name;
        Changed = true;
        ShowPage();
    }

    /// <summary>The box over the page: the JDK Wayfarer's own tools run on, Automatic or one of Java 21 or later.</summary>
    private Control ToolingBand()
    {
        List<ToolingChoice> choices = [new ToolingChoice(AutomaticWords(), null)];
        choices.AddRange(JdkEnvironment.Current.Registry.All().Where(j => j.Feature >= JdkEnvironment.Minimum).OrderByDescending(j => j.Feature)
            .Select(j => new ToolingChoice($"{j.Name} · Java {j.Feature}", j)));
        string? named = JdkEnvironment.Current.Registry.ToolingName;
        ComboBox box = new()
        {
            MinWidth = 280,
            ItemsSource = choices,
            SelectedItem = choices.FirstOrDefault(c => c.Jdk is not null && string.Equals(c.Jdk.Name, named, StringComparison.OrdinalIgnoreCase)) ?? choices[0],
            [Avalonia.Automation.AutomationProperties.NameProperty] = "Wayfarer runs on",
        };
        box.SelectionChanged += (_, _) =>
        {
            if (box.SelectedItem is ToolingChoice chosen && !string.Equals(chosen.Jdk?.Name, JdkEnvironment.Current.Registry.ToolingName, StringComparison.OrdinalIgnoreCase))
            {
                Try(() =>
                {
                    if (chosen.Jdk is { } jdk)
                    {
                        UseForTools(jdk);
                    }
                    else
                    {
                        JdkEnvironment.Current.Registry.ToolingName = null;
                        ShowPage();
                    }
                });
            }
        };
        Grid row = FormRows.Of("Wayfarer runs on", new StackPanel { Children = { box } },
            [FormRows.Note($"The JDK for the Java language server and Wayfarer's own tools; Java {JdkEnvironment.Minimum} or later. Projects build with their own JDK, set on the Project page.")]);
        Border band = new() { BorderThickness = Hairlines.Below, Padding = new Thickness(0, 0, Gaps.Group, Gaps.Wide), Margin = new Thickness(0, 0, 0, Gaps.Wide), Child = row };
        band.Bind(Border.BorderBrushProperty, band.GetResourceObservable(TokenKeys.Divider));
        return band;
    }

    /// <summary>Automatic, with the JDK it comes to now when nothing is chosen.</summary>
    private static string AutomaticWords()
    {
        if (JdkEnvironment.Current.Registry.ToolingName is not null)
        {
            return "Automatic";
        }
        try
        {
            ToolingJvm jvm = JdkEnvironment.Current.FindTooling();
            string real = JdkRegistry.Resolved(jvm.Home);
            string name = JdkEnvironment.Current.Registry.All().FirstOrDefault(j => PathNames.Same(j.Home, jvm.Home) || PathNames.Same(JdkRegistry.Resolved(j.Home), real))?.Name ?? jvm.Home;
            return $"Automatic: {name} · Java {jvm.Feature}";
        }
        catch (ToolingJvmMissingException)
        {
            return $"Automatic: none of Java {JdkEnvironment.Minimum} or later found";
        }
    }

    private Control JdkItem()
    {
        TextBlock name = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        Border project = FactTag("project");
        Border version = FactTag(string.Empty);
        Border missing = ProblemTag("missing");
        StackPanel tags = new() { Orientation = Orientation.Horizontal, Spacing = Gaps.Tight, Margin = new Thickness(Gaps.Normal, 0, Gaps.Tight, 0), Children = { project, version, missing } };
        DockPanel.SetDock(tags, Dock.Right);
        DockPanel item = new() { Children = { tags, name } };
        return item.Showing<JdkRow>(row =>
        {
            name.Text = row.Name;
            project.IsVisible = row.Name == ProjectJdkName();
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
        IReadOnlyList<string> users = JdkEnvironment.Current.Registry.Users(row.Name, JdkEnvironment.Current.Choices);
        StackPanel usedBy = new() { Orientation = Orientation.Horizontal, Spacing = Gaps.Normal, Children = { Words(users.Count > 0 ? string.Join(", ", users) : "No project on this machine") } };
        if (row.Name == ProjectJdkName())
        {
            usedBy.Children.Add(FactTag("this project's JDK"));
        }
        if (string.Equals(row.Name, JdkEnvironment.Current.Registry.ToolingName, StringComparison.OrdinalIgnoreCase))
        {
            usedBy.Children.Add(FactTag("Wayfarer runs on it"));
        }
        detail.Children.Add(FormRows.Of("Used by", usedBy));
        Button remove = new() { Content = "Remove…", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, Gaps.Wide, 0, 0) };
        remove.Click += (_, _) => UnawaitedWork.Observe(RemoveJdkAsync());
        detail.Children.Add(FormRows.Of(null, remove));
        return detail;
    }

    private static TextBlock Words(string text) => new() { Text = text, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };

    private static string OriginWords(JdkOrigin origin) => origin switch
    {
        JdkOrigin.Added => "Added from disk",
        JdkOrigin.Downloaded => "Downloaded by Wayfarer",
        JdkOrigin.IntelliJ => "IntelliJ IDEA's JDK table",
        _ => "Found in an install folder",
    };

    public void UseForTools(Jdk jdk)
    {
        if (jdk.Feature < JdkEnvironment.Minimum)
        {
            throw new ArgumentException($"Wayfarer's tools need Java {JdkEnvironment.Minimum} or later; {jdk.Name} is Java {jdk.Feature}.");
        }
        JdkEnvironment.Current.Registry.ToolingName = (jdk.Origin == JdkOrigin.Detected ? JdkEnvironment.Current.Registry.Add(jdk.Home) : jdk).Name;
        ShowPage();
    }

    /// <summary>Asked before a JDK is renamed, removed or located, by its name: what notes the builds that use it, run once that is done. Null where nothing is linked: the folder is imported
    /// again then, whether it uses the JDK or not.</summary>
    internal Func<string, Action>? JdkUsers { get; init; }

    private Action JdkChanges(string name) => JdkUsers?.Invoke(name) ?? (() => Changed = true);

    public void RenameJdk(string name, string newName)
    {
        Action changed = JdkChanges(name);
        JdkEnvironment.Current.Registry.Rename(name, newName, JdkEnvironment.Current.Choices);
        selectedJdk = newName;
        changed();
        ShowPage();
    }

    /// <summary>Removes a JDK from the table, and its folder when <paramref name="deleteFiles"/> and Wayfarer downloaded
    /// it under <c>~/.jdks</c>.</summary>
    public void RemoveJdk(string name, bool deleteFiles)
    {
        Jdk? jdk = JdkEnvironment.Current.Registry.Named(name);
        Action changed = JdkChanges(name);
        if (!JdkEnvironment.Current.Registry.Remove(name, JdkEnvironment.Current.Choices))
        {
            throw new ArgumentException($"{name} was found where JDKs are installed and is not kept; there is nothing to remove from the table.");
        }
        if (deleteFiles && jdk is not null && JdkRegistry.DeletableFolder(jdk) is { } folder)
        {
            Directory.Delete(folder, recursive: true);
        }
        selectedJdk = null;
        changed();
        ShowPage();
    }

    public void LocateJdk(string name, string home)
    {
        Action changed = JdkChanges(name);
        JdkEnvironment.Current.Registry.Locate(name, home);
        changed();
        ShowPage();
    }

    private async Task RemoveJdkAsync()
    {
        if (selectedJdk is not { } name)
        {
            return;
        }
        Jdk? jdk = JdkEnvironment.Current.Registry.Named(name);
        CheckBox delete = new() { Content = "Also delete its files", IsVisible = jdk is not null && JdkRegistry.DeletableFolder(jdk) is not null };
        IReadOnlyList<string> users = JdkEnvironment.Current.Registry.Users(name, JdkEnvironment.Current.Choices);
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
                selectedJdk = JdkEnvironment.Current.Registry.Add(home).Name;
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
