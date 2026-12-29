using System.Globalization;
using System.Text;
using System.Xml.Linq;
using Declaration = WayfarerWanderer.App.Shell.Previews.SvgCss.Declaration;

namespace WayfarerWanderer.App.Shell.Previews;

/// <summary>How much an SVG draws once every copy is made: a <c>use</c> draws what it names, and a pattern, mask, clip, marker
/// or filter is drawn for each shape it is given to, one given to a group to every shape inside. Counted no lower than it is,
/// since each level of copies multiplies the one below, and a short text can ask for more than any machine draws. Read of
/// the document as it is given to Svg.Skia, its CSS written again (<see cref="SvgCss"/>); a filter that asks for too much
/// is refused.</summary>
internal sealed class SvgWeight
{
    /// <summary>The most rules that name an element or size a filter's part.</summary>
    private const int MostRules = 10_000;

    /// <summary>The most parts one filter has, and has once each is worked out again for every part that takes it.</summary>
    internal const int MostParts = 100, MostPartsDrawn = 500;

    /// <summary>What one part of a filter counts for among the elements drawn, each being a picture of its own.</summary>
    private const int PartWeight = 25;

    /// <summary>The most a filter blurs or moves by, a shape grows by, a side of a matrix has, and noise is laid over itself;
    /// far past what drawings ask.</summary>
    internal const double MostReach = 2000, MostRadius = 100, MostOrder = 16, MostOctaves = 16;

    /// <summary>The most a filter's place reaches, in units and in times the shape's own size.</summary>
    internal const double MostPlace = 1 << 16, MostTimes = 100;

    /// <summary>The elements drawn only where something names them.</summary>
    private static readonly HashSet<string> Named = new(StringComparer.Ordinal)
    {
        "defs", "symbol", "pattern", "mask", "clipPath", "marker", "filter", "linearGradient", "radialGradient", "style", "title", "desc", "metadata",
    };

    /// <summary>What a name with no <c>url()</c> around it gives.</summary>
    private static readonly HashSet<string> Barely = new(StringComparer.Ordinal) { "mask", "clipPath", "filter", "marker" };

    private static readonly HashSet<string> Places = new(StringComparer.OrdinalIgnoreCase) { "x", "y", "width", "height" };

    private readonly Dictionary<string, List<XElement>> byId = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (double Count, double Points)> named = new(StringComparer.Ordinal);
    private readonly Dictionary<XElement, (double Count, double Points)> weighed = [];
    private readonly HashSet<XElement> weighing = [];
    private readonly Dictionary<XElement, double> pictures;
    private readonly Dictionary<XElement, List<Declaration>> styles;
    private readonly CancellationToken cancel;

    /// <summary>What the rules set that is weighed, by the one part of a selector an element is first asked for: its id
    /// (<c>#a</c>), a class (<c>.a</c>), its name, or nothing.</summary>
    private readonly Dictionary<string, List<Pick>> picks = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>What the document's own names (<c>--a</c>) say, wherever each is set.</summary>
    private readonly Dictionary<string, List<Value>> own = new(StringComparer.OrdinalIgnoreCase);

    private int picked;

