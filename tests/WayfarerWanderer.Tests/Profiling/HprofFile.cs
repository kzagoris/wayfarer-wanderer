using System.Buffers.Binary;
using System.Text;

namespace WayfarerWanderer.Tests.Profiling;

/// <summary>Writes heap dumps for tests, part by part: ids of 4 or 8 bytes, and the heap in as many records as asked.</summary>
internal sealed class HprofFile(int idSize = 8, string version = "1.0.2")
{
    public const byte Object = 2;
    public const byte Byte = 8;
    public const byte Int = 10;
    public const byte Long = 11;
    private const byte Heap = 0x0C;
    private const byte Segment = 0x1C;

    private readonly MemoryStream before = new();
    private readonly Dictionary<string, ulong> strings = [];
    private readonly List<byte[]> segments = [];
    private MemoryStream heap = new();
    private uint serial;

    public ulong Text(string text)
    {
        if (!strings.TryGetValue(text, out ulong id))
        {
            id = strings[text] = 0x9000 + (ulong)strings.Count;
            Record(before, 0x01, [.. Id(id), .. Encoding.UTF8.GetBytes(text)]);
        }
        return id;
    }

    /// <summary>A class: named, described in the heap, with its static and its own fields.</summary>
    public HprofFile Class(ulong id, string name, ulong super = 0, ulong loader = 0, (string Name, byte Type, ulong Value)[]? statics = null, params (string Name, byte Type)[] fields)
    {
        Record(before, 0x02, [.. U4(++serial), .. Id(id), .. U4(0), .. Id(Text(name))]);
        statics ??= [];
        return Part([0x20, .. Id(id), .. U4(0), .. Id(super), .. Id(loader), .. Id(0), .. Id(0), .. Id(0), .. Id(0), .. U4(0), 0, 0,
            .. U2(statics.Length), .. statics.SelectMany(s => (byte[])[.. Id(Text(s.Name)), s.Type, .. Value(s.Type, s.Value)]),
            .. U2(fields.Length), .. fields.SelectMany(f => (byte[])[.. Id(Text(f.Name)), f.Type])]);
    }

    public HprofFile Instance(ulong id, ulong type, params (byte Type, ulong Value)[] values)
    {
        byte[] data = [.. values.SelectMany(v => Value(v.Type, v.Value))];
        return Part([0x21, .. Id(id), .. U4(0), .. Id(type), .. U4((uint)data.Length), .. data]);
    }

    public HprofFile Array(ulong id, ulong type, params ulong[] elements) =>
        Part([0x22, .. Id(id), .. U4(0), .. U4((uint)elements.Length), .. Id(type), .. elements.SelectMany(Id)]);

    public HprofFile Bytes(ulong id, int count) => Part([0x23, .. Id(id), .. U4(0), .. U4((uint)count), Byte, .. new byte[count]]);

    /// <summary>A root of a kind whose record is an id and some numbers after it.</summary>
    public HprofFile Root(byte kind, ulong target, params uint[] numbers) => Part([kind, .. Id(target), .. numbers.SelectMany(U4)]);

    public HprofFile JniGlobal(ulong target) => Part([0x01, .. Id(target), .. Id(1)]);

    /// <summary>Bytes as they are, in the heap.</summary>
    public HprofFile Part(byte[] bytes)
    {
        heap.Write(bytes);
        return this;
    }

    /// <summary>Ends the heap's record here: what follows is in another.</summary>
    public HprofFile Cut()
    {
        segments.Add(heap.ToArray());
        heap = new MemoryStream();
        return this;
    }

    /// <summary>A record of the dump before its heap.</summary>
    public HprofFile Other(byte tag, byte[] body)
    {
        Record(before, tag, body);
        return this;
    }

    public byte[] Build(bool segmented = true)
    {
        if (heap.Length > 0)
        {
            Cut();
        }
        MemoryStream all = new();
        all.Write(Encoding.ASCII.GetBytes($"JAVA PROFILE {version}\0"));
        all.Write(U4((uint)idSize));
        all.Write([0, 0, 1, 0x99, 0, 0, 0, 0]);
        all.Write(before.ToArray());
        foreach (byte[] segment in segments)
        {
            Record(all, segmented ? Segment : Heap, segment);
        }
        if (segmented)
        {
            Record(all, 0x2C, []);
        }
        return all.ToArray();
    }

    public byte[] Id(ulong id) => idSize == 4 ? U4((uint)id) : U8(id);

    public static byte[] U4(uint value)
    {
        byte[] bytes = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
        return bytes;
    }

    private static byte[] U2(int value) => [(byte)(value >> 8), (byte)value];

    private static byte[] U8(ulong value)
    {
        byte[] bytes = new byte[8];
        BinaryPrimitives.WriteUInt64BigEndian(bytes, value);
        return bytes;
    }

    private byte[] Value(byte type, ulong value) => type switch
    {
        Object => Id(value),
        Byte => [(byte)value],
        Int => U4((uint)value),
        _ => U8(value),
    };

    private static void Record(MemoryStream into, byte tag, byte[] body)
    {
        into.WriteByte(tag);
        into.Write(U4(0));
        into.Write(U4((uint)body.Length));
        into.Write(body);
    }
}
