// Adapted from Passenger 914d39e52 tests/Passenger.Tests/McpTests.cs (the loud startup hook), MIT (notices/Passenger/LICENSE).
using System.Diagnostics;
using Avalonia.Headless.XUnit;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Passenger.Core;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Mcp;

namespace WayfarerWanderer.Tests;

/// <summary>The MCP server's reliability: an agent's own Wayfarer (<c>--mcp</c>) keeps its standard output for JSON-RPC
/// alone, whatever else in the process writes there; a start with no display on Linux says why at once; and an agent's
/// relay joining a window by folder lets go of one that opened another folder between its pick and its handshake.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed class McpHardeningTests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    /// <summary>Code loaded into an agent's own Wayfarer writes to its standard output by each way there is
    /// (<see cref="LoudStartupHook"/>): the agent's next call is answered, its protocol untouched, and wayfarer.log keeps
    /// each line, said as where it was written.</summary>
    [Fact]
    public async Task WhatElseWritesToAnAgentsWayfarersStandardOutputReachesItsLogAndTheNextCallIsAnswered()
    {
        string folder = McpWindowTests.Folder();
        string state = TestFolders.Create("wayfarer-mcp-loud-");
        string written = Path.Combine(state, "written");
        string exe = Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "WayfarerWanderer.App.exe" : "WayfarerWanderer.App");
        ProcessStartInfo start = new(exe)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = folder,
        };
        start.ArgumentList.Add(LaunchArguments.McpFlag);
        start.ArgumentList.Add(folder);
        start.Environment["DOTNET_ROOT"] = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(typeof(object).Assembly.Location)!, "..", "..", ".."));
        start.Environment["WAYFARER_SETTINGS"] = state;
        start.Environment[McpNames.StartVariable] = "headless";
        start.Environment[McpNames.LanguageServerVariable] = "off";
        start.Environment["DOTNET_STARTUP_HOOKS"] = typeof(LoudStartupHook).Assembly.Location;
        start.Environment[LoudStartupHook.Variable] = written;
        start.Environment.Remove("DISPLAY");
        start.Environment.Remove("WAYLAND_DISPLAY");
        using Process process = Process.Start(start) ?? throw new InvalidOperationException("WayfarerWanderer.App --mcp did not start");
        _ = process.StandardError.ReadToEndAsync(Cancel);
        try
        {
            await using McpClient agent = await McpClient.CreateAsync(new StreamClientTransport(process.StandardInput.BaseStream, process.StandardOutput.BaseStream),
                cancellationToken: Cancel);
            CallToolResult first = await agent.CallToolAsync(McpTools.Workspace, cancellationToken: Cancel);
            Assert.True(first.IsError != true, McpWindowTests.Text(first));

            File.WriteAllText(written + ".asked", string.Empty);
            await McpWindowTests.Pumped(() => File.Exists(written), TimeSpan.FromSeconds(30));
            Assert.True(File.Exists(written), "The code loaded into Wayfarer did not write to its standard output");

            CallToolResult after = await agent.CallToolAsync(McpTools.Workspace, cancellationToken: Cancel);
            Assert.True(after.IsError != true, McpWindowTests.Text(after));
            Assert.Equal(folder, McpWindowTests.Json(after).GetProperty("folder").GetString());

            string log = Path.Combine(state, "logs", "wayfarer.log");
            string[] said =
            [
                "Console: Loud wrote through the console",
                $"{StandardOutput.Unnamed}Loud wrote to the standard output",
                $"{StandardOutput.Unnamed}Loud wrote through a program it started",
            ];
            string Read()
            {
                try
                {
                    using FileStream stream = new(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    return new StreamReader(stream).ReadToEnd();
                }
                catch (IOException)
                {
                    return string.Empty;
                }
            }
            await McpWindowTests.Pumped(() => said.All(line => Read().Contains(line, StringComparison.Ordinal)), TimeSpan.FromSeconds(30));
            string kept = Read();
            Assert.All(said, line => Assert.Contains(line, kept, StringComparison.Ordinal));
        }
        finally
        {
            try
            {
                process.StandardInput.Close();
            }
            catch (IOException)
            {
            }
            if (!process.WaitForExit(TimeSpan.FromSeconds(20)))
            {
                process.Kill(entireProcessTree: true);
            }
            try { TestFolders.Delete(folder); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            try { TestFolders.Delete(state); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    [Fact]
    public void ALinuxStartWithNoDisplaySaysWhyAndWhatToDo()
    {
        Dictionary<string, string> none = [];
        Assert.Null(XDisplay.LackIn(linux: false, name => none.GetValueOrDefault(name)));
        string? lack = XDisplay.LackIn(linux: true, name => none.GetValueOrDefault(name));
        Assert.NotNull(lack);
        Assert.Contains("DISPLAY and WAYLAND_DISPLAY are not set", lack, StringComparison.Ordinal);
        Assert.Contains("set DISPLAY", lack, StringComparison.Ordinal);
        Assert.DoesNotContain("assenger", lack, StringComparison.OrdinalIgnoreCase);

        Dictionary<string, string> wayland = new() { [NoDisplay.Wayland] = "wayland-0" };
        Assert.Contains("Xwayland", XDisplay.LackIn(linux: true, name => wayland.GetValueOrDefault(name)), StringComparison.Ordinal);
        // The socket a process nobody sees names in a compositor's place is no session's.
        Dictionary<string, string> nowhere = new() { [NoDisplay.Wayland] = NoDisplay.Nowhere };
        Assert.Contains("are not set", XDisplay.LackIn(linux: true, name => nowhere.GetValueOrDefault(name)), StringComparison.Ordinal);
        Dictionary<string, string> x = new() { [NoDisplay.X11] = ":0" };
        Assert.Null(XDisplay.LackIn(linux: true, name => x.GetValueOrDefault(name)));
    }

    /// <summary>On Linux, the desktop app started with no display ends at once with exit code 2 and says why, rather than
    /// Avalonia's X11 platform ending it on an exception, and an agent's relay with no window to join refuses its call at
    /// once, saying why, rather than waiting out its start limit for a window that never comes.</summary>
    [Fact]
    public async Task OnLinuxNoDisplayEndsTheStartAndRefusesTheRelaysCallAtOnce()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Only Linux takes a window's display from the environment.");
        string folder = McpWindowTests.Folder();
        string state = TestFolders.Create("wayfarer-no-display-");
        string exe = Path.Combine(AppContext.BaseDirectory, "WayfarerWanderer.App");
        try
        {
            ProcessStartInfo desktop = Command(exe, state, folder);
            desktop.ArgumentList.Add(folder);
            using (Process started = Process.Start(desktop)!)
            {
                Task<string> error = started.StandardError.ReadToEndAsync(Cancel);
                Assert.True(started.WaitForExit(TimeSpan.FromSeconds(30)), "The desktop start with no display did not end");
                Assert.Equal(2, started.ExitCode);
                Assert.Contains("DISPLAY and WAYLAND_DISPLAY are not set", await error, StringComparison.Ordinal);
            }

            ProcessStartInfo relay = Command(exe, state, folder);
            relay.ArgumentList.Add(LaunchArguments.McpAttachFlag);
            relay.ArgumentList.Add(folder);
            relay.RedirectStandardInput = true;
            relay.RedirectStandardOutput = true;
            using Process attach = Process.Start(relay)!;
            _ = attach.StandardError.ReadToEndAsync(Cancel);
            try
            {
                await using McpClient agent = await McpClient.CreateAsync(new StreamClientTransport(attach.StandardInput.BaseStream, attach.StandardOutput.BaseStream),
                    cancellationToken: Cancel);
                Stopwatch clock = Stopwatch.StartNew();
                CallToolResult refused = await agent.CallToolAsync(McpTools.Workspace, cancellationToken: Cancel);
                Assert.True(refused.IsError);
                Assert.Contains("DISPLAY and WAYLAND_DISPLAY are not set", McpWindowTests.Text(refused), StringComparison.Ordinal);
                Assert.Contains("--mcp FOLDER", McpWindowTests.Text(refused), StringComparison.Ordinal);
                Assert.True(clock.Elapsed < TimeSpan.FromSeconds(30), $"The refusal took {clock.Elapsed}");
            }
            finally
            {
                attach.StandardInput.Close();
                if (!attach.WaitForExit(TimeSpan.FromSeconds(20)))
                {
                    attach.Kill(entireProcessTree: true);
                }
            }
        }
        finally
        {
            TestFolders.Delete(folder);
            TestFolders.Delete(state);
        }

        static ProcessStartInfo Command(string exe, string state, string folder)
        {
            ProcessStartInfo start = new(exe) { UseShellExecute = false, RedirectStandardError = true, WorkingDirectory = folder };
            start.Environment["DOTNET_ROOT"] = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(typeof(object).Assembly.Location)!, "..", "..", ".."));
            start.Environment["WAYFARER_SETTINGS"] = state;
            start.Environment.Remove("DISPLAY");
            start.Environment.Remove("WAYLAND_DISPLAY");
            start.Environment.Remove(McpNames.StartVariable);
            return start;
        }
    }

    /// <summary>The race docs/todo.md kept: a relay picks a window by the folder it has open, and that window opens another
    /// folder before the handshake ends. The seam between the handshake and the second read of its folder has the window
    /// picked first move (its .folder names another): the relay lets go of it and joins the next window over the agent's
    /// folder, recording that one's folder; a window that keeps moving is let go of each time, and after
    /// <see cref="McpProxy.JoinTries"/> the call is refused, no Wayfarer started.</summary>
    [AvaloniaFact]
    public async Task ARelayLetsGoOfAWindowThatOpenedAnotherFolderAsItJoinedAndPicksAgain()
    {
        string outer = McpWindowTests.Folder();
        string inner = Path.Combine(outer, "inner");
        Directory.CreateDirectory(inner);
        string elsewhere = McpWindowTests.Folder();
        EditorWindow innermost = EditorApplication.CreateWindow(null);
        EditorWindow around = EditorApplication.CreateWindow(null);
        try
        {
            foreach ((EditorWindow window, string folder) in new[] { (innermost, inner), (around, outer) })
            {
                window.AgentsUnattended = true;
                window.Show();
                await window.OpenWorkspaceAsync(folder, Cancel);
            }
            string innermostSocket = innermost.AgentSocketPath!;
            string aroundSocket = around.AgentSocketPath!;
            Assert.Equal(inner, McpHost.WindowFolder(innermostSocket));

            // The innermost is picked first; it opens another folder between the pick and the handshake's end.
            List<string> joined = [];
            McpProxy proxy = McpProxy.ForTest(null, inner, (socket, attempt) =>
            {
                joined.Add(socket);
                if (attempt == 1)
                {
                    File.WriteAllText(McpHost.FolderFile(socket), elsewhere);
                }
                return Task.CompletedTask;
            });
            await McpWindowTests.Until(proxy.JoinForTestAsync(Cancel));
            Assert.Equal([innermostSocket, aroundSocket], joined);
            Assert.Equal(aroundSocket, proxy.JoinedPath);
            Assert.Equal(outer, proxy.JoinedOn);
            proxy.LeaveForTest();

            // A window that moves at every handshake is let go of each time, then the call refused: nothing is started.
            File.WriteAllText(McpHost.FolderFile(innermostSocket), inner);
            Dictionary<string, string> folders = new(StringComparer.Ordinal) { [innermostSocket] = inner, [aroundSocket] = outer };
            int handshakes = 0;
            McpProxy restless = McpProxy.ForTest(null, inner, (socket, attempt) =>
            {
                handshakes = attempt;
                foreach ((string other, string own) in folders)
                {
                    File.WriteAllText(McpHost.FolderFile(other), own);
                }
                File.WriteAllText(McpHost.FolderFile(socket), elsewhere);
                return Task.CompletedTask;
            });
            InvalidOperationException refused = await Assert.ThrowsAsync<InvalidOperationException>(async () => await McpWindowTests.Until(restless.JoinForTestAsync(Cancel)));
            Assert.Equal(McpProxy.JoinTries, handshakes);
            Assert.Contains("opened another folder as the agent joined it", refused.Message, StringComparison.Ordinal);
            Assert.Null(restless.JoinedPath);
        }
        finally
        {
            innermost.Close();
            around.Close();
            TestFolders.Delete(outer);
            TestFolders.Delete(elsewhere);
        }
    }

    /// <summary>An agent whose folder no window holds joins the nearest window on a folder inside it, and its open of what
    /// another window has open goes to that window (a file to the innermost holding it), each without a Wayfarer started.</summary>
    [AvaloniaFact]
    public async Task AnAgentJoinsAWindowInsideItsFolderAndItsOpenGoesToTheWindowOnWhatItNames()
    {
        string root = McpWindowTests.Folder();
        string module = Directory.CreateDirectory(Path.Combine(root, "module")).FullName;
        string deep = Directory.CreateDirectory(Path.Combine(module, "nested", "deep")).FullName;
        string file = Path.Combine(deep, "Deep.java");
        File.WriteAllText(file, "class Deep {}");
        string other = McpWindowTests.Folder();
        EditorWindow[] windows = [EditorApplication.CreateWindow(null), EditorApplication.CreateWindow(null), EditorApplication.CreateWindow(null)];
        McpProxy proxy = McpProxy.ForTest(null, root, null);
        try
        {
            foreach ((EditorWindow window, string folder) in windows.Zip([deep, module, other]))
            {
                window.AgentsUnattended = true;
                window.Show();
                await window.OpenWorkspaceAsync(folder, Cancel);
            }
            await McpWindowTests.Until(proxy.JoinForTestAsync(Cancel));
            Assert.Equal(module, proxy.JoinedOn);

            // What the joined window holds stays there, though another holds it closer.
            await McpWindowTests.Until(proxy.JoinForTestAsync(Cancel, opens: Path.Combine("nested", "deep", "Deep.java")));
            Assert.Equal(module, proxy.JoinedOn);
            await McpWindowTests.Until(proxy.JoinForTestAsync(Cancel, opens: other));
            Assert.Equal(other, proxy.JoinedOn);
            await McpWindowTests.Until(proxy.JoinForTestAsync(Cancel, opens: file));
            Assert.Equal(deep, proxy.JoinedOn);
            // A path that is not there is the joined window's to refuse.
            await McpWindowTests.Until(proxy.JoinForTestAsync(Cancel, opens: Path.Combine(other, "none")));
            Assert.Equal(deep, proxy.JoinedOn);
        }
        finally
        {
            proxy.LeaveForTest();
            foreach (EditorWindow window in windows)
            {
                window.Close();
            }
            TestFolders.Delete(root);
            TestFolders.Delete(other);
        }
    }

    /// <summary>A worktree inside its repository's folder is a checkout of its own: an agent in it joins the window on it,
    /// never the repository's, whose agent never joins the worktree's, and an open of a file there goes to the worktree's.</summary>
    [AvaloniaFact]
    public async Task AnAgentInAWorktreeInsideItsRepositoryJoinsTheWindowOnTheWorktree()
    {
        string repository = McpWindowTests.Folder();
        Directory.CreateDirectory(Path.Combine(repository, ".git", "worktrees", "x"));
        string worktree = Directory.CreateDirectory(Path.Combine(repository, ".agents", "x")).FullName;
        File.WriteAllText(Path.Combine(worktree, ".git"), $"gitdir: {Path.Combine(repository, ".git", "worktrees", "x")}\n");
        string source = Directory.CreateDirectory(Path.Combine(worktree, "src")).FullName;
        string file = Path.Combine(source, "X.java");
        File.WriteAllText(file, "class X {}");
        EditorWindow onRepository = EditorApplication.CreateWindow(null);
        EditorWindow onWorktree = EditorApplication.CreateWindow(null);
        McpProxy inWorktree = McpProxy.ForTest(null, source, null);
        McpProxy inRepository = McpProxy.ForTest(null, repository, null);
        try
        {
            // The repository's window the newest, so nothing but the checkout tells the two apart.
            foreach ((EditorWindow window, string folder) in new[] { (onWorktree, worktree), (onRepository, repository) })
            {
                window.AgentsUnattended = true;
                window.Show();
                await window.OpenWorkspaceAsync(folder, Cancel);
            }
            await McpWindowTests.Until(inWorktree.JoinForTestAsync(Cancel));
            Assert.Equal(worktree, inWorktree.JoinedOn);
            await McpWindowTests.Until(inRepository.JoinForTestAsync(Cancel));
            Assert.Equal(repository, inRepository.JoinedOn);
            await McpWindowTests.Until(inRepository.JoinForTestAsync(Cancel, opens: file));
            Assert.Equal(worktree, inRepository.JoinedOn);
        }
        finally
        {
            inWorktree.LeaveForTest();
            inRepository.LeaveForTest();
            onRepository.Close();
            onWorktree.Close();
            TestFolders.Delete(repository);
        }
    }

    /// <summary>A read that takes what made the connection readable between the look's two questions is no end of it; an end
    /// stays readable with nothing to read.</summary>
    [Fact]
    public void AReadUnderWayIsNotTakenForTheEndOfAConnection()
    {
        Queue<bool> readable = new([true, false]);
        Assert.False(McpProxy.LooksEnded(readable.Dequeue, () => 0));
        Assert.False(McpProxy.LooksEnded(() => true, () => 12));
        Assert.False(McpProxy.LooksEnded(() => false, () => 0));
        Assert.True(McpProxy.LooksEnded(() => true, () => 0));
    }
}
