using System.Text.Json;
using Avalonia.Headless.XUnit;
using ModelContextProtocol.Client;
using WayfarerWanderer.App.Mcp;
using WayfarerWanderer.Jvm;
using WayfarerWanderer.Jvm.Profiling;
using System.Diagnostics;
using Passenger.Core;
using WayfarerWanderer.App;

namespace WayfarerWanderer.Tests;

/// <summary>The command line's Model Context Protocol flags: <c>--mcp-attach [PID] [FOLDER]</c> read as Passenger reads it
/// and refusing every other flag, <c>--no-mcp</c> a window that never lets agents in, and an agent's server leaving its
/// standard output to the agent, nothing of git's helpers, Velopack or Avalonia started.</summary>
[Collection(JvmTrustCollection.Name)]
public class McpLaunchTests
{
    [Fact]
    public void AttachTakesAProcessIdAndAFolderEachOptional()
    {
        string folder = TestFolders.Create("wayfarer-mcp-attach-");
        // A folder named only in digits, given from the folder Wayfarer starts in as ./NUMBER: read as a folder (one not
        // there, here), never as a process id.
        string digits = Random.Shared.NextInt64(1_000_000_000, 9_999_999_999).ToString(System.Globalization.CultureInfo.InvariantCulture);
        try
        {
            string canonical = PathNames.Canonical(folder);
            Assert.Equal(new LaunchArguments(null, false) { McpAttach = true }, LaunchArguments.Parse(["--mcp-attach"]));
            Assert.Equal(new LaunchArguments(null, false) { McpAttach = true, AttachTo = 4242 }, LaunchArguments.Parse(["--mcp-attach", "4242"]));
            Assert.Equal(new LaunchArguments(canonical, false) { McpAttach = true }, LaunchArguments.Parse(["--mcp-attach", folder]));
            Assert.Equal(new LaunchArguments(canonical, false) { McpAttach = true, AttachTo = 7 }, LaunchArguments.Parse(["--mcp-attach", "7", folder]));
            // The folder first, then the flag: only straight after the flag are digits a process id.
            Assert.Equal(new LaunchArguments(canonical, false) { McpAttach = true }, LaunchArguments.Parse([folder, "--mcp-attach"]));
            Assert.Contains("is no folder", Assert.Throws<FormatException>(() => LaunchArguments.Parse(["--mcp-attach", $"./{digits}"])).Message, StringComparison.Ordinal);
            // A folder spelled with a separator after it is the folder.
            Assert.Equal(new LaunchArguments(canonical, false) { McpAttach = true }, LaunchArguments.Parse(["--mcp-attach", folder + Path.DirectorySeparatorChar]));
        }
        finally
        {
            Directory.Delete(folder);
        }
    }

    /// <summary>An empty argument names nothing, as Passenger reads it: never the folder Wayfarer started in, nor a crash.</summary>
    [Fact]
    public void AnEmptyArgumentNamesNothing()
    {
        Assert.Equal(LaunchArguments.None, LaunchArguments.Parse([""]));
        Assert.Equal(new LaunchArguments(null, false) { McpAttach = true }, LaunchArguments.Parse(["--mcp-attach", ""]));
        Assert.Equal(new LaunchArguments(null, false) { McpAttach = true, AttachTo = 3 }, LaunchArguments.Parse(["", "--mcp-attach", "3", ""]));
    }

    [Theory]
    [InlineData("--mcp-attach", "0")]
    [InlineData("--mcp-attach", "99999999999")]
    [InlineData("--mcp-attach", "--new-window")]
    [InlineData("--mcp-attach", "--no-mcp")]
    [InlineData("--no-mcp", "--mcp-attach")]
    [InlineData("--mcp-attach", "--mcp-attach")]
    [InlineData("--no-mcp", "--no-mcp")]
    [InlineData("--new-window", "--new-window")]
    [InlineData("--mcp", "--mcp")]
    [InlineData("--mcp", "--no-mcp")]
    [InlineData("--mcp", "--new-window")]
    [InlineData("--mcp", "--mcp-attach")]
    // One dash is a flag too, never a folder or a process id.
    [InlineData("--mcp-attach", "-1")]
    [InlineData("-1", "--mcp-attach")]
    [InlineData("-x")]
    // Velopack's names are no flags of Wayfarer's: an install hands its hooks to Velopack before they are read.
    [InlineData("--mcp-attach", "--velo-typo")]
    [InlineData("--mcp-attach", "--veloapp-install", "0.4.0")]
    [InlineData("--veloapp-install", "0.4.0")]
    [InlineData("--veloapp-firstrun")]
    public void AnythingElseIsFatal(params string[] arguments) => Assert.Throws<FormatException>(() => LaunchArguments.Parse(arguments));

