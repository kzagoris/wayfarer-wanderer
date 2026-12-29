using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Media;

namespace WayfarerWanderer.App.Shell.Previews;

/// <summary>An SVG of a theme's icon drawn by Wayfarer itself: icons are read on the window's thread as they are first
/// drawn, so theirs is a reader whose work is bounded whatever the document says (<see cref="MostDrawn"/>), where an SVG
/// file's preview is drawn by Svg.Skia off that thread (<see cref="SvgPicture"/>). It is read (<see cref="Read"/>, no DTD
/// and nothing the document names fetched), then
/// drawn on the window's thread as a picture of its own size (<see cref="Draw"/>), which an Image stretches sharp at every
/// size. It draws paths, rectangles, circles, ellipses, lines, polylines and polygons, groups and <c>use</c> of the
/// document's own elements, with their transforms, fills and strokes (colours, opacity, linear and radial gradients), in
/// the view box's place; what it leaves out (text, images, filters, masks, patterns, CSS rules) it names
/// (<see cref="LeftOut"/>).</summary>
public sealed partial class SvgDrawing
{
    private const string Namespace = "http://www.w3.org/2000/svg";
    private const string XLink = "http://www.w3.org/1999/xlink";

    /// <summary>The elements it draws nothing of, but names as left out.</summary>
    private static readonly HashSet<string> Unread = new(StringComparer.Ordinal)
    {
        "text", "image", "filter", "mask", "pattern", "foreignObject", "marker", "style", "script", "textPath", "switch",
    };

    private readonly XElement root;
    private readonly Dictionary<string, XElement> byId = new(StringComparer.Ordinal);
    private readonly SortedSet<string> leftOut = new(StringComparer.Ordinal);

    /// <summary>The most elements a picture draws, its <c>use</c>s' copies counted each time: past it the rest is left out,
    /// so a document of nested <c>use</c>s cannot hold the window's thread or its memory.</summary>
    public const int MostDrawn = 20_000;

    /// <summary>The elements the picture being drawn may still draw.</summary>
    private int budget;

    private SvgDrawing(XElement root)
    {
        this.root = root;
        foreach (XElement element in root.DescendantsAndSelf())
        {
            if (element.Attribute("id")?.Value is { Length: > 0 } id)
            {
                byId.TryAdd(id, element);
            }
        }
        (Width, Height, ViewBox) = Sized(root);
    }

    /// <summary>The picture's width, in the document's own units.</summary>
    public double Width { get; }

    /// <summary>The picture's height, in the document's own units.</summary>
    public double Height { get; }

    /// <summary>The part of the document's plane the picture shows.</summary>
    public Rect ViewBox { get; }

    /// <summary>What it drew nothing of, by element, in order: names for the line over the picture.</summary>
    public IReadOnlyCollection<string> LeftOut => leftOut;

    /// <summary>The document read, or why it draws nothing: not XML, or not an SVG document.</summary>
    public static (SvgDrawing? Picture, string? Why) Read(string text)
    {
        try
        {
            XmlReaderSettings settings = new() { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null, MaxCharactersFromEntities = 1024 };
            using XmlReader reader = XmlReader.Create(new StringReader(text), settings);
            XDocument document = XDocument.Load(reader);
            if (document.Root is not { } svg || svg.Name.LocalName != "svg")
            {
                return (null, "The file is not an SVG document: its root element is not svg");
            }
            return (new SvgDrawing(svg), null);
        }
        catch (XmlException error)
        {
            return (null, $"The picture cannot be drawn: {error.Message}");
        }
    }

