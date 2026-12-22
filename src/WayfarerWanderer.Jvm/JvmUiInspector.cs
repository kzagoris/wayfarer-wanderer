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
/// dispatch UI input over a mutually authenticated loopback socket.</summary>
public sealed class JvmUiInspector : IDisposable
{
    private static readonly SemaphoreSlim BuildGate = new(1);

    private readonly string endpointFile;
    private readonly string portFile;
    private readonly byte[] tokenBytes;
    private readonly CancellationTokenSource lifetime = new();
    private int? port;
    private volatile bool disposed;

    private JvmUiInspector(string endpointFile, string token)
    {
        this.endpointFile = endpointFile;
        portFile = endpointFile + ".port";
        tokenBytes = Encoding.UTF8.GetBytes(token);
    }

    /// <summary>The loopback port the Java agent is listening on, once discovered.</summary>
    public int? Port => port;

    /// <summary>The <c>-javaagent:…</c> JVM argument to prepend to a launched JVM's arguments.</summary>
    public string AgentArgument(string jarPath) => $"-javaagent:{jarPath}={endpointFile}";

    /// <summary>Returns true only when the launch configuration's effective JDK can be established as Java 17 or newer.
    /// Returns false when the target is older than Java 17 or its version cannot be determined, so attaching the Java 17
    /// inspector agent can never break an otherwise valid launch.</summary>
    public static bool SupportsTarget(WorkspaceSnapshot snapshot, JvmLaunchConfiguration configuration, JdkEnvironment? environment = null)
    {
        return JvmTarget.Named(snapshot, configuration.Module).Module is { } module && SupportsTarget(module, configuration, environment);
    }

    /// <summary>As <see cref="SupportsTarget(WorkspaceSnapshot, JvmLaunchConfiguration, JdkEnvironment)"/>, of the module it was resolved to.</summary>
    public static bool SupportsTarget(JvmModule module, JvmLaunchConfiguration configuration, JdkEnvironment? environment = null)
    {
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(configuration);
        string? javaHome = null;
        if (configuration.Jdk.Length > 0)
        {
            try
            {
                javaHome = (environment ?? JdkEnvironment.Current).ResolveLaunchHome(module, configuration);
            }
            catch (Exception error) when (error is LaunchJdkMissingException or InvalidDataException)
            {
                return false;
            }
        }
        else
        {
            javaHome = FirstNotEmpty(
                configuration.JavaHome,
                module.RuntimeToolchain.Home,
                module.CompileToolchain.Home,
                module.ImportToolchain.Home);
        }
        if (string.IsNullOrWhiteSpace(javaHome))
        {
            return false;
        }
        return JdkRelease.At(javaHome) is { Feature: >= 17 };
    }

