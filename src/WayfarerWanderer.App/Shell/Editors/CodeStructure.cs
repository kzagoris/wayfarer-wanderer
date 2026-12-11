// After Passenger 72f86ac4 MainWindow.CodeMoves.cs, MainWindow.Structure.cs and the C# CodeMoves/CodeStructure
// (MIT, notices/Passenger/LICENSE): the same structural moves over Java and Kotlin by a small bracket reading of the
// text here, where upstream reads C#'s one parse. Statements are a block's own children split at their ends (a
// semicolon, a nested block's close, or the line's end in Kotlin); members are a type's children; elements are a
// bracketed list's comma-separated parts, or an XML tag's attributes. Pure over the text as a string, so it is
// tested without a window.
using Passenger.Text;

namespace WayfarerWanderer.App.Shell.Editors;

/// <summary>Edits by the code's structure: Move Statement and Element, Method Up and Down, the containing declaration
/// gone to or selected, the code block's start and end, Unwrap, and the lines Auto-Indent lays out. Brackets inside
/// strings and comments pair nothing, as a highlighter reads them.</summary>
public static class CodeStructure
{
    /// <summary>A pair of braces: the offsets of its opening and closing brace.</summary>
    public readonly record struct Block(int Open, int Close);

    /// <summary>One statement a block holds directly: its text from its first word to its end (its semicolon, its
    /// nested block's close, or its last line in Kotlin).</summary>
    public readonly record struct Statement(int Start, int End);

    /// <summary>The declaration holding a place: its name's offset and its whole span (member or type).</summary>
    public readonly record struct Declaration(int Name, int Start, int End, string NameText);

    /// <summary>One Unwrap choice: the statement taken out, its block's braces, and the words it is offered by.</summary>
    public sealed record UnwrapChoice(int Start, int End, int Open, int Close, string Header);

    /// <summary>An edit with the selection to leave after it (anchor, caret).</summary>
    public sealed record StructuralEdit(IReadOnlyList<TextEdit> Edits, int Anchor, int Caret);

    // Reading the brackets.

    /// <summary>Which characters are code: not in a string, a character, a text block or a comment (Kotlin's block
    /// comments nest). The marks of those are not code either.</summary>
    internal static bool[] CodeMask(string text, bool nestedComments)
    {
        bool[] code = new bool[text.Length];
        Array.Fill(code, true);
        int i = 0;
        while (i < text.Length)
        {
            char c = text[i];
            if (c == '/' && i + 1 < text.Length && text[i + 1] == '/')
            {
                int end = text.IndexOf('\n', i);
                Mark(code, i, end < 0 ? text.Length : end);
                i = end < 0 ? text.Length : end;
                continue;
            }
            if (c == '/' && i + 1 < text.Length && text[i + 1] == '*')
            {
                int depth = 1;
                int at = i + 2;
                Mark(code, i, Math.Min(i + 2, text.Length));
                while (at < text.Length && depth > 0)
                {
                    if (nestedComments && at + 1 < text.Length && text[at] == '/' && text[at + 1] == '*')
                    {
                        depth++;
                        at += 2;
                        continue;
                    }
                    if (at + 1 < text.Length && text[at] == '*' && text[at + 1] == '/')
                    {
                        depth--;
                        at += 2;
                        continue;
                    }
                    at++;
                }
                Mark(code, i, at);
                i = at;
                continue;
            }
            if (c == '"' && i + 2 < text.Length && text[i + 1] == '"' && text[i + 2] == '"')
            {
                int end = text.IndexOf("\"\"\"", i + 3, StringComparison.Ordinal);
                int stop = end < 0 ? text.Length : end + 3;
                Mark(code, i, stop);
                i = stop;
                continue;
            }
            if (c is '"' or '\'')
            {
                char quote = c;
                int at = i + 1;
                bool closed = false;
                while (at < text.Length)
                {
                    if (text[at] == '\\')
                    {
                        at += 2;
                        continue;
                    }
                    if (text[at] == quote)
                    {
                        closed = true;
                        at++;
                        break;
                    }
                    if (text[at] == '\n')
                    {
                        break;
                    }
                    at++;
                }
                if (closed)
                {
                    Mark(code, i, Math.Min(at, text.Length));
                    i = at;
                }
                else
                {
                    // No close on this line (mid-typing): the quote alone is no code, the rest is read as code.
                    code[i] = false;
                    i++;
                }
                continue;
            }
            i++;
        }
        return code;

        static void Mark(bool[] code, int from, int to)
        {
            for (int at = from; at < to && at < code.Length; at++)
            {
                code[at] = false;
            }
        }
    }

    /// <summary>Every bracket pair (braces, parens, brackets) in code, each with its kind.</summary>
    private static List<(int Open, int Close, char Kind)> Pairs(string text, bool[] code)
    {
        List<(int Open, int Close, char Kind)> pairs = [];
        Stack<(int Open, char Kind)> open = [];
        for (int i = 0; i < text.Length; i++)
        {
            if (!code[i])
            {
                continue;
            }
            char c = text[i];
            if (c is '{' or '(' or '[')
            {
                open.Push((i, c));
            }
            else if (c is '}' or ')' or ']')
            {
                char want = c == '}' ? '{' : c == ')' ? '(' : '[';
                // The nearest open of this kind, with anything opened inside it left unpaired.
                int at = -1;
                for (int s = 0; s < open.Count; s++)
                {
                    if (open.ElementAt(s).Kind == want)
                    {
                        at = s;
                        break;
                    }
                }
                if (at >= 0)
                {
                    for (int s = 0; s <= at; s++)
                    {
                        (int opened, char kind) = open.Pop();
                        if (s == at)
                        {
                            pairs.Add((opened, i, kind));
                        }
                    }
                }
            }
        }
        return pairs;
    }

