// From Passenger 92c0fbf23 src/Passenger.App/Mcp/WorktreePassengers.cs, MIT (notices/Passenger/LICENSE): each is started by
// the installed app's own program, opens a folder, never a solution, keeps its Gradle daemons apart (PrivateDaemons), which
// are ended after it, and a call begins under the relay's lock. Wayfarer's own beside it: which window of the person's answers
// is looked for here, for a relay and an agent's own Wayfarer alike; one started gives way to that window, and is ended for
// another's sake only once it says no file in it is unsaved; and a no the person keeps ends it, as does their window that lets no agent in.
using System.Diagnostics;
using System.Globalization;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Passenger.Core;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Workspace;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App.Mcp;

/// <summary>The Wayfarers that answer an agent's calls about other worktrees of its open folder's repository
/// (<see cref="Elsewhere"/>), one each: with no window (<c>--mcp</c>, this process's child), started when a worktree is
/// first asked about, trusting that alone; or the person's window there, joined by its socket. Each goes after
/// <see cref="WorktreeRoom.Idle"/> with no call, as its worktree goes from the disk, is made again under its name or gives its
/// place to another repository, or with this (<see cref="EndAsync()"/>): beside a person, as the agent loses the window that
/// let it in. As many run on the machine as <see cref="WorktreeRoom.Most"/> says, the one at rest longest making room,
/// whichever agent's it is. Any thread.</summary>
/// <param name="beside">Whether a person is there, whose settings say what one reaches on the network.</param>
internal sealed class WorktreeWayfarers(bool beside)
{
    /// <summary>How often each is looked at: whether it is used, and whether its worktree is there still; what is put in a
    /// worktree's place may be read, and built, by the one that runs there until then, or until the next call.</summary>
    private static readonly TimeSpan Every = TimeSpan.FromSeconds(1);

    /// <summary>How long one's start may take, until it answers.</summary>
    private static readonly TimeSpan StartLimit = TimeSpan.FromMinutes(2);

    /// <summary>How long those ended together have to end by themselves: they keep nothing, and an update waits for them.</summary>
    private static readonly TimeSpan EndLimit = TimeSpan.FromSeconds(2);

    /// <summary>How long all of them together have, those that do not end by themselves killed and their daemons ended:
    /// less than an update waits for a relay to let go of the app.</summary>
    internal static readonly TimeSpan EndsWithin = TimeSpan.FromSeconds(4);

    /// <summary>How long another agent's Wayfarer or relay has to let one go as it is asked to: its next look
    /// (<see cref="Every"/>), and the end of it (<see cref="EndLimit"/>).</summary>
    private static TimeSpan RoomLimit => Waits.Of(TimeSpan.FromSeconds(5));

    /// <summary>How long one has to say whether it may end (<see cref="McpNames.MayEnd"/>); one that says nothing stays.</summary>
    private static TimeSpan SayLimit => Waits.Of(TimeSpan.FromSeconds(2));

    private readonly Lock gate = new();

    /// <summary>Those that answer or are starting, by the worktree, or by the socket of the person's window there.</summary>
    private readonly Dictionary<string, Answering> answering = new(PathNames.Comparer);

    private bool ended;

    /// <summary>Whether <see cref="LookAsync"/> runs.</summary>
    private bool looking;

    /// <summary>What a call's leave to go to a worktree stands on, counted up as the repository's trust is taken back: read
    /// before the leave is asked for, and given with the call.</summary>
    public int Stands
    {
        get
        {
            lock (gate)
            {
                return stands;
            }
        }
    }

    private int stands;

    /// <summary>A call about another worktree, answered by the person's window there on a folder that holds the place it names, or
    /// lies in it, by that window's rules; else by a Wayfarer with no window; else, where none may take it, by
    /// <paramref name="refused"/>.</summary>
    /// <param name="but">The socket of the window that sent the call on, which is not asked again.</param>
    public async Task<CallToolResult> CallAsync(Elsewhere there, CallToolResult refused, int leave, string? but, CallToolRequestParams call, McpServer agent, AgentCall telling,
        WayfarerPeer.Begins? begins, CancellationToken cancel)
    {
        HashSet<string> passed = new(PathNames.Comparer);
        if (but is not null)
        {
            passed.Add(but);
        }
        while (true)
        {
            if (WindowOn(there, passed) is { } window)
            {
                if (await CallAsync(there, window, call, agent, telling, begins, cancel) is { } answered)
                {
                    return answered;
                }
                // Gone: not asked again, though its socket's file is still there.
                passed.Add(window);
            }
            if (there.Opens is null)
            {
                return refused;
            }
            if (await CallAsync(there, leave, passed, call, agent, telling, begins, cancel) is { } said)
            {
                return said;
            }
        }
    }

