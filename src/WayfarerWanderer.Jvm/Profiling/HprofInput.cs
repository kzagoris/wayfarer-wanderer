using System.Buffers.Binary;

namespace WayfarerWanderer.Jvm.Profiling;

/// <summary>An HPROF's bytes, big-endian, read forward through a buffer of one size. Every read is measured first against
/// the end of the record it is in (<see cref="Within"/>), so no length the file gives is believed past the file itself.</summary>
internal sealed class HprofInput : IDisposable
{
    private readonly FileStream file;
    private readonly byte[] buffer = new byte[1 << 18];
    private readonly Action<long>? at;
    private readonly CancellationToken cancel;
    private long start;
    private int next;
    private int filled;
    private long limit;

    /// <param name="at">Told where the reading is, each time the buffer is filled.</param>
    public HprofInput(string path, Action<long>? at, CancellationToken cancel)
    {
        file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 0, FileOptions.SequentialScan);
        Length = limit = file.Length;
        this.at = at;
        this.cancel = cancel;
    }

    public long Length { get; }

    /// <summary>The bytes an object id takes: 4 or 8, as the header says.</summary>
    public int IdSize { get; set; } = 8;

    public long Position => start + next;

    /// <summary>What is left to the end of the record read, or of the file.</summary>
    public long Left => limit - Position;

    /// <summary>From here on, reads end <paramref name="length"/> bytes further: the record whose body begins here.</summary>
    /// <exception cref="ProfilerFileMisread">The file ends before the record does.</exception>
    public void Within(long length)
    {
        limit = Length;
        if (length > Left)
        {
            throw new ProfilerFileMisread($"The heap dump is damaged or was not written to its end: a record at byte {Position} is longer than what is left of the file.");
        }
        limit = Position + length;
    }

    /// <summary>Past what is left of the record read, to the next.</summary>
    public void EndRecord()
    {
        Skip(Left);
        limit = Length;
    }

    /// <summary>Reads on from a place in the file.</summary>
    public void Seek(long position)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(position);
        limit = Length;
        if (position >= start && position <= start + filled)
        {
            next = (int)(position - start);
            return;
        }
        start = position;
        next = filled = 0;
    }

    public byte U1()
    {
        Need(1);
        return buffer[next++];
    }

    public int U2()
    {
        Need(2);
        int value = BinaryPrimitives.ReadUInt16BigEndian(buffer.AsSpan(next));
        next += 2;
        return value;
    }

    public uint U4()
    {
        Need(4);
        uint value = BinaryPrimitives.ReadUInt32BigEndian(buffer.AsSpan(next));
        next += 4;
        return value;
    }

    public ulong U8()
    {
        Need(8);
        ulong value = BinaryPrimitives.ReadUInt64BigEndian(buffer.AsSpan(next));
        next += 8;
        return value;
    }

    public ulong Id() => IdSize == 4 ? U4() : U8();

    public void Skip(long count)
    {
        if (count < 0 || count > Left)
        {
            throw Short();
        }
        if (count <= filled - next)
        {
            next += (int)count;
            return;
        }
        start = Position + count;
        next = filled = 0;
    }

    public void Read(Span<byte> into)
    {
        if (into.Length > Left)
        {
            throw Short();
        }
        while (into.Length > 0)
        {
            Need(1);
            int some = Math.Min(into.Length, filled - next);
            buffer.AsSpan(next, some).CopyTo(into);
            next += some;
            into = into[some..];
        }
    }

    public void Dispose() => file.Dispose();

    /// <summary>Whether two byte ranges of the file are identical, read directly without disturbing the stream's position
    /// or current record limit.</summary>
    public bool EqualBytes(long firstOffset, long secondOffset, long length)
    {
        if (length < 0 || firstOffset < 0 || secondOffset < 0
            || firstOffset > Length - length || secondOffset > Length - length)
        {
            return false;
        }
        Span<byte> a = stackalloc byte[512];
        Span<byte> b = stackalloc byte[512];
        long done = 0;
        while (done < length)
        {
            cancel.ThrowIfCancellationRequested();
            int chunk = (int)Math.Min(a.Length, length - done);
            if (!ReadExact(a[..chunk], firstOffset + done) || !ReadExact(b[..chunk], secondOffset + done))
            {
                return false;
            }
            if (!a[..chunk].SequenceEqual(b[..chunk]))
            {
                return false;
            }
            done += chunk;
        }
        return true;
    }

    private bool ReadExact(Span<byte> into, long offset)
    {
        int filledHere = 0;
        while (filledHere < into.Length)
        {
            int read = RandomAccess.Read(file.SafeFileHandle, into[filledHere..], offset + filledHere);
            if (read == 0)
            {
                return false;
            }
            filledHere += read;
        }
        return true;
    }

    private ProfilerFileMisread Short() => new($"The heap dump is damaged: a record ends in the middle of a value at byte {Position}.");

    /// <summary>Has the next few bytes in the buffer.</summary>
    private void Need(int count)
    {
        if (count > Left)
        {
            throw Short();
        }
        if (filled - next >= count)
        {
            return;
        }
        cancel.ThrowIfCancellationRequested();
        int kept = filled - next;
        buffer.AsSpan(next, kept).CopyTo(buffer);
        start += next;
        next = 0;
        filled = kept;
        while (filled < count)
        {
            int read = RandomAccess.Read(file.SafeFileHandle, buffer.AsSpan(filled), start + filled);
            if (read == 0)
            {
                throw new ProfilerFileMisread("The heap dump was cut short while it was read.");
            }
            filled += read;
        }
        at?.Invoke(start);
    }
}
