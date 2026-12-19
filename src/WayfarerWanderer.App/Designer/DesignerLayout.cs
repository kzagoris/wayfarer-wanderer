using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using WayfarerWanderer.App.Shell;

namespace WayfarerWanderer.App.Designer;

/// <summary>The editor's surface as the designers lay it out, shared by FXML's and the Swing forms' (and the Compose
/// previews' column): five columns, a designer's left side (<see cref="AddSides"/>), a hairline, the editor area, a
/// hairline and its right side; the editor area itself the editor, a hairline and the preview column
/// (<see cref="AddPreview"/>). <c>Code</c> shows the editor alone, <c>Split</c> the editor beside a preview, and
/// <c>Design</c> a designer's sides round its canvas, the editor kept but given no width (its text, caret and undo are
/// the designer's). Each split has a layout of its own round its editor. A designer, one of its kind for the window, adds its
/// sides and preview to the layout of the split showing its file, shown while its file is, lays a drag's overlay over
/// the whole surface (<see cref="AddOverlay"/>), and takes them out again as another split's takes it.</summary>
public sealed class DesignerLayout
{
    /// <summary>How wide the designer's sides start.</summary>
    public const double LeftWidth = 250;

    /// <summary>How wide the designer's right side starts.</summary>
    public const double RightWidth = 300;

    private int previews;
    private bool sides;
    private bool stacked;

    /// <summary>The editor, in the editor area's first column (or row, stacked).</summary>
    private readonly Control editorControl;

    /// <summary>The previews in the preview column (row, stacked), as added.</summary>
    private readonly List<Control> previewControls = [];

    /// <param name="editor">The editor, in the editor area's first column.</param>
    public DesignerLayout(Control editor)
    {
        ArgumentNullException.ThrowIfNull(editor);
        editorControl = editor;
        PreviewDivider = new HairlineDivider(GridResizeDirection.Columns) { IsVisible = false };
        LeftDivider = new HairlineDivider(GridResizeDirection.Columns) { IsVisible = false };
        RightDivider = new HairlineDivider(GridResizeDirection.Columns) { IsVisible = false };
        Grid.SetColumn(PreviewDivider, 1);
        EditorArea.Children.Add(editor);
        EditorArea.Children.Add(PreviewDivider);

        Grid.SetColumn(LeftDivider, 1);
        Grid.SetColumn(EditorArea, 2);
        Grid.SetColumn(RightDivider, 3);
        Area.Children.Add(LeftDivider);
        Area.Children.Add(EditorArea);
        Area.Children.Add(RightDivider);
    }

    /// <summary>The whole surface: what a designer's drags are measured on.</summary>
    public Grid Area { get; } = new() { ColumnDefinitions = new ColumnDefinitions("0,0,*,0,0") };

    /// <summary>The editor and the preview column, in the surface's middle.</summary>
    public Grid EditorArea { get; } = new() { ColumnDefinitions = new ColumnDefinitions("*,0,0") };

    /// <summary>The hairline between the editor and a preview, in Split.</summary>
    public HairlineDivider PreviewDivider { get; }

    /// <summary>The hairline right of a designer's left side, in Design.</summary>
    public HairlineDivider LeftDivider { get; }

    /// <summary>The hairline left of a designer's right side, in Design.</summary>
    public HairlineDivider RightDivider { get; }

    /// <summary>Whether a designer's sides have their width.</summary>
    public bool SidesShown => sides;

    /// <summary>Adds a preview to the preview column, after those added before it and under anything laid over the editor
    /// area since.</summary>
    public void AddPreview(Control preview)
    {
        ArgumentNullException.ThrowIfNull(preview);
        Grid.SetColumn(preview, 2);
        EditorArea.Children.Insert(EditorArea.Children.IndexOf(PreviewDivider) + 1 + previews, preview);
        previews++;
        previewControls.Add(preview);
        if (stacked)
        {
            PlaceForStacked();
        }
    }

    /// <summary>Takes a preview out, for another layout to have.</summary>
    public void RemovePreview(Control preview)
    {
        ArgumentNullException.ThrowIfNull(preview);
        if (!previewControls.Remove(preview))
        {
            return;
        }
        previews--;
        EditorArea.Children.Remove(preview);
        Grid.SetRow(preview, 0);
        Grid.SetColumnSpan(preview, 1);
    }

