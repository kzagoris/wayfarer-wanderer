using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Passenger.Core;

namespace WayfarerWanderer.Jvm;

/// <summary>
/// One <c>@Preview</c> function for the Compose previewer (<c>jvm/compose-previewer</c>) to draw, on Passenger's preview
/// wire (<see cref="PreviewWire"/>): the batch of the file's previews it belongs to (a newer batch drops what is left of an
/// older one), the class the Compose compiler put it on (its file's facade, <c>app.WorkspacesKt</c>), its name, the size
/// it asks for in dp (null for its content's own) and the colour drawn behind it as ARGB (null for none). <see
/// cref="PreviewRequest.Xaml"/> is left empty: the previewer draws the module's built classes, not the text. The
/// previewer's Java end reads it in <c>ComposeRequests.java</c>; the golden example under
/// <c>jvm/compose-previewer/protocol</c> is read by the tests of both ends.
/// </summary>
public sealed record ComposePreviewRequest : PreviewRequest
{
    public int Batch { get; init; }

    public required string ClassName { get; init; }

    public required string Function { get; init; }

    public double? WidthDp { get; init; }

    public double? HeightDp { get; init; }

    public long? Background { get; init; }
}

/// <summary>The Compose previewer's staged jar. It runs on the module's JDK with the module's runtime classpath and built
/// classes after it (<c>java -Djava.awt.headless=true -cp compose-previewer.jar&lt;sep&gt;&lt;classpath&gt;
/// wayfarer.preview.ComposePreviewMain</c>), so it draws with the module's own Compose, Skiko and fonts.</summary>
public static class ComposePreviewer
{
    public const string MainClass = "wayfarer.preview.ComposePreviewMain";

    /// <summary>The previewer's command for a module (<see cref="JvmPreviewers.Command"/>), headless: it never opens a
    /// window. Null, with why, for a module without a JDK or a classpath.</summary>
    public static (ProcessStartInfo? Start, string? WhyNot) Command(JvmModule module, string jar, JvmSourceSet? set = null) =>
        JvmPreviewers.Command(module, jar, MainClass, ["-Djava.awt.headless=true"], set);

    /// <summary>The previewer's jar beside the app (<c>compose-previewer/compose-previewer.jar</c>), else under the
    /// repository's <c>artifacts/compose-previewer</c> above the app; null when none is found.</summary>
    public static string? Locate() => JvmPreviewers.Locate("compose-previewer");
}

/// <summary>A <c>@Preview</c> of a Kotlin file: the function it is on, the name it gives (null for none), where the
/// annotation is (its line from 1, and its offset) and where the function ends, the size it asks for in dp, whether it
/// asks for a background and of what colour (ARGB; 0 for the default, white), and whether the function takes parameters
/// (a <c>@PreviewParameter</c>), which the previewer does not draw.</summary>
public sealed record ComposePreviewFunction(
    string Function,
    string? Name,
    int Line,
    int Start,
    int End,
    double? WidthDp,
    double? HeightDp,
    bool ShowBackground,
    long BackgroundColor,
    bool TakesParameters)
{
    /// <summary>The preview as its card is headed: <c>RowsDark</c>, or <c>RowsDark · Dark</c> for one it names.</summary>
    public string Label => Name is { Length: > 0 } name ? $"{Function} · {name}" : Function;

    /// <summary>The colour drawn behind it as ARGB: the one it names, white where it names none, null without
    /// <c>showBackground</c>.</summary>
    public long? Background => ShowBackground ? (BackgroundColor != 0 ? BackgroundColor : 0xFFFFFFFFL) : null;
}

/// <summary>A Kotlin file's previews: the class its top-level functions compile to (its facade) and its <c>@Preview</c>
/// functions in the order they appear.</summary>
public sealed record ComposePreviewFile(string ClassName, IReadOnlyList<ComposePreviewFunction> Previews);

/// <summary>Finds a Kotlin file's top-level <c>@Preview</c> functions in its text as it stands, as Android Studio's and
/// IntelliJ IDEA's Compose previews list them: <c>@Preview</c> from <c>androidx.compose.ui.tooling.preview</c> (Compose
/// Multiplatform 1.10 on) or the older <c>androidx.compose.desktop.ui.tooling.preview</c>, by its simple or qualified
/// name, with its <c>name</c>, <c>widthDp</c>, <c>heightDp</c>, <c>showBackground</c> and <c>backgroundColor</c>.
/// Comments and string literals are skipped; a function inside a class or object is not a top-level preview and is left
/// out, as is a multipreview annotation's own declaration.</summary>
public static partial class ComposePreviews
{
    /// <summary>Whether the text has a <c>@Preview</c> anywhere, cheaply, before it is read whole.</summary>
    public static bool MayHavePreviews(string text) => text.Contains("Preview", StringComparison.Ordinal);

