using System.Text;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Passenger.Editor;
using WayfarerWanderer.App.Shell;
using SyntaxLanguage = WayfarerWanderer.App.Shell.Languages.Language;
using FocusRing = WayfarerWanderer.App.Shell.FocusRing;
using TextRun = Avalonia.Controls.Documents.Run;

namespace WayfarerWanderer.App;

/// <summary>An IntelliJ IDEA-style Quick Documentation popup card over the editor: declaring owner with package icon,
/// syntax-coloured signature (wrapping parameters onto indented lines when long), hairline divider, scrollable rich
/// documentation body (paragraphs, inline code chips, bold/italic, clickable links, structured Params/Returns/Throws
/// sections, bullet lists, and fenced code blocks), and a footer bar with the JDK/module/source name plus Copy and
/// Go to Declaration actions. Over a squiggle, the problems there come first, each with its severity's dot, its message and
/// its checker's code, above the documentation (or alone where there is none), as IntelliJ IDEA's and VS Code's hovers show
/// them, and once the language server says how to fix them, the first fix under them and More actions… for the rest.
/// Interactive on hover so the pointer can enter to scroll, select text or click links; sticky when opened via Quick
/// Documentation (<c>Ctrl+Q</c>) until Escape or a click outside. Beside a completion list it documents the suggestion chosen
/// there: it stands and goes with the list, has no footer and never takes the keys.</summary>
public sealed class QuickDocCard
{
    private const double MinCardWidth = 260;
    private const double MaxCardHeight = 380;
    private const int WrapSignatureThreshold = 36;
    private const int InlinePillMaxLength = 42;

    /// <summary>The footer's buttons' square: room around their icons, so the two stand apart and are easy to hit.</summary>
    private const double FooterButton = 22;

    /// <summary>The documentation's words' size, a touch under the signature's (the editor's), so a bigger editor font
    /// grows the words with it; and their lines' height, fixed so a line with a code chip on it is no taller than one
    /// without.</summary>
    private double DocFontSize => Math.Max(13, editor.FontSize - 1);
    private double DocLineHeight => Math.Round(DocFontSize * 1.55);

    private static Cursor? handCursor;

    private readonly CodeEditor editor;

    /// <summary>The completion list the card stands beside; null for a card at a line of the code.</summary>
    private readonly CompletionPopup? list;
    private readonly Border frame;
    private readonly DockPanel layout = new();
    private readonly ScrollViewer scroller;
    private readonly StackPanel content = new() { Spacing = 0 };
    private readonly Border footerBar;
    private TopLevel? watched;
    private QuickDoc? current;

    private RichDocText? steppedBlock;
    private int steppedAt = -1;
    private int closeGeneration;

    /// <summary>Where the open card was asked to go: under <c>Below</c>, or above the line whose top is <c>LineTop</c>.</summary>
    private (Point Below, double LineTop) placedAt;

    /// <summary>The size the open card was placed at, and whether it waits to be placed again as it changes.</summary>
    private Size placedSize;
    private bool placingAgain;

    /// <summary>The most the card's words are given before it is held to the editor's room (<see cref="Place"/>).</summary>
    private double tallest = MaxCardHeight;

    /// <summary>The problems' list at the card's top while it shows problems, which the fixes join.</summary>
    private StackPanel? problemsList;

    private const string FixesRowName = "fixes";

    public QuickDocCard(CodeEditor editor, CompletionPopup? list = null)
    {
        this.editor = editor;
        this.list = list;
        scroller = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            MaxHeight = MaxCardHeight,
            Content = content,
        };
        footerBar = new Border
        {
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(Gaps.Wide, Gaps.Tight, Gaps.Small, Gaps.Tight),
            IsVisible = false,
            [DockPanel.DockProperty] = Dock.Bottom,
        };
        footerBar.Bind(Border.BorderBrushProperty, footerBar.GetResourceObservable(TokenKeys.PopupBorder));
        layout.Children.Add(footerBar);
        layout.Children.Add(scroller);

        frame = new Border
        {
            Classes = { StyleClasses.Popup },
            MinWidth = MinCardWidth,
            MaxWidth = PopupFrame.Medium,
            Padding = new Thickness(0),
            Child = layout,
            Focusable = list is null,
            IsHitTestVisible = true,
            IsVisible = false,
            ClipToBounds = false,
        };
        AutomationProperties.SetName(frame, list is null ? "Quick Documentation" : "Documentation");
        if (list is not null)
        {
            // The keys stay with the editor, whose typing narrows the list, also as the card's words are clicked.
            frame.Styles.Add(new Style(x => x.Is<InputElement>()) { Setters = { new Setter(InputElement.FocusableProperty, false) } });
        }
        // Placed again as its size changes after it shows (its fixes or links landing), so it stays inside the editor.
        frame.SizeChanged += (_, e) => FollowSize(e.NewSize);

