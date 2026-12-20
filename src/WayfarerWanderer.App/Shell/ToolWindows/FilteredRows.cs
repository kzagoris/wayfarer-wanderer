using System.Collections.ObjectModel;
using System.Collections.Specialized;
using Avalonia.Controls;

namespace WayfarerWanderer.App.Shell.ToolWindows;

/// <summary>A tool window's rows narrowed by its filter (<see cref="ListFilter"/>): every row kept, those whose words hold
/// each word typed (case aside) shown, in their order, followed as rows come and go and as the filter changes.</summary>
public sealed class FilteredRows<T>
{
    private readonly Func<T, string> words;
    private readonly List<T> all = [];

    /// <param name="words">What a row says, which the filter's words are looked for in.</param>
    public FilteredRows(Func<T, string> words) => this.words = words;

    /// <summary>The rows the filter lets through, which the list shows.</summary>
    public ObservableCollection<T> Shown { get; } = [];

    /// <summary>Every row, shown or not.</summary>
    public IReadOnlyList<T> All => all;

    /// <summary>The filter's words.</summary>
    public string Filter { get; private set; } = string.Empty;

    /// <summary>The rows from now on, in place of those before.</summary>
    public void Use(IEnumerable<T> rows)
    {
        all.Clear();
        all.AddRange(rows);
        Refill();
    }

    /// <summary>A row after the others, shown where the filter lets it through.</summary>
    public void Add(T row)
    {
        all.Add(row);
        if (Matches(words(row), Filter))
        {
            Shown.Add(row);
        }
    }

    /// <summary>Narrows the rows to those the words typed let through.</summary>
    public void Narrow(string? filter)
    {
        string next = filter ?? string.Empty;
        if (next == Filter)
        {
            return;
        }
        Filter = next;
        Refill();
    }

    /// <summary>Follows a collection of rows kept elsewhere (a window's output, its tests), as rows are added to it, it is
    /// emptied or changed otherwise.</summary>
    public void Follow(ObservableCollection<T> source)
    {
        Use(source);
        source.CollectionChanged += (_, e) =>
        {
            if (e.Action == NotifyCollectionChangedAction.Add && e.NewItems is { } added && e.NewStartingIndex == all.Count)
            {
                foreach (T row in added)
                {
                    Add(row);
                }
            }
            else
            {
                Use(source);
            }
        };
    }

    /// <summary>Gives <paramref name="filter"/> the narrowing of these rows shown in <paramref name="list"/>, and its keys over
    /// it (<see cref="ListFilter.Over"/>).</summary>
    public void Over(TextBox filter, ListBox list, Action? enter = null)
    {
        list.ItemsSource = Shown;
        filter.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBox.TextProperty)
            {
                Narrow(filter.Text);
            }
        };
        ListFilter.Over(filter, list, enter: enter);
    }

    /// <summary>Whether a row's words hold each of the filter's words, case aside; every row where the filter is empty.</summary>
    public static bool Matches(string text, string filter)
    {
        foreach (string word in filter.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            if (!text.Contains(word, StringComparison.CurrentCultureIgnoreCase))
            {
                return false;
            }
        }
        return true;
    }

    private void Refill()
    {
        Shown.Clear();
        foreach (T row in all)
        {
            if (Matches(words(row), Filter))
            {
                Shown.Add(row);
            }
        }
    }
}

/// <summary>The bar over a tool window's list: what it says of its rows at the start, its filter at the end, a hairline
/// under them.</summary>
public static class FilterBar
{
    /// <summary>The bar of <paramref name="summary"/> and <paramref name="filter"/> (with an optional button beside the
    /// filter), docked atop its window.</summary>
    public static Border Of(Control? summary, TextBox filter, Control? beside = null)
    {
        filter.Width = 220;
        filter.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center;
        DockPanel row = new();
        Control right = beside is null
            ? filter
            : new StackPanel
            {
                Orientation = Avalonia.Layout.Orientation.Horizontal,
                Spacing = Gaps.Tight,
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
                Children = { filter, beside },
            };
        DockPanel.SetDock(right, Dock.Right);
        row.Children.Add(right);
        if (summary is not null)
        {
            summary.Margin = new Avalonia.Thickness(0, 0, Gaps.Normal, 0);
            row.Children.Add(summary);
        }
        Border bar = new()
        {
            Padding = new Avalonia.Thickness(Gaps.Normal, Gaps.Tight),
            BorderThickness = Hairlines.Below,
            Child = row,
            [DockPanel.DockProperty] = Dock.Top,
        };
        bar.Bind(Border.BorderBrushProperty, bar.GetResourceObservable(TokenKeys.Divider));
        return bar;
    }
}
