using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Passenger.Core;
using Passenger.Editor;
using Passenger.Text;
using WayfarerWanderer.App.Designer;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Docking;

namespace WayfarerWanderer.App.Forms;

/// <summary>What a form designer drag carries: a palette entry to insert, or a component of the form to move.</summary>
public sealed record FormCarried(FormPaletteEntry? Entry, FormNode? Node);

/// <summary>A grid child's selection handle dragged: the child, the handle, where the press was and the
/// child's box then, both in the design's units.</summary>
public sealed record FormSpanDrag(FormNode Node, DesignerHandle Handle, Point From, Rect Box);

/// <summary>Chosen rows (or columns) of a grid container dragged by their captions.</summary>
public sealed record FormCellsDrag(FormNode Grid, bool Rows, IReadOnlyList<int> Indices);

/// <summary>A component's field name changed by the designer (set or removed in the Property editor, or given as a
/// component went in): the node as the text now reads, the name it had (null for none) and the one it has (null for
/// none). The bound class follows it (<see cref="FormBoundClass"/>).</summary>
public sealed record FormBindingChange(FormNode Node, string? Was, string? Now)
{
    /// <summary>Whether the name was given as the component went in (a palette drop), not typed.</summary>
    public bool Dropped { get; init; }
}

/// <summary>A Swing form's designer (Design), as IntelliJ's GUI Designer: the Palette over the Component Tree on the left
/// (<see cref="Left"/>), the form previewer's canvas in the middle (the shared preview pane, drawing as it does in
/// Split) and the Property editor on the right (<see cref="Right"/>), which the window lays out round the canvas
/// (<see cref="DesignerLayout"/>). Everything it changes is an edit of the editor's text (<see cref="FormTextEdits"/>),
/// made as one undo step, the canvas drawn again at once (and at once after its undo or redo; text typed or written by
/// another tool waits out typing's pause, as in Split). The node chosen is the one the editor's caret is in: choosing
/// one in the tree or on the canvas moves the caret to its element, and a caret moved anywhere chooses its node. Palette
/// entries are dragged onto the canvas (a grid's cell or a new row or column found from the frame's real
/// boxes, a BorderLayout's region, a place in a FlowLayout) or the tree, and components are dragged by their tree rows
/// or on the canvas itself to move them, to the same places (<see cref="DragGesture{T}"/> over a
/// <see cref="DropOverlay"/>). A right-click on a row or the canvas opens
/// the component's menu (<see cref="MenuFor"/>: Create Listener…), and Ctrl+O on the designer's sides asks for a listener
/// of the chosen component, as in IntelliJ's GUI Designer. The chosen grid panel (or the one holding the
/// chosen component) has row and column captions round its box (<see cref="Captions"/>), whose rows and columns are
/// chosen, inserted, split and deleted from them, and moved by dragging their captions along the strip to a gap between
/// two (IntelliJ's <c>GridCaptionPanel</c> drag, <c>GridChangeUtil.moveCells</c>), a line lit there, a move that would
/// cut a component in two or change nothing refused with the no-drop cursor. A chosen child of such a grid has eight selection handles
/// (<see cref="Handles"/>) that snap to whole cells as they are dragged, the range lit and named
/// (<c>JTextField: 2 rows × 2 columns</c>) and set as one undo step on release; a range over another component is
/// refused with the no-drop cursor (IntelliJ's <c>ResizeProcessor</c>).</summary>
public sealed class FormDesignerView
{
    /// <summary>How thick the bar lit where a row or column goes in is, in the surface's units: IntelliJ's 4 each side of
    /// the line.</summary>
    private const double LineBar = 8;

    private CodeEditor editor;
    private readonly DragGesture<FormCarried> gesture;
    private readonly DragGesture<FormSpanDrag> spanGesture;
    private readonly DragGesture<FormCellsDrag> cellsGesture;

    /// <summary>A press on one of several chosen captions, which chooses it alone when let go without a drag (so a drag
    /// from it moves them all).</summary>
    private (bool Rows, int Index)? pressedAlone;
    private TextDocument? document;
    private FormNode? selected;
    private bool applying;

    /// <summary>The grid whose rows or columns are chosen on the captions, the chosen ones, whether they are rows, and the
    /// one a Shift+click reaches from.</summary>
    private FormNode? cellsGrid;
    private readonly SortedSet<int> cells = [];
    private bool cellsRows;
    private int cellsAnchor;

