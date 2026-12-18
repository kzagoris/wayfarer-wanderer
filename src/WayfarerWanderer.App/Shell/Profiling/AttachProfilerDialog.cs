using System.ComponentModel;
using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using WayfarerWanderer.App.Shell.ToolWindows;
using WayfarerWanderer.Jvm.Profiling;

namespace WayfarerWanderer.App.Shell.Profiling;

/// <summary>The JVM chosen in <see cref="AttachProfilerDialog"/>, and how much to sample.</summary>
public sealed record AttachProfilerChoice(LocalJvmProcess Process, JvmProfilingPreset Preset);

/// <summary>Attach Profiler: the Java programs running on this machine, the one Run or Debug started first and chosen, with
/// a filter over them, how much to sample, and Refresh. It shows their command lines as they are given to it, with the
/// secrets taken out (<see cref="CommandLineSecrets"/>).</summary>
public sealed class AttachProfilerDialog : IdeWindow
{
    private const string StartedHere = "Started here";

    private readonly Func<CancellationToken, Task<(IReadOnlyList<LocalJvmProcess> Processes, int? Active)>> list;
    private readonly TextBox filter = SearchBox.Of("Filter Java programs");
    private readonly ListBox rows = new() { Classes = { StyleClasses.Tree }, Height = 280 };
    private readonly TextBlock notice = new() { TextWrapping = TextWrapping.Wrap, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(Gaps.Wide) };
    private readonly ComboBox preset = new()
    {
        ItemsSource = new[] { JvmProfilingPreset.Default, JvmProfilingPreset.HighDetail }.Select(JvmProfilingPresets.Label).ToArray(),
        SelectedIndex = 0,
        MinWidth = 160,
    };
    private readonly Button refresh = new() { Content = "Refresh" };
    private readonly Button attach = DialogFooter.Default("Attach");
    private readonly LatestWork listing = new();
    private IReadOnlyList<LocalJvmProcess> found = [];
    private int? active;
    private string? failure;

    /// <summary>The process chosen as the programs are looked for again, chosen again where it is still there. Meanwhile none
    /// is: one listed before may have ended, and another program have its id.</summary>
    private int? before;

