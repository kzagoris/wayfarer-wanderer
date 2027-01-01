using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Passenger.Core;
using WayfarerWanderer.Jvm;
using Asked = WayfarerWanderer.Tests.LinkedWorkspaceTests.Asked;
using Steered = WayfarerWanderer.Tests.LinkedWorkspaceTests.Steered;

namespace WayfarerWanderer.Tests;

/// <summary>What trust taken back does to the builds linked in a folder.</summary>
public sealed partial class ProjectTrustTests
{
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(30) * TestRun.TimeScale;
    private static readonly FieldInfo Trusted = typeof(WorkspaceTrust).GetField("folders", BindingFlags.Static | BindingFlags.NonPublic)!;

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    /// <summary>Every folder trusted but those asked about, as in a process nobody is asked in: there alone a folder in a trusted one can be
    /// trusted no more by itself. The trust there was is put back.</summary>
    internal sealed class Everything : IDisposable
    {
        private readonly object before = Trusted.GetValue(null)!;

        public Everything() => WorkspaceTrust.TrustEverything();

        public void Dispose() => Trusted.SetValue(null, before);
    }

    private static string[] LinkCaches(string state) => [.. Directory.EnumerateFiles(state, LinkedImports.CachePrefix + "*").Order(StringComparer.Ordinal)];

