// From Passenger d97d75a0 src/Passenger.App/MainWindow.Folding.cs, MIT (notices/Passenger/LICENSE): which regions a
// file opens folded - those it was folded with when it last closed, kept with its folder in its session's folds
// (Shell/Workspace/FoldMemory, folds.json), else those Settings' Code Folding folds by default. Collapse
// Selection and Collapse Block are the editor's own (EditorWindow.CodeStructure).
using Avalonia.Threading;
using Passenger.Editor;
using Passenger.Text;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Workspace;

namespace WayfarerWanderer.App;

/// <summary>A file's folds kept: the folder's folds where a folder is open, else the window's own, held in memory
/// alone (a file opened with no folder open has no folder state to keep them in).</summary>
public sealed partial class EditorWindow
{
    /// <summary>The folds of files opened with no folder open, kept in memory alone.</summary>
    private readonly FoldMemory unkeptFolds = new();

    /// <summary>Files whose folds changed and are kept once the typing pauses: remembering a folds change at once
    /// hashes every folded stretch's text, work in proportion to the file on each keystroke that brings new folds.</summary>
    private readonly HashSet<Shown> foldsPendingCapture = [];

    private readonly DispatcherTimer foldCapture = new() { Interval = TimeSpan.FromMilliseconds(300) };

    /// <summary>The folds a file's are kept with: its folder's where one is open, else the window's own.</summary>
    private FoldMemory KeptFolds => Session?.Folds ?? unkeptFolds;

    /// <summary>For tests: how many files' folds are waiting to be captured after the pause.</summary>
    internal int FoldsPendingCapture => foldsPendingCapture.Count;

    /// <summary>The text of <paramref name="document"/> between a start and a length, or null outside it: what a
    /// fold's fingerprint is taken of, and checked against.</summary>
    internal static Func<int, int, string?> SliceOf(TextDocument document) => (start, length) =>
    {
        TextSnapshot snapshot = document.Snapshot;
        return start >= 0 && length >= 0 && start + length <= snapshot.Length ? snapshot.GetText(start, length) : null;
    };

    /// <summary>Keeps a shown file's folds as they stand, once its regions have been found, hashing them here:
    /// for a file or window closing, where the latest folds must be kept at once. A capture already hashing
    /// for this file is obsolete once this has kept newer folds than it took.</summary>
    private void RememberFolds(Shown held)
    {
        foldsPendingCapture.Remove(held);
        held.FoldCaptureGeneration++;
        if (NothingToKeep(held))
        {
            return;
        }
        KeptFolds.Remember(held.Path, held.Decorations.FoldRegions, held.FoldsFound, SliceOf(held.Decorations.Text));
    }

    /// <summary>Whether a file has only the folds Settings gave it, and none kept from before to replace.</summary>
    private bool NothingToKeep(Shown held) => held.FoldsAreDefault && !KeptFolds.Has(held.Path);

    /// <summary>Asks for a file's folds to be kept after the pause, not at once: folds arrive as typing brings them.</summary>
    private void ScheduleFoldCapture(Shown held)
    {
        held.FoldCaptureGeneration++;
        foldsPendingCapture.Add(held);
        foldCapture.Stop();
        foldCapture.Start();
    }

    /// <summary>After the pause: takes every file whose folds changed since as it stands now (its text snapshot
    /// and regions, immutable) and hashes their fingerprints in the background, keeping each result only where
    /// no newer capture, the file's closing, or a folder change made it obsolete meanwhile.</summary>
    private void CapturePendingFolds()
    {
        foldCapture.Stop();
        FoldMemory memory = KeptFolds;
        ProjectSession? session = Session;
        foreach (Shown held in foldsPendingCapture.ToList())
        {
            foldsPendingCapture.Remove(held);
            if (!shown.Values.Contains(held) || NothingToKeep(held))
            {
                continue;
            }
            IdeErrors.Observe(CaptureHashedAsync(held, held.FoldCaptureGeneration, memory, session, held.Path,
                held.Decorations.Text.Snapshot, [.. held.Decorations.FoldRegions], held.FoldsFound));
        }
    }

    /// <summary>Hashes one capture's folds off this thread and keeps them, unless a newer capture of the same
    /// file, its closing, or a folder change (another session, another folds memory) overtook it meanwhile.</summary>
    private async Task CaptureHashedAsync(Shown held, long generation, FoldMemory memory, ProjectSession? session,
        string path, TextSnapshot snapshot, List<FoldRegion> regions, bool foldsFound)
    {
        (List<int[]> folded, List<int[]> own) = await Task.Run(() => HashFolds(snapshot, regions));
        if (generation != held.FoldCaptureGeneration || !shown.Values.Contains(held)
            || !ReferenceEquals(KeptFolds, memory) || Session != session)
        {
            return;
        }
        if (held.Path != path || !ReferenceEquals(held.Decorations.Text.Snapshot, snapshot))
        {
            // Typing moved the folds, or the file was renamed, while these were hashed: taken again as they stand.
            ScheduleFoldCapture(held);
            return;
        }
        memory.RememberHashed(path, folded, own, foldsFound);
    }

    /// <summary>The entries <see cref="FoldMemory.Remember"/> keeps of <paramref name="regions"/> in
    /// <paramref name="snapshot"/>, fingerprinted: regular and own folds alike, a stretch outside the snapshot
    /// left out, as <see cref="SliceOf"/> reading it would leave it out.</summary>
    private static (List<int[]> Folded, List<int[]> Own) HashFolds(TextSnapshot snapshot, IReadOnlyList<FoldRegion> regions)
    {
        int[]? Entry(FoldRegion region)
        {
            if (region.Start < 0 || region.End <= region.Start || region.End > snapshot.Length)
            {
                return null;
            }
            (int length, int hash) = FoldMemory.FingerprintOf(snapshot.GetText(region.Start, region.End - region.Start));
            return [region.Start, region.End, length, hash];
        }
        List<int[]> folded = [.. regions.Where(r => r.Folded && r.Kind != FoldKind.Own && r.End > r.Start).Select(Entry).OfType<int[]>()];
        List<int[]> own = [.. regions.Where(r => r is { Folded: true, Kind: FoldKind.Own } && r.End > r.Start).Select(Entry).OfType<int[]>()];
        return (folded, own);
    }

    /// <summary>Keeps every shown file's folds as they stand (hashing them here, where a capture in flight must
    /// not land over them), and writes the folder's at once, as the window closes. Called while the folder's
    /// session is still this window's, before it is let go of.</summary>
    private void RememberAllFolds()
    {
        foldCapture.Stop();
        foldsPendingCapture.Clear();
        foreach (Shown held in shown.Values)
        {
            RememberFolds(held);
        }
        KeptFolds.Flush();
    }
}
