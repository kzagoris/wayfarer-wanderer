using System.Globalization;
using System.Net;
using System.Text;
using Passenger.Core;
using Passenger.Text;
using WayfarerWanderer.App.Fxml;

namespace WayfarerWanderer.App.Forms;

/// <summary>A change the form designer makes to a <c>.form</c> text: its edits (in the text's coordinates, sorted, none
/// overlapping, applied as one undo step), where the element it is about has its name once they are made (-1 where none
/// is left), the words that name it (<c>Drop JButton</c>), and the field a component dropped was bound to, if any.</summary>
public sealed record FormEdit(IReadOnlyList<TextEdit> Edits, int Select, string Words)
{
    /// <summary>The field a new component was bound to as it went in (<c>button1</c>), or null.</summary>
    public string? Bound { get; init; }
}

/// <summary>How a container holds its children: in GridLayoutManager's cells, GridBagLayout's, BorderLayout's regions,
/// FlowLayout's or a tool bar's order, CardLayout's cards, a scroll pane's one view, a tabbed pane's tabs, a split pane's
/// two sides, or at places of their own (XY, FormLayout), which the designer draws but does not drop into.</summary>
public enum FormHolds
{
    Nothing,
    Grid,
    GridBag,
    Border,
    Flow,
    Card,
    ScrollPane,
    TabbedPane,
    SplitPane,
    ToolBar,
    Placed,
}

/// <summary>What a place in a container is: a grid cell, a new row or column inserted before an index (the
/// component going to the given cell of it), a BorderLayout region, or a place among ordered children.</summary>
public enum FormPlaceKind
{
    Cell,
    NewRow,
    NewColumn,
    Region,
    Index,
}

/// <summary>Where a component goes in a container: a cell (<see cref="Row"/>, <see cref="Column"/>), a row inserted at
/// <see cref="Row"/> (its cell in <see cref="Column"/>) or a column at <see cref="Column"/> (in <see cref="Row"/>), a
/// <see cref="Region"/>, or an <see cref="Index"/> among the children (-1 for the end).</summary>
public sealed record FormPlace(FormNode Container, FormPlaceKind Kind, int Row, int Column, string? Region, int Index)
{
    /// <summary>For a new row or column dropped in the free space beside a component in its cell (IntelliJ's span
    /// insert), that component: the others in its column (for a row) or row (for a column) whose span ends at the new
    /// one (or, before it, starts there) span over it instead of moving, so nothing but the new component shows a
    /// change. Null for a plain insert.</summary>
    public FormNode? Beside { get; init; }

    public static FormPlace Cell(FormNode container, int row, int column) => new(container, FormPlaceKind.Cell, row, column, null, -1);

    public static FormPlace NewRow(FormNode container, int row, int column) => new(container, FormPlaceKind.NewRow, row, column, null, -1);

    public static FormPlace NewColumn(FormNode container, int row, int column) => new(container, FormPlaceKind.NewColumn, row, column, null, -1);

    public static FormPlace InRegion(FormNode container, string region) => new(container, FormPlaceKind.Region, 0, 0, region, -1);

    public static FormPlace At(FormNode container, int index) => new(container, FormPlaceKind.Index, 0, 0, null, index);

    /// <summary>The place in words: <c>cell 1, 0</c>, <c>new row 1</c>, <c>North</c>.</summary>
    public string Words => Kind switch
    {
        FormPlaceKind.Cell => string.Create(CultureInfo.InvariantCulture, $"cell {Row}, {Column}"),
        FormPlaceKind.NewRow => string.Create(CultureInfo.InvariantCulture, $"new row {Row}"),
        FormPlaceKind.NewColumn => string.Create(CultureInfo.InvariantCulture, $"new column {Column}"),
        FormPlaceKind.Region => Region ?? "Center",
        _ => FormTextEdits.HoldsOf(Container) switch
        {
            FormHolds.TabbedPane => "new tab",
            FormHolds.Card => "new card",
            _ => Index < 0 ? "at the end" : string.Create(CultureInfo.InvariantCulture, $"#{Index + 1}"),
        },
    };
}

/// <summary>The form designer's edits to an IntelliJ GUI form's text, written as IntelliJ writes the file (§3.1 of the
/// handoff): two spaces a level (or the file's own), IntelliJ's element and attribute order, empty elements written
/// <c>&lt;properties/&gt;</c>, new ids five hex digits unique in the form, and every other character left as it was. A
/// component goes into a grid cell or a new row or column (its siblings renumbered and the grid's counts
/// grown), a BorderLayout region, or among a FlowLayout's, a tool bar's, a tabbed pane's or a card layout's children,
/// with IntelliJ's palette defaults (<see cref="FormCatalog.Palette"/>); components are deleted and moved; and the
/// Property editor's binding, custom create, properties, item lists, layout, margins, border title and grid constraints
/// are set and removed. Each reads a <see cref="FormDocumentModel"/> of the text as it stands and returns null where
/// nothing changes or the change cannot be made.</summary>
public static class FormTextEdits
{
    /// <summary>A grid constraint's attributes, in IntelliJ's order.</summary>
    public static readonly IReadOnlyList<string> GridOrder = ["row", "column", "row-span", "col-span", "vsize-policy", "hsize-policy", "anchor", "fill", "indent", "use-parent-layout"];

    /// <summary>A grid constraint's sizes, in IntelliJ's order.</summary>
    public static readonly IReadOnlyList<string> Sizes = ["minimum-size", "preferred-size", "maximum-size"];

    /// <summary>A node's start tag's attributes, in IntelliJ's order.</summary>
    private static readonly IReadOnlyList<string> NodeOrder =
    [
        "id", "class", "form-file", "binding", "custom-create", "default-binding", "layout-manager", "row-count", "column-count",
        "same-size-horizontally", "same-size-vertically", "hgap", "vgap", "flow-align",
    ];

    private static readonly IReadOnlyList<string> LayoutAttributes =
        ["layout-manager", "row-count", "column-count", "same-size-horizontally", "same-size-vertically", "hgap", "vgap", "flow-align", "column-specs", "row-specs", "show"];

    private static readonly IReadOnlyList<string> BorderOrder = ["type", "title", "title-justification", "title-position"];

    /// <summary>How a node holds its children.</summary>
    public static FormHolds HoldsOf(FormNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return node.Kind switch
        {
            FormNodeKind.Grid => node.LayoutManager switch
            {
                FormCatalog.GridLayoutManager => FormHolds.Grid,
                FormCatalog.GridBagLayout => FormHolds.GridBag,
                FormCatalog.BorderLayout => FormHolds.Border,
                FormCatalog.FlowLayout => FormHolds.Flow,
                FormCatalog.CardLayout => FormHolds.Card,
                _ => FormHolds.Placed,
            },
            FormNodeKind.Xy => FormHolds.Placed,
            FormNodeKind.ScrollPane => FormHolds.ScrollPane,
            FormNodeKind.TabbedPane => FormHolds.TabbedPane,
            FormNodeKind.SplitPane => FormHolds.SplitPane,
            FormNodeKind.ToolBar => FormHolds.ToolBar,
            _ => FormHolds.Nothing,
        };
    }

    /// <summary>Whether a node holds its children in a grid's cells (<c>&lt;grid row column row-span col-span&gt;</c>):
    /// GridLayoutManager's or GridBagLayout's, which the designer edits alike, as IntelliJ's
    /// <c>RadAbstractGridLayoutManager</c> does. GridBagLayout writes no counts: its rows and columns are as far as its
    /// children reach.</summary>
    public static bool IsGrid(FormNode node) => HoldsOf(node) is FormHolds.Grid or FormHolds.GridBag;

    /// <summary>The child of a grid in a cell, other than <paramref name="except"/>, or null.</summary>
    public static FormNode? Occupant(FormNode grid, int row, int column, FormNode? except = null)
    {
        ArgumentNullException.ThrowIfNull(grid);
        foreach (FormNode child in grid.Children)
        {
            if (ReferenceEquals(child, except) || child.Constraints?.Grid is null)
            {
                continue;
            }
            (int r, int c, int rs, int cs) = CellOf(child);
            if (row >= r && row < r + rs && column >= c && column < c + cs)
            {
                return child;
            }
        }
        return null;
    }

    /// <summary>A child's cell and spans (0, 0, 1, 1 where its grid constraint does not say).</summary>
    public static (int Row, int Column, int RowSpan, int ColumnSpan) CellOf(FormNode child)
    {
        ArgumentNullException.ThrowIfNull(child);
        FormConstraints? c = child.Constraints;
        return (Math.Max(0, c?.Row ?? 0), Math.Max(0, c?.Column ?? 0), Math.Max(1, c?.RowSpan ?? 1), Math.Max(1, c?.ColumnSpan ?? 1));
    }

    /// <summary>A grid's row and column counts: as written, else as far as its children reach, and at least one each.</summary>
    public static (int Rows, int Columns) CountsOf(FormNode grid)
    {
        ArgumentNullException.ThrowIfNull(grid);
        int rows = grid.RowCount ?? 0;
        int columns = grid.ColumnCount ?? 0;
        foreach (FormNode child in grid.Children.Where(c => c.Constraints?.Grid is not null))
        {
            (int r, int c, int rs, int cs) = CellOf(child);
            rows = Math.Max(rows, r + rs);
            columns = Math.Max(columns, c + cs);
        }
        return (Math.Max(1, rows), Math.Max(1, columns));
    }

    /// <summary>Where a component dropped into a container (on its row in the tree, or a palette entry clicked with it
    /// chosen) goes: a grid's first empty cell, else a new row under the last; a BorderLayout's first empty region; a
    /// split pane's free side; the end of the others. Null where it takes none.</summary>
    public static FormPlace? PlaceIn(FormNode container)
    {
        ArgumentNullException.ThrowIfNull(container);
        switch (HoldsOf(container))
        {
            case FormHolds.Grid or FormHolds.GridBag:
                (int rows, int columns) = CountsOf(container);
                if (container.Children.Count == 0)
                {
                    return FormPlace.Cell(container, 0, 0);
                }
                for (int r = 0; r < rows; r++)
                {
                    for (int c = 0; c < columns; c++)
                    {
                        if (Occupant(container, r, c) is null)
                        {
                            return FormPlace.Cell(container, r, c);
                        }
                    }
                }
                return FormPlace.NewRow(container, rows, 0);
            case FormHolds.Border:
                return FreeRegion(container) is { } region ? FormPlace.InRegion(container, region) : null;
            case FormHolds.ScrollPane:
                return container.Children.Count == 0 ? FormPlace.At(container, -1) : null;
            case FormHolds.SplitPane:
                return FreeSide(container) is not null ? FormPlace.At(container, -1) : null;
            case FormHolds.Flow or FormHolds.Card or FormHolds.TabbedPane or FormHolds.ToolBar:
                return FormPlace.At(container, -1);
            default:
                return null;
        }
    }

