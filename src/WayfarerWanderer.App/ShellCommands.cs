// After Passenger 4bdb44154 src/Passenger.App/Run/ShellCommands.cs, MIT (notices/Passenger/LICENSE): English literals; the commands typed in place lie in the
// state's own folder, whose path a shell's error may show.
using System.Diagnostics;
using System.Globalization;
using System.Text;
using Passenger.Core;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.State;
using WayfarerWanderer.App.Shell.Terminal;

namespace WayfarerWanderer.App;

/// <summary>A shell command's start as worked out now, and the file its commands typed in place were written to for it; null for a script file's.</summary>
internal sealed record ShellStart(ProcessStartInfo Start, string? Written)
{
    /// <summary>Takes away the file the commands were written to, once their run has ended: a shell reads its script as it goes.</summary>
    public void LetGo()
    {
        if (Written is not { } file) return;
        try
        {
            File.Delete(file);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // It lies in this process's own folder, which goes with it.
            PassengerLog.Write(error.Message);
        }
    }
}

/// <summary>How a <see cref="ShellRunConfiguration"/> starts: its script file, or the commands typed in place written to a file only the person reads, so nothing
/// they hold stands on a command line, run by what <see cref="ShellScripts"/> finds for it, with its arguments, in its folder.</summary>
internal static class ShellCommands
{
    /// <summary>How much of a script is read for its first line, and to tell a program from a text.</summary>
    private const int Head = 512;

    private static int written;

    /// <summary>A path as a configuration keeps it: from the open folder with forward slashes where it lies inside, else whole.</summary>
    public static string Shown(string path, string root) => PathNames.IsUnder(path, root) ? PathNames.Route(path, root) : path;

    /// <summary>The folder the files of commands typed in place lie in, each process's in one of its own.</summary>
    internal static string Folder => Path.Combine(StateStore.DefaultRoot, "commands");

    /// <summary>A configuration's start as the disk stands now, or why it cannot start; <paramref name="arguments"/> in place of its own where given. Off the
    /// window's thread, as it asks the disk and the PATH.</summary>
    public static Task<(ShellStart? Start, string? Problem)> StartAsync(ShellRunConfiguration shell, string? arguments, string root) => Task.Run(() => Start(shell, arguments, root));

    private static (ShellStart? Start, string? Problem) Start(ShellRunConfiguration shell, string? arguments, string root)
    {
        if (shell.RunsNothing) return (null, NamesNothing);
        string? made = null;
        try
        {
            string folder = shell.WorkingDirectory.Length == 0 ? root : Full(shell.WorkingDirectory, root);
            if (!Directory.Exists(folder)) return (null, $"its folder {shell.WorkingDirectory} is gone");
            IReadOnlyList<string> named = CommandLine.Split(shell.Shell);
            string file, head;
            if (shell.TypedInPlace)
            {
                head = shell.Commands;
                if (named.Count == 0 && ShellScripts.Named(head) is null) named = [ShellScripts.DefaultShell];
                (string extension, byte[] bytes) = ShellScripts.FileOf(shell.Commands, named.Count > 0 ? ShellKinds.Of(named[0]) : ShellKind.Posix);
                OwnFiles.Made(StateStore.DefaultRoot);
                file = made = Path.Combine(OwnFolder(), string.Create(CultureInfo.InvariantCulture, $"commands-{Interlocked.Increment(ref written)}{extension}"));
                OwnFiles.Write(file, bytes);
            }
            else
            {
                file = Full(shell.ScriptFile, root);
                if (!FileLinks.LeadsToFile(file)) return (null, $"its script {shell.ScriptFile} is gone");
                head = HeadOf(file);
            }
            (IReadOnlyList<string>? words, ShellMissing? missing) = ShellScripts.StartOf(file, head, named, CommandLine.Split(arguments ?? shell.Arguments), OperatingSystem.IsWindows(), ShellScripts.Find);
            if (words is null)
            {
                Delete(made);
                string shown = shell.TypedInPlace ? "what is typed" : shell.ScriptFile;
                return (null, missing switch
                {
                    { BatchAlone: true } => $"cmd runs .cmd and .bat files alone, and {shown} is neither",
                    { Program: "cmd.exe" } => $"{shown} is a batch file, which runs on Windows alone",
                    { Program: { } program } => $"{program}, which runs its script, is not on this machine",
                    _ => $"nothing says what runs {shown} here: name its shell, or the program on its first line (#!)",
                });
            }
            return (new ShellStart(ChildProcesses.TakesAsking(ChildProcesses.Command(words[0], words.Skip(1), folder, shell.Environment)), made), null);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            Delete(made);
            return (null, error.Message.TrimEnd('.'));
        }

        static void Delete(string? file)
        {
            if (file is not null) new ShellStart(new ProcessStartInfo(), file).LetGo();
        }
    }

    /// <summary>This process's folder of those files, the person's alone. What Wayfarers no longer running left goes as the first is made.</summary>
    private static string OwnFolder()
    {
        UserTemporary.Own(Folder);
        if (Interlocked.Exchange(ref looked, 1) == 0)
        {
            foreach (string left in Directory.EnumerateDirectories(Folder))
            {
                if (int.TryParse(Path.GetFileName(left), NumberStyles.None, CultureInfo.InvariantCulture, out int owner) && owner != Environment.ProcessId && !DotnetProcesses.Runs(owner))
                {
                    UserTemporary.LetGo(left);
                }
            }
        }
        return UserTemporary.Own(Path.Combine(Folder, Environment.ProcessId.ToString(CultureInfo.InvariantCulture)));
    }

    private static int looked;

    public const string NamesNothing = "it names no script file and no commands to run";

    private static string Full(string path, string root) => Path.GetFullPath(Environment.ExpandEnvironmentVariables(path), root);

    /// <summary>How a script begins, its bytes that are no UTF-8 replaced: enough for its first line.</summary>
    private static string HeadOf(string file)
    {
        using FileStream script = new(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        byte[] head = new byte[Head];
        return Encoding.UTF8.GetString(head, 0, script.ReadAtLeast(head, Head, throwOnEndOfStream: false));
    }

    /// <summary>The shells this machine has that a script is commonly written for, for the dialog's list; off the window's thread.</summary>
    public static IReadOnlyList<string> Here() =>
        [.. (OperatingSystem.IsWindows() ? (string[])["pwsh", "powershell", "cmd", "bash", "sh"] : ["sh", "bash", "zsh", "fish", "nu", "pwsh"]).Where(name => ShellScripts.Find(name) is not null)];
}
