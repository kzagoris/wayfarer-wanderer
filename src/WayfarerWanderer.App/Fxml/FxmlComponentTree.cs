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

namespace WayfarerWanderer.App.Fxml;

/// <summary>A row of the component tree: an object of the view at its depth, with the hint that tells it apart (its
/// <c>spacing</c>, its text).</summary>
public sealed class FxmlTreeRow(FxmlNode node, string hint) : ITreeRow
{
    /// <summary>Its object as the text was last read: the same row takes each reading's, so the list keeps its choice.</summary>
    public FxmlNode Node { get; internal set; } = node;

    public string Hint { get; } = hint;

    public int Depth => Node.Depth;

    public bool Expands => false;

    public bool IsExpanded => true;

    /// <summary>What a reader says of it: its name, <c>fx:id</c> and hint.</summary>
    public override string ToString() => Hint.Length > 0 ? $"{Node.Label}, {Hint}" : Node.Label;
}

/// <summary>The designer's component tree: every object of the view under the one holding it (<c>VBox › HBox ›
/// TextField #inputField</c>), each with a hint. The row chosen is the element the caret is in; the keys move among the
/// rows, Delete deletes the row's element, and Alt+Up and Alt+Down move it among its siblings. Rows are dragged to move
/// their elements (the designer's gesture).</summary>
public sealed class FxmlComponentTree : DockPanel
{
    private readonly ObservableCollection<FxmlTreeRow> rows = [];
    private readonly TextBlock count = new() { Classes = { StyleClasses.Caption, StyleClasses.Muted }, VerticalAlignment = VerticalAlignment.Center };
    private bool showing;

    public FxmlComponentTree()
    {
        List = new TreeList
        {
            Classes = { StyleClasses.Tree },
            ItemsSource = rows,
            ItemTemplate = new FuncDataTemplate<FxmlTreeRow>((row, _) => RowView(row), supportsRecycling: false),
        };
        AutomationProperties.SetName(List, "Component tree");
        List.Rows<FxmlTreeRow>(row => row, null);
        List.SelectionChanged += (_, _) =>
        {
            if (!showing && List.SelectedItem is FxmlTreeRow row)
            {
                Chosen?.Invoke(this, row.Node);
            }
        };
        // Seen before the list (and the window's keys) take Delete and Alt+arrows for their own.
        List.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (List.SelectedItem is not FxmlTreeRow row)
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
    public IReadOnlyList<FxmlTreeRow> Rows => rows;

    /// <summary>The object of the row chosen, or null.</summary>
    public FxmlNode? Selected => (List.SelectedItem as FxmlTreeRow)?.Node;

    /// <summary>A row chosen by a person (a click, the keys).</summary>
    public event EventHandler<FxmlNode>? Chosen;

    /// <summary>Delete pressed on a row.</summary>
    public event EventHandler<FxmlNode>? DeleteAsked;

    /// <summary>Alt+Up (-1) or Alt+Down (+1) pressed on a row.</summary>
    public event EventHandler<(FxmlNode Node, int By)>? MoveAsked;

    /// <summary>Shows a view's objects, the one given chosen; none for a view with no root.</summary>
    public void Show(FxmlDocumentModel? model, FxmlNode? selected)
    {
        showing = true;
        bool focused = List.IsKeyboardFocusWithin;
        try
        {
            IReadOnlyList<FxmlNode> nodes = model?.Nodes ?? [];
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
                foreach (FxmlNode node in nodes)
                {
                    rows.Add(new FxmlTreeRow(node, HintOf(node)));
                }
            }
            count.Text = string.Create(CultureInfo.InvariantCulture, $"{nodes.Count} {(nodes.Count == 1 ? "node" : "nodes")}");
            FxmlTreeRow? chosen = selected is null ? null : rows.FirstOrDefault(r => r.Node.NameStart == selected.NameStart);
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

    /// <summary>Gives the keys to the rows: to the chosen row, else the first; false where there are none.</summary>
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
    public FxmlTreeRow? RowAt(Point inList, out Rect rowBounds)
    {
        foreach (Control container in List.GetRealizedContainers())
        {
            if (container.TranslatePoint(default, List) is { } topLeft)
            {
                Rect bounds = new(topLeft, container.Bounds.Size);
                if (bounds.Contains(inList) && List.ItemFromContainer(container) is FxmlTreeRow row)
                {
                    rowBounds = bounds;
                    return row;
                }
            }
        }
        rowBounds = default;
        return null;
    }

    /// <summary>What tells an object apart beside its name: its spacing, else its text (shortened), else nothing.</summary>
    public static string HintOf(FxmlNode node)
    {
        if (node.Attribute("spacing") is { Length: > 0 } spacing)
        {
            return $"spacing={spacing}";
        }
        if (node.Id is null && (node.Attribute("text") ?? node.Attribute("promptText")) is { Length: > 0 } text)
        {
            return text.Length > 14 ? $"\"{text[..13]}…\"" : $"\"{text}\"";
        }
        return string.Empty;
    }

    private static Control RowView(FxmlTreeRow? row)
    {
        if (row is null)
        {
            // A container let go of its row as the rows changed.
            return new Panel();
        }
        TextBlock name = new() { Text = row.Node.Name, VerticalAlignment = VerticalAlignment.Center };
        StackPanel left = new() { Orientation = Orientation.Horizontal, Spacing = Gaps.Tight, Children = { name } };
        if (row.Node.Id is { Length: > 0 } id)
        {
            TextBlock idText = new() { Text = "#" + id, Classes = { StyleClasses.Code }, VerticalAlignment = VerticalAlignment.Center };
            idText.Bind(TextBlock.ForegroundProperty, idText.GetResourceObservable(TokenKeys.Accent));
            left.Children.Add(idText);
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
