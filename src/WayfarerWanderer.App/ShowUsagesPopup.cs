using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Navigation;

namespace WayfarerWanderer.App;

/// <summary>One usage a Show Usages popup lists: where it stands (0-based line and column, its length) and
/// its line's text trimmed, with where it is shown (its file name, or its path from the folder where two
/// files share a name).</summary>
public sealed record ShowUsageRow(string Path, int Line, int Column, int Length, string LineText, string Where)
{
    /// <summary>The usage's file name.</summary>
    public string FileName => System.IO.Path.GetFileName(Path);

    /// <summary>Where the usage stands, as its row says it: file, line (from one) and its code trimmed.</summary>
    public string Said => $"{Where}:{Line + 1}  {LineText.Trim()}";
}

/// <summary>Show Usages: the usages of the name at the caret (its declaration not counted) in a popup at the
/// caret, each by its file, line and the line's code trimmed. Up and Down move, Enter or a click goes to the
/// chosen usage and closes it, Escape closes it, and Open in Find Window closes it putting the same usages
/// in the Find tool window. A popup of the window's search layer, like every other.</summary>
public sealed class ShowUsagesPopup : UserControl, IAnswers<ShowUsagesPopup.Choice?>, IOwnKeys
{
    /// <summary>What the popup answered: the usage gone to, or the usages put in the Find window instead.</summary>
    public sealed record Choice(ShowUsageRow? Row, bool OpenInFind);

    private readonly ListBox list;

    public ShowUsagesPopup(string symbolName, IReadOnlyList<ShowUsageRow> rows)
    {
        SymbolName = symbolName;
        Rows = rows;
        Width = PopupFrame.Medium;
        list = new ListBox
        {
            Classes = { StyleClasses.Tree },
            MaxHeight = ListRow.Height * 12,
            Margin = new Thickness(0, 0, 0, Gaps.Normal),
            ItemsSource = rows,
            SelectedIndex = rows.Count > 0 ? 0 : -1,
        };
        ReusedRows.Use(list, Row);
        ListKeys.Act(list, new ListActs { Open = Choose });
        list.DoubleTapped += (_, _) => Choose();
        Button openInFind = new() { Content = "Open in Find Window", HorizontalAlignment = HorizontalAlignment.Right };
        openInFind.Click += (_, _) => Answer(new Choice(Selected, OpenInFind: true));
        TextBlock title = new()
        {
            Classes = { StyleClasses.PaneTitle },
            Text = rows.Count == 1 ? $"1 usage of '{symbolName}'" : $"{rows.Count} usages of '{symbolName}'",
            VerticalAlignment = VerticalAlignment.Center,
        };
        TitleText = title.Text;
        StackPanel top = new() { Margin = new Thickness(Gaps.Wide, Gaps.Wide, Gaps.Wide, Gaps.Normal), Spacing = Gaps.Small, Children = { title } };
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(openInFind, Dock.Bottom);
        openInFind.Margin = new Thickness(Gaps.Wide, 0, Gaps.Wide, Gaps.Wide);
        Content = new Border
        {
            Classes = { StyleClasses.Popup },
            Child = new DockPanel { Children = { top, openInFind, list } },
        };
        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel, handledEventsToo: true);
        Dispatcher.UIThread.Post(FocusRow, DispatcherPriority.Loaded);
    }

    /// <summary>The popup's answer: the usage chosen, the usages for the Find window, or null given up.</summary>
    public event EventHandler<Choice?>? Done;

    /// <summary>The name whose usages are listed.</summary>
    public string SymbolName { get; }

    /// <summary>The popup's heading: how many usages of the name it lists.</summary>
    public string TitleText { get; }

    /// <summary>Every usage listed, in the order the server gave them.</summary>
    public IReadOnlyList<ShowUsageRow> Rows { get; }

    /// <summary>The usage chosen in the list, or null where there is none.</summary>
    public ShowUsageRow? Selected
    {
        get => list.SelectedItem as ShowUsageRow;
        set => list.SelectedItem = value;
    }

    /// <summary>The chosen usage's place among those listed.</summary>
    public int SelectedIndex
    {
        get => list.SelectedIndex;
        set => list.SelectedIndex = value;
    }

    /// <summary>Goes to the chosen usage, as Enter or a click on its row does.</summary>
    public void Choose()
    {
        if (Selected is { } row)
        {
            Answer(new Choice(row, OpenInFind: false));
        }
    }

    /// <summary>Gives the popup up, as Escape does.</summary>
    public void GiveUp() => Answer(null);

    private void Answer(Choice? choice) => Done?.Invoke(this, choice);

    private void FocusRow() => ListKeys.Hold(list);

    private void OnKey(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            GiveUp();
            e.Handled = true;
        }
    }

    bool IOwnKeys.TakesKey(KeyEventArgs e) => ListKeys.Removes(e);

    /// <summary>A usage's row: where it stands (its file and line) and its line's code trimmed.</summary>
    private static Control Row()
    {
        TextBlock where = ListRow.DetailText(path: true);
        ShrinkingRow.SetKeepsWidth(where, true);
        TextBlock code = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        ShrinkingRow row = new() { Height = ListRow.Height, Margin = ListRow.Inset, Children = { code, where } };
        return row.Showing<ShowUsageRow>(shown =>
        {
            code.Text = shown.LineText.Trim();
            where.Text = $"{shown.Where}:{shown.Line + 1}";
            ToolTip.SetTip(row, shown.Path);
        });
    }
}