    /// <summary>The braces' pairs in a text (Kotlin's comments nesting where <paramref name="kotlin"/>).</summary>
    public static IReadOnlyList<Block> BraceBlocks(string text, bool kotlin = false) =>
        [.. Pairs(text, CodeMask(text, kotlin)).Where(p => p.Kind == '{').Select(p => new Block(p.Open, p.Close))];

    /// <summary>The smallest brace block holding <paramref name="at"/> (its braces themselves count), or null.</summary>
    public static Block? BlockAround(string text, int at, bool kotlin = false) =>
        BraceBlocks(text, kotlin)
            .Where(b => b.Open <= at && at <= b.Close)
            .OrderBy(b => b.Close - b.Open)
            .FirstOrDefault() is { } block && block.Close > block.Open ? block : null;

    /// <summary>The statements a stretch of text holds directly: split where a statement ends at this level, its
    /// nested brackets walked over. A nested block's close ends one unless <c>else</c>, <c>catch</c>, <c>finally</c>
    /// or <c>while</c> follows it; without semicolons (<paramref name="semicolons"/> false, Kotlin) the line's end
    /// does, where the line does not run on.</summary>
    public static IReadOnlyList<Statement> Statements(string text, int from, int to, bool semicolons, bool kotlin = false)
    {
        to = Math.Min(to, text.Length);
        from = Math.Min(from, to);
        bool[] code = CodeMask(text, kotlin);
        List<Statement> statements = [];
        int depth = 0;
        int start = -1;
        for (int i = from; i < to; i++)
        {
            if (!code[i])
            {
                continue;
            }
            char c = text[i];
            if (start < 0 && !char.IsWhiteSpace(c))
            {
                start = i;
            }
            if (c is '{' or '(' or '[')
            {
                depth++;
                continue;
            }
            if (c is '}' or ')' or ']')
            {
                depth--;
                if (c == '}' && depth == 0 && start >= 0 && !ContinuesAfter(text, code, i + 1, to))
                {
                    End(i + 1);
                }
                continue;
            }
            if (depth != 0 || start < 0)
            {
                continue;
            }
            if (c == ';' && semicolons)
            {
                End(i + 1);
            }
            else if (c == '\n' && !semicolons && !RunsOn(text, code, i, to))
            {
                End(i);
            }
        }
        End(to);
        return statements;

        void End(int end)
        {
            if (start >= 0)
            {
                int trimmed = end;
                while (trimmed > start && char.IsWhiteSpace(text[trimmed - 1]))
                {
                    trimmed--;
                }
                string said = text[start..trimmed];
                if (said.Length > 0 && said != ";" && said != "}")
                {
                    statements.Add(new Statement(start, trimmed));
                }
                start = -1;
            }
        }

        static bool ContinuesAfter(string text, bool[] code, int at, int to)
        {
            int i = at;
            // Whitespace and comments between the close and what follows are passed over.
            while (i < to && (char.IsWhiteSpace(text[i]) || !code[i]))
            {
                i++;
            }
            return WordAt(text, i) is "else" or "catch" or "finally" or "while";
        }

        static bool RunsOn(string text, bool[] code, int at, int to)
        {
            int before = at - 1;
            while (before >= 0 && char.IsWhiteSpace(text[before]) && text[before] != '\n')
            {
                before--;
            }
            if (before >= 0 && ",.+-*/%=<>!&|?:(".Contains(text[before]))
            {
                return true;
            }
            int after = at + 1;
            while (after < to && char.IsWhiteSpace(text[after]))
            {
                after++;
            }
            return after < to && text[after] == '.';
        }
    }

    /// <summary>The word (identifier) at or after an offset in code, or null where none begins there.</summary>
    private static string? WordAt(string text, int at)
    {
        if (at < 0 || at >= text.Length || !(char.IsLetter(text[at]) || text[at] == '_'))
        {
            return null;
        }
        int end = at + 1;
        while (end < text.Length && (char.IsLetterOrDigit(text[end]) || text[end] is '_' or '$'))
        {
            end++;
        }
        return text[at..end];
    }

    /// <summary>The word at an offset (the identifier holding it, or the one ending just before it).</summary>
    public static (int Start, int End)? Word(string text, int at)
    {
        int start = Math.Min(at, text.Length);
        while (start > 0 && (char.IsLetterOrDigit(text[start - 1]) || text[start - 1] is '_' or '$'))
        {
            start--;
        }
        int end = Math.Min(at, text.Length);
        while (end < text.Length && (char.IsLetterOrDigit(text[end]) || text[end] is '_' or '$'))
        {
            end++;
        }
        // A word needs a letter or _ somewhere: a number alone is no symbol to name.
        return end > start && text[start..end].Any(c => char.IsLetter(c) || c == '_') ? (start, end) : null;
    }

    /// <summary>The indent (the whitespace from the line's start) of the line holding <paramref name="at"/> up to it,
    /// where what precedes it on its line is whitespace only; else empty.</summary>
    private static string IndentOf(string text, int at)
    {
        int line = at;
        while (line > 0 && text[line - 1] != '\n')
        {
            line--;
        }
        string before = text[line..at];
        return before.All(char.IsWhiteSpace) ? before : string.Empty;
    }

    /// <summary>A statement's text with its lines moved from one indent to another: each line after the first has the
    /// old indent taken off where it stands there, and the new put on.</summary>
    private static string Reindented(string said, string fromIndent, string toIndent)
    {
        if (fromIndent == toIndent)
        {
            return said;
        }
        string[] lines = said.Split('\n');
        for (int i = 1; i < lines.Length; i++)
        {
            string line = lines[i];
            if (line.Trim().Length == 0)
            {
                continue;
            }
            string rest = line.StartsWith(fromIndent, StringComparison.Ordinal) ? line[fromIndent.Length..]
                : line[Math.Min(LeadingWhite(line), fromIndent.Length)..];
            lines[i] = StripCarriage(toIndent) + rest;
        }
        return string.Join('\n', lines);

        static string StripCarriage(string indent) => indent.TrimEnd('\r');
    }

