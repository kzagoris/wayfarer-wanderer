// After Passenger 72f86ac4 CSharp/LiveTemplates.cs, CSharp/CodeCompletion.Templates.cs and
// Passenger.Languages/CSharp/PostfixTemplates.cs (MIT, notices/Passenger/LICENSE): the same live templates,
// postfix templates and surround templates for Java and Kotlin, expanded by the editor's own Snippet.Parse
// (its $NAME$ syntax) here. A template's variables work out by their macros where it goes; a postfix template
// wraps the expression before its dot.
using System.Globalization;
using Passenger.Text;
using WayfarerWanderer.App.Shell.Settings;

namespace WayfarerWanderer.App.Shell.Editors;

/// <summary>A template's variable as Edit Variables shows it: its name in the text, the macro its value comes
/// from where the template goes (none leaves it empty), the macro's argument (a constant's value, a date's
/// format), and whether Tab stops at it to be typed over.</summary>
public sealed record TemplateVariable(string Name, string Macro = "", string Parameter = "", bool Editable = true);

/// <summary>Where a template goes, for its macros: the type it goes in, the file and the line (from 1).</summary>
public readonly record struct TemplateSite(string? TypeName, string? FilePath, int Line);

/// <summary>Availability: the places a template is offered. Scopes use the places a shortcut is typed
/// (statements, type members, types), Surround With those code is chosen in (statements, an expression, whole
/// lines, types, anywhere).</summary>
public enum TemplateScope
{
    None,
    Statement,
    Member,
    Type,
}

/// <summary>Where Surround With offers a template around the code chosen; none when it does not.</summary>
public enum SurroundScope
{
    None,
    Statements,
    Expression,
    Lines,
    Everywhere,
}

/// <summary>A live template: its shortcut, what it says it is, where it may be typed, its text and its
/// variables. One template may be typed by its shortcut (Live), offered by Surround With, or both; a built-in
/// one is known by its <see cref="Key"/> (its language and the shortcut it ships with), however the person
/// changes it. Its <see cref="Language"/> is "java", "kotlin", or empty for both.</summary>
public sealed record LiveTemplate(string Abbreviation, string Description, TemplateScope Scope, string Text,
    IReadOnlyList<TemplateVariable> Variables)
{
    /// <summary>What the settings know it by: a built-in one's language and shortcut as shipped, the person's
    /// own a name of its own.</summary>
    public string Key { get; init; } = Abbreviation;

    /// <summary>Whether it ships with Wayfarer, rather than being one the person added.</summary>
    public bool BuiltIn { get; init; }

    /// <summary>Whether it is in use: one turned off is neither expanded nor offered.</summary>
    public bool Enabled { get; init; } = true;

    /// <summary>Whether its shortcut and Tab, or completion, expand it.</summary>
    public bool Live { get; init; } = true;

    /// <summary>Where Surround With offers it around the code chosen, none when it does not.</summary>
    public SurroundScope Surround { get; init; }

    /// <summary>The digit that chooses it in Surround With's list; null for none.</summary>
    public char? Mnemonic { get; init; }

    /// <summary>The language it is for: "java", "kotlin", or empty for both.</summary>
    public string Language { get; init; } = string.Empty;

    /// <summary>Whether it goes where <paramref name="language"/> is written (empty: both).</summary>
    public bool ForLanguage(string language) => Language.Length == 0 || Language == language;

    /// <summary>The variables in its text, in the order Tab visits them: those it lists, then any others as
    /// they appear.</summary>
    public IReadOnlyList<TemplateVariable> VariablesInText()
    {
        List<string> named = LiveTemplates.Names(Text);
        return [.. Variables.Where(v => named.Contains(v.Name)), .. named.Where(n => Variables.All(v => v.Name != n)).Select(n => new TemplateVariable(n))];
    }

    /// <summary>Whether it is the same template in every part a person can change.</summary>
    public bool SameAs(LiveTemplate other) =>
        Abbreviation == other.Abbreviation && Description == other.Description && Scope == other.Scope && Text == other.Text
        && Variables.SequenceEqual(other.Variables) && Enabled == other.Enabled && Live == other.Live && Surround == other.Surround
        && Mnemonic == other.Mnemonic && Language == other.Language;
}

