// Adapted from Passenger 91ab762a tests/Passenger.UnitTests/Mcp/AgentSetupTests.cs, MIT (notices/Passenger/LICENSE).
using System.Text;
using System.Text.Json;
using Passenger.Core;
using WayfarerWanderer.App.Mcp;

namespace WayfarerWanderer.Tests;

/// <summary>The setup commands and configs Settings › MCP Server shows for Wayfarer, written for the Terminal's shell
/// and using an executable path that outlives updates (AppImage, Velopack <c>current</c>, macOS bundle, portable).</summary>
public sealed class AgentSetupTests
{
    private static readonly string[] Paths =
    [
        "C:\\Users\\O'Brien\\R&D\\WayfarerWanderer.App.exe",
        "C:\\Program Files\\R&D (x86)\\WayfarerWanderer\\current\\WayfarerWanderer.App.exe",
        "C:\\Users\\a$b\\5^2 100%\\WayfarerWanderer.App.exe",
        "/opt/my apps/$(touch ran);`x`|y/WayfarerWanderer.App",
    ];

    [Fact]
    public void ShellOfReadsTheTerminalsShellAndRunInNamesIt()
    {
        Assert.Equal(ShellKind.PowerShell, AgentSetup.ShellOf("pwsh -NoLogo"));
        Assert.Equal(ShellKind.PowerShell, AgentSetup.ShellOf("\"C:\\Program Files\\PowerShell\\7\\pwsh.exe\" -NoLogo"));
        Assert.Equal(ShellKind.Cmd, AgentSetup.ShellOf("C:\\WINDOWS\\system32\\cmd.exe"));
        Assert.Equal(ShellKind.Zsh, AgentSetup.ShellOf("/bin/zsh -l"));
        Assert.Equal(ShellKind.Fish, AgentSetup.ShellOf("/opt/homebrew/bin/fish"));
        Assert.Equal(ShellKind.Nushell, AgentSetup.ShellOf("/usr/bin/nu"));

        Assert.Equal("PowerShell", new AgentSetup("/bin/w", null, ShellKind.PowerShell).RunIn);
        Assert.Equal("cmd", new AgentSetup("/bin/w", null, ShellKind.Cmd).RunIn);
        Assert.Equal("fish", new AgentSetup("/bin/w", null, ShellKind.Fish).RunIn);
        Assert.Equal("Nushell", new AgentSetup("/bin/w", null, ShellKind.Nushell).RunIn);
        Assert.Null(new AgentSetup("/bin/w", null, ShellKind.Bash).RunIn);
        Assert.Null(new AgentSetup("/bin/w", null, ShellKind.Zsh).RunIn);
    }

    [Fact]
    public void CommandsReachTheAgentsCliAsTheSameWordsInShAndPowerShell()
    {
        foreach (string path in Paths)
        {
            Check(path, ShellKind.Posix, ShReads);
            Check(path, ShellKind.PowerShell, PowerShellReads);
        }
    }

