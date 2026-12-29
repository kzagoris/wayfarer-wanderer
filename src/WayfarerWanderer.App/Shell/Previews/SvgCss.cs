using System.Collections.Frozen;
using System.Globalization;
using System.Text;

namespace WayfarerWanderer.App.Shell.Previews;

/// <summary>An SVG's CSS read once and written again in one plain form before Svg.Skia reads it, so what was weighed is what is
/// drawn: no comment or escape is left, a string holds nothing that ends one, every <c>url()</c> names an element of the
/// document, and an <c>@import</c>, an <c>@font-face</c> and what does not read are gone. One pass, never back over what was
/// read, that ends as it is cancelled.</summary>
/// <param name="left">Told each address elsewhere that is taken out.</param>
internal sealed class SvgCss(Action<string> left, CancellationToken cancel)
{
    /// <summary>The name written for an address taken out: weighed as any, where an element bears it.</summary>
    private const string Nothing = "url(#left-out)";

    /// <summary>How deep blocks stand in one another (<c>@media</c> in <c>@media</c>).</summary>
    private const int Deepest = 32;

    /// <summary>What CSS may set. Svg.Skia lets it set every attribute, a filter's and an address with them, which are
    /// weighed as attributes alone.</summary>
    private static readonly FrozenSet<string> Properties = FrozenSet.Create(StringComparer.OrdinalIgnoreCase,
        "alignment-baseline", "background", "background-color", "baseline-shift", "clip", "clip-path", "clip-rule", "color", "color-interpolation",
        "color-interpolation-filters", "color-rendering", "cursor", "cx", "cy", "direction", "display", "dominant-baseline", "enable-background", "fill",
        "fill-opacity", "fill-rule", "filter", "flood-color", "flood-opacity", "font", "font-family", "font-feature-settings", "font-kerning", "font-size",
        "font-size-adjust", "font-stretch", "font-style", "font-variant", "font-variant-caps", "font-variant-ligatures", "font-variant-numeric", "font-weight",
        "glyph-orientation-horizontal", "glyph-orientation-vertical", "height", "image-rendering", "inline-size", "isolation", "kerning", "letter-spacing",
        "lighting-color", "line-break", "line-height", "marker", "marker-end", "marker-mid", "marker-start", "mask", "mask-type", "mix-blend-mode", "opacity",
        "overflow", "overflow-wrap", "paint-order", "pointer-events", "r", "rx", "ry", "shape-image-threshold", "shape-inside", "shape-margin", "shape-padding",
        "shape-rendering", "shape-subtract", "stop-color", "stop-opacity", "stroke", "stroke-dasharray", "stroke-dashoffset", "stroke-linecap",
        "stroke-linejoin", "stroke-miterlimit", "stroke-opacity", "stroke-width", "text-align", "text-anchor", "text-decoration", "text-decoration-color",
        "text-decoration-line", "text-decoration-style", "text-decoration-thickness", "text-indent", "text-orientation", "text-overflow", "text-rendering",
        "text-transform", "text-underline-offset", "text-wrap-mode", "transform", "transform-box", "transform-origin", "unicode-bidi", "vector-effect",
        "visibility", "white-space", "white-space-collapse", "white-space-trim", "width", "word-break", "word-spacing", "word-wrap", "writing-mode", "x", "y");

    private string css = string.Empty;
    private int at;
    private bool silent;
    private bool embeds;
    private bool varies;

    /// <summary>Whether a font in the CSS's own text was taken out.</summary>
    public bool HadFont { get; private set; }

    /// <summary>One property set, its value as it is written again.</summary>
    internal readonly record struct Declaration(string Property, string Value);

    /// <summary>A rule: its selectors as they are written again, and what it sets.</summary>
    internal readonly record struct Rule(string Selectors, List<Declaration> Declared);

    /// <summary>Whether an attribute is one CSS has too, which Svg.Skia reads as it reads CSS.</summary>
    public static bool IsProperty(string name) => Properties.Contains(name);

    /// <summary>Whether an attribute's value has what only CSS gives a meaning to.</summary>
    public static bool Asks(string value) => value.Contains('\\') || value.Contains("/*", StringComparison.Ordinal)
        || value.Contains('(') && (value.Contains("url", StringComparison.OrdinalIgnoreCase) || value.Contains("var", StringComparison.OrdinalIgnoreCase));

