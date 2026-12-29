using System.Text;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Passenger.Core;
using SkiaSharp;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Previews;

namespace WayfarerWanderer.Tests;

/// <summary>An SVG file's picture drawn by Svg.Skia: what Wayfarer's own reader left out (text, pictures, filters, masks,
/// patterns, markers and CSS rules) is drawn; a hostile or huge document is refused, and none has a file outside the open
/// folder or an address on the web read.</summary>
public sealed class SvgPictureTests : IDisposable
{
    private const string Svg = "xmlns=\"http://www.w3.org/2000/svg\" xmlns:xlink=\"http://www.w3.org/1999/xlink\"";
    private readonly string root = TestFolders.Create("wayfarer-svg-");
    private readonly string outside = TestFolders.Create("wayfarer-svg-outside-");

    public void Dispose()
    {
        TestFolders.Delete(root);
        TestFolders.Delete(outside);
    }

    [AvaloniaTheory]
    [InlineData("a CSS rule", "<style>.a > rect { fill: #00ff00 }</style><g class=\"a\"><rect width=\"40\" height=\"40\"/></g>")]
    [InlineData("a pattern", "<defs><pattern id=\"p\" width=\"4\" height=\"4\" patternUnits=\"userSpaceOnUse\"><rect width=\"4\" height=\"4\" fill=\"#00ff00\"/></pattern></defs><rect width=\"40\" height=\"40\" fill=\"url(#p)\"/>")]
    [InlineData("a mask", "<rect width=\"40\" height=\"40\" fill=\"#00ff00\"/><mask id=\"m\"><rect width=\"5\" height=\"5\" fill=\"white\"/></mask><rect width=\"40\" height=\"40\" fill=\"red\" mask=\"url(#m)\"/>")]
    [InlineData("a filter", "<filter id=\"f\"><feFlood flood-color=\"#00ff00\"/></filter><rect width=\"40\" height=\"40\" fill=\"red\" filter=\"url(#f)\"/>")]
    [InlineData("a marker", "<marker id=\"k\" markerWidth=\"40\" markerHeight=\"40\" refX=\"20\" refY=\"20\" markerUnits=\"userSpaceOnUse\"><rect width=\"40\" height=\"40\" fill=\"#00ff00\"/></marker><path d=\"M20 20 L21 20\" marker-start=\"url(#k)\"/>")]
    [InlineData("text", "<text x=\"-20\" y=\"60\" font-size=\"120\" font-weight=\"900\" fill=\"#00ff00\">███</text>")]
    public async Task WhatWayfarersOwnReaderLeftOutIsDrawn(string what, string drawn)
    {
        (SvgPicture? picture, string? why) = await SvgPicture.ReadAsync($"<svg {Svg} width=\"40\" height=\"40\">{drawn}</svg>", null, null);
        Assert.Null(why);
        Assert.Equal((40d, 40d), (picture!.Size.Width, picture.Size.Height));
        Assert.True(MiddleOf(picture) == new SKColor(0, 255, 0), $"{what} was drawn {MiddleOf(picture)}");
    }

