using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using WayfarerWanderer.App.Designer;
using WayfarerWanderer.App.Shell;

namespace WayfarerWanderer.App.Forms;

/// <summary>A field of the Property editor: its name as the editor shows it (<c>field name</c>, <c>horizontal align</c>,
/// <c>text</c>), the section it sits in, and the values it is chosen from (null for one typed).</summary>
public sealed record FormField(string Name, string Section, IReadOnlyList<string>? Choices = null, bool Lines = false, bool ReadOnly = false);

/// <summary>The form designer's Property editor: the chosen node's fields, curated by its kind and class, as IntelliJ's
/// Property editor groups them. Every component has its field name (<c>binding</c>) and custom create; a container its
/// layout manager, gaps, margins, same sizes and border title; a component in a grid its aligns, size policies, indent
/// and sizes; and a component the properties its class shows (<see cref="FormCatalog.PropertiesOf"/>), a combo box's or
/// list's items one to a line. A typed field is taken on Enter (Ctrl+Enter for the items) or as it loses the keys, and
/// Escape puts it back; a chosen one at once. An empty value removes what it sets. Each change is raised as
/// <see cref="Edited"/>, which the designer makes one undo step. A field name the bound class has no field for says so
/// under it, with Create field (<see cref="FieldAsked"/>).</summary>
public sealed class FormInspector : DockPanel
{
    public const string FieldName = "field name";
    public const string CustomCreate = "custom create";
    public const string BindToClass = "bind to class";
    public const string Layout = "layout manager";
    public const string HGap = "hgap";
    public const string VGap = "vgap";
    public const string Margins = "margins";
    public const string SameSizeHorizontally = "same size horizontally";
    public const string SameSizeVertically = "same size vertically";
    public const string BorderTitle = "border title";
    public const string HorizontalAlign = "horizontal align";
    public const string VerticalAlign = "vertical align";
    public const string HorizontalSizePolicy = "horizontal size policy";
    public const string VerticalSizePolicy = "vertical size policy";
    public const string Indent = "indent";
    public const string MinimumSize = "minimum size";
    public const string PreferredSize = "preferred size";
    public const string MaximumSize = "maximum size";
    public const string Items = "model";

    private static readonly string[] Flags = ["true", "false"];

    private readonly TextBlock subject = new() { Classes = { StyleClasses.Caption, StyleClasses.Muted }, VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel sheet = new() { Spacing = Gaps.Tight, Margin = new Thickness(Gaps.Normal) };
    private readonly TextBlock empty = new()
    {
        Text = "Choose a component in the tree or on the canvas to see its properties.",
        Classes = { StyleClasses.Muted },
        TextWrapping = Avalonia.Media.TextWrapping.Wrap,
        Margin = new Thickness(Gaps.Wide),
    };
    private readonly Dictionary<string, Control> fields = [];
    private readonly TextBlock fieldNoteText = new()
    {
        Classes = { StyleClasses.Caption },
        TextWrapping = Avalonia.Media.TextWrapping.Wrap,
        VerticalAlignment = VerticalAlignment.Center,
    };
    private readonly DockPanel fieldNote;
    private FormNode? node;
    private string shownKey = string.Empty;
    private bool setting;

    public FormInspector()
    {
        Border head = DesignerLayout.Header("Properties", null);
        if (head.Child is Grid grid)
        {
            Grid.SetColumn(subject, 1);
            grid.Children.Add(subject);
        }
        FormRows.Scope(sheet);
        fieldNoteText.Bind(TextBlock.ForegroundProperty, fieldNoteText.GetResourceObservable(TokenKeys.Warning));
        CreateFieldButton.Click += (_, _) =>
        {
            if (node is not null)
            {
                FieldAsked?.Invoke(this, node);
            }
        };
        DockPanel.SetDock(CreateFieldButton, Dock.Right);
        fieldNote = new DockPanel { IsVisible = false, Children = { CreateFieldButton, fieldNoteText } };
        Children.Add(head);
        Children.Add(new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = new StackPanel { Children = { empty, sheet } },
        });
        Show(null);
    }