    [Fact]
    public void ConfigSnippetsAreValidJsonAndTomlNamingWayfarer()
    {
        const string exe = "/Applications/WayfarerWanderer.app/Contents/Resources/app/WayfarerWanderer.App";
        const string folder = "/Users/ada/work/my \"app\"";
        AgentSetup withFolder = new(exe, folder, ShellKind.Zsh);
        AgentSetup noFolder = new(exe, null, ShellKind.Zsh);

        using JsonDocument mcpJson = JsonDocument.Parse(withFolder.McpJson);
        JsonElement server = mcpJson.RootElement.GetProperty("mcpServers").GetProperty(McpNames.Server);
        Assert.Equal(exe, server.GetProperty("command").GetString());
        Assert.Equal(["--mcp-attach"], server.GetProperty("args").EnumerateArray().Select(e => e.GetString()));

        using JsonDocument desktop = JsonDocument.Parse(withFolder.ClaudeDesktop);
        JsonElement desktopArgs = desktop.RootElement.GetProperty("mcpServers").GetProperty(McpNames.Server).GetProperty("args");
        Assert.Equal(["--mcp-attach", folder], desktopArgs.EnumerateArray().Select(e => e.GetString()));

        using JsonDocument desktopNoFolder = JsonDocument.Parse(noFolder.ClaudeDesktop);
        JsonElement placeholderArgs = desktopNoFolder.RootElement.GetProperty("mcpServers").GetProperty(McpNames.Server).GetProperty("args");
        Assert.Equal(["--mcp-attach", AgentSetup.FolderPlaceholder], placeholderArgs.EnumerateArray().Select(e => e.GetString()));

        Assert.Contains($"[mcp_servers.{McpNames.Server}]", withFolder.CodexToml, StringComparison.Ordinal);
        Assert.Contains($"command = \"{exe}\"", withFolder.CodexToml, StringComparison.Ordinal);
        Assert.Contains("args = [\"--mcp-attach\"]", withFolder.CodexToml, StringComparison.Ordinal);

        using JsonDocument openCode = JsonDocument.Parse(withFolder.OpenCode);
        JsonElement oc1 = openCode.RootElement.GetProperty("mcp").GetProperty(McpNames.Server);
        Assert.Equal([exe, "--mcp-attach"], oc1.GetProperty("command").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal(AgentSetup.OpenCodeTimeout, oc1.GetProperty("timeout").GetInt32());

        using JsonDocument openCode2 = JsonDocument.Parse(withFolder.OpenCode2);
        JsonElement oc2 = openCode2.RootElement.GetProperty("mcp").GetProperty("servers").GetProperty(McpNames.Server);
        Assert.Equal([exe, "--mcp-attach"], oc2.GetProperty("command").EnumerateArray().Select(e => e.GetString()));
        Assert.False(oc2.GetProperty("codemode").GetBoolean());
        Assert.Equal(AgentSetup.OpenCode2Timeout, oc2.GetProperty("timeout").GetProperty("execution").GetInt32());
    }

    [Fact]
    public void InstalledAppPathOutlivesUpdatesAcrossPlatforms()
    {
        // Linux AppImage uses $APPIMAGE, not the mounted usr/bin binary.
        Assert.Equal("/home/ada/Apps/WayfarerWanderer.AppImage",
            InstalledApp.ProgramOf("/home/ada/Apps/WayfarerWanderer.AppImage", "/tmp/.mount_Wayfar/usr/bin/WayfarerWanderer.App"));

        // Windows Velopack install uses the stable current\ folder.
        Assert.Equal(@"C:\Users\ada\AppData\Local\WayfarerWanderer\current\WayfarerWanderer.App.exe",
            InstalledApp.ProgramOf(null, @"C:\Users\ada\AppData\Local\WayfarerWanderer\app-0.4.0\WayfarerWanderer.App.exe",
                @"C:\Users\ada\AppData\Local\WayfarerWanderer\current"));

        // macOS bundle resolves both Contents/Resources/app and Contents/MacOS paths.
        const string macBinary = "/Applications/WayfarerWanderer.app/Contents/Resources/app/WayfarerWanderer.App";
        Assert.Equal(macBinary, InstalledApp.ProgramOf(null, macBinary));
        Assert.Equal("/Applications/WayfarerWanderer.app", InstalledApp.BundleOf(macBinary));
        Assert.Equal("/Applications/WayfarerWanderer.app", InstalledApp.BundleOf("/Applications/WayfarerWanderer.app/Contents/MacOS/WayfarerWanderer"));
        Assert.Null(InstalledApp.BundleOf("/opt/wayfarer/WayfarerWanderer.App"));

        // Portable copy uses its own path; dotnet or test host falls back to Product.Program.
        Assert.Equal("/opt/portable/WayfarerWanderer.App", InstalledApp.ProgramOf(null, "/opt/portable/WayfarerWanderer.App"));
        Assert.Equal("/build/WayfarerWanderer.App", InstalledApp.ProgramOf(null, "/usr/bin/dotnet", null, "/build/WayfarerWanderer.App"));
        Assert.Equal("/build/WayfarerWanderer.App", InstalledApp.ProgramOf(null, "/build/WayfarerWanderer.Tests", null, "/build/WayfarerWanderer.App"));
    }

    private static void Check(string path, ShellKind shell, Func<string, List<string>?> reads)
    {
        AgentSetup setup = new(path, null, shell);
        foreach ((string agent, string command) in new[] { ("claude", setup.ClaudeCode), ("codex", setup.Codex) })
        {
            string[] meant = [agent, "mcp", "add", McpNames.Server, "--", path, "--mcp-attach"];
            List<string>? read = reads(command);
            Assert.True(read is not null && read.SequenceEqual(meant),
                $"{shell} runs {command} as {(read is null ? "something else" : $"[{string.Join(", ", read)}]")}");
        }
    }

    private static List<string>? ShReads(string line)
    {
        List<string> words = [];
        StringBuilder word = new();
        bool inWord = false;
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (c is ' ' or '\t')
            {
                if (inWord)
                {
                    words.Add(word.ToString());
                    word.Clear();
                    inWord = false;
                }
                continue;
            }
            inWord = true;
            if (c == '\'')
            {
                int end = line.IndexOf('\'', i + 1);
                if (end < 0)
                {
                    return null;
                }
                word.Append(line, i + 1, end - i - 1);
                i = end;
            }
            else if (c == '"')
            {
                for (i++; i < line.Length && line[i] != '"'; i++)
                {
                    if (line[i] is '$' or '`')
                    {
                        return null;
                    }
                    if (line[i] == '\\' && i + 1 < line.Length && line[i + 1] is '$' or '`' or '"' or '\\')
                    {
                        i++;
                    }
                    word.Append(line[i]);
                }
                if (i == line.Length)
                {
                    return null;
                }
            }
            else if (c == '\\')
            {
                if (++i == line.Length)
                {
                    return null;
                }
                word.Append(line[i]);
            }
            else if ("&;|<>()$`*?[]{}~#!".Contains(c, StringComparison.Ordinal))
            {
                return null;
            }
            else
            {
                word.Append(c);
            }
        }
        if (inWord)
        {
            words.Add(word.ToString());
        }
        return words;
    }

    private const string PowerShellQuotes = "'\u2018\u2019\u201A\u201B";

    private static List<string>? PowerShellReads(string line)
    {
        List<string> words = [];
        StringBuilder word = new();
        bool inWord = false;
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (c is ' ' or '\t')
            {
                if (inWord)
                {
                    words.Add(word.ToString());
                    word.Clear();
                    inWord = false;
                }
                continue;
            }
            inWord = true;
            if (PowerShellQuotes.Contains(c, StringComparison.Ordinal))
            {
                for (i++; ; i++)
                {
                    if (i == line.Length)
                    {
                        return null;
                    }
                    if (PowerShellQuotes.Contains(line[i], StringComparison.Ordinal))
                    {
                        if (i + 1 < line.Length && PowerShellQuotes.Contains(line[i + 1], StringComparison.Ordinal))
                        {
                            word.Append(line[++i]);
                            continue;
                        }
                        break;
                    }
                    word.Append(line[i]);
                }
            }
            else if ("\"`$@&|;(){}<>,#".Contains(c, StringComparison.Ordinal))
            {
                return null;
            }
            else
            {
                word.Append(c);
            }
        }
        if (inWord)
        {
            words.Add(word.ToString());
        }
        return words;
    }
}
