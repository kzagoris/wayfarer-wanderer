using System.Buffers.Binary;
using System.Text;
using WayfarerWanderer.Jvm.Profiling;

namespace WayfarerWanderer.Tests.Profiling;

public sealed class ProfilingFixtureTests
{
    private static readonly string Fixtures = Repo.At("tests/fixtures/profiling");

    private static readonly (string File, string[] Markers)[] Recordings =
    [
        ("cpu-loop.jfr", ["jdk.ExecutionSample"]),
        ("allocations.jfr", ["jdk.ObjectAllocationSample"]),
        ("gc-pauses.jfr", ["jdk.GarbageCollection", "jdk.GCPhasePause"]),
        ("contention.jfr", ["jdk.JavaMonitorEnter", "jdk.ThreadPark"]),
        ("kotlin-names.jfr", ["jdk.ExecutionSample", "SampleKt", "compute$default", "invokeSuspend", "lambda$compute$0", "compute$lambda$0", "lambda$runLambda$"]),
    ];

    [Fact]
    public void EveryRecordingStartsWithTheJfrMagicAndAWholeChunk()
    {
        Assert.NotEmpty(Recordings);
        foreach ((string name, string[] markers) in Recordings)
        {
            byte[] file = File.ReadAllBytes(Path.Combine(Fixtures, name));
            Assert.InRange(file.Length, 68, 150_000);
            WalkChunks(file);
            string text = Encoding.Latin1.GetString(file);
            foreach (string marker in markers)
            {
                Assert.Contains(marker, text);
            }
        }
    }

