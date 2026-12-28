// From Passenger 32c967849 src/Passenger.App/Containers/ContainerStatsPane.cs, MIT (notices/Passenger/LICENSE): its table of lines and its charts as v0.5.7 (ebfb2ddc) drew them, before the shared grid and value scales.
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using WayfarerWanderer.App.Shell.ToolWindows;
using Passenger.Core;
using Passenger.Editor;

namespace WayfarerWanderer.App.Shell.Containers;

/// <summary>One reading of <c>docker stats</c> for a container: CPU and memory as percentages, and memory, network and disk
/// in the engine's own words.</summary>
public sealed record ContainerStatsSample(string Name, double Cpu, double MemoryPercent, string Memory, string Network, string Disk, string Processes)
{
    /// <param name="names">The containers' names by the ids they were asked by (Docker's Container is the id asked, WSL
    /// Containers' ID).</param>
    internal static ContainerStatsSample? Read(JsonElement row, IReadOnlyDictionary<string, string>? names = null)
    {
        string? name = (JsonMembers.Scalar(row, "Container") ?? JsonMembers.Scalar(row, "ID")) is { } asked && names?.GetValueOrDefault(asked) is { } known
            ? known : JsonMembers.Scalar(row, "Name")?.TrimStart('/');
        if (name is null)
        {
            return null;
        }
        return new ContainerStatsSample(name, Percent(JsonMembers.Scalar(row, "CPUPerc")), Percent(JsonMembers.Scalar(row, "MemPerc")),
            JsonMembers.Scalar(row, "MemUsage") ?? string.Empty, JsonMembers.Scalar(row, "NetIO") ?? string.Empty,
            JsonMembers.Scalar(row, "BlockIO") ?? string.Empty, JsonMembers.Scalar(row, "PIDs") ?? string.Empty);
    }

    private static double Percent(string? said) =>
        double.TryParse(said?.TrimEnd('%'), NumberStyles.Float, CultureInfo.InvariantCulture, out double value) ? value : 0;
}

/// <summary>A container's or a project's CPU, memory, network and disk over time, from <c>docker stats --format json</c>,
/// streamed only while the tab is shown: a table of a row a container with its latest numbers under their titles, the
/// project's sum first, and the CPU and memory of the last minutes drawn under them. A stream that ends while shown says why in their place, from what the
/// CLI said on its standard error, which is read as it comes so a CLI that says much never stalls the numbers.</summary>
public sealed class ContainerStatsPane : DockPanel
{
    /// <summary>A reading of Podman's own stats as one line of Docker's JSON.</summary>
    private const string PodmanLine =
        """{"Name":"{{.Name}}","CPUPerc":"{{.CPUPerc}}","MemPerc":"{{.MemPerc}}","MemUsage":"{{.MemUsage}}","NetIO":"{{.NetIO}}","BlockIO":"{{.BlockIO}}","PIDs":"{{.PIDS}}"}""";

    /// <summary>How many readings the lines keep: about two minutes of the engine's one a second or so.</summary>
    private const int Kept = 120;

    private readonly Func<ContainerEngine> engine;
    private readonly StackPanel table = new() { Margin = new Thickness(Gaps.Normal, Gaps.Small) };
    private readonly Sparkline cpu = new(Kept, fromZero: true, fromRight: false, TokenKeys.Link);
    private readonly Sparkline memory = new(Kept, fromZero: true, fromRight: false, TokenKeys.Test_Passed);
    private readonly EmptyState waiting = new("Waiting for the engine's first reading…");
    private readonly Dictionary<string, ContainerStatsSample> latest = new(StringComparer.Ordinal);
    private Process? streaming;

    /// <summary>Each stream asked for and each stop counted, so a start that lands after either is let go; and whether the
    /// last asked for is still starting.</summary>
    private int streams;
    private bool forking;
    private readonly HashSet<string> sinceLast = new(StringComparer.Ordinal);
    private string? key;

    /// <summary>Each container's line of the table by its name, and the sum's: kept from one reading to the next, which
    /// changes their words alone (docker stats writes a line a container a second).</summary>
    private readonly Dictionary<string, TextBlock[]> lines = new(StringComparer.Ordinal);
    private TextBlock[]? sum;
    private string[] laid = [];

    public ContainerStatsPane(Func<ContainerEngine> engine)
    {
        this.engine = engine;
        Grid charts = new() { ColumnDefinitions = new ColumnDefinitions("*,*"), Height = 72, Margin = new Thickness(Gaps.Normal, 0, Gaps.Normal, Gaps.Normal), [DockProperty] = Dock.Bottom };
        charts.Children.Add(Chart("CPU %", cpu, 0));
        charts.Children.Add(Chart("Memory %", memory, 1));
        Children.Add(charts);
        Children.Add(new Panel { Children = { new ScrollViewer { Content = table }, waiting } });
        AutomationProperties.SetName(table, "Container stats");
    }

    /// <summary>The latest reading of each container shown.</summary>
    public IReadOnlyList<ContainerStatsSample> Latest => [.. latest.Values];

