using System.Text.Json;
using Passenger.Core;
using Passenger.Text;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App;

/// <summary>A code action a language server offers where the caret or a squiggle is (<c>textDocument/codeAction</c>):
/// its title, its kind (<c>quickfix</c>, <c>refactor.extract</c>, …), whether the server prefers it, and the edits to
/// the file it was asked for as it was asked in (<see cref="Edits"/>). One whose edits the server works out only when
/// it is chosen has none yet, and <see cref="Unresolved"/> holds what to hand back for them
/// (<c>codeAction/resolve</c>). One that changes other files, or creates, renames or deletes one, carries its whole
/// workspace edit in <see cref="WorkspaceEdit"/> instead (applied after the multi-file preview Rename shows); one
/// that is only a command for the server carries it in <see cref="ServerCommand"/>.</summary>
public sealed record QuickFix(string Title, string? Kind, bool Preferred, string Path, TextSnapshot Text, IReadOnlyList<TextEdit> Edits)
{
    /// <summary>The action as the server gave it, to resolve for its edit; null once it carries its edits, command or both.</summary>
    public JsonElement? Unresolved { get; init; }

    /// <summary>The whole workspace edit, where it reaches beyond <see cref="Path"/> (another file, or a created,
    /// renamed or deleted one); null for a fix within the open file alone. <see cref="Edits"/> then holds only the
    /// open file's part, for its title's sake; the edit itself is planned again as applied.</summary>
    public JsonElement? WorkspaceEdit { get; init; }

    /// <summary>The server command to run when chosen (<c>workspace/executeCommand</c>), where the action is only a
    /// command (JDT LS's <c>java.action.*</c> prompts, Create method in another class): its edits come back as
    /// <c>workspace/applyEdit</c> while it runs, through the same preview. Null for an inline edit; JDT LS's
    /// <c>java.apply.workspaceEdit</c> never appears here, its edit being <see cref="WorkspaceEdit"/> or
    /// <see cref="Edits"/>.</summary>
    public (string Command, JsonElement? Arguments)? ServerCommand { get; init; }

    /// <summary>The workspace root every touched path was checked inside, as <see cref="QuickFixes.Parse"/> was given it.</summary>
    public string? WorkspaceRoot { get; init; }

    /// <summary>The model it was offered in, which its workspace edit is of; null where that is not known.</summary>
    internal WorkspaceSnapshot? Of { get; init; }

    /// <summary>What the server's answer that it came in is of; null where that is not known. Once that no longer stands the fix changes nothing.</summary>
    internal JvmAnswerMark? Mark { get; init; }

    /// <summary>An interactive-only action (such as opening the colour picker) run in place of edits; never offered to MCP agents.</summary>
    public Action? InteractiveAction { get; init; }

    /// <summary>Whether it fixes a problem, as the card offers, rather than reworks code that is fine.</summary>
    public bool FixesProblem => Kind is null || Kind == "quickfix" || Kind.StartsWith("quickfix.", StringComparison.Ordinal);

    /// <summary>Whether it only silences a problem, as JDT LS's "Add @SuppressWarnings 'unused' to 'x'" and Kotlin's
    /// "Suppress …" do, though servers give them the kind of a fix.</summary>
    public bool Suppresses => Title.StartsWith("Add @SuppressWarnings", StringComparison.Ordinal) || Title.StartsWith("Suppress ", StringComparison.Ordinal);

    /// <summary>Whether it is an action on the whole file (Organize imports, Generate constructors…), offered wherever the
    /// caret is.</summary>
    public bool IsSource => Kind?.StartsWith("source", StringComparison.Ordinal) == true;

    /// <summary>The kind in words, as the list of them shows it after its title.</summary>
    public string KindSaid => Kind switch
    {
        null => "Quick fix",
        _ when FixesProblem => "Quick fix",
        _ when Kind.StartsWith("refactor", StringComparison.Ordinal) => "Refactor",
        _ when IsSource => "Source",
        "color" => "Color",
        _ => Kind,
    };
}

public static class QuickFixes
{
    /// <summary>The command JDT LS gives an action whose edit is its only argument, which the client applies itself.</summary>
    private const string ApplyEditCommand = "java.apply.workspaceEdit";

    /// <summary>JDT LS's action that turns the problems off in every project's settings rather than editing the file, as
    /// resolving it does: left out, so a fix chosen never changes how the project is checked.</summary>
    private const string IgnoreProblemsTitle = "Ignore compiler problem(s)";

    /// <summary>The actions of a <c>textDocument/codeAction</c> answer for <paramref name="path"/> asked in
    /// <paramref name="text"/> that Wayfarer can apply, fixes first and the server's preferred one first among them:
    /// those carrying their edit (or JDT LS's command to apply one) within <paramref name="workspaceRoot"/>, those the
    /// server works out when chosen (<see cref="QuickFix.Unresolved"/>), and those that are only a server command to run.
    /// One whose edit leaves the workspace root, reads a file Wayfarer cannot, or asks for an operation it does not do
    /// is left out. <paramref name="workspaceRoot"/> defaults to the folder holding <paramref name="path"/>.</summary>
    public static IReadOnlyList<QuickFix> Parse(JsonElement answer, string path, TextSnapshot text, string? workspaceRoot = null) =>
        Parse(answer, path, text, workspaceRoot, OnDiskText(path, text), OnDiskStored);

