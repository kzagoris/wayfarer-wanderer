using System.Text;
using WayfarerWanderer.Jvm.Profiling;

namespace WayfarerWanderer.Tests.Profiling;

/// <summary>Heap dumps read: what keeps what in the golden one by each policy, ids and records of every form, a class's
/// inherited fields, a file that lies about itself refused in words, one too large counted by class alone; and what is
/// done with the snapshots: the older let go of their objects to a budget, and any two compared.</summary>
public sealed class HprofReaderTests : IDisposable
{
    private const ulong Root = 0x100;
    private readonly string folder = TestFolders.Create("wayfarer-hprof-");

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    internal static string Golden => Repo.At("tests", "fixtures", "profiling", "synthetic-heap.hprof");

    public void Dispose() => TestFolders.Delete(folder);

    // ---- The golden dump ----

    [Fact]
    public async Task TheGoldenDumpIsReadWithWhatKeepsWhat()
    {
        MemorySnapshot heap = await HprofReader.ReadAsync(Golden, cancel: Cancel);

        Assert.False(heap.IsHistogramOnly);
        Assert.True(heap.SizesEstimated);
        Assert.Equal("synthetic-heap.hprof", heap.Source);
        Assert.Equal(heap.Objects, heap.Types.Sum(type => type.Count));
        Assert.Equal(heap.Bytes, heap.Types.Sum(type => type.Bytes));

        // The cycle: each node refers to the other, and the paths end at a root all the same.
        ObjectSet nodes = heap.ObjectsOf(Type(heap, "app/Node"), Cancel);
        Assert.Equal(2, nodes.Count);
        HeapGraph graph = heap.Graph!;
        int first = graph.IndexOf(nodes.Objects[0].Address);
        int second = graph.IndexOf(nodes.Objects[1].Address);
        Assert.Contains(second, Targets(graph, first));
        Assert.Contains(first, Targets(graph, second));

        // The arrays: two ids of a header, a length, and what they hold.
        Assert.Equal(16 + 4 + (3 * 4), Type(heap, "[I").Bytes);
        Assert.Equal("int[]", Type(heap, "[I").Name);
        HeapType array = Type(heap, "[Lapp/Node;");
        Assert.Equal(("app.Node[]", 1), (array.Name, array.Count));
        Assert.Equal(0, (array.Bytes - 20) % 8);
    }

    [Fact]
    public async Task EveryKindOfRootIsNamed()
    {
        MemorySnapshot heap = await HprofReader.ReadAsync(Golden, cancel: Cancel);
        GcRoot[] roots = heap.Graph!.Roots;
        Assert.Superset(new HashSet<RootKind> { RootKind.StaticField, RootKind.LocalVariable, RootKind.JniGlobal, RootKind.JniLocal, RootKind.ThreadObject, RootKind.StickyClass },
            roots.Select(root => root.Kind).ToHashSet());
        Assert.Contains("Static field: app.Node.held", roots.Select(root => root.Text));
        Assert.Contains("System class: app.Node", roots.Select(root => root.Text));

        // A static comes first of the roots that hold one object: it is what a person can find in the source.
        ObjectSet nodes = heap.ObjectsOf(Type(heap, "app/Node"), Cancel);
        Assert.Contains("Static field: app.Node.held", Roots(nodes.ShortestPathsToRoots(Cancel)));
    }

    [Fact]
    public async Task ASharedObjectIsDominatedByWhatBothItsHoldersHangFrom()
    {
        MemorySnapshot heap = await HprofReader.ReadAsync(Golden, cancel: Cancel);

        DominatorNode hub = Assert.Single(heap.BiggestObjects(100), node => node.Type == "app.Hub");
        DominatorNode top = Assert.Single(hub.Children(100), node => node.Type == "app.Box");
        Assert.Equal(3, top.ChildCount);
        IReadOnlyList<DominatorNode> under = top.Children(100);
        Assert.All(under, node => Assert.Equal(("app.Box", 0), (node.Type, node.ChildCount)));
        Assert.Equal(top.ShallowBytes + under.Sum(node => node.RetainedBytes), top.RetainedBytes);
        Assert.Equal(top.RetainedBytes, Type(heap, "app/Box").RetainedBytes);

        // Listed the most retained first, some at a time.
        IReadOnlyList<DominatorNode> all = heap.BiggestObjects(int.MaxValue);
        Assert.Equal(heap.BiggestCount, all.Count);
        Assert.Equal(all.OrderByDescending(node => node.RetainedBytes).Select(node => node.RetainedBytes), all.Select(node => node.RetainedBytes));
        Assert.Equal(heap.Bytes, all.Sum(node => node.RetainedBytes));
        Assert.Equal([.. all.Skip(1).Take(2).Select(node => node.Address)], heap.BiggestObjects(2, skip: 1).Select(node => node.Address));
        Assert.Empty(heap.BiggestObjects(5, skip: all.Count + 3));
    }