    [AvaloniaFact]
    public async Task APictureOfTheOpenFolderIsDrawnAndNoneFromElsewhere()
    {
        string inside = Path.Combine(root, "art", "green.png");
        Directory.CreateDirectory(Path.GetDirectoryName(inside)!);
        await File.WriteAllBytesAsync(inside, Green(), TestContext.Current.CancellationToken);
        string secret = Path.Combine(outside, "secret.png");
        await File.WriteAllBytesAsync(secret, Green(), TestContext.Current.CancellationToken);
        string file = Path.Combine(root, "logo.svg");
        (SvgPicture? picture, _) = await SvgPicture.ReadAsync(Image("art/green.png"), file, root);
        Assert.Null(picture!.LeftOut);
        Assert.Equal(new SKColor(0, 255, 0), MiddleOf(picture));

        // The same picture in the document's own text, with no folder at all.
        (picture, _) = await SvgPicture.ReadAsync(Image($"data:image/png;base64,{Convert.ToBase64String(Green())}"), null, null);
        Assert.Equal(new SKColor(0, 255, 0), MiddleOf(picture!));

        List<string> elsewhere = [$"../{Path.GetFileName(outside)}/secret.png", new Uri(secret).AbsoluteUri, "%2e%2e/secret.png"];
        if (!OperatingSystem.IsWindows())
        {
            File.CreateSymbolicLink(Path.Combine(root, "link.png"), secret);
            Directory.CreateSymbolicLink(Path.Combine(root, "linked"), outside);
            elsewhere.AddRange(["link.png", "linked/secret.png", "/etc/hostname"]);
        }
        foreach (string named in elsewhere)
        {
            (picture, string? why) = await SvgPicture.ReadAsync(Image(named), file, root);
            Assert.Null(why);
            Assert.Equal($"Not drawn: {named}, outside the open folder", picture!.LeftOut);
            Assert.Equal(SKColors.Red, MiddleOf(picture));
        }
        foreach (string named in (string[])["http://127.0.0.1:9/a.png", "https://example.com/a.png", "//example.com/a.png"])
        {
            (picture, _) = await SvgPicture.ReadAsync(Image(named), file, root);
            Assert.Equal($"Not drawn: {named}, on the web", picture!.LeftOut);
        }
        // What an SVG drawn in it names is beside that one.
        await File.WriteAllTextAsync(Path.Combine(root, "art", "badge.svg"), Image("green.png"), TestContext.Current.CancellationToken);
        (picture, _) = await SvgPicture.ReadAsync(Image("art/badge.svg"), file, root);
        Assert.Null(picture!.LeftOut);
        Assert.Equal(new SKColor(0, 255, 0), MiddleOf(picture));

        // Nor any other thing a document may name.
        (picture, _) = await SvgPicture.ReadAsync($"<?xml-stylesheet href=\"http://example.com/s.css\"?><svg {Svg} width=\"40\" height=\"40\">"
            + "<style>@import 'http://example.com/a.css'; @font-face { font-family: x; src: url(/etc/font.ttf) }</style>"
            + "<use href=\"other.svg#a\"/><rect width=\"40\" height=\"40\" fill=\"red\"/></svg>", file, root);
        Assert.Equal("Not drawn: /etc/font.ttf and other.svg#a, outside the open folder; http://example.com/a.css, on the web", picture!.LeftOut);

        static string Image(string named) => $"<svg {Svg} width=\"40\" height=\"40\"><rect width=\"40\" height=\"40\" fill=\"red\"/><image href=\"{named}\" width=\"40\" height=\"40\"/></svg>";
    }