    private static int LeadingWhite(string line)
    {
        int at = 0;
        while (at < line.Length && char.IsWhiteSpace(line[at]))
        {
            at++;
        }
        return at;
    }

    /// <summary>Where an offset in a statement goes when its lines after the first are reindented.</summary>
    private static int MappedOffset(string said, int offset, string fromIndent, string toIndent)
    {
        if (fromIndent == toIndent)
        {
            return offset;
        }
        int mapped = offset;
        int lineStart = 0;
        string[] lines = said.Split('\n');
        for (int i = 1; i < lines.Length && lineStart + lines[i - 1].Length + 1 < offset; i++)
        {
            lineStart += lines[i - 1].Length + 1;
            string line = lines[i];
            if (line.Trim().Length == 0)
            {
                continue;
            }
            int removed = line.StartsWith(fromIndent, StringComparison.Ordinal) ? fromIndent.Length
                : Math.Min(LeadingWhite(line), fromIndent.Length);
            mapped += toIndent.TrimEnd('\r').Length - removed;
        }
        return mapped;
    }

    // Move Statement.

    /// <summary>The statements the selection (or the caret, where it is empty) touches, with the beside statement it
    /// swaps with up or down: the moving statements' whole span and the other's, each reindented to the other's
    /// place, the selection carried with the moving text. Null where there is nothing to swap with.</summary>
    public static StructuralEdit? MoveStatement(string text, int selectionStart, int selectionEnd, bool up, bool semicolons, bool kotlin = false)
    {
        bool[] code = CodeMask(text, kotlin);
        List<Block> blocks = [.. Pairs(text, code).Where(p => p.Kind == '{').Select(p => new Block(p.Open, p.Close))];
        Block? enclosing = blocks.Where(b => b.Open < selectionStart && selectionStart < b.Close)
            .OrderBy(b => b.Close - b.Open).Select(b => (Block?)b).FirstOrDefault();
        int from = enclosing?.Open + 1 ?? 0;
        int to = enclosing?.Close ?? text.Length;
        IReadOnlyList<Statement> siblings = Statements(text, from, to, semicolons, kotlin);
        int caret = selectionEnd;
        List<int> moving = [.. siblings.Select((s, i) => (s, i)).Where(p =>
            p.s.End > selectionStart && p.s.Start < Math.Max(selectionEnd, selectionStart + 1)
            || selectionStart == selectionEnd && p.s.Start <= caret && caret <= p.s.End)
            .Select(p => p.i)];
        if (moving.Count == 0)
        {
            // The caret between statements: the one at or after it (going down), before it (going up).
            int at = caret;
            int found = -1;
            for (int i = 0; i < siblings.Count; i++)
            {
                if (up ? siblings[i].End <= at : siblings[i].Start >= at)
                {
                    found = i;
                }
                if (!up && found >= 0)
                {
                    break;
                }
            }
            if (found < 0 && siblings.Count > 0)
            {
                found = up ? siblings.Count - 1 : 0;
            }
            if (found < 0)
            {
                return null;
            }
            moving = [found];
        }
        int besideAt = up ? moving[0] - 1 : moving[^1] + 1;
        if (besideAt < 0 || besideAt >= siblings.Count)
        {
            // At the block's edge: the statements move out of the block, before or after the statement owning it,
            // reindented to that statement's place; whole lines only, where the block's brace stands on its own line.
            return enclosing is { } block && Crosses(text, blocks, block, selectionStart, selectionEnd, up, semicolons, kotlin, siblings, moving) is { } crossed
                ? crossed
                : null;
        }
        Statement movingSpan = new(siblings[moving[0]].Start, siblings[moving[^1]].End);
        Statement beside = siblings[besideAt];
        string movingIndent = IndentOf(text, movingSpan.Start);
        string besideIndent = IndentOf(text, beside.Start);
        string movingText = Reindented(text[movingSpan.Start..movingSpan.End], movingIndent, besideIndent);
        string besideText = Reindented(text[beside.Start..beside.End], besideIndent, movingIndent);
        TextEdit[] edits = up
            ? [new TextEdit(beside.Start, beside.End - beside.Start, movingText), new TextEdit(movingSpan.Start, movingSpan.End - movingSpan.Start, besideText)]
            : [new TextEdit(movingSpan.Start, movingSpan.End - movingSpan.Start, besideText), new TextEdit(beside.Start, beside.End - beside.Start, movingText)];
        // The moving text lands where the beside span stood, whichever way it moved; the gap between the two
        // statements (their separating whitespace and comments) stays between them. Going down, the edit before
        // it (the beside text put where the moving stood) shifts where it lands by its length's change.
        int movingNewStart = ThroughEdits(beside.Start, edits);
        int anchorRel = selectionStart - movingSpan.Start;
        int caretRel = selectionEnd - movingSpan.Start;
        string movingRaw = text[movingSpan.Start..movingSpan.End];
        int movedAnchor = movingNewStart + MappedOffset(movingRaw, anchorRel, movingIndent, besideIndent);
        int movedCaret = movingNewStart + MappedOffset(movingRaw, caretRel, movingIndent, besideIndent);
        return new StructuralEdit(edits, movedAnchor, movedCaret);
    }

