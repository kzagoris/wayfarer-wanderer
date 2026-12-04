using System.Text;
using Passenger.Text;

namespace WayfarerWanderer.App.Fxml;

/// <summary>A field or method of a controller class: its name, its type (a field's, null for a method), where its
/// declaration starts (its first annotation), where its name starts, where it ends (past its <c>;</c> or its body's
/// <c>}</c>), whether it carries <c>@FXML</c>, and for a method how many parameters it takes.</summary>
public sealed record JavaMember(string Name, string? Type, int Start, int NameStart, int End, bool Fxml, bool IsMethod, int Parameters = 0)
{
    /// <summary>Its modifiers as written (<c>private</c>, <c>static</c>…).</summary>
    public IReadOnlySet<string> Modifiers { get; init; } = new HashSet<string>();

    /// <summary>A method's (or constructor's) body's opening brace, or -1 for a field or a method with no body.</summary>
    public int Open { get; init; } = -1;

    /// <summary>Whether this member is a constructor of the enclosing class (no return type before its name).</summary>
    public bool IsConstructor { get; init; }

    /// <summary>For a method or constructor, the declared parameter names in order.</summary>
    public IReadOnlyList<string> ParameterNames { get; init; } = [];

    /// <summary>Whether FXMLLoader can reach it: <c>@FXML</c>, or public.</summary>
    public bool Reachable => Fxml || Modifiers.Contains("public");

    /// <summary>Whether FXMLLoader can set it as a field: reachable, neither static nor final.</summary>
    public bool Injectable => !IsMethod && Reachable && !Modifiers.Contains("static") && !Modifiers.Contains("final");

    /// <summary>Whether FXMLLoader can call it for an event: a reachable method taking no parameter or one.</summary>
    public bool Handles => IsMethod && Reachable && Parameters <= 1;
}

/// <summary>An import statement of a Java text: the name it imports, where its <c>import</c> starts, where it ends
/// (past its <c>;</c>), and whether it is static.</summary>
public sealed record JavaImport(string Name, int Start, int End, bool IsStatic);

/// <summary>A Java controller's text read as far as the designer needs it: its package, its imports, the class's body
/// (where its braces are) and the fields and methods declared straight in it. Comments, strings, text blocks and nested
/// classes are passed over; a text half typed reads as far as it goes.</summary>
public sealed class FxmlJavaController
{
    private static readonly HashSet<string> Modifiers =
        ["public", "private", "protected", "static", "final", "transient", "volatile", "abstract", "synchronized", "native", "default", "strictfp", "sealed", "non"];

    /// <summary>Words a name follows without being a type (<c>return name;</c>), so it is no declaration.</summary>
    private static readonly HashSet<string> NotTypes = ["return", "new", "throw", "case", "else", "yield", "assert", "do", "instanceof", "this", "super"];

    private List<Token> tokens = [];

    private FxmlJavaController(string text) => Text = text;

    /// <summary>The text it was read from.</summary>
    public string Text { get; }

    /// <summary>Its package, or null for the default package.</summary>
    public string? Package { get; private set; }

    /// <summary>Where its <c>package</c> statement ends (past its <c>;</c>), or -1.</summary>
    public int PackageEnd { get; private set; } = -1;

    /// <summary>The imports, as written (<c>javafx.fxml.FXML</c>, <c>javafx.scene.control.*</c>); static ones left out.</summary>
    public IReadOnlyList<string> Imports { get; private set; } = [];

    /// <summary>Where the last import ends (past its <c>;</c>), or -1.</summary>
    public int ImportsEnd { get; private set; } = -1;

    /// <summary>Each import statement in order, static ones too: its name, where its <c>import</c> starts and where it
    /// ends (past its <c>;</c>).</summary>
    public IReadOnlyList<JavaImport> ImportStatements { get; private set; } = [];

    /// <summary>The class's name, or null where no class is declared.</summary>
    public string? ClassName { get; private set; }

    /// <summary>Where the class's name starts, or -1.</summary>
    public int ClassNameStart { get; private set; } = -1;

    /// <summary>The class's opening brace, or -1.</summary>
    public int BodyOpen { get; private set; } = -1;

    /// <summary>The class's closing brace, or -1 for a class not closed yet.</summary>
    public int BodyClose { get; private set; } = -1;

    /// <summary>The fields declared in the class's body, in order.</summary>
    public IReadOnlyList<JavaMember> Fields { get; private set; } = [];

    /// <summary>The methods declared in the class's body, in order.</summary>
    public IReadOnlyList<JavaMember> Methods { get; private set; } = [];

    /// <summary>The class's name with its package: <c>app.MainController</c>.</summary>
    public string? QualifiedName => ClassName is null ? null : Package is { Length: > 0 } package ? $"{package}.{ClassName}" : ClassName;

    /// <summary>A field by its name, or null.</summary>
    public JavaMember? Field(string name) => Fields.FirstOrDefault(f => f.Name == name);

    /// <summary>A method by its name (the first of that name), or null.</summary>
    public JavaMember? Method(string name) => Methods.FirstOrDefault(m => m.Name == name);

    /// <summary>The methods FXML can name as handlers (<c>#onConvert</c>): reachable (<c>@FXML</c> or public), taking no
    /// parameter or one, the constructors left out.</summary>
    public IEnumerable<JavaMember> Handlers => Methods.Where(m => m.Handles && m.Name != ClassName);

    /// <summary>The handler of a name FXMLLoader can call, or null.</summary>
    public JavaMember? Handler(string name) => Handlers.FirstOrDefault(m => m.Name == name);

    /// <summary>Whether a class's simple name is taken by another here: imported by name from elsewhere, or the class's own.</summary>
    public bool Clashes(string qualified)
    {
        string simple = qualified[(qualified.LastIndexOf('.') + 1)..];
        return simple == ClassName || Imports.Any(i => i != qualified && !i.EndsWith(".*", StringComparison.Ordinal) && i.EndsWith("." + simple, StringComparison.Ordinal));
    }

    /// <summary>Whether a class can be named by its simple name here: imported by itself or by its package's <c>*</c>,
    /// in the class's own package, or in <c>java.lang</c>.</summary>
    public bool Sees(string qualified)
    {
        int dot = qualified.LastIndexOf('.');
        if (dot < 0)
        {
            return true;
        }
        string package = qualified[..dot];
        return package == "java.lang" || package == (Package ?? string.Empty) || Imports.Any(i => i == qualified || i == package + ".*");
    }

    /// <summary>Where a field or method of the class is named in its body, for a rename: its declaration, and each use
    /// that can only be it (a field's bare name or <c>this.name</c>; a method's call <c>name(…)</c>, <c>this.name(…)</c>
    /// or <c>this::name</c>). Null, with why, where a bare use could mean something else: the name declared again
    /// inside the class (a local, a parameter, a lambda's, a nested class's member, an overload) or
    /// <paramref name="newName"/> already written there, which the renamed uses would then mean.</summary>
    public IReadOnlyList<int>? Uses(JavaMember member, string newName, out string? why)
    {
        why = null;
        if (BodyOpen < 0)
        {
            why = "the class has no body";
            return null;
        }
        int from = tokens.FindIndex(t => t.Start == BodyOpen);
        int to = BodyClose >= 0 ? tokens.FindIndex(t => t.Start == BodyClose) : tokens.Count;
        List<int> spots = [];
        for (int i = from + 1; i < to; i++)
        {
            Token token = tokens[i];
            if (token.Kind != TokenKind.Word)
            {
                continue;
            }
            if (token.Text == newName)
            {
                why = $"{ClassName} already uses the name {newName}";
                return null;
            }
            if (token.Text != member.Name)
            {
                continue;
            }
            if (token.Start == member.NameStart)
            {
                spots.Add(token.Start);
                continue;
            }
            Token? before = i > 0 ? tokens[i - 1] : null;
            bool call = i + 1 < to && tokens[i + 1].Is("(");
            if (before is { } dot && dot.Is("."))
            {
                // this.name (or Outer.this.name, the class's own): the member; other.name is another object's.
                if (i >= 2 && tokens[i - 2].Text == "this" && call == member.IsMethod
                    && (i < 4 || !tokens[i - 3].Is(".") || tokens[i - 4].Text == ClassName))
                {
                    spots.Add(token.Start);
                }
                continue;
            }
            if (before is { } colon && colon.Is(":") && i >= 2 && tokens[i - 2].Is(":"))
            {
                if (member.IsMethod && i >= 3 && tokens[i - 3].Text == "this")
                {
                    spots.Add(token.Start);
                }
                continue;
            }
            if (before is { } at && at.Is("@"))
            {
                // An annotation of that name.
                continue;
            }
            if (Declares(i, to))
            {
                why = $"{member.Name} is declared again inside {ClassName}, so its uses cannot be told apart";
                return null;
            }
            if (call == member.IsMethod)
            {
                spots.Add(token.Start);
            }
        }
        return spots;
    }