/// <summary>A postfix template: typed after an expression and a dot, it wraps the expression. Its name, its
/// description and its example, what it writes; a statement's one takes an expression that is (near enough)
/// its whole statement. <c>$EXPR$</c> is the expression's text, the rest live template syntax.</summary>
public sealed record PostfixTemplate(string Name, string Description, string Example, bool Statement, string Text,
    IReadOnlyDictionary<string, string> Defaults, string Language = "");

/// <summary>An expression a postfix template could wrap: where it starts, its text up to the dot, and the name
/// .var suggests for it.</summary>
public readonly record struct PostfixExpression(int Start, string Text, string Name);

/// <summary>A macro a variable's value may come from: its name, as the template keeps it, what its editor
/// shows for it, the name of its one argument when it takes one, and its value where the template goes.</summary>
public sealed record TemplateMacro(string Name, string Description, string? Parameter, Func<TemplateSite, string, string?> Value);

/// <summary>The Java and Kotlin live templates used every day: the shortcut then Tab, or picked from
/// completion; and the surround templates, offered by Surround With. The built-in ones are here; what a person
/// changed or added is kept in the settings as differences from them (<see cref="TemplateChange"/>), so a
/// built-in one a later Wayfarer adds arrives with it.</summary>
public static class LiveTemplates
{
    /// <summary>The template syntax's own variables, which are no variable to fill.</summary>
    private static readonly string[] Reserved = ["END", "SELECTION", "SELSTART", "SELEND", "EXPR"];

    /// <summary>The macros that need only the file and where the template goes, by the names templates keep.</summary>
    public static IReadOnlyList<TemplateMacro> Macros { get; } =
    [
        new("constant", "Constant value", "Value", (_, value) => value),
        new("typeName", "Type name", null, (site, _) => site.TypeName),
        new("getFileName", "File name", null, (site, _) => site.FilePath is { } path ? Path.GetFileName(path) : null),
        new("getFileNameWithoutExtension", "File name without extension", null,
            (site, _) => site.FilePath is { } path ? Path.GetFileNameWithoutExtension(path) : null),
        new("getCurrentDate", "Current date", "Date format", (_, format) => Formatted(DateTime.Now, format, "d")),
        new("getCurrentTime", "Current time", "Time format", (_, format) => Formatted(DateTime.Now, format, "g")),
        new("getUserName", "User name", null, (_, _) => Environment.UserName),
        new("guid", "GUID", null, (_, _) => Guid.NewGuid().ToString()),
        new("lineNumber", "Line number", null, (site, _) => site.Line.ToString(CultureInfo.InvariantCulture)),
    ];

    private static TemplateVariable C(string name, string value) => new(name, "constant", value);

    private static LiveTemplate T(string language, string abbreviation, string description, TemplateScope scope, string text,
        params TemplateVariable[] variables) =>
        new(abbreviation, description, scope, text, variables)
        {
            BuiltIn = true,
            Language = language,
            Key = $"{(language.Length == 0 ? "*" : language)}:{abbreviation}",
        };

    private static LiveTemplate Around(string language, string abbreviation, string description, string text, SurroundScope where,
        char? mnemonic = null, params TemplateVariable[] variables) =>
        T(language, abbreviation, description, TemplateScope.None, text, variables) with
        {
            Live = false,
            Surround = where,
            Mnemonic = mnemonic,
            Key = $"{(language.Length == 0 ? "*" : language)}:{abbreviation}#surround",
        };