    /// <summary>A style sheet written again, its rules added to <paramref name="rules"/>.</summary>
    public string Sheet(string text, List<Rule> rules)
    {
        (css, at) = (text, 0);
        StringBuilder to = new();
        Statements(to, rules, 0);
        return to.ToString();
    }

    /// <summary>A style attribute written again, what it sets added to <paramref name="declared"/>.</summary>
    public string Style(string text, List<Declaration> declared)
    {
        (css, at) = (text, 0);
        while (at < css.Length)
        {
            // A brace ends no attribute: Svg.Skia sets what stands after one too.
            Declarations(declared);
        }
        StringBuilder to = new();
        Write(to, declared);
        return to.ToString();
    }

    /// <summary>An attribute's value written again; null for one that does not read.</summary>
    public string? Value(string text)
    {
        (css, at) = (text, 0);
        StringBuilder to = new();
        bool reads = Run(to, false, out char end);
        return reads && (end == '\0' || end == ';' && css.AsSpan(at + 1).IsWhiteSpace()) ? to.ToString().Trim() : null;
    }

    private void Statements(StringBuilder to, List<Rule> rules, int depth)
    {
        if (depth > Deepest)
        {
            throw new SvgGuard.Refusal("The SVG's styles are nested too deeply to draw");
        }
        while (true)
        {
            Skip();
            if (at >= css.Length)
            {
                return;
            }
            switch (css[at])
            {
                case '}':
                    at++;
                    if (depth > 0)
                    {
                        return;
                    }
                    continue;
                case ';':
                    at++;
                    continue;
                case '<' when Has("<!--"):
                    at += 4;
                    continue;
                case '-' when Has("-->"):
                    at += 3;
                    continue;
                case '@':
                    AtRule(to, rules, depth);
                    continue;
            }
            StringBuilder selectors = new();
            bool reads = Run(selectors, true, out char end);
            if (end != '{')
            {
                continue;
            }
            at++;
            List<Declaration> declared = [];
            Declarations(declared);
            string named = selectors.ToString().Trim();
            if (reads && named.Length > 0 && declared.Count > 0)
            {
                to.Append(named).Append('{');
                Write(to, declared);
                to.Append("}\n");
                rules.Add(new Rule(named, declared));
            }
        }
    }

    private void AtRule(StringBuilder to, List<Rule> rules, int depth)
    {
        at++;
        string name = Name(false).ToLowerInvariant();
        if (name == "import")
        {
            Skip();
            if (at < css.Length && css[at] is '"' or '\'' && Quoted(out string sheet))
            {
                Address(sheet);
            }
        }
        // A name space's address names no place.
        silent = name is "namespace" or "charset";
        StringBuilder prelude = new();
        bool reads = Run(prelude, true, out char end);
        if (end == '{')
        {
            at++;
            if (reads && name is "media" or "supports" or "layer")
            {
                StringBuilder inside = new();
                Statements(inside, rules, depth + 1);
                to.Append('@').Append(name).Append(' ').Append(prelude.ToString().Trim()).Append('{').Append(inside).Append("}\n");
            }
            else
            {
                embeds = false;
                SkipBlock();
                HadFont |= embeds && name == "font-face";
            }
        }
        silent = false;
    }

    /// <summary>What a block sets, read to its end: neither what does not read nor a block inside it.</summary>
    private void Declarations(List<Declaration> declared)
    {
        while (true)
        {
            Skip();
            if (at >= css.Length)
            {
                return;
            }
            char first = css[at];
            if (first is ';' or '}' or '{')
            {
                at++;
                if (first == '}')
                {
                    return;
                }
                if (first == '{')
                {
                    SkipBlock();
                }
                continue;
            }
            string property = Name(false);
            Skip();
            bool named = property.Length > 0 && at < css.Length && css[at] == ':';
            if (named || first == '@')
            {
                at++;
            }
            StringBuilder value = new();
            bool reads = Run(value, false, out char end);
            if (end == '{')
            {
                continue;
            }
            bool own = property.StartsWith("--", StringComparison.Ordinal);
            if (named && reads && (own || Properties.Contains(property)) && value.ToString().Trim() is { Length: > 0 } set)
            {
                declared.Add(new Declaration(own ? property : property.ToLowerInvariant(), set));
            }
        }
    }

    private static void Write(StringBuilder to, List<Declaration> declared)
    {
        foreach (Declaration one in declared)
        {
            to.Append(one.Property).Append(':').Append(one.Value).Append(';');
        }
    }

