// From Passenger 32c967849 src/Passenger.App/Containers/ContainerLogPane.cs, MIT (notices/Passenger/LICENSE), and its
// MergedLog.cs's toggles: the log is shown in Wayfarer's own console (ProgramConsole), its lines handed over in bounded
// batches; an AppHost's merged logs left out.
using System.Diagnostics;
using System.Text;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Passenger.Core;
using WayfarerWanderer.App.Shell.ToolWindows;

namespace WayfarerWanderer.App.Shell.Containers;

/// <summary>A container's log, or a Compose project's or service's with every service's lines merged: <c>docker logs -f</c>
/// (<c>docker compose logs -f</c>) streamed into a console. Timestamps are shown on demand, and a project's services each
/// have a toggle; changing either streams the log again.</summary>
public sealed class ContainerLogPane : DockPanel
{
    /// <summary>How many lines of what came before a stream begins with.</summary>
    private const int Tail = 1000;

    /// <summary>The longest line shown whole; the rest of a longer one is passed over.</summary>
    private const int LongestLine = 16 * 1024;

    /// <summary>The most text waiting for the window's thread: past it the oldest lines waiting are let go, and said so.</summary>
    private const int MostWaiting = 1024 * 1024;

    private readonly Func<ContainerEngine> engine;
    private readonly ToggleButton timestamps;
    private readonly ToolFlow bar;
    private readonly List<ToggleButton> toggles = [];
    private readonly HashSet<string> hidden = new(StringComparer.Ordinal);
    private Following? stream;
    private ContainerRow? row;

    /// <summary>What the log shown was read from (<see cref="Signature"/>).</summary>
    private string? streamed;

    public ContainerLogPane(Func<ContainerEngine> engine)
    {
        this.engine = engine;
        timestamps = Segments.Toggle("Timestamps");
        timestamps.Name = "containerTimestamps";
        timestamps.IsCheckedChanged += (_, _) => Restart();
        Button finding = ToolButtons.Of(IconKeys.Search, "Find in Log", OpenFind);
        finding.Name = "containerLogFind";
        finding.VerticalAlignment = VerticalAlignment.Center;
        bar = new ToolFlow { Children = { ToolFlow.Spring(), finding, timestamps } };
        Children.Add(ToolBars.Top(bar));
        Children.Add(Console);
    }

    /// <summary>The console the log streams into.</summary>
    public ProgramConsole Console { get; } = new();

    /// <summary>Opens Find over the log.</summary>
    public void OpenFind() => Console.Find.Open(replace: false);

    /// <summary>Whether lines carry the engine's timestamps.</summary>
    public bool Timestamps
    {
        get => timestamps.IsChecked == true;
        set => timestamps.IsChecked = value;
    }

    /// <summary>The services whose lines a project's log shows, each a toggle.</summary>
    public IReadOnlyList<ToggleButton> ServiceToggles => toggles;

    /// <summary>What streams now, as a command's words; null while nothing does.</summary>
    public string? Streaming => stream is { IsRunning: true } running ? running.Words : null;

    /// <summary>Streams a row's log, or nothing; the same row again leaves its stream as it is, and a stopped container's
    /// log as it was read (its scroll and Find kept) until one of its containers runs again or another comes.</summary>
    public void Show(ContainerRow? shown)
    {
        UiThread.Check();
        if (shown?.Key == row?.Key && (shown is null || stream is { IsRunning: true } || (Signature(shown) == streamed && !shown.Containers.Any(c => c.IsRunning))))
        {
            row = shown;
            return;
        }
        bool otherProject = shown?.Project?.Name != row?.Project?.Name;
        row = shown;
        Offer(shown is { Kind: ContainerRowKind.Project, Project: { } project } ? [.. project.Services.Select(s => s.Service)] : [], otherProject);
        Restart();
    }

    /// <summary>Stops the stream, as the window hides.</summary>
    public void Stop()
    {
        row = null;
        End();
    }

    /// <summary>The services offered, a toggle each; one turned off before stays off unless <paramref name="forget"/> says
    /// they are another project's.</summary>
    private void Offer(IReadOnlyList<string> services, bool forget)
    {
        if (forget)
        {
            hidden.Clear();
        }
        bar.Children.RemoveAll(toggles);
        toggles.Clear();
        foreach (string service in services)
        {
            ToggleButton toggle = Segments.Toggle(service);
            toggle.IsChecked = !hidden.Contains(service);
            toggle.IsCheckedChanged += (_, _) =>
            {
                if (toggle.IsChecked == true)
                {
                    hidden.Remove(service);
                }
                else
                {
                    hidden.Add(service);
                }
                Restart();
            };
            toggles.Add(toggle);
        }
        bar.Children.InsertRange(0, toggles);
    }

