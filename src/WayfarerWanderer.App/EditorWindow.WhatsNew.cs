// From Passenger 914d39e52 src/Passenger.App/MainWindow.WhatsNew.cs, MIT (notices/Passenger/LICENSE): English literals;
// rendered in an editor tab of its own (in place of the text editor, read-only), those of a version the build does not
// carry asked of Wayfarer's GitHub releases; shown once by itself after an update (ShowWhatsNewOnce), staying in front
// of the folder opened at startup.
using System.Text;
using Avalonia.Controls;
using Avalonia.Input;
using Passenger.Core;
using Passenger.Text;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Editors;
using WayfarerWanderer.App.Shell.Previews;
using WayfarerWanderer.App.Shell.State;
using WayfarerWanderer.App.Shell.Workspace;
using WayfarerWanderer.App.Updates;

namespace WayfarerWanderer.App;

/// <summary>What's New: the running version's release notes, carried beside the app (<see cref="ReleaseNotes"/>) or, where
/// the build carries none of its version, read from its release on Wayfarer's GitHub releases, with a patch release's minor
/// version's earlier notes beneath, rendered in an editor tab of their own. The person's window shows them once after an
/// update, in front of the folder it opens; Help › What's New, About's What's new link, and Find Action show them whenever
/// asked.</summary>
public sealed partial class EditorWindow
{
    private readonly ContentControl releaseNotesHost = new() { IsVisible = false };

    /// <summary>The document whose release notes view is currently hosted in <see cref="releaseNotesHost"/>.</summary>
    private OpenDocument? hostedReleaseNotes;

    /// <summary>The notes the window shows: this build's, by the version it is, unless others are given (a test's), whose
    /// folder's files are then shown as notes (<see cref="ReleaseNotes.Give"/>).</summary>
    public ReleaseNotes Notes
    {
        get;
        set
        {
            field = value;
            ReleaseNotes.Give(value.Folder);
        }
    } = ReleaseNotes.Carried;

    /// <summary>Where notes the build does not carry are asked for: Wayfarer's GitHub releases, unless another is given.</summary>
    public ReleaseFeed NotesFeed { get; set; } = ReleaseFeed.Default;

    /// <summary>Reads the notes of a version the build does not carry: its release's on the feed, unless a test stands in.</summary>
    public Func<string, Task<(string? Notes, string? Why)>> FetchNotes { get; set; } = null!;

    /// <summary>What a link in What's New opens: the system's browser, unless a test listens instead.</summary>
    public Action<Uri>? ReleaseNotesBrowse { get; set; }

    /// <summary>What's New under way (its notes being read), which a second ask joins rather than fetching twice.</summary>
    private Task<string?>? showingWhatsNew;

    /// <summary>The rendered What's New page while its tab is shown, else null.</summary>
    public ReleaseNotesView? WhatsNewShown => releaseNotesHost.IsVisible ? releaseNotesHost.Content as ReleaseNotesView : null;

    private void AddWhatsNew()
    {
        FetchNotes = version => Releases.NotesAsync(NotesFeed, version, CancellationToken.None);
        Actions.Registry.Add(new IdeAction(AppActions.WhatsNew, "What's New", "Help", _ => IdeErrors.Observe(ShowWhatsNewAsync()))
        {
            Words = ["Release Notes"],
        });
    }

    private void BrowseReleaseNotes(Uri link)
    {
        if (ReleaseNotesBrowse is { } listening)
        {
            listening(link);
            return;
        }
        IdeErrors.Observe(Launcher.LaunchUriAsync(link));
    }

    /// <summary>Creates a rendered <see cref="ReleaseNotesView"/> for a release notes document, reading its carried file or
    /// falling back to the document's text when the notes were fetched from a release.</summary>
    private ReleaseNotesView CreateReleaseNotesView(OpenDocument document)
    {
        string version = ReleaseNotes.VersionOf(document.Path) ?? OwnVersion.Shown;
        ReleaseNotes notes = new(Path.GetDirectoryName(document.Path) ?? ReleaseNotes.CarriedFolder, version);
        string text = notes.Read() ?? document.Text.Snapshot.ToString();
        return new ReleaseNotesView(notes, text, BrowseReleaseNotes);
    }

    /// <summary>Shows a release notes document rendered in the editor's place, hiding the text editor.</summary>
    private void ShowReleaseNotes(OpenDocument document)
    {
        Editor.IsVisible = false;
        Editor.Document = new TextDocument();
        Editor.Highlighter = null;
        if (hostedReleaseNotes != document || releaseNotesHost.Content is not ReleaseNotesView)
        {
            releaseNotesHost.Content = CreateReleaseNotesView(document);
            hostedReleaseNotes = document;
        }
        releaseNotesHost.IsVisible = true;
    }

