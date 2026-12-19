// After Passenger 72f86ac4 CSharp/CodeCompletion.Templates.cs and CodeCompletion.Surround.cs (MIT,
// notices/Passenger/LICENSE): live templates (a shortcut and Tab, or one chosen from completion), postfix
// templates after an expression's dot, and Surround With, for Java and Kotlin over the language servers'
// own completion. The templates in force are Settings' (TemplateSet.Of).
using System.Text.Json;
using Avalonia.Input;
using Avalonia.Interactivity;
using Passenger.Editor;
using Passenger.Text;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Editors;
using WayfarerWanderer.App.Shell.Navigation;
using A = WayfarerWanderer.App.Shell.AppActions;

namespace WayfarerWanderer.App;

/// <summary>Live templates, postfix templates and Surround With: a shortcut and Tab becomes its template, its
/// variables worked out by their macros where it goes; a postfix template after an expression's dot wraps that
/// expression; Surround With offers the templates that fit the code chosen (or the caret's statement) around
/// it, filled in from its first variable.</summary>
public sealed partial class EditorWindow
{
    /// <summary>The templates in force, as Settings leaves them.</summary>
    public TemplateSet Templates => TemplateSet.Of(SettingsKept.Value);

    private static string? TemplateLanguage(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".java" => "java",
        ".kt" or ".kts" => "kotlin",
        _ => null,
    };

    private void AddTemplates()
    {
        Actions.Registry.Add(new IdeAction(A.SurroundWith, "Surround With…", "Code", _ => ShowSurroundWith())
        {
            WhyNot = _ => SourcePath is null || !Editor.IsVisible ? Refusals.NoFile
                : Editor.IsReadOnly ? Editor.ReadOnlyWhy?.Shown ?? "The file is read-only"
                : TemplateLanguage(SourcePath) is null ? "Surround With surrounds Java and Kotlin code"
                : null,
            Words = ["Surround"],
        });
        splits.ForEachEditor(editor => editor.AddHandler(KeyDownEvent, OnTemplateTab, RoutingStrategies.Tunnel));
    }

