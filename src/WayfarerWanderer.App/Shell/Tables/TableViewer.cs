// From Passenger 33a182be9 src/Passenger.App/Tables/TableViewer.cs, MIT (notices/Passenger/LICENSE): CSV and TSV
// read-only viewer (no Excel sheets or resource editing), English literals, row filter box, and partial-file notice banner.
using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Passenger.Core;
using WayfarerWanderer.App.Shell.ToolWindows;

namespace WayfarerWanderer.App.Shell.Tables;

/// <summary>An editor group's CSV/TSV viewer: a bar over the editor (Table and Text toggle, First row is header, row filter
/// and size), a plain truncation banner when only part of the file is shown, and the <see cref="CellGrid"/> laid over the
/// editor while the table shows. Each file's chosen cells and scroll are kept for when its tab is shown again.</summary>
public sealed class TableViewer
{
    private readonly Segments<int> choices = new();
    private readonly CheckBox header = new()
    {
        Name = "TableHeaderRow",
        Classes = { StyleClasses.Caption },
        Content = "First row is header",
        Margin = new Thickness(Gaps.Wide, 0, 0, 0),
        VerticalAlignment = VerticalAlignment.Center,
    };
    private readonly TextBox filter = SearchBox.Of("Filter rows", "Filter table rows");
    private readonly TextBlock size = new()
    {
        Name = "TableSize",
        Classes = { StyleClasses.Muted, StyleClasses.Caption },
        VerticalAlignment = VerticalAlignment.Center,
        TextTrimming = TextTrimming.CharacterEllipsis,
    };
    private readonly Dictionary<TableFile, ((int, int) Anchor, (int, int) Caret, Vector Scroll)> kept = [];
    private TableFile? file;
    private bool painting;
    private bool shownTable;

