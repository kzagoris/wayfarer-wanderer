using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Styling;
using Passenger.Editor;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.ToolWindows;
using System.Collections.ObjectModel;

namespace WayfarerWanderer.App;

/// <summary>The Build tool window: the build's output, a line naming a source file and line going there on Enter or a
/// double-click, narrowed by its filter.</summary>
public sealed class BuildToolWindow : UserControl
{
    private readonly ListBox lines;
    private readonly FilteredRows<string> rows = new(line => line);
    private readonly EmptyState empty = new("No build output yet");

    /// <summary>The filter over the output, which Find gives the keys.</summary>
    public TextBox Filter { get; } = SearchBox.Finding("Filter output");

    /// <summary>The lines the filter lets through, as the list shows them.</summary>
    public IReadOnlyList<string> Shown => rows.Shown;

    /// <summary>The most build output lines kept: a build writing without pause lets its oldest go a sixteenth of this
    /// many at a time, now and then, never at every line, whose every row on screen a cut at the top moves and so draws
    /// again (upstream's <c>OutputView.Trim</c>).</summary>
    public const int MostLines = 10000;

    public ObservableCollection<string> Output { get; } = new TrimmingOutput();

    /// <summary>The output lines, trimmed from the front whole: removing a prefix raises one reset, not a removal and
    /// an adding back per kept line (thousands of notifications, and the selection lost with them).</summary>
    private sealed class TrimmingOutput : ObservableCollection<string>
    {
        /// <summary>Drops the first <paramref name="count"/> lines as one change of the whole list.</summary>
        public void RemovePrefix(int count)
        {
            if (count <= 0 || Count == 0)
            {
                return;
            }
            CheckReentrancy();
            for (int i = 0, drop = Math.Min(count, Count); i < drop; i++)
            {
                Items.RemoveAt(0);
            }
            OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
            OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
            OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
        }
    }

    /// <summary>Raised when the user activates a build output line that names a source file and line (Enter or double-click).</summary>
    internal event EventHandler<OutputDiagnostics.SourceLocation>? LocationChosen;

    public BuildToolWindow()
    {
        lines = new ListBox { [Avalonia.Automation.AutomationProperties.NameProperty] = "Build output" };
        lines.Styles.Add(new Style(selector => selector.OfType<ListBoxItem>())
        {
            Setters =
            {
                new Setter(MinHeightProperty, 0d),
                new Setter(PaddingProperty, new Thickness(Gaps.Small, Gaps.Hair)),
            },
        });
        lines.ItemTemplate = new FuncDataTemplate<string>((line, _) =>
        {
            TextBlock row = new() { Text = line };
            if (OutputDiagnostics.Colour(line) is { } key)
            {
                row.Bind(TextBlock.ForegroundProperty, row.GetResourceObservable(key));
            }
            return row;
        });
        lines.DoubleTapped += (_, _) => ActivateSelected();
        lines.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && ActivateSelected())
            {
                e.Handled = true;
            }
        };
        // The build's output in the code font in force, as the editor shows code, following each change in Settings.
        CodeFonts.Follow(lines, FontFamilyProperty);
        ConsoleText.FollowSize(lines, FontSizeProperty);
        rows.Follow(Output);
        rows.Over(Filter, lines, () => ActivateSelected());
        empty.Offer(AppActions.Build, "Build");
        empty.ActionRequested += (_, action) => ActionRequested?.Invoke(this, action);
        Output.CollectionChanged += (_, _) => empty.IsVisible = Output.Count == 0;
        Content = new DockPanel { Children = { FilterBar.Of(null, Filter), new Panel { Children = { lines, empty } } } };
    }

    /// <summary>What the window says while it holds no output, or null while it does.</summary>
    public string? Placeholder => empty.IsVisible ? empty.Text : null;

    /// <summary>The action its empty state's link asks the window for (Build, while no output).</summary>
    public event EventHandler<string>? ActionRequested;

    /// <summary>Raised by the strip's Manage…, for the page of the linked builds.</summary>
    internal event EventHandler? ManageRequested;

    /// <summary>Shows how the builds of the open folder stand above the output, for as long as one is linked; null with no folder open.</summary>
    internal void Follow(LinkedBuildsState? builds)
    {
        if (following is not null) following.Changed -= ShowStrip;
        following = builds;
        if (builds is not null) builds.Changed += ShowStrip;
        Take(null);
        ShowStrip();
    }

    private LinkedBuildsState? following;
    private BuildStrip? strip;

    private void ShowStrip()
    {
        if (following is not { HasLinks: true } builds)
        {
            Take(null);
            return;
        }
        if (strip is null) Take(new BuildStrip(builds, () => ManageRequested?.Invoke(this, EventArgs.Empty)));
        strip!.Show();
    }

    private void Take(BuildStrip? next)
    {
        if (strip == next) return;
        Controls parts = ((DockPanel)Content!).Children;
        if (strip is not null) parts.Remove(strip);
        strip = next;
        if (next is not null) parts.Insert(0, next);
    }

    public bool ActivateSelected()
    {
        if (lines.SelectedItem is not string line || OutputDiagnostics.Location(line) is not { } location)
        {
            return false;
        }
        LocationChosen?.Invoke(this, location);
        return true;
    }

    public void Reset()
    {
        Output.Clear();
    }

    public void AppendError(string message) => Append($"Error: {message}");

    public void Append(string line)
    {
        foreach (string part in line.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            Output.Add(OutputDiagnostics.BuildText(part));
        }
        if (Output.Count > MostLines)
        {
            int drop = Output.Count - (MostLines - (MostLines / 16));
            // The selected line survives or goes with the prefix, said by keeping it where it stands.
            string? selected = lines.SelectedItem as string;
            ((TrimmingOutput)Output).RemovePrefix(drop);
            if (selected is not null && rows.Shown.Contains(selected))
            {
                lines.SelectedItem = selected;
            }
        }
        if (rows.Shown.Count > 0)
        {
            lines.ScrollIntoView(rows.Shown.Count - 1);
        }
    }
}
