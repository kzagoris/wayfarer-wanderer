// From Passenger ebfb2ddc0514 src/Passenger.Profiler/WordedFailures.cs, MIT (notices/Passenger/LICENSE): plain English
// messages, with no Words table. The same kinds are caught where an InvalidOperationException, TimeoutException,
// IOException or PlatformNotSupportedException is.
namespace WayfarerWanderer.Jvm.Profiling;

/// <summary>Something the profiler could not do. Caught where an <see cref="InvalidOperationException"/> is.</summary>
public sealed class ProfilerFailure(string why, Exception? inner = null) : InvalidOperationException(why, inner)
{
    /// <summary>Why, in English, for the window and the log.</summary>
    public string Why { get; } = why;

    /// <summary>Whether the failure occurred because the debugger holds the target JVM paused.</summary>
    public bool IsPaused { get; init; }

    /// <summary>Whether <see cref="Why"/> is a Wayfarer-authored precondition message free of raw external process
    /// output, heap addresses, or command lines, and safe to return verbatim to an MCP agent.</summary>
    public bool IsSafeForAgent { get; init; }
}

/// <summary>A wait of the profiler's past its limit. Caught where a <see cref="TimeoutException"/> is.</summary>
public sealed class ProfilerTimeout(string why, Exception? inner = null) : TimeoutException(why, inner)
{
    /// <summary>Why, in English.</summary>
    public string Why { get; } = why;
}

/// <summary>What another process sent the profiler that does not read. Caught where an <see cref="IOException"/> is.</summary>
public sealed class ProfilerMisread(string why, Exception? inner = null) : IOException(why, inner)
{
    /// <summary>Why, in English.</summary>
    public string Why { get; } = why;
}

/// <summary>A file the profiler opened that is not what it should be. Caught where an <see cref="IOException"/> is.</summary>
public sealed class ProfilerFileMisread(string why) : IOException(why)
{
    /// <summary>Why, in English.</summary>
    public string Why { get; } = why;
}

/// <summary>What this system does not let the profiler do. Caught where a <see cref="PlatformNotSupportedException"/> is.</summary>
public sealed class ProfilerUnsupported(string why) : PlatformNotSupportedException(why)
{
    /// <summary>Why, in English.</summary>
    public string Why { get; } = why;
}