    /// <param name="editor">The editor whose text and caret the designer edits and follows.</param>
    /// <param name="canvas">The preview pane the canvas is.</param>
    public FormDesignerView(CodeEditor editor, DesignerPreviewPane canvas)
    {
        this.editor = editor;
        Canvas = canvas;
        gesture = new DragGesture<FormCarried>(Overlay, Overlay, PlaceAt, DropCarried);
        gesture.DraggingChanged += (_, drag) => IsDragging = drag.Dragging;
        spanGesture = new DragGesture<FormSpanDrag>(Overlay, Overlay, SpanZoneAt, DropSpan);
        spanGesture.DraggingChanged += (_, drag) =>
        {
            IsDragging = drag.Dragging;
            if (!drag.Dragging)
            {
                SpanShown = null;
                Handles.Release();
            }
        };

        cellsGesture = new DragGesture<FormCellsDrag>(Overlay, Overlay, CellsZoneAt, DropCells);
        cellsGesture.DraggingChanged += (_, drag) =>
        {
            IsDragging = drag.Dragging;
            if (!drag.Dragging)
            {
                MoveShown = null;
                Captions.Refused = false;
            }
        };

        // The palette over the tree, sharing the height (the tree a little more), the hairline between them dragged.
        Left = new Grid { MinWidth = 180, RowDefinitions = new RowDefinitions("4*,1,5*") };
        Palette.MinHeight = 80;
        Tree.MinHeight = 80;
        HairlineDivider between = new(GridResizeDirection.Rows);
        Grid.SetRow(between, 1);
        Grid.SetRow(Tree, 2);
        Left.Children.Add(Palette);
        Left.Children.Add(between);
        Left.Children.Add(Tree);
        Right = new DockPanel { MinWidth = 220, Children = { Inspector } };
        foreach (Panel side in new Panel[] { Left, Right })
        {
            side.Bind(Panel.BackgroundProperty, side.GetResourceObservable(TokenKeys.Panel));
            side.AddHandler(InputElement.KeyDownEvent, OnSideKeyDown, RoutingStrategies.Bubble);
        }

        // Components go in by a drag alone: a palette entry pressed and let go without one adds nothing.
        foreach (Button button in Palette.Buttons.Values)
        {
            FormPaletteEntry entry = (FormPaletteEntry)button.Tag!;
            button.AddHandler(InputElement.PointerPressedEvent, (_, e) => gesture.Begin(new FormCarried(entry, null), e), RoutingStrategies.Tunnel, handledEventsToo: true);
            button.AddHandler(InputElement.PointerMovedEvent, (_, e) => gesture.Continue(e), RoutingStrategies.Tunnel, handledEventsToo: true);
            button.AddHandler(InputElement.PointerReleasedEvent, (_, e) => gesture.End(e), RoutingStrategies.Tunnel, handledEventsToo: true);
            button.AddHandler(InputElement.PointerCaptureLostEvent, (_, _) => gesture.Cancel(), RoutingStrategies.Bubble, handledEventsToo: true);
            button.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Escape)
                {
                    gesture.Cancel();
                }
            };
        }

        TreeList rows = Tree.List;
        rows.AddHandler(InputElement.PointerPressedEvent, (_, e) =>
        {
            if ((e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext is FormTreeRow { Node.Parent.Kind: not FormNodeKind.Form } row)
            {
                gesture.Begin(new FormCarried(null, row.Node), e);
            }
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        rows.AddHandler(InputElement.PointerMovedEvent, (_, e) =>
        {
            if (!e.GetCurrentPoint(rows).Properties.IsLeftButtonPressed)
            {
                gesture.Cancel();
                return;
            }
            if (gesture.Continue(e) && e.Pointer.Captured != rows)
            {
                e.Pointer.Capture(rows);
            }
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        rows.AddHandler(InputElement.PointerReleasedEvent, (_, e) =>
        {
            if (gesture.End(e))
            {
                e.Handled = true;
            }
            if (e.Pointer.Captured == rows)
            {
                e.Pointer.Capture(null);
            }
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        rows.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                gesture.Cancel();
            }
        };

        // A component on the canvas pressed and dragged: moved where the drop guides show, as a tree row's drag moves it.
        // The press still picks it (the frame's click), so a press without a drag chooses it alone.
        canvas.AddHandler(InputElement.PointerPressedEvent, (_, e) =>
        {
            if (!ReferenceEquals(e.Source, Captions) && !ReferenceEquals(e.Source, Handles)
                && CanvasNodeAt(e.GetPosition(canvas)) is { Parent.Kind: not FormNodeKind.Form } node)
            {
                gesture.Begin(new FormCarried(null, node), e);
            }
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        canvas.AddHandler(InputElement.PointerMovedEvent, (_, e) =>
        {
            if (!e.GetCurrentPoint(canvas).Properties.IsLeftButtonPressed)
            {
                gesture.Cancel();
                return;
            }
            if (gesture.Continue(e) && e.Pointer.Captured != canvas)
            {
                e.Pointer.Capture(canvas);
            }
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        canvas.AddHandler(InputElement.PointerReleasedEvent, (_, e) =>
        {
            if (gesture.End(e))
            {
                e.Handled = true;
            }
            if (e.Pointer.Captured == canvas)
            {
                e.Pointer.Capture(null);
            }
        }, RoutingStrategies.Tunnel, handledEventsToo: true);

        // The chosen grid child's span handles, over the canvas and the captions (a layer added later goes under).
        canvas.AddLayer(Handles);
        Handles.Box = HandlesBox;
        Handles.Pressed += (_, press) => PressHandle(press);
        Handles.AddHandler(InputElement.PointerMovedEvent, (_, e) => spanGesture.Continue(e), RoutingStrategies.Bubble, handledEventsToo: true);
        Handles.AddHandler(InputElement.PointerReleasedEvent, (_, e) =>
        {
            if (spanGesture.End(e))
            {
                e.Handled = true;
            }
            Handles.Release();
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        Handles.AddHandler(InputElement.PointerCaptureLostEvent, (_, _) =>
        {
            spanGesture.Cancel();
            Handles.Release();
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        canvas.Model.Changed += (_, _) => Handles.InvalidateVisual();
        canvas.SizeChanged += (_, _) => Handles.InvalidateVisual();

        // The chosen grid's row and column captions, over the canvas.
        canvas.AddLayer(Captions);
        Captions.Bands = CaptionBands;
        Captions.Pressed += (_, press) => PressCaption(press);
        Captions.MenuAsked += (_, _) => OpenCaptionMenu();
        Captions.DeleteAsked += (_, _) => IdeErrors.Observe(DeleteChosenCellsAsync());
        Captions.AddHandler(InputElement.KeyDownEvent, OnSideKeyDown, RoutingStrategies.Bubble);
        Captions.AddHandler(InputElement.PointerMovedEvent, (_, e) => cellsGesture.Continue(e), RoutingStrategies.Bubble, handledEventsToo: true);
        Captions.AddHandler(InputElement.PointerReleasedEvent, (_, e) =>
        {
            (bool Rows, int Index)? alone = pressedAlone;
            pressedAlone = null;
            if (cellsGesture.End(e))
            {
                e.Handled = true;
            }
            else if (alone is { } click)
            {
                ChooseCells(click.Rows, click.Index);
            }
            Captions.Refused = false;
            if (e.Pointer.Captured == Captions)
            {
                // A drag cancelled while the button was held still has the pointer.
                e.Pointer.Capture(null);
            }
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        Captions.AddHandler(InputElement.PointerCaptureLostEvent, (_, _) =>
        {
            pressedAlone = null;
            cellsGesture.Cancel();
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        canvas.Model.Changed += (_, _) => Captions.InvalidateVisual();
        canvas.SizeChanged += (_, _) => Captions.InvalidateVisual();

        Tree.Chosen += (_, node) => Choose(node);
        Tree.DeleteAsked += (_, node) => Delete(node);
        Tree.MoveAsked += (_, asked) => Move(asked.Node, asked.By);
        Inspector.FieldAsked += (_, node) => FieldAsked?.Invoke(this, node);
        rows.SetValue(MenuKeys.MakesMenuProperty, true);
        rows.ContextRequested += (_, e) => e.Handled = OpenMenu(rows, Tree.Selected);
        canvas.ContextRequested += (_, e) =>
        {
            if (e.TryGetPosition(canvas, out Point at) && CanvasNodeAt(at) is { } node)
            {
                Choose(node);
                e.Handled = OpenMenu(canvas, selected);
            }
        };
        Inspector.Edited += (_, change) =>
        {
            if (!Set(change.Node, change.Name, change.Value) && selected is not null)
            {
                // Rejected value (e.g. negative columns or gap < -1): restore the model's valid value in the field.
                Inspector.Show(selected);
            }
        };
        editor.SelectionChanged += OnCaretMoved;
    }

    /// <summary>Follows another editor's caret, and edits through it, in place of the last one's: that of the split the
    /// designer stands in.</summary>
    public void Attach(CodeEditor next)
    {
        ArgumentNullException.ThrowIfNull(next);
        if (ReferenceEquals(next, editor))
        {
            return;
        }
        Follow(null);
        editor.SelectionChanged -= OnCaretMoved;
        editor = next;
        editor.SelectionChanged += OnCaretMoved;
    }

    private void OnCaretMoved(object? sender, EventArgs e) => FollowCaret();

    /// <summary>Escape lets go of a drag begun anywhere on the designer (the canvas takes no focus to hear it itself): the
    /// split's whole surface hears it while the designer stands there.</summary>
    internal void OnSurfaceKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && IsDragging)
        {
            gesture.Cancel();
            spanGesture.Cancel();
            cellsGesture.Cancel();
            pressedAlone = null;
            e.Handled = true;
        }
    }

    /// <summary>The Palette, top left.</summary>
    public FormPalette Palette { get; } = new();

    /// <summary>The Component Tree, under the Palette.</summary>
    public FormComponentTree Tree { get; } = new();

    /// <summary>The Property editor, on the right.</summary>
    public FormInspector Inspector { get; } = new();

    /// <summary>The canvas: the preview pane.</summary>
    public DesignerPreviewPane Canvas { get; }

    /// <summary>The Palette over the tree, laid out left of the canvas.</summary>
    public Grid Left { get; }

    /// <summary>The Property editor, laid out right of the canvas.</summary>
    public DockPanel Right { get; }

    /// <summary>The chosen grid's row and column captions, laid over the canvas.</summary>
    public FormGridCaptions Captions { get; } = new();

    /// <summary>The chosen grid child's selection handles, laid over the canvas.</summary>
    public DesignerHandles Handles { get; } = new();

    /// <summary>What a span handle's drag lights up, in IntelliJ's words (<c>JTextField: 2 rows × 2 columns</c>), while it
    /// does; null where none is dragged or the range is refused.</summary>
    public string? SpanShown { get; private set; }

    /// <summary>Where a caption drag would move the rows or columns, in words (<c>Move row 2 before row 0</c>), while it
    /// does; null where none is dragged or the move is refused.</summary>
    public string? MoveShown { get; private set; }

    /// <summary>The grid container whose captions show: the one chosen, or the one holding the component
    /// chosen; null for none.</summary>
    public FormNode? CaptionedGrid
    {
        get
        {
            FormNode? node = selected?.Kind == FormNodeKind.Form ? Model?.Root : selected;
            if (node is null)
            {
                return null;
            }
            if (FormTextEdits.IsGrid(node))
            {
                return node;
            }
            return node.Parent is { } parent && FormTextEdits.IsGrid(parent) ? parent : null;
        }
    }

    /// <summary>The rows (or columns) chosen on the captions.</summary>
    public (bool Rows, IReadOnlyList<int> Indices) ChosenCells => (cellsRows, [.. cells]);

    /// <summary>Asks a yes or no (a title and a question) before rows or columns go with the components in them: true to
    /// go on. Where none is given they are not deleted.</summary>
    public Func<string, string, Task<bool>>? ConfirmDelete { get; set; }

    /// <summary>The layer lighting up where a drag would drop, which the window puts over the surface holding the sides and
    /// the canvas, and what the drags' points are measured on.</summary>
    public DropOverlay Overlay { get; } = new();

    /// <summary>The followed text as last read, or null while Design is not shown.</summary>
    public FormDocumentModel? Model { get; private set; }

    /// <summary>The node chosen: the one the caret is in.</summary>
    public FormNode? Selected => selected;

    /// <summary>The chosen node's attributes as the preview's strip lists them.</summary>
    public IReadOnlyList<(string Name, string Value)> PropertiesShown => selected is null ? [] : FormPreviewModel.Shown(selected);

    /// <summary>Gives new components' ids (five hex digits); random where null. For tests.</summary>
    public Func<string>? Ids { get; set; }

    /// <summary>Whether a drag is under way: for tests.</summary>
    public bool IsDragging { get; private set; }

    /// <summary>An edit made, in the words that name it (<c>Drop JButton</c>), for the status bar.</summary>
    public event EventHandler<string>? Edited;

    /// <summary>Optional preflight check before changing a component's field binding; returns a refusal message to block
    /// the `.form` edit (keeping form and bound Java class in sync) or null to proceed.</summary>
    public Func<FormNode, string?, string?, string?>? CheckBindingChange { get; set; }

    /// <summary>A component's field name set, removed, or given as it went in, raised once the edit is made.</summary>
    public event EventHandler<FormBindingChange>? BindingChanged;

    /// <summary>A component's custom create turned on (true) or off, raised once the edit is made.</summary>
    public event EventHandler<(FormNode Node, bool On)>? CustomCreateChanged;

    /// <summary>Create Listener asked for a component (Ctrl+O, or its menu).</summary>
    public event EventHandler<FormNode>? ListenerAsked;

    /// <summary>Create field asked for a component whose field name the bound class lacks.</summary>
    public event EventHandler<FormNode>? FieldAsked;

    /// <summary>The bound class's fields for a form as it reads (null where none is read): what the tree and the Property
    /// editor mark a field name against.</summary>
    public Func<FormDocumentModel, FormBoundFields?>? BoundFields { get; set; }

    /// <summary>A component's menu (null or empty for none), opened by a right-click on its row or on the canvas.</summary>
    public Func<FormNode, IReadOnlyList<Control>?>? MenuFor { get; set; }

    /// <summary>The menu open on a component, if any: for tests.</summary>
    public ContextMenu? OpenedMenu { get; private set; }

    /// <summary>The bound class's fields as last read.</summary>
    public FormBoundFields? Fields { get; private set; }

    /// <summary>Reads the text and the bound class again: the class changed under the marks.</summary>
    public void Refresh() => Read();

    /// <summary>Asks for a listener of a component, as Ctrl+O does.</summary>
    public void AskListener(FormNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        ListenerAsked?.Invoke(this, node);
    }

    /// <summary>Follows a .form file's text while Design shows it (null while it does not): read again as it changes, the
    /// canvas drawn again at once after each change rather than once typing pauses.</summary>
    public void Follow(TextDocument? text)
    {
        if (ReferenceEquals(text, document))
        {
            return;
        }
        Inspector.FlushPending();
        if (document is not null)
        {
            document.Changed -= OnTextChanged;
        }
        gesture.Cancel();
        spanGesture.Cancel();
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

    /// <summary>Where a drop at a point of the surface would go, carrying a component (null for a palette entry) that
    /// must not land inside itself; null where nothing takes it.</summary>
    public FormDropTarget? TargetAt(Point at, FormNode? moving, string? what = null)
    {
        if (Model?.Root is null)
        {
            return null;
        }
        string carried = what ?? moving?.SimpleName ?? "component";
        FormDropTarget? target = TreeTargetAt(at, moving, carried) ?? CanvasTargetAt(at, moving, carried);
        return target is null || (moving is not null && target.Place.Container.IsWithin(moving)) ? null : target;
    }

    /// <summary>Drops a palette entry at a point of the surface, as the release of a drag there does.</summary>
    public bool Drop(FormPaletteEntry entry, Point at) =>
        TargetAt(at, null, entry.Name) is { } target && Model is { } model && Apply(FormTextEdits.Insert(model, target.Place, entry, Ids));

    /// <summary>Deletes a component, its container chosen after.</summary>
    public bool Delete(FormNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return Model is { } model && Apply(FormTextEdits.Delete(model, node));
    }

    /// <summary>Moves a component a step up (-1) or down (+1): in a grid to the row above or below, else one place among
    /// its siblings.</summary>
    public bool Move(FormNode node, int by)
    {
        ArgumentNullException.ThrowIfNull(node);
        return Model is { } model && model.NodeNamedAt(node.NameStart) is { } now && Apply(FormTextEdits.Step(model, now, by));
    }

    /// <summary>Sets a Property editor field of a node (<see cref="FormInspector.FieldsOf"/>) to a value, an empty one
    /// removing what it sets; false where the value is not one the field takes or nothing changes.</summary>
    public bool Set(FormNode node, string name, string value)
    {
        ArgumentNullException.ThrowIfNull(node);
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(value);
        if (Model is not { } model)
        {
            return false;
        }
        FormNode? now = node.Id is { Length: > 0 } id ? model.NodeById(id) : model.NodeNamedAt(node.NameStart);
        if (now is null)
        {
            return false;
        }
        string? was = now.Binding;
        bool customWas = now.CustomCreate;
        string? given = value.Length == 0 ? null : value;
        if (name == FormInspector.FieldName && given != was && CheckBindingChange?.Invoke(now, was, given) is { } refused)
        {
            Edited?.Invoke(this, refused);
            return false;
        }
        FormConstraint? grid = now.Constraints?.Grid;
        int anchor = grid?.Number("anchor") ?? 0;
        int fill = grid?.Number("fill") ?? 0;
        int minGap = now.LayoutManager == FormCatalog.GridLayoutManager ? -1 : 0;
        FormEdit? edit = name switch
        {
            FormInspector.FieldName => FormTextEdits.SetBinding(model, now, given),
            FormInspector.CustomCreate => FormTextEdits.SetCustomCreate(model, now, value == "true"),
            FormInspector.Layout => FormTextEdits.SetLayoutManager(model, now, value),
            FormInspector.HGap or FormInspector.VGap => Whole(given, minGap, out string? gap) ? FormTextEdits.SetContainerAttribute(model, now, name, gap) : null,
            FormInspector.SameSizeHorizontally => FormTextEdits.SetContainerAttribute(model, now, "same-size-horizontally", given),
            FormInspector.SameSizeVertically => FormTextEdits.SetContainerAttribute(model, now, "same-size-vertically", given),
            FormInspector.Margins => Numbers(value, 4, min: 0) is { } m ? FormTextEdits.SetMargin(model, now, new FormMargin(m[0], m[1], m[2], m[3])) : null,
            FormInspector.BorderTitle => FormTextEdits.SetBorderTitle(model, now, given),
            FormInspector.HorizontalAlign => FormCatalog.WithHorizontalAlign(anchor, fill, value) is var h
                ? FormTextEdits.SetGrid(model, now, ("anchor", Text(h.Anchor)), ("fill", Text(h.Fill))) : null,
            FormInspector.VerticalAlign => FormCatalog.WithVerticalAlign(anchor, fill, value) is var v
                ? FormTextEdits.SetGrid(model, now, ("anchor", Text(v.Anchor)), ("fill", Text(v.Fill))) : null,
            FormInspector.HorizontalSizePolicy => Policy(value) is { } hp ? FormTextEdits.SetGrid(model, now, ("hsize-policy", Text(hp))) : null,
            FormInspector.VerticalSizePolicy => Policy(value) is { } vp ? FormTextEdits.SetGrid(model, now, ("vsize-policy", Text(vp))) : null,
            FormInspector.Indent => Whole(given ?? "0", 0, out string? indent) ? FormTextEdits.SetGrid(model, now, ("indent", indent)) : null,
            FormInspector.MinimumSize or FormInspector.PreferredSize or FormInspector.MaximumSize => Size(name, value),
            FormInspector.Items => FormTextEdits.SetItems(model, now, ParseItems(value)),
            "font" => Font(value),
            "horizontalAlignment" => given is null ? FormTextEdits.SetProperty(model, now, name, null)
                : FormCatalog.Alignments.FirstOrDefault(a => a.Name == value) is { Name: not null } alignment ? FormTextEdits.SetProperty(model, now, name, Text(alignment.Value)) : null,
            "columns" => Whole(given, 0, out string? columns) ? FormTextEdits.SetProperty(model, now, name, columns) : null,
            _ => FormTextEdits.SetProperty(model, now, name, given),
        };
        if (edit is not null && selected is { } chosen && chosen.NameStart != now.NameStart)
        {
            // Taken for a component left behind (typed, then another chosen): the one chosen since stays chosen.
            edit = edit with { Select = Shifted(edit.Edits, chosen.NameStart) };
        }
        int at = edit is null ? -1 : Shifted(edit.Edits, now.NameStart);
        if (!Apply(edit))
        {
            return false;
        }
        FormNode? after = now.Id is { Length: > 0 } afterId ? Model?.NodeById(afterId) : Model?.NodeNamedAt(at);
        if (after is not null)
        {
            if (name == FormInspector.FieldName && after.Binding != was)
            {
                BindingChanged?.Invoke(this, new FormBindingChange(after, was, after.Binding));
            }
            if (after.CustomCreate != customWas)
            {
                CustomCreateChanged?.Invoke(this, (after, after.CustomCreate));
            }
        }
        return true;

        FormEdit? Size(string which, string typed)
        {
            string element = which.Replace(' ', '-');
            if (typed.Trim().Length == 0)
            {
                return FormTextEdits.SetSize(model, now, element, null);
            }
            return Numbers(typed, 2, min: -1) is { } wh ? FormTextEdits.SetSize(model, now, element, new FormSize(wh[0], wh[1])) : null;
        }

        FormEdit? Font(string typed)
        {
            string? family = null;
            int? size = null;
            int style = 0;
            bool styled = false;
            foreach (string word in typed.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                if (int.TryParse(word, NumberStyles.Integer, CultureInfo.InvariantCulture, out int points))
                {
                    if (points <= 0)
                    {
                        return null;
                    }
                    size = points;
                }
                else if (word.ToLowerInvariant() is "plain" or "bold" or "italic")
                {
                    styled = true;
                    style |= word.ToLowerInvariant() switch
                    {
                        "bold" => 1,
                        "italic" => 2,
                        _ => 0,
                    };
                }
                else
                {
                    family = family is null ? word : $"{family} {word}";
                }
            }
            return FormTextEdits.SetFont(model, now, family, size, styled ? style : null);
        }

        static IReadOnlyList<string> ParseItems(string raw)
        {
            string normalized = raw.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
            if (normalized.Trim('\n').Length == 0)
            {
                return [];
            }
            return normalized.TrimEnd('\n').Split('\n');
        }
    }

    /// <summary>Chooses rows (or columns) of the captioned grid, as clicks on their captions do.</summary>
    public void ChooseCells(bool rows, params int[] indices)
    {
        ArgumentNullException.ThrowIfNull(indices);
        cells.Clear();
        cellsRows = rows;
        cellsGrid = CaptionedGrid;
        if (cellsGrid is not null)
        {
            (int rowCount, int columnCount) = FormTextEdits.CountsOf(cellsGrid);
            cells.UnionWith(indices.Where(i => i >= 0 && i < (rows ? rowCount : columnCount)));
        }
        cellsAnchor = cells.Count > 0 ? cells.Min : 0;
        ShowCells();
    }

    /// <summary>Inserts an empty row (or column, as the chosen captions are) before the first chosen or after the last.</summary>
    public bool InsertCells(bool after)
    {
        if (Model is not { } model || CaptionedGrid is not { } grid || cells.Count == 0)
        {
            return false;
        }
        int index = after ? cells.Max + 1 : cells.Min;
        return ApplyToCells(FormTextEdits.InsertCells(model, grid, cellsRows, index));
    }

    /// <summary>Splits the one chosen row (or column) in two.</summary>
    public bool SplitCell() =>
        Model is { } model && CaptionedGrid is { } grid && cells.Count == 1 && ApplyToCells(FormTextEdits.SplitCell(model, grid, cellsRows, cells.Min));

    /// <summary>Deletes the chosen rows (or columns): at once where they are empty, else once <see cref="ConfirmDelete"/>
    /// agrees, the components in them with them. Refused (in the status) where the grid would be left without one.</summary>
    public async Task<bool> DeleteChosenCellsAsync()
    {
        if (Model is not { } model || CaptionedGrid is not { } grid || cells.Count == 0)
        {
            return false;
        }
        bool rows = cellsRows;
        string word = rows ? "row" : "column";
        int[] chosen = [.. cells];
        (int rowCount, int columnCount) = FormTextEdits.CountsOf(grid);
        if ((rows ? rowCount : columnCount) - chosen.Length < 1)
        {
            Edited?.Invoke(this, $"A grid keeps at least one {word}");
            return false;
        }
        IReadOnlyList<FormNode> held = FormTextEdits.HeldIn(grid, rows, chosen);
        if (held.Count > 0)
        {
            string where = chosen.Length == 1
                ? string.Create(CultureInfo.InvariantCulture, $"{(rows ? "Row" : "Column")} {chosen[0]} holds")
                : $"{(rows ? "Rows" : "Columns")} {string.Join(", ", chosen[..^1].Select(Text))} and {Text(chosen[^1])} hold";
            string components = held.Count == 1 ? held[0].Label : $"{Text(held.Count)} components ({string.Join(", ", held.Select(h => h.Label))})";
            string question = $"{where} {components}. Delete the {word}{(chosen.Length == 1 ? string.Empty : "s")} and the component{(held.Count == 1 ? string.Empty : "s")}?";
            string title = chosen.Length == 1 ? $"Delete {(rows ? "Row" : "Column")}" : $"Delete {(rows ? "Rows" : "Columns")}";
            string text = model.Text;
            TextDocument? asking = document;
            bool agreed = ConfirmDelete is { } confirm && await confirm(title, question);
            // The window's popup hands the keys to the Project tool window's rows as it closes, after giving its answer:
            // they come back to the captions once it has, so Undo by the keys undoes this edit.
            await Task.Yield();
            if (Captions.IsEffectivelyVisible)
            {
                Captions.Focus();
            }
            if (!agreed)
            {
                return false;
            }
            if (!ReferenceEquals(document, asking) || Model?.Text != text || CaptionedGrid is not { } same || !SameGrid(grid, same) || same.NameStart != grid.NameStart)
            {
                // The text, the file or the captioned grid changed while asking: what was asked about is not what the
                // indices would delete now.
                Edited?.Invoke(this, $"Not deleted: the form changed while asking");
                return false;
            }
            model = Model;
            grid = same;
        }
        return ApplyToCells(FormTextEdits.DeleteCells(model, grid, rows, chosen));
    }

    /// <summary>Makes an edit in the editor's text as one undo step, its node's name then holding the caret.</summary>
    public bool Apply(FormEdit? edit)
    {
        if (edit is null || document is null || !ReferenceEquals(editor.Document, document) || document.IsReadOnly)
        {
            return false;
        }
        applying = true;
        try
        {
            editor.ApplyEdits(edit.Edits, edit.Select >= 0 ? SelectionSet.Single(edit.Select) : null);
        }
        finally
        {
            applying = false;
        }
        Edited?.Invoke(this, edit.Words);
        if (edit.Bound is { } bound && Model?.NodeNamedAt(edit.Select) is { } made)
        {
            BindingChanged?.Invoke(this, new FormBindingChange(made, null, bound) { Dropped = true });
        }
        return true;
    }

    private static string Text(int value) => value.ToString(CultureInfo.InvariantCulture);

    /// <summary>Whether a value is a whole number at least <paramref name="min"/> (null for an empty one).</summary>
    private static bool Whole(string? value, int min, out string? number)
    {
        number = null;
        if (value is null)
        {
            return true;
        }
        if (!int.TryParse(value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int read) || read < min)
        {
            return false;
        }
        number = Text(read);
        return true;
    }

    /// <summary>A count of whole numbers (each at least <paramref name="min"/>), written apart by commas, spaces or <c>×</c>; null where invalid.</summary>
    private static int[]? Numbers(string value, int count, int min = int.MinValue)
    {
        string[] parts = value.Split([',', ' ', '×', '\t'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != count)
        {
            return null;
        }
        int[] read = new int[count];
        for (int i = 0; i < count; i++)
        {
            if (!int.TryParse(parts[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out read[i]) || read[i] < min)
            {
                return null;
            }
        }
        return read;
    }

    private static int? Policy(string words)
    {
        for (int i = 0; i < FormCatalog.SizePolicies.Count; i++)
        {
            if (FormCatalog.SizePolicies[i] == words)
            {
                return i;
            }
        }
        return int.TryParse(words, NumberStyles.Integer, CultureInfo.InvariantCulture, out int number) ? number : null;
    }

    /// <summary>Where an offset of the text is once edits are made.</summary>
    private static int Shifted(IReadOnlyList<TextEdit> edits, int offset)
    {
        int shifted = offset;
        foreach (TextEdit edit in edits.Where(e => e.Start < offset))
        {
            shifted += edit.Text.Length - edit.Length;
        }
        return shifted;
    }

    private void OnTextChanged(object? sender, DocumentChangedEventArgs e)
    {
        Read();
        if (!applying && e.Reason == ChangeReason.Edit)
        {
            // Typed (or written by another tool): drawn again once typing pauses, as in Split.
            return;
        }
        // Drawn again at once: a designer edit (or its undo or redo) shows on the canvas without waiting out typing's pause.
        UiThread.Post(() =>
        {
            if (document is not null && Canvas.IsVisible && Canvas.Model.Path is not null)
            {
                Canvas.Model.DrawNow();
            }
        });
    }

    /// <summary>The text read again, and the tree and Property editor shown from it.</summary>
    private void Read()
    {
        // A caption drag's indices are the text's as it was pressed: any change (a Delete on the strips mid-drag, an
        // undo) ends it, so the release cannot move what has taken those indices since.
        cellsGesture.Cancel();
        Model = document is null ? null : FormDocumentModel.Parse(document.Snapshot.ToString());
        FollowCaret();
    }

    /// <summary>The node the caret is in chosen, in the tree and the Property editor.</summary>
    private void FollowCaret()
    {
        if (Model is null || document is null || !ReferenceEquals(editor.Document, document))
        {
            selected = null;
            FollowCells();
            Tree.Show(null, null);
            Inspector.Show(null);
            return;
        }
        selected = Model.NodeHolding(editor.Selections.Primary.Caret) ?? Model.Form ?? Model.Root;
        FollowCells();
        Fields = BoundFields?.Invoke(Model);
        Tree.Show(Model, selected, Fields);
        Inspector.BoundFields = Fields;
        Inspector.Show(selected);
    }

    /// <summary>The chosen captions follow the captioned grid: let go where another grid (or none) is captioned, and cut to
    /// the rows or columns it has.</summary>
    private void FollowCells()
    {
        FormNode? grid = CaptionedGrid;
        if (!SameGrid(cellsGrid, grid))
        {
            cells.Clear();
        }
        cellsGrid = grid;
        if (grid is not null && cells.Count > 0)
        {
            (int rowCount, int columnCount) = FormTextEdits.CountsOf(grid);
            cells.RemoveWhere(i => i >= (cellsRows ? rowCount : columnCount));
        }
        ShowCells();
    }

    private void OnSideKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || e.Source is TextBox)
        {
            return;
        }
        // Create Listener's keys in IntelliJ's GUI Designer: Ctrl+O (Cmd+O on the Mac), unless the active keymap binds
        // that shortcut to Open File (Visual Studio and VS Code keymaps).
        if (e.Key == Key.O && e.KeyModifiers == (OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control)
            && editor.Keymap?.ActionFor(new Shortcut(Keystroke.From(e))) != AppActions.OpenFile
            && selected is { Kind: not FormNodeKind.Form } chosen)
        {
            ListenerAsked?.Invoke(this, chosen);
            e.Handled = true;
            return;
        }
        // Undo and Redo by the keys the keymap in force gives them, as the Edit menu shows.
        if (editor.Keymap?.ActionFor(new Shortcut(Keystroke.From(e))) is { } action && action is Passenger.Editor.EditorActions.Undo or Passenger.Editor.EditorActions.Redo)
        {
            e.Handled = editor.TryExecute(action);
        }
    }

    /// <summary>Opens a component's menu at the pointer, on a control; whether one opened.</summary>
    private bool OpenMenu(Control on, FormNode? node) =>
        node is not null && node.Kind != FormNodeKind.Form && MenuFor?.Invoke(node) is { Count: > 0 } items && ShowMenu(on, items);

    /// <summary>Opens a menu of items at the pointer, or under what has the keys where they ask for it, on a control.</summary>
    private bool ShowMenu(Control on, IReadOnlyList<Control> items)
    {
        OpenedMenu?.Close();
        ContextMenu menu = new() { ItemsSource = items, Placement = PlacementMode.Pointer };
        menu.Closed += (_, _) =>
        {
            if (ReferenceEquals(OpenedMenu, menu))
            {
                OpenedMenu = null;
            }
        };
        OpenedMenu = menu;
        MenuKeys.PlaceAsked(menu);
        menu.Open(on);
        return true;
    }

    /// <summary>The captioned grid as the captions lay it out now (null for none, or one the frame has no box of): its
    /// rows and columns from the same cells the drops use, in the captions' coordinates.</summary>
    private FormGridBands? CaptionBands()
    {
        if (Model is null || !Canvas.IsEffectivelyVisible || Canvas.Zoom <= 0 || CaptionedGrid is not { } grid
            || DrawnOf(grid) is not { } drawn || BoxOf(grid) is not { } box)
        {
            return null;
        }
        ((double Start, double End)[] rows, (double Start, double End)[] columns) = FormDropTargets.BandsOf(grid, box, BoxOf, drawn.Box.Rows, drawn.Box.Columns);
        double zoom = Canvas.Zoom;
        Point origin = Canvas.ViewRectOf(default).TopLeft;
        origin = Canvas.TranslatePoint(origin, Captions) ?? origin;
        double X(double x) => origin.X + (x * zoom);
        double Y(double y) => origin.Y + (y * zoom);
        return new FormGridBands(
            new Rect(new Point(X(box.Left), Y(box.Top)), new Point(X(box.Right), Y(box.Bottom))),
            [.. rows.Select(r => (Y(r.Start), Y(r.End)))],
            [.. columns.Select(c => (X(c.Start), X(c.End)))],
            FormTextEdits.CellsGrow(grid, rows: true, drawn.Box.Rows),
            FormTextEdits.CellsGrow(grid, rows: false, drawn.Box.Columns));
    }

    /// <summary>A caption pressed: chosen alone, Ctrl+click (Cmd on the Mac) adding or taking it away, Shift+click
    /// choosing those from the last chosen to it; the menu's button choosing it alone unless it is chosen already. A left
    /// press then begins a drag of the chosen rows or columns, where the pressed one is among them; on one of several
    /// chosen, it is chosen alone only when let go without a drag.</summary>
    private void PressCaption(FormCaptionPress press)
    {
        ChooseFromCaption(press);
        if (!press.Menu && press.Press is { } pressed && CaptionedGrid is { } grid && cellsRows == press.Rows && cells.Contains(press.Index))
        {
            cellsGesture.Begin(new FormCellsDrag(grid, cellsRows, [.. cells]), pressed, Captions);
        }
    }

    private void ChooseFromCaption(FormCaptionPress press)
    {
        if (CaptionedGrid is not { } grid)
        {
            return;
        }
        KeyModifiers toggle = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
        bool same = cellsRows == press.Rows && SameGrid(cellsGrid, grid);
        cellsGrid = grid;
        if (press.Menu)
        {
            if (!same || !cells.Contains(press.Index))
            {
                ChooseCells(press.Rows, press.Index);
            }
            return;
        }
        if (same && press.Keys.HasFlag(KeyModifiers.Shift) && cells.Count > 0)
        {
            cells.Clear();
            cells.UnionWith(Enumerable.Range(Math.Min(cellsAnchor, press.Index), Math.Abs(cellsAnchor - press.Index) + 1));
            ShowCells();
            return;
        }
        if (same && cells.Count > 1 && cells.Contains(press.Index) && (press.Keys & (KeyModifiers.Shift | toggle)) == 0)
        {
            pressedAlone = (press.Rows, press.Index);
            return;
        }
        if (same && press.Keys.HasFlag(toggle))
        {
            if (!cells.Remove(press.Index))
            {
                cells.Add(press.Index);
            }
            cellsAnchor = press.Index;
            ShowCells();
            return;
        }
        ChooseCells(press.Rows, press.Index);
    }

    /// <summary>The captions' menu over the chosen rows or columns, in IntelliJ's words (<c>getCaptionActions</c>).</summary>
    private void OpenCaptionMenu()
    {
        if (CaptionedGrid is not { } grid || cells.Count == 0)
        {
            return;
        }
        string word = cellsRows ? "row" : "column";
        (int rowCount, int columnCount) = FormTextEdits.CountsOf(grid);
        MenuItem Item(string header, bool enabled, Action run)
        {
            MenuItem item = new() { Header = header, IsEnabled = enabled };
            item.Click += (_, _) => run();
            return item;
        }
        MenuItem delete = Item(cells.Count == 1 ? $"Delete {word}" : $"Delete {word}s", (cellsRows ? rowCount : columnCount) - cells.Count >= 1,
            () => IdeErrors.Observe(DeleteChosenCellsAsync()));
        delete.InputGesture = new KeyGesture(Key.Delete);
        ShowMenu(Captions,
        [
            Item($"Insert {word} before this", true, () => InsertCells(after: false)),
            Item($"Insert {word} after this", true, () => InsertCells(after: true)),
            Item($"Split {word}", cells.Count == 1, () => SplitCell()),
            new Separator(),
            delete,
        ]);
    }

    /// <summary>Makes an edit of the captioned grid's rows or columns, the node chosen before staying chosen where it is
    /// still there; the chosen captions let go.</summary>
    private bool ApplyToCells(FormEdit? edit)
    {
        if (edit is null)
        {
            return false;
        }
        if (selected is { } chosen && edit.Edits.All(e => e.Length == 0 || chosen.NameStart < e.Start || chosen.NameStart >= e.Start + e.Length))
        {
            edit = edit with { Select = Shifted(edit.Edits, chosen.NameStart) };
        }
        cells.Clear();
        ShowCells();
        return Apply(edit);
    }

    /// <summary>The chosen captions lit, and the handles drawn round what is chosen now.</summary>
    private void ShowCells()
    {
        Captions.Show(cellsRows, [.. cells]);
        Handles.InvalidateVisual();
    }

    /// <summary>The chosen node where it is a drawn child of a grid container, whose handles span it.</summary>
    private FormNode? Spanned =>
        selected is { Kind: not FormNodeKind.Form, Constraints.Grid: not null, Parent: { } parent } node && FormTextEdits.IsGrid(parent) ? node : null;

    /// <summary>The handles' box: the chosen grid child's, as the canvas draws it, in the handles' coordinates.</summary>
    private Rect? HandlesBox()
    {
        if (Model is null || !Canvas.IsEffectivelyVisible || Canvas.Zoom <= 0 || Spanned is not { } node || BoxOf(node) is not { } box)
        {
            return null;
        }
        Rect view = Canvas.ViewRectOf(box);
        return Canvas.TranslatePoint(view.TopLeft, Handles) is { } at ? new Rect(at, view.Size) : view;
    }

    /// <summary>A handle pressed: a span drag begins from it, the handles taking the pointer.</summary>
    private void PressHandle(DesignerHandlePress press)
    {
        if (Spanned is not { } node || BoxOf(node) is not { } box)
        {
            return;
        }
        spanGesture.Begin(new FormSpanDrag(node, press.Handle, DesignOf(press.Press.GetPosition(Canvas)), box), press.Press, Handles);
    }

    /// <summary>A point of the canvas in the design's units, off the frame too.</summary>
    private Point DesignOf(Point inCanvas)
    {
        Point origin = Canvas.ViewRectOf(default).TopLeft;
        double zoom = Math.Max(Canvas.Zoom, 0.01);
        return new Point((inCanvas.X - origin.X) / zoom, (inCanvas.Y - origin.Y) / zoom);
    }

    /// <summary>The cell range a span drag reaches with the pointer at a point of the surface, the range's stretch in the
    /// surface's coordinates, and whether it is refused (another component in it); null where the child or its grid is
    /// gone or not drawn.</summary>
    private (FormNode Node, (int Row, int Column, int RowSpan, int ColumnSpan) Range, Rect Zone, bool Refused)? SpanAt(FormSpanDrag drag, Point at)
    {
        if (Model is not { } model || model.NodeNamedAt(drag.Node.NameStart) is not { Parent: { } grid } node || !FormTextEdits.IsGrid(grid)
            || BoxOf(grid) is not { } gridBox || Overlay.TranslatePoint(at, Canvas) is not { } inCanvas)
        {
            return null;
        }
        ((double Start, double End)[] rows, (double Start, double End)[] columns) = FormDropTargets.BandsOf(grid, gridBox, BoxOf, DrawnOf(grid)?.Box.Rows, DrawnOf(grid)?.Box.Columns);
        (int Row, int Column, int RowSpan, int ColumnSpan) range = FormDropTargets.SpanDragged(FormTextEdits.CellOf(node), drag.Box, drag.Handle, DesignOf(inCanvas) - drag.From, rows, columns,
            FormDropTargets.Edge / Math.Max(Canvas.Zoom, 0.01));
        Rect zone = Surface(Canvas, Canvas.ViewRectOf(FormDropTargets.RangeBox(range, rows, columns)));
        return (node, range, zone, !FormTextEdits.SpanIsFree(grid, range.Row, range.Column, range.RowSpan, range.ColumnSpan, node));
    }

    /// <summary>What a span drag lights up: the cell range, named as IntelliJ's <c>resize.feedback</c> names it; nothing,
    /// and the no-drop cursor, where it is refused.</summary>
    private DropZone? SpanZoneAt(FormSpanDrag drag, Point at)
    {
        if (SpanAt(drag, at) is not { } span || span.Refused)
        {
            Handles.Refused = true;
            SpanShown = null;
            return null;
        }
        Handles.Refused = false;
        SpanShown = string.Create(CultureInfo.InvariantCulture,
            $"{span.Node.SimpleName}: {span.Range.RowSpan} {(span.Range.RowSpan == 1 ? "row" : "rows")} × {span.Range.ColumnSpan} {(span.Range.ColumnSpan == 1 ? "column" : "columns")}");
        return new DropZone(span.Zone, SpanShown);
    }

    /// <summary>A span drag let go: the child given the range in one undo step, unless it is refused or unchanged.</summary>
    private void DropSpan(FormSpanDrag drag, Point at)
    {
        if (Model is { } model && SpanAt(drag, at) is { Refused: false } span)
        {
            Apply(FormTextEdits.SetSpan(model, span.Node, span.Range.Row, span.Range.Column, span.Range.RowSpan, span.Range.ColumnSpan));
        }
    }

    /// <summary>The gap a caption drag would drop the rows or columns at with the pointer at a point of the surface, the
    /// move it would make (null where refused: it would cut a component in two, or change nothing) and the line lit
    /// there, in the surface's coordinates; null where the grid is no longer captioned.</summary>
    private (int Gap, FormEdit? Edit, Rect Line)? CellsAt(FormCellsDrag drag, Point at)
    {
        // Off the strip counts, as far as the canvas goes: a release over the palette or outside the designer moves nothing.
        if (Model is not { } model || CaptionedGrid is not { } grid || !SameGrid(drag.Grid, grid)
            || Overlay.TranslatePoint(at, Canvas) is not { } inCanvas || !new Rect(Canvas.Bounds.Size).Contains(inCanvas)
            || Overlay.TranslatePoint(at, Captions) is not { } inCaptions || Captions.GapAt(drag.Rows, inCaptions) is not { } gap
            || Captions.GapLine(drag.Rows, gap, LineBar) is not { } line)
        {
            return null;
        }
        return (gap, FormTextEdits.MoveCells(model, grid, drag.Rows, drag.Indices, gap), Surface(Captions, line));
    }

    /// <summary>What a caption drag lights up: the line between the captions the rows or columns would go in at, named;
    /// nothing, and the no-drop cursor, where the move is refused.</summary>
    private DropZone? CellsZoneAt(FormCellsDrag drag, Point at)
    {
        if (CellsAt(drag, at) is not { Edit: not null } move || CaptionedGrid is not { } grid)
        {
            Captions.Refused = true;
            MoveShown = null;
            return null;
        }
        Captions.Refused = false;
        string word = drag.Rows ? "row" : "column";
        (int rowCount, int columnCount) = FormTextEdits.CountsOf(grid);
        int count = drag.Rows ? rowCount : columnCount;
        string what = drag.Indices.Count == 1 ? $"{word} {Text(drag.Indices[0])}" : $"{word}s {string.Join(", ", drag.Indices.Select(Text))}";
        string where = move.Gap < count ? $"before {word} {Text(move.Gap)}" : $"after {word} {Text(count - 1)}";
        MoveShown = $"Move {what} {where}";
        return new DropZone(move.Line, MoveShown);
    }

    /// <summary>A caption drag let go: the rows or columns moved in one undo step, and chosen where they went, unless the
    /// move is refused.</summary>
    private void DropCells(FormCellsDrag drag, Point at)
    {
        if (CellsAt(drag, at) is not { Edit: { } edit } move || CaptionedGrid is not { } grid)
        {
            return;
        }
        (int rowCount, int columnCount) = FormTextEdits.CountsOf(grid);
        int[]? map = FormTextEdits.CellsMoved(drag.Rows ? rowCount : columnCount, drag.Indices, move.Gap);
        if (ApplyToCells(edit) && map is not null)
        {
            ChooseCells(drag.Rows, [.. drag.Indices.Select(i => map[i])]);
        }
    }

    /// <summary>Whether two nodes are the same grid as the text has stood: by id, else by where their names are.</summary>
    private static bool SameGrid(FormNode? a, FormNode? b) =>
        a is not null && b is not null && (a.Id is { Length: > 0 } id ? id == b.Id : a.NameStart == b.NameStart);

    private DropZone? PlaceAt(FormCarried carried, Point at) =>
        TargetAt(at, carried.Node, carried.Entry?.Name) is { } target ? new DropZone(target.Zone, target.Labelled ? target.Words : null) : null;

    private void DropCarried(FormCarried carried, Point at)
    {
        if (carried.Entry is { } entry)
        {
            Drop(entry, at);
        }
        else if (carried.Node is { } node && Model is { } model && model.NodeNamedAt(node.NameStart) is { } now
            && TargetAt(at, now) is { } target)
        {
            Apply(FormTextEdits.Move(model, now, target.Place));
        }
    }

    /// <summary>The place next to a component in its container: in a grid a new row over or under it, in a BorderLayout
    /// its first free region, among ordered children the place before or after it.</summary>
    private static FormPlace? Beside(FormNode node, FormNode parent, bool after, FormNode? moving)
    {
        switch (FormTextEdits.HoldsOf(parent))
        {
            case FormHolds.Grid or FormHolds.GridBag:
                (int row, int column, int rowSpan, _) = FormTextEdits.CellOf(node);
                return FormPlace.NewRow(parent, after ? row + rowSpan : row, column);
            case FormHolds.Border:
                return FormTextEdits.FreeRegion(parent, moving) is { } region ? FormPlace.InRegion(parent, region) : null;
            case FormHolds.Flow or FormHolds.ToolBar or FormHolds.TabbedPane or FormHolds.Card:
                return FormPlace.At(parent, node.Place + (after ? 1 : 0));
            default:
                return FormTextEdits.PlaceIn(parent);
        }
    }

    /// <summary>A drop on the tree: into a container's row where the pointer is in its middle (the form's row is its
    /// root's), else beside the row's component in its container, by the half it is in.</summary>
    private FormDropTarget? TreeTargetAt(Point at, FormNode? moving, string carried)
    {
        TreeList rows = Tree.List;
        if (!rows.IsEffectivelyVisible || Overlay.TranslatePoint(at, rows) is not { } inRows || !new Rect(rows.Bounds.Size).Contains(inRows))
        {
            return null;
        }
        FormNode root = Model!.Root!;
        if (Tree.RowAt(inRows, out Rect row) is not { } hit)
        {
            Rect all = new(rows.Bounds.Size);
            return FormTextEdits.PlaceIn(root) is { } end ? Target(end, Surface(rows, all.WithY(all.Height - 6).WithHeight(6)), carried, false) : null;
        }
        FormNode node = hit.Node.Kind == FormNodeKind.Form ? root : hit.Node;
        double down = row.Height > 0 ? (inRows.Y - row.Y) / row.Height : 0.5;
        bool holds = FormTextEdits.HoldsOf(node) is not (FormHolds.Nothing or FormHolds.Placed);
        if (holds && (node.Parent is not { Kind: not FormNodeKind.Form } || (down > 0.25 && down < 0.75)))
        {
            return FormTextEdits.PlaceIn(node) is { } into ? Target(into, Surface(rows, row), carried, false) : null;
        }
        if (node.Parent is not { Kind: not FormNodeKind.Form } parent)
        {
            return null;
        }
        bool after = down >= 0.5;
        Rect line = new(row.X, (after ? row.Bottom : row.Y) - 2, row.Width, 4);
        return Beside(node, parent, after, moving) is { } place ? Target(place, Surface(rows, line), carried, false) : null;
    }

    /// <summary>A drop on the canvas: into the container under the pointer (or the one holding the component under it,
    /// or the nearest round it that takes one), at the place the real boxes put the pointer.</summary>
    private FormDropTarget? CanvasTargetAt(Point at, FormNode? moving, string carried)
    {
        DesignerPreviewPane pane = Canvas;
        if (!pane.IsEffectivelyVisible || Overlay.TranslatePoint(at, pane) is not { } inPane || pane.DesignPointAt(inPane) is not { } design)
        {
            return null;
        }
        FormDocumentModel model = Model!;
        int index = pane.Model.ElementAt(design);
        FormNode? hit = index < 0 ? model.Root : NodeOf(pane.Model.Elements[index]);
        if (hit is null)
        {
            return null;
        }
        FormNode? container = FormTextEdits.HoldsOf(hit) != FormHolds.Nothing ? hit : hit.Parent;
        if (moving is not null && container is not null && container.IsWithin(moving))
        {
            container = moving.Parent;
        }
        for (; container is not null && container.Kind != FormNodeKind.Form; container = container.Parent)
        {
            if (BoxOf(container) is not { } box)
            {
                continue;
            }
            switch (FormTextEdits.HoldsOf(container))
            {
                case FormHolds.Grid or FormHolds.GridBag:
                    // A grid's no-drop (over a component's body, or an insert cutting through a span) is final, as in
                    // IntelliJ: an outer container would offer a place the pointer is not at, such as an empty West.
                    return FormDropTargets.InGrid(container, box, BoxOf, design, moving, DrawnOf(container)?.Box.Rows, DrawnOf(container)?.Box.Columns, pane.ViewRectOf(new Rect(0, 0, 1, 1)).Width) is { } gridTarget
                        ? Zoned(pane, gridTarget.Place, gridTarget.Zone, gridTarget.Kind, carried)
                        : null;
                case FormHolds.Border when FormDropTargets.InBorder(container, box, design, moving) is { } region:
                    return Target(region.Place, Surface(pane, pane.ViewRectOf(region.Zone)), carried, true);
                case FormHolds.Flow or FormHolds.ToolBar:
                    (FormPlace slot, Rect line, FormZoneKind lineKind) = FormDropTargets.InOrder(container, box, BoxOf, design);
                    return Zoned(pane, slot, line, lineKind, carried);
                case FormHolds.Border or FormHolds.Placed or FormHolds.Nothing:
                    continue;
                default:
                    if (FormTextEdits.PlaceIn(container) is { } place)
                    {
                        return Target(place, Surface(pane, pane.ViewRectOf(box.Deflate(2))), carried, true);
                    }
                    continue;
            }
        }
        return null;
    }

    /// <summary>A target lighting up an area of the design, or a bar along a line of it: a row's and a column's alike,
    /// as thick as IntelliJ draws them, named in a tag beside them.</summary>
    private FormDropTarget Zoned(DesignerPreviewPane pane, FormPlace place, Rect zone, FormZoneKind kind, string carried)
    {
        Rect view = pane.ViewRectOf(zone);
        return kind switch
        {
            FormZoneKind.RowLine => Target(place, Surface(pane, new Rect(view.X, view.Y - (LineBar / 2), view.Width, LineBar)), carried, true),
            FormZoneKind.ColumnLine => Target(place, Surface(pane, new Rect(view.X - (LineBar / 2), view.Y, LineBar, view.Height)), carried, true),
            _ => Target(place, Surface(pane, view), carried, true),
        };
    }

    private static FormDropTarget Target(FormPlace place, Rect zone, string carried, bool labelled) =>
        new(place, zone, $"+ Drop {carried} here ({place.Words})", labelled);

    /// <summary>A rectangle of a control in the surface's coordinates.</summary>
    private Rect Surface(Visual of, Rect rect) =>
        of.TranslatePoint(rect.TopLeft, Overlay) is { } topLeft ? new Rect(topLeft, rect.Size) : rect;

    /// <summary>The frame's box of a node, in the design's units, or null where the frame has none.</summary>
    private Rect? BoxOf(FormNode node) =>
        DrawnOf(node) is { } drawn ? new Rect(drawn.Box.X, drawn.Box.Y, drawn.Box.Width, drawn.Box.Height) : null;

    /// <summary>The frame's element of a node (its box, and a grid's cells), or null where the frame has none.</summary>
    private DesignerElement? DrawnOf(FormNode node) => Canvas.Model.Elements.FirstOrDefault(e => e.NameStart == node.NameStart);

    /// <summary>The node of the deepest element the canvas draws under a point of it, or null off the frame's elements.</summary>
    private FormNode? CanvasNodeAt(Point inCanvas) =>
        Model is not null && Canvas.DesignPointAt(inCanvas) is { } design && Canvas.Model.ElementAt(design) is var index and >= 0
            ? NodeOf(Canvas.Model.Elements[index])
            : null;

    /// <summary>The node a frame's element is, by where its name is in the text as it stands.</summary>
    private FormNode? NodeOf(DesignerElement element) =>
        Model!.NodeNamedAt(element.NameStart) ?? Model.NodeHolding(element.NameStart);
}