    /// <summary>Whether the name at a token is declared there: after a type (<c>Label name =</c>, <c>void name(</c>) or
    /// as a lambda's parameter (<c>name -></c>, <c>(name, b) -></c>).</summary>
    private bool Declares(int i, int to)
    {
        Token? before = i > 0 ? tokens[i - 1] : null;
        Token? after = i + 1 < to ? tokens[i + 1] : null;
        if (after is { } arrow && arrow.Is("-") && i + 2 < to && tokens[i + 2].Is(">"))
        {
            return true;
        }
        if (before is { } open && (open.Is("(") || open.Is(",")))
        {
            int depth = 0;
            for (int j = i + 1; j + 2 < to; j++)
            {
                if (tokens[j].Is("("))
                {
                    depth++;
                }
                else if (tokens[j].Is(")") && depth-- == 0)
                {
                    if (tokens[j + 1].Is("-") && tokens[j + 2].Is(">"))
                    {
                        // A lambda's parameters are names alone (or typed, caught below).
                        bool names = true;
                        for (int k = j - 1; k > i - 1 && names; k--)
                        {
                            names = tokens[k].Kind == TokenKind.Word || tokens[k].Is(",");
                        }
                        int start = i;
                        while (start > 0 && (tokens[start - 1].Kind == TokenKind.Word || tokens[start - 1].Is(",")))
                        {
                            start--;
                        }
                        return names && start > 0 && tokens[start - 1].Is("(");
                    }
                    break;
                }
            }
        }
        bool typed = before is { } type && ((type.Kind == TokenKind.Word && !NotTypes.Contains(type.Text) && !Modifiers.Contains(type.Text))
            || (type.Is(">") && (i < 2 || !tokens[i - 2].Is("-"))) || type.Is("]"));
        return typed && after is { } next && (next.Is("=") || next.Is(";") || next.Is(",") || next.Is(")") || next.Is(":") || next.Is("("));
    }

    /// <summary>Reads a controller's text: the class named <paramref name="className"/> (its simple name) where it is
    /// declared, else the first class at the top.</summary>
    public static FxmlJavaController Parse(string text, string? className = null)
    {
        FxmlJavaController read = new(text);
        List<Token> tokens = Tokens(text);
        read.tokens = tokens;
        List<string> imports = [];
        List<JavaImport> statements = [];
        int depth = 0;
        (int Token, int Name)? chosen = null;
        for (int i = 0; i < tokens.Count; i++)
        {
            Token token = tokens[i];
            if (token.Is("{"))
            {
                depth++;
            }
            else if (token.Is("}"))
            {
                depth = Math.Max(0, depth - 1);
            }
            if (depth != 0 || token.Kind != TokenKind.Word)
            {
                continue;
            }
            if (token.Text == "package" && read.Package is null)
            {
                (string name, int end) = Dotted(tokens, i + 1);
                read.Package = name;
                read.PackageEnd = end;
            }
            else if (token.Text == "import")
            {
                int from = i + 1;
                bool isStatic = from < tokens.Count && tokens[from].Text == "static";
                (string name, int end) = Dotted(tokens, isStatic ? from + 1 : from);
                if (!isStatic && name.Length > 0)
                {
                    imports.Add(name);
                }
                if (name.Length > 0)
                {
                    statements.Add(new JavaImport(name, token.Start, end, isStatic));
                }
                read.ImportsEnd = end;
            }
            else if (token.Text is "class" && i + 1 < tokens.Count && tokens[i + 1].Kind == TokenKind.Word && (i == 0 || !tokens[i - 1].Is(".")))
            {
                if (chosen is null || (className is not null && tokens[i + 1].Text == className && tokens[chosen.Value.Name].Text != className))
                {
                    chosen = (i, i + 1);
                }
            }
        }
        read.Imports = imports;
        read.ImportStatements = statements;
        if (chosen is not { } found)
        {
            return read;
        }
        read.ClassName = tokens[found.Name].Text;
        read.ClassNameStart = tokens[found.Name].Start;
        int open = tokens.FindIndex(found.Name, t => t.Is("{") || t.Is(";"));
        if (open < 0 || !tokens[open].Is("{"))
        {
            return read;
        }
        read.BodyOpen = tokens[open].Start;
        int close = Matching(tokens, open);
        read.BodyClose = close < tokens.Count ? tokens[close].Start : -1;
        (read.Fields, read.Methods) = Members(tokens, open + 1, Math.Min(close, tokens.Count));
        return read;
    }

    /// <summary>The fields and methods between a class's braces (tokens <paramref name="from"/> to <paramref name="to"/>).</summary>
    private static (List<JavaMember> Fields, List<JavaMember> Methods) Members(List<Token> tokens, int from, int to)
    {
        List<JavaMember> fields = [];
        List<JavaMember> methods = [];
        int start = from;
        int parens = 0;
        for (int i = from; i < to; i++)
        {
            Token token = tokens[i];
            if (token.Is("("))
            {
                parens++;
            }
            else if (token.Is(")"))
            {
                parens = Math.Max(0, parens - 1);
            }
            if (parens > 0)
            {
                continue;
            }
            if (token.Is(";"))
            {
                Member(tokens, start, i, token.End, fields, methods);
                start = i + 1;
            }
            else if (token.Is("{"))
            {
                int close = Math.Min(Matching(tokens, i), to);
                // An '=' outside parentheses: one in an annotation's arguments (@Deprecated(since = "21")) is none.
                bool initialized = OutsideParens(tokens, start, i).Any(t => t.Is("="));
                if (initialized)
                {
                    // A field's initializer (an array, a lambda, an anonymous class): its declaration goes on to its ';'.
                    i = close;
                    continue;
                }
                bool type = Range(tokens, start, i).Any(t => t.Kind == TokenKind.Word && t.Text is "class" or "interface" or "enum" or "record");
                if (!type)
                {
                    Member(tokens, start, i, close < tokens.Count ? tokens[close].End : tokens[^1].End, fields, methods, tokens[i].Start);
                }
                i = close;
                start = i + 1;
            }
        }
        return (fields, methods);
    }

