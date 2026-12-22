namespace WayfarerWanderer.Jvm;

/// <summary>Evaluates a workspace for one generation. What it answers is a candidate and changes nothing: whether it becomes the
/// workspace's model, is watched and is kept is <see cref="WorkspaceImportSession"/>'s to say.</summary>
public interface IWorkspaceImporter
{
    Task<WorkspaceCandidate> EvaluateAsync(string workspaceRoot, long generation, CancellationToken cancellationToken);

    /// <summary>What an evaluation of the folder now would go by beside its files (the JDKs chosen, profiles, settings), as a
    /// digest: a model kept from one that went by another no longer stands. Asked on each open, so nothing is searched for.
    /// Empty for an importer that goes by files alone.</summary>
    string SettingsOf(string workspaceRoot, JvmBuildSystem system) => string.Empty;
}

/// <summary>What an evaluation found, and what to keep of it for a warm reopen; null where it is not to be kept.</summary>
public sealed record WorkspaceCandidate(WorkspaceSnapshot Snapshot, WorkspaceModelPayload? Payload = null);

/// <summary>A model as the project host answered it, the JVM the host ran on, the digest of what the evaluation went by
/// (<see cref="IWorkspaceImporter.SettingsOf"/>) and the JDKs it had, by home and version: a null version is one that could
/// not be told, which no later look can find the same.</summary>
public sealed record WorkspaceModelPayload(HostWorkspaceResult Result, HostJvm ToolingJvm, string Settings, IReadOnlyList<HostJvm> Jdks)
{
    /// <summary>The places in the answer of the modules that are an earlier one's (<see cref="WorkspaceSnapshot.Retained"/>).</summary>
    public IReadOnlyList<int> Retained { get; init; } = [];

    /// <summary>The places of those whose <see cref="JvmModule.Platforms"/> are an earlier one's (<see cref="JvmPlatforms.IsRetained"/>).</summary>
    public IReadOnlyList<int> RetainedPlatforms { get; init; } = [];

    /// <summary>What an import of an Android module went by beside (<see cref="ProjectJdk.AndroidSettings"/>). The model of no other is out of date for it.</summary>
    public string? AndroidSettings { get; init; }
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
