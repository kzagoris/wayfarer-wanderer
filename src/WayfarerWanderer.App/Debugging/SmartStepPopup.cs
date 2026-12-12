// Smart Step Into's choice: the calls on the stopped line, as IntelliJ offers them.
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Navigation;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App.Debugging;

/// <summary>The calls on the stopped line that Smart Step Into can step into, in call order: Up and Down move,
/// Enter steps into the chosen one, Escape gives up, and a click chooses as Enter.</summary>
public sealed class SmartStepPopup : UserControl, IAnswers<JvmStepInTarget?>
{
    private readonly ListBox list = new()
    {
        MaxHeight = 260,
        [Avalonia.Automation.AutomationProperties.NameProperty] = "Smart Step Into targets",
    };

    public event EventHandler<JvmStepInTarget?>? Done;

    internal SmartStepPopup(IReadOnlyList<JvmStepInTarget> targets)
    {
        Targets = targets;
        Width = PopupFrame.Medium;
        Focusable = true;
        list.ItemsSource = targets;
        list.ItemTemplate = new FuncDataTemplate<JvmStepInTarget>((target, _) => new TextBlock
        {
            Text = target?.Label,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        });
        list.SelectedIndex = targets.Count > 0 ? 0 : -1;
        list.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(list).Properties.IsLeftButtonPressed) return;
            if ((e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext is JvmStepInTarget target)
            {
                e.Handled = true;
                Done?.Invoke(this, target);
            }
        };
        StackPanel content = new() { Spacing = Gaps.Normal };
        content.Children.Add(new TextBlock { Text = "Smart Step Into", Classes = { StyleClasses.PaneTitle } });
        content.Children.Add(list);
        content.Children.Add(new TextBlock
        {
            Text = "Enter to step into   ·   Esc to cancel",
            Classes = { StyleClasses.Muted },
            FontSize = 11,
        });
        Content = new Border { Classes = { StyleClasses.Popup }, Padding = PopupFrame.Inset, Child = content };
        AddHandler(KeyDownEvent, (_, e) =>
        {
            switch (e.Key)
            {
                case Key.Down: Move(1); break;
                case Key.Up: Move(-1); break;
                case Key.Enter: ChooseSelected(); break;
                case Key.Escape: Done?.Invoke(this, null); break;
                default: return;
            }
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
    }

    /// <summary>The calls offered, in call order.</summary>
    internal IReadOnlyList<JvmStepInTarget> Targets { get; }

    /// <summary>The target the keys and clicks choose: for tests.</summary>
    internal JvmStepInTarget? SelectedTarget => list.SelectedItem as JvmStepInTarget;

    /// <summary>The list of targets: for tests.</summary>
    internal ListBox TargetList => list;

    /// <summary>Steps into the chosen target: what Enter runs.</summary>
    internal void ChooseSelected() => Done?.Invoke(this, SelectedTarget);

    private void Move(int by)
    {
        if (Targets.Count == 0) return;
        int at = list.SelectedIndex + by;
        list.SelectedIndex = (at + Targets.Count) % Targets.Count;
    }
}
