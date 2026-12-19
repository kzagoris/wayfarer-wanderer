using System.ComponentModel;
using System.Diagnostics;

namespace WayfarerWanderer.Jvm.Profiling;

/// <summary>A PID tied to a specific live launch, debugger or confirmed recording. A class name or a build
/// wrapper's PID cannot identify a heap. The owner keeps the underlying process alive for observation.</summary>
public sealed class VerifiedJvmTarget
{
    private readonly Func<bool> alive;

    private VerifiedJvmTarget(int pid, string name, JvmRecordingOwnership ownership, Func<bool> alive) =>
        (ProcessId, Name, Ownership, this.alive) = (pid, name, ownership, alive);

    public int ProcessId { get; }
    public string Name { get; }
    public JvmRecordingOwnership Ownership { get; }

    public static VerifiedJvmTarget? Direct(IJvmProgram program, string name) =>
        program.ProcessId is > 0 and var pid && !program.Exited.IsCompleted
            ? new(pid, name, JvmRecordingOwnership.Launched, () => !program.Exited.IsCompleted && program.ProcessId == pid)
            : null;

    public static VerifiedJvmTarget? Debugged(JvmDebugSession? debugger) =>
        debugger?.LocalProcessId is > 0 and var pid
            ? new(pid, "Debugged program", JvmRecordingOwnership.Launched, () => debugger.LocalProcessId == pid)
            : null;

    internal static VerifiedJvmTarget Recorded(Process process, string name, JvmRecordingOwnership ownership) =>
        new(process.Id, name, ownership, () => !process.HasExited);

    public bool IsAlive
    {
        get
        {
            try
            {
                return alive();
            }
            catch (Exception error) when (error is InvalidOperationException or Win32Exception or NotSupportedException)
            {
                return false;
            }
        }
    }

    internal int RequireLivePid() => IsAlive ? ProcessId
        : throw new ProfilerFailure("The target JVM ended or can no longer be verified.") { IsSafeForAgent = true };
}
