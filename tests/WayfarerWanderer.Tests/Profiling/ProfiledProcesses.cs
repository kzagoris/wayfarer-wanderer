using System.Diagnostics;
using WayfarerWanderer.Jvm;
using WayfarerWanderer.Jvm.Profiling;

namespace WayfarerWanderer.Tests.Profiling;

/// <summary>A jcmd that answers as a test tells it to, and keeps what it was asked. Untold, it does all it is asked.</summary>
internal sealed class ToldJcmd : IChildProcessRunner
{
    /// <summary>The least that reads as a whole recording.</summary>
    public static readonly byte[] Whole = [.. "FLR\0"u8, 0, 2, 0, 1, 0, 0, 0, 0, 0, 0, 0, 20, 1, 2, 3, 4];

    private readonly List<string> asked = [];

    /// <summary>What a command comes to, by its name (<c>JFR.start</c>); null for what it does untold.</summary>
    public Func<string, CancellationToken, Task<string?>>? Answer { get; set; }

    /// <summary>How long a command may take: a test of one that hangs sets a short one.</summary>
    public TimeSpan Limit { get; set; } = TimeSpan.FromMinutes(1);

    public JcmdClient Client => new("jcmd", this) { CommandLimit = Limit };

    public IReadOnlyList<string> Asked
    {
        get
        {
            lock (asked)
            {
                return [.. asked];
            }
        }
    }

    public async Task<ProcessResult> RunAsync(ProcessStartInfo start, Action<ProcessOutput>? output = null, CancellationToken cancellationToken = default)
    {
        string command = start.ArgumentList[1];
        string name = start.ArgumentList[2];
        lock (asked)
        {
            asked.Add($"{command} {name}");
        }
        string? told = Answer is null ? null : await Answer(command, cancellationToken);
        if (told is null && command == "JFR.dump")
        {
            await File.WriteAllBytesAsync(start.ArgumentList[3]["filename=".Length..].Trim('"'), Whole, cancellationToken);
        }
        told ??= command switch
        {
            "JFR.start" => "Started recording 1.",
            "JFR.dump" => "Dumped recording.",
            "JFR.stop" => "Stopped recording.",
            _ => $"Recording 1: {name} (running)",
        };
        return new ProcessResult(0, [new ProcessOutput(ProcessOutputStream.StandardOutput, told)], TimeSpan.Zero);
    }
}

/// <summary>Processes that stand for JVMs: they only wait, and end with their test.</summary>
internal sealed class StandIns : IDisposable
{
    private readonly List<Process> started = [];

    public Process Start()
    {
        Process process = Process.Start(OperatingSystem.IsWindows()
            ? new ProcessStartInfo("ping", ["-n", "600", "127.0.0.1"]) { RedirectStandardOutput = true }
            : new ProcessStartInfo("sleep", ["600"]))!;
        started.Add(process);
        return process;
    }

    public void Dispose()
    {
        foreach (Process process in started)
        {
            if (!process.HasExited)
            {
                process.Kill();
                process.WaitForExit();
            }
            process.Dispose();
        }
    }
}