        frame.GotFocus += (_, e) =>
        {
            if (e.Source != frame)
            {
                ClearStepped();
            }
        };
        frame.AddHandler(InputElement.KeyDownEvent, OnCardKeyDown, RoutingStrategies.Bubble);
        frame.PropertyChanged += (_, e) =>
        {
            if (e.Property == InputElement.IsKeyboardFocusWithinProperty && e.NewValue is false)
            {
                ClearStepped();
            }
        };
        frame.PointerEntered += (_, _) => closeGeneration++;
        frame.PointerExited += (_, _) =>
        {
            if (!IsSticky && !frame.IsKeyboardFocusWithin)
            {
                ScheduleClose(TimeSpan.FromMilliseconds(220));
            }
        };
        frame.AddHandler(InputElement.PointerPressedEvent, (_, _) => closeGeneration++, RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    /// <summary>Raised when the user clicks an actionable web or file link inside the card.</summary>
    public event Action<Uri>? LinkClicked;

    /// <summary>Raised when the user clicks the Go to Declaration icon in the card's footer.</summary>
    public event Action? GoToDeclarationRequested;

    /// <summary>Raised when the user clicks the fix the card offers.</summary>
    public event Action<QuickFix>? FixChosen;

    /// <summary>Raised when the user clicks More actions…, with all the fixes the card was given.</summary>
    public event Action<IReadOnlyList<QuickFix>>? MoreFixesRequested;

    public bool IsOpen => frame.IsVisible && frame.Parent is not null;

    /// <summary>Whether the card stays open until Escape or a click outside (opened by Quick Documentation).</summary>
    public bool IsSticky { get; private set; }

    public bool IsPointerOver => IsOpen && frame.IsPointerOver;

    public bool IsFocusWithin => IsOpen && frame.IsKeyboardFocusWithin;

    /// <summary>The structured document currently displayed, or null when closed: for tests.</summary>
    public QuickDoc? Document => IsOpen ? current : null;

    /// <summary>The problems the open card shows above its documentation, or none: for tests.</summary>
    public IReadOnlyList<Marker> Problems { get; private set; } = [];

    /// <summary>The note the open card shows under its problems (which of the file's they are), or null: for tests.</summary>
    public string? ProblemsNote { get; private set; }

    /// <summary>The fixes the open card was given for its problems, or none: for tests.</summary>
    public IReadOnlyList<QuickFix> Fixes { get; private set; } = [];

    /// <summary>The fix the open card offers by name, or null: for tests.</summary>
    public QuickFix? OfferedFix => Fixes.FirstOrDefault(f => f.FixesProblem);

    /// <summary>Plain-text content of the open card, or empty when closed: for tests and clipboard copy.</summary>
    public string Text => IsOpen && current is not null
        ? string.Join("\n", Problems.Select(p => p.Message).Append(current.PlainText()).Where(t => t.Length > 0))
        : string.Empty;

    /// <summary>The footer label currently shown, or empty when no footer is shown: for tests.</summary>
    public string FooterText { get; private set; } = string.Empty;

    /// <summary>The documentation shown; null while the card is closed.</summary>
    internal QuickDoc? Shown => IsOpen ? current : null;

    private bool canGo;

    /// <summary>Says another footer in the open card, the rest left as it is.</summary>
    internal void SayFooter(string? footer)
    {
        if (current is not { IsEmpty: false } doc || !IsOpen)
        {
            return;
        }
        footerBar.Child = null;
        BuildFooter(doc, footer, canGo);
    }

    /// <summary>The card's visual frame: for tests and layout inspection.</summary>
    public Border Frame => frame;

    /// <summary>Shows a structured Quick Documentation card anchored to <paramref name="below"/> (under the line whose top
    /// is <paramref name="lineTop"/>), flipping above the line when there is insufficient room below; the
    /// <paramref name="problems"/> there go first, with <paramref name="problemsNote"/> under them (which of the file's
    /// problems they are, and the keys to the others).</summary>
    public void Show(QuickDoc doc, Point below, double lineTop, string? footer = null, bool sticky = false, bool canGoToDeclaration = false,
        IReadOnlyList<Marker>? problems = null, string? problemsNote = null)
    {
        problems ??= [];
        if (doc.IsEmpty && problems.Count == 0)
        {
            Close();
            return;
        }
        Close();
        current = doc;
        Problems = problems;
        ProblemsNote = problems.Count > 0 ? problemsNote : null;
        IsSticky = sticky;
        canGo = canGoToDeclaration;
        ClearStepped();
        closeGeneration++;

        // The room in the card's own units, since it is drawn at the interface's scale.
        Size room = (TopLevel.GetTopLevel(editor)?.ClientSize ?? OverlayLayer.GetOverlayLayer(editor)?.Bounds.Size ?? new Size(800, 600))
            / InterfaceScale.Factor;
        double maxWidth = Math.Clamp(room.Width - (Gaps.Group * 2), MinCardWidth, PopupFrame.ForCode(PopupFrame.Medium, editor.FontSize));
        frame.MaxWidth = maxWidth;
        scroller.MaxHeight = tallest = Math.Clamp(room.Height * 0.58, 180, MaxCardHeight);

        BuildContent(doc, maxWidth);
        if (problems.Count > 0)
        {
            if (content.Children.Count > 0)
            {
                content.Children.Insert(0, Divider(inset: false));
            }
            problemsList = BuildProblems(problems, problemsNote);
            content.Children.Insert(0, problemsList);
        }
        if (!doc.IsEmpty && list is null)
        {
            BuildFooter(doc, footer, canGoToDeclaration);
        }

        if (content.Children.Count == 0 || OverlayLayer.GetOverlayLayer(editor) is not { } layer)
        {
            Close();
            return;
        }

        if (frame.Parent != layer)
        {
            (frame.Parent as Panel)?.Children.Remove(frame);
            layer.Children.Add(frame);
        }
        if (list is null)
        {
            Watch();
        }
        scroller.Offset = default;
        frame.IsVisible = true;
        placedAt = (below, lineTop);
        if (!Place())
        {
            Close();
        }
    }

    /// <summary>Shows a suggestion's documentation beside the list it is chosen in.</summary>
    internal void ShowBesideList(QuickDoc doc) => Show(doc, default, 0);

    /// <summary>The list moved or took another size: the card is placed beside it again, also one that had no room there.</summary>
    internal void Follow()
    {
        if (current is not null && !Place())
        {
            Close();
        }
    }

    /// <summary>Puts the card beside the list, their tops level, on the list's side of its line, so it covers neither the
    /// line nor what stands on the line's other side (Parameter Info): right of it where it fits, else on the side with more
    /// room, narrowed; past the list's end where neither side has room for its least width. Taller than its room, its words
    /// scroll. With no room anywhere it waits unseen.</summary>
    private bool PlaceBeside(CompletionPopup popup)
    {
        if (popup.Standing is not var (at, lineTop, lineBottom) || OverlayLayer.GetOverlayLayer(editor) is not { } layer)
        {
            return false;
        }
        Size room = TopLevel.GetTopLevel(editor)?.ClientSize ?? layer.Bounds.Size;
        double scale = InterfaceScale.Overlaid(frame);
        (double editorTop, double editorBottom) = EditorRows(layer, room);
        bool under = at.Y >= lineTop;
        double top = under ? lineBottom : editorTop, bottom = under ? editorBottom : lineTop;
        double toRight = room.Width - Gaps.Normal - (at.Right + Gaps.Tight), toLeft = at.X - Gaps.Tight - Gaps.Normal;

        double width = Hold(PopupFrame.Medium, double.PositiveInfinity).Width * scale;
        bool right = width <= toRight || (width > toLeft && toRight >= toLeft);
        double side = right ? toRight : toLeft;
        Point place;
        Size size;
        if (side >= MinCardWidth * scale)
        {
            size = Hold(side / scale, (bottom - top) / scale) * scale;
            place = new Point(right ? at.Right + Gaps.Tight : at.X - Gaps.Tight - size.Width, Math.Max(top, Math.Min(at.Y, bottom - size.Height)));
        }
        else
        {
            (top, bottom) = under ? (at.Bottom + Gaps.Tight, bottom) : (top, at.Y - Gaps.Tight);
            size = Hold((room.Width - (Gaps.Normal * 2)) / scale, (bottom - top) / scale) * scale;
            place = new Point(Math.Max(Gaps.Normal, Math.Min(at.X, room.Width - size.Width - Gaps.Normal)), under ? top : bottom - size.Height);
        }
        frame.IsVisible = size.Height <= bottom - top + 0.5;
        Canvas.SetLeft(frame, place.X);
        Canvas.SetTop(frame, place.Y);
        placedSize = frame.DesiredSize;
        return true;
    }

    /// <summary>The card's size held to a width and a height, its words scrolling where they are taller, though never in
    /// fewer than three lines.</summary>
    private Size Hold(double width, double height)
    {
        // Hidden, it would measure as nothing.
        frame.IsVisible = true;
        frame.MaxWidth = Math.Min(width, PopupFrame.ForCode(PopupFrame.Medium, editor.FontSize));
        Size size = Measured(tallest);
        return size.Height <= height ? size : Measured(Math.Max(3 * DocLineHeight, scroller.DesiredSize.Height - (size.Height - height)));

        Size Measured(double words)
        {
            scroller.MaxHeight = words;
            // Measured from the words up, since a measure of the frame alone keeps the size it had.
            scroller.InvalidateMeasure();
            layout.InvalidateMeasure();
            frame.InvalidateMeasure();
            frame.Measure(Size.Infinity);
            return frame.DesiredSize;
        }
    }

    /// <summary>The top and foot of the editor's own rows in the overlay, which bound its cards, not the window's: a short
    /// editor's card stays clear of the tool window under it.</summary>
    private (double Top, double Bottom) EditorRows(OverlayLayer layer, Size room) =>
        (Math.Max(0, editor.TranslatePoint(default, layer)?.Y ?? 0),
            Math.Min(room.Height, editor.TranslatePoint(new Point(0, editor.Bounds.Height), layer)?.Y ?? room.Height));

    /// <summary>Puts the open card under where it was asked to go, or above the line when it does not fit below and there
    /// is more room above, inside the editor: a card taller than the side it goes to is held to that room, its words
    /// scrolling (a short editor over a tool window, long documentation); whether it could.</summary>
    private bool Place()
    {
        if (list is not null)
        {
            return PlaceBeside(list);
        }
        (Point below, double lineTop) = placedAt;
        if (OverlayLayer.GetOverlayLayer(editor) is not { } layer
            || editor.TranslatePoint(below, layer) is not { } place
            || editor.TranslatePoint(new Point(below.X, lineTop), layer) is not { } top)
        {
            return false;
        }
        Size room = TopLevel.GetTopLevel(editor)?.ClientSize ?? layer.Bounds.Size;
        double scale = InterfaceScale.Overlaid(frame);
        scroller.MaxHeight = tallest;
        frame.Measure(new Size(frame.MaxWidth, Math.Max(120, (room.Height / scale) - Gaps.Group)));
        Size size = frame.DesiredSize * scale;
        double left = Math.Max(Gaps.Normal, Math.Min(place.X, room.Width - size.Width - Gaps.Normal));
        (double editorTop, double editorBottom) = EditorRows(layer, room);
        double belowRoom = editorBottom - place.Y - Gaps.Tight;
        double aboveRoom = top.Y - editorTop - Gaps.Tight;
        bool under = size.Height <= belowRoom || belowRoom >= aboveRoom;
        double side = under ? belowRoom : aboveRoom;
        if (size.Height > side && side > 0)
        {
            // Held to the side's room, its words scrolling inside it, never shorter than a few lines.
            scroller.MaxHeight = Math.Max(3 * DocLineHeight, scroller.DesiredSize.Height - ((size.Height - side) / scale));
            frame.Measure(new Size(frame.MaxWidth, Math.Max(120, (room.Height / scale) - Gaps.Group)));
            size = frame.DesiredSize * scale;
        }
        double y = under
            ? Math.Max(Gaps.Normal, Math.Min(place.Y, room.Height - size.Height - Gaps.Normal))
            : Math.Max(Gaps.Normal, top.Y - size.Height - Gaps.Tight);
        Canvas.SetLeft(frame, left);
        Canvas.SetTop(frame, y);
        placedSize = frame.DesiredSize;
        return true;
    }

    /// <summary>The open card laid out at another size than it was placed at, placed again as it was once the layout that
    /// changed it is done: under or over its line, held inside the editor as its new size needs.</summary>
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

    /// <summary>Offers <paramref name="fixes"/> for the problems the open card shows, under them: the first fix for a
    /// problem by name, and More actions… (with <paramref name="moreKeys"/>, the keys that list them all) when there are
    /// others; the card placed again for its new height.</summary>
    public void ShowFixes(IReadOnlyList<QuickFix> fixes, string? moreKeys)
    {
        if (!IsOpen || problemsList is null || fixes.Count == 0)
        {
            return;
        }
        if (problemsList.Children.OfType<WrapPanel>().FirstOrDefault(p => p.Name == FixesRowName) is { } shown)
        {
            problemsList.Children.Remove(shown);
        }
        Fixes = fixes;
        WrapPanel row = new() { Name = FixesRowName, ItemSpacing = Gaps.Wide, LineSpacing = Gaps.Small };
        if (OfferedFix is { } offered)
        {
            row.Children.Add(FixLink(offered.Title, null, () => FixChosen?.Invoke(offered)));
        }
        if (fixes.Count > (OfferedFix is null ? 0 : 1))
        {
            row.Children.Add(FixLink("More actions…", moreKeys, () => MoreFixesRequested?.Invoke(fixes)));
        }
        // Under the problems, above the note saying which of the file's they are.
        problemsList.Children.Insert(ProblemsNote is null ? problemsList.Children.Count : problemsList.Children.Count - 1, row);
        // Measured again from the list up, since a measure of the frame alone keeps the size it had.
        for (Visual? at = problemsList; at is not null; at = at.GetVisualParent())
        {
            (at as Layoutable)?.InvalidateMeasure();
            if (ReferenceEquals(at, frame))
            {
                break;
            }
        }
        Place();
    }

    /// <summary>A fix's link: its words in the link colour, underlined under the pointer, then its keys in a chip.</summary>
    private Button FixLink(string words, string? keys, Action chosen)
    {
        TextBlock label = new() { Text = words, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
        label.Bind(TextElement.ForegroundProperty, label.GetResourceObservable(TokenKeys.Link));
        StackPanel inside = new() { Orientation = Orientation.Horizontal, Spacing = Gaps.Small, Children = { label } };
        if (keys is { Length: > 0 })
        {
            TextBlock chip = new()
            {
                Text = keys,
                FontSize = Math.Max(10.5, editor.FontSize - 2),
                VerticalAlignment = VerticalAlignment.Center,
            };
            chip.Bind(TextElement.ForegroundProperty, chip.GetResourceObservable(TokenKeys.TextMuted));
            Border box = new()
            {
                Child = chip,
                Padding = new Thickness(Gaps.Small, 0),
                CornerRadius = new CornerRadius(3),
                BorderThickness = new Thickness(1),
                VerticalAlignment = VerticalAlignment.Center,
            };
            box.Bind(Border.BorderBrushProperty, box.GetResourceObservable(TokenKeys.PopupBorder));
            inside.Children.Add(box);
        }
        Button link = new()
        {
            Content = inside,
            Padding = new Thickness(0),
            MinHeight = 0,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Cursor = handCursor ??= new Cursor(StandardCursorType.Hand),
            [AutomationProperties.NameProperty] = words,
        };
        link.PointerEntered += (_, _) => label.TextDecorations = TextDecorations.Underline;
        link.PointerExited += (_, _) => label.TextDecorations = null;
        link.Click += (_, e) =>
        {
            e.Handled = true;
            chosen();
        };
        return link;
    }

    /// <summary>Gives the card the keys, as pressing Quick Documentation again while it shows does: the arrows and Page
    /// keys scroll it, Tab and Shift+Tab step through its links (ringed, scrolled into sight), Enter follows the one
    /// stepped to, Escape takes the card away and gives the keys back to the editor; none of these reaches the code.
    /// Focused, its scroller holds the keys so arrow keys that would move the caret scroll the card instead.</summary>
    public void TakeKeys()
    {
        if (!IsOpen)
        {
            return;
        }
        scroller.Focus();
        if (!frame.IsKeyboardFocusWithin)
        {
            frame.Focus();
        }
    }

    /// <summary>Whether a link is stepped to by the keys, and what it opens: for tests.</summary>
    public Uri? SteppedLinkTarget => steppedBlock is { } block && steppedAt >= 0 && steppedAt < block.Links.Count ? block.Links[steppedAt].Target : null;

    private void OnCardKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || !IsOpen || !frame.IsKeyboardFocusWithin)
        {
            return;
        }
        switch (e.Key)
        {
            case Key.Escape:
                e.Handled = true;
                Close();
                break;
            case Key.Tab:
                e.Handled = true;
                Step(e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? -1 : 1);
                break;
            case Key.Down:
                e.Handled = true;
                ScrollBy(DocLineHeight);
                break;
            case Key.Up:
                e.Handled = true;
                ScrollBy(-DocLineHeight);
                break;
            case Key.PageDown:
                e.Handled = true;
                ScrollBy(scroller.Bounds.Height);
                break;
            case Key.PageUp:
                e.Handled = true;
                ScrollBy(-scroller.Bounds.Height);
                break;
            case Key.Home:
                e.Handled = true;
                ScrollTo(0);
                break;
            case Key.End:
                e.Handled = true;
                ScrollTo(double.MaxValue);
                break;
            case Key.Enter when steppedBlock is { } block && steppedAt >= 0 && steppedAt < block.Links.Count:
                e.Handled = true;
                LinkClicked?.Invoke(block.Links[steppedAt].Target);
                break;
        }
    }

