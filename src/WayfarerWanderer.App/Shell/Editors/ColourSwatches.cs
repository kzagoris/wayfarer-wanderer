// Adapted from Passenger 86da11776 src/Passenger.App/Editors/ColourSwatches.cs, MIT (notices/Passenger/LICENSE), with a
// bounded scanner for CSS/FXML/HTML/SVG hex & functional literals and Java/Kotlin (Compose, JavaFX, AWT) colour literals.
using System.Globalization;
using System.Text.RegularExpressions;
using Passenger.Editor;
using Passenger.Text;

namespace WayfarerWanderer.App.Shell.Editors;

/// <summary>How a colour literal in source was written, so choosing a new colour writes it back in the same form.</summary>
public enum ColourFormat
{
    CssHex,
    CssRgb,
    CssHsl,
    ComposeHex,
    ComposeRgb,
    JavaFxWeb,
    JavaFxRgb,
    JavaFxNamed,
    AwtRgb,
    AwtHex,
}

/// <summary>A colour a file writes, where its swatch stands, and how a replacement colour is formatted back.</summary>
public sealed record ColourAt(TextRange Range, Argb Colour, ColourFormat Format, string Original, bool LowercaseHex = false)
{
    /// <summary>As it stands once the text before it moved it by <paramref name="shift"/>.</summary>
    public ColourAt Moved(int shift) => shift == 0 ? this : this with { Range = new TextRange(Range.Start + shift, Range.Length) };

    /// <summary>Formats <paramref name="chosen"/> in the form this literal was written in.</summary>
    public string FormatReplacement(Argb chosen)
    {
        return Format switch
        {
            ColourFormat.CssHex => CaseHex(chosen.CssHex),
            ColourFormat.CssRgb => FormatCssRgb(chosen),
            ColourFormat.CssHsl => FormatCssHsl(chosen),
            ColourFormat.ComposeHex => FormatComposeHex(chosen),
            ColourFormat.ComposeRgb => chosen.A == 255 && !HasFourArgs(Original)
                ? $"Color({chosen.R}, {chosen.G}, {chosen.B})"
                : $"Color({chosen.R}, {chosen.G}, {chosen.B}, {chosen.A})",
            ColourFormat.JavaFxWeb => FormatJavaFxWeb(chosen),
            ColourFormat.JavaFxRgb => FormatJavaFxRgb(chosen),
            ColourFormat.JavaFxNamed => FormatJavaFxNamed(chosen),
            ColourFormat.AwtRgb => chosen.A == 255 && !HasFourArgs(Original)
                ? $"new Color({chosen.R}, {chosen.G}, {chosen.B})"
                : $"new Color({chosen.R}, {chosen.G}, {chosen.B}, {chosen.A})",
            ColourFormat.AwtHex => FormatAwtHex(chosen),
            _ => CaseHex(chosen.CssHex),
        };
    }

    private string CaseHex(string hex) => LowercaseHex ? hex.ToLowerInvariant() : hex.ToUpperInvariant();

    private string FormatCssRgb(Argb chosen) =>
        chosen.A == 255 && !Original.StartsWith("rgba", StringComparison.OrdinalIgnoreCase)
            ? $"rgb({chosen.R}, {chosen.G}, {chosen.B})"
            : string.Create(CultureInfo.InvariantCulture, $"rgba({chosen.R}, {chosen.G}, {chosen.B}, {Math.Round(chosen.A / 255.0, 2):0.##})");

    private string FormatCssHsl(Argb chosen)
    {
        (int h, int s, int l) = ToHsl(chosen);
        return chosen.A == 255 && !Original.StartsWith("hsla", StringComparison.OrdinalIgnoreCase)
            ? string.Create(CultureInfo.InvariantCulture, $"hsl({h}, {s}%, {l}%)")
            : string.Create(CultureInfo.InvariantCulture, $"hsla({h}, {s}%, {l}%, {Math.Round(chosen.A / 255.0, 2):0.##})");
    }

    private string FormatComposeHex(Argb chosen)
    {
        string digits = $"{chosen.A:X2}{chosen.R:X2}{chosen.G:X2}{chosen.B:X2}";
        if (LowercaseHex)
        {
            digits = digits.ToLowerInvariant();
        }
        bool longSuffix = Original.Contains("L)", StringComparison.Ordinal) || Original.Contains("l)", StringComparison.Ordinal);
        return longSuffix ? $"Color(0x{digits}L)" : $"Color(0x{digits})";
    }