    /// <summary>One declaration (tokens <paramref name="from"/> up to its <c>;</c> or <c>{</c>): its annotations and
    /// modifiers passed over, a method where a <c>(</c> comes before any <c>=</c>, else a field (each of its names).</summary>
    private static void Member(List<Token> tokens, int from, int to, int end, List<JavaMember> fields, List<JavaMember> methods, int open = -1)
    {
        int at = from;
        bool fxml = false;
        HashSet<string> modifiers = [];
        // Annotations and modifiers, in either order (private @FXML Label label;).
        while (at < to)
        {
            if (tokens[at].Is("@") && at + 1 < to && tokens[at + 1].Text != "interface")
            {
                (string name, int after) = NameAt(tokens, at + 1, to);
                fxml |= name is "FXML" or "javafx.fxml.FXML";
                at = Math.Max(after, at + 1);
                if (at < to && tokens[at].Is("("))
                {
                    at = Math.Min(MatchingParen(tokens, at), to - 1) + 1;
                }
            }
            else if (tokens[at].Kind == TokenKind.Word && Modifiers.Contains(tokens[at].Text))
            {
                modifiers.Add(tokens[at].Text);
                at++;
                if (at < to && tokens[at - 1].Text == "non" && tokens[at].Is("-"))
                {
                    at += 2;
                }
            }
            else
            {
                break;
            }
        }
        if (at >= to)
        {
            return;
        }
        int memberStart = tokens[from].Start;
        int paren = -1;
        for (int i = at; i < to && !tokens[i].Is("="); i++)
        {
            if (tokens[i].Is("("))
            {
                paren = i;
                break;
            }
        }
        if (paren > at && tokens[paren - 1].Kind == TokenKind.Word)
        {
            Token name = tokens[paren - 1];
            int close = Math.Min(MatchingParen(tokens, paren), to);
            int parameters = close > paren + 1 ? 1 + TopLevel(tokens, paren + 1, close).Count(t => t.Is(",")) : 0;
            bool isConstructor = paren - 1 == at || (tokens[at].Is("<") && tokens[paren - 2].Is(">"));
            List<string> paramNames = ParseParameterNames(tokens, paren + 1, close);
            methods.Add(new JavaMember(name.Text, null, memberStart, name.Start, end, fxml, true, parameters)
            {
                Modifiers = modifiers,
                Open = open,
                IsConstructor = isConstructor,
                ParameterNames = paramNames,
            });
            return;
        }
        if (paren >= 0)
        {
            return;
        }
        // A field: the first declarator's name is the word before its '=' (or the end), the type the words before it;
        // the others', after each top-level ',', their first word.
        List<(int From, int To)> declarators = [];
        int part = at;
        int angles = 0, nested = 0;
        for (int i = at; i < to; i++)
        {
            Token token = tokens[i];
            angles += token.Is("<") ? 1 : token.Is(">") ? -1 : 0;
            nested += token.Is("(") || token.Is("{") || token.Is("[") ? 1 : token.Is(")") || token.Is("}") || token.Is("]") ? -1 : 0;
            if (token.Is(",") && angles <= 0 && nested <= 0)
            {
                declarators.Add((part, i));
                part = i + 1;
            }
        }
        declarators.Add((part, to));
        for (int d = 0; d < declarators.Count; d++)
        {
            (int first, int last) = declarators[d];
            int named = first;
            if (d == 0)
            {
                int assign = tokens.FindIndex(first, Math.Max(0, last - first), t => t.Is("="));
                int before = (assign < 0 ? last : assign) - 1;
                while (before > first && !(tokens[before].Kind == TokenKind.Word))
                {
                    before--;
                }
                named = before;
            }
            if (named < first || named >= last || tokens[named].Kind != TokenKind.Word)
            {
                continue;
            }
            string type = d == 0 ? Joined(tokens, at, named) : fields.Count > 0 ? fields[^1].Type ?? string.Empty : string.Empty;
            if (d == 0 && type.Length == 0)
            {
                // A word alone (half typed), not a declaration.
                return;
            }
            fields.Add(new JavaMember(tokens[named].Text, type, memberStart, tokens[named].Start, end, fxml, false) { Modifiers = modifiers });
        }
    }

    private static List<string> ParseParameterNames(List<Token> tokens, int from, int to)
    {
        List<string> names = [];
        int start = from;
        int depth = 0;
        int angles = 0;
        for (int i = from; i <= to; i++)
        {
            bool atEnd = i == to;
            if (!atEnd)
            {
                Token t = tokens[i];
                angles += t.Is("<") ? 1 : t.Is(">") ? -1 : 0;
                depth += t.Is("(") || t.Is("{") || t.Is("[") ? 1 : t.Is(")") || t.Is("}") || t.Is("]") ? -1 : 0;
            }
            if (atEnd || (tokens[i].Is(",") && depth <= 0 && angles <= 0))
            {
                for (int j = i - 1; j >= start; j--)
                {
                    if (tokens[j].Kind == TokenKind.Word)
                    {
                        names.Add(tokens[j].Text);
                        break;
                    }
                }
                start = i + 1;
            }
        }
        return names;
    }

    /// <summary>The tokens between two indexes outside any parentheses.</summary>
    private static IEnumerable<Token> OutsideParens(List<Token> tokens, int from, int to)
    {
        int depth = 0;
        for (int i = from; i < to; i++)
        {
            depth += tokens[i].Is("(") ? 1 : tokens[i].Is(")") ? -1 : 0;
            if (depth == 0 && !tokens[i].Is(")"))
            {
                yield return tokens[i];
            }
        }
    }

    private static IEnumerable<Token> Range(List<Token> tokens, int from, int to)
    {
        for (int i = from; i < to; i++)
        {
            yield return tokens[i];
        }
    }

    /// <summary>The tokens between two indexes not inside a nested pair of brackets.</summary>
    private static IEnumerable<Token> TopLevel(List<Token> tokens, int from, int to)
    {
        int nested = 0;
        for (int i = from; i < to; i++)
        {
            Token token = tokens[i];
            if (token.Is("(") || token.Is("<") || token.Is("[") || token.Is("{"))
            {
                nested++;
            }
            else if (token.Is(")") || token.Is(">") || token.Is("]") || token.Is("}"))
            {
                nested--;
            }
            else if (nested == 0)
            {
                yield return token;
            }
        }
    }

    private static string Joined(List<Token> tokens, int from, int to)
    {
        StringBuilder joined = new();
        for (int i = from; i < to; i++)
        {
            if (joined.Length > 0 && tokens[i].Kind == TokenKind.Word && tokens[i - 1].Kind == TokenKind.Word)
            {
                joined.Append(' ');
            }
            joined.Append(tokens[i].Text);
        }
        return joined.ToString();
    }

    /// <summary>A dotted name from a token (<c>javafx.scene.control.*</c>) and where its statement ends (past its <c>;</c>,
    /// else past the name).</summary>
    private static (string Name, int End) Dotted(List<Token> tokens, int from)
    {
        (string name, int next) = NameAt(tokens, from, tokens.Count);
        int end = next > from ? tokens[next - 1].End : from < tokens.Count ? tokens[from].Start : 0;
        if (next < tokens.Count && tokens[next].Is(";"))
        {
            end = tokens[next].End;
        }
        return (name, end);
    }

    /// <summary>A name of words joined by dots from a token (its last part may be <c>*</c>), and the index of the token
    /// after it.</summary>
    private static (string Name, int Next) NameAt(List<Token> tokens, int from, int stopAt)
    {
        StringBuilder name = new();
        int at = from;
        while (at < stopAt && at < tokens.Count && (tokens[at].Kind == TokenKind.Word || (tokens[at].Is("*") && name.Length > 0)))
        {
            name.Append(tokens[at].Text);
            at++;
            if (tokens[at - 1].Is("*") || at + 1 >= stopAt || at + 1 >= tokens.Count || !tokens[at].Is(".")
                || !(tokens[at + 1].Kind == TokenKind.Word || tokens[at + 1].Is("*")))
            {
                break;
            }
            name.Append('.');
            at++;
        }
        return (name.ToString(), at);
    }

    /// <summary>The index of the brace closing the one at <paramref name="open"/>, or the token count where none does.</summary>
    private static int Matching(List<Token> tokens, int open)
    {
        int depth = 0;
        for (int i = open; i < tokens.Count; i++)
        {
            if (tokens[i].Is("{"))
            {
                depth++;
            }
            else if (tokens[i].Is("}") && --depth == 0)
            {
                return i;
            }
        }
        return tokens.Count;
    }

