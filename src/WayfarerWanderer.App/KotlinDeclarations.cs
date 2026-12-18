using System.Text;
using System.Text.RegularExpressions;
using Passenger.Text;

namespace WayfarerWanderer.App;

/// <summary>Where a Kotlin file declares what a Java call names, read from the file's text (kotlin-lsp may be long in reading
/// the folder): the class the Kotlin compiler made (a file's facade, <c>GreetingKt</c>, or a class it declares) and the
/// member JDT LS's hover card names, with its parameters' types. An overload is told by its parameters; a declaration the
/// text leaves in doubt (two that both fit) is said so, never guessed. Comments and strings are passed over.</summary>
internal static partial class KotlinDeclarations
{
    /// <summary>What a search of a Kotlin file came to: the place of the declaration's name, or none there, or
    /// <see cref="Doubtful"/> of them each fitting the call (their lines, from 1), each name's place in
    /// <see cref="DoubtfulAt"/>.</summary>
    internal sealed record Found(TextPosition? At, IReadOnlyList<int> Doubtful, IReadOnlyList<TextPosition>? DoubtfulAt = null)
    {
        public static readonly Found None = new(null, []);
    }

    /// <summary>The member a hover card's first line names and its parameters' Java types: <c>message</c> and
    /// <c>[String]</c> for <c>String example.GreetingKt.message(@NotNull String name)</c>; a field's (no parameters) null
    /// parameters; null where it names a class alone or nothing.</summary>
    internal static (string Member, IReadOnlyList<string>? Parameters)? MemberInCard(string card)
    {
        string? first = card.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0 && !l.StartsWith("```", StringComparison.Ordinal));
        if (first is null)
        {
            return null;
        }
        int open = first.IndexOf('(');
        string named = open >= 0 ? first[..open] : first;
        Match member = MemberName().Match(named);
        if (!member.Success)
        {
            return null;
        }
        if (open < 0)
        {
            return (member.Groups[1].Value, null);
        }
        int close = Closing(first, open);
        string inside = first[(open + 1)..(close < 0 ? first.Length : close)];
        List<string> types = [];
        foreach (string parameter in TopLevel(inside, ','))
        {
            // Its annotations and modifiers left out, then its type: what comes before its name.
            string bare = Annotation().Replace(parameter, " ").Replace("final ", " ", StringComparison.Ordinal).Trim();
            if (bare.Length == 0)
            {
                continue;
            }
            int space = bare.LastIndexOf(' ');
            types.Add(space < 0 ? bare : bare[..space].Trim());
        }
        return (member.Groups[1].Value, types);
    }

    /// <summary>Where <paramref name="text"/> (a Kotlin file's) declares <paramref name="member"/> of the class
    /// <paramref name="className"/> the compiler made of it, whose Java parameters are <paramref name="parameters"/> (null
    /// for a field): its functions of that name (a receiver counts as the first parameter, as Java calls it), else its
    /// properties (a getter's or setter's too); with no member, the class itself. A nested class (<c>Outer$Inner</c>) is
    /// found in each class enclosing it in turn, and none where one of them is not. One that fits is the answer; where more
    /// than one fits and the parameters' types tell none apart, each is <see cref="Found.Doubtful"/>.</summary>
    internal static Found In(string text, string className, string? member, IReadOnlyList<string>? parameters)
    {
        string masked = Masked(text);
        int[] depths = Depths(masked);
        string[] nested = className.Split('$');
        bool facade = nested.Length == 1 && className.EndsWith("Kt", StringComparison.Ordinal);
        (int Start, int End, int Name)? body = facade ? null : BodyOf(masked, depths, nested);
        if (!facade && body is null)
        {
            return Found.None;
        }
        int depth = body is { } inClass ? depths[inClass.Start] + 1 : 0;
        // A facade's members are the file's top level; a class's are in its body, its companion's and nested objects' too
        // where none of its own has the name.
        bool Inside(int at) => body is not { } range ? depths[at] == 0 : at > range.Start && at < range.End && depths[at] >= depth;
        if (member is null)
        {
            return body is { } declared ? Place(text, declared.Name) : Found.None;
        }

        List<(int At, List<string> Types)> functions = [];
        foreach (Match function in Function().Matches(masked))
        {
            Group name = function.Groups["name"];
            if (name.Value != member || !Inside(function.Index))
            {
                continue;
            }
            int open = function.Index + function.Length - 1;
            int close = Closing(masked, open);
            List<string> types = [.. TopLevel(masked[(open + 1)..(close < 0 ? masked.Length : close)], ',')
                .Select(p => p.Trim()).Where(p => p.Length > 0).Select(KotlinType)];
            if (function.Groups["receiver"].Success)
            {
                types.Insert(0, function.Groups["receiver"].Value.Trim());
            }
            functions.Add((name.Index, types));
        }
        if (functions.Any(f => depths[f.At] == depth))
        {
            functions = [.. functions.Where(f => depths[f.At] == depth)];
        }
        if (functions.Count == 1)
        {
            return Place(text, functions[0].At);
        }
        if (functions.Count > 1)
        {
            List<(int At, List<string> Types)> fitting = parameters is null ? functions
                : [.. functions.Where(f => f.Types.Count == parameters.Count)];
            if (parameters is not null && fitting.Count > 1)
            {
                fitting = [.. fitting.Where(f => f.Types.Zip(parameters).All(pair => SameType(pair.Second, pair.First)))];
            }
            List<(int At, List<string> Types)> doubtful = fitting.Count > 1 ? fitting : functions;
            return fitting.Count == 1 ? Place(text, fitting[0].At)
                : new Found(null, [.. doubtful.Select(f => LineOf(text, f.At) + 1)], [.. doubtful.Select(f => Place(text, f.At).At!.Value)]);
        }

        // A property, by its own name or its getter's or setter's (getName, isReady, setName).
        string[] names = [member, .. Accessed(member)];
        List<int> properties = [.. Property().Matches(masked).Where(p => names.Contains(p.Groups["name"].Value) && Inside(p.Index)).Select(p => p.Groups["name"].Index)];
        if (properties.Any(p => depths[p] == depth))
        {
            properties = [.. properties.Where(p => depths[p] == depth)];
        }
        return properties.Count switch
        {
            0 => Found.None,
            1 => Place(text, properties[0]),
            _ => new Found(null, [.. properties.Select(p => LineOf(text, p) + 1)], [.. properties.Select(p => Place(text, p).At!.Value)]),
        };
    }

    /// <summary>The names of the property a getter or setter reads or writes: name of getName and setName, isReady of
    /// isReady.</summary>
    private static IEnumerable<string> Accessed(string member)
    {
        foreach (string prefix in (string[])["get", "set", "is"])
        {
            if (member.Length > prefix.Length && member.StartsWith(prefix, StringComparison.Ordinal) && char.IsUpper(member[prefix.Length]))
            {
                yield return prefix == "is" ? member : char.ToLowerInvariant(member[prefix.Length]) + member[(prefix.Length + 1)..];
            }
        }
    }

    /// <summary>Whether a Java parameter's type is a Kotlin one's as the compiler maps it (int is Int, String[] is
    /// Array&lt;String&gt;, String... is a vararg of String, Object is Any): their bare names compared, their packages, type
    /// arguments and nullability left out; a type parameter (one capital letter) fits any. An array or vararg never fits
    /// one value.</summary>
    internal static bool SameType(string java, string kotlin)
    {
        string j = Bare(java);
        string k = Bare(kotlin);
        bool vararg = k.StartsWith(Vararg, StringComparison.Ordinal);
        k = vararg ? k[Vararg.Length..] : k;
        bool array = j.EndsWith("[]", StringComparison.Ordinal) || j.EndsWith("...", StringComparison.Ordinal);
        string element = array ? j.TrimEnd('.').TrimEnd(']').TrimEnd('[') : j;
        static bool TypeParameter(string type) => type.Length == 1 && char.IsUpper(type[0]);
        if (vararg)
        {
            return array && (TypeParameter(element) || TypeParameter(k) || k == Mapped(element));
        }
        if (TypeParameter(j) || TypeParameter(k))
        {
            return true;
        }
        string mapped = Mapped(element);
        if (array)
        {
            return element is "int" or "long" or "short" or "byte" or "char" or "boolean" or "double" or "float"
                ? k == mapped + "Array"
                : k == "Array";
        }
        return k == mapped || k == "Mutable" + mapped || mapped == "Mutable" + k;
    }

    /// <summary>A Java type's Kotlin name, where the compiler maps it (int is Int, Object is Any).</summary>
    private static string Mapped(string element) => element switch
    {
        "int" or "Integer" => "Int",
        "long" => "Long",
        "short" => "Short",
        "byte" => "Byte",
        "char" or "Character" => "Char",
        "boolean" => "Boolean",
        "double" => "Double",
        "float" => "Float",
        "void" => "Unit",
        "Object" => "Any",
        _ => element,
    };

    /// <summary>What a Kotlin vararg parameter's type is written with, so it is told from one value.</summary>
    internal const string Vararg = "vararg ";

    /// <summary>A type's bare name: no package, type arguments, nullability or annotations (<c>java.util.List&lt;String&gt;</c>
    /// as List, <c>String?</c> as String); a vararg's kept as one.</summary>
    internal static string Bare(string type)
    {
        string plain = Annotation().Replace(type, " ").Trim();
        if (plain.StartsWith(Vararg, StringComparison.Ordinal))
        {
            return Vararg + Bare(plain[Vararg.Length..]);
        }
        int arguments = plain.IndexOf('<');
        string suffix = plain.EndsWith("[]", StringComparison.Ordinal) ? "[]" : plain.EndsWith("...", StringComparison.Ordinal) ? "..." : string.Empty;
        string named = (arguments >= 0 ? plain[..arguments] : plain[..^suffix.Length]).TrimEnd('?', ' ');
        int dot = named.LastIndexOf('.');
        return (dot >= 0 ? named[(dot + 1)..] : named) + suffix;
    }

    /// <summary>A Kotlin parameter's type: what follows its name's colon, up to a default value; a vararg's marked so.</summary>
    private static string KotlinType(string parameter)
    {
        int colon = parameter.IndexOf(':');
        string type = colon < 0 ? parameter : parameter[(colon + 1)..];
        int value = TopLevel(type, '=').FirstOrDefault() is { } before ? before.Length : type.Length;
        bool vararg = colon > 0 && parameter[..colon].Split((char[])[' ', '\t', '\n'], StringSplitOptions.RemoveEmptyEntries).Contains("vararg");
        return (vararg ? Vararg : string.Empty) + type[..value].Trim();
    }

    /// <summary>The span of the body of the class, object or interface <paramref name="nested"/> names, its braces' offsets,
    /// and its name's offset: the first name's at the top level, each next one's directly in the one before it (an unnamed
    /// companion object as Companion, an interface's DefaultImpls as the interface); null where one of them is not there.</summary>
    private static (int Start, int End, int Name)? BodyOf(string masked, int[] depths, string[] nested)
    {
        (int Start, int End, int Name)? found = null;
        foreach (string className in nested)
        {
            if (found is not null && className == "DefaultImpls")
            {
                continue;
            }
            // A class with no body nests nothing.
            if (found is { } bare && bare.Start == bare.End)
            {
                return null;
            }
            int depth = found is { } within ? depths[within.Start] + 1 : 0;
            (int From, int To) range = found is { } inside ? (inside.Start, inside.End) : (-1, masked.Length);
            found = null;
            IEnumerable<(int At, int End, string Name, int NameAt)> declarations = ClassDeclaration().Matches(masked)
                .Select(m => (m.Index, m.Index + m.Length, m.Groups["name"].Value, m.Groups["name"].Index));
            if (className == "Companion")
            {
                declarations = declarations.Concat(Companion().Matches(masked).Select(m => (m.Index, m.Index + m.Length, "Companion", m.Groups["object"].Index)));
            }
            foreach ((int at, int end, string name, int nameAt) in declarations)
            {
                if (name != className || at <= range.From || at >= range.To || depths[at] != depth)
                {
                    continue;
                }
                int open = masked.IndexOf('{', at);
                // A class with no body (class Prefix(val v: Int)) has nothing in it to declare, but is itself declared: the
                // next brace is then another declaration's.
                if (open < 0 || depths[open] != depth || LaterDeclaration().IsMatch(masked[end..open]))
                {
                    found = (at, at, nameAt);
                    break;
                }
                int close = Closing(masked, open);
                found = (open, close < 0 ? masked.Length : close, nameAt);
                break;
            }
            if (found is null)
            {
                return null;
            }
        }
        return found;
    }

    private static Found Place(string text, int offset) => new(new TextPosition(LineOf(text, offset), offset - LineStart(text, offset)), []);

    private static int LineOf(string text, int offset) => text.AsSpan(0, offset).Count('\n');

    private static int LineStart(string text, int offset) => text.LastIndexOf('\n', Math.Max(0, offset - 1)) is int newline and >= 0 && offset > 0 ? newline + 1 : 0;

    /// <summary>The text with its comments and string literals' insides as spaces, each character where it was.</summary>
    internal static string Masked(string text)
    {
        StringBuilder masked = new(text);
        int at = 0;
        while (at < text.Length)
        {
            if (text[at] == '/' && at + 1 < text.Length && text[at + 1] == '/')
            {
                int end = text.IndexOf('\n', at);
                Blank(masked, at, end < 0 ? text.Length : end);
                at = end < 0 ? text.Length : end;
            }
            else if (text[at] == '/' && at + 1 < text.Length && text[at + 1] == '*')
            {
                // Kotlin's block comments nest.
                int depth = 0;
                int end = at;
                while (end < text.Length)
                {
                    if (text[end] == '/' && end + 1 < text.Length && text[end + 1] == '*')
                    {
                        depth++;
                        end += 2;
                    }
                    else if (text[end] == '*' && end + 1 < text.Length && text[end + 1] == '/')
                    {
                        depth--;
                        end += 2;
                        if (depth == 0)
                        {
                            break;
                        }
                    }
                    else
                    {
                        end++;
                    }
                }
                Blank(masked, at, end);
                at = end;
            }
            else if (text[at] == '"')
            {
                bool raw = text.AsSpan(at).StartsWith("\"\"\"");
                int end = at + (raw ? 3 : 1);
                while (end < text.Length && !(raw ? text.AsSpan(end).StartsWith("\"\"\"") : text[end] == '"' || text[end] == '\n'))
                {
                    end += !raw && text[end] == '\\' ? 2 : 1;
                }
                end = Math.Min(text.Length, end + (raw ? 3 : 1));
                Blank(masked, at + 1, Math.Max(at + 1, end - 1));
                at = end;
            }
            else if (text[at] == '\'' && at + 2 < text.Length)
            {
                int end = text.IndexOf('\'', at + (text[at + 1] == '\\' ? 3 : 2));
                end = end < 0 || end - at > 8 ? at + 1 : end + 1;
                Blank(masked, at + 1, Math.Max(at + 1, end - 1));
                at = end;
            }
            else
            {
                at++;
            }
        }
        return masked.ToString();
    }

    private static void Blank(StringBuilder text, int start, int end)
    {
        for (int at = start; at < end && at < text.Length; at++)
        {
            if (text[at] != '\n')
            {
                text[at] = ' ';
            }
        }
    }

    /// <summary>Each character's depth in braces, the braces themselves at the depth outside them.</summary>
    private static int[] Depths(string masked)
    {
        int[] depths = new int[masked.Length + 1];
        int depth = 0;
        for (int at = 0; at < masked.Length; at++)
        {
            if (masked[at] == '}')
            {
                depth = Math.Max(0, depth - 1);
            }
            depths[at] = depth;
            if (masked[at] == '{')
            {
                depth++;
            }
        }
        depths[masked.Length] = depth;
        return depths;
    }

    /// <summary>The offset of the bracket closing the one at <paramref name="open"/>, brackets of its kind alone counted,
    /// else -1.</summary>
    private static int Closing(string text, int open)
    {
        char opening = text[open];
        char closing = opening switch { '(' => ')', '[' => ']', _ => '}' };
        int depth = 0;
        for (int at = open; at < text.Length; at++)
        {
            if (text[at] == opening)
            {
                depth++;
            }
            else if (text[at] == closing)
            {
                depth--;
                if (depth == 0)
                {
                    return at;
                }
            }
        }
        return -1;
    }

    /// <summary>A list's parts split at <paramref name="separator"/> outside brackets.</summary>
    private static IEnumerable<string> TopLevel(string text, char separator)
    {
        int depth = 0;
        int start = 0;
        for (int at = 0; at < text.Length; at++)
        {
            char c = text[at];
            if (c is '(' or '[' or '{' or '<')
            {
                depth++;
            }
            else if (c is ')' or ']' or '}' or '>' && !(c == '>' && at > 0 && text[at - 1] == '-'))
            {
                depth--;
            }
            else if (c == separator && depth == 0)
            {
                yield return text[start..at];
                start = at + 1;
            }
        }
        if (start < text.Length || start > 0)
        {
            yield return text[start..];
        }
    }

    /// <summary>A member after its class in a hover card's line: <c>message</c> of <c>example.GreetingKt.message</c>.</summary>
    [GeneratedRegex(@"[A-Z][\w$]*\.([\w$]+)\s*$")]
    private static partial Regex MemberName();

    [GeneratedRegex(@"@[\w.]+(?:\([^)]*\))?")]
    private static partial Regex Annotation();

    /// <summary>A function's declaration up to its parameters' bracket: its type parameters, receiver and name.</summary>
    [GeneratedRegex(@"\bfun\s+(?:<[^>]*>\s*)?(?:(?<receiver>[\w.]+(?:<[^>]*>)?\??)\.)?(?<name>[\w$]+|`[^`]+`)\s*\(")]
    private static partial Regex Function();

    [GeneratedRegex(@"\b(?:val|var)\s+(?:<[^>]*>\s*)?(?:[\w.]+(?:<[^>]*>)?\??\.)?(?<name>[\w$]+)\b")]
    private static partial Regex Property();

    [GeneratedRegex(@"\b(?:class|object|interface)\s+(?<name>[\w$]+)\b")]
    private static partial Regex ClassDeclaration();

    /// <summary>A companion object of no name of its own, which Java sees as Companion.</summary>
    [GeneratedRegex(@"\bcompanion\s+(?<object>object)\b(?![ \t]*[\w$`])")]
    private static partial Regex Companion();

    [GeneratedRegex(@"\b(?:fun|class|object|interface|typealias)\b")]
    private static partial Regex LaterDeclaration();
}