    /// <summary>A path the system cannot read is fatal as a bad flag is, a <see cref="FormatException"/> Main says on the
    /// error stream with exit code 2, never an exception that ends the process.</summary>
    [Fact]
    public void APathTheSystemCannotReadIsFatal()
    {
        Assert.Throws<FormatException>(() => LaunchArguments.Parse(["a\0b"]));
        Assert.Throws<FormatException>(() => LaunchArguments.Parse(["--mcp-attach", "a\0b"]));
    }

    [Fact]
    public void AttachRefusesASecondFolderAFileOrAFolderNotThere()
    {
        string folder = TestFolders.Create("wayfarer-mcp-attach-");
        string file = Path.Combine(folder, "notes.txt");
        File.WriteAllText(file, "");
        try
        {
            Assert.Throws<FormatException>(() => LaunchArguments.Parse(["--mcp-attach", "12", folder, folder]));
            Assert.Contains("is a file", Assert.Throws<FormatException>(() => LaunchArguments.Parse(["--mcp-attach", file])).Message, StringComparison.Ordinal);
            // A file spelled as a folder is neither.
            Assert.Contains("is no folder", Assert.Throws<FormatException>(() => LaunchArguments.Parse(["--mcp-attach", file + "/"])).Message, StringComparison.Ordinal);
            Assert.Contains("is no folder", Assert.Throws<FormatException>(() => LaunchArguments.Parse(["--mcp-attach", Path.Combine(folder, "gone")])).Message,
                StringComparison.Ordinal);
            // A window still takes a folder not there, as a recent folder since moved: the window says so.
            Assert.Equal(new LaunchArguments(Path.Combine(folder, "gone"), false), LaunchArguments.Parse([Path.Combine(folder, "gone")]));
        }
        finally
        {
            TestFolders.Delete(folder);
        }
    }

    [Fact]
    public void McpTakesAnOptionalFolderAndRefusesFilesOrMissingFolders()
    {
        string folder = TestFolders.Create("wayfarer-mcp-");
        string file = Path.Combine(folder, "notes.txt");
        File.WriteAllText(file, "");
        try
        {
            string canonical = PathNames.Canonical(folder);
            Assert.Equal(new LaunchArguments(null, false) { Mcp = true }, LaunchArguments.Parse(["--mcp"]));
            Assert.Equal(new LaunchArguments(canonical, false) { Mcp = true }, LaunchArguments.Parse(["--mcp", folder]));
            Assert.Equal(new LaunchArguments(canonical, false) { Mcp = true }, LaunchArguments.Parse([folder, "--mcp"]));
            Assert.Throws<FormatException>(() => LaunchArguments.Parse(["--mcp", folder, folder]));
            Assert.Contains("is a file", Assert.Throws<FormatException>(() => LaunchArguments.Parse(["--mcp", file])).Message, StringComparison.Ordinal);
            Assert.Contains("is no folder", Assert.Throws<FormatException>(() => LaunchArguments.Parse(["--mcp", Path.Combine(folder, "gone")])).Message, StringComparison.Ordinal);
        }
        finally
        {
            TestFolders.Delete(folder);
        }
    }