    private static int MatchingParen(List<Token> tokens, int open)
    {
        int depth = 0;
        for (int i = open; i < tokens.Count; i++)
        {
            if (tokens[i].Is("("))
            {
                depth++;
            }
            else if (tokens[i].Is(")") && --depth == 0)
            {
                return i;
            }
        }
        return tokens.Count;
    }

    private enum TokenKind
    {
        Word,
        Symbol,
        Literal,
    }

    private readonly record struct Token(TokenKind Kind, int Start, int End, string Text)
    {
        public bool Is(string symbol) => Kind == TokenKind.Symbol && Text == symbol;
    }

    /// <summary>The text's words (names, keywords, numbers), symbols and literals; comments and whitespace left out.</summary>
    private static List<Token> Tokens(string text)
    {
        List<Token> tokens = [];
        int at = 0;
        while (at < text.Length)
        {
            char c = text[at];
            if (char.IsWhiteSpace(c))
            {
                at++;
            }
            else if (c == '/' && at + 1 < text.Length && text[at + 1] == '/')
            {
                int end = text.IndexOf('\n', at);
                at = end < 0 ? text.Length : end;
            }
            else if (c == '/' && at + 1 < text.Length && text[at + 1] == '*')
            {
                int end = text.IndexOf("*/", at + 2, StringComparison.Ordinal);
                at = end < 0 ? text.Length : end + 2;
            }
            else if (c == '"' && string.CompareOrdinal(text, at, "\"\"\"", 0, 3) == 0)
            {
                int end = text.IndexOf("\"\"\"", at + 3, StringComparison.Ordinal);
                int past = end < 0 ? text.Length : end + 3;
                tokens.Add(new Token(TokenKind.Literal, at, past, "\"\"\""));
                at = past;
            }
            else if (c is '"' or '\'')
            {
                int i = at + 1;
                while (i < text.Length && text[i] != c && text[i] != '\n')
                {
                    i += text[i] == '\\' ? 2 : 1;
                }
                int past = Math.Min(text.Length, i + 1);
                tokens.Add(new Token(TokenKind.Literal, at, past, c.ToString()));
                at = past;
            }
            else if (char.IsLetterOrDigit(c) || c is '_' or '$')
            {
                int i = at + 1;
                while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] is '_' or '$'))
                {
                    i++;
                }
                tokens.Add(new Token(TokenKind.Word, at, i, text[at..i]));
                at = i;
            }
            else
            {
                tokens.Add(new Token(TokenKind.Symbol, at, at + 1, c.ToString()));
                at++;
            }
        }
        return tokens;
    }
}

/// <summary>A view's controller as the designer shows it bound: its class (<c>MainController</c>, and with its package),
/// its source file and that file's text read (the open tab's text where it is open, else the file's), or why there is
/// none to read (not found under the source folders, a Kotlin class).</summary>
public sealed record FxmlControllerState(string Name, string QualifiedName, string? Path, FxmlJavaController? Source, string? Why);

/// <summary>Edits of a controller's text: what to change (all in the text as read), where the caret goes after them,
/// whether anything was added (false where the field or handler was there already, the caret then on its name), and the
/// words that name it for the status bar.</summary>
public sealed record FxmlControllerEdit(IReadOnlyList<TextEdit> Edits, int Caret, bool Added, string Words);

/// <summary>What an attribute of a .fxml file names in its controller: the class (<c>fx:controller</c>), a field
/// (<c>fx:id</c>) or a handler (<c>onAction="#onConvert"</c>), by name, with the stretch of the value that names it.</summary>
public sealed record FxmlReference(FxmlReferenceKind Kind, string Name, TextRange Range);

public enum FxmlReferenceKind
{
    Controller,
    Field,
    Handler,
}

/// <summary>The bridge between a .fxml view and its Java controller (<c>fx:controller</c>), as Scene Builder and IntelliJ
/// keep the two in step: an <c>fx:id</c> bound as an <c>@FXML</c> field, an event's handler made as an <c>@FXML</c>
/// method, each with the imports it needs, written in the controller's own indentation and line ending; and which name
/// of the controller an attribute of the view refers to (Go to Declaration). Every edit is of a text given, so a caller
/// applies it to that text as one undo step.</summary>
public static class FxmlControllerBridge
{
    public const string FxmlAnnotation = "javafx.fxml.FXML";

    /// <summary>Where JavaFX keeps the classes the palette does not list, for an <c>fx:id</c>'s field type.</summary>
    private static readonly Dictionary<string, string> Packages = Table(
        ("javafx.scene.control",
            "Accordion ButtonBar ChoiceBox ColorPicker ContextMenu DatePicker Hyperlink Label ListView Menu MenuBar MenuButton "
            + "MenuItem CheckMenuItem RadioMenuItem SeparatorMenuItem CustomMenuItem Pagination ProgressBar ProgressIndicator "
            + "ScrollBar ScrollPane Slider Spinner SplitMenuButton SplitPane Tab TabPane TableColumn TableView TextFormatter "
            + "TitledPane ToggleButton ToggleGroup ToolBar Tooltip TreeTableColumn TreeTableView TreeView DialogPane"),
        ("javafx.scene.layout", "Pane FlowPane TilePane Region"),
        ("javafx.scene", "Group SubScene"),
        ("javafx.scene.text", "Text TextFlow Font"),
        ("javafx.scene.image", "ImageView Image"),
        ("javafx.scene.shape", "Rectangle Circle Ellipse Line Polygon Polyline Path Arc CubicCurve QuadCurve SVGPath"),
        ("javafx.scene.canvas", "Canvas"),
        ("javafx.scene.media", "MediaView"),
        ("javafx.scene.web", "WebView HTMLEditor"),
        ("javafx.scene.chart", "LineChart BarChart PieChart AreaChart ScatterChart BubbleChart StackedBarChart StackedAreaChart NumberAxis CategoryAxis"),
        ("javafx.geometry", "Insets"));

    private static Dictionary<string, string> Table(params (string Package, string Names)[] packages)
    {
        Dictionary<string, string> table = new(StringComparer.Ordinal);
        foreach ((string package, string names) in packages)
        {
            foreach (string name in names.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                table[name] = package;
            }
        }
        return table;
    }

    /// <summary>The event class a handler of an attribute takes: <c>onAction</c> an <c>ActionEvent</c>, <c>onMouse…</c>
    /// a <c>MouseEvent</c>, <c>onKey…</c> a <c>KeyEvent</c>, and so on; any other a plain <c>Event</c>.</summary>
    public static string EventTypeOf(string attribute) => attribute switch
    {
        "onAction" => "javafx.event.ActionEvent",
        _ when attribute.StartsWith("onMouseDrag", StringComparison.Ordinal) => "javafx.scene.input.MouseDragEvent",
        _ when attribute.StartsWith("onMouse", StringComparison.Ordinal) => "javafx.scene.input.MouseEvent",
        _ when attribute.StartsWith("onKey", StringComparison.Ordinal) => "javafx.scene.input.KeyEvent",
        _ when attribute.StartsWith("onDrag", StringComparison.Ordinal) => "javafx.scene.input.DragEvent",
        _ when attribute.StartsWith("onScroll", StringComparison.Ordinal) => "javafx.scene.input.ScrollEvent",
        _ when attribute.StartsWith("onContextMenu", StringComparison.Ordinal) => "javafx.scene.input.ContextMenuEvent",
        _ => "javafx.event.Event",
    };

    /// <summary>Whether a name can be a Java field or method's.</summary>
    public static bool IsIdentifier(string? name) =>
        name is { Length: > 0 } && (char.IsLetter(name[0]) || name[0] is '_' or '$') && name.All(c => char.IsLetterOrDigit(c) || c is '_' or '$')
        && !Keywords.Contains(name);