    /// <summary>The file's facade and its previews.</summary>
    public static ComposePreviewFile Scan(string text, string path)
    {
        ArgumentNullException.ThrowIfNull(text);
        string code = Mask(text);
        string className = FacadeName(text, code, path);
        if (!MayHavePreviews(text))
        {
            return new ComposePreviewFile(className, []);
        }
        int[] depth = Depths(code);
        List<ComposePreviewFunction> previews = [];
        List<(int Start, IReadOnlyDictionary<string, string> Arguments)> pending = [];
        int at = 0;
        foreach (Match annotation in PreviewAnnotation().Matches(code))
        {
            if (annotation.Index < at || depth[annotation.Index] != 0)
            {
                continue;
            }
            int end = annotation.Index + annotation.Length;
            IReadOnlyDictionary<string, string> arguments = new Dictionary<string, string>();
            int open = SkipSpace(code, end);
            if (open < code.Length && code[open] == '(' && Closing(code, open) is int close)
            {
                arguments = Arguments(text, code, open + 1, close);
                end = close + 1;
            }
            pending.Add((annotation.Index, arguments));
            // What follows: more annotations (each @Preview its own card), modifiers, then the function.
            if (FollowingFunction(code, end) is not { } function)
            {
                // Another @Preview of the same function follows, or this one is not on a function (a multipreview's
                // own annotation class).
                if (!NextIsAnnotation(code, end))
                {
                    pending.Clear();
                }
                at = end;
                continue;
            }
            foreach ((int start, IReadOnlyDictionary<string, string> named) in pending)
            {
                previews.Add(new ComposePreviewFunction(
                    function.Name,
                    Text(named, "name"),
                    LineOf(text, start),
                    start,
                    function.End,
                    Number(named, "widthDp"),
                    Number(named, "heightDp"),
                    named.TryGetValue("showBackground", out string? shown) && shown.Trim() == "true",
                    (long)(Number(named, "backgroundColor") ?? 0),
                    function.TakesParameters));
            }
            pending.Clear();
            at = function.HeaderEnd;
        }
        return new ComposePreviewFile(className, previews);
    }

    /// <summary>The class a Kotlin file's top-level functions compile to: its <c>@file:JvmName</c>, else its file name with
    /// its first letter raised and <c>Kt</c> after it (<c>Workspaces.kt</c> → <c>WorkspacesKt</c>), in its package.</summary>
    public static string FacadeName(string text, string code, string path)
    {
        string package = PackageLine().Match(code) is { Success: true } line ? line.Groups["name"].Value : string.Empty;
        string simple;
        if (JvmName().Match(text) is { Success: true } named && code.Length >= named.Index + 5 && code.Substring(named.Index, 5) == "@file")
        {
            simple = named.Groups["name"].Value;
        }
        else
        {
            string file = Path.GetFileNameWithoutExtension(path);
            StringBuilder name = new(file.Length + 2);
            foreach (char c in file)
            {
                name.Append(char.IsLetterOrDigit(c) || c == '_' ? c : '_');
            }
            if (name.Length > 0 && char.IsAsciiLetterLower(name[0]))
            {
                name[0] = char.ToUpperInvariant(name[0]);
            }
            simple = name.Append("Kt").ToString();
        }
        return package.Length > 0 ? $"{package}.{simple}" : simple;
    }

    private sealed record FoundFunction(string Name, bool TakesParameters, int HeaderEnd, int End);

    /// <summary>The function the annotations ending at <paramref name="from"/> are on: other annotations and modifiers
    /// skipped, then <c>fun Name(</c>; null where something else follows (a class, another @Preview first).</summary>
    private static FoundFunction? FollowingFunction(string code, int from)
    {
        int at = SkipSpace(code, from);
        while (at < code.Length)
        {
            if (code[at] == '@')
            {
                if (PreviewAnnotation().Match(code, at) is { Success: true } preview && preview.Index == at)
                {
                    return null;
                }
                Match other = AnyAnnotation().Match(code, at);
                if (!other.Success || other.Index != at)
                {
                    return null;
                }
                at = SkipSpace(code, at + other.Length);
                if (at < code.Length && code[at] == '(' && Closing(code, at) is int close)
                {
                    at = SkipSpace(code, close + 1);
                }
                continue;
            }
            Match word = Word().Match(code, at);
            if (!word.Success || word.Index != at)
            {
                return null;
            }
            if (word.Value == "fun")
            {
                Match header = FunctionHeader().Match(code, at);
                if (!header.Success || header.Index != at)
                {
                    return null;
                }
                int open = header.Index + header.Length - 1;
                if (Closing(code, open) is not int close)
                {
                    return null;
                }
                bool parameters = code[(open + 1)..close].Trim().Length > 0;
                return new FoundFunction(header.Groups["name"].Value, parameters, close + 1, DeclarationEnd(code, close + 1));
            }
            if (!Modifiers.Contains(word.Value))
            {
                return null;
            }
            at = SkipSpace(code, at + word.Length);
        }
        return null;
    }

