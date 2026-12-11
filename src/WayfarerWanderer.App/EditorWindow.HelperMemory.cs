using Passenger.Core;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App;

/// <summary>The window's word on a helper Wayfarer stopped for the memory it held (<see cref="HelperWatchdog"/>): said in
/// the status bar, never a dialog, and the log keeps the line. A language server of the window's is started again at once,
/// unless it was so started in the last <see cref="RestartSpell"/>, when the next completion or rename starts it; the JVM
/// project host serving the window's folder starts again with the next read of the project.</summary>
public partial class EditorWindow
{
    /// <summary>How long after a language server was started again for its memory a second such stop leaves it stopped,
    /// rather than start a server that grows past the bound over and over.</summary>
    internal static readonly TimeSpan RestartSpell = TimeSpan.FromMinutes(10);

    /// <summary>When each language's server was last started again for the memory it held.</summary>
    private readonly Dictionary<string, DateTime> restartedForMemory = new(StringComparer.Ordinal);

    /// <summary>The language clients whose stop for memory the window has already answered.</summary>
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<JvmLanguageClient, object> answeredForMemory = new();

    /// <summary>The clock the restart spell is read by; tests set their own.</summary>
    internal Func<DateTime> HelperClock { get; set; } = () => DateTime.UtcNow;

    /// <summary>Follows the JVM project host's stops for memory while the window is open.</summary>
    private void AddHelperMemoryNotices()
    {
        Action<HostHeldTooMuch> hostEnded = held => UiThread.Post(() => ProjectHostHeldTooMuch(held));
        ProjectHosts.HeldTooMuch += hostEnded;
        Closed += (_, _) => ProjectHosts.HeldTooMuch -= hostEnded;
    }

    /// <summary>The project host serving the window's folder was stopped for its memory: said, the next read starting another.</summary>
    internal void ProjectHostHeldTooMuch(HostHeldTooMuch held)
    {
        if (Session?.Root is { } root && held.Folders.Any(folder => PathNames.Same(folder, root)))
        {
            StatusText = $"{held.Over.Message} and was stopped; the next project reload starts it again";
        }
    }

    /// <summary>A language server of the window's said its state: one stopped for its memory is answered
    /// (<see cref="LanguageServerHeldTooMuch"/>), once per client.</summary>
    internal void LanguageServerMaybeHeldTooMuch(string language, JvmLanguageClient client)
    {
        if (client is { HasExited: true, OverMemory: { } over } && answeredForMemory.TryAdd(client, language))
        {
            LanguageServerHeldTooMuch(language, over);
        }
    }

    /// <summary>A language server of the window's was stopped for its memory, running or as it started: said, and outside
    /// the restart spell started again in a trusted folder, the status bar saying it is back only once it is.</summary>
    internal void LanguageServerHeldTooMuch(string language, HelperOverMemory over)
    {
        DateTime now = HelperClock();
        if (restartedForMemory.TryGetValue(language, out DateTime last) && now - last < RestartSpell)
        {
            StatusText = $"{over.Message} again and was stopped; the next completion or rename starts it";
            return;
        }
        restartedForMemory[language] = now;
        if (Session is not { IsTrusted: true })
        {
            StatusText = $"{over.Message} and was stopped";
            return;
        }
        string starting = $"{over.Message} and was stopped; starting it again…";
        StatusText = starting;
        UnawaitedWork.Observe(StartAgainAsync());

        async Task StartAgainAsync()
        {
            string said;
            try
            {
                // The start says this attempt's words while it runs, rather than the plain "Starting the … server".
                await StartedClientAsync(language, startingWords: starting);
                said = $"{over.Message} and was started again";
            }
            catch (OperationCanceledException)
            {
                // The folder closed under it: nothing is starting any more.
                if (StatusText == starting) StatusText = null;
                return;
            }
            catch (Exception error)
            {
                said = $"{over.Message} and was stopped; it could not be started again: {error.Message}";
            }
            // Unless something newer was said meanwhile.
            if (StatusText == starting) StatusText = said;
        }
    }
}