    private void ScrollBy(double dy) => ScrollTo(scroller.Offset.Y + dy);

    private void ScrollTo(double y)
    {
        double max = Math.Max(0, scroller.Extent.Height - scroller.Bounds.Height);
        scroller.Offset = new Point(scroller.Offset.X, Math.Clamp(y, 0, max));
    }

    /// <summary>One of the card's tab stops stepped to: a documentation link or a footer or fix button, in the order
    /// they stand, round from either end.</summary>
    private sealed record StepTarget(RichDocText? Block, int Link, Button? Button);

    private List<StepTarget> StepTargets()
    {
        List<StepTarget> targets = [];
        foreach (Visual visual in content.GetVisualDescendants())
        {
            if (visual is RichDocText block)
            {
                for (int link = 0; link < block.Links.Count; link++)
                {
                    targets.Add(new StepTarget(block, link, null));
                }
            }
            else if (visual is Button { IsEffectivelyVisible: true, IsEffectivelyEnabled: true, Focusable: true } button)
            {
                targets.Add(new StepTarget(null, -1, button));
            }
        }
        foreach (Visual visual in footerBar.GetVisualDescendants())
        {
            if (visual is Button { IsEffectivelyVisible: true, IsEffectivelyEnabled: true, Focusable: true } button)
            {
                targets.Add(new StepTarget(null, -1, button));
            }
        }
        return targets;
    }

