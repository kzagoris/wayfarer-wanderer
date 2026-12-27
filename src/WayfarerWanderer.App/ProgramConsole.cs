using System.Diagnostics;
using System.Text;
using Avalonia.Controls;
using Passenger.Core;
using Passenger.Terminal;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.ToolWindows;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App;

/// <summary>The console Run and Debug show a program in, as IntelliJ's Console tab: the program runs in a pseudo-terminal,
/// so what it prints shows as it comes and what is typed here is its standard input (a <c>Scanner</c> reads it). The last
/// program's output stays until the next starts, ended with its exit code.</summary>
public sealed class ProgramConsole : DockPanel, IJvmProgramHost
{
    private readonly TerminalView view = new() { LineColour = OutputDiagnostics.Colour };
    private TerminalSession? session;

    public ProgramConsole()
    {
        Children.Add(view);
        ConsoleText.FollowSize(view, TerminalView.FontSizeProperty);
        Bind(BackgroundProperty, this.GetResourceObservable(TokenKeys.Terminal_Background));
    }

    public TerminalView View => view;

    /// <summary>The links in this console's lines (stack frames, compiler messages, web addresses and programs' own
    /// links), attached by the window; null until then. Forgotten on <see cref="Reset"/>.</summary>
    public ConsoleLinks? Links { get; private set; }

    /// <summary>The previous links finder's <see cref="ConsoleLinks.Changed"/> handler, unsubscribed when a new finder attaches.</summary>
    private EventHandler? linksChanged;

    /// <summary>Attaches a links finder to the view: it finds the links, programs' OSC 8 links are read through it,
    /// and an answer landing off the window's thread repaints the view.</summary>
    public void AttachLinks(ConsoleLinks links)
    {
        if (Links is { } previous && linksChanged is not null)
        {
            previous.Changed -= linksChanged;
        }
        Links = links;
        view.Links = links.ForTerminal;
        view.LinkTo = links.LinkForOsc8;
        linksChanged = (_, _) => UiThread.Post(view.InvalidateVisual);
        links.Changed += linksChanged;
    }

    private Shell.Editors.FindBar? find;

    /// <summary>Find over the terminal's scrollback and screen, made over it the first time it is asked for.</summary>
    public Shell.Editors.FindBar Find
    {
        get
        {
            if (find is null)
            {
                find = new Shell.Editors.FindBar { [DockProperty] = Avalonia.Controls.Dock.Top };
                Children.Insert(Children.IndexOf(view), find);
                find.Attach(view);
            }
            return find;
        }
    }

    /// <summary>The find bar, where it has been made.</summary>
    public Shell.Editors.FindBar? FindMade => find;

    /// <summary>Raised on the window's thread as a program starts in the console.</summary>
    public event EventHandler? Started;

    /// <summary>Whether a program runs in the console now.</summary>
    public bool IsRunning => session?.IsRunning == true;

    /// <summary>Sends text to the running program's standard input.</summary>
    internal void WriteInput(string text)
    {
        if (session is not { IsRunning: true } active)
        {
            throw new InvalidOperationException("No program is running in this console");
        }
        active.Write(text);
    }

    /// <summary>Everything the console shows, its scrollback first, each line's trailing blanks dropped.</summary>
    public string Text
    {
        get
        {
            if (session is not { } shown) return string.Empty;
            StringBuilder text = new();
            foreach (TerminalLine line in shown.Screen.Scrollback) text.Append(line.Text().TrimEnd()).Append('\n');
            foreach (TerminalLine line in shown.Screen.Lines) text.Append(line.Text().TrimEnd()).Append('\n');
            return text.ToString().TrimEnd('\n');
        }
    }

    /// <summary>Clears the console of the last program's output, ending it if it still runs.</summary>
    public void Reset()
    {
        Links?.Forget();
        TerminalSession? old = session;
        session = null;
        view.Session = null;
        if (old is not null) IdeErrors.Observe(old.DisposeAsync().AsTask());
    }

    internal void Say(string text)
    {
        session ??= new TerminalSession();
        view.Session = session;
        session.Say(text.TrimEnd('\r', '\n') + "\r\n");
    }

    /// <summary>Says a line below what the program wrote, unless a full-screen one has the screen.</summary>
    internal void SayBelow(string text)
    {
        if (session is { Screen: { IsAlternate: false } screen } shown)
        {
            shown.Say($"\x1b[0m{(screen.CursorColumn > 0 ? "\r\n" : string.Empty)}{text}\r\n");
        }
    }

    public Task<IJvmProgram> StartAsync(ProcessStartInfo start, CancellationToken cancellationToken = default) => StartAsync(start, null, cancellationToken);

    /// <summary>As the other. <paramref name="ready"/> is asked on the window's thread once the console stands for the program, just before the
    /// terminal is told to start it; what is left between the two is the terminal's own start (Passenger's <c>TerminalSession.StartAsync</c>).</summary>
    public Task<IJvmProgram> StartAsync(ProcessStartInfo start, Action? ready, CancellationToken cancellationToken) =>
        UiThread.InvokeAsync(() => StartHereAsync(start, ready, cancellationToken));