    /// <summary>The picture as a drawing of its size, its view box mapped into it: on the window's thread.</summary>
    public DrawingGroup Draw()
    {
        leftOut.Clear();
        DrawingGroup picture = new() { ClipGeometry = new RectangleGeometry(new Rect(0, 0, Width, Height)) };
        // The picture's whole size, so an Image lays it out at its size whatever it draws.
        picture.Children.Add(new GeometryDrawing { Brush = Brushes.Transparent, Geometry = new RectangleGeometry(new Rect(0, 0, Width, Height)) });
        DrawingGroup content = new();
        if (ViewBox.Width > 0 && ViewBox.Height > 0)
        {
            double scale = Math.Min(Width / ViewBox.Width, Height / ViewBox.Height);
            double x = (Width - ViewBox.Width * scale) / 2, y = (Height - ViewBox.Height * scale) / 2;
            content.Transform = new MatrixTransform(Matrix.CreateTranslation(-ViewBox.X, -ViewBox.Y) * Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(x, y));
        }
        budget = MostDrawn;
        // The root's own fill and stroke are its children's, as any group's are.
        DrawChildren(root, content, Style.Initial.With(root), 0);
        picture.Children.Add(content);
        return picture;
    }

    private void DrawChildren(XElement parent, DrawingGroup into, Style style, int depth)
    {
        foreach (XElement child in parent.Elements())
        {
            DrawElement(child, into, style, depth);
        }
    }

    private void DrawElement(XElement element, DrawingGroup into, Style inherited, int depth)
    {
        if (depth > 64 || (element.Name.NamespaceName.Length > 0 && element.Name.NamespaceName != Namespace))
        {
            return;
        }
        if (--budget < 0)
        {
            leftOut.Add(string.Create(CultureInfo.InvariantCulture, $"elements past {MostDrawn:N0}"));
            return;
        }
        string name = element.Name.LocalName;
        if (Unread.Contains(name))
        {
            leftOut.Add(name);
            return;
        }
        if (name is "defs" or "title" or "desc" or "metadata" or "linearGradient" or "radialGradient" or "clipPath" or "symbol")
        {
            return;
        }
        Style style = inherited.With(element);
        if (style.Hidden)
        {
            return;
        }
        Matrix? transform = Transform(element.Attribute("transform")?.Value);
        DrawingGroup group = new();
        if (transform is { } matrix)
        {
            group.Transform = new MatrixTransform(matrix);
        }
        if (Attribute(element, "opacity") is { } opacity && Number(opacity) is { } shown)
        {
            group.Opacity = Math.Clamp(shown, 0, 1);
        }
        switch (name)
        {
            case "svg" or "g" or "a":
                DrawChildren(element, group, style, depth + 1);
                break;
            case "use":
                if (Href(element) is { } id && byId.TryGetValue(id, out XElement? used) && !used.AncestorsAndSelf().Contains(element))
                {
                    double x = Length(element, "x") ?? 0, y = Length(element, "y") ?? 0;
                    DrawingGroup placed = new() { Transform = new MatrixTransform(Matrix.CreateTranslation(x, y)) };
                    if (used.Name.LocalName == "symbol")
                    {
                        DrawChildren(used, placed, style.With(used), depth + 1);
                    }
                    else
                    {
                        DrawElement(used, placed, style, depth + 1);
                    }
                    group.Children.Add(placed);
                }
                break;
            default:
                if (Shape(element, name) is not { } shape)
                {
                    return;
                }
                if (shape is not LineGeometry && name != "polyline" && style.Fill(this, shape.Bounds) is { } fill)
                {
                    group.Children.Add(new GeometryDrawing { Geometry = shape, Brush = fill });
                }
                if (style.Stroke(this, shape.Bounds) is { } stroke && style.StrokeWidth > 0)
                {
                    group.Children.Add(new GeometryDrawing
                    {
                        Geometry = shape,
                        Pen = new Pen(stroke, style.StrokeWidth) { LineCap = style.LineCap, LineJoin = style.LineJoin, MiterLimit = 4 },
                    });
                }
                break;
        }
        if (group.Children.Count > 0)
        {
            into.Children.Add(group);
        }
    }

