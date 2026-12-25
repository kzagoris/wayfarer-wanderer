using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Passenger.Core;
using WayfarerWanderer.App.Shell;

namespace WayfarerWanderer.App;

/// <summary>How the builds of the open folder stand, above the Build window's output: each one's name and state, Cancel at one that is imported, and the way to their page. It wraps, and scrolls
/// beyond three lines. The seconds of an import are the page's, so nothing goes on for the strip's sake.</summary>
internal sealed class BuildStrip : Border
{
    private const double Line = 28;

    private readonly LinkedBuildsState builds;
    private readonly WrapPanel row = new() { ItemSpacing = Gaps.Group, LineSpacing = Gaps.Small };
    private readonly Button manage = new() { Content = "Manage…", VerticalAlignment = VerticalAlignment.Center, [AutomationProperties.NameProperty] = "Manage linked builds" };

    public BuildStrip(LinkedBuildsState builds, Action asksToManage)
    {
        this.builds = builds;
        DockPanel.SetDock(this, Dock.Top);
        Padding = new Thickness(Gaps.Normal, Gaps.Small);
        manage.Click += (_, _) => asksToManage();
        ToolTip.SetTip(manage, "Shows the linked builds in Project Structure");
        row.Children.Add(manage);
        Child = new ScrollViewer { MaxHeight = (3 * Line) + (2 * Gaps.Small), HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = row };
    }

    /// <summary>Shows the builds as they stand now. The entry of one that stays is the same, so a button pressed is never another build's by the time it is let go.</summary>
    public void Show()
    {
        bool hadKeys = row.IsKeyboardFocusWithin;
        for (int at = row.Children.Count - 2; at >= 0; at--)
        {
            if (!builds.Builds.Contains(((Entry)row.Children[at]).Of)) row.Children.RemoveAt(at);
        }
        for (int at = 0; at < builds.Builds.Count; at++)
        {
            LinkedBuildItem item = builds.Builds[at];
            int was = at;
            while (was < row.Children.Count - 1 && ((Entry)row.Children[was]).Of != item) was++;
            if (was == row.Children.Count - 1) row.Children.Insert(at, new Entry(builds, item));
            else if (was != at) row.Children.Move(was, at);
            ((Entry)row.Children[at]).Show();
        }
        // The keys stay in the strip as the button that had them goes.
        if (hadKeys && !row.Children.OfType<Entry>().Any(entry => entry.HasKeys)) manage.Focus(NavigationMethod.Directional);
    }

    private sealed class Entry : StackPanel
    {
        private readonly TextBlock name = new() { FontWeight = FontWeight.SemiBold, MaxWidth = 220, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        private readonly TextBlock plain = MutedText.Of(string.Empty);
        private readonly Border failed = ProjectStructureDialog.ProblemTag(null), fact = ProjectStructureDialog.FactTag(string.Empty);
        private readonly ProgressBar bar = new() { IsIndeterminate = true, Width = 80, MinWidth = 40, Height = 4, MinHeight = 4, VerticalAlignment = VerticalAlignment.Center };
        private readonly Button cancel = new() { Content = "Cancel", VerticalAlignment = VerticalAlignment.Center };
        private LinkedBuildRow? shown;

        public Entry(LinkedBuildsState builds, LinkedBuildItem of)
        {
            Of = of;
            Orientation = Orientation.Horizontal;
            Spacing = Gaps.Normal;
            MinHeight = Line;
            Background = Brushes.Transparent;
            plain.VerticalAlignment = VerticalAlignment.Center;
            cancel.Click += (_, _) => UnawaitedWork.Observe(builds.CancelAsync(Of.Row.Id));
            Children.AddRange([name, bar, plain, failed, fact, cancel]);
        }

        public LinkedBuildItem Of { get; }

        public bool HasKeys => cancel.IsVisible && cancel.IsFocused;

        public void Show()
        {
            // The seconds of an import are not told here.
            LinkedBuildRow row = Of.Row.IsImporting ? Of.Row with { Tag = "Importing" } : Of.Row;
            if (row == shown) return;
            shown = row;
            name.Text = row.Name;
            bool hasFailed = row.Tag == "Import failed", isPlain = row.IsImporting || row.Tag == "Up to date";
            (bar.IsVisible, plain.IsVisible, failed.IsVisible, fact.IsVisible) = (row.IsImporting, isPlain, !isPlain && hasFailed, !isPlain && !hasFailed);
            plain.Text = Tags.WordsOf(failed).Text = Tags.WordsOf(fact).Text = row.Tag;
            cancel.IsVisible = row.WhyNotCancel is null;
            AutomationProperties.SetName(bar, "Importing " + row.Name);
            AutomationProperties.SetName(cancel, "Cancel " + row.Name);
            AutomationProperties.SetName(this, $"{row.Name}, {row.Tag}");
            ToolTip.SetTip(this, string.Join('\n', new[] { row.Name, row.Tag, row.Detail, row.Root }.Where(words => words.Length > 0)));
        }
    }
}
