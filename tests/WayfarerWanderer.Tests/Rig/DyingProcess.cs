using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace WayfarerWanderer.Tests;

/// <summary>A process of a test's kept in the middle of its end, as a busy machine keeps one: it has its exit code and runs nothing more, but is
/// not gone, and whoever waits for it waits. Windows waits there for the word of a debugger, which this is. It runs on as it did until something ends it.</summary>
internal sealed class DyingProcess : IDisposable
{
    private const uint Continue = 0x00010002, NotHandled = 0x80010001, Breakpoint = 0x80000003;
    private const int ExceptionEvent = 1, ProcessCreated = 3, ProcessEnds = 5, LibraryLoaded = 6;

    private readonly TaskCompletionSource attached = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly ManualResetEventSlim released = new();
    private readonly Thread thread;
    private volatile bool isDying, isLeft;

    public DyingProcess(int id)
    {
        thread = new Thread(() => Follow(id)) { IsBackground = true, Name = "Keeps a process dying" };
        thread.Start();
    }

    /// <summary>Done once it is held as it ends, whenever that is.</summary>
    public Task Attached => attached.Task;

    /// <summary>Whether it was ended, and is kept from being gone.</summary>
    public bool IsDying => isDying;

    /// <summary>Lets it be gone.</summary>
    public void LetGo() => released.Set();

    public void Dispose()
    {
        isLeft = true;
        released.Set();
        thread.Join(TimeSpan.FromSeconds(10));
    }

    /// <summary>Windows takes a debugger's answers only from the thread that attached.</summary>
    private void Follow(int id)
    {
        if (!DebugActiveProcess(id))
        {
            attached.SetException(new Win32Exception());
            return;
        }
        _ = DebugSetProcessKillOnExit(false);
        using Process followed = Process.GetProcessById(id);
        _ = followed.SafeHandle;
        attached.SetResult();
        // DEBUG_EVENT of a 64-bit process: what happened, the process, the thread, and from 16 on what belongs to it.
        byte[] happened = new byte[176];
        while (true)
        {
            if (!WaitForDebugEvent(happened, 50))
            {
                if (!isLeft) continue;
                _ = DebugActiveProcessStop(id);
                return;
            }
            int what = BitConverter.ToInt32(happened, 0), process = BitConverter.ToInt32(happened, 4), on = BitConverter.ToInt32(happened, 8);
            if (what is ProcessCreated or LibraryLoaded && BitConverter.ToInt64(happened, 16) is not 0 and var file) _ = CloseHandle((nint)file);
            // The first word of its end is of one of its threads, and it is not gone as long as one is there.
            if (!isDying && (what == ProcessEnds || followed.HasExited))
            {
                isDying = true;
                released.Wait();
            }
            // A JVM has faults of its own that it handles itself.
            _ = ContinueDebugEvent(process, on, what == ExceptionEvent && BitConverter.ToUInt32(happened, 16) != Breakpoint ? NotHandled : Continue);
            if (what == ProcessEnds) return;
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DebugActiveProcess(int id);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DebugActiveProcessStop(int id);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DebugSetProcessKillOnExit([MarshalAs(UnmanagedType.Bool)] bool kills);

    [DllImport("kernel32.dll", EntryPoint = "WaitForDebugEvent")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WaitForDebugEvent([Out] byte[] happened, uint milliseconds);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ContinueDebugEvent(int process, int thread, uint how);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(nint handle);
}