    /// <summary>The same, classifying each action's edit against the texts <paramref name="textOf"/> (and the stored
    /// forms <paramref name="storedOf"/>) hold now: the window passes its open documents' snapshots, so an edit computed
    /// for a file with unsaved typing is still recognised. The plan is worked out again as the fix is applied.</summary>
    internal static IReadOnlyList<QuickFix> Parse(JsonElement answer, string path, TextSnapshot text, string? workspaceRoot,
        Func<string, TextSnapshot?> textOf, Func<string, FileText?> storedOf, Func<string, int?>? versionOf = null)
    {
        if (answer.ValueKind != JsonValueKind.Array)
        {
            return [];
        }
        string root = EffectiveRoot(path, workspaceRoot);
        Func<string, int?> versions = versionOf ?? (_ => null);
        List<QuickFix> fixes = [];
        foreach (JsonElement item in answer.EnumerateArray())
        {
            if (TryParseAction(item, path, text, root, textOf, storedOf, versions) is { } fix)
            {
                fixes.Add(fix);
            }
        }
        return [.. fixes.OrderBy(f => f.FixesProblem ? 0 : 1).ThenBy(f => f.Preferred ? 0 : 1)];
    }

    /// <summary><paramref name="fix"/> with what the server's <c>codeAction/resolve</c> answer for it holds: its edits
    /// where they stay in its file, its whole workspace edit where they do not, or the server command it turned out to
    /// be; null where the answer holds none of those, or leaves the workspace root.</summary>
    public static QuickFix? Resolved(QuickFix fix, JsonElement answer, Func<string, int?>? versionOf = null)
    {
        if (TryParseAction(answer, fix.Path, fix.Text, EffectiveRoot(fix.Path, fix.WorkspaceRoot), OnDiskText(fix.Path, fix.Text), OnDiskStored, versionOf ?? (_ => null)) is not { } parsed
            || (parsed.WorkspaceEdit is null && parsed.ServerCommand is null && parsed.Edits.Count == 0))
        {
            return null;
        }
        return fix with
        {
            Edits = parsed.Edits,
            WorkspaceEdit = parsed.WorkspaceEdit,
            ServerCommand = parsed.ServerCommand,
            Unresolved = null,
        };
    }

    private static string EffectiveRoot(string path, string? workspaceRoot) =>
        !string.IsNullOrEmpty(workspaceRoot) ? PathNames.Canonical(workspaceRoot)
        : PathNames.Canonical(Path.GetDirectoryName(Path.GetFullPath(path)) ?? Path.GetPathRoot(Path.GetFullPath(path))!);

    /// <summary>One code action as a fix, where Wayfarer can apply it: its inline edit (within its file, or its whole
    /// workspace edit where it reaches further), its server command, or (holding its <c>data</c> and no command) the
    /// unresolved action to resolve when chosen.</summary>
    private static QuickFix? TryParseAction(JsonElement item, string path, TextSnapshot text, string root,
        Func<string, TextSnapshot?> textOf, Func<string, FileText?> storedOf, Func<string, int?> versionOf)
    {
        if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("title", out JsonElement title)
            || title.GetString() is not { Length: > 0 } said || said == IgnoreProblemsTitle
            || (item.TryGetProperty("disabled", out JsonElement disabled) && disabled.ValueKind == JsonValueKind.Object))
        {
            return null;
        }
        string? kind = item.TryGetProperty("kind", out JsonElement k) && k.ValueKind == JsonValueKind.String ? k.GetString() : null;
        bool preferred = item.TryGetProperty("isPreferred", out JsonElement p) && p.ValueKind == JsonValueKind.True;
        (string Command, JsonElement? Arguments)? command = ServerCommandOf(item);
        if (EditOf(item) is { } edit)
        {
            if (!WorkspaceEditPlanner.TryPlan(edit, root, textOf, storedOf, versionOf, out WorkspaceEditPlan? plan, out _)
                || plan is null)
            {
                return null;
            }
            if (plan.IsOnlyModificationOf(path))
            {
                return new QuickFix(said, kind, preferred, path, text, plan.Modified[0].Edits) { WorkspaceRoot = root, ServerCommand = command };
            }
            IReadOnlyList<TextEdit> here = plan.Modified.FirstOrDefault(m => PathNames.Same(m.Path, path))?.Edits ?? [];
            return new QuickFix(said, kind, preferred, path, text, here)
            {
                WorkspaceRoot = root,
                WorkspaceEdit = edit.Clone(),
                ServerCommand = command,
            };
        }
        if (command is { } run)
        {
            return new QuickFix(said, kind, preferred, path, text, []) { WorkspaceRoot = root, ServerCommand = run };
        }
        // Its edit comes when it is resolved; one that is only JDT LS's command to apply an edit stays out (above).
        if (!item.TryGetProperty("command", out _) && item.TryGetProperty("data", out JsonElement data)
            && data.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
        {
            return new QuickFix(said, kind, preferred, path, text, []) { WorkspaceRoot = root, Unresolved = item.Clone() };
        }
        return null;
    }

