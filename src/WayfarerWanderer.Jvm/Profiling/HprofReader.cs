using System.Text;
using Passenger.Core;

namespace WayfarerWanderer.Jvm.Profiling;

public enum HprofReadPhase
{
    /// <summary>The whole dump is read once for its classes, roots and counts.</summary>
    Scanning,

    /// <summary>It is read again for its objects and their references.</summary>
    Reading,

    /// <summary>What keeps what is worked out.</summary>
    Analysing,
}

/// <summary>How far the reading of a heap dump is: the bytes read of it in this phase.</summary>
public sealed record HprofReadProgress(HprofReadPhase Phase, long BytesRead, long TotalBytes)
{
    /// <summary>"Reading the heap dump… 43%".</summary>
    public string Text => Phase switch
    {
        HprofReadPhase.Analysing => "Working out what keeps what…",
        _ => $"{(Phase == HprofReadPhase.Scanning ? "Counting the heap dump's objects" : "Reading the heap dump's objects")}… "
            + $"{(TotalBytes <= 0 ? 100 : Math.Clamp(BytesRead * 100 / TotalBytes, 0, 100))}%",
    };
}

/// <summary>Reads a JVM's heap dump (HPROF, "JAVA PROFILE 1.0.1" and "1.0.2") in two passes over the file, holding neither
/// it nor any record of it whole. The first finds the classes, the roots and how many objects there are, and is a histogram
/// by itself; the second, where the heap fits in memory (<see cref="ProfilingBudgets"/>), the objects and their references.
/// Nothing the file says is trusted: what does not add up is a <see cref="ProfilerFileMisread"/>.</summary>
public static class HprofReader
{
    /// <summary>The longest name read: no JVM's is longer.</summary>
    private const int MaxName = 65_535;

    /// <summary>The bytes all the names read may take together.</summary>
    private const long MaxNames = 256L * 1024 * 1024;

    /// <summary>What a dump begins with, whatever its version.</summary>
    public const string Magic = "JAVA PROFILE ";

    /// <summary>Reads a heap dump, off the calling thread.</summary>
    /// <exception cref="ProfilerFileMisread">It is no heap dump, or a damaged one.</exception>
    /// <exception cref="ProfilerFailure">There is no memory for even its classes.</exception>
    public static Task<MemorySnapshot> ReadAsync(string path, HeapReferencePolicy policy = HeapReferencePolicy.StrongOnly,
        IProgress<HprofReadProgress>? progress = null, CancellationToken cancel = default) =>
        ReadAsync(path, null, policy, progress, cancel);

