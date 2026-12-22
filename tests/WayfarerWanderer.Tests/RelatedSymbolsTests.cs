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

    /// <summary>kotlin-lsp escapes the colon of a Windows drive in the addresses it answers with (<c>file:///c%3A/x</c>): its
    /// places are the project's files all the same, not compiled classes. Elsewhere a path has no drive to escape.</summary>
    [AvaloniaFact]
    public async Task PlacesWhoseDriveTheServerEscapesAreTheProjectsFiles()
    {
        string root = TestFolders.Create("wayfarer-related-drive-");
        string box = Path.Combine(root, "Box.kt");
        File.WriteAllText(box, "open class Box\nopen class Crate : Box()\nclass Case : Crate()\n");
        JsonElement Escaped(string name, int line, int column)
        {
            string item = Item(name, 5, box, line, column).GetRawText();
            return JsonDocument.Parse(System.Text.RegularExpressions.Regex.Replace(item, "file:///([A-Za-z]):", m => $"file:///{m.Groups[1].Value.ToLowerInvariant()}%3A")).RootElement.Clone();
        }
        EditorWindow window = await OpenedAsync(root, box);
        try
        {
            TestLanguageSession.Install(window, root, language: "kotlin", responder: (method, request, _) => Task.FromResult<JsonElement?>(method switch
            {
                "textDocument/definition" => Items(Escaped("Case", 2, 6)),
                "textDocument/prepareTypeHierarchy" => Items(Escaped("Case", 2, 6)),
                "typeHierarchy/supertypes" => ItemName(request) switch
                {
                    "Case" => Items(Escaped("Crate", 1, 11)),
                    "Crate" => Items(Escaped("Box", 0, 11)),
                    _ => Items(),
                },
                _ => null,
            }));

            window.Editor.GoTo(new TextPosition(2, 7));
            window.StatusText = null;
            await window.GoToBaseSymbolsAsync();
            Assert.Equal("Found 2 base symbols of 'Case'", window.StatusText);
            Assert.Equal([1, 0], window.FindTool.Matches.Select(m => m.Line));
            Assert.All(window.FindTool.Matches, m => Assert.True(PathNames.SameFile(m.Path, box), m.Path));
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
            if (ReleasePictures.Recording)
            {
                window.Width = 1360;
                window.Editor.Focus();
                await ReleasePictures.CaptureAsync("base-symbols-0", window, window.Editor);
            }
            window.Editor.GoTo(new TextPosition(0, 8));
            if (ReleasePictures.Recording)
            {
                await ReleasePictures.ChooseAsync("base-symbols", window, AppActions.BaseSymbols, "Base");
            }
            else
            {
                Assert.True(window.Actions.TryExecute(AppActions.BaseSymbols));
            }
            await Wait.UntilAsync(() => window.StatusText == "Found 2 base symbols of 'Square'", now: () => window.StatusText ?? "");
            // The nearest first, and the first gone to as Go to Implementation goes to it.
            Assert.Equal(["Polygon.java", "Shape.java"], window.FindTool.Matches.Select(m => Path.GetFileName(m.Path)));
            await ReleasePictures.CaptureAsync("base-symbols", window, window.FindTool);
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
        TaskCompletionSource<JsonElement?> lateSource = new(TaskCreationOptions.RunContinuationsAsynchronously);
        const string Base = "jdt://contents/lib.jar/lib/Base.class";
        bool asked = false;
        bool askedSource = false;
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
            Task going = window.GoToBaseSymbolsAsync();
            await Wait.UntilAsync(() => asked);
            window.Editor.GoTo(new TextPosition(1, 20));
            late.TrySetResult(Items(Item("Polygon", 5, files.Polygon, 0, 15)));
            await going;
            Assert.True(PathNames.Same(files.Square, window.SourcePath!));
            Assert.Equal(new TextPosition(1, 20), window.Editor.CaretPosition);
            Assert.Null(window.StatusText);

            // The same where the server has answered and the place is still being read out of a library's class.
            TestLanguageSession.Install(window, root, responder: ShapesServer(files, (method, _) =>
            {
                switch (method)
                {
                    case "typeHierarchy/supertypes":
                        return Task.FromResult<JsonElement?>(JsonSerializer.SerializeToElement(new[]
                        {
                            new
                            {
                                name = "Base", kind = 5, uri = Base,
                                range = new { start = new { line = 3, character = 13 }, end = new { line = 3, character = 17 } },
                                selectionRange = new { start = new { line = 3, character = 13 }, end = new { line = 3, character = 17 } },
                            },
                        }));
                    case "java/classFileContents":
                        askedSource = true;
                        return lateSource.Task;
                    default:
                        return null;
                }
            }));
            window.Editor.GoTo(new TextPosition(0, 8));
            going = window.GoToBaseSymbolsAsync();
            await Wait.UntilAsync(() => askedSource);
            window.Editor.GoTo(new TextPosition(1, 20));
            lateSource.TrySetResult(JsonSerializer.SerializeToElement("package lib;\n\npublic class Base {\n}\n"));
            await going;
            Assert.True(PathNames.Same(files.Square, window.SourcePath!));
            Assert.Equal(new TextPosition(1, 20), window.Editor.CaretPosition);
            Assert.Null(window.StatusText);
        }
        finally
        {
            late.TrySetResult(null);
            lateSource.TrySetResult(null);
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
            class Carton : Box<Int, Int>() {
                override fun put(value: String) {}
            }

            """.Replace("\r\n", "\n", StringComparison.Ordinal));
        EditorWindow window = await OpenedAsync(root, box);
        try
        {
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
                // As kotlin-lsp: the method itself among its implementations.
                "textDocument/implementation" => TestLanguageSession.Locations((box, 7, 17, 7, 20), (box, 1, 13, 1, 16), (box, 11, 17, 11, 20)),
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

            // A method's derived ones are its implementations, every one, the method itself left out.
            window.Editor.GoTo(new TextPosition(1, 14));
            Assert.True(window.Actions.TryExecute(AppActions.DerivedSymbols));
            await Wait.UntilAsync(() => window.StatusText == "Found 2 derived symbols of 'put'", now: () => window.StatusText ?? "");
            Assert.Equal([(7, 17), (11, 17)], window.FindTool.Matches.Select(m => (m.Line, m.Column)));
            Assert.DoesNotContain(window.FindTool.Matches, m => m.Line == 1);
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
        TimeSpan limit = EditorWindow.RelatedLimit;
        TaskCompletionSource<JsonElement?> never = new(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            InMemoryLanguageTransport transport = TestLanguageSession.Install(window, root, responder: (method, request, token) =>
            {
                int line = request.GetProperty("params").TryGetProperty("position", out JsonElement position) ? position.GetProperty("line").GetInt32() : -1;
                int column = line >= 0 ? position.GetProperty("character").GetInt32() : -1;
                bool onShape = line == 1, onArea = line == 2 && column >= 29, onTotal = line == 2 && column < 29;
                return method switch
                {
                    "textDocument/prepareTypeHierarchy" when onArea => Task.FromResult<JsonElement?>(Items(Item("Shape", 11, files.Shape, 1, 11, method: "area"))),
                    "textDocument/typeDefinition" when onShape => Task.FromResult<JsonElement?>(TestLanguageSession.Locations((files.Shape, 0, 10, 0, 15))),
                    "textDocument/typeDefinition" => never.Task.WaitAsync(token),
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
            EditorWindow.RelatedLimit = TimeSpan.FromMilliseconds(200);
            window.Editor.GoTo(new TextPosition(2, 17));
            Assert.True(window.Actions.TryExecute(AppActions.GoToTypeDeclaration));
            await Wait.UntilAsync(() => window.StatusText == "The Java language server did not say where the type of 'total' is declared", now: () => window.StatusText ?? "");
            // The ask is given up on at the server too.
            await Wait.UntilAsync(() => transport.Sent.Any(m => m.TryGetProperty("method", out JsonElement named) && named.GetString() == "$/cancelRequest"));
        }
        finally
        {
            EditorWindow.RelatedLimit = limit;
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
        EditorWindow empty = EditorApplication.CreateWindow(null);
        empty.Show();
        try
        {
            // No file open: each is greyed, saying so.
            Assert.All([AppActions.GoToTypeDeclaration, AppActions.BaseSymbols, AppActions.DerivedSymbols],
                id => Assert.Equal(Refusals.NoFile, empty.Actions.Registry.WhyNot(id, empty.Actions.Registry.Context())));
        }
        finally
        {
            empty.Close();
        }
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

    /// <summary>An outline symbol as kotlin-lsp or JDT LS gives it: name, detail, kind, its name's place, its children.</summary>
    private static object Symbol(string name, string detail, int kind, int line, int column, params object[] children) => new
    {
        name, detail, kind,
        range = new { start = new { line, character = column }, end = new { line, character = column + name.Length } },
        selectionRange = new { start = new { line, character = column }, end = new { line, character = column + name.Length } },
        children,
    };

    private static int Line(JsonElement request) =>
        request.GetProperty("params").TryGetProperty("position", out JsonElement position) ? position.GetProperty("line").GetInt32() : -1;

    private static string Asked(JsonElement request) => request.GetProperty("params").TryGetProperty("textDocument", out JsonElement document)
        ? new Uri(document.GetProperty("uri").GetString()!).LocalPath : string.Empty;

    [AvaloniaFact]
    public async Task APropertyAFunctionAndAnArrayAreToldApart()
    {
        string root = TestFolders.Create("wayfarer-related-kinds-");
        string box = Path.Combine(root, "Box.kt");
        string shelf = Path.Combine(root, "Shelf.java");
        File.WriteAllText(box, "open class Box : Shelf() {\n    open val size: String = \"\"\n    open fun size(value: String) {}\n}\n"
            + "class Crate : Box() {\n    override fun size(value: String) {}\n    override val size: String = \"c\"\n}\n");
        File.WriteAllText(shelf, "public class Shelf {\n    public void size(String[] values) {}\n}\n");
        EditorWindow window = await OpenedAsync(root, box);
        try
        {
            JsonElement boxOutline = JsonSerializer.SerializeToElement(new[]
            {
                Symbol("Box", "", 5, 0, 11, Symbol("size", ": String", 7, 1, 13), Symbol("size", "(String): Unit", 12, 2, 13)),
                Symbol("Crate", "", 5, 4, 6, Symbol("size", "(String): Unit", 12, 5, 17), Symbol("size", ": String", 7, 6, 17)),
            });
            JsonElement shelfOutline = JsonSerializer.SerializeToElement(new[] { Symbol("Shelf", "", 5, 0, 13, Symbol("size(String[])", "void", 6, 1, 16)) });
            TestLanguageSession.Install(window, root, language: "kotlin", responder: (method, request, _) => Task.FromResult<JsonElement?>(method switch
            {
                "textDocument/prepareTypeHierarchy" => Prepared("Crate", 5, box, 4, 6),
                "typeHierarchy/supertypes" => ItemName(request) switch
                {
                    "Crate" => Items(Item("Box", 5, box, 0, 11)),
                    "Box" => Items(Item("Shelf", 5, shelf, 0, 13)),
                    _ => Items(),
                },
                "textDocument/documentSymbol" => PathNames.Same(Asked(request), shelf) ? shelfOutline : boxOutline,
                _ => null,
            }));

            // The function's base is the function of its parameters: not the property, nor the one taking an array.
            window.Editor.GoTo(new TextPosition(5, 18));
            Assert.True(window.Actions.TryExecute(AppActions.BaseSymbols));
            await Wait.UntilAsync(() => window.Editor.CaretPosition == new TextPosition(2, 13), now: () => $"{window.Editor.CaretPosition} {window.StatusText}");

            // The property's base is the property.
            window.Editor.GoTo(new TextPosition(6, 18));
            window.StatusText = null;
            await window.GoToBaseSymbolsAsync();
            Assert.Equal(new TextPosition(1, 13), window.Editor.CaretPosition);
            Assert.Null(window.StatusText);
        }
        finally
        {
            Closed(window, root);
        }
    }

    [Fact]
    public void AFunctionTypesArrowClosesNoBracket()
    {
        IReadOnlyList<string>? Parameters(string detail) =>
            RelatedSymbols.MemberAt(JsonSerializer.SerializeToElement(new[] { Symbol("run", detail, 12, 0, 4) }), 0, 4)?.Parameters;
        Assert.Equal(["(String) -> Unit", "Int"], Parameters("((String) -> Unit, Int): Unit"));
        Assert.Equal(["Map<String, List<Int>>", "((Int) -> Unit)?"], Parameters("(Map<String, List<Int>>, ((Int) -> Unit)?): Unit"));
        Assert.Equal(["Map<String, (Int) -> Unit>", "suspend (String) -> Int"], Parameters("(Map<String, (Int) -> Unit>, suspend (String) -> Int): Unit"));
        Assert.Equal(["() -> Unit"], Parameters("(() -> Unit): Unit"));
        Assert.Empty(Parameters("(): Unit")!);
        // Told apart by the function types they take.
        RelatedSymbols.Member sought = new(0, 0, ["(String) -> Unit", "Int"]);
        Assert.Equal([1], RelatedSymbols.Overloads([new(1, 0, ["(String) -> Unit", "Int"]), new(2, 0, ["(Int) -> Unit", "Int"])], sought).Select(m => m.Line));
    }

    [AvaloniaFact]
    public async Task ACallIntoALibraryIsRefusedRatherThanAnsweredForTheTypeTheCallIsIn()
    {
        string root = TestFolders.Create("wayfarer-related-library-");
        string use = Path.Combine(root, "Use.kt");
        string parent = Path.Combine(root, "Parent.kt");
        File.WriteAllText(use, "class Use : Parent() {\n    fun go(other: Other) = other.describe()\n}\n");
        File.WriteAllText(parent, "open class Parent {\n    open fun describe(): String = \"\"\n}\n");
        EditorWindow window = await OpenedAsync(root, use);
        try
        {
            // As kotlin-lsp: the call's declaration is in a library's sources jar, and the hierarchy at the call is the class
            // the call is in, whose parent has a describe of its own.
            JsonElement library = TestLanguageSession.Json("""
                [ { "uri": "jar:///nowhere/other-sources.jar!/lib/Other.kt", "range": { "start": { "line": 2, "character": 8 }, "end": { "line": 2, "character": 16 } } } ]
                """);
            TestLanguageSession.Install(window, root, language: "kotlin", responder: (method, request, _) => Task.FromResult<JsonElement?>(method switch
            {
                "textDocument/definition" => library,
                "textDocument/prepareTypeHierarchy" => Prepared("Use", 5, use, 0, 6),
                "typeHierarchy/supertypes" when ItemName(request) == "Use" => Items(Item("Parent", 5, parent, 0, 11)),
                "typeHierarchy/supertypes" => Items(),
                "textDocument/documentSymbol" => PathNames.Same(Asked(request), parent)
                    ? JsonSerializer.SerializeToElement(new[] { Symbol("Parent", "", 5, 0, 11, Symbol("describe", "(): String", 12, 1, 13)) })
                    : JsonSerializer.SerializeToElement(new[] { Symbol("Use", "", 5, 0, 6, Symbol("go", "(Other): String", 12, 1, 8)) }),
                "textDocument/implementation" => TestLanguageSession.Locations((parent, 1, 13, 1, 21)),
                _ => null,
            }));
            window.Editor.GoTo(new TextPosition(1, 34));
            window.StatusText = null;
            await window.GoToBaseSymbolsAsync();
            Assert.Equal("Base Symbols cannot start from 'describe' here: it is declared in Other.kt, outside the project's sources, which the Kotlin language server is not asked from",
                window.StatusText);
            Assert.True(PathNames.Same(use, window.SourcePath!));
            window.StatusText = null;
            await window.GoToDerivedSymbolsAsync();
            Assert.Equal("Derived Symbols cannot start from 'describe' here: it is declared in Other.kt, outside the project's sources, which the Kotlin language server is not asked from",
                window.StatusText);
            Assert.True(PathNames.Same(use, window.SourcePath!));
        }
        finally
        {
            Closed(window, root);
        }
    }

    [AvaloniaFact]
    public async Task APlaceAtTheTopOfALibrarysClassItsOutlineDoesNotShowIsLeftOutSayingWhy()
    {
        string root = TestFolders.Create("wayfarer-related-top-");
        Shapes files = WriteShapes(root);
        EditorWindow window = await OpenedAsync(root, files.Square);
        const string Base = "jdt://contents/lib.jar/lib/Base.class";
        try
        {
            // JDT LS's method hierarchy gives a library's class at its top; its outline has no area.
            TestLanguageSession.Install(window, root, responder: (method, request, _) => Task.FromResult<JsonElement?>(method switch
            {
                "textDocument/prepareTypeHierarchy" => Items(Item("Square", 5, files.Square, 1, 18, method: "area")),
                "typeHierarchy/supertypes" when ItemName(request) == "Square" => JsonSerializer.SerializeToElement(new[]
                {
                    new Dictionary<string, object?>
                    {
                        ["name"] = "Base", ["kind"] = 5, ["uri"] = Base,
                        ["range"] = new { start = new { line = 0, character = 0 }, end = new { line = 0, character = 0 } },
                        ["selectionRange"] = new { start = new { line = 0, character = 0 }, end = new { line = 0, character = 0 } },
                        ["data"] = new { method_name = "area" },
                    },
                }),
                "typeHierarchy/supertypes" => Items(),
                "java/classFileContents" => JsonSerializer.SerializeToElement("package lib;\n\npublic class Base {\n}\n"),
                "textDocument/documentSymbol" when request.GetProperty("params").GetProperty("textDocument").GetProperty("uri").GetString() == Base
                    => JsonSerializer.SerializeToElement(new[] { Symbol("Base", "", 5, 2, 13) }),
                _ => null,
            }));
            window.Editor.GoTo(new TextPosition(1, 20));
            window.StatusText = null;
            await window.GoToBaseSymbolsAsync();
            Assert.True(PathNames.Same(files.Square, window.SourcePath!));
            Assert.Equal(new TextPosition(1, 20), window.Editor.CaretPosition);
            Assert.Equal("No base symbol of 'area' to go to: the outline of Base's source does not show area", window.StatusText);
        }
        finally
        {
            Closed(window, root);
        }
    }

    [AvaloniaFact]
    public async Task EveryAskOfAnActionSharesOneDeadlineAndIsCancelledAtIt()
    {
        string root = TestFolders.Create("wayfarer-related-deadline-");
        Shapes files = WriteShapes(root);
        EditorWindow window = await OpenedAsync(root, files.Square);
        TimeSpan limit = EditorWindow.RelatedLimit;
        TaskCompletionSource<JsonElement?> never = new(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            // A hierarchy whose walk never ends: each base asked for comes, but the third level never does.
            Func<string, JsonElement, CancellationToken, Task<JsonElement?>> shapes = ShapesServer(files);
            InMemoryLanguageTransport transport = TestLanguageSession.Install(window, root, responder: (method, request, token) =>
                method == "typeHierarchy/supertypes" && ItemName(request) == "Polygon" ? never.Task.WaitAsync(token) : shapes(method, request, token));
            EditorWindow.RelatedLimit = TimeSpan.FromMilliseconds(300);
            window.Editor.GoTo(new TextPosition(0, 8));
            window.StatusText = null;
            Task going = window.GoToBaseSymbolsAsync();
            await Wait.UntilAsync(() => going.IsCompleted, now: () => window.StatusText ?? "", limit: TimeSpan.FromSeconds(10));
            await going;
            Assert.Equal("The Java language server did not give the bases of 'Square' in time", window.StatusText);
            Assert.Contains(transport.Sent, m => m.TryGetProperty("method", out JsonElement named) && named.GetString() == "$/cancelRequest");
        }
        finally
        {
            EditorWindow.RelatedLimit = limit;
            never.TrySetResult(null);
            Closed(window, root);
        }
    }

    [AvaloniaFact]
    public async Task AJavaServerStillStartingIsSaidWhereAKotlinMethodsBasesAreJavas()
    {
        string root = TestFolders.Create("wayfarer-related-both-");
        string crate = Path.Combine(root, "Crate.kt");
        string shelf = Path.Combine(root, "Shelf.java");
        File.WriteAllText(crate, "class Crate : Shelf() {\n    override fun size(value: String) {}\n}\n");
        File.WriteAllText(shelf, "public class Shelf {\n    public void size(String value) {}\n}\n");
        EditorWindow window = await OpenedAsync(root, crate);
        try
        {
            // kotlin-lsp, ready, gives Shelf as Crate's base; JDT LS, still importing, outlines nothing yet.
            JvmLanguageClient kotlin = JvmLanguageClient.Attach(new InMemoryLanguageTransport
            {
                Responder = (method, request, _) => Task.FromResult<JsonElement?>(method switch
                {
                    "textDocument/prepareTypeHierarchy" => Prepared("Crate", 5, crate, 0, 6),
                    "typeHierarchy/supertypes" when ItemName(request) == "Crate" => Items(Item("Shelf", 5, shelf, 0, 13)),
                    "typeHierarchy/supertypes" => Items(),
                    "textDocument/documentSymbol" => JsonSerializer.SerializeToElement(new[]
                    {
                        Symbol("Crate", "", 5, 0, 6, Symbol("size", "(String): Unit", 12, 1, 17)),
                    }),
                    _ => null,
                }),
            }, "kotlin", root);
            JvmLanguageClient java = JvmLanguageClient.Attach(new InMemoryLanguageTransport(), "java", root, ready: false);
            window.LanguageSession = new JvmLanguageSession(root, EditorWindow.JdtSources, null,
                (path, _) => Task.FromResult(path.EndsWith(".kt", StringComparison.Ordinal) ? kotlin : java),
                language => language == "kotlin" ? kotlin : java,
                path => window.SentSourceFor(path));
            window.Editor.GoTo(new TextPosition(1, 18));
            window.StatusText = null;
            await window.GoToBaseSymbolsAsync();
            Assert.Equal("The Java language server is still starting or reading the project: try again once it is ready", window.StatusText);
        }
        finally
        {
            Closed(window, root);
        }
    }

    [AvaloniaFact]
    public async Task AJavaMethodNamedAsItsClassIsAMethod()
    {
        string root = TestFolders.Create("wayfarer-related-named-");
        Shapes files = WriteShapes(root);
        string named = Path.Combine(root, "Named.java");
        File.WriteAllText(named, "class Named extends Polygon {\n    public void Named() {}\n}\n");
        EditorWindow window = await OpenedAsync(root, named);
        try
        {
            // JDT LS's method hierarchy of the method Named: Polygon passes it on, Shape declares it.
            TestLanguageSession.Install(window, root, responder: (method, request, _) => Task.FromResult<JsonElement?>(method switch
            {
                "textDocument/prepareTypeHierarchy" => Items(Item("Named", 5, named, 1, 16, method: "Named")),
                "typeHierarchy/supertypes" => ItemName(request) switch
                {
                    "Named" => Items(Item("Polygon", 21, files.Polygon, 0, 15, method: "Named")),
                    "Polygon" => Items(Item("Shape", 11, files.Shape, 1, 11, method: "Named")),
                    _ => Items(),
                },
                _ => null,
            }));
            window.Editor.GoTo(new TextPosition(1, 18));
            window.StatusText = null;
            await window.GoToBaseSymbolsAsync();
            Assert.True(PathNames.Same(files.Shape, window.SourcePath!), window.StatusText);
            Assert.Equal(new TextPosition(1, 11), window.Editor.CaretPosition);
        }
        finally
        {
            Closed(window, root);
        }
    }

    /// <summary>Each case of the plan's step 1, asked of JDT LS and kotlin-lsp as Wayfarer starts them on the Maven fixture:
    /// a class, an interface, an overriding method and a variable in Java and in Kotlin, an overloaded method, and Java's
    /// Tile deriving from Kotlin's Square, which derives from Java's Polygon. Each place is file:line:column from 1.</summary>
    [Trait("Category", "JVM")]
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
            // In the order given: nearest first.
            async Task Expect(string id, string file, int line, string word, params string[] expected)
            {
                string[] found = await GoAsync(window, id, file, line, word);
                if (!found.SequenceEqual(expected))
                {
                    wrong.Add($"{id} at {Path.GetFileName(file)}:{line} '{word}': expected [{string.Join(", ", expected)}], found [{string.Join(", ", found)}]");
                }
            }

            // Java: a class's bases through the Kotlin class between them, Object (only Polygon's own) left out.
            await Expect(AppActions.BaseSymbols, tile, 2, "Tile", "Square.kt:3:12", "Polygon.java:3:23", "Shape.java:3:18");
            await Expect(AppActions.BaseSymbols, tile, 8, "area", "Square.kt:4:18", "Shape.java:4:12");
            await Expect(AppActions.DerivedSymbols, shape, 2, "Shape", "Polygon.java:3:23", "Square.kt:3:12", "Square.kt:14:7", "Tile.java:3:14");
            await Expect(AppActions.DerivedSymbols, shape, 3, "area", "Square.kt:4:18", "Square.kt:15:18", "Tile.java:9:19");
            // An overload's own base, not its namesake's.
            await Expect(AppActions.BaseSymbols, polygon, 9, "describe", "Shape.java:8:12");
            await Expect(AppActions.GoToTypeDeclaration, tile, 9, "plain", "Square.kt:3:12");
            await Expect(AppActions.GoToTypeDeclaration, tile, 10, "name", "String.java@String");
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
            // kotlin_builtins on others: the first is read out of the jar and opened at the class, the second is said.
            string textLine = File.ReadAllLines(square)[8];
            IReadOnlyList<JvmLocation> given = await window.LanguageSession.TypeDefinitionsAsync(square, 8, textLine.IndexOf("text", StringComparison.Ordinal) + 1, Cancel);
            string[] text = await GoAsync(window, AppActions.GoToTypeDeclaration, square, 8, "text");
            string[] expectedText = given is [{ Uri: { } uri }] && uri.StartsWith("jar:", StringComparison.Ordinal) && uri.Contains("-sources.jar!/", StringComparison.Ordinal)
                ? ["String.kt@String"] : ["The type declarations of 'text' are only in compiled classes, which have no source to show"];
            if (!text.SequenceEqual(expectedText))
            {
                wrong.Add($"Go to Type Declaration at Square.kt:8 'text' (given {string.Join(", ", given.Select(g => g.Uri))}): expected [{string.Join(", ", expectedText)}], found [{string.Join(", ", text)}]");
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
    /// places where it listed several, the status line where it said why not, else the place gone to; a place in a library's
    /// class read out by its file's name and the name it stands on (<c>String.java@String</c>), whose lines differ by JDK.</summary>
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
        string Named(string path, int at, int from)
        {
            if (!PathNames.IsUnder(path, EditorWindow.JdtSources))
            {
                return $"{Path.GetFileName(path)}:{at + 1}:{from + 1}";
            }
            string[] lines = File.ReadAllLines(path);
            string there = at < lines.Length && from < lines[at].Length ? lines[at][from..] : string.Empty;
            return $"{Path.GetFileName(path)}@{new string([.. there.TakeWhile(c => char.IsLetterOrDigit(c) || c == '_')])}";
        }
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