    private void End()
    {
        stream?.Stop();
        stream = null;
    }

    /// <summary>The containers a row's log was read from, and which of them ran.</summary>
    private static string Signature(ContainerRow shown) => string.Join(',', shown.Containers.Select(c => $"{c.Id}:{c.IsRunning}"));

    private void Restart()
    {
        End();
        Console.Reset();
        streamed = row is { } read ? Signature(read) : null;
        if (row is not { } shown || Arguments(shown) is not { } words)
        {
            return;
        }
        stream = new Following(this, ContainerEngine.Words(words));
        IdeErrors.Observe(stream.RunAsync(engine(), words));
    }

    /// <summary>The command that streams a row's log: follow, its tail, and the engine's timestamps when shown; null where
    /// none of a project's services are.</summary>
    private IReadOnlyList<string>? Arguments(ContainerRow shown)
    {
        List<string> options = ["-f", "--tail", Tail.ToString(System.Globalization.CultureInfo.InvariantCulture)];
        if (Timestamps)
        {
            options.Add("-t");
        }
        if (shown.Container is { } container)
        {
            return ["logs", .. options, container.Id];
        }
        if (shown.Project is not { } project)
        {
            return null;
        }
        string[] chosen = shown.Service is { } service ? [service] : [.. project.Services.Select(s => s.Service).Where(s => !hidden.Contains(s))];
        // The services' names are labels', never read as flags.
        return chosen.Length == 0 ? null : [.. project.Arguments, "logs", "--no-color", .. options, "--", .. chosen];
    }

    /// <summary>One log followed: its lines, heard on worker threads, given to the console a batch at a time.
    /// <see cref="Stop"/> ends it with all it started, and what it says after is dropped.</summary>
    private sealed class Following(ContainerLogPane pane, string words)
    {
        private readonly object gate = new();
        private readonly Queue<string> waiting = new();
        private int waitingLength;
        private int skipped;
        private bool posted;
        private bool stopped;
        private Process? process;

        /// <summary>The command, as the log and an error give it.</summary>
        public string Words => words;

        /// <summary>From when it is asked for until its program has ended.</summary>
        public bool IsRunning { get; private set; } = true;

        /// <summary>Starts the command off the window's thread, where finding the CLI could wait, and hears it to its end.</summary>
        public async Task RunAsync(ContainerEngine engine, IReadOnlyList<string> arguments)
        {
            Process started;
            try
            {
                started = await BackgroundWork.Run(() =>
                {
                    ProcessStartInfo start = engine.Command(arguments);
                    start.RedirectStandardOutput = true;
                    start.RedirectStandardError = true;
                    return ChildProcesses.StartAsync(start);
                });
            }
            catch (Exception failed) when (ChildFailures.Of(failed))
            {
                IsRunning = false;
                if (!stopped)
                {
                    pane.Console.Say(ContainerFailure.Why(failed));
                }
                return;
            }
            if (stopped)
            {
                ChildProcesses.Kill(started);
                started.Dispose();
                return;
            }
            process = started;
            // Not held: it streams for as long as the tab is shown, which no settling test or screenshot waits for.
            await BackgroundWork.Unheld(async () =>
            {
                // A container's log is its output and its errors, which docker logs gives back on each of its own.
                await ChildProcesses.Hear(started, Take, Take, LongestLine);
                await started.WaitForExitAsync();
            });
            IsRunning = false;
            process = null;
            started.Dispose();
        }

        public void Stop()
        {
            UiThread.Check();
            lock (gate)
            {
                stopped = true;
                waiting.Clear();
                waitingLength = 0;
            }
            if (process is { } running)
            {
                ChildProcesses.Kill(running);
            }
        }

        private void Take(string line)
        {
            lock (gate)
            {
                if (stopped)
                {
                    return;
                }
                waiting.Enqueue(line);
                waitingLength += line.Length + 2;
                while (waitingLength > MostWaiting && waiting.Count > 1)
                {
                    waitingLength -= waiting.Dequeue().Length + 2;
                    skipped++;
                }
                if (posted)
                {
                    return;
                }
                posted = true;
            }
            UiThread.Post(Flush);
        }

        private void Flush()
        {
            StringBuilder text = new();
            lock (gate)
            {
                posted = false;
                if (stopped)
                {
                    return;
                }
                if (skipped > 0)
                {
                    text.Append("… ").Append(Plural.Of(skipped, "line")).Append(" skipped, written faster than shown\r\n");
                    skipped = 0;
                }
                while (waiting.TryDequeue(out string? line))
                {
                    text.Append(line).Append("\r\n");
                }
                waitingLength = 0;
            }
            if (text.Length > 0)
            {
                pane.Console.Say(text.ToString());
            }
        }
    }
}
