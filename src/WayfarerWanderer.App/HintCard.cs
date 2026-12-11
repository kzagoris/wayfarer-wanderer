using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Passenger.Editor;
using WayfarerWanderer.App.Shell;

namespace WayfarerWanderer.App;

/// <summary>What the language server says of an inlay hint the pointer rests on, as Passenger's hover card shows a hint's
/// tooltip: a card hung under the hint's line, or over it where the window has no room below. Its Markdown is read as
/// <see cref="HoverMarkdown"/> reads a hover: fenced code in the editor's font, the prose between in the window's. It
/// takes no pointer, so it never stands between the pointer and the code, and goes as the pointer leaves the hint.</summary>
public sealed class HintCard
{
    private readonly CodeEditor editor;
    private readonly StackPanel parts = new() { Spacing = Gaps.Small };
    private readonly Border frame;

    /// <summary>Where the open card was asked to go, the size it was placed at, and whether it waits to be placed again as
    /// its size changes.</summary>
    private Point placedBelow;
    private double placedLineTop;
    private Size placedSize;
    private bool placingAgain;

    public HintCard(CodeEditor editor)
    {
        this.editor = editor;
        frame = new Border
        {
            Classes = { StyleClasses.Popup },
            Padding = PopupFrame.CardInset,
            MaxWidth = PopupFrame.Medium,
            Child = parts,
            IsHitTestVisible = false,
            IsVisible = false,
        };
        AutomationProperties.SetName(frame, "Hint");
        // Placed again as its size changes after it shows, so it stays inside the editor.
        frame.SizeChanged += (_, e) => FollowSize(e.NewSize);
    }

    public bool IsOpen => frame.IsVisible && frame.Parent is not null;

    /// <summary>What the card says, a line a part: for tests.</summary>
    public string Text => IsOpen ? string.Join('\n', parts.Children.OfType<TextBlock>().Select(part => part.Text)) : string.Empty;

    /// <summary>Shows Markdown in the card, its top at <paramref name="below"/> of the editor's (under the line whose top is
    /// <paramref name="lineTop"/>); nothing shown where the Markdown has no words.</summary>
    public void Show(string markdown, Point below, double lineTop)
    {
        Close();
        foreach ((IReadOnlyList<string> lines, bool code, _) in HoverMarkdown.ByKind(markdown, plain: false, words: true))
        {
            string text = string.Join('\n', lines).Trim('\n', ' ');
            if (text.Length > 0)
            {
                parts.Children.Add(code
                    ? new TextBlock { Text = text, FontFamily = editor.FontFamily, FontSize = editor.FontSize, TextWrapping = TextWrapping.Wrap }
                    : new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap });
            }
        }
        placedBelow = below;
        placedLineTop = lineTop;
        Place();
    }

    /// <summary>Puts the open card under where it was asked to go, or over its line where it does not fit under it, inside
    /// the editor; nothing shown where it has no words or no layer to stand on.</summary>
    private void Place()
    {
        if (parts.Children.Count == 0 || OverlayLayer.GetOverlayLayer(editor) is not { } layer
            || editor.TranslatePoint(placedBelow, layer) is not { } place || editor.TranslatePoint(new Point(placedBelow.X, placedLineTop), layer) is not { } top)
        {
            parts.Children.Clear();
            return;
        }
        if (frame.Parent != layer)
        {
            (frame.Parent as Panel)?.Children.Remove(frame);
            layer.Children.Add(frame);
        }
        frame.IsVisible = true;
        double scale = InterfaceScale.Overlaid(frame);
        frame.Measure(Size.Infinity);
        Size size = frame.DesiredSize * scale;
        Size room = TopLevel.GetTopLevel(editor)?.ClientSize ?? layer.Bounds.Size;
        Canvas.SetLeft(frame, Math.Max(0, Math.Min(place.X, room.Width - size.Width)));
        Canvas.SetTop(frame, place.Y + size.Height > room.Height ? Math.Max(0, top.Y - size.Height - Gaps.Hair) : place.Y);
        placedSize = frame.DesiredSize;
    }

    /// <summary>The open card laid out at another size than it was placed at, placed again as it was once the layout that
    /// changed it is done.</summary>
    private void FollowSize(Size now)
    {
        if (!IsOpen || placingAgain || placedSize == default
            || Math.Abs(now.Width - placedSize.Width) < 0.5 && Math.Abs(now.Height - placedSize.Height) < 0.5)
        {
            return;
        }
        placingAgain = true;
        UiThread.Post(() =>
        {
            placingAgain = false;
            if (IsOpen && (Math.Abs(frame.Bounds.Size.Width - placedSize.Width) >= 0.5 || Math.Abs(frame.Bounds.Size.Height - placedSize.Height) >= 0.5))
            {
                Place();
            }
        });
    }

    public void Close()
    {
        frame.IsVisible = false;
        parts.Children.Clear();
        (frame.Parent as Panel)?.Children.Remove(frame);
    }
}
