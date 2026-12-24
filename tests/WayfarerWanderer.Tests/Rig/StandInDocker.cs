using Passenger.Core;
using WayfarerWanderer.App.Shell.Containers;

namespace WayfarerWanderer.Tests;

/// <summary>A <c>docker</c> that answers from files a test writes, so the Containers window is tested with no engine: each
/// command's answer is the file named by its words (<c>ps.txt</c>, <c>compose-config.txt</c>), one with none answering
/// nothing, and an answer ending in <c>.error.txt</c> fails with its words. <c>events</c>, and <c>logs</c> and <c>stats</c>
/// followed, go on until they are ended, as the CLI's do. Every command asked is kept (<see cref="Calls"/>).</summary>
internal sealed class StandInDocker
{
    private readonly string folder;

    public StandInDocker(string folder)
    {
        this.folder = Directory.CreateDirectory(folder).FullName;
        string cli = Path.Combine(this.folder, OperatingSystem.IsWindows() ? "docker.cmd" : "docker");
        File.WriteAllText(cli, OperatingSystem.IsWindows() ? Batch.ReplaceLineEndings("\r\n") : Shell.ReplaceLineEndings("\n"));
        if (!OperatingSystem.IsWindows())
        {
            TestFolders.MakeExecutable(cli);
        }
        Answer("version", """{"Client":{"Version":"29.1.0","Context":"desktop-linux"},"Server":{"Version":"29.1.0","Os":"linux","Arch":"amd64"}}""");
        Answer("context", """[{"Name":"desktop-linux","Endpoints":{"docker":{"Host":"npipe:////./pipe/docker"}}}]""");
        Answer("compose-version", """{"version":"5.0.1"}""");
        Answer("buildx-version", "github.com/docker/buildx v0.30.0 abcdef");
        Engine = new ContainerEngine(cli);
    }

    public ContainerEngine Engine { get; }

    /// <summary>What a command answers from now on.</summary>
    public void Answer(string command, string output)
    {
        File.Delete(Path.Combine(folder, $"{command}.error.txt"));
        File.WriteAllText(Path.Combine(folder, $"{command}.txt"), output.ReplaceLineEndings("\n") + "\n");
    }

    /// <summary>Has a command fail from now on, saying why.</summary>
    public void Fail(string command, string error)
    {
        File.Delete(Path.Combine(folder, $"{command}.txt"));
        File.WriteAllText(Path.Combine(folder, $"{command}.error.txt"), error.ReplaceLineEndings("\n") + "\n");
    }

    /// <summary>Has a command wait before it answers, until what is given back is disposed.</summary>
    public IDisposable Hold(string command) => new Held(Path.Combine(folder, $"{command}.hold"));

    private sealed class Held : IDisposable
    {
        private readonly string file;

        public Held(string file) => File.WriteAllText(this.file = file, string.Empty);

        public void Dispose() => File.Delete(file);
    }

    /// <summary>The commands asked so far, each as its words.</summary>
    public string[] Calls
    {
        get
        {
            string file = Path.Combine(folder, "calls.log");
            if (!File.Exists(file))
            {
                return [];
            }
            using StreamReader read = new(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
            return [.. read.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(l => l.Replace("\"", string.Empty, StringComparison.Ordinal))];
        }
    }

    // Commands asked at once each append a line; one that finds the log held tries again.
    private const string Batch = """
        @echo off
        setlocal
        set "key=%~1"
        if "%key%"=="buildx" set "key=buildx-%~2"
        if "%key%"=="compose" (
          for %%a in (%*) do (
            for %%k in (version config logs up down start stop restart pause unpause rm pull) do if "%%~a"=="%%k" set "key=compose-%%k"
          )
        )
        :note
        2>nul (>>"%~dp0calls.log" echo(%*) || goto note
        :held
        if exist "%~dp0%key%.hold" (
          ping -n 2 127.0.0.1 >nul
          goto held
        )
        if exist "%~dp0%key%.error.txt" (
          type "%~dp0%key%.error.txt" 1>&2
          exit /b 1
        )
        if exist "%~dp0%key%.txt" type "%~dp0%key%.txt"
        if "%key%"=="events" goto wait
        if "%key%"=="stats" goto wait
        if "%key%"=="logs" goto wait
        if "%key%"=="compose-logs" goto wait
        exit /b 0
        :wait
        ping -n 3600 127.0.0.1 >nul
        exit /b 0
        """;

    private const string Shell = """
        #!/bin/sh
        here=$(dirname "$0")
        key=$1
        [ "$key" = buildx ] && key=buildx-$2
        if [ "$key" = compose ]; then
          for word in "$@"; do
            case $word in version|config|logs|up|down|start|stop|restart|pause|unpause|rm|pull) key=compose-$word ;; esac
          done
        fi
        echo "$*" >> "$here/calls.log"
        while [ -f "$here/$key.hold" ]; do sleep 0.2; done
        if [ -f "$here/$key.error.txt" ]; then cat "$here/$key.error.txt" >&2; exit 1; fi
        [ -f "$here/$key.txt" ] && cat "$here/$key.txt"
        case $key in events|stats|logs|compose-logs) exec sleep 3600 ;; esac
        exit 0
        """;
}