    /// <summary>Moving the statements at a block's edge out of it: before the statement owning the block going up,
    /// after it going down, whole lines removed and put at the owner's indent. Null where the moving statements do
    /// not stand alone on their lines under the block's brace.</summary>
    private static StructuralEdit? Crosses(string text, List<Block> blocks, Block block, int selectionStart, int selectionEnd,
        bool up, bool semicolons, bool kotlin, IReadOnlyList<Statement> siblings, List<int> moving)
    {
        if (up && moving[0] != 0 || !up && moving[^1] != siblings.Count - 1)
        {
            return null;
        }
        (int from, int to) = ParentStretch(blocks, block);
        Statement? owner = null;
        foreach (Statement sibling in Statements(text, from, to, semicolons, kotlin))
        {
            if (sibling.Start <= block.Open && block.Open < sibling.End)
            {
                owner = sibling;
                break;
            }
        }
        if (owner is not { } holding)
        {
            return null;
        }
        Statement movingSpan = new(siblings[moving[0]].Start, siblings[moving[^1]].End);
        // Whole lines: the moving span alone on its lines, the block's brace on an earlier line.
        int lineStart = text.LastIndexOf('\n', Math.Max(0, movingSpan.Start - 1)) + 1;
        int lineEnd = text.IndexOf('\n', movingSpan.End);
        lineEnd = lineEnd < 0 ? text.Length : lineEnd + 1;
        bool braceAbove = text.LastIndexOf('\n', Math.Max(0, block.Open - 1)) < text.LastIndexOf('\n', Math.Max(0, movingSpan.Start - 1));
        if (!braceAbove
            || text[lineStart..movingSpan.Start].Any(c => !char.IsWhiteSpace(c))
            || text[movingSpan.End..lineEnd].Any(c => !char.IsWhiteSpace(c)))
        {
            return null;
        }
        string eol = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        string ownerIndent = IndentOf(text, holding.Start);
        string movingIndent = IndentOf(text, movingSpan.Start);
        string movingRaw = text[movingSpan.Start..movingSpan.End];
        string movingText = Reindented(movingRaw, movingIndent, ownerIndent);
        int anchorRel = selectionStart - movingSpan.Start;
        int caretRel = selectionEnd - movingSpan.Start;
        TextEdit delete = new(lineStart, lineEnd - lineStart, string.Empty);
        if (up)
        {
            string insert = movingText + eol + ownerIndent;
            int landed = holding.Start + MappedOffset(movingRaw, caretRel, movingIndent, ownerIndent);
            int anchor = holding.Start + MappedOffset(movingRaw, anchorRel, movingIndent, ownerIndent);
            return new StructuralEdit([new TextEdit(holding.Start, 0, insert), delete], anchor, landed);
        }
        string insertDown = eol + ownerIndent + movingText;
        TextEdit[] downEdits = [delete, new TextEdit(holding.End, 0, insertDown)];
        // The deleted lines before the owner's end shift where the inserted text lands.
        int insertedAt = ThroughEdits(holding.End, downEdits);
        int landedDown = insertedAt + eol.Length + ownerIndent.Length + MappedOffset(movingRaw, caretRel, movingIndent, ownerIndent);
        int anchorDown = insertedAt + eol.Length + ownerIndent.Length + MappedOffset(movingRaw, anchorRel, movingIndent, ownerIndent);
        return new StructuralEdit(downEdits, anchorDown, landedDown);
    }

    // Move Element.

    /// <summary>The parts of a bracketed list (split at its commas) or, in XML, a tag's attributes: the one holding
    /// the caret and the one beside it to the right where <paramref name="right"/>, else to the left, swapped, the
    /// caret going with the moving part. Null where there is no beside part.</summary>
    public static StructuralEdit? MoveElement(string text, int caret, bool right, bool kotlin = false)
    {
        bool[] code = CodeMask(text, kotlin);
        List<(int Open, int Close, char Kind)> pairs = Pairs(text, code);
        foreach ((int open, int close, _) in pairs
            .Where(p => p.Open < caret && caret <= p.Close)
            .OrderBy(p => p.Close - p.Open))
        {
            List<(int Start, int End)> parts = [];
            int depth = 0;
            int start = open + 1;
            for (int i = open + 1; i < close; i++)
            {
                if (!code[i])
                {
                    continue;
                }
                if (text[i] is '{' or '(' or '[')
                {
                    depth++;
                }
                else if (text[i] is '}' or ')' or ']')
                {
                    depth--;
                }
                else if (text[i] == '<' && GenericEnd(text, code, i, close) is { } genericEnd)
                {
                    // A generic <...> span: its commas are type arguments, no list separators.
                    i = genericEnd;
                }
                else if (text[i] == ',' && depth == 0)
                {
                    AddPart(text, parts, start, i);
                    start = i + 1;
                }
            }
            AddPart(text, parts, start, close);
            if (parts.Count < 2)
            {
                continue;
            }
            int at = parts.FindIndex(p => p.Start <= caret && caret <= p.End);
            if (at < 0)
            {
                at = parts.FindLastIndex(p => p.End <= caret);
                if (at < 0)
                {
                    at = 0;
                }
            }
            int beside = right ? at + 1 : at - 1;
            if (beside < 0 || beside >= parts.Count)
            {
                continue;
            }
            return Swap(text, parts[at], parts[beside], caret, right);
        }
        return MoveAttribute(text, caret, right);

        static void AddPart(string text, List<(int Start, int End)> parts, int from, int to)
        {
            int start = from;
            while (start < to && char.IsWhiteSpace(text[start]))
            {
                start++;
            }
            int end = to;
            while (end > start && char.IsWhiteSpace(text[end - 1]))
            {
                end--;
            }
            if (end > start)
            {
                parts.Add((start, end));
            }
        }
    }

    /// <summary>The offset of the <c>&gt;</c> closing a generic span opened at <paramref name="open"/>, or null where
    /// the <c>&lt;</c> opens none: it must stand hard against a type name (a letter, <c>&gt;</c>, <c>?</c> or <c>]</c>
    /// before it, no space, which a comparison's <c>&lt;</c> rarely does), and what follows to its close must be what
    /// type arguments are made of (names, dots, commas, <c>?</c>, brackets, <c>&amp;</c>, a star), nested <c>&lt;…&gt;</c>
    /// included, <c>&gt;&gt;</c> closing two. An operator or a bracketed stretch ends the search with no span.</summary>
    private static int? GenericEnd(string text, bool[] code, int open, int limit)
    {
        if (open == 0)
        {
            return null;
        }
        char before = text[open - 1];
        if (!(char.IsLetterOrDigit(before) || before is '_' or '$' or '>' or '?' or ']'))
        {
            return null;
        }
        int depth = 0;
        for (int i = open; i < limit; i++)
        {
            if (!code[i])
            {
                continue;
            }
            char c = text[i];
            if (c == '<')
            {
                depth++;
            }
            else if (c == '>')
            {
                if (--depth == 0)
                {
                    return i;
                }
            }
            else if (!(char.IsLetterOrDigit(c) || c is '_' or '$' or '.' or ',' or '?' or '[' or ']' or '&' or '*' or '@' or ':' or ' ' or '\t' or '\n' or '\r'))
            {
                return null;
            }
        }
        return null;
    }

