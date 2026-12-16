using System.Buffers.Binary;
using System.Text;

namespace WayfarerWanderer.Jvm;

/// <summary>Reads what Wayfarer needs of a class file (The Java Virtual Machine Specification, chapter 4).</summary>
internal static class ClassFiles
{
    /// <summary>The name of the source a class was compiled of (its <c>SourceFile</c> attribute); null where it says none, and
    /// for what is no class file.</summary>
    public static string? SourceFile(ReadOnlySpan<byte> file)
    {
        try
        {
            if (BinaryPrimitives.ReadUInt32BigEndian(file) != 0xCAFEBABE) return null;
            int at = 8;
            int count = U2(file, ref at);
            int[] constants = new int[count];
            for (int index = 1; index < count; index++)
            {
                constants[index] = at;
                int tag = file[at++];
                switch (tag)
                {
                    case 1: at += 2 + BinaryPrimitives.ReadUInt16BigEndian(file[at..]); break;
                    // A long and a double take two places.
                    case 5 or 6: at += 8; index++; break;
                    case 3 or 4 or 9 or 10 or 11 or 12 or 17 or 18: at += 4; break;
                    case 15: at += 3; break;
                    case 7 or 8 or 16 or 19 or 20: at += 2; break;
                    default: return null;
                }
            }
            at += 6;
            int interfaces = U2(file, ref at);
            at += interfaces * 2;
            for (int members = 0; members < 2; members++)
            {
                for (int left = U2(file, ref at); left > 0; left--)
                {
                    at += 6;
                    for (int attributes = U2(file, ref at); attributes > 0; attributes--) Skip(file, ref at);
                }
            }
            for (int attributes = U2(file, ref at); attributes > 0; attributes--)
            {
                int start = at;
                if (Text(file, constants[U2(file, ref start)]) == "SourceFile")
                {
                    start += 4;
                    return Text(file, constants[U2(file, ref start)]);
                }
                Skip(file, ref at);
            }
            return null;
        }
        catch (Exception cut) when (cut is ArgumentOutOfRangeException or IndexOutOfRangeException)
        {
            return null;
        }
    }

    private static int U2(ReadOnlySpan<byte> file, ref int at)
    {
        int value = BinaryPrimitives.ReadUInt16BigEndian(file[at..]);
        at += 2;
        return value;
    }

    private static void Skip(ReadOnlySpan<byte> file, ref int at) => at += 6 + checked((int)BinaryPrimitives.ReadUInt32BigEndian(file[(at + 2)..]));

    private static string? Text(ReadOnlySpan<byte> file, int constant) =>
        constant > 0 && file[constant] == 1 ? Encoding.UTF8.GetString(file.Slice(constant + 3, BinaryPrimitives.ReadUInt16BigEndian(file[(constant + 1)..]))) : null;
}
