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
    private readonly HashSet<string> touchedPaths = new(PathNames.Comparer);
    private JvmBreakpoint[]? desired;
    private JvmBreakpoint[] sent = [];
    private bool dirty;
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

    private JvmBinding? Report(JsonElement item)
    {
        if (!item.TryGetProperty("id", out var id)) return null;
        var binding = new JvmBinding(id.GetInt32(), item.GetProperty("verified").GetBoolean(),
            item.TryGetProperty("line", out var line) ? line.GetInt32() : 0,
            item.TryGetProperty("message", out var message) ? message.GetString() : null);
        Binding?.Invoke(binding);
        return binding;
    }

    public Task ConfigureAsync(JvmBreakpoint[] points)
    {
        Volatile.Write(ref desired, points);
        return IsReady ? SyncAsync(Active(), stopping.Token) : Task.CompletedTask;
    }

    /// <summary>Configures <paramref name="points"/> and returns the bindings the adapter answered with,
    /// so a caller (Run to Cursor) can inspect a point's <c>verified</c> at once instead of racing the
    /// <see cref="Binding"/> event. Every point is resent, so each enabled point gets an answer; points
    /// still pending a class load answer <c>verified: false</c> for now and bind later through <see cref="Binding"/>.
    /// Before the session is ready the points are held and the result is empty.</summary>
    public async Task<IReadOnlyList<JvmBinding>> ConfigureAndCollectBindingsAsync(JvmBreakpoint[] points)
    {
        Volatile.Write(ref desired, points);
        if (!IsReady) return [];
        return await SyncAsync(Active(), stopping.Token, collectAll: true).ConfigureAwait(false);
    }

    private async Task<IReadOnlyList<JvmBinding>> SyncAsync(DapConnection dap, CancellationToken cancel, bool collectAll = false)
    {
        await sending.WaitAsync(cancel).ConfigureAwait(false);
        List<JvmBinding> collected = [];
        try
        {
            if (Volatile.Read(ref desired) is not { } current) return collected;
            JvmBreakpoint[] next = [.. current.Where(p => p.Enabled)];
            bool resend = collectAll || dirty;
            try
            {
                foreach (string path in touchedPaths.Concat(sent.Concat(next).Select(p => p.Path).OfType<string>()).Distinct(PathNames.Comparer))
                {
                    bool Here(JvmBreakpoint p) => p.Path != null && PathNames.Same(p.Path, path);
                    var lines = next.Where(Here).ToArray();
                    if (resend || !sent.Where(Here).SequenceEqual(lines))
                    {
                        touchedPaths.Add(path);
                        await Send("setBreakpoints", new { source = new { path }, breakpoints = lines }).ConfigureAwait(false);
                    }
                }
                static bool Method(JvmBreakpoint p) => p.Path == null && !p.Exception;
                if (dirty || !sent.Where(Method).SequenceEqual(next.Where(Method)) || (collectAll && next.Any(Method)))
                    await Send("setFunctionBreakpoints", new { breakpoints = next.Where(Method) }).ConfigureAwait(false);
                var exceptions = next.Where(p => p.Exception).ToArray();
                if (dirty || !sent.Where(p => p.Exception).SequenceEqual(exceptions) || (collectAll && exceptions.Length > 0))
                    await Send("setExceptionBreakpoints", new { filters = Array.Empty<string>(), exceptionOptions = exceptions }).ConfigureAwait(false);
                sent = next;
                dirty = false;
                touchedPaths.Clear();
                foreach (string path in sent.Select(p => p.Path).OfType<string>()) touchedPaths.Add(path);
                return collected;
            }
            catch
            {
                // A partial failure leaves the adapter's state unknown; resend every touched file and category next time.
                sent = [];
                dirty = true;
                throw;
            }
        }
        finally { sending.Release(); }

        async Task Send(string command, object arguments)
        {
            var body = await dap.RequestAsync<JsonElement>(command, arguments, cancel).ConfigureAwait(false);
            foreach (var point in body.GetProperty("breakpoints").EnumerateArray())
                if (Report(point) is { } binding) collected.Add(binding);
        }
    }
}