    /// <summary>Two spans swapped where they stand, the caret carried with the first: it lands where the beside
    /// span stood, as far into the moving text as it stood in it.</summary>
    private static StructuralEdit Swap(string text, (int Start, int End) moving, (int Start, int End) beside, int caret, bool right)
    {
        string movingText = text[moving.Start..moving.End];
        string besideText = text[beside.Start..beside.End];
        TextEdit[] edits = right
            ? [new TextEdit(moving.Start, moving.End - moving.Start, besideText), new TextEdit(beside.Start, beside.End - beside.Start, movingText)]
            : [new TextEdit(beside.Start, beside.End - beside.Start, movingText), new TextEdit(moving.Start, moving.End - moving.Start, besideText)];
        // Swapping rightward, the beside text first put where the moving stood shifts where the moving text
        // lands by how much longer or shorter it is; the caret goes with it.
        int to = ThroughEdits(beside.Start, edits) + (caret - moving.Start);
        return new StructuralEdit(edits, to, to);
    }

    /// <summary>Where <paramref name="destination"/> (an offset in the text before <paramref name="edits"/>, where
    /// one of them stands) lands once they are all applied: shifted by every edit starting before it, whose
    /// length changed; an edit standing at it (the one putting text where the destination is) does not shift it.</summary>
    private static int ThroughEdits(int destination, IReadOnlyList<TextEdit> edits) =>
        destination + edits.Where(e => e.Start < destination).Sum(e => e.Text.Length - e.Length);

    /// <summary>Move Element in XML: the attribute of the tag the caret is in, swapped with the one to its right
    /// where <paramref name="right"/>, else its left.</summary>
    private static StructuralEdit? MoveAttribute(string text, int caret, bool right)
    {
        int open = text.LastIndexOf('<', Math.Min(caret, text.Length - 1));
        int close = open >= 0 ? text.IndexOf('>', open) : -1;
        if (open < 0 || close < 0 || close < caret)
        {
            return null;
        }
        if (text.IndexOf('<', open + 1) is int next and >= 0 && next < close)
        {
            return null;
        }
        int at = open + 1;
        while (at < close && !char.IsWhiteSpace(text[at]) && text[at] != '/')
        {
            at++;
        }
        List<(int Start, int End)> attributes = [];
        while (at < close)
        {
            while (at < close && char.IsWhiteSpace(text[at]))
            {
                at++;
            }
            if (at >= close || text[at] == '/')
            {
                break;
            }
            int start = at;
            char quote = '\0';
            while (at < close)
            {
                char c = text[at];
                if (quote != '\0')
                {
                    if (c == quote)
                    {
                        quote = '\0';
                    }
                }
                else if (c is '"' or '\'')
                {
                    quote = c;
                }
                else if (char.IsWhiteSpace(c))
                {
                    break;
                }
                at++;
            }
            if (at > start)
            {
                attributes.Add((start, at));
            }
        }
        int found = attributes.FindIndex(a => a.Start <= caret && caret <= a.End);
        if (found < 0)
        {
            return null;
        }
        int beside = right ? found + 1 : found - 1;
        return beside >= 0 && beside < attributes.Count
            ? Swap(text, attributes[found], attributes[beside], caret, right)
            : null;
    }

    // Members and the containing declaration.

    /// <summary>The block whose children are a type's members, for the place holding the caret: the largest brace
    /// block holding it whose own statement names a type; null for the file's top level (Kotlin's top-level
    /// functions and properties).</summary>
    private static Block? MembersBlock(string text, List<Block> blocks, int caret, bool semicolons, bool kotlin)
    {
        foreach (Block block in blocks.Where(b => b.Open < caret && caret < b.Close).OrderByDescending(b => b.Close - b.Open))
        {
            (int from, int to) = ParentStretch(blocks, block);
            foreach (Statement sibling in Statements(text, from, to, semicolons, kotlin))
            {
                if (sibling.Start <= block.Open && block.Open < sibling.End)
                {
                    string header = text[sibling.Start..block.Open];
                    if (IsTypeHeader(header))
                    {
                        return block;
                    }
                    break;
                }
            }
        }
        return null;
    }

    /// <summary>The stretch a block sits in: its parent block's interior, or the whole text.</summary>
    private static (int From, int To) ParentStretch(List<Block> blocks, Block block)
    {
        Block? parent = blocks.Where(b => b.Open < block.Open && block.Close < b.Close)
            .OrderBy(b => b.Close - b.Open).Select(b => (Block?)b).FirstOrDefault();
        return parent is { } held ? (held.Open + 1, held.Close) : (0, int.MaxValue);
    }

    /// <summary>The identifiers a stretch holds, in order.</summary>
    private static List<string> WordsOf(string text)
    {
        List<string> words = [];
        int i = 0;
        while (i < text.Length)
        {
            if (char.IsLetter(text[i]) || text[i] == '_')
            {
                int end = i + 1;
                while (end < text.Length && (char.IsLetterOrDigit(text[end]) || text[end] is '_' or '$'))
                {
                    end++;
                }
                words.Add(text[i..end]);
                i = end;
            }
            else
            {
                i++;
            }
        }
        return words;
    }