    private static readonly HashSet<string> Modifiers =
        ["private", "internal", "public", "protected", "inline", "actual", "expect", "override", "open", "final"];

    /// <summary>Whether an annotation starts at the next thing after <paramref name="from"/>.</summary>
    private static bool NextIsAnnotation(string code, int from)
    {
        int at = SkipSpace(code, from);
        return at < code.Length && code[at] == '@';
    }

    /// <summary>Where a top-level declaration whose header ends at <paramref name="from"/> ends: the next line that starts
    /// a top-level declaration, else the text's end.</summary>
    private static int DeclarationEnd(string code, int from)
    {
        int depth = 0;
        for (int i = from; i < code.Length; i++)
        {
            char c = code[i];
            if (c is '{' or '(' or '[')
            {
                depth++;
            }
            else if (c is '}' or ')' or ']')
            {
                depth = Math.Max(0, depth - 1);
            }
            else if (depth == 0 && i > 0 && code[i - 1] == '\n' && !char.IsWhiteSpace(c) && c != '.' && c != '?')
            {
                return i;
            }
        }
        return code.Length;
    }

    /// <summary>The annotation's arguments by name; a first argument without one is its <c>name</c>.</summary>
    private static Dictionary<string, string> Arguments(string text, string code, int from, int to)
    {
        Dictionary<string, string> arguments = new(StringComparer.Ordinal);
        int depth = 0;
        int start = from;
        int index = 0;
        for (int i = from; i <= to; i++)
        {
            char c = i < to ? code[i] : ',';
            if (c is '(' or '[' or '{')
            {
                depth++;
            }
            else if (c is ')' or ']' or '}')
            {
                depth--;
            }
            else if (c == ',' && depth == 0)
            {
                string argument = text[start..i];
                string masked = code[start..i];
                int equals = masked.IndexOf('=', StringComparison.Ordinal);
                if (equals > 0 && Identifier().IsMatch(masked[..equals].Trim()))
                {
                    arguments[masked[..equals].Trim()] = argument[(equals + 1)..].Trim();
                }
                else if (index == 0 && argument.Trim().Length > 0)
                {
                    arguments["name"] = argument.Trim();
                }
                index++;
                start = i + 1;
            }
        }
        return arguments;
    }

    /// <summary>A string argument's value, its escapes read; null where it is not a plain string literal.</summary>
    private static string? Text(IReadOnlyDictionary<string, string> arguments, string name)
    {
        if (!arguments.TryGetValue(name, out string? value) || value.Length < 2 || value[0] != '"' || value[^1] != '"')
        {
            return null;
        }
        StringBuilder read = new(value.Length);
        for (int i = 1; i < value.Length - 1; i++)
        {
            if (value[i] == '\\' && i + 1 < value.Length - 1)
            {
                char escaped = value[++i];
                read.Append(escaped switch { 'n' => '\n', 't' => '\t', _ => escaped });
            }
            else
            {
                read.Append(value[i]);
            }
        }
        return read.ToString();
    }

