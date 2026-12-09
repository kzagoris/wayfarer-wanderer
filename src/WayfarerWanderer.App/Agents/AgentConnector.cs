// From Passenger 914d39e52 src/Passenger.App/Agents/AgentConnector.cs, MIT (notices/Passenger/LICENSE): English words,
// the machine a seam (a test's stand-in home), a project's file written as an agent's own is (atomically; Wayfarer has no
// global Undo), and every file change shown as the exact diff it writes before it is made, asked again where the file
// changed since.
using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Passenger.Core;
using Passenger.Editor;
using WayfarerWanderer.App.Mcp;
using WayfarerWanderer.App.Shell;

namespace WayfarerWanderer.App.Agents;

/// <summary>What was found of one agent on a machine with what can be done about it now: the plans that connect it for
/// every folder and for the open project, and those that disconnect each, every one made before it is offered, or why it
/// is refused.</summary>
public sealed record AgentOffer(AgentState State, AgentMachine Machine, (AgentPlan? Plan, string? Refused) Everywhere, (AgentPlan? Plan, string? Refused) Project,
    (AgentPlan? Plan, string? Refused) LeaveEverywhere, (AgentPlan? Plan, string? Refused) LeaveProject)
{
    /// <summary>Whether the agent is installed, not connected, and one click connects it: what the window offers once.</summary>
    public bool Offered => State is { Installed: true, Connected: false } && (Everywhere.Plan ?? Project.Plan) is not null;
}

/// <summary>A window's connecting of agents to this copy of Wayfarer (<see cref="AgentPlans"/>): what is installed and
/// connected, read off the window's thread, no program run; each change shown whole (the command it runs, or the exact
/// diff of the file it writes) and asked of the person before it is made, whose answer no agent's input gives; then the
/// agent's own command run to its end, or its file written whole and atomically, every other entry and comment in it kept.
/// An agent whose entry depends on its version is asked it only as the person chooses to connect it
/// (<see cref="SettledAsync"/>). A UI-thread object.</summary>
public sealed class AgentConnector(Func<string?> folder, Func<string?> terminalShell, Func<AgentMachine>? machine = null)
{
    /// <summary>How long an agent's own command may take to add or remove a server.</summary>
    private static readonly TimeSpan CommandLimit = TimeSpan.FromSeconds(60);

    /// <summary>How long an agent's own command may take to say its version.</summary>
    private static readonly TimeSpan VersionLimit = TimeSpan.FromSeconds(10);

    /// <summary>The machine the agents are looked for on: this one, or a test's stand-in home.</summary>
    private readonly Func<AgentMachine> machineOf = machine ?? AgentMachine.Here;

    /// <summary>What each agent's command said of its version when the person's click asked it, by its program, so the
    /// listings after ask nothing.</summary>
    private readonly Dictionary<string, AgentVersion> versions = new(PathNames.Comparer);

    /// <summary>Why only the person answers a question that changes an agent's settings.</summary>
    public const string PersonsAlone =
        "Only the person connects an agent to Wayfarer Wanderer or disconnects one, which changes the agent's own settings: ask them to, in Settings › Agents";

    /// <summary>Every agent Wayfarer knows as found now, with what can be done about each.</summary>
    public Task<IReadOnlyList<AgentOffer>> ReadAsync()
    {
        string? open = folder();
        AgentSetup setup = AgentSetup.Here(open, terminalShell());
        Dictionary<string, AgentVersion> said = new(versions, PathNames.Comparer);
        Func<AgentMachine> where = machineOf;
        return Task.Run<IReadOnlyList<AgentOffer>>(() => Read(where(), setup, open, said));
    }

    /// <summary>Every agent of <see cref="AgentSurface.All"/> on <paramref name="machine"/>, with its plans for
    /// <paramref name="setup"/>, nothing run: a read of files.</summary>
    public static IReadOnlyList<AgentOffer> Read(AgentMachine machine, AgentSetup setup, string? open, IReadOnlyDictionary<string, AgentVersion>? said = null) =>
        [.. AgentStates.Read(machine, open).Select(state =>
        {
            AgentVersion? told = state.Program is { } program && said is not null && said.TryGetValue(program, out AgentVersion version) ? version : null;
            return new AgentOffer(state, machine,
                AgentPlans.Connect(state, machine, setup, AgentScope.Everywhere, open, told), AgentPlans.Connect(state, machine, setup, AgentScope.Project, open, told),
                AgentPlans.Disconnect(state, machine, AgentScope.Everywhere, open), AgentPlans.Disconnect(state, machine, AgentScope.Project, open));
        })];

