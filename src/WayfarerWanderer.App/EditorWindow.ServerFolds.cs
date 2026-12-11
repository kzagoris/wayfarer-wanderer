using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Languages;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App;

/// <summary>A file's folds as its language server answers (<see cref="ServerFolds"/>): asked for with its diagnostics, as the
/// text stands, and laid off the window's thread (<see cref="ServerFoldRanges"/>); between answers the regions carry through
/// each edit, and a fold folded stays folded where its region starts. A server offering no folding ranges leaves the file
/// as it was.</summary>
public sealed partial class EditorWindow
{
    /// <summary>Asks the shown file's server what folds in it as it stands, and takes its answer unless the text moved on.</summary>
    private async Task AskServerFoldsAsync()
    {
        if (SourcePath is not { } path || !Editor.IsVisible || ShownView?.Finder is not ServerFolds folds
            || Language(path) is null || !SemanticAvailable())
        {
            return;
        }
        await folds.AskAsync(async cancel =>
        {
            IReadOnlyList<JvmFoldingRange> ranges = await LanguageSession.FoldingRangesAsync(path, cancel);
            return ranges.Select(r => new ServerFoldingRange(r.StartLine, r.StartCharacter, r.EndLine, r.EndCharacter, r.Kind)).ToList();
        }, Editor.Document, semanticLifetime.Token);
    }
}
