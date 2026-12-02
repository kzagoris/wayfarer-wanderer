using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.VisualTree;
using Passenger.Core;
using Passenger.Editor;
using Passenger.Text;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Docking;

namespace WayfarerWanderer.App.Fxml;

/// <summary>Where a drag would drop what it carries: the container, the place among its children, the stretch to light
/// up (in the surface's coordinates), and the words that say it.</summary>
public sealed record FxmlDropTarget(FxmlNode Container, int Index, Rect Zone, string Words, bool Labelled);

/// <summary>What a designer drag carries: a palette entry to insert, or an element of the view to move.</summary>
public sealed record FxmlCarried(FxmlPaletteEntry? Entry, FxmlNode? Node);

/// <summary>The visual designer (Design): the palette over the component tree on the left (<see cref="Left"/>), the real
/// JavaFX canvas in the middle (the preview pane, drawing as it does in Split), and the Inspector on the right
/// (<see cref="Right"/>), which the window lays out round the canvas. Everything it changes is an edit of the editor's
/// text, made as one undo step (<see cref="CodeEditor.ApplyEdits"/>), so Code, Split and Design share one text, one
/// history and one dirty mark. The element chosen is the one the editor's caret is in: choosing one in the tree or on
/// the canvas moves the caret to its name, and a caret moved anywhere chooses its element. Palette entries are dragged
/// onto the canvas (the slot among a container's children found from the frame's real boxes) or the tree, and tree rows
/// are dragged to move their elements (<see cref="DragGesture{T}"/> over a <see cref="DropOverlay"/>).</summary>
public sealed class FxmlDesignerView
{
    /// <summary>How tall the slot bar lit between two children is, in the surface's units.</summary>
    private const double SlotBar = 22;

    private readonly CodeEditor editor;
    private readonly Visual surface;
    private readonly DragGesture<FxmlCarried> gesture;
    private TextDocument? document;
    private FxmlNode? selected;
    private bool cancelledDrag;

