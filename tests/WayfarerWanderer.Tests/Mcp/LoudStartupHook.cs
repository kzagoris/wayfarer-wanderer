// Adapted from Passenger 914d39e52 tests/Passenger.Tests/LoudCode.cs, MIT (notices/Passenger/LICENSE).
using System.Diagnostics;
using System.Runtime.InteropServices;

/// <summary>A startup hook (<c>DOTNET_STARTUP_HOOKS</c> naming this test assembly) that, once the file beside the one
/// <see cref="Variable"/> names, called <c>.asked</c>, is there, writes to the process's standard output by each way there
/// is: the console's writers, the standard output itself, a program it starts with nothing redirected, the C library's,
/// the console's error, and last a line it never ends, which an agent reading JSON-RPC would take as the start of its next
/// message; then writes the file <see cref="Variable"/> names. It takes itself out of the environment, so no program the
/// process starts runs it. It uses nothing but the runtime's own types, as it is loaded alone into Wayfarer.</summary>
#pragma warning disable CA1050 // A startup hook is a type named StartupHook in no namespace.
internal static class StartupHook
#pragma warning restore CA1050
{
    public static void Initialize() => LoudStartupHook.Start();
}

/// <summary>What <see cref="StartupHook"/> does, by a name a test reads.</summary>
internal static class LoudStartupHook
{
    /// <summary>The variable naming the file the hook writes once it has written to the standard output.</summary>
    public const string Variable = "WAYFARER_LOUD_HOOK_WRITTEN";

    public static void Start()
    {
        if (Environment.GetEnvironmentVariable(Variable) is not { Length: > 0 } written)
        {
            return;
        }
        Environment.SetEnvironmentVariable("DOTNET_STARTUP_HOOKS", null);
        Environment.SetEnvironmentVariable(Variable, null);
        Thread asked = new(() =>
        {
            while (!File.Exists(written + ".asked"))
            {
#pragma warning disable RS0030 // Loaded alone into Wayfarer, it has only the runtime's own types.
                Thread.Sleep(50);
#pragma warning restore RS0030
            }
            Write();
            File.WriteAllText(written, string.Empty);
        })
        { IsBackground = true, Name = "Loud" };
        asked.Start();
    }

    private static void Write()
    {
        bool windows = OperatingSystem.IsWindows();
        Console.WriteLine("Loud wrote through the console");
        Console.Out.Flush();
        using (StreamWriter output = new(Console.OpenStandardOutput()))
        {
            output.WriteLine("Loud wrote to the standard output");
        }
        ProcessStartInfo start = windows ? new("cmd.exe", "/d /c echo Loud wrote through a program it started")
            : new("/bin/sh", "-c \"echo Loud wrote through a program it started\"");
        start.UseShellExecute = false;
        start.CreateNoWindow = true;
        using (Process started = Process.Start(start)!)
        {
            started.WaitForExit();
        }
        if (windows)
        {
            _ = PutOnWindows("Loud wrote through the C library");
            _ = FlushOnWindows(IntPtr.Zero);
        }
        else
        {
            _ = Put("Loud wrote through the C library");
            _ = Flush(IntPtr.Zero);
        }
        Console.Error.WriteLine("Loud wrote to the console's error");
        using Stream unended = Console.OpenStandardOutput();
        unended.Write(System.Text.Encoding.UTF8.GetBytes("Loud began a line it never ended"));
        unended.Flush();
    }

#pragma warning disable SYSLIB1054 // Marshalled as the runtime does, with no generated code: the hook loads alone.
    [DllImport("ucrtbase.dll", EntryPoint = "puts", CharSet = CharSet.Ansi)]
    private static extern int PutOnWindows(string line);

    [DllImport("ucrtbase.dll", EntryPoint = "fflush")]
    private static extern int FlushOnWindows(IntPtr stream);

    [DllImport("libc", EntryPoint = "puts", CharSet = CharSet.Ansi)]
    private static extern int Put(string line);

    [DllImport("libc", EntryPoint = "fflush")]
    private static extern int Flush(IntPtr stream);
#pragma warning restore SYSLIB1054
}