    [Fact]
    public async Task WeakSoftPhantomAndFinalizerReferencesKeepNothingUnlessAsked()
    {
        MemorySnapshot strong = await HprofReader.ReadAsync(Golden, HeapReferencePolicy.StrongOnly, cancel: Cancel);
        MemorySnapshot every = await HprofReader.ReadAsync(Golden, HeapReferencePolicy.IncludeWeakSoftPhantomFinalizer, cancel: Cancel);

        // One object each that a weak, a soft, a phantom and a finalizer reference alone leads to.
        Assert.Equal(4, every.Objects - strong.Objects);
        Assert.Equal(every.LeftOutObjects + 4, strong.LeftOutObjects);
        Assert.Equal(strong.Objects + strong.LeftOutObjects, every.Objects + every.LeftOutObjects);
        ulong[] weakly = [.. Addresses(every).Except(Addresses(strong))];
        Assert.All(weakly, address => Assert.Null(strong.ObjectAt(address)));
        HashSet<string> holders = [.. weakly.Select(address => string.Join(" ", Walk(every.ObjectAt(address)!.ShortestPathsToRoots()).Select(node => node.Text)))];
        foreach (string reference in new[] { "WeakReference", "SoftReference", "PhantomReference", "Finalizer" })
        {
            Assert.Contains(holders, path => path.Contains($"java.lang.ref.{reference}.referent", StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task ThePolicyIsChangedWithoutTheDump()
    {
        string copy = Path.Combine(folder, "copy.hprof");
        File.Copy(Golden, copy);
        MemorySnapshot heap = await HprofReader.ReadAsync(copy, cancel: Cancel);
        MemorySnapshot every = await HprofReader.ReadAsync(copy, HeapReferencePolicy.IncludeWeakSoftPhantomFinalizer, cancel: Cancel);
        File.Delete(copy);
        IReadOnlyList<HeapType> before = heap.Types;
        ObjectSet opened = heap.ObjectsOf(Type(heap, "app/Node"), Cancel);

        heap.Use(HeapReferencePolicy.IncludeWeakSoftPhantomFinalizer, Cancel);
        Assert.Equal(HeapReferencePolicy.IncludeWeakSoftPhantomFinalizer, heap.Policy);
        Assert.Equal(every.Types, heap.Types);
        Assert.Equal((every.Objects, every.Bytes, every.LeftOutObjects), (heap.Objects, heap.Bytes, heap.LeftOutObjects));
        Assert.Equal(HeapReferencePolicy.StrongOnly, opened.Policy);

        heap.Use(HeapReferencePolicy.StrongOnly, Cancel);
        Assert.Equal(before, heap.Types);
    }

    [Fact]
    public async Task ClassesOfOneNameFromTwoLoadersAreTwo()
    {
        MemorySnapshot heap = await HprofReader.ReadAsync(Golden, cancel: Cancel);
        HeapType[] widgets = [.. heap.Types.Where(type => type.BinaryName == "app/Widget").OrderBy(type => type.LoaderOrdinal)];
        Assert.Equal(["app.Widget (class loader #1)", "app.Widget (class loader #2)"], widgets.Select(type => type.Label));
        Assert.All(widgets, type => Assert.True(type is { IsDuplicate: true, Count: 1, LoaderId: not 0 }));
        Assert.NotEqual(widgets[0].LoaderId, widgets[1].LoaderId);
        Assert.Equal(1, heap.ObjectsOf(widgets[1], Cancel).Count);
        Assert.False(Type(heap, "app/Node").IsDuplicate);
    }

    // ---- Dumps of every form ----

    /// <summary>A root object of a class that extends another, each with fields of several sizes; the values referred to come
    /// after it, in a record of their own.</summary>
    private static HprofFile Inherited(int idSize, string version = "1.0.2") => new HprofFile(idSize, version)
        .Class(1, "java/lang/Object")
        .Class(2, "app/Base", super: 1, fields: [("flag", HprofFile.Byte), ("held", HprofFile.Object), ("count", HprofFile.Long)])
        .Class(3, "app/Derived", super: 2, statics: [("limit", HprofFile.Int, 7), ("shared", HprofFile.Object, 0x300), ("none", HprofFile.Object, 0)],
            fields: [("size", HprofFile.Int), ("own", HprofFile.Object), ("empty", HprofFile.Object)])
        .Root(0x05, 3)
        .JniGlobal(Root)
        .Instance(Root, 3, (HprofFile.Int, 5), (HprofFile.Object, 0x200), (HprofFile.Object, 0), (HprofFile.Byte, 1), (HprofFile.Object, 0x201), (HprofFile.Long, ulong.MaxValue))
        .Cut()
        .Bytes(0x200, 100)
        .Bytes(0x201, 200)
        .Cut()
        .Bytes(0x300, 300);

    [Theory]
    [InlineData(4, "1.0.1", false)]
    [InlineData(4, "1.0.2", true)]
    [InlineData(8, "1.0.1", false)]
    [InlineData(8, "1.0.2", true)]
    public async Task IdsOfBothSizesInOneRecordOrManyAreReadWithInheritedFields(int idSize, string version, bool segmented)
    {
        MemorySnapshot heap = await ReadAsync(Inherited(idSize, version).Build(segmented));

        Assert.Equal((2 * idSize) + 4 + (2 * idSize) + 1 + idSize + 8, Type(heap, "app/Derived").Bytes);
        HeapType bytes = Type(heap, "[B");
        Assert.Equal((3, 600L + (3 * ((2 * idSize) + 4))), (bytes.Count, bytes.Bytes));
        Assert.Equal(["app.Derived.held", "app.Derived.own", "Static field: app.Derived.shared"],
            Walk(heap.ObjectsOf(bytes, Cancel).ShortestPathsToRoots(Cancel)).Select(node => node.Text)
                .Where(text => text is "app.Derived.own" or "app.Derived.held" || text.StartsWith("Static", StringComparison.Ordinal)).Distinct().OrderBy(t => t.StartsWith('S')).ThenBy(t => t, StringComparer.Ordinal));
        // What the object alone keeps is its own, and what a static holds is not.
        Assert.Equal(Type(heap, "app/Derived").Bytes + 300 + (2 * ((2 * idSize) + 4)), Assert.Single(heap.BiggestObjects(10), node => node.Address == Root).RetainedBytes);
        Assert.Equal(3, Type(heap, "java/lang/Class").Count);
    }

    [Fact]
    public async Task EveryRootRecordIsReadAndALocalIsNamedByItsMethod()
    {
        HprofFile file = new HprofFile().Class(1, "java/lang/Object").Class(2, "app/Main", super: 1);
        file.Other(0x04, [.. file.Id(0x50), .. file.Id(file.Text("run")), .. file.Id(file.Text("()V")), .. file.Id(0), .. HprofFile.U4(2), .. HprofFile.U4(12)])
            .Other(0x05, [.. HprofFile.U4(9), .. HprofFile.U4(0), .. HprofFile.U4(1), .. file.Id(0x50)])
            .Root(0xFF, 0x100).JniGlobal(0x101).Root(0x02, 0x102, 4, 0).Root(0x03, 0x103, 4, 0).Root(0x04, 0x104, 4).Root(0x05, 2).Root(0x06, 0x106, 4).Root(0x07, 0x107)
            .Root(0x08, 0x108, 4, 9).Root(0x03, 0, 4, 0);
        for (ulong id = 0x100; id <= 0x108; id++)
        {
            file.Instance(id, 1);
        }
        MemorySnapshot heap = await ReadAsync(file.Build());
        Assert.Equal(
        [
            "JNI global reference", "JNI local reference: app.Main.run (thread #4)", "Local variable: app.Main.run (thread #4)", "Monitor in use",
            "Native stack: thread #4", "Native stack: thread block (thread #4)", "System class: app.Main", "Thread: thread #4", "Unknown root",
        ], heap.Graph!.Roots.Select(root => root.Text).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task ProgressIsToldAndReadingCanBeGivenUp()
    {
        Told told = new();
        await HprofReader.ReadAsync(Golden, progress: told, cancel: Cancel);
        Assert.Contains(HprofReadPhase.Scanning, told.Phases);
        Assert.Contains(HprofReadPhase.Analysing, told.Phases);

        using CancellationTokenSource stop = new();
        string path = Write(Inherited(8).Bytes(0x400, 2_000_000).Build());
        Told stopping = new() { OnReport = _ => stop.Cancel() };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => HprofReader.ReadAsync(path, progress: stopping, cancel: stop.Token));
    }

    // ---- Dumps that lie ----

    [Fact]
    public async Task WhatIsNoHeapDumpIsRefusedInWords()
    {
        await Misread("", "not a Java heap dump");
        await Misread("FLR\0something else that is long enough to be read", "not a Java heap dump");
        await Misread("JAVA PROFILE 1.0.9\0\0\0\0\u0008\0\0\0\0\0\0\0\0", "version");
        await Misread("\u001F\u008B\u0008", "gzip");
        await Misread("JAVA PROFILE 1.0.2\0\0\0\0\u0005\0\0\0\0\0\0\0\0", "ids take 5 bytes");
        await Misread("JAVA PROFILE 1.0.2\0\0\0\0\u0008\0\0\0\0\0\0\0\0", "no heap");

        async Task Misread(string text, string why) => await MisreadAsync(Encoding.Latin1.GetBytes(text), why);
    }

    [Fact]
    public async Task ADumpCutShortAnywhereIsMisreadAndNothingElse()
    {
        byte[] whole = Inherited(4).Build();
        // Every length through the header and the first records, then every fifth.
        for (int length = 0; length < whole.Length; length += length < 256 ? 1 : 5)
        {
            string path = Write(whole[..length]);
            // Where a record ends the file is only shorter: an object may then be missing, never invented.
            try
            {
                await HprofReader.ReadAsync(path, cancel: Cancel);
            }
            catch (ProfilerFileMisread)
            {
            }
        }
        await MisreadAsync(whole[..^40], "longer than what is left");
    }

    [Fact]
    public async Task ADumpWithAnyByteChangedIsReadOrMisreadAndNothingElse()
    {
        Random random = new(3264);
        foreach (byte[] whole in new[] { Inherited(4).Build(), Inherited(8).Build(), await File.ReadAllBytesAsync(Golden, Cancel) })
        {
            for (int i = 0; i < 150; i++)
            {
                byte[] changed = [.. whole];
                for (int n = random.Next(1, 4); n > 0; n--)
                {
                    changed[random.Next(19, changed.Length)] = random.Next(3) == 0 ? (byte)0xFF : (byte)random.Next(256);
                }
                try
                {
                    await HprofReader.ReadAsync(Write(changed), cancel: Cancel);
                }
                catch (ProfilerFileMisread)
                {
                }
            }
        }
    }

    [Fact]
    public async Task LengthsPastTheFileAreRefusedBeforeAnythingIsMadeForThem()
    {
        HprofFile Start() => new HprofFile().Class(1, "java/lang/Object").Class(2, "app/Holder", super: 1, fields: [("held", HprofFile.Object)]);
        byte[] most = [0xFF, 0xFF, 0xFF, 0xFF];
        HprofFile file = new();
        // An array, an array of bytes, an object and a stack, each said to be four billion long.
        await MisreadAsync(Start().Part([0x22, .. file.Id(5), 0, 0, 0, 0, .. most, .. file.Id(1)]).Build(), "longer than its record");
        await MisreadAsync(Start().Part([0x23, .. file.Id(5), 0, 0, 0, 0, .. most, 11]).Build(), "damaged");
        await MisreadAsync(Start().Part([0x21, .. file.Id(5), 0, 0, 0, 0, .. file.Id(1), .. most]).Build(), "longer than its record");
        await MisreadAsync(Start().Other(0x05, [0, 0, 0, 1, 0, 0, 0, 1, .. most]).Build(), "more frames");
        await MisreadAsync([.. Start().Build()[..^9], 0x1C, 0, 0, 0, 0, .. most], "longer than what is left");
        // What the heap holds contradicts what it says of itself.
        await MisreadAsync(Start().Instance(5, 2).Build(), "shorter than its class's fields");
        await MisreadAsync(Start().Instance(5, 77).Build(), "does not describe");
        await MisreadAsync(Start().Array(5, 77).Build(), "does not describe");
        await MisreadAsync(Start().Part([0x77]).Build(), "unknown part");
        await MisreadAsync(Start().Part([0x23, .. file.Id(5), 0, 0, 0, 0, 0, 0, 0, 0, 3]).Build(), "unknown type");
        await MisreadAsync(Start().Other(0x66, []).Build(), "unknown record");
        await MisreadAsync(new HprofFile().Class(1, "app/A", super: 2).Class(2, "app/B", super: 1).Instance(5, 1).Build(), "extends itself");
        await MisreadAsync(new HprofFile().Class(1, "app/A", super: 9).Instance(5, 1).Build(), "extends one it does not describe");
        await MisreadAsync(new HprofFile().Part([0x21, .. file.Id(5), 0, 0, 0, 0, .. file.Id(1), 0, 0, 0, 0]).Build(), "does not");
    }

    [Fact]
    public async Task RepeatedClassIdsWithConflictingSerialsAndStaticRootAmplificationAreHandled()
    {
        // Repeated class id with distinct serial numbers must be rejected.
        HprofFile dupClassId = new HprofFile().Class(1, "java/lang/Object");
        dupClassId.Other(0x02, [.. HprofFile.U4(99), .. dupClassId.Id(1), .. HprofFile.U4(0), .. dupClassId.Id(dupClassId.Text("java/lang/Object"))]);
        await MisreadAsync(dupClassId.Build(), "conflicting metadata");

        // Conflicting class serial assigned to distinct class ids must be rejected.
        HprofFile dupSerial = new HprofFile().Class(1, "java/lang/Object");
        dupSerial.Other(0x02, [.. HprofFile.U4(1), .. dupSerial.Id(2), .. HprofFile.U4(0), .. dupSerial.Id(dupSerial.Text("app/Other"))]);
        await MisreadAsync(dupSerial.Build(), "conflicting classes");

        // Many static fields reusing one long class name must share Owner instead of eagerly concatenating,
        // both during parsing and when building shortest/key retention paths.
        string longClassName = "pkg/" + new string('A', 30_000);
        const int StaticCount = 4_000;
        var statics = Enumerable.Range(0, StaticCount).Select(i => ($"f{i}", HprofFile.Object, 0x1000UL + (ulong)i)).ToArray();
        HprofFile manyStatics = new HprofFile().Class(1, "java/lang/Object").Class(2, longClassName, super: 1, statics: statics);
        for (int i = 0; i < StaticCount; i++)
        {
            manyStatics.Instance(0x1000UL + (ulong)i, 1);
        }
        string path = Write(manyStatics.Build());
        MemorySnapshot heap = await HprofReader.ReadAsync(path, cancel: Cancel);
        GcRoot[] staticRoots = [.. heap.Graph!.Roots.Where(r => r.Kind == RootKind.StaticField)];
        Assert.Equal(StaticCount, staticRoots.Length);
        string owner = staticRoots[0].Owner!;
        Assert.All(staticRoots, root => Assert.Same(owner, root.Owner));
        Assert.Equal($"Static field: {longClassName.Replace('/', '.')}.f0", staticRoots[0].Text);

        // Building retention paths must preserve structured roots lazily without allocating 4,000 × 30,000-char strings.
        ObjectSet objects = heap.ObjectsOf(Type(heap, "java/lang/Object"), Cancel);
        long beforePaths = GC.GetAllocatedBytesForCurrentThread();
        RetentionNode shortest = objects.ShortestPathsToRoots(Cancel);
        IReadOnlyList<RetentionPath> keyPaths = objects.KeyRetentionPaths(Cancel);
        long pathAllocated = GC.GetAllocatedBytesForCurrentThread() - beforePaths;
        Assert.Equal(StaticCount, shortest.Children.Count);
        Assert.NotEmpty(keyPaths);
        Assert.All(shortest.Children, node => Assert.Same(owner, node.Root!.Owner));
        Assert.All(keyPaths, path => Assert.Same(owner, path.Root.Owner));
        Assert.Equal($"Static field: {longClassName.Replace('/', '.')}.f0", shortest.Children[0].Text);
        Assert.True(pathAllocated < 50L * 1024 * 1024, $"Expected lazy root formatting in retention paths, but allocated {pathAllocated:N0} bytes.");

        // Many class loaders sharing one long name ID must reuse the cached display Name in both full-graph and histogram modes.
        const int LoaderCount = 200;
        HprofFile manyLoaders = new HprofFile().Class(1, "java/lang/Object");
        for (int i = 0; i < LoaderCount; i++)
        {
            ulong classId = 0x2000UL + (ulong)i;
            ulong loaderId = 0x5000UL + (ulong)i;
            manyLoaders.Class(classId, longClassName, super: 1, loader: loaderId)
                .Instance(0x8000UL + (ulong)i, classId)
                .JniGlobal(0x8000UL + (ulong)i);
        }
        string loaderPath = Write(manyLoaders.Build());
        MemorySnapshot fullLoaders = await HprofReader.ReadAsync(loaderPath, cancel: Cancel);
        MemorySnapshot histLoaders = await HprofReader.ReadAsync(loaderPath, null, HeapReferencePolicy.StrongOnly, null, Cancel, fullGraphBytes: 1);
        HeapType[] fullMatching = [.. fullLoaders.Types.Where(t => t.BinaryName == longClassName)];
        HeapType[] histMatching = [.. histLoaders.Types.Where(t => t.BinaryName == longClassName)];
        Assert.Equal(LoaderCount, fullMatching.Length);
        Assert.Equal(LoaderCount, histMatching.Length);
        Assert.All(fullMatching, t => Assert.Same(fullMatching[0].Name, t.Name));
        Assert.All(histMatching, t => Assert.Same(histMatching[0].Name, t.Name));
    }

    [Fact]
    public async Task MissingHeapDumpEndDuplicateIdsConflictingClassesForwardDefsAndCyclesAreValidated()
    {
        // Segmented dump missing terminating 0x2C HEAP_DUMP_END record.
        byte[] segmented = Inherited(8).Build(segmented: true);
        await MisreadAsync(segmented[..^9], "HEAP_DUMP_END");

        // Duplicate instance object IDs rejected during settlement.
        HprofFile dupInstance = new HprofFile().Class(1, "java/lang/Object").Instance(0x100, 1).Instance(0x100, 1);
        await MisreadAsync(dupInstance.Build(), "appears more than once");

        // Duplicate object array IDs rejected during settlement.
        HprofFile dupArray = new HprofFile().Class(1, "java/lang/Object").Class(2, "[Ljava/lang/Object;", super: 1)
            .Array(0x200, 2).Array(0x200, 2);
        await MisreadAsync(dupArray.Build(), "appears more than once");

        // Non-java.lang.Class instance colliding with a CLASS_DUMP ID rejected.
        HprofFile classInstanceCollision = new HprofFile().Class(1, "java/lang/Object").Class(2, "app/Thing", super: 1).Instance(2, 1);
        await MisreadAsync(classInstanceCollision.Build(), "shares a class's id");

        // Legitimate java.lang.Class mirror instance (both after and before its CLASS_DUMP) accepted consistently.
        HprofFile mirrorAfter = new HprofFile()
            .Class(1, "java/lang/Object")
            .Class(2, "java/lang/Class", super: 1)
            .Class(3, "app/Thing", super: 1)
            .Instance(3, 2)
            .JniGlobal(2)
            .JniGlobal(3);
        MemorySnapshot mirrorSnap = await ReadAsync(mirrorAfter.Build());
        Assert.False(mirrorSnap.IsHistogramOnly);
        Assert.Equal(3, Type(mirrorSnap, "java/lang/Class").Count);

        HprofFile mirrorBefore = new HprofFile()
            .Class(1, "java/lang/Object")
            .Class(2, "java/lang/Class", super: 1);
        mirrorBefore.Other(0x02, [.. HprofFile.U4(9), .. mirrorBefore.Id(3), .. HprofFile.U4(0), .. mirrorBefore.Id(mirrorBefore.Text("app/ForwardMirror"))]);
        mirrorBefore.Instance(3, 2);
        mirrorBefore.Part([0x20, .. mirrorBefore.Id(3), .. HprofFile.U4(0), .. mirrorBefore.Id(1), .. mirrorBefore.Id(0),
            .. mirrorBefore.Id(0), .. mirrorBefore.Id(0), .. mirrorBefore.Id(0), .. mirrorBefore.Id(0), .. HprofFile.U4(0), 0, 0, 0, 0, 0, 0]);
        mirrorBefore.JniGlobal(2).JniGlobal(3);
        MemorySnapshot forwardMirrorSnap = await ReadAsync(mirrorBefore.Build());
        Assert.Equal(3, Type(forwardMirrorSnap, "java/lang/Class").Count);

        // Duplicate conflicting CLASS_DUMP rejected; identical duplicate CLASS_DUMP accepted without double-counting.
        HprofFile conflictClass = new HprofFile()
            .Class(1, "java/lang/Object")
            .Class(2, "app/Dup", super: 1, fields: [("a", HprofFile.Int)])
            .Part([0x20, .. new HprofFile().Id(2), .. HprofFile.U4(0), .. new HprofFile().Id(1), .. new HprofFile().Id(0),
                .. new HprofFile().Id(0), .. new HprofFile().Id(0), .. new HprofFile().Id(0), .. new HprofFile().Id(0), .. HprofFile.U4(0), 0, 0, 0, 0, 0, 0]);
        await MisreadAsync(conflictClass.Build(), "conflicting metadata");

        // Duplicate CLASS_DUMP with equal-width primitive static-field substitution (int value 1 vs 2) must be rejected.
        HprofFile conflictPrimitiveStatic = new HprofFile()
            .Class(1, "java/lang/Object")
            .Class(2, "app/StaticDiff", super: 1, statics: [("flag", HprofFile.Int, 1)]);
        conflictPrimitiveStatic.Part([0x20, .. conflictPrimitiveStatic.Id(2), .. HprofFile.U4(0), .. conflictPrimitiveStatic.Id(1),
            .. conflictPrimitiveStatic.Id(0), .. conflictPrimitiveStatic.Id(0), .. conflictPrimitiveStatic.Id(0), .. conflictPrimitiveStatic.Id(0),
            .. conflictPrimitiveStatic.Id(0), .. HprofFile.U4(0), 0, 0, 0, 1,
            .. conflictPrimitiveStatic.Id(conflictPrimitiveStatic.Text("flag")), HprofFile.Int, .. HprofFile.U4(2), 0, 0]);
        await MisreadAsync(conflictPrimitiveStatic.Build(), "conflicting metadata");

        // Duplicate CLASS_DUMP with different instanceSize must be rejected.
        HprofFile conflictInstanceSize = new HprofFile()
            .Class(1, "java/lang/Object")
            .Class(2, "app/SizeDiff", super: 1);
        conflictInstanceSize.Part([0x20, .. conflictInstanceSize.Id(2), .. HprofFile.U4(0), .. conflictInstanceSize.Id(1),
            .. conflictInstanceSize.Id(0), .. conflictInstanceSize.Id(0), .. conflictInstanceSize.Id(0), .. conflictInstanceSize.Id(0),
            .. conflictInstanceSize.Id(0), .. HprofFile.U4(16), 0, 0, 0, 0, 0, 0]);
        await MisreadAsync(conflictInstanceSize.Build(), "conflicting metadata");

        HprofFile identicalClass = new HprofFile()
            .Class(1, "java/lang/Object")
            .Class(2, "app/SameStatic", super: 1, statics: [("flag", HprofFile.Int, 7)]);
        identicalClass.Part([0x20, .. identicalClass.Id(2), .. HprofFile.U4(0), .. identicalClass.Id(1),
            .. identicalClass.Id(0), .. identicalClass.Id(0), .. identicalClass.Id(0), .. identicalClass.Id(0),
            .. identicalClass.Id(0), .. HprofFile.U4(0), 0, 0, 0, 1,
            .. identicalClass.Id(identicalClass.Text("flag")), HprofFile.Int, .. HprofFile.U4(7), 0, 0]);
        identicalClass.JniGlobal(1).JniGlobal(2);
        Assert.Equal(2, Type(await ReadAsync(identicalClass.Build()), "java/lang/Class").Count);

        // Forward class definition: instance & subclass appear before their class/superclass dumps.
        HprofFile forward = new HprofFile();
        forward.Other(0x02, [.. HprofFile.U4(1), .. forward.Id(1), .. HprofFile.U4(0), .. forward.Id(forward.Text("java/lang/Object"))])
            .Other(0x02, [.. HprofFile.U4(2), .. forward.Id(2), .. HprofFile.U4(0), .. forward.Id(forward.Text("app/Base"))])
            .Other(0x02, [.. HprofFile.U4(3), .. forward.Id(3), .. HprofFile.U4(0), .. forward.Id(forward.Text("app/Sub"))])
            .JniGlobal(0x100)
            .Instance(0x100, 3, (HprofFile.Int, 7))
            .Part([0x20, .. forward.Id(3), .. HprofFile.U4(0), .. forward.Id(2), .. forward.Id(0),
                .. forward.Id(0), .. forward.Id(0), .. forward.Id(0), .. forward.Id(0), .. HprofFile.U4(0), 0, 0, 0, 0, 0, 0])
            .Part([0x20, .. forward.Id(2), .. HprofFile.U4(0), .. forward.Id(1), .. forward.Id(0),
                .. forward.Id(0), .. forward.Id(0), .. forward.Id(0), .. forward.Id(0), .. HprofFile.U4(0), 0, 0, 0, 0, 0, 1,
                .. forward.Id(forward.Text("x")), HprofFile.Int])
            .Part([0x20, .. forward.Id(1), .. HprofFile.U4(0), .. forward.Id(0), .. forward.Id(0),
                .. forward.Id(0), .. forward.Id(0), .. forward.Id(0), .. forward.Id(0), .. HprofFile.U4(0), 0, 0, 0, 0, 0, 0]);
        MemorySnapshot forwardSnap = await ReadAsync(forward.Build());
        Assert.Equal(1, Type(forwardSnap, "app/Sub").Count);

        // Superclass cycle: A -> B -> C -> B (cycle not containing starting class A).
        await MisreadAsync(new HprofFile()
            .Class(1, "app/A", super: 2)
            .Class(2, "app/B", super: 3)
            .Class(3, "app/C", super: 2)
            .Instance(5, 1)
            .Build(), "extends itself");
    }

    // ---- Dumps too large ----

    [Fact]
    public async Task ADumpPastTheFullGraphsSizeIsCountedByClass()
    {
        MemorySnapshot whole = await HprofReader.ReadAsync(Golden, HeapReferencePolicy.IncludeWeakSoftPhantomFinalizer, cancel: Cancel);
        MemorySnapshot heap = await HprofReader.ReadAsync(Golden, null, HeapReferencePolicy.StrongOnly, null, Cancel, fullGraphBytes: 1000);

        Assert.True(heap.IsHistogramOnly);
        Assert.Contains("only the objects of each class are counted", heap.HistogramReason, StringComparison.Ordinal);
        Assert.All(heap.Types, type => Assert.Null(type.RetainedBytes));
        Assert.Equal(2, Type(heap, "app/Node").Count);
        Assert.Equal(whole.Objects + whole.LeftOutObjects, heap.Objects);
        Assert.Equal(whole.Bytes + whole.LeftOutBytes, heap.Bytes);
        Assert.Equal(["app.Widget (class loader #1)", "app.Widget (class loader #2)"], heap.Types.Where(type => type.BinaryName == "app/Widget").Select(type => type.Label));
        Assert.Equal((0, 0L, heap.HistogramReason), (heap.BiggestCount, heap.HeldBytes, heap.WhyNoObjects));
        Assert.Equal(heap.HistogramReason, Assert.Throws<ProfilerFailure>(() => heap.ObjectsOf(heap.Types[0], Cancel)).Why);
        Assert.Throws<ProfilerFailure>(() => heap.BiggestObjects(1));
        Assert.Throws<ProfilerFailure>(() => heap.Use(HeapReferencePolicy.IncludeWeakSoftPhantomFinalizer, Cancel));
    }

    [Fact]
    public async Task ADumpWhoseObjectsOrReferencesNeedTooMuchMemoryIsCountedByClass()
    {
        MemorySnapshot none = await HprofReader.ReadAsync(Golden, null, HeapReferencePolicy.StrongOnly, null, Cancel, roomBytes: 1000);
        Assert.True(none.IsHistogramOnly);
        Assert.Contains("too large to read whole", none.HistogramReason, StringComparison.Ordinal);

        // The objects fit by themselves: their references, found as they are read again, do not.
        HprofFile file = new HprofFile().Class(1, "java/lang/Object").Class(2, "[Ljava/lang/Object;", super: 1).JniGlobal(0x100)
            .Array(0x100, 2, [.. Enumerable.Repeat(0x100UL, 5000)]);
        string path = Write(file.Build());
        long objects = ProfilingBudgets.HeapGraphBytes(3, 0);
        MemorySnapshot references = await HprofReader.ReadAsync(path, null, HeapReferencePolicy.StrongOnly, null, Cancel, roomBytes: objects + 100);
        Assert.True(references.IsHistogramOnly);
        Assert.False((await HprofReader.ReadAsync(path, null, HeapReferencePolicy.StrongOnly, null, Cancel, roomBytes: ProfilingBudgets.HeapGraphBytes(3, 5010))).IsHistogramOnly);
    }

    // ---- The snapshots kept ----

    [Fact]
    public async Task TheOldestSnapshotsLetGoOfTheirObjectsOnceTheBudgetIsPast()
    {
        MemorySnapshot[] taken = [.. await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => HprofReader.ReadAsync(Golden, cancel: Cancel)))];
        long each = taken[0].HeldBytes;
        Assert.True(each > 0);
        KeptSnapshots kept = new(() => (each * 2) + (each / 2));
        kept.Took(taken[0]);
        kept.Took(taken[1]);
        Assert.Equal([1, 2], kept.Held);
        IReadOnlyList<HeapType> types = taken[0].Types;

        kept.Took(taken[2]);
        Assert.Equal([2, 3], kept.Held);
        Assert.Equal("Snapshot #1 let go of its objects to make room in memory for Snapshot #3. Its types can still be listed and compared.", taken[0].Gone);
        Assert.Same(types, taken[0].Types);
        Assert.False(taken[0].IsHistogramOnly);
        Assert.Equal(0, taken[0].HeldBytes);
        Assert.Equal(taken[0].Gone, Assert.Throws<ProfilerFailure>(() => taken[0].ObjectsOf(types[0], Cancel)).Why);

        kept.Remove(taken[1]);
        Assert.Null(taken[1].Graph);
        kept.Took(taken[3]);
        Assert.Equal([3, 4], kept.Held);
        Assert.Equal([1, 3, 4], kept.All.Select(snapshot => snapshot.Number));

        // The newest is kept whatever it needs.
        KeptSnapshots tight = new(() => 1);
        tight.Took(await HprofReader.ReadAsync(Golden, cancel: Cancel));
        tight.Took(await HprofReader.ReadAsync(Golden, cancel: Cancel));
        Assert.Equal([2], tight.Held);
    }

    [Fact]
    public async Task HeldBytesIncludesMetadataAndPolicySwitchTriggersEviction()
    {
        MemorySnapshot every = await HprofReader.ReadAsync(Golden, HeapReferencePolicy.IncludeWeakSoftPhantomFinalizer, cancel: Cancel);
        MemorySnapshot strong = await HprofReader.ReadAsync(Golden, HeapReferencePolicy.StrongOnly, cancel: Cancel);
        Assert.True(every.Graph!.Heap.MetadataBytes > 0);
        // Switching IncludeWeak -> StrongOnly allocates a cloned EdgeTarget array for referent suppression, increasing HeldBytes.
        Assert.True(strong.HeldBytes > every.HeldBytes, $"Expected StrongOnly ({strong.HeldBytes}) > IncludeWeak ({every.HeldBytes}).");

        // Build a budget that fits two IncludeWeak snapshots, but NOT one IncludeWeak + one StrongOnly snapshot.
        long budget = (every.HeldBytes * 2) + ((strong.HeldBytes - every.HeldBytes) / 2);
        MemorySnapshot older = await HprofReader.ReadAsync(Golden, HeapReferencePolicy.IncludeWeakSoftPhantomFinalizer, cancel: Cancel);
        MemorySnapshot newer = await HprofReader.ReadAsync(Golden, HeapReferencePolicy.IncludeWeakSoftPhantomFinalizer, cancel: Cancel);
        KeptSnapshots kept = new(() => budget);
        kept.Took(older);
        kept.Took(newer);
        Assert.Equal([1, 2], kept.Held);

        newer.Use(HeapReferencePolicy.StrongOnly, Cancel);
        Assert.Equal([2], kept.Held);
        Assert.NotNull(older.Gone);
        Assert.Contains("make room", older.Gone, StringComparison.Ordinal);
    }

    // ---- The comparison ----

    /// <summary>A heap of so many items, an item class from each of so many loaders.</summary>
    private Task<MemorySnapshot> ItemsAsync(int count, int loaders = 1, ulong firstLoader = 0x700, bool notes = false)
    {
        HprofFile file = new HprofFile().Class(1, "java/lang/Object").Class(2, "java/lang/ClassLoader", super: 1);
        for (int l = 0; l < loaders; l++)
        {
            ulong loader = firstLoader + (ulong)l;
            ulong type = 0x10 + (ulong)l;
            file.Instance(loader, 2).JniGlobal(loader).Class(type, "app/Item", super: 1, loader: loader, fields: [("id", HprofFile.Long)]);
            for (int i = 0; i < count + l; i++)
            {
                ulong id = 0x1000 + (ulong)((l * 1000) + i);
                file.Instance(id, type, (HprofFile.Long, 0)).JniGlobal(id);
            }
        }
        if (notes)
        {
            file.Class(0x50, "app/Note", super: 1).Instance(0x5000, 0x50).JniGlobal(0x5000);
        }
        return ReadAsync(file.Build());
    }

    [Fact]
    public async Task AnyTwoSnapshotsCompareByClassAndOpenTheirObjects()
    {
        KeptSnapshots kept = new(() => long.MaxValue);
        MemorySnapshot older = await ItemsAsync(3, notes: true);
        MemorySnapshot newer = await ItemsAsync(10);
        kept.Took(older);
        kept.Took(newer);
        SnapshotComparison comparison = new(older, newer);

        Assert.Equal("Snapshot #1 compared with Snapshot #2", comparison.Title);
        Assert.Null(comparison.Inexact);
        TypeDelta items = comparison.Types[0];
        Assert.Equal(("app.Item", 7, 7L * 24, 7L * 24), (items.Name, items.ObjectsDelta, items.BytesDelta, items.RetainedDelta));
        Assert.Equal((3, 72L, 72L, 10, 240L, 240L),
            (items.OlderObjects, items.OlderBytes, items.OlderRetainedBytes, items.NewerObjects, items.NewerBytes, items.NewerRetainedBytes));
        TypeDelta note = Assert.Single(comparison.Types, type => type.BinaryName == "app/Note");
        Assert.Equal((-1, 0), (note.ObjectsDelta, note.NewerObjects));

        Assert.Equal((3, older, "app.Item in Snapshot #1"), (comparison.OlderObjects(items, Cancel).Count, comparison.OlderObjects(items, Cancel).Snapshot, comparison.OlderObjects(items, Cancel).Title));
        Assert.Equal((10, newer), (comparison.NewerObjects(items, Cancel).Count, comparison.NewerObjects(items, Cancel).Snapshot));
        Assert.Equal((1, 0), (comparison.OlderObjects(note, Cancel).Count, comparison.NewerObjects(note, Cancel).Count));

        // One that let go of its objects still compares, and says why they cannot be opened.
        kept.Remove(older);
        SnapshotComparison after = new(older, newer);
        Assert.Equal(comparison.Types.Select(type => type.RetainedDelta), after.Types.Select(type => type.RetainedDelta));
        Assert.Equal("Snapshot #1 was removed.", Assert.Throws<ProfilerFailure>(() => after.OlderObjects(items, Cancel)).Why);
    }

    [Fact]
    public async Task ClassesOfSeveralLoadersAreMatchedByTheirOrderOrTakenTogether()
    {
        MemorySnapshot older = await ItemsAsync(2, loaders: 2);
        MemorySnapshot newer = await ItemsAsync(5, loaders: 2, firstLoader: 0x900);

        SnapshotComparison each = new(older, newer);
        Assert.True(each.HasDuplicates);
        TypeDelta[] items = [.. each.Types.Where(type => type.BinaryName == "app/Item").OrderBy(type => type.LoaderOrdinal)];
        Assert.Equal([("app.Item (class loader #1)", 2, 5), ("app.Item (class loader #2)", 3, 6)], items.Select(type => (type.Name, type.OlderObjects, type.NewerObjects)));
        Assert.Equal(6, each.NewerObjects(items[1], Cancel).Count);

        SnapshotComparison together = new(older, newer, ClassMatching.ByBinaryName, Cancel);
        TypeDelta all = Assert.Single(together.Types, type => type.BinaryName == "app/Item");
        Assert.Equal(("app.Item", 5, 11), (all.Name, all.OlderObjects, all.NewerObjects));
        Assert.Equal((5, 11), (together.OlderObjects(all, Cancel).Count, together.NewerObjects(all, Cancel).Count));
    }

    [Fact]
    public async Task MergedLoaderRetainedBytesMatchesJointRetentionAndBecomesNullAfterEviction()
    {
        // Dominance overlap: loader #1 Item dominates loader #2 Item, which holds a large payload.
        // Summing per-loader retained bytes would double-count loader #2 + payload!
        HprofFile overlapFile = new HprofFile()
            .Class(1, "java/lang/Object")
            .Class(2, "java/lang/ClassLoader", super: 1)
            .Instance(0x700, 2).JniGlobal(0x700)
            .Instance(0x701, 2).JniGlobal(0x701)
            .Class(0x10, "app/Item", super: 1, loader: 0x700, fields: [("next", HprofFile.Object)])
            .Class(0x11, "app/Item", super: 1, loader: 0x701, fields: [("data", HprofFile.Object)])
            .Instance(0x100, 0x10, (HprofFile.Object, 0x200)).JniGlobal(0x100)
            .Instance(0x200, 0x11, (HprofFile.Object, 0x300))
            .Bytes(0x300, 10_000);
        MemorySnapshot overlap = await ReadAsync(overlapFile.Build());

        // Shared child: loader #1 Item and loader #2 Item both hold a shared 10,000-byte array.
        // Summing per-loader retained bytes would under-count the shared payload!
        HprofFile sharedFile = new HprofFile()
            .Class(1, "java/lang/Object")
            .Class(2, "java/lang/ClassLoader", super: 1)
            .Instance(0x700, 2).JniGlobal(0x700)
            .Instance(0x701, 2).JniGlobal(0x701)
            .Class(0x10, "app/Item", super: 1, loader: 0x700, fields: [("data", HprofFile.Object)])
            .Class(0x11, "app/Item", super: 1, loader: 0x701, fields: [("data", HprofFile.Object)])
            .Instance(0x100, 0x10, (HprofFile.Object, 0x300)).JniGlobal(0x100)
            .Instance(0x200, 0x11, (HprofFile.Object, 0x300)).JniGlobal(0x200)
            .Bytes(0x300, 10_000);
        MemorySnapshot shared = await ReadAsync(sharedFile.Build());

        long overlapSum = overlap.Types.Where(t => t.BinaryName == "app/Item").Sum(t => t.RetainedBytes!.Value);
        long sharedSum = shared.Types.Where(t => t.BinaryName == "app/Item").Sum(t => t.RetainedBytes!.Value);

        SnapshotComparison live = new(overlap, shared, ClassMatching.ByBinaryName, Cancel);
        TypeDelta merged = Assert.Single(live.Types, t => t.BinaryName == "app/Item");
        Assert.Equal(live.OlderObjects(merged, Cancel).RetainedBytes, merged.OlderRetainedBytes);
        Assert.Equal(live.NewerObjects(merged, Cancel).RetainedBytes, merged.NewerRetainedBytes);
        Assert.True(merged.OlderRetainedBytes < overlapSum, "Dominance overlap must not double-count.");
        Assert.True(merged.NewerRetainedBytes > sharedSum, "Shared child must not under-count.");
        Assert.NotNull(merged.RetainedDelta);

        // Once the older snapshot's graph is evicted, merged multi-loader retained bytes / delta become unavailable (null).
        // Single-loader types keep their exact known retained bytes.
        overlap.LetGo("evicted for test");
        SnapshotComparison evicted = new(overlap, shared, ClassMatching.ByBinaryName, Cancel);
        TypeDelta mergedAfter = Assert.Single(evicted.Types, t => t.BinaryName == "app/Item");
        Assert.Null(mergedAfter.OlderRetainedBytes);
        Assert.Null(mergedAfter.RetainedDelta);
        Assert.Equal(live.NewerObjects(merged, Cancel).RetainedBytes, mergedAfter.NewerRetainedBytes);

        TypeDelta singleLoader = Assert.Single(evicted.Types, t => t.BinaryName == "[B");
        Assert.NotNull(singleLoader.OlderRetainedBytes);
    }

    [Fact]
    public async Task AHistogramComparesWithNoRetainedBytes()
    {
        MemorySnapshot whole = await HprofReader.ReadAsync(Golden, cancel: Cancel);
        MemorySnapshot counted = await HprofReader.ReadAsync(Golden, null, HeapReferencePolicy.StrongOnly, null, Cancel, fullGraphBytes: 1);
        SnapshotComparison comparison = new(whole, counted);
        Assert.Contains("counts every object", comparison.Inexact, StringComparison.Ordinal);
        TypeDelta nodes = Assert.Single(comparison.Types, type => type.BinaryName == "app/Node");
        Assert.Equal((0, null, null), (nodes.ObjectsDelta, nodes.RetainedDelta, nodes.NewerRetainedBytes));
        Assert.NotNull(nodes.OlderRetainedBytes);
        Assert.Equal(2, comparison.OlderObjects(nodes, Cancel).Count);
        Assert.Equal(counted.HistogramReason, Assert.Throws<ProfilerFailure>(() => comparison.NewerObjects(nodes, Cancel)).Why);
    }

    // ---- An object set ----

    [Fact]
    public async Task AnObjectSetIsFilteredByWhatItsRowsSay()
    {
        ObjectSet items = (await ItemsAsync(40)).ObjectsOf(Assert.Single((await ItemsAsync(40)).Types, type => type.BinaryName == "app/Item"), Cancel);
        Assert.Equal(40, items.Objects.Count);
        Assert.Equal("0x1005", Assert.Single(items.ObjectsHolding(["item", "0x1005"], Cancel)).Id);
        Assert.Empty(items.ObjectsHolding(["note"], Cancel));
        Assert.Equal(40, items.ObjectsHolding(["APP"], Cancel).Count);

        // Ordered another way, the objects are the same, still found by the list itself.
        ulong[] addresses = [.. items.Objects.Select(o => o.Address).Order()];
        IReadOnlyList<HeapObject> least = items.Ordered(items.Objects, HeapObjectOrder.Address, reversed: false, Cancel);
        Assert.Equal(addresses, least.Select(o => o.Address));
        Assert.Equal(addresses.Reverse(), items.Ordered(least, HeapObjectOrder.Address, reversed: true, Cancel).Select(o => o.Address));
        Assert.Equal(7, ((System.Collections.IList)least).IndexOf(least[7]));
        Assert.Equal(items.Objects, items.Ordered(least, HeapObjectOrder.Retained, reversed: false, Cancel));
        Assert.Throws<OperationCanceledException>(() => items.Ordered(least, HeapObjectOrder.Bytes, reversed: false, new CancellationToken(canceled: true)));
        Assert.Equal(40, items.KeyRetentionPaths(Cancel).Sum(path => path.Objects));
    }

    // ---- What the tests share ----

    private sealed class Told : IProgress<HprofReadProgress>
    {
        private readonly List<HprofReadPhase> phases = [];

        public Action<HprofReadProgress>? OnReport { get; init; }

        public IReadOnlyList<HprofReadPhase> Phases => phases;

        public void Report(HprofReadProgress value)
        {
            phases.Add(value.Phase);
            OnReport?.Invoke(value);
        }
    }

    private string Write(byte[] bytes)
    {
        string path = Path.Combine(folder, "heap.hprof");
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private Task<MemorySnapshot> ReadAsync(byte[] bytes) => HprofReader.ReadAsync(Write(bytes), cancel: Cancel);

    private async Task MisreadAsync(byte[] bytes, string why)
    {
        ProfilerFileMisread misread = await Assert.ThrowsAsync<ProfilerFileMisread>(() => ReadAsync(bytes));
        Assert.Contains(why, misread.Why, StringComparison.Ordinal);
    }

    private static HeapType Type(MemorySnapshot heap, string binaryName) => Assert.Single(heap.Types, type => type.BinaryName == binaryName);

    private static IEnumerable<int> Targets(HeapGraph graph, int from) => graph.EdgeTarget[graph.EdgeStart[from]..graph.EdgeStart[from + 1]];

    private static IEnumerable<ulong> Addresses(MemorySnapshot heap) =>
        Enumerable.Range(0, heap.Graph!.Count).Where(heap.Graph.IsLive).Select(at => heap.Graph.Address[at]);

    private static IEnumerable<RetentionNode> Walk(RetentionNode node) => node.Children.SelectMany(Walk).Prepend(node);

    private static IEnumerable<string> Roots(RetentionNode node) => Walk(node).Where(step => step.Root is not null).Select(step => step.Text);
}
