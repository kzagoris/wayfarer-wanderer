using System.Diagnostics;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Passenger.Editor;
using Passenger.Core;
using Passenger.Text;
using Passenger.Vcs;
using SkiaSharp;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Shell.Languages;
using WayfarerWanderer.App.Shell.Vcs;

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
    [InlineData("orders.http", "http")]
    [InlineData("orders.rest", "http")]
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
    [InlineData("theme.scss", "@import 'base';", "'base'", TokenKind.String)]
    [InlineData("theme.less", "@gap: 4px; // note", "@gap", TokenKind.Field)]
    [InlineData("theme.less", "@gap: 4px; // note", "// note", TokenKind.Comment)]
    [InlineData("theme.less", "@import 'base';", "@import", TokenKind.Keyword)]
    [InlineData("theme.less", "@import 'base';", "'base'", TokenKind.String)]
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
    [InlineData("orders.http", "# list\nGET http://localhost/orders\nAccept: text/plain", "# list", TokenKind.Comment)]
    [InlineData("orders.http", "# list\nGET http://localhost/orders\nAccept: text/plain", "GET", TokenKind.Keyword)]
    public async Task GrammarsColourTheirFiles(string path, string text, string needle, TokenKind kind)
    {
        TextDocument document = new(text);
        using var highlighter = Assert.IsType<TextMateHighlighter>(Highlighters.ForPath(path, document));
        await WaitForColours(highlighter, document.Snapshot);
        int start = text.IndexOf(needle, StringComparison.Ordinal);
        IReadOnlyList<SyntaxSpan> spans = highlighter.GetSpans(document.Snapshot, 0, text.Length);
        Assert.Contains(spans, span => span.Kind == kind && span.Start <= start && span.End >= start + needle.Length);
    }

    /// <summary>HTML's style and script in CSS's and JavaScript's colours, an event attribute's script too (a style
    /// attribute's value stays a value, as upstream's grammar leaves it), and Markdown's fences and HTML in theirs.</summary>
    [Theory]
    [InlineData("index.html", "<style>\np { color: red; }\n</style>\n<script>\nconst n = 'x'; // note\n</script>\n<p>done</p>",
        new[] { "color", "const", "'x'", "// note", "p>done" }, new[] { TokenKind.Keyword, TokenKind.Keyword, TokenKind.String, TokenKind.Comment, TokenKind.Tag })]
    [InlineData("index.html", "<div style=\"color: red\" onclick=\"go(1)\"><script type=\"module\">\nimport x from 'y';\n</script></div>",
        new[] { "color", "go", "1", "import", "'y'", "div" }, new[] { TokenKind.AttributeValue, TokenKind.Method, TokenKind.Number, TokenKind.Keyword, TokenKind.String, TokenKind.Tag })]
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
    [InlineData("dockerfile", "dockerfile")]
    [InlineData("xhtml", "xml")]
    public void FencesAndCardsNameTheseLanguages(string info, string id) => Assert.Equal(id, QuickDocSyntax.LanguageOf(info)?.Id);

    /// <summary>A fence's word colours its block in the Markdown editor exactly where it does in the preview and the
    /// documentation cards.</summary>
    [Theory]
    [InlineData("javascript", "const a = 1;", "const")]
    [InlineData("node", "const a = 1;", "const")]
    [InlineData("typescript", "let t = 1;", "let")]
    [InlineData("dockerfile", "FROM alpine", "FROM")]
    [InlineData("docker", "FROM alpine", "FROM")]
    [InlineData("containerfile", "FROM alpine", "FROM")]
    public async Task MarkdownSourceColoursAFenceAsThePreviewDoes(string info, string code, string keyword)
    {
        string text = $"Text\n\n```{info}\n{code}\n```\n";
        TextDocument document = new(text);
        using var highlighter = Assert.IsType<TextMateHighlighter>(Highlighters.ForPath("README.md", document));
        await WaitForColours(highlighter, document.Snapshot);
        int start = text.IndexOf(keyword, StringComparison.Ordinal);
        bool coloured = highlighter.GetSpans(document.Snapshot, 0, text.Length)
            .Any(span => span.Kind == TokenKind.Keyword && span.Start <= start && span.End >= start + keyword.Length);
        Assert.Equal(QuickDocSyntax.LanguageOf(info) is not null, coloured);
        Assert.Equal(QuickDocSyntax.LanguageOf(info) is not null, QuickDocSyntax.Tokenize(code, QuickDocSyntax.LanguageOf(info))
            .Any(span => span.Kind == TokenKind.Keyword && span.Start == code.IndexOf(keyword, StringComparison.Ordinal)));
    }

    /// <summary>Block Comment takes off the comment a selection is or lies in, its own ends and no others: a selection
    /// running from one comment to another is wrapped whole, and a caret in the first takes off only the first.</summary>
    [Theory]
    [InlineData("Main.java", "/* first */ int x; /* last */")]
    [InlineData("V1__init.sql", "/* first */ DELETE FROM users; /* last */")]
    [InlineData("styles.css", "/* first */ p { color: red; } /* last */")]
    [InlineData("index.html", "<!-- first --> <b/> <!-- last -->")]
    public void BlockCommentTakesOffItsOwnEnds(string path, string text)
    {
        (string start, string end) = Assert.NotNull(Language.ForPath(path).BlockComment);
        Assert.Equal(start + text + end, Applied(text, TextEditing.ToggleBlockComment(new TextDocument(text).Snapshot,
            SelectionSet.Single(new Selection(0, text.Length)), start, end)));
        int first = text.IndexOf("first", StringComparison.Ordinal);
        Assert.Equal("first" + text[(text.IndexOf(end, StringComparison.Ordinal) + end.Length)..],
            Applied(text, TextEditing.ToggleBlockComment(new TextDocument(text).Snapshot, SelectionSet.Single(first + 2), start, end)));
    }

    /// <summary>Line Comment with a block comment's marks (CSS's, HTML's) takes off just what it put on, whatever each
    /// line's indent.</summary>
    [Theory]
    [InlineData("styles.css", "p {\n  color:red;\n    margin: 0;\n}")]
    [InlineData("styles.css", "  p {\n\tcolor:red;\n  }")]
    [InlineData("index.html", "<div>\n  <p>text</p>\n</div>")]
    public void LineCommentWithBlockMarksGoesBothWays(string path, string text)
    {
        (string start, string end) = Assert.NotNull(Language.ForPath(path).BlockComment);
        TextDocument document = new(text);
        SelectionSet all = SelectionSet.Single(new Selection(0, text.Length));
        EditPlan commented = TextEditing.ToggleLineComment(document.Snapshot, all, start, end) ?? throw new InvalidOperationException("Nothing commented");
        document.Edit(commented.Edits, all, commented.Selections);
        Assert.All(document.Snapshot.ToString().Split('\n'), line =>
        {
            Assert.StartsWith(start + " ", line.TrimStart(), StringComparison.Ordinal);
            Assert.EndsWith(" " + end, line, StringComparison.Ordinal);
        });
        EditPlan uncommented = TextEditing.ToggleLineComment(document.Snapshot, commented.Selections, start, end) ?? throw new InvalidOperationException("Nothing uncommented");
        document.Edit(uncommented.Edits, commented.Selections, uncommented.Selections);
        Assert.Equal(text, document.Snapshot.ToString());
    }

    /// <summary>A line opening with one comment and closing with another is not one comment: Line Comment comments it,
    /// rather than baring the code between the two.</summary>
    [Theory]
    [InlineData("index.html", "<!-- a --> <b/> <!-- b -->")]
    [InlineData("styles.css", "  /* a */ p { color: red; } /* b */")]
    public void LineCommentCommentsALineBetweenTwoComments(string path, string text)
    {
        (string start, string end) = Assert.NotNull(Language.ForPath(path).BlockComment);
        int indent = text.Length - text.TrimStart().Length;
        Assert.Equal(text[..indent] + start + " " + text[indent..] + " " + end,
            Applied(text, TextEditing.ToggleLineComment(new TextDocument(text).Snapshot, SelectionSet.Single(indent + 1), start, end)));
    }

    private static string Applied(string text, EditPlan? plan)
    {
        TextDocument document = new(text);
        EditPlan made = plan ?? throw new InvalidOperationException("No edit");
        document.Edit(made.Edits, SelectionSet.Single(0), made.Selections);
        return document.Snapshot.ToString();
    }

    /// <summary>The panes of a diff and of a merge comment with their file's marks, none where its language has none.</summary>
    [AvaloniaTheory]
    [InlineData("V1__init.sql", "--", "/*", "*/")]
    [InlineData("index.html", null, "<!--", "-->")]
    [InlineData("Dockerfile", "#", null, null)]
    [InlineData("Main.java", "//", "/*", "*/")]
    public void DiffAndMergePanesCommentWithTheirLanguagesMarks(string path, string? line, string? start, string? end)
    {
        DiffPanes panes = new(() => DiffHighlighting.Words, _ => { }, _ => { }, () => false);
        TextDocument mine = new("one\ntwo\n");
        DiffView diff = panes.ForFile(path, FileDiff.Compare("one\n", mine.Snapshot), mine, null, ("Left", "Right"), path, path);
        ConflictSides sides = new(Words.Verbatim("Merging"), null, null, Words.Verbatim("Left"), Words.Verbatim("Right"), false);
        MergeView merge = panes.ForMerge(new MergeTexts(path, "one\n", "one\ntwo\n", "one\nthree\n", sides), path);
        (string, string)? block = start is null ? null : (start, end!);
        Assert.All((CodeEditor[])[diff.Left, diff.Right, merge.Left, merge.Result, merge.Right], pane =>
        {
            Assert.Equal(line, pane.LineCommentPrefix);
            Assert.Equal(block, pane.BlockComment);
        });
    }

    /// <summary>A line too long to colour has no colours to tell its code from its strings, so a bracket or a tag on it
    /// pairs with nothing, and a search for another's pair stops there rather than reading it.</summary>
    [Fact]
    public async Task BracketsAndTagsOnLinesTooLongToColourPairWithNothing()
    {
        string minified = "f(\"(\"," + new string('x', 30_000) + ")";
        string script = "go(\n" + minified + "\n)";
        TextDocument js = new(script);
        using (var highlighter = Assert.IsType<TextMateHighlighter>(Highlighters.ForPath("app.js", js)))
        {
            await WaitForColours(highlighter, js.Snapshot);
            int longStart = js.Snapshot.GetLineStart(1);
            Assert.Null(highlighter.PairAt(js.Snapshot, longStart + 1));
            Assert.Null(highlighter.PairAt(js.Snapshot, longStart + 3, far: true));
            Assert.Null(highlighter.PairAt(js.Snapshot, script.Length - 1, far: true));
            long read = highlighter.LinesPaired;
            Assert.Null(highlighter.PairAt(js.Snapshot, 2, far: true));
            Assert.True(highlighter.LinesPaired - read <= 1, $"{highlighter.LinesPaired - read} lines read");
        }

        string page = "<div>\n<p>" + new string('x', 30_000) + "</p>\n</div>";
        TextDocument html = new(page);
        using var tags = Assert.IsType<TextMateHighlighter>(Highlighters.ForPath("index.html", html));
        await WaitForColours(tags, html.Snapshot);
        Assert.Null(tags.TagPairAt(html.Snapshot, html.Snapshot.GetLineStart(1) + 1, far: true));
        long before = tags.LinesPaired;
        Assert.Null(tags.TagPairAt(html.Snapshot, 1, far: true));
        Assert.True(tags.LinesPaired - before <= 1, $"{tags.LinesPaired - before} lines read");
    }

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
