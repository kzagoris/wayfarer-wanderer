using System.Text.Json;
using Passenger.Core;
using Passenger.Editor;
using Passenger.Text;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Workspace;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App;

/// <summary>Reformat Code (Ctrl+Alt+L in IntelliJ IDEA's keymap), as its language server lays the file out: Java by JDT LS
/// with Wayfarer's IntelliJ-style profile (<see cref="JvmLanguageConfiguration"/>), Kotlin by kotlin-lsp, IntelliJ's own formatter. With
/// a selection, the lines it touches (the whole file, said, where the server formats no range); without, the whole file.
/// The server is asked of the text as it reads when asked, with the file's indentation and .editorconfig; its answer is
/// carried through what is typed meanwhile and applied as one undo step, or refused where the text it changes was itself
/// changed.</summary>
public sealed partial class EditorWindow
{
    private void AddReformat()
    {
        Actions.Registry.Add(new IdeAction(AppActions.Reformat, "Reformat Code", "Code", _ => IdeErrors.Observe(ReformatAsync()))
        {
            WhyNot = _ => SourcePath is not { } path || !Editor.IsVisible ? "No file is open"
                : Language(path) is null && !LaysOutSql(path) ? "Reformat Code lays out Java, Kotlin and SQL files"
                : null,
            Words = ["Format", "Format Document", "Format Selection", "Reformat File", "Code Style"],
        });
    }

    /// <summary>Reformat Code on the file shown: the selected lines, else the whole file; what it came to said in the
    /// status bar.</summary>
    public async Task ReformatAsync()
    {
        if (Editor.IsVisible && ShownFile is { } sql && LaysOutSql(sql.Path))
        {
            await ReformatSqlAsync(sql);
            return;
        }
        if (SourcePath is not { } path || !Editor.IsVisible || ShownFile is not { } file || Language(path) is not { } language)
        {
            return;
        }
        const string What = "Reformat Code";
        TextDocument document = file.Text;
        if (document.IsReadOnly)
        {
            StatusText = $"{What} was not applied: {file.Name} is read-only";
            return;
        }
        if (!SemanticAvailable())
        {
            StatusText = $"{What} is available once the folder is trusted and its project read";
            return;
        }
        CodeEditor editor = Editor;
        Selection selected = editor.Selections.Primary;
        TextRange? lines = selected.IsEmpty ? null : Reformatting.Lines(document.Snapshot, selected.Range);
        IReadOnlyDictionary<string, object> options = Reformatting.Options(file.Indentation.Options, file.Conventions);
        string? was = StatusText;
        StatusText = $"Reformatting {file.Name}…";
        try
        {
            (ChangeTracker asked, JsonElement answer, TextRange? within, string? note, string? fallback) = await AskFormatAsync(path, language, document, lines, options, semanticLifetime.Token);
            using (asked)
            {
                if (SourcePath != path || !Shows(editor, document))
                {
                    StatusText = was;
                    return;
                }
                StatusText = Applied(asked, answer, within, file) + note;
                MarkFormatterFallbackSaid(fallback);
            }
        }
        catch (Exception error) when (error is OperationCanceledException or IOException or InvalidOperationException or JsonException
            or TimeoutException or InvalidDataException or KeyNotFoundException or NotSupportedException)
        {
            StatusText = error is NotSupportedException ? error.Message : $"{What} failed: {error.Message}";
        }
    }

    /// <summary>Whether a file's statements are laid out here, by no language server.</summary>
    private static bool LaysOutSql(string path) =>
        Shell.Languages.Language.ForPath(path) is var language && (language == Shell.Languages.Language.Sql || language == Shell.Languages.Language.Cql);

    private async Task<string> ReformatOnSaveAsync(OpenDocument file)
    {
        string path = file.Path;
        string skipped = $"{file.Name} was not reformatted";
        if (Language(path) is not { } language)
            return $"{skipped}: Reformat Code supports Java and Kotlin files";
        if (file.Text.IsReadOnly)
            return $"{skipped}: the file is read-only";
        if (!SemanticAvailable(path))
            return semanticBusy ? $"{skipped}: the language service is busy"
                : $"{skipped}: the file must belong to a trusted, loaded project";

        CancellationToken lifetime = semanticLifetime.Token;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        deadline.CancelAfter(TimeSpan.FromSeconds(3));
        try
        {
            var options = Reformatting.Options(file.Indentation.Options, file.Conventions);
            // Its fallback note is not shown of a save, so it is not recorded as said here: the next
            // Reformat Code still says it.
            var (asked, answer, within, _, _) = await AskFormatAsync(path, language, file.Text, null, options, deadline.Token);
            using (asked)
            {
                deadline.Token.ThrowIfCancellationRequested();
                if (FindOpenDocument(path) != file.Text || !file.IsModified)
                    return $"{skipped}: the file was moved, closed or saved meanwhile";
                return Applied(asked, answer, within, file, skipped);
            }
        }
        catch (OperationCanceledException) when (!lifetime.IsCancellationRequested && deadline.IsCancellationRequested)
        {
            return $"{skipped}: the language server took longer than 3 seconds";
        }
        catch (Exception error)
        {
            return $"{skipped}: {error.Message}";
        }
    }

