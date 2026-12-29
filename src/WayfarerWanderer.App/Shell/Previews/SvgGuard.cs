using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Passenger.Core;
using SkiaSharp;

namespace WayfarerWanderer.App.Shell.Previews;

/// <summary>An SVG's text made safe for Svg.Skia before it reads it: bounded (its length, its elements and how deep they
/// stand, how much its copies, patterns, masks and markers come to once drawn, and its pictures' sizes), and naming nothing
/// outside itself, so Svg.Skia opens no file and no connection. A picture file of the open folder it names, links
/// resolved, is read here and put in its text; what lies elsewhere, on the web or on the disk, is left out and named
/// (<see cref="LeftOut"/>). Read off the window's thread, on a stack its depth fits (<see cref="DeepText"/>).</summary>
internal sealed partial class SvgGuard
{
    /// <summary>The most characters an SVG has.</summary>
    internal const int MostText = 16 * 1024 * 1024;

    /// <summary>The most elements a document has, and draws with every copy counted.</summary>
    internal const int MostElements = 250_000;

    /// <summary>How deep elements are drawn inside one another, past what any drawing is made of: Svg.Skia recurses as deep as
    /// they go, and a stack that runs out ends the process.</summary>
    internal const int DeepestNesting = 256;

    /// <summary>The most bytes one picture named has, and all of a document's.</summary>
    private const int MostPicture = 32 * 1024 * 1024;

    /// <summary>The most pixels a document's pictures have, all of them.</summary>
    internal const long MostPixels = 100_000_000;

    /// <summary>How deep an SVG stands as a picture in another.</summary>
    private const int DeepestPicture = 3;

    private const string Svg = "http://www.w3.org/2000/svg";
    private const string XLink = "http://www.w3.org/1999/xlink";

    private readonly string? folder;
    private readonly string? open;
    private readonly CancellationToken cancel;
    private readonly List<string> outside = [];
    private readonly List<string> web = [];
    private readonly List<string> unread = [];
    private long bytes;
    private long pixels;

    /// <summary>A guard of the SVG at <paramref name="file"/>, whose pictures are files of <paramref name="root"/>, the open
    /// folder; none where either is null.</summary>
    public SvgGuard(string? file, string? root, CancellationToken cancel = default)
    {
        this.cancel = cancel;
        folder = file is null ? null : Path.GetDirectoryName(file);
        open = root is null ? null : PathNames.Canonical(root);
    }

    /// <summary>What the document names that it is drawn without, and why; null for nothing.</summary>
    public string? LeftOut
    {
        get
        {
            List<string> said = [];
            Add(outside, "outside the open folder");
            Add(web, "on the web");
            Add(unread, "no picture that could be read");
            return said.Count == 0 ? null : $"Not drawn: {string.Join("; ", said)}";

            void Add(List<string> names, string why)
            {
                if (names.Count > 0)
                {
                    said.Add($"{Plural.Listed([.. names.Take(5), .. names.Count > 5 ? [$"{names.Count - 5} more"] : Array.Empty<string>()])}, {why}");
                }
            }
        }
    }

    /// <summary>The document made safe, or why it is not drawn.</summary>
    public (XDocument? Document, string? Why) Read(string text)
    {
        try
        {
            return (Cleaned(text, folder, 0).Document, null);
        }
        catch (Refusal refusal)
        {
            return (null, refusal.Message);
        }
        catch (XmlException error)
        {
            return (null, $"The SVG's XML does not read: {error.Message}");
        }
    }

    private sealed class Refusal(string why) : Exception(why);