    /// <param name="list">The running JVMs, and the process id of the one Run or Debug started, where there is one.</param>
    public AttachProfilerDialog(Func<CancellationToken, Task<(IReadOnlyList<LocalJvmProcess> Processes, int? Active)>> list)
    {
        ArgumentNullException.ThrowIfNull(list);
        this.list = list;
        Title = "Attach Profiler";
        Width = DialogWidths.Wide;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        AutomationProperties.SetName(rows, "Java programs");
        AutomationProperties.SetName(preset, "Detail");
        ReusedRows.Use(rows, () =>
        {
            TextBlock name = ReusedRows.Names(new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
            TextBlock detail = ListRow.DetailText();
            detail.SetValue(ShrinkingRow.AtEndProperty, false);
            ShrinkingRow line = new() { Height = ListRow.Height, Children = { name, detail } };
            return line.Showing<LocalJvmProcess>(process =>
            {
                bool here = process.Pid == active;
                name.Text = process.MainClass;
                name.FontWeight = here ? FontWeight.SemiBold : FontWeight.Normal;
                detail.Text = Detail(process, here);
                ToolTip.SetTip(line, $"{process.MainClass}\n{detail.Text}");
            });
        });
        filter.TextChanged += (_, _) => Fill();
        refresh.Click += (_, _) => Refresh();
        rows.SelectionChanged += (_, _) => FollowChoice();
        rows.DoubleTapped += (_, _) => TryAttach();
        attach.Click += (_, _) => TryAttach();

        DockPanel top = new() { Margin = new Thickness(0, 0, 0, Gaps.Normal) };
        refresh.Margin = new Thickness(Gaps.Normal, 0, 0, 0);
        DockPanel.SetDock(refresh, Dock.Right);
        top.Children.Add(refresh);
        top.Children.Add(filter);
        Grid held = new() { Children = { rows, notice } };
        StackPanel detailRow = new()
        {
            Orientation = Orientation.Horizontal,
            Spacing = Gaps.Normal,
            Margin = new Thickness(0, Gaps.Wide, 0, 0),
            Children = { new TextBlock { Text = "Detail", VerticalAlignment = VerticalAlignment.Center }, preset },
        };
        Content = DialogFooter.Page(
            new StackPanel { Margin = new Thickness(Gaps.Wide), Children = { top, held, detailRow } },
            DialogFooter.OkCancel(attach, () => Close(null)));
        attach.IsEnabled = false;
        Say("Looking for running Java programs…");
        Opened += (_, _) =>
        {
            filter.Focus();
            Refresh();
        };
        Closed += (_, _) => listing.Cancel();
    }

    /// <summary>Done once the programs asked for are listed.</summary>
    internal Task Idle => listing.Idle;

    internal string Filter
    {
        get => filter.Text ?? "";
        set => filter.Text = value;
    }

    internal JvmProfilingPreset Preset
    {
        get => preset.SelectedIndex == 1 ? JvmProfilingPreset.HighDetail : JvmProfilingPreset.Default;
        set => preset.SelectedIndex = value == JvmProfilingPreset.HighDetail ? 1 : 0;
    }

    internal IReadOnlyList<LocalJvmProcess> Shown => rows.ItemsSource as IReadOnlyList<LocalJvmProcess> ?? [];

    internal LocalJvmProcess? Chosen
    {
        get => rows.SelectedItem as LocalJvmProcess;
        set => rows.SelectedItem = value;
    }

    internal string? Notice => notice.IsVisible ? notice.Text : null;

    internal bool CanAttach => attach.IsEnabled;

    internal void Refresh()
    {
        refresh.IsEnabled = false;
        before = Chosen?.Pid ?? before;
        rows.SelectedItem = null;
        rows.IsEnabled = false;
        attach.IsEnabled = false;
        _ = listing.Start<(IReadOnlyList<LocalJvmProcess> Processes, int? Active, string? Failure)>(async cancel =>
        {
            try
            {
                (IReadOnlyList<LocalJvmProcess> processes, int? running) = await Task.Run(() => list(cancel), cancel);
                return (processes, running, null);
            }
            catch (Exception error) when (error is ProfilerFailure or IOException or UnauthorizedAccessException or Win32Exception or InvalidOperationException)
            {
                return ([], null, error.Message);
            }
        }, come =>
        {
            refresh.IsEnabled = true;
            rows.IsEnabled = true;
            (found, active, failure) = come;
            Fill();
        });
    }

    internal void TryAttach()
    {
        if (CanAttach && Chosen is { } process)
        {
            Close(new AttachProfilerChoice(process, Preset));
        }
    }

    /// <summary>The programs whose class, id or arguments hold every word typed, the one started here first. The one chosen
    /// stays so while it is listed.</summary>
    private void Fill()
    {
        before = Chosen?.Pid ?? before;
        string[] words = Filter.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        LocalJvmProcess[] matching = [.. found
            .Where(process => words.All(word => $"{process.MainClass} {Detail(process, process.Pid == active)}".Contains(word, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(process => process.Pid == active)];
        rows.ItemsSource = matching;
        if (!listing.IsRunning)
        {
            rows.SelectedItem = matching.FirstOrDefault(process => process.Pid == before) ?? matching.FirstOrDefault();
        }
        FollowChoice();
        if (listing.IsRunning && found.Count == 0)
        {
            return;
        }
        Say(failure ?? (found.Count == 0 ? "No Java program is running." : matching.Length == 0 ? "No program matches." : null));
    }

    private void FollowChoice() => attach.IsEnabled = Chosen is not null && !listing.IsRunning;

    private void Say(string? words)
    {
        notice.Text = words;
        notice.IsVisible = words is not null;
    }

    private static string Detail(LocalJvmProcess process, bool here) =>
        string.Join("  ", new[] { process.Pid.ToString(CultureInfo.InvariantCulture), here ? StartedHere : "", process.DisplayArgs }.Where(words => words.Length > 0));
}
