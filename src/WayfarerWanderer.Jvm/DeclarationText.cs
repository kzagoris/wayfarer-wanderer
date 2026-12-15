using System.Text.RegularExpressions;

namespace WayfarerWanderer.Jvm;

/// <summary>What a Java or Kotlin method's own text says of it, where its outline does not: whether it can be
/// overridden, and whether it is a <c>main</c> the Java launcher starts.</summary>
public static partial class DeclarationText
{
    /// <summary>Whether the modifiers before a method's name rule out an override: static, private or final.
    /// <paramref name="header"/> is its text up to its name; comments and literals in it are not read.</summary>
    public static bool RulesOutOverride(string header, bool kotlin) =>
        FixedPattern().IsMatch(JunitTestDiscovery.MaskCommentsAndLiterals(header, kotlin));

    /// <summary>Whether a Java method named <c>main</c> is one the launcher of Java 25 and later (JEP 512) starts, as
    /// the project host's MainScan has it: void, not private, taking a <c>String[]</c> or nothing, and static unless a
    /// class holds it. <paramref name="header"/> is its text up to its name, <paramref name="rest"/> its text after.</summary>
    public static bool IsJavaMain(string header, string rest, bool inClass)
    {
        string before = JunitTestDiscovery.MaskCommentsAndLiterals(header, kotlin: false);
        return VoidPattern().IsMatch(before) && !UnlaunchablePattern().IsMatch(before)
            && (inClass || StaticPattern().IsMatch(before))
            && MainParametersPattern().IsMatch(JunitTestDiscovery.MaskCommentsAndLiterals(rest, kotlin: false));
    }

    [GeneratedRegex(@"\b(?:static|private|final)\b")]
    private static partial Regex FixedPattern();

    [GeneratedRegex(@"\bstatic\b")]
    private static partial Regex StaticPattern();

    [GeneratedRegex(@"\bvoid\s*$")]
    private static partial Regex VoidPattern();

    [GeneratedRegex(@"\b(?:private|abstract)\b")]
    private static partial Regex UnlaunchablePattern();

    [GeneratedRegex(@"^\s*\(\s*(?:(?:final\s+)?(?:java\s*\.\s*lang\s*\.\s*)?String\s*(?:(?:\[\s*\]|\.\.\.)\s*[\w$]+|\s[\w$]+\s*\[\s*\])\s*)?\)")]
    private static partial Regex MainParametersPattern();
}