    private string FormatJavaFxWeb(Argb chosen)
    {
        int prefixEnd = Original.IndexOf('(');
        string prefix = prefixEnd > 0 ? Original[..prefixEnd] : "Color.web";
        return $"{prefix}(\"{CaseHex(chosen.CssHex)}\")";
    }

    private string FormatJavaFxRgb(Argb chosen)
    {
        int prefixEnd = Original.IndexOf('(');
        string prefix = prefixEnd > 0 ? Original[..prefixEnd] : "Color.rgb";
        return chosen.A == 255 && !HasFourArgs(Original)
            ? $"{prefix}({chosen.R}, {chosen.G}, {chosen.B})"
            : string.Create(CultureInfo.InvariantCulture, $"{prefix}({chosen.R}, {chosen.G}, {chosen.B}, {Math.Round(chosen.A / 255.0, 2):0.##})");
    }

    private string FormatJavaFxNamed(Argb chosen)
    {
        int dot = Original.LastIndexOf('.');
        string qualifier = dot > 0 ? Original[..dot] : "Color";
        if (KnownColours.NameOf(chosen) is { } named)
        {
            bool upper = Original[(dot + 1)..].All(c => !char.IsLower(c));
            return $"{qualifier}.{(upper ? named.ToUpperInvariant() : named)}";
        }
        return chosen.A == 255
            ? $"{qualifier}.rgb({chosen.R}, {chosen.G}, {chosen.B})"
            : string.Create(CultureInfo.InvariantCulture, $"{qualifier}.rgb({chosen.R}, {chosen.G}, {chosen.B}, {chosen.A / 255.0:0.####})");
    }

    private string FormatAwtHex(Argb chosen)
    {
        if (chosen.A != 255)
        {
            return $"new Color({chosen.R}, {chosen.G}, {chosen.B}, {chosen.A})";
        }
        string digits = $"{chosen.R:X2}{chosen.G:X2}{chosen.B:X2}";
        return $"new Color(0x{(LowercaseHex ? digits.ToLowerInvariant() : digits)})";
    }

    private static bool HasFourArgs(string call) => call.Count(c => c == ',') >= 3;

    private static (int H, int S, int L) ToHsl(Argb colour)
    {
        double r = colour.R / 255.0, g = colour.G / 255.0, b = colour.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
        double l = (max + min) / 2;
        double d = max - min;
        if (d == 0)
        {
            return (0, 0, (int)Math.Round(l * 100));
        }
        double s = l > 0.5 ? d / (2 - max - min) : d / (max + min);
        double h = max == r ? ((g - b) / d) + (g < b ? 6 : 0) : max == g ? ((b - r) / d) + 2 : ((r - g) / d) + 4;
        return ((int)Math.Round(h * 60) % 360, (int)Math.Round(s * 100), (int)Math.Round(l * 100));
    }
}

/// <summary>Bounded scanner that turns colour literals in CSS/SCSS/Less/HTML/FXML/SVG and Java/Kotlin files into inline
/// <see cref="InlayHintKind.Swatch"/> hints.</summary>
public static partial class ColourSwatches
{
    /// <summary>Hard cap on file length scanned for swatches, keeping huge/minified files instant.</summary>
    public const int MaxScannedCharacters = 256 * 1024;

    /// <summary>Hard cap on swatches per file.</summary>
    public const int MaxSwatches = 500;

    /// <summary>Lines longer than this are skipped (typically minified bundles or base64 data).</summary>
    public const int MaxLineLength = 2000;

    private static readonly TimeSpan MatchTimeout = TimeSpan.FromMilliseconds(150);

