using System.Text.Json;
using Avalonia.Threading;
using Passenger.Core;
using Passenger.Text;
using WayfarerWanderer.App.Refactoring;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Explorer;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App;

/// <summary>The refactorings that ask their options in a dialog: Change Signature, Move, Safe Delete, Extract Interface, Pull Members Up and Push Members Down, of Java alone. The Java
/// language server's own refactorings work out what each changes (<see cref="JavaRefactorings"/>), checked to compile; the person sees every file before and after, and it is applied as
/// a rename is: one step of Undo, over the texts as the editors have them, and refused where a file, the model or the folder changed since.</summary>
public sealed partial class EditorWindow
{
    /// <summary>Each refactoring with a dialog: its action, its title, the server's name of it, and other words to find it by.</summary>
    private static readonly (string Id, string Title, string Kind, string[] Words)[] DialogRefactorings =
    [
        (AppActions.ChangeSignature, "Change Signature…", JavaRefactorings.ChangeSignature, ["Add Parameter", "Remove Parameter", "Reorder Parameters", "Return Type"]),
        (AppActions.Move, "Move…", JavaRefactorings.Move, ["Move Class", "Move Package", "Move Members", "Move Method"]),
        (AppActions.SafeDelete, "Safe Delete…", JavaRefactorings.SafeDelete, ["Delete Class", "Delete Method", "Remove Unused"]),
        (AppActions.ExtractInterface, "Extract Interface…", JavaRefactorings.ExtractInterface, ["New Interface From Class"]),
        (AppActions.PullMembersUp, "Pull Members Up…", JavaRefactorings.PullMembersUp, ["Move to Superclass", "Superclass", "Pull Up"]),
        (AppActions.PushMembersDown, "Push Members Down…", JavaRefactorings.PushMembersDown, ["Move to Subclass", "Subclasses", "Push Down"]),
    ];

    /// <summary>The refactoring's dialog open now, or null: for tests.</summary>
    internal RefactoringDialog? RefactoringDialogShown { get; private set; }

    /// <summary>Called as a refactoring's changes are looked over off the window's thread: a seam for tests.</summary>
    internal Action? RefactoringPlanning { get; set; }

    private void AddDialogRefactorings()
    {
        foreach ((string id, string title, string kind, string[] words) in DialogRefactorings)
        {
            Actions.Registry.Add(new IdeAction(id, title, "Refactor", context => IdeErrors.Observe(RunDialogRefactoringAsync(kind, context)))
            {
                WhyNot = context => DialogRefactoringWhyNot(title.TrimEnd('…'), kind, context),
                Words = words,
            });
        }
    }

    /// <summary>What a refactoring acts on: a Java file with the place in it, or the file or folder itself (-1) chosen in the Explorer, where it takes one.</summary>
    private (string Path, int Offset)? RefactoredAt(string kind, ActionContext? context)
    {
        if (context is not null && InExplorer(context))
        {
            return Explorer.Selected is { Path: { } chosen } row
                && (kind == JavaRefactorings.Move && row.Kind == NodeKind.Folder || kind is JavaRefactorings.Move or JavaRefactorings.SafeDelete && Language(chosen) == "java")
                ? (chosen, -1) : null;
        }
        return SourcePath is { } path && Editor.IsVisible ? (path, Editor.Selections.Primary.Caret) : null;
    }

    private string? DialogRefactoringWhyNot(string label, string kind, ActionContext context)
    {
        if (RefactoredAt(kind, context) is not { } at)
        {
            return !InExplorer(context) ? Refusals.NoFile
                : kind == JavaRefactorings.Move ? "Move works on a Java file or a package's folder" : $"{label} works on a Java file";
        }
        bool folder = at.Offset < 0 && Language(at.Path) is null;
        if (!folder && Language(at.Path) is var language and not "java")
        {
            return language is null ? $"{label} works on Java files" : $"{label} works on Java files: the Kotlin language server has no such refactoring";
        }
        if (folder ? !ExplorerServerAvailable() : !SemanticAvailable(at.Path))
        {
            return $"{label} needs a running Java language server: trust the folder and let its project be read";
        }
        if (WhyNotWholeAt(at.Path) is { } older)
        {
            return older;
        }
        return at.Offset >= 0 && Editor.Document.IsReadOnly ? $"{Path.GetFileName(at.Path)} is read-only" : null;
    }