    /// <summary>Java's everyday templates, as IntelliJ IDEA ships them.</summary>
    private static IReadOnlyList<LiveTemplate> JavaBuiltIn { get; } =
    [
        T("java", "sout", "System.out.println", TemplateScope.Statement, "System.out.println($END$);"),
        T("java", "soutv", "System.out.println with the variable's name", TemplateScope.Statement,
            "System.out.println(\"$VAR$ = \" + $VAR$);", C("VAR", "value")),
        T("java", "psvm", "Main method", TemplateScope.Member, "public static void main(String[] args)\n{\n\t$END$\n}"),
        T("java", "fori", "For loop with an index", TemplateScope.Statement,
            "for (int $INDEX$ = 0; $INDEX$ < $UPPER$; $INDEX$++)\n{\n\t$END$\n}", C("INDEX", "i"), C("UPPER", "length"))
            with { Surround = SurroundScope.Statements, Mnemonic = '3' },
        T("java", "iter", "For loop over a collection or array", TemplateScope.Statement,
            "for ($TYPE$ $ITEM$ : $LIST$)\n{\n\t$END$\n}", C("TYPE", "String"), C("ITEM", "item"), C("LIST", "list")),
        T("java", "ifn", "If null check", TemplateScope.Statement, "if ($VAR$ == null)\n{\n\t$END$\n}", C("VAR", "value")),
        T("java", "inn", "If not null check", TemplateScope.Statement, "if ($VAR$ != null)\n{\n\t$END$\n}", C("VAR", "value")),
        T("java", "iff", "If condition", TemplateScope.Statement, "if ($VAR$) {\n\t$END$\n}", C("VAR", "condition")),
        T("java", "thr", "Throw exception", TemplateScope.Statement, "throw new $EXCEPTION$($END$);", C("EXCEPTION", "InvalidOperationException")),
        Around("java", "if", "If", "if ($CONDITION$)\n{\n\t$SELECTION$$END$\n}", SurroundScope.Statements, '1', C("CONDITION", "true")),
        Around("java", "ifelse", "If else", "if ($CONDITION$) {\n\t$SELECTION$\n} else {\n\t$END$\n}", SurroundScope.Statements, '2', C("CONDITION", "true")),
        Around("java", "while", "While", "while ($CONDITION$)\n{\n\t$SELECTION$$END$\n}", SurroundScope.Statements, '4', C("CONDITION", "true")),
        Around("java", "do", "Do while", "do\n{\n\t$SELECTION$$END$\n} while ($CONDITION$);", SurroundScope.Statements, '5', C("CONDITION", "true")),
        Around("java", "sync", "Synchronized", "synchronized ($LOCK$)\n{\n\t$SELECTION$$END$\n}", SurroundScope.Statements, '6', C("LOCK", "this")),
        Around("java", "try", "Try catch", "try\n{\n\t$SELECTION$\n}\ncatch ($EXCEPTION$ $E$)\n{\n\t$SELSTART$System.out.println($E$);\n\tthrow;$SELEND$\n}",
            SurroundScope.Statements, '8', C("EXCEPTION", "Exception"), C("E", "e")),
        Around("java", "tryf", "Try finally", "try\n{\n\t$SELECTION$\n}\nfinally\n{\n\t$END$\n}", SurroundScope.Statements, '9'),
        Around("java", "sout", "System.out.println", "System.out.println($SELECTION$);", SurroundScope.Expression, '0'),
        Around("java", "cast", "Cast", "($TYPE$)$SELECTION$$END$", SurroundScope.Expression, null, new TemplateVariable("TYPE")),
        Around("java", "for", "For loop", "for (int $INDEX$ = 0; $INDEX$ < $UPPER$; $INDEX$++)\n{\n\t$SELECTION$$END$\n}",
            SurroundScope.Statements, '3', C("INDEX", "i"), C("UPPER", "length")),
        Around("", "()", "Parentheses", "($SELECTION$$END$)", SurroundScope.Everywhere, '6'),
        Around("", "{}", "Braces", "{\n\t$SELECTION$$END$\n}", SurroundScope.Everywhere, '7'),
    ];

