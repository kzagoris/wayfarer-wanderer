using System.Text.Json;
using Avalonia.Input;
using Avalonia.Threading;
using Passenger.Core;
using Passenger.Editor;
using Passenger.Text;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App;

/// <summary>Rename Symbol in the editor, as IntelliJ IDEA renames in place: the name under the caret and its uses in the
/// file (the server's highlights of it) are boxed and selected together, so what is typed renames each one as it goes.
/// Enter saves the open files, puts the old name back and renames the symbol across the workspace through its language
/// server; Escape, or a caret moved off the name, puts the old name back and renames nothing.</summary>
public sealed partial class EditorWindow
{
    private InlineRename? inlineRename;

    /// <summary>How long Rename waits for the server's highlights of the name before boxing the name alone.</summary>
    internal static TimeSpan InlineRenameHighlightWait { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>Whether a name is being renamed in the editor: for tests.</summary>
    internal bool IsRenamingInline => inlineRename is not null;

    /// <summary>A rename being typed: the document and its text before it, the name and where it began, and where the
    /// document's history stood, so its edits are taken back as one.</summary>
    private sealed record InlineRename(string Path, TextDocument Document, TextSnapshot Before, string OldName, int NameStart,
        int CaretInName, long UndoPlace, object? UndoBefore);

    /// <summary>Boxes the name under the caret (or the name selected) and its uses in the file, all selected for typing.</summary>
    private async Task StartInlineRenameAsync()
    {
        if (inlineRename is not null || SourcePath is not { } path)
            return;
        CodeEditor editor = Editor;
        TextDocument document = editor.Document;
        TextSnapshot text = document.Snapshot;
        Selection chosen = Editor.Selections.Primary;
        if (NameAt(text, chosen) is not { } name)
        {
            StatusText = "Put the caret on a name to rename it.";
            return;
        }
        string oldName = text.GetText(name);
        List<TextRange> places = [name];
        CancellationToken lifetime = semanticLifetime.Token;
        using (CancellationTokenSource asking = CancellationTokenSource.CreateLinkedTokenSource(lifetime))
        {
            asking.CancelAfter(InlineRenameHighlightWait);
            try
            {
                JvmLanguageClient client = await LanguageClientAsync(path, asking.Token);
                JsonElement highlights = await client.RequestAsync("textDocument/documentHighlight",
                    new { textDocument = DocumentId(path), position = Point(text.GetPosition(name.Start)) }, asking.Token);
                places = UsesOfName(text, name, highlights);
            }
            catch (Exception error) when (!lifetime.IsCancellationRequested &&
                error is OperationCanceledException or IOException or InvalidOperationException or InvalidDataException or KeyNotFoundException)
            {
                // No highlights in time (a server still starting, or none answering): the name alone is renamed in place.
            }
        }
        // Typed over, moved off or shown another file meanwhile: the rename asked for is not the one in front of you.
        if (lifetime.IsCancellationRequested || inlineRename is not null || SourcePath != path || !Shows(editor, document) ||
            !ReferenceEquals(document.Snapshot, text) || Editor.Selections.Primary.Anchor != chosen.Anchor || Editor.Selections.Primary.Caret != chosen.Caret)
            return;
        CloseCompletion();
        document.BreakUndoGroup();
        inlineRename = new(path, document, text, oldName, name.Start, Math.Clamp(chosen.Caret - name.Start, 0, name.Length),
            document.UndoPlace, document.NextUndo);
        Editor.EditTogether(places);
        StatusText = "Rename " + oldName + ": Enter renames it everywhere, Escape cancels.";
    }

    /// <summary>The name a selection is, or the one the caret is in or touches: letters, digits, '_' and '$', not begun by a
    /// digit; null where there is none.</summary>
    internal static TextRange? NameAt(TextSnapshot text, Selection chosen)
    {
        static bool Part(char c) => char.IsLetterOrDigit(c) || c is '_' or '$';
        int start = chosen.Start, end = chosen.End;
        if (chosen.IsEmpty)
        {
            while (start > 0 && Part(text[start - 1])) start--;
            while (end < text.Length && Part(text[end])) end++;
        }
        if (end - start is 0 or > 256 || char.IsDigit(text[start]))
            return null;
        for (int i = start; i < end; i++)
            if (!Part(text[i]))
                return null;
        return TextRange.FromBounds(start, end);
    }

    /// <summary>The name and its uses among the server's highlights, the name first: only places that read as the name does,
    /// and the name alone when the highlights are not of it.</summary>
    internal static List<TextRange> UsesOfName(TextSnapshot text, TextRange name, JsonElement highlights)
    {
        List<TextRange> places = [name];
        if (highlights.ValueKind != JsonValueKind.Array)
            return places;
        string written = text.GetText(name);
        List<TextRange> uses = [];
        foreach (JsonElement highlight in highlights.EnumerateArray())
        {
            TextEdit place = JvmSemanticEdits.Edit(text, highlight.GetProperty("range"), "");
            TextRange range = new(place.Start, place.Length);
            if (range.Length == name.Length && text.GetText(range) == written && !uses.Contains(range))
                uses.Add(range);
        }
        if (!uses.Contains(name))
            return places;
        places.AddRange(uses.Where(r => r != name).OrderBy(r => r.Start));
        return places;
    }

    /// <summary>Enter, Escape and Tab while a name is renamed in place: true when the key was the rename's.</summary>
    private bool TakeInlineRenameKey(KeyEventArgs args)
    {
        if (inlineRename is null || args.KeyModifiers != KeyModifiers.None)
            return false;
        switch (args.Key)
        {
            case Key.Enter:
                CommitInlineRename();
                return true;
            case Key.Escape:
                EndInlineRename(putCaretBack: true);
                return true;
            case Key.Tab:
                // A template's Tab would step past its only variable and end it: here it does nothing.
                return true;
        }
        return false;
    }

    /// <summary>The rename ended by the editor (the caret left the name, another file shown): the old name put back.</summary>
    private void FollowInlineRename()
    {
        if (inlineRename is not null && !Editor.IsInSnippet)
            Dispatcher.UIThread.Post(() =>
            {
                if (inlineRename is not null && !Editor.IsInSnippet)
                    EndInlineRename(putCaretBack: false);
            });
    }

    /// <summary>Takes back what was typed, as its document's history allows, and ends the rename; the new name typed, or
    /// null where it ended already.</summary>
    private string? EndInlineRename(bool putCaretBack)
    {
        if (inlineRename is not { } rename)
            return null;
        inlineRename = null;
        string typed = rename.OldName;
        if (ReferenceEquals(Editor.Document, rename.Document) && Editor.IsInSnippet)
        {
            if (Editor.SnippetPlaces is [var place, ..] && place.End <= rename.Document.Snapshot.Length)
                typed = rename.Document.Snapshot.GetText(place);
            Editor.StopSnippet();
        }
        TextDocument document = rename.Document;
        if (!ReferenceEquals(document.Snapshot, rename.Before))
        {
            document.JoinUndoSince(rename.UndoPlace);
            if (!ReferenceEquals(document.NextUndo, rename.UndoBefore) && document.Undo() is not null &&
                document.Snapshot.ToString() != rename.Before.ToString())
                document.Redo();
            // Its history no longer reaches back to the rename's start (it was undone past it): the text is put back as an edit.
            if (document.Snapshot.ToString() != rename.Before.ToString())
                document.SetText(rename.Before.ToString(), SelectionSet.Single(0));
        }
        if (putCaretBack && ReferenceEquals(Editor.Document, document))
            Editor.Selections = SelectionSet.Single(Math.Min(rename.NameStart + rename.CaretInName, document.Snapshot.Length));
        if (StatusText?.StartsWith("Rename " + rename.OldName + ":", StringComparison.Ordinal) == true)
            StatusText = null;
        return typed;
    }

    /// <summary>Enter: the old name back, the open files saved, and the symbol renamed across the workspace.</summary>
    private void CommitInlineRename()
    {
        InlineRename rename = inlineRename!;
        string newName = EndInlineRename(putCaretBack: true) ?? rename.OldName;
        if (newName == rename.OldName)
            return;
        if (newName.Length == 0 || newName.Any(char.IsWhiteSpace))
        {
            StatusText = "A name cannot be empty or hold spaces.";
            return;
        }
        if (SaveAllModified() is { } refused)
        {
            StatusText = refused;
            return;
        }
        TextPosition at = rename.Before.GetPosition(rename.NameStart);
        UnawaitedWork.Observe(RunSemanticAsync(async () =>
        {
            string renaming = "Renaming " + rename.OldName + " to " + newName + "…";
            StatusText = renaming;
            IReadOnlyDictionary<string, TextEdit[]>? applied;
            try
            {
                applied = await RenameSymbolAsync(rename.Path, at, newName, rename.OldName);
            }
            finally
            {
                if (StatusText == renaming) StatusText = null;
            }
            if (applied is null)
                return;
            StatusText = "Renamed " + rename.OldName + " to " + newName + (applied.Count == 1 ? "." : $" in {applied.Count} files.");
            // The caret where it was in the name, wherever the edits before it moved the name to.
            if (SourcePath == rename.Path && applied.TryGetValue(rename.Path, out TextEdit[]? edits))
            {
                int start = rename.NameStart + edits.Where(e => e.Start < rename.NameStart).Sum(e => e.Text.Length - e.Length);
                Editor.Selections = SelectionSet.Single(Math.Min(start + Math.Min(rename.CaretInName, newName.Length), Editor.Document.Snapshot.Length));
            }
        }));
    }
}
