using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using WayfarerWanderer.App.Shell;

namespace WayfarerWanderer.App.Fxml;

/// <summary>The designer's Inspector: the chosen element's properties on three tabs (Properties, Layout, Events) as the
/// catalog offers them for its class and its parent's (<see cref="FxmlCatalog.PropertiesOf"/>), each a field showing the
/// attribute as written. A typed field is taken on Enter or as it loses the keys (Escape puts it back); a chosen one at
/// once. An empty value removes the attribute. Every change goes to the text as one undo step (<see cref="Edited"/>).</summary>
public sealed class FxmlInspector : DockPanel
{
    private readonly TextBlock subject = new() { Classes = { StyleClasses.Caption, StyleClasses.Muted }, VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel sheet = new() { Spacing = Gaps.Tight, Margin = new Thickness(Gaps.Normal) };
    private readonly TextBlock empty = new()
    {
        Text = "Choose an element on the canvas or in the tree to see its properties.",
        Classes = { StyleClasses.Muted },
        TextWrapping = Avalonia.Media.TextWrapping.Wrap,
        Margin = new Thickness(Gaps.Wide),
    };
    private readonly Dictionary<string, Control> fields = [];
    private FxmlDocumentModel? model;
    private FxmlNode? node;
    private string? controller;
    private string shownKey = string.Empty;
    private bool setting;

    public FxmlInspector()
    {
        Border head = FxmlDesignerView.Header("Inspector", null);
        if (head.Child is Grid grid)
        {
            Grid.SetColumn(subject, 1);
            grid.Children.Add(subject);
        }
        Tabs.Add(FxmlInspectorTab.Properties, "Properties", "InspectorProperties");
        Tabs.Add(FxmlInspectorTab.Layout, "Layout", "InspectorLayout");
        Tabs.Add(FxmlInspectorTab.Events, "Events", "InspectorEvents");
        Tabs.Choice = FxmlInspectorTab.Properties;
        Tabs.Margin = new Thickness(Gaps.Normal, Gaps.Small);
        Tabs.Chosen += (_, _) => Show(model, node, controller);
        Tabs[DockProperty] = Dock.Top;
        FormRows.Scope(sheet);
        Children.Add(head);
        Children.Add(Tabs);
        Children.Add(new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = new StackPanel { Children = { empty, sheet } },
        });
        Show(null, null, null);
    }

    /// <summary>The tabs: Properties, Layout, Events.</summary>
    public Segments<FxmlInspectorTab> Tabs { get; } = new();

    /// <summary>The element shown, or null.</summary>
    public FxmlNode? Node => node;

    /// <summary>A property changed: the element, the attribute (or <see cref="FxmlTextEdits.Padding"/>) and its new value,
    /// empty to remove it.</summary>
    public event EventHandler<(FxmlNode Node, string Name, string Value)>? Edited;

    /// <summary>The names of the properties the shown tab offers, in order.</summary>
    public IReadOnlyList<string> FieldNames => [.. fields.Keys];

    /// <summary>A property's field on the shown tab (a text box, or a drop-down of its values), or null.</summary>
    public Control? Field(string name) => fields.GetValueOrDefault(name);

    /// <summary>Shows an element's properties on the chosen tab (none for null), the controller's class named over its
    /// events. The same element's fields keep the keys, only the values not being typed are refreshed.</summary>
    public void Show(FxmlDocumentModel? read, FxmlNode? shown, string? controllerClass)
    {
        // Another element chosen while a field is being typed in: what was typed is the element it was typed for, taken
        // once this one shows (not by the field's own blur, which would give it to the element shown by then).
        bool other = node is not null && model is not null && !SameElement(model, node, read, shown);
        if (other && fields.FirstOrDefault(f => f.Value is TextBox { IsKeyboardFocusWithin: true }) is { Value: TextBox typing } pending
            && Taken(model!, node!, pending.Key, typing.Text ?? string.Empty) is { } typed)
        {
            (FxmlNode was, string name) = (node!, pending.Key);
            UiThread.Post(() => Edited?.Invoke(this, (was, name, typed)));
        }
        model = read;
        node = shown;
        controller = controllerClass;
        subject.Text = shown?.Label ?? string.Empty;
        empty.IsVisible = shown is null;
        sheet.IsVisible = shown is not null;
        if (shown is null || read is null)
        {
            sheet.Children.Clear();
            fields.Clear();
            shownKey = string.Empty;
            return;
        }
        FxmlInspectorTab tab = Tabs.Choice;
        List<FxmlProperty> properties = [.. FxmlCatalog.PropertiesOf(shown.ClassName, shown.Parent?.ClassName).Where(p => p.Tab == tab)];
        string key = $"{tab}|{shown.ClassName}|{shown.Parent?.ClassName}|{controllerClass}";
        setting = true;
        try
        {
            if (key != shownKey)
            {
                // Rebuilt for another element, a typed field's blur takes nothing: its text was taken above for its own
                // element. Rebuilt for the same one (another tab), the blur takes it as usual.
                setting = other;
                Build(properties, controllerClass);
                shownKey = key;
                setting = true;
            }
            foreach (FxmlProperty property in properties)
            {
                string value = ValueOf(read, shown, property.Name);
                switch (fields[property.Name])
                {
                    case TextBox box when (other || !box.IsKeyboardFocusWithin) && box.Text != value:
                        box.Text = value;
                        break;
                    case FormDropDown choice:
                        choice.SelectedItem = choice.Items.Cast<string>().Contains(value) ? value : string.Empty;
                        break;
                }
            }
        }
        finally
        {
            setting = false;
        }
    }