    private static bool IsTypeHeader(string header)
    {
        foreach (string word in WordsOf(header))
        {
            if (word is "class" or "interface" or "enum" or "object" or "record")
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>The members at the level holding the caret (a type's children, or the file's), each a statement.</summary>
    public static IReadOnlyList<Statement> Members(string text, int caret, bool semicolons, bool kotlin = false)
    {
        bool[] code = CodeMask(text, kotlin);
        List<Block> blocks = [.. Pairs(text, code).Where(p => p.Kind == '{').Select(p => new Block(p.Open, p.Close))];
        Block? level = MembersBlock(text, blocks, caret, semicolons, kotlin);
        return Statements(text, level?.Open + 1 ?? 0, level?.Close ?? text.Length, semicolons, kotlin);
    }

    /// <summary>Method Up or Down: where the previous or next member at the caret's level begins, or null.</summary>
    public static int? Member(string text, int caret, bool down, bool semicolons, bool kotlin = false)
    {
        IReadOnlyList<Statement> members = Members(text, caret, semicolons, kotlin);
        int at = -1;
        for (int i = 0; i < members.Count; i++)
        {
            if (members[i].Start <= caret && caret <= members[i].End)
            {
                at = i;
                break;
            }
        }
        if (at < 0)
        {
            at = members.Select((m, i) => (m, i)).LastOrDefault(p => p.m.Start <= caret).i;
            if (at < 0 && members.Count > 0 && caret < members[0].Start)
            {
                at = 0;
            }
        }
        if (at < 0)
        {
            return null;
        }
        int target = down ? at + 1 : at - 1;
        return target >= 0 && target < members.Count && members[target].Start != caret ? members[target].Start : null;
    }

    /// <summary>A member's name: the identifier before its body's brace or its parameters' paren, or before its
    /// initializer or semicolon for a field; a type's, the identifier after its keyword.</summary>
    private static (int Offset, string Name)? NameOf(string text, Statement member, bool[] code)
    {
        int brace = FirstCode(text, code, member.Start, member.End, '{');
        string header = text[member.Start..(brace >= 0 ? brace : member.End)];
        // A type's name follows its keyword.
        List<string> words = WordsOf(header);
        int kindAt = words.FindIndex(w => w is "class" or "interface" or "enum" or "object" or "record");
        if (kindAt >= 0 && kindAt + 1 < words.Count)
        {
            return NamedIn(text, member.Start, header, words[kindAt + 1]);
        }
        int paren = FirstCode(text, code, member.Start, member.End, '(');
        int stop = member.End;
        if (paren >= 0 && (brace < 0 || paren < brace))
        {
            stop = paren;
        }
        else if (brace >= 0)
        {
            stop = brace;
        }
        else
        {
            int equals = FirstCode(text, code, member.Start, member.End, '=');
            int semi = FirstCode(text, code, member.Start, member.End, ';');
            stop = equals >= 0 && (semi < 0 || equals < semi) ? equals : semi >= 0 ? semi : member.End;
        }
        string head = text[member.Start..stop];
        string? name = null;
        int nameAt = -1;
        for (int i = 0; i < head.Length; i++)
        {
            if (char.IsLetter(head[i]) || head[i] == '_')
            {
                int end = i + 1;
                while (end < head.Length && (char.IsLetterOrDigit(head[end]) || head[end] is '_' or '$'))
                {
                    end++;
                }
                name = head[i..end];
                nameAt = member.Start + i;
                i = end;
            }
        }
        return name is null ? null : (nameAt, name);

        static (int Offset, string Name)? NamedIn(string text, int from, string header, string name)
        {
            int at = header.IndexOf(name, StringComparison.Ordinal);
            return at >= 0 ? (from + at, name) : null;
        }
    }

    private static int FirstCode(string text, bool[] code, int from, int to, char wanted)
    {
        for (int i = from; i < to && i < text.Length; i++)
        {
            if (code[i] && text[i] == wanted)
            {
                return i;
            }
        }
        return -1;
    }

    /// <summary>The declaration holding the caret: the member (or type) at its level whose span holds it, and its
    /// name; where the caret is in the type's own header, the type. Null where no member holds it.</summary>
    public static Declaration? ContainingDeclaration(string text, int caret, bool semicolons, bool kotlin = false)
    {
        bool[] code = CodeMask(text, kotlin);
        List<Block> blocks = [.. Pairs(text, code).Where(p => p.Kind == '{').Select(p => new Block(p.Open, p.Close))];
        Block? level = MembersBlock(text, blocks, caret, semicolons, kotlin);
        IReadOnlyList<Statement> members = Statements(text, level?.Open + 1 ?? 0, level?.Close ?? text.Length, semicolons, kotlin);
        foreach (Statement member in members)
        {
            if (member.Start <= caret && caret <= member.End && NameOf(text, member, code) is { } named)
            {
                return new Declaration(named.Offset, member.Start, member.End, named.Name);
            }
        }
        if (level is { } type)
        {
            (int from, int to) = ParentStretch(blocks, type);
            foreach (Statement owner in Statements(text, from, Math.Min(to, text.Length), semicolons, kotlin))
            {
                if (owner.Start <= type.Open && type.Open < owner.End && NameOf(text, owner, code) is { } named)
                {
                    return new Declaration(named.Offset, owner.Start, owner.End, named.Name);
                }
            }
        }
        return null;
    }

    /// <summary>The caret's reference name: its package (a Java or Kotlin <c>package</c> line) and the chain of
    /// declarations holding it (type, member), dotted; null where the caret is in no declaration.</summary>
    public static string? QualifiedName(string text, int caret, bool semicolons, bool kotlin = false)
    {
        List<string> names = [];
        int at = caret;
        int heldStart = int.MaxValue;
        int heldEnd = int.MinValue;
        for (int round = 0; round < 4; round++)
        {
            if (ContainingDeclaration(text, at, semicolons, kotlin) is not { } held)
            {
                break;
            }
            // Each name up the chain holds the one before it wholly; a sibling found by stepping back stops it.
            if (names.Count > 0 && !(held.Start < heldStart && held.End > heldEnd))
            {
                break;
            }
            names.Insert(0, held.NameText);
            (heldStart, heldEnd) = (held.Start, held.End);
            if (held.Start <= 0)
            {
                break;
            }
            at = held.Start - 1;
        }
        if (names.Count == 0)
        {
            return null;
        }
        string? package = null;
        foreach (string line in text.Split('\n'))
        {
            string trimmed = line.Trim();
            if (trimmed.StartsWith("package ", StringComparison.Ordinal))
            {
                package = trimmed["package ".Length..].Trim().TrimEnd(';').Trim();
                break;
            }
            if (trimmed.Length > 0 && !trimmed.StartsWith("//", StringComparison.Ordinal) && !trimmed.StartsWith("/*", StringComparison.Ordinal))
            {
                break;
            }
        }
        string joined = string.Join(".", names);
        return string.IsNullOrEmpty(package) ? joined : $"{package}.{joined}";
    }

    // Unwrap.

    /// <summary>What can be taken out around the caret: each control statement (or bare block) holding it whose block
    /// holds other statements and nothing trails its block, innermost first, by the words it is offered by.</summary>
    public static IReadOnlyList<UnwrapChoice> UnwrapChoices(string text, int caret, bool semicolons, bool kotlin = false)
    {
        bool[] code = CodeMask(text, kotlin);
        List<Block> blocks = [.. Pairs(text, code).Where(p => p.Kind == '{').Select(p => new Block(p.Open, p.Close))];
        List<UnwrapChoice> choices = [];
        foreach (Block block in blocks.Where(b => b.Open < caret && caret < b.Close).OrderBy(b => b.Close - b.Open))
        {
            (int from, int to) = ParentStretch(blocks, block);
            foreach (Statement owner in Statements(text, from, Math.Min(to, text.Length), semicolons, kotlin))
            {
                if (!(owner.Start <= block.Open && block.Open < owner.End))
                {
                    continue;
                }
                string header = text[owner.Start..block.Open];
                string first = header.Trim();
                string? keyword = FirstWord(header);
                bool bare = owner.Start == block.Open;
                if (!bare && keyword is not ("if" or "for" or "while" or "try" or "do" or "synchronized" or "with"))
                {
                    continue;
                }
                string after = text[(block.Close + 1)..owner.End].Trim();
                if (after.Length > 0)
                {
                    continue;
                }
                IReadOnlyList<Statement> inner = Statements(text, block.Open + 1, block.Close, semicolons, kotlin);
                if (inner.Count == 0)
                {
                    continue;
                }
                string offered = bare ? "{ … }" : keyword ?? first;
                choices.Add(new UnwrapChoice(owner.Start, owner.End, block.Open, block.Close, offered));
                break;
            }
        }
        return choices;

        static string? FirstWord(string header)
        {
            string trimmed = header.TrimStart();
            int at = header.Length - trimmed.Length;
            return WordAt(header, at);
        }
    }

    /// <summary>Taking a choice out: its block's lines kept, dedented from the block's indent to the statement's
    /// place, the caret carried with its line. The one edit replaces the whole statement.</summary>
    public static StructuralEdit Unwrap(string text, UnwrapChoice choice, int caret)
    {
        string inner = text[(choice.Open + 1)..choice.Close];
        string ownerIndent = IndentOf(text, choice.Start);
        string[] rawLines = inner.Split('\n');
        int first = 0;
        while (first < rawLines.Length && rawLines[first].Trim().Length == 0)
        {
            first++;
        }
        int last = rawLines.Length - 1;
        while (last > first && rawLines[last].Trim().Length == 0)
        {
            last--;
        }
        string childIndent = first <= last ? rawLines[first][..LeadingWhite(rawLines[first])] : string.Empty;
        string[] kept = [];
        if (first <= last)
        {
            kept = rawLines[first..(last + 1)];
            for (int i = 0; i < kept.Length; i++)
            {
                string line = kept[i].TrimEnd('\r');
                if (line.Trim().Length == 0)
                {
                    kept[i] = string.Empty;
                    continue;
                }
                string rest = line.StartsWith(childIndent, StringComparison.Ordinal) ? line[childIndent.Length..]
                    : line[Math.Min(LeadingWhite(line), childIndent.Length)..];
                kept[i] = (i == 0 ? string.Empty : ownerIndent) + rest;
            }
        }
        string eol = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        string replacement = string.Join(eol, kept);
        int mapped = MappedUnwrapCaret(text, choice, caret, first, childIndent, ownerIndent);
        return new StructuralEdit([new TextEdit(choice.Start, choice.End - choice.Start, replacement)], mapped, mapped);
    }

    /// <summary>Where the caret lands in the kept lines of an unwrapped statement.</summary>
    private static int MappedUnwrapCaret(string text, UnwrapChoice choice, int caret, int firstKeptLine, string childIndent, string ownerIndent)
    {
        if (caret <= choice.Open)
        {
            return choice.Start;
        }
        string inner = text[(choice.Open + 1)..choice.Close];
        int rel = caret - (choice.Open + 1);
        string[] lines = inner.Split('\n');
        int lineStart = 0;
        int mapped = 0;
        for (int i = 0; i < lines.Length; i++)
        {
            int lineEnd = lineStart + lines[i].Length;
            bool onThis = rel >= lineStart && rel <= lineEnd;
            string line = lines[i].TrimEnd('\r');
            if (i < firstKeptLine)
            {
                // Before the kept lines: the caret goes to the start of the kept text.
                if (onThis || i == lines.Length - 1)
                {
                    return choice.Start;
                }
                lineStart = lineEnd + 1;
                continue;
            }
            int removed = line.Trim().Length == 0 ? 0
                : line.StartsWith(childIndent, StringComparison.Ordinal) ? childIndent.Length
                : Math.Min(LeadingWhite(line), childIndent.Length);
            int prefix = i == firstKeptLine ? 0 : ownerIndent.Length;
            int within = Math.Max(0, rel - lineStart - removed);
            if (onThis)
            {
                return choice.Start + mapped + prefix + within;
            }
            mapped += prefix + Math.Max(0, line.Length - removed) + 1;
            lineStart = lineEnd + 1;
        }
        return choice.Start;
    }

    // Auto-indent and GoToTest paths.

    /// <summary>The lines Auto-Indent lays out where no language server formats: each line at the indent of the
    /// braces holding it (a line beginning with a closer one level out), in <paramref name="unit"/>.</summary>
    public static StructuralEdit? AutoIndent(string text, int firstLine, int lastLine, string unit, bool kotlin = false)
    {
        bool[] code = CodeMask(text, kotlin);
        string[] lines = text.Split('\n');
        List<TextEdit> edits = [];
        int depth = 0;
        for (int line = 0; line < lines.Length && line <= lastLine; line++)
        {
            int lineStart = lines.Take(line).Sum(l => l.Length + 1);
            string said = lines[line].TrimEnd('\r');
            int firstCode = -1;
            for (int i = 0; i < said.Length; i++)
            {
                if (lineStart + i < code.Length && code[lineStart + i] && !char.IsWhiteSpace(said[i]))
                {
                    firstCode = i;
                    break;
                }
            }
            if (line >= firstLine && firstCode >= 0)
            {
                int level = Math.Max(0, depth - (said[firstCode] == '}' ? 1 : 0));
                string wanted = string.Concat(Enumerable.Repeat(unit, level));
                // Only the leading spaces and tabs are the line's indent: what follows them (a comment
                // before the code, say) stays, moved only by the indent before it.
                int leading = 0;
                while (leading < said.Length && said[leading] is ' ' or '\t')
                {
                    leading++;
                }
                if (said[..leading] != wanted)
                {
                    edits.Add(new TextEdit(lineStart, leading, wanted));
                }
            }
            for (int i = 0; i < said.Length; i++)
            {
                if (lineStart + i >= code.Length || !code[lineStart + i])
                {
                    continue;
                }
                if (said[i] == '{')
                {
                    depth++;
                }
                else if (said[i] == '}')
                {
                    depth--;
                }
            }
        }
        return edits.Count == 0 ? null : new StructuralEdit(edits, -1, -1);
    }

    /// <summary>Where the test (or, from a test, the main file) of a Java or Kotlin file would stand: the Maven or
    /// Gradle test source tree against the main one, the name with Test or Tests added or taken off, then the same
    /// folder's test name.</summary>
    public static IReadOnlyList<string> TestCandidates(string path)
    {
        string directory = Path.GetDirectoryName(path) ?? string.Empty;
        string file = Path.GetFileName(path);
        string name = Path.GetFileNameWithoutExtension(file);
        string ext = Path.GetExtension(file);
        bool isTest = name.EndsWith("Test", StringComparison.Ordinal) || name.EndsWith("Tests", StringComparison.Ordinal)
            || name.StartsWith("Test", StringComparison.Ordinal) || name.EndsWith("IT", StringComparison.Ordinal);
        string mainName = name;
        if (name.EndsWith("Tests", StringComparison.Ordinal))
        {
            mainName = name[..^5];
        }
        else if (name.EndsWith("Test", StringComparison.Ordinal))
        {
            mainName = name[..^4];
        }
        else if (name.StartsWith("Test", StringComparison.Ordinal) && name.Length > 4)
        {
            mainName = name[4..];
        }
        else if (name.EndsWith("IT", StringComparison.Ordinal) && name.Length > 2)
        {
            mainName = name[..^2];
        }
        List<string> candidates = [];
        void Add(string candidate)
        {
            if (candidate.Length > 0 && !candidates.Contains(candidate, StringComparer.Ordinal))
            {
                candidates.Add(candidate);
            }
        }
        string swappedDirectory = SwapTree(directory, isTest);
        if (isTest)
        {
            Add(Path.Combine(swappedDirectory, mainName + ext));
        }
        else
        {
            foreach (string testName in new[] { name + "Test", name + "Tests", "Test" + name })
            {
                Add(Path.Combine(swappedDirectory, testName + ext));
            }
        }
        if (isTest)
        {
            Add(Path.Combine(directory, mainName + ext));
        }
        else
        {
            foreach (string testName in new[] { name + "Test", name + "Tests", "Test" + name })
            {
                Add(Path.Combine(directory, testName + ext));
            }
        }
        return candidates;

        static string SwapTree(string directory, bool fromTest)
        {
            string slashed = directory.Replace('\\', '/');
            (string From, string To) = fromTest ? ("/src/test/java/", "/src/main/java/") : ("/src/main/java/", "/src/test/java/");
            if (slashed.Contains(From, StringComparison.Ordinal))
            {
                return slashed.Replace(From, To, StringComparison.Ordinal).Replace('/', Path.DirectorySeparatorChar);
            }
            (string FromK, string ToK) = fromTest ? ("/src/test/kotlin/", "/src/main/kotlin/") : ("/src/main/kotlin/", "/src/test/kotlin/");
            if (slashed.Contains(FromK, StringComparison.Ordinal))
            {
                return slashed.Replace(FromK, ToK, StringComparison.Ordinal).Replace('/', Path.DirectorySeparatorChar);
            }
            // A test folder named test or tests beside a main folder.
            return directory;
        }
    }

    /// <summary>Whether a path is a test file by its name or its <c>src/test</c> tree.</summary>
    public static bool IsTestPath(string path)
    {
        string name = Path.GetFileNameWithoutExtension(path);
        string slashed = path.Replace('\\', '/');
        return name.EndsWith("Test", StringComparison.Ordinal) || name.EndsWith("Tests", StringComparison.Ordinal)
            || name.StartsWith("Test", StringComparison.Ordinal)
            || slashed.Contains("/src/test/", StringComparison.Ordinal);
    }
}