    /// <summary>What the pane says in place of the numbers (waiting for the first reading, why the stream ended), or null
    /// while it shows them.</summary>
    public string? Said => waiting.IsVisible ? waiting.Text : null;

    /// <summary>How many readings the lines hold.</summary>
    public int Readings => cpu.Count;

    /// <summary>Streams a row's containers' stats, or nothing; the same row again leaves its stream as it is.</summary>
    public void Show(ContainerRow? row)
    {
        UiThread.Check();
        string[] running = row is null ? [] : [.. row.Containers.Where(c => c.IsRunning).Select(c => c.Id)];
        string? next = running.Length == 0 ? null : string.Join(',', running);
        // One that streams already goes on; with nothing to stream, what is said is still this row's to say.
        if (next is not null && next == key && (forking || streaming is { } stream && DotnetProcesses.Runs(stream)))
        {
            return;
        }
        Stop();
        key = next;
        waiting.Text = row is null ? string.Empty : running.Length == 0 ? $"{row.Name} is not running" : "Waiting for the engine's first reading…";
        waiting.IsVisible = true;
        if (next is null)
        {
            return;
        }
        // Each reading named by the container it was asked of: Docker's CLI on Podman's socket cuts a name's first letter.
        Dictionary<string, string> names = row!.Containers.Where(c => c.IsRunning).ToDictionary(c => c.Id, c => c.Name, StringComparer.Ordinal);
        ContainerEngine asked = engine();
        ProcessStartInfo Asked()
        {
            // Podman's own stats writes its JSON over several lines, under its own names: a line of Docker's names asked of it.
            ProcessStartInfo start = asked.Command(["stats", "--format", asked.Known is { PodmanCli: true } ? PodmanLine : "json", .. running]);
            start.RedirectStandardOutput = true;
            start.RedirectStandardError = true;
            return start;
        }
        ProcessStartInfo start;
        try
        {
            start = Asked();
        }
        catch (FileNotFoundException failed)
        {
            waiting.Text = failed.Message;
            return;
        }
        // WSL Containers' stats answers once, where Docker's and Podman's stream.
        IdeErrors.Observe(StreamAsync(start, names, ++streams, asked.Known is { IsWslc: true } ? Asked : null));
    }

    /// <summary>How long a stats that answers once is let be before it is asked again: docker's stream's time between readings.</summary>
    private static readonly TimeSpan AskedAgain = TimeSpan.FromSeconds(1);

    /// <summary>Starts a stream, its fork off the window's thread (#441); one let go of as it started (another row chosen,
    /// the tab left) is ended as it comes. One that answers once and ends well is started <paramref name="again"/>.</summary>
    private async Task StreamAsync(ProcessStartInfo start, Dictionary<string, string> names, int stream, Func<ProcessStartInfo>? again = null)
    {
        Process process;
        forking = true;
        try
        {
            process = await ChildProcesses.StartAsync(start);
        }
        catch (Exception failed) when (ChildFailures.Of(failed))
        {
            if (stream == streams)
            {
                forking = false;
                waiting.Text = failed.Message;
            }
            return;
        }
        if (stream != streams)
        {
            ChildProcesses.Kill(process);
            process.Dispose();
            return;
        }
        forking = false;
        streaming = process;
        // Not background work: it streams for as long as the tab is shown, which no screenshot or settling test waits for.
        IdeErrors.Observe(BackgroundWork.Unheld(async () =>
        {
            try
            {
                string? last = null;
                Task errors = ChildProcesses.Hear(process, errors: line =>
                {
                    if (line.Trim() is { Length: > 0 } said)
                    {
                        last = said;
                    }
                }, longest: ContainerEngine.LongestLine);
                await ChildProcesses.Hear(process, line =>
                {
                    ContainerStatsSample[] read = [.. ContainerEngine.JsonLines(line).Select(r => ContainerStatsSample.Read(r, names)).OfType<ContainerStatsSample>()];
                    if (read.Length > 0)
                    {
                        UiThread.Post(() => Take(process, read));
                    }
                }, longest: ContainerEngine.LongestLine);
                await process.WaitForExitAsync();
                if (again is not null && process.ExitCode == 0)
                {
                    await Task.Delay(AskedAgain);
                    UiThread.Post(() => AskAgain(process, names, stream, again));
                    return;
                }
                // What it said last, unless something it left holds its errors open.
                string? said = await Task.WhenAny(errors, Task.Delay(TimeSpan.FromSeconds(2))) == errors ? last : null;
                string why = said is null ? $"{engine().Program} stats ended with {ExitCodes.Words(process.ExitCode).Shown}" : $"{engine().Program} stats ended: {ContainerSecrets.InOutput(said)}";
                UiThread.Post(() => Ended(process, why));
            }
            catch (Exception ended) when (ended is IOException or ObjectDisposedException or InvalidOperationException)
            {
                // Stopped meanwhile, its process let go of.
            }
        }));
    }