    /// <summary>Adds a designer's two sides, hidden until its file shows in Design, under every overlay.</summary>
    public void AddSides(Control left, Control right)
    {
        ArgumentNullException.ThrowIfNull(left);
        ArgumentNullException.ThrowIfNull(right);
        left.IsVisible = right.IsVisible = false;
        Grid.SetColumn(left, 0);
        Grid.SetColumn(right, 4);
        Area.Children.Insert(0, right);
        Area.Children.Insert(0, left);
    }

    /// <summary>Takes a designer's sides, and its overlay, out, for another layout to have.</summary>
    public void RemoveSides(Control left, Control right, Control overlay)
    {
        Area.Children.Remove(left);
        Area.Children.Remove(right);
        Area.Children.Remove(overlay);
    }

    /// <summary>Lays a control over the whole surface (a drag's drop overlay).</summary>
    public void AddOverlay(Control overlay)
    {
        ArgumentNullException.ThrowIfNull(overlay);
        Grid.SetColumnSpan(overlay, 5);
        Area.Children.Add(overlay);
    }

    /// <summary>Places the editor, the hairline and the previews for the editor area's rows or columns: beside one
    /// another, or stacked with the editor over the preview and a row's hairline between them, which then splits
    /// rows as the column hairline splits columns.</summary>
    private void PlaceForStacked()
    {
        EditorArea.RowDefinitions = new RowDefinitions(stacked ? "*,1,*" : "*");
        Grid.SetRow(editorControl, 0);
        Grid.SetColumn(editorControl, 0);
        Grid.SetColumnSpan(editorControl, stacked ? 3 : 1);
        Grid.SetRow(PreviewDivider, stacked ? 1 : 0);
        Grid.SetColumn(PreviewDivider, stacked ? 0 : 1);
        Grid.SetColumnSpan(PreviewDivider, stacked ? 3 : 1);
        PreviewDivider.Splitter.ResizeDirection = stacked ? GridResizeDirection.Rows : GridResizeDirection.Columns;
        PreviewDivider.Splitter.Classes.Set(StyleClasses.HairlineRows, stacked);
        PreviewDivider.Splitter.Classes.Set(StyleClasses.Hairline, !stacked);
        foreach (Control preview in previewControls)
        {
            Grid.SetRow(preview, stacked ? 2 : 0);
            Grid.SetColumn(preview, stacked ? 0 : 2);
            Grid.SetColumnSpan(preview, stacked ? 3 : 1);
        }
    }

    /// <summary>Gives the columns their widths: the editor's where the code shows, the hairline and the preview column's
    /// where a preview does beside it or as the canvas, and the sides' where a designer shows. Stacked, the editor is
    /// over the preview with the hairline between them, each the whole width. Sides that already show keep
    /// the widths they were dragged to.</summary>
    public void Arrange(bool code, bool divider, bool preview, bool designing, bool stacked = false)
    {
        if (stacked != this.stacked)
        {
            this.stacked = stacked;
            PlaceForStacked();
        }
        if (stacked)
        {
            EditorArea.RowDefinitions[0].Height = code ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
            EditorArea.RowDefinitions[1].Height = divider ? new GridLength(1) : new GridLength(0);
            EditorArea.RowDefinitions[2].Height = preview ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        }
        else
        {
            EditorArea.ColumnDefinitions[0].Width = code ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
            EditorArea.ColumnDefinitions[1].Width = divider ? new GridLength(1) : new GridLength(0);
            EditorArea.ColumnDefinitions[2].Width = preview ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        }
        PreviewDivider.IsVisible = divider;
        if (designing != sides)
        {
            Area.ColumnDefinitions[0].Width = designing ? new GridLength(LeftWidth) : new GridLength(0);
            Area.ColumnDefinitions[1].Width = designing ? new GridLength(1) : new GridLength(0);
            Area.ColumnDefinitions[3].Width = designing ? new GridLength(1) : new GridLength(0);
            Area.ColumnDefinitions[4].Width = designing ? new GridLength(RightWidth) : new GridLength(0);
            sides = designing;
        }
        LeftDivider.IsVisible = RightDivider.IsVisible = designing;
    }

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
}
