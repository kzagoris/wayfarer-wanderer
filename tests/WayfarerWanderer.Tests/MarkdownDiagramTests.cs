using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Meziantou.Framework.VectorGraphics;
using Passenger.Text;
using SkiaSharp;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Previews;

namespace WayfarerWanderer.Tests;

/// <summary>A Markdown preview's Mermaid diagrams: each drawn in the theme's colours or its code with why, only the one
/// changed drawn again, its place held as it is typed, a hostile one bounded and reaching nothing, its words readable at any
/// width and size and in either look. Adapted from Passenger's MarkdownDiagramTests.</summary>
public sealed class MarkdownDiagramTests : IDisposable
{
    private readonly string root = TestFolders.Create("wayfarer-mermaid-");

    public void Dispose() => TestFolders.Delete(root);

    [AvaloniaFact]
    public async Task DiagramsAreDrawnAndOneThatDoesNotReadShowsItsCodeWithWhy()
    {
        await OnPageAsync("""
            Intro.

            ```java
            class A {}
            ```

            ```mermaid
            flowchart LR
                A[Start] --> B{Check}
                B -->|ok| C[Done]
            ```

            ```Mermaid
            sequenceDiagram
                Alice->>Bob: Hello
            ```

            ```mermaid
            flowchart LR
                Broken -->
            ```
            """, async (window, preview) =>
        {
            MarkdownDiagram[] diagrams = Diagrams(preview);
            Assert.Equal(3, diagrams.Length);
            Assert.Equal(3, preview.DiagramsRendered);
            Assert.All(diagrams[..2], d => Assert.True(d.Picture is { Size: { Width: > 0, Height: > 0 }, LeftOut: null } && d.Problem is null, d.Problem));
            Image drawn = diagrams[0].GetLogicalDescendants().OfType<Image>().Single();
            Assert.StartsWith("Mermaid diagram: ", AutomationProperties.GetName(drawn));
            Assert.Contains("Check", diagrams[0].Said);
            Assert.Null(diagrams[2].Picture);
            Assert.StartsWith("This diagram doesn't read. Line 2, column ", diagrams[2].Problem);
            Assert.Contains("Broken -->", CodeOf(diagrams[2]));

            // The other look draws each again; coming back draws none.
            SvgPicture first = diagrams[0].Picture!;
            ThemeVariant? variant = Application.Current!.RequestedThemeVariant;
            try
            {
                Application.Current.RequestedThemeVariant = window.ActualThemeVariant == ThemeVariant.Light ? ThemeVariant.Dark : ThemeVariant.Light;
                await Wait.UntilAsync(() => preview.DiagramsRendered == 6 && diagrams[0].Picture is { } other && other != first && diagrams[1].Picture is not null);
            }
            finally
            {
                Application.Current.RequestedThemeVariant = variant;
            }
            await Wait.UntilAsync(() => diagrams[0].Picture == first);
            Assert.Equal(6, preview.DiagramsRendered);

            // Another block's text draws no diagram again, a diagram's its own alone.
            Rewrite(window, "Intro.", "Another.");
            await Wait.UntilAsync(() => preview.Text.Contains("Another."));
            Assert.Equal(diagrams, Diagrams(preview));
            Rewrite(window, "A[Start]", "A[Begin]");
            await Wait.UntilAsync(() => diagrams[0].Said.Contains("Begin"));
            Assert.Equal(diagrams, Diagrams(preview));
            Assert.Equal(7, preview.DiagramsRendered);
        });
    }

    [AvaloniaFact]
    public async Task ADiagramHalfTypedKeepsItsPictureAndThePageUnderIt()
    {
        await OnPageAsync("```mermaid\nflowchart TD\n    A[Start] --> B[Done]\n```\n\nUnder it.\n", async (window, preview) =>
        {
            MarkdownDiagram diagram = Diagrams(preview).Single();
            SvgPicture first = diagram.Picture!;
            MarkdownText under = preview.Blocks.Single(b => b.Shown == "Under it.");
            window.UpdateLayout();
            Point? before = under.TranslatePoint(default, preview);

            Rewrite(window, "B[Done]", "B[Done");
            await Wait.UntilAsync(() => diagram.Problem is not null);
            window.UpdateLayout();
            Assert.Same(diagram, Diagrams(preview).Single());
            Assert.Same(first, diagram.Picture);
            Assert.Null(CodeOf(diagram));
            Assert.Equal(before, under.TranslatePoint(default, preview));

            Rewrite(window, "B[Done", "B[Finished]");
            await Wait.UntilAsync(() => diagram.Said.Contains("Finished"));
            Assert.Null(diagram.Problem);
            Assert.NotSame(first, diagram.Picture);
        });
    }