    /// <summary>Asks the server what the refactoring would be of, opens its dialog, and says what became of it.</summary>
    internal async Task RunDialogRefactoringAsync(string kind, ActionContext? context = null)
    {
        string label = DialogRefactorings.Single(each => each.Kind == kind).Title.TrimEnd('…');
        if (RefactoringDialogShown is not null)
        {
            return;
        }
        if (RefactoredAt(kind, context) is not { } place)
        {
            StatusText = Refusals.NoFile;
            return;
        }
        (string path, int offset) = place;
        // A folder is asked of the server that reads what is in it.
        string file = Language(path) is null ? Path.Combine(path, "package-info.java") : path;
        JavaRefactoringRequest at = new(kind, new Uri(path).AbsoluteUri, offset);
        CancellationToken lifetime = semanticLifetime.Token;
        TextSnapshot? asked = offset < 0 ? null : Editor.Document.Snapshot;
        RefactoringDialog dialog;
        try
        {
            StatusText = $"{label}: asking the Java language server…";
            (JvmLanguageClient java, JvmAnswerMark mark) = await JavaForRefactoringAsync(file, lifetime);
            JavaRefactoringSubject subject = await JavaRefactorings.DescribeAsync(java, at, mark, lifetime);
            if (lifetime.IsCancellationRequested || asked is not null && (SourcePath != path || !ReferenceEquals(Editor.Document.Snapshot, asked)))
            {
                StatusText = $"{label}: the file changed meanwhile";
                return;
            }
            if (subject.Problem is { } problem)
            {
                StatusText = $"{label}: {problem}";
                return;
            }
            RefactoringWork work = new((request, cancel) => PrepareRefactoringAsync(request, subject, file, lifetime, cancel),
                (looked, request, cancel) => MakeRefactoringAsync(looked, given => PrepareRefactoringAsync(request, subject, file, lifetime, given), cancel));
            switch (kind)
            {
                case JavaRefactorings.ChangeSignature:
                    dialog = new ChangeSignatureDialog(subject, at, work);
                    break;
                case JavaRefactorings.Move:
                    dialog = new MoveDialog(subject, at, work);
                    break;
                case JavaRefactorings.ExtractInterface:
                    dialog = new ExtractInterfaceDialog(subject, at, work);
                    break;
                case JavaRefactorings.PullMembersUp:
                    dialog = MembersMoveDialog.PullUp(subject, at, work);
                    break;
                case JavaRefactorings.PushMembersDown:
                    dialog = MembersMoveDialog.PushDown(subject, at, work);
                    break;
                default:
                    (PreparedRefactoring? prepared, string? whyNot) = await PrepareRefactoringAsync(at with { Id = subject.Id }, subject, file, lifetime, CancellationToken.None);
                    if (prepared is null)
                    {
                        StatusText = $"{label}: {whyNot}";
                        return;
                    }
                    dialog = new SafeDeleteDialog(subject, at with { Id = subject.Id }, prepared, work);
                    break;
            }
        }
        catch (Exception error) when (error is OperationCanceledException or IOException or InvalidOperationException or JsonException or TimeoutException or InvalidDataException)
        {
            StatusText = error is OperationCanceledException ? $"{label} cancelled" : NotYet(error) ?? $"{label} is not available here: {error.Message}";
            return;
        }
        StatusText = string.Empty;
        // Another folder opened, or the servers started again: what it shows is of what is gone.
        using CancellationTokenRegistration left = lifetime.Register(() => Dispatcher.UIThread.Post(() => dialog.Close(false)));
        RefactoringDialogShown = dialog;
        try
        {
            if (await dialog.ShowDialog<bool>(this))
            {
                StatusText = $"{dialog.Preview?.Prepared.Title ?? label}: done";
            }
        }
        finally
        {
            RefactoringDialogShown = null;
        }
        Editor.Focus();
    }

    /// <summary>The Java server with every open source as it reads now, and what its answers are of.</summary>
    private async Task<(JvmLanguageClient Java, JvmAnswerMark Mark)> JavaForRefactoringAsync(string file, CancellationToken cancel)
    {
        JvmLanguageClient java = await LanguageClientAsync(file, cancel);
        return (java, await java.MarkAsync(isNewest: true, cancel));
    }

