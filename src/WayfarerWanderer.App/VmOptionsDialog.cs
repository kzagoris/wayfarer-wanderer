using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App;

/// <summary>A run configuration's VM options, one a line in a code-font editor, with the common flags a click away and
/// Clear at the footer's left; closes with them as one line (<see cref="VmOptionsLine"/>), or null on Cancel.</summary>
public sealed class VmOptionsDialog : IdeWindow
{
    /// <summary>The flags offered under the editor, each added on its own line unless it is there already.</summary>
    public static readonly IReadOnlyList<string> Common = ["-ea", "-Xmx1g", "--enable-preview", "--enable-native-access=ALL-UNNAMED", "-Dfile.encoding=UTF-8"];

    public VmOptionsDialog(JvmLaunchConfiguration configuration)
    {
        string name = configuration.MainClass[(configuration.MainClass.LastIndexOf('.') + 1)..];
        TextBox box = new()
        {
            Classes = { StyleClasses.Code },
            Text = Lines(configuration.VmOptions),
            AcceptsReturn = true,
            TextWrapping = TextWrapping.NoWrap,
            Height = 120,
            PlaceholderText = "-Xmx512m",
        };
        Avalonia.Automation.AutomationProperties.SetName(box, "VM options, one per line");
        WrapPanel chips = new() { Orientation = Orientation.Horizontal };
        foreach (string flag in Common)
        {
            Button chip = new() { MinHeight = 0, Padding = new Avalonia.Thickness(Gaps.Normal, 2), Content = new TextBlock { Classes = { StyleClasses.Code, StyleClasses.Caption }, Text = "+ " + flag }, Margin = new Avalonia.Thickness(0, 0, Gaps.Tight, Gaps.Tight) };
            chip.Click += (_, _) =>
            {
                List<string> options = [.. VmOptionsLine.Split(box.Text)];
                if (!options.Contains(flag))
                {
                    options.Add(flag);
                    box.Text = Lines(options);
                }
                box.Focus();
                box.CaretIndex = box.Text?.Length ?? 0;
            };
            chips.Children.Add(chip);
        }
        Button clear = new() { Classes = { StyleClasses.Link }, Content = "Clear", VerticalAlignment = VerticalAlignment.Center };
        clear.Click += (_, _) =>
        {
            box.Text = string.Empty;
            box.Focus();
        };
        Button ok = DialogFooter.Default();
        ok.Click += (_, _) => Close(VmOptionsLine.Join(VmOptionsLine.Split(box.Text)));
        DialogFooter.Question(this, "Edit VM Options",
            [
                new TextBlock { Classes = { StyleClasses.Muted }, Text = $"Passed to the JVM when running and debugging {name}. One option per line.", TextWrapping = TextWrapping.Wrap },
                box,
                chips,
            ],
            DialogFooter.Of(ok, DialogFooter.Cancel(() => Close(null))), clear);
        FirstKeys = box;
    }

    /// <summary>The options it opens with go on from their end.</summary>
    protected override void KeysTaken(Control taken)
    {
        if (taken is TextBox box)
        {
            box.CaretIndex = box.Text?.Length ?? 0;
        }
    }

    /// <summary>Options one a line, each quoted as the one-line form would quote it.</summary>
    private static string Lines(IEnumerable<string> options) => string.Join(Environment.NewLine, options.Select(option => VmOptionsLine.Join([option])));
}
