using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using WayfarerWanderer.App.Shell;

namespace WayfarerWanderer.App.Compose;

/// <summary>A Kotlin file's previews beside the editor (Split): a header with how the drawing stands and Build &amp;
/// Refresh, then a card for each <c>@Preview</c>, headed with its function (and the name it gives) and its line, showing
/// the frame the module's own Compose drew of it, shrunk to fit the pane's width, or why it did not draw. The card whose
/// preview holds the caret is outlined in the accent (<see cref="Outlined"/>); a click on a card goes to its preview
/// (<see cref="CardClicked"/>). Why nothing draws shows in place of the cards where nothing can.</summary>
public sealed class ComposePreviewPane : DockPanel
{
    private readonly TextBlock status = new() { Classes = { StyleClasses.Caption }, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock count = new() { Classes = { StyleClasses.Caption, StyleClasses.Muted }, VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel list = new() { Spacing = Gaps.Group, Margin = new Thickness(Gaps.Group) };
    private readonly TextBlock emptyText = new()
    {
        Classes = { StyleClasses.Muted },
        TextWrapping = TextWrapping.Wrap,
        TextAlignment = TextAlignment.Center,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        MaxWidth = 320,
        Margin = new Thickness(Gaps.Group),
    };
    private readonly ScrollViewer scroller;
    private readonly List<CardView> views = [];
    private ComposePreviewCard? outlined;

    public ComposePreviewPane(ComposePreviewModel model)
    {
        Model = model;
        status.Bind(TextBlock.ForegroundProperty, status.GetResourceObservable(TokenKeys.TextMuted));
        Refresh = new Button { Content = "Build & Refresh", Classes = { StyleClasses.Caption }, VerticalAlignment = VerticalAlignment.Center };
        ToolTip.SetTip(Refresh, "Build the module and draw its previews again");
        TextBlock title = new() { Text = "Preview", Classes = { StyleClasses.Strong, StyleClasses.Caption }, VerticalAlignment = VerticalAlignment.Center };
        Grid headerRow = new()
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto"),
            ColumnSpacing = Gaps.Normal,
            Children = { title, status, count, Refresh },
        };
        Grid.SetColumn(status, 1);
        Grid.SetColumn(count, 2);
        Grid.SetColumn(Refresh, 3);
        Border header = new()
        {
            Padding = new Thickness(Gaps.Wide, Gaps.Tight),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = headerRow,
            [DockPanel.DockProperty] = Dock.Top,
        };
        header.Bind(Border.BorderBrushProperty, header.GetResourceObservable(TokenKeys.Divider));

        scroller = new ScrollViewer
        {
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            Content = list,
        };
        Panel body = new() { Children = { scroller, emptyText }, ClipToBounds = true };
        body.Bind(Panel.BackgroundProperty, body.GetResourceObservable(TokenKeys.Panel));
        Children.Add(header);
        Children.Add(body);

        Model.Changed += (_, _) => Show();
        Show();
    }

    /// <summary>What the pane shows.</summary>
    public ComposePreviewModel Model { get; }

    /// <summary>Build &amp; Refresh: builds the module and draws its previews again.</summary>
    public Button Refresh { get; }

    /// <summary>A card clicked.</summary>
    public event EventHandler<ComposePreviewCard>? CardClicked;

    /// <summary>The words of the header's status.</summary>
    public string StatusShown => status.Text ?? string.Empty;

    /// <summary>Why nothing draws, while nothing does.</summary>
    public string? EmptyShown => emptyText.IsVisible ? emptyText.Text : null;

    /// <summary>The cards as shown, each with its heading and why it did not draw (null where it drew or waits).</summary>
    public IReadOnlyList<(string Heading, bool Drawn, string? Error)> CardsShown =>
        [.. views.Select(view => (view.Heading, view.Card.Frame is not null, view.Card.Error))];

    /// <summary>The card outlined (the caret's), or null.</summary>
    public ComposePreviewCard? Outlined
    {
        get => outlined;
        set
        {
            if (ReferenceEquals(value, outlined))
            {
                return;
            }
            outlined = value;
            foreach (CardView view in views)
            {
                view.Outline(ReferenceEquals(view.Card, outlined));
            }
            if (views.FirstOrDefault(view => ReferenceEquals(view.Card, outlined)) is { } shown)
            {
                shown.BringIntoView();
            }
        }
    }

    /// <summary>Clicks a card, as a click on it does: for tests.</summary>
    public void Click(ComposePreviewCard card) => CardClicked?.Invoke(this, card);

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (TopLevel.GetTopLevel(this) is { } top)
        {
            Model.Scale = top.RenderScaling;
        }
    }