    private void Step(int direction)
    {
        List<StepTarget> targets = StepTargets();
        if (targets.Count == 0)
        {
            return;
        }
        int current = targets.FindIndex(t => t.Button?.IsFocused == true);
        if (current < 0 && steppedBlock is { } heldBlock)
        {
            current = targets.FindIndex(t => ReferenceEquals(t.Block, heldBlock) && t.Link == steppedAt);
        }
        int next = current < 0
            ? direction > 0 ? 0 : targets.Count - 1
            : (current + direction + targets.Count) % targets.Count;
        ClearStepped();
        StepTarget target = targets[next];
        if (target.Block is { } block)
        {
            steppedBlock = block;
            steppedAt = target.Link;
            block.SteppedLink = target.Link;
            ScrollLinkIntoSight(block, target.Link);
            // Back to the card itself: a button stepped from keeps the keys otherwise, and its Enter (its own
            // action) runs before the card's handler that follows the stepped-to link.
            frame.Focus();
        }
        else if (target.Button is { } button)
        {
            button.Focus(NavigationMethod.Tab);
            button.BringIntoView();
        }
    }

    private void ClearStepped()
    {
        if (steppedBlock is { } block)
        {
            block.SteppedLink = -1;
        }
        steppedBlock = null;
        steppedAt = -1;
    }

    /// <summary>Scrolls the card so the stepped-to link stands in sight.</summary>
    private void ScrollLinkIntoSight(RichDocText block, int link)
    {
        Rect bounds = block.BoundsOfLink(link);
        if (bounds == default || block.TranslatePoint(bounds.TopLeft, content) is not { } at)
        {
            return;
        }
        double view = scroller.Bounds.Height > 0 ? scroller.Bounds.Height : tallest;
        double top = scroller.Offset.Y;
        if (at.Y < top)
        {
            ScrollTo(at.Y);
        }
        else if (at.Y + bounds.Height > top + view)
        {
            ScrollTo(at.Y + bounds.Height - view);
        }
    }

    /// <summary>Promotes an open hover card to sticky (e.g., pressing Quick Documentation while already hovered).</summary>
    public void MakeSticky()
    {
        if (!IsOpen)
        {
            return;
        }
        IsSticky = true;
        closeGeneration++;
        scroller.Focus();
    }

    /// <summary>Schedules closing the card after <paramref name="delay"/> unless it is sticky, hovered, or focused.</summary>
    public void ScheduleClose(TimeSpan delay)
    {
        if (!IsOpen || IsSticky || list is not null)
        {
            return;
        }
        int generation = ++closeGeneration;
        DispatcherTimer.RunOnce(() =>
        {
            if (generation == closeGeneration && IsOpen && !IsSticky && !frame.IsPointerOver && !frame.IsKeyboardFocusWithin)
            {
                Close();
            }
        }, delay);
    }