    /// <summary>A plan ready to be shown and done: itself, or, where it waits on the agent's version
    /// (<see cref="AgentPlan.Asks"/>), the plan for the version its command says, asked now and kept; none, with why,
    /// where the command told no version.</summary>
    public async Task<(AgentPlan? Plan, string? Refused)> SettledAsync(AgentPlan plan)
    {
        if (plan.Asks is not { } asks || plan.Told is not { } told)
        {
            return (plan, null);
        }
        ProcessStartInfo start = ChildProcesses.Command(asks[0], asks.Skip(1), plan.Folder);
        AgentVersion version = new((await RunAsync(start, VersionLimit)).Ran is { Succeeded: true } ran ? AgentPlans.MajorIn(ran.Output) ?? AgentPlans.MajorIn(ran.Error) : null);
        versions[asks[0]] = version;
        return version.Major is null
            ? (null, $"{Line(asks)} didn't say which version of {plan.Surface.Name} is installed: copy the setup for your version from Settings › Agents")
            : await Task.Run(() => told(version));
    }

    /// <summary>A program run to its end within a limit: what it came to, or why it never started or ended.</summary>
    private static async Task<(ChildResult? Ran, string? Failed)> RunAsync(ProcessStartInfo start, TimeSpan limit)
    {
        try
        {
            return (await ChildProcesses.RunAsync(start, limit: limit), null);
        }
        catch (Exception failed) when (failed is Win32Exception or IOException or TimeoutException or InvalidOperationException)
        {
            return (null, failed.Message);
        }
    }

    /// <summary>Asks whether to connect the agent as the plan says, showing the command it runs or the diff of the file it
    /// writes, and does it on a yes; null once connected or left, else why it failed.</summary>
    public async Task<string?> ConnectAsync(AgentOffer offer, AgentPlan plan, Window owner)
    {
        (AgentPlan? settled, string? refused) = await SettledAsync(plan);
        if (settled is null)
        {
            return refused;
        }
        string? stale = offer.State.Stale is [{ } gone, ..] ? offer.Machine.Shown(gone.Program, null) : null;
        return await ConfirmAsync(settled, owner, stale) ? await ApplyAsync(settled, owner) : null;
    }

    /// <summary>Asks whether to connect the agent as a settled plan says (one whose version was asked as the person chose to
    /// connect it, as the offer's Connect does), showing the command it runs or the diff of the file it writes: whether the
    /// person agreed.</summary>
    public static Task<bool> ConfirmAsync(AgentPlan settled, Window owner, string? stale = null)
    {
        string agent = settled.Surface.Name;
        string does = settled.Commands.Count > 0 ? $"{Product.Name} runs {agent}'s own command, which adds {Product.Name} to its settings for every folder you work in:"
            : settled.InProject ? $"{Product.Name} writes its entry into {settled.FileShown} in this project and leaves the rest of the file as it is. Everyone who works in the project shares that file:"
            : $"{Product.Name} writes its entry into {settled.FileShown} and leaves the rest of the file as it is:";
        string text = stale is not null ? $"{agent}'s settings name a {Product.Name} that is no longer at {stale}. {does}" : does;
        return AskAsync($"Connect {agent}?", text, "Connect", settled, owner);
    }

    /// <summary>Asks whether to take Wayfarer out of the agent's settings as the plan says, showing the command it runs or
    /// the diff of the file it writes, and does it on a yes; null once done or left, else why it failed.</summary>
    public async Task<string?> DisconnectAsync(AgentOffer offer, AgentPlan plan, Window owner)
    {
        string agent = offer.State.Surface.Name;
        string text = plan.Commands.Count > 0 ? $"{Product.Name} runs {agent}'s own command, which takes {Product.Name} out of its settings:"
            : $"{Product.Name} takes its entry out of {plan.FileShown} and leaves the rest of the file as it is:";
        return await AskAsync($"Disconnect {agent}?", text, "Disconnect", plan, owner) ? await ApplyAsync(plan, owner) : null;
    }