    /// <summary>Has the changes worked out, and looks them over: that every file is as the server had it, inside the folder and not generated, and what else says the names that change.</summary>
    private async Task<(PreparedRefactoring? Prepared, string? WhyNot)> PrepareRefactoringAsync(JavaRefactoringRequest asked, JavaRefactoringSubject subject, string file, CancellationToken lifetime, CancellationToken given)
    {
        UiThread.Check();
        using CancellationTokenSource either = CancellationTokenSource.CreateLinkedTokenSource(lifetime, given);
        CancellationToken cancel = either.Token;
        long generation = WorkspaceGeneration;
        ProjectSession? session = Session;
        WorkspaceSnapshot? model = ModelAt(file);
        string root = WorkspaceRootFor(file);
        try
        {
            if (WhyNotWholeAt(file) is { } older)
            {
                return (null, older);
            }
            (JvmLanguageClient java, JvmAnswerMark mark) = await JavaForRefactoringAsync(file, cancel);
            JavaRefactoringResult made = await JavaRefactorings.ChangeAsync(java, asked, mark, cancel);
            if (made.Refused is { } refused)
            {
                return (null, refused);
            }
            if (!StillInFolder(session, generation) || !ReferenceEquals(ModelAt(file), model))
            {
                return (null, "The project was read again meanwhile: ask for it again");
            }
            FilesNow files = FilesAsTheyStand();
            Dictionary<string, string> open = documents.ToDictionary(pair => pair.Key, pair => pair.Value.Document.Snapshot.ToString(), PathNames.Comparer);
            return await Task.Run(() => Planned(made, mark, files, open), cancel);
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or JsonException or TimeoutException or InvalidDataException)
        {
            return (null, NotYet(error) ?? error.Message);
        }

        (PreparedRefactoring?, string?) Planned(JavaRefactoringResult made, JvmAnswerMark mark, FilesNow files, Dictionary<string, string> open)
        {
            RefactoringPlanning?.Invoke();
            (JsonElement? edit, string? whyNot) = RefactoredFiles.EditOf(made.Files ?? [], path => files.TextOf(path)?.ToString(), cancel);
            if (edit is not { } changes)
            {
                return (null, whyNot);
            }
            if (!WorkspaceEditPlanner.TryPlan(changes, root, files.TextOf, files.StoredOf, files.VersionOf, out WorkspaceEditPlan? plan, out string? failure) || plan is null)
            {
                return (null, failure ?? "The change was not understood.");
            }
            string Place(string path) => PathNames.IsUnder(path, root) ? PathNames.Route(path, root) : path;
            List<RefactoredFileShown> shown = [];
            foreach (JavaRefactoredFile one in made.Files!)
            {
                cancel.ThrowIfCancellationRequested();
                string path = PathNames.Canonical(ServerAddress.PathOf(one.Uri)!);
                if (model is not null && JvmFileOwners.Of(model, path).All.Any(owner => owner.Kind == JvmSourceKind.Generated))
                {
                    return (null, $"{Place(path)} would change, and it is generated: what writes it would write it again as it was");
                }
                string before = one.Created ? string.Empty : files.TextOf(path)?.ToString() ?? string.Empty;
                string? to = one.To is { } moved ? ServerAddress.PathOf(moved) : null;
                if ((one.Deleted || to is not null) && LinkOnTheWay(ServerAddress.PathOf(one.Uri)!, root) is { } link)
                {
                    return (null, $"{Path.GetFileName(link)} is a link to another place: moving or deleting what is there would change that place");
                }
                shown.Add(new(to ?? path, to is null ? Place(path) : $"{Place(path)} → {Place(to)}", one.Created ? "New" : one.Deleted ? "Deleted" : to is not null ? "Moved" : "Changed",
                    before, one.Deleted ? string.Empty : one.Text ?? before) { From = path });
            }
            string At(string path, int line) => line > 0 ? $"{Place(path)}:{line}" : Place(path);
            List<RefactoringNote> notes = [.. (made.Problems ?? []).Select(problem => new RefactoringNote(problem.Text, problem.Path is { } where ? At(where, problem.Line) : null, problem.Severity != "info"))];
            foreach (JavaUsage usage in made.Usages ?? [])
            {
                notes.Add(new(usage.Kind switch { "comment" => "In a comment: ", "unsure" => "Perhaps a use: ", _ => string.Empty } + usage.Text, At(usage.Path, usage.Line), usage.Kind != "comment"));
            }
            ChangedNames names = NamesChanged(asked, subject);
            (IReadOnlyList<Mention> found, bool whole) = names.IsEmpty ? ([], true) : RefactoringMentions.Find(root, names, open, cancel);
            notes.AddRange(found.Select(mention => new RefactoringNote($"Not changed: {mention.Text}", At(mention.Path, mention.Line), true)));
            if (!whole)
            {
                notes.Add(new(found.Count >= RefactoringMentions.Most ? "There are more such places than are listed" : "Not every file could be looked at for other uses", null, true));
            }
            int uses = made.Usages?.Count ?? 0, places = uses + found.Count;
            string? agree = places == 0 && whole ? null
                : asked.Kind == JavaRefactorings.SafeDelete ? places == 0 ? "Delete it, though not every file could be looked at" : $"Delete it anyway, though {Plural.Of(places, "place")} above still {(places == 1 ? "names" : "name")} it"
                : "I have looked at the places above in Kotlin, FXML and other files, which this does not change";
            return (new PreparedRefactoring
            {
                Title = made.Title ?? subject.Text ?? string.Empty,
                Files = shown,
                Notes = notes,
                Agree = agree,
                Plan = plan,
                Root = root,
                ContextPath = file,
                Model = model,
                Session = session,
                Generation = generation,
                Mark = mark,
            }, null);
        }
    }