    /// <summary>A BorderLayout's first region with nothing in it, or null.</summary>
    public static string? FreeRegion(FormNode container, FormNode? except = null) =>
        FormCatalog.Regions.FirstOrDefault(region => RegionHolder(container, region, except) is null);

    /// <summary>The child in a BorderLayout's region (Center where it names none), other than <paramref name="except"/>.</summary>
    public static FormNode? RegionHolder(FormNode container, string region, FormNode? except = null)
    {
        ArgumentNullException.ThrowIfNull(container);
        return container.Children.FirstOrDefault(c => !ReferenceEquals(c, except)
            && string.Equals(c.Constraints?.BorderConstraint ?? "Center", region, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Inserts a palette entry's component at a place, written with IntelliJ's palette defaults and bound to a
    /// field of its own where IntelliJ binds it (<c>button1</c>) and the form has a bound class.</summary>
    /// <param name="ids">Gives new ids (five hex digits); random where none is given. One already in the form is passed over.</param>
    public static FormEdit? Insert(FormDocumentModel model, FormPlace place, FormPaletteEntry entry, Func<string>? ids = null)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(place);
        ArgumentNullException.ThrowIfNull(entry);
        Writer w = new(model);
        FormNode container = place.Container;
        List<TextEdit> edits = [];
        if (!Placed(w, place, null, edits, out int row, out int column, out string? region))
        {
            return null;
        }
        string id = NewId(model, ids);
        string? binding = entry.AutoBinding && model.BindToClass is not null ? SuggestBinding(model, entry.ClassName) : null;
        Defaults defaults = new(entry.VSizePolicy, entry.HSizePolicy, entry.Anchor, entry.Fill, entry.PreferredSize);
        List<string> constraints = Constraints(w, container, row, column, region, defaults);
        List<string> lines = NewElement(w, entry, id, binding, constraints);
        int index = place.Kind == FormPlaceKind.Index ? place.Index : -1;
        if (InsertChild(w, container, index, lines) is not { } insert)
        {
            return null;
        }
        edits.Add(insert.Edit);
        return Made(edits, insert.Edit, insert.Local, $"Drop {entry.Name}")! with { Bound = binding };
    }

    /// <summary>Deletes a component with the lines it has to itself (a container's last child leaves <c>&lt;children/&gt;</c>);
    /// null for the form and its root, which the form cannot be without.</summary>
    public static FormEdit? Delete(FormDocumentModel model, FormNode node)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(node);
        if (node.Parent is not { Kind: not FormNodeKind.Form } parent)
        {
            return null;
        }
        Writer w = new(model);
        return new FormEdit([Taken(w, node)], parent.NameStart, $"Delete {node.SimpleName}");
    }

    /// <summary>Moves a component to a place: in its own grid by its constraints alone (a new row or column renumbering the
    /// rest), in its own BorderLayout by its region, else its element taken out and written at the place with the
    /// constraints the place's layout gives it. Null where it would land inside itself, the place is taken, or it is
    /// there already.</summary>
    public static FormEdit? Move(FormDocumentModel model, FormNode node, FormPlace place)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(node);
        ArgumentNullException.ThrowIfNull(place);
        if (node.Parent is not { Kind: not FormNodeKind.Form } parent || place.Container.IsWithin(node))
        {
            return null;
        }
        Writer w = new(model);
        FormNode target = place.Container;
        FormHolds holds = HoldsOf(target);
        string words = $"Move {node.SimpleName}";
        List<TextEdit> edits = [];
        if (ReferenceEquals(target, parent) && holds is FormHolds.Grid or FormHolds.GridBag && place.Kind != FormPlaceKind.Index && node.Constraints?.Grid is { } grid)
        {
            (int r0, int c0, int rs0, int cs0) = CellOf(node);
            if (place.Kind == FormPlaceKind.Cell && place.Row == r0 && place.Column == c0)
            {
                return null;
            }
            if (!Placed(w, place, node, edits, out int row, out int column, out _))
            {
                return null;
            }
            List<(string, string?)> cell = [("row", Number(row)), ("column", Number(column))];
            if (rs0 != 1)
            {
                cell.Add(("row-span", "1"));
            }
            if (cs0 != 1)
            {
                cell.Add(("col-span", "1"));
            }
            SetAttributes(w, grid.Attributes, grid.Span.NameStart + grid.Kind.Length, GridOrder, edits, [.. cell]);
            return Made(edits, null, 0, words, node.NameStart);
        }
        if (ReferenceEquals(target, parent) && holds == FormHolds.Border && place.Kind == FormPlaceKind.Region && node.Constraints is { } border)
        {
            if (RegionHolder(target, place.Region!, node) is not null || string.Equals(border.BorderConstraint ?? "Center", place.Region, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
            SetAttributes(w, AttributesOf(w.ElementAt(border.Span.Start)), border.Span.NameStart + "constraints".Length, ["border-constraint"], edits, ("border-constraint", place.Region));
            return Made(edits, null, 0, words, node.NameStart);
        }
        int index = place.Kind == FormPlaceKind.Index ? place.Index : -1;
        bool keep = ReferenceEquals(target, parent);
        if (keep && (index < 0 ? node.Place == parent.Children.Count - 1 : index == node.Place || index == node.Place + 1))
        {
            return null;
        }
        int toRow = 0;
        int toColumn = 0;
        string? region = null;
        if (!keep && !Placed(w, place, node, edits, out toRow, out toColumn, out region))
        {
            return null;
        }
        string own = w.Text[node.Span.Start..node.Span.End];
        if (!keep && node.Constraints is { } constraints)
        {
            Defaults defaults = DefaultsOf(node);
            List<string> made = Constraints(w, target, toRow, toColumn, region, defaults);
            string written = string.Join(w.NewLine + IndentOf(w.Text, constraints.Span.Start), made);
            own = own[..(constraints.Span.Start - node.Span.Start)] + written + own[(constraints.Span.End - node.Span.Start)..];
        }
        if (InsertChild(w, target, index, Reindented(own, IsLineLead(w.Text, node.Span.Start) ? IndentOf(w.Text, node.Span.Start) : string.Empty)) is not { } insert)
        {
            return null;
        }
        TextEdit gone = Taken(w, node);
        if (insert.Edit.Start > gone.Start && insert.Edit.Start < gone.Start + gone.Length)
        {
            return null;
        }
        edits.Add(insert.Edit);
        edits.Add(gone);
        return Made(edits, insert.Edit, insert.Local, words);
    }

    /// <summary>Moves a component one step up (-1) or down (+1): in a grid to the cell above or below (swapping with a
    /// one-cell component there), among ordered children one place; null at an end or in a BorderLayout.</summary>
    public static FormEdit? Step(FormDocumentModel model, FormNode node, int by)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(node);
        if (node.Parent is not { Kind: not FormNodeKind.Form } parent)
        {
            return null;
        }
        switch (HoldsOf(parent))
        {
            case FormHolds.Grid or FormHolds.GridBag:
                if (node.Constraints?.Grid is not { } grid)
                {
                    return null;
                }
                (int row, int column, int rowSpan, int columnSpan) = CellOf(node);
                (int rows, _) = CountsOf(parent);
                int to = by < 0 ? row - 1 : row + rowSpan;
                if (to < 0 || to >= rows)
                {
                    return null;
                }
                if (Occupant(parent, to, column, node) is not { } other)
                {
                    return Move(model, node, FormPlace.Cell(parent, to, column)) is { } moved ? moved with { Words = $"Move {node.SimpleName}" } : null;
                }
                if (CellOf(other) is not (_, _, 1, 1) || rowSpan != 1 || columnSpan != 1 || other.Constraints?.Grid is not { } theirs)
                {
                    return null;
                }
                Writer w = new(model);
                List<TextEdit> edits = [];
                SetAttributes(w, grid.Attributes, grid.Span.NameStart + 4, GridOrder, edits, ("row", Number(to)));
                SetAttributes(w, theirs.Attributes, theirs.Span.NameStart + 4, GridOrder, edits, ("row", Number(row)), ("column", Number(column)));
                return Made(edits, null, 0, $"Move {node.SimpleName}", node.NameStart);
            case FormHolds.Border or FormHolds.Placed or FormHolds.Nothing or FormHolds.ScrollPane:
                return null;
            default:
                int index = by < 0 ? node.Place - 1 : node.Place + 2;
                return index < 0 || index > parent.Children.Count ? null : Move(model, node, FormPlace.At(parent, index));
        }
    }

    /// <summary>Inserts an empty row (or column) into a grid container before an index (0 to its count), as
    /// IntelliJ's <i>Insert row before this</i> and <i>after this</i> do (<c>insertGridCells</c>): the children at or past
    /// it renumbered one on, those spanning across it spanning one more, and the count grown. The container is chosen
    /// after.</summary>
    public static FormEdit? InsertCells(FormDocumentModel model, FormNode grid, bool rows, int index)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(grid);
        (int rowCount, int columnCount) = CountsOf(grid);
        if (!IsGrid(grid) || index < 0 || index > (rows ? rowCount : columnCount))
        {
            return null;
        }
        Writer w = new(model);
        List<TextEdit> edits = [];
        Shift(w, grid, rows ? "row" : "column", rows ? "row-span" : "col-span", index, null, edits);
        Grow(w, grid, rows ? rowCount + 1 : rowCount, rows ? columnCount : columnCount + 1, edits);
        return Made(edits, null, 0, rows ? "Insert row" : "Insert column", grid.NameStart);
    }

