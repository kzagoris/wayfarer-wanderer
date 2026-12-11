using System.Text.Json;
using Passenger.Core;
using Passenger.Dap;

namespace WayfarerWanderer.Jvm;

/// <summary>Immutable copy for the adapter. Lines are one-based. Named points are methods or exceptions.</summary>
public sealed record JvmBreakpoint(int Id, string? Path = null, int Line = 0, string? Name = null,
    bool Exception = false, bool Caught = true, bool Uncaught = true, string? ClassFilter = null, bool Exit = false,
    string? Condition = null, string? HitCondition = null, string? LogMessage = null, bool? Suspend = null,
    bool Temporary = false, bool Enabled = true);

public sealed record JvmBinding(int Id, bool Verified, int Line = 0, string? Message = null);

public sealed partial class JvmDebugSession
{
    private readonly SemaphoreSlim sending = new(1);
    private JvmBreakpoint[]? desired;
    private JvmBreakpoint[] sent = [];
    public event Action<JvmBinding>? Binding;
    public event Action<int>? Hit;
    public event Action<string>? ConsoleOutput;

    private void Listen(DapConnection dap)
    {
        dap.OnEvent<JsonElement>("breakpoint", body => Report(body.GetProperty("breakpoint")));
        dap.OnEvent<JsonElement>("wayfarerHit", body => Hit?.Invoke(body.GetProperty("id").GetInt32()));
        dap.OnEvent<JsonElement>("output", body => ConsoleOutput?.Invoke(body.GetProperty("output").GetString() ?? ""));
        dap.OnEvent<JsonElement>("stopped", body =>
        {
            if (body.TryGetProperty("hitBreakpointIds", out var ids))
                foreach (var id in ids.EnumerateArray()) Hit?.Invoke(id.GetInt32());
            _ = InspectAsync(dap, body);
        });
    }

    private void Report(JsonElement item)
    {
        if (item.TryGetProperty("id", out var id))
            Binding?.Invoke(new(id.GetInt32(), item.GetProperty("verified").GetBoolean(),
                item.TryGetProperty("line", out var line) ? line.GetInt32() : 0,
                item.TryGetProperty("message", out var message) ? message.GetString() : null));
    }

    public Task ConfigureAsync(JvmBreakpoint[] points)
    {
        Volatile.Write(ref desired, points);
        return IsReady ? SyncAsync(Active(), stopping.Token) : Task.CompletedTask;
    }

    private async Task SyncAsync(DapConnection dap, CancellationToken cancel)
    {
        await sending.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            if (Volatile.Read(ref desired) is not { } current) return;
            JvmBreakpoint[] next = [.. current.Where(p => p.Enabled)];
            foreach (string path in sent.Concat(next).Select(p => p.Path).OfType<string>().Distinct(PathNames.Comparer))
            {
                bool Here(JvmBreakpoint p) => p.Path != null && PathNames.Same(p.Path, path);
                var lines = next.Where(Here).ToArray();
                if (!sent.Where(Here).SequenceEqual(lines))
                    await Send("setBreakpoints", new { source = new { path }, breakpoints = lines }).ConfigureAwait(false);
            }
            static bool Method(JvmBreakpoint p) => p.Path == null && !p.Exception;
            if (!sent.Where(Method).SequenceEqual(next.Where(Method)))
                await Send("setFunctionBreakpoints", new { breakpoints = next.Where(Method) }).ConfigureAwait(false);
            var exceptions = next.Where(p => p.Exception).ToArray();
            if (!sent.Where(p => p.Exception).SequenceEqual(exceptions))
                await Send("setExceptionBreakpoints", new { filters = Array.Empty<string>(), exceptionOptions = exceptions }).ConfigureAwait(false);
            sent = next;
        }
        finally { sending.Release(); }

        async Task Send(string command, object arguments)
        {
            var body = await dap.RequestAsync<JsonElement>(command, arguments, cancel).ConfigureAwait(false);
            foreach (var point in body.GetProperty("breakpoints").EnumerateArray()) Report(point);
        }
    }
}
