using System.Text.RegularExpressions;

namespace WayfarerWanderer.Jvm;

/// <summary>
/// What of an import is told, logged or kept, without the secrets a build may put in it.
/// <para>An address loses its user and password, wherever it is quoted. A compiler's argument is left out whole when it has an
/// address with a user in it, and, unless it is one of javac's own well-known options or the value of one, when it is set by a name
/// that says it is a secret (<c>-Adb.password=…</c>, <c>-J-Dapi.key=…</c>, <c>--auth-token …</c>) or its value looks like a token: 20
/// or more letters and digits in a row, mixed and of many kinds, or 32 or more hexadecimal digits, dashed or not, and no path.</para>
/// <para>The limit: a short secret, one of words or letters alone, or one with a slash in it, under a name that does not say so, is
/// taken for an ordinary value and kept.</para>
/// </summary>
internal static partial class Secrets
{
    /// <summary>javac's options that take a value, which is the argument after them or follows <c>=</c>.</summary>
    private static readonly HashSet<string> Valued = new(StringComparer.Ordinal)
    {
        "-source", "--source", "-target", "--target", "--release", "-encoding", "-d", "-h", "-s", "-cp", "-classpath", "--class-path", "-sourcepath", "--source-path",
        "-p", "--module-path", "--module-source-path", "--upgrade-module-path", "--system", "-processor", "-processorpath", "--processor-path", "--processor-module-path",
        "--add-exports", "--add-reads", "--add-modules", "--limit-modules", "--patch-module", "-m", "--module", "--module-version", "-Xmaxerrs", "-Xmaxwarns",
        "-bootclasspath", "-extdirs", "-endorseddirs",
    };

    public static string WithoutUsers(string said) => UserOfAddress().Replace(said, "://");

    /// <summary>The arguments that hold no secret, in order; the same list where all are such.</summary>
    public static IReadOnlyList<string> Without(IReadOnlyList<string> arguments)
    {
        List<string> kept = [];
        // What the argument before says of this one: the value of an option of javac's, or of one that is a secret by its name.
        bool own = false, secret = false;
        foreach (string argument in arguments)
        {
            bool isOption = argument.StartsWith('-'), isOwns = own && !isOption, isSecrets = secret && !isOption;
            own = Valued.Contains(argument);
            secret = isOption && !own && !argument.Contains('=') && !argument.StartsWith("-A", StringComparison.Ordinal) && SecretName().IsMatch(argument);
            if (!UserOfAddress().IsMatch(argument) && (own || isOwns || IsPlain(argument) || !isSecrets && !Holds(argument)))
            {
                kept.Add(argument);
            }
        }
        return kept.Count == arguments.Count ? arguments : kept;
    }

    private static bool IsPlain(string argument) => PlainOption().IsMatch(argument) || argument.IndexOf('=') is > 0 and var at && Valued.Contains(argument[..at]);

    /// <summary>Whether an argument that is not javac's holds a secret. A plugin's has several settings in the one.</summary>
    private static bool Holds(string argument)
    {
        foreach (string word in argument.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            int at = word.IndexOf('=');
            if (at > 0 && SecretName().IsMatch(word[..at]) || (at > 0 || !word.StartsWith('-')) && IsToken(word[(at + 1)..]))
            {
                return true;
            }
        }
        return false;
    }

    private static bool IsToken(string value) => value.IndexOfAny(['/', '\\']) < 0 && (HexToken().IsMatch(value) || LettersAndDigits().Matches(value).Any(run => IsMixed(run.Value)));

    /// <summary>Whether a run has letters and digits, at three bits a character or more, as words with a number after them seldom do.</summary>
    private static bool IsMixed(string run) => run.Any(char.IsAsciiDigit) && run.Any(char.IsAsciiLetter)
        && -run.GroupBy(letter => letter).Select(same => (double)same.Count() / run.Length).Sum(share => share * Math.Log2(share)) >= 3;

    [GeneratedRegex(@"://[^/\s]*@", RegexOptions.CultureInvariant)]
    private static partial Regex UserOfAddress();

    [GeneratedRegex(@"pass(?:word|wd|phrase|code)|\bpass$|pwd|secret|token|credential|auth(?!ors?\b)|(?:api|access|private|signing|encryption)[-_.]?key", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SecretName();

    [GeneratedRegex(@"^-(?:parameters|proc:\w+|g(?::[\w,]+)?|nowarn|deprecation|verbose|Werror|implicit:\w+|Xlint(?::[\w,-]+)?|Xdoclint[\w:,/*.-]*|-enable-preview)$", RegexOptions.CultureInvariant)]
    private static partial Regex PlainOption();

    [GeneratedRegex(@"^(?=.{32})[0-9a-fA-F]+(?:-[0-9a-fA-F]+)*$", RegexOptions.CultureInvariant)]
    private static partial Regex HexToken();

    [GeneratedRegex(@"[A-Za-z0-9+]{20,}", RegexOptions.CultureInvariant)]
    private static partial Regex LettersAndDigits();
}