    [Fact]
    public void NoMcpIsAWindowThatNeverListens()
    {
        string folder = Path.Combine(Path.GetTempPath(), "some project");
        Assert.True(LaunchArguments.None.ListenForAgents);
        Assert.True(LaunchArguments.Parse([folder]).ListenForAgents);
        Assert.Equal(new LaunchArguments(null, false) { ListenForAgents = false }, LaunchArguments.Parse(["--no-mcp"]));
        Assert.Equal(new LaunchArguments(Path.GetFullPath(folder), false) { ListenForAgents = false }, LaunchArguments.Parse([folder, "--no-mcp"]));
        Assert.Equal(new LaunchArguments(null, true) { ListenForAgents = false }, LaunchArguments.Parse(["--no-mcp", "--new-window"]));
        Assert.False(LaunchArguments.Parse(["--no-mcp"]).McpAttach);
    }

    /// <summary>An installer's hook as Velopack 1.2.161 reads one: its name first in any case, Squirrel's former names too,
    /// and a version after it; anything else is the command line's own.</summary>
    [Theory]
    [InlineData(true, "--veloapp-install", "0.4.0")]
    [InlineData(true, "--VELOAPP-INSTALL", "0.4.0")]
    [InlineData(true, "--veloapp-updated", "0.4.1")]
    [InlineData(true, "--veloapp-obsolete", "0.4.0")]
    [InlineData(true, "--Veloapp-Uninstall", "0.4.0")]
    [InlineData(true, "--squirrel-install", "0.4.0")]
    [InlineData(true, "--squirrel-uninstall", "0.4.0", "more")]
    [InlineData(false, "--veloapp-install")]
    [InlineData(false, "--veloapp-firstrun", "0.4.0")]
    [InlineData(false, "--velo-typo", "0.4.0")]
    [InlineData(false, "--mcp-attach", "--veloapp-install", "0.4.0")]
    [InlineData(false, "--mcp-attach")]
    [InlineData(false)]
    public void InstallerHooksAreVelopacks(bool hook, params string[] arguments) => Assert.Equal(hook, LaunchArguments.IsInstallerHook(arguments));

    /// <summary>The built app started as an agent starts it, the agent going before its first message: nothing on standard
    /// output, which is the agent's JSON-RPC, nothing said on its error stream, and no window joined or started, since only a
    /// call joins one. Started with no display, so a start that went on to Avalonia could show nothing. An empty argument,
    /// as a launcher gives for no folder, is the same start.</summary>
    [Theory]
    [InlineData]
    [InlineData("")]
    public async Task AttachWritesNothingOnStandardOutput(params string[] after)
    {
        string state = TestFolders.Create("wayfarer-mcp-attach-");
        try
        {
            (string output, string error, int exit) = await RunAsync(AppContext.BaseDirectory, ["--mcp-attach", state, .. after], state);
            Assert.Equal("", output);
            Assert.DoesNotContain("wayfarer:", error, StringComparison.Ordinal);
            Assert.Equal(0, exit);
        }
        finally
        {
            TestFolders.Delete(state);
        }
    }

    /// <summary>A command line the attach cannot read stops before anything starts, saying why on the error stream alone.</summary>
    [Theory]
    [InlineData("-1", "'-1' is no flag")]
    [InlineData("gone", "is no folder")]
    [InlineData("--velo-typo", "'--velo-typo' is no flag")]
    public async Task AttachThatCannotBeReadSaysWhyOnItsErrorStream(string argument, string said)
    {
        string state = TestFolders.Create("wayfarer-mcp-attach-");
        try
        {
            string given = argument == "gone" ? Path.Combine(state, "gone") : argument;
            (string output, string error, int exit) = await RunAsync(AppContext.BaseDirectory, ["--mcp-attach", given], state);
            Assert.Equal("", output);
            Assert.Contains(said, error, StringComparison.Ordinal);
            Assert.Equal(2, exit);
        }
        finally
        {
            TestFolders.Delete(state);
        }
    }

