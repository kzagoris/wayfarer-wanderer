namespace WayfarerWanderer.Jvm;

/// <summary>The class patterns a normal step will not enter (<c>addClassExclusionFilter</c> patterns): the defaults
/// the debug adapter starts with, and how a pattern is checked before it is sent, so one typed or written by hand
/// badly can never break stepping. One source for the defaults on this side; the adapter's own list is kept equal
/// to it by test.</summary>
public static class JvmStepFilters
{
    /// <summary>The patterns stepping excludes until the person changes them.</summary>
    public static IReadOnlyList<string> Defaults { get; } =
        ["java.*", "javax.*", "jdk.*", "sun.*", "com.sun.*", "kotlin.jvm.internal.*"];

    /// <summary>Why <paramref name="pattern"/> is no pattern <c>addClassExclusionFilter</c> takes (a class name,
    /// with one <c>*</c> only at its start or its end); null where it is one.</summary>
    public static string? WhyNot(string? pattern)
    {
        string text = pattern?.Trim() ?? string.Empty;
        if (text.Length == 0)
        {
            return "is empty: give a class name pattern such as java.*";
        }
        int stars = text.Count('*');
        if (stars > 1)
        {
            return "has more than one '*': a pattern has at most one, at its start or its end";
        }
        if (stars == 1 && text != "*" && text[0] != '*' && text[^1] != '*')
        {
            return "has '*' away from its start or end: a pattern's '*' stands at its start or its end";
        }
        string name = stars == 1 ? text.Trim('*') : text;
        // The dot the star stood behind or ahead of ("java.*", "*.Impl") is the pattern's, not the name's.
        if (stars == 1 && text[0] == '*' && name.StartsWith('.'))
        {
            name = name[1..];
        }
        if (stars == 1 && text[^1] == '*' && name.EndsWith('.'))
        {
            name = name[..^1];
        }
        if (name.Length == 0)
        {
            return null;
        }
        foreach (string part in name.Split('.'))
        {
            if (part.Length == 0 || !(char.IsLetter(part[0]) || part[0] is '_' or '$')
                || part.Any(c => !(char.IsLetterOrDigit(c) || c is '_' or '$')))
            {
                return "is not a class name pattern: dotted class and package names, with at most one '*' at the start or end";
            }
        }
        return null;
    }

    /// <summary>Whether <paramref name="pattern"/> is one <c>addClassExclusionFilter</c> takes.</summary>
    public static bool IsValid(string? pattern) => WhyNot(pattern) is null;

    /// <summary>The patterns of <paramref name="patterns"/> that are valid (trimmed, each once, in order): what
    /// is sent to the adapter, so a bad value kept by hand in settings.json is left out rather than breaking a step.</summary>
    public static string[] ValidOnly(IEnumerable<string?>? patterns)
    {
        List<string> valid = [];
        foreach (string? pattern in patterns ?? [])
        {
            string text = pattern?.Trim() ?? string.Empty;
            if (text.Length > 0 && IsValid(text) && !valid.Contains(text, StringComparer.Ordinal))
            {
                valid.Add(text);
            }
        }
        return [.. valid];
    }
}
