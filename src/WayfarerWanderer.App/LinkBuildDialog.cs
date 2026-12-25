using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Passenger.Core;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App;

/// <summary>
/// Link Build: a folder, the build found in it or why it is refused, and what linking it means. The folder is looked at once the typing pauses, and only what the newest look found can be
/// linked. It closes with what was found, or with null, and links nothing itself.
/// </summary>
internal sealed class LinkBuildDialog : IdeWindow
{
    private readonly string root;
    private readonly Func<string, CancellationToken, Task<LinkCandidate>> look;
    private CancellationTokenSource? looking;
    private readonly LinkCandidate? changed;
    private LinkCandidate? found;
    private bool isClosed;

    /// <param name="root">The opened folder, which a path typed is taken from.</param>
    /// <param name="look">What linking a folder would come to (<see cref="LinkedBuildsState.LookAsync"/>).</param>
    /// <param name="changed">What was shown before, where another build was there as it was to be linked: that folder is looked at again, and it is said.</param>
    public LinkBuildDialog(string root, Func<string, CancellationToken, Task<LinkCandidate>> look, LinkCandidate? changed = null)
    {
        this.changed = changed;
        this.root = root;
        this.look = look;
        AskFolder = AskFolderAsync;
        Found = MutedText.Wrapped(string.Empty);
        AutomationProperties.SetLiveSetting(Found, AutomationLiveSetting.Polite);
        Link = DialogFooter.Default("Link");
        Link.IsEnabled = false;
        Link.Click += (_, _) =>
        {
            if (found is null) return;
            Chosen = found;
            Close(found);
        };
        // Not TextChanged, which is told a moment later: Enter in between would link what was found before.
        Folder.PropertyChanged += (_, change) =>
        {
            if (change.Property == TextBox.TextProperty) UnawaitedWork.Observe(LookSoonAsync());
        };
        FormRows.Scope(this);
        string name = Path.GetFileName(Path.TrimEndingDirectorySeparator(root));
        DialogFooter.Question(this, "Link Build",
        [
            FormRows.Of("Folder", BrowseRow.Of(Folder, PickAsync)),
            Found,
            DialogFooter.Paragraph($"Its build scripts run when it is imported, with the trust you gave {(name.Length > 0 ? name : root)}. Nothing in either folder is changed."),
        ], DialogFooter.Of(Link, DialogFooter.Cancel(() => Close(null))));
        FirstKeys = Folder;
        Closed += (_, _) =>
        {
            isClosed = true;
            StopLooking();
        };
        if (changed?.Path is { } again) Folder.Text = again;
    }

    /// <summary>How long the typing pauses before the folder is looked at.</summary>
    internal TimeSpan Pause { get; init; } = TimeSpan.FromMilliseconds(300);

    internal TextBox Folder { get; } = new();

    /// <summary>The build found, or why the folder is refused.</summary>
    internal TextBlock Found { get; }

    internal Button Link { get; }

    /// <summary>The build to link, once Link was pressed.</summary>
    internal LinkCandidate? Chosen { get; private set; }

    private void StopLooking()
    {
        looking?.Cancel();
        looking?.Dispose();
        looking = null;
    }

    private void Say(string words, bool isProblem)
    {
        Found.Text = words;
        Found.Classes.Set(StyleClasses.Muted, !isProblem);
        if (isProblem) Found.Bind(TextBlock.ForegroundProperty, Found.GetResourceObservable(TokenKeys.Error));
        else Found.ClearValue(TextBlock.ForegroundProperty);
    }

    private async Task LookSoonAsync()
    {
        // What was found before is of another folder.
        StopLooking();
        found = null;
        Link.IsEnabled = false;
        Say(string.Empty, isProblem: false);
        string typed = Folder.Text?.Trim() ?? string.Empty;
        if (typed.Length == 0) return;
        CancellationTokenSource mine = looking = new();
        CancellationToken stop = mine.Token;
        LinkCandidate candidate;
        try
        {
            if (Pause > TimeSpan.Zero) await Task.Delay(Pause, stop);
            candidate = await look(Path.GetFullPath(typed, root), stop);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (ObjectDisposedException)
        {
            candidate = new(null, null, null, "The folder was closed.");
        }
        catch (Exception refused) when (refused is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            candidate = new(null, null, null, "This folder cannot be read.");
        }
        // A look does not always heed its token.
        if (looking != mine) return;
        string anew = changed is not null && typed == changed.Path ? LinkCandidate.Changed + ". " : string.Empty;
        if (candidate.WhyNot is { } whyNot)
        {
            Say(anew + whyNot, isProblem: true);
            return;
        }
        found = candidate;
        string tool = candidate.System switch { JvmBuildSystem.Maven => "Maven", JvmBuildSystem.Gradle => "Gradle", _ => "IntelliJ" };
        Say($"{anew}{tool} build: {candidate.Path}/{candidate.EntryFile}", isProblem: false);
        Link.IsEnabled = true;
    }

    /// <summary>Asks for the folder with the system's dialog, by its path; null for none. A test sets another.</summary>
    internal Func<Task<string?>> AskFolder { get; set; }

    private async Task PickAsync()
    {
        // The system's dialog may outlive this one.
        if (await AskFolder() is { } path && !isClosed) Folder.Text = PathNames.IsUnder(path, root) ? Path.GetRelativePath(root, path).Replace('\\', '/') : path;
    }

    private async Task<string?> AskFolderAsync()
    {
        IStorageFolder? start = await StorageProvider.TryGetFolderFromPathAsync(root);
        if (isClosed) return null;
        IReadOnlyList<IStorageFolder> folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Link Build",
            SuggestedStartLocation = start,
        });
        return folders is [var picked, ..] ? picked.TryGetLocalPath() : null;
    }
}