    [Fact]
    public void TheTruncatedRecordingKeepsAValidPrefixAndEndsMidChunk()
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Fixtures, "truncated-tail.jfr"));
        Assert.True(file.Length > 68);
        Assert.Equal(new byte[] { (byte)'F', (byte)'L', (byte)'R', 0 }, file[..4]);
        Assert.Equal(2, BinaryPrimitives.ReadUInt16BigEndian(file.AsSpan(4, 2)));
        long chunk = BinaryPrimitives.ReadInt64BigEndian(file.AsSpan(8, 8));
        Assert.True(chunk > file.Length);
    }

    [Fact]
    public void AWholeChunkFollowedByACutChunkKeepsThePrefix()
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Fixtures, "truncated-second-chunk.jfr"));
        Assert.Equal(new byte[] { (byte)'F', (byte)'L', (byte)'R', 0 }, file[..4]);
        long first = BinaryPrimitives.ReadInt64BigEndian(file.AsSpan(8, 8));
        Assert.InRange(first, 68, file.Length - 16);
        Assert.Equal(new byte[] { (byte)'F', (byte)'L', (byte)'R', 0 }, file.AsSpan((int)first, 4).ToArray());
        long second = BinaryPrimitives.ReadInt64BigEndian(file.AsSpan((int)first + 8, 8));
        Assert.True(first + second > file.Length);
    }

    [Fact]
    public void TheSyntheticHeapParsesAndHoldsTheGraphInvariants()
    {
        byte[] file = File.ReadAllBytes(Path.Combine(Fixtures, "synthetic-heap.hprof"));
        Assert.True(file.Length < 150_000);
        Heap heap = Heap.Read(file);
        Assert.Equal(8, heap.IdSize);

        int[] widgets = [.. heap.Loads.Where(load => load.Name == "app/Widget").Select(load => load.ClassId)];
        Assert.Equal(2, widgets.Distinct().Count());
        Assert.Equal(2, widgets.Select(id => heap.Classes[id].Loader).Distinct().Count());
        Assert.DoesNotContain(0, widgets.Select(id => heap.Classes[id].Loader));

        Assert.Contains("java/lang/ref/WeakReference", heap.ClassNames);
        Assert.Contains("java/lang/ref/SoftReference", heap.ClassNames);
        Assert.Contains("java/lang/ref/PhantomReference", heap.ClassNames);
        Assert.Contains("java/lang/ref/Finalizer", heap.ClassNames);
        HashSet<long> strong = heap.Reachable(followWeak: false);
        HashSet<long> withWeak = heap.Reachable(followWeak: true);
        foreach (string reference in new[] { "java/lang/ref/WeakReference", "java/lang/ref/SoftReference", "java/lang/ref/PhantomReference", "java/lang/ref/Finalizer" })
        {
            long[] holders = [.. heap.Instances.Where(pair => heap.NameOf(pair.Value.ClassId) == reference).Select(pair => pair.Key)];
            Assert.Equal(reference == "java/lang/ref/WeakReference" ? 2 : 1, holders.Length);
            Assert.All(holders, holder => Assert.Contains(holder, strong));
            Assert.All(holders, holder => Assert.NotEqual(0, heap.References(holder)[0]));
        }
        long[] weakReferents = [.. heap.Instances.Where(pair => heap.NameOf(pair.Value.ClassId) == "java/lang/ref/WeakReference").Select(pair => heap.References(pair.Key)[0])];
        Assert.Contains(weakReferents, referent => strong.Contains(referent));
        Assert.Contains(weakReferents, referent => !strong.Contains(referent) && withWeak.Contains(referent));
        foreach (string reference in new[] { "java/lang/ref/SoftReference", "java/lang/ref/PhantomReference", "java/lang/ref/Finalizer" })
        {
            long referent = heap.References(Assert.Single(heap.Instances, pair => heap.NameOf(pair.Value.ClassId) == reference).Key)[0];
            Assert.DoesNotContain(referent, strong);
            Assert.Contains(referent, withWeak);
        }

        long[] nodes = [.. heap.Instances.Where(pair => heap.NameOf(pair.Value.ClassId) == "app/Node").Select(pair => pair.Key)];
        Assert.Equal(2, nodes.Length);
        Assert.Equal(nodes[1], heap.References(nodes[0])[0]);
        Assert.Equal(nodes[0], heap.References(nodes[1])[0]);

        long[] boxes = [.. heap.Instances.Where(pair => heap.NameOf(pair.Value.ClassId) == "app/Box").Select(pair => pair.Key)];
        Assert.Equal(4, boxes.Length);
        Dictionary<long, long[]> edges = boxes.ToDictionary(id => id, heap.References);
        long top = Assert.Single(boxes, id => edges[id][0] != 0 && edges.ContainsKey(edges[id][0]) && edges[id][1] != 0 && edges.ContainsKey(edges[id][1]) && edges[id][0] != edges[id][1]);
        Assert.Equal(edges[edges[top][0]][0], edges[edges[top][1]][0]);
        Assert.NotEqual(0, edges[edges[top][0]][0]);

        Assert.Equal([0x01, 0x02, 0x03, 0x05, 0x08], heap.Roots.Order().ToArray());
        Assert.Equal([1, 2, 3], heap.PrimitiveInts);
        (long arrayId, long[] values) = Assert.Single(heap.ObjectArrays);
        Assert.Equal(2, values.Length);
        Assert.All(values, value => Assert.Contains(value, nodes));
        long[] widgetObjects = [.. heap.Instances.Where(pair => heap.NameOf(pair.Value.ClassId) == "app/Widget").Select(pair => pair.Key)];
        Assert.Equal(2, widgetObjects.Length);
        Assert.All(widgetObjects, widget => Assert.Contains(widget, strong));
        Assert.Contains(heap.PrimitiveArrayId, strong);
        Assert.Contains(arrayId, strong);
    }

    private static void WalkChunks(byte[] file)
    {
        int offset = 0;
        while (offset + 68 <= file.Length)
        {
            Assert.Equal(new byte[] { (byte)'F', (byte)'L', (byte)'R', 0 }, file.AsSpan(offset, 4).ToArray());
            Assert.Equal(2, BinaryPrimitives.ReadUInt16BigEndian(file.AsSpan(offset + 4, 2)));
            long chunk = BinaryPrimitives.ReadInt64BigEndian(file.AsSpan(offset + 8, 8));
            Assert.InRange(chunk, 68, file.Length - offset);
            offset += (int)chunk;
        }
        Assert.Equal(file.Length, offset);
    }

    private sealed class Heap
    {
        public int IdSize { get; private set; }
        public List<(int ClassId, string Name)> Loads { get; } = [];
        public Dictionary<int, ClassDump> Classes { get; } = [];
        public Dictionary<long, InstanceDump> Instances { get; } = [];
        public List<int> Roots { get; } = [];
        public List<long> RootObjects { get; } = [];
        public int[] PrimitiveInts { get; private set; } = [];
        public long PrimitiveArrayId { get; private set; }
        public List<(long Id, long[] Values)> ObjectArrays { get; } = [];
        public IEnumerable<string> ClassNames => Loads.Select(load => load.Name);

        public string NameOf(int classId) => Loads.Single(load => load.ClassId == classId).Name;

        public long[] References(long id)
        {
            InstanceDump instance = Instances[id];
            List<(string Name, int Type)> fields = [];
            for (int type = instance.ClassId; type != 0; type = Classes[type].Super)
            {
                fields.AddRange(Classes[type].Fields);
            }
            long[] values = new long[fields.Count];
            int at = 0;
            foreach ((string _, int kind) in fields)
            {
                Assert.Equal(2, kind);
                values[at / 8] = BinaryPrimitives.ReadInt64BigEndian(instance.Data.AsSpan(at, 8));
                at += 8;
            }
            Assert.Equal(instance.Data.Length, at);
            return values;
        }

        public HashSet<long> Reachable(bool followWeak)
        {
            HashSet<long> seen = [];
            Stack<long> pending = new(RootObjects);
            while (pending.TryPop(out long obj))
            {
                if (obj == 0 || !seen.Add(obj))
                {
                    continue;
                }
                if (Instances.TryGetValue(obj, out InstanceDump? found) && found is { } instance)
                {
                    string name = NameOf(instance.ClassId);
                    bool reference = name is "java/lang/ref/WeakReference" or "java/lang/ref/SoftReference" or "java/lang/ref/PhantomReference" or "java/lang/ref/Finalizer";
                    long[] values = References(obj);
                    for (int i = 0; i < values.Length; i++)
                    {
                        if (values[i] == 0 || (reference && i == 0 && !followWeak))
                        {
                            continue;
                        }
                        pending.Push(values[i]);
                    }
                }
                foreach ((long id, long[] elements) in ObjectArrays)
                {
                    if (id != obj)
                    {
                        continue;
                    }
                    foreach (long element in elements)
                    {
                        pending.Push(element);
                    }
                }
            }
            return seen;
        }

        public static Heap Read(byte[] file)
        {
            ReadOnlySpan<byte> header = "JAVA PROFILE 1.0.2\0"u8;
            Assert.True(file.AsSpan().StartsWith(header));
            Heap heap = new() { IdSize = BinaryPrimitives.ReadInt32BigEndian(file.AsSpan(header.Length, 4)) };
            Assert.Equal(8, heap.IdSize);
            Dictionary<long, string> strings = [];
            int at = header.Length + 4 + 8;
            ReadOnlyMemory<byte> segment = default;
            bool ended = false;
            while (at < file.Length)
            {
                int tag = file[at];
                int length = BinaryPrimitives.ReadInt32BigEndian(file.AsSpan(at + 5, 4));
                at += 9;
                ReadOnlySpan<byte> body = file.AsSpan(at, length);
                at += length;
                if (tag == 0x01)
                {
                    strings[BinaryPrimitives.ReadInt64BigEndian(body)] = Encoding.UTF8.GetString(body[8..]);
                }
                else if (tag == 0x02)
                {
                    int classId = (int)BinaryPrimitives.ReadInt64BigEndian(body[4..]);
                    long name = BinaryPrimitives.ReadInt64BigEndian(body[16..]);
                    heap.Loads.Add((classId, strings[name]));
                }
                else if (tag == 0x1C)
                {
                    segment = file.AsMemory(at - length, length);
                }
                else if (tag == 0x2C)
                {
                    ended = true;
                    Assert.Equal(0, length);
                }
                else
                {
                    throw new InvalidDataException($"record {tag:X}");
                }
            }
            Assert.True(ended);
            ReadSegment(heap, segment.Span, strings);
            return heap;
        }

        private static void ReadSegment(Heap heap, ReadOnlySpan<byte> segment, Dictionary<long, string> strings)
        {
            int pos = 0;
            while (pos < segment.Length)
            {
                int kind = segment[pos++];
                switch (kind)
                {
                    case 0x01:
                        heap.RootObjects.Add(BinaryPrimitives.ReadInt64BigEndian(segment[pos..]));
                        pos += 16;
                        heap.Roots.Add(kind);
                        break;
                    case 0x02 or 0x03 or 0x08:
                        heap.RootObjects.Add(BinaryPrimitives.ReadInt64BigEndian(segment[pos..]));
                        pos += 16;
                        heap.Roots.Add(kind);
                        break;
                    case 0x05:
                        pos += 8;
                        heap.Roots.Add(kind);
                        break;
                    case 0x20:
                        int classId = (int)BinaryPrimitives.ReadInt64BigEndian(segment[pos..]);
                        pos += 12;
                        int super = (int)BinaryPrimitives.ReadInt64BigEndian(segment[pos..]);
                        int loader = (int)BinaryPrimitives.ReadInt64BigEndian(segment[(pos + 8)..]);
                        pos += 16 + 32;
                        pos += 4;
                        Assert.Equal(0, BinaryPrimitives.ReadUInt16BigEndian(segment[pos..]));
                        pos += 2;
                        int statics = BinaryPrimitives.ReadUInt16BigEndian(segment[pos..]);
                        pos += 2;
                        for (int i = 0; i < statics; i++)
                        {
                            pos += 8;
                            int field = segment[pos++];
                            pos += field == 2 ? 8 : Width(field);
                        }
                        int count = BinaryPrimitives.ReadUInt16BigEndian(segment[pos..]);
                        pos += 2;
                        List<(string, int)> fields = [];
                        for (int i = 0; i < count; i++)
                        {
                            long name = BinaryPrimitives.ReadInt64BigEndian(segment[pos..]);
                            int field = segment[pos + 8];
                            pos += 9;
                            fields.Add((strings[name], field));
                        }
                        heap.Classes[classId] = new ClassDump(super, loader, fields);
                        break;
                    case 0x21:
                        long obj = BinaryPrimitives.ReadInt64BigEndian(segment[pos..]);
                        pos += 12;
                        int type = (int)BinaryPrimitives.ReadInt64BigEndian(segment[pos..]);
                        pos += 8;
                        int bytes = BinaryPrimitives.ReadInt32BigEndian(segment[pos..]);
                        pos += 4;
                        heap.Instances[obj] = new InstanceDump(type, segment.Slice(pos, bytes).ToArray());
                        pos += bytes;
                        break;
                    case 0x22:
                        long array = BinaryPrimitives.ReadInt64BigEndian(segment[pos..]);
                        pos += 12;
                        int elements = BinaryPrimitives.ReadInt32BigEndian(segment[pos..]);
                        pos += 12;
                        long[] values = new long[elements];
                        for (int i = 0; i < elements; i++)
                        {
                            values[i] = BinaryPrimitives.ReadInt64BigEndian(segment[pos..]);
                            pos += 8;
                        }
                        heap.ObjectArrays.Add((array, values));
                        break;
                    case 0x23:
                        heap.PrimitiveArrayId = BinaryPrimitives.ReadInt64BigEndian(segment[pos..]);
                        pos += 12;
                        int length = BinaryPrimitives.ReadInt32BigEndian(segment[pos..]);
                        pos += 4;
                        Assert.Equal(10, segment[pos++]);
                        int[] ints = new int[length];
                        for (int i = 0; i < length; i++)
                        {
                            ints[i] = BinaryPrimitives.ReadInt32BigEndian(segment[pos..]);
                            pos += 4;
                        }
                        heap.PrimitiveInts = ints;
                        break;
                    default:
                        throw new InvalidDataException($"sub-record {kind:X} at {pos}");
                }
            }
        }

        private static int Width(int type) => type switch
        {
            4 or 8 => 1,
            5 or 9 => 2,
            6 or 10 => 4,
            7 or 11 => 8,
            _ => throw new InvalidDataException($"type {type}"),
        };
    }

    private sealed record ClassDump(int Super, int Loader, List<(string Name, int Type)> Fields);

    private sealed record InstanceDump(int ClassId, byte[] Data);
}
