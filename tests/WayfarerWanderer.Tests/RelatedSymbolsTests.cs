using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Passenger.Core;
using Passenger.Editor;
using Passenger.Text;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>Go to Type Declaration, Base Symbols and Derived Symbols: against a server that answers as told, for one place,
/// several, none, an answer that comes after the caret moved, a cycle and a hierarchy deeper than the walk goes; and against
/// JDT LS and kotlin-lsp on the Maven fixture, across Java and Kotlin.</summary>
public sealed class RelatedSymbolsTests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private const string ShapeText = "interface Shape {\n    double area();\n}\n";
    private const string PolygonText = "abstract class Polygon implements Shape {\n}\n";
    private const string SquareText = "class Square extends Polygon {\n    public double area() { return 1; }\n}\n";
    private const string ObjectText = "package java.lang;\n\npublic class Object {\n}\n";

    /// <summary>The fake hierarchy: Square extends Polygon, which implements Shape and has Object as its own base.</summary>
    private sealed record Shapes(string Root, string Shape, string Polygon, string Square, string Object);

    private static Shapes WriteShapes(string root)
    {
        Shapes files = new(root, Path.Combine(root, "Shape.java"), Path.Combine(root, "Polygon.java"), Path.Combine(root, "Square.java"),
            Path.Combine(root, "Object.java"));
        File.WriteAllText(files.Shape, ShapeText);
        File.WriteAllText(files.Polygon, PolygonText);
        File.WriteAllText(files.Square, SquareText);
        File.WriteAllText(files.Object, ObjectText);
        return files;
    }

    /// <summary>A hierarchy item at a place, of a kind, with its package as its detail and, for JDT LS's method hierarchy,
    /// the method it is of.</summary>
    private static JsonElement Item(string name, int kind, string path, int line, int column, string? detail = null, string? method = null) =>
        JsonSerializer.SerializeToElement(new Dictionary<string, object?>
        {
            ["name"] = name,
            ["kind"] = kind,
            ["detail"] = detail,
            ["uri"] = new Uri(path).AbsoluteUri,
            ["range"] = new { start = new { line, character = column }, end = new { line, character = column + name.Length } },
            ["selectionRange"] = new { start = new { line, character = column }, end = new { line, character = column + name.Length } },
            ["data"] = method is null ? null : new { method_name = method },
        });

    private static JsonElement Items(params JsonElement[] items) => JsonSerializer.SerializeToElement(items);

    private static string ItemName(JsonElement request) => request.GetProperty("params").GetProperty("item").GetProperty("name").GetString()!;

    /// <summary>A server for the fake hierarchy, each request answered by <paramref name="answer"/> or else as the shapes are.</summary>
    private static Func<string, JsonElement, CancellationToken, Task<JsonElement?>> ShapesServer(Shapes files,
        Func<string, JsonElement, Task<JsonElement?>?>? answer = null) => (method, request, _) =>
    {
        if (answer?.Invoke(method, request) is { } given)
        {
            return given;
        }
        JsonElement? found = method switch
        {
            "textDocument/prepareTypeHierarchy" => Items(Item("Square", 5, files.Square, 0, 6)),
            "typeHierarchy/supertypes" => ItemName(request) switch
            {
                "Square" => Items(Item("Polygon", 5, files.Polygon, 0, 15)),
                "Polygon" => Items(Item("Shape", 11, files.Shape, 0, 10), Item("Object", 5, files.Object, 2, 13, "java.lang")),
                _ => Items(),
            },
            "typeHierarchy/subtypes" => ItemName(request) switch
            {
                "Shape" => Items(Item("Polygon", 5, files.Polygon, 0, 15)),
                "Polygon" => Items(Item("Square", 5, files.Square, 0, 6)),
                _ => Items(),
            },
            _ => null,
        };
        return Task.FromResult(found);
    };

    private static JsonElement Prepared(string name, int kind, string path, int line, int column) => Items(Item(name, kind, path, line, column));

    [AvaloniaFact]
    public async Task OneDerivedTypeIsGoneToAndSeveralBasesAreListedNearestFirst()
    {
        string root = TestFolders.Create("wayfarer-related-one-");
        Shapes files = WriteShapes(root);
        EditorWindow window = await OpenedAsync(root, files.Polygon);
        try
        {
            TestLanguageSession.Install(window, root, responder: ShapesServer(files, (method, _) => method == "textDocument/prepareTypeHierarchy"
                ? Task.FromResult<JsonElement?>(Prepared("Polygon", 5, files.Polygon, 0, 15)) : null));

            // One: Polygon's only subtype is gone to.
            window.Editor.GoTo(new TextPosition(0, 17));
            Assert.True(window.Actions.TryExecute(AppActions.DerivedSymbols));
            await Wait.UntilAsync(() => PathNames.Same(window.SourcePath ?? string.Empty, files.Square));
            Assert.Equal(new TextPosition(0, 6), window.Editor.CaretPosition);

            // Several: Polygon's own bases, Object among them since it is Polygon's own.
            window.OpenSource(files.Polygon);
            window.Editor.GoTo(new TextPosition(0, 17));
            Assert.True(window.Actions.TryExecute(AppActions.BaseSymbols));
            await Wait.UntilAsync(() => window.StatusText == "Found 2 base symbols of 'Polygon'", now: () => window.StatusText ?? "");
            Assert.Equal(["Object.java", "Shape.java"], window.FindTool.Matches.Select(m => Path.GetFileName(m.Path)));
            Assert.Contains("base symbols of 'Polygon'", window.FindTool.Summary, StringComparison.Ordinal);
        }
        finally
        {
            Closed(window, root);
        }
    }

    [AvaloniaFact]
    public async Task ObjectIsNoBaseOfATypeThatHasItOnlyThroughAnother()
    {
        string root = TestFolders.Create("wayfarer-related-object-");
        Shapes files = WriteShapes(root);
        EditorWindow window = await OpenedAsync(root, files.Square);
        try
        {
            TestLanguageSession.Install(window, root, responder: ShapesServer(files));
            window.Editor.GoTo(new TextPosition(0, 8));
            Assert.True(window.Actions.TryExecute(AppActions.BaseSymbols));
            await Wait.UntilAsync(() => window.StatusText == "Found 2 base symbols of 'Square'", now: () => window.StatusText ?? "");
            // The nearest first, and the first gone to as Go to Implementation goes to it.
            Assert.Equal(["Polygon.java", "Shape.java"], window.FindTool.Matches.Select(m => Path.GetFileName(m.Path)));
            Assert.True(PathNames.Same(files.Polygon, window.SourcePath!));
        }
        finally
        {
            Closed(window, root);
        }
    }

    [AvaloniaFact]
    public async Task NoneIsSaidAndAServerStillStartingSaysSo()
    {
        string root = TestFolders.Create("wayfarer-related-none-");
        Shapes files = WriteShapes(root);
        EditorWindow window = await OpenedAsync(root, files.Square);
        try
        {
            TestLanguageSession.Install(window, root, responder: ShapesServer(files));
            window.Editor.GoTo(new TextPosition(0, 8));
            Assert.True(window.Actions.TryExecute(AppActions.DerivedSymbols));
            await Wait.UntilAsync(() => window.StatusText == "No derived symbols found for 'Square'", now: () => window.StatusText ?? "");
            Assert.True(PathNames.Same(files.Square, window.SourcePath!));

            // A server not yet ready answers nothing yet: that is said, not that there is nothing.
            TestLanguageSession.Install(window, root, responder: ShapesServer(files), ready: false);
            Assert.True(window.Actions.TryExecute(AppActions.DerivedSymbols));
            await Wait.UntilAsync(() => window.StatusText?.Contains("still starting", StringComparison.Ordinal) == true, now: () => window.StatusText ?? "");
            Assert.Equal("The Java language server is still starting or reading the project: try again once it is ready", window.StatusText);
        }
        finally
        {
            Closed(window, root);
        }
    }

    [AvaloniaFact]
    public async Task AnAnswerAfterTheCaretMovedIsDropped()
    {
        string root = TestFolders.Create("wayfarer-related-stale-");
        Shapes files = WriteShapes(root);
        EditorWindow window = await OpenedAsync(root, files.Square);
        TaskCompletionSource<JsonElement?> late = new(TaskCreationOptions.RunContinuationsAsynchronously);
        bool asked = false;
        try
        {
            TestLanguageSession.Install(window, root, responder: ShapesServer(files, (method, _) =>
            {
                if (method != "typeHierarchy/supertypes")
                {
                    return null;
                }
                asked = true;
                return late.Task;
            }));
            window.Editor.GoTo(new TextPosition(0, 8));
            window.StatusText = null;
            Assert.True(window.Actions.TryExecute(AppActions.BaseSymbols));
            await Wait.UntilAsync(() => asked);
            window.Editor.GoTo(new TextPosition(1, 20));
            late.TrySetResult(Items(Item("Polygon", 5, files.Polygon, 0, 15)));
            await Wait.ForAsync(TimeSpan.FromMilliseconds(300), "a late answer would have gone to Polygon by now");
            Assert.True(PathNames.Same(files.Square, window.SourcePath!));
            Assert.Equal(new TextPosition(1, 20), window.Editor.CaretPosition);
            Assert.Null(window.StatusText);
        }
        finally
        {
            late.TrySetResult(null);
            Closed(window, root);
        }
    }

    [AvaloniaFact]
    public async Task ACycleEndsAndADeepHierarchyStopsAtTheWalksLimit()
    {
        string root = TestFolders.Create("wayfarer-related-cycle-");
        string chain = Path.Combine(root, "Chain.java");
        File.WriteAllLines(chain, Enumerable.Range(0, 301).Select(i => $"class T{i} extends T{i + 1} {{}}"));
        EditorWindow window = await OpenedAsync(root, chain);
        try
        {
            // A, B and C, where C names B again: the walk takes each once and ends.
            TestLanguageSession.Install(window, root, responder: (method, request, _) => Task.FromResult<JsonElement?>(method switch
            {
                "textDocument/prepareTypeHierarchy" => Prepared("T0", 5, chain, 0, 6),
                "typeHierarchy/supertypes" => ItemName(request) switch
                {
                    "T0" => Items(Item("T1", 5, chain, 1, 6)),
                    "T1" => Items(Item("T2", 5, chain, 2, 6)),
                    "T2" => Items(Item("T1", 5, chain, 1, 6), Item("T0", 5, chain, 0, 6)),
                    _ => Items(),
                },
                _ => null,
            }));
            window.Editor.GoTo(new TextPosition(0, 7));
            Assert.True(window.Actions.TryExecute(AppActions.BaseSymbols));
            await Wait.UntilAsync(() => window.StatusText == "Found 2 base symbols of 'T0'", now: () => window.StatusText ?? "");
            Assert.Equal([1, 2], window.FindTool.Matches.Select(m => m.Line));

            // Three hundred levels deep: the walk stops at its two hundred.
            window.OpenSource(chain);
            window.Editor.GoTo(new TextPosition(0, 7));
            TestLanguageSession.Install(window, root, responder: (method, request, _) => Task.FromResult<JsonElement?>(method switch
            {
                "textDocument/prepareTypeHierarchy" => Prepared("T0", 5, chain, 0, 6),
                "typeHierarchy/supertypes" when int.Parse(ItemName(request)[1..], System.Globalization.CultureInfo.InvariantCulture) is int at && at < 300
                    => Items(Item($"T{at + 1}", 5, chain, at + 1, 6)),
                "typeHierarchy/supertypes" => Items(),
                _ => null,
            }));
            Assert.True(window.Actions.TryExecute(AppActions.BaseSymbols));
            await Wait.UntilAsync(() => window.StatusText == "Found 200 base symbols of 'T0'", now: () => window.StatusText ?? "");
            Assert.Equal(200, window.FindTool.Matches.Count);
        }
        finally
        {
            Closed(window, root);
        }
    }

    [AvaloniaFact]
    public async Task AMethodsBasesAreTheTypesThatDeclareItInJdtLssMethodHierarchy()
    {
        string root = TestFolders.Create("wayfarer-related-methods-");
        Shapes files = WriteShapes(root);
        EditorWindow window = await OpenedAsync(root, files.Square);
        try
        {
            // Polygon only passes area on (kind Null): Shape is where it is declared.
            TestLanguageSession.Install(window, root, responder: ShapesServer(files, (method, request) => Task.FromResult<JsonElement?>(method switch
            {
                "textDocument/prepareTypeHierarchy" => Items(Item("Square", 5, files.Square, 1, 18, method: "area")),
                "typeHierarchy/supertypes" => ItemName(request) switch
                {
                    "Square" => Items(Item("Polygon", 21, files.Polygon, 0, 15, method: "area")),
                    "Polygon" => Items(Item("Shape", 11, files.Shape, 1, 11, method: "area")),
                    _ => Items(),
                },
                _ => null,
            })));
            window.Editor.GoTo(new TextPosition(1, 20));
            Assert.True(window.Actions.TryExecute(AppActions.BaseSymbols));
            await Wait.UntilAsync(() => PathNames.Same(window.SourcePath ?? string.Empty, files.Shape));
            Assert.Equal(new TextPosition(1, 11), window.Editor.CaretPosition);
        }
        finally
        {
            Closed(window, root);
        }
    }

    [AvaloniaFact]
    public async Task OverloadsAreToldApartByTheirParametersOrListed()
    {
        string root = TestFolders.Create("wayfarer-related-overloads-");
        string box = Path.Combine(root, "Box.kt");
        File.WriteAllText(box, """
            open class Box<T, K> {
                open fun put(value: String) {}
                open fun put(value: Int) {}
                open fun take(a: T) {}
                open fun take(b: K) {}
            }
            class Crate : Box<String, String>() {
                override fun put(value: String) {}
                override fun take(a: String) {}
            }

            """.Replace("\r\n", "\n", StringComparison.Ordinal));
        EditorWindow window = await OpenedAsync(root, box);
        try
        {
            static object Symbol(string name, string detail, int kind, int line, int column, params object[] children) => new
            {
                name, detail, kind,
                range = new { start = new { line, character = column }, end = new { line, character = column + name.Length } },
                selectionRange = new { start = new { line, character = column }, end = new { line, character = column + name.Length } },
                children,
            };
            JsonElement outline = JsonSerializer.SerializeToElement(new[]
            {
                Symbol("Box", "", 5, 0, 11,
                    Symbol("put", "(String): Unit", 6, 1, 13), Symbol("put", "(Int): Unit", 6, 2, 13),
                    Symbol("take", "(T): Unit", 6, 3, 13), Symbol("take", "(K): Unit", 6, 4, 13)),
                Symbol("Crate", "", 5, 6, 6, Symbol("put", "(String): Unit", 6, 7, 17), Symbol("take", "(String): Unit", 6, 8, 17)),
            });
            // kotlin-lsp's way: a method's hierarchy is its class's, the methods found in each base's outline.
            TestLanguageSession.Install(window, root, language: "kotlin", responder: (method, request, _) => Task.FromResult<JsonElement?>(method switch
            {
                "textDocument/prepareTypeHierarchy" when request.GetProperty("params").GetProperty("position").GetProperty("line").GetInt32() >= 6 => Prepared("Crate", 5, box, 6, 6),
                "textDocument/prepareTypeHierarchy" => Prepared("Box", 5, box, 0, 11),
                "typeHierarchy/supertypes" when ItemName(request) == "Crate" => Items(Item("Box", 5, box, 0, 11)),
                "typeHierarchy/supertypes" => Items(),
                "textDocument/documentSymbol" => outline,
                "textDocument/implementation" => TestLanguageSession.Locations((box, 7, 17, 7, 20), (box, 1, 13, 1, 16)),
                _ => null,
            }));

            // put(String) is told from put(Int).
            window.Editor.GoTo(new TextPosition(7, 18));
            Assert.True(window.Actions.TryExecute(AppActions.BaseSymbols));
            await Wait.UntilAsync(() => window.Editor.CaretPosition == new TextPosition(1, 13), now: () => $"{window.Editor.CaretPosition} {window.StatusText}");

            // take(T) and take(K) both take a String here: both are listed, neither chosen.
            window.Editor.GoTo(new TextPosition(8, 18));
            Assert.True(window.Actions.TryExecute(AppActions.BaseSymbols));
            await Wait.UntilAsync(() => window.StatusText == "Found 2 base symbols of 'take'", now: () => window.StatusText ?? "");
            Assert.Equal([3, 4], window.FindTool.Matches.Select(m => m.Line));

            // A method's derived ones are its implementations, the method itself left out.
            window.Editor.GoTo(new TextPosition(1, 14));
            Assert.True(window.Actions.TryExecute(AppActions.DerivedSymbols));
            await Wait.UntilAsync(() => window.Editor.CaretPosition == new TextPosition(7, 17), now: () => $"{window.Editor.CaretPosition} {window.StatusText}");
        }
        finally
        {
            Closed(window, root);
        }
    }

    [AvaloniaFact]
    public async Task TypeDeclarationGoesToTheTypeAndSaysWhyNotForAMethodAPrimitiveOrNoAnswer()
    {
        string root = TestFolders.Create("wayfarer-related-type-");
        Shapes files = WriteShapes(root);
        string use = Path.Combine(root, "Use.java");
        File.WriteAllText(use, "class Use {\n    void run(Shape shape) {\n        double total = shape.area();\n    }\n}\n");
        EditorWindow window = await OpenedAsync(root, use);
        TimeSpan limit = EditorWindow.TypeDeclarationLimit;
        TaskCompletionSource<JsonElement?> never = new(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            TestLanguageSession.Install(window, root, responder: (method, request, _) =>
            {
                int line = request.GetProperty("params").TryGetProperty("position", out JsonElement position) ? position.GetProperty("line").GetInt32() : -1;
                int column = line >= 0 ? position.GetProperty("character").GetInt32() : -1;
                bool onShape = line == 1, onArea = line == 2 && column >= 29, onTotal = line == 2 && column < 29;
                return method switch
                {
                    "textDocument/prepareTypeHierarchy" when onArea => Task.FromResult<JsonElement?>(Items(Item("Shape", 11, files.Shape, 1, 11, method: "area"))),
                    "textDocument/typeDefinition" when onShape => Task.FromResult<JsonElement?>(TestLanguageSession.Locations((files.Shape, 0, 10, 0, 15))),
                    "textDocument/typeDefinition" => never.Task,
                    // As JDT LS: a primitive's type is never answered, its hover card is.
                    "textDocument/hover" when onTotal && column == 15 => Task.FromResult<JsonElement?>(TestLanguageSession.Json("""{"contents":[{"language":"java","value":"double total"}]}""")),
                    _ => Task.FromResult<JsonElement?>(null),
                };
            });

            window.Editor.GoTo(new TextPosition(1, 20));
            Assert.True(window.Actions.TryExecute(AppActions.GoToTypeDeclaration));
            await Wait.UntilAsync(() => PathNames.Same(window.SourcePath ?? string.Empty, files.Shape));
            Assert.Equal(new TextPosition(0, 10), window.Editor.CaretPosition);

            window.OpenSource(use);
            window.Editor.GoTo(new TextPosition(2, 30));
            Assert.True(window.Actions.TryExecute(AppActions.GoToTypeDeclaration));
            await Wait.UntilAsync(() => window.StatusText?.Contains("method", StringComparison.Ordinal) == true, now: () => window.StatusText ?? "");
            Assert.Equal("The Java language server gives no type declaration for the method 'area': Go to Type Declaration takes a variable, parameter, field or expression",
                window.StatusText);

            window.Editor.GoTo(new TextPosition(2, 15));
            Assert.True(window.Actions.TryExecute(AppActions.GoToTypeDeclaration));
            await Wait.UntilAsync(() => window.StatusText == "'total' is a double, a primitive type, which has no declaration", now: () => window.StatusText ?? "");

            // A server that never answers, with no hover card to tell a primitive by, is waited for so long, then said.
            EditorWindow.TypeDeclarationLimit = TimeSpan.FromMilliseconds(200);
            window.Editor.GoTo(new TextPosition(2, 17));
            Assert.True(window.Actions.TryExecute(AppActions.GoToTypeDeclaration));
            await Wait.UntilAsync(() => window.StatusText == "The Java language server did not say where the type of 'total' is declared", now: () => window.StatusText ?? "");
        }
        finally
        {
            EditorWindow.TypeDeclarationLimit = limit;
            never.TrySetResult(null);
            Closed(window, root);
        }
    }

    [AvaloniaFact]
    public async Task EachActionIsInTheNavigateMenuFindActionAndTheKeymapsAndGreyedWithItsReason()
    {
        string root = TestFolders.Create("wayfarer-related-menu-");
        Shapes files = WriteShapes(root);
        string notes = Path.Combine(root, "notes.txt");
        File.WriteAllText(notes, "nothing to go to\n");
        EditorWindow window = await OpenedAsync(root, notes);
        try
        {
            string[] ids = [AppActions.GoToTypeDeclaration, AppActions.BaseSymbols, AppActions.DerivedSymbols];
            string[] navigate = [.. window.MainMenuNamed("Navigate").Items.OfType<MenuItem>().Select(m => m.Header?.ToString() ?? string.Empty)];
            int implementation = Array.IndexOf(navigate, "Go to Implementation");
            Assert.Equal(["Go to Type Declaration", "Base Symbols", "Derived Symbols"], navigate[(implementation + 1)..(implementation + 4)]);

            Assert.Equal("notes.txt is not a Java or Kotlin file: Go to Type Declaration needs one", window.Actions.Registry.WhyNot(AppActions.GoToTypeDeclaration, window.Actions.Registry.Context()));
            Assert.Equal("notes.txt is not a Java or Kotlin file: Base Symbols needs one", window.Actions.Registry.WhyNot(AppActions.BaseSymbols, window.Actions.Registry.Context()));
            Assert.Equal("notes.txt is not a Java or Kotlin file: Derived Symbols needs one", window.Actions.Registry.WhyNot(AppActions.DerivedSymbols, window.Actions.Registry.Context()));

            // A running server that finds no type declarations: Go to Type Declaration is greyed, saying so.
            window.OpenSource(files.Square);
            TestLanguageSession.Install(window, root, responder: ShapesServer(files), hasTypeDefinition: false);
            Assert.Equal("The Java language server does not offer Go to Type Declaration", window.Actions.Registry.WhyNot(AppActions.GoToTypeDeclaration, window.Actions.Registry.Context()));
            Assert.Null(window.Actions.Registry.WhyNot(AppActions.BaseSymbols, window.Actions.Registry.Context()));

            // Find Action finds each by IntelliJ IDEA's names too.
            Assert.Contains(window.ShowFindAction("Super Method").Rows, a => a.Id == AppActions.BaseSymbols);
            Assert.Contains(window.ShowFindAction("Type Definition").Rows, a => a.Id == AppActions.GoToTypeDeclaration);
            Assert.Contains(window.ShowFindAction("Overriding Methods").Rows, a => a.Id == AppActions.DerivedSymbols);

            // IntelliJ IDEA's keys, and each keymap's.
            Keymap intellij = AppActions.Keymap(KeymapPreset.IntelliJ, new Dictionary<string, string[]>());
            string mod = OperatingSystem.IsMacOS() ? "meta" : "control";
            Assert.Equal(AppActions.GoToTypeDeclaration, intellij.ActionFor(Shortcut.Parse($"{mod} shift B")));
            Assert.Equal(AppActions.BaseSymbols, intellij.ActionFor(Shortcut.Parse($"{mod} U")));
            Assert.Equal(AppActions.DerivedSymbols, intellij.ActionFor(Shortcut.Parse($"{mod} alt B")));
            foreach (KeymapPreset preset in new[] { KeymapPreset.VisualStudio, KeymapPreset.IntelliJ })
            {
                Keymap keys = AppActions.Keymap(preset, new Dictionary<string, string[]>());
                Assert.All(ids, id => Assert.NotEmpty(keys.ShortcutsFor(id)));
            }
        }
        finally
        {
            Closed(window, root);
        }
    }

    /// <summary>Each case of the plan's step 1, asked of JDT LS and kotlin-lsp as Wayfarer starts them on the Maven fixture:
    /// a class, an interface, an overriding method and a variable in Java and in Kotlin, an overloaded method, and Java's
    /// Tile deriving from Kotlin's Square, which derives from Java's Polygon. Each place is file:line:column from 1.</summary>
    [AvaloniaFact(SkipUnless = nameof(KotlinClassBridgeTests.RunLanguageAcceptance), SkipType = typeof(KotlinClassBridgeTests),
        Skip = "Set WAYFARER_LANGUAGE_ACCEPTANCE=1 and install JDT LS and kotlin-lsp to go to related symbols on the Maven fixture.")]
    public async Task JdtLsAndKotlinLspGoAcrossJavaAndKotlinOnTheMavenFixture()
    {
        string root = WorkspaceImportTests.Copy("maven");
        string shape = Path.Combine(root, "library/src/main/java/example/shapes/Shape.java");
        string polygon = Path.Combine(root, "library/src/main/java/example/shapes/Polygon.java");
        string square = Path.Combine(root, "library/src/main/kotlin/example/shapes/Square.kt");
        string tile = Path.Combine(root, "app/src/main/java/example/shapes/Tile.java");
        WorkspaceTrust.Trust(root);
        bool starts = EditorWindow.StartsLanguageServersOnOpen;
        EditorWindow.StartsLanguageServersOnOpen = true;
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Width = 1200;
        window.Height = 800;
        window.Show();
        try
        {
            await window.OpenWorkspaceAsync(root, Cancel);
            foreach (string file in new[] { shape, polygon, square, tile })
            {
                window.OpenSource(file);
            }
            await Pumped(window.LanguageSession.ClientAsync(tile, Cancel), c => c.WaitUntilReadyAsync(Cancel));
            await Pumped(window.LanguageSession.ClientAsync(square, Cancel), c => c.WaitUntilReadyAsync(Cancel));
            // Java sees Kotlin's classes once the class bridge has handed them over.
            await Wait.UntilAsync(() => window.LanguageSession.KotlinRefresh.IsCompleted, limit: TimeSpan.FromMinutes(3));

            List<string> wrong = [];
            async Task Expect(string id, string file, int line, string word, params string[] expected)
            {
                string[] found = await GoAsync(window, id, file, line, word);
                if (!found.Order(StringComparer.Ordinal).SequenceEqual(expected.Order(StringComparer.Ordinal)))
                {
                    wrong.Add($"{id} at {Path.GetFileName(file)}:{line} '{word}': expected [{string.Join(", ", expected)}], found [{string.Join(", ", found)}]");
                }
            }

            // Java: a class's bases through the Kotlin class between them, Object (only Polygon's own) left out.
            await Expect(AppActions.BaseSymbols, tile, 2, "Tile", "Square.kt:3:12", "Polygon.java:3:23", "Shape.java:3:18");
            await Expect(AppActions.BaseSymbols, tile, 8, "area", "Square.kt:4:18", "Shape.java:4:12");
            await Expect(AppActions.DerivedSymbols, shape, 2, "Shape", "Polygon.java:3:23", "Square.kt:3:12", "Tile.java:3:14", "Square.kt:14:7");
            await Expect(AppActions.DerivedSymbols, shape, 3, "area", "Square.kt:4:18", "Tile.java:9:19", "Square.kt:15:18");
            // An overload's own base, not its namesake's.
            await Expect(AppActions.BaseSymbols, polygon, 9, "describe", "Shape.java:8:12");
            await Expect(AppActions.GoToTypeDeclaration, tile, 9, "plain", "Square.kt:3:12");
            await Expect(AppActions.GoToTypeDeclaration, tile, 10, "name", "String.java");
            await Expect(AppActions.GoToTypeDeclaration, tile, 11, "total", "'total' is a double, a primitive type, which has no declaration");
            await Expect(AppActions.GoToTypeDeclaration, tile, 8, "area",
                "The Java language server gives no type declaration for the method 'area': Go to Type Declaration takes a variable, parameter, field or expression");

            // Kotlin: bases in Java, each overload's own, and what derives in Kotlin and in Java.
            await Expect(AppActions.BaseSymbols, square, 2, "Square", "Polygon.java:3:23", "Shape.java:3:18");
            await Expect(AppActions.BaseSymbols, square, 5, "describe", "Polygon.java:5:19", "Shape.java:6:12");
            await Expect(AppActions.BaseSymbols, square, 7, "describe", "Polygon.java:10:19", "Shape.java:8:12");
            await Expect(AppActions.BaseSymbols, square, 14, "area", "Square.kt:4:18", "Shape.java:4:12");
            await Expect(AppActions.DerivedSymbols, square, 2, "Square", "Square.kt:14:7", "Tile.java:3:14");
            await Expect(AppActions.DerivedSymbols, square, 3, "area", "Square.kt:15:18", "Tile.java:9:19");
            // A call of a Java interface's method: what overrides the method called, not the class the call is in.
            await Expect(AppActions.DerivedSymbols, square, 16, "describe", "Polygon.java:10:19", "Square.kt:8:18");
            await Expect(AppActions.GoToTypeDeclaration, square, 16, "shape", "Shape.java:3:18");
            // kotlin-lsp gives kotlin.String in the standard library's sources jar on some runs and in its compiled
            // kotlin_builtins on others; the first opens, the second is said, and neither is anything else.
            string[] text = await GoAsync(window, AppActions.GoToTypeDeclaration, square, 8, "text");
            if (text is not (["String.kt"] or ["The type declarations of 'text' are only in compiled classes, which have no source to show"]))
            {
                wrong.Add($"Go to Type Declaration at Square.kt:8 'text': found [{string.Join(", ", text)}]");
            }
            Assert.True(wrong.Count == 0, string.Join("\n", wrong));
        }
        finally
        {
            window.Close();
            EditorWindow.StartsLanguageServersOnOpen = starts;
            await ProjectHosts.ReleaseAsync(root);
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root));
        }

        static async Task Pumped(Task<JvmLanguageClient> started, Func<JvmLanguageClient, Task> then)
        {
            await Wait.UntilAsync(() => started.IsCompleted, limit: TimeSpan.FromMinutes(5));
            Task ready = then(await started);
            await Wait.UntilAsync(() => ready.IsCompleted, limit: TimeSpan.FromMinutes(5));
            await ready;
        }
    }

    /// <summary>Runs an action on the first <paramref name="word"/> of a line (from 0) and says where it went: the Find window's
    /// places where it listed several, the status line where it said why not, else the place gone to; a library's class read
    /// out by its file's name alone.</summary>
    private static async Task<string[]> GoAsync(EditorWindow window, string id, string file, int line, string word)
    {
        window.OpenSource(file);
        int column = window.Editor.Document.Snapshot.ToString().Split('\n')[line].IndexOf(word, StringComparison.Ordinal);
        Assert.True(column >= 0, $"'{word}' is not on line {line} of {file}");
        window.Editor.GoTo(new TextPosition(line, column + 1));
        window.StatusText = null;
        (string? Path, TextPosition At) before = (window.SourcePath, window.Editor.CaretPosition);
        Assert.True(window.Actions.TryExecute(id));
        await Wait.UntilAsync(() => window.StatusText is not null || (window.SourcePath, window.Editor.CaretPosition) != before,
            $"{id} at {Path.GetFileName(file)}:{line} '{word}'", limit: TimeSpan.FromMinutes(2));
        string Named(string path, int at, int from) => PathNames.IsUnder(path, EditorWindow.JdtSources) ? Path.GetFileName(path) : $"{Path.GetFileName(path)}:{at + 1}:{from + 1}";
        return window.StatusText is { } said && said.StartsWith("Found ", StringComparison.Ordinal)
            ? [.. window.FindTool.Matches.Select(m => Named(m.Path, m.Line, m.Column))]
            : window.StatusText is { } why ? [why]
            : [Named(window.SourcePath!, window.Editor.CaretPosition.Line, window.Editor.CaretPosition.Column)];
    }

    private static async Task<EditorWindow> OpenedAsync(string folder, string file)
    {
        WorkspaceTrust.Trust(folder);
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Width = 1200;
        window.Height = 800;
        window.Show();
        await window.OpenWorkspaceAsync(folder, Cancel);
        // The folder's import ends saying so, which would otherwise stand over what an action says.
        await Wait.UntilAsync(() => window.StatusText is { } said
            && (said.StartsWith("Imported ", StringComparison.Ordinal) || said.StartsWith("Import of ", StringComparison.Ordinal) || said.Contains("was not imported", StringComparison.Ordinal)),
            now: () => window.StatusText ?? "", limit: TimeSpan.FromMinutes(1));
        window.StatusText = null;
        window.OpenSource(file);
        return window;
    }

    private static void Closed(EditorWindow window, string root)
    {
        window.Close();
        WorkspaceTrust.TakeBack(root);
        TestFolders.Delete(root);
    }
}