    [AvaloniaFact]
    public async Task AWideDiagramStaysReadableInsideThePageAndFollowsThePagesWords()
    {
        string chain = string.Join('\n', Enumerable.Range(0, 30).Select(i => $"    N{i}[Step {i}] --> N{i + 1}[Step {i + 1}]"));
        await OnPageAsync($"```mermaid\nflowchart LR\n{chain}\n```\n", (window, preview) =>
        {
            MarkdownDiagram diagram = Diagrams(preview).Single();
            window.UpdateLayout();
            double whole = diagram.Picture!.Size.Width;
            Assert.True(diagram.Bounds.Width <= preview.Bounds.Width);
            Assert.True(diagram.DrawnSize.Width >= whole * 0.55, $"{whole:0} wide is shrunk to {diagram.DrawnSize.Width:0}");
            double before = diagram.DrawnSize.Width;
            Application app = Application.Current!;
            double size = (double)app.FindResource(MarkdownSizes.WordsKey)!;
            try
            {
                MarkdownSizes.UseSize(app, size * 2);
                window.UpdateLayout();
                Assert.Equal(before * 2, diagram.DrawnSize.Width, 1.0);
                Assert.Equal(1, preview.DiagramsRendered);
            }
            finally
            {
                MarkdownSizes.UseSize(app, size);
            }
            return Task.CompletedTask;
        });
    }

    /// <summary>Every kind of diagram reaches the page through the SVG guard, which leaves out nothing they are made of.</summary>
    [AvaloniaFact]
    public async Task EveryKindOfDiagramIsDrawnWhole()
    {
        foreach ((string kind, string text) in Kinds)
        {
            MermaidRender drawn = await MermaidDrawings.RenderAsync(text, Look(dark: true), TestContext.Current.CancellationToken);
            Assert.True(drawn.Picture is { LeftOut: null, Size: { Width: > 20, Height: > 20 } }, $"{kind}: {drawn.Problem ?? drawn.Picture?.LeftOut ?? "too small"}");
            Assert.True(Inks(drawn.Picture!) > 1, $"{kind} is blank");
        }
    }

    /// <summary>A text that asks for more than a picture is drawn without it, reaching nothing outside itself.</summary>
    [AvaloniaFact]
    public async Task WhatADiagramNamesElsewhereIsNeitherFetchedNorOpened()
    {
        MermaidRender drawn = await MermaidDrawings.RenderAsync("""
            %%{init: {"securityLevel": "loose", "themeCSS": "@import url(https://example.invalid/x.css)", "fontFamily": "url(https://example.invalid/f)"}}%%
            flowchart LR
                A["<img src='https://example.invalid/a.png'>Asks"] --> B[Plain]
                click A href "https://example.invalid" _blank
                click B call run()
                style B fill:url(https://example.invalid/b.png)
            """, Look(dark: true), TestContext.Current.CancellationToken);
        Assert.True(drawn.Picture is not null, drawn.Problem);
        Assert.Null(drawn.Picture!.LeftOut);
        Assert.DoesNotContain("example.invalid", drawn.Said);
    }

