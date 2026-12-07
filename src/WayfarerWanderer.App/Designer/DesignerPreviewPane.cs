using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using WayfarerWanderer.App.Shell;

namespace WayfarerWanderer.App.Designer;

/// <summary>A designer file's live preview beside the editor (Split), and the canvas of its designer (Design), shared by
/// the FXML and Swing form designers: a header naming it with how the drawing stands and the design size it is laid out
/// at, with a notice under it where the file's build has one to give (<see cref="Notice"/>); the frame the real toolkit
/// drew, shrunk to fit, with the element the caret is in outlined in the accent and labelled with its label and line; an
/// error laid over the last frame while the text does not load (half typed); why nothing draws where nothing does; and
/// under it the outlined element's attributes, read only. A click on the frame picks the deepest element under the
/// pointer (<see cref="ElementClicked"/>).</summary>
public class DesignerPreviewPane : DockPanel
{
    /// <summary>Room left round the frame.</summary>
    private const double Room = Gaps.Group;

    /// <summary>The attributes strip's height, fixed so a pick never moves the frame.</summary>
    private const double PropertiesHeight = 140;

    private readonly TextBlock status = new() { Classes = { StyleClasses.Caption }, VerticalAlignment = VerticalAlignment.Center };
    private readonly FrameView frame;
    private readonly Panel body;
    private readonly Border errorBanner;
    private readonly Border notesBanner;
    private readonly TextBlock errorText = new() { TextWrapping = TextWrapping.Wrap, Classes = { StyleClasses.Caption } };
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
    private readonly TextBlock notesText = new() { Classes = { StyleClasses.Muted, StyleClasses.Caption }, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock nothingPicked = new()
    {
        Text = "Click an element in the frame, or put the caret in one, to see its attributes.",
        Classes = { StyleClasses.Muted, StyleClasses.Caption },
        TextWrapping = TextWrapping.Wrap,
    };
    private readonly Border properties;
    private readonly Grid propertiesHead;
    private readonly TextBlock propertiesTitle = new() { Classes = { StyleClasses.Code, StyleClasses.Strong }, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock propertiesWhere = new() { Classes = { StyleClasses.Code, StyleClasses.Muted }, VerticalAlignment = VerticalAlignment.Center };
    private readonly Grid propertyRows = new() { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = Gaps.Wide, RowSpacing = Gaps.Hair };
    private readonly TextBlock title = new() { Text = "Preview", Classes = { StyleClasses.Strong, StyleClasses.Caption }, VerticalAlignment = VerticalAlignment.Center };
    private readonly Border noticeBanner;
    private readonly TextBlock noticeText = new() { TextWrapping = TextWrapping.Wrap, Classes = { StyleClasses.Caption } };
    private DesignerElement? outlined;
    private bool designing;

    public DesignerPreviewPane(DesignerPreviewModel model)
    {
        Model = model;
        frame = new FrameView(this);

        status.Bind(TextBlock.ForegroundProperty, status.GetResourceObservable(TokenKeys.TextMuted));
        DesignSizes = new FormDropDown
        {
            ItemsSource = DesignSize.Offered,
            SelectedItem = DesignSize.Own,
            Classes = { StyleClasses.Compact, StyleClasses.Caption },
            VerticalAlignment = VerticalAlignment.Center,
            MinWidth = 120,
            // A drop-down takes all the room it is offered: held to its words' width, it leaves the status its room and
            // stays inside a narrow canvas's header.
            MaxWidth = 150,
        };
        ToolTip.SetTip(DesignSizes, "The size the root is laid out at");
        DesignSizes.SelectionChanged += (_, _) =>
        {
            if (DesignSizes.SelectedItem is DesignSize chosen)
            {
                Model.DesignSize = chosen;
            }
        };
        Grid headerRow = new()
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
            ColumnSpacing = Gaps.Normal,
            Children = { title, status, DesignSizes },
        };
        Grid.SetColumn(status, 1);
        Grid.SetColumn(DesignSizes, 2);
        Border header = new()
        {
            Padding = new Thickness(Gaps.Wide, Gaps.Tight),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = headerRow,
            [DockPanel.DockProperty] = Dock.Top,
        };
        header.Bind(Border.BorderBrushProperty, header.GetResourceObservable(TokenKeys.Divider));

        noticeBanner = new Border
        {
            IsVisible = false,
            Padding = new Thickness(Gaps.Wide, Gaps.Small),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = noticeText,
            [DockPanel.DockProperty] = Dock.Top,
        };
        noticeBanner.Bind(Border.BackgroundProperty, noticeBanner.GetResourceObservable(TokenKeys.Banner));
        noticeBanner.Bind(Border.BorderBrushProperty, noticeBanner.GetResourceObservable(TokenKeys.Divider));

        errorBanner = new Border
        {
            IsVisible = false,
            Padding = new Thickness(Gaps.Wide, Gaps.Small),
            BorderThickness = new Thickness(0, 0, 0, 1),
            VerticalAlignment = VerticalAlignment.Top,
            Child = errorText,
        };
        errorBanner.Bind(Border.BackgroundProperty, errorBanner.GetResourceObservable(TokenKeys.Banner));
        errorBanner.Bind(Border.BorderBrushProperty, errorBanner.GetResourceObservable(TokenKeys.Error));
        errorText.Bind(TextBlock.ForegroundProperty, errorText.GetResourceObservable(TokenKeys.Error));

        propertiesHead = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            Children = { propertiesTitle, propertiesWhere },
        };
        Grid.SetColumn(propertiesWhere, 1);
        properties = new Border
        {
            IsVisible = false,
            Padding = new Thickness(Gaps.Wide, Gaps.Small),
            BorderThickness = new Thickness(0, 1, 0, 0),
            // One height whatever is picked: a strip that grew and shrank with the attribute count moved the frame above
            // it up and down (and rescaled it) on every pick.
            Height = PropertiesHeight,
            [DockPanel.DockProperty] = Dock.Bottom,
            Child = new ScrollViewer
            {
                HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
                Content = new StackPanel { Spacing = Gaps.Tight, Children = { propertiesHead, nothingPicked, propertyRows } },
            },
        };
        properties.Bind(Border.BorderBrushProperty, properties.GetResourceObservable(TokenKeys.Divider));

        notesBanner = new Border
        {
            IsVisible = false,
            Padding = new Thickness(Gaps.Wide, Gaps.Small),
            BorderThickness = new Thickness(0, 1, 0, 0),
            MaxHeight = 76,
            [DockPanel.DockProperty] = Dock.Bottom,
            Child = new ScrollViewer
            {
                HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
                Content = notesText,
            },
        };
        notesBanner.Bind(Border.BackgroundProperty, notesBanner.GetResourceObservable(TokenKeys.Banner));
        notesBanner.Bind(Border.BorderBrushProperty, notesBanner.GetResourceObservable(TokenKeys.Divider));

        body = new Panel { Children = { frame, emptyText, errorBanner }, ClipToBounds = true };
        body.Bind(Panel.BackgroundProperty, body.GetResourceObservable(TokenKeys.Panel));
        Children.Add(header);
        Children.Add(noticeBanner);
        Children.Add(properties);
        Children.Add(notesBanner);
        Children.Add(body);

        Model.Changed += (_, _) => Show();
        Show();
    }