    /// <summary>Kotlin's everyday templates, as IntelliJ IDEA ships them.</summary>
    private static IReadOnlyList<LiveTemplate> KotlinBuiltIn { get; } =
    [
        T("kotlin", "sout", "println", TemplateScope.Statement, "println($END$)"),
        T("kotlin", "soutv", "println with the variable's name", TemplateScope.Statement,
            "println(\"$VAR$ = \" + $VAR$)", C("VAR", "value")),
        T("kotlin", "main", "Main function", TemplateScope.Member, "fun main() {\n\t$END$\n}"),
        T("kotlin", "psvm", "Main function", TemplateScope.Member, "fun main() {\n\t$END$\n}"),
        T("kotlin", "fori", "For loop over a range", TemplateScope.Statement,
            "for ($INDEX$ in 0 until $UPPER$)\n{\n\t$END$\n}", C("INDEX", "i"), C("UPPER", "length"))
            with { Surround = SurroundScope.Statements, Mnemonic = '3' },
        T("kotlin", "iter", "For loop over a collection", TemplateScope.Statement,
            "for ($ITEM$ in $LIST$)\n{\n\t$END$\n}", C("ITEM", "item"), C("LIST", "list")),
        T("kotlin", "ifn", "If null check", TemplateScope.Statement, "if ($VAR$ == null) {\n\t$END$\n}", C("VAR", "value")),
        T("kotlin", "inn", "If not null check", TemplateScope.Statement, "if ($VAR$ != null) {\n\t$END$\n}", C("VAR", "value")),
        T("kotlin", "iff", "If condition", TemplateScope.Statement, "if ($VAR$) {\n\t$END$\n}", C("VAR", "condition")),
        Around("kotlin", "if", "If", "if ($CONDITION$) {\n\t$SELECTION$$END$\n}", SurroundScope.Statements, '1', C("CONDITION", "true")),
        Around("kotlin", "ifelse", "If else", "if ($CONDITION$) {\n\t$SELECTION$\n} else {\n\t$END$\n}", SurroundScope.Statements, '2', C("CONDITION", "true")),
        Around("kotlin", "while", "While", "while ($CONDITION$) {\n\t$SELECTION$$END$\n}", SurroundScope.Statements, '4', C("CONDITION", "true")),
        Around("kotlin", "do", "Do while", "do {\n\t$SELECTION$$END$\n} while ($CONDITION$)", SurroundScope.Statements, '5', C("CONDITION", "true")),
        Around("kotlin", "try", "Try catch", "try {\n\t$SELECTION$\n} catch ($E$: $EXCEPTION$) {\n\t$SELSTART$println($E$)\n\tthrow $E$$SELEND$\n}",
            SurroundScope.Statements, '8', C("EXCEPTION", "Exception"), C("E", "e")),
        Around("kotlin", "tryf", "Try finally", "try {\n\t$SELECTION$\n} finally {\n\t$END$\n}", SurroundScope.Statements, '9'),
        Around("kotlin", "run", "Run block", "run {\n\t$SELECTION$$END$\n}", SurroundScope.Everywhere, '6'),
        Around("kotlin", "let", "Let", "$SELECTION$.let {\n\t$END$\n}", SurroundScope.Expression, '7'),
        Around("kotlin", "sout", "println", "println($SELECTION$)", SurroundScope.Expression, '0'),
    ];

    /// <summary>The built-in templates of both languages, as shipped.</summary>
    public static IReadOnlyList<LiveTemplate> BuiltIn { get; } = [.. JavaBuiltIn, .. KotlinBuiltIn];