    /// <summary>Texts made to cost: each is drawn or refused, within its time.</summary>
    [AvaloniaFact]
    public async Task ACostlyDiagramIsRefusedInItsTime()
    {
        string ids = string.Join(" & ", Enumerable.Range(0, 2000).Select(i => $"a{i}"));
        string aliases = "a: &a [x,x,x,x,x,x,x,x,x]\n" + string.Concat(Enumerable.Range(1, 12).Select(i => $"{(char)('a' + i)}: &{(char)('a' + i)} [{string.Join(',', Enumerable.Repeat($"*{(char)('a' + i - 1)}", 9))}]\n"));
        (string Name, string Text)[] hostile =
        [
            ("one word", $"flowchart LR\n    A[\"{new string('w', 40_000)}\"] --> B"),
            ("too long", $"flowchart LR\n{new string(' ', 50_005)}A --> B"),
            ("fan", $"flowchart LR\n {ids} --> {ids}"),
            ("nested", "flowchart LR\n" + string.Concat(Enumerable.Range(0, 2000).Select(i => $"subgraph s{i}\n")) + "A"),
            ("aliases", $"---\n{aliases}title: *m\n---\nflowchart LR\n A --> B"),
            ("ticks", "gantt\n dateFormat YYYY-MM-DD\n tickInterval 1millisecond\n section S\n A :a, 0001-01-01, 9999-12-31"),
            ("bits", "packet-beta\n0-2147483647: \"x\""),
            ("chart", "xychart-beta\n x-axis 0 --> 1e300\n y-axis -1e300 --> 1e300\n line [1e300, -1e300, 1]"),
            ("pie", "pie\n" + string.Concat(Enumerable.Range(0, 5000).Select(i => $"\"{i}\": 1\n"))),
            ("sankey", "sankey-beta\n\n" + string.Concat(Enumerable.Range(0, 3000).Select(i => $"a{i},b{i},1\n"))),
            ("sequence", "sequenceDiagram\n" + string.Concat(Enumerable.Range(0, 4000).Select(i => $"a{i}->>b:x\n"))),
            ("tangle", "flowchart TD\n" + string.Concat(Enumerable.Range(0, 500).Select(i => $"n{i * 7919 % 251}[A node of some words {i}] --> n{i * 104729 % 257}\n"))),
            ("messages", "sequenceDiagram\n" + string.Concat(Enumerable.Range(0, 3000).Select(i => $"a{i % 9}->>b:x {i}\n"))),
            ("tasks", "gantt\n dateFormat YYYY-MM-DD\n" + string.Concat(Enumerable.Range(0, 1900).Select(i => $"T{i} :2026-01-01, {i}d\n"))),
            ("commits", "gitGraph\n" + string.Concat(Enumerable.Repeat("commit\n", 2000))),
            ("states", "stateDiagram-v2\n" + string.Concat(Enumerable.Range(0, 490).Select(i => $"s{i} --> s{i * 31 % 97}: goes {i}\n"))),
            ("classes", "classDiagram\n" + string.Concat(Enumerable.Range(0, 1900).Select(i => $"class C{i}\n"))),
            ("mindmap", "mindmap\n" + string.Concat(Enumerable.Range(0, 250).Select(i => new string(' ', i) + $"n{i}\n"))),
        ];
        foreach ((string name, string text) in hostile)
        {
            long started = System.Diagnostics.Stopwatch.GetTimestamp();
            long before = GC.GetTotalAllocatedBytes();
            MermaidRender drawn = await MermaidDrawings.RenderAsync(text, Look(dark: false), TestContext.Current.CancellationToken);
            TimeSpan took = System.Diagnostics.Stopwatch.GetElapsedTime(started);
            string how = $"{name}: {took.TotalSeconds:0.0} s, {(GC.GetTotalAllocatedBytes() - before) >> 20} MB, {drawn.Problem ?? $"drawn {drawn.Picture!.Size}"}";
            Assert.True(drawn.Picture is null != drawn.Problem is null, how);
            Assert.True(took < MermaidDrawings.Limit + SvgPicture.Limit + TimeSpan.FromSeconds(5), how);
        }
        // Nothing given up is in the way of the next.
        await DrawnAgainAsync();
    }

