using System.Buffers;
using System.Globalization;
using System.Text;

namespace WayfarerWanderer.Jvm.Profiling;

/// <summary>How much of a recording one read takes in. <see cref="Default"/> is <see cref="ProfilingBudgets"/>. The same
/// limits are given to <c>JfrReader</c>, which leaves out what does not fit and counts it, and to
/// <see cref="JfrProtocol"/>, which refuses output past them.</summary>
internal sealed record JfrReadLimits(int Frames, int Stacks, long StackFrames, int Samples, int Rows, int Strings, long Bytes, int LineLength)
{
    public static JfrReadLimits Default { get; } = new(ProfilingBudgets.MaxFrames, ProfilingBudgets.MaxStacks, ProfilingBudgets.MaxStackFrames,
        ProfilingBudgets.MaxSamples, ProfilingBudgets.MaxEvents, ProfilingBudgets.MaxStrings, ProfilingBudgets.MaxProtocolBytes, ProfilingBudgets.MaxProtocolLine);
}

/// <summary>Takes in what <c>JfrReader</c> writes, a line at a time, and makes a <see cref="ProfileRecording"/> of it. Each
/// limit is checked before the record it bounds is kept.</summary>
internal sealed class JfrProtocol(string path, JfrReadLimits limits)
{
    private const string Header = "WJFR\t2";
    private const string CutOff = "The recording was cut off before any event could be read.";

    private readonly List<JvmExecutionLocation> frames = [];
    private readonly List<int[]> stacks = [];
    private readonly Dictionary<long, ProfileThread> threads = [];
    private readonly List<ProfileSample> samples = [];
    private readonly List<string?> types = [];
    private readonly List<bool> estimated = [];
    private readonly List<AllocationOrigin> origins = [];
    private readonly List<long> periods = [];
    private readonly List<LostSamples> lost = [];
    private readonly Dictionary<long, GcBuild> collections = [];
    private readonly List<(long Id, string Name, long Start, long Duration)> pauses = [];
    private readonly Dictionary<string, EventBuild> events = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> strings = new(StringComparer.Ordinal);
    private bool begun;
    private bool ended;
    private bool truncated;
    private long bytes;
    private long stackFrames;
    private int rows;
    private long droppedFrames;
    private long droppedStacks;
    private long droppedSamples;
    private long droppedEvents;
    private long droppedStrings;
    private long untimedLost;

