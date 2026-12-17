using System.Diagnostics;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Passenger.Editor;
using Passenger.Text;
using SkiaSharp;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Shell.Languages;

namespace WayfarerWanderer.Tests;

public sealed class SyntaxColourTests
{
    [Theory]
    [InlineData("src/main/java/demo/Main.java", "java")]
    [InlineData("build.gradle.kts", "kotlin")]
    [InlineData("src/main/kotlin/App.kt", "kotlin")]
    [InlineData("build.gradle", "groovy")]
    [InlineData("Jenkinsfile", "groovy")]
    [InlineData("pom.xml", "xml")]
    [InlineData("app.iml", "xml")]
    [InlineData("application.yml", "yaml")]
    [InlineData("gradle.properties", "properties")]
    [InlineData(".editorconfig", "properties")]
    [InlineData("package.json", "json")]
    [InlineData("README.md", "markdown")]
    [InlineData("gradlew", "shellscript")]
    [InlineData("mvnw", "shellscript")]
    [InlineData(".gitignore", "ignore")]
    [InlineData(".gitattributes", "gitattributes")]
    [InlineData("src/main/resources/db/migration/V1__init.sql", "sql")]
    [InlineData("src/main/resources/templates/index.html", "html")]
    [InlineData("page.HTM", "html")]
    [InlineData("styles.css", "css")]
    [InlineData("theme.scss", "scss")]
    [InlineData("theme.less", "less")]
    [InlineData("app.js", "javascript")]
    [InlineData("app.mjs", "javascript")]
    [InlineData("app.cjs", "javascript")]
    [InlineData("App.jsx", "javascript")]
    [InlineData("app.ts", "typescript")]
    [InlineData("app.mts", "typescript")]
    [InlineData("app.cts", "typescript")]
    [InlineData("App.tsx", "typescriptreact")]
    [InlineData("Dockerfile", "dockerfile")]
    [InlineData("src/main/docker/Dockerfile.jvm", "dockerfile")]
    [InlineData("Containerfile", "dockerfile")]
    [InlineData("Containerfile.dev", "dockerfile")]
    [InlineData("app.dockerfile", "dockerfile")]
    [InlineData("src/main/java/demo/Dockerfile.java", "java")]
    [InlineData("Dockerfile.md", "markdown")]
    [InlineData("Dockerfile.dockerignore", "ignore")]
    [InlineData(".dockerignore", "ignore")]
    [InlineData("notes.txt", "plaintext")]
    [InlineData("Main.class", "plaintext")]
    public void FilesAreInTheirLanguage(string path, string id) => Assert.Equal(id, Language.ForPath(path).Id);

    [Fact]
    public void EveryLanguageIsOneAThemeCanName() =>
        Assert.All(Language.Every, language => Assert.Contains(language.Id, LanguageIds.All));