    /// <summary>Splits a grid container's row (or column) in two, as IntelliJ's <i>Split row</i> does
    /// (<c>GridChangeUtil.splitCell</c>): a new one inserted after it, and every child whose span ends in it spanning one
    /// more, so the form looks the same with one more row to fill. The container is chosen after.</summary>
    public static FormEdit? SplitCell(FormDocumentModel model, FormNode grid, bool rows, int index)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(grid);
        (int rowCount, int columnCount) = CountsOf(grid);
        if (!IsGrid(grid) || index < 0 || index >= (rows ? rowCount : columnCount))
        {
            return null;
        }
        HashSet<FormNode> ending = [.. grid.Children.Where(c => c.Constraints?.Grid is not null && Along(c, rows).Start + Along(c, rows).Span == index + 1)];
        Writer w = new(model);
        List<TextEdit> edits = [];
        Shift(w, grid, rows ? "row" : "column", rows ? "row-span" : "col-span", index + 1, null, edits, ending);
        Grow(w, grid, rows ? rowCount + 1 : rowCount, rows ? columnCount : columnCount + 1, edits);
        return Made(edits, null, 0, rows ? "Split row" : "Split column", grid.NameStart);
    }

    /// <summary>The children of a grid container that deleting rows (or columns) takes with them: those lying
    /// wholly in them.</summary>
    public static IReadOnlyList<FormNode> HeldIn(FormNode grid, bool rows, IEnumerable<int> indices)
    {
        ArgumentNullException.ThrowIfNull(grid);
        ArgumentNullException.ThrowIfNull(indices);
        HashSet<int> gone = [.. indices];
        return [.. grid.Children.Where(c => c.Constraints?.Grid is not null
            && Enumerable.Range(Along(c, rows).Start, Along(c, rows).Span).All(gone.Contains))];
    }

    /// <summary>Deletes rows (or columns) of a grid container, as IntelliJ's <i>Delete row</i> does
    /// (<c>FormEditingUtil.deleteRowOrColumn</c>): the children lying wholly in them deleted (<see cref="HeldIn"/>; the
    /// designer asks first), those spanning into them spanning less, those past them renumbered back, and the count
    /// shrunk. Null where none of the indices is the grid's, or the grid would be left without a row (or column). The
    /// container is chosen after.</summary>
    public static FormEdit? DeleteCells(FormDocumentModel model, FormNode grid, bool rows, IEnumerable<int> indices)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(grid);
        ArgumentNullException.ThrowIfNull(indices);
        (int rowCount, int columnCount) = CountsOf(grid);
        int count = rows ? rowCount : columnCount;
        int[] gone = [.. indices.Where(i => i >= 0 && i < count).Distinct().Order()];
        if (!IsGrid(grid) || gone.Length == 0 || count - gone.Length < 1)
        {
            return null;
        }
        Writer w = new(model);
        List<TextEdit> edits = [];
        string at = rows ? "row" : "column";
        string span = rows ? "row-span" : "col-span";
        IReadOnlyList<FormNode> held = HeldIn(grid, rows, gone);
        foreach (FormNode child in grid.Children)
        {
            if (child.Constraints?.Grid is not { } constraint || held.Contains(child))
            {
                continue;
            }
            (int start, int spans) = Along(child, rows);
            int before = gone.Count(i => i < start);
            int inside = gone.Count(i => i >= start && i < start + spans);
            List<(string, string?)> values = [];
            if (before > 0)
            {
                values.Add((at, Number(start - before)));
            }
            if (inside > 0)
            {
                values.Add((span, Number(spans - inside)));
            }
            if (values.Count > 0)
            {
                SetAttributes(w, constraint.Attributes, constraint.Span.NameStart + 4, GridOrder, edits, [.. values]);
            }
        }
        if (held.Count > 0 && held.Count == grid.Children.Count
            && w.Inside(w.ElementAt(grid.Span.Start)!).FirstOrDefault(e => e.Name == "children") is { } children
            && OnlyWhitespaceOutside(w.Text, children, TextRange.FromBounds(held[0].Span.Start, held[^1].Span.End)))
        {
            // Every child gone: the container's <children/> written empty, as deleting its last one leaves it.
            edits.Add(new TextEdit(children.Start, children.End - children.Start, "<children/>"));
        }
        else
        {
            edits.AddRange(held.Select(node => Taken(w, node)));
        }
        Grow(w, grid, rows ? rowCount - gone.Length : rowCount, rows ? columnCount : columnCount - gone.Length, edits);
        string what = gone.Length == 1 ? at : string.Create(CultureInfo.InvariantCulture, $"{gone.Length} {at}s");
        return Made(edits, null, 0, $"Delete {what}", grid.NameStart);
    }

    /// <summary>Where each of a grid's rows (or columns) goes when some of them are moved to a place between two (a gap:
    /// 0 before the first, <paramref name="count"/> after the last), as IntelliJ's caption drag moves them
    /// (<c>GridChangeUtil.moveCells</c>): the moved ones side by side at the gap in their order, the others keeping
    /// theirs. Indexed by the old index, giving the new; null where nothing would change or the indices are not the
    /// grid's.</summary>
    public static int[]? CellsMoved(int count, IEnumerable<int> moved, int gap)
    {
        ArgumentNullException.ThrowIfNull(moved);
        int[] chosen = [.. moved.Distinct().Order()];
        if (chosen.Length == 0 || chosen[0] < 0 || chosen[^1] >= count || gap < 0 || gap > count)
        {
            return null;
        }
        HashSet<int> set = [.. chosen];
        IEnumerable<int> order = Enumerable.Range(0, gap).Where(i => !set.Contains(i))
            .Concat(chosen)
            .Concat(Enumerable.Range(gap, count - gap).Where(i => !set.Contains(i)));
        int[] map = new int[count];
        int at = 0;
        foreach (int old in order)
        {
            map[old] = at++;
        }
        return Enumerable.Range(0, count).All(i => map[i] == i) ? null : map;
    }

    /// <summary>Moves rows (or columns) of a grid container to a gap between two, with every component in
    /// them, as dragging their captions does in IntelliJ (<c>processCellsMoved</c> → <c>GridChangeUtil.moveCells</c>):
    /// the moved ones renumbered to the gap, side by side in their order, and the ones passed over renumbered the other
    /// way. A component spanning several rows moves by its rows as a whole; the move is refused (null) where its rows
    /// would no longer lie side by side (it spans the gap, or some of its rows move and others stay), and where nothing
    /// would change. The counts stay; the container is chosen after.</summary>
    public static FormEdit? MoveCells(FormDocumentModel model, FormNode grid, bool rows, IEnumerable<int> indices, int gap)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(grid);
        ArgumentNullException.ThrowIfNull(indices);
        (int rowCount, int columnCount) = CountsOf(grid);
        int[] chosen = [.. indices.Distinct().Order()];
        if (!IsGrid(grid) || CellsMoved(rows ? rowCount : columnCount, chosen, gap) is not { } map)
        {
            return null;
        }
        Writer w = new(model);
        List<TextEdit> edits = [];
        string at = rows ? "row" : "column";
        foreach (FormNode child in grid.Children)
        {
            if (child.Constraints?.Grid is not { } constraint)
            {
                continue;
            }
            (int start, int spans) = Along(child, rows);
            int[] now = [.. Enumerable.Range(start, spans).Select(i => i < map.Length ? map[i] : i)];
            int first = now.Min();
            if (now.Max() - first + 1 != spans)
            {
                // Cut in two by the move: IntelliJ would leave it straddling rows it no longer covers.
                return null;
            }
            if (first != start)
            {
                SetAttributes(w, constraint.Attributes, constraint.Span.NameStart + 4, GridOrder, edits, (at, Number(first)));
            }
        }
        string what = chosen.Length == 1 ? at : string.Create(CultureInfo.InvariantCulture, $"{chosen.Length} {at}s");
        return Made(edits, null, 0, $"Move {what}", grid.NameStart);
    }

    /// <summary>Whether each row (or column) of a grid can grow, as IntelliJ marks it with ↕ (or ↔): a component in it
    /// alone (a span of one) wants to grow that way. In GridLayoutManager its <c>vsize-policy</c> (or <c>hsize-policy</c>)
    /// has Want Grow (4). In GridBagLayout a row (or column) grows where the weight its layout gave it is more than 0, as
    /// IntelliJ's <c>RadGridBagLayoutManager</c> reads the layout's weights: from the previewer's <paramref name="cells"/>
    /// where each has its weight and there are as many as the grid has (a spanning child's weight counted where Swing
    /// puts it), else from the text, a span-1 child's <c>&lt;gridbag weighty&gt;</c> (or <c>weightx</c>) above 0.</summary>
    public static bool[] CellsGrow(FormNode grid, bool rows, IReadOnlyList<PreviewBand>? cells = null)
    {
        ArgumentNullException.ThrowIfNull(grid);
        (int rowCount, int columnCount) = CountsOf(grid);
        bool[] grows = new bool[rows ? rowCount : columnCount];
        bool gridBag = HoldsOf(grid) == FormHolds.GridBag;
        if (gridBag && cells is { } laid && laid.Count == grows.Length && laid.All(c => c.Weight is not null))
        {
            return [.. laid.Select(c => c.Weight > 0)];
        }
        foreach (FormNode child in grid.Children)
        {
            if (child.Constraints?.Grid is not { } constraint)
            {
                continue;
            }
            (int start, int spans) = Along(child, rows);
            bool wants = gridBag
                ? double.TryParse(child.Constraints.Of("gridbag")?.Attribute(rows ? "weighty" : "weightx"), NumberStyles.Float, CultureInfo.InvariantCulture, out double weight) && weight > 0
                : ((constraint.Number(rows ? "vsize-policy" : "hsize-policy") ?? 3) & 4) != 0;
            if (spans == 1 && start < grows.Length && wants)
            {
                grows[start] = true;
            }
        }
        return grows;
    }

    /// <summary>A child's row (or column) and its span that way.</summary>
    private static (int Start, int Span) Along(FormNode child, bool rows)
    {
        (int row, int column, int rowSpan, int columnSpan) = CellOf(child);
        return rows ? (row, rowSpan) : (column, columnSpan);
    }

    /// <summary>Sets a component's field name (<c>binding</c>), or removes it for null or empty; IntelliJ's mark of a
    /// name it made up (<c>default-binding</c>) goes either way. Null for a name that is no Java identifier or is another
    /// component's.</summary>
    public static FormEdit? SetBinding(FormDocumentModel model, FormNode node, string? binding)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(node);
        string? value = string.IsNullOrWhiteSpace(binding) ? null : binding.Trim();
        if (node.Kind == FormNodeKind.Form || node.Kind is FormNodeKind.HSpacer or FormNodeKind.VSpacer)
        {
            return null;
        }
        if (value is not null && (!IsIdentifier(value) || model.Nodes.Any(n => !ReferenceEquals(n, node) && n.Binding == value)))
        {
            return null;
        }
        Writer w = new(model);
        List<TextEdit> edits = [];
        if (value is null && node.CustomCreate)
        {
            SetAttributes(w, node.Attributes, AfterName(node), NodeOrder, edits, ("binding", null), ("default-binding", null), ("custom-create", null));
        }
        else
        {
            SetAttributes(w, node.Attributes, AfterName(node), NodeOrder, edits, ("binding", value), ("default-binding", null));
        }
        return Made(edits, null, 0, value is null ? "Remove field name" : "Set field name", node.NameStart);
    }

    /// <summary>Marks a component made by the bound class's <c>createUIComponents()</c> (<c>custom-create="true"</c>), or not.
    /// IntelliJ's form compiler requires a field binding for custom-created components, so enabling it on an unbound component
    /// returns null.</summary>
    public static FormEdit? SetCustomCreate(FormDocumentModel model, FormNode node, bool on)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(node);
        if (node.Kind is FormNodeKind.Form or FormNodeKind.HSpacer or FormNodeKind.VSpacer)
        {
            return null;
        }
        if (on && string.IsNullOrWhiteSpace(node.Binding))
        {
            return null;
        }
        Writer w = new(model);
        List<TextEdit> edits = [];
        SetAttributes(w, node.Attributes, AfterName(node), NodeOrder, edits, ("custom-create", on ? "true" : null));
        return Made(edits, null, 0, on ? "Set custom create" : "Remove custom create", node.NameStart);
    }

    /// <summary>Sets a property written with a value (<c>&lt;text value="Run Me"/&gt;</c>), or removes it for null; properties
    /// are kept in IntelliJ's order (by name), the last one gone leaving <c>&lt;properties/&gt;</c>.</summary>
    public static FormEdit? SetProperty(FormDocumentModel model, FormNode node, string name, string? value)
    {
        ArgumentNullException.ThrowIfNull(name);
        return PutProperty(model, node, name, value is null ? null : [$"<{name} value=\"{Escape(value)}\"/>"], value is null ? $"Remove {name}" : $"Set {name}");
    }

    /// <summary>Sets a combo box's or list's items (<c>&lt;model&gt;&lt;item value="…"/&gt;&lt;/model&gt;</c>), or removes them
    /// for none.</summary>
    public static FormEdit? SetItems(FormDocumentModel model, FormNode node, IReadOnlyList<string>? items)
    {
        ArgumentNullException.ThrowIfNull(model);
        if (items is not { Count: > 0 })
        {
            return PutProperty(model, node, "model", null, "Remove model");
        }
        string unit = new Writer(model).Unit;
        return PutProperty(model, node, "model", ["<model>", .. items.Select(i => $"{unit}<item value=\"{Escape(i)}\"/>"), "</model>"], "Set model");
    }

    /// <summary>Sets a component's font (<c>&lt;font name="Dialog" size="14" style="1"/&gt;</c>, each part left out where not
    /// given), or removes it where none is given.</summary>
    public static FormEdit? SetFont(FormDocumentModel model, FormNode node, string? name, int? size, int? style)
    {
        StringBuilder font = new("<font");
        if (!string.IsNullOrWhiteSpace(name))
        {
            font.Append(CultureInfo.InvariantCulture, $" name=\"{Escape(name.Trim())}\"");
        }
        if (size is { } points)
        {
            font.Append(CultureInfo.InvariantCulture, $" size=\"{points}\"");
        }
        if (style is { } kind)
        {
            font.Append(CultureInfo.InvariantCulture, $" style=\"{kind}\"");
        }
        bool none = font.Length == "<font".Length;
        return PutProperty(model, node, "font", none ? null : [font.Append("/>").ToString()], none ? "Remove font" : "Set font");
    }

    /// <summary>Sets one of a container's own attributes (<c>hgap</c>, <c>vgap</c>, <c>same-size-horizontally</c>…), or
    /// removes it for null.</summary>
    public static FormEdit? SetContainerAttribute(FormDocumentModel model, FormNode container, string name, string? value)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(container);
        if (!container.IsContainer || container.Kind == FormNodeKind.Form)
        {
            return null;
        }
        Writer w = new(model);
        List<TextEdit> edits = [];
        SetAttributes(w, container.Attributes, AfterName(container), NodeOrder, edits, (name, value));
        return Made(edits, null, 0, $"Set {name}", container.NameStart);
    }

    /// <summary>Sets a GridLayoutManager container's margins (<c>&lt;margin top left bottom right/&gt;</c>).</summary>
    public static FormEdit? SetMargin(FormDocumentModel model, FormNode container, FormMargin margin)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(container);
        ArgumentNullException.ThrowIfNull(margin);
        if (container.Kind != FormNodeKind.Grid || container.LayoutManager != FormCatalog.GridLayoutManager)
        {
            return null;
        }
        Writer w = new(model);
        string written = MarginElement(margin);
        FxmlElement start = w.ElementAt(container.Span.Start)!;
        List<FxmlElement> own = [.. w.Inside(start)];
        TextEdit edit;
        if (own.FirstOrDefault(e => e.Name == "margin") is { } existing)
        {
            if (w.Text[existing.Start..existing.End] == written)
            {
                return null;
            }
            edit = new TextEdit(existing.Start, existing.End - existing.Start, written);
        }
        else if (own.Count > 0 && IsLineLead(w.Text, own[0].Start))
        {
            edit = new TextEdit(LineStart(w.Text, own[0].Start), 0, IndentOf(w.Text, own[0].Start) + written + w.NewLine);
        }
        else
        {
            return null;
        }
        return Made([edit], null, 0, "Set margins", container.NameStart);
    }

    /// <summary>Sets a container's border title (<c>&lt;border type="none" title="Login"/&gt;</c>), or removes it for null.</summary>
    public static FormEdit? SetBorderTitle(FormDocumentModel model, FormNode container, string? title)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(container);
        if (!container.IsContainer || container.Kind == FormNodeKind.Form)
        {
            return null;
        }
        Writer w = new(model);
        string? value = string.IsNullOrEmpty(title) ? null : title;
        List<TextEdit> edits = [];
        if (container.Border is { } border)
        {
            SetAttributes(w, border.Attributes, border.Span.NameStart + "border".Length, BorderOrder, edits, ("title", value));
        }
        else if (value is not null && w.Inside(w.ElementAt(container.Span.Start)!).FirstOrDefault(e => e.Name is "children") is { } children && IsLineLead(w.Text, children.Start))
        {
            edits.Add(new TextEdit(LineStart(w.Text, children.Start), 0, $"{IndentOf(w.Text, children.Start)}<border type=\"none\" title=\"{Escape(value)}\"/>{w.NewLine}"));
        }
        return Made(edits, null, 0, value is null ? "Remove border title" : "Set border title", container.NameStart);
    }

    /// <summary>Sets a component's grid constraints (<c>row</c>, <c>anchor</c>, <c>hsize-policy</c>…, each removed for
    /// null), its grid's row and column counts grown where it now reaches past them.</summary>
    public static FormEdit? SetGrid(FormDocumentModel model, FormNode node, params (string Name, string? Value)[] values)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(node);
        if (node.Constraints?.Grid is not { } grid)
        {
            return null;
        }
        Writer w = new(model);
        List<TextEdit> edits = [];
        SetAttributes(w, grid.Attributes, grid.Span.NameStart + 4, GridOrder, edits, values);
        if (node.Parent is { } parent && IsGrid(parent))
        {
            (int row, int column, int rowSpan, int columnSpan) = CellOf(node);
            int Value(string name, int was) => values.FirstOrDefault(v => v.Name == name).Value is { } given && FormNode.Number(given) is { } read ? read : was;
            int nextRow = Value("row", row);
            int nextColumn = Value("column", column);
            int nextRowSpan = Value("row-span", rowSpan);
            int nextColSpan = Value("col-span", columnSpan);
            // Only a change of cells is checked against the siblings: a form where two share a cell (Swing lets
            // GridBag children overlap) still takes an anchor or fill.
            bool moved = (nextRow, nextColumn, nextRowSpan, nextColSpan) != (row, column, rowSpan, columnSpan);
            if (nextRow < 0 || nextColumn < 0 || nextRowSpan < 1 || nextColSpan < 1
                || (moved && OverlapsSibling(parent, nextRow, nextColumn, nextRowSpan, nextColSpan, node)))
            {
                return null;
            }
            (int rows, int columns) = CountsOf(parent);
            int reachRows = nextRow + nextRowSpan;
            int reachColumns = nextColumn + nextColSpan;
            if (HoldsOf(parent) == FormHolds.Grid)
            {
                SetAttributes(w, parent.Attributes, AfterName(parent), NodeOrder, edits,
                    ("row-count", reachRows > rows ? Number(reachRows) : parent.Attribute("row-count")),
                    ("column-count", reachColumns > columns ? Number(reachColumns) : parent.Attribute("column-count")));
            }
        }
        return Made(edits, null, 0, values.Length == 1 ? $"Set {values[0].Name}" : "Set constraints", node.NameStart);
    }

    /// <summary>Gives a grid child a new cell range (row, column, row span and column span) in one edit, as
    /// IntelliJ's span handles do (<c>ResizeProcessor</c>). Null where the range is the one it has, leaves the grid (the
    /// handles never grow it), or overlaps another child (<c>isGridSpanDropAllowed</c>). The child stays chosen.</summary>
    public static FormEdit? SetSpan(FormDocumentModel model, FormNode node, int row, int column, int rowSpan, int columnSpan)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(node);
        if (node.Parent is not { } grid || !IsGrid(grid) || node.Constraints?.Grid is null
            || CellOf(node) == (row, column, rowSpan, columnSpan) || !SpanIsFree(grid, row, column, rowSpan, columnSpan, node))
        {
            return null;
        }
        return SetGrid(model, node, ("row", Number(row)), ("column", Number(column)), ("row-span", Number(rowSpan)), ("col-span", Number(columnSpan)))
            is { } edit ? edit with { Words = $"Resize {node.SimpleName}" } : null;
    }

    /// <summary>Whether a cell range lies inside a grid container's rows and columns and no child other than
    /// <paramref name="except"/> is in any of its cells.</summary>
    public static bool SpanIsFree(FormNode grid, int row, int column, int rowSpan, int columnSpan, FormNode? except = null)
    {
        ArgumentNullException.ThrowIfNull(grid);
        (int rows, int columns) = CountsOf(grid);
        return row >= 0 && column >= 0 && rowSpan >= 1 && columnSpan >= 1 && row + rowSpan <= rows && column + columnSpan <= columns
            && !OverlapsSibling(grid, row, column, rowSpan, columnSpan, except);
    }

    /// <summary>Sets a component's minimum, preferred or maximum size in its grid constraint (<c>&lt;preferred-size
    /// width="150" height="-1"/&gt;</c>), or removes it for null or -1 × -1.</summary>
    public static FormEdit? SetSize(FormDocumentModel model, FormNode node, string which, FormSize? size)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(node);
        if (!Sizes.Contains(which) || node.Constraints?.Grid is not { } grid)
        {
            return null;
        }
        Writer w = new(model);
        FxmlElement holder = w.ElementAt(grid.Span.Start)!;
        List<FxmlElement> sizes = [.. w.Inside(holder).Where(e => Sizes.Contains(e.Name))];
        string? written = size is null || size is { Width: -1, Height: -1 }
            ? null
            : string.Create(CultureInfo.InvariantCulture, $"<{which} width=\"{size.Width}\" height=\"{size.Height}\"/>");
        TextEdit? edit = PutAmong(w, holder, sizes, which, written is null ? null : [written], e => Rank(Sizes, e));
        return edit is null ? null : Made([edit.Value], null, 0, written is null ? $"Remove {which}" : $"Set {which}", node.NameStart);
    }

    /// <summary>Gives a container another layout manager (one of <see cref="FormCatalog.LayoutManagers"/>): its layout's
    /// attributes as IntelliJ writes them new, its margin kept for GridLayoutManager alone, and each child's constraints
    /// as the new layout has them (a grid's cells kept by GridBagLayout and back; else one column of rows, BorderLayout's
    /// regions in turn, FlowLayout's order, CardLayout's cards).</summary>
    public static FormEdit? SetLayoutManager(FormDocumentModel model, FormNode container, string manager)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(container);
        if (container.Kind != FormNodeKind.Grid || !FormCatalog.LayoutManagers.Contains(manager) || container.LayoutManager == manager)
        {
            return null;
        }
        if (manager == FormCatalog.BorderLayout && container.Children.Count > FormCatalog.Regions.Count)
        {
            return null;
        }
        Writer w = new(model);
        string text = w.Text;
        FormHolds was = HoldsOf(container);
        List<TextEdit> edits = [];
        int columns = 1;
        int rows = Math.Max(1, container.Children.Count);
        bool keepCells = was is FormHolds.Grid or FormHolds.GridBag && manager is FormCatalog.GridLayoutManager or FormCatalog.GridBagLayout;
        if (keepCells)
        {
            (rows, columns) = CountsOf(container);
        }

        // The start tag: what names the container kept as written, the old layout's attributes taken out and the new
        // one's written after the last that names it.
        int rank = Rank(NodeOrder, "layout-manager");
        int from = container.Attributes.LastOrDefault(a => Rank(NodeOrder, a.Name) is >= 0 and var r && r < rank)?.End ?? AfterName(container);
        foreach (FormAttribute old in container.Attributes.Where(a => LayoutAttributes.Contains(a.Name)))
        {
            int cut = old.Start;
            while (cut > 0 && text[cut - 1] is ' ' or '\t')
            {
                cut--;
            }
            edits.Add(new TextEdit(cut, old.End - cut, string.Empty));
        }
        edits.Add(new TextEdit(from, 0, LayoutWritten(manager, rows, columns)));

        FxmlElement start = w.ElementAt(container.Span.Start)!;
        List<FxmlElement> own = [.. w.Inside(start)];
        FxmlElement? margin = own.FirstOrDefault(e => e.Name == "margin");
        if (manager == FormCatalog.GridLayoutManager && margin is null)
        {
            string marginXml = MarginElement(new FormMargin(0, 0, 0, 0));
            if (own.Count > 0 && IsLineLead(text, own[0].Start))
            {
                edits.Add(new TextEdit(LineStart(text, own[0].Start), 0, IndentOf(text, own[0].Start) + marginXml + w.NewLine));
            }
            else if (own.Count > 0)
            {
                edits.Add(new TextEdit(own[0].Start, 0, marginXml));
            }
            else if (!start.SelfClosing && start.EndTagStart >= start.StartTagEnd)
            {
                edits.Add(new TextEdit(start.StartTagEnd, 0, marginXml));
            }
        }
        else if (manager != FormCatalog.GridLayoutManager && margin is not null)
        {
            TextRange gone = WithLines(text, margin.Whole);
            edits.Add(new TextEdit(gone.Start, gone.Length, string.Empty));
        }

        for (int i = 0; i < container.Children.Count; i++)
        {
            FormNode child = container.Children[i];
            if (child.Constraints is not { } constraints)
            {
                continue;
            }
            (int row, int column) = keepCells ? (CellOf(child).Row, CellOf(child).Column) : (i, 0);
            List<string> made = manager switch
            {
                FormCatalog.BorderLayout => [$"<constraints border-constraint=\"{(i < FormCatalog.Regions.Count ? FormCatalog.Regions[i] : "Center")}\"/>"],
                FormCatalog.FlowLayout => ["<constraints/>"],
                FormCatalog.CardLayout => ["<constraints>", string.Create(CultureInfo.InvariantCulture, $"{w.Unit}<card name=\"Card{i + 1}\"/>"), "</constraints>"],
                _ => GridConstraints(w, row, column, keepCells ? child : null, DefaultsOf(child), manager == FormCatalog.GridBagLayout),
            };
            string written = string.Join(w.NewLine + IndentOf(text, constraints.Span.Start), made);
            if (written != text[constraints.Span.Start..constraints.Span.End])
            {
                edits.Add(new TextEdit(constraints.Span.Start, constraints.Span.End - constraints.Span.Start, written));
            }
        }
        return Made(edits, null, 0, "Set layout manager", container.NameStart);
    }

    /// <summary>A layout manager's attributes as IntelliJ writes them on a new container (each after a space).</summary>
    private static string LayoutWritten(string manager, int rows, int columns) => manager switch
    {
        FormCatalog.GridLayoutManager => string.Create(CultureInfo.InvariantCulture,
            $" layout-manager=\"GridLayoutManager\" row-count=\"{rows}\" column-count=\"{columns}\" same-size-horizontally=\"false\" same-size-vertically=\"false\" hgap=\"-1\" vgap=\"-1\""),
        FormCatalog.BorderLayout => " layout-manager=\"BorderLayout\" hgap=\"0\" vgap=\"0\"",
        FormCatalog.FlowLayout => " layout-manager=\"FlowLayout\" hgap=\"5\" vgap=\"5\" flow-align=\"1\"",
        FormCatalog.CardLayout => " layout-manager=\"CardLayout\" hgap=\"0\" vgap=\"0\"",
        _ => " layout-manager=\"GridBagLayout\"",
    };

    /// <summary>A new form's text, as IntelliJ's New GUI Form writes it: its root an unbound JPanel with the base layout
    /// manager given (one of <see cref="FormCatalog.LayoutManagers"/>; GridLayoutManager's 1 × 1 grid and margin), at
    /// IntelliJ's design place and size, bound to a class (<c>bind-to-class</c>) where one is given.</summary>
    public static string NewForm(string? bindToClass, string layoutManager, string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        string manager = FormCatalog.LayoutManagers.Contains(layoutManager) ? layoutManager : FormCatalog.GridLayoutManager;
        string bound = bindToClass is { Length: > 0 } named ? $" bind-to-class=\"{Escape(named)}\"" : string.Empty;
        string margin = manager == FormCatalog.GridLayoutManager ? "    <margin top=\"0\" left=\"0\" bottom=\"0\" right=\"0\"/>\n" : string.Empty;
        return "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n"
            + $"<form xmlns=\"{FormDocumentModel.Namespace}\" version=\"1\"{bound}>\n"
            + $"  <grid id=\"{id}\"{LayoutWritten(manager, 1, 1)}>\n"
            + margin
            + "    <constraints>\n"
            + "      <xy x=\"20\" y=\"20\" width=\"500\" height=\"400\"/>\n"
            + "    </constraints>\n"
            + "    <properties/>\n"
            + "    <border type=\"none\"/>\n"
            + "    <children/>\n"
            + "  </grid>\n"
            + "</form>\n";
    }

    /// <summary>A value as an attribute writes it between double quotes: <c>&amp;</c>, <c>&lt;</c>, <c>&gt;</c>, <c>"</c>
    /// and line breaks as entities, every other character (<c>→</c>) as it is.</summary>
    public static string Escape(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        StringBuilder written = new(value.Length);
        foreach (char c in value)
        {
            written.Append(c switch
            {
                '&' => "&amp;",
                '<' => "&lt;",
                '>' => "&gt;",
                '"' => "&quot;",
                '\n' => "&#10;",
                '\r' => "&#13;",
                _ => c.ToString(),
            });
        }
        return written.ToString();
    }

    /// <summary>A new id: five hex digits (<c>3fa9c</c>) no element of the form has.</summary>
    public static string NewId(FormDocumentModel model, Func<string>? ids = null)
    {
        ArgumentNullException.ThrowIfNull(model);
        HashSet<string> taken = [.. model.All.Select(n => n.Id).OfType<string>()];
        for (int tries = 0; ; tries++)
        {
            string id = tries < 64 && ids is not null ? ids() : Random.Shared.Next(0x10000, 0x100000).ToString("x5", CultureInfo.InvariantCulture);
            if (id.Length == 5 && id.All(Uri.IsHexDigit) && taken.Add(id))
            {
                return id;
            }
        }
    }

    /// <summary>The field IntelliJ binds a new component of a class to: its stem and the first number no other component's
    /// field has (<c>button1</c>, <c>textField2</c>).</summary>
    public static string SuggestBinding(FormDocumentModel model, string className)
    {
        ArgumentNullException.ThrowIfNull(model);
        string stem = FormCatalog.FieldStem(className);
        HashSet<string> taken = [.. model.Nodes.Select(n => n.Binding).OfType<string>()];
        for (int n = 1; ; n++)
        {
            string name = string.Create(CultureInfo.InvariantCulture, $"{stem}{n}");
            if (!taken.Contains(name))
            {
                return name;
            }
        }
    }

    /// <summary>Whether a name is a valid Java field identifier (and no keyword or Java 9+ underscore).</summary>
    public static bool IsIdentifier(string? name) =>
        name is { Length: > 0 } && (char.IsLetter(name[0]) || name[0] is '_' or '$') && name.All(c => char.IsLetterOrDigit(c) || c is '_' or '$')
        && !Keywords.Contains(name);

    private static readonly HashSet<string> Keywords =
    [
        "abstract", "assert", "boolean", "break", "byte", "case", "catch", "char", "class", "const", "continue", "default", "do",
        "double", "else", "enum", "extends", "final", "finally", "float", "for", "goto", "if", "implements", "import",
        "instanceof", "int", "interface", "long", "native", "new", "package", "private", "protected", "public", "return",
        "short", "static", "strictfp", "super", "switch", "synchronized", "this", "throw", "throws", "transient", "try",
        "void", "volatile", "while", "true", "false", "null", "_",
    ];

    /// <summary>A component's default constraints: its palette entry's (a spacer's by its kind), else a container's.</summary>
    private static Defaults DefaultsOf(FormNode node)
    {
        FormPaletteEntry? entry = node.Kind switch
        {
            FormNodeKind.HSpacer => FormCatalog.Entry("HSpacer"),
            FormNodeKind.VSpacer => FormCatalog.Entry("VSpacer"),
            FormNodeKind.Grid or FormNodeKind.Xy => FormCatalog.Entry("JPanel"),
            _ => FormCatalog.EntryOf(node.ClassName),
        };
        return entry is null ? new Defaults(3, 3, 0, 3, null) : new Defaults(entry.VSizePolicy, entry.HSizePolicy, entry.Anchor, entry.Fill, entry.PreferredSize);
    }

    /// <summary>Checks a place takes a component (<paramref name="moving"/> passed over as it leaves), and gives the cell,
    /// or region, it goes to, with the edits its grid needs first: siblings renumbered for a new row or column, and the
    /// counts grown.</summary>
    private static bool Placed(Writer w, FormPlace place, FormNode? moving, List<TextEdit> edits, out int row, out int column, out string? region)
    {
        FormNode container = place.Container;
        row = column = 0;
        region = null;
        switch (HoldsOf(container))
        {
            case FormHolds.Grid or FormHolds.GridBag:
                FormPlace grid = place.Kind is FormPlaceKind.Index or FormPlaceKind.Region ? PlaceIn(container) ?? place : place;
                (int rows, int columns) = CountsOf(container);
                row = Math.Max(0, grid.Row);
                column = Math.Max(0, grid.Column);
                switch (grid.Kind)
                {
                    case FormPlaceKind.Cell:
                        if (Occupant(container, row, column, moving) is not null)
                        {
                            return false;
                        }
                        Grow(w, container, Math.Max(rows, row + 1), Math.Max(columns, column + 1), edits);
                        return true;
                    case FormPlaceKind.NewRow:
                        row = Math.Min(row, rows);
                        if (!GridPlaceIsFree(container, FormPlace.NewRow(container, row, column), moving))
                        {
                            return false;
                        }
                        Shift(w, container, "row", "row-span", row, moving, edits, SpreadOf(container, grid with { Row = row }, moving));
                        Grow(w, container, rows + 1, Math.Max(columns, column + 1), edits);
                        return true;
                    case FormPlaceKind.NewColumn:
                        column = Math.Min(column, columns);
                        if (!GridPlaceIsFree(container, FormPlace.NewColumn(container, row, column), moving))
                        {
                            return false;
                        }
                        Shift(w, container, "column", "col-span", column, moving, edits, SpreadOf(container, grid with { Column = column }, moving));
                        Grow(w, container, Math.Max(rows, row + 1), columns + 1, edits);
                        return true;
                    default:
                        return false;
                }
            case FormHolds.Border:
                region = place.Region ?? FreeRegion(container, moving);
                return region is not null && RegionHolder(container, region, moving) is null;
            case FormHolds.ScrollPane:
                return !container.Children.Any(c => !ReferenceEquals(c, moving));
            case FormHolds.SplitPane:
                region = FreeSide(container, moving);
                return region is not null;
            case FormHolds.Flow or FormHolds.Card or FormHolds.TabbedPane or FormHolds.ToolBar:
                return true;
            default:
                return false;
        }
    }

    /// <summary>A split pane's side with nothing on it (left, then right), or null.</summary>
    private static string? FreeSide(FormNode container, FormNode? except = null)
    {
        HashSet<string> taken = [.. container.Children.Where(c => !ReferenceEquals(c, except)).Select(c => c.Constraints?.Of("splitpane")?.Attribute("position") ?? "left")];
        return new[] { "left", "right" }.FirstOrDefault(side => !taken.Contains(side));
    }

    /// <summary>Whether placing a 1×1 component at <paramref name="place"/> in <paramref name="grid"/> leaves no
    /// sibling overlapping its destination cell after any row/column shift (including components spanning across an
    /// inserted row or column).</summary>
    public static bool GridPlaceIsFree(FormNode grid, FormPlace place, FormNode? except = null)
    {
        (int rows, int columns) = CountsOf(grid);
        int row = Math.Max(0, place.Row);
        int column = Math.Max(0, place.Column);
        if (place.Kind == FormPlaceKind.Cell)
        {
            return Occupant(grid, row, column, except) is null;
        }
        int insertRow = place.Kind == FormPlaceKind.NewRow ? Math.Min(row, rows) : -1;
        int insertCol = place.Kind == FormPlaceKind.NewColumn ? Math.Min(column, columns) : -1;
        foreach (FormNode child in grid.Children)
        {
            if (ReferenceEquals(child, except) || child.Constraints?.Grid is null)
            {
                continue;
            }
            (int r, int c, int rs, int cs) = CellOf(child);
            if (insertRow >= 0)
            {
                if (r >= insertRow) r++;
                else if (r + rs > insertRow) rs++;
            }
            if (insertCol >= 0)
            {
                if (c >= insertCol) c++;
                else if (c + cs > insertCol) cs++;
            }
            if (row >= r && row < r + rs && column >= c && column < c + cs)
            {
                return false;
            }
        }
        return true;
    }

    private static bool OverlapsSibling(FormNode grid, int row, int column, int rowSpan, int columnSpan, FormNode? except)
    {
        foreach (FormNode child in grid.Children)
        {
            if (ReferenceEquals(child, except) || child.Constraints?.Grid is null)
            {
                continue;
            }
            (int r, int c, int rs, int cs) = CellOf(child);
            if (row < r + rs && row + rowSpan > r && column < c + cs && column + columnSpan > c)
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>The children of a grid that span over a new row or column going in beside <see cref="FormPlace.Beside"/>
    /// (IntelliJ's <c>GridSpanInsertProcessor</c>): those outside the new component's column (for a row) or row (for a
    /// column) whose span ends where the new one goes in, where the component beside it ends there too; or those that
    /// start there, where it starts there. Empty for a plain insert, or where none share the component's line.</summary>
    public static IReadOnlySet<FormNode> SpreadOf(FormNode grid, FormPlace place, FormNode? moving = null)
    {
        ArgumentNullException.ThrowIfNull(grid);
        ArgumentNullException.ThrowIfNull(place);
        HashSet<FormNode> spread = [];
        if (place.Beside is not { } beside || ReferenceEquals(beside, moving) || place.Kind is not (FormPlaceKind.NewRow or FormPlaceKind.NewColumn))
        {
            return spread;
        }
        bool rows = place.Kind == FormPlaceKind.NewRow;
        (int Start, int End, int CrossStart, int CrossEnd) Range(FormNode node)
        {
            (int r, int c, int rs, int cs) = CellOf(node);
            return rows ? (r, r + rs, c, c + cs) : (c, c + cs, r, r + rs);
        }
        int index = rows ? place.Row : place.Column;
        int cross = rows ? place.Column : place.Row;
        (int start, int end, _, _) = Range(beside);
        bool after = end == index;
        bool before = start == index;
        if (!after && !before)
        {
            return spread;
        }
        foreach (FormNode child in grid.Children)
        {
            if (ReferenceEquals(child, beside) || ReferenceEquals(child, moving) || child.Constraints?.Grid is null)
            {
                continue;
            }
            (int childStart, int childEnd, int crossStart, int crossEnd) = Range(child);
            if (cross >= crossStart && cross < crossEnd)
            {
                continue;
            }
            if ((after && childEnd == index) || (before && childStart == index))
            {
                spread.Add(child);
            }
        }
        return spread;
    }

    /// <summary>A grid's children at or past an index renumbered one on, and those spanning across it spanning one more;
    /// those in <paramref name="spread"/> stay where they are and span one more.</summary>
    private static void Shift(Writer w, FormNode grid, string at, string span, int index, FormNode? except, List<TextEdit> edits, IReadOnlySet<FormNode>? spread = null)
    {
        foreach (FormNode child in grid.Children)
        {
            if (ReferenceEquals(child, except) || child.Constraints?.Grid is not { } constraint)
            {
                continue;
            }
            int place = Math.Max(0, constraint.Number(at) ?? 0);
            int spans = Math.Max(1, constraint.Number(span) ?? 1);
            if (spread?.Contains(child) == true)
            {
                SetAttributes(w, constraint.Attributes, constraint.Span.NameStart + 4, GridOrder, edits, (span, Number(spans + 1)));
            }
            else if (place >= index)
            {
                SetAttributes(w, constraint.Attributes, constraint.Span.NameStart + 4, GridOrder, edits, (at, Number(place + 1)));
            }
            else if (place + spans > index)
            {
                SetAttributes(w, constraint.Attributes, constraint.Span.NameStart + 4, GridOrder, edits, (span, Number(spans + 1)));
            }
        }
    }

    /// <summary>A grid's counts set where they change (none for GridBagLayout, which writes none).</summary>
    private static void Grow(Writer w, FormNode grid, int rows, int columns, List<TextEdit> edits)
    {
        if (HoldsOf(grid) == FormHolds.GridBag)
        {
            return;
        }
        SetAttributes(w, grid.Attributes, AfterName(grid), NodeOrder, edits,
            ("row-count", grid.RowCount == rows ? grid.Attribute("row-count") : Number(rows)),
            ("column-count", grid.ColumnCount == columns ? grid.Attribute("column-count") : Number(columns)));
    }

    /// <summary>A component's <c>&lt;constraints&gt;</c> as a container's layout writes it, as lines.</summary>
    private static List<string> Constraints(Writer w, FormNode container, int row, int column, string? region, Defaults defaults)
    {
        string u = w.Unit;
        switch (HoldsOf(container))
        {
            case FormHolds.Grid:
                return GridConstraints(w, row, column, null, defaults, gridBag: false);
            case FormHolds.GridBag:
                return GridConstraints(w, row, column, null, defaults, gridBag: true);
            case FormHolds.Border:
                return [$"<constraints border-constraint=\"{region ?? "Center"}\"/>"];
            case FormHolds.TabbedPane:
                return ["<constraints>", $"{u}<tabbedpane title=\"Untitled\"/>", "</constraints>"];
            case FormHolds.SplitPane:
                return ["<constraints>", $"{u}<splitpane position=\"{region ?? "left"}\"/>", "</constraints>"];
            case FormHolds.Card:
                HashSet<string> names = [.. container.Children.Select(c => c.Constraints?.Of("card")?.Attribute("name")).OfType<string>()];
                int n = 1;
                while (names.Contains(string.Create(CultureInfo.InvariantCulture, $"Card{n}")))
                {
                    n++;
                }
                return ["<constraints>", string.Create(CultureInfo.InvariantCulture, $"{u}<card name=\"Card{n}\"/>"), "</constraints>"];
            default:
                return ["<constraints/>"];
        }
    }

    /// <summary>A grid constraint at a cell (another's policies, sizes and spans kept where it is given, else the
    /// defaults), with GridBagLayout's weights after it where asked.</summary>
    private static List<string> GridConstraints(Writer w, int row, int column, FormNode? from, Defaults defaults, bool gridBag)
    {
        string u = w.Unit;
        FormConstraint? was = from?.Constraints?.Grid;
        string Of(string name, int otherwise) => was?.Attribute(name) ?? Number(otherwise);
        string head = string.Create(CultureInfo.InvariantCulture,
            $"<grid row=\"{row}\" column=\"{column}\" row-span=\"{Of("row-span", 1)}\" col-span=\"{Of("col-span", 1)}\" vsize-policy=\"{Of("vsize-policy", defaults.V)}\" hsize-policy=\"{Of("hsize-policy", defaults.H)}\" anchor=\"{Of("anchor", defaults.Anchor)}\" fill=\"{Of("fill", defaults.Fill)}\" indent=\"{Of("indent", 0)}\" use-parent-layout=\"{was?.Attribute("use-parent-layout") ?? "false"}\"");
        List<string> sizes = [];
        foreach ((string name, FormSize? size) in new[] { ("minimum-size", was?.MinimumSize), ("preferred-size", was is null ? defaults.Preferred : was.PreferredSize), ("maximum-size", was?.MaximumSize) })
        {
            if (size is not null)
            {
                sizes.Add(string.Create(CultureInfo.InvariantCulture, $"{u}{u}<{name} width=\"{size.Width}\" height=\"{size.Height}\"/>"));
            }
        }
        List<string> lines = ["<constraints>"];
        if (sizes.Count == 0)
        {
            lines.Add($"{u}{head}/>");
        }
        else
        {
            lines.Add($"{u}{head}>");
            lines.AddRange(sizes);
            lines.Add($"{u}</grid>");
        }
        if (gridBag)
        {
            lines.Add($"{u}<gridbag weightx=\"0.0\" weighty=\"0.0\"/>");
        }
        lines.Add("</constraints>");
        return lines;
    }

    /// <summary>A new component's element, as lines.</summary>
    private static List<string> NewElement(Writer w, FormPaletteEntry entry, string id, string? binding, List<string> constraints)
    {
        string u = w.Unit;
        string bound = binding is null ? string.Empty : $" binding=\"{binding}\" default-binding=\"true\"";
        IEnumerable<string> Inner(IEnumerable<string> lines) => lines.Select(l => u + l);
        switch (entry.Element)
        {
            case "hspacer" or "vspacer":
                return [$"<{entry.Element} id=\"{id}\">", .. Inner(constraints), $"</{entry.Element}>"];
            case "grid":
                return
                [
                    $"<grid id=\"{id}\"{bound} layout-manager=\"GridLayoutManager\" row-count=\"1\" column-count=\"1\" same-size-horizontally=\"false\" same-size-vertically=\"false\" hgap=\"-1\" vgap=\"-1\">",
                    u + MarginElement(new FormMargin(0, 0, 0, 0)),
                    .. Inner(constraints),
                    $"{u}<properties/>",
                    $"{u}<border type=\"none\"/>",
                    $"{u}<children/>",
                    "</grid>",
                ];
            case "scrollpane" or "tabbedpane" or "splitpane" or "toolbar":
                return [$"<{entry.Element} id=\"{id}\"{bound}>", .. Inner(constraints), $"{u}<properties/>", $"{u}<border type=\"none\"/>", $"{u}<children/>", $"</{entry.Element}>"];
            default:
                List<string> properties = entry.Text is { } text ? [$"{u}<properties>", $"{u}{u}<text value=\"{Escape(text)}\"/>", $"{u}</properties>"] : [$"{u}<properties/>"];
                return [$"<component id=\"{id}\" class=\"{entry.ClassName}\"{bound}>", .. Inner(constraints), .. properties, "</component>"];
        }
    }

    private static string MarginElement(FormMargin margin) => string.Create(CultureInfo.InvariantCulture,
        $"<margin top=\"{margin.Top}\" left=\"{margin.Left}\" bottom=\"{margin.Bottom}\" right=\"{margin.Right}\"/>");

    /// <summary>Puts a property's element (lines) in a component's <c>&lt;properties&gt;</c>, in its place by name, or takes
    /// it out for null.</summary>
    private static FormEdit? PutProperty(FormDocumentModel model, FormNode node, string name, IReadOnlyList<string>? lines, string words)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(node);
        if (node.Kind is FormNodeKind.Form or FormNodeKind.HSpacer or FormNodeKind.VSpacer or FormNodeKind.NestedForm)
        {
            return null;
        }
        Writer w = new(model);
        FxmlElement parent = w.ElementAt(node.Span.Start)!;
        List<FxmlElement> own = [.. w.Inside(parent)];
        if (own.FirstOrDefault(e => e.Name == "properties") is not { } holder)
        {
            if (lines is null)
            {
                return null;
            }
            List<string> created = ["<properties>", .. lines.Select(l => w.Unit + l), "</properties>"];
            int after = own.FindIndex(e => e.Name is "border" or "children");
            if (after < 0)
            {
                after = own.Count;
            }
            (TextEdit Edit, int Local)? placed = Spot(w, parent, own, after, created);
            return placed is null ? null : Made([placed.Value.Edit], null, 0, words, node.NameStart);
        }
        List<FxmlElement> properties = [.. w.Inside(holder)];
        TextEdit? edit = PutAmong(w, holder, properties, name, lines, null);
        return edit is null ? null : Made([edit.Value], null, 0, words, node.NameStart);
    }

    /// <summary>Puts an element (lines) among a holder's elements, replacing the one of its name, else before the first
    /// that comes after it (by <paramref name="rank"/>, else by name), a self-closing holder opened for it; or takes the
    /// one of its name out for null, a holder left empty (with no comments or other text) written self-closing. Null
    /// where nothing changes.</summary>
    private static TextEdit? PutAmong(Writer w, FxmlElement holder, IReadOnlyList<FxmlElement> among, string name, IReadOnlyList<string>? lines, Func<string, int>? rank)
    {
        string text = w.Text;
        FxmlElement? existing = among.FirstOrDefault(e => e.Name == name);
        if (lines is null)
        {
            if (existing is null)
            {
                return null;
            }
            if (among.Count == 1 && OnlyWhitespaceOutside(text, holder, existing.Whole))
            {
                int close = holder.StartTagEnd - 1;
                return new TextEdit(close, holder.End - close, "/>");
            }
            TextRange gone = WithLines(text, existing.Whole);
            return new TextEdit(gone.Start, gone.Length, string.Empty);
        }
        if (existing is not null)
        {
            string written = string.Join(w.NewLine + IndentOf(text, existing.Start), lines);
            return written == text[existing.Start..existing.End] ? null : new TextEdit(existing.Start, existing.End - existing.Start, written);
        }
        int Rank(string n) => rank?.Invoke(n) ?? 0;
        FxmlElement? after = among.FirstOrDefault(e => rank is not null ? Rank(e.Name) > Rank(name) : string.CompareOrdinal(e.Name, name) > 0);
        return Spot(w, holder, among, after is null ? among.Count : among.ToList().IndexOf(after), lines)?.Edit;
    }

    /// <summary>Writes lines as a new child of a container (at an index of its children, -1 for the end) in its
    /// <c>&lt;children&gt;</c>.</summary>
    private static (TextEdit Edit, int Local)? InsertChild(Writer w, FormNode container, int index, IReadOnlyList<string> lines)
    {
        if (w.Inside(w.ElementAt(container.Span.Start)!).FirstOrDefault(e => e.Name == "children") is not { } children)
        {
            return null;
        }
        List<FxmlElement> among = [.. container.Children.Select(c => w.ElementAt(c.Span.Start)!)];
        return Spot(w, children, among, index < 0 || index > among.Count ? among.Count : index, lines);
    }

    /// <summary>Where lines go among a holder's elements at an index: on lines of their own before the one at the index,
    /// after the last, or inside a holder with none (a self-closing one opened); and where in the edit the first line's
    /// element has its name.</summary>
    private static (TextEdit Edit, int Local)? Spot(Writer w, FxmlElement holder, IReadOnlyList<FxmlElement> among, int index, IReadOnlyList<string> lines)
    {
        string text = w.Text;
        string holderIndent = IndentOf(text, holder.Start);
        string indent = among.Count > 0 && IsLineLead(text, among[0].Start) ? IndentOf(text, among[0].Start) : holderIndent + w.Unit;
        string body = string.Join(w.NewLine + indent, lines);
        if (among.Count > 0)
        {
            if (index < among.Count)
            {
                return IsLineLead(text, among[index].Start)
                    ? (new TextEdit(LineStart(text, among[index].Start), 0, indent + body + w.NewLine), indent.Length + 1)
                    : (new TextEdit(among[index].Start, 0, body + " "), 1);
            }
            return (new TextEdit(among[^1].End, 0, w.NewLine + indent + body), w.NewLine.Length + indent.Length + 1);
        }
        if (holder.SelfClosing)
        {
            int from = holder.StartTagEnd - 2;
            while (from > holder.NameStart && text[from - 1] is ' ' or '\t' or '\r' or '\n')
            {
                from--;
            }
            string open = ">" + w.NewLine + indent;
            return (new TextEdit(from, holder.StartTagEnd - from, open + body + w.NewLine + holderIndent + $"</{holder.Name}>"), open.Length + 1);
        }
        if (holder.EndTagStart < holder.StartTagEnd || holder.EndTagStart >= text.Length || string.CompareOrdinal(text, holder.EndTagStart, "</" + holder.Name, 0, holder.Name.Length + 2) != 0)
        {
            return null;
        }
        string lead = w.NewLine + indent;
        if (IsWhitespace(text, holder.StartTagEnd, holder.EndTagStart))
        {
            return (new TextEdit(holder.StartTagEnd, holder.EndTagStart - holder.StartTagEnd, lead + body + w.NewLine + holderIndent), lead.Length + 1);
        }
        int insertAt = IsLineLead(text, holder.EndTagStart) ? LineStart(text, holder.EndTagStart) : holder.EndTagStart;
        string prefix = insertAt < holder.EndTagStart ? indent : lead;
        string suffix = insertAt < holder.EndTagStart ? w.NewLine : w.NewLine + holderIndent;
        return (new TextEdit(insertAt, 0, prefix + body + suffix), prefix.Length + 1);
    }

    /// <summary>What taking a component out removes: its element with the lines it has to itself, or, where it is its
    /// container's only child and nothing else (such as comments) is inside <c>&lt;children&gt;</c>, the container's whole
    /// <c>&lt;children&gt;</c> written empty.</summary>
    private static TextEdit Taken(Writer w, FormNode node)
    {
        FormNode parent = node.Parent!;
        if (parent.Children.Count == 1 && w.Inside(w.ElementAt(parent.Span.Start)!).FirstOrDefault(e => e.Name == "children") is { } children
            && OnlyWhitespaceOutside(w.Text, children, node.Span.Whole))
        {
            return new TextEdit(children.Start, children.End - children.Start, "<children/>");
        }
        TextRange gone = WithLines(w.Text, node.Span.Whole);
        return new TextEdit(gone.Start, gone.Length, string.Empty);
    }

    private static bool OnlyWhitespaceOutside(string text, FxmlElement holder, TextRange removed) =>
        holder.EndTagStart >= holder.StartTagEnd
        && IsWhitespace(text, holder.StartTagEnd, removed.Start)
        && IsWhitespace(text, removed.End, holder.EndTagStart);

    private static bool IsWhitespace(string text, int start, int end)
    {
        for (int i = Math.Max(0, start); i < Math.Min(text.Length, end); i++)
        {
            if (!char.IsWhiteSpace(text[i]))
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>Sets and removes (a null value) attributes of a start tag: a value replaced inside its quotes, an attribute
    /// added after the last one before it in <paramref name="order"/> (else after the tag's name), one removed with the
    /// space before it.</summary>
    private static void SetAttributes(Writer w, IReadOnlyList<FormAttribute> attributes, int afterName, IReadOnlyList<string> order, List<TextEdit> edits, params (string Name, string? Value)[] values)
    {
        string text = w.Text;
        Dictionary<int, StringBuilder> added = [];
        foreach ((string name, string? value) in values)
        {
            FormAttribute? attribute = attributes.FirstOrDefault(a => a.Name == name);
            if (attribute is not null)
            {
                if (value is null)
                {
                    int start = attribute.Start;
                    while (start > 0 && text[start - 1] is ' ' or '\t')
                    {
                        start--;
                    }
                    edits.Add(new TextEdit(start, attribute.End - start, string.Empty));
                }
                else if (attribute.Value != value && attribute.ValueStart >= 0)
                {
                    char quote = attribute.End > attribute.ValueStart && text[attribute.End - 1] is '"' or '\'' ? text[attribute.End - 1] : '"';
                    int close = attribute.End > attribute.ValueStart && text[attribute.End - 1] == quote ? attribute.End - 1 : attribute.End;
                    string escaped = quote == '\'' ? Escape(value).Replace("'", "&apos;", StringComparison.Ordinal) : Escape(value);
                    edits.Add(new TextEdit(attribute.ValueStart, close - attribute.ValueStart, escaped));
                }
                continue;
            }
            if (value is null)
            {
                continue;
            }
            int rank = Rank(order, name);
            FormAttribute? before = rank < 0 ? attributes.LastOrDefault() : attributes.LastOrDefault(a => Rank(order, a.Name) is >= 0 and var r && r < rank);
            int at = before?.End ?? afterName;
            if (!added.TryGetValue(at, out StringBuilder? inserted))
            {
                added[at] = inserted = new StringBuilder();
            }
            inserted.Append(CultureInfo.InvariantCulture, $" {name}=\"{Escape(value)}\"");
        }
        foreach ((int at, StringBuilder inserted) in added)
        {
            // An attribute added where another is removed goes in the same edit, so no two edits share a place.
            int removed = edits.FindIndex(e => e.Start == at && e.Length == 0);
            if (removed >= 0)
            {
                edits[removed] = new TextEdit(at, 0, edits[removed].Text + inserted);
                continue;
            }
            edits.Add(new TextEdit(at, 0, inserted.ToString()));
        }
    }

    private static int AfterName(FormNode node) => node.Span.NameStart + node.Element.Length;

    private static IReadOnlyList<FormAttribute> AttributesOf(FxmlElement? element) =>
        element is null ? [] : [.. element.Attributes.Select(a => new FormAttribute(a.Name, WebUtility.HtmlDecode(a.Value), a.Start, a.ValueStart, a.End))];

    /// <summary>The edits sorted (an insertion before a deletion at the same place, as the document takes them), with where
    /// the inserted element's name, or the one given, ends up once all are made; null for none.</summary>
    private static FormEdit? Made(List<TextEdit> edits, TextEdit? insert, int local, string words, int fixedSelect = -1)
    {
        if (edits.Count == 0)
        {
            return null;
        }
        TextEdit[] sorted = [.. edits.OrderBy(e => e.Start).ThenBy(e => e.Length)];
        if (insert is not { } inserted)
        {
            int shifted = fixedSelect;
            foreach (TextEdit edit in sorted.Where(e => e.Start < fixedSelect))
            {
                shifted += edit.Text.Length - edit.Length;
            }
            return new FormEdit(sorted, shifted, words);
        }
        int select = inserted.Start + local;
        foreach (TextEdit edit in sorted.Where(e => e != inserted && e.Start <= inserted.Start && (e.Start < inserted.Start || e.Length == 0)))
        {
            select += edit.Text.Length - edit.Length;
        }
        return new FormEdit(sorted, select, words);
    }

    /// <summary>An element's lines, the indentation of the line it starts on taken off each after the first.</summary>
    private static string[] Reindented(string own, string indent)
    {
        string[] lines = own.Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i].TrimEnd('\r');
            lines[i] = i > 0 && line.StartsWith(indent, StringComparison.Ordinal) ? line[indent.Length..] : line;
        }
        return lines;
    }

    /// <summary>A range grown to the whole lines it has to itself, with the line break after them.</summary>
    private static TextRange WithLines(string text, TextRange range)
    {
        if (!IsLineLead(text, range.Start))
        {
            return range;
        }
        int after = range.End;
        while (after < text.Length && text[after] is ' ' or '\t' or '\r')
        {
            after++;
        }
        if (after < text.Length && text[after] != '\n')
        {
            return range;
        }
        return TextRange.FromBounds(LineStart(text, range.Start), Math.Min(text.Length, after + 1));
    }

    /// <summary>Where a name stands in an order, or -1.</summary>
    private static int Rank(IReadOnlyList<string> order, string name)
    {
        for (int i = 0; i < order.Count; i++)
        {
            if (order[i] == name)
            {
                return i;
            }
        }
        return -1;
    }

    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static int LineStart(string text, int at) => at <= 0 ? 0 : text.LastIndexOf('\n', at - 1) + 1;

    /// <summary>Whether only spaces and tabs come before an offset on its line.</summary>
    private static bool IsLineLead(string text, int at)
    {
        for (int i = at - 1; i >= 0; i--)
        {
            if (text[i] == '\n')
            {
                return true;
            }
            if (text[i] is not (' ' or '\t'))
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>The spaces and tabs a line starts with.</summary>
    private static string IndentOf(string text, int at)
    {
        int start = LineStart(text, at);
        int end = start;
        while (end < text.Length && text[end] is ' ' or '\t')
        {
            end++;
        }
        return text[start..end];
    }

    /// <summary>A component's default constraints: its size policies, anchor, fill and preferred size.</summary>
    private sealed record Defaults(int V, int H, int Anchor, int Fill, FormSize? Preferred);

    /// <summary>The text as the edits read it: its elements (scanned once), its line ending, and one level's indentation
    /// (the root's under the form's, else IntelliJ's two spaces).</summary>
    private sealed class Writer
    {
        private readonly IReadOnlyList<FxmlElement> elements;
        private readonly Dictionary<int, int> byStart = [];

        public Writer(FormDocumentModel model)
        {
            Text = model.Text;
            elements = FxmlElements.Scan(Text);
            for (int i = 0; i < elements.Count; i++)
            {
                byStart.TryAdd(elements[i].Start, i);
            }
            NewLine = Text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
            Unit = model.Root is { } root && IsLineLead(Text, root.Span.Start) && IndentOf(Text, root.Span.Start) is { Length: > 0 } level ? level : "  ";
        }

        public string Text { get; }

        public string NewLine { get; }

        public string Unit { get; }

        public FxmlElement? ElementAt(int start) => byStart.TryGetValue(start, out int i) ? elements[i] : null;

        /// <summary>An element's own child elements, in order.</summary>
        public IEnumerable<FxmlElement> Inside(FxmlElement element)
        {
            if (!byStart.TryGetValue(element.Start, out int index))
            {
                yield break;
            }
            for (int i = index + 1; i < elements.Count && elements[i].Start < element.End; i++)
            {
                if (elements[i].Parent == index)
                {
                    yield return elements[i];
                }
            }
        }
    }
}