    private (XDocument Document, double Drawn) Cleaned(string text, string? folder, int inside)
    {
        if (text.Length > MostText)
        {
            throw new Refusal("The SVG is too large to draw");
        }
        Measure(text);
        XDocument document;
        using (XmlReader reader = Reader(text))
        {
            document = XDocument.Load(reader);
        }
        XElement root = document.Root!;
        // Its document type is read, for the names its own text gives; written again it would be read again by Svg.Skia.
        document.DocumentType?.Remove();
        foreach (XNode node in document.DescendantNodes().Where(n => n is XProcessingInstruction || n is XElement { Name.LocalName: "script" }).ToList())
        {
            node.Remove();
        }
        List<XElement> elements = [.. root.DescendantsAndSelf()];
        foreach (XElement element in elements)
        {
            // Every address is made whole here, so none is left to be read from another place.
            element.Attribute(XNamespace.Xml + "base")?.Remove();
            if (root.Name.NamespaceName.Length == 0 && element.Name.NamespaceName.Length == 0)
            {
                element.Name = XName.Get(element.Name.LocalName, Svg);
            }
        }
        Dictionary<XElement, double> pictures = [];
        foreach (XElement element in elements)
        {
            cancel.ThrowIfCancellationRequested();
            Resolve(element, folder, inside, pictures);
        }
        double drawn = new Weighing(root, elements, pictures).Drawn;
        if (drawn > MostElements)
        {
            throw new Refusal(string.Create(CultureInfo.InvariantCulture, $"The SVG draws too much: more than {MostElements:N0} elements once its copies are drawn"));
        }
        return (document, drawn);
    }

    private static XmlReader Reader(string text) => XmlReader.Create(new StringReader(text), new XmlReaderSettings
    {
        // The names a document type gives in the text itself are read (Illustrator's namespaces), up to a bound; what it
        // names elsewhere never is.
        DtdProcessing = DtdProcessing.Parse,
        XmlResolver = null,
        MaxCharactersFromEntities = 1024 * 1024,
    });

    /// <summary>Refuses a document that is no SVG, or has too many elements, or too deep ones.</summary>
    private static void Measure(string text)
    {
        using XmlReader reader = Reader(text);
        int count = 0;
        while (reader.Read())
        {
            if (reader.NodeType != XmlNodeType.Element)
            {
                continue;
            }
            if (count++ == 0 && reader.LocalName != "svg")
            {
                throw new Refusal($"The file's root is <{reader.LocalName}>, where an SVG's is <svg>");
            }
            if (reader.Depth > DeepestNesting)
            {
                throw new Refusal("The SVG is nested too deeply to draw");
            }
            if (count > MostElements)
            {
                throw new Refusal(string.Create(CultureInfo.InvariantCulture, $"The SVG has too many elements to draw: more than {MostElements:N0}"));
            }
        }
    }

    /// <summary>An element's addresses within the document left, a picture's put in its text, and any other's taken out.</summary>
    private void Resolve(XElement element, string? folder, int inside, Dictionary<XElement, double> pictures)
    {
        XAttribute[] addresses = [.. element.Attributes().Where(a => a.Name.LocalName == "href" && a.Name.NamespaceName is "" or XLink)];
        if (element.Name.LocalName is "image" or "feImage" && addresses is [var first, ..])
        {
            // SVG 2's href goes before XLink's, as Svg.Skia takes them.
            XAttribute taken = addresses.FirstOrDefault(a => a.Name.NamespaceName.Length == 0) ?? first;
            string named = taken.Value.Trim();
            if (!named.StartsWith('#'))
            {
                addresses.Remove();
                if (named.Length > 0 && Inlined(named, folder, inside) is { } picture)
                {
                    element.SetAttributeValue("href", picture.Address);
                    pictures[element] = picture.Drawn;
                }
            }
        }
        else if (element.Name.LocalName != "a")
        {
            foreach (XAttribute address in addresses.Where(a => !a.Value.TrimStart().StartsWith('#')))
            {
                LeaveOut(address.Value.Trim());
                address.Remove();
            }
        }
        // Svg.Skia refuses what a style names outside the document; here it is told.
        if (element.Name.LocalName == "style")
        {
            Styles(element.Value);
        }
        foreach (XAttribute attribute in element.Attributes().Where(a => a.Value.Contains('(')))
        {
            Styles(attribute.Value);
        }
    }

    private void Styles(string css)
    {
        foreach (Match match in OutsideUrl().Matches(Unescaped(css)))
        {
            LeaveOut(match.Groups["named"].Value.Trim());
        }
    }

    /// <summary>Notes an address the document is drawn without.</summary>
    private void LeaveOut(string named)
    {
        if (named.Length > 0 && !named.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            List<string> kind = Remote(named) ? web : outside;
            string shown = named.Length > 200 ? named[..200] + "…" : named;
            if (!kind.Contains(shown))
            {
                kind.Add(shown);
            }
        }
    }

