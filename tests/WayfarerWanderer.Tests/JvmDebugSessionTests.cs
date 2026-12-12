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
            Assert.Equal(JvmStepFilters.Defaults, dap.StepFilters);
            Assert.True(dap.StopOnConditionError);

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

    [Fact]
    public async Task DebuggerSettingsChangedWhileStartingAreSentBeforeConfigurationDone()
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        string root = Directory.CreateTempSubdirectory("wayfarer dap settings ").FullName;
        WorkspaceTrust.Trust(root);
        try
        {
            string source = Path.Combine(root, "App.java");
            await using InMemoryDap dap = new(source);
            await using var session = new JvmDebugSession(transports: dap);

            // Before anything is connected, both wanted values are taken at once and nothing is sent (and
            // nothing throws for there being no adapter yet, leaving the second setting behind the first).
            await session.SetStepFiltersAsync(["com.example.*"]);
            await session.SetStopOnConditionErrorAsync(false);
            Assert.Equal(["com.example.*"], session.StepFilters);
            Assert.False(session.StopOnConditionError);
            Assert.Empty(dap.Seen);

            Task attaching = session.AttachAsync(Snapshot(root), "127.0.0.1", 5005,
                new Dictionary<string, int[]>(), cancellationToken: cancel);
            await dap.AttachAsked.Task.WaitAsync(cancel);
            // Changed again while the attach is still in flight: held as the wanted values, sent at the start.
            await session.SetDebuggerSettingsAsync(["org.example.*"], true);
            dap.ReleaseAttach();
            await attaching.WaitAsync(cancel);

            Assert.Equal(["org.example.*"], dap.StepFilters!);
            Assert.True(dap.StopOnConditionError);
            int attachAt = dap.Seen.IndexOf("attach");
            int filtersAt = dap.Seen.LastIndexOf("setStepFilters");
            int stopAt = dap.Seen.LastIndexOf("setStopOnConditionError");
            int doneAt = dap.Seen.IndexOf("configurationDone");
            Assert.True(attachAt < filtersAt && filtersAt < doneAt, $"filters sent out of order: {string.Join(",", dap.Seen)}");
            Assert.True(attachAt < stopAt && stopAt < doneAt, $"condition flag sent out of order: {string.Join(",", dap.Seen)}");
        }
        finally
        {
            WorkspaceTrust.TakeBack(root);
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task DebuggerSettingsChangedDuringTheFirstSendAreSentAgainBeforeConfigurationDone()
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        string root = Directory.CreateTempSubdirectory("wayfarer dap settings again ").FullName;
        WorkspaceTrust.Trust(root);
        try
        {
            string source = Path.Combine(root, "App.java");
            await using InMemoryDap dap = new(source);
            await using var session = new JvmDebugSession(transports: dap);

            await session.SetDebuggerSettingsAsync(["com.example.*"], false);
            dap.GateStepFilters();
            Task attaching = session.AttachAsync(Snapshot(root), "127.0.0.1", 5005,
                new Dictionary<string, int[]>(), cancellationToken: cancel);
            await dap.AttachAsked.Task.WaitAsync(cancel);
            dap.ReleaseAttach();
            await dap.StepFiltersAsked.Task.WaitAsync(cancel);

            // The first send is in flight with the values as they stood: a change made now is held as the
            // wanted values, and only the reconciliation before configurationDone can send it.
            Assert.Equal(["com.example.*"], dap.StepFilters!);
            await session.SetDebuggerSettingsAsync(["org.example.*"], true);
            dap.ReleaseStepFilters();
            await attaching.WaitAsync(cancel);

            Assert.Equal(["org.example.*"], dap.StepFilters!);
            Assert.True(dap.StopOnConditionError);
            int filtersAt = dap.Seen.LastIndexOf("setStepFilters");
            int doneAt = dap.Seen.IndexOf("configurationDone");
            Assert.True(filtersAt < doneAt && dap.Seen.Count(s => s == "setStepFilters") >= 2,
                $"filters sent out of order or once: {string.Join(",", dap.Seen)}");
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
        private readonly TaskCompletionSource stepFiltersGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private bool gateStepFilters;
        private readonly List<(string Path, int[] Lines)> setBreakpoints = [];
        private int disposed;

        public InMemoryDap(string source)
        {
            this.source = source;
            Connection = new DapConnection(toClient.Reader.AsStream(), toAdapter.Writer.AsStream());
            Adapter = new DapConnection(toAdapter.Reader.AsStream(), toClient.Writer.AsStream());
            Adapter.Handle<JsonElement>("initialize", _ => { Note("initialize"); return Task.CompletedTask; });
            Adapter.Handle<JsonElement>("attach", _ =>
            {
                Note("attach");
                AttachAsked.TrySetResult();
                return attachGate.Task;
            });
            Adapter.Handle<JsonElement>("setBreakpoints", arguments =>
            {
                Note("setBreakpoints");
                string path = arguments.GetProperty("source").GetProperty("path").GetString()!;
                int[] lines = [.. arguments.GetProperty("breakpoints").EnumerateArray().Select(item => item.GetProperty("line").GetInt32())];
                lock (setBreakpoints) setBreakpoints.Add((path, lines));
                return Task.CompletedTask;
            });
            Adapter.Handle<JsonElement>("setStepFilters", async arguments =>
            {
                Note("setStepFilters");
                StepFilters = [.. arguments.GetProperty("filters").EnumerateArray().Select(item => item.GetString()!)];
                if (gateStepFilters)
                {
                    gateStepFilters = false;
                    StepFiltersAsked.TrySetResult();
                    await stepFiltersGate.Task;
                }
            });
            Adapter.Handle<JsonElement>("setStopOnConditionError", arguments =>
            {
                Note("setStopOnConditionError");
                StopOnConditionError = arguments.GetProperty("stop").GetBoolean();
                return Task.CompletedTask;
            });
            Adapter.Handle<JsonElement>("configurationDone", _ => { Note("configurationDone"); return Task.CompletedTask; });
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

        public TaskCompletionSource StepFiltersAsked { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Holds the next setStepFilters request at the gate, so a settings change can be made while
        /// the session's first send of them is in flight.</summary>
        public void GateStepFilters() => gateStepFilters = true;

        public void ReleaseStepFilters() => stepFiltersGate.TrySetResult();

        private readonly List<string> seen = [];

        /// <summary>Every request the session sent the adapter, in order.</summary>
        public List<string> Seen { get { lock (seen) return [.. seen]; } }

        private void Note(string method)
        {
            lock (seen) seen.Add(method);
        }

        /// <summary>The step filters and condition flag sent as the session attached, before it was ready.</summary>
        public string[]? StepFilters { get; private set; }
        public bool? StopOnConditionError { get; private set; }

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