    /// <summary>The link that a file under <paramref name="root"/> is or is reached by, below the root; null where there is none. A file moved or deleted by its real place would be taken from where
    /// the link leads.</summary>
    private static string? LinkOnTheWay(string path, string root)
    {
        for (string? at = path; at is not null && !PathNames.Same(PathNames.Canonical(at), root); at = Path.GetDirectoryName(at))
        {
            if (new FileInfo(at).LinkTarget is not null)
            {
                return at;
            }
        }
        return null;
    }

    /// <summary>Makes a refactoring that was looked at, where it is worked out again the same: a use written since, in a file that this does not change, is as good a reason to look again as a
    /// change of one that it does. What it comes to now is given back to be looked at otherwise.</summary>
    private async Task<(PreparedRefactoring? Changed, string? WhyNot)> MakeRefactoringAsync(PreparedRefactoring looked, Func<CancellationToken, Task<(PreparedRefactoring? Prepared, string? WhyNot)>> again, CancellationToken cancel)
    {
        UiThread.Check();
        // Said first where it is known without asking: which file it is.
        if (WhyNotMade(looked) is { } known)
        {
            return (null, known);
        }
        (PreparedRefactoring? now, string? whyNot) = await again(cancel);
        cancel.ThrowIfCancellationRequested();
        if (now is null)
        {
            return (null, whyNot);
        }
        return now.IsAs(looked) ? (null, MakeRefactoring(now)) : (now, null);
    }

    /// <summary>The names that a refactoring takes from where they were, by which files that JDT does not read may know them.</summary>
    private static ChangedNames NamesChanged(JavaRefactoringRequest asked, JavaRefactoringSubject subject)
    {
        string name = subject.Name ?? string.Empty, qualified = subject.Qualified ?? name;
        IEnumerable<string> Chosen(IReadOnlyList<string>? ids) => (subject.Members ?? []).Where(member => ids?.Contains(member.Id) == true).SelectMany(member => ChangedNames.OfMember(member.Name));
        switch (asked.Kind)
        {
            case JavaRefactorings.ChangeSignature:
                return new([.. subject.IsConstructor ? [name] : ChangedNames.OfMember(name)], []);
            case JavaRefactorings.Move or JavaRefactorings.SafeDelete when subject.Kind == "package":
                return new([], []) { Package = name };
            case JavaRefactorings.Move or JavaRefactorings.SafeDelete:
                return qualified.Contains('.') ? new([name], [qualified]) : new([.. ChangedNames.OfMember(name)], []);
            case JavaRefactorings.PushMembersDown:
                return new([.. Chosen(asked.Members)], []);
            // What a class or an interface comes to demand is demanded of its implementations in other languages too.
            case JavaRefactorings.PullMembersUp when subject.Types?.FirstOrDefault(type => type.Id == asked.Target) is { } target && (target.Kind == "interface" || asked.Made is { Count: > 0 }):
                return new([target.Text[(target.Text.LastIndexOf('.') + 1)..]], []);
            default:
                return new([], []);
        }
    }