    /// <summary>CSS with its escapes read (<c>\75rl(#a)</c> is <c>url(#a)</c>), as Svg.Skia's reader has it.</summary>
    private static string Unescaped(string css) => css.Contains('\\') ? Escape().Replace(css, match =>
        match.Groups["code"] is { Success: true, Value: var code }
            ? int.Parse(code, NumberStyles.HexNumber, CultureInfo.InvariantCulture) is var rune && Rune.IsValid(rune) ? new Rune(rune).ToString() : "\uFFFD"
            : match.Groups["one"].Value) : css;

    private static bool Remote(string named) => named.StartsWith("//", StringComparison.Ordinal)
        || Uri.TryCreate(named, UriKind.Absolute, out Uri? address) && !address.IsFile && named.Contains(':');

    /// <summary>A picture's address, named in a document of <paramref name="folder"/>, as the picture itself, with how much
    /// it draws; null for one left out.</summary>
    private (string Address, double Drawn)? Inlined(string named, string? folder, int inside)
    {
        byte[]? read;
        // What an SVG names is beside that SVG; one in a document's own text is beside nothing.
        string? beside = null;
        if (named.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            read = Data(named);
            named = "a picture in its text";
        }
        else if (Remote(named) || FileOf(named, folder) is not { } file)
        {
            LeaveOut(named);
            return null;
        }
        else
        {
            read = FileBytes(file);
            beside = Path.GetDirectoryName(file);
        }
        if (read is null || (bytes += read.Length) > MostPicture)
        {
            return Unread();
        }
        using (SKData data = SKData.CreateCopy(read))
        using (SKCodec? codec = SKCodec.Create(data))
        {
            if (codec is not null)
            {
                pixels += (long)codec.Info.Width * codec.Info.Height;
                return pixels > MostPixels ? Unread() : ($"data:{TypeOf(codec.EncodedFormat)};base64,{Convert.ToBase64String(read)}", 1);
            }
        }
        // An SVG in the SVG is held to all this one is.
        if (inside < DeepestPicture && read.AsSpan().IndexOf("<svg"u8) >= 0)
        {
            try
            {
                (XDocument document, double drawn) = Cleaned(Encoding.UTF8.GetString(read).TrimStart('\uFEFF'), beside, inside + 1);
                return ($"data:image/svg+xml;base64,{Convert.ToBase64String(Written(document))}", drawn);
            }
            catch (XmlException)
            {
            }
        }
        return Unread();

        (string, double)? Unread()
        {
            if (!unread.Contains(named))
            {
                unread.Add(named);
            }
            return null;
        }
    }

    private static string TypeOf(SKEncodedImageFormat format) => format switch
    {
        SKEncodedImageFormat.Jpeg => "image/jpeg",
        SKEncodedImageFormat.Gif => "image/gif",
        SKEncodedImageFormat.Webp => "image/webp",
        SKEncodedImageFormat.Bmp => "image/bmp",
        _ => "image/png",
    };

    private static byte[]? Data(string address)
    {
        int comma = address.IndexOf(',');
        if (comma < 0)
        {
            return null;
        }
        string payload = Uri.UnescapeDataString(address[(comma + 1)..]);
        if (!address.AsSpan(0, comma).EndsWith(";base64", StringComparison.OrdinalIgnoreCase))
        {
            return Encoding.UTF8.GetBytes(payload);
        }
        try
        {
            return Convert.FromBase64String(payload);
        }
        catch (FormatException)
        {
            return null;
        }
    }

