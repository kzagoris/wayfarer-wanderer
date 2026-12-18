using System.Text;

namespace WayfarerWanderer.Jvm.Profiling;

/// <summary>Takes what looks like a secret out of another program's command line before it is shown. <c>jcmd -l</c> gives the
/// line with its quotes gone, so where a secret with spaces ends is not known: all from a secret's name to the next option
/// is taken out, and the word right after the name whatever it begins with. It would rather hide an argument that was no
/// secret than show one that was. Another program chooses the line, so each word is read through a fixed number of times,
/// whatever it holds, and what is shown has a limit.</summary>
public static class CommandLineSecrets
{
    public const string Hidden = "***";

    /// <summary>The most of a line that is shown, the <c>…</c> that ends a longer one not counted.</summary>
    public const int MostShown = 1024;

    /// <summary>The words that say a value is a secret, wherever in its name they are (<c>-Ddb.password</c>,
    /// <c>--apiKey</c>, <c>AWS_SECRET_ACCESS_KEY</c>); <c>pin</c> besides, where no letter follows it.</summary>
    private static readonly string[] Names =
        ["pass", "pwd", "secret", "token", "credential", "key", "auth", "bearer", "cookie", "session", "signature", "jwt"];

    /// <summary>How a secret is presented, the secret itself the next word.</summary>
    private static readonly string[] Schemes = ["bearer", "basic", "digest", "negotiate"];

    /// <summary>Keys known by how they begin, whatever names them, and how much must follow: GitHub's, GitLab's, the sk- of
    /// several services, Google's, AWS's, and a JSON web token.</summary>
    private static readonly (string Prefix, int Least, bool Dashes)[] KnownKeys =
    [
        ("ghp_", 16, false), ("gho_", 16, false), ("ghu_", 16, false), ("ghs_", 16, false), ("ghr_", 16, false),
        ("github_pat_", 16, false), ("glpat-", 16, true), ("sk-", 16, true), ("AIza", 20, true),
        ("AKIA", 12, false), ("ASIA", 12, false), ("eyJ", 16, true),
    ];

    /// <summary>The line with every secret as <see cref="Hidden"/>, no longer than <see cref="MostShown"/>.</summary>
    public static string Redact(string line)
    {
        ArgumentNullException.ThrowIfNull(line);
        StringBuilder shown = new();
        // The next word is a secret whatever it looks like; it stands as Hidden unless one stands for it already.
        bool awaiting = false;
        bool standsHidden = false;
        // What follows is more of a secret until the next option.
        bool hiding = false;
        bool user = false;
        foreach (string word in line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            if (awaiting || (hiding && word[0] != '-'))
            {
                if (awaiting && !standsHidden)
                {
                    Show(Hidden);
                }
                // "Authorization: Bearer abc": what was hidden may name the secret still to come.
                awaiting = NamesNext(word) || AfterName(word) == word.Length;
                (standsHidden, hiding, user) = (true, true, false);
            }
            else
            {
                (hiding, standsHidden) = (false, false);
                string said = WithoutKnownKeys(WithoutSignIn(word, ref hiding));
                bool userOption = IsUserOption(word);
                if ((user || userOption) && UserEnd(said, userOption) is int end and >= 0)
                {
                    said = said[..end] + ":" + Hidden;
                    hiding = true;
                }
                user = userOption;
                if (AfterName(said) is int value and >= 0)
                {
                    awaiting = value == said.Length || IsScheme(said.AsSpan(value));
                    said = said[..value] + Hidden;
                    (hiding, standsHidden) = (true, true);
                }
                else if (NamesNext(word))
                {
                    awaiting = true;
                }
                Show(said);
            }
            if (shown.Length > MostShown)
            {
                int cut = char.IsHighSurrogate(shown[MostShown - 1]) ? MostShown - 1 : MostShown;
                return shown.ToString(0, cut) + "…";
            }
        }
        return shown.ToString();

        void Show(string said)
        {
            if (shown.Length > 0)
            {
                shown.Append(' ');
            }
            shown.Append(said);
        }
    }

    private static bool IsWord(char c) => char.IsLetterOrDigit(c) || c == '_';

    private static bool IsName(char c) => IsWord(c) || c is '.' or '-' or '[' or ']';

