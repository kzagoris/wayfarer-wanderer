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
    public void CommandsReachTheAgentsCliAsTheSameWordsInShPowerShellCmdFishAndNushell()
    {
        foreach (string path in Paths)
        {
            Check(path, ShellKind.Posix, ShReads);
            Check(path, ShellKind.PowerShell, PowerShellReads);
            Check(path, ShellKind.Cmd, CmdReads);
            Check(path, ShellKind.Fish, FishReads);
            Check(path, ShellKind.Nushell, NushellReads);
        }
        if (FindOnPath("fish") is { } fish)
        {
            foreach (string path in Paths)
            {
                CheckLiveShell(path, ShellKind.Fish, fish, "-c",
                    quoted => $"printf '%s\\0' claude mcp add {McpNames.Server} -- {quoted} --mcp-attach");
            }
        }
        if (FindOnPath("nu") is { } nu)
        {
            foreach (string path in Paths)
            {
                CheckLiveShell(path, ShellKind.Nushell, nu, "-c",
                    quoted => $"[claude mcp add {McpNames.Server} -- {quoted} --mcp-attach] | str join (char nul)");
            }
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
        Assert.Contains($"tool_timeout_sec = {AgentSetup.CodexTimeout}", withFolder.CodexToml, StringComparison.Ordinal);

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
    public void CodexTomlRoundTripsSupplementaryUnicodeExecutablePath()
    {
        const string exe = "/opt/🧭/my \"app\"\\WayfarerWanderer.App";
        AgentSetup setup = new(exe, null, ShellKind.Zsh);
        using System.Diagnostics.Process process = new()
        {
            StartInfo = new System.Diagnostics.ProcessStartInfo("python3", ["-c", "import json, sys, tomllib; print(json.dumps(tomllib.loads(sys.stdin.read())))"])
            {
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                // Python reads its standard input in the console's code page on Windows unless told UTF-8.
                StandardInputEncoding = new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
                StandardOutputEncoding = System.Text.Encoding.UTF8,
                Environment = { ["PYTHONUTF8"] = "1" },
            },
        };
        process.Start();
        process.StandardInput.Write(setup.CodexToml);
        process.StandardInput.Close();
        string output = process.StandardOutput.ReadToEnd();
        string error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, $"TOML parser rejected CodexToml:\n{setup.CodexToml}\nError: {error}");

        using JsonDocument parsed = JsonDocument.Parse(output);
        JsonElement server = parsed.RootElement.GetProperty("mcp_servers").GetProperty(McpNames.Server);
        Assert.Equal(exe, server.GetProperty("command").GetString());
        Assert.Equal(["--mcp-attach"], server.GetProperty("args").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal(AgentSetup.CodexTimeout, server.GetProperty("tool_timeout_sec").GetInt32());
    }

    [Fact]
    public void InstalledAppKeepsRenamedPortableHostEvenWhenProductProgramIsSupplied()
    {
        Assert.Equal("/opt/portable/WayfarerWanderer.App",
            InstalledApp.ProgramOf(null, "/opt/portable/WayfarerWanderer.App", null, "/other/WayfarerWanderer.App"));
        Assert.Equal("/opt/portable/my-wayfarer",
            InstalledApp.ProgramOf(null, "/opt/portable/my-wayfarer", null, "/opt/portable/WayfarerWanderer.App"));
        Assert.Equal(@"C:\portable\custom.exe",
            InstalledApp.ProgramOf(null, @"C:\portable\custom.exe", null, @"C:\portable\WayfarerWanderer.App.exe"));
    }

    [Fact]
    public void InstalledAppPathOutlivesUpdatesAcrossPlatforms()
    {
        // Linux AppImage uses $APPIMAGE, not the mounted usr/bin binary.
        Assert.Equal("/home/ada/Apps/WayfarerWanderer.AppImage",
            InstalledApp.ProgramOf("/home/ada/Apps/WayfarerWanderer.AppImage", "/tmp/.mount_Wayfar/usr/bin/WayfarerWanderer.App",
                null, "/tmp/.mount_Wayfar/usr/bin/WayfarerWanderer.App"));

        // Windows Velopack install uses the stable current\ folder.
        Assert.Equal(@"C:\Users\ada\AppData\Local\WayfarerWanderer\current\WayfarerWanderer.App.exe",
            InstalledApp.ProgramOf(null, @"C:\Users\ada\AppData\Local\WayfarerWanderer\app-0.4.0\WayfarerWanderer.App.exe",
                @"C:\Users\ada\AppData\Local\WayfarerWanderer\current", @"C:\Users\ada\AppData\Local\WayfarerWanderer\app-0.4.0\WayfarerWanderer.App.exe"));

        // macOS bundle resolves both Contents/Resources/app and Contents/MacOS paths.
        const string macBinary = "/Applications/WayfarerWanderer.app/Contents/Resources/app/WayfarerWanderer.App";
        Assert.Equal(macBinary, InstalledApp.ProgramOf(null, macBinary, null, macBinary));
        // A bundle's path is read by the system's own separator, and only macOS has bundles.
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal("/Applications/WayfarerWanderer.app", InstalledApp.BundleOf(macBinary));
            Assert.Equal("/Applications/WayfarerWanderer.app", InstalledApp.BundleOf("/Applications/WayfarerWanderer.app/Contents/MacOS/WayfarerWanderer"));
        }
        Assert.Null(InstalledApp.BundleOf("/opt/wayfarer/WayfarerWanderer.App"));

        // Portable copy (including renamed) uses its own path; dotnet, testhost or test host falls back to Product.Program.
        Assert.Equal("/opt/portable/WayfarerWanderer.App", InstalledApp.ProgramOf(null, "/opt/portable/WayfarerWanderer.App", null, "/build/WayfarerWanderer.App"));
        Assert.Equal("/build/WayfarerWanderer.App", InstalledApp.ProgramOf(null, "/usr/bin/dotnet", null, "/build/WayfarerWanderer.App"));
        Assert.Equal(@"C:\build\WayfarerWanderer.App.exe", InstalledApp.ProgramOf(null, @"C:\Program Files\dotnet\dotnet.exe", null, @"C:\build\WayfarerWanderer.App.exe"));
        Assert.Equal("/build/WayfarerWanderer.App", InstalledApp.ProgramOf(null, "/build/testhost.dll", null, "/build/WayfarerWanderer.App"));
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

    /// <summary>A line's words as cmd runs it, or null where something in it would expand or end the command: a %NAME% is
    /// expanded inside quotes or out, outside them a caret keeps the next character and &amp;, |, &lt; and &gt; are
    /// operators; the program then splits what is left by the C runtime's rules.</summary>
    private static List<string>? CmdReads(string line)
    {
        int open = -1;
        for (int i = 0; i < line.Length; i++)
        {
            if (line[i] != '%')
            {
                continue;
            }
            if (open >= 0 && i > open + 1 && line[(open + 1)..i].All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '(' or ')' or ' '))
            {
                return null;
            }
            open = i;
        }
        StringBuilder run = new();
        bool quoted = false;
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (c == '"')
            {
                quoted = !quoted;
            }
            else if (!quoted && c == '^')
            {
                if (++i == line.Length)
                {
                    return null;
                }
                c = line[i];
            }
            else if (!quoted && c is '&' or '|' or '<' or '>')
            {
                return null;
            }
            run.Append(c);
        }
        return SplitWindowsCommandLine(run.ToString());
    }

    /// <summary>A command line's words split by the Windows C runtime's rules (from Passenger's WindowsCommandLineTests).</summary>
    private static List<string> SplitWindowsCommandLine(string line)
    {
        List<string> words = [];
        int i = 0;
        while (true)
        {
            while (i < line.Length && line[i] is ' ' or '\t')
            {
                i++;
            }
            if (i == line.Length)
            {
                return words;
            }
            StringBuilder word = new();
            bool quoted = false;
            while (i < line.Length && (quoted || line[i] is not (' ' or '\t')))
            {
                int backslashes = 0;
                while (i < line.Length && line[i] == '\\')
                {
                    backslashes++;
                    i++;
                }
                if (i < line.Length && line[i] == '"')
                {
                    word.Append('\\', backslashes / 2);
                    if (backslashes % 2 == 1)
                    {
                        word.Append('"');
                    }
                    else if (quoted && i + 1 < line.Length && line[i + 1] == '"')
                    {
                        word.Append('"');
                        i++;
                    }
                    else
                    {
                        quoted = !quoted;
                    }
                    i++;
                }
                else
                {
                    word.Append('\\', backslashes);
                    if (backslashes == 0)
                    {
                        word.Append(line[i]);
                        i++;
                    }
                }
            }
            words.Add(word.ToString());
        }
    }

    /// <summary>A line's words as fish reads them: in single quotes only \\ and \' are special; bare, shell metacharacters are not.</summary>
    private static List<string>? FishReads(string line)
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
                for (i++; i < line.Length && line[i] != '\''; i++)
                {
                    if (line[i] == '\\' && i + 1 < line.Length && line[i + 1] is '\\' or '\'')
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
            else if ("\"&;|<>()$`*?[]{}~#!%\\".Contains(c, StringComparison.Ordinal))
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

    /// <summary>A line's words as Nushell reads them: r#*'...'#* raw strings keep every character verbatim.</summary>
    private static List<string>? NushellReads(string line)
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
            if (c == 'r' && i + 2 < line.Length && line[i + 1] == '#')
            {
                int hashes = 0;
                while (i + 1 + hashes < line.Length && line[i + 1 + hashes] == '#')
                {
                    hashes++;
                }
                if (i + 1 + hashes < line.Length && line[i + 1 + hashes] == '\'')
                {
                    int start = i + 2 + hashes;
                    string closer = "'" + new string('#', hashes);
                    int end = line.IndexOf(closer, start, StringComparison.Ordinal);
                    if (end < 0)
                    {
                        return null;
                    }
                    word.Append(line, start, end - start);
                    i = end + closer.Length - 1;
                    continue;
                }
            }
            if ("'\"&;|<>()$`*?[]{}~#!%\\".Contains(c, StringComparison.Ordinal))
            {
                return null;
            }
            word.Append(c);
        }
        if (inWord)
        {
            words.Add(word.ToString());
        }
        return words;
    }

    private static string? FindOnPath(string command)
    {
        foreach (string folder in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            string candidate = Path.Combine(folder, command);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }
        return null;
    }

    private static void CheckLiveShell(string path, ShellKind shell, string binary, string flag, Func<string, string> script)
    {
        string quoted = Passenger.Terminal.ShellWords.Quoted(path, shell);
        using System.Diagnostics.Process process = new()
        {
            StartInfo = new System.Diagnostics.ProcessStartInfo(binary, [flag, script(quoted)])
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            },
        };
        process.Start();
        string output = process.StandardOutput.ReadToEnd();
        string error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, $"{shell} failed on {quoted}: {error}");
        string[] words = output.TrimEnd('\0').Split('\0');
        Assert.Equal(["claude", "mcp", "add", McpNames.Server, "--", path, "--mcp-attach"], words);
    }
}