    /// <summary>Reads <paramref name="output"/> to its end. Nothing read is kept but the records. A line past the limit, or
    /// output past the byte limit, stops the read.</summary>
    public async Task ReadAsync(TextReader output, CancellationToken cancel)
    {
        char[] buffer = ArrayPool<char>.Shared.Rent(32 * 1024);
        StringBuilder carried = new();
        try
        {
            while (true)
            {
                cancel.ThrowIfCancellationRequested();
                int read = await output.ReadAsync(buffer.AsMemory(), cancel).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }
                bytes += Encoding.UTF8.GetByteCount(buffer, 0, read);
                Within(bytes, limits.Bytes);
                Take(buffer.AsSpan(0, read), carried);
            }
            if (carried.Length > 0)
            {
                Line(carried.ToString());
            }
        }
        finally
        {
            ArrayPool<char>.Shared.Return(buffer);
        }
    }

    private void Take(ReadOnlySpan<char> text, StringBuilder carried)
    {
        while (text.IndexOf('\n') is var end and >= 0)
        {
            Within(carried.Length + (long)end, limits.LineLength);
            if (carried.Length > 0)
            {
                carried.Append(text[..end]);
                Line(carried.ToString());
                carried.Clear();
            }
            else
            {
                Line(text[..end].ToString());
            }
            text = text[(end + 1)..];
        }
        Within(carried.Length + (long)text.Length, limits.LineLength);
        carried.Append(text);
    }

    /// <summary>Takes one line. Lines of a kind this does not know are passed over.</summary>
    internal void Line(string line)
    {
        line = line.TrimEnd('\r');
        if (line.Length == 0)
        {
            return;
        }
        if (!begun)
        {
            if (line != Header)
            {
                throw new ProfilerMisread("The recording reader spoke a protocol this version does not read.");
            }
            begun = true;
            return;
        }
        string[] field = line.Split('\t');
        for (int i = 0; i < field.Length; i++)
        {
            field[i] = Unescape(field[i]);
        }
        switch (field[0])
        {
            case "error":
                throw new ProfilerFileMisread(field.Length > 1 && field[1].Length > 0 ? field[1] : CutOff);
            case "thread" when field.Length >= 4 && Number(field[1], out long thread):
                Row();
                threads[thread] = new ProfileThread(thread, field[3].Length == 0 ? ProfileRecording.Unnamed(thread) : Kept(field[3]), field[2] == "1");
                break;
            case "frame" when field.Length >= 8:
                Within(frames.Count + 1, limits.Frames);
                Next(field[1], frames.Count);
                frames.Add(Frame(field));
                break;
            case "stack" when field.Length >= 3:
                Within(stacks.Count + 1, limits.Stacks);
                Next(field[1], stacks.Count);
                stacks.Add(Stack(field[2]));
                break;
            case "sample" when field.Length >= 11:
                Sample(field);
                break;
            case "lost" when field.Length >= 3 && Number(field[1], out long lostAt) && Number(field[2], out long lostCount):
                Row();
                lost.Add(new LostSamples(lostAt, lostCount));
                break;
            case "gc" when field.Length >= 7 && Number(field[1], out long gc):
                Row();
                GcBuild collection = Collection(gc);
                collection.Name = field[2].Length == 0 ? collection.Name : Kept(field[2]);
                collection.Cause = field[3].Length == 0 ? collection.Cause : Kept(field[3]);
                collection.Start = Positive(field[4]);
                collection.Duration = Positive(field[5]);
                collection.Pauses = Positive(field[6]);
                break;
            case "pause" when field.Length >= 5 && Number(field[1], out long paused):
                Row();
                pauses.Add((paused, field[2].Length == 0 ? "pause" : Kept(field[2]), Positive(field[3]), Positive(field[4])));
                break;
            case "heap" when field.Length >= 4 && Number(field[1], out long heap):
                Row();
                if (field[2].Contains("Before", StringComparison.OrdinalIgnoreCase))
                {
                    Collection(heap).Before ??= Positive(field[3]);
                }
                else if (field[2].Contains("After", StringComparison.OrdinalIgnoreCase))
                {
                    Collection(heap).After = Positive(field[3]);
                }
                break;
            case "row" when field.Length >= 6:
                Row();
                Event(field[1]).Rows.Add(new JfrEventEntry(Positive(field[2]), Number(field[3], out long rowThread) ? rowThread : null, Positive(field[4]), field[5]));
                break;
            case "event" when field.Length >= 5:
                EventBuild summary = Event(field[1]);
                summary.Label = field[2].Length == 0 ? summary.Label : Kept(field[2]);
                summary.Count = Positive(field[3]);
                summary.Duration = Positive(field[4]);
                break;
            case "meta" when field.Length >= 8:
                truncated = field[1] == "1";
                droppedFrames = Positive(field[2]);
                droppedStacks = Positive(field[3]);
                droppedSamples += Positive(field[4]);
                droppedEvents = Positive(field[5]);
                droppedStrings = Positive(field[6]);
                untimedLost = Positive(field[7]);
                break;
            case "end":
                ended = true;
                break;
        }
    }

    /// <summary>The recording read, its times relative to the first complete chunk, falling back to the earliest event. Output that stopped before its end is a
    /// recording cut off there, or no recording where it holds nothing.</summary>
    public ProfileRecording Finish(CancellationToken cancel, JfrChunks chunks = default)
    {
        if (!begun)
        {
            throw new ProfilerMisread("The recording reader wrote nothing.");
        }
        if (!ended && samples.Count == 0 && collections.Count == 0)
        {
            throw new ProfilerFileMisread(CutOff);
        }
        long origin = Origin(chunks.StartNs);
        cancel.ThrowIfCancellationRequested();
        for (int i = 0; i < samples.Count; i++)
        {
            samples[i] = samples[i] with { TimestampNanos = samples[i].TimestampNanos - origin };
        }
        for (int i = 0; i < lost.Count; i++)
        {
            lost[i] = lost[i] with { TimestampNanos = lost[i].TimestampNanos - origin };
        }
        cancel.ThrowIfCancellationRequested();
        List<GcCollection> gc = [.. collections.OrderBy(pair => pair.Key).Select(pair => new GcCollection(new GcId(pair.Key), pair.Value.Name, pair.Value.Cause,
            pair.Value.Start < 0 ? 0 : pair.Value.Start - origin, pair.Value.Duration, pair.Value.Pauses, pair.Value.Before, pair.Value.After))];
        List<GcPhasePause> phases = [.. pauses.Select(pause => new GcPhasePause(new GcId(pause.Id), pause.Name, pause.Start - origin, pause.Duration))];
        List<JfrEventTypeSummary> summaries = [];
        foreach (EventBuild build in events.Values.OrderBy(item => item.Type, StringComparer.Ordinal))
        {
            cancel.ThrowIfCancellationRequested();
            for (int i = 0; i < build.Rows.Count; i++)
            {
                build.Rows[i] = build.Rows[i] with { TimestampNanos = build.Rows[i].TimestampNanos - origin };
            }
            summaries.Add(new JfrEventTypeSummary(build.Type, build.Label, Math.Max(build.Count, build.Rows.Count), build.Duration, build.Rows));
        }
        return new ProfileRecording(path, truncated || !ended, droppedFrames, droppedStacks, droppedSamples, droppedEvents, droppedStrings, untimedLost,
            [.. threads.Values.OrderBy(thread => thread.JavaThreadId)], frames, stacks, samples, types, estimated, gc, phases, summaries, lost, periods, origins, Math.Max(0, chunks.EndNs - origin));
    }

    private void Sample(string[] field)
    {
        if (!Kind(field[1], out ProfileMetricKind kind) || !Number(field[2], out long time) || !Number(field[3], out long thread)
            || !Number(field[4], out long stack) || stack >= stacks.Count || !Number(field[5], out long weight))
        {
            droppedSamples++;
            return;
        }
        Within(samples.Count + 1, limits.Samples);
        samples.Add(new ProfileSample(time, thread, (int)stack, kind, weight, field[7] == "1", field[8] == "1"));
        periods.Add(Positive(field[6]));
        AllocationOrigin origin = kind != ProfileMetricKind.AllocatedBytes ? AllocationOrigin.None
            : field[9] switch
            {
                "2" => AllocationOrigin.NativeMalloc,
                "1" => AllocationOrigin.JavaEstimated,
                _ => AllocationOrigin.JavaSampled,
            };
        // ObjectAllocationSample.weight is an estimate too. Origin still distinguishes overlapping event families.
        estimated.Add(origin != AllocationOrigin.None);
        origins.Add(origin);
        types.Add(field[10].Length == 0 ? null : Kept(field[10]));
    }

    private JvmExecutionLocation Frame(string[] field) => new(
        new JvmMethodId(Number(field[2], out long loader) ? loader : 0, Kept(field[3]), field[4].Length == 0 ? "unknown" : Kept(field[4]),
            field[5].Length == 0 ? "()V" : Kept(field[5])),
        Number(field[6], out long line) ? (int)Math.Min(line, int.MaxValue) : JvmExecutionLocation.UnknownLine,
        Number(field[7], out long bytecode) ? (int)Math.Min(bytecode, int.MaxValue) : JvmExecutionLocation.UnknownBytecode,
        field.Length > 8 && field[8].Length > 0 ? Kept(field[8]) : null);

    private int[] Stack(string text)
    {
        if (text.Length == 0)
        {
            return [];
        }
        int count = text.AsSpan().Count(',') + 1;
        Within(stackFrames + count, limits.StackFrames);
        stackFrames += count;
        int[] stack = new int[count];
        int at = 0;
        foreach (Range part in text.AsSpan().Split(','))
        {
            if (!int.TryParse(text.AsSpan(part), NumberStyles.None, CultureInfo.InvariantCulture, out int frame) || frame >= frames.Count)
            {
                throw new ProfilerMisread("The recording reader named a frame that was not in the recording.");
            }
            stack[at++] = frame;
        }
        return stack;
    }

    private long Origin(long? chunkStart)
    {
        long origin = chunkStart ?? long.MaxValue;
        foreach (ProfileSample sample in samples)
        {
            origin = Math.Min(origin, sample.TimestampNanos);
        }
        foreach (LostSamples gone in lost)
        {
            origin = Math.Min(origin, gone.TimestampNanos);
        }
        foreach (GcBuild collection in collections.Values.Where(collection => collection.Start >= 0))
        {
            origin = Math.Min(origin, collection.Start);
        }
        foreach ((long _, string _, long start, long _) in pauses)
        {
            origin = Math.Min(origin, start);
        }
        foreach (JfrEventEntry row in events.Values.SelectMany(build => build.Rows))
        {
            origin = Math.Min(origin, row.TimestampNanos);
        }
        return origin == long.MaxValue ? 0 : origin;
    }

    /// <summary>One more of the rows that are neither a frame, a stack nor a sample.</summary>
    private void Row() => Within(++rows, limits.Rows);

    /// <summary>The one copy of a name the recording repeats.</summary>
    private string Kept(string text)
    {
        if (text.Length == 0)
        {
            return text;
        }
        if (!strings.TryGetValue(text, out string? kept))
        {
            Within(strings.Count + 1, limits.Strings);
            strings[text] = kept = text;
        }
        return kept;
    }

    private GcBuild Collection(long id)
    {
        if (!collections.TryGetValue(id, out GcBuild? build))
        {
            collections[id] = build = new GcBuild();
        }
        return build;
    }

    private EventBuild Event(string type)
    {
        type = type.Length == 0 ? "(event)" : Kept(type);
        if (!events.TryGetValue(type, out EventBuild? build))
        {
            events[type] = build = new EventBuild(type);
        }
        return build;
    }

    private static void Within(long count, long limit)
    {
        if (count > limit)
        {
            throw new ProfilerFailure("This recording is larger than the profiler holds.");
        }
    }

    private static void Next(string id, int expected)
    {
        if (!Number(id, out long given) || given != expected)
        {
            throw new ProfilerMisread("The recording reader numbered a frame or a stack out of order.");
        }
    }

    private static bool Number(string text, out long value) =>
        long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value);

    private static long Positive(string text) => Number(text, out long value) ? value : 0;

    private static bool Kind(string name, out ProfileMetricKind kind)
    {
        (bool known, kind) = name switch
        {
            "Execution" => (true, ProfileMetricKind.ExecutionSamples),
            "Native" => (true, ProfileMetricKind.NativeSamples),
            "CpuTime" => (true, ProfileMetricKind.CpuTimeSamples),
            "Wall" => (true, ProfileMetricKind.WallClockSamples),
            "Alloc" => (true, ProfileMetricKind.AllocatedBytes),
            "Contention" => (true, ProfileMetricKind.ContentionNs),
            _ => (false, default),
        };
        return known;
    }

    private static string Unescape(string text)
    {
        if (!text.Contains('\\'))
        {
            return text;
        }
        StringBuilder built = new(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] != '\\' || i + 1 == text.Length)
            {
                built.Append(text[i]);
                continue;
            }
            i++;
            built.Append(text[i] switch
            {
                't' => '\t',
                'n' => '\n',
                'r' => '\r',
                _ => text[i],
            });
        }
        return built.ToString();
    }

    private sealed class GcBuild
    {
        public string Name { get; set; } = "GC";

        public string Cause { get; set; } = "Unknown";

        /// <summary>When it began, or -1 where only its heap sizes were recorded.</summary>
        public long Start { get; set; } = -1;

        public long Duration { get; set; }

        public long Pauses { get; set; }

        public long? Before { get; set; }

        public long? After { get; set; }
    }

    private sealed class EventBuild(string type)
    {
        public string Type { get; } = type;

        public string Label { get; set; } = type;

        public long Count { get; set; }

        public long Duration { get; set; }

        public List<JfrEventEntry> Rows { get; } = [];
    }
}
