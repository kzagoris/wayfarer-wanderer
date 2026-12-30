using Avalonia.Controls;
using Avalonia.Threading;
using Passenger.Core;
using Passenger.Text;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Editors;
using WayfarerWanderer.App.Shell.State;
using WayfarerWanderer.App.Shell.Vcs;

namespace WayfarerWanderer.App;

/// <summary>The merge windows open: a result begun and not applied is asked about with the unsaved files before anything leaves it, and is kept
/// as typed text is, to be offered over the conflicted file should Wayfarer end without asking.</summary>
public sealed partial class EditorWindow
{
    private readonly List<OpenMerge> openMerges = [];

    /// <summary>A merge window, and its result kept a moment after each change.</summary>
    private sealed class OpenMerge
    {
        private readonly string path;
        private readonly string onDisk;
        private readonly UnsavedTexts? texts;
        private readonly DispatcherTimer pause = new() { Interval = UnsavedPause };

        /// <param name="window">The merge window, not shown yet.</param>
        /// <param name="path">The conflicted file.</param>
        /// <param name="onDisk">What it holds as the merge begins.</param>
        /// <param name="texts">Where the result is kept, this window's alone: an editor may keep a text of the same file. Null keeps none.</param>
        public OpenMerge(MergeWindow window, string path, string onDisk, UnsavedTexts? texts)
        {
            (Window, this.path, this.onDisk, this.texts) = (window, path, onDisk, texts);
            pause.Tick += (_, _) => IdeErrors.Observe(KeepAsync());
            window.View.Result.Document.Changed += (_, _) =>
            {
                // Not begun again while it runs, so that it is kept while typing goes on.
                if (!pause.IsEnabled) pause.Start();
            };
        }

        public MergeWindow Window { get; }

        /// <summary>The file, as the unsaved changes question names it.</summary>
        public string Name => $"{Path.GetFileName(path)} (merge result)";

        public Task KeepAsync()
        {
            pause.Stop();
            if (!Window.HasUnsaved)
            {
                // Undone to where it began, which is not the file's text either.
                return texts?.ForgetAsync(path) ?? Task.CompletedTask;
            }
            TextSnapshot result = Window.View.Result.Document.Snapshot;
            return texts?.KeepAsync(path, () => result.ToString(), onDisk) ?? Task.CompletedTask;
        }

        /// <summary>Keeps it before this returns.</summary>
        public bool KeepNow()
        {
            pause.Stop();
            return texts?.Keep(path, Window.View.ResultText, onDisk) == true;
        }

        public void LetGo(bool keep)
        {
            pause.Stop();
            if (!keep) texts?.Forget(path);
        }
    }

    private IEnumerable<OpenMerge> UnfinishedMerges => openMerges.Where(merge => merge.Window.HasUnsaved);

    /// <summary>Keeps the merge results begun so far now, for a test.</summary>
    internal Task FlushMergesAsync() => Task.WhenAll(openMerges.Select(merge => merge.KeepAsync()));

    /// <summary>Shows the merge window over <paramref name="owner"/> until it closes.</summary>
    private async Task ShowMergeAsync(MergeWindow window, string path, string onDisk, Window owner)
    {
        UnsavedTexts? texts = Session is { } session && unsavedTexts is not null
            ? new UnsavedTexts(session.Root, ProjectState.FolderOf(KeptStateRoot ?? StateStore.DefaultRoot, session.Root)) : null;
        OpenMerge merge = new(window, path, onDisk, texts);
        openMerges.Add(merge);
        window.Closed += (_, _) =>
        {
            openMerges.Remove(merge);
            merge.LetGo(keep: closedForShutdown);
        };
        await window.ShowDialog<bool?>(owner);
    }

    /// <summary>Applies every merge result begun, each asking of what is left in it as its own Apply Changes does: why one was not, else null.</summary>
    private async Task<string?> ApplyMergesAsync()
    {
        foreach (OpenMerge merge in UnfinishedMerges.ToList())
        {
            if (!await merge.Window.ApplyAsync()) return $"{merge.Name} was not saved";
        }
        return null;
    }

    /// <summary>Closes the merge windows of a folder that is left, their results answered about.</summary>
    private void CloseMerges()
    {
        foreach (OpenMerge merge in openMerges.ToList())
        {
            merge.Window.Leave();
        }
    }

    /// <summary>The window that a question about unsaved files stands over: a merge window, or what that asks, is over this one and takes the keys.</summary>
    private Window UnsavedAskedOver()
    {
        Window over = openMerges.LastOrDefault(merge => merge.Window.IsVisible)?.Window ?? (Window)this;
        while (over != this && over.OwnedWindows.LastOrDefault(owned => owned.IsVisible) is { } above) over = above;
        return over;
    }
}