    private static readonly HashSet<string> Keywords =
    [
        "abstract", "assert", "boolean", "break", "byte", "case", "catch", "char", "class", "const", "continue", "default", "do",
        "double", "else", "enum", "extends", "final", "finally", "float", "for", "goto", "if", "implements", "import",
        "instanceof", "int", "interface", "long", "native", "new", "package", "private", "protected", "public", "return",
        "short", "static", "strictfp", "super", "switch", "synchronized", "this", "throw", "throws", "transient", "try",
        "void", "volatile", "while", "true", "false", "null", "var", "record", "yield",
    ];

    /// <summary>The handler an element's event is named for: the one it names already (<c>#onConvert</c>), else one made
    /// from its <c>fx:id</c> (<c>convertBtn</c> → <c>onConvert</c>, with the event for any but <c>onAction</c>:
    /// <c>onResultMouseClicked</c>), else from its class (<c>onButtonAction</c>). A name made is made unused: where
    /// <paramref name="taken"/> says it is (another element's handler, a method there already), a number follows it.</summary>
    public static string HandlerNameFor(FxmlNode node, string attribute, Func<string, bool>? taken = null)
    {
        if (node.Attribute(attribute)?.Trim() is { Length: > 1 } named && named[0] == '#' && IsIdentifier(named[1..].Trim()))
        {
            return named[1..].Trim();
        }
        string made = MadeHandlerName(node, attribute);
        if (taken is null || !taken(made))
        {
            return made;
        }
        int number = 2;
        while (taken(made + number))
        {
            number++;
        }
        return made + number;
    }

    /// <summary>The handler an element's event is named for, unused in the view and the controller: see
    /// <see cref="HandlerNameFor(FxmlNode, string, Func{string, bool}?)"/>.</summary>
    public static string HandlerNameFor(FxmlDocumentModel model, FxmlNode node, string attribute, FxmlJavaController? controller)
    {
        HashSet<string> used = HandlersNamed(model);
        return HandlerNameFor(node, attribute, name => used.Contains(name) || controller?.Method(name) is not null);
    }

    /// <summary>The handlers a view's events name (<c>#onConvert</c>).</summary>
    public static HashSet<string> HandlersNamed(FxmlDocumentModel model) =>
        [.. model.Elements.SelectMany(e => e.Attributes).Select(ReferenceOf).Where(r => r?.Kind == FxmlReferenceKind.Handler).Select(r => r!.Name)];

    private static string MadeHandlerName(FxmlNode node, string attribute)
    {
        string? id = IsIdentifier(node.Id) ? node.Id : null;
        string basis = id ?? Simple(node.ClassName);
        if (!IsIdentifier(basis))
        {
            // A tag half typed (<fx:root type="app.">) or not a Java name.
            basis = "Element";
        }
        if (id is not null)
        {
            foreach (string suffix in new[] { "Button", "Btn" })
            {
                if (basis.Length > suffix.Length && basis.EndsWith(suffix, StringComparison.Ordinal))
                {
                    basis = basis[..^suffix.Length];
                    break;
                }
            }
        }
        string what = attribute == "onAction" ? (id is null ? "Action" : string.Empty) : attribute.StartsWith("on", StringComparison.Ordinal) ? attribute[2..] : attribute;
        string name = "on" + char.ToUpperInvariant(basis[0]) + basis[1..] + what;
        return IsIdentifier(name) ? name : "onAction";
    }

    /// <summary>The class an element makes, with its package, for an <c>@FXML</c> field's type: as written where its tag
    /// names it fully, else as the view imports it by name, else from the view's <c>*</c> imports, the one package of
    /// them holding it (JavaFX's by a table of its classes, the project's as <paramref name="exists"/> says), else
    /// JavaFX's class of that name, else the only <c>*</c> import's. Null where none says (several <c>*</c> imports could
    /// hold it and none is known to), or the tag is a directive (<c>fx:include</c>, <c>fx:reference</c>,
    /// <c>fx:copy</c>) whose class the view does not say.</summary>
    public static string? QualifiedType(FxmlDocumentModel model, FxmlNode node, Func<string, bool>? exists = null)
    {
        string name = node.ClassName.Trim();
        if (name.Contains(':', StringComparison.Ordinal) || name.Length == 0 || name.EndsWith('.'))
        {
            return null;
        }
        if (name.Contains('.', StringComparison.Ordinal))
        {
            return name;
        }
        IReadOnlyList<(string Name, TextRange At)> imports = model.Imports;
        if (imports.FirstOrDefault(i => i.Name.EndsWith("." + name, StringComparison.Ordinal)).Name is { } imported)
        {
            return imported;
        }
        List<string> wild = [.. imports.Where(i => i.Name.EndsWith(".*", StringComparison.Ordinal)).Select(i => i.Name[..^2])];
        string? known = FxmlCatalog.Entry(name)?.Import ?? (Packages.TryGetValue(name, out string? package) ? $"{package}.{name}" : null);
        // The one * import's package that holds the class: JavaFX's by the table, the project's by its sources.
        if (wild.Where(w => $"{w}.{name}" == known || exists?.Invoke($"{w}.{name}") == true).ToList() is [{ } holder])
        {
            return $"{holder}.{name}";
        }
        return known ?? (wild.Count == 1 ? $"{wild[0]}.{name}" : null);
    }

    /// <summary>Binds an <c>fx:id</c> as an <c>@FXML</c> field of the controller: <c>@FXML private Button convertBtn;</c>
    /// after its last <c>@FXML</c> field (else at the top of the class's body), with <c>javafx.fxml.FXML</c> and the type
    /// imported where they are not. A field of that name already there gets its <c>@FXML</c> where it lacks one, and is
    /// otherwise left as it is; one FXMLLoader cannot set (static or final) is refused, saying why. A type whose simple
    /// name another import takes is written with its package. Null where the text declares no body of the class named
    /// (<paramref name="className"/>, when given) to put it in.</summary>
    public static FxmlControllerEdit? EnsureFxmlField(string text, string? className, string type, string fxId, string newLine)
    {
        FxmlJavaController read = FxmlJavaController.Parse(text, className);
        if (read.BodyOpen < 0 || (className is not null && read.ClassName != className))
        {
            return null;
        }
        List<string> imports = [];
        if (read.Field(fxId) is { } field)
        {
            if (field.Modifiers.Contains("static") || field.Modifiers.Contains("final"))
            {
                string which = field.Modifiers.Contains("static") ? "static" : "final";
                return new FxmlControllerEdit([], field.NameStart, false, $"{fxId} is {which} in {read.ClassName}, so FXMLLoader cannot set it");
            }
            if (field.Injectable)
            {
                return new FxmlControllerEdit([], field.NameStart, false, $"{fxId} is bound in {read.ClassName}");
            }
            List<TextEdit> some = [.. Annotate(read, field, imports, newLine)];
            return new FxmlControllerEdit(some, Shifted(some, field.NameStart), true, $"Bound {fxId} in {read.ClassName} with @FXML");
        }
        AddImport(read, FxmlAnnotation, imports);
        string written = TypeName(read, type, imports);
        (string memberIndent, _) = Indents(read);
        string declaration = $"{memberIndent}@FXML{newLine}{memberIndent}private {written} ";
        JavaMember? lastBound = read.Fields.LastOrDefault(f => f.Fxml);
        int at;
        string before = string.Empty, after = string.Empty;
        if (lastBound is not null)
        {
            at = LineEndAfter(text, lastBound.End);
            if (read.BodyClose >= 0 && at > read.BodyClose)
            {
                // The field shares its line with the class's closing brace: the new one goes right after it, inside.
                at = lastBound.End;
                before = newLine;
            }
            else if (at == lastBound.End && (at == text.Length || text[at] is not ('\n' or '\r')))
            {
                before = newLine;
            }
            // Fields written a blank line apart (as the JavaFX starter writes them) get one before the new field too.
            int boundLine = LineStart(text, lastBound.Start);
            int above = PreviousLineStart(text, boundLine);
            if (above >= 0 && above > read.BodyOpen && text.AsSpan(above, boundLine - above).IsWhiteSpace())
            {
                before += newLine;
            }
        }
        else
        {
            at = AfterBodyOpen(text, read.BodyOpen, newLine, out before);
            // A blank line between the field and the member after it, unless the body is empty or the next line is blank.
            if (!BlankLineAt(text, at) && !ClosingLineAt(text, at, read.BodyClose))
            {
                after = newLine;
            }
        }
        string inserted = before + declaration + fxId + ";" + newLine + after;
        List<TextEdit> edits = [.. ImportEdits(read, imports, newLine), new TextEdit(at, 0, inserted)];
        int caret = Shifted(edits, at) + before.Length + declaration.Length;
        return new FxmlControllerEdit(edits, caret, true, $"Bound {fxId} as @FXML private {Simple(type)} {fxId}");
    }

