// From Passenger beae68c2 src/Passenger.App/MainWindow.Autosave.cs, MIT (notices/Passenger/LICENSE): saving when
// leaving and when idle, its timer restarted by typing; Wayfarer's own saves (its documents, its trust and its
// final line break) stand in for upstream's Editors; closing over unsaved files asks (EditorWindow.Leaving.cs).
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Passenger.Core;
using Passenger.Text;
using WayfarerWanderer.App.Shell.Settings;
using WayfarerWanderer.App.Shell.Workspace;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App;

/// <summary>Autosave (Settings, Editor, Saving): every changed file saved when the focus leaves the window for
/// another program or for the terminal, and, where Settings ask, once no key or click has come for the idle
/// seconds. Never a file another program changed on disk meanwhile, a read-only file, one no longer on disk, or
/// one in a folder that is not trusted; never Reformat on save, which only Save and Save All run. It saves at
/// once, on the window's thread, through the same path Save uses, and a failure is said in the status bar with
/// the file left modified.</summary>
public sealed partial class EditorWindow
{
    private readonly DispatcherTimer idleSave = new();

    private bool autosaves;

    /// <summary>Whether changed files save without being asked: on in the person's window, off in a window
    /// nobody is at (a headless or screenshot one, which keeps no settings of its own).</summary>
    public bool Autosaves
    {
        get => autosaves;
        set => autosaves = value;
    }

    /// <summary>Autosaves held while the unsaved-changes question stands over files it asks about: no autosave
    /// saves while the person is choosing whether those files are saved at all.</summary>
    private int autosaveHeld;

    /// <summary>Whether autosave waits: while that question stands, and while its answer does, the files it left unsaved
    /// not closed yet.</summary>
    private bool AutosaveHeld => autosaveHeld > 0 || approvedModified is { Count: > 0 };

