using System.Diagnostics;
using Passenger.Core;
using Passenger.Dap;

namespace WayfarerWanderer.Jvm;

/// <summary>The DAP conversation with the JDK's JDI adapter, and the process behind it: one per debug session. It is the
/// seam a session runs over, so a test can speak DAP in memory instead of starting a JVM and JDWP.</summary>
public interface IDapTransport : IAsyncDisposable
{
    /// <summary>The conversation, not yet started.</summary>
    DapConnection Connection { get; }

    /// <summary>Completes when the adapter behind the conversation has ended.</summary>
    Task Completion { get; }
}

/// <summary>Opens the DAP transport for a workspace: the real JDI adapter process in the IDE, an in-memory pair in a test.</summary>
public interface IDapTransportFactory
{
    Task<IDapTransport> StartAsync(WorkspaceSnapshot snapshot, Action<string> output, CancellationToken cancellationToken);

    /// <summary>As the other, asking <paramref name="ready"/> where the adapter starts, with nothing left to do but that: what it throws keeps it
    /// from starting.</summary>
    Task<IDapTransport> StartAsync(WorkspaceSnapshot snapshot, Action? ready, Action<string> output, CancellationToken cancellationToken)
    {
        ready?.Invoke();
        return StartAsync(snapshot, output, cancellationToken);
    }
}

/// <summary>Starts the JDK's JDI adapter (<c>WayfarerDebugAdapter.java</c>) on the tooling JVM and speaks DAP to it over
/// its standard streams.</summary>
public sealed class DebugAdapterTransportFactory(JdkEnvironment? environment = null) : IDapTransportFactory
{
    public Task<IDapTransport> StartAsync(WorkspaceSnapshot snapshot, Action<string> output, CancellationToken cancellationToken) =>
        StartAsync(snapshot, null, output, cancellationToken);

    public async Task<IDapTransport> StartAsync(WorkspaceSnapshot snapshot, Action? ready, Action<string> output, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string source = Path.Combine(AppContext.BaseDirectory, "Debug", "WayfarerDebugAdapter.java");
        string? toolingHome = snapshot.ToolingToolchain.Home;
        if (string.IsNullOrWhiteSpace(toolingHome))
            toolingHome = (environment ?? JdkEnvironment.Current).FindTooling().Home;
        string toolingJava = Path.Combine(toolingHome, "bin", OperatingSystem.IsWindows() ? "java.exe" : "java");
        ProcessStartInfo start = ChildProcesses.Command(toolingJava, ["--add-modules", "jdk.jdi", source], AppContext.BaseDirectory);
        start.RedirectStandardInput = start.RedirectStandardOutput = start.RedirectStandardError = true;
        Process adapter = await CheckedStart.Async(start, ready).ConfigureAwait(false);
        ChildProcesses.HoldFamily(adapter);
        Task errors = ReadErrorsAsync(adapter.StandardError, output);
        DapConnection connection = new(adapter.StandardOutput.BaseStream, adapter.StandardInput.BaseStream, output);
        return new AdapterTransport(adapter, connection, errors);
    }

    private static async Task ReadErrorsAsync(StreamReader errors, Action<string> output)
    {
        while (await errors.ReadLineAsync().ConfigureAwait(false) is { } line) output(line);
    }

    private sealed class AdapterTransport(Process adapter, DapConnection connection, Task errors) : IDapTransport
    {
        public DapConnection Connection => connection;

        public Task Completion { get; } = WaitAsync(adapter, errors);

        private static async Task WaitAsync(Process adapter, Task errors)
        {
            await adapter.WaitForExitAsync().ConfigureAwait(false);
            await errors.ConfigureAwait(false);
        }

        public async ValueTask DisposeAsync()
        {
            ChildProcesses.Kill(adapter);
            await adapter.WaitForExitAsync().ConfigureAwait(false);
            await errors.ConfigureAwait(false);
            await connection.DisposeAsync().ConfigureAwait(false);
            adapter.Dispose();
        }
    }
}
