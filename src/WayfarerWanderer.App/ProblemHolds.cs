using System.Globalization;
using System.Text.RegularExpressions;
using Passenger.Text;
using WayfarerWanderer.App.Shell.Languages;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App;

/// <summary>What typing holds back, and how a statement's chain of syntax errors reads as one: the block of a method a caret
/// types in (an <c>if</c>'s, a <c>for</c>'s, a <c>try</c>'s, a lambda's), told by the code that heads its braces, and the
/// errors a half-written statement gives with the syntax error that stands for them.</summary>
public static partial class ProblemHolds
{
    /// <summary>The lines (from zero) of the block that holds new problems while typing at the innermost of
    /// <paramref name="blocks"/> goes on: a block inside a method's body (or a lambda's, or another such block), from the
    /// line its header starts on to its closing brace's, or to the end of the text where none closes it. Null for a type's
    /// body, a member's own body (a method's, an initializer's, a Kotlin top-level function's) and outside any braces: there
    /// a line holds alone.</summary>
    public static (int First, int Last)? HeldBlock(IReadOnlyList<CodeBlock> blocks, TextSnapshot text)
    {
        if (blocks.Count < 2 || IsTypeBody(blocks[0].Header) || IsTypeBody(blocks[1].Header))
        {
            return null;
        }
        CodeBlock block = blocks[0];
        int first = text.GetLineFromOffset(Math.Min(Math.Min(block.HeaderStart, block.Open), text.Length));
        int last = block.Close >= 0 ? text.GetLineFromOffset(Math.Min(block.Close, text.Length)) : text.LineCount - 1;
        return (first, Math.Max(first, last));
    }

    /// <summary>Whether braces headed by <paramref name="header"/> hold a type's members: a class, interface, enum, record
    /// or annotation of Java, a Kotlin class or object, or an anonymous class (<c>new Runnable()</c>).</summary>
    public static bool IsTypeBody(string header)
    {
        string plain = header;
        // Type parameters and arguments say nothing of the braces (<T extends Comparable<T>> heads a method).
        for (string was = string.Empty; was != plain;)
        {
            was = plain;
            plain = AngleBrackets().Replace(plain, " ");
        }
        return TypeWords().IsMatch(plain) || IsAnonymousClass(plain);
    }

    /// <summary>Whether a header ends in <c>new</c> a type and the arguments it is made with, as an anonymous class's does.</summary>
    private static bool IsAnonymousClass(string header)
    {
        string trimmed = header.TrimEnd();
        if (!trimmed.EndsWith(')'))
        {
            return false;
        }
        int depth = 0;
        int at = trimmed.Length - 1;
        for (; at >= 0; at--)
        {
            depth += trimmed[at] switch { ')' => 1, '(' => -1, _ => 0 };
            if (depth == 0)
            {
                break;
            }
        }
        return at > 0 && NewType().IsMatch(trimmed[..at]);
    }

    /// <summary>Whether a problem is a syntax error: the compiler could not read the code, as a statement half written
    /// leaves it. JDT's problem ids carry its syntax category's bit; kotlin-lsp names them SYNTAX.</summary>
    public static bool IsSyntax(JvmDiagnostic problem) =>
        problem.Severity == JvmDiagnosticSeverity.Error && problem.Code is { Length: > 0 } code
        && (code.Equals("SYNTAX", StringComparison.OrdinalIgnoreCase)
            || (int.TryParse(code, NumberStyles.None, CultureInfo.InvariantCulture, out int id) && (id & JdtSyntaxCategory) != 0));

    /// <summary>JDT's <c>IProblem.Syntax</c>.</summary>
    private const int JdtSyntaxCategory = 0x40000000;

    /// <summary>The errors of <paramref name="problems"/> that read as one, each chain led by the syntax error that stands for
    /// it, keyed by its leader: on a line with a syntax error, its first one leads every error starting on the line (a call
    /// left open gives <c>insert ")"</c> and <c>insert ";"</c> there, and the type mismatch its half condition makes), and
    /// a line's chain whose first error follows the last one's end with nothing but space between joins it (Kotlin's
    /// <c>Expecting an expression</c> at the start of the line after). <paramref name="text"/> is the text they were found
    /// in.</summary>
    public static Dictionary<JvmDiagnostic, List<JvmDiagnostic>> Chains(IReadOnlyList<JvmDiagnostic> problems, TextSnapshot text)
    {
        Dictionary<JvmDiagnostic, List<JvmDiagnostic>> chains = new(ReferenceEqualityComparer.Instance);
        List<JvmDiagnostic> errors = [.. problems.Where(p => p.Severity == JvmDiagnosticSeverity.Error)
            .OrderBy(p => p.StartLine).ThenBy(p => p.StartColumn)];
        if (!errors.Any(IsSyntax))
        {
            return chains;
        }
        (JvmDiagnostic Leader, int End)? last = null;
        foreach (IGrouping<int, JvmDiagnostic> line in errors.GroupBy(p => p.StartLine))
        {
            List<JvmDiagnostic> on = [.. line];
            if (on.FirstOrDefault(IsSyntax) is not { } leader)
            {
                last = null;
                continue;
            }
            int start = Offset(text, on[0].StartLine, on[0].StartColumn);
            int end = on.Max(p => Offset(text, p.EndLine, p.EndColumn));
            if (last is { } before && start >= before.End && OnlySpace(text, before.End, start))
            {
                chains[before.Leader].AddRange(on);
                last = (before.Leader, Math.Max(before.End, end));
                continue;
            }
            chains[leader] = [.. on.Where(p => !ReferenceEquals(p, leader))];
            last = (leader, end);
        }
        return chains;
    }

    private static int Offset(TextSnapshot text, int line, int column)
    {
        if (text.LineCount == 0)
        {
            return 0;
        }
        int at = Math.Clamp(line, 0, text.LineCount - 1);
        return text.GetOffset(new TextPosition(at, Math.Clamp(column, 0, text.GetLine(at).Length)));
    }

    private static bool OnlySpace(TextSnapshot text, int from, int to)
    {
        for (int at = from; at < Math.Min(to, text.Length); at++)
        {
            if (!char.IsWhiteSpace(text[at]))
            {
                return false;
            }
        }
        return true;
    }

    [GeneratedRegex(@"<[^<>]*>")]
    private static partial Regex AngleBrackets();

    [GeneratedRegex(@"(?<![\w$.:@])(class|interface|enum|extends|implements)(?![\w$])|@interface(?![\w$])|(?<![\w$.:@])record\s+[A-Za-z_$]|(?<![\w$.:@])object(?=\s*(:|[A-Za-z_]|$))")]
    private static partial Regex TypeWords();

    [GeneratedRegex(@"(?<![\w$.])new\s+[\w$.]+\s*$")]
    private static partial Regex NewType();
}