    private static readonly HashSet<string> MarkupAndStyleExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".css", ".scss", ".less", ".html", ".htm", ".fxml", ".svg", ".xml",
    };

    private static readonly HashSet<string> JvmExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".java", ".kt", ".kts",
    };

    /// <summary>Whether <paramref name="path"/> is a file type scanned for inline colour swatches.</summary>
    public static bool Supports(string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return false;
        }
        string ext = Path.GetExtension(path);
        return MarkupAndStyleExtensions.Contains(ext) || JvmExtensions.Contains(ext);
    }

    /// <summary>Scans <paramref name="text"/> for colour literals, respecting <see cref="MaxScannedCharacters"/>,
    /// <see cref="MaxLineLength"/>, <see cref="MaxSwatches"/>, and <paramref name="cancel"/>. Safe off the UI thread.</summary>
    public static IReadOnlyList<InlayHint> Scan(string? path, TextSnapshot text, CancellationToken cancel = default)
    {
        if (!Supports(path) || text.Length == 0 || text.Length > MaxScannedCharacters)
        {
            return [];
        }
        string ext = Path.GetExtension(path!);
        bool isMarkup = MarkupAndStyleExtensions.Contains(ext);
        bool isJvm = JvmExtensions.Contains(ext);
        List<InlayHint> found = [];
        int lines = text.LineCount;
        for (int i = 0; i < lines && found.Count < MaxSwatches; i++)
        {
            if ((i & 63) == 0 && cancel.IsCancellationRequested)
            {
                return [];
            }
            LineSpan span = text.GetLine(i);
            if (span.Length is 0 or > MaxLineLength)
            {
                continue;
            }
            string line = text.GetLineText(i);
            try
            {
                if (isMarkup)
                {
                    ScanMarkupLine(line, span.Start, found);
                }
                else if (isJvm)
                {
                    ScanJvmLine(line, span.Start, found);
                }
            }
            catch (RegexMatchTimeoutException)
            {
                // Stop this pass rather than paying the timeout on every similar line.
                break;
            }
        }
        if (found.Count > 1)
        {
            found.Sort((a, b) => a.Offset.CompareTo(b.Offset));
        }
        return found;
    }

    /// <summary>The colour a file writes at <paramref name="offset"/> (inside or at the end of its literal); null where none stands.</summary>
    public static (InlayHint Swatch, ColourAt Colour)? At(IReadOnlyList<InlayHint> swatches, int offset)
    {
        foreach (InlayHint swatch in swatches)
        {
            if (swatch.Data is ColourAt colour && offset >= swatch.Offset && offset <= swatch.Offset + colour.Range.Length)
            {
                return (swatch, colour.Moved(swatch.Offset - colour.Range.Start));
            }
        }
        return null;
    }

    private static void ScanMarkupLine(string line, int lineStart, List<InlayHint> into)
    {
        if (line.IndexOf('#') >= 0)
        {
            foreach (Match m in CssHexRegex().Matches(line))
            {
                if (into.Count >= MaxSwatches) return;
                // Avoid matching HTML entities like &#1234; or CSS id selectors like #header when followed by identifier chars.
                if (m.Index > 0 && line[m.Index - 1] is '&' or '$' or '_')
                {
                    continue;
                }
                if (KnownColours.ParseCssHex(m.ValueSpan) is { } argb)
                {
                    Add(into, lineStart + m.Index, m.Length, argb, ColourFormat.CssHex, m.Value, HasLowercaseHex(m.ValueSpan));
                }
            }
        }
        if (line.Contains("rgb", StringComparison.OrdinalIgnoreCase))
        {
            foreach (Match m in CssRgbRegex().Matches(line))
            {
                if (into.Count >= MaxSwatches) return;
                if (TryByte(m.Groups[1].ValueSpan, out byte r) && TryByte(m.Groups[2].ValueSpan, out byte g) && TryByte(m.Groups[3].ValueSpan, out byte b)
                    && TryAlpha(m.Groups[4], out byte a))
                {
                    Add(into, lineStart + m.Index, m.Length, new Argb(a, r, g, b), ColourFormat.CssRgb, m.Value);
                }
            }
        }
        if (line.Contains("hsl", StringComparison.OrdinalIgnoreCase))
        {
            foreach (Match m in CssHslRegex().Matches(line))
            {
                if (into.Count >= MaxSwatches) return;
                if (double.TryParse(m.Groups[1].ValueSpan, NumberStyles.Float, CultureInfo.InvariantCulture, out double h)
                    && double.TryParse(m.Groups[2].ValueSpan, NumberStyles.Float, CultureInfo.InvariantCulture, out double s)
                    && double.TryParse(m.Groups[3].ValueSpan, NumberStyles.Float, CultureInfo.InvariantCulture, out double l)
                    && s is >= 0 and <= 100 && l is >= 0 and <= 100
                    && TryAlpha(m.Groups[4], out byte a))
                {
                    (byte r, byte g, byte b) = FromHsl(((h % 360) + 360) % 360, s / 100.0, l / 100.0);
                    Add(into, lineStart + m.Index, m.Length, new Argb(a, r, g, b), ColourFormat.CssHsl, m.Value);
                }
            }
        }
    }

    private static void ScanJvmLine(string line, int lineStart, List<InlayHint> into)
    {
        if (!line.Contains("Color", StringComparison.Ordinal))
        {
            return;
        }
        List<(int Start, int End)> covered = [];
        void TryAdd(int index, int length, Argb argb, ColourFormat format, string raw, bool lower = false)
        {
            if (into.Count >= MaxSwatches) return;
            int end = index + length;
            if (covered.Any(c => index < c.End && end > c.Start))
            {
                return;
            }
            covered.Add((index, end));
            Add(into, lineStart + index, length, argb, format, raw, lower);
        }

        // AWT: new Color(r, g, b[, a]) and new Color(0xRRGGBB)
        foreach (Match m in AwtRgbRegex().Matches(line))
        {
            if (TryByte(m.Groups[1].ValueSpan, out byte r) && TryByte(m.Groups[2].ValueSpan, out byte g) && TryByte(m.Groups[3].ValueSpan, out byte b)
                && TryOptionalByte(m.Groups[4], out byte a))
            {
                TryAdd(m.Index, m.Length, new Argb(a, r, g, b), ColourFormat.AwtRgb, m.Value);
            }
        }
        foreach (Match m in AwtHexRegex().Matches(line))
        {
            if (uint.TryParse(m.Groups[1].ValueSpan, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint bits))
            {
                TryAdd(m.Index, m.Length, new Argb(255, (byte)(bits >> 16), (byte)(bits >> 8), (byte)bits), ColourFormat.AwtHex, m.Value, HasLowercaseHex(m.Groups[1].ValueSpan));
            }
        }

        // JavaFX: Color.web("..."), Color.rgb(r, g, b[, a]), Color.NAMED
        foreach (Match m in JavaFxWebRegex().Matches(line))
        {
            string inner = m.Groups[1].Value.Trim();
            Argb? parsed = inner.StartsWith('#') ? KnownColours.ParseCssHex(inner)
                : inner.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? KnownColours.ParseCssHex("#" + inner[2..])
                : KnownColours.Parse(inner);
            if (parsed is { } argb)
            {
                TryAdd(m.Index, m.Length, argb, ColourFormat.JavaFxWeb, m.Value, HasLowercaseHex(inner));
            }
        }
        foreach (Match m in JavaFxRgbRegex().Matches(line))
        {
            if (TryByte(m.Groups[1].ValueSpan, out byte r) && TryByte(m.Groups[2].ValueSpan, out byte g) && TryByte(m.Groups[3].ValueSpan, out byte b)
                && TryAlpha(m.Groups[4], out byte a))
            {
                TryAdd(m.Index, m.Length, new Argb(a, r, g, b), ColourFormat.JavaFxRgb, m.Value);
            }
        }
        foreach (Match m in JavaFxNamedRegex().Matches(line))
        {
            string name = m.Groups[1].Value;
            if (KnownColours.IsName(name) && KnownColours.Parse(name) is { } argb)
            {
                TryAdd(m.Index, m.Length, argb, ColourFormat.JavaFxNamed, m.Value);
            }
        }

        // Compose: Color(0xAARRGGBB[L]) and Color(r, g, b[, a])
        foreach (Match m in ComposeHexRegex().Matches(line))
        {
            if (uint.TryParse(m.Groups[1].ValueSpan, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint bits))
            {
                TryAdd(m.Index, m.Length, new Argb((byte)(bits >> 24), (byte)(bits >> 16), (byte)(bits >> 8), (byte)bits),
                    ColourFormat.ComposeHex, m.Value, HasLowercaseHex(m.Groups[1].ValueSpan));
            }
        }
        foreach (Match m in ComposeRgbRegex().Matches(line))
        {
            if (TryByte(m.Groups[1].ValueSpan, out byte r) && TryByte(m.Groups[2].ValueSpan, out byte g) && TryByte(m.Groups[3].ValueSpan, out byte b)
                && TryOptionalByte(m.Groups[4], out byte a))
            {
                TryAdd(m.Index, m.Length, new Argb(a, r, g, b), ColourFormat.ComposeRgb, m.Value);
            }
        }
    }

    private static void Add(List<InlayHint> into, int offset, int length, Argb colour, ColourFormat format, string raw, bool lower = false)
    {
        ColourAt data = new(new TextRange(offset, length), colour, format, raw, lower);
        into.Add(new InlayHint(offset, $"#{colour.A:X2}{colour.R:X2}{colour.G:X2}{colour.B:X2}", Kind: InlayHintKind.Swatch, Data: data));
    }

    private static bool HasLowercaseHex(ReadOnlySpan<char> text)
    {
        foreach (char c in text)
        {
            if (c is >= 'a' and <= 'f') return true;
        }
        return false;
    }

    private static bool TryByte(ReadOnlySpan<char> text, out byte value) =>
        byte.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value);

    private static bool TryOptionalByte(Group group, out byte value)
    {
        if (!group.Success)
        {
            value = 255;
            return true;
        }
        return TryByte(group.ValueSpan, out value);
    }

    private static bool TryAlpha(Group group, out byte value)
    {
        if (!group.Success)
        {
            value = 255;
            return true;
        }
        ReadOnlySpan<char> span = group.ValueSpan.Trim();
        bool pct = span.EndsWith('%');
        if (pct)
        {
            span = span[..^1];
        }
        if (!double.TryParse(span, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed))
        {
            value = 255;
            return false;
        }
        double norm = pct ? parsed / 100.0 : parsed;
        if (norm is < 0 or > 1)
        {
            value = 255;
            return false;
        }
        value = (byte)Math.Round(norm * 255);
        return true;
    }

    private static (byte R, byte G, byte B) FromHsl(double h, double s, double l)
    {
        double c = (1 - Math.Abs((2 * l) - 1)) * s;
        double x = c * (1 - Math.Abs((h / 60 % 2) - 1));
        double m = l - (c / 2);
        (double r, double g, double b) = h switch
        {
            < 60 => (c, x, 0.0),
            < 120 => (x, c, 0.0),
            < 180 => (0.0, c, x),
            < 240 => (0.0, x, c),
            < 300 => (x, 0.0, c),
            _ => (c, 0.0, x),
        };
        return ((byte)Math.Round((r + m) * 255), (byte)Math.Round((g + m) * 255), (byte)Math.Round((b + m) * 255));
    }

    [GeneratedRegex(@"#(?:[0-9A-Fa-f]{8}|[0-9A-Fa-f]{6}|[0-9A-Fa-f]{4}|[0-9A-Fa-f]{3})(?![0-9A-Za-z_-])", RegexOptions.None, 150)]
    private static partial Regex CssHexRegex();

    [GeneratedRegex(@"\brgba?\(\s*(\d{1,3})\s*,\s*(\d{1,3})\s*,\s*(\d{1,3})(?:\s*,\s*([0-9.]+%?))?\s*\)", RegexOptions.IgnoreCase, 150)]
    private static partial Regex CssRgbRegex();

    [GeneratedRegex(@"\bhsla?\(\s*(-?[0-9.]+)\s*,\s*([0-9.]+)%\s*,\s*([0-9.]+)%(?:\s*,\s*([0-9.]+%?))?\s*\)", RegexOptions.IgnoreCase, 150)]
    private static partial Regex CssHslRegex();

    [GeneratedRegex(@"\bnew\s+(?:java\.awt\.)?Color\(\s*(\d{1,3})\s*,\s*(\d{1,3})\s*,\s*(\d{1,3})(?:\s*,\s*(\d{1,3}))?\s*\)", RegexOptions.None, 150)]
    private static partial Regex AwtRgbRegex();

    [GeneratedRegex(@"\bnew\s+(?:java\.awt\.)?Color\(\s*0[xX]([0-9A-Fa-f]{6})\s*\)", RegexOptions.None, 150)]
    private static partial Regex AwtHexRegex();

    [GeneratedRegex(@"\b(?:javafx\.scene\.paint\.)?Color\.web\(\s*""([^""]{2,32})""\s*\)", RegexOptions.None, 150)]
    private static partial Regex JavaFxWebRegex();

    [GeneratedRegex(@"\b(?:javafx\.scene\.paint\.)?Color\.rgb\(\s*(\d{1,3})\s*,\s*(\d{1,3})\s*,\s*(\d{1,3})(?:\s*,\s*([0-9.]+))?\s*\)", RegexOptions.None, 150)]
    private static partial Regex JavaFxRgbRegex();

    [GeneratedRegex(@"\bjavafx\.scene\.paint\.Color\.([A-Z]{3,25})\b(?!\s*\()", RegexOptions.None, 150)]
    private static partial Regex JavaFxNamedRegex();

    [GeneratedRegex(@"(?<!new\s)\bColor\(\s*0[xX]([0-9A-Fa-f]{8})[lL]?\s*\)", RegexOptions.None, 150)]
    private static partial Regex ComposeHexRegex();

    [GeneratedRegex(@"(?<!new\s)\bColor\(\s*(\d{1,3})\s*,\s*(\d{1,3})\s*,\s*(\d{1,3})(?:\s*,\s*(\d{1,3}))?\s*\)", RegexOptions.None, 150)]
    private static partial Regex ComposeRgbRegex();
}