    /// <summary>The socket of the person's window that answers about a place, the one on the deepest folder, but for those
    /// <paramref name="passed"/> over; null where none does.</summary>
    private static string? WindowOn(Elsewhere there, HashSet<string> passed) =>
        McpProxy.AllListed().Where(each => !passed.Contains(each.Path) && each.Folder is { } folder
                && (PathNames.Within(there.Place, folder) || PathNames.Within(folder, there.Place)) && IsIn(folder, there.Worktree))
            .OrderByDescending(each => each.Folder!.Length).Select(each => each.Path).FirstOrDefault();

    /// <summary>Whether a window's folder is a worktree's, and no other checkout's inside it.</summary>
    private static bool IsIn(string folder, string worktree) => WorkspaceTrust.WorkTreeOf(folder) is { } tree && PathNames.Same(tree, worktree);

    /// <summary>A call answered by a Wayfarer with no window on its worktree, started now where none runs, or anew where the
    /// folder open here is another than it was started on; refused where the machine has room for no more and each is
    /// in use, one does not start, or what gave the call leave no longer stands (<paramref name="leave"/>, <see cref="Stands"/>);
    /// null, the call not sent, where a window of the person's opened there as it started, whose the call is.</summary>
    private async Task<CallToolResult?> CallAsync(Elsewhere there, int leave, HashSet<string> passed, CallToolRequestParams call, McpServer agent, AgentCall telling,
        WayfarerPeer.Begins? begins, CancellationToken cancel)
    {
        try
        {
            Answering one = await TakeAsync(there.Worktree, there, leave, taken => StartAsync(taken, agent.ClientInfo, agent.NegotiatedProtocolVersion), telling, cancel);
            bool isUnread, isTheirs;
            try
            {
                isUnread = KeptTrust.Declines(there.Worktree) is null;
                isTheirs = isUnread || WindowOn(there, passed) is not null;
            }
            catch
            {
                // The folder of sockets can't be read: the call fails, and is none of the child's.
                one.Left();
                throw;
            }
            if (isTheirs)
            {
                one.Left();
                // It runs on: a file that can't be read for a moment says no more than that, and it may hold a text not saved.
                return isUnread ? ConnectedTool.Refused(Unread(there.Worktree)) : null;
            }
            return await AnswerAsync(one, there, call, telling, begins, cancel) ?? ConnectedTool.Refused($"The Wayfarer that answers about {there.Worktree} ended before it answered {call.Name}; a later call starts another.");
        }
        catch (NotAnswered why)
        {
            telling.Logged($"no Wayfarer on {there.Worktree}: {why.Message}");
            return ConnectedTool.Refused(why.Message);
        }
    }

    /// <summary>A call answered by the person's window on its worktree, reached at <paramref name="socket"/>, by that
    /// window's rules, and refused where the window is there but does not answer, as one that would answer in its place asks
    /// the person nothing; null where the window has gone.</summary>
    public async Task<CallToolResult?> CallAsync(Elsewhere there, string socket, CallToolRequestParams call, McpServer agent, AgentCall telling,
        WayfarerPeer.Begins? begins, CancellationToken cancel)
    {
        try
        {
            Answering one = await TakeAsync(socket, there, null, taken =>
            {
                taken.Begun.SetResult();
                return JoinAsync(there, socket, agent.ClientInfo, agent.NegotiatedProtocolVersion);
            }, telling, cancel);
            return await AnswerAsync(one, there, call, telling, begins, cancel) ?? ConnectedTool.Refused($"The connection to the Wayfarer window on {there.Worktree} ended before it answered {call.Name}; a later call joins one again.");
        }
        catch (WindowGone)
        {
            return null;
        }
        catch (NotAnswered why)
        {
            telling.Logged($"the window on {there.Worktree} answers nothing: {why.Message}");
            return ConnectedTool.Refused(why.Message);
        }
    }

    /// <summary>Ends each that runs or is starting, all at once and within <see cref="EndLimit"/>, its calls refused as those of
    /// a connection that ended; no other starts.</summary>
    public Task EndAsync()
    {
        lock (gate)
        {
            ended = true;
        }
        return EndRunningAsync("its agent's connection ended");
    }