    /// <summary>The file of the open folder an address names, its links resolved; null for one elsewhere.</summary>
    private string? FileOf(string named, string? folder)
    {
        if (open is null || folder is null)
        {
            return null;
        }
        try
        {
            string written = Uri.TryCreate(named, UriKind.Absolute, out Uri? whole) && whole.IsFile
                ? FoundPaths.OfFileAddress(whole) ?? string.Empty
                : Path.Join(folder, Uri.UnescapeDataString(named.Split('#', '?')[0]));
            if (written.Length == 0 || written.Contains('\0') || !PathNames.IsUnder(PathNames.Canonical(folder), open) && !PathNames.Same(PathNames.Canonical(folder), open))
            {
                return null;
            }
            string file = PathNames.Canonical(written);
            return PathNames.IsUnder(file, open) ? file : null;
        }
        catch (Exception error) when (error is ArgumentException or IOException or NotSupportedException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static byte[]? FileBytes(string file)
    {
        try
        {
            // One of no length may be a pipe, which holds its reader.
            if (new FileInfo(file) is not { Exists: true, Length: > 0 and <= MostPicture } there)
            {
                return null;
            }
            using Stream stream = PageAnswer.Opened(file);
            byte[] read = new byte[there.Length];
            int length = stream.ReadAtLeast(read, read.Length, throwOnEndOfStream: false);
            return length == read.Length ? read : read[..length];
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>A document's bytes, with no declaration.</summary>
    internal static byte[] Written(XDocument document)
    {
        using MemoryStream written = new();
        using (XmlWriter writer = XmlWriter.Create(written, new XmlWriterSettings { Encoding = new UTF8Encoding(false), OmitXmlDeclaration = true, CloseOutput = false }))
        {
            document.Save(writer);
        }
        return written.ToArray();
    }

    [GeneratedRegex("""(?:url\(\s*|@import\s+)(?<quote>["']?)(?<named>(?!url\()[^"')#][^"')]*)""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OutsideUrl();

    [GeneratedRegex("""url\(\s*["']?#(?<id>[^"')]+)""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex InsideUrl();

    [GeneratedRegex("""(?<selectors>[^{};]+)\{(?<rules>[^{}]*)\}""", RegexOptions.CultureInvariant)]
    private static partial Regex Rule();

    [GeneratedRegex("""\\(?:(?<code>[0-9a-fA-F]{1,6})\s?|(?<one>.))""", RegexOptions.CultureInvariant)]
    private static partial Regex Escape();

    [GeneratedRegex("""/\*.*?\*/""", RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex Comment();

    [GeneratedRegex("""(?<kind>[.#]?)(?<name>[\w-]+)""", RegexOptions.CultureInvariant)]
    private static partial Regex Named();

    /// <summary>How much a document draws once every copy is made: a <c>use</c> draws what it names, and a pattern, mask, clip,
    /// marker or filter is drawn for each shape it is given to, one given to a group to every shape inside. Counted no lower
    /// than it is, since each level of copies multiplies the one below, and a short text can ask for more than any machine
    /// draws.</summary>
    private sealed class Weighing
    {
        /// <summary>The elements drawn only where something names them.</summary>
        private static readonly HashSet<string> Named = new(StringComparer.Ordinal)
        {
            "defs", "symbol", "pattern", "mask", "clipPath", "marker", "filter", "linearGradient", "radialGradient", "style", "title", "desc", "metadata",
        };

        private static readonly string[] Handed = ["fill", "stroke", "marker", "marker-start", "marker-mid", "marker-end"];

        private readonly Dictionary<string, XElement> byId = new(StringComparer.Ordinal);
        private readonly Dictionary<XElement, (double Count, double Points)> weighed = [];
        private readonly HashSet<XElement> weighing = [];
        private readonly Dictionary<XElement, double> pictures;
        private readonly List<(string? Element, string? Id, string[] Classes, string Rules)> rules = [];

        public Weighing(XElement root, List<XElement> elements, Dictionary<XElement, double> pictures)
        {
            this.pictures = pictures;
            foreach (XElement element in elements)
            {
                if (element.Attribute("id")?.Value is { Length: > 0 } id)
                {
                    byId.TryAdd(id, element);
                }
                if (element.Name.LocalName == "style" && Unescaped(element.Value) is var css && css.Contains("url(", StringComparison.OrdinalIgnoreCase))
                {
                    AddRules(css);
                }
            }
            Drawn = Of(root).Count;
            // One nothing draws may still be read, through what it takes from another.
            foreach (XElement element in elements)
            {
                Of(element);
            }
        }

        public double Drawn { get; }

        /// <summary>The rules of a style that name an element of the document, each by what its selector's last part asks of
        /// the element: no fewer elements than it picks.</summary>
        private void AddRules(string css)
        {
            foreach (Match match in Rule().Matches(Comment().Replace(css, " ")))
            {
                if (!InsideUrl().IsMatch(match.Groups["rules"].Value))
                {
                    continue;
                }
                string selectors = match.Groups["selectors"].Value;
                if (selectors.AsSpan().IndexOfAny("[(\\") >= 0)
                {
                    rules.Add((null, null, [], match.Groups["rules"].Value));
                    continue;
                }
                foreach (string selector in selectors.Split(','))
                {
                    string last = selector.Trim().Split(' ', '>', '+', '~', '\n', '\r', '\t')[^1].Split(':')[0];
                    MatchCollection parts = SvgGuard.Named().Matches(last);
                    rules.Add((
                        parts.FirstOrDefault(p => p.Groups["kind"].Length == 0)?.Groups["name"].Value,
                        parts.FirstOrDefault(p => p.Groups["kind"].Value == "#")?.Groups["name"].Value,
                        [.. parts.Where(p => p.Groups["kind"].Value == ".").Select(p => p.Groups["name"].Value)],
                        match.Groups["rules"].Value));
                }
            }
            if (rules.Count > 10_000)
            {
                throw new Refusal("The SVG's styles have too many rules to draw");
            }
        }

        /// <summary>What an element draws with all inside it: how many elements, and how many points a marker may stand at.</summary>
        private (double Count, double Points) Of(XElement element)
        {
            if (weighed.TryGetValue(element, out (double, double) known))
            {
                return known;
            }
            if (!weighing.Add(element))
            {
                throw new Refusal($"The SVG's <{element.Name.LocalName}> draws itself");
            }
            // One drawn through another recurses as one inside another does.
            if (weighing.Count > 2 * DeepestNesting)
            {
                throw new Refusal("The SVG is nested too deeply to draw");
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
            // A gradient, pattern or filter takes what it does not say from the one it names, which may name another.
            if (name != "a" && Target((element.Attribute("href") ?? element.Attribute(XName.Get("href", XLink)))?.Value.Trim().TrimStart('#')) is { } used)
            {
                Add(Of(used));
            }
            double asked = 0;
            foreach ((string property, string id) in References(element))
            {
                if (Target(id) is not { } target)
                {
                    continue;
                }
                double each = Of(target).Count;
                if (target.Name.LocalName is "linearGradient" or "radialGradient")
                {
                    continue;
                }
                asked += each * (property.StartsWith("marker", StringComparison.Ordinal) ? points : Handed.Contains(property) ? count
                    // A name of the document's own, which any property inside may take.
                    : property.StartsWith("--", StringComparison.Ordinal) ? count + points : 1);
            }
            weighing.Remove(element);
            return weighed[element] = (count + asked, points);

            void Add((double Count, double Points) more)
            {
                count += more.Count;
                points += more.Points;
            }
        }

        private XElement? Target(string? id) => id is not null && byId.TryGetValue(id, out XElement? found) ? found : null;

        /// <summary>What an element's attributes, style and the document's rules name for it, each by its property.</summary>
        private IEnumerable<(string Property, string Id)> References(XElement element)
        {
            foreach (XAttribute attribute in element.Attributes())
            {
                if (attribute.Name.LocalName == "style")
                {
                    foreach ((string, string) one in Declared(Unescaped(attribute.Value)))
                    {
                        yield return one;
                    }
                }
                else if (InsideUrl().Match(Unescaped(attribute.Value)) is { Success: true } match)
                {
                    yield return (attribute.Name.LocalName, match.Groups["id"].Value.Trim());
                }
            }
            if (rules.Count == 0)
            {
                yield break;
            }
            string[] classes = element.Attribute("class")?.Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries) ?? [];
            foreach ((string? named, string? id, string[] asked, string declared) in rules)
            {
                if ((named is null || named == element.Name.LocalName) && (id is null || id == element.Attribute("id")?.Value) && asked.All(classes.Contains))
                {
                    foreach ((string, string) one in Declared(declared))
                    {
                        yield return one;
                    }
                }
            }
        }

        private static IEnumerable<(string Property, string Id)> Declared(string rules)
        {
            foreach (string declaration in rules.Split(';'))
            {
                if (InsideUrl().Match(declaration) is { Success: true } match)
                {
                    yield return (declaration.Split(':')[0].Trim().ToLowerInvariant(), match.Groups["id"].Value.Trim());
                }
            }
        }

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
}