    /// <summary>The server's layout of the file, or of <paramref name="lines"/>, asked of the text it was last sent, which
    /// is the text as it reads now: what was typed since then is followed from that text (the tracker returned), so the
    /// answer can be carried onto the text as it is once it comes. The lines laid out (null for the whole file), and what to
    /// add to what is said: that the whole file was, where the server formats no range.</summary>
    private async Task<(ChangeTracker Asked, JsonElement Answer, TextRange? Within, string? Note, string? Fallback)> AskFormatAsync(string path, string language,
        TextDocument document, TextRange? lines, IReadOnlyDictionary<string, object> options, CancellationToken cancel)
    {
        JvmLanguageClient client = await LanguageClientAsync(path, cancel).WaitAsync(cancel);
        string? fallback = null;
        bool fallbackNew = false;
        if (language == "java")
        {
            // The formatter file is checked again before the reformat: gone, its fallback is pushed and said
            // (once, in what is said of the reformat, recorded as said only where a caller shows it); returned,
            // the file is pushed again. The session checks too, for callers with no window.
            fallback = await client.RefreshFormatterAsync(cancel);
            fallbackNew = FormatterFallbackPending(fallback);
        }
        string server = language == "kotlin" ? "the Kotlin language server" : "the Java language server";
        // Sent as it reads, so the answer's places are in this text; typing since asks for the newer text first.
        for (int tries = 0; ; tries++)
        {
            if (LanguageSession.SentText(path) is { } sent && sent.Text == document.Snapshot.ToString())
            {
                break;
            }
            if (tries == 3)
            {
                throw new InvalidOperationException("the file kept changing while it was sent to its language server");
            }
            await LanguageClientAsync(path, cancel).WaitAsync(cancel);
        }
        ChangeTracker asked = new(document);
        try
        {
            TextSnapshot text = asked.Snapshot;
            TextPosition? start = lines is { } selected ? text.GetPosition(selected.Start) : null;
            TextPosition? end = lines is { } whole ? text.GetPosition(whole.End) : null;
            (JsonElement answer, bool ranged) = await LanguageSession.FormatAsync(path,
                start?.Line, start?.Column, end?.Line, end?.Column, options, cancel).WaitAsync(cancel);
            string? note = lines is not null && !ranged ? $", the whole file: {server} formats no selection" : null;
            if (fallbackNew)
            {
                note = (note ?? string.Empty) + $"; the Java formatter file could not be read: {fallback}. IntelliJ IDEA's style is used.";
            }
            return (asked, answer, ranged ? lines : null, note, fallbackNew ? fallback : null);
        }
        catch
        {
            asked.Dispose();
            throw;
        }
    }

    /// <summary>A format answer applied to the text as it is now, as one undo step, the carets carried through it; what it
    /// came to, for the status bar.</summary>
    private string Applied(ChangeTracker asked, JsonElement answer, TextRange? within, OpenDocument file, string refusal = "Reformat Code was not applied")
    {
        TextDocument document = asked.Document;
        List<TextEdit> laid = Reformatting.Edits(asked.Snapshot, answer, document.LineEnding, file.Indentation.Options, within);
        if (laid.Count == 0)
        {
            return within is null ? $"{file.Name} is already formatted" : "The selected lines are already formatted";
        }
        if (document.IsReadOnly)
        {
            return $"Reformat Code was not applied: {file.Name} is read-only";
        }
        if (asked.Map(laid) is not { } mapped)
        {
            return $"{refusal}: the code it changes was edited meanwhile";
        }
        bool shown = EditorShowing(document) is not null;
        var view = EditorTabs.ViewOf(file);
        SelectionSet before = CaretsIn(file);
        SelectionSet after = TextEditing.MapThrough(before, mapped);
        document.BreakUndoGroup();
        document.Edit(mapped, before, after);
        if (!shown) EditorTabs.Remember(file, after, view.Scroll);
        document.BreakUndoGroup();
        return within is null ? $"Reformatted {file.Name}" : "Reformatted the selected lines";
    }
}
