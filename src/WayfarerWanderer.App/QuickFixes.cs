using System.Text.Json;
using Passenger.Core;
using Passenger.Text;

namespace WayfarerWanderer.App;

/// <summary>A code action a language server offers where the caret or a squiggle is (<c>textDocument/codeAction</c>),
/// kept only when its edits change nothing but the file it was asked for: its title, its kind (<c>quickfix</c>,
/// <c>refactor.extract</c>, …), whether the server prefers it, and the edits to that file's text as it was asked in. One
/// whose edits the server works out only when it is chosen has none yet, and <see cref="Unresolved"/> holds what to hand
/// back for them (<c>codeAction/resolve</c>).</summary>
public sealed record QuickFix(string Title, string? Kind, bool Preferred, string Path, TextSnapshot Text, IReadOnlyList<TextEdit> Edits)
{
    /// <summary>The action as the server gave it, to resolve for its edit; null once it carries its edits.</summary>
    public JsonElement? Unresolved { get; init; }

    /// <summary>Whether it fixes a problem, as the card offers, rather than reworks code that is fine.</summary>
    public bool FixesProblem => Kind is null || Kind == "quickfix" || Kind.StartsWith("quickfix.", StringComparison.Ordinal);

    /// <summary>The kind in words, as the list of them shows it after its title.</summary>
    public string KindSaid => Kind switch
    {
        null => "Quick fix",
        _ when FixesProblem => "Quick fix",
        _ when Kind.StartsWith("refactor", StringComparison.Ordinal) => "Refactor",
        _ when Kind.StartsWith("source", StringComparison.Ordinal) => "Source",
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
    /// <paramref name="text"/> that Wayfarer can apply, fixes first and the server's preferred one first among them: those
    /// carrying their edit (or JDT LS's command to apply one) whose edit changes only that file's text, and those the
    /// server works out when chosen (<see cref="QuickFix.Unresolved"/>). One that runs a command on the server, creates,
    /// renames or deletes a file, or changes another file is left out.</summary>
    public static IReadOnlyList<QuickFix> Parse(JsonElement answer, string path, TextSnapshot text)
    {
        if (answer.ValueKind != JsonValueKind.Array)
        {
            return [];
        }
        List<QuickFix> fixes = [];
        foreach (JsonElement item in answer.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("title", out JsonElement title)
                || title.GetString() is not { Length: > 0 } said || said == IgnoreProblemsTitle
                || (item.TryGetProperty("disabled", out JsonElement disabled) && disabled.ValueKind == JsonValueKind.Object))
            {
                continue;
            }
            string? kind = item.TryGetProperty("kind", out JsonElement k) && k.ValueKind == JsonValueKind.String ? k.GetString() : null;
            bool preferred = item.TryGetProperty("isPreferred", out JsonElement p) && p.ValueKind == JsonValueKind.True;
            if (EditOf(item) is not { } edit)
            {
                // Its edit comes when it is resolved; one that is only a command for the server stays out.
                if (!item.TryGetProperty("command", out _) && item.TryGetProperty("data", out JsonElement data)
                    && data.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
                {
                    fixes.Add(new QuickFix(said, kind, preferred, path, text, []) { Unresolved = item.Clone() });
                }
                continue;
            }
            if (EditsOrNull(edit, path, text) is { Count: > 0 } edits)
            {
                fixes.Add(new QuickFix(said, kind, preferred, path, text, edits));
            }
        }
        return [.. fixes.OrderBy(f => f.FixesProblem ? 0 : 1).ThenBy(f => f.Preferred ? 0 : 1)];
    }

    /// <summary><paramref name="fix"/> with the edits of the server's <c>codeAction/resolve</c> answer for it; null when
    /// the answer changes anything but its file's text, or nothing.</summary>
    public static QuickFix? Resolved(QuickFix fix, JsonElement answer) =>
        answer.ValueKind == JsonValueKind.Object && EditOf(answer) is { } edit && EditsOrNull(edit, fix.Path, fix.Text) is { Count: > 0 } edits
            ? fix with { Edits = edits, Unresolved = null }
            : null;

    private static IReadOnlyList<TextEdit>? EditsOrNull(JsonElement edit, string path, TextSnapshot text)
    {
        try
        {
            return Edits(edit, path, text);
        }
        catch (Exception error) when (error is InvalidDataException or FormatException or InvalidOperationException or KeyNotFoundException)
        {
            return null;
        }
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
            if (!Uri.TryCreate(uri, UriKind.Absolute, out Uri? location) || !location.IsFile || !PathNames.Same(location.LocalPath, path)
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