    /// <summary>Tab after a live template's shortcut, or after a postfix template's name following its
    /// expression's dot, expands it in place of the word (or the expression, dot and name); with the completion
    /// list open, in a snippet, or renaming, Tab is theirs.</summary>
    private void OnTemplateTab(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Tab || e.KeyModifiers != KeyModifiers.None || e.Handled
            || completionPopup is { IsOpen: true } || Editor.IsInSnippet || inlineRename is not null
            || SourcePath is not { } path || !Editor.IsVisible || Editor.IsReadOnly
            || Editor.Selections.Count != 1 || !Editor.Selections.Primary.IsEmpty
            || TemplateLanguage(path) is not { } language)
        {
            return;
        }
        TextSnapshot snapshot = Editor.Document.Snapshot;
        int caret = Editor.Selections.Primary.Caret;
        int start = CompletionModel.WordStart(snapshot, caret);
        if (start < caret && TryExpandAt(snapshot, path, language, start, caret))
        {
            e.Handled = true;
        }
    }

    /// <summary>Expands the postfix template or live template the word ending at the caret names; whether one
    /// did. Postfix first, as the word after a dot is its expression's to wrap.</summary>
    private bool TryExpandAt(TextSnapshot snapshot, string path, string language, int start, int caret)
    {
        string word = snapshot.GetText(start, caret - start);
        string text = snapshot.ToString();
        if (start > 0 && snapshot[start - 1] == '.'
            && LiveTemplates.ExpressionBefore(text, start - 1, language == "kotlin") is { } expr
            && Templates.PostfixFor(language).FirstOrDefault(t => t.Name == word
                && (!t.Statement || LiveTemplates.WholeStatement(text, expr))) is { } postfix)
        {
            ExpandPostfix(postfix, expr, caret);
            return true;
        }
        // A live template only where its scope stands, and never in a string or comment.
        if (Templates.In(language).FirstOrDefault(t => t.Abbreviation == word
                && LiveTemplates.AvailableAt(text, start, t.Scope, language == "kotlin")) is not { } template)
        {
            return false;
        }
        ExpandLive(template, start, caret);
        return true;
    }

    /// <summary>Puts a live template over its shortcut and starts filling it in: its lines indented as the line
    /// it is on and its tabs the file's indentation.</summary>
    private void ExpandLive(LiveTemplate template, int start, int end)
    {
        TextSnapshot text = Editor.Document.Snapshot;
        int lineStart = text.GetLineStart(text.GetLineFromOffset(start));
        string before = text.GetText(lineStart, start - lineStart);
        string indent = before[..(before.Length - before.TrimStart().Length)];
        Editor.InsertSnippet(new TextRange(start, end - start),
            Snippet.Parse(template.Text, Values(template, end), indent, Editor.Indent.Unit));
    }

    /// <summary>A postfix template around one expression, in place of it, the dot and the name typed after
    /// it.</summary>
    private void ExpandPostfix(PostfixTemplate template, PostfixExpression expression, int caret)
    {
        TextSnapshot text = Editor.Document.Snapshot;
        int lineStart = text.GetLineStart(text.GetLineFromOffset(expression.Start));
        string before = text.GetText(lineStart, expression.Start - lineStart);
        string indent = before[..(before.Length - before.TrimStart().Length)];
        SnippetVariable[] variables = [.. template.Defaults.Select(d =>
            new SnippetVariable(d.Key, d.Value == "$name" ? expression.Name : d.Value))];
        string written = template.Text.Replace("$EXPR$", expression.Text.Replace("$", "$$", StringComparison.Ordinal), StringComparison.Ordinal);
        Editor.InsertSnippet(new TextRange(expression.Start, caret - expression.Start),
            Snippet.Parse(written, variables, indent, Editor.Indent.Unit));
    }

    /// <summary>A template's variables as they go in at an offset, in its order: each its macro's value there
    /// (empty with none), a stop for Tab while it is editable.</summary>
    private SnippetVariable[] Values(LiveTemplate template, int at)
    {
        TemplateSite site = SiteAt(at);
        return [.. template.VariablesInText().Select(variable =>
            new SnippetVariable(variable.Name, LiveTemplates.ValueOf(variable, site), variable.Editable))];
    }

    private TemplateSite SiteAt(int at)
    {
        TextSnapshot snapshot = Editor.Document.Snapshot;
        string? type = null;
        if (SourcePath is { } path
            && CodeStructure.QualifiedName(snapshot.ToString(), at, TemplateLanguage(path) != "kotlin", TemplateLanguage(path) == "kotlin") is { } qualified)
        {
            string[] parts = qualified.Split('.');
            type = parts.Length >= 3 ? parts[^2] : parts[^1];
        }
        return new TemplateSite(type, SourcePath, snapshot.GetLineFromOffset(Math.Min(at, snapshot.Length)) + 1);
    }

    /// <summary>The live and postfix templates completion offers for <paramref name="path"/> at the caret: each
    /// a snippet item of its own (the template's, marked by its key for <see cref="AcceptCompletionAsync"/> to
    /// expand by <see cref="Snippet.Parse"/>), after the server's own; postfix ones only where a word follows
    /// the expression's dot, and only while Postfix Completion shows them in the list.</summary>
    private IReadOnlyList<CompletionChoice> LocalTemplateChoices(TextSnapshot snapshot, string path, int wordStart, int caret, int firstIndex)
    {
        if (TemplateLanguage(path) is not { } language)
        {
            return [];
        }
        List<CompletionChoice> choices = [];
        int index = firstIndex;
        string contextText = snapshot.ToString();
        foreach (LiveTemplate template in Templates.In(language)
            .Where(t => LiveTemplates.AvailableAt(contextText, wordStart, t.Scope, language == "kotlin")))
        {
            JsonElement item = ChoiceJson(item =>
            {
                item["label"] = template.Abbreviation;
                item["kind"] = 15;
                item["detail"] = template.Description;
                item["filterText"] = template.Abbreviation;
                item["sortText"] = "zzzz-" + template.Abbreviation;
                item["insertTextFormat"] = 2;
                item["insertText"] = template.Text;
                item["wayfarerTemplate"] = template.Key;
            });
            choices.Add(new CompletionChoice(item, template.Abbreviation, template.Description, template.Abbreviation,
                "zzzz-" + template.Abbreviation, 15, index++));
        }
        string typed = snapshot.GetText(wordStart, caret - wordStart);
        if (Templates.PostfixInCompletion && typed.Length > 0 && wordStart > 0 && snapshot[wordStart - 1] == '.'
            && LiveTemplates.ExpressionBefore(contextText, wordStart - 1, language == "kotlin") is { } expr)
        {
            string text = contextText;
            foreach (PostfixTemplate postfix in Templates.PostfixFor(language))
            {
                if (postfix.Statement && !LiveTemplates.WholeStatement(text, expr))
                {
                    continue;
                }
                JsonElement item = ChoiceJson(item =>
                {
                    item["label"] = "." + postfix.Name;
                    item["kind"] = 15;
                    item["detail"] = postfix.Example;
                    item["filterText"] = postfix.Name;
                    item["sortText"] = "zzzz-postfix-" + postfix.Name;
                    item["insertTextFormat"] = 2;
                    item["insertText"] = postfix.Text;
                    item["wayfarerPostfix"] = $"{postfix.Language}:{postfix.Name}";
                });
                choices.Add(new CompletionChoice(item, "." + postfix.Name, postfix.Example, postfix.Name,
                    "zzzz-postfix-" + postfix.Name, 15, index++));
            }
        }
        return choices;
    }

    private static JsonElement ChoiceJson(Action<System.Text.Json.Nodes.JsonObject> fill)
    {
        System.Text.Json.Nodes.JsonObject item = [];
        fill(item);
        return JsonDocument.Parse(item.ToJsonString()).RootElement.Clone();
    }

    /// <summary>Surround With: the templates that fit the code chosen (or the caret's statement), each with its
    /// digit; the one chosen goes around that code and is filled in as a live template, from its first variable
    /// to where it leaves the caret. The panel shown, for tests.</summary>
    public SurroundPopup? ShowSurroundWith()
    {
        if (SourcePath is not { } path || !Editor.IsVisible || Editor.IsReadOnly || TemplateLanguage(path) is not { } language)
        {
            StatusText = SourcePath is null || !Editor.IsVisible ? Refusals.NoFile
                : Editor.IsReadOnly ? Editor.ReadOnlyWhy?.Shown ?? "The file is read-only"
                : "Surround With surrounds Java and Kotlin code";
            return null;
        }
        (TextRange Range, SurroundScope Kind) = SurroundTargetOf(path);
        IReadOnlyList<LiveTemplate> offered = Templates.Around(language, Kind);
        if (offered.Count == 0)
        {
            StatusText = "Nothing to surround here";
            return null;
        }
        SurroundPopup popup = new(offered);
        ShowSearch(popup, popup, chosen =>
        {
            if (chosen is not null)
            {
                Surround(chosen, Range);
            }
        });
        return popup;
    }

    /// <summary>What Surround With surrounds: the selection, or with nothing chosen the statement at the caret
    /// (else its line); whether it stands as statements, whole lines or an expression.</summary>
    private (TextRange Range, SurroundScope Kind) SurroundTargetOf(string path)
    {
        TextSnapshot snapshot = Editor.Document.Snapshot;
        Selection now = Editor.Selections.Primary;
        if (!now.IsEmpty)
        {
            TextRange range = now.Range;
            bool wholeLines = WholeLines(snapshot, range);
            SurroundScope kind = wholeLines ? SurroundScope.Lines
                : snapshot.GetLineFromOffset(range.Start) != snapshot.GetLineFromOffset(Math.Max(range.Start, range.End - 1))
                    ? SurroundScope.Statements
                    : SurroundScope.Expression;
            return (range, kind);
        }
        string text = snapshot.ToString();
        bool kotlin = TemplateLanguage(path) == "kotlin";
        int caret = now.Caret;
        CodeStructure.Block? block = CodeStructure.BlockAround(text, caret, kotlin);
        IReadOnlyList<CodeStructure.Statement> siblings = CodeStructure.Statements(text, block?.Open + 1 ?? 0, block?.Close ?? text.Length, !kotlin, kotlin);
        foreach (CodeStructure.Statement sibling in siblings)
        {
            if (sibling.Start <= caret && caret <= sibling.End)
            {
                return (new TextRange(sibling.Start, sibling.End - sibling.Start), SurroundScope.Statements);
            }
        }
        int line = snapshot.GetLineFromOffset(caret);
        LineSpan span = snapshot.GetLine(line);
        return (new TextRange(span.Start, span.Length), SurroundScope.Lines);
    }

    private static bool WholeLines(TextSnapshot snapshot, TextRange range)
    {
        int startLine = snapshot.GetLineFromOffset(range.Start);
        int lineStart = snapshot.GetLineStart(startLine);
        for (int i = lineStart; i < range.Start; i++)
        {
            if (!char.IsWhiteSpace(snapshot[i]))
            {
                return false;
            }
        }
        int endLine = snapshot.GetLineFromOffset(Math.Min(range.End, snapshot.Length));
        int end = snapshot.GetLine(endLine).End;
        return range.End >= end || range.End == snapshot.GetLine(endLine).Start;
    }

    /// <summary>A surround template over code: its lines after the first written relative to its first line's
    /// indentation, which the template's lines take.</summary>
    private void Surround(LiveTemplate template, TextRange range)
    {
        // A template with no $SELECTION$ would throw the chosen code away: never put it over the selection.
        if (!template.Text.Contains("$SELECTION$", StringComparison.Ordinal))
        {
            StatusText = "Nothing to surround here";
            return;
        }
        TextSnapshot text = Editor.Document.Snapshot;
        int lineStart = text.GetLineStart(text.GetLineFromOffset(range.Start));
        int indented = lineStart;
        while (indented < range.Start && text[indented] is ' ' or '\t')
        {
            indented++;
        }
        string indent = text.GetText(lineStart, indented - lineStart);
        string[] lines = text.GetText(range).Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        for (int i = 1; i < lines.Length; i++)
        {
            int strip = 0;
            while (strip < indent.Length && strip < lines[i].Length && lines[i][strip] is ' ' or '\t')
            {
                strip++;
            }
            lines[i] = lines[i][strip..];
        }
        Editor.InsertSnippet(range, Snippet.Parse(template.Text, Values(template, range.Start), indent, Editor.Indent.Unit, string.Join('\n', lines)));
    }
}
