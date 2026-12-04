using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;

namespace WayfarerWanderer.App.Shell;

/// <summary>The notices over the window's bottom-right corner, above the status bar, as IntelliJ IDEA shows its balloons:
/// each a card that stays while what it tells of holds (a missing JDK or language server, a failed import), with the
/// notice's own buttons, and a × that closes the card without settling anything. A closed card's notice is counted for the
/// status bar (<see cref="ClosedCount"/>), whose button opens them again (<see cref="Reopen"/>); a notice that goes away
/// and comes back shows its card again.</summary>
public sealed class NoticeStack : StackPanel
{
    /// <summary>A card's width: room for a sentence or two above its buttons.</summary>
    public const double CardWidth = 400;

    private readonly List<(Control Notice, Border Card)> cards = [];
    private readonly HashSet<Control> closed = [];

    public NoticeStack()
    {
        Spacing = Gaps.Normal;
        Width = CardWidth;
        HorizontalAlignment = HorizontalAlignment.Right;
        VerticalAlignment = VerticalAlignment.Bottom;
        Margin = new Thickness(0, 0, Gaps.Wide, Gaps.Wide);
    }

    /// <summary>A notice's body as a card holds it: its words, then its buttons in a row below them, the first the one it
    /// most asks for.</summary>
    public static StackPanel Body(Control words, params Button[] buttons)
    {
        if (buttons.Length > 0)
        {
            buttons[0].Classes.Add(StyleClasses.Primary);
        }
        WrapPanel row = new() { ItemSpacing = Gaps.Small, LineSpacing = Gaps.Small };
        foreach (Button button in buttons)
        {
            button.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(button);
        }
        return new StackPanel { Spacing = Gaps.Wide, Children = { words, row } };
    }

    /// <summary>Raised when the count of closed notices changes.</summary>
    public event EventHandler? ClosedChanged;

    /// <summary>Notices shown whose card was closed.</summary>
    public int ClosedCount => closed.Count(n => n.IsVisible);

    /// <summary>The card a notice shows in.</summary>
    public Border CardOf(Control notice) => cards.First(c => c.Notice == notice).Card;

    /// <summary>Whether <paramref name="notice"/>'s card shows: the notice shows and its card was not closed.</summary>
    public bool Shows(Control notice) => CardOf(notice).IsVisible;

    /// <summary>Adds a notice, in a card that shows while the notice does; the first added stands lowest.</summary>
    public void Add(Control notice)
    {
        PathIcon mark = new() { Width = 16, Height = 16, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 0, 0) };
        mark.Bind(PathIcon.DataProperty, mark.GetResourceObservable(IconKeys.Error));
        mark.Bind(PathIcon.ForegroundProperty, mark.GetResourceObservable(TokenKeys.Warning));
        Button close = ToolButtons.Of(IconKeys.Close, "Close", () => Close(notice));
        close.VerticalAlignment = VerticalAlignment.Top;
        close.Margin = new Thickness(0, -4, -6, 0);
        Grid layout = new()
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
            ColumnSpacing = Gaps.Normal,
            Children = { mark, notice, close },
        };
        Grid.SetColumn(notice, 1);
        Grid.SetColumn(close, 2);
        Border card = new() { Classes = { StyleClasses.Popup }, Padding = PopupFrame.Inset, Child = layout };
        cards.Add((notice, card));
        Children.Insert(0, card);
        notice.PropertyChanged += (_, e) =>
        {
            if (e.Property == IsVisibleProperty)
            {
                if (!notice.IsVisible)
                {
                    closed.Remove(notice);
                }
                Refresh(notice);
                ClosedChanged?.Invoke(this, EventArgs.Empty);
            }
        };
        Refresh(notice);
    }

    /// <summary>Closes a notice's card; the notice stays counted until it goes away.</summary>
    public void Close(Control notice)
    {
        if (closed.Add(notice))
        {
            Refresh(notice);
            ClosedChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Shows every closed card again.</summary>
    public void Reopen()
    {
        Control[] again = [.. closed];
        closed.Clear();
        foreach (Control notice in again)
        {
            Refresh(notice);
        }
        ClosedChanged?.Invoke(this, EventArgs.Empty);
    }

    private void Refresh(Control notice) => CardOf(notice).IsVisible = notice.IsVisible && !closed.Contains(notice);
}
