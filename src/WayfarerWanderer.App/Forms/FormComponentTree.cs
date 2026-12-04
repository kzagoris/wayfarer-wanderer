using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using WayfarerWanderer.App.Designer;
using WayfarerWanderer.App.Shell;

namespace WayfarerWanderer.App.Forms;

/// <summary>The fields a form's bound class declares, as last read: the class's simple name and its fields' names.</summary>
public sealed record FormBoundFields(string ClassName, IReadOnlySet<string> Fields)
{
    /// <summary>Whether a node is bound to a field its class lacks (a spacer, a nested form or the form never is).</summary>
    public bool Lacks(FormNode node) =>
        node.Binding is { } binding && FormBoundClass.FieldTypeOf(node) is not null && !Fields.Contains(binding);
}

/// <summary>A row of a form's Component Tree: a node at its depth, with the hint that tells it apart (its text), and
/// whether its field name has no field in the bound class.</summary>
public sealed class FormTreeRow(FormNode node, string hint, bool missing = false) : ITreeRow
{
    /// <summary>Its node as the text was last read: the same row takes each reading's, so the list keeps its choice.</summary>
    public FormNode Node { get; internal set; } = node;

    public string Hint { get; } = hint;

    /// <summary>Whether its field name names no field of the bound class.</summary>
    public bool Missing { get; } = missing;

    public int Depth => Node.Depth;

    public bool Expands => false;

    public bool IsExpanded => true;

    /// <summary>What a reader says of it: its class, binding and hint, and a field missing.</summary>
    public override string ToString() => (Hint.Length > 0 ? $"{Node.Label}, {Hint}" : Node.Label) + (Missing ? ", no field in the bound class" : string.Empty);
}

/// <summary>A form's Component Tree: the form and every node under the one holding it (<c>Form (Main) › JPanel panel1 ›
/// JButton runMe</c>), each with a hint. The row chosen is the node the caret is in, and choosing a row takes the caret
/// to it, so the tree, the canvas's outline and the code follow one another. Delete deletes the row's component, and
/// Alt+Up and Alt+Down move it a step; rows are dragged to move their components (the designer's gesture). A field name
/// the bound class has no field for is drawn in the warning colour with a mark, as IntelliJ marks it.</summary>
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
        // Seen before the list (and the window's keys) take Delete and Alt+arrows for their own.
        List.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (List.SelectedItem is not FormTreeRow row || row.Node.Kind == FormNodeKind.Form)
            {
                return;
            }
            if (e.Key == Key.Delete && e.KeyModifiers == KeyModifiers.None)
            {
                DeleteAsked?.Invoke(this, row.Node);
                e.Handled = true;
            }
            else if (e.Key is Key.Up or Key.Down && e.KeyModifiers == KeyModifiers.Alt)
            {
                MoveAsked?.Invoke(this, (row.Node, e.Key == Key.Up ? -1 : 1));
                e.Handled = true;
            }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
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

    /// <summary>Delete pressed on a component's row.</summary>
    public event EventHandler<FormNode>? DeleteAsked;

    /// <summary>Alt+Up (-1) or Alt+Down (+1) pressed on a component's row.</summary>
    public event EventHandler<(FormNode Node, int By)>? MoveAsked;

    /// <summary>Shows a form's nodes, the one given chosen, each field name the bound class lacks marked (none where
    /// <paramref name="fields"/> is null: no bound class read); none for no form.</summary>
    public void Show(FormDocumentModel? model, FormNode? selected, FormBoundFields? fields = null)
    {
        showing = true;
        bool focused = List.IsKeyboardFocusWithin;
        try
        {
            IReadOnlyList<FormNode> nodes = model?.All ?? [];
            bool same = rows.Count == nodes.Count && rows.Select((r, i) => r.Node.Label == nodes[i].Label && r.Depth == nodes[i].Depth
                && r.Hint == HintOf(nodes[i]) && r.Missing == (fields?.Lacks(nodes[i]) ?? false)).All(b => b);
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
                    rows.Add(new FormTreeRow(node, HintOf(node), fields?.Lacks(node) ?? false));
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

    /// <summary>The row at a point of the list, or null.</summary>
    public FormTreeRow? RowAt(Point inList, out Rect rowBounds)
    {
        foreach (Control container in List.GetRealizedContainers())
        {
            if (container.TranslatePoint(default, List) is { } topLeft)
            {
                Rect bounds = new(topLeft, container.Bounds.Size);
                if (bounds.Contains(inList) && List.ItemFromContainer(container) is FormTreeRow row)
                {
                    rowBounds = bounds;
                    return row;
                }
            }
        }
        rowBounds = default;
        return null;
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
            TextBlock bound = new() { Text = row.Missing ? binding + " ⚠" : binding, Classes = { StyleClasses.Code }, VerticalAlignment = VerticalAlignment.Center };
            bound.Bind(TextBlock.ForegroundProperty, bound.GetResourceObservable(row.Missing ? TokenKeys.Warning : TokenKeys.Accent));
            if (row.Missing)
            {
                ToolTip.SetTip(bound, $"The bound class has no field {binding}");
            }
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