    /// <summary>Ends each that runs now, as the trust of their repository was taken back: a call let go to one before, however
    /// long it waited, is refused (<see cref="Stands"/>), and a later one may start one again.</summary>
    public Task EndRunningAsync(string why)
    {
        Answering[] running;
        lock (gate)
        {
            stands++;
            running = [.. answering.Values];
        }
        return Task.WhenAll(running.Select(one => EndAsync(one, why)));
    }

    private static async Task<CallToolResult?> AnswerAsync(Answering one, Elsewhere there, CallToolRequestParams call, AgentCall telling, WayfarerPeer.Begins? begins, CancellationToken cancel)
    {
        try
        {
            telling.Logged($"forwarded to the Wayfarer on {there.Worktree}");
            AgentCall.Say($"Waiting for the Wayfarer on {there.Worktree} to answer");
            return await (await one.Peer.WaitAsync(cancel)).CallAsync(there.Sent(call), telling, begins, cancel);
        }
        finally
        {
            one.Left();
        }
    }

    /// <summary>The one that answers under <paramref name="key"/>, started by <paramref name="start"/> where none does, and
    /// answering: taken for a call, which lets it go when answered (<see cref="Answering.Left"/>), every call that comes as it
    /// starts sharing that start and what came of it. One of its own takes a call only while its worktree is the one it was
    /// started on and its <paramref name="leave"/> stands, looked at again after every wait; null for a person's window.</summary>
    private async Task<Answering> TakeAsync(string key, Elsewhere there, int? leave, Func<Answering, Task<WayfarerPeer>> start, AgentCall telling, CancellationToken cancel)
    {
        while (true)
        {
            Answering? one;
            Task? going = null;
            // Read off the gate, as it asks the disk.
            FileStamp? made = leave is null ? null : MadeAt(there.Worktree);
            lock (gate)
            {
                Leave(there, leave);
                if (answering.TryGetValue(key, out one))
                {
                    if (!one.Answers)
                    {
                        going = EndAsync(one, "it ended by itself");
                    }
                    else if (one.Made != made)
                    {
                        going = Gone(one);
                    }
                    else if (leave is not null && !PathNames.Same(one.Opens!, there.Opens!))
                    {
                        going = MovesAsync(one, there);
                    }
                    else
                    {
                        one.Taken();
                    }
                }
                else
                {
                    one = answering[key] = new Answering(there, made, ownProcess: leave is not null);
                    one.Taken();
                    Answering begun = one;
                    // Not held, and no one call's: it goes on where the call that began it gives up.
                    one.Peer = BackgroundWork.Unheld(async () => begun.Connected = await start(begun));
                    UnawaitedWork.Dismiss(one.Peer);
                    if (!looking)
                    {
                        looking = true;
                        IdeErrors.Observe(BackgroundWork.Unheld(LookAsync));
                    }
                }
            }
            if (going is not null)
            {
                await going.WaitAsync(cancel);
                continue;
            }
            bool answers = false;
            try
            {
                if (!one!.Peer.IsCompleted)
                {
                    telling.Waits(leave is not null ? $"Starting a Wayfarer on {there.Worktree} to answer about it (at most {Durations.Said(StartLimit)})" : $"Joining the Wayfarer window on {there.Worktree}");
                }
                await one.Peer.WaitAsync(cancel);
                lock (gate)
                {
                    Leave(there, leave);
                }
                // Said since the call was let go there: a no they keep, or a window of theirs that lets no agent in.
                if (leave is not null && WhyClosed(there.Worktree) is { } closed)
                {
                    throw new NotAnswered(closed);
                }
                answers = true;
                return one;
            }
            catch (NotAnswered why)
            {
                await EndAsync(one!, why.Message).WaitAsync(cancel);
                throw;
            }
            finally
            {
                telling.Waited(answers ? "it answers" : "it does not answer");
                if (!answers)
                {
                    one!.Left();
                }
            }
        }
    }

    /// <summary>Refuses a call whose leave no longer stands, or that comes once all have ended. Under the gate.</summary>
    private void Leave(Elsewhere there, int? leave)
    {
        if (ended)
        {
            throw new NotAnswered($"The agent's connection to Wayfarer ended before {there.Worktree} was asked about; a later call joins it again.");
        }
        if (leave is { } given && given != stands)
        {
            throw new NotAnswered($"The trust of the repository {there.Worktree} is a worktree of was taken back as the call waited, so nothing answers about it.");
        }
    }

