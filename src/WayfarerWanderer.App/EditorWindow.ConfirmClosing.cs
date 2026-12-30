// After Passenger 8a1df7e4 src/Passenger.App/MainWindow.ConfirmClosing.cs, MIT (notices/Passenger/LICENSE): the question
// and its rules kept, the agents' input and Hot Reload's held programs cut, the system's Quit asked once from here rather
// than from the application.
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Passenger.Core;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Settings;

namespace WayfarerWanderer.App;

/// <summary>Confirm before closing (Settings, System Settings): as chosen, the person is asked before Wayfarer quits (Exit,
/// the system's Quit, the last window's close), once however many windows the quit closes, or before any window closes;
/// Cancel keeps it open, and Don't ask again sets the setting to Never. Unsaved files are asked about after it, whatever the
/// setting (EditorWindow.Leaving.cs). Nothing is asked in a quit already under way, at the
/// system's shutdown or where it asked Wayfarer to end (<see cref="SystemEnd"/>), or in a window that keeps no settings (a headless one's).</summary>
public sealed partial class EditorWindow
{
    /// <summary>What the person's quit is called here, the question's title and answer: Quit on macOS, Exit elsewhere.</summary>
    public static readonly string QuitWord = OperatingSystem.IsMacOS() ? "Quit" : "Exit";

    /// <summary>The answer of the question before a window closes.</summary>
    public const string CloseWord = "Close";

    /// <summary>The window asking whether to quit while it asks.</summary>
    private static EditorWindow? askingQuit;

    /// <summary>Whether the window closes as the person answered a question of its close, or as Wayfarer quits, which asks
    /// nothing more however long its close then takes (its session ending first).</summary>
    private bool closeAnswered;

    private bool askingClose;

    /// <summary>Whether the window closed due to OS shutdown or <see cref="SystemEnd"/>, where unsaved console recovery
    /// drafts are preserved on disk instead of discarded.</summary>
    private bool closedForShutdown;

    /// <summary>Whether the person is asked before Wayfarer quits from this window.</summary>
    internal bool ConfirmsQuit => Confirms(ConfirmClosing.WhenQuitting, ConfirmClosing.EveryWindow);

    private bool Confirms(params ConfirmClosing[] asking) => EditorApplication.State is not null && asking.Contains(SettingsKept.Value.ConfirmBeforeClosing);

    private static IEnumerable<EditorWindow> Windows =>
        WindowsInstead?.Invoke()
        ?? (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop ? desktop.Windows.OfType<EditorWindow>() : []);

    /// <summary>The person's windows in a test, whose headless application has no desktop lifetime to list them; null for
    /// the desktop's.</summary>
    internal static Func<IReadOnlyList<EditorWindow>>? WindowsInstead { get; set; }

    /// <summary>Whether this window is the last of the person's open, whose close quits Wayfarer.</summary>
    private bool IsLastWindow => !Windows.Any(w => w != this && w.IsVisible);

    /// <summary>The question Confirm before closing asks before this close goes on, or null where it asks none: the system's
    /// Quit asks once for every window, the last window's close as a quit, any other's as Every window says.</summary>
    private Task? ConfirmFirst(WindowClosingEventArgs e)
    {
        if (closeAnswered)
        {
            return null;
        }
        if (e.CloseReason == WindowCloseReason.ApplicationShutdown)
        {
            // The system's Quit, never Wayfarer's own shutdown of its lifetime. It closes one window after another, so
            // every window's unsaved files are asked about before the first goes.
            return (!e.IsProgrammatic && ConfirmsQuit) || askingQuit is not null || AnyLeaveWaits ? QuitAskedAsync(this) : null;
        }
        bool last = IsLastWindow;
        return (last ? ConfirmsQuit : Confirms(ConfirmClosing.EveryWindow)) ? CloseConfirmedAsync(quits: last) : null;
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (closing)
        {
            base.OnClosing(e);
            return;
        }
        TakeTyped();
        bool shutdown = SystemEnd.Asked || e.CloseReason == WindowCloseReason.OSShutdown;
        closedForShutdown = shutdown;
        if (shutdown)
        {
            SaveForShutdown();
        }
        else if (AskFirst(e) is { } asking)
        {
            e.Cancel = true;
            IdeErrors.Observe(asking);
            return;
        }
        // Nothing has been let go of until here: what closes with the window now is kept for no leave.
        leaving = false;
        leavesUnsaved = shutdown || AnswersUnsaved;
        base.OnClosing(e);
        leavesUnsaved &= closing || !e.Cancel;
    }