    [Theory]
    [InlineData("Main.java", "public class Main { int count = 42; } // done", "class", TokenKind.Keyword)]
    [InlineData("Main.java", "public class Main { int count = 42; } // done", "42", TokenKind.Number)]
    [InlineData("Main.java", "public class Main { int count = 42; } // done", "// done", TokenKind.Comment)]
    [InlineData("App.kt", "fun main() { val greeting = \"hello\" }", "\"hello\"", TokenKind.String)]
    [InlineData("App.kt", "fun main() { val greeting = \"hello\" }", "fun", TokenKind.Keyword)]
    [InlineData("build.gradle", "plugins { id 'java' } // build", "// build", TokenKind.Comment)]
    [InlineData("build.gradle", "plugins { id 'java' } // build", "'java'", TokenKind.String)]
    [InlineData("pom.xml", "<project><artifactId>demo</artifactId></project>", "artifactId", TokenKind.Tag)]
    [InlineData("package.json", "{ \"name\": \"demo\" }", "\"name\"", TokenKind.JsonKey)]
    [InlineData("package.json", "{\"key\": [[{}]]}", "[", TokenKind.Brace2)]
    [InlineData("application.yml", "key: {items: [1, 2]}", "]", TokenKind.Brace2)]
    [InlineData("gradlew", "{ (echo ok); }", ")", TokenKind.Brace2)]
    [InlineData("application.yml", "server:\n  port: 8080 # web", "server", TokenKind.YamlKey)]
    [InlineData("application.yml", "server:\n  port: 8080 # web", "# web", TokenKind.Comment)]
    [InlineData("gradle.properties", "# memory\norg.gradle.jvmargs=-Xmx2g", "# memory", TokenKind.Comment)]
    [InlineData("README.md", "# Demo\n\nText", "Demo", TokenKind.Heading)]
    [InlineData("gradlew", "#!/bin/sh\necho \"starting\" # go", "\"starting\"", TokenKind.String)]
    [InlineData("V1__init.sql", "SELECT name FROM users WHERE id = 'x'; -- note", "SELECT", TokenKind.Keyword)]
    [InlineData("V1__init.sql", "SELECT name FROM users WHERE id = 'x'; -- note", "'x'", TokenKind.String)]
    [InlineData("V1__init.sql", "SELECT name FROM users WHERE id = 'x'; -- note", "-- note", TokenKind.Comment)]
    [InlineData("V1__init.sql", "/* a\nb */ SELECT 1", "/* a", TokenKind.Comment)]
    [InlineData("index.html", "<p class=\"lead\">Hi &amp; bye</p><!-- note -->", "p", TokenKind.Tag)]
    [InlineData("index.html", "<p class=\"lead\">Hi &amp; bye</p><!-- note -->", "class", TokenKind.AttributeName)]
    [InlineData("index.html", "<p class=\"lead\">Hi &amp; bye</p><!-- note -->", "\"lead\"", TokenKind.AttributeValue)]
    [InlineData("index.html", "<p class=\"lead\">Hi &amp; bye</p><!-- note -->", "&amp;", TokenKind.Entity)]
    [InlineData("index.html", "<p class=\"lead\">Hi &amp; bye</p><!-- note -->", "<!-- note -->", TokenKind.Comment)]
    [InlineData("styles.css", ".lead { color: red; } /* note */", ".lead", TokenKind.Tag)]
    [InlineData("styles.css", ".lead { color: red; } /* note */", "color", TokenKind.Keyword)]
    [InlineData("styles.css", ".lead { content: \"x\"; } /* note */", "\"x\"", TokenKind.String)]
    [InlineData("styles.css", ".lead { color: red; } /* note */", "/* note */", TokenKind.Comment)]
    [InlineData("theme.scss", "$gap: 4px; // note", "$gap", TokenKind.Field)]
    [InlineData("theme.scss", "$gap: 4px; // note", "// note", TokenKind.Comment)]
    [InlineData("theme.scss", "/// @param {Number} $n\n@mixin pad($n) { padding: $n; }", "/// @param", TokenKind.Comment)]
    [InlineData("theme.scss", "@import 'base';", "@import", TokenKind.Keyword)]
    [InlineData("theme.less", "@gap: 4px; // note", "@gap", TokenKind.Field)]
    [InlineData("theme.less", "@gap: 4px; // note", "// note", TokenKind.Comment)]
    [InlineData("app.js", "const name = 'demo'; // note", "const", TokenKind.Keyword)]
    [InlineData("app.js", "const name = 'demo'; // note", "'demo'", TokenKind.String)]
    [InlineData("app.js", "const name = 'demo'; // note", "// note", TokenKind.Comment)]
    [InlineData("app.ts", "interface Shape { size: number } // note", "interface", TokenKind.Keyword)]
    [InlineData("app.ts", "let n: string = `a${1}`; // note", "`a", TokenKind.String)]
    [InlineData("app.ts", "interface Shape { size: number } // note", "// note", TokenKind.Comment)]
    [InlineData("App.tsx", "const e = <div className=\"x\">{label}</div>; // note", "div", TokenKind.Tag)]
    [InlineData("App.tsx", "const e = <div className=\"x\">{label}</div>; // note", "\"x\"", TokenKind.String)]
    [InlineData("App.tsx", "const e = <div className=\"x\">{label}</div>; // note", "// note", TokenKind.Comment)]
    [InlineData("Dockerfile", "# base\nFROM eclipse-temurin:21\nRUN echo \"hi\"", "FROM", TokenKind.Keyword)]
    [InlineData("Dockerfile", "# base\nFROM eclipse-temurin:21\nRUN echo \"hi\"", "\"hi\"", TokenKind.String)]
    [InlineData("Dockerfile", "# base\nFROM eclipse-temurin:21\nRUN echo \"hi\"", "# base", TokenKind.Comment)]
    public async Task GrammarsColourTheirFiles(string path, string text, string needle, TokenKind kind)
    {
        TextDocument document = new(text);
        using var highlighter = Assert.IsType<TextMateHighlighter>(Highlighters.ForPath(path, document));
        await WaitForColours(highlighter, document.Snapshot);
        int start = text.IndexOf(needle, StringComparison.Ordinal);
        IReadOnlyList<SyntaxSpan> spans = highlighter.GetSpans(document.Snapshot, 0, text.Length);
        Assert.Contains(spans, span => span.Kind == kind && span.Start <= start && span.End >= start + needle.Length);
    }

