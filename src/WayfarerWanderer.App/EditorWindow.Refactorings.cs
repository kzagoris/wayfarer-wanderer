using System.Text.Json;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Passenger.Core;
using Passenger.Editor;
using Passenger.Text;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Editors;
using WayfarerWanderer.App.Shell.Navigation;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App;

/// <summary>One row of the Refactor This / refactoring choice popup: its title, its kind as the server
/// gave it, and what choosing it does.</summary>
public sealed class RefactorChoice(string title, string? kind, Func<Task> run)
{
    public string Title { get; } = title;
    public string? Kind { get; } = kind;
    internal Func<Task> RunAsync { get; } = run;
    public bool IsRename { get; init; }
}

/// <summary>The popup listing the refactorings offered at the caret: Rename first where it is available,
/// then every <c>refactor.*</c> code action (Refactor This), or the several actions one refactoring
/// action found. Enter or a click applies the one chosen.</summary>
public sealed class RefactorPopup : SearchPopup<RefactorChoice>
{
    private readonly IReadOnlyList<RefactorChoice> choices;

    public RefactorPopup(IReadOnlyList<RefactorChoice> choices, string title)
        : base(title, "Type to narrow", PopupFrame.Narrow + 60)
    {
        this.choices = choices;
        QueryChanged();
    }

    protected override void QueryChanged()
    {
        string typed = Query.Trim();
        Show([.. choices.Where(c => c.Title.Contains(typed, StringComparison.OrdinalIgnoreCase))], "No refactoring's title holds it");
    }

    protected override Control Row() => HiddenTabsPopup.TabRow<RefactorChoice>((choice, icon, title, kind) =>
    {
        icon.DataKey = IconKeys.Wand;
        icon.ForegroundKey = TokenKeys.TextMuted;
        title.Text = choice.Title;
        kind.Text = choice.IsRename ? "Rename" : "Refactor";
    });
}

/// <summary>User-facing refactorings and Parameter Info (Item 5, Step 5a): each refactoring action asks
/// the language server for code actions of its kind at the caret or selection and applies the one it
/// finds as one undo step (listing them where there are several, saying so where there are none);
/// after an extract/introduce the new name is selected for inline rename where the edit says where it
/// is. Optimize Imports on a folder or module chosen in the Explorer asks first, then optimizes every
/// Java and Kotlin file under it. Parameter Info shows the call's signature in a card above the call,
/// following the caret inside its parentheses.</summary>
public sealed partial class EditorWindow
{
    private ParameterInfoCard? parameterInfoCard
    {
        get => Cards.Parameters;
        set => Cards.Parameters = value;
    }

    private CancellationTokenSource? parameterInfoAsk;
    private CancellationTokenSource? parameterInfoFollow;
    private string? parameterInfoPath;
    private TextDocument? parameterInfoDocument;
    private int parameterInfoOpen = -1;
    private int parameterInfoClose = -1;

    /// <summary>How long typing pauses before Parameter Info asks, so a call typed quickly asks once.</summary>
    internal static TimeSpan ParameterInfoDelay { get; set; } = TimeSpan.FromMilliseconds(120);

    /// <summary>How long the caret rests inside a call before Parameter Info asks again.</summary>
    internal static TimeSpan ParameterInfoFollowDelay { get; set; } = TimeSpan.FromMilliseconds(100);

    /// <summary>Asks the person before Optimize Imports runs over a folder or module in the Explorer;
    /// for tests. Null shows Wayfarer's own question.</summary>
    internal Func<string, Task<bool>>? ConfirmOptimizeImports { get; set; }

    /// <summary>The Parameter Info card while it shows, or null: for tests.</summary>
    public ParameterInfoCard? ParameterInfoShown => parameterInfoCard is { IsOpen: true } card ? card : null;

    /// <summary>The Refactor This / refactoring choice popup open now, or null: for tests.</summary>
    public RefactorPopup? RefactorPopupShown => SearchShown as RefactorPopup;

    /// <summary>The Refactor This popup open now, or null: for tests.</summary>
    public RefactorPopup? RefactorThisShown => RefactorPopupShown;

