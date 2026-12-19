using System.Runtime.CompilerServices;
using WayfarerWanderer.Jvm.Profiling;

namespace WayfarerWanderer.App;

/// <summary>The window and the agent can both ask for a recording as it ends. Share just that read.
/// Manually opened files and intermediate dumps are independent, even when a path is reused.</summary>
internal sealed class ProfileAnalysisService
{
    private readonly ConditionalWeakTable<JvmProfilingSession, Analysis> recordings = new();

    internal Task<JvmProfileSnapshot> ReadAsync(JvmProfilingSession recording, string path,
        Func<string, CancellationToken, Task<JvmProfileSnapshot>> read, CancellationToken cancel) =>
        recordings.GetValue(recording, _ => new Analysis(path)).ReadAsync(read, cancel);

    private sealed class Analysis(string path)
    {
        private readonly Lock gate = new();
        private WeakReference<JvmProfileSnapshot>? result;
        private Read? pending;

        public async Task<JvmProfileSnapshot> ReadAsync(Func<string, CancellationToken, Task<JvmProfileSnapshot>> read, CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            Read work;
            lock (gate)
            {
                if (result is not null && result.TryGetTarget(out JvmProfileSnapshot? snapshot))
                {
                    return snapshot;
                }
                work = pending ??= new Read(path, read);
                work.Readers++;
            }
            try
            {
                return await work.Completion.WaitAsync(cancel).ConfigureAwait(false);
            }
            finally
            {
                bool last;
                lock (gate)
                {
                    last = --work.Readers == 0;
                    if (last)
                    {
                        if (work.Completion.IsCompletedSuccessfully)
                        {
                            result = new(work.Completion.Result);
                        }
                        pending = null;
                    }
                }
                if (last)
                {
                    await work.ReleaseAsync().ConfigureAwait(false);
                }
            }
        }
    }

    private sealed class Read
    {
        private readonly CancellationTokenSource stop = new();

        public Read(string path, Func<string, CancellationToken, Task<JvmProfileSnapshot>> read) =>
            Completion = Task.Run(() => read(path, stop.Token), stop.Token);

        public Task<JvmProfileSnapshot> Completion { get; }
        public int Readers { get; set; }

        public async Task ReleaseAsync()
        {
            using (stop)
            {
                if (!Completion.IsCompleted)
                {
                    await stop.CancelAsync().ConfigureAwait(false);
                }
                // Observe a late failure even if the last reader cancelled while the helper was exiting.
                await ((Task)Completion).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }
    }
}