    /// <summary>The claim one starts under, once the machine has room for it: where it has none, the one at rest longest makes
    /// it, whichever agent's it is (<see cref="WorktreeRoom.MakingRoom"/>), and where none does, each being in use, the calls
    /// it starts for are refused.</summary>
    private async Task<WorktreeClaims> ClaimAsync(Answering one)
    {
        int most = WorktreeRoom.Most(GC.GetGCMemoryInfo().TotalAvailableMemoryBytes);
        HashSet<string> kept = new(PathNames.Comparer);
        while (true)
        {
            (WorktreeClaims? claim, IReadOnlyList<WorktreeClaims.Claimed> running) = WorktreeClaims.Take(one.Worktree, most);
            if (claim is not null)
            {
                return claim;
            }
            WorktreeClaims.Claimed[] left = [.. running.Where(each => !kept.Contains(each.File))];
            int least = WorktreeRoom.MakingRoom([.. left.Select(each => each.Unused)]);
            if (least < 0)
            {
                throw new NotAnswered($"Wayfarer answers agents about {Plural.Of(most, "other worktree")} at once on this machine, and all are in use. Try again shortly.");
            }
            if (!await GaveRoomAsync(left[least], one))
            {
                kept.Add(left[least].File);
            }
        }
    }

    /// <summary>Whether a claimed one, at rest as its claim says, made room for <paramref name="one"/>: ended here where it is
    /// this agent's, else asked of the Wayfarer or relay that claimed it, which looks at it itself, so none ends in use.</summary>
    private async Task<bool> GaveRoomAsync(WorktreeClaims.Claimed resting, Answering one)
    {
        Answering? own;
        Task? going = null;
        Task<bool>? gives = null;
        lock (gate)
        {
            own = answering.Values.FirstOrDefault(each => each.Claim is { } claim && PathNames.Same(claim.FilePath, resting.File));
            if (own is not null)
            {
                going = own.Ending;
                // Asked to go under the gate it is found at rest by, so a call that comes now is seen.
                gives = Rests(own) ? GivesWayAsync(own, "it made room for another") : null;
            }
        }
        if (going is not null)
        {
            await going;
            return true;
        }
        if (own is not null)
        {
            return gives is not null && await gives;
        }
        WorktreeClaims.Ask(resting);
        long asked = Stopwatch.GetTimestamp();
        // The question is its owner's alone to take away: another agent may wait on it too, and would hear a refusal.
        while (File.Exists(resting.File))
        {
            if (!WorktreeClaims.IsAsked(resting) || Stopwatch.GetElapsedTime(asked) > RoomLimit)
            {
                return false;
            }
            // Not longer than the calls it is for last, nor than its worktree does.
            Stays(one);
            await Task.Delay(TimeSpan.FromMilliseconds(100));
        }
        return true;
    }

    /// <summary>Whether one makes room for another: with no call under way, nor one a moment ago. Under the gate.</summary>
    private static bool Rests(Answering one) => one is { Calls: 0, Ending: null } && one.Unused >= WorktreeRoom.Resting;