    /// <summary>An agent started where git's helpers are named (its askpass, its gpg or gpgsm) is still the agent's server:
    /// the helper never takes the attach, whose standard output stays empty. The gpg named is a stand-in that would write its
    /// arguments there, and the askpass socket is none, which would fail with git's words.</summary>
    [Theory]
    [InlineData("PASSENGER_GPG", false)]
    [InlineData("PASSENGER_GPG", true)]
    [InlineData("PASSENGER_GPGSM", true)]
    [InlineData("PASSENGER_GIT_ASKPASS", false)]
    [InlineData("PASSENGER_GIT_ASKPASS", true)]
    public async Task GitsHelpersNeverTakeAnAttach(string variable, bool withFolder)
    {
        string state = TestFolders.Create("wayfarer-mcp-attach-");
        try
        {
            string standIn = OperatingSystem.IsWindows() ? Path.Combine(Environment.SystemDirectory, "whoami.exe") : "/bin/echo";
            string value = variable == "PASSENGER_GIT_ASKPASS" ? Path.Combine(state, "no.sock") : standIn;
            (string output, string error, int exit) = await RunAsync(AppContext.BaseDirectory, withFolder ? ["--mcp-attach", state] : ["--mcp-attach"], state,
                new Dictionary<string, string> { [variable] = value });
            Assert.Equal("", output);
            Assert.DoesNotContain("wayfarer:", error, StringComparison.Ordinal);
            Assert.Equal(0, exit);
        }
        finally
        {
            TestFolders.Delete(state);
        }
    }

