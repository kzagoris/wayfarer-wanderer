// From Passenger 914d39e52 src/Passenger.App/MainWindow.WhatsNew.cs, MIT (notices/Passenger/LICENSE): English literals;
// the notes in a window of their own (Wayfarer's tabs are files'), those of a version the build does not carry asked of
// Wayfarer's GitHub releases; shown once by itself after an update (ShowWhatsNewOnce).
using Avalonia.Controls;
using Avalonia.Input;
using Passenger.Core;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Previews;
using WayfarerWanderer.App.Updates;

namespace WayfarerWanderer.App;

/// <summary>What's New: the running version's release notes, carried beside the app (<see cref="ReleaseNotes"/>) or, where
/// the build carries none of its version, read from its release on Wayfarer's GitHub releases, with a patch release's minor
/// version's earlier notes beneath, rendered in a window of their own. Help › What's New and Find Action show them.</summary>
public sealed partial class EditorWindow
{
    /// <summary>The notes the window shows: this build's, by the version it is, unless others are given (a test's).</summary>
    public ReleaseNotes Notes { get; set; } = ReleaseNotes.Carried;

    /// <summary>Where notes the build does not carry are asked for: Wayfarer's GitHub releases, unless another is given.</summary>
    public ReleaseFeed NotesFeed { get; set; } = ReleaseFeed.Default;

    /// <summary>Reads the notes of a version the build does not carry: its release's on the feed, unless a test stands in.</summary>
    public Func<string, Task<(string? Notes, string? Why)>> FetchNotes { get; set; } = null!;

    /// <summary>What's New under way (its notes being read), which a second ask joins rather than opening another window.</summary>
    private Task<string?>? showingWhatsNew;

    /// <summary>Whether the notes were shown once by itself already in this process, so a second window opening
    /// beside the first does not show them again.</summary>
    private static int whatsNewShownOnce;

    /// <summary>The What's New window while it is open.</summary>
    public WhatsNewWindow? WhatsNewShown => OwnedWindows.OfType<WhatsNewWindow>().FirstOrDefault();

    private void AddWhatsNew()
    {
        FetchNotes = version => Releases.NotesAsync(NotesFeed, version, CancellationToken.None);
        Actions.Registry.Add(new IdeAction(AppActions.WhatsNew, "What's New", "Help", _ => IdeErrors.Observe(ShowWhatsNewAsync()))
        {
            Words = ["Release Notes"],
        });
    }

    /// <summary>The person's window as it starts (never a headless or agent's window, which keeps no state): the notes
    /// of the version it is, once, when the state it keeps says an older Wayfarer ran here, its record of the notes
    /// shown older or missing from an older Wayfarer's state, recorded as shown then. A fresh state records this
    /// version and shows nothing: the first start's question greets a first start.</summary>
    public void ShowWhatsNewOnce()
    {
        if (EditorApplication.State is not { } state)
        {
            return;
        }
        if (Interlocked.Exchange(ref whatsNewShownOnce, 1) != 0)
        {
            return;
        }
        WayfarerWanderer.App.Shell.State.UpdatesState kept = state.Updates.Value;
        if (kept.NotesShown is { } shown)
        {
            if (VersionOrder.Instance.Compare(Notes.Version, shown) <= 0)
            {
                return;
            }
        }
        else if (!state.UsedBefore)
        {
            state.Updates.Set(kept with { NotesShown = Notes.Version });
            IdeErrors.Write($"What's New: a fresh state, which begins on Wayfarer {Notes.Version} with no notes shown");
            return;
        }
        IdeErrors.Observe(ShowWhatsNewOnceAsync(state, kept));
    }

    private async Task ShowWhatsNewOnceAsync(WayfarerWanderer.App.Shell.State.StateStore state,
        WayfarerWanderer.App.Shell.State.UpdatesState kept)
    {
        if (await ShowWhatsNewAsync() is null)
        {
            state.Updates.Set(kept with { NotesShown = Notes.Version });
            IdeErrors.Write($"What's New: Wayfarer {Notes.Version}'s notes shown, after {kept.NotesShown ?? "an older Wayfarer"}");
        }
    }

    /// <summary>The notes in their window, open or opened now; null once shown, else why not, which the status bar says too.</summary>
    public Task<string?> ShowWhatsNewAsync()
    {
        if (showingWhatsNew is { IsCompleted: false } under)
        {
            return under;
        }
        showingWhatsNew = ShowWhatsNewNowAsync();
        return showingWhatsNew;
    }

    private async Task<string?> ShowWhatsNewNowAsync()
    {
        if (WhatsNewShown is { } open)
        {
            open.Activate();
            return null;
        }
        string? text = Notes.Read();
        if (text is null)
        {
            StatusText = $"Reading the notes of version {Notes.Version} from its release…";
            (string? fetched, string? why) = await FetchNotes(Notes.Version);
            if (fetched is null)
            {
                string none = $"No release notes of version {Notes.Version}: this build carries none, and {why}.";
                StatusText = none;
                return none;
            }
            text = fetched;
        }
        StatusText = null;
        if (WhatsNewShown is { } openMeanwhile)
        {
            openMeanwhile.Activate();
            return null;
        }
        WhatsNewWindow window = new(new ReleaseNotesView(Notes, text, link => IdeErrors.Observe(Launcher.LaunchUriAsync(link))));
        window.Show(this);
        return null;
    }
}

/// <summary>What's New's window: the notes' page (<see cref="ReleaseNotesView"/>), Escape closing it.</summary>
public sealed class WhatsNewWindow : IdeWindow
{
    public WhatsNewWindow(ReleaseNotesView notes)
    {
        ArgumentNullException.ThrowIfNull(notes);
        Notes = notes;
        Title = notes.Title;
        Width = 820;
        Height = 760;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Content = notes;
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                Close();
                e.Handled = true;
            }
        };
    }

    /// <summary>The notes shown.</summary>
    public ReleaseNotesView Notes { get; }
}
