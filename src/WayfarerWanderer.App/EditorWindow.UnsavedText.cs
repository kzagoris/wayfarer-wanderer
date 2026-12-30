// Adapted from Passenger 8e8f8c852 and 3d402594b (unsaved text kept across a crash, a kill or the system's session end), MIT
// (notices/Passenger/LICENSE).
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Passenger.Core;
using Passenger.Editor;
using Passenger.Text;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Editors;
using WayfarerWanderer.App.Shell.State;
using WayfarerWanderer.App.Shell.Workspace;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App;

/// <summary>Text typed and never saved is there at the next start, however Wayfarer ended: each file of the open folder's
/// window with unsaved changes has its text kept a moment after typing stops (<see cref="UnsavedTexts"/>), and what an
/// ended Wayfarer left is offered as the folder opens again. A banner over the file says so, with Put It Back (into the
/// editor, unsaved, one step of Undo), Compare and Hide; a file no tab shows is said over the editors. Nothing writes the
/// file itself but the person's own save: over one changed on disk since, Put It Back is not offered.</summary>
public sealed partial class EditorWindow
{
    /// <summary>How long typing pauses before its text is kept, and how long it is put off at most while it goes on; for a
    /// text over <see cref="LargeText"/> characters both are longer, as each time the whole text is written.</summary>
    private static readonly TimeSpan UnsavedPause = TimeSpan.FromMilliseconds(400);
    private static readonly TimeSpan UnsavedPauseLarge = TimeSpan.FromSeconds(5);
    private const int UnsavedPausesAtMost = 5;
    private const int LargeText = 256 * 1024;

    private UnsavedTexts? unsavedTexts;
    private CancellationTokenSource? unsavedCts;
    private IReadOnlyList<UnsavedText> recoveredTexts = [];
    private readonly Dictionary<OpenDocument, TrackedText> trackedTexts = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<OpenDocument> textsToKeep = new(ReferenceEqualityComparer.Instance);
    private DispatcherTimer? unsavedTimer;
    private long unsavedSince;

    /// <summary>An open file followed: its path as its text is kept under, links followed, and what lets go of it.</summary>
    private sealed record TrackedText(string Path, string Canonical, Action LetGo);

    /// <summary>Optional test hook to supply an <see cref="UnsavedTexts"/> with a deterministic process tag or clock.</summary>
    internal Func<string, string, UnsavedTexts>? UnsavedTextsFactory { get; set; }

    /// <summary>Done once the text last put back is kept in its new place, for a test.</summary>
    internal Task PuttingBack { get; private set; } = Task.CompletedTask;

    /// <summary>Over the editors: text typed and not saved in a file no tab shows.</summary>
    public Banner UnsavedTextBanner { get; } = new() { Name = "UnsavedTextBanner" };

    /// <summary>What <see cref="UnsavedTextBanner"/> says, null while hidden.</summary>
    public string? UnsavedTextSaid => UnsavedTextBanner.Said;

    /// <summary>The texts ended processes left for the open folder, not put back or hidden yet, the newest first.</summary>
    public IReadOnlyList<UnsavedText> RecoveredTexts => recoveredTexts;

    private void AddUnsavedTexts()
    {
        UnsavedTextBanner.Link("Hide", () => DismissRecoveredText(UnshownRecoveredText));
        UnsavedTextBanner.Link("Compare", () => CompareRecoveredText(UnshownRecoveredText));
        UnsavedTextBanner.Link("Open", () => OpenRecoveredText(UnshownRecoveredText)).Name = "OpenUnsavedLink";
        UnsavedTextBanner.Link("Copy Text", () => IdeErrors.Observe(CopyRecoveredTextAsync(UnshownRecoveredText))).Name = "CopyUnsavedLink";
        splits.ForEachGroup(group =>
        {
            group.RecoveryBanner.Link("Hide", () => DismissRecoveredText(RecoveredFor(group))).Name = "HideUnsavedLink";
            group.RecoveryBanner.Link("Compare", () => CompareRecoveredText(RecoveredFor(group))).Name = "CompareUnsavedLink";
            group.RecoveryBanner.Link("Put It Back", () => PutRecoveredTextBack(group, RecoveredFor(group))).Name = "PutUnsavedBackLink";
        });
        unsavedTimer = new DispatcherTimer { Interval = UnsavedPause };
        unsavedTimer.Tick += (_, _) => IdeErrors.Observe(FlushUnsavedTextsAsync());
        Closed += (_, _) => UnbindUnsavedTexts(keep: closedForShutdown);
    }