    public TableViewer()
    {
        filter.Name = "TableFilter";
        filter.Width = 200;
        filter.Margin = new Thickness(Gaps.Wide, 0, 0, 0);
        filter.VerticalAlignment = VerticalAlignment.Center;
        ToolTip.SetTip(filter, "Filter rows matching text (view only)");
        TypedText.Hear(filter, () =>
        {
            if (!painting && file is not null)
            {
                file.SetFilter(filter.Text ?? string.Empty);
            }
        });
        filter.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                if (!string.IsNullOrEmpty(filter.Text))
                {
                    filter.Text = string.Empty;
                    file?.SetFilterNow(string.Empty);
                }
                TakeKeys();
                e.Handled = true;
            }
            else if (e.Key == Key.Enter)
            {
                file?.SetFilterNow(filter.Text ?? string.Empty);
                TakeKeys();
                e.Handled = true;
            }
        };

        choices.Add(0, "Table", "ShowTable");
        choices.Add(1, "Text", "ShowText");
        choices.Chosen += (_, index) => Choose(index);

        Bar = TablePage.Bar(new DockPanel
        {
            Margin = new Thickness(Gaps.Normal, 0),
            Children =
            {
                new Border { [DockPanel.DockProperty] = Dock.Right, Child = size, Margin = new Thickness(Gaps.Wide, 0, 0, 0) },
                new ScrollViewer
                {
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                    Content = new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        VerticalAlignment = VerticalAlignment.Center,
                        Children = { choices, header, filter },
                    },
                },
            },
        });

        Notice = new Banner { Name = "TableTruncationBanner" };
        Header = new StackPanel { IsVisible = false, Children = { Bar, Notice } };
        DockPanel.SetDock(Header, Dock.Top);

        header.IsCheckedChanged += (_, _) =>
        {
            if (!painting && file is not null)
            {
                if (HeaderToggleRequested is { } toggle)
                {
                    toggle();
                }
                else
                {
                    file.HeaderRow = header.IsChecked == true;
                }
            }
        };

        Body = new GridPlace(View) { IsVisible = false };
        View.SortRequested += (_, wanted) => file?.SortBy(wanted);
        View.WriteRefused += (_, why) =>
        {
            if (!string.IsNullOrEmpty(why))
            {
                Refused?.Invoke(this, why);
            }
        };
    }

    /// <summary>Optional hook so toggling the header checkbox routes through the registered IDE action.</summary>
    public Action? HeaderToggleRequested { get; set; }

    /// <summary>Raised when a grid operation (such as an oversized clipboard copy) is refused with a plain reason.</summary>
    public event EventHandler<string>? Refused;

    /// <summary>The header area over the editor (the toolbar and any partial-file notice), docked at the group's top.</summary>
    public StackPanel Header { get; }

    /// <summary>The bar over the editor, shown for a CSV/TSV file whether its table or its text shows.</summary>
    public Border Bar { get; }

    /// <summary>The banner shown beneath the bar when bounds limit what is displayed.</summary>
    public Banner Notice { get; }

    /// <summary>What lies over the editor while the table shows, hiding it: the grid, or why there is none (reading or
    /// failed), which then takes the keys in the grid's place.</summary>
    public GridPlace Body { get; }

    public CellGrid View { get; } = new() { Name = "CsvTableGrid" };

    /// <summary>The row filter input in the toolbar.</summary>
    public TextBox FilterBox => filter;

    /// <summary>The file shown, null while the group shows no table file.</summary>
    public TableFile? File => file;

    /// <summary>Whether the table, not the editor under it, is what the group shows.</summary>
    public bool ShowsTable => file is { ShowsTable: true };

    /// <summary>Raised when the active file switches between Table and Text, so the group moves focus and reattaches Find.</summary>
    public event EventHandler? Switched;

    public void Show(TableFile shown)
    {
        if (shown == file)
        {
            file.Follow();
            Paint();
            return;
        }
        Hide();
        file = shown;
        shownTable = shown.ShowsTable;
        file.Changed += OnChanged;
        AutomationProperties.SetName(View, shown.Document.Title);
        Paint();
        if (kept.TryGetValue(shown, out ((int, int) Anchor, (int, int) Caret, Vector Scroll) view))
        {
            View.Choose(view.Anchor, view.Caret);
            View.ScrollTo(view.Scroll);
        }
        else
        {
            View.Choose((0, 0), (0, 0));
            View.ScrollTo(default);
        }
        file.Follow();
    }

    /// <summary>Shows no table: the file's view kept (unless <paramref name="remember"/> is false), the bar and grid hidden.</summary>
    public void Hide(bool remember = true)
    {
        if (file is null)
        {
            return;
        }
        if (remember && !file.IsDisposed)
        {
            kept[file] = (View.Anchor, View.Caret, View.ScrollOffset);
        }
        file.Changed -= OnChanged;
        file = null;
        shownTable = false;
        View.Table = null;
        Header.IsVisible = false;
        Notice.Say(null);
        Body.IsVisible = false;
    }

    /// <summary>Gives the table shown the keys: its grid, else its place while there is none, so no key reaches the text under
    /// it.</summary>
    public void TakeKeys() => Body.TakeKeys();

    /// <summary>A file closed: nothing of it is kept.</summary>
    public void Forget(TableFile closed)
    {
        if (ReferenceEquals(file, closed))
        {
            Hide(remember: false);
        }
        kept.Remove(closed);
    }

    private void OnChanged(object? sender, EventArgs e)
    {
        bool switched = file is not null && file.ShowsTable != shownTable;
        Paint();
        if (switched)
        {
            Switched?.Invoke(this, EventArgs.Empty);
        }
    }

    private void Paint()
    {
        if (file is null)
        {
            return;
        }
        painting = true;
        shownTable = file.ShowsTable;
        Body.IsVisible = file.ShowsTable;
        if (!ReferenceEquals(View.Table, file.Table))
        {
            View.Table = file.Table;
        }
        choices.Choice = file.ShowsTable ? 0 : 1;
        choices.IsVisible = !file.IsDiskBounded;
        header.IsVisible = file.ShowsTable;
        header.IsChecked = file.HeaderRow;
        filter.IsVisible = file.ShowsTable;
        if ((filter.Text ?? string.Empty) != file.Filter)
        {
            filter.Text = file.Filter;
        }
        Body.Show(file.Table is not null, file.Problem ?? (file.IsReading ? "Reading…" : null));
        size.Text = FormatSize(file);
        Notice.Say(file.ShowsTable ? file.Parsed?.TruncationNotice : null);
        Header.IsVisible = true;
        painting = false;
    }

    private static string FormatSize(TableFile file)
    {
        if (file.IsReading && file.Table is null)
        {
            return "Reading…";
        }
        if (!file.ShowsTable || file.Table is not { } table)
        {
            return string.Empty;
        }
        string cols = Plural.Of(table.ColumnCount, "column");
        string rows = file.Parsed is { } raw && !string.IsNullOrWhiteSpace(file.Filter)
            ? string.Create(CultureInfo.InvariantCulture, $"{table.RecordCount:N0} of {raw.RecordCount:N0} {(raw.RecordCount == 1 ? "row" : "rows")}")
            : Plural.Of(table.RecordCount, "row");
        string suffix = file.Parsed is { IsTruncated: true } ? " (partial)" : string.Empty;
        return $"{rows} × {cols}{suffix}";
    }

    private void Choose(int index)
    {
        if (file is null)
        {
            return;
        }
        bool wantTable = index == 0;
        if (wantTable == file.ShowsTable)
        {
            return;
        }
        file.ShowTable(wantTable);
    }
}