    /// <summary>A shape element's geometry, null for one that draws nothing.</summary>
    private static Geometry? Shape(XElement element, string name)
    {
        try
        {
            switch (name)
            {
                case "path":
                    if (Attribute(element, "d") is not { Length: > 0 } d)
                    {
                        return null;
                    }
                    return Geometry.Parse((Attribute(element, "fill-rule") is "evenodd" ? "F0 " : "F1 ") + d);
                case "rect":
                    double width = Length(element, "width") ?? 0, height = Length(element, "height") ?? 0;
                    if (width <= 0 || height <= 0)
                    {
                        return null;
                    }
                    double? rx = Length(element, "rx"), ry = Length(element, "ry");
                    return new RectangleGeometry(new Rect(Length(element, "x") ?? 0, Length(element, "y") ?? 0, width, height))
                    {
                        RadiusX = Math.Min(rx ?? ry ?? 0, width / 2),
                        RadiusY = Math.Min(ry ?? rx ?? 0, height / 2),
                    };
                case "circle":
                    double r = Length(element, "r") ?? 0;
                    return r <= 0 ? null : new EllipseGeometry { Center = new Point(Length(element, "cx") ?? 0, Length(element, "cy") ?? 0), RadiusX = r, RadiusY = r };
                case "ellipse":
                    double erx = Length(element, "rx") ?? 0, ery = Length(element, "ry") ?? 0;
                    return erx <= 0 || ery <= 0 ? null : new EllipseGeometry { Center = new Point(Length(element, "cx") ?? 0, Length(element, "cy") ?? 0), RadiusX = erx, RadiusY = ery };
                case "line":
                    return new LineGeometry(new Point(Length(element, "x1") ?? 0, Length(element, "y1") ?? 0), new Point(Length(element, "x2") ?? 0, Length(element, "y2") ?? 0));
                case "polyline" or "polygon":
                    double[] numbers = Numbers(Attribute(element, "points") ?? "");
                    List<Point> points = [];
                    for (int at = 0; at + 1 < numbers.Length; at += 2)
                    {
                        points.Add(new Point(numbers[at], numbers[at + 1]));
                    }
                    return points.Count < 2 ? null : new PolylineGeometry(points, name == "polygon");
                default:
                    return null;
            }
        }
        catch (Exception error) when (error is FormatException or InvalidOperationException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>The paint a fill or stroke names: a colour, a gradient of the document by its id, or none.</summary>
    private IBrush? Paint(string? written, double opacity, Rect bounds)
    {
        if (written is null || written == "none" || written.Length == 0)
        {
            return null;
        }
        Match url = Url().Match(written);
        if (url.Success)
        {
            return byId.TryGetValue(url.Groups[1].Value, out XElement? gradient) ? Gradient(gradient, opacity, bounds, 0)
                : url.Groups[2].Success ? Paint(url.Groups[2].Value.Trim(), opacity, bounds) : null;
        }
        return Colour(written) is { } colour ? new SolidColorBrush(colour, opacity) : null;
    }

    /// <summary>A linear or radial gradient, its stops those of an <c>xlink:href</c> it names where it has none.</summary>
    private IBrush? Gradient(XElement gradient, double opacity, Rect bounds, int depth)
    {
        XElement stops = gradient;
        for (int hops = 0; !stops.Elements().Any(e => e.Name.LocalName == "stop") && Href(stops) is { } other && byId.TryGetValue(other, out XElement? next) && hops < 8; hops++)
        {
            stops = next;
        }
        GradientStops made = [];
        foreach (XElement stop in stops.Elements().Where(e => e.Name.LocalName == "stop"))
        {
            Dictionary<string, string> styled = Styled(stop);
            string? colour = styled.GetValueOrDefault("stop-color") ?? stop.Attribute("stop-color")?.Value ?? "black";
            double alpha = Number(styled.GetValueOrDefault("stop-opacity") ?? stop.Attribute("stop-opacity")?.Value) ?? 1;
            string offset = stop.Attribute("offset")?.Value ?? "0";
            double at = offset.EndsWith('%') ? (Number(offset[..^1]) ?? 0) / 100 : Number(offset) ?? 0;
            if (Colour(colour) is { } shown)
            {
                made.Add(new GradientStop(Color.FromArgb((byte)Math.Round(shown.A * Math.Clamp(alpha * opacity, 0, 1)), shown.R, shown.G, shown.B), Math.Clamp(at, 0, 1)));
            }
        }
        if (made.Count == 0)
        {
            return null;
        }
        bool user = gradient.Attribute("gradientUnits")?.Value == "userSpaceOnUse";
        RelativeUnit unit = user ? RelativeUnit.Absolute : RelativeUnit.Relative;
        if (gradient.Name.LocalName == "radialGradient")
        {
            double cx = Fraction(gradient, "cx", 0.5), cy = Fraction(gradient, "cy", 0.5), r = Fraction(gradient, "r", 0.5);
            return new RadialGradientBrush
            {
                GradientStops = made,
                Center = new RelativePoint(cx, cy, unit),
                GradientOrigin = new RelativePoint(Fraction(gradient, "fx", cx), Fraction(gradient, "fy", cy), unit),
                RadiusX = new RelativeScalar(r, unit),
                RadiusY = new RelativeScalar(r, unit),
            };
        }
        return new LinearGradientBrush
        {
            GradientStops = made,
            StartPoint = new RelativePoint(Fraction(gradient, "x1", 0), Fraction(gradient, "y1", 0), unit),
            EndPoint = new RelativePoint(Fraction(gradient, "x2", 1), Fraction(gradient, "y2", 0), unit),
        };
    }

    /// <summary>A gradient's coordinate: a share of the box (<c>50%</c> or <c>0.5</c>), or a length in user units.</summary>
    private static double Fraction(XElement element, string attribute, double unset)
    {
        string? written = element.Attribute(attribute)?.Value;
        return written is null ? unset : written.EndsWith('%') ? (Number(written[..^1]) ?? 0) / 100 : Number(written) ?? unset;
    }

    /// <summary>A colour as SVG writes one: a name, <c>#rgb</c>, <c>#rrggbb</c>, <c>rgb()</c> or <c>rgba()</c>; null for
    /// none read (<c>currentColor</c> is black).</summary>
    private static Color? Colour(string written)
    {
        string colour = written.Trim();
        if (colour.Equals("currentColor", StringComparison.OrdinalIgnoreCase))
        {
            return Colors.Black;
        }
        Match rgb = Rgb().Match(colour);
        if (rgb.Success)
        {
            byte Channel(string part) => (byte)Math.Clamp(Math.Round(part.EndsWith('%') ? (Number(part[..^1]) ?? 0) * 2.55 : Number(part) ?? 0), 0, 255);
            string[] parts = rgb.Groups[1].Value.Split([',', ' ', '/'], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 3)
            {
                return null;
            }
            byte alpha = parts.Length > 3 ? (byte)Math.Clamp(Math.Round((parts[3].EndsWith('%') ? (Number(parts[3][..^1]) ?? 100) / 100 : Number(parts[3]) ?? 1) * 255), 0, 255) : (byte)255;
            return Color.FromArgb(alpha, Channel(parts[0]), Channel(parts[1]), Channel(parts[2]));
        }
        return Color.TryParse(colour, out Color parsed) ? parsed : null;
    }

    /// <summary>The picture's size and view box: its <c>width</c> and <c>height</c> (a share of a size none is given),
    /// else its view box's, else 300 by 150, as a browser sizes it.</summary>
    private static (double Width, double Height, Rect ViewBox) Sized(XElement svg)
    {
        double[] box = Numbers(svg.Attribute("viewBox")?.Value ?? "");
        Rect viewBox = box.Length == 4 && box[2] > 0 && box[3] > 0 ? new Rect(box[0], box[1], box[2], box[3]) : default;
        double? width = Length(svg, "width"), height = Length(svg, "height");
        if (width is null && height is null)
        {
            return viewBox.Width > 0 ? (viewBox.Width, viewBox.Height, viewBox) : (300, 150, viewBox);
        }
        if (width is null)
        {
            width = viewBox.Height > 0 ? height!.Value * viewBox.Width / viewBox.Height : 300;
        }
        if (height is null)
        {
            height = viewBox.Width > 0 ? width.Value * viewBox.Height / viewBox.Width : 150;
        }
        return (Math.Clamp(width.Value, 1, 16384), Math.Clamp(height.Value, 1, 16384), viewBox);
    }

    /// <summary>A length attribute (or style property) in user units: a number, px, pt, mm, cm, in or em; null for none, a
    /// share, or one not read.</summary>
    private static double? Length(XElement element, string attribute)
    {
        string? written = Attribute(element, attribute)?.Trim();
        if (written is null || written.EndsWith('%'))
        {
            return null;
        }
        (string number, double scale) = written switch
        {
            _ when written.EndsWith("px", StringComparison.Ordinal) => (written[..^2], 1d),
            _ when written.EndsWith("pt", StringComparison.Ordinal) => (written[..^2], 4d / 3),
            _ when written.EndsWith("mm", StringComparison.Ordinal) => (written[..^2], 96 / 25.4),
            _ when written.EndsWith("cm", StringComparison.Ordinal) => (written[..^2], 96 / 2.54),
            _ when written.EndsWith("in", StringComparison.Ordinal) => (written[..^2], 96d),
            _ when written.EndsWith("em", StringComparison.Ordinal) => (written[..^2], 16d),
            _ => (written, 1d),
        };
        return Number(number) is { } value ? value * scale : null;
    }

    private static double? Number(string? written) =>
        written is not null && double.TryParse(written.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double value) && double.IsFinite(value) ? value : null;

    private static double[] Numbers(string written) =>
        [.. NumberToken().Matches(written).Select(m => Number(m.Value)).OfType<double>()];

    /// <summary>The transform attribute's matrix, its steps applied in order; null for none.</summary>
    private static Matrix? Transform(string? written)
    {
        if (string.IsNullOrWhiteSpace(written))
        {
            return null;
        }
        Matrix result = Matrix.Identity;
        foreach (Match step in TransformStep().Matches(written))
        {
            double[] n = Numbers(step.Groups[2].Value);
            Matrix next = step.Groups[1].Value switch
            {
                "matrix" when n.Length == 6 => new Matrix(n[0], n[1], n[2], n[3], n[4], n[5]),
                "translate" when n.Length >= 1 => Matrix.CreateTranslation(n[0], n.Length > 1 ? n[1] : 0),
                "scale" when n.Length >= 1 => Matrix.CreateScale(n[0], n.Length > 1 ? n[1] : n[0]),
                "rotate" when n.Length == 3 => Matrix.CreateTranslation(-n[1], -n[2]) * Matrix.CreateRotation(n[0] * Math.PI / 180) * Matrix.CreateTranslation(n[1], n[2]),
                "rotate" when n.Length >= 1 => Matrix.CreateRotation(n[0] * Math.PI / 180),
                "skewX" when n.Length >= 1 => Matrix.CreateSkew(n[0] * Math.PI / 180, 0),
                "skewY" when n.Length >= 1 => Matrix.CreateSkew(0, n[0] * Math.PI / 180),
                _ => Matrix.Identity,
            };
            // Each step applies inside the steps before it.
            result = next * result;
        }
        return result;
    }

    /// <summary>An element's <c>href</c> (or <c>xlink:href</c>) to an element of the document: its id; null for none, or
    /// one to anything outside the document, which is never fetched.</summary>
    private static string? Href(XElement element)
    {
        string? href = element.Attribute("href")?.Value ?? element.Attribute(XName.Get("href", XLink))?.Value;
        return href is { Length: > 1 } && href[0] == '#' ? href[1..] : null;
    }

    /// <summary>A presentation property, its <c>style</c> attribute's over the attribute's own.</summary>
    private static string? Attribute(XElement element, string name) =>
        Styled(element).GetValueOrDefault(name) ?? element.Attribute(name)?.Value;

    private static Dictionary<string, string> Styled(XElement element)
    {
        Dictionary<string, string> properties = new(StringComparer.Ordinal);
        if (element.Attribute("style")?.Value is { Length: > 0 } style)
        {
            foreach (string declaration in style.Split(';'))
            {
                int colon = declaration.IndexOf(':', StringComparison.Ordinal);
                if (colon > 0)
                {
                    properties[declaration[..colon].Trim()] = declaration[(colon + 1)..].Replace("!important", "", StringComparison.Ordinal).Trim();
                }
            }
        }
        return properties;
    }

    /// <summary>The paint and lines an element inherits and gives its children.</summary>
    private sealed record Style(string? FillPaint, double FillOpacity, string? StrokePaint, double StrokeOpacity, double StrokeWidth,
        PenLineCap LineCap, PenLineJoin LineJoin, bool Hidden)
    {
        public static readonly Style Initial = new("black", 1, null, 1, 1, PenLineCap.Flat, PenLineJoin.Miter, false);

        public Style With(XElement element)
        {
            Style made = this;
            if (Attribute(element, "fill") is { } fill)
            {
                made = made with { FillPaint = fill.Trim() };
            }
            if (Attribute(element, "fill-opacity") is { } fillOpacity && Number(fillOpacity) is { } fo)
            {
                made = made with { FillOpacity = Math.Clamp(fo, 0, 1) };
            }
            if (Attribute(element, "stroke") is { } stroke)
            {
                made = made with { StrokePaint = stroke.Trim() };
            }
            if (Attribute(element, "stroke-opacity") is { } strokeOpacity && Number(strokeOpacity) is { } so)
            {
                made = made with { StrokeOpacity = Math.Clamp(so, 0, 1) };
            }
            if (Length(element, "stroke-width") is { } width)
            {
                made = made with { StrokeWidth = Math.Max(0, width) };
            }
            made = Attribute(element, "stroke-linecap") switch
            {
                "round" => made with { LineCap = PenLineCap.Round },
                "square" => made with { LineCap = PenLineCap.Square },
                "butt" => made with { LineCap = PenLineCap.Flat },
                _ => made,
            };
            made = Attribute(element, "stroke-linejoin") switch
            {
                "round" => made with { LineJoin = PenLineJoin.Round },
                "bevel" => made with { LineJoin = PenLineJoin.Bevel },
                "miter" => made with { LineJoin = PenLineJoin.Miter },
                _ => made,
            };
            if (Attribute(element, "display") is "none" || Attribute(element, "visibility") is "hidden")
            {
                made = made with { Hidden = true };
            }
            return made;
        }

        public IBrush? Fill(SvgDrawing picture, Rect bounds) => picture.Paint(FillPaint, FillOpacity, bounds);

        public IBrush? Stroke(SvgDrawing picture, Rect bounds) => picture.Paint(StrokePaint, StrokeOpacity, bounds);
    }

    [GeneratedRegex(@"url\(\s*['""]?#([^'"")\s]+)['""]?\s*\)(?:\s+(.+))?")]
    private static partial Regex Url();

    [GeneratedRegex(@"^rgba?\(([^)]*)\)$", RegexOptions.IgnoreCase)]
    private static partial Regex Rgb();

    [GeneratedRegex(@"[-+]?(?:\d+\.?\d*|\.\d+)(?:[eE][-+]?\d+)?")]
    private static partial Regex NumberToken();

    [GeneratedRegex(@"(matrix|translate|scale|rotate|skewX|skewY)\s*\(([^)]*)\)")]
    private static partial Regex TransformStep();
}
