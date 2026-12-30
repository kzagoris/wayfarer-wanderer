using Avalonia.Controls;
using Passenger.Core;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Workspace;

namespace WayfarerWanderer.App;

/// <summary>What leaves the open files, as the unsaved changes question and the status bar say it.</summary>
/// <param name="Before">What the question says is about to happen: "before closing this window".</param>
/// <param name="NotDone">What the status bar says did not happen, after why: "the window was not closed".</param>
internal sealed record UnsavedLeave(string Before, string NotDone);

/// <summary>Unsaved changes before a project or a window is left: opening another folder, Close Project, a window's close,
/// Exit, the system's Quit and Restart to Update all ask Save All, Don't Save or Cancel here, before anything is let go
/// of. Only the system's shutdown, or its request to end (<see cref="SystemEnd"/>), which wait for no answer, ask nothing
/// (<see cref="SaveForShutdown"/>).</summary>
public sealed partial class EditorWindow
{
    /// <summary>The modified files, and merge results begun, with their versions that a person's unsaved-changes answer approved, in the session it
    /// asked about: checked again with no await between the check and the reset that acts on it. Autosave is held while
    /// any stand, so a file the person chose not to save is not written while another window is still asked.</summary>
    private List<(object Open, object Version)>? approvedModified;
    private ProjectSession? approvedSession;

    /// <summary>Whether a leave is being asked about in this window: another is refused, as one's answer is not the
    /// other's.</summary>
    private bool leaveAsked;

    /// <summary>Whether a leave of this window is under way: from its first question until its files are let go of, or it is
    /// given up.</summary>
    private bool leaving;

    /// <summary>The files whose last tab or diff closed during a leave, still open until it is done or given up: a save of
    /// one may yet fail to land, and one left unsaved must not be saved as it closes.</summary>
    private readonly HashSet<OpenDocument> keptForLeave = new(ReferenceEqualityComparer.Instance);

    /// <summary>Whether a quit or a restart to update collects every window's answers: they are its own, so no window closes
    /// on them by itself, where a later Cancel could not bring it back.</summary>
    private static bool quitCollects;

    /// <summary>Whether Close Project's question stands.</summary>
    private bool closingProject;

    /// <summary>Whether the window has closed, the system's shutdown closing it over a question too.</summary>
    private bool closed;

    /// <summary>Whether the window lets its files go as they stand, its unsaved ones answered about: a diff that closes with
    /// it saves nothing more.</summary>
    private bool leavesUnsaved;

    /// <summary>The unsaved changes question while it asks, else null (useful for inspection and tests).</summary>
    public UnsavedChangesDialog? AskingUnsaved { get; private set; }

    /// <summary>Optional hook replacing the modal dialog when asking about unsaved files before a folder or a window is left
    /// (for headless tests).</summary>
    public Func<UnsavedChangesDialog, Task<UnsavedChoice>>? UnsavedChangesPromptRunner { get; set; }

    /// <summary>Whether someone is at the window to answer: a headless one, which keeps no settings, is asked nothing.</summary>
    private bool AnswersUnsaved => UnsavedChangesPromptRunner is not null || (EditorApplication.State is not null && IsVisible);

    /// <summary>Whether the window cannot close yet: a save is still landing, or files are unsaved that the person has not
    /// answered about as they stand now.</summary>
    private bool LeaveWaits => !closing && !closed
        && (documents.Values.Any(d => !d.Landing.IsCompleted) || AsksOfDatabase
            || (AnswersUnsaved && (documents.Values.Any(d => d.IsModified) || UnfinishedMerges.Any()) && !UnsavedStillAsApproved()));

