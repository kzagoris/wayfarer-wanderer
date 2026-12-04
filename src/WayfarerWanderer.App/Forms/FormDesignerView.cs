using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Passenger.Editor;
using Passenger.Text;
using WayfarerWanderer.App.Designer;
using WayfarerWanderer.App.Shell;

namespace WayfarerWanderer.App.Forms;

/// <summary>A row of a form's Component Tree: a node at its depth, with the hint that tells it apart (its text).</summary>
public sealed class FormTreeRow(FormNode node, string hint) : ITreeRow
{
    /// <summary>Its node as the text was last read: the same row takes each reading's, so the list keeps its choice.</summary>
    public FormNode Node { get; internal set; } = node;

    public string Hint { get; } = hint;

    public int Depth => Node.Depth;

    public bool Expands => false;

    public bool IsExpanded => true;

    /// <summary>What a reader says of it: its class, binding and hint.</summary>
    public override string ToString() => Hint.Length > 0 ? $"{Node.Label}, {Hint}" : Node.Label;
}

/// <summary>A form's Component Tree, read only for now: the form and every node under the one holding it (<c>Form (Main) ›
/// JPanel panel1 › JButton runMe</c>), each with a hint. The row chosen is the node the caret is in, and choosing a row
/// takes the caret to it, so the tree, the canvas's outline and the code follow one another.</summary>
public sealed class FormComponentTree : DockPanel
{
    private readonly ObservableCollection<FormTreeRow> rows = [];
    private readonly TextBlock count = new() { Classes = { StyleClasses.Caption, StyleClasses.Muted }, VerticalAlignment = VerticalAlignment.Center };
    private bool showing;

    public FormComponentTree()
    {
        List = new TreeList
        {
            Classes = { StyleClasses.Tree },
            ItemsSource = rows,
            ItemTemplate = new FuncDataTemplate<FormTreeRow>((row, _) => RowView(row), supportsRecycling: false),
        };
        AutomationProperties.SetName(List, "Component tree");
        List.Rows<FormTreeRow>(row => row, null);
        List.SelectionChanged += (_, _) =>
        {
            if (!showing && List.SelectedItem is FormTreeRow row)
            {
                Chosen?.Invoke(this, row.Node);
            }
        };
        Border head = DesignerLayout.Header("Component Tree", null);
        if (head.Child is Grid grid)
        {
            Grid.SetColumn(count, 1);
            grid.Children.Add(count);
        }
        Children.Add(head);
        Children.Add(List);
    }

    /// <summary>The rows' list.</summary>
    public TreeList List { get; }

    /// <summary>The rows shown, top to bottom.</summary>
    public IReadOnlyList<FormTreeRow> Rows => rows;

    /// <summary>The node of the row chosen, or null.</summary>
    public FormNode? Selected => (List.SelectedItem as FormTreeRow)?.Node;

    /// <summary>A row chosen by a person (a click, the keys).</summary>
    public event EventHandler<FormNode>? Chosen;

    /// <summary>Shows a form's nodes, the one given chosen; none for no form.</summary>
    public void Show(FormDocumentModel? model, FormNode? selected)
    {
        showing = true;
        bool focused = List.IsKeyboardFocusWithin;
        try
        {
            IReadOnlyList<FormNode> nodes = model?.All ?? [];
            bool same = rows.Count == nodes.Count && rows.Select((r, i) => r.Node.Label == nodes[i].Label && r.Depth == nodes[i].Depth && r.Hint == HintOf(nodes[i])).All(b => b);
            if (same)
            {
                // The same rows: each takes its new spans, so the list keeps its containers and scroll.
                for (int i = 0; i < nodes.Count; i++)
                {
                    rows[i].Node = nodes[i];
                }
            }
            else
            {
                rows.Clear();
                foreach (FormNode node in nodes)
                {
                    rows.Add(new FormTreeRow(node, HintOf(node)));
                }
            }
            int components = nodes.Count(n => n.Kind != FormNodeKind.Form);
            count.Text = string.Create(CultureInfo.InvariantCulture, $"{components} {(components == 1 ? "component" : "components")}");
            FormTreeRow? chosen = selected is null ? null : rows.FirstOrDefault(r => r.Node.NameStart == selected.NameStart);
            List.SelectedItem = chosen;
            if (chosen is not null)
            {
                List.ScrollIntoView(chosen);
            }
            if (focused && !List.IsKeyboardFocusWithin)
            {
                // The rows made again let go of the keys: the chosen row takes them back.
                FocusRows();
            }
        }
        finally
        {
            showing = false;
        }
    }