    /// <summary>The node shown, or null.</summary>
    public FormNode? Node => node;

    /// <summary>The bound class's fields as last read (null where none is read), against which a field name is checked.</summary>
    public FormBoundFields? BoundFields { get; set; }

    /// <summary>The note under the field name where the bound class has no such field, or null where none shows.</summary>
    public string? FieldNoteShown => fieldNote.IsVisible ? fieldNoteText.Text : null;

    /// <summary>Create field, beside the note of a field name the bound class lacks.</summary>
    public Button CreateFieldButton { get; } = new() { Content = "Create field", Classes = { StyleClasses.Link }, VerticalAlignment = VerticalAlignment.Center };

    /// <summary>Create field pressed for a node whose field name the bound class lacks.</summary>
    public event EventHandler<FormNode>? FieldAsked;

    /// <summary>A field changed: the node, the field's name and its new value (empty to remove what it sets).</summary>
    public event EventHandler<(FormNode Node, string Name, string Value)>? Edited;

    /// <summary>The names of the fields shown, in order.</summary>
    public IReadOnlyList<string> FieldNames => [.. fields.Keys];

    /// <summary>A field (a text box, or a drop-down of its values), or null.</summary>
    public Control? Field(string name) => fields.GetValueOrDefault(name);

    /// <summary>The fields a node shows, in order.</summary>
    public static IReadOnlyList<FormField> FieldsOf(FormNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        List<FormField> shown = [];
        if (node.Kind == FormNodeKind.Form)
        {
            shown.Add(new FormField(BindToClass, "Form", ReadOnly: true));
            return shown;
        }
        if (node.Kind is not (FormNodeKind.HSpacer or FormNodeKind.VSpacer))
        {
            shown.Add(new FormField(FieldName, "Component"));
            shown.Add(new FormField(CustomCreate, "Component", Flags));
        }
        if (node.Kind == FormNodeKind.Grid)
        {
            string layout = node.LayoutManager ?? FormCatalog.GridLayoutManager;
            shown.Add(new FormField(Layout, "Layout", FormCatalog.LayoutManagers.Contains(layout) ? FormCatalog.LayoutManagers : [.. FormCatalog.LayoutManagers, layout]));
            if (layout is FormCatalog.GridLayoutManager or FormCatalog.BorderLayout or FormCatalog.FlowLayout or FormCatalog.CardLayout)
            {
                shown.Add(new FormField(HGap, "Layout"));
                shown.Add(new FormField(VGap, "Layout"));
            }
            if (layout == FormCatalog.GridLayoutManager)
            {
                shown.Add(new FormField(Margins, "Layout"));
                shown.Add(new FormField(SameSizeHorizontally, "Layout", Flags));
                shown.Add(new FormField(SameSizeVertically, "Layout", Flags));
            }
        }
        if (node.IsContainer)
        {
            shown.Add(new FormField(BorderTitle, "Layout"));
        }
        if (node.Constraints?.Grid is not null)
        {
            shown.Add(new FormField(HorizontalAlign, "Constraints", FormCatalog.HorizontalAligns));
            shown.Add(new FormField(VerticalAlign, "Constraints", FormCatalog.VerticalAligns));
            shown.Add(new FormField(HorizontalSizePolicy, "Constraints", FormCatalog.SizePolicies));
            shown.Add(new FormField(VerticalSizePolicy, "Constraints", FormCatalog.SizePolicies));
            shown.Add(new FormField(Indent, "Constraints"));
            shown.Add(new FormField(MinimumSize, "Constraints"));
            shown.Add(new FormField(PreferredSize, "Constraints"));
            shown.Add(new FormField(MaximumSize, "Constraints"));
        }
        if (node.Kind is not (FormNodeKind.HSpacer or FormNodeKind.VSpacer or FormNodeKind.NestedForm))
        {
            foreach (string property in FormCatalog.PropertiesOf(node.ClassName))
            {
                shown.Add(property switch
                {
                    Items => new FormField(property, "Properties", Lines: true),
                    "horizontalAlignment" => new FormField(property, "Properties", [.. FormCatalog.Alignments.Select(a => a.Name)]),
                    _ when FormCatalog.IsFlag(property) => new FormField(property, "Properties", Flags),
                    _ => new FormField(property, "Properties"),
                });
            }
        }
        return shown;
    }