    /// <summary>The variables a template's text names, in the order they first appear, without the syntax's
    /// own.</summary>
    public static List<string> Names(string text)
    {
        List<string> names = [];
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] != '$')
            {
                continue;
            }
            int close = text.IndexOf('$', i + 1);
            if (close < 0)
            {
                break;
            }
            string name = text[(i + 1)..close];
            if (name.Length > 0 && !Reserved.Contains(name) && !names.Contains(name))
            {
                names.Add(name);
            }
            i = close;
        }
        return names;
    }

    /// <summary>The value a variable comes to where a template goes: its macro's value there, empty with none
    /// or an unknown macro.</summary>
    public static string ValueOf(TemplateVariable variable, TemplateSite site) =>
        Macros.FirstOrDefault(m => m.Name == variable.Macro)?.Value(site, variable.Parameter ?? string.Empty) ?? string.Empty;

    /// <summary>A date as a macro's format asks, its fallback for none or one that does not parse.</summary>
    private static string Formatted(DateTime when, string format, string fallback)
    {
        try
        {
            return when.ToString(format.Length == 0 ? fallback : format, CultureInfo.CurrentCulture);
        }
        catch (FormatException)
        {
            return when.ToString(fallback, CultureInfo.CurrentCulture);
        }
    }

    private static Dictionary<string, string> Defaults(params (string Name, string Value)[] values) =>
        values.ToDictionary(v => v.Name, v => v.Value, StringComparer.Ordinal);

    /// <summary>Java's postfix templates, the everyday ones, as IntelliJ IDEA ships them.</summary>
    public static IReadOnlyList<PostfixTemplate> JavaPostfix { get; } =
    [
        new("if", "if (expr)", "if (expr)", true, "if ($EXPR$)\n{\n\t$END$\n}", Defaults(), "java"),
        new("null", "if (expr == null)", "if (expr == null)", true, "if ($EXPR$ == null)\n{\n\t$END$\n}", Defaults(), "java"),
        new("nn", "if (expr != null)", "if (expr != null)", true, "if ($EXPR$ != null)\n{\n\t$END$\n}", Defaults(), "java"),
        new("var", "var x = expr;", "var x = expr;", true, "var $NAME$ = $EXPR$;$END$", Defaults(("NAME", "$name")), "java"),
        new("for", "for (type item : expr)", "for (String item : expr)", true,
            "for ($TYPE$ $ITEM$ : $EXPR$)\n{\n\t$END$\n}", Defaults(("TYPE", "String"), ("ITEM", "item")), "java"),
        new("fori", "for (int i = 0; i < expr; i++)", "for (int i = 0; i < expr; i++)", true,
            "for (int $INDEX$ = 0; $INDEX$ < $EXPR$; $INDEX$++)\n{\n\t$END$\n}", Defaults(("INDEX", "i")), "java"),
        new("forr", "for (int i = expr - 1; i >= 0; i--)", "for (int i = expr - 1; i >= 0; i--)", true,
            "for (int $INDEX$ = $EXPR$ - 1; $INDEX$ >= 0; $INDEX$--)\n{\n\t$END$\n}", Defaults(("INDEX", "i")), "java"),
        new("iter", "for (type item : expr)", "for (String item : expr)", true,
            "for ($TYPE$ $ITEM$ : $EXPR$)\n{\n\t$END$\n}", Defaults(("TYPE", "String"), ("ITEM", "item")), "java"),
        new("while", "while (expr)", "while (expr)", true, "while ($EXPR$)\n{\n\t$END$\n}", Defaults(), "java"),
        new("return", "return expr;", "return expr;", true, "return $EXPR$;$END$", Defaults(), "java"),
        new("throw", "throw expr;", "throw expr;", true, "throw $EXPR$;$END$", Defaults(), "java"),
        new("sout", "System.out.println(expr);", "System.out.println(expr);", false, "System.out.println($EXPR$)$END$", Defaults(), "java"),
        new("not", "!expr", "!expr", false, "!($EXPR$)$END$", Defaults(), "java"),
        new("par", "(expr)", "(expr)", false, "($EXPR$)$END$", Defaults(), "java"),
        new("cast", "(type)expr", "(type)expr", false, "($TYPE$)$EXPR$$END$", Defaults(("TYPE", "")), "java"),
    ];

    /// <summary>Kotlin's postfix templates, the everyday ones, as IntelliJ IDEA ships them.</summary>
    public static IReadOnlyList<PostfixTemplate> KotlinPostfix { get; } =
    [
        new("if", "if (expr)", "if (expr)", true, "if ($EXPR$) {\n\t$END$\n}", Defaults(), "kotlin"),
        new("null", "if (expr == null)", "if (expr == null)", true, "if ($EXPR$ == null) {\n\t$END$\n}", Defaults(), "kotlin"),
        new("nn", "if (expr != null)", "if (expr != null)", true, "if ($EXPR$ != null) {\n\t$END$\n}", Defaults(), "kotlin"),
        new("val", "val x = expr", "val x = expr", true, "val $NAME$ = $EXPR$$END$", Defaults(("NAME", "$name")), "kotlin"),
        new("var", "var x = expr", "var x = expr", true, "var $NAME$ = $EXPR$$END$", Defaults(("NAME", "$name")), "kotlin"),
        new("for", "for (item in expr)", "for (item in expr)", true, "for ($ITEM$ in $EXPR$) {\n\t$END$\n}", Defaults(("ITEM", "item")), "kotlin"),
        new("forEach", "expr.forEach { }", "expr.forEach { }", false, "$EXPR$.forEach {\n\t$END$\n}", Defaults(), "kotlin"),
        new("while", "while (expr)", "while (expr)", true, "while ($EXPR$) {\n\t$END$\n}", Defaults(), "kotlin"),
        new("return", "return expr", "return expr", true, "return $EXPR$$END$", Defaults(), "kotlin"),
        new("throw", "throw expr", "throw expr", true, "throw $EXPR$$END$", Defaults(), "kotlin"),
        new("sout", "println(expr)", "println(expr)", false, "println($EXPR$)$END$", Defaults(), "kotlin"),
        new("not", "!expr", "!expr", false, "!($EXPR$)$END$", Defaults(), "kotlin"),
        new("par", "(expr)", "(expr)", false, "($EXPR$)$END$", Defaults(), "kotlin"),
        new("let", "expr.let { }", "expr.let { }", false, "$EXPR$.let {\n\t$END$\n}", Defaults(), "kotlin"),
        new("cast", "expr as type", "expr as type", false, "$EXPR$ as $TYPE$$END$", Defaults(("TYPE", "")), "kotlin"),
    ];

    /// <summary>The built-in postfix templates of both languages.</summary>
    public static IReadOnlyList<PostfixTemplate> PostfixBuiltIn { get; } = [.. JavaPostfix, .. KotlinPostfix];

    /// <summary>The expression ending just before a dot, read backwards over its names, dots and balanced
    /// brackets: null where the dot holds no expression (a number, a lone dot, whitespace before it).</summary>
    public static PostfixExpression? ExpressionBefore(string text, int dot)
    {
        if (dot <= 0 || dot >= text.Length || text[dot] != '.')
        {
            return null;
        }
        if (char.IsWhiteSpace(text[dot - 1]))
        {
            return null;
        }
        int depth = 0;
        int i = dot - 1;
        while (i >= 0)
        {
            char c = text[i];
            if (c is ')' or ']' or '}')
            {
                depth++;
            }
            else if (c is '(' or '[' or '{')
            {
                if (depth == 0)
                {
                    break;
                }
                depth--;
            }
            else if (depth == 0 && !(char.IsLetterOrDigit(c) || c is '_' or '$' or '.'))
            {
                break;
            }
            i--;
        }
        int start = i + 1;
        string expr = text[start..dot];
        if (expr.Length == 0 || expr.All(char.IsDigit))
        {
            return null;
        }
        // The expression must begin a value: a letter, _, $, or an opening bracket or quote.
        if (!(char.IsLetter(expr[0]) || expr[0] is '_' or '$' or '(' or '"' or '\''))
        {
            return null;
        }
        return new PostfixExpression(start, expr, NameFor(expr));
    }

    /// <summary>The name .var suggests: a call's or member's name without its Get, lower-cased at the start,
    /// else "value".</summary>
    private static string NameFor(string expr)
    {
        string trimmed = expr.TrimEnd();
        string? name = null;
        if (trimmed.EndsWith(')'))
        {
            int depth = 0;
            int open = -1;
            for (int i = trimmed.Length - 1; i >= 0; i--)
            {
                if (trimmed[i] == ')')
                {
                    depth++;
                }
                else if (trimmed[i] == '(' && --depth == 0)
                {
                    open = i;
                    break;
                }
            }
            if (open > 0)
            {
                int end = open;
                int start = end;
                while (start > 0 && (char.IsLetterOrDigit(trimmed[start - 1]) || trimmed[start - 1] is '_' or '$'))
                {
                    start--;
                }
                if (start < end)
                {
                    name = trimmed[start..end];
                }
            }
        }
        if (name is null)
        {
            foreach (string word in WordsBackwards(trimmed))
            {
                name = word;
                break;
            }
        }
        if (string.IsNullOrEmpty(name))
        {
            return "value";
        }
        if (name.StartsWith("Get", StringComparison.Ordinal) && name.Length > 3 && char.IsUpper(name[3]))
        {
            name = name[3..];
        }
        return char.ToLowerInvariant(name[0]) + name[1..];
    }

    private static IEnumerable<string> WordsBackwards(string text)
    {
        int i = text.Length;
        while (i > 0)
        {
            while (i > 0 && !(char.IsLetterOrDigit(text[i - 1]) || text[i - 1] is '_' or '$'))
            {
                i--;
            }
            if (i == 0)
            {
                yield break;
            }
            int end = i;
            while (i > 0 && (char.IsLetterOrDigit(text[i - 1]) || text[i - 1] is '_' or '$'))
            {
                i--;
            }
            yield return text[i..end];
        }
    }

    /// <summary>Whether an expression stands as its own statement (near enough for a statement postfix
    /// template): at its line's first word, or after a brace or semicolon.</summary>
    public static bool WholeStatement(string text, PostfixExpression expr)
    {
        int i = expr.Start - 1;
        while (i >= 0 && text[i] is ' ' or '\t')
        {
            i--;
        }
        return i < 0 || text[i] is '\n' or '{' or ';' or '}';
    }
}