    private void AddLeaving()
    {
        Closed += (_, _) => closed = true;
        // While the session ends the window still shows, its files let go of already: what was typed then would be lost.
        AddHandler(KeyDownEvent, SwallowWhileClosing, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        AddHandler(TextInputEvent, SwallowWhileClosing, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        AddHandler(PointerPressedEvent, SwallowWhileClosing, Avalonia.Interactivity.RoutingStrategies.Tunnel);
    }

    private void SwallowWhileClosing(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => e.Handled |= closing;

    /// <summary>The modified files and the merge results begun as they stand now, each with its text's version: what an answer about them
    /// is an answer about, checked again before the reset acts on it.</summary>
    private List<(object Open, object Version)> ModifiedSnapshot() =>
        [.. documents.Values.Where(d => d.IsModified).Select(d => ((object)d, (object)d.Text.Version)),
            .. UnfinishedMerges.Select(merge => ((object)merge, merge.Window.View.Standing))];

    /// <summary>Whether the files being left stand as <paramref name="captured"/> left them: same files, same
    /// versions, in the session they were captured in.</summary>
    private bool StillAsCaptured(List<(object Open, object Version)> captured, ProjectSession? session) =>
        Session == session && ModifiedSnapshot().SequenceEqual(captured);

    /// <summary>Whether the modified files still stand as the person's last unsaved-changes answer approved them.</summary>
    private bool UnsavedStillAsApproved() =>
        approvedModified is { } approved && StillAsCaptured(approved, approvedSession);

    /// <summary>Whether the person answered that <paramref name="document"/> may go unsaved, in a leave not done yet.</summary>
    private bool LeftUnsaved(OpenDocument document) => approvedModified?.Any(a => ReferenceEquals(a.Open, document)) == true;

    private void ForgetAnswer()
    {
        approvedModified = null;
        approvedSession = null;
    }

    /// <summary>The last answer forgotten, its leave done: the files are let go of.</summary>
    private void ForgetLeave()
    {
        ForgetAnswer();
        leaving = false;
        keptForLeave.Clear();
    }

    /// <summary>The leave given up: its answer forgotten, the files closed during it let go of, and the idle save's wait
    /// begun again, as one that ran out meanwhile saved nothing.</summary>
    private void GiveUpLeave()
    {
        ForgetAnswer();
        if (closing || closed || leaveAsked)
        {
            return;
        }
        leaving = false;
        LetGoOfKeptForLeave();
        RestartIdleSave();
    }

    /// <summary>Whether a file whose last tab or diff closes stays open for a leave under way, noted as one to let go of
    /// should the leave be given up.</summary>
    private bool KeepForLeave(OpenDocument document)
    {
        if (!leaving && !quitCollects)
        {
            return false;
        }
        keptForLeave.Add(document);
        return true;
    }

    /// <summary>The files closed during a leave given up: closed now, but for one unsaved or still landing, which is back in
    /// a tab rather than saved, as the person may have left it so or another program changed it.</summary>
    private void LetGoOfKeptForLeave()
    {
        if (quitCollects)
        {
            return;
        }
        List<OpenDocument> kept = [.. keptForLeave];
        keptForLeave.Clear();
        List<string> back = [];
        foreach (OpenDocument document in kept.Where(d => !HasTab(d) && !heldFiles.ContainsKey(d) && documents.ContainsValue(d)))
        {
            if (!document.IsModified && document.Landing.IsCompleted)
            {
                CloseDocument(document);
                continue;
            }
            BackInTab(document);
            back.Add(document.Name);
        }
        if (back.Count == 0)
        {
            return;
        }
        string stays = $"{string.Join(", ", back)} {(back.Count == 1 ? "stays" : "stay")} open, not saved";
        // After why the leave was given up, where that names one of them.
        StatusText = StatusText is { } why && back.Any(name => why.Contains(name, StringComparison.Ordinal)) ? $"{why}; {stays}" : stays;
    }

    /// <summary>Whether what is open in <paramref name="session"/> may go for <paramref name="leave"/>: asked about
    /// (<see cref="AskAboutUnsavedAsync"/>), then every save still landing waited for, and asked again where a file changed
    /// meanwhile or a save never landed. False leaves everything open, with nothing approved. The caller checks
    /// <see cref="UnsavedStillAsApproved"/> once more with no await before it lets the files go.</summary>
    private async Task<bool> LeaveAskedAsync(UnsavedLeave leave, ProjectSession? session, CancellationToken cancel = default)
    {
        if (leaveAsked)
        {
            AskingUnsaved?.Activate();
            StatusText = $"This window already asks about its unsaved files; {leave.NotDone}";
            return false;
        }
        leaveAsked = leaving = true;
        bool may = false;
        try
        {
            while (true)
            {
                cancel.ThrowIfCancellationRequested();
                if (!StillOpenIn(session, leave) || !await AskAboutUnsavedAsync(leave, session, cancel))
                {
                    return false;
                }
                await SettleLandingsAsync(cancel);
                cancel.ThrowIfCancellationRequested();
                if (!StillOpenIn(session, leave))
                {
                    return false;
                }
                if (AsksOfDatabase && !await DatabaseAskedAsync(leave.Before))
                {
                    return false;
                }
                if (UnsavedStillAsApproved() && !AsksOfDatabase)
                {
                    return may = true;
                }
            }
        }
        finally
        {
            leaveAsked = false;
            if (!may)
            {
                GiveUpLeave();
            }
        }
    }

    /// <summary>Whether the window is open on <paramref name="session"/> still, said where another folder took its
    /// place.</summary>
    private bool StillOpenIn(ProjectSession? session, UnsavedLeave leave)
    {
        if (closing || closed)
        {
            return false;
        }
        if (Session != session)
        {
            StatusText = $"{leave.NotDone}: the folder open changed meanwhile";
            return false;
        }
        return true;
    }

    /// <summary>Whether what is open may go, its modified files asked about as they stand now, in
    /// <paramref name="session"/> as captured when the leave began: Save All saves them all through the normal
    /// save path, and a refused save, or a file another program changed on disk, which is never written over here, cancels
    /// the leave, saying why; Don't Save goes on and discards them as
    /// leaving always did; Cancel leaves everything untouched. Autosave is held while the question stands, so
    /// no idle write saves a file the person is choosing not to save; a file changed while the question stood
    /// (its version moved, or another file newly modified) is asked about again, never discarded on an answer
    /// given about another set. No modified file asks nothing. A window keeping no state (a headless one's)
    /// asks nothing and goes on, as it always did.</summary>
    private async Task<bool> AskAboutUnsavedAsync(UnsavedLeave leave, ProjectSession? session, CancellationToken cancel)
    {
        while (true)
        {
            ForgetAnswer();
            if (closing || closed || Session != session)
            {
                return false;
            }
            List<(object Open, object Version)> captured = ModifiedSnapshot();
            if (captured.Count == 0 || !AnswersUnsaved)
            {
                approvedModified = captured;
                approvedSession = session;
                return true;
            }
            UnsavedChangesDialog dialog = new([.. captured.Select(c => c.Open is OpenMerge merge ? merge.Name : ((OpenDocument)c.Open).Name)], leave.Before);
            AskingUnsaved = dialog;
            autosaveHeld++;
            UnsavedChoice choice;
            try
            {
                using CancellationTokenRegistration takenAway = cancel.Register(() => UiThread.Post(() =>
                {
                    if (dialog.IsVisible)
                    {
                        dialog.Close();
                    }
                }));
                if (UnsavedChangesPromptRunner is { } runner)
                {
                    try
                    {
                        choice = await runner(dialog).WaitAsync(cancel);
                    }
                    catch (OperationCanceledException) when (cancel.IsCancellationRequested)
                    {
                        return false;
                    }
                }
                else
                {
                    await dialog.ShowDialog(UnsavedAskedOver());
                    choice = dialog.Chosen ?? UnsavedChoice.Cancel;
                }
            }
            finally
            {
                autosaveHeld--;
                if (AskingUnsaved == dialog)
                {
                    AskingUnsaved = null;
                }
            }
            if (choice == UnsavedChoice.Cancel || closing || closed)
            {
                return false;
            }
            if (!StillAsCaptured(captured, session))
            {
                continue;
            }
            if (choice == UnsavedChoice.SaveAll && UnfinishedMerges.Any())
            {
                string? left;
                autosaveHeld++;
                try
                {
                    left = await ApplyMergesAsync();
                }
                finally
                {
                    autosaveHeld--;
                }
                if (closing || closed || Session != session)
                {
                    return false;
                }
                if (left is not null)
                {
                    StatusText = $"{left}; {leave.NotDone}";
                    return false;
                }
                if (UnfinishedMerges.Any())
                {
                    // Begun while another was applied: asked about, never given up on an answer about others.
                    continue;
                }
            }
            // The files after them, with no await before the leave goes on: nothing is typed between.
            if (choice == UnsavedChoice.SaveAll && SaveAllToLeave() is { } refused)
            {
                StatusText = $"{refused}; {leave.NotDone}";
                return false;
            }
            // Don't Save writes nothing: the approval is of the captured set as it stands, discarded
            // by the reset that follows with no autosave (held by the approval) able to save it meanwhile.
            approvedModified = ModifiedSnapshot();
            approvedSession = session;
            return true;
        }
    }

    /// <summary>Save All before a leave: the reason a file could not be saved, else null. Nothing is written where another
    /// program changed one of them on disk: the person saves that one over it themselves, or leaves it unsaved. Each is
    /// looked at again right before its own write (<see cref="LookBeforeWriting"/>), as one may change while the others are written.</summary>
    private string? SaveAllToLeave()
    {
        if (documents.Values.FirstOrDefault(d => d.IsModified && keptBehind.ContainsKey(d)) is { } kept)
        {
            return $"{kept.Name} could not be saved: {WhyNotSavedThere(kept)}";
        }
        List<string> changed = [.. documents.Values.Where(d => d.IsModified && ChangedOnDisk(d)).Select(d => d.Name)];
        return changed.Count == 0 ? SaveAllModified() : WouldOverwrite(changed);
    }

    private static string WouldOverwrite(List<string> changed) =>
        $"{string.Join(", ", changed)} changed on disk since {(changed.Count == 1 ? "it was" : "they were")} read here, and Save All would overwrite that";

    /// <summary>A file only a diff has open is saved as the diff closes, so it is saved before a window's close asks: one that
    /// cannot be, or that another program changed, is asked about with the rest. The diff itself stays, as the person may
    /// cancel; one they answered about already, asked again only as another file changed, is not saved against that
    /// answer.</summary>
    private void SaveFilesOfDiffsAlone()
    {
        foreach (OpenDocument file in heldFiles.Keys.Where(d => d.IsModified && !HasTab(d) && documents.ContainsValue(d)).ToList())
        {
            if (!LeftUnsaved(file) && !ChangedOnDisk(file))
            {
                TrySaveDocument(file);
            }
        }
    }

    /// <summary>Whether this window may close for <paramref name="leave"/>, its unsaved files answered about.</summary>
    private Task<bool> MayCloseAsync(UnsavedLeave leave)
    {
        if (AnswersUnsaved && !leaveAsked)
        {
            SaveFilesOfDiffsAlone();
        }
        return LeaveAskedAsync(leave, Session);
    }

    /// <summary>The window was closed over unsaved files, or a save still landing: it closes once they are answered about and
    /// landed, else stays open.</summary>
    private async Task CloseOnceLeftAsync()
    {
        bool left = false;
        try
        {
            do
            {
                if (!await MayCloseAsync(new UnsavedLeave("before closing this window", "the window was not closed")))
                {
                    return;
                }
                // Once the close in hand is over, which an answer given at once would run into.
                await Task.Yield();
            }
            while (LeaveWaits);
            CloseAsAnswered();
            left = true;
        }
        finally
        {
            if (!left || (IsVisible && !closing))
            {
                StaysOpen();
            }
        }
    }

    /// <summary>The close given up: the next one asks anew.</summary>
    private void StaysOpen()
    {
        closeAnswered = false;
        GiveUpLeave();
    }

    /// <summary>Whether every window may close for <paramref name="leave"/>, each asked about its own unsaved files over
    /// itself, before any closes: one Cancel, or one save refused, keeps them all open. Asked again of a window whose files
    /// changed while another was asked; the caller checks <see cref="AnyLeaveWaits"/> with no await before it closes
    /// them. Until it does (<see cref="Quit"/>) or gives up (<see cref="QuitGivenUp"/>), no window closes by
    /// itself.</summary>
    private static async Task<bool> EveryWindowMayCloseAsync(UnsavedLeave leave)
    {
        bool may = false;
        quitCollects = true;
        try
        {
            while (Windows.FirstOrDefault(w => w.LeaveWaits) is { } next)
            {
                if (next.AnswersUnsaved)
                {
                    next.Activate();
                }
                if (!await next.MayCloseAsync(leave))
                {
                    return false;
                }
            }
            return may = true;
        }
        finally
        {
            if (!may)
            {
                QuitGivenUp();
            }
        }
    }

    /// <summary>A quit or restart that ended with no window closed, however it did: nothing where it went on to
    /// <see cref="Quit"/>, or collected no answers.</summary>
    private static void QuitGivenUp()
    {
        if (quitCollects)
        {
            EveryWindowStaysOpen();
        }
    }

    /// <summary>A quit given up: an answer given for it holds for no later close of any window.</summary>
    private static void EveryWindowStaysOpen()
    {
        // First, so nothing that fails below leaves a window that cannot be closed.
        quitCollects = false;
        foreach (EditorWindow window in Windows.Where(w => w.IsVisible && !w.leaveAsked && !w.closing).ToList())
        {
            window.StaysOpen();
        }
    }

    private static bool AnyLeaveWaits => Windows.Any(w => w.LeaveWaits);

    /// <summary>The system is shutting down, or ending Wayfarer, and waits for no answer: what may be autosaved is saved, whether or not Autosave
    /// is on, and the rest kept to be offered at the next start (<see cref="UnsavedTexts"/>), named in the log. What the person already chose
    /// not to save stays unsaved.</summary>
    private void SaveForShutdown()
    {
        if (UnsavedStillAsApproved())
        {
            unsavedTexts?.ForgetAll();
            foreach (OpenMerge merge in openMerges)
            {
                merge.LetGo(keep: false);
            }
            return;
        }
        foreach (OpenMerge merge in UnfinishedMerges)
        {
            bool isKept = merge.KeepNow();
            IdeErrors.Write($"{merge.Name} was not applied as the system ended {Product.Name}{(isKept ? ". It is kept, and offered as the folder opens again" : string.Empty)}");
        }
        ProjectSession? session = Session;
        foreach (OpenDocument document in documents.Values.Where(d => d.IsModified).ToList())
        {
            // A console's text is kept beside its file, which is written only where that fails, rather than the text lost.
            if (unsavedTexts?.IsConsole(document.Path) == true && KeepUnsavedTextAtShutdown(document))
            {
                continue;
            }
            string? why = null;
            if (!CanAutosave(document, session))
            {
                why = "it is read-only, gone or changed on disk, or in a folder that is not trusted";
            }
            else
            {
                try
                {
                    WriteDocument(document);
                    // Now: the process may end before the queue comes to it, and an older text would be offered over the file.
                    unsavedTexts?.Forget(document.Path);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    why = error.Message;
                }
            }
            if (why is not null)
            {
                bool kept = document.HoldsText && KeepUnsavedTextAtShutdown(document);
                IdeErrors.Write($"{document.Path} was left unsaved as the system ended {Product.Name}: {why}{(kept ? ". Its text is kept, and offered as the folder opens again" : string.Empty)}");
            }
        }
    }
}