    public void Close()
    {
        ClearStepped();
        closeGeneration++;
        bool returnFocus = frame.IsKeyboardFocusWithin;
        frame.IsVisible = false;
        content.Children.Clear();
        footerBar.Child = null;
        footerBar.IsVisible = false;
        FooterText = string.Empty;
        current = null;
        Problems = [];
        ProblemsNote = null;
        Fixes = [];
        problemsList = null;
        IsSticky = false;
        (frame.Parent as Panel)?.Children.Remove(frame);
        if (returnFocus && editor.IsVisible)
        {
            editor.Focus();
        }
    }

    private void BuildContent(QuickDoc doc, double maxWidth)
    {
        content.Children.Clear();
        bool hasHeader = !string.IsNullOrWhiteSpace(doc.Owner) || !string.IsNullOrWhiteSpace(doc.Signature);
        bool hasBody = doc.Body.Count > 0;

        if (hasHeader)
        {
            StackPanel header = new()
            {
                Spacing = Gaps.Small,
                Margin = new Thickness(Gaps.Wide, Gaps.Normal, Gaps.Wide, Gaps.Normal),
            };
            if (!string.IsNullOrWhiteSpace(doc.Owner))
            {
                header.Children.Add(BuildOwnerRow(doc.Owner));
            }
            if (!string.IsNullOrWhiteSpace(doc.Signature))
            {
                header.Children.Add(BuildSignature(doc.Signature, doc.SignatureLanguage));
            }
            content.Children.Add(header);
        }

        if (hasHeader && hasBody)
        {
            content.Children.Add(Divider(inset: true));
        }

        if (hasBody)
        {
            StackPanel body = new()
            {
                Spacing = Gaps.Normal,
                // Wider on the right, so the scrollbar stays clear of the words.
                Margin = new Thickness(Gaps.Wide, Gaps.Normal, Gaps.Wide + Gaps.Small, Gaps.Normal + Gaps.Tight),
            };
            StackPanel? tags = null;
            foreach (QuickDocBlock block in doc.Body)
            {
                // Params, Returns, Throws and the like that follow one another share one box, apart from the prose.
                if (block is QuickDocTagSection section)
                {
                    if (tags is null)
                    {
                        tags = new StackPanel
                        {
                            Spacing = Gaps.Tight,
                            // Their labels share one column, so their text starts together.
                            [Grid.IsSharedSizeScopeProperty] = true,
                        };
                        body.Children.Add(TagBox(tags));
                    }
                    tags.Children.Add(BuildTagSection(section));
                    continue;
                }
                tags = null;
                if (BuildBlock(block) is { } control)
                {
                    body.Children.Add(control);
                }
            }
            if (body.Children.Count > 0)
            {
                content.Children.Add(body);
            }
        }
    }

    /// <summary>Each problem as a row: its severity's dot, then what it says, and its checker's code under it, muted.</summary>
    private StackPanel BuildProblems(IReadOnlyList<Marker> problems, string? note)
    {
        StackPanel list = new()
        {
            Spacing = Gaps.Normal,
            Margin = new Thickness(Gaps.Wide, Gaps.Normal, Gaps.Wide, Gaps.Normal),
        };
        foreach (Marker problem in problems)
        {
            Ellipse dot = new()
            {
                Width = 8,
                Height = 8,
                Margin = new Thickness(0, 5, 0, 0),
                VerticalAlignment = VerticalAlignment.Top,
                [DockPanel.DockProperty] = Dock.Left,
            };
            dot.Bind(Shape.FillProperty, dot.GetResourceObservable(problem.Kind switch
            {
                MarkerKind.Error => TokenKeys.Editor_Error,
                MarkerKind.Info => TokenKeys.Editor_Info,
                _ => TokenKeys.Editor_Warning,
            }));
            StackPanel words = new() { Spacing = Gaps.Hair };
            AddMessage(words, problem.Said);
            if (problem.Code is { Length: > 0 } code)
            {
                words.Children.Add(Muted(code));
            }
            list.Children.Add(new DockPanel { HorizontalSpacing = Gaps.Normal, Children = { dot, words } });
        }
        if (note is { Length: > 0 })
        {
            list.Children.Add(Muted(note));
        }
        return list;
    }

    // From Passenger d97d75a0f src/Passenger.App/Debugging/ExceptionCard.cs, MIT (notices/Passenger/LICENSE).
    private static void AddMessage(StackPanel words, string text)
    {
        const int firstLines = 5;
        SelectableTextBlock message = new()
        {
            Text = text,
            FontWeight = FontWeight.SemiBold,
            TextWrapping = TextWrapping.Wrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = firstLines,
        };
        message.Bind(TextElement.ForegroundProperty, message.GetResourceObservable(TokenKeys.Text));
        ToolTip.SetServiceEnabled(message, false);
        Button toggle = PopupFrame.Action("Show Whole Message", Toggle);
        toggle.HorizontalAlignment = HorizontalAlignment.Left;
        toggle.IsVisible = false;
        message.SizeChanged += (_, _) =>
        {
            var lines = message.TextLayout.TextLines;
            toggle.IsVisible = message.MaxLines == 0 || lines.Count > 0
                && (lines[^1].HasCollapsed || lines[^1].FirstTextSourceIndex + lines[^1].Length < text.Length);
        };
        words.Children.Add(message);
        words.Children.Add(toggle);

        void Toggle(Button action)
        {
            bool expand = message.MaxLines != 0;
            message.MaxLines = expand ? 0 : firstLines;
            action.Content = expand ? "Show First Lines" : "Show Whole Message";
        }
    }

    private TextBlock Muted(string text)
    {
        TextBlock block = new()
        {
            Text = text,
            FontSize = Math.Max(11, editor.FontSize - 1.5),
            TextWrapping = TextWrapping.Wrap,
        };
        block.Bind(TextElement.ForegroundProperty, block.GetResourceObservable(TokenKeys.TextMuted));
        return block;
    }

    private Control BuildOwnerRow(string owner)
    {
        PathIcon icon = new()
        {
            Width = 14,
            Height = 14,
            VerticalAlignment = VerticalAlignment.Center,
        };
        // Quiet, so the signature under it leads.
        icon.Bind(PathIcon.DataProperty, icon.GetResourceObservable(IconKeys.Package));
        icon.Bind(TemplatedControl.ForegroundProperty, icon.GetResourceObservable(TokenKeys.TextMuted));

        SelectableTextBlock name = new()
        {
            Text = owner,
            FontFamily = editor.FontFamily,
            FontSize = Math.Max(11.5, editor.FontSize - 1.5),
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
        };
        name.Bind(TextElement.ForegroundProperty, name.GetResourceObservable(TokenKeys.TextMuted));

        return new DockPanel
        {
            HorizontalSpacing = Gaps.Small,
            Children =
            {
                icon,
                name,
            },
        };
    }

