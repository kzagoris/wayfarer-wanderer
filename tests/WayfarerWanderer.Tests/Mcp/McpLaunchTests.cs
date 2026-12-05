using System.Diagnostics;
using WayfarerWanderer.App;

namespace WayfarerWanderer.Tests;

/// <summary>The command line's Model Context Protocol flags: <c>--mcp-attach [PID] [FOLDER]</c> read as Passenger reads it
/// and refusing every other flag, <c>--no-mcp</c> a window that never lets agents in, and an agent's server leaving its
/// standard output to the agent, nothing of Velopack or Avalonia started.</summary>
public class McpLaunchTests
{
    [Fact]
    public void AttachTakesAProcessIdAndAFolderEachOptional()
    {
        string folder = Path.Combine(Path.GetTempPath(), "some project");
        Assert.Equal(new LaunchArguments(null, false) { McpAttach = true }, LaunchArguments.Parse(["--mcp-attach"]));
        Assert.Equal(new LaunchArguments(null, false) { McpAttach = true, AttachTo = 4242 }, LaunchArguments.Parse(["--mcp-attach", "4242"]));
        Assert.Equal(new LaunchArguments(Path.GetFullPath(folder), false) { McpAttach = true }, LaunchArguments.Parse(["--mcp-attach", folder]));
        Assert.Equal(new LaunchArguments(Path.GetFullPath(folder), false) { McpAttach = true, AttachTo = 7 },
            LaunchArguments.Parse(["--mcp-attach", "7", folder]));
        // The folder first, then the flag: only straight after the flag are digits a process id.
        Assert.Equal(new LaunchArguments(Path.GetFullPath(folder), false) { McpAttach = true }, LaunchArguments.Parse([folder, "--mcp-attach"]));
        Assert.Equal(new LaunchArguments(Path.GetFullPath("123"), false) { McpAttach = true }, LaunchArguments.Parse(["--mcp-attach", "./123"]));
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
    [InlineData("--mcp")]
    [InlineData("--mcp", "--mcp-attach")]
    public void AnythingElseIsFatal(params string[] arguments) => Assert.Throws<FormatException>(() => LaunchArguments.Parse(arguments));

    [Fact]
    public void AttachRefusesASecondFolderOrAFile()
    {
        string file = Path.GetTempFileName();
        try
        {
            Assert.Throws<FormatException>(() => LaunchArguments.Parse(["--mcp-attach", "12", "a", "b"]));
            Assert.Throws<FormatException>(() => LaunchArguments.Parse(["--mcp-attach", file]));
        }
        finally
        {
            File.Delete(file);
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

    /// <summary>The built app started as an agent starts it: nothing on standard output, which is the agent's JSON-RPC, and
    /// why it stops on its error stream. Started with no display, so a start that went on to Avalonia could show nothing.</summary>
    [Fact]
    public async Task AttachWritesNothingOnStandardOutput()
    {
        string state = Directory.CreateTempSubdirectory("wayfarer-mcp-attach-").FullName;
        try
        {
            ProcessStartInfo start = new(Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "WayfarerWanderer.App.exe" : "WayfarerWanderer.App"))
            {
                ArgumentList = { "--mcp-attach", state },
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            // The runtime this test runs on (…/shared/Microsoft.NETCore.App/VERSION/), for an app host that would otherwise
            // look for it where .NET is installed system-wide.
            start.Environment["DOTNET_ROOT"] = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(typeof(object).Assembly.Location)!, "..", "..", ".."));
            start.Environment["WAYFARER_SETTINGS"] = state;
            start.Environment.Remove("DISPLAY");
            start.Environment.Remove("WAYLAND_DISPLAY");
            using Process process = Process.Start(start)!;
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
            Assert.Equal("", await output);
            Assert.Contains("--mcp-attach", await error, StringComparison.Ordinal);
            Assert.Equal(2, process.ExitCode);
        }
        finally
        {
            Directory.Delete(state, recursive: true);
        }
    }
}