    /// <summary>What the pane shows.</summary>
    public DesignerPreviewModel Model { get; }

    /// <summary>The design size chooser in the header.</summary>
    public FormDropDown DesignSizes { get; }

    /// <summary>The words of the header's status.</summary>
    public string StatusShown => status.Text ?? string.Empty;

    /// <summary>The error laid over the frame, while one is.</summary>
    public string? ErrorShown => errorBanner.IsVisible ? errorText.Text : null;

    /// <summary>Why nothing draws, while nothing does.</summary>
    public string? EmptyShown => emptyText.IsVisible ? emptyText.Text : null;

    /// <summary>Previewer notes (such as placeholder substitutions) shown under the frame in both Split and Design.</summary>
    public string? NotesShown => notesBanner.IsVisible ? notesText.Text : null;

    /// <summary>What the header's notice says (a build that does not compile the file), or null for none.</summary>
    public string? Notice
    {
        get => noticeBanner.IsVisible ? noticeText.Text : null;
        set
        {
            noticeText.Text = value;
            noticeBanner.IsVisible = value is { Length: > 0 };
        }
    }

    /// <summary>The label over the outlined element: <c>Button #convertBtn · L13</c>, or null.</summary>
    public string? OutlineLabel => outlined is { } element ? $"{element.Label} · L{element.Box.Line}" : null;

