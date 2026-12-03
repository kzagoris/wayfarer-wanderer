using System.Text.Json;
using Passenger.Text;

namespace WayfarerWanderer.App;

/// <summary>Reformat Code's parts that need no window: what a format request asks for, the lines a selection lays out,
/// and a server's answer as edits to the text it was asked of.</summary>
public static class Reformatting
{
    /// <summary>The request's <c>FormattingOptions</c> for a file indented as <paramref name="indent"/>, with what its
    /// .editorconfig asks of whitespace. With spaces, a server's tab size is the indent's width; with tabs, the tab's.</summary>
    public static Dictionary<string, object> Options(IndentOptions indent, EditorConfig conventions)
    {
        Dictionary<string, object> options = new()
        {
            ["tabSize"] = indent.UseTabs ? indent.TabWidth : indent.Size,
            ["insertSpaces"] = !indent.UseTabs,
        };
        if (conventions.TrimTrailingWhitespace)
        {
            options["trimTrailingWhitespace"] = true;
        }
        if (conventions.FinalNewline is { } final)
        {
            options["insertFinalNewline"] = final;
            options["trimFinalNewlines"] = final;
        }
        return options;
    }

    /// <summary>The whole lines a selection touches, from the first's start to the last's end. A selection that ends at a
    /// line's start (whole lines selected) leaves that line out.</summary>
    public static TextRange Lines(TextSnapshot text, TextRange selection)
    {
        int first = text.GetLineFromOffset(selection.Start);
        int last = text.GetLineFromOffset(selection.End);
        if (last > first && selection.End == text.GetLineStart(last))
        {
            last--;
        }
        return TextRange.FromBounds(text.GetLineStart(first), text.GetLine(last).End);
    }

    /// <summary>A format answer (<c>TextEdit[]</c> or null) as edits to <paramref name="text"/>, the text the server was
    /// asked of: in the text's line breaks and indentation characters, those that change nothing left out, and, where only
    /// <paramref name="within"/>'s lines were asked for, none past them, so the line after keeps its indentation.</summary>
    public static List<TextEdit> Edits(TextSnapshot text, JsonElement answer, string lineEnding, IndentOptions indent, TextRange? within)
    {
        if (answer.ValueKind != JsonValueKind.Array)
        {
            return [];
        }
        List<TextEdit> edits = [];
        foreach (JsonElement edit in answer.EnumerateArray())
        {
            JsonElement range = edit.GetProperty("range");
            int start = Offset(text, range.GetProperty("start"));
            int end = Offset(text, range.GetProperty("end"));
            if (end < start)
            {
                throw new InvalidDataException("The server returned a reversed edit.");
            }
            edits.Add(new TextEdit(start, end - start, edit.GetProperty("newText").GetString() ?? string.Empty));
        }
        edits.Sort((a, b) => a.Start != b.Start ? a.Start.CompareTo(b.Start) : a.Length.CompareTo(b.Length));
        List<TextEdit> laid = Indentation.Fit(text, LineEndings.Fit(text, edits, lineEnding), indent);
        if (within is { } kept)
        {
            laid.RemoveAll(e => e.Start >= kept.End || e.Start + e.Length < kept.Start);
        }
        laid.RemoveAll(e => e.Length == e.Text.Length && text.GetText(e.Start, e.Length) == e.Text);
        return laid;
    }

    /// <summary>A server position's offset. A line past the last, or a column past its line's end, stands for the end:
    /// servers that diff the whole file end their last edit there.</summary>
    private static int Offset(TextSnapshot text, JsonElement position)
    {
        int line = position.GetProperty("line").GetInt32();
        int column = position.GetProperty("character").GetInt32();
        if (line < 0 || column < 0)
        {
            throw new InvalidDataException("The server returned an invalid source position.");
        }
        if (line >= text.LineCount)
        {
            return text.Length;
        }
        LineSpan span = text.GetLine(line);
        return span.Start + Math.Min(column, span.Length);
    }
}
