namespace WayfarerWanderer.Jvm;

/// <summary>Imports a workspace's model for one generation. <see cref="WorkspaceImportSession"/> calls it, and handles
/// generations, cancelling a superseded import, stale replies and keeping the last good snapshot.</summary>
public interface IWorkspaceImporter
{
    Task<WorkspaceSnapshot> ImportAsync(string workspaceRoot, long generation, CancellationToken cancellationToken);
}

/// <summary>An importer that tells what an import is doing while it runs, so a slow one is never silent. Raised on
/// whatever thread the importer reads on.</summary>
public interface IImportReporter
{
    /// <summary>The step an import is on, as the build tool or the host words it.</summary>
    event Action<ImportStep>? Stepped;

    /// <summary>A line the build tool printed during an import.</summary>
    event Action<ImportOutput>? Printed;
}

/// <summary>How far an import has got: the modules evaluated so far in one generation.</summary>
public sealed record ImportProgress(long Generation, int ModulesEvaluated, string? LastModule);

/// <summary>What one generation's import is doing now ("Configure project :core"), and while a file downloads its bytes so
/// far and in all (null when not known).</summary>
public sealed record ImportStep(long Generation, string Text, long? Done = null, long? Total = null)
{
    /// <summary>The step as the status bar says it: its words, with a download's megabytes ("80 / 144 MB").</summary>
    public string Shown => Done is not { } done ? Text
        : Total is { } total ? $"{Text}: {Megabytes(done)} / {Megabytes(total)} MB"
        : $"{Text}: {Megabytes(done)} MB";

    private static string Megabytes(long bytes) =>
        (bytes / (1024.0 * 1024.0)).ToString(bytes < 10 * 1024 * 1024 ? "0.0" : "0", System.Globalization.CultureInfo.InvariantCulture);
}

/// <summary>A line one generation's import printed.</summary>
public sealed record ImportOutput(long Generation, string Line);

/// <summary>How an import ended.</summary>
public enum ImportOutcome
{
    /// <summary>It answered with a model, which is now current.</summary>
    Succeeded,

    /// <summary>It failed: <see cref="ImportEnding.Reason"/> says why.</summary>
    Failed,

    /// <summary>It was cancelled: <see cref="ImportEnding.Reason"/> says by what (Stop, the folder closed).</summary>
    Cancelled,

    /// <summary>A newer import of the same folder took its place.</summary>
    Superseded,
}

/// <summary>One import's end, told once for every import whatever ended it: the folder, its generation, how and after how
/// long, and why when it did not succeed.</summary>
public sealed record ImportEnding(string Root, long Generation, ImportOutcome Outcome, TimeSpan Elapsed, string? Reason, Exception? Failure = null)
{
    /// <summary>The ending as the IDE's log and the Build window say it.</summary>
    public string Said
    {
        get
        {
            string after = ImportClock.Say(Elapsed);
            return Outcome switch
            {
                ImportOutcome.Succeeded => $"Import of {Root} finished in {after}.",
                ImportOutcome.Failed => $"Import of {Root} failed after {after}: {Reason}",
                ImportOutcome.Cancelled => $"Import of {Root} cancelled after {after}: {Reason}.",
                _ => $"Import of {Root} gave way to a newer one after {after}.",
            };
        }
    }
}

/// <summary>An import's elapsed time in words: "850 ms", "35 s", "2 min 05 s".</summary>
public static class ImportClock
{
    public static string Say(TimeSpan elapsed) =>
        elapsed.TotalSeconds < 1 ? $"{Math.Max(0, (int)elapsed.TotalMilliseconds)} ms"
        : elapsed.TotalMinutes < 1 ? $"{(int)elapsed.TotalSeconds} s"
        : $"{(int)elapsed.TotalMinutes} min {elapsed.Seconds:00} s";

    /// <summary>The running clock the status bar shows beside an import: "0:07", "2:05".</summary>
    public static string Running(TimeSpan elapsed) => $"{(int)elapsed.TotalMinutes}:{elapsed.Seconds:00}";
}
