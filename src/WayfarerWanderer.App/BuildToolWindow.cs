using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Styling;
using Passenger.Editor;
using WayfarerWanderer.App.Shell;
using System.Collections.ObjectModel;

namespace WayfarerWanderer.App;

public sealed class BuildToolWindow : UserControl
{
    private readonly ListBox lines;

    public ObservableCollection<string> Output { get; } = [];

    public BuildToolWindow()
    {
        lines = new ListBox { ItemsSource = Output, [Avalonia.Automation.AutomationProperties.NameProperty] = "Build output" };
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
        // The build's output in the code font in force, as the editor shows code, following each change in Settings.
        CodeFonts.Follow(lines, FontFamilyProperty);
        Content = lines;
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
        if (Output.Count > 0)
        {
            lines.ScrollIntoView(Output.Count - 1);
        }
    }
}
