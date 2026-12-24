using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using WayfarerWanderer.App.Shell;

namespace WayfarerWanderer.Tests;

/// <summary>Rows come or gone above what a tree shows leave it on the rows it shows (<see cref="TreeList"/>, after Passenger's
/// InSightTests): the Explorer's, as a project is read again.</summary>
public sealed class TreeInSightTests
{
    /// <summary>With a row chosen in sight, which Avalonia follows by itself, and with none, as a person only looks.</summary>
    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void RowsComeOrGoneAboveATreesViewLeaveItOnTheRowsItShows(bool chosen)
    {
        TreeRows<Row> rows = [];
        rows.InsertRange(0, Enumerable.Range(0, 60).Select(at => new Row(at)));
        TreeList tree = new() { ItemsSource = rows };
        Window own = new() { Width = 300, Height = 200, Content = tree };
        own.Show();
        try
        {
            Settle();
            tree.SelectedIndex = 30;
            Settle();
            if (!chosen)
            {
                tree.SelectedIndex = -1;
                Settle();
            }
            double stood = PlaceOf(30);
            foreach ((string change, Action make) in ((string, Action)[])
            [
                ("four rows gone", () => rows.RemoveRange(7, 4)),
                ("two rows come", () => rows.InsertRange(7, [new Row(100), new Row(101)])),
                ("both at once", () =>
                {
                    rows.RemoveRange(2, 3);
                    rows.InsertRange(2, [new Row(102)]);
                }),
                ("rows come below", () => rows.InsertRange(rows.Count, [new Row(103)])),
            ])
            {
                make();
                Settle();
                Assert.True(Math.Abs(PlaceOf(30) - stood) < 1, $"With {change} the row looked at stands at {PlaceOf(30)}, where it stood at {stood}");
            }
            if (!chosen)
            {
                // The view's top right on a row's edge: a row put in there comes above it.
                double height = tree.ContainerFromItem(rows.First(r => r.Number == 30))!.Bounds.Height;
                int first = (int)(tree.Scroll!.Offset.Y / height);
                tree.Scroll.Offset = new Vector(0, first * height);
                Settle();
                stood = PlaceOf(30);
                rows.InsertRange(first, [new Row(105)]);
                Settle();
                Assert.True(Math.Abs(PlaceOf(30) - stood) < 1, $"With a row put in at the view's top the row looked at stands at {PlaceOf(30)}, where it stood at {stood}");
            }
            // None chosen, which a list scrolls to as its place among the rows changes.
            tree.SelectedIndex = -1;
            tree.Scroll!.Offset = default;
            Settle();
            rows.InsertRange(0, [new Row(104)]);
            Settle();
            Assert.Equal(0, tree.Scroll.Offset.Y);
        }
        finally
        {
            own.Close();
        }

        double PlaceOf(int number) => rows.FirstOrDefault(r => r.Number == number) is { } row && tree.ContainerFromItem(row) is { } shown
            ? shown.TranslatePoint(default, tree)!.Value.Y : double.NaN;

        void Settle()
        {
            Dispatcher.UIThread.RunJobs();
            own.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
        }
    }

    private sealed class Row(int number) : ITreeRow
    {
        public int Number => number;

        public int Depth => 0;

        public bool Expands => false;

        public bool IsExpanded => false;
    }
}
