using System.Security.Cryptography;
using System.Text;
using Passenger.Core;

namespace WayfarerWanderer.Jvm;

// The classes of other languages that the Java server sees: each build's compiled by its own wrapper and kept in folders of its own.
public sealed partial class JvmLanguageSession
{
    /// <summary>One build's bridge, with the refresh of it that is queued and what that is to take.</summary>
    /// <param name="cache">Where its classes are kept; null for a temporary folder.</param>
    /// <param name="owner">The link it is of; null for the opened folder's own build.</param>
    private sealed class BuildClasses(string? cache, HeldOwner? owner)
    {
        public CancellationTokenSource Gone { get; } = new();
        public HeldOwner? Owner { get; set; } = owner;
        public LanguageClassBridge? Bridge { get; set; }
        public Task Refresh { get; set; } = Task.CompletedTask;
        public bool IsQueued { get; set; }
        public bool ForceCompile { get; set; }

        /// <summary>Whether that is for more than a project that was read again.</summary>
        public bool IsForSaved { get; set; }
        public WorkspaceSnapshot? Snapshot { get; set; }
        public JvmLanguageClient? Java { get; set; }

        /// <summary>The builds the snapshot was asked for with, and which of them it is of; null with nothing linked.</summary>
        public (WorkspaceHold All, HeldOwner Owner)? Among { get; set; }

        /// <summary>Held while the classes of a link are kept in the folder that all windows of the project have for it, so that no other window writes or deletes there.</summary>
        private FileStream? lease;

        /// <summary>Whether its link was taken away, came to be in conflict or lost its trust, though nobody asked for a refresh without it yet.</summary>
        public bool HasGone => Gone.IsCancellationRequested || Owner is not null && Among is { } among && among.All.HasLost(among.Owner);

        /// <summary>The bridge; a link's has a temporary folder where another window has the kept one.</summary>
        public LanguageClassBridge Open(Func<JvmBuild> build) => Bridge ??= new(build(), Owner is null || HasLease() ? cache : null);

        private bool HasLease()
        {
            if (lease is not null) return true;
            if (cache is null) return false;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(cache)!);
                lease = new(cache + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
                return true;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
        }

        /// <summary>Lets go of the bridge and the folder, which is deleted first where the link went and no other window has it.</summary>
        public void Close(bool isGone)
        {
            Bridge?.Dispose();
            try
            {
                if (isGone && HasLease() && Directory.Exists(cache)) Directory.Delete(cache, recursive: true);
            }
            // What is left is found old or right by its stamp, should the link come back.
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            lease?.Dispose();
        }
    }

    /// <summary>The most links compiled at a time, so that opening a folder of many does not start a build tool for each at once.</summary>
    private const int MostLinksCompiling = 2;

    /// <summary>A link's refresh in the line of those that wait for one of the places.</summary>
    private sealed class CompileTurn
    {
        public TaskCompletionSource Came { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Whether nothing but a place is waited for: not the refresh before it, which may have one itself.</summary>
        public bool IsReady { get; set; }
        public bool HasPlace { get; set; }
    }

    private readonly Lock bridgeGate = new();

    /// <summary>The links' refreshes without a place yet, in the order they were asked for, and how many have one; under the gate.</summary>
    private readonly List<CompileTurn> turns = [];
    private int linksCompiling;

    private readonly BuildClasses ownClasses;
    private readonly Dictionary<string, BuildClasses> linkedClasses = new(PathNames.Comparer);

    /// <summary>The removal of what was compiled of links that went.</summary>
    private Task removing = Task.CompletedTask;
    private readonly CancellationTokenSource closingClasses = new();

    /// <summary>What compiles for the Java server, where a test has its own.</summary>
    internal Func<JvmBuild>? ClassBuilds { get; init; }

    /// <summary>The bridge's builds make what any other makes: the Kotlin server is told after each, and nobody waits for what it makes of that.</summary>
    private JvmBuild BridgeBuild()
    {
        JvmBuild build = ClassBuilds?.Invoke() ?? new();
        build.Ended += () => UnawaitedWork.Observe(TakeBuiltAsync(CancellationToken.None));
        return build;
    }

    /// <summary>Refreshes the Kotlin classes the Java server sees, coalescing saves into one more refresh. Nothing is linked: what was compiled of links goes.
    /// <paramref name="report"/> hears a failure that is not cancellation.</summary>
    /// <param name="isReload">Whether a compile is forced only as the project was read again, which one found the same needs none for.</param>
    public void RefreshLanguageClasses(WorkspaceSnapshot? snapshot, JvmLanguageClient? java, bool forceCompile, CancellationToken token, Action<Exception>? report = null, bool isReload = false)
    {
        LetGoOfAllBut([]);
        if (snapshot is null || java is null || !LanguageClassBridge.Applies(snapshot)) return;
        Queue(ownClasses, snapshot, java, forceCompile, among: null, token, report, isReload);
    }