    /// <summary>Goes past a block whose brace was read, with every block in it.</summary>
    private void SkipBlock()
    {
        StringBuilder nowhere = new();
        for (int depth = 1; depth > 0 && at < css.Length;)
        {
            Run(nowhere.Clear(), false, out char end);
            if (end != '\0')
            {
                at++;
            }
            depth += end switch { '{' => 1, '}' => -1, _ => 0 };
        }
    }

    /// <summary>Writes what stands before the next <c>{</c>, <c>}</c> or <c>;</c>, or the end, whichever is
    /// <paramref name="end"/> and is left there; false where it does not read, and is not to be kept.</summary>
    private bool Run(StringBuilder to, bool selects, out char end)
    {
        bool reads = true;
        varies = false;
        StringBuilder open = new();
        while (at < css.Length)
        {
            cancel.ThrowIfCancellationRequested();
            char c = css[at];
            if (c is '{' or '}' or ';')
            {
                end = c;
                return reads && open.Length == 0;
            }
            if (IsSpace(c) || Has("/*"))
            {
                Skip();
                Space(to);
            }
            else if (c is '"' or '\'')
            {
                reads &= Quoted(out string text);
                to.Append('"');
                foreach (char one in text)
                {
                    to.Append(one is '"' or '\'' or '\\' or '{' or '}' or ';' or '@' or '<' or '>' or '(' or ')' or '*' || one != ' ' && IsSpace(one) ? '_' : one);
                }
                to.Append('"');
            }
            else if (IsName(c) || c == '\\')
            {
                reads &= Word(to, selects);
            }
            else
            {
                at++;
                switch (c)
                {
                    case '(' or '[':
                        open.Append(c == '(' ? ')' : ']');
                        break;
                    case ')' or ']':
                        if (open.Length == 0 || open[^1] != c)
                        {
                            reads = false;
                            continue;
                        }
                        open.Length--;
                        to.Append(c);
                        if (varies)
                        {
                            Space(to);
                        }
                        continue;
                    case '<' or '@' or '`':
                        reads = false;
                        continue;
                }
                to.Append(c);
            }
        }
        end = '\0';
        return reads && open.Length == 0;
    }

    /// <summary>Writes a name; with it, after <c>url</c>, the element it names.</summary>
    private bool Word(StringBuilder to, bool selects)
    {
        string name = Name(selects);
        if (!name.EndsWith("url", StringComparison.OrdinalIgnoreCase) && !name.EndsWith("var", StringComparison.OrdinalIgnoreCase))
        {
            to.Append(name);
            return true;
        }
        int after = at;
        Skip();
        if (at >= css.Length || css[at] != '(')
        {
            to.Append(name);
            if (at > after)
            {
                Space(to);
            }
            return true;
        }
        if (name.EndsWith("var", StringComparison.OrdinalIgnoreCase))
        {
            // Svg.Skia puts a name's value in as text: apart, it is part of no word beside it.
            Space(to);
            to.Append("var");
            varies = true;
            return name.Length == 3;
        }
        at++;
        to.Append(Url(out bool reads));
        return reads && name.Length == 3;
    }

    /// <summary>What stands in <c>url(…)</c> once its bracket was read, past its end, as it is written again.</summary>
    private string Url(out bool reads)
    {
        reads = true;
        Skip(comments: false);
        string named;
        if (at < css.Length && css[at] is '"' or '\'')
        {
            reads = Quoted(out named);
            Skip(comments: false);
            while (at < css.Length && css[at] != ')')
            {
                reads = false;
                at++;
            }
        }
        else
        {
            StringBuilder written = new();
            while (at < css.Length && css[at] != ')')
            {
                if (css[at] == '\\')
                {
                    written.Append(Escaped());
                }
                else
                {
                    written.Append(css[at++]);
                }
            }
            named = written.ToString();
        }
        at++;
        return Address(named);
    }