    /// <summary>Follows the open files of the folder now open, and reads what an ended Wayfarer left of it.</summary>
    private void BindUnsavedTexts(ProjectSession next)
    {
        UnbindUnsavedTexts();
        string kept = ProjectState.FolderOf(KeptStateRoot ?? StateStore.DefaultRoot, next.Root);
        UnsavedTexts texts = unsavedTexts = UnsavedTextsFactory?.Invoke(next.Root, kept) ?? new UnsavedTexts(next.Root, kept);
        CancellationToken cancel = (unsavedCts = new CancellationTokenSource()).Token;
        foreach (OpenDocument open in documents.Values.ToList())
        {
            TrackUnsavedText(open);
        }
        IdeErrors.Observe(LoadRecoveredTextsAsync(next, texts, cancel));
    }

    /// <summary>Lets go of the folder's texts: what this window kept goes with it, its files saved or their changes given up,
    /// unless the system ends Wayfarer (<paramref name="keep"/>).</summary>
    private void UnbindUnsavedTexts(bool keep = false)
    {
        unsavedTimer?.Stop();
        unsavedCts?.Cancel();
        unsavedCts?.Dispose();
        unsavedCts = null;
        UnsavedTexts? previous = unsavedTexts;
        unsavedTexts = null;
        recoveredTexts = [];
        foreach (TrackedText tracked in trackedTexts.Values)
        {
            tracked.LetGo();
        }
        trackedTexts.Clear();
        textsToKeep.Clear();
        if (!keep)
        {
            // Done before the next folder's can be written.
            previous?.ForgetAll();
        }
        ShowUnsavedTextBanners();
    }