    /// <summary>Hides any release notes page in the editor's place.</summary>
    private void HideReleaseNotes()
    {
        releaseNotesHost.IsVisible = false;
        releaseNotesHost.Content = null;
        hostedReleaseNotes = null;
    }

    /// <summary>Gives focus to what shows the active tab: the rendered release notes page when one is shown, else the editor.</summary>
    private bool FocusEditor(NavigationMethod method = NavigationMethod.Unspecified) =>
        WhatsNewShown is { } notes ? notes.Focus(method) : Editor.IsVisible && Editor.Focus(method);

    /// <summary>The person's window as it starts (never a headless or agent's window, which keeps no state): the notes
    /// of the version it is, once, when the state it keeps says an older Wayfarer ran here, its record of the notes
    /// shown older or missing from an older Wayfarer's state, recorded as shown then. A fresh state records this
    /// version and shows nothing: the first start's question greets a first start.</summary>
    public void ShowWhatsNewOnce(StateStore? store = null)
    {
        StateStore? state = store ?? EditorApplication.State;
        if (state is null)
        {
            return;
        }
        UpdatesState kept = state.Updates.Value;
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
        if (Notes.Exists)
        {
            if (ShowWhatsNew() is null)
            {
                state.Updates.Set(kept with { NotesShown = Notes.Version });
                IdeErrors.Write($"What's New: Wayfarer {Notes.Version}'s notes shown, after {kept.NotesShown ?? "an older Wayfarer"}");
            }
            return;
        }
        IdeErrors.Observe(ShowWhatsNewOnceAsync(state, kept));
    }

    private async Task ShowWhatsNewOnceAsync(StateStore state, UpdatesState kept)
    {
        if (await ShowWhatsNewAsync(automatic: true) is null)
        {
            state.Updates.Set(kept with { NotesShown = Notes.Version });
            IdeErrors.Write($"What's New: Wayfarer {Notes.Version}'s notes shown, after {kept.NotesShown ?? "an older Wayfarer"}");
        }
        else
        {
            IdeErrors.Write($"What's New: Wayfarer {Notes.Version} carries no release notes to show after {kept.NotesShown ?? "an older Wayfarer"}");
        }
    }

    /// <summary>Opens the carried release notes synchronously in their tab; null once shown, else why not.</summary>
    public string? ShowWhatsNew()
    {
        if (!Notes.Exists)
        {
            return $"Wayfarer Wanderer {Notes.Version} carries no release notes";
        }
        OpenWhatsNewTab(Path.GetFullPath(Notes.File), fetchedText: null);
        return null;
    }

    /// <summary>The notes in their tab, open or opened now; null once shown, else why not, which the status bar says too
    /// unless asked automatically at startup.</summary>
    public Task<string?> ShowWhatsNewAsync() => ShowWhatsNewAsync(automatic: false);

    private Task<string?> ShowWhatsNewAsync(bool automatic)
    {
        if (Notes.Exists)
        {
            return Task.FromResult(ShowWhatsNew());
        }
        string fullPath = Path.GetFullPath(Notes.File);
        if (documents.ContainsKey(fullPath))
        {
            OpenWhatsNewTab(fullPath, fetchedText: null);
            return Task.FromResult<string?>(null);
        }
        if (showingWhatsNew is { IsCompleted: false } under)
        {
            return under;
        }
        showingWhatsNew = ShowWhatsNewFetchedAsync(fullPath, automatic);
        return showingWhatsNew;
    }

    private async Task<string?> ShowWhatsNewFetchedAsync(string fullPath, bool automatic)
    {
        if (!automatic)
        {
            StatusText = $"Reading the notes of version {Notes.Version} from its release…";
        }
        (string? fetched, string? why) = await FetchNotes(Notes.Version);
        if (fetched is null)
        {
            string none = $"No release notes of version {Notes.Version}: this build carries none, and {why}.";
            if (!automatic)
            {
                StatusText = none;
            }
            return none;
        }
        if (!automatic)
        {
            StatusText = null;
        }
        OpenWhatsNewTab(fullPath, fetched);
        return null;
    }

    private void OpenWhatsNewTab(string fullPath, string? fetchedText)
    {
        if (documents.TryGetValue(fullPath, out OpenDocument? existing))
        {
            if (splits.Groups.FirstOrDefault(g => g.Tabs.Has(existing)) is { } group && group != splits.Active)
            {
                WorkIn(group);
            }
        }
        else if (fetchedText is not null)
        {
            FileText file = new(fetchedText, new UTF8Encoding(false), false);
            OpenDocument fetched = new(fullPath, new TextDocument(fetchedText), file);
            documents[fullPath] = fetched;
            FileOpened(fetched);
        }
        OpenSource(fullPath);
        FocusEditor();
    }
}