    private async Task<IJvmProgram> StartHereAsync(ProcessStartInfo start, Action? ready, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        int columns = view.Session?.Screen.Columns ?? 120, rows = view.Session?.Screen.Rows ?? 30;
        Reset();
        TerminalSession next = new(columns, rows);
        session = next;
        view.Session = next;
        ConsoleProgram program = new(next, start);
        next.Exited += (_, code) => program.Left(code);
        string folder = string.IsNullOrEmpty(start.WorkingDirectory) ? Environment.CurrentDirectory : start.WorkingDirectory;
        Dictionary<string, string> variables = Variables(start);
        ready?.Invoke();
        try
        {
            await next.StartAsync(folder, start.FileName, [.. start.ArgumentList], variables);
        }
        catch (Exception failed) when (failed is IOException or InvalidOperationException or ArgumentException or System.ComponentModel.Win32Exception)
        {
            next.Say($"Cannot start {Path.GetFileName(start.FileName)}: {failed.Message}\r\n");
            throw new InvalidOperationException($"Cannot start {Path.GetFileName(start.FileName)}: {failed.Message}", failed);
        }
        if (next.ProcessId is int id)
        {
            program.Adopted(id);
        }
        Started?.Invoke(this, EventArgs.Empty);
        return program;
    }

    /// <summary>The variables the program's start sets over the IDE's own, and those it takes away (empty). On macOS and
    /// Linux all it has: a terminal's program starts from the C library's copy of the environment, which lacks what the login
    /// shell's read set in .NET's.</summary>
    internal static Dictionary<string, string> Variables(ProcessStartInfo start)
    {
        StringComparer names = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        Dictionary<string, string> given = new(names);
        foreach ((string name, string? value) in start.Environment)
        {
            if (Environment.GetEnvironmentVariable(name) != value || (!OperatingSystem.IsWindows() && value is { Length: > 0 })) given[name] = value ?? string.Empty;
        }
        foreach (System.Collections.DictionaryEntry inherited in Environment.GetEnvironmentVariables())
        {
            if (inherited.Key is string name && !start.Environment.ContainsKey(name)) given[name] = string.Empty;
        }
        return given;
    }

    private sealed class ConsoleProgram(TerminalSession session, ProcessStartInfo start) : IJvmProgram
    {
        private readonly TaskCompletionSource<int> exited = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly Stopwatch time = Stopwatch.StartNew();
        private int? id;
        private bool asked;
        private bool stopping;

        /// <summary>The program's process on Windows, held until its end is told: its id is no other's meanwhile, though its terminal is gone. Null where it had ended at once.</summary>
        private Process? held;

        public Task<int> Exited => exited.Task;

        public int? ProcessId => id;

        public void Adopted(int processId)
        {
            id = processId;
            if (OperatingSystem.IsWindows()) held = Held(processId);
            ChildProcesses.Adopt(processId, ChildProcesses.TakesAsking(start));
        }

        /// <summary>Ctrl+C in its terminal: the signal to its process group on macOS and Linux, and the key itself on Windows,
        /// whose console makes the signal of it. False for a batch file there (a build's wrapper), which would wait for the
        /// person to answer whether to go on.</summary>
        public bool AskToEnd()
        {
            UiThread.Check();
            if (id is not int processId || !session.IsRunning || exited.Task.IsCompleted
                || (OperatingSystem.IsWindows() && WindowsCommandLine.IsBatch(start.FileName)))
            {
                return false;
            }
            if (OperatingSystem.IsWindows())
            {
                session.Write("\x03");
                return asked = true;
            }
            return asked = ChildProcesses.AskToEnd(processId, start);
        }

        /// <summary>The program has ended. Of one that is being stopped, <see cref="Stop"/> says it once all is gone.</summary>
        public void Left(int code)
        {
            if (!stopping) End(code);
        }

        /// <summary>The program's end, told once on the window's thread, after its last output.</summary>
        public void End(int code)
        {
            if (exited.Task.IsCompleted) return;
            // What it started and left running goes with it, as with one ended.
            if (asked && id is int left) ChildProcesses.KillLeft(left);
            held?.Dispose();
            exited.SetResult(code);
            session.Say($"\x1b[0m\r\nProcess finished with exit code {code}\r\n");
            if (id is int processId) ChildProcesses.Exited(processId, start, code, time.Elapsed);
        }

        public void Stop() => UiThread.Post(() =>
        {
            if (exited.Task.IsCompleted || stopping) return;
            stopping = true;
            Task ending = GoneAsync();
            IdeErrors.Observe(ending.ContinueWith(_ => UiThread.Post(() => End(OperatingSystem.IsWindows() ? -1 : 130)),
                TaskScheduler.Default));
        });

        /// <summary>Ends it with all it started, and its terminal. Windows says that a program has ended before that has let go of its folder and files, and the
        /// terminal waits for none there: so they are ended and waited for first.</summary>
        private async Task GoneAsync()
        {
            if (held is { } program) await Task.Run(() => ChildProcesses.Kill(program));
            await session.DisposeAsync();
        }

        private static Process? Held(int processId)
        {
            Process? program = null;
            try
            {
                program = Process.GetProcessById(processId);
                // Opened by this, and kept open.
                _ = program.SafeHandle;
                return program;
            }
            catch (Exception gone) when (gone is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                program?.Dispose();
                return null;
            }
        }

        public async ValueTask DisposeAsync()
        {
            Stop();
            try
            {
                await exited.Task.WaitAsync(IJvmProgram.EndLimit).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                throw IJvmProgram.DidNotEnd(id);
            }
        }
    }
}