    [AvaloniaFact]
    public async Task AHostileOrHugeSvgIsRefused()
    {
        await Refused("<html/>", "The file's root is <html>, where an SVG's is <svg>");
        await Refused("<svg", "The SVG's XML does not read");
        await Refused(string.Empty, "The SVG's XML does not read");
        await Refused(new string(' ', SvgGuard.MostText + 1), "The SVG is too large to draw");
        await Refused($"<svg {Svg} width=\"1000000\" height=\"10\"><rect width=\"1000000\" height=\"10\"/></svg>", "The SVG is too large to draw: 1000000 × 10");
        await Refused($"<svg {Svg}>{string.Concat(Enumerable.Repeat("<g>", 5000))}{string.Concat(Enumerable.Repeat("</g>", 5000))}</svg>", "The SVG is nested too deeply to draw");
        await Refused($"<svg {Svg}>{string.Concat(Enumerable.Repeat("<g/>", SvgGuard.MostElements))}</svg>", "The SVG has too many elements to draw");
        // Entities that name each other, and one that names a file.
        StringBuilder laughs = new("<!DOCTYPE svg [<!ENTITY l0 \"ha\">");
        for (int i = 1; i <= 12; i++)
        {
            laughs.Append($"<!ENTITY l{i} \"{string.Concat(Enumerable.Repeat($"&l{i - 1};", 10))}\">");
        }
        await Refused($"{laughs}]><svg {Svg}><text>&l12;</text></svg>", "The SVG's XML does not read");
        (SvgPicture? named, string? why) = await SvgPicture.ReadAsync($"<!DOCTYPE svg [<!ENTITY x SYSTEM \"file:///etc/passwd\">]><svg {Svg} width=\"9\" height=\"9\"><text>&x;</text></svg>", null, null);
        Assert.True(named is not null || why is not null);

        // Each level draws the one below it ten times: ten levels would be ten billion copies.
        await Refused(Levels(i => $"<g id=\"l{i}\">{string.Concat(Enumerable.Repeat($"<use xlink:href=\"#l{i - 1}\"/>", 10))}</g>", "<use href=\"#l10\"/>"), "The SVG draws too much");
        await Refused(Levels(i => $"<pattern id=\"l{i}\" width=\"9\" height=\"9\"><g fill=\"url(#l{i - 1})\">{string.Concat(Enumerable.Repeat("<rect width=\"1\" height=\"1\"/>", 10))}</g></pattern>", "<rect width=\"9\" height=\"9\" style=\"fill:url(#l10)\"/>"), "The SVG draws too much");
        await Refused(Levels(i => $"<marker id=\"l{i}\"><path d=\"M0 0 1 1 2 2 3 3 4 4\" marker-mid=\"url(#l{i - 1})\"/></marker>", "<path d=\"M0 0 1 1 2 2\" marker-mid=\"url(#l10)\"/>"), "The SVG draws too much");
        await Refused(Levels(i => $"<mask id=\"l{i}\">{string.Concat(Enumerable.Repeat($"<rect class=\"c{i - 1}\" width=\"1\" height=\"1\"/>", 10))}</mask><style>@media all {{ g, rect.c{i} {{ mask: url(#l{i}) }} }}</style>", "<rect class=\"c10\" width=\"9\" height=\"9\"/>"), "The SVG draws too much");
        // What draws itself would never end.
        await Refused($"<svg {Svg} width=\"9\" height=\"9\"><g id=\"a\"><use href=\"#a\"/></g></svg>", "The SVG's <g> draws itself");
        await Refused($"<svg {Svg} width=\"9\" height=\"9\"><mask id=\"m\"><rect mask=\"url(#m)\" width=\"9\" height=\"9\"/></mask><rect mask=\"url(#m)\" width=\"9\" height=\"9\"/></svg>", "The SVG's <mask> draws itself");
        await Refused($"<svg {Svg} width=\"9\" height=\"9\"><linearGradient id=\"a\" href=\"#b\"/><linearGradient id=\"b\" href=\"#a\"/><rect fill=\"url(#a)\" width=\"9\" height=\"9\"/></svg>", "The SVG's <linearGradient> draws itself");
        await Refused($"<svg {Svg} width=\"9\" height=\"9\"><style>.m {{ mask: \\75rl(#m) }}</style><mask id=\"m\"><rect class=\"m\" width=\"9\" height=\"9\"/></mask><rect class=\"m\" width=\"9\" height=\"9\"/></svg>", "The SVG's <mask> draws itself");
        // Each drawn through the next, as deep as the text is long: a stack that runs out would end the process.
        await Refused(Chain("g", 20_000, i => $"<g id=\"g{i}\"><use href=\"#g{i + 1}\"/></g>"), "The SVG is nested too deeply to draw");
        await Refused(Chain("l", 20_000, i => $"<linearGradient id=\"l{i}\" href=\"#l{i + 1}\"/>"), "The SVG is nested too deeply to draw");
        Assert.NotNull((await SvgPicture.ReadAsync(Chain("g", 100, i => $"<g id=\"g{i}\"><use href=\"#g{i + 1}\"/></g>"), null, null)).Picture);

        static string Chain(string name, int length, Func<int, string> link) =>
            $"<svg {Svg} width=\"9\" height=\"9\"><defs>{string.Concat(Enumerable.Range(0, length).Select(link))}</defs><use href=\"#{name}0\"/><rect width=\"9\" height=\"9\"/></svg>";

        static async Task Refused(string svg, string why)
        {
            (SvgPicture? picture, string? said) = await SvgPicture.ReadAsync(svg, null, null);
            Assert.Null(picture);
            Assert.StartsWith(why, said, StringComparison.Ordinal);
        }

        static string Levels(Func<int, string> level, string drawn) =>
            $"<svg {Svg} width=\"9\" height=\"9\"><defs><g id=\"l0\"><rect width=\"1\" height=\"1\"/></g>{string.Concat(Enumerable.Range(1, 10).Select(level))}</defs>{drawn}</svg>";
    }

    /// <summary>A mask that draws itself, named in each way Svg.Skia reads one: missed, it would run out the stack and end the
    /// process.</summary>
    [AvaloniaTheory]
    [InlineData("a second name", "<style>.m { filter: url(#none) url(#f) }</style>")]
    [InlineData("a second name in an attribute", "", "filter=\"url(#none) url(#f)\"")]
    [InlineData("a comment in a style", "", "style=\"mask:/* a */url(#m)\"")]
    [InlineData("a comment before the bracket", "", "style=\"mask:url/**/(#m)\"")]
    [InlineData("a comment in an attribute", "", "mask=\"/**/url(#m)\"")]
    [InlineData("a brace in a string", "<style>.m { font-family: \"}\"; mask: url(#m) }</style>")]
    [InlineData("a semicolon in a string", "<style>.m { font-family: 'a;b'; mask: url(#m) }</style>")]
    [InlineData("a comment in a string", "<style>.a { font-family: '/*' } .m { mask: url(#m) } .b { font-family: '*/' }</style>")]
    [InlineData("a brace in a style", "", "style=\"fill:red}mask:url(#m)\"")]
    [InlineData("quotes in quotes", "", "style=\"mask:url('url(&quot;#m&quot;)')\"")]
    [InlineData("an escaped property", "<style>.m { m\\61 sk: url(#\\6d) }</style>")]
    [InlineData("a name with no url", "", "mask=\"#m\"")]
    [InlineData("a name of its own", "<style>svg { --a: url(#m); --b: var(--a) } .m { mask: var(--b) }</style>")]
    [InlineData("an escaped address", "", "mask=\"url(#%6d)\"")]
    [InlineData("a selector's string", "<style>rect:not([class=\"{\"]) { mask: url(#m) }</style>")]
    [InlineData("an address before", "<style>.m { cursor: url(data:a;b}c); mask: url(#m) }</style>")]
    public async Task AMaskThatDrawsItselfIsFoundHoweverItIsNamed(string how, string style, string attribute = "")
    {
        (SvgPicture? picture, string? why) = await SvgPicture.ReadAsync($"<svg {Svg} width=\"9\" height=\"9\">{style}"
            + $"<filter id=\"f\"><feImage href=\"#r\"/></filter><mask id=\"m\"><rect id=\"r\" class=\"m\" {attribute} width=\"9\" height=\"9\"/></mask>"
            + $"<rect class=\"m\" {attribute} width=\"9\" height=\"9\"/></svg>", null, null);
        Assert.Null(picture);
        Assert.True(why!.EndsWith("draws itself", StringComparison.Ordinal), $"{how}: {why}");
    }

    [AvaloniaFact]
    public async Task AStyleSheetOrFontInItsTextIsLeftOutAndACommentWithNoEndIsReadAtOnce()
    {
        string sheet = Convert.ToBase64String("rect { mask: url(#m) }"u8);
        (SvgPicture? picture, string? why) = await SvgPicture.ReadAsync($"<svg {Svg} width=\"40\" height=\"40\">"
            + $"<style>@import url(data:text/css;base64,{sheet}); @IMPORT \"data:text/css;base64,{sheet}\"; @im\\70ort 'data:text/css,rect{{mask:url(%23m)}}';"
            + $"@font-face {{ font-family: x; src: url(data:font/woff;base64,{sheet}) }} rect {{ fill: #00ff00 }}</style>"
            + "<mask id=\"m\"><rect width=\"9\" height=\"9\"/></mask><rect width=\"40\" height=\"40\"/></svg>", null, null);
        Assert.Null(why);
        Assert.Equal("Not drawn: a font in its text, the system's taken instead", picture!.LeftOut);
        Assert.Equal(new SKColor(0, 255, 0), MiddleOf(picture));

        (System.Xml.Linq.XDocument? document, _) = new SvgGuard(null, null).Read($"<svg {Svg}><style>@import 'data:text/css,a'; @font-face {{ src: url(data:,a) }} a {{ fill: red }}</style><x>@font-face {{ src: url(data:,a) }}</x></svg>");
        Assert.DoesNotContain("@", document!.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("data:", document.ToString(), StringComparison.Ordinal);

        // Read once from start to end: each of these once took the time of their number by itself.
        foreach (string many in (string[])["/*", "/* a", "url(", "'\n", "{", "@media a{}", "\\", "a:url(#a", "#a "])
        {
            string css = string.Concat(Enumerable.Repeat(many, 1_000_000 / many.Length));
            System.Diagnostics.Stopwatch taken = System.Diagnostics.Stopwatch.StartNew();
            new SvgGuard(null, null).Read($"<svg {Svg}><style>{css}</style><g style=\"{css}\" fill=\"{css}\"/></svg>");
            Assert.True(taken.Elapsed < TimeSpan.FromSeconds(10), $"{many}: {taken.Elapsed}");
        }
        using CancellationTokenSource closed = new();
        await closed.CancelAsync();
        Assert.Throws<OperationCanceledException>(() => new SvgCss(_ => { }, closed.Token).Sheet("/* a */ b { fill: red }", []));
    }

    [AvaloniaTheory]
    [InlineData("<feGaussianBlur stdDeviation=\"1000000\"/>", "The SVG's <feGaussianBlur> asks for too much to draw: stdDeviation 1000000, where 2000 is the most")]
    [InlineData("<feDropShadow stdDeviation=\"2 1e9\"/>", "The SVG's <feDropShadow> asks for too much to draw: stdDeviation 2 1e9")]
    [InlineData("<feMorphology radius=\"5000\"/>", "The SVG's <feMorphology> asks for too much to draw: radius 5000, where 100 is the most")]
    [InlineData("<feConvolveMatrix order=\"500\" kernelMatrix=\"1\"/>", "The SVG's <feConvolveMatrix> asks for too much to draw: order 500")]
    [InlineData("<feTurbulence baseFrequency=\"1\" numOctaves=\"2000000\"/>", "The SVG's <feTurbulence> asks for too much to draw: numOctaves 2000000")]
    [InlineData("<feGaussianBlur stdDeviation=\"calc(9)\"/>", "The SVG's <feGaussianBlur> has a stdDeviation that does not read: calc(9)")]
    [InlineData("<feFlood width=\"1e8\"/>", "The SVG's <feFlood> asks for too much to draw: width 1e8")]
    [InlineData("many", "The SVG's <filter> has too many parts to draw")]
    [InlineData("doubled", "The SVG's <filter> has too many parts to draw")]
    [InlineData("doubled unsaid", "The SVG's <filter> has too many parts to draw")]
    [InlineData("merged", "The SVG's <filter> has too many parts to draw")]
    [InlineData("a place", "The SVG's <filter> asks for too much to draw: width 5000000%, where 100 is the most")]
    [InlineData("a place by CSS", "The SVG's <filter> asks for too much to draw: width 5000, where 100 is the most")]
    [InlineData("a matrix", "The SVG's <feConvolveMatrix> asks for too much to draw: kernelMatrix its numbers")]
    [InlineData("by CSS", "The SVG has a filter that asks for too much, or does not read: 99999px")]
    [InlineData("by a name", "The SVG has a filter that asks for too much, or does not read: 0 0 99999px red")]
    [InlineData("everywhere", "The SVG draws too much")]
    public async Task AFilterThatAsksForTooMuchIsRefused(string parts, string why)
    {
        const string Offset = "<feOffset dx=\"1\"/>";
        (string place, string made, string drawn) = parts switch
        {
            "many" => ("", string.Concat(Enumerable.Repeat(Offset, SvgWeight.MostParts + 1)), ""),
            "doubled" => ("", string.Concat(Enumerable.Range(1, 30).Select(i => $"<feBlend in=\"r{i - 1}\" in2=\"r{i - 1}\" result=\"r{i}\"/>")), ""),
            "doubled unsaid" => ("", Offset + string.Concat(Enumerable.Repeat("<feBlend/>", 30)), ""),
            "merged" => ("", $"<feMerge>{string.Concat(Enumerable.Repeat("<feMergeNode in=\"SourceGraphic\"/>", 1000))}</feMerge>", ""),
            "a place" => ("width=\"5000000%\"", Offset, ""),
            "a place by CSS" => ("style=\"width:5000\"", Offset, ""),
            "a matrix" => ("", $"<feConvolveMatrix order=\"3\" kernelMatrix=\"{string.Join(' ', Enumerable.Repeat("1", 5000))}\"/>", ""),
            "by CSS" => ("", "", "<g style=\"filter:blur(99999px)\"/>"),
            "by a name" => ("", "", "<g style=\"--a:drop-shadow(0 0 99999px red);filter:var(--a)\"/>"),
            "everywhere" => ("", string.Concat(Enumerable.Repeat(Offset, 50)), string.Concat(Enumerable.Repeat("<rect width=\"9\" height=\"9\" filter=\"url(#f)\"/>", 500))),
            _ => ("", parts, ""),
        };
        (SvgPicture? picture, string? said) = await SvgPicture.ReadAsync($"<svg {Svg} width=\"9\" height=\"9\"><filter id=\"f\" {place}>{made}</filter>{drawn}<rect width=\"9\" height=\"9\" filter=\"url(#f)\"/></svg>", null, null);
        Assert.Null(picture);
        Assert.StartsWith(why, said, StringComparison.Ordinal);
    }

    /// <summary>What drawings ask of filters and CSS is within every bound, and drawn as it was.</summary>
    [AvaloniaTheory]
    [InlineData("a shadow", "<filter id=\"f\" x=\"-50%\" y=\"-50%\" width=\"200%\" height=\"200%\"><feGaussianBlur in=\"SourceAlpha\" stdDeviation=\"3\"/><feOffset dx=\"2\" dy=\"2\" result=\"o\"/><feFlood flood-color=\"black\" flood-opacity=\".5\"/><feComposite in2=\"o\" operator=\"in\"/><feMerge><feMergeNode/><feMergeNode in=\"SourceGraphic\"/></feMerge></filter><rect width=\"40\" height=\"40\" fill=\"#00ff00\" filter=\"url(#f)\"/>")]
    [InlineData("a shadow by CSS", "<rect width=\"40\" height=\"40\" fill=\"#00ff00\" style=\"filter: drop-shadow(0 1px 2px rgba(0, 0, 0, .5))\"/>")]
    [InlineData("a gradient, its comments and strings", "<style>/* a; } */ .a { font-family: \"Open Sans\", sans-serif; fill: url( '#g' ) } @media print { .a { fill: red } }</style><linearGradient id=\"g\"><stop stop-color=\"#00ff00\"/></linearGradient><rect class=\"a\" width=\"40\" height=\"40\"/>")]
    [InlineData("an attribute with a second colour", "<rect width=\"40\" height=\"40\" fill=\"url(#none) #00ff00\"/>")]
    [InlineData("a name of its own", "<style>svg { --c: #00ff00 }</style><rect width=\"40\" height=\"40\" fill=\"var(--c)\"/>")]
    [InlineData("one that moves", "<rect width=\"40\" height=\"40\" fill=\"#00ff00\"><animate attributeName=\"opacity\" from=\"0\" to=\"1\" dur=\"1s\"/></rect>")]
    public async Task WhatDrawingsAskIsDrawn(string what, string drawn)
    {
        (SvgPicture? picture, string? why) = await SvgPicture.ReadAsync($"<svg {Svg} width=\"40\" height=\"40\">{drawn}</svg>", null, null);
        Assert.True(why is null, $"{what}: {why}");
        Assert.Null(picture!.LeftOut);
        Assert.True(MiddleOf(picture) == new SKColor(0, 255, 0), $"{what} was drawn {MiddleOf(picture)}");
    }

    [Fact]
    public void OneAddressAloneIsLeftOfAnElementsTwoAndNoneIsAskedOfAnotherMachine()
    {
        string file = Path.Combine(root, "logo.svg");
        foreach (string name in (string[])["image", "feImage", "use"])
        {
            (System.Xml.Linq.XDocument? document, string? why) = new SvgGuard(file, root).Read($"<svg {Svg}><g id=\"a\"/><{name} xlink:href=\"/etc/hostname\" href=\"#a\"/></svg>");
            Assert.Null(why);
            Assert.DoesNotContain("hostname", document!.ToString(), StringComparison.Ordinal);
            Assert.Equal("#a", SvgGuard.AddressOf(document.Root!.Elements().Last())!.Value);
        }

        string up = string.Concat(Enumerable.Repeat("../", 40));
        Directory.CreateDirectory(Path.Combine(root, "art"));
        File.WriteAllText(Path.Combine(root, "art", "a.txt"), "a");
        string open = PathNames.Canonical(root);
        Assert.Equal(Path.Combine(open, "art", "a.txt"), InsidePaths.Resolved(Path.Join(root, "art/../art/a.txt"), open));
        if (OperatingSystem.IsWindows())
        {
            Assert.Null(InsidePaths.Resolved(@"\\example.invalid\share\a", open));
            return;
        }
        // Each would be asked of the machine it names merely by its links being resolved.
        Assert.Null(InsidePaths.Resolved(Path.Join(root, up, "net/example.invalid/a.png"), open));
        File.CreateSymbolicLink(Path.Combine(root, "away"), "/net/example.invalid");
        File.CreateSymbolicLink(Path.Combine(root, "climbs"), $"{up}net/example.invalid/a.png");
        File.CreateSymbolicLink(Path.Combine(root, "through"), "away/a.png");
        Assert.All((string[])["away", "away/a.png", "climbs", "through"], link => Assert.Null(InsidePaths.Resolved(Path.Join(root, link), open)));
        if (OperatingSystem.IsLinux())
        {
            File.CreateSymbolicLink(Path.Combine(root, "around"), "/proc/self/root/net/example.invalid/a.png");
            Assert.Null(InsidePaths.Resolved(Path.Join(root, "around"), open));
        }
        // Links inside the folder lead where they did.
        File.CreateSymbolicLink(Path.Combine(root, "b.txt"), "art/a.txt");
        Directory.CreateSymbolicLink(Path.Combine(root, "pictures"), Path.Combine(root, "art"));
        Assert.All((string[])["b.txt", "pictures/a.txt"], link => Assert.Equal(Path.Combine(open, "art", "a.txt"), InsidePaths.Resolved(Path.Join(root, link), open)));
        File.CreateSymbolicLink(Path.Combine(root, "round"), "round");
        Assert.Null(InsidePaths.Resolved(Path.Join(root, "round"), open));
    }

    [AvaloniaFact]
    public async Task APictureThatUnpacksToTooMuchIsLeftOutAndOneTooSlowGivenUp()
    {
        // A small PNG of a header that says 60,000 by 60,000.
        byte[] bomb = Green();
        bomb.AsSpan(16, 8).Clear();
        (bomb[18], bomb[19], bomb[22], bomb[23]) = (0xEA, 0x60, 0xEA, 0x60);
        uint check = Crc(bomb.AsSpan(12, 17));
        (bomb[29], bomb[30], bomb[31], bomb[32]) = ((byte)(check >> 24), (byte)(check >> 16), (byte)(check >> 8), (byte)check);
        (SvgPicture? picture, _) = await SvgPicture.ReadAsync($"<svg {Svg} width=\"9\" height=\"9\"><rect width=\"9\" height=\"9\"/><image width=\"9\" height=\"9\" href=\"data:image/png;base64,{Convert.ToBase64String(bomb)}\"/></svg>", null, null);
        Assert.Equal("Not drawn: a picture in its text, no picture that could be read", picture!.LeftOut);

        using CancellationTokenSource closed = new();
        await closed.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => SvgPicture.ReadAsync($"<svg {Svg} width=\"9\" height=\"9\"/>", null, null, closed.Token));

        TimeSpan limit = SvgPicture.Limit;
        SvgPicture.Limit = TimeSpan.Zero;
        try
        {
            Assert.Equal((null, "The SVG takes too long to draw"), await SvgPicture.ReadAsync($"<svg {Svg} width=\"9\" height=\"9\"><rect width=\"9\" height=\"9\"/></svg>", null, null));
        }
        finally
        {
            SvgPicture.Limit = limit;
        }
    }

    [AvaloniaFact]
    public async Task ThePreviewIsZoomedByItsKeysAndSharp()
    {
        string file = Path.Combine(root, "logo.svg");
        SvgPreview preview = new();
        Window window = new() { Width = 400, Height = 300, Content = preview };
        window.Show();
        try
        {
            preview.Follow(new Passenger.Text.TextDocument($"<svg {Svg} width=\"1000\" height=\"500\"><rect width=\"1000\" height=\"500\" fill=\"#00ff00\"/></svg>"), file, root);
            await Wait.UntilAsync(() => preview.Picture is not null);
            window.UpdateLayout();
            // Fitted to its room at first, never enlarged.
            Assert.InRange(preview.Zoomed.Zoom, 0.2, 0.4);
            preview.Focus();
            Press(Key.OemQuestion);
            Assert.Equal(1, preview.Zoomed.Zoom);
            Press(Key.OemPlus);
            Assert.Equal(1.25, preview.Zoomed.Zoom);
            Press(Key.OemMinus);
            Press(Key.OemMinus);
            Assert.Equal(0.75, preview.Zoomed.Zoom);
            Assert.True(preview.TakesKey(new KeyEventArgs { Key = Key.OemPlus, KeyModifiers = Command }));
            Assert.False(preview.TakesKey(new KeyEventArgs { Key = Key.A, KeyModifiers = Command }));

            // One slow to draw enlarged is enlarged no further than it is drawn in time.
            preview.Zoomed.MostZoom = 4;
            for (int i = 0; i < 20; i++)
            {
                Press(Key.OemPlus);
            }
            Assert.Equal(4, preview.Zoomed.Zoom);

            preview.Follow(null, null, null);
            Assert.Null(preview.Picture);
        }
        finally
        {
            window.Close();
        }

        void Press(Key key) => window.KeyPress(key, OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control, PhysicalKey.None, null);
    }

    private static KeyModifiers Command => OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;

    /// <summary>The colour the picture draws in its middle, through a frame of a window's.</summary>
    private static SKColor MiddleOf(SvgPicture picture)
    {
        Window window = new() { Width = 40, Height = 40, Content = new Image { Source = picture, Width = 40, Height = 40 } };
        window.Show();
        try
        {
            using WriteableBitmap frame = window.CaptureRenderedFrame()!;
            using MemoryStream png = new();
            frame.Save(png, PngBitmapEncoderOptions.Default);
            using SKBitmap read = SKBitmap.Decode(png.ToArray());
            return read.GetPixel(read.Width / 2, read.Height / 2);
        }
        finally
        {
            window.Close();
        }
    }

    private static byte[] Green()
    {
        using SKBitmap bitmap = new(4, 4);
        bitmap.Erase(new SKColor(0, 255, 0));
        using SKData png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return png.ToArray();
    }

    private static uint Crc(ReadOnlySpan<byte> bytes)
    {
        uint crc = 0xFFFFFFFF;
        foreach (byte one in bytes)
        {
            crc ^= one;
            for (int bit = 0; bit < 8; bit++)
            {
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320 : crc >> 1;
            }
        }
        return ~crc;
    }
}