    private void AddAutosave()
    {
        Autosaves = SettingsKept.IsKept;
        idleSave.Tick += (_, _) => OnIdleSaveElapsed();
        // Leaving saves as the posted check below settles it: going to one of this window's own dialogs or
        // another of its windows does not.
        Deactivated += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (!OwnWindowActive())
            {
                SaveOnLeaving();
            }
        });
        Closed += (_, _) => idleSave.Stop();
        // No key or click in the window for the idle seconds saves, as Settings' row promises: every key and
        // every pointer press restarts the wait, handled or not, wherever in the window it lands.
        AddHandler(KeyDownEvent, (_, _) => RestartIdleSave(), RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(PointerPressedEvent, (_, _) => RestartIdleSave(), RoutingStrategies.Bubble, handledEventsToo: true);
    }

    /// <summary>Leaving saves: called once the posted check has settled that no window of this IDE took the
    /// focus instead, and directly as the terminal takes it (upstream's calls alike).</summary>
    internal void SaveOnLeaving()
    {
        if (Autosaves && SettingsKept.Effective.SaveOnDeactivation)
        {
            Autosave();
        }
    }

    /// <summary>Whether one of this IDE's own windows has the focus (this one, a dialog over it, another window).</summary>
    private bool OwnWindowActive() =>
        IsActive || OwnedWindows.Any(w => w.IsActive)
        || (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop
            && desktop.Windows.Any(w => w.IsActive));

    /// <summary>Restarts the idle save's wait: called as each open file's text changes, on any key or pointer
    /// press in this window, and as Settings change, so the wait is always the setting's seconds from the last
    /// of those.</summary>
    internal void RestartIdleSave()
    {
        idleSave.Stop();
        if (!Autosaves)
        {
            return;
        }
        AppSettings settings = SettingsKept.Effective;
        if (settings.SaveWhenIdle && documents.Values.Any(d => d.IsModified))
        {
            idleSave.Interval = TimeSpan.FromSeconds(Math.Max(1, settings.IdleSeconds));
            idleSave.Start();
        }
    }

    /// <summary>Whether the idle save's timer is running, and the wait it runs on: for a test, which cannot
    /// leave a real wait to a timer.</summary>
    internal bool IdleSaveRunning => idleSave.IsEnabled;
    internal TimeSpan IdleSaveInterval => idleSave.Interval;

    /// <summary>Saves every changed file that may be autosaved, at once on this thread, through the same path
    /// Save uses but without its Reformat on save. One file's failure is said in the status bar, leaves that
    /// file modified, and does not stop the others.</summary>
    internal void Autosave()
    {
        if (!Autosaves || closing || AutosaveHeld)
        {
            return;
        }
        string? failed = null;
        List<(OpenDocument Document, DiskState State)> outside = [];
        bool savedKotlin = false;
        ProjectSession? session = Session;
        foreach (OpenDocument document in documents.Values.Where(d => d.IsModified).ToList())
        {
            if (!Autosaves || closing || AutosaveHeld || Session != session
                || !MayAutosave(document, session) || !documents.Values.Contains(document))
            {
                continue;
            }
            try
            {
                WriteDocument(document);
                saidOutside.Remove(document);
            }
            catch (ChangedOnDiskException changed)
            {
                outside.Add((document, changed.Look.State));
                continue;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                failed ??= $"{document.Name} could not be autosaved: {error.Message}";
                continue;
            }
            if (LanguageClassBridge.Compiles(document.Path) && !document.IsModified)
            {
                savedKotlin = true;
            }
        }
        if (savedKotlin)
        {
            RefreshLanguageClasses(forceCompile: true, saved: true);
        }
        // Said once of each file, not at every idle second.
        List<(string Name, DiskState State)> unsaid = [.. outside.Where(o => saidOutside.Add(o.Document)).Select(o => (o.Document.Name, o.State))];
        if (failed is not null)
        {
            StatusText = failed;
        }
        else if (unsaid.Count > 0)
        {
            StatusText = $"{DiskLook.Said(unsaid)}, so autosave left {(unsaid.Count == 1 ? "it" : "them")} unsaved: Save asks what to do";
        }
    }

    /// <summary>The files autosave has said it left unsaved as something else changed them on disk.</summary>
    private readonly HashSet<OpenDocument> saidOutside = new(ReferenceEqualityComparer.Instance);

    /// <summary>The idle save whose wait has elapsed: the timer's tick, called by a test in its place.</summary>
    internal void OnIdleSaveElapsed()
    {
        idleSave.Stop();
        if (SettingsKept.Effective.SaveWhenIdle)
        {
            Autosave();
        }
    }

    /// <summary>Whether an autosave may write this file: not read-only, still on disk, not in a folder that is
    /// not trusted (by canonical path, so a folder opened through a symbolic link and a file reached by its
    /// real path are still in it), and not changed on disk by another program since it was last saved here.
    /// <paramref name="session"/> is the session the document belongs to, captured as the autosave began.</summary>
    private bool CanAutosave(OpenDocument document, ProjectSession? session) =>
        MayAutosave(document, session) && !ChangedOnDisk(document);

    /// <summary>The same but for the last, which the write itself looks at.</summary>
    private bool MayAutosave(OpenDocument document, ProjectSession? session) =>
        !keptBehind.ContainsKey(document) && !document.IsReadOnly && !FileText.IsReadOnly(document.Path)
        && !(session is { IsTrusted: false } && PathNames.IsUnder(PathNames.Canonical(document.Path), PathNames.Canonical(session.Root)));

    /// <summary>Whether something other than this window changed the file's text on disk since it was last
    /// loaded or saved, or took it away; the same text there (a different encoding, say) is taken as how it is stored now. A
    /// file that cannot be read as text (binary, or a read that fails) counts as changed: an autosave never
    /// replaces what it could not read against the saved text.</summary>
    internal static bool ChangedOnDisk(OpenDocument document)
    {
        DiskLook look = document.LookAtDisk();
        document.TakeStorage(look);
        return look.IsOutside;
    }

    /// <summary>What a save (autosave too) does to a file's end first, as its .editorconfig or Ensure a final
    /// line break on save asks: the break added, or every trailing break and empty line after the last line
    /// gone, as one undo step with the carets carried through it.</summary>
    internal void ApplyFinalLineBreak(OpenDocument document)
    {
        if (document.Text.IsReadOnly)
        {
            return;
        }
        bool? final = document.Conventions.FinalNewline
            ?? (SettingsKept.Effective.EnsureFinalLineBreak ? true : null);
        if (final is null)
        {
            return;
        }
        EditAsSaving(document, final, convertTo: null);
    }

    /// <summary>The breaks the disk's copy of the same text has now (a checkout, a formatter) taken as the document's, as one undo
    /// step: a save of what was typed since leaves them as that made them.</summary>
    private void TakeBreaks(OpenDocument document, FileText disk)
    {
        document.Text.LineEnding = TextDocument.DetectLineEnding(disk.Text);
        EditAsSaving(document, final: null, convertTo: document.Text.LineEnding);
    }

    private void EditAsSaving(OpenDocument document, bool? final, string? convertTo)
    {
        bool shown = EditorShowing(document.Text) is not null;
        var view = EditorTabs.ViewOf(document);
        SelectionSet carets = CaretsIn(document);
        if (TextEditing.Saving(document.Text.Snapshot.ToString(), carets, trimTrailing: false, final, convertTo,
                document.Text.LineEnding) is not { } plan)
        {
            return;
        }
        document.Text.BreakUndoGroup();
        document.Text.Edit(plan.Edits, carets, plan.Selections);
        document.Text.BreakUndoGroup();
        if (!shown)
        {
            EditorTabs.Remember(document, plan.Selections, view.Scroll);
        }
    }
}