    /// <summary>One's claim told how it is used, and, where its room was <paramref name="asked"/> for, that it is kept.</summary>
    private static void SaysUse(WorktreeClaims claim, Answering one, bool asked)
    {
        try
        {
            claim.Used(one.Calls == 0 ? one.UsedAt : 0);
            if (asked)
            {
                WorktreeClaims.Keep(claim.FilePath);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // The next look says it.
        }
    }

    /// <summary>A Wayfarer with no window started on what it opens as this process's child, which ends with its input: in no
    /// folder of the worktree's, so it holds none from being deleted, and told the worktree is all it trusts.</summary>
    private async Task<WayfarerPeer> StartAsync(Answering one, Implementation? agent, string? protocol)
    {
        if (InstalledApp.Program is not { } program)
        {
            one.Begun.SetResult();
            throw new NotAnswered($"{Product.Name} cannot tell where it is installed, to start one on {one.Worktree}.");
        }
        ProcessStartInfo start = ChildProcesses.Command(program, [LaunchArguments.McpFlag, one.Opens!], Path.GetTempPath());
        start.Environment[McpNames.WorktreeVariable] = one.Worktree;
        if (beside)
        {
            start.Environment[McpNames.StartedForVariable] = McpProxy.StartedForWorktree;
        }
        start.RedirectStandardInput = true;
        start.RedirectStandardOutput = true;
        start.RedirectStandardError = true;
        // On Windows alone, where the folder can't go while a process works in it (Watch); LookAsync sees it elsewhere.
        if (OperatingSystem.IsWindows())
        {
            one.Watch = new WatchedFile(Path.Combine(one.Worktree, ".git"), "a worktree an agent asks about", _ =>
            {
                EndedAsGone(one);
                return true;
            }, asSeen: true, followsLag: false, makesFolder: false);
        }
        Process child;
        try
        {
            one.Claim = await ClaimAsync(one);
            // Looked at as it starts, whatever was found as the call was let go.
            Stays(one);
            child = ChildProcesses.Start(start);
            ChildProcesses.HoldFamily(child);
            one.Child = child;
            one.Claim.Started(child);
            Stays(one);
        }
        catch (Exception error) when (ChildFailures.Of(error) || error is IOException or UnauthorizedAccessException)
        {
            throw new NotAnswered($"No Wayfarer started on {one.Worktree} to answer about it: {error.Message}");
        }
        finally
        {
            one.Begun.SetResult();
        }
        IdeErrors.Write(string.Create(CultureInfo.InvariantCulture, $"Agents: Wayfarer {child.Id} started on {one.Opens}, with no window, to answer an agent about that worktree"));
        IdeErrors.Observe(ChildProcesses.Hear(child, errors: line => IdeErrors.Write($"Agents: the Wayfarer on {one.Worktree} said: {line}")));
        using CancellationTokenSource limit = new(StartLimit);
        try
        {
            return await WayfarerPeer.ConnectAsync(new StreamClientTransport(ChildProcesses.Input(child).BaseStream, ChildProcesses.OutputStream(child)), agent, protocol, limit.Token);
        }
        catch (Exception error) when (error is IOException or ModelContextProtocol.McpException or InvalidOperationException or OperationCanceledException)
        {
            throw new NotAnswered(DotnetProcesses.Runs(child) ? $"The Wayfarer started on {one.Worktree} did not answer: {error.Message}"
                : $"The Wayfarer started on {one.Worktree} ended with {ExitCodes.Said(child.ExitCode)} before it answered.");
        }
    }

    /// <summary>Refuses one ended before it started, whose worktree is not as it was as the call was let go, or which the
    /// person removes.</summary>
    private void Stays(Answering one)
    {
        bool going;
        lock (gate)
        {
            going = one.Ending is not null;
        }
        if (WhyClosed(one.Worktree) is { } closed)
        {
            throw new NotAnswered(closed);
        }
        if (KeptTrust.Declines(one.Worktree) is null)
        {
            throw new NotAnswered(Unread(one.Worktree));
        }
        if (going || WorktreeClaims.IsRemoving(one.Worktree) || !IsAsItWas(one) || WorktreeRouter.WhyNotOpened(one.Opens!, one.Worktree) is not null)
        {
            throw new NotAnswered($"{one.Worktree} is no longer as it was when it was asked about, so nothing answers about it; a later call looks again.");
        }
    }

    private static async Task<WayfarerPeer> JoinAsync(Elsewhere there, string socket, Implementation? agent, string? protocol)
    {
        using CancellationTokenSource limit = new(StartLimit);
        try
        {
            return await McpProxy.ConnectAsync([socket], limit.Token) is ({ } stream, _)
                ? await WayfarerPeer.ConnectAsync(new StreamClientTransport(stream, stream), agent, protocol, limit.Token)
                : throw Unreached(there, socket);
        }
        catch (Exception error) when (error is IOException or ModelContextProtocol.McpException or InvalidOperationException or OperationCanceledException)
        {
            throw new NotAnswered($"The person's Wayfarer window on {there.Worktree} did not answer, so nothing answers about it for them ({error.Message}). Try again shortly.");
        }
    }

    /// <summary>What a window that could not be joined is: gone, its socket's file with it or its process ended, so another may
    /// answer; or there still, too busy to take a connection, where one that answered in its place would pass over its rules
    /// and the text it has unsaved.</summary>
    internal static Exception Unreached(Elsewhere there, string socket) =>
        File.Exists(socket) && McpHost.ProcessOf(socket) is int window && DotnetProcesses.Runs(window)
            ? new NotAnswered($"The person's Wayfarer window on {there.Worktree} took no connection, so nothing answers about it for them. Try again shortly.")
            : new WindowGone($"The Wayfarer window on {there.Worktree} has gone");

    /// <summary>Why nothing of this process's answers about a worktree, whatever let a call go there: a window of the person's on
    /// it lets no agent in, or they said since that it is not trusted, here or in another window; null where neither is so.</summary>
    private static string? WhyClosed(string worktree) => ShutWindow.WhyShut(worktree)
        ?? (KeptTrust.Declines(worktree) == true ? $"The person said not to trust {worktree}, so {Product.Name} answers nothing about it." : null);

    /// <summary>Why nothing answers about a worktree while the person's answers can't be read.</summary>
    private static string Unread(string worktree) =>
        $"Whether the person trusts {worktree} can't be read from their settings now, so nothing answers about it. Try again shortly.";

    /// <summary>One ended for another's sake (the person's window there, another worktree's, nobody's call for long): only with
    /// no call under way nor one since this was asked, and once it says that no file in it is unsaved, as it alone has that
    /// text. Whether it ended.</summary>
    private Task<bool> GivesWayAsync(Answering one, string why)
    {
        lock (gate)
        {
            // Read as it is found at rest, not as the work below begins: a call may come and go in between.
            long used = one.UsedAt;
            return one.GivingWay ??= BackgroundWork.Unheld(async () =>
            {
                try
                {
                    string? keeps = one.Calls > 0 ? "a call of it still runs" : await WhyKeptAsync(one);
                    Task? ending = null;
                    lock (gate)
                    {
                        if (one.Ending is null && (keeps is not null || one.Calls > 0 || one.UsedAt != used))
                        {
                            if (keeps is not null && one.Kept != keeps)
                            {
                                one.Kept = keeps;
                                IdeErrors.Write($"Agents: the Wayfarer that answers about the worktree {one.Worktree} stays, though {why}: {keeps}");
                            }
                        }
                        else
                        {
                            ending = EndAsync(one, why);
                        }
                    }
                    if (ending is not null)
                    {
                        await ending;
                        return true;
                    }
                    if (one.Claim is { } claim)
                    {
                        // Whoever asks for its room hears it now, never from what it said to one before.
                        SaysUse(claim, one, asked: true);
                    }
                    return false;
                }
                finally
                {
                    lock (gate)
                    {
                        one.GivingWay = null;
                    }
                }
            });
        }
    }

    /// <summary>Why one of its own may not end for another's sake, in its words; null where it may, has yet to answer, or has
    /// ended already.</summary>
    private static async Task<string?> WhyKeptAsync(Answering one)
    {
        if (!one.OwnProcess || one.Connected is not { } connected)
        {
            return null;
        }
        using CancellationTokenSource limit = new(SayLimit);
        try
        {
            CallToolResult said = await connected.Client.SendRequestAsync<CallToolRequestParams, CallToolResult>(RequestMethods.ToolsCall,
                new CallToolRequestParams { Name = McpNames.MayEnd }, cancellationToken: limit.Token).AsTask().WaitAsync(limit.Token);
            return said.IsError == true ? said.Content.OfType<TextContentBlock>().FirstOrDefault()?.Text ?? "it may not end" : null;
        }
        catch (Exception error) when (error is OperationCanceledException or IOException or ModelContextProtocol.McpException or InvalidOperationException)
        {
            return connected.Completion.IsCompleted ? null : "it did not say whether a file in it is unsaved";
        }
    }

    /// <summary>One ended as another folder of its worktree is asked about, or the call refused while it may not end.</summary>
    private async Task MovesAsync(Answering one, Elsewhere there)
    {
        if (!await GivesWayAsync(one, $"{there.Opens} is asked about now, as another folder is open beside it"))
        {
            throw new NotAnswered($"The Wayfarer that answers about {there.Worktree} is on {one.Opens}, and is in use or has a file it could not save, so it does not go on to {there.Opens} now. Try again shortly.");
        }
    }

    /// <summary>Looks at each, <see cref="Every"/>, until none is left: one that ended by itself is let go of; one whose
    /// worktree is closed to agents (<see cref="WhyClosed"/>) ends, its calls refused; one whose worktree a window of the
    /// person's shows now ends once its calls are answered, as those go to that window; one whose
    /// worktree has gone, that nobody called for <see cref="WorktreeRoom.Idle"/>, or that is at rest as another agent asks for
    /// its room (<see cref="WorktreeClaims.Ask"/>) ends; and its claim says how it is used.</summary>
    private async Task LookAsync()
    {
        TimeSpan idle = WorktreeRoom.Idle;
        string? unseen = null;
        while (true)
        {
            await Task.Delay(Every < idle ? Every : idle);
            Answering[] running;
            lock (gate)
            {
                if (answering.Count == 0)
                {
                    looking = false;
                    return;
                }
                running = [.. answering.Values];
            }
            try
            {
                Look(running, idle);
                unseen = null;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // The folder of sockets went, or can't be read for a moment: the next look sees more.
                if (unseen != error.Message)
                {
                    unseen = error.Message;
                    IdeErrors.Write($"Agents: what answers about other worktrees could not be looked at: {error.Message}");
                }
            }
        }
    }

    /// <summary>One look at each that runs (<see cref="LookAsync"/>).</summary>
    private void Look(Answering[] running, TimeSpan idle)
    {
        List<(string Path, string? Folder)> windows = McpProxy.AllListed();
        foreach (Answering one in running)
        {
            if (EndedAsGone(one))
            {
                continue;
            }
            if (one.OwnProcess && WhyClosed(one.Worktree) is { } closed)
            {
                IdeErrors.Observe(EndAsync(one, closed));
                continue;
            }
            // All it has open is that window's to answer about; one on a folder inside leaves it the rest.
            bool isTaken = one.OwnProcess && windows.Any(each => each.Folder is { } folder && PathNames.Within(one.Opens!, folder) && IsIn(folder, one.Worktree));
            bool asked = one.Claim is { Asked: true };
            string? why;
            // Taken for a call and ended under one gate, so none is ended as a call takes it.
            lock (gate)
            {
                bool ended = !one.Answers;
                why = ended ? "it ended by itself"
                    : isTaken && one.Calls == 0 ? "a window of the person's shows its worktree"
                    : one.Calls == 0 && one.Unused >= idle ? $"nobody asked about it for {Durations.Said(idle)}"
                    : asked && Rests(one) ? "it made room for another agent's"
                    : null;
                if (why is not null)
                {
                    IdeErrors.Observe(ended ? EndAsync(one, why) : GivesWayAsync(one, why));
                }
            }
            if (why is null && one.Claim is { } claim)
            {
                SaysUse(claim, one, asked);
            }
        }
    }

    /// <summary>Ends one whose worktree is not the one it was started on (<see cref="IsAsItWas"/>). Whether it goes.</summary>
    private bool EndedAsGone(Answering one)
    {
        if (IsAsItWas(one))
        {
            return false;
        }
        IdeErrors.Observe(Gone(one));
        return true;
    }

    /// <summary>The end of one whose worktree has gone from the disk, as its <c>.git</c> is among the first of it git deletes,
    /// was made again under its name, or gave its place to another repository: at once and with all it started, since what
    /// works in the folder keeps Windows from deleting it, and what writes there would leave a part of it behind.</summary>
    private Task Gone(Answering one)
    {
        lock (gate)
        {
            if (one is { Ending: null, Child: { } child })
            {
                ChildProcesses.Ending(child);
                ChildProcesses.KillLeft(child.Id);
            }
            return EndAsync(one, "its worktree has gone, or another was made in its place");
        }
    }

    /// <summary>Whether what lies at one's worktree is what it was started on: a worktree of its repository still, and not made
    /// again since, as git writes its <c>.git</c> file once. A window of the person's follows its folder itself.</summary>
    private static bool IsAsItWas(Answering one) =>
        Elsewhere.IsThere(one.Worktree, one.Repository) && (!one.OwnProcess || MadeAt(one.Worktree) == one.Made);

    /// <summary>When a worktree was made, as its <c>.git</c> file's stamp says; null for the main worktree, whose is a folder,
    /// and for one that is gone.</summary>
    private static FileStamp? MadeAt(string worktree) => FileStamp.Of(Path.Combine(worktree, ".git"));

    /// <summary>One ended, once: its process through its input, then with all it started where it still runs, and its Gradle
    /// daemons, its connection closed, and let go of.</summary>
    private Task EndAsync(Answering one, string why)
    {
        lock (gate)
        {
            return one.Ending ??= BackgroundWork.Unheld(async () =>
            {
                Task answered = one.Peer.EndedWithin(EndLimit);
                await one.Begun.Task;
                one.Watch?.Dispose();
                if (one.Child is { } child)
                {
                    IdeErrors.Write(string.Create(CultureInfo.InvariantCulture, $"Agents: Wayfarer {child.Id}, which answered about the worktree {one.Worktree}, ends: {why}"));
                    await ChildProcesses.EndThroughInputAsync(child, EndLimit);
                    // It ends its daemons itself, unless it was killed or fell: they outlive it, and work in the worktree.
                    await PrivateDaemons.EndAsync(child.Id);
                }
                one.Claim?.Dispose();
                await answered;
                if (one.Connected is { } connected)
                {
                    await connected.DisposeAsync();
                }
                else
                {
                    // One that connects yet, a busy window of the person's, is let go of then.
                    IdeErrors.Observe(LetGoAsync(one.Peer));
                }
                one.Child?.Dispose();
                lock (gate)
                {
                    foreach (string key in answering.Where(each => each.Value == one).Select(each => each.Key).ToArray())
                    {
                        answering.Remove(key);
                    }
                }
            });
        }
    }

    /// <summary>A connection that nobody waits for any more closed once it is made, if it is.</summary>
    private static async Task LetGoAsync(Task<WayfarerPeer> peer)
    {
        await peer.Ended();
        if (peer.IsCompletedSuccessfully)
        {
            await (await peer).DisposeAsync();
        }
    }

    /// <summary>Why no Wayfarer answers about a worktree, in the agent's words.</summary>
    private class NotAnswered(string message) : Exception(message);

    /// <summary>The person's window that was to answer has closed, so another may.</summary>
    private sealed class WindowGone(string message) : NotAnswered(message);

    /// <summary>A Wayfarer that answers for a worktree or is starting to, and how it is used. Its counts are read and changed
    /// from any thread.</summary>
    private sealed class Answering(Elsewhere there, FileStamp? made, bool ownProcess)
    {
        private int calls;
        private long used = Stopwatch.GetTimestamp();

        public string Worktree { get; } = there.Worktree;

        /// <summary>The folder git keeps its repository in, which its own files lead to while it is that worktree.</summary>
        public string Repository { get; } = there.Repository;

        /// <summary>What it was started on; null for a person's window.</summary>
        public string? Opens { get; } = there.Opens;

        /// <summary>The stamp of its worktree's <c>.git</c> as it was started (<see cref="MadeAt"/>); null for a person's window.</summary>
        public FileStamp? Made { get; } = made;

        /// <summary>Whether it is a Wayfarer of its own, which takes room, not a window of the person's.</summary>
        public bool OwnProcess { get; } = ownProcess;

        /// <summary>Its start, which ends once it answers.</summary>
        public Task<WayfarerPeer> Peer { get; set; } = null!;

        /// <summary>The connection to it, once it answers.</summary>
        public WayfarerPeer? Connected { get; set; }

        /// <summary>Ends once its process has started, or has none to start.</summary>
        public TaskCompletionSource Begun { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Its process, once started.</summary>
        public Process? Child { get; set; }

        /// <summary>Its place among those that run on the machine, let go once it has ended.</summary>
        public WorktreeClaims? Claim { get; set; }

        /// <summary>What hears its worktree go at once, on Windows. None elsewhere: macOS's file events leave threads of its
        /// lowest class, which a loaded Mac runs seconds late, and a relay becomes the updated app's only once each of its
        /// threads has run to its end, so an update would end the agent's session.</summary>
        public IDisposable? Watch { get; set; }

        /// <summary>What asks it whether it may end, and ends it then, while that is under way. Under the gate.</summary>
        public Task<bool>? GivingWay { get; set; }

        /// <summary>Why it stayed as it was last to end for another's sake, said in the log once.</summary>
        public string? Kept { get; set; }

        /// <summary>Its end, once begun.</summary>
        public Task? Ending { get; set; }

        /// <summary>Whether a call may go to it: it is starting, or connected still, and not ending.</summary>
        public bool Answers => Ending is null && (Connected is { } connected ? !connected.Completion.IsCompleted : !Peer.IsCompleted);

        public int Calls => Volatile.Read(ref calls);

        /// <summary>When the last call of it was taken or answered (a <see cref="Stopwatch"/>'s moment).</summary>
        public long UsedAt => Interlocked.Read(ref used);

        /// <summary>How long ago that was.</summary>
        public TimeSpan Unused => Stopwatch.GetElapsedTime(UsedAt);

        public void Taken()
        {
            Interlocked.Increment(ref calls);
            Interlocked.Exchange(ref used, Stopwatch.GetTimestamp());
        }

        public void Left()
        {
            Interlocked.Exchange(ref used, Stopwatch.GetTimestamp());
            Interlocked.Decrement(ref calls);
        }
    }
}