/// <summary>The templates in force: the live and surround templates with the person's changes, and the postfix
/// templates turned on, with whether completion lists them.</summary>
public sealed class TemplateSet
{
    public TemplateSet(IReadOnlyList<LiveTemplate> live, IReadOnlyList<PostfixTemplate> postfix, bool postfixInCompletion = true)
    {
        All = live;
        Postfix = postfix;
        PostfixInCompletion = postfixInCompletion;
    }

    /// <summary>Wayfarer's own, as shipped.</summary>
    public static TemplateSet Default { get; } = new(LiveTemplates.BuiltIn, LiveTemplates.PostfixBuiltIn);

    /// <summary>The templates as the settings leave them: no postfix template at all while Postfix Completion
    /// is off.</summary>
    public static TemplateSet Of(AppSettings settings) => new(TemplateChange.Applied(settings.LiveTemplates),
        settings.PostfixCompletion
            ? [.. LiveTemplates.PostfixBuiltIn.Where(t => settings.PostfixTemplates.GetValueOrDefault($"{t.Language}:{t.Name}", true))]
            : [],
        settings.PostfixInCompletion);

    /// <summary>Every live and surround template, those turned off too.</summary>
    public IReadOnlyList<LiveTemplate> All { get; }

    /// <summary>The postfix templates turned on.</summary>
    public IReadOnlyList<PostfixTemplate> Postfix { get; }

