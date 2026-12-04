using Passenger.Text;

namespace WayfarerWanderer.App.Shell.Languages;

/// <summary>A pair of braces of the code, <c>{</c> at <see cref="Open"/> and its <c>}</c> at <see cref="Close"/> (-1 when
/// none closes it near enough), and what heads it: the code from <see cref="HeaderStart"/> to the brace, its strings and
/// comments blanked (<c>if (ready)</c>, <c>public class Main</c>, <c>x -&gt;</c>).</summary>
public readonly record struct CodeBlock(int HeaderStart, int Open, int Close, string Header);

/// <summary>What a highlighter that has read a file's brackets tells of its blocks, from the colours of the text as it
/// stands: a brace in a string or a comment is none.</summary>
public interface ICodeBlocks
{
    /// <summary>The blocks <paramref name="offset"/> is inside, innermost first, at most <paramref name="levels"/> of them,
    /// each looked for near it; null where the colours are not yet those of <paramref name="text"/>, or the language has
    /// no braces of code.</summary>
    IReadOnlyList<CodeBlock>? BlocksAround(TextSnapshot text, int offset, int levels);

    /// <summary>Whether every bracket of the code <paramref name="text"/> opens is closed; null where the colours are not
    /// yet those of <paramref name="text"/>, or the language has no brackets of code.</summary>
    bool? BracketsClosed(TextSnapshot text);
}
