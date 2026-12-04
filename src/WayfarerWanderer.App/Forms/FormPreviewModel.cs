using WayfarerWanderer.App.Designer;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App.Forms;

/// <summary>What a .form file's preview shows (<see cref="DesignerPreviewModel"/>): its elements are the form's nodes
/// (<see cref="FormDocumentModel"/>), each labelled by its class and binding (<c>JButton runMe</c>), and each drawing goes
/// to the form previewer as a <see cref="FormPreviewRequest"/>.</summary>
/// <param name="send">Sends a request to the previewer: null once sent, else why it could not be.</param>
public sealed class FormPreviewModel(Func<FormPreviewRequest, string?> send)
    : DesignerPreviewModel(drawing => send(Request(drawing)), Scan, "The form did not load")
{
    /// <summary>A node's attributes as the preview's strip lists them: its class, binding and id, its constraints, a
    /// container's layout, then its properties.</summary>
    public static IReadOnlyList<(string Name, string Value)> Shown(FormNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        List<(string, string)> shown = [];
        if (node.Kind == FormNodeKind.Form)
        {
            shown.Add(("bind to class", node.ClassName));
            return shown;
        }
        shown.Add(("class", node.ClassName));
        if (node.Binding is { } binding)
        {
            shown.Add(("field name", binding));
        }
        if (node.CustomCreate)
        {
            shown.Add(("custom create", "true"));
        }
        if (node.Constraints is { } constraints)
        {
            if (constraints.BorderConstraint is { } region)
            {
                shown.Add(("region", region));
            }
            foreach (FormConstraint constraint in constraints.Items)
            {
                shown.AddRange(constraint.Attributes.Select(a => (constraint.Kind == "grid" ? a.Name : $"{constraint.Kind} {a.Name}", a.Value)));
                foreach ((string name, FormSize? size) in new[] { ("minimum size", constraint.MinimumSize), ("preferred size", constraint.PreferredSize), ("maximum size", constraint.MaximumSize) })
                {
                    if (size is not null)
                    {
                        shown.Add((name, $"{size.Width} × {size.Height}"));
                    }
                }
            }
        }
        if (node.LayoutManager is { } layout)
        {
            shown.Add(("layout manager", layout));
            foreach (string name in new[] { "row-count", "column-count", "hgap", "vgap", "same-size-horizontally", "same-size-vertically" })
            {
                if (node.Attribute(name) is { } value)
                {
                    shown.Add((name, value));
                }
            }
        }
        if (node.Margin is { } margin)
        {
            shown.Add(("margins", $"{margin.Top}, {margin.Left}, {margin.Bottom}, {margin.Right}"));
        }
        if (node.Border is { } border && (border.Type != "none" || border.Title is not null))
        {
            shown.Add(("border", border.Title is { } title ? $"{border.Type} “{title}”" : border.Type));
        }
        shown.AddRange(node.Properties.Select(p => (p.Name, p.Shown)));
        if (node.Id is { } id)
        {
            shown.Add(("id", id));
        }
        return shown;
    }

    /// <summary>A drawing as the form previewer reads it.</summary>
    private static FormPreviewRequest Request(DesignerDrawing drawing) => new()
    {
        Sequence = drawing.Sequence,
        Path = drawing.Path,
        Xaml = drawing.Text,
        Scale = drawing.Scale,
        Width = drawing.Width,
        Height = drawing.Height,
    };

    /// <summary>A form's nodes the previewer draws, each on its element.</summary>
    private static IReadOnlyList<DesignerScanned> Scan(string text) =>
    [
        .. FormDocumentModel.Parse(text).Nodes.Select(node => new DesignerScanned(
            node.Span.Start, node.NameStart, node.Span.End, node.SimpleName, node.Binding, node.Label, Shown(node))),
    ];
}