    /// <summary>Gives the keys to the rows: to the chosen row, else the first.</summary>
    public bool FocusRows()
    {
        object? row = List.SelectedItem ?? rows.FirstOrDefault();
        if (row is null)
        {
            return List.Focus();
        }
        List.ScrollIntoView(row);
        List.UpdateLayout();
        return List.ContainerFromItem(row)?.Focus() ?? List.Focus();
    }

    /// <summary>What tells a node apart beside its class and binding: its text (shortened), else nothing.</summary>
    public static string HintOf(FormNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (node.Property("text") is { Length: > 0 } text)
        {
            return text.Length > 14 ? $"\"{text[..13]}…\"" : $"\"{text}\"";
        }
        return string.Empty;
    }

    private static Control RowView(FormTreeRow? row)
    {
        if (row is null)
        {
            // A container let go of its row as the rows changed.
            return new Panel();
        }
        string name = row.Node.Kind == FormNodeKind.Form ? row.Node.Label : row.Node.SimpleName;
        TextBlock nameText = new() { Text = name, VerticalAlignment = VerticalAlignment.Center };
        StackPanel left = new() { Orientation = Orientation.Horizontal, Spacing = Gaps.Tight, Children = { nameText } };
        if (row.Node.Kind != FormNodeKind.Form && row.Node.Binding is { } binding)
        {
            TextBlock bound = new() { Text = binding, Classes = { StyleClasses.Code }, VerticalAlignment = VerticalAlignment.Center };
            bound.Bind(TextBlock.ForegroundProperty, bound.GetResourceObservable(TokenKeys.Accent));
            left.Children.Add(bound);
        }
        TextBlock hint = new()
        {
            Text = row.Hint,
            Classes = { StyleClasses.Caption, StyleClasses.Muted },
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(Gaps.Normal, 0, 0, 0),
        };
        Grid.SetColumn(hint, 1);
        return new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            Margin = new Thickness(row.Depth * Gaps.Wide, 0, 0, 0),
            Children = { left, hint },
        };
    }
}

