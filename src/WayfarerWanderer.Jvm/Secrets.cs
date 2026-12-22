using System.Text.RegularExpressions;

namespace WayfarerWanderer.Jvm;

/// <summary>
/// What of an import is told, logged or kept, without the secrets a build may put in it.
/// <para>An address loses its user and password, wherever it is quoted. A compiler's argument is left out whole when it has an
/// address with a user in it, and, unless it is one of javac's own well-known options or the value of one, when it is set by a name
/// that says it is a secret (<c>-Adb.password=…</c>, <c>-J-Dapi.key=…</c>, <c>--auth-token …</c>) or its value looks like a token: 20
/// or more letters and digits in a row, mixed and of many kinds, or 32 or more hexadecimal digits, dashed or not, and no path.</para>
/// <para>Each language's arguments are judged by its own compiler's options: Java's by <see cref="WithoutJavacs"/>, Kotlin's by
/// <see cref="HoldsKotlincs"/>. An option of a Kotlin compiler plugin (<c>plugin:id:key=value</c>) is judged by its key and its value,
/// whatever its plugin is called.</para>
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

    /// <summary>The longest message of <see cref="Redacted"/>, in characters.</summary>
    internal const int LongestMessage = 500;

    /// <summary>Why something of a module's platforms is not known, without what may be a secret: the host has said it so already (its
    /// <c>Redaction</c>, the same rules), and what is kept was written by whoever wrote it. An address loses its user and query, <c>-P</c> and
    /// <c>-D</c> their value, and whatever is called a password, token, secret, key or credential its own.</summary>
    public static string Redacted(string said)
    {
        string left = QueryOfAddress().Replace(WholeUserOfAddress().Replace(said.Length > 8 * LongestMessage ? said[..(8 * LongestMessage)] : said, "://"), "$1");
        left = NamedValue().Replace(PropertyValue().Replace(left, "$1(withheld)"), "$1(withheld)");
        return left.Length > LongestMessage ? left[..(LongestMessage - 1)] + "…" : left;
    }

    /// <summary>Words to be shown or logged that a build may have had a part in: each that may be a secret, or is the value of what is one
    /// by its name (<c>--auth-token …</c>, <c>password: …</c>), is said to be withheld.</summary>
    public static string WithoutAny(string said)
    {
        bool isValue = false;
        return Word().Replace(said, one =>
        {
            string word = one.Value;
            bool isSecret = isValue || IsSecret("", word);
            isValue = (word[0] == '-' || word[^1] is ':' or '=') && word.IndexOf('=') is var at && (at < 0 || at == word.Length - 1) && SecretName().IsMatch(word);
            return isSecret ? "(withheld)" : word;
        });
    }

    /// <summary>Those of javac's arguments that hold no secret, in order; the same list where all are such.</summary>
    public static IReadOnlyList<string> WithoutJavacs(IReadOnlyList<string> arguments)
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

    /// <summary>Whether one of kotlinc's arguments holds a secret, taken apart as the compiler takes them (<see cref="KotlinArgument"/>).</summary>
    public static bool HoldsKotlincs(IReadOnlyList<string> arguments)
    {
        // The option before is none of kotlinc's, and a secret by its name: a word that is no option is its value.
        bool isValue = false;
        foreach (KotlinArgument one in KotlinArgument.Of(arguments))
        {
            if (one.Written.Any(HasUser) || one.Name is null && isValue) return true;
            isValue = false;
            if (one.PluginOptions is { } options)
            {
                if (options.Any(option => IsSecret(option.Key, option.Value))) return true;
            }
            else if (!one.IsPlain)
            {
                // One that has Java's arguments, or a script's settings, has several in the one.
                if (one.Written.Concat(KotlinArgument.Listed(one.Value ?? "")).Any(Holds)) return true;
                isValue = one is { Name: { } name, Value: null } && SecretName().IsMatch(name);
            }
        }
        return false;
    }

    /// <summary>Whether an option of a compiler plugin holds a secret, by its key or by its value.</summary>
    public static bool IsSecret(string key, string value) => HasUser(value) || HasUser(key) || SecretName().IsMatch(key) || IsToken(key) || IsToken(value) || Holds(value);

    /// <summary>Whether an address in some words has a user in it.</summary>
    public static bool HasUser(string said) => UserOfAddress().IsMatch(said);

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

    private const string Value = @"(?:""[^""]*""?|'[^']*'?|[^\s'"",;&)\]}]+)";

    [GeneratedRegex(@"://[^/\s'""]*@", RegexOptions.CultureInvariant)]
    private static partial Regex WholeUserOfAddress();

    [GeneratedRegex(@"(://[^\s'""?#]*)[?#][^\s'""]*", RegexOptions.CultureInvariant)]
    private static partial Regex QueryOfAddress();

    [GeneratedRegex(@"(?<![\w-])((?:-[PD]|--(?:project|system)-prop[= ])\s?[\w.\-]+=)(?!\(withheld\))" + Value, RegexOptions.CultureInvariant)]
    private static partial Regex PropertyValue();

    [GeneratedRegex(@"([\w.\-]*(?:passw(?:or)?d|passphrase|token|secret|key|credential|authorization)[\w.\-]*[""']?\s*[=:]\s*)(?:(?:bearer|basic)\s+)?(?!//|\(withheld\))" + Value, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NamedValue();

    [GeneratedRegex(@"\S+", RegexOptions.CultureInvariant)]
    private static partial Regex Word();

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
