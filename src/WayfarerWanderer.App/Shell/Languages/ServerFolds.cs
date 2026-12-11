// From Passenger 72f86ac4 src/Passenger.Languages/ServerFolds.cs, MIT (notices/Passenger/LICENSE): the ask is
// Wayfarer's Jvm client's, in place of Passenger's LspDocument.
using System.Text.Json;
using Passenger.Core;
using Passenger.Editor;
using Passenger.Text;

namespace WayfarerWanderer.App.Shell.Languages;

/// <summary>What folds in a file whose language server finds its folds (a Java or Kotlin file's, where its server offers
/// folding ranges): none until the server answers for the text as it stands (<see cref="AskAsync"/>), its ranges laid as
/// the editor's own regions are (<see cref="ServerFoldRanges"/>), beside the runs of line comments its grammar reads
/// (<paramref name="commentRuns"/>'s), which stand in for the server's own of those lines. Between answers both are carried
/// through each edit.</summary>
public sealed class ServerFolds : IFoldFinder, IDisposable
{
    private readonly TextDocument document;
    private readonly string? lineComment;
    private readonly IFoldFinder? commentRuns;

    /// <summary>The server's last answer, laid, carried through the edits since.</summary>
    private FoldList answered = FoldList.Empty;

    /// <summary>The grammar's last runs of line comments, carried through the edits since.</summary>
    private FoldList runs = FoldList.Empty;

    /// <param name="document">The file's text, through whose edits the regions are carried between answers.</param>
    /// <param name="lineComment">What begins the language's line comment, whose runs the server's comment ranges leave to
    /// <paramref name="commentRuns"/>; null for a language with none.</param>
    /// <param name="commentRuns">What finds the file's runs of line comments: its grammar's; null for none.</param>
    public ServerFolds(TextDocument document, string? lineComment = null, IFoldFinder? commentRuns = null)
    {
        this.document = document;
        this.lineComment = lineComment;
        this.commentRuns = commentRuns;
        document.Changed += Carry;
        if (commentRuns is not null)
        {
            runs = FoldList.Of(commentRuns.Folds);
            commentRuns.FoldsChanged += TakeRuns;
        }
        Folds = runs;
    }

    public IReadOnlyList<FoldRegion> Folds { get; private set; }

    public event EventHandler? FoldsChanged;

    /// <summary>Asks the server (<paramref name="ask"/>) what folds in <paramref name="text"/> as it stands and takes its
    /// answer, laid out off the window's thread, unless the text moved on meanwhile; from the window's thread, where the
    /// regions are told. An ask for a text this finder does not belong to, or one <paramref name="stillValid"/> no longer
    /// answers for, is dropped unasked or untaken, so one file's answer never lands in another's folds. An answer the
    /// server can't give leaves the regions carried through the edits standing until the next.</summary>
    public async Task AskAsync(Func<CancellationToken, Task<IReadOnlyList<ServerFoldingRange>>> ask, TextDocument text, CancellationToken cancel,
        Func<bool>? stillValid = null)
    {
        if (!ReferenceEquals(text, document) || stillValid?.Invoke() == false)
        {
            return;
        }
        try
        {
            int version = text.Version;
            IReadOnlyList<ServerFoldingRange> ranges = await ask(cancel);
            if (cancel.IsCancellationRequested || version != text.Version || stillValid?.Invoke() == false)
            {
                return;
            }
            TextSnapshot snapshot = text.Snapshot;
            FoldList regions = await BackgroundWork.Run(() => ServerFoldRanges.Laid(snapshot, ranges, lineComment), cancel);
            if (!cancel.IsCancellationRequested && version == text.Version && stillValid?.Invoke() != false)
            {
                answered = regions;
                Tell();
            }
        }
        catch (Exception failed) when (failed is IOException or InvalidOperationException or JsonException)
        {
            // Asked again at the next pause in typing.
        }
    }

    public void Dispose()
    {
        document.Changed -= Carry;
        if (commentRuns is not null)
        {
            commentRuns.FoldsChanged -= TakeRuns;
        }
    }

    private void Carry(object? sender, DocumentChangedEventArgs change)
    {
        answered = answered.Through(change.Edits);
        runs = runs.Through(change.Edits);
    }

    /// <summary>The grammar's runs, which it tells only for the text as it stands.</summary>
    private void TakeRuns(object? sender, EventArgs e)
    {
        runs = FoldList.Of(commentRuns!.Folds);
        Tell();
    }

    /// <summary>The server's regions and the grammar's runs as one list, in order of where they start, the wider first of two
    /// starting together; a run whose last line a server's region begins on (<c>// #region</c>) ending with the line before,
    /// so that line shows to fold, and passed over where that leaves it one line.</summary>
    private void Tell()
    {
        if (runs.Count == 0)
        {
            Folds = answered;
        }
        else if (answered.Count == 0)
        {
            Folds = runs;
        }
        else
        {
            HashSet<int> begun = [.. answered.Select(r => r.Start)];
            TextSnapshot text = document.Snapshot;
            List<FoldRegion> both = new(answered.Count + runs.Count);
            int a = 0;
            int r = 0;
            while (a < answered.Count || r < runs.Count)
            {
                bool server = r == runs.Count || a < answered.Count
                    && (answered[a].Start < runs[r].Start || answered[a].Start == runs[r].Start && answered[a].End >= runs[r].End);
                FoldRegion region = server ? answered[a++] : runs[r++];
                if (!server && begun.Contains(region.End))
                {
                    int before = text.GetLineFromOffset(region.End) - 1;
                    if (before <= text.GetLineFromOffset(region.Start))
                    {
                        continue;
                    }
                    region = region with { End = text.GetLine(before).End };
                }
                both.Add(region);
            }
            Folds = FoldList.Of(both);
        }
        FoldsChanged?.Invoke(this, EventArgs.Empty);
    }
}
