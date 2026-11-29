using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Passenger.Core;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App;

/// <summary>What Add Library from Maven closes with: the coordinates, whether what they depend on comes too, and whether
/// their sources and Javadoc were fetched and are listed with them.</summary>
public sealed record MavenChoice(string Coordinates, bool Transitive, bool Sources, bool Javadoc);

/// <summary>
/// Add Library from Maven, as IntelliJ's Download Library from Maven Repository with the versions apart: words typed are
/// searched on Maven Central as they change, each artifact found a row with its newest version; the chosen one's versions
/// in a box beside; tick boxes for what it depends on, its sources and its Javadoc; and a line saying what Add does.
/// Coordinates typed whole (<c>group:artifact:version</c>) are added as they are, for a machine Maven Central's search
/// can't reach. Sources and Javadoc are fetched into the local repository before it closes.
/// </summary>
public sealed class MavenLibraryDialog : IdeWindow
{
    private readonly MavenCentral central;
    private readonly string where;
    private readonly TextBox search = new() { Classes = { StyleClasses.Form }, PlaceholderText = "Words of its name, or group:artifact:version",
        [Avalonia.Automation.AutomationProperties.NameProperty] = "Search Maven Central" };
    private readonly ListBox results = new() { Classes = { StyleClasses.Tree }, Height = 6 * ListRow.Height + 2 * Gaps.Tight,
        [Avalonia.Automation.AutomationProperties.NameProperty] = "Artifacts found" };
    private readonly ComboBox version = new() { Classes = { StyleClasses.Form }, MinWidth = 160, HorizontalAlignment = HorizontalAlignment.Left,
        [Avalonia.Automation.AutomationProperties.NameProperty] = "Version" };
    private readonly CheckBox transitive = new() { Content = "Also add what it depends on", IsChecked = true };
    private readonly CheckBox sources = new() { Content = "Download its sources", IsChecked = true };
    private readonly CheckBox javadoc = new() { Content = "Download its Javadoc" };
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, Classes = { StyleClasses.Muted }, IsVisible = false };
    private readonly TextBlock summary = FormRows.Note();
    private readonly TextBlock problem = new() { TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private readonly ProgressBar bar = new() { IsIndeterminate = true, Height = 4, MinHeight = 4, IsVisible = false };
    private readonly Button add = DialogFooter.Default("Add");
    private readonly DispatcherTimer typing = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private int asked;
    private CancellationTokenSource? fetching;

    /// <param name="central">Maven Central, as the dialog asks it.</param>
    /// <param name="where">Where Add puts the library, for the line saying what it does: "to the project, then asks which
    /// modules use it", "to the project and to app".</param>
    public MavenLibraryDialog(MavenCentral central, string where)
    {
        this.central = central;
        this.where = where;
        add.IsEnabled = false;
        add.Click += (_, _) => UnawaitedWork.Observe(AddAsync());
        Button cancel = DialogFooter.Cancel(() =>
        {
            if (fetching is { } running)
            {
                running.Cancel();
            }
            else
            {
                Close(null);
            }
        });
        problem.Bind(TextBlock.ForegroundProperty, problem.GetResourceObservable(TokenKeys.Error));
        status.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBlock.TextProperty)
            {
                status.IsVisible = !string.IsNullOrEmpty(status.Text);
            }
        };
        ColumnTitles titles = ColumnTitles.Of("*,*,90", ["Artifact", "Group", "Latest"], ColumnTitles.OverList);
        ReusedRows.Use(results, () =>
        {
            TextBlock artifact = Cell();
            TextBlock group = Cell(muted: true);
            TextBlock latest = Cell();
            return titles.Row(artifact, group, latest).Showing<MavenArtifact>(found =>
            {
                artifact.Text = found.Artifact;
                group.Text = found.Group;
                latest.Text = found.Latest;
                ToolTip.SetTip(artifact, found.Coordinates(found.Latest));
            });
        });
        Border list = new() { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Child = new DockPanel { Children = { titles, results } } };
        list.Bind(Border.BorderBrushProperty, list.GetResourceObservable(TokenKeys.Divider));
        search.TextChanged += (_, _) =>
        {
            typing.Stop();
            typing.Start();
            Summarise();
        };
        search.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Down && results.ItemCount > 0)
            {
                results.SelectedIndex = Math.Max(0, results.SelectedIndex);
                results.ContainerFromIndex(results.SelectedIndex)?.Focus();
                e.Handled = true;
            }
        };
        typing.Tick += (_, _) =>
        {
            typing.Stop();
            UnawaitedWork.Observe(SearchAsync());
        };
        results.SelectionChanged += (_, _) => UnawaitedWork.Observe(VersionsAsync());
        version.SelectionChanged += (_, _) => Summarise();
        StackPanel form = new()
        {
            Spacing = Gaps.Normal,
            Children =
            {
                FormRows.Of("Search", search),
                status,
                list,
                FormRows.Of("Version", version),
                FormRows.Of(null, new StackPanel { Spacing = Gaps.Tight, Children = { transitive, sources, javadoc } }),
                summary,
                bar,
                problem,
            },
        };
        FormRows.Scope(form);
        DialogFooter.Question(this, "Add Library from Maven", [form], DialogFooter.Of(add, cancel));
        Width = 640;
        Summarise();
        Opened += (_, _) => search.Focus();
    }

    /// <summary>The coordinates Add would add: the chosen artifact at the chosen version, else coordinates typed whole.</summary>
    public string? Coordinates =>
        results.SelectedItem is MavenArtifact found && version.SelectedItem is string chosen ? found.Coordinates(chosen)
        : Whole(search.Text) is { } typed ? typed
        : null;

    private static string? Whole(string? text) =>
        text?.Trim().Split(':') is { Length: 3 } parts && parts.All(part => part.Length > 0 && !part.Contains(' ', StringComparison.Ordinal)) ? string.Join(':', parts) : null;

    private void Summarise()
    {
        string? coordinates = Coordinates;
        add.IsEnabled = coordinates is not null && fetching is null;
        summary.Text = coordinates is null ? "Search, then choose an artifact." : $"Adds {coordinates} {where}.";
    }

    private async Task SearchAsync()
    {
        string words = search.Text?.Trim() ?? string.Empty;
        int ask = ++asked;
        if (words.Length < 2)
        {
            results.ItemsSource = null;
            status.Text = string.Empty;
            Summarise();
            return;
        }
        status.Text = "Searching Maven Central…";
        try
        {
            using CancellationTokenSource slow = new(TimeSpan.FromSeconds(20));
            IReadOnlyList<MavenArtifact> found = await central.SearchAsync(Whole(words) is { } whole ? string.Join(':', whole.Split(':')[..2]) : words, cancellation: slow.Token);
            if (ask != asked)
            {
                return;
            }
            results.ItemsSource = found;
            status.Text = found.Count == 0 ? $"Maven Central has nothing for “{words}”." : string.Empty;
            if (found.Count > 0)
            {
                results.SelectedIndex = 0;
            }
        }
        catch (Exception failed) when (failed is MavenSearchFailed or OperationCanceledException && ask == asked)
        {
            results.ItemsSource = null;
            status.Text = (failed is MavenSearchFailed ? failed.Message : "Maven Central's search did not answer in time.")
                + " Type the coordinates whole (group:artifact:version) to add them anyway.";
        }
        Summarise();
    }

    private async Task VersionsAsync()
    {
        if (results.SelectedItem is not MavenArtifact found)
        {
            version.ItemsSource = null;
            Summarise();
            return;
        }
        string wanted = Whole(search.Text) is { } whole && whole.StartsWith($"{found.Group}:{found.Artifact}:", StringComparison.Ordinal) ? whole.Split(':')[2] : found.Latest;
        version.ItemsSource = (List<string>)[wanted];
        version.SelectedItem = wanted;
        Summarise();
        int ask = asked;
        try
        {
            using CancellationTokenSource slow = new(TimeSpan.FromSeconds(20));
            IReadOnlyList<string> versions = await central.VersionsAsync(found.Group, found.Artifact, cancellation: slow.Token);
            if (ask != asked || !ReferenceEquals(results.SelectedItem, found) || versions.Count == 0)
            {
                return;
            }
            List<string> offered = [.. versions];
            if (!offered.Contains(wanted))
            {
                offered.Insert(0, wanted);
            }
            string? chosen = version.SelectedItem as string;
            version.ItemsSource = offered;
            version.SelectedItem = chosen ?? wanted;
        }
        catch (Exception failed) when (failed is MavenSearchFailed or OperationCanceledException)
        {
            // The newest version stays the only one offered.
        }
    }

    private async Task AddAsync()
    {
        if (Coordinates is not { } coordinates)
        {
            return;
        }
        bool withSources = sources.IsChecked == true;
        bool withJavadoc = javadoc.IsChecked == true;
        if (withSources || withJavadoc)
        {
            fetching = new CancellationTokenSource();
            Summarise();
            problem.IsVisible = false;
            bar.IsVisible = true;
            string local = MavenCentral.LocalRepository();
            try
            {
                foreach ((bool wanted, string classifier, CheckBox box) in new (bool, string, CheckBox)[] { (withSources, "sources", sources), (withJavadoc, "javadoc", javadoc) })
                {
                    if (!wanted)
                    {
                        continue;
                    }
                    status.Text = $"Downloading the {classifier} of {coordinates}…";
                    try
                    {
                        await central.FetchAsync(coordinates, classifier, local, fetching.Token);
                    }
                    catch (MavenSearchFailed missing)
                    {
                        problem.Text = $"{missing.Message} Untick “{box.Content}” to add it without.";
                        problem.IsVisible = true;
                        return;
                    }
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
            finally
            {
                fetching.Dispose();
                fetching = null;
                bar.IsVisible = false;
                status.Text = string.Empty;
                Summarise();
            }
        }
        Close(new MavenChoice(coordinates, transitive.IsChecked == true, withSources, withJavadoc));
    }

    private static TextBlock Cell(bool muted = false)
    {
        TextBlock cell = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(Gaps.Normal, 0), TextTrimming = TextTrimming.CharacterEllipsis };
        if (muted)
        {
            cell.Classes.Add(StyleClasses.Muted);
        }
        return cell;
    }
}