    /// <summary>A member marked <c>@FXML</c> (with its import): on a line of its own above it where it starts its line,
    /// else just before it on its line.</summary>
    private static IEnumerable<TextEdit> Annotate(FxmlJavaController read, JavaMember member, List<string> imports, string newLine)
    {
        string text = read.Text;
        AddImport(read, FxmlAnnotation, imports);
        int lineStart = LineStart(text, member.Start);
        bool ownLine = text.AsSpan(lineStart, member.Start - lineStart).IsWhiteSpace();
        string indent = text[lineStart..Indented(text, lineStart)];
        TextEdit annotate = ownLine ? new TextEdit(member.Start, 0, "@FXML" + newLine + indent) : new TextEdit(member.Start, 0, "@FXML ");
        return [.. ImportEdits(read, imports, newLine), annotate];
    }

    /// <summary>How a class is written in the controller: by its simple name where it is seen or can be imported (the
    /// import added to <paramref name="imports"/>), with its package where another class takes that simple name.</summary>
    internal static string TypeName(FxmlJavaController read, string qualified, List<string> imports)
    {
        if (!qualified.Contains('.', StringComparison.Ordinal))
        {
            return qualified;
        }
        if (read.Clashes(qualified))
        {
            return qualified;
        }
        AddImport(read, qualified, imports);
        return Simple(qualified);
    }

    /// <summary>Makes an event's handler in the controller: <c>@FXML private void onConvert(ActionEvent event) { }</c>
    /// before the class's closing brace, with <c>javafx.fxml.FXML</c> and the event's class imported where they are
    /// not, the caret inside the new method's body. A handler of that name FXMLLoader can call already there is left as
    /// it is, the caret on its name; one it cannot reach (neither <c>@FXML</c> nor public) is marked <c>@FXML</c>. Null
    /// where the text declares no closed body of the class named (<paramref name="className"/>, when given).</summary>
    public static FxmlControllerEdit? EnsureEventHandler(string text, string? className, string handler, string eventType, string newLine)
    {
        FxmlJavaController read = FxmlJavaController.Parse(text, className);
        if (read.BodyOpen < 0 || read.BodyClose < 0 || (className is not null && read.ClassName != className))
        {
            return null;
        }
        if (read.Handler(handler) is { } method)
        {
            return new FxmlControllerEdit([], method.NameStart, false, $"{handler} is in {read.ClassName}");
        }
        List<string> imports = [];
        if (read.Methods.FirstOrDefault(m => m.Name == handler && m.Parameters <= 1) is { } hidden)
        {
            List<TextEdit> some = [.. Annotate(read, hidden, imports, newLine)];
            return new FxmlControllerEdit(some, Shifted(some, hidden.NameStart), true, $"Marked {handler} in {read.ClassName} with @FXML");
        }
        AddImport(read, FxmlAnnotation, imports);
        string eventName = TypeName(read, eventType, imports);
        (string indent, string classIndent) = Indents(read);
        string body = BodyIndent(indent, classIndent);
        (int at, string before, string after) = AtBodyClose(read, classIndent, newLine);
        string head = $"{before}{indent}@FXML{newLine}{indent}private void {handler}({eventName} event) {{{newLine}{body}";
        string inserted = $"{head}{newLine}{indent}}}{newLine}{after}";
        List<TextEdit> edits = [.. ImportEdits(read, imports, newLine), new TextEdit(at, 0, inserted)];
        int caret = Shifted(edits, at) + head.Length;
        return new FxmlControllerEdit(edits, caret, true, $"Created {handler}({Simple(eventType)}) in {read.ClassName}");
    }

    /// <summary>Renames the <c>@FXML</c> field an <c>fx:id</c> binds, or the handler an event names, as the view's name
    /// changes from <paramref name="oldName"/> to <paramref name="newName"/>: its declaration and each use in the class
    /// (<see cref="FxmlJavaController.Uses"/>). Refused, saying why and changing nothing, where a use cannot be told
    /// apart or the new name is not a Java name; null where the class named is not there or declares no such member (so
    /// nothing is bound to rename) or already declares one of the new name (the view then names that one).</summary>
    public static FxmlControllerEdit? RenameMember(string text, string? className, FxmlReferenceKind kind, string oldName, string newName)
    {
        FxmlJavaController read = FxmlJavaController.Parse(text, className);
        if (read.BodyOpen < 0 || (className is not null && read.ClassName != className) || kind == FxmlReferenceKind.Controller || oldName == newName)
        {
            return null;
        }
        bool method = kind == FxmlReferenceKind.Handler;
        List<JavaMember> named = [.. (method ? read.Methods : read.Fields).Where(m => m.Name == oldName)];
        JavaMember? member = method ? named.FirstOrDefault(m => m.Handles) ?? named.FirstOrDefault(m => m.Parameters <= 1) : named.FirstOrDefault();
        if (member is null || (method ? read.Method(newName) : read.Field(newName)) is not null)
        {
            return null;
        }
        string what = method ? "method" : "field";
        if (!IsIdentifier(newName))
        {
            return new FxmlControllerEdit([], member.NameStart, false, $"{newName} is not a Java name, so the {what} {oldName} was kept");
        }
        if (method && named.Count > 1)
        {
            return new FxmlControllerEdit([], member.NameStart, false, $"{read.ClassName} has several methods {oldName}, so they were kept: rename them with Rename Symbol");
        }
        if (read.Uses(member, newName, out string? why) is not { } uses)
        {
            return new FxmlControllerEdit([], member.NameStart, false, $"The {what} {oldName} was kept: {why}. Rename it with Rename Symbol");
        }
        List<TextEdit> edits = [.. uses.Select(at => new TextEdit(at, oldName.Length, newName))];
        string outside = member.Modifiers.Contains("private") ? string.Empty : $"; uses outside {read.ClassName} are not renamed";
        string places = uses.Count == 1 ? string.Empty : $" ({uses.Count} places)";
        return new FxmlControllerEdit(edits, Shifted(edits, member.NameStart), true, $"Renamed {read.ClassName}.{oldName} to {newName}{places}{outside}");
    }

