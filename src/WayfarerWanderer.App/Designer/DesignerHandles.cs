using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Rendering;
using Passenger.Editor;

namespace WayfarerWanderer.App.Designer;

/// <summary>One of the eight handles round a chosen element: the edges it moves (a corner moves two).</summary>
[Flags]
public enum DesignerHandle
{
    None = 0,
    Left = 1,
    Top = 2,
    Right = 4,
    Bottom = 8,
    TopLeft = Top | Left,
    TopRight = Top | Right,
    BottomRight = Bottom | Right,
    BottomLeft = Bottom | Left,
}

/// <summary>A handle pressed: which, and the press, so a drag can begin from it.</summary>
public sealed record DesignerHandlePress(DesignerHandle Handle, PointerPressedEventArgs Press);

/// <summary>The eight selection handles round the chosen element of a designer's canvas, as IntelliJ's GUI Designer draws
/// them (<c>Painter.paintComponentDecoration</c>): small squares at the corners and the middles of the edges of its box,
/// in the layer's own coordinates (<see cref="Box"/>, null for none). Only the handles take the pointer: each shows the
/// cursor of the edges it moves, and a left press on one is <see cref="Pressed"/>, from which the designer drags. While a
/// drag would be refused, the cursor is the no-drop one (<see cref="Refused"/>). The layer is laid over the canvas
/// (<see cref="DesignerPreviewPane.AddLayer"/>); what a drag does is the designer's.</summary>
public sealed class DesignerHandles : Control, ICustomHitTest
{
    /// <summary>A handle's side, as IntelliJ's (<c>Painter.HANDLE_SIZE</c>).</summary>
    public const double Size = 7;

    /// <summary>How far round a handle a press still takes it.</summary>
    private const double Reach = 2;

    /// <summary>The handles in the order they are drawn: clockwise from the top left corner.</summary>
    public static readonly IReadOnlyList<DesignerHandle> All =
    [
        DesignerHandle.TopLeft, DesignerHandle.Top, DesignerHandle.TopRight, DesignerHandle.Right,
        DesignerHandle.BottomRight, DesignerHandle.Bottom, DesignerHandle.BottomLeft, DesignerHandle.Left,
    ];

    private DesignerHandle held;
    private bool refused;

    public DesignerHandles()
    {
        ClipToBounds = true;
        // Its colours are the theme's as it draws, so a change of theme draws it again.
        Tokens.Follow(this, InvalidateVisual);
    }

    /// <summary>The chosen element's box in the layer's coordinates, or null where no handles show: asked at every
    /// drawing and press, so the handles follow the frame's zoom and the text without being told.</summary>
    public Func<Rect?>? Box { get; set; }

    /// <summary>Whether the drag under way would be refused: the cursor is then the no-drop one.</summary>
    public bool Refused
    {
        get => refused;
        set
        {
            refused = value;
            Cursor = new Cursor(value ? StandardCursorType.No : CursorOf(held));
        }
    }

    /// <summary>A handle pressed with the left button.</summary>
    public event EventHandler<DesignerHandlePress>? Pressed;

    /// <summary>A handle's square in the layer's coordinates, or null where no handles show.</summary>
    public Rect? HandleOf(DesignerHandle handle) => Box?.Invoke() is { } box ? Square(box, handle) : null;

    /// <summary>The handle under a point of the layer, or none.</summary>
    public DesignerHandle HandleAt(Point at)
    {
        if (Box?.Invoke() is not { } box)
        {
            return DesignerHandle.None;
        }
        // The nearest of those within reach: on a narrow box (or a zoomed-out canvas) a corner's reach lies over an
        // edge's middle, which must still take its own handle.
        DesignerHandle nearest = DesignerHandle.None;
        double best = double.MaxValue;
        foreach (DesignerHandle handle in All)
        {
            Rect square = Square(box, handle);
            Vector off = at - square.Center;
            double distance = (off.X * off.X) + (off.Y * off.Y);
            if (square.Inflate(Reach).Contains(at) && distance < best)
            {
                nearest = handle;
                best = distance;
            }
        }
        return nearest;
    }

    /// <summary>The press let go: the cursor follows the pointer again.</summary>
    public void Release()
    {
        held = DesignerHandle.None;
        Refused = false;
    }

    public bool HitTest(Point point) => HandleAt(point) != DesignerHandle.None;

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (held == DesignerHandle.None)
        {
            Cursor = new Cursor(CursorOf(HandleAt(e.GetPosition(this))));
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || HandleAt(e.GetPosition(this)) is var handle && handle == DesignerHandle.None)
        {
            return;
        }
        held = handle;
        Cursor = new Cursor(CursorOf(handle));
        Pressed?.Invoke(this, new DesignerHandlePress(handle, e));
        e.Handled = true;
    }

    public override void Render(DrawingContext context)
    {
        if (Box?.Invoke() is not { } box)
        {
            return;
        }
        IBrush fill = Resource(TokenKeys.Accent) as IBrush ?? Brushes.CornflowerBlue;
        Pen edge = new(Resource(TokenKeys.Panel) as IBrush ?? Brushes.White, 1);
        foreach (DesignerHandle handle in All)
        {
            Rect square = Square(box, handle);
            context.FillRectangle(fill, square);
            context.DrawRectangle(null, edge, square.Deflate(0.5));
        }
    }

    /// <summary>A handle's square: centred on its corner, or on the middle of its edge.</summary>
    private static Rect Square(Rect box, DesignerHandle handle)
    {
        double x = handle.HasFlag(DesignerHandle.Left) ? box.Left : handle.HasFlag(DesignerHandle.Right) ? box.Right : box.Center.X;
        double y = handle.HasFlag(DesignerHandle.Top) ? box.Top : handle.HasFlag(DesignerHandle.Bottom) ? box.Bottom : box.Center.Y;
        return new Rect(x - (Size / 2), y - (Size / 2), Size, Size);
    }

    /// <summary>The cursor over a handle: the corner's, or the side's.</summary>
    public static StandardCursorType CursorOf(DesignerHandle handle) => handle switch
    {
        DesignerHandle.TopLeft => StandardCursorType.TopLeftCorner,
        DesignerHandle.TopRight => StandardCursorType.TopRightCorner,
        DesignerHandle.BottomRight => StandardCursorType.BottomRightCorner,
        DesignerHandle.BottomLeft => StandardCursorType.BottomLeftCorner,
        DesignerHandle.Top => StandardCursorType.TopSide,
        DesignerHandle.Bottom => StandardCursorType.BottomSide,
        DesignerHandle.Left => StandardCursorType.LeftSide,
        DesignerHandle.Right => StandardCursorType.RightSide,
        _ => StandardCursorType.Arrow,
    };

    private object? Resource(string key) => this.TryFindResource(key, ActualThemeVariant, out object? value) ? value : null;
}