    private void Show()
    {
        status.Text = Model.Status;
        int drawable = Model.Cards.Count(card => !card.Preview.TakesParameters);
        count.Text = Model.Cards.Count == 1 ? "1 preview" : $"{Model.Cards.Count} previews";
        count.IsVisible = Model.Cards.Count > 0;
        emptyText.Text = Model.Empty ?? (Model.Cards.Count == 0 ? "No @Preview functions in this file." : null);
        emptyText.IsVisible = emptyText.Text is { Length: > 0 };
        scroller.IsVisible = Model.Empty is null && Model.Cards.Count > 0;
        Refresh.IsEnabled = drawable > 0;

        // A card's view is kept while its card is, so a frame redrawn does not move the list.
        Dictionary<ComposePreviewCard, CardView> kept = views.ToDictionary(view => view.Card);
        views.Clear();
        list.Children.Clear();
        foreach (ComposePreviewCard card in Model.Cards)
        {
            if (!kept.Remove(card, out CardView? view))
            {
                view = new CardView(card);
                view.PointerPressed += (_, e) =>
                {
                    if (e.GetCurrentPoint(view).Properties.IsLeftButtonPressed)
                    {
                        CardClicked?.Invoke(this, view.Card);
                        e.Handled = true;
                    }
                };
            }
            view.Show();
            view.Outline(ReferenceEquals(card, outlined));
            views.Add(view);
            list.Children.Add(view);
        }
        if (outlined is not null && !Model.Cards.Contains(outlined))
        {
            outlined = null;
        }
    }

    /// <summary>A card: its heading, then its frame on a sheet, or why it did not draw.</summary>
    private sealed class CardView : StackPanel
    {
        private readonly TextBlock name = new() { Classes = { StyleClasses.Code, StyleClasses.Strong }, TextTrimming = TextTrimming.CharacterEllipsis };
        private readonly TextBlock line = new() { Classes = { StyleClasses.Code, StyleClasses.Muted } };
        private readonly Image image = new() { Stretch = Stretch.Fill };
        // The frame at its size in dp, shrunk (never grown) to the pane's width.
        private readonly Viewbox fit;
        private readonly TextBlock words = new() { Classes = { StyleClasses.Caption }, TextWrapping = TextWrapping.Wrap };
        private readonly Border sheet;

        public CardView(ComposePreviewCard card)
        {
            Card = card;
            Spacing = Gaps.Tight;
            Cursor = new Cursor(StandardCursorType.Hand);
            Background = Brushes.Transparent;
            fit = new Viewbox { Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly, HorizontalAlignment = HorizontalAlignment.Left, Child = image };
            Grid heading = new() { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { name, line } };
            Grid.SetColumn(line, 1);
            sheet = new Border
            {
                BorderThickness = new Thickness(2),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(1),
                HorizontalAlignment = HorizontalAlignment.Left,
                Child = new Panel { Children = { fit, words } },
            };
            sheet.BorderBrush = Brushes.Transparent;
            Children.Add(heading);
            Children.Add(sheet);
        }

        public ComposePreviewCard Card { get; }

        public string Heading => name.Text ?? string.Empty;

        public void Show()
        {
            name.Text = Card.Preview.Label;
            line.Text = $"L{Card.Preview.Line}";
            image.Source = Card.Frame;
            if (Card.Frame is not null)
            {
                Size size = Card.FrameSize;
                image.Width = size.Width;
                image.Height = size.Height;
            }
            fit.IsVisible = Card.Frame is not null;
            words.Text = Card.Error ?? (Card.Frame is null ? Card.Waiting ? "Drawing…" : "Not drawn yet" : null);
            words.IsVisible = words.Text is not null && (Card.Error is not null || Card.Frame is null);
            if (Card.Error is not null)
            {
                words.Bind(TextBlock.ForegroundProperty, words.GetResourceObservable(TokenKeys.Error));
            }
            else
            {
                words.Bind(TextBlock.ForegroundProperty, words.GetResourceObservable(TokenKeys.TextMuted));
            }
            Opacity = Card.Waiting && Card.Frame is not null ? 0.6 : 1;
        }

        public void Outline(bool on)
        {
            if (on)
            {
                sheet.Bind(Border.BorderBrushProperty, sheet.GetResourceObservable(TokenKeys.Accent));
            }
            else
            {
                sheet.Bind(Border.BorderBrushProperty, sheet.GetResourceObservable(TokenKeys.Divider));
            }
        }
    }
}