    /// <summary>A number argument (<c>360</c>, <c>120.5</c>, <c>0xFFFF0000</c>, with Kotlin's <c>L</c>, <c>u</c> or
    /// <c>f</c> after it and <c>_</c> between its digits); null where it is not a literal.</summary>
    private static double? Number(IReadOnlyDictionary<string, string> arguments, string name)
    {
        if (!arguments.TryGetValue(name, out string? value))
        {
            return null;
        }
        string literal = value.Trim().Replace("_", string.Empty, StringComparison.Ordinal).TrimEnd('L', 'l', 'u', 'U', 'f', 'F');
        if (literal.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            return ulong.TryParse(literal[2..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out ulong hex) ? hex : null;
        }
        return double.TryParse(literal, NumberStyles.Float, CultureInfo.InvariantCulture, out double number) ? number : null;
    }

    /// <summary>The text with its comments and the insides of its string and character literals blanked (line ends
    /// kept), so what is code can be read by offset.</summary>
    private static string Mask(string text)
    {
        char[] code = text.ToCharArray();
        int i = 0;
        while (i < code.Length)
        {
            if (text[i] == '/' && i + 1 < text.Length && text[i + 1] == '/')
            {
                while (i < text.Length && text[i] != '\n')
                {
                    code[i++] = ' ';
                }
            }
            else if (text[i] == '/' && i + 1 < text.Length && text[i + 1] == '*')
            {
                // Kotlin's block comments nest.
                int nested = 0;
                do
                {
                    if (text[i] == '/' && i + 1 < text.Length && text[i + 1] == '*')
                    {
                        nested++;
                        Blank(code, i++);
                    }
                    else if (text[i] == '*' && i + 1 < text.Length && text[i + 1] == '/')
                    {
                        nested--;
                        Blank(code, i++);
                    }
                    Blank(code, i++);
                }
                while (i < text.Length && nested > 0);
            }
            else if (text[i] == '"' && i + 2 < text.Length && text[i + 1] == '"' && text[i + 2] == '"')
            {
                i += 3;
                while (i < text.Length && !(text[i] == '"' && i + 2 < text.Length && text[i + 1] == '"' && text[i + 2] == '"'))
                {
                    Blank(code, i++);
                }
                i = Math.Min(text.Length, i + 3);
            }
            else if (text[i] is '"' or '\'')
            {
                char quote = text[i++];
                while (i < text.Length && text[i] != quote && text[i] != '\n')
                {
                    if (text[i] == '\\' && i + 1 < text.Length)
                    {
                        Blank(code, i++);
                    }
                    Blank(code, i++);
                }
                i++;
            }
            else
            {
                i++;
            }
        }
        return new string(code);
    }

    private static void Blank(char[] code, int at)
    {
        if (at < code.Length && code[at] != '\n')
        {
            code[at] = ' ';
        }
    }

    /// <summary>The brace depth before each offset of the code.</summary>
    private static int[] Depths(string code)
    {
        int[] depths = new int[code.Length + 1];
        int depth = 0;
        for (int i = 0; i < code.Length; i++)
        {
            depths[i] = depth;
            if (code[i] == '{')
            {
                depth++;
            }
            else if (code[i] == '}')
            {
                depth = Math.Max(0, depth - 1);
            }
        }
        depths[code.Length] = depth;
        return depths;
    }

    /// <summary>The offset of the bracket closing the one at <paramref name="open"/>, or null.</summary>
    private static int? Closing(string code, int open)
    {
        char opening = code[open];
        char closing = opening switch { '(' => ')', '[' => ']', _ => '}' };
        int depth = 0;
        for (int i = open; i < code.Length; i++)
        {
            if (code[i] == opening)
            {
                depth++;
            }
            else if (code[i] == closing && --depth == 0)
            {
                return i;
            }
        }
        return null;
    }

    private static int SkipSpace(string code, int at)
    {
        while (at < code.Length && char.IsWhiteSpace(code[at]))
        {
            at++;
        }
        return at;
    }

    private static int LineOf(string text, int offset)
    {
        int line = 1;
        for (int i = 0; i < offset && i < text.Length; i++)
        {
            if (text[i] == '\n')
            {
                line++;
            }
        }
        return line;
    }

    [GeneratedRegex(@"@(?:(?:androidx|org)\.[\w.]*\.)?Preview(?![\w])", RegexOptions.CultureInvariant)]
    private static partial Regex PreviewAnnotation();

    [GeneratedRegex(@"@(?:\w+:)?[\w.]+", RegexOptions.CultureInvariant)]
    private static partial Regex AnyAnnotation();

    [GeneratedRegex(@"\w+", RegexOptions.CultureInvariant)]
    private static partial Regex Word();

    [GeneratedRegex(@"fun\s+(?:<[^>]*>\s*)?(?<name>[A-Za-z_]\w*)\s*\(", RegexOptions.CultureInvariant)]
    private static partial Regex FunctionHeader();

    [GeneratedRegex(@"^[A-Za-z_]\w*$", RegexOptions.CultureInvariant)]
    private static partial Regex Identifier();

    [GeneratedRegex(@"^\s*package\s+(?<name>[\w.]+)", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex PackageLine();

    [GeneratedRegex(@"@file\s*:\s*JvmName\s*\(\s*""(?<name>[A-Za-z_$][\w$]*)""\s*\)", RegexOptions.CultureInvariant)]
    private static partial Regex JvmName();
}