    /// <summary>Show postfix templates in completion autopopup: whether the list after a dot offers them,
    /// which Tab expands either way.</summary>
    public bool PostfixInCompletion { get; }

    /// <summary>The live templates that may be expanded for a language.</summary>
    public IEnumerable<LiveTemplate> In(string language) =>
        All.Where(t => t.Enabled && t.Live && t.ForLanguage(language));

    /// <summary>The postfix templates turned on for a language.</summary>
    public IEnumerable<PostfixTemplate> PostfixFor(string language) =>
        Postfix.Where(t => t.Language.Length == 0 || t.Language == language);

    /// <summary>What Surround With offers around code of a language standing as <paramref name="where"/>:
    /// those with a digit by them first (1 to 9, then 0), then the rest by name.</summary>
    public IReadOnlyList<LiveTemplate> Around(string language, SurroundScope where) =>
        [.. All.Where(t => t.Enabled && t.ForLanguage(language) && (t.Surround == where
                || where == SurroundScope.Lines && t.Surround == SurroundScope.Statements
                || t.Surround == SurroundScope.Everywhere))
            .OrderBy(t => t.Mnemonic is { } digit ? (digit == '0' ? 10 : digit - '0') : 11)
            .ThenBy(t => t.Description, StringComparer.Ordinal)];
}