    /// <summary>The edits of a view renaming what its attributes name: for a field, its <c>fx:id</c> and each
    /// <c>$name</c> or <c>${name…}</c> referring to it (and <c>source="name"</c> of an <c>fx:reference</c> or
    /// <c>fx:copy</c>); for a handler, each event naming <c>#name</c>.</summary>
    public static IReadOnlyList<TextEdit> ViewRenameEdits(string viewText, FxmlReferenceKind kind, string oldName, string newName)
    {
        List<TextEdit> edits = [];
        foreach (FxmlElement element in FxmlElements.Scan(viewText))
        {
            foreach (FxmlAttribute attribute in element.Attributes)
            {
                if (attribute.ValueStart < 0)
                {
                    continue;
                }
                if (ReferenceOf(attribute) is { } reference && reference.Kind == kind && reference.Name == oldName)
                {
                    edits.Add(new TextEdit(reference.Range.Start, reference.Range.Length, newName));
                    continue;
                }
                if (kind != FxmlReferenceKind.Field)
                {
                    continue;
                }
                string value = attribute.Value;
                if (attribute.Name == "source" && element.Name is "fx:reference" or "fx:copy" && value.Trim() == oldName)
                {
                    edits.Add(new TextEdit(attribute.ValueStart + value.IndexOf(oldName, StringComparison.Ordinal), oldName.Length, newName));
                    continue;
                }
                // $name, or ${name.text}: the name right after the $ (and its brace).
                int dollar = value.TrimStart().StartsWith('$') ? value.IndexOf('$', StringComparison.Ordinal) : -1;
                if (dollar < 0)
                {
                    continue;
                }
                int at = dollar + 1;
                if (at < value.Length && value[at] == '{')
                {
                    at++;
                    while (at < value.Length && char.IsWhiteSpace(value[at]))
                    {
                        at++;
                    }
                }
                int end = at;
                while (end < value.Length && (char.IsLetterOrDigit(value[end]) || value[end] is '_' or '$'))
                {
                    end++;
                }
                if (value.AsSpan(at, end - at).SequenceEqual(oldName))
                {
                    edits.Add(new TextEdit(attribute.ValueStart + at, oldName.Length, newName));
                }
            }
        }
        return edits;
    }

    /// <summary>What the attribute of a .fxml text at an offset names in its controller (its name or its value holding
    /// the offset): <c>fx:controller</c> the class, <c>fx:id</c> a field, an event's <c>#handler</c> a method; null for
    /// any other place.</summary>
    public static FxmlReference? ReferenceAt(string text, int offset)
    {
        foreach (FxmlElement element in FxmlElements.Scan(text))
        {
            if (offset < element.Start || offset > element.StartTagEnd)
            {
                continue;
            }
            foreach (FxmlAttribute attribute in element.Attributes)
            {
                if (offset < attribute.Start || offset > Math.Max(attribute.End, attribute.Start + attribute.Name.Length) || attribute.ValueStart < 0)
                {
                    continue;
                }
                return ReferenceOf(attribute);
            }
        }
        return null;
    }

    /// <summary>What an attribute names in the view's controller (see <see cref="ReferenceAt"/>), or null.</summary>
    public static FxmlReference? ReferenceOf(FxmlAttribute attribute)
    {
        if (attribute.ValueStart < 0)
        {
            return null;
        }
        string value = attribute.Value;
        int lead = value.Length - value.TrimStart().Length;
        string trimmed = value.Trim();
        TextRange range = new(attribute.ValueStart + lead, trimmed.Length);
        if (attribute.Name == "fx:controller" && trimmed.Length > 0)
        {
            return new FxmlReference(FxmlReferenceKind.Controller, trimmed, range);
        }
        if (attribute.Name == "fx:id" && IsIdentifier(trimmed))
        {
            return new FxmlReference(FxmlReferenceKind.Field, trimmed, range);
        }
        if (attribute.Name.StartsWith("on", StringComparison.Ordinal) && trimmed.Length > 1 && trimmed[0] == '#' && IsIdentifier(trimmed[1..].Trim()))
        {
            string handler = trimmed[1..].Trim();
            int start = attribute.ValueStart + value.IndexOf(handler, value.IndexOf('#', StringComparison.Ordinal), StringComparison.Ordinal);
            return new FxmlReference(FxmlReferenceKind.Handler, handler, new TextRange(start, handler.Length));
        }
        return null;
    }

    /// <summary>Whether a <c>fx:controller</c> value is a class's name with its package (<c>app.MainController</c>).</summary>
    public static bool IsClassName(string? name) =>
        name is { Length: > 0 } && name.Split('.').All(IsIdentifier);

    /// <summary>A class's last name: <c>javafx.scene.control.Button</c> → <c>Button</c>.</summary>
    public static string Simple(string name) => name[(name.LastIndexOf('.') + 1)..];

    /// <summary>The line (from zero) and column of an offset of a text.</summary>
    public static TextPosition PositionOf(string text, int offset)
    {
        offset = Math.Clamp(offset, 0, text.Length);
        int line = 0, lineStart = 0;
        for (int i = 0; i < offset; i++)
        {
            if (text[i] == '\n')
            {
                line++;
                lineStart = i + 1;
            }
        }
        return new TextPosition(line, offset - lineStart);
    }

    internal static void AddImport(FxmlJavaController read, string qualified, List<string> imports)
    {
        if (!read.Sees(qualified) && !imports.Contains(qualified))
        {
            imports.Add(qualified);
        }
    }

    /// <summary>The import lines to add, each sorted in among the imports there (before the first that sorts after it,
    /// in the group whose names it shares more of where a blank line parts two groups); with none there, after the
    /// package statement (a blank line between), else at the top. Sorted by <paramref name="order"/>, else by name.</summary>
    internal static IEnumerable<TextEdit> ImportEdits(FxmlJavaController read, List<string> imports, string newLine, Comparison<string>? order = null)
    {
        Comparison<string> sorted = order ?? string.CompareOrdinal;
        if (imports.Count == 0)
        {
            return [];
        }
        string text = read.Text;
        List<JavaImport> there = [.. read.ImportStatements.Where(i => !i.IsStatic)];
        int statementEnd = read.ImportsEnd >= 0 ? read.ImportsEnd : read.PackageEnd;
        if (there.Count == 0 || !text.AsSpan(statementEnd, LineEnd(text, statementEnd) - statementEnd).IsWhiteSpace())
        {
            return AppendedImports(read, imports, newLine, sorted);
        }
        // Each new import's place: before an import there (Start), or after the last (End); several at one place in order.
        SortedDictionary<int, List<string>> places = [];
        foreach (string import in imports.Order(Comparer<string>.Create(sorted)))
        {
            int next = there.FindIndex(i => sorted(i.Name, import) > 0);
            int at;
            if (next < 0)
            {
                at = ~there[^1].End;
            }
            else if (next > 0 && BlankBetween(text, there[next - 1].End, there[next].Start)
                && Shared(there[next - 1].Name, import) >= Shared(there[next].Name, import))
            {
                // A blank line parts the import before from the one after: it joins the group before, whose names it shares.
                at = ~there[next - 1].End;
            }
            else
            {
                at = there[next].Start;
            }
            if (!places.TryGetValue(at, out List<string>? list))
            {
                places[at] = list = [];
            }
            list.Add(import);
        }
        List<TextEdit> edits = [];
        foreach ((int place, List<string> names) in places)
        {
            string lines = string.Concat(names.Select(i => $"import {i};{newLine}"));
            if (place >= 0)
            {
                // Before an import: at its line's start where it starts its line, else just before it on its line.
                int lineStart = LineStart(text, place);
                bool ownLine = text.AsSpan(lineStart, place - lineStart).IsWhiteSpace();
                string indent = text[lineStart..Indented(text, lineStart)];
                edits.Add(ownLine
                    ? new TextEdit(lineStart, 0, string.Concat(names.Select(i => $"{indent}import {i};{newLine}")))
                    : new TextEdit(place, 0, string.Concat(names.Select(i => $"import {i}; "))));
            }
            else
            {
                int end = ~place;
                if (text.AsSpan(end, LineEnd(text, end) - end).IsWhiteSpace())
                {
                    int at = LineEndAfter(text, end);
                    edits.Add(new TextEdit(at, 0, StartsLine(text, at) ? lines : newLine + lines));
                }
                else
                {
                    edits.Add(new TextEdit(end, 0, " " + string.Join(" ", names.Select(i => $"import {i};"))));
                }
            }
        }
        return edits;
    }