    /// <summary>HTML's style and script in CSS's and JavaScript's colours, and Markdown's fences and HTML in theirs.</summary>
    [Theory]
    [InlineData("index.html", "<style>\np { color: red; }\n</style>\n<script>\nconst n = 'x'; // note\n</script>\n<p>done</p>",
        new[] { "color", "const", "'x'", "// note", "p>done" }, new[] { TokenKind.Keyword, TokenKind.Keyword, TokenKind.String, TokenKind.Comment, TokenKind.Tag })]
    [InlineData("index.html", "<div style=\"color: red\" onclick=\"go(1)\"><script type=\"module\">\nimport x from 'y';\n</script></div>",
        new[] { "import", "'y'", "div" }, new[] { TokenKind.Keyword, TokenKind.String, TokenKind.Tag })]
    [InlineData("README.md", "```sql\nSELECT 1 -- one\n```\n\n```js\nconst a = 'x';\n```\n\n```css\np { color: red }\n```\n\n```dockerfile\nFROM alpine\n```\n\nSome <b>bold</b> words.",
        new[] { "SELECT", "-- one", "const", "'x'", "color", "FROM", "b>bold" }, new[] { TokenKind.Keyword, TokenKind.Comment, TokenKind.Keyword, TokenKind.String, TokenKind.Keyword, TokenKind.Keyword, TokenKind.Tag })]
    [InlineData("README.md", "```html\n<p class=\"x\"><script>let y = 2;</script></p>\n```\n\n```ts\nlet t: number = 1;\n```",
        new[] { "class", "let y", "let t" }, new[] { TokenKind.AttributeName, TokenKind.Keyword, TokenKind.Keyword })]
    public async Task GrammarsColourTheGrammarsTheyHold(string path, string text, string[] needles, TokenKind[] kinds)
    {
        TextDocument document = new(text);
        using var highlighter = Assert.IsType<TextMateHighlighter>(Highlighters.ForPath(path, document));
        await WaitForColours(highlighter, document.Snapshot);
        IReadOnlyList<SyntaxSpan> spans = highlighter.GetSpans(document.Snapshot, 0, text.Length);
        for (int i = 0; i < needles.Length; i++)
        {
            int start = text.IndexOf(needles[i], StringComparison.Ordinal);
            // The first word of a needle ending in '>' is the one checked (p>done is the p of the tag before done).
            int length = needles[i].IndexOfAny([' ', '>']) is > 0 and var end ? end : needles[i].Length;
            Assert.True(spans.Any(span => span.Kind == kinds[i] && span.Start <= start && span.End >= start + length),
                $"{needles[i]} as {kinds[i]}: {string.Join(", ", spans.Where(s => s.End > start && s.Start < start + length).Select(s => s.Kind))}");
        }
    }