    /// <summary>What a plan does, as code a person can read whole: its command lines, or the exact diff of its file.</summary>
    public static string Shown(AgentPlan plan) => plan.Commands.Count > 0 ? string.Join(Environment.NewLine, plan.Commands.Select(Line)) : plan.Diff;

    /// <summary>A command as a line a shell would take: its program, then its arguments.</summary>
    private static string Line(IReadOnlyList<string> command) => string.Join(' ', command.Select(ChildProcesses.Quote));

    /// <summary>Does what a plan says, asking the agent's version first where it waits on it: its commands in turn, each
    /// to its end, then its file written whole. A file whose text is no longer what the plan was shown from (another program
    /// changed it meanwhile) is written only once the person agreed to its new diff, asked over <paramref name="owner"/>, and
    /// with no one to ask is left as it is. Null once done or left, else why not, what was done before a failure left as it is.</summary>
    public async Task<string?> ApplyAsync(AgentPlan plan, Window? owner = null)
    {
        (AgentPlan? settled, string? refused) = await SettledAsync(plan);
        if (settled is null)
        {
            return refused;
        }
        foreach (IReadOnlyList<string> command in settled.Commands)
        {
            ProcessStartInfo start = ChildProcesses.Command(command[0], command.Skip(1), settled.Folder);
            (ChildResult? ran, string? failed) = await RunAsync(start, CommandLimit);
            if (ran is null)
            {
                return $"{Line(command)} failed: {failed}";
            }
            if (!ran.Succeeded)
            {
                return $"{Line(command)} failed: {ran.Ended}";
            }
        }
        if (settled.File is not { } file || settled.Change is not { } change)
        {
            return null;
        }
        for (bool askedAgain = false; ; askedAgain = true)
        {
            string expected = settled.Before ?? string.Empty;
            string? said = await Task.Run(() => Write(file, change, settled.Before is null ? Absent : expected));
            if (said != ChangedMeanwhile)
            {
                return said;
            }
            string changed = $"{settled.FileShown} changed since its change was shown";
            if (owner is null || askedAgain)
            {
                return $"{changed}: look at it again";
            }
            (string? now, string? unread) = await Task.Run(() => ReadNow(file));
            if (unread is not null)
            {
                return unread;
            }
            (string? text, string? problem) = change(now);
            if (text is null)
            {
                return problem is null ? null : AgentPlans.FileUnread(settled.FileShown ?? file, problem);
            }
            AgentPlan again = settled with { Before = now, Text = text };
            string agent = settled.Surface.Name;
            if (!await AskAsync(settled.Leaves ? $"Disconnect {agent}?" : $"Connect {agent}?",
                $"{changed}. This is what {(settled.Leaves ? "Disconnect" : "Connect")} writes into it now:", settled.Leaves ? "Disconnect" : "Connect", again, owner))
            {
                return null;
            }
            settled = again;
        }
    }

    /// <summary>What <see cref="Write"/> says where the file is not as expected: it changed since its change was shown.</summary>
    public const string ChangedMeanwhile = "changed meanwhile";

    /// <summary>What <see cref="Write"/> is told to expect of a file that was not there.</summary>
    public const string Absent = "\0absent";

    /// <summary>A file's text as <see cref="Write"/> reads it (none where it is not there), or why it cannot be read.</summary>
    private static (string? Text, string? Unread) ReadNow(string path)
    {
        try
        {
            string target = AtomicFile.Target(path);
            return (File.Exists(target) ? Decoded(File.ReadAllBytes(target), out _) : null, null);
        }
        catch (Exception refused) when (refused is IOException or UnauthorizedAccessException)
        {
            return (null, refused.Message);
        }
    }