    /// <summary>How many leading characters two names share.</summary>
    internal static int Shared(string a, string b)
    {
        int n = 0;
        while (n < a.Length && n < b.Length && a[n] == b[n])
        {
            n++;
        }
        return n;
    }

    /// <summary>Whether a blank line lies between two offsets.</summary>
    internal static bool BlankBetween(string text, int from, int to)
    {
        int at = LineEndAfter(text, from);
        while (at < to)
        {
            if (text.AsSpan(at, LineEnd(text, at) - at).IsWhiteSpace())
            {
                return true;
            }
            at = LineEndAfter(text, at);
        }
        return false;
    }

    /// <summary>The import lines added where the text has no import to sort them in among (or code follows the last
    /// statement on its line): after the last import, else after the package statement (a blank line between), else at
    /// the top.</summary>
    internal static IEnumerable<TextEdit> AppendedImports(FxmlJavaController read, List<string> imports, string newLine, Comparison<string>? order = null)
    {
        if (imports.Count == 0)
        {
            yield break;
        }
        string text = read.Text;
        string lines = string.Concat(imports.Order(Comparer<string>.Create(order ?? string.CompareOrdinal)).Select(i => $"import {i};{newLine}"));
        int statementEnd = read.ImportsEnd >= 0 ? read.ImportsEnd : read.PackageEnd;
        if (statementEnd >= 0 && !text.AsSpan(statementEnd, LineEnd(text, statementEnd) - statementEnd).IsWhiteSpace())
        {
            // Code after the statement on its line (package app; class C {}): the imports go right after the statement.
            yield return new TextEdit(statementEnd, 0, (read.ImportsEnd >= 0 ? newLine : newLine + newLine) + lines);
        }
        else if (read.ImportsEnd >= 0)
        {
            // On the line after the last import; where that import ends the text with no break, a break first.
            int at = LineEndAfter(text, read.ImportsEnd);
            yield return new TextEdit(at, 0, StartsLine(text, at) ? lines : newLine + lines);
        }
        else if (read.PackageEnd >= 0)
        {
            int at = LineEndAfter(text, read.PackageEnd);
            string lead = StartsLine(text, at) ? newLine : newLine + newLine;
            yield return new TextEdit(at, 0, lead + lines + (BlankLineAt(text, at) ? string.Empty : newLine));
        }
        else
        {
            yield return new TextEdit(0, 0, lines + newLine);
        }
    }

    /// <summary>The indentation of the class's members and of the class itself: a member's as written, else the class's
    /// line's and one step more (a tab where the class is indented by tabs, else four spaces).</summary>
    internal static (string Member, string Class) Indents(FxmlJavaController read)
    {
        string text = read.Text;
        int classLine = LineStart(text, read.ClassNameStart);
        string classIndent = text[classLine..Indented(text, classLine)];
        JavaMember? first = read.Fields.Concat(read.Methods).OrderBy(m => m.Start).FirstOrDefault();
        if (first is not null)
        {
            int line = LineStart(text, first.Start);
            int indented = Indented(text, line);
            if (indented == first.Start && indented - line > classIndent.Length)
            {
                return (text[line..indented], classIndent);
            }
        }
        string step = classIndent.Contains('\t', StringComparison.Ordinal) || text.Contains("\n\t", StringComparison.Ordinal) ? "\t" : "    ";
        return (classIndent + step, classIndent);
    }

    /// <summary>The indentation of a member's body: the member's and one step more (the step the member is in from the
    /// class), else four spaces more.</summary>
    internal static string BodyIndent(string member, string classIndent)
    {
        string body = member + member[Math.Min(classIndent.Length, member.Length)..];
        return body.Length == member.Length ? member + "    " : body;
    }

    /// <summary>Where a member goes at the end of a class's closed body, and what goes round it: on the line of the
    /// closing brace where the brace starts its line (a blank line before it, none in an empty body or after a blank
    /// line), else just before the brace on lines of its own (<c>class A {}</c>), the brace then indented as the class.</summary>
    internal static (int At, string Before, string After) AtBodyClose(FxmlJavaController read, string classIndent, string newLine)
    {
        string text = read.Text;
        int close = read.BodyClose;
        int closeLine = LineStart(text, close);
        bool own = text.AsSpan(closeLine, close - closeLine).IsWhiteSpace();
        if (own && closeLine > read.BodyOpen)
        {
            // A blank line after the member before it, none in an empty body or after a blank line.
            int previous = PreviousLineStart(text, closeLine);
            bool empty = text.AsSpan(read.BodyOpen + 1, closeLine - read.BodyOpen - 1).IsWhiteSpace();
            string before = empty || previous < 0 || text.AsSpan(previous, closeLine - previous).IsWhiteSpace() ? string.Empty : newLine;
            return (closeLine, before, string.Empty);
        }
        // The class closed on a line with something else (class A {}): the member on lines of its own before it.
        return (close, newLine, classIndent);
    }

    /// <summary>Where a member goes at the top of a class's body: the start of the line after its <c>{</c>, or right after
    /// the <c>{</c> (<paramref name="before"/> then a line break) where something follows it on its line.</summary>
    internal static int AfterBodyOpen(string text, int open, string newLine, out string before)
    {
        int lineEnd = LineEnd(text, open + 1);
        if (text.AsSpan(open + 1, lineEnd - open - 1).IsWhiteSpace() && lineEnd < text.Length)
        {
            before = string.Empty;
            return LineEndAfter(text, open + 1);
        }
        before = newLine;
        return open + 1;
    }

    /// <summary>Whether an offset starts a line: the text's start or just past a break.</summary>
    internal static bool StartsLine(string text, int at) => at == 0 || text[at - 1] == '\n';

    internal static bool BlankLineAt(string text, int at) => at >= text.Length || text.AsSpan(at, LineEnd(text, at) - at).IsWhiteSpace();

    internal static bool ClosingLineAt(string text, int at, int close) =>
        close >= 0 && at <= close && text.AsSpan(at, close - at).IsWhiteSpace();

    /// <summary>Where an offset of the text is once edits made before it are applied.</summary>
    internal static int Shifted(IReadOnlyList<TextEdit> edits, int offset)
    {
        int shifted = offset;
        foreach (TextEdit edit in edits.Where(e => e.Start < offset))
        {
            shifted += edit.Text.Length - edit.Length;
        }
        return shifted;
    }

    internal static int LineStart(string text, int offset)
    {
        int at = Math.Clamp(offset, 0, text.Length);
        while (at > 0 && text[at - 1] != '\n')
        {
            at--;
        }
        return at;
    }

    internal static int PreviousLineStart(string text, int lineStart) => lineStart == 0 ? -1 : LineStart(text, lineStart - 1);

    /// <summary>Where an offset's line's text ends (before its break).</summary>
    internal static int LineEnd(string text, int offset)
    {
        int at = Math.Clamp(offset, 0, text.Length);
        while (at < text.Length && text[at] is not ('\n' or '\r'))
        {
            at++;
        }
        return at;
    }

    /// <summary>Where the line after an offset's starts, or the text's end.</summary>
    internal static int LineEndAfter(string text, int offset)
    {
        int at = LineEnd(text, offset);
        if (at < text.Length && text[at] == '\r')
        {
            at++;
        }
        if (at < text.Length && text[at] == '\n')
        {
            at++;
        }
        return at;
    }

    internal static int Indented(string text, int lineStart)
    {
        int at = lineStart;
        while (at < text.Length && text[at] is ' ' or '\t')
        {
            at++;
        }
        return at;
    }
}
