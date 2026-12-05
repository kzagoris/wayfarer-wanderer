using System.Globalization;
using System.IO.Compression;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Passenger.Core;

namespace WayfarerWanderer.Jvm;

/// <summary>Builds and connects to <c>WayfarerUiInspector</c>, the Java agent loaded into Swing and JavaFX programs
/// launched by Wayfarer's Run or Debug so MCP <c>app_*</c> tools can inspect windows, visual trees, screenshots and
/// dispatch UI input over an authenticated loopback socket.</summary>
public sealed class JvmUiInspector : IDisposable
{
    private static readonly SemaphoreSlim BuildGate = new(1);

    private readonly string endpointFile;
    private readonly string portFile;
    private readonly string token;
    private int? port;
    private bool disposed;

    private JvmUiInspector(string endpointFile, string token)
    {
        this.endpointFile = endpointFile;
        portFile = endpointFile + ".port";
        this.token = token;
    }

    /// <summary>The loopback port the Java agent is listening on, once discovered.</summary>
    public int? Port => port;

    /// <summary>The <c>-javaagent:…</c> JVM argument to prepend to a launched JVM's arguments.</summary>
    public string AgentArgument(string jarPath) => $"-javaagent:{jarPath}={endpointFile}";

    /// <summary>Returns false when the launch configuration explicitly targets a JDK older than Java 17 (which cannot
    /// load the Java 17 inspector agent).</summary>
    public static bool SupportsTarget(WorkspaceSnapshot snapshot, JvmLaunchConfiguration configuration)
    {
        JvmModule? module = snapshot.Module(configuration.Module);
        if (module is null) return false;
        int? release = null;
        if (configuration.Jdk.Length > 0)
        {
            Jdk? chosen = JdkRegistry.Current.All().FirstOrDefault(j => string.Equals(j.Name, configuration.Jdk, StringComparison.Ordinal));
            release = chosen?.Feature;
        }
        if (release is null && configuration.JavaHome.Length > 0 && ToolingJvms.At(configuration.JavaHome) is { } explicitJvm)
        {
            release = explicitJvm.Feature;
        }
        if (release is null && module.RuntimeToolchain.Home is { Length: > 0 } runtimeHome && ToolingJvms.At(runtimeHome) is { } runtimeJvm)
        {
            release = runtimeJvm.Feature;
        }
        release ??= module.RuntimeToolchain.LanguageVersion ?? module.CompileToolchain.LanguageVersion ?? module.ImportToolchain.LanguageVersion;
        if (release is int version && version < 17)
        {
            return false;
        }
        return true;
    }

    /// <summary>Prepares a per-launch user-only endpoint file with a fresh 256-bit random token.</summary>
    public static JvmUiInspector Create(string stateRoot)
    {
        string folder = UserTemporary.Own(UserTemporary.Of(stateRoot, "ui-inspector"));
        string token = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        string file = Path.Combine(folder, $"inspect-{Environment.ProcessId}-{Guid.NewGuid():N}");
        AtomicFile.Write(file, Encoding.UTF8.GetBytes(token), UnixFileMode.UserRead | UnixFileMode.UserWrite);
        return new JvmUiInspector(file, token);
    }

