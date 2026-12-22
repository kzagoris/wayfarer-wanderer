package wayfarer.gradle;

import java.util.regex.Pattern;

/**
 * Words that a build had a part in, without what may be a secret: the one function that Gradle's own words pass before they are told,
 * logged or kept, in the daemon and in the host. An address loses its user and its query, {@code -P} and {@code -D} their value, and
 * whatever is called a password, a token, a secret, a key or a credential its value.
 */
public final class Redaction {
    /** The longest message, in characters. */
    public static final int LONGEST = 500;
    private static final String WITHHELD = "(withheld)";
    private static final String VALUE = "(?:\"[^\"]*\"?|'[^']*'?|[^\\s'\",;&)\\]}]+)";
    private static final Pattern USER = Pattern.compile("://[^/\\s'\"]*@");
    private static final Pattern QUERY = Pattern.compile("(://[^\\s'\"?#]*)[?#][^\\s'\"]*");
    private static final Pattern PROPERTY = Pattern.compile("(?<![\\w-])((?:-[PD]|--(?:project|system)-prop[= ])\\s?[\\w.\\-]+=)(?!\\(withheld\\))" + VALUE);
    private static final Pattern NAMED = Pattern.compile("(?i)([\\w.\\-]*(?:passw(?:or)?d|passphrase|token|secret|key|credential|authorization)[\\w.\\-]*[\"']?\\s*[=:]\\s*)(?:(?:bearer|basic)\\s+)?(?!//|\\(withheld\\))"
            + VALUE);

    private Redaction() {
    }

    /** All of the words, less what may be a secret. */
    public static String of(String said) {
        String left = USER.matcher(said).replaceAll("://");
        left = QUERY.matcher(left).replaceAll("$1");
        left = PROPERTY.matcher(left).replaceAll("$1" + WITHHELD);
        return NAMED.matcher(left).replaceAll("$1" + WITHHELD);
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