    /// <summary>Returns true only when the resolved <c>java</c> executable belongs to a JDK of Java 17 or newer.</summary>
    public static bool SupportsJavaExecutable(string? javaExecutable)
    {
        if (string.IsNullOrWhiteSpace(javaExecutable)) return false;
        try
        {
            string? bin = Path.GetDirectoryName(Path.GetFullPath(javaExecutable));
            string? home = bin is not null ? Path.GetDirectoryName(bin) : null;
            return !string.IsNullOrWhiteSpace(home) && JdkRelease.At(home) is { Feature: >= 17 };
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    private static string? FirstNotEmpty(params string?[] values) =>
        values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));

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
    /// source using the tooling JDK's <c>javac</c> (target Java 17). That is asked for with <paramref name="ready"/> as it is about to start, once
    /// any other build of the jar has ended.</summary>
    /// <param name="toolingHome">The JDK to compile with.</param>
    /// <param name="cancel">Stops it.</param>
    /// <param name="ready">What it throws keeps the compiler from starting.</param>
    /// <param name="cache">Where the jar is kept; the person's own cache unless a test gives another.</param>
    public static async Task<string> EnsureAgentJarAsync(string? toolingHome, CancellationToken cancel, Action? ready = null, string? cache = null)
    {
        string source = Path.Combine(AppContext.BaseDirectory, "Inspector", "WayfarerUiInspector.java");
        if (!File.Exists(source))
        {
            throw new FileNotFoundException($"UI inspector agent source not found at '{source}'.", source);
        }
        string content = await File.ReadAllTextAsync(source, cancel).ConfigureAwait(false);
        string hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(content)))[..16];
        string cacheRoot = cache ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "wayfarer", "ui-inspector");
        string jar = Path.Combine(cacheRoot, hash, "wayfarer-ui-inspector.jar");
        if (File.Exists(jar))
        {
            return jar;
        }
        await BuildGate.WaitAsync(cancel).ConfigureAwait(false);
        string? work = null;
        try
        {
            if (File.Exists(jar))
            {
                return jar;
            }
            work = Directory.CreateTempSubdirectory("wayfarer-inspector-").FullName;
            string classes = Path.Combine(work, "classes");
            Directory.CreateDirectory(classes);
            string javac = ResolveJavac(toolingHome);
            ProcessResult compiled = await new ChildProcessRunner().RunAsync(
                ChildProcesses.Command(javac, ["--release", "17", "-nowarn", "-d", classes, source], work),
                ready, null, cancel).ConfigureAwait(false);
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
                    try { File.Delete(staged); } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
                }
            }
            return jar;
        }
        finally
        {
            BuildGate.Release();
            if (work is not null)
            {
                try { Directory.Delete(work, recursive: true); } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    /// <summary>Sends a mutually authenticated command to the running Java agent and returns its JSON <c>result</c> payload.</summary>
    public async Task<JsonElement> RequestAsync(string command, Dictionary<string, object?>? arguments, CancellationToken cancel)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(cancel, lifetime.Token);
        CancellationToken effective = linked.Token;

        int targetPort = await WaitForPortAsync(effective).ConfigureAwait(false);
        Dictionary<string, object?> payload = arguments is null ? [] : new Dictionary<string, object?>(arguments);
        payload["command"] = command;
        string body = JsonSerializer.Serialize(payload);
        string nonce = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));

        using TcpClient client = new();
        await client.ConnectAsync("127.0.0.1", targetPort, effective).ConfigureAwait(false);
        await using NetworkStream stream = client.GetStream();
        using StreamReader reader = new(stream, Encoding.UTF8, leaveOpen: true);

        // Step 1: Send random nonce; authenticate peer before sending the request.
        byte[] helloBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new Dictionary<string, string> { ["nonce"] = nonce }) + "\n");
        await stream.WriteAsync(helloBytes, effective).ConfigureAwait(false);
        await stream.FlushAsync(effective).ConfigureAwait(false);

        string? proofLine = await reader.ReadLineAsync(effective).ConfigureAwait(false);
        if (string.IsNullOrEmpty(proofLine))
        {
            throw new IOException("The launched JVM's UI inspector closed the connection before authenticating.");
        }
        using (JsonDocument proofDoc = JsonDocument.Parse(proofLine))
        {
            string? proof = proofDoc.RootElement.TryGetProperty("proof", out JsonElement p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;
            string expectedProof = HmacHex("server:" + nonce);
            if (proof is null || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(proof), Encoding.UTF8.GetBytes(expectedProof)))
            {
                throw new InvalidOperationException("The process listening on the UI inspector port failed authentication.");
            }
        }

        // Step 2: Send authenticated envelope with HMAC over nonce + body (raw token never crosses the wire).
        string auth = HmacHex($"client:{nonce}:{body}");
        byte[] reqBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new Dictionary<string, string>
        {
            ["auth"] = auth,
            ["body"] = body,
        }) + "\n");
        await stream.WriteAsync(reqBytes, effective).ConfigureAwait(false);
        await stream.FlushAsync(effective).ConfigureAwait(false);

        string? reply = await reader.ReadLineAsync(effective).ConfigureAwait(false);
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

    private string HmacHex(string message) =>
        Convert.ToHexStringLower(HMACSHA256.HashData(tokenBytes, Encoding.UTF8.GetBytes(message)));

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
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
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
            string found = Path.Combine(JdkEnvironment.Current.FindTooling().Home, "bin", name);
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
        try { lifetime.Cancel(); } catch (ObjectDisposedException) { }
        lifetime.Dispose();
        TryDelete(endpointFile);
        TryDelete(portFile);
        TryDelete(portFile + ".tmp");
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }
}