    /// <summary>The attributes the strip under the frame shows, as name and value.</summary>
    public IReadOnlyList<(string Name, string Value)> PropertiesShown =>
        outlined?.Attributes ?? [];

    /// <summary>The element outlined in the frame (the caret's), or null.</summary>
    public DesignerElement? Outlined
    {
        get => outlined;
        set
        {
            if (Equals(value, outlined))
            {
                return;
            }
            outlined = value;
            ShowProperties();
            frame.InvalidateArrange();
            frame.InvalidateVisual();
        }
    }

    /// <summary>An element clicked in the frame, the deepest under the pointer.</summary>
    public event EventHandler<DesignerElement>? ElementClicked;

    /// <summary>Clicks the frame at a point in the design's units, as a click there does: for tests.</summary>
    public bool ClickAt(Point design)
    {
        int index = Model.ElementAt(design);
        if (index < 0)
        {
            return false;
        }
        ElementClicked?.Invoke(this, Model.Elements[index]);
        return true;
    }

    /// <summary>How much the frame is shrunk to fit the pane: at most 1.</summary>
    public double Zoom => frame.Zoom;

    /// <summary>Whether it is the designer's canvas (Design) rather than the preview beside the code (Split): titled
    /// Canvas, without the attributes strip the Inspector stands in for.</summary>
    public bool Designing
    {
        get => designing;
        set
        {
            designing = value;
            title.Text = value ? "Canvas" : "Preview";
            ShowProperties();
        }
    }

    /// <summary>Lays a control over the frame, in the frame's room and under the error and the why-nothing-draws words: a
    /// designer's own marks on its canvas (the Swing designer's row and column captions).</summary>
    public void AddLayer(Control layer)
    {
        ArgumentNullException.ThrowIfNull(layer);
        body.Children.Insert(body.Children.IndexOf(frame) + 1, layer);
    }

    /// <summary>A point of the pane as a point of the design, or null off the frame.</summary>
    public Point? DesignPointAt(Point inPane)
    {
        if (Model.Frame is null || frame.Zoom <= 0 || this.TranslatePoint(inPane, frame) is not { } at || !frame.DrawnAt.Contains(at))
        {
            return null;
        }
        return new Point((at.X - frame.DrawnAt.X) / frame.Zoom, (at.Y - frame.DrawnAt.Y) / frame.Zoom);
    }

    /// <summary>A rectangle of the design as the pane draws it, in the pane's coordinates.</summary>
    public Rect ViewRectOf(Rect design)
    {
        Rect drawn = frame.DrawnAt;
        Point topLeft = new(drawn.X + (design.X * frame.Zoom), drawn.Y + (design.Y * frame.Zoom));
        Point at = frame.TranslatePoint(topLeft, this) ?? topLeft;
        return new Rect(at, new Size(design.Width * frame.Zoom, design.Height * frame.Zoom));
    }