    private async Task LoadRecoveredTextsAsync(ProjectSession opened, UnsavedTexts texts, CancellationToken cancel)
    {
        IReadOnlyList<UnsavedText> found;
        try
        {
            found = await BackgroundWork.Run(() => texts.ReadOrphaned(cancel), cancel);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        if (closing || closed || Session != opened || !ReferenceEquals(unsavedTexts, texts) || cancel.IsCancellationRequested)
        {
            return;
        }
        recoveredTexts = found;
        ShowUnsavedTextBanners();
    }

    /// <summary>Follows an opened file's text, so what is typed there and not saved is kept.</summary>
    private void TrackUnsavedText(OpenDocument document)
    {
        if (unsavedTexts is not { } texts || !document.HoldsText || trackedTexts.ContainsKey(document))
        {
            return;
        }
        EventHandler<DocumentChangedEventArgs> changed = (_, _) =>
        {
            if (!ReferenceEquals(unsavedTexts, texts) || !trackedTexts.ContainsKey(document))
            {
                return;
            }
            if (document.IsModified)
            {
                KeepSoon(document);
            }
            else
            {
                Forgotten();
            }
            ShowUnsavedTextBanners();
        };
        EventHandler saved = (_, _) =>
        {
            if (ReferenceEquals(unsavedTexts, texts))
            {
                Forgotten();
                ShowUnsavedTextBanners();
            }
        };
        EventHandler moved = (_, _) =>
        {
            // Kept under the path it has now, no more under the one it had.
            if (ReferenceEquals(unsavedTexts, texts) && trackedTexts.TryGetValue(document, out TrackedText? was))
            {
                IdeErrors.Observe(texts.ForgetAsync(was.Path));
                trackedTexts[document] = was with { Path = document.Path, Canonical = PathNames.Canonical(document.Path) };
                if (document.IsModified)
                {
                    KeepSoon(document);
                }
            }
        };
        trackedTexts[document] = new TrackedText(document.Path, PathNames.Canonical(document.Path), () =>
        {
            document.Text.Changed -= changed;
            document.Saved -= saved;
            document.PathChanged -= moved;
        });
        document.Text.Changed += changed;
        document.Saved += saved;
        document.PathChanged += moved;
        if (document.IsModified)
        {
            KeepSoon(document);
        }
        ShowUnsavedTextBanners();

        void Forgotten()
        {
            textsToKeep.Remove(document);
            IdeErrors.Observe(texts.ForgetAsync(document.Path));
        }
    }

    /// <summary>Has a file's text kept once typing pauses, or goes on for a while without a pause.</summary>
    private void KeepSoon(OpenDocument document)
    {
        textsToKeep.Add(document);
        if (unsavedTimer is not { } timer)
        {
            return;
        }
        long now = Environment.TickCount64;
        TimeSpan pause = textsToKeep.Any(d => d.Text.Snapshot.Length > LargeText) ? UnsavedPauseLarge : UnsavedPause;
        if (!timer.IsEnabled)
        {
            unsavedSince = now;
        }
        else if (now - unsavedSince >= pause.TotalMilliseconds * UnsavedPausesAtMost)
        {
            return;
        }
        timer.Stop();
        timer.Interval = pause;
        timer.Start();
    }

    /// <summary>Keeps the texts typed so far now, and waits until they are on disk.</summary>
    public async Task FlushUnsavedTextsAsync()
    {
        unsavedTimer?.Stop();
        if (unsavedTexts is not { } texts)
        {
            return;
        }
        List<OpenDocument> keeping = [.. textsToKeep.Where(d => trackedTexts.ContainsKey(d) && d.IsModified)];
        textsToKeep.Clear();
        foreach (OpenDocument document in keeping)
        {
            TextSnapshot typed = document.Text.Snapshot;
            IdeErrors.Observe(texts.KeepAsync(document.Path, () => typed.ToString(), document.File.Text));
        }
        await texts.DrainAsync();
    }

    /// <summary>Keeps a file's text as the system ends Wayfarer, before this returns: whether it is kept.</summary>
    private bool KeepUnsavedTextAtShutdown(OpenDocument document) =>
        unsavedTexts?.Keep(document.Path, document.Text.Snapshot.ToString(), document.File.Text) == true;

    /// <summary>A file the window let go of, saved or its changes given up: its text is kept no more.</summary>
    private void ForgetUnsavedText(OpenDocument document)
    {
        saidOutside.Remove(document);
        if (trackedTexts.Remove(document, out TrackedText? tracked))
        {
            tracked.LetGo();
            if (!closedForShutdown && unsavedTexts is { } texts)
            {
                IdeErrors.Observe(texts.ForgetAsync(tracked.Path));
            }
        }
        textsToKeep.Remove(document);
        ShowUnsavedTextBanners();
    }

    private bool IsOpenAs(OpenDocument document, UnsavedText text) =>
        PathNames.Same(document.Path, text.Path) || (trackedTexts.TryGetValue(document, out TrackedText? tracked) && PathNames.Same(tracked.Canonical, text.Canonical));

    private UnsavedText? UnshownRecoveredText =>
        recoveredTexts.FirstOrDefault(r => !documents.Values.Any(d => IsOpenAs(d, r) && HasTab(d)));

    private UnsavedText? RecoveredFor(EditorGroup group) =>
        group.Tabs.Active is { HoldsText: true } document ? recoveredTexts.FirstOrDefault(r => IsOpenAs(document, r)) : null;

    private void ShowUnsavedTextBanners()
    {
        foreach (EditorGroup group in splits.Groups)
        {
            UnsavedText? text = RecoveredFor(group);
            group.RecoveryBanner.Say(text is null ? null
                : text.AsTyped ? $"Text typed here at {Moments.Words(text.Time).Shown} was not saved"
                : $"Text typed here at {Moments.Words(text.Time).Shown} was not saved (the file changed on disk since)");
            if (text is not null && LinkOf(group.RecoveryBanner, "PutUnsavedBackLink") is { } putBack)
            {
                putBack.IsVisible = MayPutBack(group, text);
            }
        }
        UnsavedText? unshown = UnshownRecoveredText;
        UnsavedTextBanner.Say(unshown is null ? null
            : $"Text typed in {Path.GetFileName(unshown.Path)} at {Moments.Words(unshown.Time).Shown} was not saved{(unshown.Gone ? ", and the file is gone" : string.Empty)}");
        if (unshown is not null)
        {
            // A file that is gone is not made again behind the person's back: its text is theirs to paste where they like.
            LinkOf(UnsavedTextBanner, "OpenUnsavedLink")?.IsVisible = !unshown.Gone;
            LinkOf(UnsavedTextBanner, "CopyUnsavedLink")?.IsVisible = unshown.Gone;
        }

        static Button? LinkOf(Banner banner, string name) => banner.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Name == name);
    }

    /// <summary>Whether a text goes back into the editor over nothing newer: neither the disk's nor what is typed there now.</summary>
    private static bool MayPutBack(EditorGroup group, UnsavedText text) =>
        group.Tabs.Active is { HoldsText: true, IsModified: false } document && text.AsTyped && !document.Document.IsReadOnly
        && UnsavedTexts.Hashed(document.Text.Snapshot.ToString()) == text.SavedHash;

