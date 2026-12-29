using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Passenger.Text;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App.Refactoring;

/// <summary>The files the Java language server says a refactoring comes to, as the edit that makes them so.</summary>
internal static class RefactoredFiles
{
    /// <summary>The LSP workspace edit that makes the files what the server says, each edit as wide as what differs; or why there is none: a file that is not as the
    /// server had it, changed in the editor or on disk since. It reads files, so it is not for the window's thread.</summary>
    /// <param name="files">The files.</param>
    /// <param name="textOf">A file's text as it stands now, null for one that is not there.</param>
    /// <param name="cancel">Stops it.</param>
    public static (JsonElement? Edit, string? WhyNot) EditOf(IReadOnlyList<JavaRefactoredFile> files, Func<string, string?> textOf, CancellationToken cancel)
    {
        List<object> changes = [];
        foreach (JavaRefactoredFile file in files)
        {
            cancel.ThrowIfCancellationRequested();
            if (ServerAddress.PathOf(file.Uri) is not { } path) return (null, "It changes something that is not a file.");
            string? now = textOf(path);
            if (file.Created)
            {
                changes.Add(new { kind = "create", uri = file.Uri });
                now = string.Empty;
            }
            else if (file.Before is { } before && (now is null || HashOf(now) != before))
            {
                return (null, $"{Path.GetFileName(path)} is not as the Java language server read it: it changed since. Try again.");
            }
            if (file.Deleted)
            {
                changes.Add(new { kind = "delete", uri = file.Uri });
                continue;
            }
            if (file.To is { } to) changes.Add(new { kind = "rename", oldUri = file.Uri, newUri = to });
            if (file.Text is not { } text) continue;
            if (now is null) return (null, $"{Path.GetFileName(path)} cannot be read.");
            TextSnapshot source = TextSnapshot.From(now);
            IReadOnlyList<TextEdit> edits = LineDiff.Edits(now, text);
            if (source.Apply([.. edits]).ToString() != text) edits = [new TextEdit(0, now.Length, text)];
            if (edits.Count == 0) continue;
            changes.Add(new
            {
                textDocument = new { uri = file.To ?? file.Uri, version = (int?)null },
                edits = edits.Select(edit => new { range = new { start = Point(source, edit.Start), end = Point(source, edit.Start + edit.Length) }, newText = edit.Text }).ToArray(),
            });
        }
        return changes.Count == 0 ? (null, "There is nothing to change.") : (JsonSerializer.SerializeToElement(new { documentChanges = changes }), null);
    }

    /// <summary>The SHA-256 of a text, as the extension gives those of the texts it had.</summary>
    internal static string HashOf(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    private static object Point(TextSnapshot text, int at)
    {
        TextPosition place = text.GetPosition(at);
        return new { line = place.Line, character = place.Column };
    }
}