    /// <summary>An address as it is written again: an element's of the document, or none, told of where it is elsewhere.</summary>
    private string Address(string named)
    {
        ReadOnlySpan<char> inner = named;
        // Svg.Skia takes a url() written in another's quotes for that one.
        while (true)
        {
            inner = inner.Trim().Trim("\"'").Trim();
            if (!inner.StartsWith("url(", StringComparison.OrdinalIgnoreCase))
            {
                break;
            }
            inner = inner[4..].TrimEnd(')');
        }
        if (inner is ['#', .. var id])
        {
            bool spaced = false;
            foreach (char c in id)
            {
                if (!(char.IsLetterOrDigit(c) || char.IsSurrogate(c) || "-_.:%+~=&!$|^/, ".Contains(c)))
                {
                    return Nothing;
                }
                spaced |= c is ' ' or ',';
            }
            return id.Length == 0 ? Nothing : spaced ? $"url(\"#{id}\")" : $"url(#{id})";
        }
        if (inner.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            embeds = true;
        }
        else if (!silent && !inner.StartsWith("var(", StringComparison.OrdinalIgnoreCase))
        {
            left(inner.ToString());
        }
        return Nothing;
    }

    /// <summary>A string's text, its escapes read, past its end; false for one a line's end cuts.</summary>
    private bool Quoted(out string text)
    {
        char quote = css[at++];
        StringBuilder read = new();
        bool reads = true;
        while (at < css.Length)
        {
            char c = css[at];
            if (c == quote)
            {
                at++;
                break;
            }
            if (c is '\n' or '\r' or '\f')
            {
                reads = false;
                break;
            }
            if (c != '\\')
            {
                read.Append(c);
                at++;
            }
            else if (at + 1 < css.Length && css[at + 1] is '\n' or '\r' or '\f')
            {
                at += css[at + 1] == '\r' && at + 2 < css.Length && css[at + 2] == '\n' ? 3 : 2;
            }
            else
            {
                read.Append(Escaped());
            }
        }
        text = read.ToString();
        return reads;
    }

    /// <summary>A name, its escapes read: what one gives that no name has is a line, so nothing is hidden by it. A selector's
    /// digit stays one that begins no number.</summary>
    private string Name(bool selects)
    {
        int start = at;
        while (at < css.Length && IsName(css[at]))
        {
            at++;
        }
        if (at >= css.Length || css[at] != '\\')
        {
            return css[start..at];
        }
        StringBuilder name = new(css, start, at - start, at - start + 16);
        while (at < css.Length)
        {
            if (IsName(css[at]))
            {
                name.Append(css[at++]);
            }
            else if (css[at] == '\\')
            {
                string one = Escaped();
                if (selects && one is [>= '0' and <= '9'])
                {
                    name.Append(@"\3").Append(one).Append(' ');
                }
                else
                {
                    foreach (char c in one)
                    {
                        name.Append(IsName(c) ? c : '_');
                    }
                }
            }
            else
            {
                break;
            }
        }
        return name.ToString();
    }

    /// <summary>What an escape stands for, past it.</summary>
    private string Escaped()
    {
        at++;
        int code = 0;
        int digits = 0;
        while (digits < 6 && at < css.Length && char.IsAsciiHexDigit(css[at]))
        {
            code = code * 16 + int.Parse(css.AsSpan(at, 1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
            digits++;
            at++;
        }
        if (digits == 0)
        {
            return at < css.Length ? css[at++].ToString() : string.Empty;
        }
        if (at < css.Length && css[at] is ' ' or '\t' or '\n' or '\r' or '\f')
        {
            at += css[at] == '\r' && at + 1 < css.Length && css[at + 1] == '\n' ? 2 : 1;
        }
        return code != 0 && Rune.IsValid(code) ? new Rune(code).ToString() : "\uFFFD";
    }

    /// <summary>Goes past spaces and comments, one never closed being the rest.</summary>
    private void Skip(bool comments = true)
    {
        while (at < css.Length)
        {
            if (IsSpace(css[at]))
            {
                at++;
            }
            else if (comments && Has("/*"))
            {
                cancel.ThrowIfCancellationRequested();
                int end = css.AsSpan(at + 2).IndexOf("*/");
                at = end < 0 ? css.Length : at + end + 4;
            }
            else
            {
                return;
            }
        }
    }

    private static void Space(StringBuilder to)
    {
        if (to.Length > 0 && to[^1] != ' ')
        {
            to.Append(' ');
        }
    }

    private bool Has(string next) => css.AsSpan(at).StartsWith(next, StringComparison.Ordinal);

    /// <summary>Whether a reader may take a character for a space, or see none.</summary>
    private static bool IsSpace(char c) => char.IsWhiteSpace(c) || char.IsControl(c) || char.GetUnicodeCategory(c) == UnicodeCategory.Format;

    private static bool IsName(char c) => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' || c >= 0x80 && !IsSpace(c);
}