    private Control BuildSignature(string signature, string languageInfo)
    {
        SyntaxLanguage? language = QuickDocSyntax.LanguageOf(languageInfo);
        IReadOnlyList<SyntaxSpan> rawSpans = QuickDocSyntax.Tokenize(signature, language);

        string shown = signature;
        IReadOnlyList<SyntaxSpan> spans = rawSpans;
        if (ShouldBreakParameters(signature) && QuickDocSyntax.BreakParameters(signature) is { } formatted)
        {
            shown = formatted.Text;
            spans = formatted.Map(rawSpans);
        }

        SelectableTextBlock block = BuildHighlightedCodeBlock(shown, spans, language);
        block.LineHeight = Math.Round(editor.FontSize * 1.45);
        return block;
    }

    private static bool ShouldBreakParameters(string signature)
    {
        if (signature.Contains('\n', StringComparison.Ordinal))
        {
            return false;
        }
        int open = signature.IndexOf('(');
        int close = signature.LastIndexOf(')');
        if (open < 0 || close <= open + 1)
        {
            return false;
        }
        // Format parameter lists on separate indented lines when long enough or multi-parameter, matching IDEA.
        return signature.Length >= WrapSignatureThreshold || signature.AsSpan(open + 1, close - open - 1).Contains(',');
    }

    private SelectableTextBlock BuildHighlightedCodeBlock(string code, IReadOnlyList<SyntaxSpan> spans, SyntaxLanguage? language)
    {
        SelectableTextBlock block = new()
        {
            FontFamily = editor.FontFamily,
            FontSize = editor.FontSize,
            TextWrapping = TextWrapping.Wrap,
            Inlines = [],
        };
        block.Bind(TextElement.ForegroundProperty, block.GetResourceObservable(TokenKeys.Editor_Text));
        if (language is not null)
        {
            ThemeLanguages.Follow(block, language.Id);
        }

        int at = 0;
        foreach (SyntaxSpan span in spans)
        {
            if (span.Start < at || span.End > code.Length)
            {
                continue;
            }
            if (span.Start > at)
            {
                block.Inlines.Add(new TextRun(code[at..span.Start]));
            }
            TextRun run = new(code[span.Start..span.End]);
            if (span.Kind != TokenKind.Text)
            {
                ApplyTokenLook(block, run, span.Kind);
            }
            block.Inlines.Add(run);
            at = span.End;
        }
        if (at < code.Length)
        {
            block.Inlines.Add(new TextRun(code[at..]));
        }
        return block;
    }

    private static void ApplyTokenLook(Control host, TextRun run, TokenKind kind)
    {
        run.Bind(TextElement.ForegroundProperty, host.GetResourceObservable($"Passenger.Syntax.{kind}"));
        string styleKey = $"Passenger.SyntaxStyle.{kind}";
        run.Bind(TextElement.FontWeightProperty, host.GetResourceObservable(styleKey, set =>
            (set is string named ? named.Contains("Bold", StringComparison.Ordinal) : kind is TokenKind.Heading or TokenKind.Bold)
                ? FontWeight.Bold
                : FontWeight.Normal));
        run.Bind(TextElement.FontStyleProperty, host.GetResourceObservable(styleKey, set =>
            (set is string named ? named.Contains("Italic", StringComparison.Ordinal) : kind is TokenKind.UserInput or TokenKind.Italic)
                ? FontStyle.Italic
                : FontStyle.Normal));
    }

    private Control? BuildBlock(QuickDocBlock block) => block switch
    {
        QuickDocParagraph paragraph => BuildRichText(paragraph.Inlines, paragraph.HeadingLevel),
        QuickDocCodeBlock code => BuildFencedCodeBlock(code),
        QuickDocList list => BuildList(list),
        QuickDocTagSection section => BuildTagSection(section),
        QuickDocDivider => Divider(inset: false),
        _ => null,
    };

    private Control BuildFencedCodeBlock(QuickDocCodeBlock block)
    {
        SyntaxLanguage? language = QuickDocSyntax.LanguageOf(block.Language);
        IReadOnlyList<SyntaxSpan> spans = QuickDocSyntax.Tokenize(block.Code, language);
        SelectableTextBlock code = BuildHighlightedCodeBlock(block.Code, spans, language);
        code.FontSize = Math.Max(11.5, editor.FontSize - 0.5);
        Border container = new()
        {
            Classes = { StyleClasses.Code },
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(Gaps.Normal, Gaps.Small),
            Child = code,
        };
        container.Bind(Border.BackgroundProperty, container.GetResourceObservable(TokenKeys.Field));
        return container;
    }