    private void Show()
    {
        bool drawn = Model.Frame is not null;
        status.Text = Model.Status;
        emptyText.Text = Model.Empty;
        emptyText.IsVisible = !drawn && Model.Empty is { Length: > 0 };
        errorText.Text = Model.Error;
        errorBanner.IsVisible = Model.Error is not null;
        notesText.Text = string.Join(Environment.NewLine, Model.Notes.Select(n => n.Line is { } line ? $"Line {line}: {n.Message}" : n.Message));
        notesText.IsVisible = Model.Notes.Count > 0;
        notesBanner.IsVisible = Model.Notes.Count > 0;
        if (outlined is not null && !Model.Elements.Contains(outlined))
        {
            // Drawn again or moved: the outline follows the same element where it still is.
            outlined = Model.Elements.FirstOrDefault(e => e.Box == outlined.Box && e.Name == outlined.Name)
                ?? Model.Elements.FirstOrDefault(e => e.NameStart == outlined.NameStart);
        }
        ShowProperties();
        frame.Image = Model.Frame;
        frame.AskScale();
        frame.InvalidateMeasure();
        frame.InvalidateArrange();
        frame.InvalidateVisual();
    }

    private void ShowProperties()
    {
        // Shown whenever the frame is (Split), picked or not, so picking the first element does not move the frame either.
        properties.IsVisible = !designing;
        nothingPicked.IsVisible = outlined is null;
        propertiesHead.IsVisible = outlined is not null;
        propertyRows.Children.Clear();
        propertyRows.RowDefinitions.Clear();
        if (outlined is not { } element)
        {
            propertiesTitle.Text = string.Empty;
            propertiesWhere.Text = string.Empty;
            return;
        }
        propertiesTitle.Text = element.Label;
        propertiesWhere.Text = string.Create(CultureInfo.InvariantCulture, $"Line {element.Box.Line} · {element.Box.Width:0} × {element.Box.Height:0}");
        int row = 0;
        foreach ((string attributeName, string attributeValue) in element.Attributes)
        {
            propertyRows.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            TextBlock name = new() { Text = attributeName, Classes = { StyleClasses.Caption, StyleClasses.Muted } };
            TextBlock value = new() { Text = attributeValue, Classes = { StyleClasses.Code }, TextTrimming = TextTrimming.CharacterEllipsis };
            Grid.SetRow(name, row);
            Grid.SetRow(value, row);
            Grid.SetColumn(value, 1);
            propertyRows.Children.Add(name);
            propertyRows.Children.Add(value);
            row++;
        }
    }

    /// <summary>The frame shrunk to fit and centred, the outline and its label over it, a click picking an element.</summary>
    private sealed class FrameView : Panel
    {
        private readonly DesignerPreviewPane pane;
        private readonly Image image = new() { Stretch = Stretch.Fill };
        // The frame's edge round the image: a hairline and a soft shadow, so a form's grey (JavaFX's #F4F4F4, Metal's
        // #EEEEEE) does not melt into the light canvas round it. The image is its child, so the two are rounded to pixels as one.
        private readonly Border sheet = new()
        {
            BorderThickness = new Thickness(1),
            BoxShadow = BoxShadows.Parse("0 12 28 -12 #5E142337"),
            IsHitTestVisible = false,
            IsVisible = false,
        };
        private readonly Border outline = new() { BorderThickness = new Thickness(2), IsHitTestVisible = false, IsVisible = false };
        private readonly Border badge;
        private readonly TextBlock badgeText = new() { Classes = { StyleClasses.Code }, FontSize = 11 };
        private Rect drawnAt;

        public FrameView(DesignerPreviewPane pane)
        {
            this.pane = pane;
            Background = Brushes.Transparent;
            Cursor = new Cursor(StandardCursorType.Hand);
            outline.Bind(Border.BorderBrushProperty, outline.GetResourceObservable(TokenKeys.Accent));
            sheet.Bind(Border.BorderBrushProperty, sheet.GetResourceObservable(TokenKeys.WindowEdge));
            sheet.Child = image;
            badge = new Border { Classes = { StyleClasses.Tag }, IsHitTestVisible = false, IsVisible = false, Child = badgeText };
            badge.Bind(Border.BackgroundProperty, badge.GetResourceObservable(TokenKeys.Accent));
            badgeText.Bind(TextBlock.ForegroundProperty, badgeText.GetResourceObservable(TokenKeys.AccentText));
            Children.Add(sheet);
            Children.Add(outline);
            Children.Add(badge);
            SizeChanged += (_, _) => AskScale();
        }