    /// <param name="styles">What the elements' own styles set.</param>
    /// <param name="rules">The rules of the document's style sheets.</param>
    public SvgWeight(XElement root, List<XElement> elements, Dictionary<XElement, double> pictures, Dictionary<XElement, List<Declaration>> styles, List<SvgCss.Rule> rules, CancellationToken cancel)
    {
        (this.pictures, this.styles, this.cancel) = (pictures, styles, cancel);
        foreach (XElement element in elements)
        {
            if (element.Attribute("id")?.Value is { Length: > 0 } id)
            {
                (byId.TryGetValue(id, out List<XElement>? same) ? same : byId[id] = []).Add(element);
            }
        }
        foreach (Declaration one in styles.Values.SelectMany(s => s).Concat(rules.SelectMany(r => r.Declared)).Where(d => d.Property.StartsWith("--", StringComparison.Ordinal)))
        {
            Bounded(one.Value);
            (own.TryGetValue(one.Property, out List<Value>? said) ? said : own[one.Property] = []).Add(new Value(one.Property, one.Value));
        }
        foreach (string value in styles.Values.SelectMany(s => s).Concat(rules.SelectMany(r => r.Declared)).Where(d => d.Property == "filter").Select(d => d.Value)
            .Concat(elements.Select(e => e.Attribute("filter")?.Value).OfType<string>()))
        {
            HasFilter = true;
            Bounded(value);
            // A function whose name is one value and whose numbers another.
            if (value.Contains("var(", StringComparison.OrdinalIgnoreCase) && (Apart(value) || own.Values.Any(o => o.Any(v => v.Text.StartsWith('(')))))
            {
                throw Unread(value);
            }
        }
        foreach (SvgCss.Rule rule in rules)
        {
            cancel.ThrowIfCancellationRequested();
            List<Value> values = [.. rule.Declared.Select(d => new Value(d.Property, d.Value)).Where(v => v.Weighs)];
            if (values.Count > 0)
            {
                Add(rule.Selectors, values);
            }
        }
        foreach (XElement element in elements.Where(e => IsPart(e) || e.Name.LocalName == "filter"))
        {
            cancel.ThrowIfCancellationRequested();
            HasFilter = true;
            Bound(element);
        }
        Drawn = Of(root).Count;
        // One nothing draws may still be read, through what it takes from another.
        foreach (XElement element in elements)
        {
            Of(element);
        }
    }

    /// <summary>How many elements are drawn.</summary>
    public double Drawn { get; }

    /// <summary>Whether something is drawn through a filter, whose cost grows with its size on the screen.</summary>
    public bool HasFilter { get; private set; }

    private static bool IsPart(XElement element) => element.Name.LocalName.StartsWith("fe", StringComparison.Ordinal);

