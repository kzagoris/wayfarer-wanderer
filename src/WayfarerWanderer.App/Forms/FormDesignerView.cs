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
/// entries are dragged onto the canvas (a GridLayoutManager's cell or a new row or column found from the frame's real
/// boxes, a BorderLayout's region, a place in a FlowLayout) or the tree, and components are dragged by their tree rows
/// or on the canvas itself to move them, to the same places (<see cref="DragGesture{T}"/> over a
/// <see cref="DropOverlay"/>). A right-click on a row or the canvas opens
/// the component's menu (<see cref="MenuFor"/>: Create Listener…), and Ctrl+O on the designer's sides asks for a listener
/// of the chosen component, as in IntelliJ's GUI Designer.</summary>
public sealed class FormDesignerView
{
    /// <summary>How thick the bar lit where a row goes in is, in the surface's units.</summary>
    private const double SlotBar = 22;

    private readonly CodeEditor editor;
    private readonly Visual surface;
    private readonly DragGesture<FormCarried> gesture;
    private TextDocument? document;
    private FormNode? selected;
    private bool cancelledDrag;
    private bool applying;

    /// <param name="editor">The editor whose text and caret the designer edits and follows.</param>
    /// <param name="canvas">The preview pane the canvas is.</param>
    /// <param name="surface">What the drags' points are measured on: the panel holding the sides and the canvas, which the
    /// window puts <see cref="Overlay"/> over.</param>
    public FormDesignerView(CodeEditor editor, DesignerPreviewPane canvas, Visual surface)
    {
        this.editor = editor;
        this.surface = surface;
        Canvas = canvas;
        gesture = new DragGesture<FormCarried>(surface, Overlay, PlaceAt, DropCarried);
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
            FormPaletteEntry entry = (FormPaletteEntry)button.Tag!;
            button.AddHandler(InputElement.PointerPressedEvent, (_, e) =>
            {
                cancelledDrag = false;
                gesture.Begin(new FormCarried(entry, null), e);
            }, RoutingStrategies.Tunnel, handledEventsToo: true);
            button.AddHandler(InputElement.PointerMovedEvent, (_, e) => gesture.Continue(e), RoutingStrategies.Tunnel, handledEventsToo: true);
            button.AddHandler(InputElement.PointerReleasedEvent, (_, e) =>
            {
                if (gesture.End(e) || cancelledDrag)
                {
                    // A drag is no click, nor is one Escape cancelled: nothing goes in after the chosen component as well.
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
            if (CanvasNodeAt(e.GetPosition(canvas)) is { Parent.Kind: not FormNodeKind.Form } node)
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
        if (surface is InputElement keys)
        {
            // Escape lets go of a drag begun anywhere on the designer (the canvas takes no focus to hear it itself).
            keys.AddHandler(InputElement.KeyDownEvent, (_, e) =>
            {
                if (e.Key == Key.Escape && IsDragging)
                {
                    cancelledDrag = true;
                    gesture.Cancel();
                    e.Handled = true;
                }
            }, RoutingStrategies.Tunnel);
        }

        Tree.Chosen += (_, node) => Choose(node);
        Tree.DeleteAsked += (_, node) => Delete(node);
        Tree.MoveAsked += (_, asked) => Move(asked.Node, asked.By);
        Inspector.FieldAsked += (_, node) => FieldAsked?.Invoke(this, node);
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
        editor.SelectionChanged += (_, _) => FollowCaret();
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

    /// <summary>The layer lighting up where a drag would drop, which the window puts over the surface.</summary>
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

    /// <summary>Inserts a palette entry as a click on it does: into the chosen container, else next to the chosen
    /// component (in a grid, a new row under it), else into the root.</summary>
    public bool InsertAfterChosen(FormPaletteEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (Model is not { Root: { } root } model)
        {
            return false;
        }
        FormNode at = selected is null || selected.Kind == FormNodeKind.Form ? root : selected;
        FormPlace? place = FormTextEdits.HoldsOf(at) != FormHolds.Nothing || at.Parent is not { Kind: not FormNodeKind.Form } parent
            ? FormTextEdits.PlaceIn(at)
            : Beside(at, parent, after: true, null);
        return place is not null && Apply(FormTextEdits.Insert(model, place, entry, Ids));
    }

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
        Model = document is null ? null : FormDocumentModel.Parse(document.Snapshot.ToString());
        FollowCaret();
    }

    /// <summary>The node the caret is in chosen, in the tree and the Property editor.</summary>
    private void FollowCaret()
    {
        if (Model is null || document is null || !ReferenceEquals(editor.Document, document))
        {
            selected = null;
            Tree.Show(null, null);
            Inspector.Show(null);
            return;
        }
        selected = Model.NodeHolding(editor.Selections.Primary.Caret) ?? Model.Form ?? Model.Root;
        Fields = BoundFields?.Invoke(Model);
        Tree.Show(Model, selected, Fields);
        Inspector.BoundFields = Fields;
        Inspector.Show(selected);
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
    private bool OpenMenu(Control on, FormNode? node)
    {
        if (node is null || node.Kind == FormNodeKind.Form || MenuFor?.Invoke(node) is not { Count: > 0 } items)
        {
            return false;
        }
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
        menu.Open(on);
        return true;
    }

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
            case FormHolds.Grid:
                (int row, int column, int rowSpan, _) = FormTextEdits.CellOf(node);
                return FormPlace.NewRow(parent, after ? row + rowSpan : row, column);
            case FormHolds.Border:
                return FormTextEdits.FreeRegion(parent, moving) is { } region ? FormPlace.InRegion(parent, region) : null;
            case FormHolds.Flow or FormHolds.ToolBar or FormHolds.TabbedPane or FormHolds.Card or FormHolds.GridBag:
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
        if (!rows.IsEffectivelyVisible || surface.TranslatePoint(at, rows) is not { } inRows || !new Rect(rows.Bounds.Size).Contains(inRows))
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
        if (!pane.IsEffectivelyVisible || surface.TranslatePoint(at, pane) is not { } inPane || pane.DesignPointAt(inPane) is not { } design)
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
                case FormHolds.Grid when FormDropTargets.InGrid(container, box, BoxOf, design, moving) is { } gridTarget:
                    return Zoned(pane, gridTarget.Place, gridTarget.Zone, gridTarget.Kind, carried);
                case FormHolds.Grid:
                    continue;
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

    /// <summary>A target lighting up an area of the design, or a bar along a line of it.</summary>
    private FormDropTarget Zoned(DesignerPreviewPane pane, FormPlace place, Rect zone, FormZoneKind kind, string carried)
    {
        Rect view = pane.ViewRectOf(zone);
        return kind switch
        {
            FormZoneKind.RowLine => Target(place, Surface(pane, new Rect(view.X, view.Y - (SlotBar / 2), view.Width, SlotBar)), carried, true),
            FormZoneKind.ColumnLine => Target(place, Surface(pane, new Rect(view.X - 3, view.Y, 6, view.Height)), carried, false),
            _ => Target(place, Surface(pane, view), carried, true),
        };
    }

    private static FormDropTarget Target(FormPlace place, Rect zone, string carried, bool labelled) =>
        new(place, zone, $"+ Drop {carried} here ({place.Words})", labelled);

    /// <summary>A rectangle of a control in the surface's coordinates.</summary>
    private Rect Surface(Visual of, Rect rect) =>
        of.TranslatePoint(rect.TopLeft, surface) is { } topLeft ? new Rect(topLeft, rect.Size) : rect;

    /// <summary>The frame's box of a node, in the design's units, or null where the frame has none.</summary>
    private Rect? BoxOf(FormNode node)
    {
        DesignerElement? drawn = Canvas.Model.Elements.FirstOrDefault(e => e.NameStart == node.NameStart);
        return drawn is null ? null : new Rect(drawn.Box.X, drawn.Box.Y, drawn.Box.Width, drawn.Box.Height);
    }

    /// <summary>The node of the deepest element the canvas draws under a point of it, or null off the frame's elements.</summary>
    private FormNode? CanvasNodeAt(Point inCanvas) =>
        Model is not null && Canvas.DesignPointAt(inCanvas) is { } design && Canvas.Model.ElementAt(design) is var index and >= 0
            ? NodeOf(Canvas.Model.Elements[index])
            : null;

    /// <summary>The node a frame's element is, by where its name is in the text as it stands.</summary>
    private FormNode? NodeOf(DesignerElement element) =>
        Model!.NodeNamedAt(element.NameStart) ?? Model.NodeHolding(element.NameStart);
}