    /// <summary>A bracket in a string or a comment pairs with nothing; HTML's void elements close no tag, and its names pair
    /// in any case.</summary>
    [Fact]
    public async Task WebFilesPairTheirCodesBracketsAndTags()
    {
        const string script = "go('(', [1]) // )";
        TextDocument js = new(script);
        using (var highlighter = Assert.IsType<TextMateHighlighter>(Highlighters.ForPath("app.js", js)))
        {
            await WaitForColours(highlighter, js.Snapshot);
            Assert.Equal(script.IndexOf(')', StringComparison.Ordinal), highlighter.PairAt(js.Snapshot, 2)?.Matching.Start);
            Assert.Null(highlighter.PairAt(js.Snapshot, 4));
            Assert.Null(highlighter.PairAt(js.Snapshot, script.Length - 1));
        }

        const string page = "<DIV>\n  <br><img src=\"a.png\">\n  <p>text</p>\n</div>";
        TextDocument html = new(page);
        using var tags = Assert.IsType<TextMateHighlighter>(Highlighters.ForPath("index.html", html));
        await WaitForColours(tags, html.Snapshot);
        Assert.Equal(page.LastIndexOf("div", StringComparison.Ordinal), tags.TagPairAt(html.Snapshot, 1)?.Matching.Start);
        Assert.Equal(1, tags.TagPairAt(html.Snapshot, page.LastIndexOf("div", StringComparison.Ordinal))?.Matching.Start);
        Assert.Null(tags.TagPairAt(html.Snapshot, page.IndexOf("br", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("html", "html")]
    [InlineData("javascript", "javascript")]
    [InlineData("js", "javascript")]
    [InlineData("typescript", "typescript")]
    [InlineData("tsx", "typescriptreact")]
    [InlineData("sql", "sql")]
    [InlineData("scss", "scss")]
    [InlineData("docker", "dockerfile")]
    [InlineData("dockerfile", "dockerfile")]
    [InlineData("xhtml", "xml")]
    public void FencesAndCardsNameTheseLanguages(string info, string id) => Assert.Equal(id, QuickDocSyntax.LanguageOf(info)?.Id);

    [Theory]
    [InlineData("Demo.java")]
    [InlineData("Demo.kt")]
    [InlineData("build.gradle")]
    public async Task RainbowBracesFollowNestingAcrossEdits(string path)
    {
        const string prefix = "// {\n";
        const string body = "log(\"[\"); /* } */\ncall(\n  items[0]\n);";
        TextDocument document = new(prefix + body);
        using var highlighter = Assert.IsType<TextMateHighlighter>(Highlighters.ForPath(path, document));
        await Check(TokenKind.Brace2);

        document.Rewrite(0, prefix.Length, "{\n");
        await Check(TokenKind.Brace3);

        async Task Check(TokenKind expected)
        {
            TextSnapshot text = document.Snapshot;
            await WaitForColours(highlighter, text);
            int at = text.GetLineStart(3) + "  items".Length;
            Assert.Equal(new SyntaxSpan(at, 1, expected), Assert.Single(highlighter.GetSpans(text, at, 1)));
            Assert.Equal(new SyntaxSpan(at + 2, 1, expected), Assert.Single(highlighter.GetSpans(text, at + 2, 1)));
            Assert.Equal(at + 2, highlighter.PairAt(text, at)?.Matching.Start);
        }
    }

    internal static async Task WaitForColours(TextMateHighlighter highlighter, TextSnapshot text)
    {
        await Wait.UntilAsync(() => highlighter.HasRead(text) || highlighter.Failure is not null);
        Assert.Null(highlighter.Failure);
        Assert.True(highlighter.HasRead(text));
    }

    [Theory]
    [InlineData("pom.xml", "<project>\n  <dependencies>\n    <dependency/>\n  </dependencies>\n  <!-- a\n  b -->\n</project>", "...</project>", "...</dependencies>", "...-->")]
    [InlineData("package.json", "{\n  \"scripts\": [\n    \"build\"\n  ]\n}", "...}", "...]")]
    public async Task ScansFindFolds(string path, string text, params string[] placeholders)
    {
        TextDocument document = new(text);
        IFoldFinder finder = Highlighters.FoldsFor(Language.ForPath(path), document) ?? throw new InvalidOperationException($"No folds for {path}");
        try
        {
            await Wait.UntilAsync(() => finder.Folds.Count > 0);
            Assert.Equal(placeholders.Order(), finder.Folds.Select(f => f.Placeholder).Order());
        }
        finally
        {
            (finder as IDisposable)?.Dispose();
        }
    }

    [Fact]
    public void CodeFoldsByItsServerWhereItOffersRanges()
    {
        Assert.IsType<ServerFolds>(Highlighters.FoldsFor(Language.Java, new TextDocument("class A {\n}")));
        Assert.IsType<ServerFolds>(Highlighters.FoldsFor(Language.Kotlin, new TextDocument("class A {\n}")));
        Assert.Null(Highlighters.FoldsFor(Language.PlainText, new TextDocument("notes\n")));
        // No server reads these here, and XML's scan would take HTML's <br> for an element left open (docs/todo.md).
        Assert.All((Language[])[Language.Sql, Language.Html, Language.Css, Language.Scss, Language.Less, Language.JavaScript,
            Language.TypeScript, Language.TypeScriptReact, Language.Dockerfile],
            language => Assert.Null(Highlighters.FoldsFor(language, new TextDocument("a {\n}\n"))));
    }

    /// <summary>An HTML page, a stylesheet, a migration and a Dockerfile open coloured, are named in the status bar, and a
    /// line of each is commented with its language's marks and back.</summary>
    [AvaloniaTheory]
    [InlineData("index.html", "<p>Hello</p>\n<br>\n", "<!--", "-->", "HTML")]
    [InlineData("styles.css", "p { color: red; }\n", "/*", "*/", "CSS")]
    [InlineData("V1__init.sql", "SELECT 1;\n", "--", null, "SQL")]
    [InlineData("Dockerfile", "FROM alpine\n", "#", null, "Dockerfile")]
    [InlineData("App.tsx", "const a = <b/>;\n", "//", null, "TypeScript")]
    public void WebFilesOpenColouredAndComment(string name, string text, string start, string? end, string shown)
    {
        string folder = TestFolders.Create("wayfarer-web-");
        string path = Path.Combine(folder, name);
        File.WriteAllText(path, text);
        var window = EditorApplication.CreateWindow(null);
        window.Show();
        try
        {
            window.OpenSource(path);
            var highlighter = Assert.IsType<TextMateHighlighter>(window.Editor.Highlighter);
            Stopwatch waited = Stopwatch.StartNew();
            while (!highlighter.HasRead(window.Editor.Document.Snapshot) && highlighter.Failure is null && waited.Elapsed < TimeSpan.FromSeconds(30))
            {
                Dispatcher.UIThread.RunJobs();
                Wait.Pause();
            }
            Assert.Null(highlighter.Failure);
            Assert.NotEmpty(highlighter.GetSpans(window.Editor.Document.Snapshot, 0, text.Length));
            Assert.Equal(shown, window.LanguageShown);
            Assert.Empty(window.Editor.FoldRegions);

            window.Editor.Selections = SelectionSet.Single(1);
            Assert.True(window.Editor.TryExecute(Passenger.Editor.EditorActions.ToggleLineComment));
            string line = window.Editor.Document.Snapshot.GetLineText(0);
            Assert.StartsWith(start, line, StringComparison.Ordinal);
            if (end is not null)
            {
                Assert.EndsWith(end, line, StringComparison.Ordinal);
            }
            Assert.True(window.Editor.TryExecute(Passenger.Editor.EditorActions.ToggleLineComment));
            Assert.Equal(text, window.Editor.Document.Snapshot.ToString());
        }
        finally
        {
            window.Close();
            TestFolders.Delete(folder);
        }
    }

    /// <summary>A Java file opened in the window is shown in its grammar's colours, and a text file opened after it in none.</summary>
    [AvaloniaFact]
    public void OpenedFilesShowTheirLanguagesColours()
    {
        string source = Repo.At("tests/fixtures/jvm/maven/app/src/main/java/example/Main.java");
        string folder = TestFolders.Create("wayfarer-colours-");
        string notes = Path.Combine(folder, "notes.txt");
        File.WriteAllText(notes, "class is only a word here");
        var window = EditorApplication.CreateWindow(null);
        window.Width = 900;
        window.Height = 420;
        window.Show();
        try
        {
            window.OpenSource(source);
            var highlighter = Assert.IsType<TextMateHighlighter>(window.Editor.Highlighter);
            Stopwatch waited = Stopwatch.StartNew();
            while (!highlighter.HasRead(window.Editor.Document.Snapshot) && highlighter.Failure is null && waited.Elapsed < TimeSpan.FromSeconds(30))
            {
                Dispatcher.UIThread.RunJobs();
                Wait.Pause();
            }
            Assert.Null(highlighter.Failure);
            TextSnapshot text = window.Editor.Document.Snapshot;
            Assert.Contains(highlighter.GetSpans(text, 0, text.Length), span => span.Kind == TokenKind.Keyword);

            window.UpdateLayout();
            using var frame = window.CaptureRenderedFrame();
            Assert.NotNull(frame);
            string output = Environment.GetEnvironmentVariable("WAYFARER_TEST_OUTPUT") ??
                Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../test-results"));
            Directory.CreateDirectory(output);
            frame.Save(Path.Combine(output, "editor-java-colours.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);

            // Sample only the class opening brace while the same editor and document stay open.
            int brace = text.GetLineStart(2) + "public class Main ".Length;
            Assert.Equal('{', text[brace]);
            Point top = window.Editor.TranslatePoint(window.Editor.PointOf(brace), window)!.Value;
            Point end = window.Editor.PointOf(brace + 1);
            Point nextLine = window.Editor.PointOf(text.GetLineStart(3));
            int width = (int)Math.Ceiling(end.X - window.Editor.PointOf(brace).X);
            int height = (int)Math.Ceiling(nextLine.Y - window.Editor.PointOf(brace).Y);
            bool original = window.SettingsKept.Value.RainbowBraces;
            try
            {
                SKColor[] enabled = BracePixels(true);
                Assert.False(enabled.SequenceEqual(BracePixels(false)));
                Assert.Equal(enabled, BracePixels(true));
            }
            finally
            {
                window.SettingsKept.Update(s => s with { RainbowBraces = original });
            }

            SKColor[] BracePixels(bool enabled)
            {
                window.SettingsKept.Update(s => s with { RainbowBraces = enabled });
                Dispatcher.UIThread.RunJobs();
                using var captured = window.CaptureRenderedFrame();
                Assert.NotNull(captured);
                using MemoryStream png = new();
                captured.Save(png, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
                using SKBitmap pixels = SKBitmap.Decode(png.ToArray());
                return [.. from y in Enumerable.Range((int)top.Y, height)
                           from x in Enumerable.Range((int)top.X, width)
                           select pixels.GetPixel(x, y)];
            }

            window.OpenSource(notes);
            Assert.Null(window.Editor.Highlighter);
            window.OpenSource(source);
            Assert.Same(highlighter, window.Editor.Highlighter);

            // A POM's elements fold, and what was folded stays folded across a switch to another file and back.
            string pom = Repo.At("tests/fixtures/jvm/maven/pom.xml");
            window.OpenSource(pom);
            waited.Restart();
            while (window.Editor.FoldRegions.Count == 0 && waited.Elapsed < TimeSpan.FromSeconds(30))
            {
                Dispatcher.UIThread.RunJobs();
                Wait.Pause();
            }
            Assert.Contains(window.Editor.FoldRegions, region => region.Placeholder == "...</modules>");
            window.Editor.Decorations.SetFoldRegions([.. window.Editor.FoldRegions.Select(r => r with { Folded = r.Placeholder == "...</modules>" })]);
            window.OpenSource(source);
            Assert.Empty(window.Editor.FoldRegions);
            window.OpenSource(pom);
            Assert.Contains(window.Editor.FoldRegions, region => region.Placeholder == "...</modules>" && region.Folded);
            window.UpdateLayout();
            using var folded = window.CaptureRenderedFrame();
            Assert.NotNull(folded);
            folded.Save(Path.Combine(output, "editor-pom-folds.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
        }
        finally
        {
            window.Close();
            TestFolders.Delete(folder);
        }
    }
}