    /// <summary>What an element is asked for to be a rule's, no more than its selector's last part asks.</summary>
    private sealed record Pick(string? Element, string? Id, List<string> Classes, List<Value> Values)
    {
        public bool Takes(string name, string? id, string[] classes) =>
            (Element is null || name.Equals(Element, StringComparison.OrdinalIgnoreCase))
            && (Id is null || Id.Equals(id, StringComparison.OrdinalIgnoreCase))
            && Classes.All(c => classes.Contains(c, StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>A property's value, with the ids it names and the names of the document's own it takes.</summary>
    private sealed class Value
    {
        public Value(string property, string value)
        {
            (Property, Text) = (property, value);
            for (int at = value.IndexOf('#'); at >= 0; at = value.IndexOf('#', at + 1))
            {
                ReadOnlySpan<char> rest = value.AsSpan(at + 1);
                ReadOnlySpan<char> before = value.AsSpan(0, at).TrimEnd("\"' ");
                bool whole = before.EndsWith("url(", StringComparison.OrdinalIgnoreCase);
                int end = whole ? rest.IndexOfAny("\")") : rest.IndexOfAny(" \t\r\n,)\"'");
                Ids.Add(((end < 0 ? rest : rest[..end]).Trim().ToString(), whole));
                if (!whole && Ids.Count == 1 && end >= 0)
                {
                    // One an attribute gives with nothing around it is read to its end.
                    Ids.Add((rest.Trim("\"' )").ToString(), false));
                }
            }
            for (int at = value.IndexOf("var(", StringComparison.OrdinalIgnoreCase); at >= 0; at = value.IndexOf("var(", at + 4, StringComparison.OrdinalIgnoreCase))
            {
                ReadOnlySpan<char> rest = value.AsSpan(at + 4).TrimStart();
                int end = rest.IndexOfAny(" ,)");
                Takes.Add((end < 0 ? rest : rest[..end]).ToString());
            }
        }

        public string Property { get; }

        public string Text { get; }

        public List<(string Id, bool Whole)> Ids { get; } = [];

        public List<string> Takes { get; } = [];

        /// <summary>Whether it names an element, or may, or says how large a filter's part is.</summary>
        public bool Weighs => !Property.StartsWith("--", StringComparison.Ordinal)
            && (Ids.Count > 0 || Takes.Count > 0 || Places.Contains(Property) || Property.Equals("filter", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>A rule kept by what each of its selectors asks of an element itself: never less than it picks.</summary>
    private void Add(string selectors, List<Value> values)
    {
        foreach (string last in Lasts(selectors))
        {
            if (++picked > MostRules)
            {
                throw new SvgGuard.Refusal("The SVG's styles have too many rules to draw");
            }
            (string? element, string? id, List<string> classes) = (null, null, []);
            if (last.All(c => char.IsLetterOrDigit(c) || char.IsSurrogate(c) || c is '-' or '_' or '.' or '#' or '*'))
            {
                for (int at = 0; at < last.Length;)
                {
                    int end = last.AsSpan(at + 1).IndexOfAny('.', '#');
                    string part = end < 0 ? last[at..] : last[at..(at + 1 + end)];
                    at += part.Length;
                    switch (part[0])
                    {
                        case '#':
                            id = part[1..];
                            break;
                        case '.':
                            classes.Add(part[1..]);
                            break;
                        case not '*':
                            element = part;
                            break;
                    }
                }
            }
            string key = id is not null ? $"#{id}" : classes.Count > 0 ? $".{classes[0]}" : element ?? string.Empty;
            (picks.TryGetValue(key, out List<Pick>? same) ? same : picks[key] = []).Add(new Pick(element, id, classes, values));
        }
    }

    /// <summary>The last part of each selector, which the element itself answers, without what only narrows it
    /// (<c>[a]</c>, <c>:hover</c>).</summary>
    private static List<string> Lasts(string selectors)
    {
        List<string> lasts = [];
        StringBuilder last = new();
        (int depth, bool quoted, bool ended, bool narrows) = (0, false, false, false);
        foreach (char c in selectors)
        {
            if (quoted || c == '"')
            {
                quoted ^= c == '"';
            }
            else if (c is '(' or '[' or ')' or ']')
            {
                depth += c is '(' or '[' ? 1 : -1;
            }
            else if (depth > 0)
            {
                continue;
            }
            else if (c == ',')
            {
                lasts.Add(last.ToString());
                last.Clear();
                (ended, narrows) = (false, false);
            }
            else if (c is ' ' or '>' or '+' or '~')
            {
                ended = true;
            }
            else
            {
                if (ended)
                {
                    last.Clear();
                    (ended, narrows) = (false, false);
                }
                narrows |= c == ':';
                if (!narrows)
                {
                    last.Append(c);
                }
            }
        }
        lasts.Add(last.ToString());
        return lasts;
    }

    /// <summary>What an element draws with all inside it: how many elements, and how many points a marker may stand at.</summary>
    private (double Count, double Points) Of(XElement element)
    {
        if (weighed.TryGetValue(element, out (double, double) known))
        {
            return known;
        }
        cancel.ThrowIfCancellationRequested();
        if (!weighing.Add(element))
        {
            throw new SvgGuard.Refusal($"The SVG's <{element.Name.LocalName}> draws itself");
        }
        // One drawn through another recurses as one inside another does.
        if (weighing.Count > 2 * SvgGuard.DeepestNesting)
        {
            throw new SvgGuard.Refusal("The SVG is nested too deeply to draw");
        }
        string name = element.Name.LocalName;
        double count = pictures.GetValueOrDefault(element, 1);
        double points = name switch
        {
            "path" => Numbers(element.Attribute("d")?.Value) + 1,
            "polyline" or "polygon" => Numbers(element.Attribute("points")?.Value) + 1,
            "line" => 2,
            _ => 0,
        };
        foreach (XElement child in element.Elements().Where(c => !Named.Contains(c.Name.LocalName)))
        {
            Add(Of(child));
        }
        if (name == "filter")
        {
            count += Parts(element);
        }
        // A gradient, pattern or filter takes what it does not say from the one it names, which may name another.
        if (name != "a" && SvgGuard.AddressOf(element) is { } address)
        {
            Add(OfNamed(address.Value.Trim().TrimStart('#'), _ => true));
        }
        double asked = 0;
        foreach (Value value in ValuesOf(element))
        {
            foreach ((string id, bool whole) in value.Takes.Count == 0 ? value.Ids : IdsOf(value))
            {
                // A gradient given is a colour; it is weighed, for what it names in its turn.
                double each = OfNamed(id, target => (whole || !Coloured(value.Property) && Barely.Contains(target.Name.LocalName)) && target.Name.LocalName is not ("linearGradient" or "radialGradient"), whole).Count;
                asked += each == 0 ? 0 : each * (value.Property switch
                {
                    "marker" or "marker-start" or "marker-mid" or "marker-end" => points,
                    "fill" or "stroke" => count,
                    "mask" or "clip-path" or "filter" => 1,
                    _ => count + points,
                });
            }
        }
        weighing.Remove(element);
        return weighed[element] = (count + asked, points);

        void Add((double Count, double Points) more)
        {
            count += more.Count;
            points += more.Points;
        }
    }

    /// <summary>Whether a property's <c>#a</c> is a colour.</summary>
    private static bool Coloured(string property) => property is "fill" or "stroke" || property.EndsWith("color", StringComparison.Ordinal);

    /// <summary>What an id draws, every element that bears it counted: which of them is meant is Svg.Skia's to say.</summary>
    /// <param name="visits">Whether one not counted is weighed all the same.</param>
    private (double Count, double Points) OfNamed(string id, Func<XElement, bool> counts, bool visits = true)
    {
        (double count, double points) = (0, 0);
        string plain = id.Contains('%') ? Uri.UnescapeDataString(id) : id;
        foreach (string one in plain == id ? [id] : (string[])[id, plain])
        {
            if (!byId.TryGetValue(one, out List<XElement>? bearers))
            {
                continue;
            }
            // An id many bear is summed once: all are of one kind, or counted as if they were.
            if (bearers.Count > 1 && named.TryGetValue(one, out (double Count, double Points) sum))
            {
                (count, points) = (count + sum.Count, points + sum.Points);
                continue;
            }
            (double each, double at) = (0, 0);
            foreach (XElement bearer in bearers)
            {
                bool counted = bearers.Count > 1 || counts(bearer);
                if (counted || visits)
                {
                    (double Count, double Points) more = Of(bearer);
                    (each, at) = counted ? (each + more.Count, at + more.Points) : (each, at);
                }
            }
            if (bearers.Count > 1)
            {
                named[one] = (each, at);
            }
            (count, points) = (count + each, points + at);
        }
        return (count, points);
    }

    /// <summary>What an element's attributes, its style and the document's rules set on it that is weighed.</summary>
    private IEnumerable<Value> ValuesOf(XElement element)
    {
        foreach (XAttribute attribute in element.Attributes())
        {
            if (attribute.Name.LocalName is not ("style" or "href" or "id" or "class" or "d" or "points") && (attribute.Value.Contains('#') || attribute.Value.Contains("var(", StringComparison.OrdinalIgnoreCase)))
            {
                yield return new Value(attribute.Name.LocalName.ToLowerInvariant(), attribute.Value);
            }
        }
        foreach (Value value in Set(element))
        {
            yield return value;
        }
    }

    /// <summary>What an element's style and the document's rules set on it that is weighed.</summary>
    private IEnumerable<Value> Set(XElement element)
    {
        if (styles.TryGetValue(element, out List<Declaration>? declared))
        {
            foreach (Value value in declared.Select(d => new Value(d.Property, d.Value)).Where(v => v.Weighs))
            {
                yield return value;
            }
        }
        if (picks.Count == 0)
        {
            yield break;
        }
        string name = element.Name.LocalName;
        string? id = element.Attribute("id")?.Value.Trim();
        string[] classes = element.Attribute("class")?.Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries) ?? [];
        foreach (string key in (IEnumerable<string>)[string.Empty, name, $"#{id}", .. classes.Distinct(StringComparer.OrdinalIgnoreCase).Select(c => $".{c}")])
        {
            foreach (Pick pick in picks.GetValueOrDefault(key) ?? [])
            {
                cancel.ThrowIfCancellationRequested();
                if (pick.Takes(name, id, classes))
                {
                    foreach (Value value in pick.Values)
                    {
                        yield return value;
                    }
                }
            }
        }
    }

    /// <summary>The ids a value names, with those of the names it takes, however far those take others.</summary>
    private List<(string Id, bool Whole)> IdsOf(Value value)
    {
        List<(string, bool)> ids = [.. value.Ids];
        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
        Stack<string> left = new(value.Takes);
        while (left.TryPop(out string? name))
        {
            cancel.ThrowIfCancellationRequested();
            // One that is itself worked out may be any.
            foreach (string one in name.StartsWith("--", StringComparison.Ordinal) ? [name] : own.Keys.ToArray())
            {
                if (seen.Add(one))
                {
                    foreach (Value said in own.GetValueOrDefault(one) ?? [])
                    {
                        ids.AddRange(said.Ids);
                        said.Takes.ForEach(left.Push);
                    }
                }
            }
        }
        return ids;
    }

    /// <summary>What a filter's parts count for, each worked out again for every part that takes it.</summary>
    private double Parts(XElement filter)
    {
        List<XElement> parts = [.. filter.Elements().Where(IsPart)];
        if (parts.Count > MostParts)
        {
            throw TooMuch();
        }
        Dictionary<string, (double Parts, double Weight)> results = new(StringComparer.Ordinal);
        (double Parts, double Weight) last = (0, 0);
        (double Parts, double Weight) most = (0, 0);
        foreach (XElement part in parts)
        {
            string?[] taken = part.Name.LocalName == "feMerge" ? [.. part.Elements().Select(n => n.Attribute("in")?.Value)]
                : part.Name.LocalName is "feBlend" or "feComposite" or "feDisplacementMap" ? [part.Attribute("in")?.Value, part.Attribute("in2")?.Value]
                : [part.Attribute("in")?.Value];
            (double Parts, double Weight) all = (Math.Max(1, taken.Length - 1), PartWeight + Of(part).Count);
            foreach (string? from in taken)
            {
                (double Parts, double Weight) one = from is not null && results.TryGetValue(from.Trim(), out (double, double) found) ? found
                    : from?.Trim() is "SourceGraphic" or "SourceAlpha" or "BackgroundImage" or "BackgroundAlpha" or "FillPaint" or "StrokePaint" ? default : last;
                all = (all.Parts + one.Parts, all.Weight + one.Weight);
            }
            if (part.Attribute("result")?.Value.Trim() is { Length: > 0 } result)
            {
                results[result] = all;
            }
            last = all;
            most = (Math.Max(most.Parts, all.Parts), Math.Max(most.Weight, all.Weight));
        }
        return most.Parts > MostPartsDrawn ? throw TooMuch() : most.Weight;

        static SvgGuard.Refusal TooMuch() => new("The SVG's <filter> has too many parts to draw");
    }

    /// <summary>Refuses a filter, or a part of one, that asks for more than is drawn in a frame's time.</summary>
    private void Bound(XElement element)
    {
        XElement filter = element;
        while (filter.Name.LocalName != "filter" && filter.Parent is { } outer)
        {
            filter = outer;
        }
        // Said in times the shape's own size, or in units.
        bool times = Units(filter, "primitiveUnits") == "objectBoundingBox";
        bool placed = element == filter ? Units(filter, "filterUnits") != "userSpaceOnUse" : times;
        foreach (XAttribute attribute in element.Attributes())
        {
            string name = attribute.Name.LocalName.ToLowerInvariant();
            double most = name switch
            {
                "stddeviation" => times ? 2 : MostReach,
                "scale" => times ? 10 : MostReach,
                "radius" => times ? 0.1 : MostRadius,
                "order" => MostOrder,
                "numoctaves" => MostOctaves,
                _ => 0,
            };
            if (most > 0)
            {
                Bound(element, attribute.Name.LocalName, attribute.Value, most);
            }
            else if (name == "kernelmatrix" && Numbers(attribute.Value) > 2 * MostOrder * MostOrder)
            {
                throw TooMuch(element, attribute.Name.LocalName, "its numbers", MostOrder * MostOrder);
            }
            else if (Places.Contains(name) && !element.Name.LocalName.EndsWith("Light", StringComparison.Ordinal))
            {
                Bound(element, name, attribute.Value, placed ? MostTimes : MostPlace);
            }
        }
        foreach (Value value in Set(element).Where(v => Places.Contains(v.Property)))
        {
            Bound(element, value.Property, value.Text, placed ? MostTimes : MostPlace);
        }
    }

    /// <summary>The units a filter's numbers are in, by itself or by the filter it takes them from; null where it says
    /// none.</summary>
    private string? Units(XElement filter, string attribute)
    {
        for (int i = 0; i < SvgGuard.DeepestNesting; i++)
        {
            if (filter.Attribute(attribute)?.Value.Trim() is { } said)
            {
                return said;
            }
            if (SvgGuard.AddressOf(filter)?.Value.Trim().TrimStart('#') is not { } id || !byId.TryGetValue(id, out List<XElement>? taken))
            {
                return null;
            }
            filter = taken[0];
        }
        return null;
    }

    private static void Bound(XElement element, string attribute, string written, double most)
    {
        foreach (string number in written.Split([' ', ',', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            bool share = number.EndsWith('%');
            ReadOnlySpan<char> digits = share ? number.AsSpan(0, number.Length - 1) : number.EndsWith("px", StringComparison.OrdinalIgnoreCase) ? number.AsSpan(0, number.Length - 2) : number;
            if (!double.TryParse(digits, NumberStyles.Float, CultureInfo.InvariantCulture, out double read))
            {
                throw new SvgGuard.Refusal($"The SVG's <{element.Name.LocalName}> has a {attribute} that does not read: {Shown(written)}");
            }
            // A share of the drawing's or the shape's size, as a time of the shape's own is.
            if (!(Math.Abs(share ? read / 100 : read) <= (share ? Math.Min(most, MostTimes) : most)))
            {
                throw TooMuch(element, attribute, Shown(written), most);
            }
        }
    }

    /// <summary>Whether a bracket opens right after another closed, no name before it.</summary>
    private static bool Apart(string value)
    {
        char last = ' ';
        foreach (char c in value.Where(c => c != ' '))
        {
            if (c == '(' && last == ')')
            {
                return true;
            }
            last = c;
        }
        return false;
    }

    private static SvgGuard.Refusal Unread(string written) => new($"The SVG has a filter that asks for too much, or does not read: {Shown(written)}");

    /// <summary>Refuses a filter CSS gives by itself (<c>blur(9px)</c>) that reaches too far or does not read.</summary>
    private static void Bounded(string value)
    {
        foreach (string function in (string[])["blur", "drop-shadow"])
        {
            for (int at = value.IndexOf(function, StringComparison.OrdinalIgnoreCase); at >= 0; at = value.IndexOf(function, at + function.Length, StringComparison.OrdinalIgnoreCase))
            {
                ReadOnlySpan<char> rest = value.AsSpan(at + function.Length).TrimStart();
                if (rest is not ['(', .. var inside])
                {
                    continue;
                }
                int depth = 0;
                int end = 0;
                for (; end < inside.Length && (depth > 0 || inside[end] != ')'); end++)
                {
                    depth += inside[end] switch { '(' => 1, ')' => -1, _ => 0 };
                }
                Lengths(inside[..end].ToString());
            }
        }

        static void Lengths(string written)
        {
            int depth = 0;
            foreach (string part in written.Replace("(", " ( ", StringComparison.Ordinal).Replace(")", " ) ", StringComparison.Ordinal).Split([' ', ',', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
            {
                depth += part switch { "(" => 1, ")" => -1, _ => 0 };
                bool colour = part.StartsWith("rgb", StringComparison.OrdinalIgnoreCase) || part.StartsWith("hsl", StringComparison.OrdinalIgnoreCase) || part.StartsWith('#');
                if (depth == 0 && !colour && (part[0] is '-' or '+' or '.' || char.IsAsciiDigit(part[0])))
                {
                    ReadOnlySpan<char> digits = part.EndsWith("px", StringComparison.OrdinalIgnoreCase) ? part.AsSpan(0, part.Length - 2) : part;
                    if (!double.TryParse(digits, NumberStyles.Float, CultureInfo.InvariantCulture, out double read) || !(Math.Abs(read) <= MostReach))
                    {
                        throw Unread(written);
                    }
                }
                else if (part.Equals("var", StringComparison.OrdinalIgnoreCase) || part.Equals("calc", StringComparison.OrdinalIgnoreCase))
                {
                    throw Unread(written);
                }
            }
        }
    }

    private static SvgGuard.Refusal TooMuch(XElement element, string attribute, string written, double most) =>
        new(string.Create(CultureInfo.InvariantCulture, $"The SVG's <{element.Name.LocalName}> asks for too much to draw: {attribute} {written}, where {most:0.##} is the most"));

    private static string Shown(string written) => written.Length > 40 ? written[..40] + "…" : written;

    /// <summary>No fewer than the points a path's or a line's numbers make: a number for each run of digits.</summary>
    private static double Numbers(string? written)
    {
        int numbers = 0;
        bool within = false;
        foreach (char c in written ?? string.Empty)
        {
            bool digit = char.IsAsciiDigit(c);
            numbers += digit && !within ? 1 : 0;
            within = digit;
        }
        return numbers;
    }
}
