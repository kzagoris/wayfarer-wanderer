using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using WayfarerWanderer.App.Shell;

namespace WayfarerWanderer.App.Forms;

/// <summary>What Create Listener closes with: the listener, the methods to implement, and whether a lambda stands for a
/// one-method listener.</summary>
public sealed record FormListenerChoice(FormListener Listener, IReadOnlyList<string> Methods, bool Lambda);

/// <summary>Create Listener, as IntelliJ's GUI Designer asks it in two steps, on one page: the listener, from those the
/// component's class takes (<see cref="FormBoundClass.ListenersOf"/>, ActionListener chosen where it is one), then the
/// methods to implement. A listener with an adapter (MouseListener's MouseAdapter) implements the methods ticked, the
/// first ticked to start; one without implements them all. A one-method listener can be written as a lambda
/// (<c>e -> { … }</c>), as L12's solutions are. Closes with the choice, or null.</summary>
public sealed class FormListenerDialog : IdeWindow
{
    private readonly StackPanel methods = new() { Spacing = Gaps.Tight };
    private readonly Button create = DialogFooter.Default("Create");

    /// <param name="component">The component it is for, as the tree labels it (<c>JButton runMe</c>).</param>
    /// <param name="listeners">The listeners its class takes.</param>
    public FormListenerDialog(string component, IReadOnlyList<FormListener> listeners)
    {
        ArgumentNullException.ThrowIfNull(listeners);
        Listeners = new ListBox
        {
            Classes = { StyleClasses.Tree },
            ItemsSource = listeners,
            Height = 8 * ListRow.Height,
        };
        AutomationProperties.SetName(Listeners, "Listener");
        Listeners.SelectionChanged += (_, _) => ShowMethods();
        Listeners.DoubleTapped += (_, _) => Submit();
        Lambda.IsCheckedChanged += (_, _) => ShowMethods();
        create.Click += (_, _) => Submit();
        Border box = new() { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Child = Listeners };
        box.Bind(Border.BorderBrushProperty, box.GetResourceObservable(TokenKeys.Divider));
        StackPanel page = new()
        {
            Spacing = Gaps.Normal,
            Children =
            {
                new TextBlock { Classes = { StyleClasses.Muted }, Text = $"The code goes in the bound class's constructor, through {component}'s field.", TextWrapping = TextWrapping.Wrap },
                new TextBlock { Text = "Listener" },
                box,
                new TextBlock { Text = "Methods to implement" },
                methods,
                Lambda,
            },
        };
        DialogFooter.Question(this, $"Create Listener for {component}", [page], DialogFooter.Of(create, DialogFooter.Cancel(() => Close(null))));
        Width = 460;
        Listeners.SelectedItem = listeners.FirstOrDefault(l => l.Name == "ActionListener") ?? listeners.FirstOrDefault();
        Opened += (_, _) => Listeners.Focus();
        ShowMethods();
    }

    /// <summary>The listeners offered.</summary>
    public ListBox Listeners { get; }

    /// <summary>Use a lambda, for a one-method listener.</summary>
    public CheckBox Lambda { get; } = new() { Content = "Use a lambda (e -> { … })" };

    /// <summary>The method boxes shown for the listener chosen.</summary>
    public IReadOnlyList<CheckBox> MethodBoxes => [.. methods.Children.OfType<CheckBox>()];

    /// <summary>What is chosen, as it stands; null where no listener is.</summary>
    public FormListenerChoice? Chosen => Listeners.SelectedItem is FormListener listener
        ? new FormListenerChoice(listener, [.. MethodBoxes.Where(b => b.IsChecked == true).Select(b => (string)b.Tag!)], Lambda.IsChecked == true && listener.TakesLambda)
        : null;

    /// <summary>Create: closes with the choice where a listener and a method are chosen.</summary>
    public void Submit()
    {
        if (Chosen is { Methods.Count: > 0 } chosen)
        {
            Close(chosen);
        }
    }

    private void ShowMethods()
    {
        methods.Children.Clear();
        if (Listeners.SelectedItem is not FormListener listener)
        {
            create.IsEnabled = false;
            Lambda.IsVisible = false;
            return;
        }
        Lambda.IsVisible = listener.TakesLambda;
        // Without an adapter every method is implemented; a lambda is its one method.
        bool all = listener.Adapter is null || (Lambda.IsChecked == true && listener.TakesLambda);
        for (int i = 0; i < listener.Methods.Count; i++)
        {
            FormListenerMethod method = listener.Methods[i];
            CheckBox box = new()
            {
                Content = new TextBlock { Text = $"{method.Name}({Fxml.FxmlControllerBridge.Simple(method.EventType)} e)", Classes = { StyleClasses.Code } },
                Tag = method.Name,
                IsChecked = all || i == 0,
                IsEnabled = !all,
            };
            box.IsCheckedChanged += (_, _) => create.IsEnabled = MethodBoxes.Any(b => b.IsChecked == true);
            methods.Children.Add(box);
        }
        create.IsEnabled = true;
    }
}
