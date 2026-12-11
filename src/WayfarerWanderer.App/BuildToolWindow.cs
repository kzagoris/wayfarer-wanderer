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

    /// <summary>The filter over the output, which Find gives the keys.</summary>
    public TextBox Filter { get; } = SearchBox.Finding("Filter output");

    /// <summary>The lines the filter lets through, as the list shows them.</summary>
    public IReadOnlyList<string> Shown => rows.Shown;

    /// <summary>The most build output lines kept: a build writing without pause lets its oldest go a sixteenth of this
    /// many at a time, now and then, never at every line, whose every row on screen a cut at the top moves and so draws
    /// again (upstream's <c>OutputView.Trim</c>).</summary>
    public const int MostLines = 10000;

    public ObservableCollection<string> Output { get; } = [];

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
        Content = new DockPanel { Children = { FilterBar.Of(null, Filter), lines } };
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
            List<string> kept = [.. Output.Skip(drop)];
            Output.Clear();
            foreach (string keptLine in kept)
            {
                Output.Add(keptLine);
            }
        }
        if (rows.Shown.Count > 0)
        {
            lines.ScrollIntoView(rows.Shown.Count - 1);
        }
    }
}