    /// <summary>On a Windows install (<c>sq.version</c> beside the app), the attach still leaves before Velopack, and an
    /// installer's hook, in any case and in Squirrel's former names, is Velopack's, which ends the process, never refused as
    /// a flag Wayfarer does not know.</summary>
    [Fact]
    public async Task OnAWindowsInstallHooksAreVelopacksAndAttachLeavesFirst()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Velopack installs are Windows'.");
        string root = TestFolders.Create("wayfarer-mcp-install-");
        try
        {
            string current = Path.Combine(root, "current");
            CopyFolder(AppContext.BaseDirectory, current);
            File.WriteAllText(Path.Combine(current, "sq.version"),
                "<?xml version=\"1.0\" encoding=\"utf-8\"?><package><metadata><id>WayfarerWanderer</id><version>0.4.0</version></metadata></package>");
            string state = Directory.CreateDirectory(Path.Combine(root, "state")).FullName;
            (string output, string error, int exit) = await RunAsync(current, ["--mcp-attach", state], state);
            Assert.Equal("", output);
            Assert.DoesNotContain("wayfarer:", error, StringComparison.Ordinal);
            Assert.Equal(0, exit);
            foreach (string[] hook in new[] { new[] { "--VELOAPP-INSTALL", "0.4.0" }, ["--squirrel-install", "0.4.0"] })
            {
                (_, string hookError, int hookExit) = await RunAsync(current, hook, state);
                Assert.DoesNotContain("wayfarer:", hookError, StringComparison.Ordinal);
                Assert.NotEqual(2, hookExit);
            }
        }
        finally
        {
            TestFolders.Delete(root);
        }
    }

    private static void CopyFolder(string from, string to)
    {
        foreach (string folder in Directory.EnumerateDirectories(from, "*", SearchOption.AllDirectories))
        {
            Directory.CreateDirectory(Path.Combine(to, Path.GetRelativePath(from, folder)));
        }
        Directory.CreateDirectory(to);
        foreach (string file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            File.Copy(file, Path.Combine(to, Path.GetRelativePath(from, file)));
        }
    }

    /// <summary>The app host in <paramref name="folder"/> started with no display, its state in <paramref name="state"/> and
    /// none of git's helpers named but those <paramref name="environment"/> names; what it wrote and its exit code.</summary>
    private static async Task<(string Output, string Error, int Exit)> RunAsync(string folder, IReadOnlyList<string> arguments, string state,
        IReadOnlyDictionary<string, string>? environment = null)
    {
        ProcessStartInfo start = new(Path.Combine(folder, OperatingSystem.IsWindows() ? "WayfarerWanderer.App.exe" : "WayfarerWanderer.App"))
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }
        // The runtime this test runs on (…/shared/Microsoft.NETCore.App/VERSION/), for an app host that would otherwise
        // look for it where .NET is installed system-wide.
        start.Environment["DOTNET_ROOT"] = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(typeof(object).Assembly.Location)!, "..", "..", ".."));
        start.Environment["WAYFARER_SETTINGS"] = state;
        start.Environment.Remove("DISPLAY");
        start.Environment.Remove("WAYLAND_DISPLAY");
        foreach (string helper in new[] { "PASSENGER_GIT_ASKPASS", "PASSENGER_GPG", "PASSENGER_GPGSM" })
        {
            start.Environment.Remove(helper);
        }
        foreach ((string name, string value) in environment ?? new Dictionary<string, string>())
        {
            start.Environment[name] = value;
        }
        using Process process = Process.Start(start)!;
        // The agent gone before its first message: the attach serves until its input ends.
        process.StandardInput.Close();
        Task<string> output = process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        Task<string> error = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limit.CancelAfter(TimeSpan.FromMinutes(1));
        try
        {
            await process.WaitForExitAsync(limit.Token);
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        return (await output, await error, process.ExitCode);
    }

    /// <summary>What an agent launches of linked builds, by the real wrappers: the program and the test of <c>core (server)</c> and <c>core (desktop)</c> each say the folder, JDK and
    /// class path of their own build; so does each saved configuration once the window was opened again; and one whose link is gone launches nothing.</summary>
    [AvaloniaFact]
    [Trait("Category", "JVM")]
    public Task AnAgentLaunchesEachLinkedCoreInItsBuildOnItsJdk() => RealBuilds.InAsync(async (root, state) =>
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        int[] jdks = RealBuilds.Jdks();
        RealBuilds.Make(root, jdks[0], jdks[1]);
        foreach (string build in new[] { "desktop", "server" }) RealBuilds.Busy(root, build);
        (string Build, string Other, int Jdk)[] builds = [("server", "desktop", jdks[1]), ("desktop", "server", jdks[0])];
        EditorWindow window = await RealBuilds.OpenAsync(root, state, link: true, "desktop", "server");
        try
        {
            await using (McpClient agent = await McpWindowTests.ConnectAsync(window))
            {
                foreach ((string build, string other, int jdk) in builds)
                {
                    (int Own, int Others) before = (RealBuilds.Ran(root, build), RealBuilds.Ran(root, other));
                    RealBuilds.Is(await RanAsync(agent, $"core ({build}): example.Main"), window.Session!.Linked, root, build, other, jdk);
                    JsonElement tests = McpWindowTests.Json(await McpWindowTests.CallAsync(agent, McpTools.TestsRun, new() { ["module"] = $"core ({build})", ["filter"] = "example.MainTest" }, Long));
                    Assert.Equal(1, tests.GetProperty("passed").GetInt32());
                    RealBuilds.Is(RealBuilds.Said(File.ReadAllText(Path.Combine(root, build, "core", "seen.txt")), "test"), window.Session!.Linked, root, build, other, jdk, "test");
                    Assert.Equal((true, before.Others), (RealBuilds.Ran(root, build) >= before.Own + 2, RealBuilds.Ran(root, other)));
                    await ProfiledAsync(agent, build, other, jdk);
                }
                string refused = McpWindowTests.Text(await McpWindowTests.Refused(agent, McpTools.Run, new() { ["configuration"] = "core: example.Main" }, Long));
                Assert.True(refused.Contains("core (desktop)", StringComparison.Ordinal) && refused.Contains("core (server)", StringComparison.Ordinal), refused);
            }
            foreach ((string build, _, _) in builds)
                await window.Session!.Launches.SaveAsync(new JvmLaunchConfiguration { Name = "Mine", Module = "core", MainClass = "example.Main", Owner = RealBuilds.Owner(window.Session.Linked, root, build) }, cancel);
            await RealBuilds.CloseAsync(window);

            window = await RealBuilds.OpenAsync(root, state, link: false, "desktop", "server");
            await using McpClient again = await McpWindowTests.ConnectAsync(window);
            IReadOnlyList<JvmLaunchConfiguration> saved = await window.Session!.Launches.ListAsync(cancel);
            foreach ((string build, string other, int jdk) in builds)
            {
                JvmLaunchConfiguration mine = Assert.Single(saved, one => one.Name == "Mine" && PathNames.Same(one.Owner!.Root, Path.Combine(root, build)));
                Assert.True((await window.Session.RunAsync(mine, cancel)).ExitCode == 0, string.Join('\n', window.BuildTool.Output));
                RealBuilds.Is(RealBuilds.Said(McpWindowTests.Text(await McpWindowTests.CallAsync(again, McpTools.Output, new() { ["of"] = "run" }))), window.Session!.Linked, root, build, other, jdk);
                RealBuilds.Is(await RanAsync(again, $"core ({build}): example.Main"), window.Session!.Linked, root, build, other, jdk);
            }

            Assert.Null(await RealBuilds.UnlinkAsync(window.Session.Linked, root, "server"));
            (int, int) ran = (RealBuilds.Ran(root, "desktop"), RealBuilds.Ran(root, "server"));
            await McpWindowTests.Refused(again, McpTools.Run, new() { ["configuration"] = "core (server): example.Main" }, Long);
            Assert.NotEqual(0, (await window.Session.RunAsync(saved.Single(one => one.Name == "Mine" && PathNames.Same(one.Owner!.Root, Path.Combine(root, "server"))), cancel)).ExitCode);
            Assert.Contains("The build in server is not linked now", string.Join('\n', window.BuildTool.Output), StringComparison.Ordinal);
            Assert.Equal(ran, (RealBuilds.Ran(root, "desktop"), RealBuilds.Ran(root, "server")));
            RealBuilds.Is(await RanAsync(again, "core: example.Main"), window.Session!.Linked, root, "desktop", "server", jdks[0]);
        }
        finally
        {
            await RealBuilds.CloseAsync(window);
        }

        // The program is the build's own, and the recording is that program's: its class and work, and the build's name.
        async Task ProfiledAsync(McpClient agent, string build, string other, int jdk)
        {
            ProjectSession session = window.Session!;
            JvmProfilingSession? recorded = null;
            string? file = null;
            void Ended(JvmProfilingSession recording, string? written) => (recorded, file) = (recording, written);
            (int Own, int Others) before = (RealBuilds.Ran(root, build), RealBuilds.Ran(root, other));
            session.ProfilingEnded += Ended;
            JsonElement profiled = McpWindowTests.Json(await McpWindowTests.CallAsync(agent, McpTools.Profile, new() { ["configuration"] = $"core ({build}): example.Busy" }, Long));
            await Wait.UntilAsync(() => recorded is not null && !session.IsRunning, "the recording's end", limit: Long);
            session.ProfilingEnded -= Ended;
            RealBuilds.Is(RealBuilds.Said(McpWindowTests.Text(await McpWindowTests.CallAsync(agent, McpTools.Output, new() { ["of"] = "run" })), "busy"), session.Linked, root, build, other, jdk);
            Assert.Equal((before.Own + 1, before.Others), (RealBuilds.Ran(root, build), RealBuilds.Ran(root, other)));
            Assert.Equal($"Busy ({build})", recorded!.Target);
            Assert.True(PathNames.Same(file!, profiled.GetProperty("snapshotPath").GetString()!), file);
            string spots = profiled.GetProperty("hotSpots").GetRawText();
            Assert.Contains($"{build}Work", spots, StringComparison.Ordinal);
            Assert.Contains($"{build}/core/src/main/java/example/Busy.java:", spots, StringComparison.Ordinal);
            Assert.DoesNotContain($"{other}Work", spots, StringComparison.Ordinal);
            JvmProfileSnapshot profile = await JfrSnapshotReader.ReadAsync(file!, cancel);
            Assert.Contains(profile.HotSpots, spot => spot.Method.ToString().Contains($"{build}Work", StringComparison.Ordinal));
        }

        static async Task<RealBuilds.Seen> RanAsync(McpClient agent, string configuration)
        {
            JsonElement ran = McpWindowTests.Json(await McpWindowTests.CallAsync(agent, McpTools.Run, new() { ["configuration"] = configuration }, Long));
            Assert.True(ran.GetProperty("exitCode").GetInt32() == 0, ran.GetRawText());
            return RealBuilds.Said(ran.GetProperty("output").GetString()!);
        }
    });

    private static readonly TimeSpan Long = TimeSpan.FromMinutes(3);
}