    /// <summary>The same of several builds, each by its own wrapper and settings: the opened folder's own at once, and of the links two at a time
    /// (<see cref="MostLinksCompiling"/>) in the order they were asked for. A link that is none of them any more takes its classes with it, its compile
    /// stopped; the others' stay as they are. What is not forced is compiled where its sources or build files changed.</summary>
    /// <param name="forceOwn">Whether the opened folder's own build is compiled though nothing of it changed.</param>
    /// <param name="forceLinks">Whether the links are.</param>
    /// <param name="isReload">Whether that is only as the opened folder's build was read again, which one found the same needs none for.</param>
    public void RefreshLanguageClasses(JavaModels models, JvmLanguageClient? java, bool forceOwn, bool forceLinks, CancellationToken token, Action<Exception>? report = null, bool isReload = false)
    {
        ArgumentNullException.ThrowIfNull(models);
        HeldOwner[] links = [.. models.Hold.Owners.Where(owner => owner.Name.Folder is not null && LanguageClassBridge.Applies(owner.Snapshot))];
        LetGoOfAllBut(links);
        if (models.Hold.Owners.FirstOrDefault(owner => owner.Name.Folder is null) is { } own && java is not null && LanguageClassBridge.Applies(own.Snapshot))
            Queue(ownClasses, own.Snapshot, java, forceOwn, (models.Hold, own), token, report, isReload);
        foreach (HeldOwner link in links)
        {
            BuildClasses? classes;
            lock (bridgeGate)
            {
                string folder = PathNames.Canonical(link.Snapshot.Root);
                if (!linkedClasses.TryGetValue(folder, out classes))
                {
                    if (closingClasses.IsCancellationRequested) return;
                    string? cache = cacheRoot is null ? null : Path.Combine(cacheRoot, "linked-classes", Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(folder)))[..16]);
                    // One of this folder that went is removed first.
                    linkedClasses[folder] = classes = new(cache, link) { Refresh = removing };
                }
                classes.Owner = link;
            }
            if (java is not null) Queue(classes, link.Snapshot, java, forceLinks, (models.Hold, link), token, report);
        }
    }

    private void Queue(BuildClasses of, WorkspaceSnapshot snapshot, JvmLanguageClient java, bool forceCompile, (WorkspaceHold All, HeldOwner Owner)? among, CancellationToken token, Action<Exception>? report,
        bool isReload = false)
    {
        TaskCompletionSource start = new(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (bridgeGate)
        {
            if (forceCompile) (of.ForceCompile, of.IsForSaved) = (true, of.IsForSaved || !isReload);
            // The refresh queued takes the latest snapshot and server asked for, whichever asked first.
            (of.Snapshot, of.Java, of.Among) = (snapshot, java, among);
            if (of.IsQueued) return;
            of.IsQueued = true;
            if (of.Owner is null) of.Open(BridgeBuild);
            CompileTurn? turn = null;
            if (of.Owner is not null)
            {
                turns.Add(turn = new() { IsReady = of.Refresh.IsCompleted });
                GiveTurns();
            }
            of.Refresh = RunAsync(of.Refresh, start.Task, turn);
        }
        start.SetResult();

        async Task RunAsync(Task previous, Task ready, CompileTurn? turn)
        {
            await ready.ConfigureAwait(false);
            try { await previous.ConfigureAwait(false); } catch (Exception) { /* reported by the earlier refresh */ }
            try { await RefreshInTurnAsync(turn).ConfigureAwait(false); }
            finally { LeaveLine(turn); }
        }

        async Task RefreshInTurnAsync(CompileTurn? turn)
        {
            WorkspaceSnapshot? Latest()
            {
                if (of.HasGone) throw new OperationCanceledException();
                WorkspaceImportSession? session;
                lock (bridgeGate)
                {
                    session = of.Among?.Owner.Session;
                    if (session is null) return of.Snapshot;
                }
                // Beside others it is the model there is, not the one asked for last: whoever comes with a newer one may be yet to come.
                return session.State.Current;
            }
            using CancellationTokenSource either = CancellationTokenSource.CreateLinkedTokenSource(token, of.Gone.Token);
            if (turn is not null)
            {
                lock (bridgeGate)
                {
                    turn.IsReady = true;
                    GiveTurns();
                }
                // One given up as it waits goes on to say below that nothing is queued.
                await turn.Came.Task.WaitAsync(either.Token).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
            bool compile, isOfReload, besideOthers;
            WorkspaceSnapshot latest;
            JvmLanguageClient server;
            LanguageClassBridge refreshing;
            lock (bridgeGate)
            {
                of.IsQueued = false;
                if (either.IsCancellationRequested) return;
                (compile, isOfReload) = (of.ForceCompile, !of.IsForSaved);
                (of.ForceCompile, of.IsForSaved) = (false, false);
                (latest, server, besideOthers) = (of.Snapshot!, of.Java!, of.Among is not null);
                refreshing = of.Open(BridgeBuild);
            }
            try { await refreshing.RefreshAsync(server, latest, cancel: either.Token, forceCompile: compile, now: Latest, beside: besideOthers, compiled: () => LeaveLine(turn), isReload: isOfReload).ConfigureAwait(false); }
            // Another model came as this one waited: the refresh asked for with it is of that.
            catch (TargetChangedException) { }
            catch (OperationCanceledException) { }
            catch (Exception) when (of.HasGone) { }
            catch (Exception error) when (!token.IsCancellationRequested)
            {
                // What a linked build's own tool wrote is in it.
                report?.Invoke(of.Owner is null ? error : new InvalidOperationException(string.Join(Environment.NewLine, error.Message.Split('\n').Select(line => Profiling.CommandLineSecrets.Redact(line)))));
            }
        }
    }

    /// <summary>Gives each free place to the first in line that waits for nothing else; under the gate.</summary>
    private void GiveTurns()
    {
        while (linksCompiling < MostLinksCompiling && turns.Find(turn => turn.IsReady) is { } next)
        {
            turns.Remove(next);
            next.HasPlace = true;
            linksCompiling++;
            next.Came.TrySetResult();
        }
    }

    /// <summary>A refresh that has compiled, or was given up, gives back its place, or leaves the line where it has none yet. Asked again it does nothing.</summary>
    private void LeaveLine(CompileTurn? turn)
    {
        if (turn is null) return;
        lock (bridgeGate)
        {
            turns.Remove(turn);
            if (turn.HasPlace) linksCompiling--;
            turn.HasPlace = false;
            GiveTurns();
        }
    }

    /// <summary>Lets go of the classes of every link but these: one taken away, or taken away and linked again since, as its import session says.</summary>
    private void LetGoOfAllBut(IReadOnlyList<HeldOwner> links)
    {
        List<BuildClasses> gone = [];
        lock (bridgeGate)
        {
            foreach ((string folder, BuildClasses classes) in linkedClasses.ToArray())
            {
                if (links.Any(link => ReferenceEquals(link.Session, classes.Owner!.Session))) continue;
                linkedClasses.Remove(folder);
                gone.Add(classes);
            }
            if (gone.Count == 0) return;
            removing = Task.WhenAll([removing, .. gone.Select(RemoveAsync)]);
        }
    }

    /// <summary>Stops what compiles of a link that went and, once the server reads its classes no more, deletes them.</summary>
    private async Task RemoveAsync(BuildClasses gone)
    {
        // Said at once, so that nothing of it starts any more; whoever listens is told later, not under the gate this is called with.
        Task stopping = gone.Gone.CancelAsync();
        await Task.Yield();
        await stopping.ConfigureAwait(false);
        try { await gone.Refresh.ConfigureAwait(false); } catch (Exception) { /* reported by the refresh */ }
        try
        {
            if (gone is { Java: { } java, Snapshot: { } snapshot }) await java.ForgetLanguageClassesAsync(snapshot.Root, closingClasses.Token).ConfigureAwait(false);
        }
        catch (Exception error) when (error is OperationCanceledException or ObjectDisposedException) { }
        gone.Close(isGone: true);
    }

    /// <summary>The refreshes under way, which an agent waits for before relying on the Java server's view.</summary>
    public Task KotlinRefresh
    {
        get { lock (bridgeGate) return linkedClasses.Count == 0 && removing.IsCompleted ? ownClasses.Refresh : Task.WhenAll([ownClasses.Refresh, removing, .. linkedClasses.Values.Select(classes => classes.Refresh)]); }
    }

    /// <summary>Forgets the bridge's queue, as a workspace change does.</summary>
    public void ResetKotlinBridge()
    {
        lock (bridgeGate)
        {
            foreach (BuildClasses classes in linkedClasses.Values.Append(ownClasses)) (classes.IsQueued, classes.ForceCompile) = (false, false);
        }
    }

    /// <summary>Ends the refreshes. What was compiled of a link stays for the next time the folder is opened.</summary>
    private async Task CloseClassesAsync()
    {
        BuildClasses[] links;
        Task pending, removed;
        lock (bridgeGate)
        {
            closingClasses.Cancel();
            links = [.. linkedClasses.Values];
            linkedClasses.Clear();
            (pending, removed) = (ownClasses.Refresh, removing);
        }
        ownClasses.Bridge?.Dispose();
        foreach (BuildClasses link in links) await link.Gone.CancelAsync().ConfigureAwait(false);
        try { await pending.ConfigureAwait(false); } catch (Exception) { /* its caller reported it */ }
        foreach (BuildClasses link in links)
        {
            try { await link.Refresh.ConfigureAwait(false); } catch (Exception) { /* its caller reported it */ }
            link.Close(isGone: false);
        }
        await removed.ConfigureAwait(false);
    }
}