    /// <summary>A field's value for a node as the Property editor shows it: <c>runMe</c>, <c>Fill</c>, <c>150, -1</c>,
    /// <c>Dialog 14 bold</c>, items one to a line; empty where nothing sets it.</summary>
    public static string ValueOf(FormNode node, string name)
    {
        ArgumentNullException.ThrowIfNull(node);
        FormConstraint? grid = node.Constraints?.Grid;
        int anchor = grid?.Number("anchor") ?? 0;
        int fill = grid?.Number("fill") ?? 0;
        return name switch
        {
            BindToClass => node.ClassName,
            FieldName => node.Binding ?? string.Empty,
            CustomCreate => node.CustomCreate ? "true" : "false",
            Layout => node.LayoutManager ?? string.Empty,
            HGap => node.Attribute("hgap") ?? string.Empty,
            VGap => node.Attribute("vgap") ?? string.Empty,
            Margins => node.Margin is { } m ? string.Create(CultureInfo.InvariantCulture, $"{m.Top}, {m.Left}, {m.Bottom}, {m.Right}") : string.Empty,
            SameSizeHorizontally => node.Attribute("same-size-horizontally") ?? string.Empty,
            SameSizeVertically => node.Attribute("same-size-vertically") ?? string.Empty,
            BorderTitle => node.Border?.Title ?? string.Empty,
            HorizontalAlign => grid is null ? string.Empty : FormCatalog.HorizontalAlign(anchor, fill),
            VerticalAlign => grid is null ? string.Empty : FormCatalog.VerticalAlign(anchor, fill),
            HorizontalSizePolicy => grid?.Number("hsize-policy") is { } h ? FormCatalog.SizePolicy(h) : string.Empty,
            VerticalSizePolicy => grid?.Number("vsize-policy") is { } v ? FormCatalog.SizePolicy(v) : string.Empty,
            Indent => grid?.Attribute("indent") ?? string.Empty,
            MinimumSize => SizeWords(grid?.MinimumSize),
            PreferredSize => SizeWords(grid?.PreferredSize),
            MaximumSize => SizeWords(grid?.MaximumSize),
            Items => string.Join('\n', node.Properties.FirstOrDefault(p => p.Name == Items)?.Items ?? []),
            "font" => FontWords(node.Properties.FirstOrDefault(p => p.Name == "font")),
            "horizontalAlignment" => node.Property(name) is { } written && FormNode.Number(written) is { } number
                ? FormCatalog.Alignments.FirstOrDefault(a => a.Value == number).Name ?? written
                : string.Empty,
            _ => node.Property(name) ?? string.Empty,
        };
    }

    /// <summary>A size as the field shows it (<c>150, -1</c>), empty for none.</summary>
    public static string SizeWords(FormSize? size) =>
        size is null ? string.Empty : string.Create(CultureInfo.InvariantCulture, $"{size.Width}, {size.Height}");

    /// <summary>A font as the field shows it: its name, size and style (<c>Dialog 14 bold</c>), each where written.</summary>
    public static string FontWords(FormProperty? font)
    {
        if (font is null)
        {
            return string.Empty;
        }
        List<string> words = [];
        if (font.Attributes.FirstOrDefault(a => a.Name == "name")?.Value is { Length: > 0 } name)
        {
            words.Add(name);
        }
        if (font.Attributes.FirstOrDefault(a => a.Name == "size")?.Value is { Length: > 0 } size)
        {
            words.Add(size);
        }
        if (FormNode.Number(font.Attributes.FirstOrDefault(a => a.Name == "style")?.Value) is { } style)
        {
            words.Add(style switch
            {
                1 => "bold",
                2 => "italic",
                3 => "bold italic",
                _ => "plain",
            });
        }
        return string.Join(' ', words);
    }

