using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Passenger.Core;
using SkiaSharp;

namespace WayfarerWanderer.App.Shell.Previews;

/// <summary>An SVG's text made safe for Svg.Skia before it reads it: bounded (its length, its elements and how deep they
/// stand, how much its copies, patterns, masks and markers come to once drawn, and its pictures' sizes), and naming nothing
/// outside itself, so Svg.Skia opens no file and no connection. Its CSS is written again in one plain form
/// (<see cref="SvgCss"/>), and what it draws is weighed (<see cref="SvgWeight"/>). A picture file of the open folder it names, links
/// resolved, is read here and put in its text; what lies elsewhere, on the web or on the disk, is left out and named
/// (<see cref="LeftOut"/>). Read off the window's thread, on a stack its depth fits (<see cref="DeepText"/>).</summary>
internal sealed class SvgGuard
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
    private readonly SvgCss css;
    private long bytes;
    private long pixels;

    /// <summary>Whether a font in the document's own text was taken out.</summary>
    private bool hadFont;

    /// <summary>Whether something is drawn through a filter, whose cost grows with its size on the screen.</summary>
    public bool HasFilter { get; private set; }

    /// <summary>A guard of the SVG at <paramref name="file"/>, whose pictures are files of <paramref name="root"/>, the open
    /// folder; none where either is null.</summary>
    public SvgGuard(string? file, string? root, CancellationToken cancel = default)
    {
        this.cancel = cancel;
        css = new SvgCss(LeaveOut, cancel);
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
            if (hadFont)
            {
                said.Add("a font in its text, the system's taken instead");
            }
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

    /// <summary>Why a document is not drawn, thrown to its reader.</summary>
    internal sealed class Refusal(string why) : Exception(why);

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
        // A still picture has no movement, which would set again what is weighed here.
        foreach (XNode node in document.DescendantNodes().Where(n => n is XProcessingInstruction or XComment
            || n is XElement { Name.LocalName: "script" or "set" or "animate" or "animateColor" or "animateMotion" or "animateTransform" }).ToList())
        {
            node.Remove();
        }
        List<XElement> elements = [.. root.DescendantsAndSelf()];
        foreach (XElement element in elements)
        {
            // Every address is made whole here, so none is left to be read from another place.
            element.Attributes().Where(a => a.Name.NamespaceName is Svg or XLink || a.Name.Namespace == XNamespace.Xml)
                .Where(a => a.Name.LocalName is not ("space" or "lang" or "href") || a.Name.LocalName == "href" && a.Name.NamespaceName != XLink).Remove();
            if (root.Name.NamespaceName.Length == 0 && element.Name.NamespaceName.Length == 0)
            {
                element.Name = XName.Get(element.Name.LocalName, Svg);
            }
        }
        Dictionary<XElement, double> pictures = [];
        Dictionary<XElement, List<SvgCss.Declaration>> styles = [];
        List<SvgCss.Rule> rules = [];
        foreach (XElement element in elements)
        {
            cancel.ThrowIfCancellationRequested();
            Resolve(element, folder, inside, pictures);
            Style(element, styles, rules);
        }
        SvgWeight weight = new(root, elements, pictures, styles, rules, cancel);
        HasFilter |= weight.HasFilter;
        double drawn = weight.Drawn;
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

    /// <summary>The address an element takes something from: SVG 2's href goes before XLink's, as Svg.Skia takes
    /// them.</summary>
    internal static XAttribute? AddressOf(XElement element) => element.Attribute("href") ?? element.Attribute(XName.Get("href", XLink));

    /// <summary>An element's address within the document left, a picture's put in its text, and any other taken out: one alone
    /// is left, so Svg.Skia takes none that was not looked at.</summary>
    private void Resolve(XElement element, string? folder, int inside, Dictionary<XElement, double> pictures)
    {
        if (AddressOf(element) is not { } taken || element.Name.LocalName == "a")
        {
            return;
        }
        string named = taken.Value.Trim();
        element.Attributes().Where(a => a != taken && a.Name.LocalName == "href" && a.Name.NamespaceName is "" or XLink).Remove();
        if (named.StartsWith('#') && named.IndexOf('#', 1) < 0)
        {
            taken.Value = named;
            return;
        }
        taken.Remove();
        if (element.Name.LocalName is not ("image" or "feImage"))
        {
            LeaveOut(named);
        }
        else if (named.Length > 0 && Inlined(named, folder, inside) is { } picture)
        {
            element.SetAttributeValue("href", picture.Address);
            pictures[element] = picture.Drawn;
        }
    }

    /// <summary>An element's CSS written again: its style sheet, its style, and each attribute CSS has too.</summary>
    private void Style(XElement element, Dictionary<XElement, List<SvgCss.Declaration>> styles, List<SvgCss.Rule> rules)
    {
        if (element.Name.LocalName == "style")
        {
            string sheet = css.Sheet(element.Value, rules);
            element.RemoveNodes();
            element.Add(new XText(sheet));
        }
        else if (element.Name.LocalName is not ("text" or "tspan" or "textPath")
            && string.Concat(element.Nodes().OfType<XText>().Select(t => t.Value)).Contains("@font-face", StringComparison.OrdinalIgnoreCase))
        {
            // Svg.Skia looks for fonts in the text of any element it does not know.
            element.Nodes().OfType<XText>().Remove();
        }
        foreach (XAttribute attribute in element.Attributes().Where(a => a.Name.NamespaceName.Length == 0).ToList())
        {
            string name = attribute.Name.LocalName;
            if (name == "id")
            {
                attribute.Value = attribute.Value.Trim();
            }
            if (name == "style")
            {
                List<SvgCss.Declaration> declared = [];
                attribute.Value = css.Style(attribute.Value, declared);
                styles[element] = declared;
            }
            else if (SvgCss.IsProperty(name))
            {
                if (SvgCss.Asks(attribute.Value))
                {
                    if (css.Value(attribute.Value) is { } value)
                    {
                        attribute.Value = value;
                    }
                    else
                    {
                        attribute.Remove();
                    }
                }
            }
            else if (attribute.Value.Contains("var(", StringComparison.OrdinalIgnoreCase) || name is not ("id" or "class" or "href") && SvgCss.Asks(attribute.Value))
            {
                // Svg.Skia puts a name's value into any attribute; none but these is one CSS sets.
                attribute.Remove();
            }
        }
        hadFont |= css.HadFont;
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
        // A colon on Windows names a file's other stream.
        string below = Uri.UnescapeDataString(named.Split('#', '?')[0]);
        string? written = Uri.TryCreate(named, UriKind.Absolute, out Uri? whole) && whole.IsFile
            ? FoundPaths.OfFileAddress(whole) is { } local && !(OperatingSystem.IsWindows() && local.IndexOf(':', 2) >= 0) ? local : null
            : OperatingSystem.IsWindows() && below.Contains(':') ? null : Path.Join(folder, below);
        return written is not null && InsidePaths.Resolved(folder, open) is { } from && PathNames.Within(from, open)
            && InsidePaths.Resolved(written, open) is { } file && PathNames.IsUnder(file, open) ? file : null;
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
}