/// <summary>A Swing form's designer (Design), read only for now: the Component Tree on the left (<see cref="Left"/>), the
/// form previewer's canvas in the middle (the shared preview pane, drawing as it does in Split) and the chosen node's
/// properties on the right (<see cref="Right"/>), which the window lays out round the canvas
/// (<see cref="DesignerLayout"/>). The node chosen is the one the editor's caret is in: choosing one in the tree or on
/// the canvas moves the caret to its element, and a caret moved anywhere chooses its node. The sides are docks, so the
/// Palette goes over the tree and the Property editor takes the right side's place once forms are edited here.</summary>
public sealed class FormDesignerView
{
    private readonly CodeEditor editor;
    private readonly TextBlock propertiesTitle = new() { Classes = { StyleClasses.Code, StyleClasses.Strong }, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock nothingChosen = new()
    {
        Text = "Choose a component in the tree or on the canvas to see its properties.",
        Classes = { StyleClasses.Muted, StyleClasses.Caption },
        TextWrapping = TextWrapping.Wrap,
    };
    private readonly Grid propertyRows = new() { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = Gaps.Wide, RowSpacing = Gaps.Hair };
    private IReadOnlyList<(string Name, string Value)> shown = [];
    private TextDocument? document;
    private FormNode? selected;

    /// <param name="editor">The editor whose text and caret the designer follows.</param>
    /// <param name="canvas">The preview pane the canvas is.</param>
    public FormDesignerView(CodeEditor editor, DesignerPreviewPane canvas)
    {
        this.editor = editor;
        Canvas = canvas;
        Left = new DockPanel { MinWidth = 180, Children = { Tree } };
        Right = new DockPanel
        {
            MinWidth = 220,
            Children =
            {
                DesignerLayout.Header("Properties", "Read only"),
                new ScrollViewer
                {
                    HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
                    Padding = new Thickness(Gaps.Wide, Gaps.Small),
                    Content = new StackPanel { Spacing = Gaps.Small, Children = { propertiesTitle, nothingChosen, propertyRows } },
                },
            },
        };
        foreach (Panel side in new Panel[] { Left, Right })
        {
            side.Bind(Panel.BackgroundProperty, side.GetResourceObservable(TokenKeys.Panel));
        }
        Tree.Chosen += (_, node) => Choose(node);
        editor.SelectionChanged += (_, _) => FollowCaret();
    }

    /// <summary>The Component Tree, on the left.</summary>
    public FormComponentTree Tree { get; } = new();

    /// <summary>The canvas: the preview pane.</summary>
    public DesignerPreviewPane Canvas { get; }

    /// <summary>The tree, laid out left of the canvas.</summary>
    public DockPanel Left { get; }

    /// <summary>The chosen node's properties, laid out right of the canvas.</summary>
    public DockPanel Right { get; }

    /// <summary>The followed text as last read, or null while Design is not shown.</summary>
    public FormDocumentModel? Model { get; private set; }

    /// <summary>The node chosen: the one the caret is in.</summary>
    public FormNode? Selected => selected;

    /// <summary>The properties the right side lists, as name and value.</summary>
    public IReadOnlyList<(string Name, string Value)> PropertiesShown => shown;

    /// <summary>Follows a .form file's text while Design shows it (null while it does not), read again as it changes.</summary>
    public void Follow(TextDocument? text)
    {
        if (ReferenceEquals(text, document))
        {
            return;
        }
        if (document is not null)
        {
            document.Changed -= OnTextChanged;
        }
        document = text;
        if (document is not null)
        {
            document.Changed += OnTextChanged;
        }
        Read();
    }

    /// <summary>Chooses a node: the caret to its element's name.</summary>
    public void Choose(FormNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (document is null || !ReferenceEquals(editor.Document, document))
        {
            return;
        }
        TextSnapshot text = document.Snapshot;
        editor.GoTo(text.GetPosition(Math.Clamp(node.NameStart, 0, text.Length)));
        FollowCaret();
    }

    private void OnTextChanged(object? sender, DocumentChangedEventArgs e) => Read();

    /// <summary>The text read again, and the tree and properties shown from it.</summary>
    private void Read()
    {
        Model = document is null ? null : FormDocumentModel.Parse(document.Snapshot.ToString());
        FollowCaret();
    }

    /// <summary>The node the caret is in chosen, in the tree and the properties.</summary>
    private void FollowCaret()
    {
        if (Model is null || document is null || !ReferenceEquals(editor.Document, document))
        {
            selected = null;
            Tree.Show(null, null);
            ShowProperties(null);
            return;
        }
        selected = Model.NodeHolding(editor.Selections.Primary.Caret) ?? Model.Form ?? Model.Root;
        Tree.Show(Model, selected);
        ShowProperties(selected);
    }

    private void ShowProperties(FormNode? node)
    {
        propertyRows.Children.Clear();
        propertyRows.RowDefinitions.Clear();
        nothingChosen.IsVisible = node is null;
        propertiesTitle.IsVisible = node is not null;
        propertiesTitle.Text = node?.Label;
        shown = node is null ? [] : FormPreviewModel.Shown(node);
        int row = 0;
        foreach ((string attributeName, string attributeValue) in shown)
        {
            propertyRows.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            TextBlock name = new() { Text = attributeName, Classes = { StyleClasses.Caption, StyleClasses.Muted }, VerticalAlignment = VerticalAlignment.Center };
            TextBlock value = new() { Text = attributeValue, Classes = { StyleClasses.Code }, TextTrimming = TextTrimming.CharacterEllipsis };
            ToolTip.SetTip(value, attributeValue);
            Grid.SetRow(name, row);
            Grid.SetRow(value, row);
            Grid.SetColumn(value, 1);
            propertyRows.Children.Add(name);
            propertyRows.Children.Add(value);
            row++;
        }
    }
}
