using System.IO.Pipelines;
using System.Text.Json;
using Passenger.Core;
using Passenger.Dap;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>A debug session driven over an in-memory DAP pair, with no JVM or JDWP: attach, breakpoints held until the
/// session is ready, and a wait for the next stop.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed class JvmDebugSessionTests
{
    [Fact]
    public async Task AttachHoldsBreakpointsUntilReadyAndWaitSeesTheNextStop()
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        string root = Directory.CreateTempSubdirectory("wayfarer dap ").FullName;
        WorkspaceTrust.Trust(root);
        try
        {
            string source = Path.Combine(root, "App.java");
            await using InMemoryDap dap = new(source);
            await using var session = new JvmDebugSession(transports: dap);

            Task attaching = session.AttachAsync(Snapshot(root), "127.0.0.1", 5005,
                new Dictionary<string, int[]> { [source] = [3] }, cancellationToken: cancel);
            await dap.AttachAsked.Task.WaitAsync(cancel);
            // Sent while the attach is still in flight: held, then set once the session is ready.
            await session.UpdateBreakpointsAsync(source, [7]);
            dap.ReleaseAttach();
            await attaching.WaitAsync(cancel);

            Assert.True(session.IsReady);
            Assert.Equal([3, 7], dap.SetLines(source));

            int before = session.StopCount;
            dap.Stop(threadId: 1, reason: "breakpoint");
            await session.WaitForStopOrEndAsync(before, TimeSpan.FromSeconds(5), cancel);

            Assert.True(session.IsPaused);
            Assert.Equal(1, session.StopCount);
            JvmDebugPause pause = Assert.IsType<JvmDebugPause>(session.LastPause);
            Assert.Equal("breakpoint", pause.Reason);
            Assert.Equal("answer = 42", Assert.Single(pause.Locals));
            Assert.Equal("App.java", Path.GetFileName(Assert.Single(pause.Frames).Path));
        }
        finally
        {
            WorkspaceTrust.TakeBack(root);
            Directory.Delete(root, recursive: true);
        }
    }

    private static WorkspaceSnapshot Snapshot(string root)
    {
        JvmToolchain toolchain = new(null, null, null);
        return new WorkspaceSnapshot(1, root, JvmBuildSystem.Maven, Path.Combine(root, "pom.xml"), toolchain, []);
    }

    /// <summary>A DAP transport that answers as the JDI adapter does, in memory: two connections over crossing pipes.</summary>
    private sealed class InMemoryDap : IDapTransportFactory, IDapTransport
    {
        private readonly string source;
        private readonly Pipe toAdapter = new();
        private readonly Pipe toClient = new();
        private readonly TaskCompletionSource completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource attachGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly List<(string Path, int[] Lines)> setBreakpoints = [];
        private int disposed;

        public InMemoryDap(string source)
        {
            this.source = source;
            Connection = new DapConnection(toClient.Reader.AsStream(), toAdapter.Writer.AsStream());
            Adapter = new DapConnection(toAdapter.Reader.AsStream(), toClient.Writer.AsStream());
            Adapter.Handle<JsonElement>("initialize", _ => Task.CompletedTask);
            Adapter.Handle<JsonElement>("attach", _ =>
            {
                AttachAsked.TrySetResult();
                return attachGate.Task;
            });
            Adapter.Handle<JsonElement>("setBreakpoints", arguments =>
            {
                string path = arguments.GetProperty("source").GetProperty("path").GetString()!;
                int[] lines = [.. arguments.GetProperty("breakpoints").EnumerateArray().Select(item => item.GetProperty("line").GetInt32())];
                lock (setBreakpoints) setBreakpoints.Add((path, lines));
                return Task.CompletedTask;
            });
            Adapter.Handle<JsonElement>("configurationDone", _ => Task.CompletedTask);
            Adapter.Handle<JsonElement>("disconnect", _ => Task.CompletedTask);
            Adapter.Handle<JsonElement, object>("threads", _ => Task.FromResult<object>(new
            {
                threads = new[] { new { id = 1, name = "main", group = "main", status = "SUSPENDED", suspended = true } },
            }));
            Adapter.Handle<JsonElement, object>("stackTrace", _ => Task.FromResult<object>(new
            {
                stackFrames = new[]
                {
                    new { id = 11, name = "com.example.App.main", source = new { path = this.source }, line = 3, method = "main", type = "com.example.App" },
                },
            }));
            Adapter.Handle<JsonElement, object>("variables", _ => Task.FromResult<object>(new
            {
                variables = new[] { new { name = "answer", value = "42", type = "int", variablesReference = 0 } },
            }));
            Adapter.Start();
        }

        public DapConnection Connection { get; }

        public DapConnection Adapter { get; }

        public Task Completion => completion.Task;

        public TaskCompletionSource AttachAsked { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void ReleaseAttach() => attachGate.TrySetResult();

        public void Stop(long threadId, string reason) => Adapter.SendEvent("stopped", new { threadId, reason });

        public int[] SetLines(string path)
        {
            lock (setBreakpoints) return [.. setBreakpoints.Where(item => item.Path == path).SelectMany(item => item.Lines)];
        }

        public Task<IDapTransport> StartAsync(WorkspaceSnapshot snapshot, Action<string> output, CancellationToken cancellationToken) =>
            Task.FromResult<IDapTransport>(this);

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0) return;
            completion.TrySetResult();
            await Connection.DisposeAsync();
            await Adapter.DisposeAsync();
        }
    }
}