    /// <summary>Compiles and caches <c>wayfarer-ui-inspector.jar</c> from the shipped <c>Inspector/WayfarerUiInspector.java</c>
    /// source using the tooling JDK's <c>javac</c> (target Java 17).</summary>
    public static async Task<string> EnsureAgentJarAsync(string? toolingHome, CancellationToken cancel)
    {
        string source = Path.Combine(AppContext.BaseDirectory, "Inspector", "WayfarerUiInspector.java");
        if (!File.Exists(source))
        {
            throw new FileNotFoundException($"UI inspector agent source not found at '{source}'.", source);
        }
        string content = await File.ReadAllTextAsync(source, cancel).ConfigureAwait(false);
        string hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(content)))[..16];
        string cacheRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "wayfarer", "ui-inspector");
        string jar = Path.Combine(cacheRoot, hash, "wayfarer-ui-inspector.jar");
        if (File.Exists(jar))
        {
            return jar;
        }
        await BuildGate.WaitAsync(cancel).ConfigureAwait(false);
        string work = Directory.CreateTempSubdirectory("wayfarer-inspector-").FullName;
        try
        {
            if (File.Exists(jar))
            {
                return jar;
            }
            string classes = Path.Combine(work, "classes");
            Directory.CreateDirectory(classes);
            string javac = ResolveJavac(toolingHome);
            ProcessResult compiled = await new ChildProcessRunner().RunAsync(
                ChildProcesses.Command(javac, ["--release", "17", "-nowarn", "-d", classes, source], work),
                cancellationToken: cancel).ConfigureAwait(false);
            if (compiled.ExitCode != 0)
            {
                throw new InvalidOperationException("Could not compile WayfarerUiInspector agent: "
                    + string.Join(Environment.NewLine, compiled.Output.TakeLast(8).Select(l => l.Line)));
            }
            Directory.CreateDirectory(Path.GetDirectoryName(jar)!);
            string staged = Path.Combine(Path.GetDirectoryName(jar)!, $"wayfarer-ui-inspector-{Guid.NewGuid():N}.jar.tmp");
            try
            {
                using (ZipArchive archive = ZipFile.Open(staged, ZipArchiveMode.Create))
                {
                    ZipArchiveEntry manifest = archive.CreateEntry("META-INF/MANIFEST.MF");
                    using (StreamWriter writer = new(manifest.Open(), new UTF8Encoding(false)))
                    {
                        writer.Write("Manifest-Version: 1.0\r\nPremain-Class: WayfarerUiInspector\r\n\r\n");
                    }
                    foreach (string cls in Directory.EnumerateFiles(classes, "*.class", SearchOption.AllDirectories))
                    {
                        archive.CreateEntryFromFile(cls, Path.GetRelativePath(classes, cls).Replace('\\', '/'));
                    }
                }
                File.Move(staged, jar, overwrite: true);
            }
            finally
            {
                if (File.Exists(staged))
                {
                    try { File.Delete(staged); } catch (IOException) { }
                }
            }
            return jar;
        }
        finally
        {
            BuildGate.Release();
            try { Directory.Delete(work, recursive: true); } catch (IOException) { }
        }
    }

    /// <summary>Sends a command to the running Java agent and returns its JSON <c>result</c> payload.</summary>
    public async Task<JsonElement> RequestAsync(string command, Dictionary<string, object?>? arguments, CancellationToken cancel)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        int targetPort = await WaitForPortAsync(cancel).ConfigureAwait(false);
        Dictionary<string, object?> payload = arguments is null ? [] : new Dictionary<string, object?>(arguments);
        payload["token"] = token;
        payload["command"] = command;
        string line = JsonSerializer.Serialize(payload) + "\n";

        using TcpClient client = new();
        await client.ConnectAsync("127.0.0.1", targetPort, cancel).ConfigureAwait(false);
        await using NetworkStream stream = client.GetStream();
        byte[] bytes = Encoding.UTF8.GetBytes(line);
        await stream.WriteAsync(bytes, cancel).ConfigureAwait(false);
        await stream.FlushAsync(cancel).ConfigureAwait(false);
        using StreamReader reader = new(stream, Encoding.UTF8, leaveOpen: true);
        string? reply = await reader.ReadLineAsync(cancel).ConfigureAwait(false);
        if (string.IsNullOrEmpty(reply))
        {
            throw new IOException("The launched JVM's UI inspector closed the connection without answering.");
        }
        using JsonDocument doc = JsonDocument.Parse(reply);
        JsonElement root = doc.RootElement;
        if (root.TryGetProperty("ok", out JsonElement ok) && ok.ValueKind == JsonValueKind.True)
        {
            return root.TryGetProperty("result", out JsonElement res) ? res.Clone() : default;
        }
        string err = root.TryGetProperty("error", out JsonElement msg) && msg.ValueKind == JsonValueKind.String
            ? msg.GetString()!
            : "The launched JVM's UI inspector rejected the request.";
        throw new InvalidOperationException(err);
    }

    private async Task<int> WaitForPortAsync(CancellationToken cancel)
    {
        if (port is int known)
        {
            return known;
        }
        DateTimeOffset deadline = DateTimeOffset.UtcNow.AddSeconds(10);
        while (DateTimeOffset.UtcNow < deadline)
        {
            cancel.ThrowIfCancellationRequested();
            if (File.Exists(portFile))
            {
                try
                {
                    string raw = (await File.ReadAllTextAsync(portFile, cancel).ConfigureAwait(false)).Trim();
                    if (int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out int parsed) && parsed is >= 1 and <= 65535)
                    {
                        port = parsed;
                        return parsed;
                    }
                }
                catch (IOException)
                {
                }
            }
            await Task.Delay(50, cancel).ConfigureAwait(false);
        }
        throw new InvalidOperationException("The launched JVM's UI inspector is not listening yet.");
    }

    private static string ResolveJavac(string? toolingHome)
    {
        string name = OperatingSystem.IsWindows() ? "javac.exe" : "javac";
        if (!string.IsNullOrWhiteSpace(toolingHome))
        {
            string candidate = Path.Combine(toolingHome, "bin", name);
            if (File.Exists(candidate)) return candidate;
        }
        try
        {
            string found = Path.Combine(ToolingJvms.Find().Home, "bin", name);
            if (File.Exists(found)) return found;
        }
        catch (ToolingJvmMissingException)
        {
        }
        if (Environment.GetEnvironmentVariable("JAVA_HOME") is { Length: > 0 } env)
        {
            string candidate = Path.Combine(env, "bin", name);
            if (File.Exists(candidate)) return candidate;
        }
        return name;
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        try { File.Delete(endpointFile); } catch (IOException) { }
        try { File.Delete(portFile); } catch (IOException) { }
        try { File.Delete(portFile + ".tmp"); } catch (IOException) { }
    }
}