    private void OpenRecoveredText(UnsavedText? text)
    {
        if (text is null)
        {
            return;
        }
        try
        {
            OpenSource(text.Path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Refuse($"{Path.GetFileName(text.Path)} was not opened: {error.Message}");
            return;
        }
        FocusEditor();
        if (unsavedTexts?.IsConsole(text.Path) == true)
        {
            FollowConsole(splits.Active);
        }
    }

    private void PutRecoveredTextBack(EditorGroup group, UnsavedText? text)
    {
        if (text is null || unsavedTexts is not { } texts || group.Tabs.Active is not { HoldsText: true } document || !IsOpenAs(document, text))
        {
            return;
        }
        if (!MayPutBack(group, text))
        {
            StatusText = $"{Path.GetFileName(document.Path)} has changed since: Compare shows what was typed beside it";
            ShowUnsavedTextBanners();
            return;
        }
        TextSnapshot now = document.Text.Snapshot;
        group.Editor.ApplyEdits([new TextEdit(0, now.Length, text.Text)], SelectionSet.Single(new Selection(text.Text.Length, text.Text.Length)));
        recoveredTexts = [.. recoveredTexts.Where(r => r != text)];
        ShowUnsavedTextBanners();
        group.Editor.Focus();
        IdeErrors.Observe(PuttingBack = KeptAnewAsync());

        // Let go of only once this window keeps it in its place (or what was typed since), or the person saved it or undid it: where the
        // disk took neither, the old one stays, offered at the next start.
        async Task KeptAnewAsync()
        {
            TextSnapshot typed = document.Text.Snapshot;
            bool kept = await texts.KeepAsync(document.Path, () => typed.ToString(), document.File.Text);
            if (!kept)
            {
                await texts.DrainAsync();
            }
            if (kept || !document.IsModified || texts.Keeps(document.Path))
            {
                await texts.DismissAsync(text);
            }
        }
    }

    private async Task CopyRecoveredTextAsync(UnsavedText? text)
    {
        if (text is null || Clipboard is not { } clipboard)
        {
            return;
        }
        await clipboard.SetTextAsync(text.Text);
        StatusText = $"Copied the text typed in {Path.GetFileName(text.Path)}";
    }

    private void CompareRecoveredText(UnsavedText? draft)
    {
        if (draft is null)
        {
            return;
        }
        IdeErrors.Observe(CompareRecoveredTextAsync(draft));
    }

    private async Task CompareRecoveredTextAsync(UnsavedText draft)
    {
        ProjectSession? opened = Session;
        UnsavedTexts? texts = unsavedTexts;
        CancellationToken cancel = unsavedCts?.Token ?? CancellationToken.None;
        string? current;
        try
        {
            if (OpenAs() is { } existing)
            {
                current = existing.Text.Snapshot.Length > FileText.KeptLimit ? null : existing.Text.Snapshot.ToString();
            }
            else
            {
                current = await BackgroundWork.Run(() =>
                {
                    FileInfo info = new(draft.Path);
                    if (!info.Exists)
                    {
                        return string.Empty;
                    }
                    if (info.Length > FileText.KeptLimit)
                    {
                        return null;
                    }
                    return FileText.Load(draft.Path)?.Text ?? string.Empty;
                }, cancel);
            }
            if (closing || closed || Session != opened || texts != unsavedTexts || cancel.IsCancellationRequested)
            {
                return;
            }
            if (current is null)
            {
                Refuse($"{Path.GetFileName(draft.Path)} is too large to compare");
                return;
            }
            Passenger.Vcs.FileDiff diff = await BackgroundWork.Run(() => Passenger.Vcs.FileDiff.Compare(draft.Text, TextSnapshot.From(current)), cancel);
            if (closing || closed || Session != opened || !ReferenceEquals(unsavedTexts, texts) || cancel.IsCancellationRequested)
            {
                return;
            }
            OpenDocument? open = OpenAs();
            TextDocument mine = open?.Document ?? new TextDocument(current) { IsReadOnly = true };
            ShowLocalDiff(draft.Path, open, mine, diff, $"Unsaved ({Moments.Words(draft.Time).Shown})");
        }
        catch (OperationCanceledException)
        {
            // Workspace closed or switched while preparing the diff.
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            if (!closing && !closed && Session == opened && texts == unsavedTexts)
            {
                Refuse($"Could not compare {Path.GetFileName(draft.Path)}. {error.Message}");
            }
        }

        OpenDocument? OpenAs() => documents.Values.FirstOrDefault(d => d.HoldsText && IsOpenAs(d, draft));
    }

    private void DismissRecoveredText(UnsavedText? draft)
    {
        if (draft is null || unsavedTexts is not { } texts)
        {
            return;
        }
        IdeErrors.Observe(texts.DismissAsync(draft));
        recoveredTexts = [.. recoveredTexts.Where(r => r != draft)];
        ShowUnsavedTextBanners();
        FocusEditor();
    }
}
