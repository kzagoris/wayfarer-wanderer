using System.Text.RegularExpressions;

namespace WayfarerWanderer.App;

internal static partial class OutputDiagnostics
{
    public static string BuildText(string text) => text.Contains('\u001b') ? AnsiStyle().Replace(text, string.Empty) : text;

    [GeneratedRegex(@"\x1b\[[0-9;:]*m")]
    private static partial Regex AnsiStyle();

    // Match compiler and tool syntax, so ordinary output mentioning an error stays ordinary.
    public static string? Colour(ReadOnlySpan<char> text)
    {
        text = text.Trim();
        const string exit = "Process finished with exit code ";
        if (text.StartsWith(exit, StringComparison.Ordinal) && int.TryParse(text[exit.Length..], out int code))
        {
            return code == 0 ? null : TokenKeys.Syntax_BuildError;
        }
        if (Error().IsMatch(text)) return TokenKeys.Syntax_BuildError;
        return Warning().IsMatch(text) ? TokenKeys.Syntax_BuildWarning : null;
    }

    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private const string SourcePosition = @"^.+?\.(?:java|kts?|form):\d+(?::\d+)?:\s*";

    [GeneratedRegex(@"^(?:\[ERROR\]|error:|ERROR\s+[-\[]|e:\s|FAILURE:|Cannot start\s)" +
        @"|^(?:\[INFO\]\s+)?BUILD (?:FAILED|FAILURE)\b|^> Task \S+ FAILED$" +
        @"|^(?:Exception in thread ""|Caused by:|Suppressed:)" +
        "|" + SourcePosition + "error:", Options)]
    private static partial Regex Error();

    [GeneratedRegex(@"^(?:\[WARN(?:ING)?\]|warn(?:ing)?:|WARN\s+[-\[]|w:\s)|" + SourcePosition + "warning:", Options)]
    private static partial Regex Warning();
}