    /// <summary>Trust in the whole folder, or in the link's alone, is taken back at each moment of the link's import, and given back or not:
    /// what it was asked for never lands. Every other owner goes on, and with no trust taken back the link lands.</summary>
    [Theory]
    [InlineData("never", false, false)]
    [InlineData("before", false, false)]
    [InlineData("before", false, true)]
    [InlineData("before", true, false)]
    [InlineData("before", true, true)]
    [InlineData("waiting", false, false)]
    [InlineData("waiting", false, true)]
    [InlineData("waiting", true, false)]
    [InlineData("waiting", true, true)]
    [InlineData("evaluating", false, false)]
    [InlineData("evaluating", false, true)]
    [InlineData("evaluating", true, false)]
    [InlineData("evaluating", true, true)]
    [InlineData("merging", false, false)]
    [InlineData("merging", false, true)]
    [InlineData("merging", true, false)]
    [InlineData("merging", true, true)]
    [InlineData("writing", false, false)]
    [InlineData("writing", false, true)]
    [InlineData("writing", true, false)]
    [InlineData("writing", true, true)]
    public async Task ALinkWhoseTrustIsTakenBackNeverLands(string moment, bool whole, bool back)
    {
        string root = PathNames.Canonical(TestFolders.Create("trust-links-")), state = TestFolders.Create("trust-links-state-");
        string healthy = PathNames.Canonical(TestFolders.Create("trust-healthy-")), healthyState = TestFolders.Create("trust-healthy-state-");
        string a = Path.Combine(root, "a"), b = Path.Combine(root, "b");
        foreach (string folder in new[] { root, a, b, healthy })
        {
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "pom.xml"), "<project/>");
        }
        using Everything everything = new();
        Steered steered = new(), elsewhere = new();
        ConcurrentQueue<BuildInputWatcher> watchers = [];
        ConcurrentQueue<LinkedWorkspace> changes = [];
        List<LinkedImports> opened = [];
        IDisposable? asking = null;

        LinkedImports Imports(string folder, string kept, Steered by)
        {
            LinkedImports made = new(folder, () => new LinkedWorkspaceTests.Asking(by), Path.Combine(kept, WorkspaceModelCache.FileName), TimeSpan.FromMilliseconds(1));
            opened.Add(made);
            return made;
        }

        async Task<Asked> NextAsync(string folder)
        {
            Asked asked = await steered.NextAsync();
            Assert.Equal(folder, LinkAdmission.Folder(asked.Root), PathNames.Comparer);
            return asked;
        }

        static WorkspaceSlice? At(LinkedImports imports, string folder) => imports.View.Slices.SingleOrDefault(slice => PathNames.Same(slice.Root, folder));

        void Take()
        {
            asking = WorkspaceTrust.Ask(whole ? root : a);
            if (back) asking.Dispose();
        }

        try
        {
            LinkedImports other = Imports(healthy, healthyState, elsewhere);
            Task<WorkspaceSnapshot?> otherOpening = other.OpenAsync(Cancel);
            Asked otherAsked = await elsewhere.NextAsync();
            otherAsked.Answer(LinkedWorkspaceTests.Answer(otherAsked));
            WorkspaceSnapshot standing = (await otherOpening)!;

            // Kept, all but a's: as the folder is opened again a alone is evaluated.
            LinkedImports first = Imports(root, state, steered);
            Task<WorkspaceSnapshot?> firstOpening = first.OpenAsync(Cancel);
            Asked asked = await NextAsync(root);
            asked.Answer(LinkedWorkspaceTests.Answer(asked));
            await firstOpening;
            string[] keptOfB = [];
            foreach (string link in new[] { b, a })
            {
                Assert.Null((await first.LinkAsync(link, null, Cancel)).Refusal);
                asked = await NextAsync(link);
                asked.Answer(LinkedWorkspaceTests.Answer(asked));
                await Wait.UntilAsync(() => LinkCaches(state).Length == keptOfB.Length + 1 && At(first, link)?.Snapshot is not null);
                if (link == b) keptOfB = LinkCaches(state);
            }
            await first.DisposeAsync();
            foreach (string file in LinkCaches(state).Except(keptOfB)) File.Delete(file);
            if (moment == "waiting") File.WriteAllText(Path.Combine(root, "pom.xml"), "<project></project>");

            LinkedImports imports = Imports(root, state, steered);
            using ManualResetEventSlim write = new(moment is not "merging");
            // Taken as soon as one is about to, took once it did: what is done next is done to a folder whose trust is gone.
            int sessions = 0, taken = 0, took = 0;
            void TakeOnce()
            {
                if (Interlocked.Exchange(ref taken, 1) != 0) return;
                Take();
                Volatile.Write(ref took, 1);
            }
            imports.Made = session =>
            {
                Interlocked.Increment(ref sessions);
                session.Watching = watchers.Enqueue;
                session.Replacing = model =>
                {
                    if (!PathNames.Same(model.Root, a)) return;
                    if (moment == "writing") TakeOnce();
                    write.Wait(Soon);
                };
            };
            imports.Merging = place =>
            {
                if (moment != "merging" || imports.Links.Count < 2 || place != 2 || Volatile.Read(ref taken) != 0) return;
                TakeOnce();
                write.Set();
            };
            imports.Changed += changes.Enqueue;

            if (moment == "before") asking = WorkspaceTrust.Ask(whole ? root : a);
            Task<WorkspaceSnapshot?> opening = imports.OpenAsync(Cancel);
            WorkspaceSnapshot? ofB = null;
            if (moment == "before" && whole)
            {
                await Assert.ThrowsAsync<UntrustedFolderException>(() => opening);
            }
            else
            {
                await Wait.UntilAsync(() => At(imports, b)?.Snapshot is not null);
                ofB = At(imports, b)!.Snapshot;
            }
            Asked? late = null;
            switch (moment)
            {
                case "before":
                    if (!whole) await Wait.UntilAsync(() => At(imports, a)?.Health.State == SliceState.Untrusted);
                    if (back) asking!.Dispose();
                    break;
                case "waiting":
                    Asked own = await NextAsync(root);
                    await Wait.UntilAsync(() => Volatile.Read(ref sessions) == 2 && imports.Links.Count == 2);
                    Take();
                    if (whole) Assert.True(own.Stopped.IsCancellationRequested);
                    own.Answer(LinkedWorkspaceTests.Answer(own));
                    await Task.WhenAny(opening).WaitAsync(Soon, Cancel);
                    break;
                default:
                    late = await NextAsync(a);
                    if (moment == "evaluating")
                    {
                        Take();
                        Assert.True(late.Stopped.IsCancellationRequested);
                    }
                    late.Answer(LinkedWorkspaceTests.Answer(late, "late"));
                    if (moment is "merging" or "writing") await Wait.UntilAsync(() => Volatile.Read(ref took) == 1);
                    break;
            }

            if (moment != "never")
            {
                // The window opens a folder again that it is told is trusted again; a link alone comes back unasked.
                if (whole && back)
                {
                    Assert.False(steered.IsAsked);
                    Task<WorkspaceSnapshot?> again = imports.OpenAsync(Cancel);
                    // It has a model already, which may be older than its files by now, so none is restored.
                    if (moment != "before")
                    {
                        Asked own = await NextAsync(root);
                        own.Answer(LinkedWorkspaceTests.Answer(own));
                    }
                    Assert.NotNull(await again.WaitAsync(Soon, Cancel));
                }
                if (back)
                {
                    Asked fresh = await NextAsync(a);
                    Assert.DoesNotContain(changes, view => view.At(2)?.Snapshot is not null && moment != "writing");
                    Assert.Null(At(imports, a)?.Snapshot);
                    Assert.Empty(LinkCaches(state).Except(keptOfB));
                    fresh.Answer(LinkedWorkspaceTests.Answer(fresh, "fresh"));
                }
            }
            if (moment == "never" || back)
            {
                await Wait.UntilAsync(() => At(imports, a) is { Snapshot: not null, Health.State: SliceState.Current } && LinkCaches(state).Length == 2 && At(imports, b)?.Snapshot is not null);
                Assert.Equal([moment == "never" ? "late" : "fresh"], At(imports, a)!.Snapshot!.Modules[0].Tasks);
                await Wait.UntilAsync(() => watchers.Count(watcher => !watcher.IsDisposed) == 2);
            }
            else
            {
                await Wait.UntilAsync(() => watchers.Count(watcher => !watcher.IsDisposed) == (whole ? 0 : 1));
                if (!(moment == "before" && whole)) await Wait.UntilAsync(() => At(imports, a)?.Health.State == SliceState.Untrusted);
                Assert.Null(At(imports, a)?.Snapshot);
                Assert.Empty(LinkCaches(state).Except(keptOfB));
                Assert.False(steered.IsAsked);
                if (moment != "writing") Assert.DoesNotContain(changes, view => view.At(2)?.Snapshot is not null);
                if (whole) Assert.DoesNotContain(imports.View.Slices, slice => slice.Snapshot is not null);
            }

            // The others have the very models they had, and can be imported again.
            Assert.Same(standing, other.View.At(LinkedWorkspace.OwnPlace)!.Snapshot);
            Task<WorkspaceSnapshot?> reimported = other.ImportAsync(Cancel);
            otherAsked = await elsewhere.NextAsync();
            otherAsked.Answer(LinkedWorkspaceTests.Answer(otherAsked, "again"));
            Assert.Equal(["again"], (await reimported)!.Modules[0].Tasks);
            if (!whole)
            {
                Assert.Same(ofB, At(imports, b)!.Snapshot);
                Task reloading = imports.ReloadAsync(imports.Links[0], Cancel);
                asked = await NextAsync(b);
                asked.Answer(LinkedWorkspaceTests.Answer(asked, "again"));
                await reloading.WaitAsync(Soon, Cancel);
                Assert.Equal(["again"], At(imports, b)!.Snapshot!.Modules[0].Tasks);
            }
            Assert.Equal(1, steered.MostOwners);
        }
        finally
        {
            asking?.Dispose();
            foreach (LinkedImports one in opened) await one.DisposeAsync();
            foreach (string folder in new[] { root, state, healthy, healthyState }) TestFolders.Delete(folder);
        }
    }

    /// <summary>One thread takes trust back and another gives it again before anybody has heard of either: both are held at that point. An import's late answer does not land then, nor is
    /// a model kept that had. Once they are heard, the link is read again by a session of its own; the link beside it, or an unrelated change, loses nothing.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task TrustGivenAgainBeforeAnyoneHeardOfItsLossIsLostAllTheSame(bool whole, bool landed)
    {
        string root = PathNames.Canonical(TestFolders.Create("trust-quick-")), state = TestFolders.Create("trust-quick-state-");
        string a = Path.Combine(root, "a"), b = Path.Combine(root, "b");
        foreach (string folder in new[] { root, a, b })
        {
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "pom.xml"), "<project/>");
        }
        using Everything everything = new();
        using ManualResetEventSlim heard = new(true);
        int held = 0;
        // Before those of the imports, which are told in the order they asked to be.
        EventHandler hold = (_, _) =>
        {
            if (heard.IsSet) return;
            Interlocked.Increment(ref held);
            heard.Wait(Soon);
        };
        WorkspaceTrust.Changed += hold;
        Steered steered = new();
        ConcurrentQueue<LinkedWorkspace> changes = [];
        LinkedImports imports = new(root, () => new LinkedWorkspaceTests.Asking(steered), Path.Combine(state, WorkspaceModelCache.FileName), TimeSpan.FromMilliseconds(1));
        imports.Changed += changes.Enqueue;
        Task[] threads = [];
        try
        {
            Task<WorkspaceSnapshot?> opening = imports.OpenAsync(Cancel);
            Asked asked = await steered.NextAsync();
            asked.Answer(LinkedWorkspaceTests.Answer(asked));
            WorkspaceSnapshot own = (await opening)!;
            foreach (string link in new[] { b, a })
            {
                Assert.Null((await imports.LinkAsync(link, null, Cancel)).Refusal);
                asked = await steered.NextAsync();
                if (link == a && !landed) break;
                asked.Answer(LinkedWorkspaceTests.Answer(asked));
                await Wait.UntilAsync(() => imports.View.Slices.Any(slice => PathNames.Same(slice.Root, link) && slice.Snapshot is not null));
            }
            await Wait.UntilAsync(() => LinkCaches(state).Length == (landed ? 2 : 1));
            WorkspaceSnapshot? old = imports.View.At(2)?.Snapshot, ofB = imports.View.At(1)!.Snapshot;
            Assert.Equal(landed, old is not null);

            string lost = whole ? root : a;
            heard.Reset();
            // Threads of their own, as each is kept.
            Task taking = OnAThread(() => WorkspaceTrust.Ask(lost));
            await Wait.UntilAsync(() => Volatile.Read(ref held) == 1);
            Assert.False(WorkspaceTrust.Trusts(lost));
            Task giving = OnAThread(() => WorkspaceTrust.Trust(lost));
            threads = [taking, giving];
            await Wait.UntilAsync(() => Volatile.Read(ref held) == 2);
            Assert.True(WorkspaceTrust.Trusts(lost));
            if (!landed)
            {
                asked.Answer(LinkedWorkspaceTests.Answer(asked, "late"));
                await Wait.UntilAsync(() => imports.View.At(2) is not null);
                Assert.Equal((SliceState.Untrusted, null), (imports.View.At(2)!.Health.State, imports.View.At(2)!.Snapshot));
                Assert.Single(LinkCaches(state));
            }
            heard.Set();
            await Task.WhenAll(threads).WaitAsync(Soon, Cancel);

            if (!landed)
            {
                asked = await steered.NextAsync();
                // What is kept of b stands, where that went too.
                Assert.Equal(a, LinkAdmission.Folder(asked.Root), PathNames.Comparer);
                asked.Answer(LinkedWorkspaceTests.Answer(asked, "fresh"));
            }
            await Wait.UntilAsync(() => imports.View.At(2) is { Snapshot: { } now, Health.State: SliceState.Current } && !ReferenceEquals(now, old) && imports.View.At(1)?.Snapshot is not null);
            Assert.Equal([landed ? "one" : "fresh"], imports.View.At(2)!.Snapshot!.Tasks);
            Assert.Equal(!whole, ReferenceEquals(ofB, imports.View.At(1)!.Snapshot));
            Assert.DoesNotContain(changes, view => view.At(2)?.Snapshot?.Tasks.Contains("late") == true);
            Assert.Same(own, imports.Snapshot);

            // Trust that changes elsewhere is nothing to it.
            WorkspaceSnapshot after = imports.View.At(2)!.Snapshot!;
            WorkspaceTrust.Ask(state).Dispose();
            Assert.Same(after, imports.View.At(2)!.Snapshot);
            Assert.False(steered.IsAsked);
        }
        finally
        {
            heard.Set();
            await Task.WhenAll(threads).WaitAsync(Soon, CancellationToken.None);
            WorkspaceTrust.Changed -= hold;
            await imports.DisposeAsync();
            foreach (string folder in new[] { root, state }) TestFolders.Delete(folder);
        }

        static Task OnAThread(Action does) => Task.Factory.StartNew(does, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    /// <summary>Trust is taken back within a lock that what hears of the link waits for: whoever takes it back is not kept waiting, whether the link's
    /// evaluation is about to begin or goes on. One that goes on is cancelled, and a close waits for it to end, so it ends here as it is.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TrustIsTakenBackWithinALockThatTheLinksLogWaitsFor(bool evaluating)
    {
        string root = PathNames.Canonical(TestFolders.Create("trust-lock-")), state = TestFolders.Create("trust-lock-state-"), a = Path.Combine(root, "a");
        foreach (string folder in new[] { root, a })
        {
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "pom.xml"), "<project/>");
        }
        WorkspaceTrust.Trust(root);
        Steered steered = new();
        object held = new();
        using ManualResetEventSlim holding = new(), saying = new(), entered = new(), taken = new();
        LinkedImports imports = new(root, () => new LinkedWorkspaceTests.Asking(steered), Path.Combine(state, WorkspaceModelCache.FileName));
        if (!evaluating)
        {
            // Heard after the line is said and before the evaluation is asked for.
            imports.Made = made => made.Started += _ => taken.Wait(Soon);
        }
        try
        {
            Task<WorkspaceSnapshot?> opening = imports.OpenAsync(Cancel);
            Asked asked = await steered.NextAsync();
            asked.Answer(LinkedWorkspaceTests.Answer(asked));
            await opening;
            imports.Said += _ =>
            {
                saying.Set();
                lock (held) entered.Set();
            };
            Task taking = Task.Factory.StartNew(() =>
            {
                lock (held)
                {
                    holding.Set();
                    Assert.True(saying.Wait(Soon));
                    if (evaluating) Assert.True(SpinWait.SpinUntil(() => steered.IsAsked, Soon));
                    WorkspaceTrust.TakeBack(root);
                    Assert.False(entered.IsSet);
                    taken.Set();
                }
            }, Cancel, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            // Its thread may begin late: a line said before it has the lock would be let through.
            Assert.True(holding.Wait(Soon, Cancel));
            Assert.Null((await imports.LinkAsync(a, null, Cancel)).Refusal);
            await taking.WaitAsync(Soon, Cancel);
            if (evaluating)
            {
                asked = await steered.NextAsync();
                await Wait.UntilAsync(() => asked.Stopped.IsCancellationRequested);
                asked.Fail(new OperationCanceledException(asked.Stopped));
            }
            Assert.True(entered.Wait(Soon, Cancel));
            await Wait.UntilAsync(() => imports.View.At(1)?.Health.State == SliceState.Untrusted);
            Assert.False(steered.IsAsked);
        }
        finally
        {
            taken.Set();
            await imports.DisposeAsync().AsTask().WaitAsync(Soon, Cancel);
            WorkspaceTrust.TakeBack(root);
            TestFolders.Delete(root);
            TestFolders.Delete(state);
        }
    }

    /// <summary>With a link in the folder an evaluation whose host was ended for a folder trusted no more is asked for again, a few times at
    /// most, and never for a folder that is not trusted itself. Where the host crashed it is asked for once more, and has failed where that one ends too.
    /// Without a link each end is a failure, as it was before builds could be linked.</summary>
    [Theory]
    [InlineData(true, 2, true, false, 3, ImportOutcome.Succeeded)]
    [InlineData(true, 100, true, false, 4, ImportOutcome.Failed)]
    [InlineData(true, 1, false, false, 2, ImportOutcome.Succeeded)]
    [InlineData(true, 100, false, false, 2, ImportOutcome.Failed)]
    [InlineData(false, 1, false, false, 1, ImportOutcome.Failed)]
    [InlineData(true, 1, true, true, 1, ImportOutcome.Cancelled)]
    [InlineData(false, 1, true, false, 1, ImportOutcome.Failed)]
    [InlineData(false, 0, true, false, 1, ImportOutcome.Succeeded)]
    public async Task AnEvaluationIsAskedForAgainWhereItsHostWasEndedForAnother(bool linked, int ends, bool forTrust, bool ofItsOwn, int expected, ImportOutcome outcome)
    {
        string root = PathNames.Canonical(TestFolders.Create("trust-host-")), state = TestFolders.Create("trust-host-state-"), a = Path.Combine(root, "a");
        Directory.CreateDirectory(a);
        foreach (string folder in new[] { root, a }) File.WriteAllText(Path.Combine(folder, "pom.xml"), "<project/>");
        WorkspaceTrust.Trust(root);
        ConcurrentQueue<ImportEnding> ended = [];
        Ending importer = new(ends, () =>
        {
            if (ofItsOwn) WorkspaceTrust.TakeBack(root);
            return ofItsOwn ? new OperationCanceledException() : new ProjectHostFailed("The JVM project host was ended.", hostEnded: true, trustEnded: forTrust);
        });
        // The first made is the opened folder's; the link's answers at once.
        int made = 0;
        LinkedImports imports = new(root, () => made++ == 0 ? importer : new Ending(0, () => new InvalidOperationException()), Path.Combine(state, WorkspaceModelCache.FileName));
        imports.Own.Ended += ended.Enqueue;
        try
        {
            if (linked)
            {
                Assert.Null((await imports.LinkAsync(a, null, Cancel)).Refusal);
                await Wait.UntilAsync(() => imports.View.At(1)?.Snapshot is not null);
            }
            await Task.WhenAny(imports.OpenAsync(Cancel)).WaitAsync(Soon, Cancel);
            Assert.Equal(expected, importer.Asks);
            Assert.Equal(outcome, Assert.Single(ended).Outcome);
            Assert.Equal(outcome == ImportOutcome.Succeeded, imports.Snapshot is not null);
        }
        finally
        {
            await imports.DisposeAsync();
            WorkspaceTrust.TakeBack(root);
            TestFolders.Delete(root);
            TestFolders.Delete(state);
        }
    }

    private sealed class Ending(int ends, Func<Exception> end) : IWorkspaceImporter
    {
        public int Asks { get; private set; }

        public Task<WorkspaceCandidate> EvaluateAsync(string workspaceRoot, long generation, CancellationToken cancellationToken) =>
            ++Asks <= ends ? Task.FromException<WorkspaceCandidate>(end()) : Task.FromResult(LinkedWorkspaceTests.Answer(new(workspaceRoot, generation, cancellationToken)));
    }

    /// <summary>A link is read by the trust there is, and gives none: not as it is linked, restored or taken away.</summary>
    [Fact]
    public async Task ALinkGivesNoTrust()
    {
        string root = PathNames.Canonical(TestFolders.Create("trust-same-")), state = TestFolders.Create("trust-same-state-"), a = Path.Combine(root, "a");
        foreach (string folder in new[] { root, a })
        {
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "pom.xml"), "<project/>");
        }
        WorkspaceTrust.Trust(root);
        object lender = new();
        WorkspaceTrust.Lend(lender, root, [state]);
        object before = Trusted.GetValue(null)!;
        Steered steered = new();
        LinkedImports Imports() => new(root, () => new LinkedWorkspaceTests.Asking(steered), Path.Combine(state, WorkspaceModelCache.FileName));
        LinkedImports imports = Imports();
        try
        {
            Task<WorkspaceSnapshot?> opening = imports.OpenAsync(Cancel);
            Asked asked = await steered.NextAsync();
            asked.Answer(LinkedWorkspaceTests.Answer(asked));
            await opening;
            Assert.Null((await imports.LinkAsync(a, null, Cancel)).Refusal);
            asked = await steered.NextAsync();
            asked.Answer(LinkedWorkspaceTests.Answer(asked));
            await Wait.UntilAsync(() => LinkCaches(state).Length == 1);
            Assert.Same(before, Trusted.GetValue(null));
            await imports.DisposeAsync();
            imports = Imports();
            await imports.OpenAsync(Cancel);
            await Wait.UntilAsync(() => imports.View.At(1)?.Snapshot is not null);
            Assert.Same(before, Trusted.GetValue(null));
            Assert.Null(await imports.UnlinkAsync(Assert.Single(imports.Links), Cancel));
            Assert.Same(before, Trusted.GetValue(null));
            WorkspaceTrust.Trust(state);
            Assert.NotSame(before, Trusted.GetValue(null));
        }
        finally
        {
            await imports.DisposeAsync();
            WorkspaceTrust.Lend(lender, root, []);
            WorkspaceTrust.TakeBack(state);
            WorkspaceTrust.TakeBack(root);
            TestFolders.Delete(root);
            TestFolders.Delete(state);
        }
    }

    /// <summary>Whatever executes takes the model it is given, and the window comes by the opened folder's alone, or by that of the build a selection
    /// names (<see cref="SelectedBuild"/>): of the imports it sees four members that lead to the opened folder's model and four to a selected build's. A new entry point or a new way to a model is to be added here,
    /// and looked at.</summary>
    [Fact]
    public void WhatExecutesIsGivenTheModelOfTheBuildThatWasChosen()
    {
        Assembly jvm = typeof(LinkedImports).Assembly;
        Assert.Equal(["WayfarerWanderer.Tests"], jvm.GetCustomAttributes<InternalsVisibleToAttribute>().Select(seen => seen.AssemblyName));
        Assert.All(new[] { typeof(LinkedWorkspace), typeof(WorkspaceSlice) }, type => Assert.False(type.IsVisible));
        // HaveInputsChanged takes a model, and answers no more than yes or no.
        Assert.Equal(["BuildOfFile", "Builds", "HaveInputsChanged", "ImportAsync", "OpenAsync", "Own", "Selected", "SelectedAsync", "Snapshot"], typeof(LinkedImports).GetMembers(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.DeclaredOnly)
            .Where(member => member switch
            {
                PropertyInfo property => Leads(property.PropertyType),
                MethodInfo { IsSpecialName: false } method => Leads(method.ReturnType) || method.GetParameters().Any(parameter => Leads(parameter.ParameterType)),
                EventInfo told => Leads(told.EventHandlerType!),
                _ => false,
            }).Select(member => member.Name).Order(StringComparer.Ordinal));
        Assert.DoesNotContain(typeof(SelectionOwners).GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.DeclaredOnly), method => Leads(method.ReturnType) || method.GetParameters().Any(parameter => parameter.IsOut));
        Assert.Equal(["ProjectSession.cs"], Naming("WayfarerWanderer.App", @"\b(LinkedImports|LinkedWorkspace|WorkspaceSlice|ProjectHostImporter|WorkspaceImportSession|WorkspaceModelCache)\b"));
        // The one way to a linked build's model: whoever has it looks again by it just before a process starts.
        Assert.Equal(["EditorWindow.AgentBuild.cs", "EditorWindow.AgentCode.cs", "EditorWindow.BuildMenu.cs", "EditorWindow.Builds.cs", "EditorWindow.Compose.cs", "EditorWindow.ConsoleLinks.cs", "EditorWindow.Debug.cs", "EditorWindow.Explorer.cs", "EditorWindow.FileOwners.cs", "EditorWindow.GeneratedSources.cs", "EditorWindow.GradleRuns.cs", "EditorWindow.HotReload.cs", "EditorWindow.Jdks.cs", "EditorWindow.LaunchJdks.cs", "EditorWindow.LinkedBuildCommands.cs",
            "EditorWindow.Profiler.cs", "EditorWindow.RunAnything.cs", "EditorWindow.RunConsole.cs", "EditorWindow.Tests.cs", "EditorWindow.Toolbar.cs", "ProgramRun.cs", "ProjectSession.Debug.cs", "ProjectSession.HotReload.cs", "ProjectSession.LinkedWork.cs", "ProjectSession.Profiler.cs", "ProjectSession.Runs.cs", "ProjectSession.Steps.cs", "ProjectSession.Tests.cs", "ProjectSession.cs", "WayfarerTools.Build.cs", "WayfarerTools.Project.cs", "WayfarerTools.cs"], Naming("WayfarerWanderer.App", @"\b(SelectedBuild|WorkSelection)\b"));
        // JvmTarget chooses among kept configurations by it, SelectionOwners says whose a selection is, OwnerName what an owner is called, and KotlinModelRoute whether the server is given a model: none starts anything, nor gives the window a model.
        Assert.Equal(["ImportTurns.cs", "JvmTarget.cs", "KotlinModelRoute.cs", "LinkedImports.cs", "LinkedWorkspace.cs", "OwnerName.cs", "SelectedBuild.cs", "SelectionOwners.cs"], Naming("WayfarerWanderer.Jvm", @"\b(LinkedWorkspace|WorkspaceSlice|TurnedImporter)\b"));

        string[] entries = [.. jvm.GetTypes().Where(type => !type.IsDefined(typeof(CompilerGeneratedAttribute), false))
            .SelectMany(type => type.GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
                .Where(method => !method.IsPrivate && !method.Name.Contains('<', StringComparison.Ordinal) && IsWaitedFor(method.ReturnType)
                    && method.GetParameters().Any(parameter => Holds(parameter.ParameterType, []))).Select(method => $"{type.Name}.{method.Name}"))
            .Distinct().Order(StringComparer.Ordinal)];
        Same(Entries, entries);

        static bool IsWaitedFor(Type type) => typeof(Task).IsAssignableFrom(type) || type == typeof(ValueTask) || type.IsGenericType && type.GetGenericTypeDefinition() == typeof(ValueTask<>);

        // A model, or what has one in it at any depth.
        static bool Holds(Type type, HashSet<Type> seen) => type == typeof(WorkspaceSnapshot) || type.HasElementType && Holds(type.GetElementType()!, seen)
            || type.IsGenericType && type.GetGenericArguments().Any(argument => Holds(argument, seen))
            || type.Assembly == typeof(WorkspaceSnapshot).Assembly && seen.Add(type) && type.GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).Any(property => Holds(property.PropertyType, seen));

        static bool Leads(Type type) => type == typeof(WorkspaceSnapshot) || type == typeof(WorkspaceImportSession) || type == typeof(LinkedWorkspace) || type == typeof(WorkspaceSlice) || type == typeof(SelectedBuild)
            || type.IsGenericType && type.GetGenericArguments().Any(Leads);

        static string[] Naming(string project, string what) => [.. Directory.EnumerateFiles(Path.Combine(Repo.Root, "src", project), "*.cs", SearchOption.AllDirectories)
            .Where(file => !Regex.IsMatch(Path.GetRelativePath(Repo.Root, file), @"[\\/](obj|bin)[\\/]") && File.ReadLines(file).Any(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal) && Regex.IsMatch(line, what)))
            .Select(file => Path.GetFileName(file)).Order(StringComparer.Ordinal)];
    }

    /// <summary>Every method that starts a program or asks a host to run something, whatever it takes and answers, and whether it waits or not: a folder, a selector and a model within
    /// something else are seen as well as a model, and so is a shell of the terminal. A new one is to be added here, and looked at: what it runs of a folder is run
    /// where that is trusted, and of the opened folder alone. Git is left out, which goes by the repository and reads no model.</summary>
    [Fact]
    public void WhatStartsAProgramIsKnown()
    {
        Assembly jvm = typeof(LinkedImports).Assembly, app = typeof(WayfarerWanderer.App.ProjectSession).Assembly;
        string[] starts = ProgramStarts.In([jvm, app],
            [.. app.GetReferencedAssemblies().Where(name => name.Name!.StartsWith("Passenger", StringComparison.Ordinal) && name.Name != "Passenger.Vcs").Select(Assembly.Load)],
            ["Passenger.Terminal.PseudoTerminal.StartAsync", "WayfarerWanderer.App.Shell.Terminal.TerminalPanel.NewSessionAsync", "WayfarerWanderer.App.Shell.Terminal.TerminalPanel.AgentShellAsync",
            "WayfarerWanderer.App.Shell.Terminal.TerminalPanel.RunAsync",
            .. new[] { "CheckedStart.Async", "ProjectHosts.ForAsync", "JvmProjectHost.RequestAsync", "IChildProcessRunner.RunAsync", "ChildProcessRunner.RunAsync", "IDapTransportFactory.StartAsync", "IJvmProgramHost.StartAsync" }.Select(name => "WayfarerWanderer.Jvm." + name)]);
        Same(Starts, starts);
    }

    private static void Same(string[] known, string[] found) => Assert.True(known.SequenceEqual(found), $"New:\n{string.Join('\n', found.Except(known))}\n\nGone:\n{string.Join('\n', known.Except(found))}");

    private static readonly string[] Starts =
    [
        "App.Agents.AgentConnector.RunAsync",
        "App.EditorWindow.NewTerminalSessionAsync",
        "App.EditorWindow.OpenTerminalAt",
        "App.EditorWindow.RunInTerminalAsync",
        "App.EditorWindow.StartDockerDesktop",
        "App.Mcp.InstalledApp.StartAsync",
        "App.Mcp.McpProxy.LaunchAsync",
        "App.Mcp.WayfarerTools.AgentShellAsync",
        "App.Mcp.WorktreeWayfarers.StartAsync",
        "App.Previews.PreviewProcess`1.Start",
        "App.ProgramConsole.ConsoleProgram.Adopted",
        "App.ProgramConsole.StartHereAsync",
        "App.ProjectSession.FollowProfiledAsync",
        "App.ProjectSession.HotReloadAsync",
        "App.ProjectSession.HotRunAsync",
        "App.Shell.Containers.ComposeCheck.Offline",
        "App.Shell.Containers.ContainerEngine.ReadEventsAsync",
        "App.Shell.Containers.ContainerEngine.RunAsync",
        "App.Shell.Containers.ContainerEngine.RunForAsync",
        "App.Shell.Containers.ContainerFilesPane.CopyAsync",
        "App.Shell.Containers.ContainerLogPane.Following.RunAsync",
        "App.Shell.Containers.ContainerStatsPane.StreamAsync",
        "App.Shell.Containers.DockerfileCheck.CheckAsync",
        // DB Deck's: programs the person's own AWS and ssh configuration name, in their home, never a folder's.
        "App.Shell.Database.AwsProfiles.ProcessAsync",
        "App.Shell.Database.SshFiles.Succeeds",
        "App.Shell.Database.SshTunnels.ProxyBridge..ctor",
        "App.Shell.FileManager.Show",
        "App.Shell.ScreenReaders.ReadLinuxAsync",
        "App.Shell.Sounds.PlayAsync",
        "App.Shell.SystemContrast.ReadGnomeAsync",
        "App.Shell.Terminal.TerminalPanel.AgentShellAsync",
        "App.Shell.Terminal.TerminalPanel.ComeBack",
        "App.Shell.Terminal.TerminalPanel.ComeShown",
        "App.Shell.Terminal.TerminalPanel.NewSessionAsync",
        "App.Shell.Terminal.TerminalPanel.RunAsync",
        "App.Shell.Vcs.SigningKeys.OutputAsync",
        "App.Shell.Welcome.LinuxRecentlyUsed.DesktopKeepingAsync",
        "App.Shell.Welcome.RecentShortcuts.StartAnother",
        "App.Updates.AppImageUpdater.Launch",
        "App.Updates.DiskImageUpdater.HeldAsync",
        "App.Updates.DiskImageUpdater.LetGoAsync",
        "App.Updates.DiskImageUpdater.Open",
        "App.Updates.DiskImageUpdater.RunAsync",
        "App.Updates.LinuxUpdater.Launch",
        "App.Updates.UpdateHandOff.Start",
        "App.Updates.Updater.ToolAsync",
        "App.Updates.VelopackUpdater.StartAgain",
        "Jvm.CheckedStart.Async",
        "Jvm.ChildProcessRunner.RunAsync",
        // JaCoCo's report tool, which is Wayfarer's own, after a run of the tests that needed trust.
        "Jvm.Coverage.JvmCoverage.ReadAsync",
        "Jvm.DebugAdapterTransportFactory.StartAsync",
        "Jvm.HelperFolders.Own",
        "Jvm.IChildProcessRunner.RunAsync",
        "Jvm.IDapTransportFactory.StartAsync",
        "Jvm.IJvmProgramHost.StartAsync",
        "Jvm.IdeaJvmBuildAdapter.CompileModuleAsync",
        "Jvm.JdkScanner.Ask",
        "Jvm.JdtlsKotlinBundle.EnsureAsync",
        "Jvm.JvmBuildAdapter.RunAsync",
        "Jvm.JvmDebugSession.ConnectAsync",
        "Jvm.JvmDebugSession.StartAsync",
        "Jvm.JvmLanguageClient.StartAsync",
        "Jvm.JvmLaunch.RunAsync",
        "Jvm.JvmProjectHost.RequestAsync",
        "Jvm.JvmProjectHost.StartAsync",
        "Jvm.JvmUiInspector.EnsureAgentJarAsync",
        "Jvm.PipedProgramHost.StartAsync",
        // What takes away its own temporary folder, should it be killed.
        "Jvm.PrivateDaemons.KeepApart",
        "Jvm.Profiling.JcmdClient.RunAsync",
        "Jvm.Profiling.JfrSnapshotReader.EnsureClassesAsync",
        "Jvm.Profiling.JfrSnapshotReader.StartAsync",
        "Jvm.Profiling.JvmHeapCapture.CleanupFolderLeftovers",
        "Jvm.Profiling.JvmHeapCapture.TakeAsync",
        "Jvm.ProjectHostImporter.EvaluateAsync",
        "Jvm.ProjectHostImporter.WayfarerWanderer-Jvm-IEvaluationsOutlast-EvaluateAloneAsync",
        "Jvm.ProjectHosts.ForAsync",
        "Jvm.ShellReady.Load",
    ];

    /// <summary>What of the library works on a model it is given and may run something of its folder.</summary>
    private static readonly string[] Entries =
    [
        "DebugAdapterTransportFactory.StartAsync",
        "DirectJvmLaunchAdapter.PrepareAsync",
        "DirectJvmLaunchAdapter.ResolvedCommandAsync",
        "IDapTransportFactory.StartAsync",
        "IJvmBuildAdapter.RunAsync",
        "IJvmLaunchAdapter.PrepareAsync",
        "IdeaJvmBuildAdapter.RunAsync",
        "JavaRefactorings.ChangeAsync",
        "JavaRefactorings.DescribeAsync",
        "JavaRefactorings.FittingAsync",
        "JvmBuild.DiscoverGradleTasksAsync",
        "JvmBuild.RunAsync",
        "JvmBuildAdapter.RunAsync",
        "JvmCoverage.ReadAsync",
        "JvmDebugSession.AttachAsync",
        "JvmDebugSession.DebugTargetAsync",
        "JvmDebugSession.StartAsync",
        "JvmLanguageClient.QueriesAsync",
        "JvmLanguageClient.ReloadModelAsync",
        "JvmLanguageClient.StartAsync",
        "JvmLanguageClient.WriteModelAsync",
        "JvmLanguageSession.CodeActionsAsync",
        "JvmLanguageSession.MaterializeJdtClassAsync",
        "JvmLanguageSession.ReloadKotlinAsync",
        "JvmLanguageSession.SignatureHelpAsync",
        "JvmLaunch.PrepareAsync",
        "JvmLaunch.PrepareBesideAsync",
        "JvmLaunch.RunAsync",
        "JvmProfilingLaunch.PrepareAsync",
        "JvmTarget.ForLaunchAsync",
        "JvmTarget.ForTestsAsync",
        "JvmTarget.ResolveAsync",
        "KotlinModelLifecycle.GiveAsync",
        "KotlinWorkspaceExport.WriteAsync",
        "LanguageClassBridge.RefreshAsync",
        "SourceScan.RunAsync",
        "WrapperJvmLaunchAdapter.PrepareAsync",
    ];
}