    private Control BuildList(QuickDocList list)
    {
        StackPanel stack = new() { Spacing = Gaps.Tight };
        for (int i = 0; i < list.Items.Count; i++)
        {
            TextBlock bullet = new()
            {
                Text = list.Ordered ? $"{list.Start + i}." : "•",
                MinWidth = 16,
                TextAlignment = list.Ordered ? TextAlignment.Right : TextAlignment.Center,
                Margin = new Thickness(0, 0, Gaps.Small, 0),
                FontSize = DocFontSize,
                LineHeight = DocLineHeight,
            };
            bullet.Bind(TextElement.ForegroundProperty, bullet.GetResourceObservable(TokenKeys.TextMuted));

            Control itemText = BuildRichText(list.Items[i]);
            Grid.SetColumn(itemText, 1);
            stack.Children.Add(new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("Auto,*"),
                Children = { bullet, itemText },
            });
        }
        return stack;
    }

    private Control BuildTagSection(QuickDocTagSection section)
    {
        Grid grid = new()
        {
            ColumnDefinitions =
            [
                new ColumnDefinition(GridLength.Auto) { SharedSizeGroup = "TagLabel" },
                new ColumnDefinition(GridLength.Star),
            ],
            ColumnSpacing = Gaps.Normal,
        };

        // The label's line as tall as the text's beside it, so their baselines meet; bold, without its colon, as a
        // heading for its column.
        TextBlock label = new()
        {
            Text = section.Label.TrimEnd(':'),
            VerticalAlignment = VerticalAlignment.Top,
            FontSize = DocFontSize,
            FontWeight = FontWeight.SemiBold,
            LineHeight = DocLineHeight,
        };
        label.Bind(TextElement.ForegroundProperty, label.GetResourceObservable(TokenKeys.TextMuted));
        grid.Children.Add(label);

        // Thrown exceptions are types, which IntelliJ IDEA shows in the link colour.
        bool namesTypes = section.Label == "Throws:";
        StackPanel items = new() { Spacing = Gaps.Hair };
        Grid.SetColumn(items, 1);
        foreach (QuickDocTagItem item in section.Items)
        {
            List<QuickDocInline> composed = [];
            if (!string.IsNullOrWhiteSpace(item.Name))
            {
                composed.Add(namesTypes ? new QuickDocTypeName(item.Name) : new QuickDocCodeSpan(item.Name));
                if (item.Description.Count > 0)
                {
                    composed.Add(new QuickDocText(" – "));
                }
            }
            composed.AddRange(item.Description);
            items.Children.Add(BuildRichText(composed));
        }
        grid.Children.Add(items);
        return grid;
    }

    /// <summary>The box the tag sections share: a faint wash of the text's colour, which shows on any popup's ground.</summary>
    private static Border TagBox(Control sections)
    {
        Border box = new()
        {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(Gaps.Wide, Gaps.Small),
            Margin = new Thickness(0, Gaps.Hair, 0, 0),
            Child = sections,
        };
        box.Bind(Border.BackgroundProperty, box.GetResourceObservable(TokenKeys.Hover));
        return box;
    }

    private Control BuildRichText(IReadOnlyList<QuickDocInline> inlines, int headingLevel = 0)
    {
        RichDocText block = new(editor.FontFamily, target => LinkClicked?.Invoke(target))
        {
            TextWrapping = TextWrapping.Wrap,
            FontSize = DocFontSize,
            LineHeight = DocLineHeight,
        };
        block.Bind(TextElement.ForegroundProperty, block.GetResourceObservable(TokenKeys.Text));
        if (headingLevel > 0)
        {
            block.FontWeight = FontWeight.SemiBold;
            if (headingLevel <= 2)
            {
                block.FontSize = 14.5;
                block.LineHeight = 22;
            }
        }
        block.Append(inlines);
        return block;
    }

    private void BuildFooter(QuickDoc doc, string? contextFooter, bool canGoToDeclaration)
    {
        string? label = !string.IsNullOrWhiteSpace(doc.SourceLabel) ? doc.SourceLabel : contextFooter;
        Uri? sourceUri = !string.IsNullOrWhiteSpace(doc.SourceTarget) ? TryActionableUri(doc.SourceTarget) : null;
        FooterText = label ?? string.Empty;

        Grid row = new() { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = Gaps.Small };

        // Right-aligned compact action buttons (Go to Declaration + Copy), matching IDEA's bottom-right controls.
        StackPanel actions = new()
        {
            Orientation = Orientation.Horizontal,
            Spacing = Gaps.Tight,
            VerticalAlignment = VerticalAlignment.Center,
            [Grid.ColumnProperty] = 1,
        };

        if (canGoToDeclaration)
        {
            Button go = ToolButtons.Of(IconKeys.DocumentText, "Go to Declaration", () =>
            {
                Close();
                GoToDeclarationRequested?.Invoke();
            });
            go.Focusable = true;
            go.Classes.Add(StyleClasses.Small);
            go.Width = go.Height = FooterButton;
            actions.Children.Add(go);
        }

        Button copy = ToolButtons.Of(IconKeys.Copy, "Copy Documentation", CopyToClipboard);
        copy.Focusable = true;
        copy.Classes.Add(StyleClasses.Small);
        copy.Width = copy.Height = FooterButton;
        actions.Children.Add(copy);

        if (!string.IsNullOrWhiteSpace(label))
        {
            PathIcon icon = new()
            {
                Width = 14,
                Height = 14,
                VerticalAlignment = VerticalAlignment.Center,
            };
            icon.Bind(PathIcon.DataProperty, icon.GetResourceObservable(IconKeys.Explorer));
            icon.Bind(TemplatedControl.ForegroundProperty, icon.GetResourceObservable(TokenKeys.TextMuted));

            Control labelControl;
            if (sourceUri is not null)
            {
                Button link = new()
                {
                    Classes = { StyleClasses.Link, StyleClasses.Caption },
                    Content = label,
                    VerticalAlignment = VerticalAlignment.Center,
                    Padding = new Thickness(0),
                    MinHeight = 0,
                };
                link.Click += (_, _) => LinkClicked?.Invoke(sourceUri);
                labelControl = link;
            }
            else
            {
                TextBlock caption = new()
                {
                    Classes = { StyleClasses.Caption },
                    Text = label,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                };
                caption.Bind(TextElement.ForegroundProperty, caption.GetResourceObservable(TokenKeys.TextMuted));
                labelControl = caption;
            }

            row.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = Gaps.Small,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { icon, labelControl },
            });
        }

        row.Children.Add(actions);
        footerBar.Child = row;
        footerBar.IsVisible = true;
    }

    private void CopyToClipboard()
    {
        if (Text is { Length: > 0 } text)
        {
            IdeErrors.Observe(Shell.ToolWindows.ListMenus.CopyAsync(editor, text));
        }
    }

    private static Border Divider(bool inset)
    {
        Border rule = new()
        {
            Height = 1,
            Margin = inset ? new Thickness(Gaps.Wide, 0) : new Thickness(0, Gaps.Hair),
        };
        rule.Bind(Border.BackgroundProperty, rule.GetResourceObservable(TokenKeys.PopupBorder));
        return rule;
    }

    private static Uri? TryActionableUri(string target) =>
        Uri.TryCreate(target, UriKind.Absolute, out Uri? uri)
        && (uri.Scheme is "http" or "https" || uri.IsFile)
            ? uri
            : null;

    /// <summary>Dismisses the card on Escape or any click outside the card.</summary>
    private void Watch()
    {
        if (watched is not null || TopLevel.GetTopLevel(editor) is not { } top)
        {
            return;
        }
        watched = top;
        top.AddHandler(InputElement.PointerPressedEvent, (_, e) =>
        {
            if (!IsOpen || frame.IsPointerOver)
            {
                return;
            }
            if (e.Source is Visual source && (source == frame || source.GetVisualAncestors().Any(a => a == frame || a is MenuItem or ContextMenu or PopupRoot or OverlayPopupHost)))
            {
                return;
            }
            Close();
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        top.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Escape && IsOpen)
            {
                Close();
                e.Handled = true;
            }
        }, RoutingStrategies.Tunnel);
    }

    /// <summary>A type's name in a tag section (a thrown exception): a code chip in the link colour.</summary>
    private sealed record QuickDocTypeName(string Value) : QuickDocInline
    {
        public override void AppendPlain(StringBuilder target) => target.Append(Value);
    }

    /// <summary>Selectable rich-text paragraph supporting bold, italic, inline code pills and clickable links.</summary>
    private sealed class RichDocText : SelectableTextBlock
    {
        /// <summary>Code's size beside the words: a touch smaller, as monospace runs large.</summary>
        private double CodeSize => FontSize - 1;

        private readonly FontFamily codeFont;
        private readonly Action<Uri> openLink;
        private readonly List<(int Start, int End, Uri Target)> links = [];
        private int steppedLink = -1;

        /// <summary>The links in the words, in their order: where each stands and what it opens.</summary>
        public IReadOnlyList<(int Start, int End, Uri Target)> Links => links;

        /// <summary>The link the keys stepped to (a card's Tab), ringed as what has the keys is; -1 for none.</summary>
        public int SteppedLink
        {
            get => steppedLink;
            set
            {
                if (steppedLink != value)
                {
                    steppedLink = value;
                    InvalidateVisual();
                }
            }
        }

        /// <summary>Where a link is drawn among the words, every line of it within.</summary>
        public Rect BoundsOfLink(int index)
        {
            if (index < 0 || index >= links.Count)
            {
                return default;
            }
            (int start, int end, _) = links[index];
            return TextLayout.HitTestTextRange(start, end - start)
                .Aggregate(default(Rect), (all, run) => all == default ? run : all.Union(run));
        }

        protected override void RenderTextLayout(DrawingContext context, Point origin)
        {
            base.RenderTextLayout(context, origin);
            if (steppedLink < 0 || steppedLink >= links.Count || Foreground is not { } ink)
            {
                return;
            }
            (int start, int end, _) = links[steppedLink];
            Pen pen = new(ink);
            IBrush ring = Tokens.Brush(this, TokenKeys.Focus);
            foreach (Rect run in TextLayout.HitTestTextRange(start, end - start))
            {
                double y = origin.Y + run.Bottom - 1;
                context.DrawLine(pen, new Point(origin.X + run.Left, y), new Point(origin.X + run.Right, y));
                FocusRing.Draw(context, run.Translate(origin), 0, ring);
            }
        }
        private readonly StringBuilder shown = new();

        public RichDocText(FontFamily codeFont, Action<Uri> openLink)
        {
            this.codeFont = codeFont;
            this.openLink = openLink;
            Inlines ??= [];
        }

        public void Append(IReadOnlyList<QuickDocInline> parts, bool bold = false, bool italic = false, Uri? link = null)
        {
            foreach (QuickDocInline part in parts)
            {
                switch (part)
                {
                    case QuickDocText text:
                        PutRun(text.Value, bold, italic, link, code: false);
                        break;
                    case QuickDocCodeSpan code:
                        PutCode(code.Value, bold, italic, link, TokenKeys.Text);
                        break;
                    case QuickDocTypeName type:
                        PutCode(type.Value, bold, italic, link, TokenKeys.Link);
                        break;
                    case QuickDocBold strong:
                        Append(strong.Parts, bold: true, italic, link);
                        break;
                    case QuickDocItalic emphasis:
                        Append(emphasis.Parts, bold, italic: true, link);
                        break;
                    case QuickDocLink linked:
                        Uri? uri = TryActionableUri(linked.Target);
                        int start = shown.Length;
                        Append(linked.Parts, bold, italic, uri ?? link);
                        if (uri is not null && shown.Length > start)
                        {
                            links.Add((start, shown.Length, uri));
                        }
                        break;
                    case QuickDocBreak:
                        Inlines!.Add(new LineBreak());
                        shown.Append('\n');
                        break;
                }
            }
        }

        private void PutCode(string code, bool bold, bool italic, Uri? link, string ink)
        {
            // Short inline code tokens render as IDEA-style rounded pills; longer spans stay wrapping runs.
            if (code.Length <= InlinePillMaxLength && !code.Contains('\n') && link is null)
            {
                TextBlock label = new()
                {
                    Text = code,
                    FontFamily = codeFont,
                    FontSize = CodeSize,
                    LineHeight = LineHeight - 3,
                    FontWeight = bold ? FontWeight.SemiBold : FontWeight.Normal,
                    FontStyle = italic ? FontStyle.Italic : FontStyle.Normal,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                label.Bind(TextElement.ForegroundProperty, label.GetResourceObservable(ink));
                // A faint wash of the text's colour, which shows on any popup's ground, light or dark.
                Border pill = new()
                {
                    CornerRadius = new CornerRadius(3),
                    Padding = new Thickness(4, 0),
                    Margin = new Thickness(1, 0),
                    Child = label,
                };
                pill.Bind(Border.BackgroundProperty, pill.GetResourceObservable(TokenKeys.Hover));
                // On the words' baseline, by its own word's: centred, its monospace word sat above the words beside it.
                TextBlock.SetBaselineOffset(pill, label.TextLayout.Baseline);
                Inlines!.Add(new InlineUIContainer(pill) { BaselineAlignment = BaselineAlignment.Baseline });
                shown.Append('\uFFFC');
                return;
            }
            PutRun(code, bold, italic, link, code: true);
        }

        private void PutRun(string text, bool bold, bool italic, Uri? link, bool code)
        {
            TextRun run = new(text);
            if (bold)
            {
                run.FontWeight = FontWeight.SemiBold;
            }
            if (italic)
            {
                run.FontStyle = FontStyle.Italic;
            }
            if (code)
            {
                run.FontFamily = codeFont;
                run.FontSize = CodeSize;
                run.Bind(TextElement.BackgroundProperty, this.GetResourceObservable(TokenKeys.Hover));
            }
            if (link is not null)
            {
                run.Bind(TextElement.ForegroundProperty, this.GetResourceObservable(TokenKeys.Link));
            }
            Inlines!.Add(run);
            shown.Append(text);
        }

        private Uri? LinkAt(Point point)
        {
            if (links.Count == 0)
            {
                return null;
            }
            int at = TextLayout.HitTestPoint(point).TextPosition;
            (int start, int end, Uri? target) = links.FirstOrDefault(l => at >= l.Start && at < l.End);
            return target is not null && TextLayout.HitTestTextRange(start, end - start).Any(rect => rect.Contains(point))
                ? target
                : null;
        }

        protected override void OnPointerMoved(PointerEventArgs e)
        {
            base.OnPointerMoved(e);
            if (LinkAt(e.GetPosition(this)) is null)
            {
                ClearValue(CursorProperty);
            }
            else
            {
                Cursor = handCursor ??= new Cursor(StandardCursorType.Hand);
            }
        }

        protected override void OnPointerReleased(PointerReleasedEventArgs e)
        {
            base.OnPointerReleased(e);
            if (e.InitialPressMouseButton == MouseButton.Left && SelectionStart == SelectionEnd && LinkAt(e.GetPosition(this)) is { } target)
            {
                e.Handled = true;
                openLink(target);
            }
        }
    }
}
