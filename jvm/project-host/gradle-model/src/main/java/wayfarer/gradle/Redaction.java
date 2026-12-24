package wayfarer.gradle;

import java.util.regex.Matcher;
import java.util.regex.Pattern;

/**
 * Words that a build had a part in, without what may be a secret: the one function that Gradle's own words pass before they are told,
 * logged or kept, in the daemon and in the host. An address loses its user and its query, {@code -P} and {@code -D} their value, and
 * whatever is called a password, a token, a secret, a key or a credential its value. {@code Secrets.Redacted} in the app has the same rules.
 */
public final class Redaction {
    /** The longest message, in characters. */
    public static final int LONGEST = 500;
    private static final String WITHHELD = "(withheld)";
    private static final String VALUE = "(?:\"[^\"]*\"?|'[^']*'?|[^\\s'\",;&)\\]}]+)";
    private static final Pattern USER = Pattern.compile("://[^/\\s'\"]*@");
    private static final Pattern QUERY = Pattern.compile("(://[^\\s'\"?#]*)(?:[?#][^\\s'\"]*)?");
    private static final Pattern PROPERTY = Pattern.compile("(?<![\\w-])((?:-[PD]|--(?:project|system)-prop[= ])\\s?(?!--(?:project|system)-prop[= ])(?>[\\w.\\-]+))(=(?!\\(withheld\\))" + VALUE + ")?");
    private static final Pattern NAMED = Pattern.compile("(?i)(?<![\\w.\\-])(?=[\\w.\\-]*(?:passw(?:or)?d|passphrase|token|secret|key|credential|authorization))((?>[\\w.\\-]+)[\"']?\\s*[=:]\\s*)(?:(?:bearer|basic)\\s+)?(?!//|\\(withheld\\))"
            + VALUE);

    /** Names that say of what is given to them that it is a secret, where they end with one of these. */
    private static final String NAME = "(?:passw(?:or)?d|pwd|passphrase|passcode|secret|token|credentials?|auth|authorization|(?:api|access|private|signing|encryption)[-_.]?key)";
    /** Ahead of a value: six characters or more with a digit among them, as words seldom are. */
    private static final String SURE = "(?!\\(withheld\\))(?=[\"']?[^\\s\"']{6})(?=[\"']?[^\\s\"'\\d]*\\d)";
    private static final Pattern SURE_USER = Pattern.compile("://[^/\\s'\"@:]*:[^/\\s'\"]*@");
    private static final Pattern SURE_QUERY = Pattern.compile("(?i)(?<=[\\w/.\\-])\\?(?=[^\\s'\"?]*(?:passw(?:or)?d|pwd|token|secret|key|sig|signature|auth|credential)=[^\\s'\"?&])[^\\s'\"?]*");
    private static final Pattern SURE_PROPERTY = Pattern.compile("(?i)(?<![\\w.\\-])((?>-{1,2}[\\w.\\-]+)(?<=" + NAME + ")=)(?!\\(withheld\\)|[\"']?(?:[<$%{]|(?:true|false|none|null)\\b))" + VALUE);
    private static final Pattern SURE_HEADER = Pattern.compile("(?i)\\b(authorization[\"']?\\s*[=:]\\s*[\"']?(?:bearer|basic)\\s+)(?!\\(withheld\\)|auth)" + VALUE);
    private static final Pattern SURE_NAMED = Pattern.compile("(?i)(?<![\\w.\\-])(?!token(?:\\s*:|\\s+=))((?>[\\w.\\-]+)(?<=" + NAME + ")(?:[\"']?\\s*=\\s*|[\"']\\s*:\\s*|:\\s+))" + SURE + VALUE);
    private static final Pattern SURE_OPTION = Pattern.compile("(?i)((?<![\\w.\\-])(?>-{1,2}[\\w.\\-]+)(?<=" + NAME + ")\\s+|\\bbearer\\s+)" + SURE + VALUE);
    /** Tokens of a well-known make: GitHub's, GitLab's, Slack's, npm's, AWS's, a JWT. */
    private static final Pattern TOKEN = Pattern.compile("\\b(?:gh[oprsu]_[A-Za-z0-9]{16,}|github_pat_\\w{16,}|glpat-[\\w\\-]{16,}|xox[abeoprs]-[\\w\\-]{10,}|npm_[A-Za-z0-9]{16,}|(?:AKIA|ASIA)[A-Z0-9]{16}|(?<!-)eyJ[\\w\\-]{8,}\\.[\\w\\-]{8,}\\.[\\w\\-]*)");

    private Redaction() {
    }

    /** All of the words, less what may be a secret. */
    public static String of(String said) {
        String left = USER.matcher(said).replaceAll("://");
        left = QUERY.matcher(left).replaceAll("$1");
        // Each is gone past whole, with a value or without: a long line of them is looked through once.
        Matcher property = PROPERTY.matcher(left);
        StringBuffer told = new StringBuffer();
        while (property.find()) {
            property.appendReplacement(told, property.group(2) == null ? "$0" : "$1=" + WITHHELD);
        }
        left = property.appendTail(told).toString();
        return sure(NAMED.matcher(left).replaceAll("$1" + WITHHELD));
    }

    /**
     * All of the words, less what surely is a secret, and every other as it was: the password of an address, a query with a value called
     * one, {@code -Dpassword=...}, {@code Authorization: Bearer ...}, what has a digit in it and six characters or more after
     * {@code --auth-token}, {@code password=} or the like, and a token of a well-known make. {@code Secrets.WithoutSure} in the app has the same rules.
     */
    public static String sure(String said) {
        String left = SURE_USER.matcher(said).replaceAll("://");
        left = SURE_QUERY.matcher(left).replaceAll("");
        left = SURE_PROPERTY.matcher(left).replaceAll("$1" + WITHHELD);
        left = SURE_HEADER.matcher(left).replaceAll("$1" + WITHHELD);
        left = SURE_NAMED.matcher(left).replaceAll("$1" + WITHHELD);
        left = SURE_OPTION.matcher(left).replaceAll("$1" + WITHHELD);
        return TOKEN.matcher(left).replaceAll(WITHHELD);
    }

    /** The same as a message: its first line alone, and no longer than one may be. */
    public static String message(String said) {
        // Cut before it is searched, and after: words of any length may come.
        String text = said.length() > 8 * LONGEST ? said.substring(0, 8 * LONGEST) : said;
        text = text.trim();
        int newline = text.indexOf('\n');
        text = of(newline < 0 ? text : text.substring(0, newline).trim());
        return text.length() > LONGEST ? text.substring(0, LONGEST - 1) + "…" : text;
    }
}