    private void AddRefactorings()
    {
        void Add(string id, string title, string group, string normalized, string[] words)
        {
            string label = normalized == "optimize_imports" ? "Optimize Imports" : title;
            Actions.Registry.Add(new IdeAction(id, title, group, context => IdeErrors.Observe(RunRefactoringAsync(normalized, context)))
            {
                WhyNot = context => RefactorWhyNot(label, context, optimize: normalized == "optimize_imports"),
                Words = words,
            });
        }

        Add(AppActions.OptimizeUsings, "Optimize Imports", "Code", "optimize_imports", ["Organize Imports", "Organise Imports", "Clean Imports", "Unused Imports"]);
        Add(AppActions.ExtractMethod, "Extract Method", "Refactor", "extract_method", ["Extract Function", "Extract to Method"]);
        Add(AppActions.IntroduceVariable, "Introduce Variable", "Refactor", "extract_variable", ["Extract Variable", "Extract to Local Variable"]);
        Add(AppActions.IntroduceConstant, "Introduce Constant", "Refactor", "extract_constant", ["Extract Constant", "Extract to Constant"]);
        Add(AppActions.IntroduceField, "Introduce Field", "Refactor", "extract_field", ["Extract Field", "Extract to Field"]);
        Add(AppActions.IntroduceParameter, "Introduce Parameter", "Refactor", "introduce_parameter", ["Extract Parameter"]);
        Add(AppActions.Inline, "Inline", "Refactor", "inline", ["Inline Variable", "Inline Method"]);
        Add(AppActions.RefactorThis, "Refactor This…", "Refactor", "refactor_this", ["Refactorings", "Refactor Menu"]);
        Actions.Registry.Add(new IdeAction(AppActions.ParameterInfo, "Parameter Info", "Code", _ => IdeErrors.Observe(ShowParameterInfoAsync()))
        {
            WhyNot = context => ParameterInfoWhyNot(context),
            Words = ["Signature Help", "Call Signature", "Parameter Hints Popup"],
        });

        splits.ForEachEditor(editor => editor.Typed += (_, text) =>
        {
            if (editor == Editor)
            {
                OnTypedForParameterInfo(text);
            }
        });
        CaretsMoved += FollowParameterInfo;
        AddHandler(KeyDownEvent, (_, args) =>
        {
            // An Escape already taken ended a drag (HeldDrag): the card stays for the next.
            if (ParameterInfoShown is not { } card || (args.Handled && args.Key == Key.Escape))
            {
                return;
            }
            if (args.Key == Key.Escape)
            {
                CloseParameterInfo();
                args.Handled = true;
            }
            else if (args.Key is Key.Up or Key.Down && card.Signatures.Count > 1)
            {
                card.Step(args.Key == Key.Up ? -1 : 1);
                args.Handled = true;
            }
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    private static string RefactorLabel(string normalized) => normalized switch
    {
        "optimize_imports" => "Optimize Imports",
        "extract_method" => "Extract Method",
        "extract_variable" => "Introduce Variable",
        "extract_constant" => "Introduce Constant",
        "extract_field" => "Introduce Field",
        "introduce_parameter" => "Introduce Parameter",
        "inline" => "Inline",
        "refactor_this" => "Refactor This",
        _ => normalized,
    };

    private string? RefactorWhyNot(string label, ActionContext context, bool optimize = false)
    {
        // Whether a folder has any such file is found as it is run: a menu asks this again and again.
        if (optimize && InExplorer(context) && Explorer.Selected is { Path: { } chosen } row && (row.Kind == Shell.Explorer.NodeKind.Folder || Language(chosen) is not null))
        {
            bool folder = row.Kind == Shell.Explorer.NodeKind.Folder;
            if (!ExplorerServerAvailable())
            {
                return "Optimize Imports needs a running Java or Kotlin language server: trust the folder and let its project be read";
            }
            if (folder && Session?.WhyNotWhole() is { } older)
            {
                return older;
            }
            return !folder && RunningServerFor(chosen) is { HasCodeActions: false }
                ? "Optimize Imports is not offered by this language server"
                : null;
        }
        if (SourcePath is not { } path || !Editor.IsVisible)
        {
            return Refusals.NoFile;
        }
        if (Language(path) is null)
        {
            return $"{label} works on Java and Kotlin files";
        }
        if (!SemanticAvailable())
        {
            return $"{label} needs a running Java or Kotlin language server: trust the folder and let its project be read";
        }
        if (RunningServerFor(path) is { HasCodeActions: false })
        {
            return $"{label} is not offered by this language server";
        }
        if (Editor.Document.IsReadOnly)
        {
            return $"{Path.GetFileName(path)} is read-only";
        }
        return null;
    }

    private string? ParameterInfoWhyNot(ActionContext context)
    {
        if (SourcePath is not { } path || !Editor.IsVisible)
        {
            return Refusals.NoFile;
        }
        if (Language(path) is null)
        {
            return "Parameter Info works on Java and Kotlin files";
        }
        if (!SemanticAvailable())
        {
            return "Parameter Info needs a running Java or Kotlin language server: trust the folder and let its project be read";
        }
        if (RunningServerFor(path) is { HasSignatureHelp: false })
        {
            return "This language server does not provide parameter info";
        }
        return null;
    }

    private bool ExplorerServerAvailable() =>
        !semanticBusy && (languageSessionInjected || Session is { IsTrusted: true, Snapshot: not null });

    /// <summary>Every Java and Kotlin file Optimize Imports would work on under <paramref name="chosen"/>
    /// (a folder or module), the file itself where a Java or Kotlin file is chosen; null where there are none. It walks the folder: not for the window's
    /// thread.</summary>
    private static (IReadOnlyList<string>? Files, bool Single) ExplorerOptimizeFiles(string chosen, CancellationToken cancel)
    {
        if (Language(chosen) is not null && File.Exists(chosen))
        {
            return ([chosen], true);
        }
        if (!Directory.Exists(chosen))
        {
            return (null, false);
        }
        List<string> files = [];
        foreach (string file in Directory.EnumerateFiles(chosen, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }))
        {
            cancel.ThrowIfCancellationRequested();
            if (Language(file) is not null) files.Add(file);
        }
        return (files.Count > 0 ? [.. files.Order(PathNames.Comparer)] : null, false);
    }

    /// <summary>Runs one refactoring action: Optimize Imports (in the editor, or over the Explorer's
    /// folder or module), an extract/introduce/inline, or Refactor This.</summary>
    public async Task RunRefactoringAsync(string normalized, ActionContext? context = null)
    {
        // Refactor This is its own kind, never one NormalizeRefactorKind knows: handle it first, before
        // normalizing, or it throws instead of opening its popup.
        string raw = normalized.Trim().ToLowerInvariant().Replace(' ', '_').Replace('-', '_');
        if (raw == "refactor_this")
        {
            await ShowRefactorThisAsync();
            return;
        }
        normalized = NormalizeRefactorKind(normalized);
        string label = RefactorLabel(normalized);
        if (normalized == "optimize_imports" && context is not null && InExplorer(context)
            && Explorer.Selected is { Path: { } chosen } row)
        {
            if (row.Kind == Shell.Explorer.NodeKind.Folder)
            {
                await OptimizeImportsInFolderAsync(chosen);
                return;
            }
            if (Language(chosen) is not null
                && !PathNames.Same(chosen, SourcePath ?? string.Empty))
            {
                // One file chosen in the Explorer: optimize only that file, never its whole folder.
                // (The file open in the editor falls through to the editor path, in its buffer, unsaved.)
                await OptimizeImportsInFolderAsync(chosen);
                return;
            }
        }
        await RunEditorRefactoringAsync(normalized, label);
    }

    /// <summary>Optimize Imports over every Java and Kotlin file under <paramref name="folder"/> (or the one
    /// file <paramref name="folder"/> itself is, where a file was chosen in the Explorer): the person is asked
    /// first (how many files it holds), then each file's imports are optimized through its language server as
    /// one undo step per file. One batch lifetime for the whole run; a file with unsaved changes open, or one
    /// whose server offers no organize-imports action, is skipped, never saving over a dirty buffer and never
    /// stopping the files after it.</summary>
    public async Task OptimizeImportsInFolderAsync(string folder)
    {
        CancellationToken batchToken = semanticLifetime.Token;
        IReadOnlyList<string>? found;
        bool singleFile;
        try
        {
            (found, singleFile) = await Task.Run(() => ExplorerOptimizeFiles(folder, batchToken), batchToken);
        }
        catch (OperationCanceledException) when (batchToken.IsCancellationRequested)
        {
            return;
        }
        if (batchToken.IsCancellationRequested)
        {
            return;
        }
        if (found is not { } files)
        {
            StatusText = $"No Java or Kotlin files under {Path.GetFileName(folder)}";
            return;
        }
        if (!singleFile && Session?.WhyNotWhole() is { } older)
        {
            StatusText = older;
            return;
        }
        string message = singleFile
            ? $"Optimize imports in {Path.GetFileName(folder)}?"
            : $"Optimize imports in {Plural.Of(files.Count, "Java and Kotlin file")} under {Path.GetFileName(folder)}?";
        bool confirmed;
        if (ConfirmOptimizeImports is { } hook)
        {
            confirmed = await hook(message);
        }
        else
        {
            Window dialog = ChoiceDialog("Optimize Imports", new TextBlock { Text = message, TextWrapping = Avalonia.Media.TextWrapping.Wrap }, "Optimize Imports", out _);
            confirmed = await dialog.ShowDialog<bool>(this);
        }
        if (!confirmed)
        {
            StatusText = "Optimize Imports cancelled";
            return;
        }
        int changed = 0;
        int skipped = 0;
        foreach (string file in files)
        {
            if (batchToken.IsCancellationRequested)
            {
                StatusText = "Optimize Imports cancelled";
                return;
            }
            if (!singleFile && Session?.WhyNotWhole() is { } meanwhile)
            {
                // Libraries a module lost with its build file would be taken for unused.
                StatusText = $"Optimize Imports stopped after {Plural.Of(changed, "file")}. {meanwhile}";
                return;
            }
            if (FindOpenDocument(file)?.IsModified == true)
            {
                // Never save over an unsaved buffer in a batch: leave it open as it stands.
                skipped++;
                continue;
            }
            try
            {
                AgentRefactorOutcome outcome = await RefactorForAgentAsync("optimize_imports", file, 1, 1, null, null, null, false, _ => { }, batchToken, ofSeveral: !singleFile);
                if (outcome.ChangedFiles.Count > 0)
                {
                    changed++;
                }
            }
            catch (InvalidOperationException error) when (error.Message.StartsWith("No optimize_imports refactoring is offered", StringComparison.Ordinal))
            {
                // This file's server offers no organize-imports action: skip it, keep going.
                skipped++;
            }
            catch (Exception error) when (error is OperationCanceledException or IOException or InvalidOperationException or InvalidDataException or JsonException or TimeoutException)
            {
                StatusText = $"Optimize Imports in {Path.GetFileName(file)} failed: {error.Message}";
                return;
            }
        }
        string said = changed == 0 ? "Imports are already optimized" : $"Optimized imports in {Plural.Of(changed, "file")}";
        StatusText = skipped > 0 ? $"{said} ({Plural.Of(skipped, "file")} skipped)" : said;
    }

    private async Task RunEditorRefactoringAsync(string normalized, string label)
    {
        if (SourcePath is not { } path || !Editor.IsVisible)
        {
            StatusText = Refusals.NoFile;
            return;
        }
        CodeEditor editor = Editor;
        TextDocument document = editor.Document;
        TextSnapshot snapshot = document.Snapshot;
        Selection selection = Editor.Selections.Primary;
        int caret = selection.Caret;
        TextRange range = TextRange.FromBounds(Math.Min(selection.Anchor, selection.Caret), Math.Max(selection.Anchor, selection.Caret));
        IReadOnlyList<RefactorCandidate> candidates;
        try
        {
            JvmAnswerMark mark = await (await LanguageClientAsync(path, semanticLifetime.Token)).MarkAsync(isNewest: true, semanticLifetime.Token);
            if (LanguageSession.SentText(path) is not { } sent || sent.Text != snapshot.ToString())
            {
                StatusText = $"{label}: the file changed while it was sent to its language server";
                return;
            }
            JsonElement raw = await LanguageSession.CodeActionsAsync(path,
                snapshot.GetPosition(range.Start).Line, snapshot.GetPosition(range.Start).Column,
                snapshot.GetPosition(range.End).Line, snapshot.GetPosition(range.End).Column,
                ServerDiagnostics(path, snapshot, ProblemsAt(caret)), RefactorOnlyKinds(normalized), semanticLifetime.Token);
            if (SourcePath != path || !Shows(editor, document) || !ReferenceEquals(document.Snapshot, snapshot))
            {
                return;
            }
            candidates = ParseRefactorCandidates(raw, normalized, mark);
        }
        catch (Exception error) when (error is OperationCanceledException or IOException or InvalidOperationException or JsonException or TimeoutException or InvalidDataException)
        {
            StatusText = NotYet(error) ?? $"No {label} refactoring is available here: {error.Message}";
            return;
        }
        if (candidates.Count == 0)
        {
            StatusText = $"No {label} refactoring is available here";
            return;
        }
        if (candidates.Count == 1)
        {
            await ApplyRefactorCandidateAsync(candidates[0], normalized, label, path, document, snapshot);
            return;
        }
        ShowRefactorChooser([.. candidates.Select(c => new RefactorChoice(c.Title, c.Kind,
            () => ApplyRefactorCandidateAsync(c, normalized, label, path, document, snapshot)))], label, caret);
    }

    /// <summary>Refactor This: Rename (where a name is at the caret) first, then every
    /// <c>refactor.*</c> code action the server offers there, in a popup.</summary>
    public async Task ShowRefactorThisAsync()
    {
        const string Label = "Refactor This";
        if (SourcePath is not { } path || !Editor.IsVisible)
        {
            StatusText = Refusals.NoFile;
            return;
        }
        CodeEditor editor = Editor;
        TextDocument document = editor.Document;
        TextSnapshot snapshot = document.Snapshot;
        Selection selection = Editor.Selections.Primary;
        int caret = selection.Caret;
        TextRange range = TextRange.FromBounds(Math.Min(selection.Anchor, selection.Caret), Math.Max(selection.Anchor, selection.Caret));
        List<RefactorCandidate> candidates;
        IReadOnlyList<RefactorChoice> asking;
        try
        {
            JvmAnswerMark mark = await (await LanguageClientAsync(path, semanticLifetime.Token)).MarkAsync(isNewest: true, semanticLifetime.Token);
            if (LanguageSession.SentText(path) is not { } sent || sent.Text != snapshot.ToString())
            {
                StatusText = $"{Label}: the file changed while it was sent to its language server";
                return;
            }
            JsonElement raw = await LanguageSession.CodeActionsAsync(path,
                snapshot.GetPosition(range.Start).Line, snapshot.GetPosition(range.Start).Column,
                snapshot.GetPosition(range.End).Line, snapshot.GetPosition(range.End).Column,
                ServerDiagnostics(path, snapshot, ProblemsAt(caret)), ["refactor"], semanticLifetime.Token);
            if (SourcePath != path || !Shows(editor, document) || !ReferenceEquals(document.Snapshot, snapshot))
            {
                return;
            }
            asking = await DialogRefactoringsAtAsync(path, caret, mark, semanticLifetime.Token);
            if (SourcePath != path || !Shows(editor, document) || !ReferenceEquals(document.Snapshot, snapshot))
            {
                return;
            }
            candidates = ParseRefactorCandidates(raw, "refactor_this", mark);
        }
        catch (Exception error) when (error is OperationCanceledException or IOException or InvalidOperationException or JsonException or TimeoutException or InvalidDataException)
        {
            StatusText = NotYet(error) ?? $"No {Label} refactoring is available here: {error.Message}";
            return;
        }
        List<RefactorChoice> choices = [];
        if (NameAt(snapshot, selection) is { } name)
        {
            string old = snapshot.GetText(name);
            choices.Add(new RefactorChoice($"Rename '{old}'", "rename", () => StartInlineRenameAsync()) { IsRename = true });
        }
        choices.AddRange(candidates.Select(c => new RefactorChoice(c.Title, c.Kind,
            () => ApplyRefactorCandidateAsync(c, RefactorKindOf(c.Title, c.Kind), Label, path, document, snapshot))));
        choices.AddRange(asking);
        if (choices.Count == 0)
        {
            StatusText = "No refactoring is available here";
            return;
        }
        ShowRefactorChooser(choices, Label, caret);
    }

    private static string RefactorKindOf(string title, string? kind) => kind switch
    {
        _ when kind is not null && kind.StartsWith("refactor.extract.function", StringComparison.OrdinalIgnoreCase) => "extract_method",
        _ when kind is not null && kind.StartsWith("refactor.extract.constant", StringComparison.OrdinalIgnoreCase) => "extract_constant",
        _ when kind is not null && kind.StartsWith("refactor.extract.field", StringComparison.OrdinalIgnoreCase) => "extract_field",
        _ when kind is not null && kind.StartsWith("refactor.extract.variable", StringComparison.OrdinalIgnoreCase) => "extract_variable",
        _ when kind is not null && kind.StartsWith("refactor.introduce.parameter", StringComparison.OrdinalIgnoreCase) => "introduce_parameter",
        _ when kind is not null && kind.StartsWith("refactor.extract.parameter", StringComparison.OrdinalIgnoreCase) => "introduce_parameter",
        _ => "refactor_this",
    };

    private void ShowRefactorChooser(IReadOnlyList<RefactorChoice> choices, string title, int caret)
    {
        CloseQuickDoc();
        CloseParameterInfo();
        Point point = Editor.PointOf(Math.Min(caret, Editor.Document.Snapshot.Length));
        Point? under = Editor.TranslatePoint(new Point(point.X, point.Y + Editor.LineHeight + 2), this);
        RefactorPopup popup = new(choices, title);
        ShowSearch(popup, popup, chosen =>
        {
            if (chosen is not null)
            {
                IdeErrors.Observe(chosen.RunAsync());
            }
            else
            {
                Editor.Focus();
            }
        }, under);
    }

    /// <summary>Applies one refactoring candidate to the open file as one undo step, resolving it first
    /// where the server gave no edit yet, and running its server command where it is only a command.
    /// After an extract/introduce, the new name is selected for inline rename where the edit or the
    /// command says where it is.</summary>
    private async Task ApplyRefactorCandidateAsync(RefactorCandidate candidate, string normalized, string label, string path, TextDocument document, TextSnapshot before)
    {
        if (SourcePath != path || !ReferenceEquals(Editor.Document, document) || !ReferenceEquals(document.Snapshot, before))
        {
            StatusText = "The file changed since the refactoring was offered; ask for it again";
            return;
        }
        if (document.IsReadOnly)
        {
            StatusText = $"{Path.GetFileName(path)} is read-only";
            return;
        }
        CodeEditor editor = Editor;
        JsonElement? edit = candidate.Edit;
        (string Command, JsonElement? Arguments)? command = candidate.Command;
        // What the server works out from here on is of the model there is now.
        WorkspaceSnapshot? expectedModel = ModelAt(path);
        List<JsonElement> sources = [];
        if (edit is { } given)
        {
            sources.Add(given);
        }
        if (command is { } givenCommand && givenCommand.Arguments is { } args)
        {
            sources.Add(args);
        }
        try
        {
            if (edit is null && command is null && candidate.Unresolved is { } unresolved)
            {
                JsonElement resolved = await ResolveQuickFixAsync(path, unresolved, candidate.Mark, semanticLifetime.Token);
                sources.Add(resolved);
                edit = ExtractWorkspaceEdit(resolved);
                command = ExtractServerCommand(resolved);
                if (command is { } resolvedCommand && resolvedCommand.Arguments is { } resolvedArgs)
                {
                    sources.Add(resolvedArgs);
                }
            }
        }
        catch (Exception error) when (error is OperationCanceledException or IOException or InvalidOperationException or JsonException or TimeoutException)
        {
            StatusText = $"{candidate.Title} could not be worked out: {error.Message}";
            return;
        }
        if (edit is null && command is null)
        {
            StatusText = $"'{candidate.Title}' cannot be applied automatically: its language server did not supply an edit";
            return;
        }
        if (!ReferenceEquals(document.Snapshot, before))
        {
            StatusText = "The file changed since the refactoring was offered; ask for it again";
            return;
        }

        if (candidate.Mark?.WhyNot is { } gone)
        {
            StatusText = $"{candidate.Title} was not applied: {gone}";
            return;
        }

        List<TextEdit> appliedEdits = [];
        bool applied = false;
        bool madeChanges = false;
        string? applyFailure = null;
        // Captured before any command runs: a command's edits are refused where the document or the
        // workspace moved on while the server worked, never applied to text it never saw.
        TextSnapshot expectedSnapshot = before;
        long expectedGeneration = WorkspaceGeneration;
        ProjectSession? expectedSession = Session;
        try
        {
            if (edit is { } direct)
            {
                (applied, madeChanges) = await ApplyRefactorEditAsync(direct, candidate.Title, path, document, appliedEdits, expectedModel, candidate.Mark);
                if (!applied)
                {
                    applyFailure = "its edit was not applied";
                }
                else
                {
                    expectedSnapshot = document.Snapshot;
                }
            }
            if ((edit is null || applied) && command is { } serverCommand)
            {
                JsonElement result = await LanguageSession.ExecuteCommandAsync(path, serverCommand.Command, serverCommand.Arguments,
                    async incoming =>
                    {
                        bool ok = false;
                        await Dispatcher.UIThread.InvokeAsync(async () =>
                        {
                            if (!ReferenceEquals(document.Snapshot, expectedSnapshot)
                                || WorkspaceGeneration != expectedGeneration || !ReferenceEquals(Session, expectedSession))
                            {
                                applyFailure = "the file changed while its language server worked";
                                return;
                            }
                            sources.Add(incoming);
                            (ok, bool changed) = await ApplyRefactorEditAsync(incoming, candidate.Title, path, document, appliedEdits, expectedModel, candidate.Mark);
                            if (!ok)
                            {
                                applyFailure ??= "its edit was not applied";
                            }
                            madeChanges |= changed;
                            expectedSnapshot = document.Snapshot;
                        });
                        return ok;
                    }, semanticLifetime.Token, candidate.Mark);
                sources.Add(result);
                if (!ReferenceEquals(document.Snapshot, expectedSnapshot)
                    || WorkspaceGeneration != expectedGeneration || !ReferenceEquals(Session, expectedSession))
                {
                    applyFailure = "the file changed while its language server worked";
                }
                else if (LooksLikeWorkspaceEdit(result))
                {
                    (bool resultApplied, bool resultChanged) = await ApplyRefactorEditAsync(result, candidate.Title, path, document, appliedEdits, expectedModel, candidate.Mark);
                    if (resultApplied && resultChanged)
                    {
                        applied = true;
                        madeChanges = true;
                    }
                    else if (!resultApplied)
                    {
                        applyFailure ??= "its edit was not applied";
                    }
                    expectedSnapshot = document.Snapshot;
                }
                applied = appliedEdits.Count > 0 || applied || madeChanges;
            }
        }
        catch (Exception error) when (error is OperationCanceledException or IOException or InvalidOperationException or JsonException or TimeoutException or InvalidDataException)
        {
            StatusText = $"{candidate.Title} could not be applied: {error.Message}";
            return;
        }
        if (!applied && !madeChanges)
        {
            StatusText = applyFailure is { } why
                ? $"{candidate.Title} was not applied: {why}"
                : $"'{candidate.Title}' made no changes";
            return;
        }
        StatusText = candidate.Title;
        if (!ReferenceEquals(Editor, editor))
        {
            // Another split is worked in since: the keys and the new name's rename are not taken from it.
            return;
        }
        Editor.Focus();
        if (normalized is "extract_method" or "extract_variable" or "extract_constant" or "extract_field" or "introduce_parameter")
        {
            await StartRenameOnNewNameAsync(path, document, before, appliedEdits, sources);
        }
        _ = label;
    }

    /// <summary>Applies a workspace edit for a refactoring: to the open file as one undo step where it
    /// changes only that file, else through the reviewed workspace-edit path every multi-file fix takes -
    /// planned inside the workspace root, previewed for the person, revalidated against the snapshots and
    /// files as they stand after the preview, applied with rollback on failure as one cross-file command.
    /// Sent-snapshot verification is never disabled on this path. Whether it applied, and whether it
    /// changed anything.</summary>
    private async Task<(bool Applied, bool Changed)> ApplyRefactorEditAsync(JsonElement edit, string title, string path, TextDocument document,
        List<TextEdit> appliedEdits, WorkspaceSnapshot? of, JvmAnswerMark? mark)
    {
        if (mark?.WhyNot is not null) return (false, false);
        TextSnapshot current = document.Snapshot;
        if (QuickFixes.Edits(edit, path, current) is { } edits)
        {
            if (edits.Count == 0)
            {
                return (true, false);
            }
            SelectionSet viewBefore = EditorShowing(document)?.Selections ?? SelectionSet.Single(0);
            document.BreakUndoGroup();
            document.Edit(edits, viewBefore, TextEditing.MapThrough(viewBefore, edits));
            document.BreakUndoGroup();
            appliedEdits.AddRange(edits);
            return (true, true);
        }
        (bool applied, _) = await ApplyWorkspaceEditWithPreviewAsync(edit, title, path, semanticLifetime.Token, of, mark);
        return applied ? (true, true) : (false, false);
    }

    /// <summary>Places the caret on the newly introduced name and starts inline Rename there: at the
    /// position the edit or a follow-up command named, else at the declared name the edit inserted.</summary>
    private async Task StartRenameOnNewNameAsync(string path, TextDocument document, TextSnapshot before,
        IReadOnlyList<TextEdit> appliedEdits, IReadOnlyList<JsonElement> sources)
    {
        if (!ReferenceEquals(Editor.Document, document) || SourcePath != path)
        {
            return;
        }
        TextSnapshot after = document.Snapshot;
        int? at = ExplicitRenameOffset(sources, after) ?? InsertedNameOffset(before, after, appliedEdits) ?? ChangedNameOffset(before, after);
        if (at is not { } offset || NameAt(after, new Selection(offset, offset)) is null)
        {
            return;
        }
        Editor.Focus();
        Editor.Selections = SelectionSet.Single(Math.Clamp(offset, 0, after.Length));
        try
        {
            await StartInlineRenameAsync();
        }
        catch (Exception error) when (error is OperationCanceledException or IOException or InvalidOperationException)
        {
            // The caret stands on the new name; Rename could not start here.
        }
    }

    /// <summary>The offset a command or result named with a <c>position</c>, in <paramref name="after"/>,
    /// where a name stands; null where none did.</summary>
    private static int? ExplicitRenameOffset(IReadOnlyList<JsonElement> sources, TextSnapshot after)
    {
        foreach (JsonElement source in sources)
        {
            int? found = FindPosition(source, after);
            if (found is not null)
            {
                return found;
            }
        }
        return null;

        static int? FindPosition(JsonElement element, TextSnapshot text)
        {
            switch (element.ValueKind)
            {
                case JsonValueKind.Object:
                    if (element.TryGetProperty("position", out JsonElement position) && position.ValueKind == JsonValueKind.Object
                        && position.TryGetProperty("line", out JsonElement line) && line.TryGetInt32(out int l)
                        && position.TryGetProperty("character", out JsonElement character) && character.TryGetInt32(out int c)
                        && l >= 0 && c >= 0)
                    {
                        int offset = text.GetOffset(new TextPosition(Math.Min(l, Math.Max(0, text.LineCount - 1)), c));
                        if (NameAt(text, new Selection(offset, offset)) is not null)
                        {
                            return offset;
                        }
                    }
                    foreach (JsonProperty property in element.EnumerateObject())
                    {
                        if (property.Name is "range" or "edit" or "changes" or "documentChanges")
                        {
                            continue;
                        }
                        if (FindPosition(property.Value, text) is { } nested)
                        {
                            return nested;
                        }
                    }
                    return null;
                case JsonValueKind.Array:
                    foreach (JsonElement item in element.EnumerateArray())
                    {
                        if (FindPosition(item, text) is { } nested)
                        {
                            return nested;
                        }
                    }
                    return null;
                default:
                    return null;
            }
        }
    }

    private static readonly string[] NamePatterns =
    [
        @"\b([A-Za-z_$][\w$]*)\s*\([^)]*\)\s*(?:throws[\w\s,\.]+)?\{",
        @"\b(?:final\s+)?(?:var|val)\s+([A-Za-z_$][\w$]*)",
        @"\b[A-Za-z_$][\w$.<>\[\]]*\s+([A-Za-z_$][\w$]*)\s*(?:=|;|\()",
        @"\b(?:static\s+|public\s+|private\s+|protected\s+|final\s+|synchronized\s+)*[\w<>\[\]]+\s+([A-Za-z_$][\w$]*)\s*\(",
    ];

    private static readonly HashSet<string> NotNames = new(StringComparer.Ordinal)
    {
        "if", "for", "while", "switch", "catch", "return", "new", "throw", "synchronized", "try", "else", "do",
    };

    /// <summary>Where in <paramref name="after"/> an edit inserted a newly declared name: the first
    /// inserted identifier a declaration pattern names that the text before did not hold.</summary>
    private static int? InsertedNameOffset(TextSnapshot before, TextSnapshot after, IReadOnlyList<TextEdit> edits)
    {
        if (edits.Count == 0)
        {
            return null;
        }
        HashSet<string> beforeWords = Identifiers(before.ToString());
        List<(int Seen, int Pattern, int Order, int Offset)> found = [];
        int order = 0;
        foreach (TextEdit edit in edits.OrderBy(e => e.Start))
        {
            int delta = edits.Where(e => e.Start < edit.Start).Sum(e => e.Text.Length - e.Length);
            for (int p = 0; p < NamePatterns.Length; p++)
            {
                foreach (Match match in Regex.Matches(edit.Text, NamePatterns[p]))
                {
                    string name = match.Groups[1].Value;
                    if (name.Length == 0 || NotNames.Contains(name))
                    {
                        continue;
                    }
                    int at = edit.Start + delta + match.Groups[1].Index;
                    if (at >= 0 && at + name.Length <= after.Length && after.GetText(at, name.Length) == name)
                    {
                        found.Add((beforeWords.Contains(name) ? 1 : 0, p, order++, at));
                    }
                }
            }
        }
        return found.OrderBy(f => f.Seen).ThenBy(f => f.Pattern).ThenBy(f => f.Order).FirstOrDefault().Offset is { } offset && found.Count > 0 ? offset : null;
    }

    /// <summary>Fallback: the first identifier in what changed that the text before did not hold.</summary>
    private static int? ChangedNameOffset(TextSnapshot before, TextSnapshot after)
    {
        string oldText = before.ToString(), newText = after.ToString();
        int prefix = 0;
        while (prefix < oldText.Length && prefix < newText.Length && oldText[prefix] == newText[prefix])
        {
            prefix++;
        }
        int suffix = 0;
        while (suffix < oldText.Length - prefix && suffix < newText.Length - prefix
            && oldText[oldText.Length - 1 - suffix] == newText[newText.Length - 1 - suffix])
        {
            suffix++;
        }
        HashSet<string> beforeWords = Identifiers(oldText);
        for (int at = prefix; at < newText.Length - suffix; at++)
        {
            if (NameAt(after, new Selection(at, at)) is { } name && !beforeWords.Contains(after.GetText(name)))
            {
                return name.Start;
            }
        }
        return null;
    }

    private static HashSet<string> Identifiers(string text) =>
        [.. Regex.Matches(text, @"[A-Za-z_$][\w$]*").Select(m => m.Value)];

    // ---- Parameter Info -----------------------------------------------------------------------------

    /// <summary>Shows Parameter Info at the caret: the language server's signature help for the call it
    /// is in, in a card above the call with the active parameter in bold.</summary>
    public async Task ShowParameterInfoAsync(string? triggerCharacter = null, bool isRetrigger = false)
    {
        parameterInfoCard ??= new ParameterInfoCard(Editor);
        parameterInfoAsk?.Cancel();
        CancellationTokenSource ask = CancellationTokenSource.CreateLinkedTokenSource(semanticLifetime.Token);
        parameterInfoAsk = ask;
        try
        {
            if (ParameterInfoDelay > TimeSpan.Zero)
            {
                await Task.Delay(ParameterInfoDelay, ask.Token);
            }
            if (SourcePath is not { } path || !Editor.IsVisible || Language(path) is null)
            {
                CloseParameterInfo();
                return;
            }
            if (!SemanticAvailable())
            {
                if (triggerCharacter is null && !isRetrigger)
                {
                    StatusText = "Parameter Info needs a running Java or Kotlin language server";
                }
                CloseParameterInfo();
                return;
            }
            CodeEditor editor = Editor;
            TextDocument document = editor.Document;
            TextSnapshot snapshot = document.Snapshot;
            int caret = Editor.Selections.Primary.Caret;
            await LanguageClientAsync(path, ask.Token);
            if (ask.IsCancellationRequested || SourcePath != path || !Shows(editor, document)
                || LanguageSession.SentText(path) is not { } sent || sent.Text != snapshot.ToString())
            {
                return;
            }
            TextPosition position = snapshot.GetPosition(caret);
            JsonElement? help = await LanguageSession.SignatureHelpAsync(path, position.Line, position.Column, triggerCharacter, isRetrigger, ask.Token);
            if (ask.IsCancellationRequested || SourcePath != path || !Shows(editor, document))
            {
                return;
            }
            if (help is not { } answer || ParameterInfoCard.Parse(answer, out _, out _).Count == 0)
            {
                CloseParameterInfo();
                if (triggerCharacter is null && !isRetrigger)
                {
                    StatusText = "No Parameter Info here";
                }
                return;
            }
            (parameterInfoOpen, parameterInfoClose) = CallRange(snapshot, caret);
            parameterInfoPath = path;
            parameterInfoDocument = document;
            parameterInfoCard.Show(answer, caret, completionTop: completionPopup?.OverlayTop);
        }
        catch (Exception error) when (error is OperationCanceledException or IOException or InvalidOperationException or JsonException or TimeoutException)
        {
            if (!ask.IsCancellationRequested && triggerCharacter is null && !isRetrigger)
            {
                StatusText = $"Parameter Info could not be asked: {error.Message}";
            }
        }
        finally
        {
            if (ReferenceEquals(parameterInfoAsk, ask))
            {
                parameterInfoAsk = null;
            }
            ask.Dispose();
        }
    }

    /// <summary>The card gone, and any ask for it with it.</summary>
    public void CloseParameterInfo()
    {
        parameterInfoAsk?.Cancel();
        parameterInfoAsk = null;
        parameterInfoFollow?.Cancel();
        parameterInfoFollow = null;
        parameterInfoCard?.Close();
        parameterInfoPath = null;
        parameterInfoDocument = null;
        parameterInfoOpen = -1;
        parameterInfoClose = -1;
    }

    /// <summary>Typing '(' or ',' asks for Parameter Info at once where the setting leaves it on; a
    /// closing bracket typed while it shows asks again, so it follows to a call the caret is still in
    /// or goes where it is in none.</summary>
    private void OnTypedForParameterInfo(string text)
    {
        if (text.Length == 0 || SourcePath is not { } path || Language(path) is null)
        {
            return;
        }
        char last = text[^1];
        if (last is not ('(' or ',' or ')'))
        {
            RefreshParameterInfoRange();
        }
        if (last is '(' or ',')
        {
            if (SettingsKept.Value.ParameterInfoOnTyping)
            {
                IdeErrors.Observe(ShowParameterInfoAsync(last.ToString()));
            }
        }
        else if (last == ')' && parameterInfoDocument is not null)
        {
            IdeErrors.Observe(ShowParameterInfoAsync(last.ToString(), isRetrigger: true));
        }
    }

    /// <summary>Recomputes the showing call's parentheses range from the document as it reads now (typing
    /// moved them), closing the card where the caret is in no call any more.</summary>
    private void RefreshParameterInfoRange()
    {
        if (parameterInfoDocument is null || SourcePath != parameterInfoPath
            || !ReferenceEquals(Editor.Document, parameterInfoDocument))
        {
            return;
        }
        int caret = Editor.Selections.Primary.Caret;
        (int open, int close) = CallRange(Editor.Document.Snapshot, caret);
        if (open < 0 || caret <= open || caret > close)
        {
            CloseParameterInfo();
            return;
        }
        parameterInfoOpen = open;
        parameterInfoClose = close;
        parameterInfoCard?.PlaceAt(caret);
    }

    /// <summary>The caret moved while the card shows: once it rests, follow it to the parameter it is
    /// at (re-asking with <c>isRetrigger</c>), or go once it is out of the call's parentheses or in
    /// another document.</summary>
    private void FollowParameterInfo()
    {
        if (parameterInfoDocument is null)
        {
            return;
        }
        parameterInfoFollow?.Cancel();
        CancellationTokenSource follow = CancellationTokenSource.CreateLinkedTokenSource(semanticLifetime.Token);
        parameterInfoFollow = follow;
        TextDocument? document = parameterInfoDocument;
        string? path = parameterInfoPath;
        IdeErrors.Observe(FollowAsync());

        async Task FollowAsync()
        {
            try
            {
                if (ParameterInfoFollowDelay > TimeSpan.Zero)
                {
                    await Task.Delay(ParameterInfoFollowDelay, follow.Token);
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
            if (follow.IsCancellationRequested || parameterInfoDocument is null)
            {
                return;
            }
            if (SourcePath != path || !ReferenceEquals(Editor.Document, document))
            {
                CloseParameterInfo();
                return;
            }
            int caret = Editor.Selections.Primary.Caret;
            (int open, int close) = CallRange(Editor.Document.Snapshot, caret);
            if (open < 0 || caret <= open || caret > close)
            {
                CloseParameterInfo();
                return;
            }
            parameterInfoOpen = open;
            parameterInfoClose = close;
            parameterInfoCard?.PlaceAt(caret);
            await ShowParameterInfoAsync(isRetrigger: true);
        }
    }

    /// <summary>The enclosing <c>(...)</c> call range at <paramref name="caret"/> in
    /// <paramref name="text"/>: its '(' and its matching ')' (the text's end where none closes it yet);
    /// (-1, -1) where the caret is in no call.</summary>
    internal static (int Open, int Close) CallRange(TextSnapshot text, int caret)
    {
        string written = text.ToString();
        List<(int Open, int Close)> pairs = [];
        List<int> stack = [];
        int i = 0;
        while (i < written.Length)
        {
            char c = written[i];
            if (c == '/' && i + 1 < written.Length && written[i + 1] == '/')
            {
                while (i < written.Length && written[i] != '\n') i++;
                continue;
            }
            if (c == '/' && i + 1 < written.Length && written[i + 1] == '*')
            {
                i += 2;
                while (i + 1 < written.Length && !(written[i] == '*' && written[i + 1] == '/')) i++;
                i = Math.Min(written.Length, i + 2);
                continue;
            }
            if (c is '"' or '\'')
            {
                char quote = c;
                i++;
                while (i < written.Length && written[i] != quote)
                {
                    if (written[i] == '\\') i++;
                    i++;
                }
                i++;
                continue;
            }
            if (c == '(')
            {
                stack.Add(i);
            }
            else if (c == ')' && stack.Count > 0)
            {
                pairs.Add((stack[^1], i));
                stack.RemoveAt(stack.Count - 1);
            }
            i++;
        }
        List<(int Open, int Close)> inside = [.. pairs
            .Where(p => p.Open < caret && caret <= p.Close)
            .OrderByDescending(p => p.Open)];
        if (inside.Count > 0)
        {
            return inside[0];
        }
        List<int> unclosedOpens = [.. stack.Where(o => o < caret).OrderByDescending(o => o)];
        return unclosedOpens.Count > 0 ? (unclosedOpens[0], written.Length) : (-1, -1);
    }
}