    /// <param name="editor">The editor whose text and caret the designer edits and follows.</param>
    /// <param name="canvas">The preview pane the canvas is.</param>
    /// <param name="surface">What the drags' points are measured on: the panel holding the left side, the canvas and the
    /// Inspector, which the window puts <see cref="Overlay"/> over.</param>
    public FxmlDesignerView(CodeEditor editor, FxmlPreviewPane canvas, Visual surface)
    {
        this.editor = editor;
        this.surface = surface;
        Canvas = canvas;
        gesture = new DragGesture<FxmlCarried>(surface, Overlay, PlaceAt, DropCarried);
        gesture.DraggingChanged += (_, drag) => IsDragging = drag.Dragging;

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

        Palette.Chosen += (_, entry) => InsertAfterChosen(entry);
        foreach (Button button in Palette.Buttons.Values)
        {
            FxmlPaletteEntry entry = (FxmlPaletteEntry)button.Tag!;
            button.AddHandler(InputElement.PointerPressedEvent, (_, e) =>
            {
                cancelledDrag = false;
                gesture.Begin(new FxmlCarried(entry, null), e);
            }, RoutingStrategies.Tunnel, handledEventsToo: true);
            button.AddHandler(InputElement.PointerMovedEvent, (_, e) => gesture.Continue(e), RoutingStrategies.Tunnel, handledEventsToo: true);
            button.AddHandler(InputElement.PointerReleasedEvent, (_, e) =>
            {
                if (gesture.End(e) || cancelledDrag)
                {
                    // A drag is no click, nor is one Escape cancelled: nothing goes in after the chosen element as well.
                    e.Handled = true;
                }
                cancelledDrag = false;
            }, RoutingStrategies.Tunnel, handledEventsToo: true);
            button.AddHandler(InputElement.PointerCaptureLostEvent, (_, _) => gesture.Cancel(), RoutingStrategies.Bubble, handledEventsToo: true);
            button.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Escape)
                {
                    cancelledDrag |= IsDragging;
                    gesture.Cancel();
                }
            };
        }

        TreeList rows = Tree.List;
        rows.AddHandler(InputElement.PointerPressedEvent, (_, e) =>
        {
            if ((e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext is FxmlTreeRow { Node.Parent: not null } row)
            {
                gesture.Begin(new FxmlCarried(null, row.Node), e);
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

        Tree.Chosen += (_, node) => Choose(node);
        Tree.DeleteAsked += (_, node) => Delete(node);
        Tree.MoveAsked += (_, asked) => Move(asked.Node, asked.By);
        Inspector.Edited += (_, change) => SetProperty(change.Node, change.Name, change.Value);
        editor.SelectionChanged += (_, _) => FollowCaret();
    }

    /// <summary>The palette, top left.</summary>
    public FxmlPalette Palette { get; } = new();

    /// <summary>The component tree, under the palette.</summary>
    public FxmlComponentTree Tree { get; } = new();

    /// <summary>The Inspector, on the right.</summary>
    public FxmlInspector Inspector { get; } = new();

    /// <summary>The canvas: the preview pane, interactive while Design shows.</summary>
    public FxmlPreviewPane Canvas { get; }

    /// <summary>The palette over the tree, laid out left of the canvas.</summary>
    public Grid Left { get; }

    /// <summary>The Inspector, laid out right of the canvas.</summary>
    public DockPanel Right { get; }

    /// <summary>The layer lighting up where a drag would drop, which the window puts over the surface.</summary>
    public DropOverlay Overlay { get; } = new();

    /// <summary>The followed text as last read, or null while Design is not shown.</summary>
    public FxmlDocumentModel? Model { get; private set; }

    /// <summary>The element chosen: the one the caret is in.</summary>
    public FxmlNode? Selected => selected;

    /// <summary>The view's controller as it stands, which the Inspector shows bound (<see cref="FxmlInspector.Controller"/>):
    /// asked of the window as the view is read and its caret moves; null where it names none.</summary>
    public Func<FxmlDocumentModel, FxmlControllerState?>? Controllers { get; set; }

    /// <summary>Whether a drag is under way: for tests.</summary>
    public bool IsDragging { get; private set; }

    /// <summary>An edit made, in the words that name it (<c>Drop CheckBox</c>), for the status bar.</summary>
    public event EventHandler<string>? Edited;

    /// <summary>A property set from the Inspector: its name, the value it had (null where it was not set) and the one
    /// it has now (empty where it was removed), raised once the edit is made.</summary>
    public event EventHandler<(string Name, string? Was, string Value)>? PropertySet;

    /// <summary>A header over a side: its title in strong caption type and, right of it, a muted hint.</summary>
    public static Border Header(string title, string? hint)
    {
        Grid row = new() { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = Gaps.Normal };
        row.Children.Add(new TextBlock { Text = title, Classes = { StyleClasses.Strong, StyleClasses.Caption }, VerticalAlignment = VerticalAlignment.Center });
        if (hint is not null)
        {
            TextBlock said = new() { Text = hint, Classes = { StyleClasses.Caption, StyleClasses.Muted }, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(said, 1);
            row.Children.Add(said);
        }
        Border header = new()
        {
            Padding = new Thickness(Gaps.Wide, Gaps.Small),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = row,
            [DockPanel.DockProperty] = Dock.Top,
        };
        header.Bind(Border.BorderBrushProperty, header.GetResourceObservable(TokenKeys.Divider));
        return header;
    }

    /// <summary>Follows a .fxml file's text while Design shows it (null while it does not): read again as it changes,
    /// the canvas drawn again at once after each change rather than once typing pauses.</summary>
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
        gesture.Cancel();
        document = text;
        if (document is not null)
        {
            document.Changed += OnTextChanged;
        }
        Read();
    }

    /// <summary>Where a drop at a point of the surface would go, carrying an element (null for a palette entry) that must
    /// not land inside itself; null where nothing takes it.</summary>
    public FxmlDropTarget? TargetAt(Point at, FxmlNode? moving, string? what = null)
    {
        if (Model?.Root is null)
        {
            return null;
        }
        string carried = what ?? moving?.Name ?? "element";
        FxmlDropTarget? target = TreeTargetAt(at, carried) ?? CanvasTargetAt(at, carried);
        return target is null || (moving is not null && target.Container.IsWithin(moving)) ? null : target;
    }

    /// <summary>Drops a palette entry at a point of the surface, as the release of a drag there does: for tests and the
    /// gesture.</summary>
    public bool Drop(FxmlPaletteEntry entry, Point at) =>
        TargetAt(at, null, entry.Name) is { } target && Model is { } model
        && Apply(FxmlTextEdits.InsertChild(model, target.Container, target.Index, entry, Style()));

    /// <summary>Inserts a palette entry as a click on it does: into the chosen container at its end, else after the
    /// chosen element in its container, else into the root.</summary>
    public bool InsertAfterChosen(FxmlPaletteEntry entry)
    {
        if (Model is not { Root: { } root } model)
        {
            return false;
        }
        FxmlNode at = selected ?? root;
        (FxmlNode container, int index) = at.Holds != FxmlHolds.Nothing || at.Parent is null ? (at, at.Children.Count) : (at.Parent, at.Place + 1);
        return Apply(FxmlTextEdits.InsertChild(model, container, index, entry, Style()));
    }

    /// <summary>Deletes an element, its parent chosen after.</summary>
    public bool Delete(FxmlNode node)
    {
        if (Model is not { } model || FxmlTextEdits.DeleteNode(model, node) is not { } edit)
        {
            return false;
        }
        return Apply(edit with { Select = node.Parent!.NameStart });
    }

    /// <summary>Moves an element one place up (-1) or down (+1) among its siblings.</summary>
    public bool Move(FxmlNode node, int by)
    {
        if (Model is not { } model || node.Parent is not { Holds: FxmlHolds.Children } parent)
        {
            // A BorderPane's regions have no order to step through (a step would move the element to another region).
            return false;
        }
        int place = node.Place;
        int index = by < 0 ? place - 1 : place + 2;
        return index >= 0 && index <= parent.Children.Count && Apply(FxmlTextEdits.MoveNode(model, node, parent, index, Style()));
    }

    /// <summary>Sets an element's property from the Inspector (an empty value removes it).</summary>
    public bool SetProperty(FxmlNode node, string name, string value)
    {
        if (Model is not { } model || model.NodeNamedAt(node.NameStart) is not { } now)
        {
            return false;
        }
        string? was = now.Attribute(name);
        FxmlEdit? edit = name == FxmlTextEdits.Padding ? FxmlTextEdits.SetPadding(model, now, value, Style())
            : value.Length == 0 ? FxmlTextEdits.RemoveAttribute(model, now, name)
            : FxmlTextEdits.SetAttribute(model, now, name, value, Style());
        if (edit is not null && selected is { } chosen && chosen.NameStart != now.NameStart)
        {
            // Taken for an element left behind (typed, then another chosen): the one chosen since stays chosen.
            edit = edit with { Select = Shifted(edit.Edits, chosen.NameStart) };
        }
        if (!Apply(edit))
        {
            return false;
        }
        if (name != FxmlTextEdits.Padding)
        {
            PropertySet?.Invoke(this, (name, was, value));
        }
        return true;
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

    /// <summary>Makes an edit in the editor's text as one undo step, its element's name then holding the caret.</summary>
    public bool Apply(FxmlEdit? edit)
    {
        if (edit is null || document is null || !ReferenceEquals(editor.Document, document) || document.IsReadOnly)
        {
            return false;
        }
        editor.ApplyEdits(edit.Edits, edit.Select >= 0 ? SelectionSet.Single(edit.Select) : null);
        Edited?.Invoke(this, edit.Words);
        return true;
    }

    /// <summary>Chooses an element: the caret to its name.</summary>
    public void Choose(FxmlNode node)
    {
        if (document is null || !ReferenceEquals(editor.Document, document))
        {
            return;
        }
        TextSnapshot text = document.Snapshot;
        editor.GoTo(text.GetPosition(Math.Clamp(node.NameStart, 0, text.Length)));
        FollowCaret();
    }

    private FxmlEditStyle Style()
    {
        IndentOptions indent = editor.Indent;
        return new FxmlEditStyle(document?.LineEnding ?? "\n", indent.UseTabs ? "\t" : new string(' ', Math.Max(1, indent.Size)));
    }

    private void OnTextChanged(object? sender, DocumentChangedEventArgs e)
    {
        Read();
        // Drawn again at once: a designer edit shows on the canvas without waiting out typing's pause.
        UiThread.Post(() =>
        {
            if (document is not null && Canvas.IsVisible && Canvas.Model.Path is not null)
            {
                Canvas.Model.DrawNow();
            }
        });
    }

    /// <summary>The tree and the Inspector shown again, the controller read again: after a change of the controller.</summary>
    public void Refresh() => Read();

    /// <summary>The text read again, and the tree and Inspector shown from it.</summary>
    private void Read()
    {
        Model = document is null ? null : FxmlDocumentModel.Parse(document.Snapshot.ToString());
        FollowCaret();
    }

    /// <summary>The element the caret is in chosen, in the tree and the Inspector.</summary>
    private void FollowCaret()
    {
        if (Model is null || document is null || !ReferenceEquals(editor.Document, document))
        {
            selected = null;
            Tree.Show(null, null);
            Inspector.Show(null, null, null);
            return;
        }
        selected = Model.NodeHolding(editor.Selections.Primary.Caret) ?? Model.Root;
        Tree.Show(Model, selected);
        string? controller = Model.Root?.Attribute("fx:controller")?.Trim();
        Inspector.Controller = controller is { Length: > 0 } ? Controllers?.Invoke(Model) : null;
        Inspector.Show(Model, selected, controller is { Length: > 0 } named ? named[(named.LastIndexOf('.') + 1)..] : null);
    }

    private void OnSideKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || e.Source is TextBox)
        {
            return;
        }
        // Undo and Redo by the keys the keymap in force gives them, as the Edit menu shows.
        if (editor.Keymap?.ActionFor(new Shortcut(Keystroke.From(e))) is { } action && action is Passenger.Editor.EditorActions.Undo or Passenger.Editor.EditorActions.Redo)
        {
            e.Handled = editor.TryExecute(action);
        }
    }

    private DropZone? PlaceAt(FxmlCarried carried, Point at) =>
         TargetAt(at, carried.Node, carried.Entry?.Name) is { } target ? new DropZone(target.Zone, target.Labelled ? target.Words : null) : null;

    private void DropCarried(FxmlCarried carried, Point at)
    {
        if (carried.Entry is { } entry)
        {
            Drop(entry, at);
        }
        else if (carried.Node is { } node && Model is { } model && model.NodeNamedAt(node.NameStart) is { } now
            && TargetAt(at, now) is { } target)
        {
            Apply(FxmlTextEdits.MoveNode(model, now, target.Container, target.Index, Style()));
        }
    }

    /// <summary>A drop on the tree: into a container's row (at its end) where the pointer is in its middle, else before or
    /// after the row in its own container, by the half it is in.</summary>
    private FxmlDropTarget? TreeTargetAt(Point at, string carried)
    {
        TreeList rows = Tree.List;
        if (!rows.IsEffectivelyVisible || surface.TranslatePoint(at, rows) is not { } inRows || !new Rect(rows.Bounds.Size).Contains(inRows))
        {
            return null;
        }
        FxmlNode root = Model!.Root!;
        if (Tree.RowAt(inRows, out Rect row) is not { } hit)
        {
            Rect all = new(rows.Bounds.Size);
            return Target(root, root.Children.Count, Surface(rows, all.WithY(all.Height - 6).WithHeight(6)), carried, false);
        }
        FxmlNode node = hit.Node;
        double down = row.Height > 0 ? (inRows.Y - row.Y) / row.Height : 0.5;
        if (node.Holds != FxmlHolds.Nothing && (node.Parent is null || (down > 0.25 && down < 0.75)))
        {
            return Target(node, node.Children.Count, Surface(rows, row), carried, false);
        }
        if (node.Parent is not { } parent)
        {
            return null;
        }
        bool after = down >= 0.5;
        Rect line = new(row.X, (after ? row.Bottom : row.Y) - 2, row.Width, 4);
        return Target(parent, node.Place + (after ? 1 : 0), Surface(rows, line), carried, false);
    }

    /// <summary>A drop on the canvas: into the container under the pointer (or the one holding the control under it), at
    /// the slot among its children the real boxes put the pointer in.</summary>
    private FxmlDropTarget? CanvasTargetAt(Point at, string carried)
    {
        FxmlPreviewPane pane = Canvas;
        if (!pane.IsEffectivelyVisible || surface.TranslatePoint(at, pane) is not { } inPane || pane.DesignPointAt(inPane) is not { } design)
        {
            return null;
        }
        FxmlDocumentModel model = Model!;
        int index = pane.Model.ElementAt(design);
        FxmlNode? hit = index < 0 ? model.Root : NodeOf(pane.Model.Elements[index]);
        if (hit is null)
        {
            return null;
        }
        FxmlNode container;
        int slot;
        if (hit.Holds != FxmlHolds.Nothing)
        {
            container = hit;
            slot = SlotAmong(container, design);
        }
        else if (hit.Parent is { } parent)
        {
            container = parent;
            bool across = FxmlCatalog.LaysOutAcross(parent.ClassName);
            slot = hit.Place + (BoxOf(hit) is { } box && (across ? design.X > box.Center.X : design.Y > box.Center.Y) ? 1 : 0);
        }
        else
        {
            return null;
        }
        if (BoxOf(container) is not { } around)
        {
            return null;
        }
        if (container.Holds == FxmlHolds.Regions)
        {
            return Target(container, 0, Surface(pane, pane.ViewRectOf(around)), carried, true);
        }
        // The drawn children either side of the slot: one the frame has no box for (hidden, say) is passed over.
        Rect? before = container.Children.Take(slot).Select(BoxOf).LastOrDefault(b => b is not null);
        Rect? after = container.Children.Skip(slot).Select(BoxOf).FirstOrDefault(b => b is not null);
        if (before is null && after is null)
        {
            return Target(container, slot, Surface(pane, pane.ViewRectOf(around.Deflate(2))), carried, true);
        }
        if (FxmlCatalog.LaysOutAcross(container.ClassName))
        {
            double x = before is not { } left ? after!.Value.X : after is not { } right ? left.Right : (left.Right + right.X) / 2;
            Rect bar = pane.ViewRectOf(new Rect(x, around.Y, 0, around.Height));
            return Target(container, slot, Surface(pane, new Rect(bar.X - 3, bar.Y, 6, bar.Height)), carried, false);
        }
        double y = before is not { } above ? after!.Value.Y : after is not { } below ? above.Bottom : (above.Bottom + below.Y) / 2;
        Rect line = pane.ViewRectOf(new Rect(around.X, y, around.Width, 0));
        return Target(container, slot, Surface(pane, new Rect(line.X, line.Y - (SlotBar / 2), line.Width, SlotBar)), carried, true);
    }

    /// <summary>The slot among a container's children a point of the design falls in: past every child whose box's middle
    /// it is beyond.</summary>
    private int SlotAmong(FxmlNode container, Point design)
    {
        bool across = FxmlCatalog.LaysOutAcross(container.ClassName);
        int slot = 0;
        foreach (FxmlNode child in container.Children)
        {
            if (BoxOf(child) is { } box && (across ? design.X > box.Center.X : design.Y > box.Center.Y))
            {
                slot = child.Place + 1;
            }
        }
        return slot;
    }

    private FxmlDropTarget Target(FxmlNode container, int index, Rect zone, string carried, bool labelled)
    {
        string where = container.Holds == FxmlHolds.Regions
            ? FxmlCatalog.Regions.FirstOrDefault(r => !Model!.PropertiesOf(container).Any(e => e.Name == r && Model.ContentOf(e).Any())) ?? "full"
            : string.Create(CultureInfo.InvariantCulture, $"{container.Name} child #{index + 1}");
        return new FxmlDropTarget(container, index, zone, $"+ Drop <{carried}> here ({where})", labelled);
    }

    /// <summary>A rectangle of a control in the surface's coordinates.</summary>
    private Rect Surface(Visual of, Rect rect) =>
        of.TranslatePoint(rect.TopLeft, surface) is { } topLeft ? new Rect(topLeft, rect.Size) : rect;

    /// <summary>The frame's box of an element, in the design's units, or null where the frame has none.</summary>
    private Rect? BoxOf(FxmlNode node)
    {
        FxmlPreviewElement? drawn = Canvas.Model.Elements.FirstOrDefault(e => e.NameStart == node.NameStart);
        return drawn is null ? null : new Rect(drawn.Box.X, drawn.Box.Y, drawn.Box.Width, drawn.Box.Height);
    }

    /// <summary>The object a frame's element is, by where its name is in the text as it stands.</summary>
    private FxmlNode? NodeOf(FxmlPreviewElement element) =>
        Model!.NodeNamedAt(element.NameStart) ?? Model.NodeHolding(element.NameStart);
}