        public Avalonia.Media.Imaging.Bitmap? Image
        {
            get => image.Source as Avalonia.Media.Imaging.Bitmap;
            set => image.Source = value;
        }

        public double Zoom { get; private set; } = 1;

        /// <summary>Where the frame is drawn, in its own coordinates.</summary>
        public Rect DrawnAt => drawnAt;

        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            if (TopLevel.GetTopLevel(this) is { } top)
            {
                top.ScalingChanged += OnScalingChanged;
            }
            AskScale();
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            if (TopLevel.GetTopLevel(this) is { } top)
            {
                top.ScalingChanged -= OnScalingChanged;
            }
            base.OnDetachedFromVisualTree(e);
        }

        private void OnScalingChanged(object? sender, EventArgs e) => AskScale();

        /// <summary>The scale the frame should be drawn at for the pixels it covers: the window's, by the zoom that fits it.</summary>
        public void AskScale()
        {
            if (!IsEffectivelyVisible || Bounds.Width <= 0)
            {
                // A pane not shown asks no scale, so it never undoes the one the shown pane asked.
                return;
            }
            double window = (TopLevel.GetTopLevel(this)?.RenderScaling ?? 1) * InterfaceScale.Factor;
            pane.Model.Scale = window * FitZoom(Bounds.Size);
        }

        private double FitZoom(Size room)
        {
            Size design = pane.Model.FrameSize;
            if (design.Width <= 0 || design.Height <= 0 || room.Width <= 0 || room.Height <= 0)
            {
                return 1;
            }
            return Math.Min(1, Math.Min((room.Width - (2 * Room)) / design.Width, (room.Height - (2 * Room)) / design.Height)) is var fit && fit > 0.05 ? fit : 0.05;
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            foreach (Control child in Children)
            {
                child.Measure(Size.Infinity);
            }
            return default;
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            Size design = pane.Model.FrameSize;
            Zoom = FitZoom(finalSize);
            Size shown = new(design.Width * Zoom, design.Height * Zoom);
            drawnAt = new Rect(new Point(Math.Max(Room, (finalSize.Width - shown.Width) / 2), Math.Max(Room, (finalSize.Height - shown.Height) / 2)), shown);
            image.IsVisible = image.Source is not null;
            sheet.IsVisible = image.IsVisible;
            sheet.Arrange(drawnAt.Inflate(1));
            if (pane.outlined is { } element && image.IsVisible)
            {
                Rect box = new(drawnAt.X + (element.Box.X * Zoom), drawnAt.Y + (element.Box.Y * Zoom), element.Box.Width * Zoom, element.Box.Height * Zoom);
                Rect around = box.Inflate(2);
                outline.IsVisible = true;
                outline.Arrange(around);
                badgeText.Text = pane.OutlineLabel;
                badge.IsVisible = true;
                badge.Measure(Size.Infinity);
                Size label = badge.DesiredSize;
                double y = around.Y - label.Height;
                badge.Arrange(new Rect(new Point(around.X, y < 0 ? around.Bottom : y), label));
            }
            else
            {
                outline.IsVisible = false;
                badge.IsVisible = false;
                outline.Arrange(default);
                badge.Arrange(default);
            }
            return finalSize;
        }

        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            base.OnPointerPressed(e);
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || image.Source is null || Zoom <= 0)
            {
                return;
            }
            Point at = e.GetPosition(this);
            if (!drawnAt.Contains(at))
            {
                return;
            }
            e.Handled = pane.ClickAt(new Point((at.X - drawnAt.X) / Zoom, (at.Y - drawnAt.Y) / Zoom));
        }
    }
}
