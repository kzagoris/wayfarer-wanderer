using System.Diagnostics;
using Avalonia.Headless.XUnit;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Mcp;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>The login shell's environment as Wayfarer takes it: which starts read it, which variables it never replaces,
/// and what looks for a JDK waiting for it, never on the window's thread.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed class ShellReadyTests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(new string[0], true)]
    [InlineData(new[] { "--new-window" }, true)]
    [InlineData(new[] { "--mcp" }, true)]
    [InlineData(new[] { "--headless" }, true)]
    [InlineData(new[] { "--mcp-attach" }, false)]
    public void EveryStartButAnAgentsRelayAndATestsReadsTheShell(string[] arguments, bool reads)
    {
        LaunchArguments launch = LaunchArguments.Parse(arguments);
        Assert.Equal(reads, launch.LoadsShellEnvironment(madeByTest: false));
        Assert.False(launch.LoadsShellEnvironment(madeByTest: true));
    }

    [Theory]
    [InlineData("APPIMAGE", false, true)]
    [InlineData("APPDIR", false, true)]
    [InlineData("ARGV0", false, true)]
    [InlineData("OWD", false, true)]
    [InlineData("AVALONIA_GLOBAL_SCALE_FACTOR", false, true)]
    [InlineData("AVALONIA_SCREEN_SCALE_FACTORS", true, true)]
    [InlineData("WAYFARER_SETTINGS", false, true)]
    [InlineData("WAYFARER_START", false, true)]
    [InlineData("WAYFARER_STARTED_FOR", false, true)]
    [InlineData("WAYFARER_RELAY_SESSION", false, true)]
    [InlineData("WAYFARER_JDTLS_HOME", true, true)]
    [InlineData("WAYFARER_JDTLS_HOME", false, false)]
    [InlineData("JAVA_HOME", true, false)]
    [InlineData("PATH", true, false)]
    [InlineData("MAVEN_HOME", false, false)]
    public void WhatTheStartClearedOrWasGivenNeverComesBackFromTheShell(string name, bool isSet, bool kept) =>
        Assert.Equal(kept, ShellVariables.Keeps(name, isSet));

    /// <summary>Off the window's thread a look for a JDK waits; on it, it goes on at once.</summary>
    [Fact]
    public async Task ALookForAJdkWaitsForTheShellButNeverOnTheWindowsThread()
    {
        using Landing landing = new(isUiThread: false);
        Task<string[]> look = Task.Run(() => JdkScanner.Preferred().ToArray(), Cancel);
        await Wait.ForAsync(TimeSpan.FromMilliseconds(300), "a look that did not wait would have ended");
        Assert.False(look.IsCompleted);
        landing.Land();
        await look.WaitAsync(TimeSpan.FromSeconds(30) * TestRun.TimeScale, Cancel);

        using Landing window = new(isUiThread: true);
        await Task.Run(() => JdkScanner.Preferred().ToArray(), Cancel).WaitAsync(TimeSpan.FromSeconds(30) * TestRun.TimeScale, Cancel);
    }

    /// <summary>A launcher in no JDK's folder is not asked its home before the shell's environment stands: what it would say
    /// then is neither waited for nor kept.</summary>
    [Fact]
    public void AShimIsNotAskedItsHomeBeforeTheShellHasLanded()
    {
        string folder = TestFolders.Create("wayfarer-shell-shim-");
        string asked = Path.Combine(folder, "asked");
        string jdk = Path.Combine(folder, "jdk");
        Jdk(jdk);
        string shim = Path.Combine(folder, OperatingSystem.IsWindows() ? "java.cmd" : "java");
        File.WriteAllText(shim, OperatingSystem.IsWindows()
            ? $"@echo asked> \"{asked}\"\r\n@echo java.home = {jdk}\r\n"
            : $"#!/bin/sh\necho asked > '{asked}'\necho 'java.home = {jdk}'\n");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(shim, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        try
        {
            using Landing landing = new(isUiThread: true);
            Assert.Null(JdkScanner.HomeOf(shim));
            Assert.False(File.Exists(asked));
            landing.Land();
            Assert.Equal(jdk, JdkScanner.HomeOf(shim, TimeSpan.FromMinutes(2)));
        }
        finally
        {
            TestFolders.Delete(folder);
        }
    }

    /// <summary>New Project opened before the environment stands lists the JDKs again once it does, and takes the one then
    /// found unless the person chose one meanwhile.</summary>
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NewProjectListsTheJdksAgainOnceTheShellHasLanded(bool chooses)
    {
        string folder = TestFolders.Create("wayfarer-shell-new-");
        string first = Path.Combine(folder, "first");
        string second = Path.Combine(folder, "second");
        string theirs = Path.Combine(folder, "theirs");
        foreach (string home in new[] { first, second, theirs })
        {
            Jdk(home);
        }
        string[] found = [first];
        JdkRegistry jdks = new(null, candidates: () => found, intelliJConfig: Path.Combine(folder, "no-intellij"));
        using Landing landing = new(isUiThread: true);
        NewProjectDialog dialog = new(folder, first, jdks);
        try
        {
            if (chooses)
            {
                dialog.JdkHome = theirs;
            }
            found = [first, second];
            Assert.DoesNotContain(dialog.JdkEntries, entry => entry.Home == second);
            landing.Land();
            await McpWindowTests.Pumped(() => dialog.JdkEntries.Any(entry => entry.Home == second), TimeSpan.FromSeconds(30));
            Assert.Contains(dialog.JdkEntries, entry => entry.Home == second);
            Assert.Equal(chooses ? theirs : first, dialog.JdkHome);
        }
        finally
        {
            dialog.Close();
            TestFolders.Delete(folder);
        }
    }

    /// <summary>A terminal's program on macOS and Linux starts from the C library's environment, so it is handed all of its
    /// start's, what the shell's read set included.</summary>
    [Fact]
    public void AProgramInTheConsoleIsHandedWhatItsStartHas()
    {
        ProcessStartInfo start = new("java");
        start.Environment["WAYFARER_TEST_GIVEN"] = "given";
        Dictionary<string, string> variables = ProgramConsole.Variables(start);
        Assert.Equal("given", variables["WAYFARER_TEST_GIVEN"]);
        Assert.Equal(!OperatingSystem.IsWindows(), variables.ContainsKey("PATH"));
    }

    /// <summary>The built app, started as from a desktop's menu (no TERM) with a stand-in SHELL and home: its JDKs are those
    /// the shell's files name by JAVA_HOME and on the PATH, JAVA_HOME's running its tools; what the files print never
    /// reaches the agent's standard output, and the state folder they export is not taken. A start of the tests' own kind
    /// runs none of the files.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AStartFromTheDesktopTakesTheLoginShellsJdks(bool madeByTest)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows has no login shell.");
        string home = TestFolders.Create("wayfarer-shell-home-");
        string open = McpWindowTests.Folder();
        string state = Path.Combine(home, "state");
        string elsewhere = Path.Combine(home, "elsewhere");
        string ran = Path.Combine(home, "ran");
        string byHome = Path.Combine(home, "by-home");
        string onPath = Path.Combine(home, "on-path");
        Jdk(byHome);
        Jdk(onPath);
        string shell = Path.Combine(home, "shell");
        // Its own files and no others: what a machine's /etc/profile says is not the test's.
        File.WriteAllText(shell, $"""
            #!/bin/sh
            while [ "$1" != -c ]; do shift; done
            . '{home}/profile'
            exec /bin/sh "$@"

            """.ReplaceLineEndings("\n"));
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(shell, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        File.WriteAllText(Path.Combine(home, "profile"), $"""
            echo 'a profile says hello'
            echo ran >> '{ran}'
            sleep 2
            export JAVA_HOME='{byHome}'
            export PATH='{onPath}/bin':"$PATH"
            export WAYFARER_SETTINGS='{elsewhere}'

            """.ReplaceLineEndings("\n"));
        ProcessStartInfo start = new(Path.Combine(AppContext.BaseDirectory, "WayfarerWanderer.App"))
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = open,
        };
        start.ArgumentList.Add(LaunchArguments.McpFlag);
        start.ArgumentList.Add(open);
        start.Environment["DOTNET_ROOT"] = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(typeof(object).Assembly.Location)!, "..", "..", ".."));
        start.Environment["WAYFARER_SETTINGS"] = state;
        start.Environment[McpNames.LanguageServerVariable] = "off";
        start.Environment["HOME"] = home;
        start.Environment["SHELL"] = shell;
        foreach (string variable in new[] { "TERM", "JAVA_HOME", "DISPLAY", "WAYLAND_DISPLAY", McpNames.StartVariable })
        {
            start.Environment.Remove(variable);
        }
        if (madeByTest)
        {
            start.Environment[McpNames.StartVariable] = "headless";
        }
        using Process process = Process.Start(start)!;
        _ = process.StandardError.ReadToEndAsync(Cancel);
        try
        {
            await using McpClient agent = await McpClient.CreateAsync(
                new StreamClientTransport(process.StandardInput.BaseStream, process.StandardOutput.BaseStream), cancellationToken: Cancel);
            CallToolResult answer = await agent.CallToolAsync(McpTools.Jdks, cancellationToken: Cancel);
            string said = McpWindowTests.Text(answer);
            Assert.True(answer.IsError != true, said);
            Assert.Equal(!madeByTest, File.Exists(ran));
            Assert.Equal(!madeByTest, said.Contains(byHome, StringComparison.Ordinal));
            Assert.Equal(!madeByTest, said.Contains(onPath, StringComparison.Ordinal));
            if (!madeByTest)
            {
                Assert.Contains(byHome, McpWindowTests.Json(answer).GetProperty("automaticTooling").GetString(), StringComparison.Ordinal);
                Assert.Single(File.ReadAllLines(ran));
            }
            Assert.False(Directory.Exists(elsewhere));
        }
        finally
        {
            process.StandardInput.Close();
            if (!process.WaitForExit(TimeSpan.FromSeconds(20)))
            {
                process.Kill(entireProcessTree: true);
            }
            TestFolders.Delete(open);
            TestFolders.Delete(home);
        }
    }

    private static void Jdk(string home)
    {
        Directory.CreateDirectory(Path.Combine(home, "bin"));
        File.WriteAllText(Path.Combine(home, "bin", OperatingSystem.IsWindows() ? "java.exe" : "java"), string.Empty);
        File.WriteAllText(Path.Combine(home, "release"), "JAVA_VERSION=\"21.0.5\"\nIMPLEMENTOR=\"Eclipse Adoptium\"\n");
    }

    /// <summary>A shell's environment still being read, until <see cref="Land"/> or the scope's end.</summary>
    private sealed class Landing : IDisposable
    {
        private readonly TaskCompletionSource landed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly Task before = ShellReady.Landed;
        private readonly Func<bool> ui = ShellReady.IsUiThread;

        public Landing(bool isUiThread)
        {
            ShellReady.Landed = landed.Task;
            ShellReady.IsUiThread = () => isUiThread;
        }

        public void Land() => landed.TrySetResult();

        public void Dispose()
        {
            Land();
            ShellReady.Landed = before;
            ShellReady.IsUiThread = ui;
        }
    }
}