    /// <summary>What is asked before this close goes on, or null for nothing: Confirm before closing's question, then the
    /// unsaved files'. A close asked for again while the latter stands brings it forward, as does any window's while a quit
    /// collects every window's answers.</summary>
    private Task? AskFirst(WindowClosingEventArgs e)
    {
        if (leaveAsked)
        {
            AskingUnsaved?.Activate();
            return Task.CompletedTask;
        }
        if (quitCollects)
        {
            closeAnswered = false;
            StatusText = $"{Product.Name} asks about unsaved files in every window first; this window was not closed";
            BringQuestionForward();
            return Task.CompletedTask;
        }
        return ConfirmFirst(e) ?? (LeaveWaits ? CloseOnceLeftAsync() : null);
    }

    /// <summary>The question a quit stands at, the unsaved files' or Confirm before closing's, brought forward.</summary>
    private static void BringQuestionForward() =>
        (Windows.Select(w => w.AskingUnsaved).FirstOrDefault(d => d is not null)
            ?? (Window?)askingQuit?.OwnedWindows.OfType<ConfirmDialog>().LastOrDefault())?.Activate();

    /// <summary>File, Exit, or the system's Quit where there is something to ask: every window closes once the person
    /// agrees, asked once over the window they were in where Confirm before closing says, then of each window's unsaved
    /// files over it.</summary>
    private static async Task QuitAskedAsync(EditorWindow from)
    {
        if (confirmingRestart || askingQuit is not null)
        {
            BringQuestionForward();
            return;
        }
        EditorWindow over = Windows.FirstOrDefault(w => w.IsActive) ?? from;
        askingQuit = over;
        try
        {
            // Once the close in hand is over, as the system's Quit goes on to close each window, which waits on this.
            await Task.Yield();
            if (over.ConfirmsQuit)
            {
                over.Activate();
                if (!await over.ConfirmedAsync(quits: true))
                {
                    return;
                }
            }
            string quits = OperatingSystem.IsMacOS() ? "quits" : "exits";
            do
            {
                if (!await EveryWindowMayCloseAsync(new UnsavedLeave($"before Wayfarer {quits}", "Wayfarer stays open")))
                {
                    return;
                }
            }
            while (AnyLeaveWaits);
            Quit();
        }
        finally
        {
            askingQuit = null;
            QuitGivenUp();
        }
    }

    /// <summary>Every Wayfarer window closes, each ending its folder's session as its own close does, asking nothing more:
    /// the caller has asked of every window's unsaved files (<see cref="EveryWindowMayCloseAsync"/>). One kept open all the
    /// same asks anew of its next close.</summary>
    internal static void Quit()
    {
        quitCollects = false;
        foreach (EditorWindow window in Windows)
        {
            window.closeAnswered = true;
        }
        // Theirs are among the application's windows, and each would ask again as it is closed by itself.
        foreach (EditorWindow window in Windows.ToList())
        {
            window.CloseMerges();
        }
        IEnumerable<Window> closing = WindowsInstead is { } given ? [.. given()]
            : Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop ? desktop.Windows.ToList() : [];
        foreach (Window window in closing)
        {
            window.Close();
        }
        EveryWindowStaysOpen();
    }

    /// <summary>The window was closed where Confirm before closing asks: it closes once the person agrees, else stays open.</summary>
    private async Task CloseConfirmedAsync(bool quits)
    {
        if (askingClose)
        {
            return;
        }
        askingClose = true;
        bool agreed;
        try
        {
            agreed = await ConfirmedAsync(quits);
        }
        finally
        {
            askingClose = false;
        }
        if (agreed)
        {
            CloseAsAnswered();
        }
    }

    /// <summary>Confirm before closing's question of a quit, or of this window's close, over this window: whether the person
    /// agreed. Don't ask again, ticked as they agree, sets the setting to Never.</summary>
    internal async Task<bool> ConfirmedAsync(bool quits)
    {
        ConfirmDialog asked = ClosingQuestion(quits, Session?.Root);
        bool agreed = await asked.ShowDialog<bool>(this);
        if (agreed && asked.NotAgain)
        {
            SettingsKept.Update(s => s with { ConfirmBeforeClosing = ConfirmClosing.Never });
        }
        return agreed;
    }

    /// <summary>The question of a quit, or of the close of a window on <paramref name="folder"/> (none for the Welcome
    /// screen's).</summary>
    public static ConfirmDialog ClosingQuestion(bool quits, string? folder) => quits
        ? new ConfirmDialog($"{QuitWord} {Product.Name}", $"{Product.Name}'s windows close, and the programs, builds and terminals they run end with them.",
            QuitWord, offersNotAgain: true, lasting: false)
        : new ConfirmDialog("Close Window", folder is null ? "This window closes."
            : $"The window on {Path.GetFileName(Path.TrimEndingDirectorySeparator(folder))} closes, and the programs, builds and terminals it runs end with it.",
            CloseWord, offersNotAgain: true, lasting: false);

    /// <summary>Closes the window as the person answered a question of its close, asking nothing more of Confirm before
    /// closing.</summary>
    private void CloseAsAnswered()
    {
        closeAnswered = true;
        Close();
    }
}
