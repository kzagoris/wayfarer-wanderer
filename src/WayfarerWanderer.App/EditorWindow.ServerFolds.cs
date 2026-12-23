using Passenger.Core;
using Passenger.Editor;
using Passenger.Text;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Languages;
using WayfarerWanderer.App.Shell.Workspace;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App;

/// <summary>A file's folds as its language server answers (<see cref="ServerFolds"/>): asked for with its diagnostics and
/// once typing pauses, as the text stands, and laid off the window's thread (<see cref="ServerFoldRanges"/>); between
/// answers the regions carry through each edit, and a fold folded stays folded where its region starts. A server offering
/// no folding ranges leaves the file as it was. Every ask is bound to the exact file, text and version it was made for
/// (<see cref="AskServerFoldsAsync(string, TextDocument, int, ServerFolds)"/>), so an answer for one file never lands
/// in another's folds however the person switches between them meanwhile.</summary>
public sealed partial class EditorWindow
{
    /// <summary>Waits for typing in the shown file to pause before its server folds are asked again.</summary>
    private Debounce? foldsPause;

    /// <summary>How long typing pauses before the shown file's folds are asked again.</summary>
    private static readonly TimeSpan FoldsPauseDelay = TimeSpan.FromMilliseconds(300);

    /// <summary>Puts off asking the shown file's server for its folds until typing pauses.</summary>
    private void ScheduleServerFolds()
    {
        foldsPause ??= new Debounce(FoldsPauseDelay, AskServerFoldsAsync);
        foldsPause.Restart();
    }

    private (JvmLanguageClient? Client, long Model) foldsHeard;

    /// <summary>The Kotlin server took a model of the project: what folds in the shown file is asked again, once for each, as an ask before it may have had no answer.</summary>
    private void FoldsWhenModelChanged()
    {
        if (SourcePath is not { } path || RunningServerFor(path) is not { AnswersBy.Model: > 0 } client || foldsHeard == (client, client.AnswersBy.Model)) return;
        foldsHeard = (client, client.AnswersBy.Model);
        Shell.IdeErrors.Observe(AskServerFoldsAsync());
    }

    /// <summary>Asks the shown file's server what folds in it as it stands, bound to that exact file and text.</summary>
    private Task AskServerFoldsAsync()
    {
        if (SourcePath is not { } path || !Editor.IsVisible
            || shown.GetValueOrDefault(Editor.Document)?.Finder is not ServerFolds folds)
        {
            return Task.CompletedTask;
        }
        return AskServerFoldsAsync(path, Editor.Document, Editor.Document.Version, folds);
    }

    /// <summary>Asks <paramref name="path"/>'s server what folds in <paramref name="document"/> as it stood at
    /// <paramref name="version"/>, and takes its answer only while that exact file, text and version still stand and
    /// <paramref name="folds"/> is still that text's fold finder: an answer overtaken by a switch to another file, a
    /// rename, or an edit since is dropped rather than laid in the wrong file's folds. Asked only where the server
    /// offers folding ranges (<see cref="JvmLanguageClient.HasFoldingRanges"/>).</summary>
    private async Task AskServerFoldsAsync(string path, TextDocument document, int version, ServerFolds folds)
    {
        if (!StillFoldingFor(path, document, version, folds) || Language(path) is null || !SemanticAvailable(path))
        {
            return;
        }
        try
        {
            JvmLanguageClient client = await LanguageClientAsync(path, semanticLifetime.Token);
            if (!client.HasFoldingRanges || !StillFoldingFor(path, document, version, folds))
            {
                return;
            }
            await folds.AskAsync(async cancel =>
            {
                IReadOnlyList<JvmFoldingRange> ranges = await LanguageSession.FoldingRangesAsync(path, cancel);
                return ranges.Select(r => new ServerFoldingRange(r.StartLine, r.StartCharacter, r.EndLine, r.EndCharacter, r.Kind)).ToList();
            }, document, semanticLifetime.Token, () => StillFoldingFor(path, document, version, folds));
        }
        catch (Exception failed) when (failed is IOException or InvalidOperationException or System.Text.Json.JsonException
            or KeyNotFoundException or TimeoutException or OperationCanceledException)
        {
            // Asked again at the next pause in typing.
        }
    }

    /// <summary>Whether an ask made for (<paramref name="path"/>, <paramref name="document"/>, <paramref name="version"/>,
    /// <paramref name="folds"/>) still belongs to that exact file: the text is the one open at that path, <paramref name="folds"/>
    /// is still its fold finder, and it stands at the version asked for.</summary>
    private bool StillFoldingFor(string path, TextDocument document, int version, ServerFolds folds) =>
        document.Version == version
        && documents.TryGetValue(PathNames.Canonical(path), out OpenDocument? open) && ReferenceEquals(open.Document, document)
        && ReferenceEquals(shown.GetValueOrDefault(document)?.Finder, folds);
}