    /// <summary>A file's bytes as text, its UTF-8 mark left out (<paramref name="marked"/> where it had one).</summary>
    private static string Decoded(byte[] had, out bool marked)
    {
        marked = had.AsSpan().StartsWith(Encoding.UTF8.Preamble);
        return Encoding.UTF8.GetString(had.AsSpan(marked ? Encoding.UTF8.Preamble.Length : 0));
    }

    /// <summary>An agent's own file changed and written whole, atomically, from its text as it is now: as UTF-8 with the mark
    /// it began with if it had one, the file a link names where it is one, its folder made where it is a project's new one.
    /// With <paramref name="expected"/> (<see cref="Absent"/> for no file), a file whose text is not that is left as it is,
    /// saying <see cref="ChangedMeanwhile"/>. Null once written, else why not, the disk's words too.</summary>
    public static string? Write(string path, Func<string?, (string? Text, string? Problem)> change, string? expected = null)
    {
        try
        {
            string target = AtomicFile.Target(path);
            byte[]? had = File.Exists(target) ? File.ReadAllBytes(target) : null;
            bool marked = false;
            string? now = had is null ? null : Decoded(had, out marked);
            if (expected is not null && (expected == Absent ? now is not null : now != expected))
            {
                return ChangedMeanwhile;
            }
            (string? text, string? problem) = change(now);
            if (text is not null)
            {
                byte[] bytes = Encoding.UTF8.GetBytes(text);
                if (Path.GetDirectoryName(target) is { Length: > 0 } parent)
                {
                    Directory.CreateDirectory(parent);
                }
                AtomicFile.Write(target, marked ? [.. Encoding.UTF8.GetPreamble(), .. bytes] : bytes);
            }
            return problem;
        }
        catch (Exception refused) when (refused is IOException or UnauthorizedAccessException)
        {
            return refused.Message;
        }
    }

    /// <summary>A question only the person answers, over the window it was asked from, with what it would do shown as code:
    /// its commands, or the diff of its file.</summary>
    private static Task<bool> AskAsync(string title, string text, string yes, AgentPlan plan, Window owner) =>
        new ConfirmDialog(title, text, yes, detail: Preview(plan)) { PersonsAlone = PersonsAlone }.ShowDialog<bool>(owner);

    /// <summary>What a plan does, shown: its command lines as code, or its file's diff, each line tinted as it is added or
    /// taken out; null for a plan that does nothing to show.</summary>
    public static Control? Preview(AgentPlan plan)
    {
        if (plan.Commands.Count > 0)
        {
            return AgentToolDialog.CodeBlock(Shown(plan));
        }
        return plan.Diff is { Length: > 0 } diff ? DiffBlock(diff) : null;
    }

    /// <summary>A unified diff as code, its added lines on the diff's added tint and its removed ones on its deleted tint,
    /// scrolling past a height.</summary>
    public static Control DiffBlock(string diff)
    {
        StackPanel lines = new();
        foreach (string line in diff.TrimEnd('\n').Split('\n'))
        {
            Border row = new()
            {
                Child = new SelectableTextBlock { Text = line.Length == 0 ? " " : line, TextWrapping = TextWrapping.NoWrap }.InCodeFont(),
                Padding = new Avalonia.Thickness(4, 0),
            };
            string? tint = line.StartsWith("+++", StringComparison.Ordinal) || line.StartsWith("---", StringComparison.Ordinal) ? null
                : line.StartsWith('+') ? TokenKeys.Diff_Added
                : line.StartsWith('-') ? TokenKeys.Diff_Deleted
                : null;
            if (tint is not null)
            {
                row.Bind(Border.BackgroundProperty, row.GetResourceObservable(tint, found => found as IBrush ?? (found is Color colour ? new SolidColorBrush(colour) : null)));
            }
            lines.Children.Add(row);
        }
        Border frame = new()
        {
            Classes = { StyleClasses.Code },
            MaxHeight = 260,
            Child = new ScrollViewer { Content = lines, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto },
        };
        Avalonia.Automation.AutomationProperties.SetName(frame, "What the change writes, as a diff");
        frame.HorizontalAlignment = HorizontalAlignment.Stretch;
        return frame;
    }
}