    /// <summary>Takes a field's value as typed: for tests, as Enter does.</summary>
    public void Commit(string name)
    {
        if (fields.GetValueOrDefault(name) is TextBox box)
        {
            Take(name, box.Text ?? string.Empty);
        }
    }

    private static string ValueOf(FxmlDocumentModel read, FxmlNode shown, string name) =>
        name == FxmlTextEdits.Padding ? FxmlTextEdits.PaddingOf(read, shown) : shown.Attribute(name) ?? string.Empty;

    private void Build(IReadOnlyList<FxmlProperty> properties, string? controllerClass)
    {
        sheet.Children.Clear();
        fields.Clear();
        string? section = null;
        foreach (FxmlProperty property in properties)
        {
            if (property.Section != section)
            {
                section = property.Section;
                string heading = property.IsEvent && controllerClass is { Length: > 0 } named ? $"{section} · {named}" : section;
                sheet.Children.Add(new TextBlock
                {
                    Text = heading.ToUpperInvariant(),
                    Classes = { StyleClasses.Caption, StyleClasses.Muted },
                    Margin = new Thickness(0, sheet.Children.Count == 0 ? 0 : Gaps.Normal, 0, 0),
                });
            }
            Control field = property.Choices is { } choices ? Choice(property, choices) : Typed(property);
            AutomationProperties.SetName(field, property.Name);
            fields[property.Name] = field;
            sheet.Children.Add(FormRows.Of(property.Name, field));
        }
    }

    private TextBox Typed(FxmlProperty property)
    {
        TextBox box = new() { Classes = { StyleClasses.Code }, MinWidth = 120 };
        if (property.IsEvent)
        {
            box.PlaceholderText = "#handlerName";
        }
        else if (property.Name == FxmlTextEdits.Padding)
        {
            box.PlaceholderText = "12 or 16 18 18 18";
        }
        box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                Take(property.Name, box.Text ?? string.Empty);
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                box.Text = model is not null && node is not null ? ValueOf(model, node, property.Name) : string.Empty;
                e.Handled = true;
            }
        };
        box.LostFocus += (_, _) => Take(property.Name, box.Text ?? string.Empty);
        return box;
    }

    private FormDropDown Choice(FxmlProperty property, IReadOnlyList<string> choices)
    {
        FormDropDown choice = new() { ItemsSource = (string[])[string.Empty, .. choices], SelectedItem = string.Empty, MinWidth = 120 };
        choice.SelectionChanged += (_, _) =>
        {
            if (!setting && choice.SelectedItem is string value)
            {
                Take(property.Name, value);
            }
        };
        return choice;
    }

    /// <summary>A field's value taken: sent where it differs from the text's (an event's handler named with its <c>#</c>).</summary>
    private void Take(string name, string typed)
    {
        if (setting || node is null || model is null || Taken(model, node, name, typed) is not { } value)
        {
            return;
        }
        Edited?.Invoke(this, (node, name, value));
    }

    /// <summary>What a field's text sets an element's property to, or null where it leaves it as it is. Text left as the
    /// field showed it changes nothing; free text (<c>text</c>, <c>promptText</c>) keeps its spaces, the rest is trimmed,
    /// and an event's handler is named with its <c>#</c>.</summary>
    private static string? Taken(FxmlDocumentModel read, FxmlNode of, string name, string typed)
    {
        string now = ValueOf(read, of, name);
        if (typed == now)
        {
            return null;
        }
        string value = name is "text" or "promptText" ? typed : typed.Trim();
        if (FxmlCatalog.PropertiesOf(of.ClassName, of.Parent?.ClassName).FirstOrDefault(p => p.Name == name) is { IsEvent: true } && value.Length > 0 && value[0] is not ('#' or '$'))
        {
            value = "#" + value;
        }
        return value == now ? null : value;
    }

    /// <summary>Whether two reads show the same element: the same object at the same place in the tree, so an edit of
    /// its attributes (or an import added above it) keeps it the same.</summary>
    private static bool SameElement(FxmlDocumentModel was, FxmlNode before, FxmlDocumentModel? read, FxmlNode? shown)
    {
        if (read is null || shown is null || before.Name != shown.Name)
        {
            return false;
        }
        int at = IndexIn(was, before);
        return at >= 0 && at == IndexIn(read, shown);
    }

    private static int IndexIn(FxmlDocumentModel read, FxmlNode node)
    {
        for (int i = 0; i < read.Nodes.Count; i++)
        {
            if (ReferenceEquals(read.Nodes[i], node))
            {
                return i;
            }
        }
        return -1;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        // A drop-down's own keys stay its own; Enter in a text field never reaches the window's default button.
        if (e.Key == Key.Enter && e.Source is TextBox)
        {
            e.Handled = true;
        }
    }
}