    /// <summary>Why a refactoring worked out is not to be made any more: the folder, the model or a file it changes is no longer what it was worked out for. Null while they are.</summary>
    private string? WhyNotMade(PreparedRefactoring prepared)
    {
        UiThread.Check();
        if (!StillInFolder(prepared.Session, prepared.Generation))
        {
            return "The workspace changed";
        }
        if (prepared.Mark.WhyNot is { } gone)
        {
            return gone;
        }
        if (WhyNotWholeAt(prepared.ContextPath) is { } older)
        {
            return older;
        }
        if (!ReferenceEquals(ModelAt(prepared.ContextPath), prepared.Model))
        {
            return "The project was read again meanwhile: go back and preview it again";
        }
        if (RevalidatePlan(prepared.Plan, prepared.Root) is { } stale)
        {
            return $"{stale} Go back and preview it again.";
        }
        return null;
    }

    /// <summary>Makes a refactoring as one step of Undo; why not where it cannot be.</summary>
    private string? MakeRefactoring(PreparedRefactoring prepared)
    {
        if (WhyNotMade(prepared) is { } whyNot)
        {
            return whyNot;
        }
        string? shown = SourcePath;
        try
        {
            ApplyWorkspaceEditPlan(prepared.Plan, prepared.Title, prepared.Root);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or InvalidDataException)
        {
            return error.Message;
        }
        LeaveNoEmptyPackage(prepared);
        // The file worked in moved: its editor goes with it.
        if (shown is not null && prepared.Files.FirstOrDefault(one => one.Action == "Moved" && PathNames.Same(one.From, PathNames.Canonical(shown))) is { } moved)
        {
            OpenSource(moved.Path);
        }
        return null;
    }

    /// <summary>Takes away the folders that a move left with nothing in them, up to one that has something. Undo makes them again with their files.</summary>
    private static void LeaveNoEmptyPackage(PreparedRefactoring prepared)
    {
        IEnumerable<string> left = [.. prepared.Plan.Renamed.Select(one => one.From), .. prepared.Files.Any(one => one.Action == "Moved") ? prepared.Plan.Deleted.Select(one => one.Path) : []];
        foreach (string folder in left.Select(path => Path.GetDirectoryName(path)!).Distinct(PathNames.Comparer))
        {
            try
            {
                for (string? at = folder; at is not null && PathNames.IsUnder(at, prepared.Root) && !PathNames.Same(at, prepared.Root) && Directory.Exists(at) && !Directory.EnumerateFileSystemEntries(at).Any();
                    at = Path.GetDirectoryName(at))
                {
                    Directory.Delete(at);
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // An empty folder left behind does no harm.
            }
        }
    }

    /// <summary>The refactorings with a dialog that Refactor This offers at the caret of a Java file; none where the server could not say.</summary>
    private async Task<IReadOnlyList<RefactorChoice>> DialogRefactoringsAtAsync(string path, int caret, JvmAnswerMark mark, CancellationToken cancel)
    {
        if (Language(path) != "java" || RunningServerFor(path) is not { } java || WhyNotWholeAt(path) is not null)
        {
            return [];
        }
        try
        {
            Dictionary<string, string> fitting = await JavaRefactorings.FittingAsync(java, path, caret, mark, cancel);
            return [.. DialogRefactorings.Where(each => fitting.TryGetValue(each.Kind, out string? whyNot) && whyNot.Length == 0)
                .Select(each => new RefactorChoice(each.Title, "refactor", () => RunDialogRefactoringAsync(each.Kind)))];
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or JsonException or TimeoutException or InvalidDataException)
        {
            return [];
        }
    }
}