    /// <summary>Commits any in-progress typed field immediately (synchronously), e.g. before switching documents so the
    /// edit never lands on another file.</summary>
    public void FlushPending()
    {
        if (node is { } current
            && fields.FirstOrDefault(f => f.Value is TextBox { IsKeyboardFocusWithin: true, IsReadOnly: false }) is { Value: TextBox typing } pending
            && Taken(current, pending.Key, typing.Text ?? string.Empty) is { } typed)
        {
            Edited?.Invoke(this, (current, pending.Key, typed));
        }
    }

    /// <summary>Shows a node's fields (none for null). The same node's fields keep the keys, only the values not being
    /// typed are refreshed; another node chosen while a field is typed in takes what was typed to the node it was typed
    /// for.</summary>
    public void Show(FormNode? shown)
    {
        bool other = node is not null && (shown is null || !SameNode(node, shown));
        if (other && fields.FirstOrDefault(f => f.Value is TextBox { IsKeyboardFocusWithin: true, IsReadOnly: false }) is { Value: TextBox typing } pending
            && Taken(node!, pending.Key, typing.Text ?? string.Empty) is { } typed)
        {
            (FormNode was, string name) = (node!, pending.Key);
            Edited?.Invoke(this, (was, name, typed));
        }
        node = shown;
        subject.Text = shown?.Label ?? string.Empty;
        empty.IsVisible = shown is null;
        sheet.IsVisible = shown is not null;
        if (shown is null)
        {
            sheet.Children.Clear();
            fields.Clear();
            shownKey = string.Empty;
            return;
        }
        IReadOnlyList<FormField> shownFields = FieldsOf(shown);
        string key = string.Join('|', shownFields.Select(f => f.Name + (f.Choices is null ? string.Empty : string.Join(',', f.Choices))));
        setting = true;
        try
        {
            if (key != shownKey || other)
            {
                // Rebuilt for another node, a typed field's blur takes nothing: its text was taken above for its own node.
                setting = other;
                Build(shownFields);
                shownKey = key;
                setting = true;
            }
            foreach (FormField field in shownFields)
            {
                string value = ValueOf(shown, field.Name);
                switch (fields[field.Name])
                {
                    case TextBox box:
                        if ((other || box.IsReadOnly || !box.IsKeyboardFocusWithin) && box.Text != value)
                        {
                            box.Text = value;
                        }
                        break;
                    case FormDropDown choice:
                        choice.SelectedItem = choice.Items.Cast<string>().Contains(value) ? value : string.Empty;
                        if (field.Name == CustomCreate)
                        {
                            choice.IsEnabled = shown.Binding is { Length: > 0 } || shown.CustomCreate;
                        }
                        break;
                }
            }
        }
        finally
        {
            setting = false;
        }
        ShowFieldNote(shown);
    }

    /// <summary>The field name's note: shown where the bound class lacks the field.</summary>
    private void ShowFieldNote(FormNode shown)
    {
        bool lacks = BoundFields is { } bound && bound.Lacks(shown);
        fieldNote.IsVisible = lacks;
        fieldNoteText.Text = lacks ? $"{BoundFields!.ClassName} has no field {shown.Binding}" : null;
    }

    /// <summary>Takes a field's value as typed: for tests, as Enter does.</summary>
    public void Commit(string name)
    {
        if (fields.GetValueOrDefault(name) is TextBox box)
        {
            Take(name, box.Text ?? string.Empty);
        }
    }