    /// <summary>One given up says so and leaves the next its turn; one whose page goes ends with it.</summary>
    [AvaloniaFact]
    public async Task ADiagramPastItsTimeIsGivenUp()
    {
        TimeSpan was = MermaidDrawings.Limit;
        try
        {
            MermaidDrawings.Limit = TimeSpan.Zero;
            string text = "flowchart LR\n" + string.Join('\n', Enumerable.Range(0, 200).Select(i => $"N{i}[Step {i}] --> N{i + 1}"));
            Assert.Equal("This diagram takes too long to draw", (await MermaidDrawings.RenderAsync(text, Look(dark: true), TestContext.Current.CancellationToken)).Problem);
        }
        finally
        {
            MermaidDrawings.Limit = was;
        }
        await DrawnAgainAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => MermaidDrawings.RenderAsync("flowchart LR\n A --> B", Look(dark: true), new CancellationToken(true)));
    }

    /// <summary>A node its text fills orange has words that read on it, in either look.</summary>
    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ADiagramsWordsReadOnWhateverIsUnderThem(bool dark)
    {
        MermaidRender drawn = await MermaidDrawings.RenderAsync("flowchart LR\n    A[MMMMMMMM]\n    style A fill:#f96", Look(dark), TestContext.Current.CancellationToken);
        using SKBitmap pixels = PixelsOf(drawn.Picture!);
        double most = 1;
        for (int y = pixels.Height * 2 / 5; y < pixels.Height * 3 / 5; y++)
        {
            for (int x = pixels.Width / 4; x < pixels.Width * 3 / 4; x++)
            {
                most = Math.Max(most, ThemeColours.Ratio((uint)pixels.GetPixel(x, y), 0xFFFF9966));
            }
        }
        Assert.True(most >= 4.5, $"{most:0.0}:1");
    }

    private static readonly (string Kind, string Text)[] Kinds =
    [
        ("flowchart", "flowchart TD\n subgraph one\n A([Start]) -.-> B{{Hex}}\n end\n B ==> C[(Data)]\n linkStyle 0 stroke:#f00"),
        ("sequence", "sequenceDiagram\n autonumber\n actor A\n A->>+B: Ask\n Note over A,B: Both\n loop Every day\n B-->>-A: Say\n end"),
        ("class", "classDiagram\n Animal <|-- Duck\n Animal : +int age\n class Duck{\n +swim()\n }"),
        ("state", "stateDiagram-v2\n [*] --> Still\n Still --> Moving\n state Moving {\n Slow --> Fast\n }\n Moving --> [*]"),
        ("er", "erDiagram\n CUSTOMER ||--o{ ORDER : places\n ORDER {\n int id PK\n }"),
        ("gantt", "gantt\n title Plan\n dateFormat YYYY-MM-DD\n section One\n Build :a1, 2026-01-01, 30d\n Ship :after a1, 20d"),
        ("pie", "pie title Pets\n \"Dogs\" : 386\n \"Cats\" : 85"),
        ("journey", "journey\n title Day\n section Work\n Make tea: 5: Me\n Work: 1: Me, Cat"),
        ("git", "gitGraph\n commit\n branch develop\n commit id: \"x\"\n checkout main\n merge develop"),
        ("mindmap", "mindmap\n root((Map))\n  One\n   Two\n  Three"),
        ("timeline", "timeline\n title History\n 2002 : LinkedIn\n 2004 : Facebook : Google"),
        ("quadrant", "quadrantChart\n x-axis Low --> High\n y-axis Bad --> Good\n A: [0.3, 0.6]"),
        ("xychart", "xychart-beta\n x-axis [jan, feb, mar]\n bar [5, 6, 7]\n line [5, 6, 7]"),
        ("sankey", "sankey-beta\n\nA,B,10\nA,C,5"),
        ("requirement", "requirementDiagram\n requirement test_req {\n id: 1\n text: the text\n risk: high\n verifymethod: test\n }\n element test_entity {\n type: simulation\n }\n test_entity - satisfies -> test_req"),
    ];

    /// <summary>Waits until what was given up has ended and a plain diagram is drawn.</summary>
    private static async Task DrawnAgainAsync()
    {
        for (int turn = 0; (await MermaidDrawings.RenderAsync("flowchart LR\n A --> B", Look(dark: true))).Problem is { } why; turn++)
        {
            Assert.True(turn < 100, why);
            await Wait.ForAsync(TimeSpan.FromMilliseconds(50), "a layout given up ends");
        }
    }

    private static MermaidTheme Look(bool dark) => MermaidTheme.Of(dark, WindowFonts.Carried.Name, (_, otherwise) => otherwise);

    private static MarkdownDiagram[] Diagrams(MarkdownPreview preview) => [.. preview.GetLogicalDescendants().OfType<MarkdownDiagram>()];

    /// <summary>The code a diagram shows in place of its picture; null for none.</summary>
    private static string? CodeOf(MarkdownDiagram diagram) =>
        diagram.GetLogicalDescendants().OfType<SelectableTextBlock>().SingleOrDefault() is { } code
            ? string.Concat(code.Inlines!.OfType<Avalonia.Controls.Documents.Run>().Select(r => r.Text)) : null;

    private static void Rewrite(EditorWindow window, string from, string to)
    {
        TextDocument text = window.Editor.Document;
        text.Edit([new TextEdit(text.Snapshot.ToString().IndexOf(from, StringComparison.Ordinal), from.Length, to)], SelectionSet.Single(0), SelectionSet.Single(0));
    }

    private static int Inks(SvgPicture picture)
    {
        using SKBitmap pixels = PixelsOf(picture);
        return pixels.Pixels.Distinct().Take(3).Count();
    }

    private static SKBitmap PixelsOf(SvgPicture picture)
    {
        Size size = picture.Size;
        using RenderTargetBitmap drawn = new(new PixelSize(Math.Max(1, (int)size.Width), Math.Max(1, (int)size.Height)));
        using (DrawingContext context = drawn.CreateDrawingContext())
        {
            picture.Draw(context, new Rect(size), new Rect(size));
        }
        using MemoryStream png = new();
        drawn.Save(png, PngBitmapEncoderOptions.Default);
        return SKBitmap.Decode(png.ToArray());
    }

    private async Task OnPageAsync(string page, Func<EditorWindow, MarkdownPreview, Task> act)
    {
        string file = Path.Combine(root, "page.md");
        File.WriteAllText(file, page.ReplaceLineEndings("\n"));
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Width = 1400;
        window.Height = 900;
        window.Show();
        try
        {
            await window.OpenWorkspaceAsync(root, TestContext.Current.CancellationToken);
            window.OpenSource(file);
            MarkdownPreview preview = window.MarkdownPreview;
            await Wait.UntilAsync(() => preview.Drawn > 0 && Diagrams(preview) is { Length: > 0 } drawn && drawn.All(d => d.Picture is not null || d.Problem is not null),
                "the diagrams", () => string.Join("; ", Diagrams(preview).Select(d => d.Problem ?? (d.Picture is null ? "not yet" : "drawn"))));
            await act(window, preview);
        }
        finally
        {
            window.Close();
        }
    }
}
