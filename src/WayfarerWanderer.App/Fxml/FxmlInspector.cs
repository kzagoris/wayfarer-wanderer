using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using WayfarerWanderer.App.Designer;
using WayfarerWanderer.App.Shell;

namespace WayfarerWanderer.App.Fxml;

/// <summary>The designer's Inspector: the chosen element's properties on three tabs (Properties, Layout, Events) as the
/// catalog offers them for its class and its parent's (<see cref="FxmlCatalog.PropertiesOf"/>), each a field showing the
/// attribute as written (an empty choice saying JavaFX's value where the catalog knows it). A typed field is taken on
/// Enter or as it loses the keys (Escape puts it back); a chosen one at once. An empty value removes the attribute. Every change goes to the text as one undo step (<see cref="Edited"/>).</summary>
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
    private readonly Dictionary<string, Button> handlerButtons = [];
    private TextBlock? boundBadge;
    private Button? bindButton;
    private FxmlDocumentModel? model;
    private FxmlNode? node;
    private string? controller;
    private string shownKey = string.Empty;
    private bool setting;

    public FxmlInspector()
    {
        Border head = DesignerLayout.Header("Inspector", null);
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

    /// <summary>What the view's controller declares, which the <c>fx:id</c>'s badge and the events' handler buttons show;
    /// null where the view names no <c>fx:controller</c>. Set before <see cref="Show"/>.</summary>
    public FxmlControllerState? Controller { get; set; }

    /// <summary>Bind @FXML clicked: the element whose <c>fx:id</c> to bind as a field of the controller.</summary>
    public event EventHandler<FxmlNode>? BindAsked;

    /// <summary>Whether a class (<c>com.acme.Gauge</c>) is in the project's sources: which of the view's <c>*</c>
    /// imports holds a control the palette does not know, for its field's type.</summary>
    public Func<string, bool>? ClassExists { get; set; }

    /// <summary>Create Handler (or Go to Handler) clicked: the element and the event (<c>onAction</c>) whose handler to
    /// make in the controller, or go to.</summary>
    public event EventHandler<(FxmlNode Node, string Event)>? HandlerAsked;

    /// <summary>The <c>@FXML ✓</c> badge beside the <c>fx:id</c>, shown while the controller binds it; null off the
    /// Properties tab.</summary>
    public TextBlock? BoundBadge => boundBadge;

    /// <summary>Bind @FXML beside the <c>fx:id</c>, shown while the controller does not bind it; null off the Properties tab.</summary>
    public Button? BindButton => bindButton;

    /// <summary>An event's Create Handler (Go to Handler where its handler is there) button, or null.</summary>
    public Button? HandlerButton(string name) => handlerButtons.GetValueOrDefault(name);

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
            handlerButtons.Clear();
            boundBadge = null;
            bindButton = null;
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
                    case TextBox box:
                        bool readOnly = property.Name == FxmlTextEdits.Padding && shown.Attribute(property.Name) is not null;
                        bool refresh = other || readOnly || box.IsReadOnly || !box.IsKeyboardFocusWithin;
                        box.IsReadOnly = readOnly;
                        if (refresh && box.Text != value)
                        {
                            box.Text = value;
                        }
                        break;
                    case FormDropDown choice:
                        choice.SelectedItem = choice.Items.Cast<string>().Contains(value) ? value : string.Empty;
                        break;
                }
            }
            ShowBindings(shown);
        }
        finally
        {
            setting = false;
        }
    }

    /// <summary>The <c>fx:id</c>'s badge or Bind @FXML, and each event's Create Handler or Go to Handler, as the
    /// controller stands: none where the view names no controller, disabled (saying why) where it is not found.</summary>
    private void ShowBindings(FxmlNode shown)
    {
        FxmlControllerState? controller = Controller;
        FxmlJavaController? source = controller?.Source;
        if (boundBadge is not null && bindButton is not null)
        {
            string? id = shown.Id?.Trim();
            bool named = controller is not null && FxmlControllerBridge.IsIdentifier(id);
            JavaMember? field = named && source is not null ? source.Field(id!) : null;
            bool bound = field is { Injectable: true };
            boundBadge.IsVisible = bound;
            ToolTip.SetTip(boundBadge, bound ? $"@FXML {field!.Type} {id} in {controller!.Name}" : null);
            bindButton.IsVisible = named && !bound;
            string? type = model is not null ? FxmlControllerBridge.QualifiedType(model, shown, ClassExists) : null;
            string? whyNot = source is not { BodyOpen: >= 0 } ? controller?.Why ?? $"{controller?.Name} declares no class to add a field to"
                : field is not null && (field.Modifiers.Contains("static") || field.Modifiers.Contains("final")) ? $"{id} is static or final in {controller!.Name}, so FXMLLoader cannot set it"
                : field is null && type is null ? $"Which class {shown.ClassName} makes is not known: import it by name in the view"
                : null;
            bindButton.IsEnabled = whyNot is null;
            ToolTip.SetTip(bindButton, whyNot
                ?? (field is not null ? $"Mark {id} in {controller!.Name} with @FXML" : $"Add @FXML private {FxmlControllerBridge.Simple(type!)} {id}; to {controller!.Name}"));
        }
        foreach ((string name, Button button) in handlerButtons)
        {
            button.IsVisible = controller is not null;
            if (controller is null)
            {
                continue;
            }
            string handler = model is not null ? FxmlControllerBridge.HandlerNameFor(model, shown, name, source) : FxmlControllerBridge.HandlerNameFor(shown, name);
            bool there = source?.Handler(handler) is not null && shown.Attribute(name)?.Trim() is { Length: > 1 } written && written[0] == '#';
            button.Content = there ? "Go to Handler" : "Create Handler";
            button.IsEnabled = source is { BodyOpen: >= 0, BodyClose: >= 0 };
            ToolTip.SetTip(button, !button.IsEnabled ? controller.Why ?? $"{controller.Name} declares no class to add a handler to"
                : there ? $"Go to {handler} in {controller.Name}"
                : $"Add @FXML private void {handler}({FxmlControllerBridge.Simple(FxmlControllerBridge.EventTypeOf(name))} event) to {controller.Name}");
        }
    }

    /// <summary>A field still being typed in taken first, so a button acts on what it shows.</summary>
    private void TakeTyping()
    {
        if (fields.FirstOrDefault(f => f.Value is TextBox { IsKeyboardFocusWithin: true }) is { Value: TextBox typing } pending)
        {
            Take(pending.Key, typing.Text ?? string.Empty);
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
        handlerButtons.Clear();
        boundBadge = null;
        bindButton = null;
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
            Control row = field;
            if (property.Name == "fx:id")
            {
                row = Beside(field, IdBinding());
            }
            else if (property.IsEvent)
            {
                // Under the field: beside it, the narrow Inspector would cut the event's name short.
                Button handler = HandlerButtonFor(property.Name);
                handler.HorizontalAlignment = HorizontalAlignment.Right;
                row = new StackPanel { Spacing = Gaps.Tight, Children = { field, handler } };
            }
            sheet.Children.Add(FormRows.Of(property.Name, row, top: property.IsEvent));
        }
    }

    /// <summary>A field with a control right of it.</summary>
    private static Grid Beside(Control field, Control right)
    {
        Grid both = new() { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = Gaps.Small };
        Grid.SetColumn(right, 1);
        both.Children.Add(field);
        both.Children.Add(right);
        return both;
    }

    /// <summary>The <c>fx:id</c>'s binding: the green <c>@FXML ✓</c> badge, or Bind @FXML.</summary>
    private Panel IdBinding()
    {
        boundBadge = new TextBlock
        {
            Text = "@FXML ✓",
            Classes = { StyleClasses.Caption, StyleClasses.Code },
            VerticalAlignment = VerticalAlignment.Center,
            IsVisible = false,
        };
        boundBadge.Bind(TextBlock.ForegroundProperty, boundBadge.GetResourceObservable(TokenKeys.Vcs_File_Added));
        AutomationProperties.SetName(boundBadge, "Bound with @FXML");
        bindButton = new Button { Content = "Bind @FXML", Classes = { StyleClasses.Caption }, VerticalAlignment = VerticalAlignment.Center, IsVisible = false };
        ToolTip.SetShowOnDisabled(bindButton, true);
        AutomationProperties.SetName(bindButton, "Bind @FXML");
        bindButton.Click += (_, e) =>
        {
            e.Handled = true;
            TakeTyping();
            if (node is { } asked)
            {
                BindAsked?.Invoke(this, asked);
            }
        };
        return new Panel { Children = { boundBadge, bindButton } };
    }

    private Button HandlerButtonFor(string name)
    {
        Button button = new() { Content = "Create Handler", Classes = { StyleClasses.Caption }, VerticalAlignment = VerticalAlignment.Center, IsVisible = false };
        ToolTip.SetShowOnDisabled(button, true);
        AutomationProperties.SetName(button, $"Create Handler for {name}");
        button.Click += (_, e) =>
        {
            e.Handled = true;
            TakeTyping();
            if (node is { } asked)
            {
                HandlerAsked?.Invoke(this, (asked, name));
            }
        };
        handlerButtons[name] = button;
        return button;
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
        if (property.Default is { } given)
        {
            // The empty entry (nothing written) says what JavaFX does then, greyed: a blank visible is true, a blank
            // disable false, which a blank drop-down left to be remembered.
            choice.ItemTemplate = new FuncDataTemplate<string>((value, _) => value is { Length: > 0 }
                ? new TextBlock { Text = value }
                : new TextBlock { Text = DefaultLabel(given), Classes = { StyleClasses.Muted } });
        }
        choice.SelectionChanged += (_, _) =>
        {
            if (!setting && choice.SelectedItem is string value)
            {
                Take(property.Name, value);
            }
        };
        return choice;
    }

    /// <summary>What a choice's empty entry reads where JavaFX's value is known: <c>false (default)</c>.</summary>
    public static string DefaultLabel(string given) => $"{given} (default)";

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