    private static bool IsScheme(ReadOnlySpan<char> word)
    {
        foreach (string scheme in Schemes)
        {
            if (word.Equals(scheme, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    private static bool NamesSecret(ReadOnlySpan<char> name)
    {
        foreach (string secret in Names)
        {
            if (name.Contains(secret, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        for (int from = 0; name[from..].IndexOf("pin", StringComparison.OrdinalIgnoreCase) is int at and >= 0;)
        {
            from += at + 3;
            if (from == name.Length || !char.IsAsciiLetter(name[from]))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>Whether a word is a secret's name whole, its value the next word: an option's, or a scheme.</summary>
    private static bool NamesNext(string word)
    {
        if (IsScheme(word))
        {
            return true;
        }
        if (word[0] is not ('-' or '/'))
        {
            return false;
        }
        ReadOnlySpan<char> name = word.AsSpan(1);
        foreach (char c in name)
        {
            if (!IsWord(c) && c is not ('.' or '-'))
            {
                return false;
            }
        }
        return NamesSecret(name);
    }

    /// <summary>Where the value of the first secret named within a word begins, after its <c>=</c>, <c>:</c> or
    /// <c>%3D</c> (an option's, a query's or a JDBC URL's); -1 where the word names none. Each name is looked through once.</summary>
    private static int AfterName(string word)
    {
        int name = 0;
        for (int at = 0; at < word.Length; at++)
        {
            char c = word[at];
            if (IsName(c))
            {
                continue;
            }
            int parted = c is '=' or ':' ? 1
                : c == '%' && word.AsSpan(at).StartsWith("%3D", StringComparison.OrdinalIgnoreCase) ? 3
                : 0;
            if (parted > 0 && NamesSecret(word.AsSpan(name, at - name)))
            {
                return at + parted;
            }
            name = at + Math.Max(parted, 1);
            at = name - 1;
        }
        return -1;
    }

    /// <summary>A word without who its URL signs in as: everything to its last <c>@</c>, as a password may hold a <c>/</c> or
    /// an <c>@</c>. A URL cut short within a password (it held a space) has no <c>@</c>, and what stands where a port would is
    /// taken out, with the words after it.</summary>
    private static string WithoutSignIn(string word, ref bool hiding)
    {
        int last = word.LastIndexOf('@');
        int host = word.IndexOf("://", StringComparison.Ordinal);
        if (host >= 0)
        {
            host += 3;
            if (last >= host)
            {
                return word[..host] + Hidden + word[last..];
            }
            int length = word.AsSpan(host).IndexOfAny("/?#;,");
            ReadOnlySpan<char> authority = length < 0 ? word.AsSpan(host) : word.AsSpan(host, length);
            int colon = authority.IndexOf(':');
            if (colon < 0 || authority[0] == '[' || authority[(colon + 1)..].IndexOfAnyExceptInRange('0', '9') < 0)
            {
                return word;
            }
            hiding = true;
            return word[..(host + colon + 1)] + Hidden;
        }
        // Oracle's jdbc:oracle:thin:scott/tiger@host.
        if (last > 0 && word.Contains("jdbc:", StringComparison.OrdinalIgnoreCase))
        {
            int slash = word.IndexOf('/');
            int from = word.LastIndexOf(':', slash >= 0 && slash < last ? slash : last) + 1;
            return from < last ? word[..from] + Hidden + word[last..] : word;
        }
        return word;
    }

    private static bool IsUserOption(string word) =>
        word.StartsWith("-u", StringComparison.Ordinal) || word.StartsWith("--user", StringComparison.OrdinalIgnoreCase)
        || word.StartsWith("--proxy-user", StringComparison.OrdinalIgnoreCase);

    /// <summary>Where a user's name ends and their password begins, as <c>-u</c> and <c>--user</c> take the two; -1 where the
    /// word is not both.</summary>
    private static int UserEnd(string word, bool option)
    {
        int from = 0;
        if (option)
        {
            foreach (string name in (ReadOnlySpan<string>)["--proxy-user", "--username", "--user", "-u"])
            {
                if (word.StartsWith(name, StringComparison.OrdinalIgnoreCase))
                {
                    from = name.Length;
                    break;
                }
            }
            if (from < word.Length && word[from] == '=')
            {
                from++;
            }
        }
        int end = word.AsSpan(from).IndexOfAny(":/\\=") is int at and >= 0 ? from + at : -1;
        return end > from && word[end] == ':' && end + 1 < word.Length && word[end + 1] is not ('/' or '\\') ? end : -1;
    }

    /// <summary>A word without the keys known by their look. A key begins where a word's letters do, and what was looked
    /// through for one is never looked through again.</summary>
    private static string WithoutKnownKeys(string word)
    {
        StringBuilder? without = null;
        int kept = 0;
        for (int at = 0; at < word.Length; at++)
        {
            if ((at > 0 && IsWord(word[at - 1])) || KeyEnd(word, at) is not (int end and > 0))
            {
                continue;
            }
            (without ??= new StringBuilder()).Append(word, kept, at - kept).Append(Hidden);
            kept = end;
            at = end - 1;
        }
        return without is null ? word : without.Append(word, kept, word.Length - kept).ToString();
    }

    /// <summary>Where the key beginning at <paramref name="at"/> ends, or 0. One too short to be a key was looked through no
    /// further than its least length.</summary>
    private static int KeyEnd(string word, int at)
    {
        ReadOnlySpan<char> rest = word.AsSpan(at);
        foreach ((string prefix, int least, bool dashes) in KnownKeys)
        {
            if (rest.StartsWith(prefix, StringComparison.Ordinal))
            {
                return Run(prefix.Length, least, dashes, dots: prefix == "eyJ");
            }
        }
        // Slack's: xoxb-, xoxp- and the others.
        return rest.Length > 5 && rest.StartsWith("xox", StringComparison.Ordinal) && char.IsAsciiLetterLower(rest[3]) && rest[4] == '-'
            ? Run(5, 8, dashes: true, dots: false) : 0;

        int Run(int from, int least, bool dashes, bool dots)
        {
            int end = at + from;
            while (end < word.Length && (IsWord(word[end]) || (dashes && word[end] == '-') || (dots && word[end] == '.')))
            {
                end++;
            }
            return end - at - from >= least ? end : 0;
        }
    }
}
