using System.Buffers.Binary;

namespace WayfarerWanderer.Jvm.Profiling;

/// <summary>JFR chunk headers carry wall-clock boundaries even when the recorder emitted no events near them.
/// Retain the complete prefix of a cut recording. Never follow offsets beyond the original file length.</summary>
internal readonly record struct JfrChunks(bool Whole, long? StartNs, long EndNs)
{
    internal static JfrChunks Read(string file, CancellationToken cancel)
    {
        using FileStream stream = new(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        long size = stream.Length;
        Span<byte> header = stackalloc byte[48];
        long? start = null;
        long end = 0;
        long at = 0;
        while (at < size)
        {
            cancel.ThrowIfCancellationRequested();
            stream.Position = at;
            int read = stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);
            if (read < 16 || !header[..4].SequenceEqual("FLR\0"u8))
            {
                break;
            }
            long length = BinaryPrimitives.ReadInt64BigEndian(header[8..]);
            if (length < 16 || length > size - at)
            {
                break;
            }
            if (length >= header.Length && read == header.Length)
            {
                long first = BinaryPrimitives.ReadInt64BigEndian(header[32..]);
                long duration = BinaryPrimitives.ReadInt64BigEndian(header[40..]);
                if (first > 0 && duration > 0 && duration <= long.MaxValue - first)
                {
                    start = Math.Min(start ?? first, first);
                    end = Math.Max(end, first + duration);
                }
            }
            at += length;
        }
        return new JfrChunks(at > 0 && at == size, start, end);
    }
}