    /// <summary>The texts classification plans against: the open file as asked in, every other file as it reads on disk.</summary>
    private static Func<string, TextSnapshot?> OnDiskText(string path, TextSnapshot text) => candidate =>
        PathNames.Same(candidate, path) ? text : OnDiskStored(candidate) is { } stored ? TextSnapshot.From(stored.Text) : null;

    private static FileText? OnDiskStored(string candidate)
    {
        try { return File.Exists(candidate) ? FileText.Load(candidate) : null; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>A code action's server command (<c>workspace/executeCommand</c>), where it is only a command for the
    /// server: JDT LS's <c>java.apply.workspaceEdit</c> is excluded, its edit being inline.</summary>
    private static (string Command, JsonElement? Arguments)? ServerCommandOf(JsonElement item)
    {
        if (!item.TryGetProperty("command", out JsonElement command))
        {
            return null;
        }
        if (command.ValueKind == JsonValueKind.String)
        {
            // A bare LSP Command ({ title, command, arguments }): the item itself is the command.
            if (command.GetString() is not { Length: > 0 } bare || bare == ApplyEditCommand)
            {
                return null;
            }
            JsonElement? bareArguments = item.TryGetProperty("arguments", out JsonElement bareGiven) ? bareGiven.Clone() : null;
            return (bare, bareArguments);
        }
        if (command.ValueKind != JsonValueKind.Object
            || !command.TryGetProperty("command", out JsonElement name) || name.ValueKind != JsonValueKind.String
            || name.GetString() is not { Length: > 0 } named || named == ApplyEditCommand)
        {
            return null;
        }
        JsonElement? arguments = command.TryGetProperty("arguments", out JsonElement given) ? given.Clone() : null;
        return (named, arguments);
    }

    /// <summary>An action's workspace edit: its own, or the one argument of JDT LS's command to apply one; a bare command
    /// (an action that is only a command) when it is that one.</summary>
    private static JsonElement? EditOf(JsonElement item)
    {
        if (item.TryGetProperty("edit", out JsonElement edit) && edit.ValueKind == JsonValueKind.Object)
        {
            return edit;
        }
        JsonElement command = item.TryGetProperty("command", out JsonElement c) ? c : default;
        if (command.ValueKind == JsonValueKind.String)
        {
            command = item;
        }
        if (command.ValueKind == JsonValueKind.Object && command.TryGetProperty("command", out JsonElement name)
            && name.ValueKind == JsonValueKind.String && name.GetString() == ApplyEditCommand
            && command.TryGetProperty("arguments", out JsonElement arguments) && arguments.ValueKind == JsonValueKind.Array
            && arguments.GetArrayLength() > 0 && arguments[0].ValueKind == JsonValueKind.Object)
        {
            return arguments[0];
        }
        return null;
    }

    /// <summary>A workspace edit's changes to <paramref name="path"/>'s text, in order; null when it does anything else
    /// (changes another file, or creates, renames or deletes one), or when its edits overlap.</summary>
    internal static IReadOnlyList<TextEdit>? Edits(JsonElement edit, string path, TextSnapshot text)
    {
        List<TextEdit> edits = [];
        bool Add(string uri, JsonElement changes)
        {
            if (ServerAddress.PathOf(uri) is not { } named || !PathNames.Same(named, path)
                || changes.ValueKind != JsonValueKind.Array)
            {
                return false;
            }
            foreach (JsonElement change in changes.EnumerateArray())
            {
                if (!change.TryGetProperty("range", out JsonElement range) || !change.TryGetProperty("newText", out JsonElement newText)
                    || newText.ValueKind != JsonValueKind.String)
                {
                    return false;
                }
                edits.Add(JvmSemanticEdits.Edit(text, range, newText.GetString()!));
            }
            return true;
        }

        if (edit.TryGetProperty("documentChanges", out JsonElement documentChanges) && documentChanges.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement change in documentChanges.EnumerateArray())
            {
                if (change.TryGetProperty("kind", out _) || !change.TryGetProperty("textDocument", out JsonElement document)
                    || !document.TryGetProperty("uri", out JsonElement uri) || uri.GetString() is not { } named
                    || !change.TryGetProperty("edits", out JsonElement changes) || !Add(named, changes))
                {
                    return null;
                }
            }
        }
        else if (edit.TryGetProperty("changes", out JsonElement byFile) && byFile.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty file in byFile.EnumerateObject())
            {
                if (!Add(file.Name, file.Value))
                {
                    return null;
                }
            }
        }
        else
        {
            return null;
        }
        // Edits at one place apply in the order given, so the sort keeps that order among them.
        List<TextEdit> ordered = [.. edits.Select((e, i) => (e, i)).OrderBy(x => x.e.Start).ThenBy(x => x.i).Select(x => x.e)];
        for (int i = 1; i < ordered.Count; i++)
        {
            if (ordered[i].Start < ordered[i - 1].Start + ordered[i - 1].Length)
            {
                return null;
            }
        }
        return ordered;
    }
}
