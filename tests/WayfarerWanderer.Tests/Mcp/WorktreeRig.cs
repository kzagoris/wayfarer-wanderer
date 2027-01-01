using System.Diagnostics;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Passenger.Core;
using WayfarerWanderer.App.Mcp;

namespace WayfarerWanderer.Tests;

/// <summary>A repository with a worktree inside its folder, as Claude Code makes its helpers', and one beside it, and the
/// built app started for an agent on it, in a state folder of its own.</summary>
internal sealed class WorktreeRig : IDisposable
{
    private readonly List<Process> started = [];
    private readonly string state = TestFolders.Create("mcp-worktree-state-");

    public WorktreeRig(string? from = null)
    {
        Main = PathNames.Canonical(from ?? TestFolders.Create("mcp-worktrees-"));
        Aside = PathNames.Canonical(TestFolders.Create("mcp-beside-"));
        Inside = Path.Combine(Main, ".wt", "a");
        Beside = Path.Combine(Aside, "b");
    }

    public string Main { get; }
    public string Aside { get; }
    public string Inside { get; }
    public string Beside { get; }

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    /// <summary>What lies in the folder kept as the repository's first commit, and the two worktrees made of it.</summary>
    public void Commit()
    {
        TestGit.Init(Main);
        TestGit.Run(Main, "worktree", "add", "-q", "-b", "a", Inside);
        TestGit.Run(Main, "worktree", "add", "-q", "-b", "b", Beside);
    }

    public Process Start(params string[] arguments) => StartWith([], arguments);

    public Process StartWith(Dictionary<string, string> variables, params string[] arguments)
    {
        ProcessStartInfo start = new(Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "WayfarerWanderer.App.exe" : "WayfarerWanderer.App"), arguments)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        start.Environment["DOTNET_ROOT"] = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(typeof(object).Assembly.Location)!, "..", "..", ".."));
        start.Environment["WAYFARER_SETTINGS"] = state;
        start.Environment[McpNames.StartVariable] = "headless";
        foreach (string gone in (string[])["DISPLAY", "WAYLAND_DISPLAY", McpNames.StartedForVariable])
        {
            start.Environment.Remove(gone);
        }
        foreach ((string name, string value) in variables)
        {
            start.Environment[name] = value;
        }
        Process process = Process.Start(start)!;
        started.Add(process);
        // Its error stream read, so a full pipe never stops it.
        _ = process.StandardError.BaseStream.CopyToAsync(Stream.Null, Cancel);
        return process;
    }

    public static Task<McpClient> ClientAsync(Process agent) =>
        McpClient.CreateAsync(new StreamClientTransport(agent.StandardInput.BaseStream, agent.StandardOutput.BaseStream),
            new McpClientOptions { ClientInfo = new Implementation { Name = "test-agent", Version = "1.0" } }, cancellationToken: Cancel);

    /// <summary>The agent gone: its Wayfarer's or relay's input closed, and that ended by itself, with 0.</summary>
    public static async Task EndAsync(Process agent)
    {
        agent.StandardInput.Close();
        await Wait.UntilAsync(() => agent.HasExited, "an agent's Wayfarer to end with its input");
        Assert.Equal(0, agent.ExitCode);
    }

    /// <summary>The Wayfarers claimed to answer about worktrees now, by those started here.</summary>
    public WorktreeClaims.Claimed[] Claims()
    {
        WorktreeClaims.Claimed[] claimed = [];
        InItsState(() => claimed = [.. WorktreeClaims.All()]);
        return claimed;
    }

    /// <summary>Something looked at in the state folder of those started here.</summary>
    public void InItsState(Action look)
    {
        using (SharesState())
        {
            look();
        }
    }

    /// <summary>This process in the state folder of those started here until what this gives is disposed, so a window opened in
    /// it is one of the person's to them.</summary>
    public IDisposable SharesState() => new Sharing(state);

    /// <summary>The state folder of those started here.</summary>
    public string State => state;

    private sealed class Sharing : IDisposable
    {
        private readonly string? was = Environment.GetEnvironmentVariable("WAYFARER_SETTINGS");

        public Sharing(string state) => Environment.SetEnvironmentVariable("WAYFARER_SETTINGS", state);

        public void Dispose() => Environment.SetEnvironmentVariable("WAYFARER_SETTINGS", was);
    }

    /// <summary>What the logs of those started here say.</summary>
    public string Logs() => Directory.Exists(Path.Combine(state, "logs"))
        ? string.Join("\n", Directory.EnumerateFiles(Path.Combine(state, "logs"), "*.log").Select(File.ReadAllText)) : "(no logs)";

    public void Dispose()
    {
        foreach (Process process in started)
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(TimeSpan.FromSeconds(10));
            }
            process.Dispose();
        }
        foreach (string folder in (string[])[Main, Aside, state])
        {
            TestFolders.Delete(folder);
        }
    }
}