    private void Build(IReadOnlyList<FormField> shown)
    {
        sheet.Children.Clear();
        fields.Clear();
        string? section = null;
        foreach (FormField field in shown)
        {
            if (field.Section != section)
            {
                section = field.Section;
                sheet.Children.Add(new TextBlock
                {
                    Text = section.ToUpperInvariant(),
                    Classes = { StyleClasses.Caption, StyleClasses.Muted },
                    Margin = new Thickness(0, sheet.Children.Count == 0 ? 0 : Gaps.Normal, 0, 0),
                });
            }
            Control control = field.Choices is { } choices ? Choice(field, choices) : Typed(field);
            AutomationProperties.SetName(control, field.Name);
            fields[field.Name] = control;
            sheet.Children.Add(FormRows.Of(field.Name, control, top: field.Lines));
            if (field.Name == FieldName)
            {
                // The one note moves to each sheet built: out of the row it stood in before.
                (fieldNote.Parent as Panel)?.Children.Remove(fieldNote);
                sheet.Children.Add(FormRows.Of(null, fieldNote));
            }
        }
    }

    private TextBox Typed(FormField field)
    {
        TextBox box = new() { Classes = { StyleClasses.Code }, MinWidth = 120, IsReadOnly = field.ReadOnly };
        if (field.Lines)
        {
            box.AcceptsReturn = true;
            box.MinHeight = 72;
            box.TextWrapping = Avalonia.Media.TextWrapping.NoWrap;
            box.PlaceholderText = "One item a line";
            ToolTip.SetTip(box, "One item a line; Ctrl+Enter takes them");
        }
        else
        {
            box.PlaceholderText = field.Name switch
            {
                Margins => "top, left, bottom, right",
                MinimumSize or PreferredSize or MaximumSize => "width, height",
                "font" => "Dialog 14 bold",
                _ => null,
            };
        }
        box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && (!field.Lines || e.KeyModifiers.HasFlag(KeyModifiers.Control)))
            {
                Take(field.Name, box.Text ?? string.Empty);
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                box.Text = node is not null ? ValueOf(node, field.Name) : string.Empty;
                e.Handled = true;
            }
        };
        box.LostFocus += (_, _) => Take(field.Name, box.Text ?? string.Empty);
        return box;
    }

    private FormDropDown Choice(FormField field, IReadOnlyList<string> choices)
    {
        bool blank = field.Name is not (Layout or CustomCreate or HorizontalAlign or VerticalAlign or HorizontalSizePolicy or VerticalSizePolicy);
        FormDropDown choice = new() { ItemsSource = blank ? (string[])[string.Empty, .. choices] : choices.ToArray(), MinWidth = 120 };
        if (blank)
        {
            choice.ItemTemplate = new FuncDataTemplate<string>((value, _) => value is { Length: > 0 }
                ? new TextBlock { Text = value }
                : new TextBlock { Text = "(not set)", Classes = { StyleClasses.Muted } });
        }
        choice.SelectionChanged += (_, _) =>
        {
            if (!setting && choice.SelectedItem is string value)
            {
                Take(field.Name, value);
            }
        };
        return choice;
    }

    /// <summary>A field's value taken: sent where it differs from what the text says.</summary>
    private void Take(string name, string typed)
    {
        if (setting || node is null || Taken(node, name, typed) is not { } value)
        {
            return;
        }
        Edited?.Invoke(this, (node, name, value));
    }

    /// <summary>What a field's text sets, or null where it leaves it as it is: free text (<c>text</c>, the items) keeps its
    /// spaces, the rest is trimmed.</summary>
    private static string? Taken(FormNode of, string name, string typed)
    {
        if (name == BindToClass)
        {
            return null;
        }
        string now = ValueOf(of, name);
        string value = name is "text" or "toolTipText" or Items or BorderTitle ? typed.Replace("\r\n", "\n", StringComparison.Ordinal) : typed.Trim();
        return value == now ? null : value;
    }

    /// <summary>Whether two reads show the same node: its element at the same place in the text's order of nodes.</summary>
    private static bool SameNode(FormNode before, FormNode shown) =>
        before.Element == shown.Element && before.Depth == shown.Depth && before.Id == shown.Id && before.Place == shown.Place;

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        // Enter in a text field never reaches the window's default button.
        if (e.Key == Key.Enter && e.Source is TextBox)
        {
            e.Handled = true;
        }
    }
}