    /// <param name="roomBytes">What the graph may take in memory; null for what the machine can spare.</param>
    /// <param name="fullGraphBytes">The largest file read for more than its histogram.</param>
    /// <param name="source">What the snapshot is said to be of; null for the file's name.</param>
    internal static Task<MemorySnapshot> ReadAsync(string path, string? source, HeapReferencePolicy policy,
        IProgress<HprofReadProgress>? progress, CancellationToken cancel, long? roomBytes = null, long fullGraphBytes = ProfilingBudgets.MaxFullGraphHprofBytes)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        return Task.Run(() => Read(path, source ?? Path.GetFileName(path), policy, progress, roomBytes, fullGraphBytes, cancel), cancel);
    }

    /// <summary>Whether a file begins as a heap dump does, whatever it is called.</summary>
    public static bool IsHeapDump(string path)
    {
        try
        {
            using FileStream file = File.OpenRead(path);
            byte[] first = new byte[Magic.Length];
            return file.ReadAtLeast(first, first.Length, throwOnEndOfStream: false) == first.Length && first.AsSpan().SequenceEqual(Encoding.ASCII.GetBytes(Magic));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static MemorySnapshot Read(string path, string source, HeapReferencePolicy policy, IProgress<HprofReadProgress>? progress,
        long? roomBytes, long fullGraphBytes, CancellationToken cancel)
    {
        long began = TimeProvider.System.GetTimestamp();
        HprofReadPhase phase = HprofReadPhase.Scanning;
        long total = 0;
        using HprofInput input = new(path, at => progress?.Report(new HprofReadProgress(phase, at, total)), cancel);
        total = input.Length;
        if (!ProfilingBudgets.FitsHprofFile(total))
        {
            throw new ProfilerFileMisread($"The heap dump is {Sizes.Said(total)}, and no more than {Sizes.Said(ProfilingBudgets.MaxHprofFileBytes)} is read.");
        }
        DateTime taken = Header(input) ?? File.GetLastWriteTime(path);
        long records = input.Position;
        MemorySnapshot snapshot;
        Scan scan = new(input);
        try
        {
            scan.Run();
            scan.Name();
        }
        catch (OutOfMemoryException error)
        {
            throw new ProfilerFailure("There is not enough memory to read the heap dump's classes.", error);
        }
        HeapGraph.Room room = roomBytes is { } most ? new HeapGraph.Room(most) : HeapGraph.Room.AtHand();
        string? why = total > fullGraphBytes
            ? $"The heap dump is {Sizes.Said(total)}: past {Sizes.Said(fullGraphBytes)} only the objects of each class are counted."
            : scan.TooMany ?? room.WhyNot(scan.Objects, scan.Elements);
        HeapGraph? graph = null;
        if (why is null)
        {
            try
            {
                phase = HprofReadPhase.Reading;
                input.Seek(records);
                HeapGraph.Building building = new(room);
                scan.Build(building);
                phase = HprofReadPhase.Analysing;
                progress?.Report(new HprofReadProgress(phase, total, total));
                graph = building.Analyse(policy, cancel);
            }
            catch (HeapBudgetExceeded error)
            {
                why = error.Why;
            }
            catch (ProfilerFailure error)
            {
                why = error.Why;
            }
            catch (OutOfMemoryException)
            {
                why = "There was not enough memory to read the heap whole: only the objects of each class were counted.";
            }
        }
        snapshot = graph is not null ? new MemorySnapshot(source, taken, graph) : new MemorySnapshot(source, taken, scan.Histogram(), why!);
        snapshot.Took = TimeProvider.System.GetElapsedTime(began);
        return snapshot;
    }

    /// <summary>Reads what a dump begins with: its version, the size of its ids, and when it was taken, null where it does
    /// not say.</summary>
    private static DateTime? Header(HprofInput input)
    {
        const string no = "The file is not a Java heap dump (HPROF).";
        Span<byte> version = stackalloc byte[32];
        int length = 0;
        while (true)
        {
            if (input.Left == 0 || length == version.Length)
            {
                throw new ProfilerFileMisread(no);
            }
            byte next = input.U1();
            if (length == 1 && version[0] == 0x1F && next == 0x8B)
            {
                throw new ProfilerFileMisread("The heap dump is compressed with gzip. Unpack it first, then open the file inside.");
            }
            if (next == 0)
            {
                break;
            }
            version[length++] = next;
        }
        string name = Encoding.ASCII.GetString(version[..length]);
        if (!name.StartsWith(Magic, StringComparison.Ordinal))
        {
            throw new ProfilerFileMisread(no);
        }
        if (name[Magic.Length..] is not ("1.0.1" or "1.0.2"))
        {
            throw new ProfilerFileMisread("The heap dump is of a version that is not read here: 1.0.1 and 1.0.2 are, which Java's own are.");
        }
        uint idSize = input.U4();
        if (idSize is not (4 or 8))
        {
            throw new ProfilerFileMisread($"The heap dump is damaged: it says its object ids take {idSize} bytes, which are 4 or 8.");
        }
        input.IdSize = (int)idSize;
        ulong milliseconds = input.U8();
        return milliseconds is > 0 and < 253_402_300_800_000 ? DateTimeOffset.FromUnixTimeMilliseconds((long)milliseconds).LocalDateTime : null;
    }

    private sealed class Tally
    {
        public long Count;
        public long Bytes;
    }

    /// <summary>A class as the dump describes it. Names are the ids of its strings until <see cref="Scan.Name"/>.</summary>
    private sealed class Class
    {
        public ulong Id;
        public ulong Super;
        public ulong Loader;
        public long StaticBytes;

        /// <summary>Its own fields, in their order, each with its type's code.</summary>
        public (ulong Name, byte Type)[] Fields = [];
        public long RecordStart;
        public long RecordLength;

        /// <summary>Where an instance holds references: how far into its bytes, each in the order of <see cref="HeapTypeInfo.Fields"/>;
        /// and how many bytes its fields take. Null until asked for.</summary>
        public long[]? References;
        public long InstanceBytes;
        public int Type = -1;
    }

    /// <summary>What the first pass finds, and the second by it.</summary>
    private sealed class Scan(HprofInput input)
    {
        private const string Damaged = "The heap dump is damaged: ";
        private readonly int idSize = input.IdSize;
        private readonly Dictionary<ulong, (long At, int Length)> strings = [];
        private readonly Dictionary<ulong, (uint Serial, ulong Name)> loaded = [];
        private readonly Dictionary<uint, ulong> bySerial = [];
        private readonly Dictionary<ulong, Class> classes = [];
        private readonly Dictionary<ulong, Tally> tallies = [];
        private readonly Tally[] primitives = [.. Enumerable.Range(0, 12).Select(_ => new Tally())];
        private readonly Dictionary<ulong, (ulong Method, uint Class)> frames = [];
        private readonly Dictionary<uint, ulong[]> traces = [];
        private readonly Dictionary<uint, uint> threadTraces = [];
        private readonly List<(byte Kind, ulong Object, uint Thread, uint Frame)> roots = [];
        private readonly List<(ulong Class, ulong Name, ulong Object)> statics = [];
        private readonly Dictionary<ulong, string> names = [];
        private readonly Dictionary<ulong, string> slashNames = [];
        private readonly Dictionary<ulong, string> displayNames = [];
        private readonly Dictionary<ulong, (ulong Class, long Size)> pendingClassInstances = [];
        private readonly HashSet<ulong> mirrorClasses = [];
        private readonly Dictionary<ulong, (int Ordinal, bool Duplicate)> ordinals = [];
        private long nameBytes;
        private long traced;
        private long fields;
        private long inherited;
        private bool building;
        private HeapGraph.Building? built;
        private readonly int[] primitiveTypes = [.. Enumerable.Repeat(-1, 12)];
        private int classType;

        public long Objects { get; private set; }

        /// <summary>How many references the arrays hold: those of fields are only known in the second pass.</summary>
        public long Elements { get; private set; }

        /// <summary>Why the heap is not read whole, where it has more roots than are kept.</summary>
        public string? TooMany { get; private set; }

        // ---- The records ----

        public void Run()
        {
            bool heap = false;
            bool segmented = false;
            bool ended = false;
            while (input.Left > 0)
            {
                byte tag = input.U1();
                input.U4();
                input.Within(input.U4());
                switch (tag)
                {
                    case 0x0C:
                        heap = true;
                        while (input.Left > 0)
                        {
                            SubRecord();
                        }
                        break;
                    case 0x1C:
                        heap = true;
                        segmented = true;
                        ended = false;
                        while (input.Left > 0)
                        {
                            SubRecord();
                        }
                        break;
                    case 0x2C:
                        ended = true;
                        break;
                    case >= 0x01 and <= 0x0E:
                        if (!building)
                        {
                            Record(tag);
                        }
                        break;
                    default:
                        throw Bad($"an unknown record (0x{tag:x2}) comes before byte {input.Position}.");
                }
                input.EndRecord();
            }
            if (!heap)
            {
                throw new ProfilerFileMisread("The heap dump holds no heap: it was not written to its end.");
            }
            if (segmented && !ended)
            {
                throw new ProfilerFileMisread("The heap dump is incomplete: it ended without a HEAP_DUMP_END record.");
            }
            if (!building && pendingClassInstances.Count > 0)
            {
                foreach ((ulong cls, long size) in pendingClassInstances.Values)
                {
                    Count(TallyOf(cls), size);
                }
                pendingClassInstances.Clear();
            }
        }

        private static ProfilerFileMisread Bad(string what) => new(Damaged + what);

        private void Record(byte tag)
        {
            switch (tag)
            {
                case 0x01:
                    ulong id = input.Id();
                    if (strings.Count >= ProfilingBudgets.MaxStrings && !strings.ContainsKey(id))
                    {
                        throw new ProfilerFileMisread($"The heap dump has more than {Numbers.Said(ProfilingBudgets.MaxStrings)} names, which are not read.");
                    }
                    strings[id] = (input.Position, (int)Math.Min(int.MaxValue, input.Left));
                    break;
                case 0x02:
                    uint serial = input.U4();
                    ulong @class = input.Id();
                    input.U4();
                    ulong name = input.Id();
                    if (loaded.TryGetValue(@class, out (uint Serial, ulong Name) priorLoaded))
                    {
                        if (priorLoaded.Serial != serial || priorLoaded.Name != name)
                        {
                            throw Bad($"class 0x{@class:x} is loaded more than once with conflicting metadata.");
                        }
                        break;
                    }
                    if (bySerial.TryGetValue(serial, out ulong priorClass) && priorClass != @class)
                    {
                        throw Bad($"class serial {serial} refers to conflicting classes 0x{priorClass:x} and 0x{@class:x}.");
                    }
                    if (loaded.Count >= ProfilingBudgets.MaxHprofClasses || bySerial.Count >= ProfilingBudgets.MaxHprofClasses)
                    {
                        throw TooManyClasses();
                    }
                    loaded[@class] = (serial, name);
                    bySerial[serial] = @class;
                    break;
                case 0x04:
                    ulong frame = input.Id();
                    ulong method = input.Id();
                    input.Id();
                    input.Id();
                    // What names a local is dropped past the caps, and not the dump.
                    if (frames.Count < ProfilingBudgets.MaxFrames)
                    {
                        frames[frame] = (method, input.U4());
                    }
                    break;
                case 0x05:
                    uint trace = input.U4();
                    input.U4();
                    uint count = input.U4();
                    if ((long)count * idSize > input.Left)
                    {
                        throw Bad($"a stack at byte {input.Position} has more frames than its record holds.");
                    }
                    if (count > 0 && count <= ProfilingBudgets.MaxFrames - traced && traces.Count < ProfilingBudgets.MaxStacks)
                    {
                        traced += count;
                        ulong[] stack = new ulong[count];
                        for (int i = 0; i < stack.Length; i++)
                        {
                            stack[i] = input.Id();
                        }
                        traces[trace] = stack;
                    }
                    break;
            }
        }

        private static ProfilerFileMisread TooManyClasses() =>
            new($"The heap dump has more than {Numbers.Said(ProfilingBudgets.MaxHprofClasses)} classes, which are not read.");

        private void SubRecord()
        {
            byte tag = input.U1();
            switch (tag)
            {
                case 0xFF or 0x05 or 0x07:
                    Root(tag, input.Id(), 0, uint.MaxValue);
                    break;
                case 0x01:
                    ulong global = input.Id();
                    input.Id();
                    Root(tag, global, 0, uint.MaxValue);
                    break;
                case 0x02 or 0x03:
                    Root(tag, input.Id(), input.U4(), input.U4());
                    break;
                case 0x04 or 0x06:
                    Root(tag, input.Id(), input.U4(), uint.MaxValue);
                    break;
                case 0x08:
                    ulong thread = input.Id();
                    uint number = input.U4();
                    uint trace = input.U4();
                    Root(tag, thread, number, uint.MaxValue);
                    if (!building && threadTraces.Count < ProfilingBudgets.MaxHprofRoots)
                    {
                        threadTraces[number] = trace;
                    }
                    break;
                case 0x20:
                    ClassDump();
                    break;
                case 0x21:
                    Instance();
                    break;
                case 0x22:
                    ObjectArray();
                    break;
                case 0x23:
                    PrimitiveArray();
                    break;
                default:
                    throw Bad($"an unknown part of the heap (0x{tag:x2}) comes before byte {input.Position}.");
            }
        }

        private void Root(byte kind, ulong target, uint thread, uint frame)
        {
            if (building || target == 0)
            {
                return;
            }
            if (roots.Count >= ProfilingBudgets.MaxHprofRoots)
            {
                TooMany ??= $"The heap is too large to read whole: it has more than {Numbers.Said(ProfilingBudgets.MaxHprofRoots)} GC roots.";
                return;
            }
            roots.Add((kind, target, thread, frame));
        }

        /// <summary>The bytes a value of a type's code takes.</summary>
        private int SizeOf(byte type) => type switch
        {
            2 => idSize,
            4 or 8 => 1,
            5 or 9 => 2,
            6 or 10 => 4,
            7 or 11 => 8,
            _ => throw Bad($"a value of an unknown type ({type}) comes before byte {input.Position}."),
        };

        private void ClassDump()
        {
            long recordStart = input.Position;
            ulong id = input.Id();
            input.U4();
            ulong super = input.Id();
            ulong loader = input.Id();
            input.Skip(4L * idSize);
            input.U4();
            Class? prior = null;
            bool duplicate = !building && classes.TryGetValue(id, out prior);
            bool take = !building && !duplicate;
            if (take && classes.Count >= ProfilingBudgets.MaxHprofClasses)
            {
                throw TooManyClasses();
            }
            for (int left = input.U2(); left > 0; left--)
            {
                input.U2();
                input.Skip(SizeOf(input.U1()));
            }
            int values = input.U2();
            if (take)
            {
                Declared(values);
            }
            long staticBytes = 0;
            for (int i = 0; i < values; i++)
            {
                ulong name = input.Id();
                byte type = input.U1();
                int size = SizeOf(type);
                staticBytes += size;
                if (type != 2)
                {
                    input.Skip(size);
                }
                else if (input.Id() is var target and not 0)
                {
                    if (take)
                    {
                        statics.Add((id, name, target));
                    }
                }
            }
            int declared = input.U2();
            if (!take)
            {
                if (prior is not null)
                {
                    if (declared * (idSize + 1L) > input.Left)
                    {
                        throw Bad($"a class at byte {input.Position} has more fields than its record holds.");
                    }
                    for (int i = 0; i < declared; i++)
                    {
                        input.Id();
                        SizeOf(input.U1());
                    }
                    long recordLength = input.Position - recordStart;
                    if (recordLength != prior.RecordLength || !input.EqualBytes(prior.RecordStart, recordStart, recordLength))
                    {
                        throw Bad($"class 0x{id:x} is defined more than once with conflicting metadata.");
                    }
                    return;
                }
                input.Skip(declared * (idSize + 1L));
                return;
            }
            Declared(declared);
            // Measured before room is made for them.
            if (declared * (idSize + 1L) > input.Left)
            {
                throw Bad($"a class at byte {input.Position} has more fields than its record holds.");
            }
            Class found = new() { Id = id, Super = super, Loader = loader, StaticBytes = staticBytes, Fields = new (ulong, byte)[declared] };
            for (int i = 0; i < declared; i++)
            {
                ulong name = input.Id();
                byte type = input.U1();
                SizeOf(type);
                found.Fields[i] = (name, type);
            }
            found.RecordStart = recordStart;
            found.RecordLength = input.Position - recordStart;
            classes[found.Id] = found;
            if (pendingClassInstances.Remove(found.Id, out (ulong Class, long Size) mirror))
            {
                RecordMirror(mirror.Class);
            }
            Objects++;
        }

        private void RecordMirror(ulong mirrorClass)
        {
            if (mirrorClasses.Add(mirrorClass) && mirrorClasses.Count > ProfilingBudgets.MaxHprofClasses)
            {
                throw TooManyClasses();
            }
        }

        private void Declared(int more)
        {
            if ((fields += more) > ProfilingBudgets.MaxHprofFields)
            {
                throw new ProfilerFileMisread($"The heap dump's classes have more than {Numbers.Said(ProfilingBudgets.MaxHprofFields)} fields, which are not read.");
            }
        }

        /// <summary>What an object of so many bytes of fields or elements takes: those, and its header as HPROF's readers
        /// estimate it, two ids long, with an array's length.</summary>
        private long Shallow(long payload, bool array) => (2L * idSize) + (array ? 4 : 0) + payload;

        private void Instance()
        {
            ulong id = input.Id();
            input.U4();
            ulong @class = input.Id();
            long bytes = input.U4();
            if (bytes > input.Left)
            {
                throw Bad($"an object at byte {input.Position} is longer than its record.");
            }
            // A class is an object already, by its own record; only a java.lang.Class mirror may share a class id.
            if (classes.ContainsKey(id))
            {
                if (!building)
                {
                    RecordMirror(@class);
                }
                else if (NameOf(@class) != "java/lang/Class")
                {
                    throw Bad($"object id 0x{id:x} appears both as a class and as an instance of {DisplayNameOf(@class)}.");
                }
                input.Skip(bytes);
                return;
            }
            if (!building)
            {
                long size = Shallow(bytes, array: false);
                if (loaded.ContainsKey(id))
                {
                    if (!pendingClassInstances.TryAdd(id, (@class, size)))
                    {
                        throw Bad($"object id 0x{id:x} appears more than once.");
                    }
                }
                else
                {
                    Count(TallyOf(@class), size);
                }
                input.Skip(bytes);
                return;
            }
            Class type = classes.GetValueOrDefault(@class) ?? throw Bad($"an object at byte {input.Position} is of a class it does not describe.");
            long[] references = Layout(type);
            if (bytes < type.InstanceBytes)
            {
                throw Bad($"an object at byte {input.Position} is shorter than its class's fields.");
            }
            built!.Add(id, type.Type, Shallow(bytes, array: false));
            long at = 0;
            for (int i = 0; i < references.Length; i++)
            {
                input.Skip(references[i] - at);
                if (input.Id() is var target and not 0)
                {
                    built.Refers(target, i);
                }
                at = references[i] + idSize;
            }
            input.Skip(bytes - at);
        }

        private void ObjectArray()
        {
            ulong id = input.Id();
            input.U4();
            uint count = input.U4();
            ulong @class = input.Id();
            long bytes = (long)count * idSize;
            if (bytes > input.Left)
            {
                throw Bad($"an array at byte {input.Position} is longer than its record.");
            }
            long size = Shallow(bytes, array: true);
            if (!building)
            {
                Count(TallyOf(@class), size);
            }
            else
            {
                built!.Add(id, TypeOf(@class), size);
            }
            for (uint i = 0; i < count; i++)
            {
                if (input.Id() is var target and not 0)
                {
                    if (!building)
                    {
                        Elements++;
                    }
                    else if (i <= int.MaxValue)
                    {
                        built!.Refers(target, (int)i);
                    }
                }
            }
        }

        private void PrimitiveArray()
        {
            ulong id = input.Id();
            input.U4();
            uint count = input.U4();
            byte type = input.U1();
            if (type is 2)
            {
                throw Bad($"an array of primitives at byte {input.Position} says it holds objects.");
            }
            long bytes = (long)count * SizeOf(type);
            if (!building)
            {
                Count(primitives[type], Shallow(bytes, array: true));
            }
            else
            {
                built!.Add(id, primitiveTypes[type], Shallow(bytes, array: true));
            }
            input.Skip(bytes);
        }

        private void Count(Tally tally, long bytes)
        {
            tally.Count++;
            tally.Bytes += bytes;
            Objects++;
        }

        private Tally TallyOf(ulong @class)
        {
            if (!tallies.TryGetValue(@class, out Tally? tally))
            {
                if (tallies.Count >= ProfilingBudgets.MaxHprofClasses)
                {
                    throw TooManyClasses();
                }
                tallies[@class] = tally = new Tally();
            }
            return tally;
        }

        // ---- The names ----

        /// <summary>Reads the names that are shown, of all the dump's, in the order they lie in it.</summary>
        public void Name()
        {
            HashSet<ulong> wanted = [.. loaded.Values.Select(c => c.Name)];
            wanted.UnionWith(classes.Values.SelectMany(c => c.Fields).Where(f => f.Type == 2).Select(f => f.Name));
            wanted.UnionWith(statics.Select(s => s.Name));
            wanted.UnionWith(roots.Where(r => r.Kind is 0x02 or 0x03).Select(r => FrameOf(r.Thread, r.Frame)).OfType<(ulong Method, uint Class)>().Select(f => f.Method));
            long all = 0;
            byte[] bytes = new byte[MaxName];
            foreach ((ulong id, long at, int length) in wanted.Where(strings.ContainsKey).Select(id => (id, strings[id].At, strings[id].Length)).OrderBy(s => s.At).ToList())
            {
                if (length > MaxName || (all += length) > MaxNames)
                {
                    throw Bad($"the name at byte {at} is longer than any of Java's.");
                }
                input.Seek(at);
                input.Read(bytes.AsSpan(0, length));
                names[id] = Encoding.UTF8.GetString(bytes, 0, length);
            }
            nameBytes = all;
            foreach (ulong mirrorClass in mirrorClasses)
            {
                if (NameOf(mirrorClass) != "java/lang/Class")
                {
                    throw Bad($"an object id shares a class's id with an instance of {DisplayNameOf(mirrorClass)}.");
                }
            }
            // Of each name, its classes by the order they were loaded in: the only thing two runs' loaders share.
            foreach (IGrouping<string, ulong> same in loaded.Keys.OrderBy(id => loaded[id].Serial).GroupBy(NameOf))
            {
                ulong[] ids = [.. same];
                for (int i = 0; i < ids.Length; i++)
                {
                    ordinals[ids[i]] = (i + 1, ids.Length > 1);
                }
            }
        }

        private string Text(ulong id) => names.TryGetValue(id, out string? text) ? text : throw Bad($"it refers to a name (0x{id:x}) it does not hold.");

        private string NameOf(ulong @class)
        {
            if (!loaded.TryGetValue(@class, out (uint, ulong Name) known))
            {
                throw Bad($"it has objects of a class (0x{@class:x}) it does not name.");
            }
            if (slashNames.TryGetValue(known.Name, out string? cached))
            {
                return cached;
            }
            string raw = Text(known.Name);
            string slash = raw.Replace('.', '/');
            if (!ReferenceEquals(slash, raw))
            {
                AccountDerivedName(slash.Length);
            }
            slashNames[known.Name] = slash;
            return slash;
        }

        private string DisplayNameOf(ulong @class)
        {
            if (!loaded.TryGetValue(@class, out (uint, ulong Name) known))
            {
                throw Bad($"it has objects of a class (0x{@class:x}) it does not name.");
            }
            if (displayNames.TryGetValue(known.Name, out string? cached))
            {
                return cached;
            }
            string slash = NameOf(@class);
            string display = HeapTypeInfo.DisplayName(slash);
            if (!ReferenceEquals(display, slash))
            {
                AccountDerivedName(display.Length);
            }
            displayNames[known.Name] = display;
            return display;
        }

        private void AccountDerivedName(long length)
        {
            if ((nameBytes += length) > MaxNames)
            {
                throw Bad($"its names exceed {Sizes.Said(MaxNames)}.");
            }
        }

        private (ulong Method, uint Class)? FrameOf(uint thread, uint frame) =>
            threadTraces.TryGetValue(thread, out uint trace) && traces.TryGetValue(trace, out ulong[]? stack) && frame < stack.Length
                && frames.TryGetValue(stack[frame], out (ulong, uint) known) ? known : null;

        private static string PrimitiveName(int type) => "[" + " ?  ZCFDBSIJ"[type];

        // ---- The histogram ----

        public IReadOnlyList<HeapType> Histogram()
        {
            Dictionary<(string, int), HeapType> types = [];
            foreach ((ulong id, Tally tally) in tallies)
            {
                (int ordinal, bool duplicate) = ordinals.GetValueOrDefault(id, (1, false));
                Counted(NameOf(id), DisplayNameOf(id), classes.GetValueOrDefault(id)?.Loader ?? 0, ordinal, duplicate, tally);
            }
            for (int type = 4; type < primitives.Length; type++)
            {
                string binary = PrimitiveName(type);
                Counted(binary, HeapTypeInfo.DisplayName(binary), 0, 1, false, primitives[type]);
            }
            Counted("java/lang/Class", "java.lang.Class", 0, 1, false, new Tally { Count = classes.Count, Bytes = classes.Values.Sum(c => Shallow(c.StaticBytes, array: false)) });
            return [.. types.Values];

            void Counted(string name, string display, ulong loader, int ordinal, bool duplicate, Tally tally)
            {
                if (tally.Count == 0)
                {
                    return;
                }
                // A primitive's array, or a class, may have been counted by its class's id too.
                types.TryGetValue((name, ordinal), out HeapType? before);
                types[(name, ordinal)] = new HeapType(display, name, loader, ordinal, duplicate,
                    (int)Math.Min(int.MaxValue, tally.Count + (before?.Count ?? 0)), tally.Bytes + (before?.Bytes ?? 0), null);
            }
        }

        // ---- The objects ----

        public void Build(HeapGraph.Building into)
        {
            built = into;
            building = true;
            Dictionary<string, int> bootstrap = [];
            foreach (Class found in classes.Values)
            {
                found.Type = AddType(found.Id, found);
                if (found.Loader == 0)
                {
                    bootstrap.TryAdd(NameOf(found.Id), found.Type);
                }
            }
            for (int type = 4; type < primitiveTypes.Length; type++)
            {
                string name = PrimitiveName(type);
                primitiveTypes[type] = bootstrap.TryGetValue(name, out int known) ? known : into.AddType(new HeapTypeInfo(name, 0));
            }
            classType = bootstrap.TryGetValue("java/lang/Class", out int mirror) ? mirror : into.AddType(new HeapTypeInfo("java/lang/Class", 0));
            foreach (Class found in classes.Values)
            {
                into.Add(found.Id, classType, Shallow(found.StaticBytes, array: false));
                if (found.Loader != 0)
                {
                    into.Refers(found.Loader, HeapGraph.ClassLoaderOffset);
                }
                if (found.Super != 0)
                {
                    into.Refers(found.Super, HeapGraph.SuperclassOffset);
                }
            }
            Run();
            into.EndObjects();
            foreach ((ulong @class, ulong name, ulong target) in statics)
            {
                into.Root(target, new GcRoot(RootKind.StaticField, Text(name), Owner: DisplayNameOf(@class)));
            }
            foreach ((byte kind, ulong target, uint thread, uint frame) in roots)
            {
                into.Root(target, RootOf(kind, target, thread, frame));
            }
        }

        private int AddType(ulong id, Class found)
        {
            List<string> fieldNames = [];
            int referent = -1;
            foreach ((Class of, (ulong Name, byte Type) field) in Chain(found).SelectMany(c => c.Fields.Select(f => (c, f))))
            {
                if (++inherited > ProfilingBudgets.MaxHprofInheritedFields)
                {
                    throw new ProfilerFailure($"The heap is too large to read whole: its classes have more than {Numbers.Said(ProfilingBudgets.MaxHprofInheritedFields)} fields, inherited ones counted.");
                }
                if (field.Type != 2)
                {
                    continue;
                }
                string name = Text(field.Name);
                if (name == "referent" && of.Loader == 0 && NameOf(of.Id) == "java/lang/ref/Reference")
                {
                    referent = fieldNames.Count;
                }
                fieldNames.Add(name);
            }
            (int ordinal, bool duplicate) = ordinals.GetValueOrDefault(id, (1, false));
            return built!.AddType(new HeapTypeInfo(NameOf(id), id, found.Loader, fieldNames, DisplayNameOf(id)) { LoaderOrdinal = ordinal, IsDuplicate = duplicate, ReferentField = referent });
        }

        private int TypeOf(ulong @class) => classes.TryGetValue(@class, out Class? known) ? known.Type
            : throw Bad($"an array at byte {input.Position} is of a class it does not describe.");

        /// <summary>A class and those it extends, itself first: the order an instance's bytes are in.</summary>
        private IEnumerable<Class> Chain(Class from)
        {
            HashSet<ulong> seen = [];
            Class? at = from;
            for (int depth = 0; at is not null; depth++)
            {
                if (!seen.Add(at.Id))
                {
                    throw Bad($"class {NameOf(from.Id)} extends itself.");
                }
                if (depth > ProfilingBudgets.MaxHprofInheritance)
                {
                    throw Bad($"class {NameOf(from.Id)} extends too many superclasses (over {ProfilingBudgets.MaxHprofInheritance}).");
                }
                yield return at;
                at = at.Super == 0 ? null : classes.GetValueOrDefault(at.Super) ?? throw Bad($"class {NameOf(at.Id)} extends one it does not describe.");
            }
        }

        private long[] Layout(Class type)
        {
            if (type.References is null)
            {
                List<long> references = [];
                long at = 0;
                foreach ((ulong _, byte code) in Chain(type).SelectMany(c => c.Fields))
                {
                    if (code == 2)
                    {
                        references.Add(at);
                    }
                    at += SizeOf(code);
                }
                type.InstanceBytes = at;
                type.References = [.. references];
            }
            return type.References;
        }

        private GcRoot RootOf(byte kind, ulong target, uint thread, uint frame)
        {
            int number = (int)Math.Min(int.MaxValue, thread);
            if (kind is 0x02 or 0x03 && FrameOf(thread, frame) is { } at)
            {
                string? owner = bySerial.TryGetValue(at.Class, out ulong of) ? DisplayNameOf(of) : null;
                string method = names.GetValueOrDefault(at.Method) ?? "<unknown method>";
                return new GcRoot(kind == 0x02 ? RootKind.JniLocal : RootKind.LocalVariable, method, number, owner);
            }
            return kind switch
            {
                0x01 => new GcRoot(RootKind.JniGlobal, ""),
                0x02 => new GcRoot(RootKind.JniLocal, "", number),
                0x03 => new GcRoot(RootKind.LocalVariable, "", number),
                0x04 => new GcRoot(RootKind.NativeStack, "", number),
                0x05 => new GcRoot(RootKind.StickyClass, classes.ContainsKey(target) ? DisplayNameOf(target) : ""),
                0x06 => new GcRoot(RootKind.NativeStack, "thread block", number),
                0x07 => new GcRoot(RootKind.MonitorUsed, ""),
                0x08 => new GcRoot(RootKind.ThreadObject, "", number),
                _ => new GcRoot(RootKind.Unknown, ""),
            };
        }
    }
}