    /// <summary>A stats that answers once asked again, while what it answered is still the pane's.</summary>
    private void AskAgain(Process from, Dictionary<string, string> names, int stream, Func<ProcessStartInfo> again)
    {
        if (streaming != from || stream != streams)
        {
            return;
        }
        ProcessStartInfo start;
        try
        {
            start = again();
        }
        catch (FileNotFoundException failed)
        {
            Ended(from, ContainerFailure.Why(failed));
            return;
        }
        streaming = null;
        from.Dispose();
        IdeErrors.Observe(StreamAsync(start, names, stream, again));
    }

    /// <summary>The stream ended while still the pane's: its numbers, which no longer change, give way to why.</summary>
    private void Ended(Process from, string why)
    {
        if (streaming != from)
        {
            return;
        }
        latest.Clear();
        sinceLast.Clear();
        ClearTable();
        waiting.Text = why;
        waiting.IsVisible = true;
    }

    private void ClearTable()
    {
        table.Children.Clear();
        lines.Clear();
        sum = null;
        laid = [];
    }

    /// <summary>Stops the stream, the readings let go.</summary>
    public void Stop()
    {
        streams++;
        forking = false;
        if (streaming is { } process)
        {
            streaming = null;
            ChildProcesses.Kill(process);
            process.Dispose();
        }
        key = null;
        latest.Clear();
        sinceLast.Clear();
        cpu.Clear();
        memory.Clear();
        ClearTable();
    }

    private void Take(Process from, ContainerStatsSample[] read)
    {
        if (streaming != from)
        {
            return;
        }
        foreach (ContainerStatsSample sample in read)
        {
            // A name read again begins the next reading; the lines take the sum of the one before.
            if (!sinceLast.Add(sample.Name))
            {
                cpu.Add(latest.Values.Sum(s => s.Cpu));
                memory.Add(latest.Values.Sum(s => s.MemoryPercent));
                sinceLast.Clear();
                sinceLast.Add(sample.Name);
            }
            latest[sample.Name] = sample;
        }
        waiting.IsVisible = false;
        Lay();
    }

    /// <summary>The table's words: the sum's when there are several containers, then each container's in name order; its
    /// lines made again only as a container comes.</summary>
    private void Lay()
    {
        string[] names = [.. latest.Keys.Order(StringComparer.Ordinal)];
        if (!names.SequenceEqual(laid))
        {
            laid = names;
            table.Children.Clear();
            Say(Line(heading: true), "Container", "CPU", "Memory", "Network I/O", "Disk I/O", "PIDs");
            sum = names.Length > 1 ? Line(heading: true) : null;
            foreach (string name in names)
            {
                lines[name] = Line(heading: false);
            }
        }
        if (sum is not null)
        {
            Say(sum, "All", Percent(latest.Values.Sum(s => s.Cpu)), Percent(latest.Values.Sum(s => s.MemoryPercent)), string.Empty, string.Empty,
                Numbers.Said(latest.Values.Sum(s => int.TryParse(s.Processes, CultureInfo.InvariantCulture, out int n) ? n : 0)));
        }
        foreach (string name in names)
        {
            ContainerStatsSample sample = latest[name];
            Say(lines[name], name, Percent(sample.Cpu), $"{sample.Memory} ({Percent(sample.MemoryPercent)})", sample.Network, sample.Disk, sample.Processes);
        }
    }

    private static string Percent(double value) => $"{Numbers.Fixed(value, 2)}%";

    /// <summary>A line's words, each cell changed only where its words did.</summary>
    private static void Say(TextBlock[] cells, params ReadOnlySpan<string> words)
    {
        for (int i = 0; i < cells.Length; i++)
        {
            if (cells[i].Text != words[i])
            {
                cells[i].Text = words[i];
                ToolTip.SetTip(cells[i], words[i].Length > 0 ? words[i] : null);
            }
        }
    }

    private TextBlock[] Line(bool heading)
    {
        Grid line = new() { ColumnDefinitions = new ColumnDefinitions("2*,*,2*,2*,2*,*"), Height = ListRow.Height };
        TextBlock[] cells = new TextBlock[6];
        for (int i = 0; i < cells.Length; i++)
        {
            TextBlock cell = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, [Grid.ColumnProperty] = i, Margin = new Thickness(0, 0, Gaps.Normal, 0) };
            if (heading)
            {
                cell.Classes.Add(StyleClasses.Strong);
            }
            cells[i] = cell;
            line.Children.Add(cell);
        }
        table.Children.Add(line);
        return cells;
    }

    /// <summary>A chart in its column: its title over its framed line.</summary>
    private static DockPanel Chart(string title, Sparkline line, int column)
    {
        TextBlock name = MutedText.Caption(title);
        name[DockProperty] = Dock.Top;
        AutomationProperties.SetName(line, title);
        Border frame = new() { Classes = { StyleClasses.Framed }, Child = line };
        return new DockPanel { [Grid.ColumnProperty] = column, Margin = new Thickness(column == 0 ? 0 : Gaps.Tight, 0, column == 0 ? Gaps.Tight : 0, 0), Children = { name, frame } };
    }
}
