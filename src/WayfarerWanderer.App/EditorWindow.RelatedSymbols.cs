// From Passenger d2808f43 src/Passenger.App/CSharp/CodeNavigation.cs (GoToTypeDeclaration, GoToBaseSymbols,
// GoToDerivedSymbols, GoToRelated), MIT (notices/Passenger/LICENSE): English literals; asked of JDT LS and kotlin-lsp in
// place of the C# server, from the declaration of what is at the caret, and gone to as Go to Implementation goes.
using System.Text.Json;
using Passenger.Core;
using Passenger.Text;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App;

/// <summary>Go to Type Declaration (the declaration of the type of what is at the caret), Base Symbols (what a type extends
/// or implements, or the methods a method overrides or implements, through every level) and Derived Symbols (what extends a
/// type, or overrides a method), asked of the Java or Kotlin server: one place gone to, several listed in the Find window
/// (<see cref="GoToPlacesAsync"/>). Places in a JDK's or library's classes open their source as Go to Declaration's do, and
/// a Kotlin class Java sees through the class bridge opens its Kotlin declaration.</summary>
public sealed partial class EditorWindow
{
    /// <summary>How long Go to Type Declaration waits for the server: JDT LS gives no answer at all for some places.</summary>
    internal static TimeSpan TypeDeclarationLimit { get; set; } = TimeSpan.FromSeconds(20);

    private void AddRelatedSymbols()
    {
        Actions.Registry.Add(new IdeAction(AppActions.GoToTypeDeclaration, "Go to Type Declaration", NavigateGroup, _ => IdeErrors.Observe(GoToTypeDeclarationAsync()))
        {
            WhyNot = _ => WhyNoRelated("Go to Type Declaration", client => client.HasTypeDefinition),
            Words = ["Type Declaration", "Type Definition", "Go to Type Definition"],
        });
        Actions.Registry.Add(new IdeAction(AppActions.BaseSymbols, "Base Symbols", NavigateGroup, _ => IdeErrors.Observe(GoToBaseSymbolsAsync()))
        {
            WhyNot = _ => WhyNoRelated("Base Symbols", client => client.HasTypeHierarchy),
            Words = ["Super Method", "Super Class", "Go to Super", "Overridden Method", "Base Class", "Supertypes"],
        });
        Actions.Registry.Add(new IdeAction(AppActions.DerivedSymbols, "Derived Symbols", NavigateGroup, _ => IdeErrors.Observe(GoToDerivedSymbolsAsync()))
        {
            WhyNot = _ => WhyNoRelated("Derived Symbols", client => client.HasTypeHierarchy || client.HasImplementation),
            Words = ["Subclasses", "Overriding Methods", "Derived Classes", "Inheritors", "Subtypes"],
        });
    }

    /// <summary>Why an action cannot be asked here: no file shown, not a Java or Kotlin one, or its running server lacks the
    /// request (a server not yet started is asked, and says so then).</summary>
    private string? WhyNoRelated(string action, Func<JvmLanguageClient, bool> offers) =>
        SourcePath is not { } path || !Editor.IsVisible ? Refusals.NoFile
        : Language(path) is null ? $"{Path.GetFileName(path)} is not a Java or Kotlin file: {action} needs one"
        : RunningServerFor(path) is { } server && !offers(server) ? $"The {ServerName(path)} language server does not offer {action}"
        : null;

    private static string ServerName(string path) => Language(path) == "kotlin" ? "Kotlin" : "Java";

    /// <summary>Go to Type Declaration at the caret: where the type of the variable, parameter, field or expression there
    /// is declared.</summary>
    public Task GoToTypeDeclarationAsync() => GoToRelatedAsync("Go to Type Declaration", "type declaration", TypeDeclarationsAsync);

    /// <summary>Base Symbols at the caret: what the type there extends and implements, or what the method there overrides or
    /// implements, the nearest first.</summary>
    public Task GoToBaseSymbolsAsync() => GoToRelatedAsync("Base Symbols", "base symbol", BaseSymbolsAsync);

    /// <summary>Derived Symbols at the caret: the types that extend or implement the type there, or the methods that override
    /// or implement the method there.</summary>
    public Task GoToDerivedSymbolsAsync() => GoToRelatedAsync("Derived Symbols", "derived symbol", DerivedSymbolsAsync);

    /// <summary>What a search of related symbols found: the places as the server gives them, the member they are of (null
    /// for types) with its parameters' types, which tell it in a class that has no source of its own; or why there are none.</summary>
    private sealed record Related(IReadOnlyList<JvmLocation> Places, string? Member = null, IReadOnlyList<string>? Parameters = null, string? Why = null);

    private static Related Refused(string? why) => new([], Why: why);

    /// <summary>Goes to what <paramref name="find"/> finds from the caret, as Go to Implementation goes: one place, else
    /// several listed; dropped if the caret, the text or the file changed meanwhile. What a server cannot answer, or a server
    /// still starting, is said in the status line rather than nothing found.</summary>
    private async Task GoToRelatedAsync(string action, string one, Func<string, TextPosition, string, CancellationToken, Task<Related>> find)
    {
        if (SourcePath is not { } path)
        {
            return;
        }
        TextSnapshot snapshot = Editor.Document.Snapshot;
        int offset = Editor.Selections.Primary.Caret;
        TextPosition at = Editor.CaretPosition;
        string label = SymbolWordAt(snapshot, offset) ?? $"{Path.GetFileName(path)}:{at.Line + 1}:{at.Column + 1}";
        string many = one + "s";
        Related? found = null;
        await GoToPlacesAsync(path, offset, new PlacesSought(
            async cancel =>
            {
                if (Language(path) is null)
                {
                    found = Refused($"Nothing to go to: {Path.GetFileName(path)} is not a Java or Kotlin file");
                    return null;
                }
                if (!SemanticAvailable())
                {
                    found = Refused($"{char.ToUpperInvariant(many[0])}{many[1..]} are found once the folder is trusted and its project read");
                    return null;
                }
                try
                {
                    found = await find(path, at, label, cancel);
                }
                catch (OperationCanceledException)
                {
                    return null;
                }
                catch (Exception error) when (error is IOException or InvalidOperationException or JsonException or KeyNotFoundException or TimeoutException)
                {
                    found = Refused($"{action} could not be answered: {error.Message}");
                    return null;
                }
                return found.Places;
            },
            (places, cancel) => ResolveRelatedAsync(places, found?.Member, found?.Parameters, cancel),
            () => found?.Why ?? $"No {many} found for '{label}'",
            $"The {many} of '{label}' are only in compiled classes, which have no source to show",
            $"{many} of '{label}'",
            count => $"Found {Plural.Of(count, one)} of '{label}'"));
    }

    /// <summary>Where the server says the type of what is at a place is declared. JDT LS answers nothing at all for a
    /// method or a primitive, so a method is told first by its type hierarchy (a method's names the method) and a primitive
    /// by the hover card, and neither is asked.</summary>
    private async Task<Related> TypeDeclarationsAsync(string path, TextPosition at, string label, CancellationToken cancel)
    {
        JvmLanguageClient client = await LanguageSession.ClientAsync(path, cancel);
        if (!client.HasTypeDefinition)
        {
            return Refused($"The {ServerName(path)} language server does not offer Go to Type Declaration");
        }
        if (Language(path) == "java" && client.HasTypeHierarchy
            && (await client.PrepareTypeHierarchyAsync(path, at.Line, at.Column, cancel)).Any(RelatedSymbols.IsMethods))
        {
            return Refused($"The Java language server gives no type declaration for the method '{label}': Go to Type Declaration takes a variable, parameter, field or expression");
        }
        // JDT LS leaves a primitive's type unanswered as well, so its hover card is read first.
        if (await PrimitiveAtAsync(client, path, at, cancel) is { } primitive)
        {
            return Refused($"'{label}' is a {primitive}, a primitive type, which has no declaration");
        }
        IReadOnlyList<JvmLocation> places;
        try
        {
            // Waited for so long only: JDT LS leaves some asks unanswered, which would hold the action for minutes.
            places = await LanguageSession.TypeDefinitionsAsync(path, at.Line, at.Column, cancel).WaitAsync(TypeDeclarationLimit, cancel);
        }
        catch (TimeoutException)
        {
            return Refused($"The {ServerName(path)} language server did not say where the type of '{label}' is declared");
        }
        if (places.Count > 0)
        {
            return new(places);
        }
        return Refused(StillStarting(client, path, "Go to Type Declaration"));
    }

    /// <summary>The primitive type the Java server's hover card gives what is at a place (<c>double total</c>), else null.</summary>
    private static async Task<string?> PrimitiveAtAsync(JvmLanguageClient client, string path, TextPosition at, CancellationToken cancel)
    {
        if (Language(path) != "java" || !client.HasHover)
        {
            return null;
        }
        string card = JvmInlayHints.Hover(await client.RequestAsync("textDocument/hover", new { textDocument = DocumentId(path), position = Point(at) }, cancel));
        string? first = card.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0 && !l.StartsWith("```", StringComparison.Ordinal));
        string? type = first?.Split(' ', 2)[0];
        return type is "boolean" or "byte" or "char" or "short" or "int" or "long" or "float" or "double" ? type : null;
    }

    /// <summary>Base Symbols from a place: a type's bases through every level (java.lang.Object only where it is the type's
    /// own); a method's from JDT LS's method hierarchy, or, where a server gives the method's type alone (kotlin-lsp), the
    /// methods of its name and parameters each base type's outline declares.</summary>
    private async Task<Related> BaseSymbolsAsync(string path, TextPosition at, string label, CancellationToken cancel)
    {
        (string anchorPath, TextPosition anchor, string name, JvmLanguageClient client) = await AnchorAsync(path, at, cancel);
        if (!client.HasTypeHierarchy)
        {
            return Refused($"The {ServerName(anchorPath)} language server gives no type hierarchy, which Base Symbols reads");
        }
        if ((await client.PrepareTypeHierarchyAsync(anchorPath, anchor.Line, anchor.Column, cancel)) is not [var root, ..])
        {
            return Refused(StillStarting(client, anchorPath, "Base Symbols") ?? $"No type or method at '{label}' to find the bases of");
        }
        IReadOnlyList<(JvmHierarchyItem Item, int Level)> bases = await RelatedSymbols.WalkAsync(root, client.SupertypesAsync, cancel);
        if (RelatedSymbols.IsType(root, name))
        {
            return Found(client, anchorPath, [.. bases.Where(b => !RelatedSymbols.IsRoot(b.Item) || b.Level == 1).Select(b => Place(b.Item))]);
        }
        IReadOnlyList<string>? parameters = await ParametersAtAsync(client, anchorPath, anchor, cancel);
        if (RelatedSymbols.IsMethods(root))
        {
            return Found(client, anchorPath, [.. bases.Where(b => RelatedSymbols.Declares(b.Item)).Select(b => Place(b.Item))], name, parameters);
        }
        List<JvmLocation> places = [];
        Dictionary<string, JsonElement?> outlines = new(StringComparer.Ordinal);
        foreach ((JvmHierarchyItem type, _) in bases)
        {
            if (!outlines.TryGetValue(type.Uri, out JsonElement? outline))
            {
                outlines[type.Uri] = outline = await OutlineOfAsync(client, type, cancel);
            }
            if (outline is { } read)
            {
                places.AddRange(RelatedSymbols.Overloads(RelatedSymbols.MembersIn(read, type.Line, type.Column, type.Name, name), parameters)
                    .Select(m => new JvmLocation(type.Uri, type.LocalPath, m.Line, m.Column, m.Line, m.Column + name.Length)));
            }
        }
        return Found(client, anchorPath, places, name, parameters);
    }

    /// <summary>Derived Symbols from a place: the types deriving from a type through every level; the methods overriding a
    /// method, from JDT LS's method hierarchy, else the server's implementations of it without the method itself.</summary>
    private async Task<Related> DerivedSymbolsAsync(string path, TextPosition at, string label, CancellationToken cancel)
    {
        (string anchorPath, TextPosition anchor, string name, JvmLanguageClient client) = await AnchorAsync(path, at, cancel);
        IReadOnlyList<JvmHierarchyItem> roots = client.HasTypeHierarchy ? await client.PrepareTypeHierarchyAsync(anchorPath, anchor.Line, anchor.Column, cancel) : [];
        if (roots is [var root, ..] && (RelatedSymbols.IsType(root, name) || RelatedSymbols.IsMethods(root)))
        {
            IReadOnlyList<(JvmHierarchyItem Item, int Level)> derived = await RelatedSymbols.WalkAsync(root, client.SubtypesAsync, cancel);
            return RelatedSymbols.IsType(root, name)
                ? Found(client, anchorPath, [.. derived.Select(d => Place(d.Item))])
                : Found(client, anchorPath, [.. derived.Where(d => RelatedSymbols.Declares(d.Item)).Select(d => Place(d.Item))], name,
                    await ParametersAtAsync(client, anchorPath, anchor, cancel));
        }
        if (!client.HasImplementation)
        {
            return Refused($"The {ServerName(anchorPath)} language server finds no implementations, which Derived Symbols reads");
        }
        // The server's implementations of a method with a body may hold the method itself, which is not derived from it.
        IReadOnlyList<JvmLocation> own = await client.DefinitionLocationsAsync(anchorPath, anchor.Line, anchor.Column, cancel);
        IReadOnlyList<JvmLocation> found = await client.ImplementationAsync(anchorPath, anchor.Line, anchor.Column, cancel);
        return Found(client, anchorPath, [.. found.Where(f => !own.Any(o => SamePlace(o, f))
            && !(f.LocalPath is { } local && PathNames.Same(local, anchorPath) && f.Line == anchor.Line && f.Column == anchor.Column))], name);
    }

    /// <summary>The places found, or, where there are none and the server is still starting, why.</summary>
    private Related Found(JvmLanguageClient client, string path, IReadOnlyList<JvmLocation> places, string? member = null, IReadOnlyList<string>? parameters = null) =>
        new(places, member, parameters, places.Count == 0 ? StillStarting(client, path, "this") : null);

    /// <summary>What the status line says of a server still starting or reading the project, whose answers are not yet
    /// whole; null for one ready.</summary>
    private static string? StillStarting(JvmLanguageClient client, string path, string action) => client.IsReady ? null
        : $"The {ServerName(path)} language server is still starting or reading the project: {(action == "this" ? "try again" : action + " works")} once it is ready";

    /// <summary>Whether two places are one: the same file (or address) and start.</summary>
    private static bool SamePlace(JvmLocation one, JvmLocation other) => one.Line == other.Line && one.Column == other.Column
        && (one.LocalPath is { } mine && other.LocalPath is { } theirs ? PathNames.Same(mine, theirs) : one.Uri == other.Uri);

    private static JvmLocation Place(JvmHierarchyItem item) => new(item.Uri, item.LocalPath, item.Line, item.Column, item.EndLine, item.EndColumn);

    /// <summary>Where to ask from: the declaration of what is at a place, where the server declares it in a Java or Kotlin
    /// file (kotlin-lsp answers a hierarchy at a call with the type the call is in, not the one called), else the place
    /// itself; with the name there, from its start, and the server of its file's language.</summary>
    private async Task<(string Path, TextPosition At, string Name, JvmLanguageClient Client)> AnchorAsync(string path, TextPosition at, CancellationToken cancel)
    {
        IReadOnlyList<JvmLocation> declared = await LanguageSession.DefinitionsAsync(path, at.Line, at.Column, cancel);
        if (declared is [{ LocalPath: { } local } place] && Language(local) is not null && File.Exists(local)
            && !(PathNames.Same(local, path) && place.Line == at.Line && place.Column <= at.Column && at.Column <= Math.Max(place.Column, place.EndColumn)))
        {
            (path, at) = (local, new TextPosition(place.Line, place.Column));
        }
        string text = OpenText(path)?.ToString() ?? await File.ReadAllTextAsync(path, cancel);
        TextSnapshot snapshot = TextSnapshot.From(text);
        int offset = snapshot.GetOffset(new TextPosition(Math.Clamp(at.Line, 0, Math.Max(0, snapshot.LineCount - 1)), Math.Max(0, at.Column)));
        string name = SymbolWordAt(snapshot, offset) ?? string.Empty;
        // From the name's start, as an outline places a member: the caret may stand in it or just after it.
        static bool InWord(char c) => char.IsLetterOrDigit(c) || c == '_';
        int start = Math.Clamp(offset, 0, snapshot.Length);
        if ((start == snapshot.Length || !InWord(snapshot[start])) && start > 0 && InWord(snapshot[start - 1]))
        {
            start--;
        }
        while (start > 0 && InWord(snapshot[start - 1]))
        {
            start--;
        }
        return (path, name.Length > 0 ? snapshot.GetPosition(start) : at, name, await LanguageSession.ClientAsync(path, cancel));
    }

    /// <summary>The parameters' types of the member at a place, as its server's outline gives them; for a Java call the
    /// outline does not hold, as the Java server's hover card gives them; null where neither says.</summary>
    private static async Task<IReadOnlyList<string>?> ParametersAtAsync(JvmLanguageClient client, string path, TextPosition at, CancellationToken cancel)
    {
        JsonElement outline = await client.RequestAsync("textDocument/documentSymbol", new { textDocument = DocumentId(path) }, cancel);
        if (RelatedSymbols.MemberAt(outline, at.Line, at.Column) is { } member)
        {
            return member.Parameters;
        }
        if (Language(path) != "java" || !client.HasHover)
        {
            return null;
        }
        string card = JvmInlayHints.Hover(await client.RequestAsync("textDocument/hover", new { textDocument = DocumentId(path), position = Point(at) }, cancel));
        return KotlinDeclarations.MemberInCard(card)?.Parameters;
    }

    /// <summary>The outline of the file a type of a hierarchy is in, asked of the server of the file's language (kotlin-lsp
    /// outlines no Java file), or for a place in no file of the server that gave it; null where it has none.</summary>
    private async Task<JsonElement?> OutlineOfAsync(JvmLanguageClient gave, JvmHierarchyItem type, CancellationToken cancel)
    {
        try
        {
            JvmLanguageClient server = type.LocalPath is { } local
                ? Language(local) is null ? gave : await LanguageSession.ClientAsync(local, cancel)
                : gave;
            JsonElement outline = await server.RequestAsync("textDocument/documentSymbol", new { textDocument = new { uri = type.Uri } }, cancel);
            return outline.ValueKind == JsonValueKind.Array ? outline : null;
        }
        catch (InvalidOperationException)
        {
            // A place the server keeps no outline of (a JDK's compiled class): its members are not found there.
            return null;
        }
    }

    /// <summary>The places of related symbols in files on disk, each once: a project's file as it is; a class the Kotlin
    /// class bridge made, at the Kotlin declaration of the class or <paramref name="member"/> (every one in doubt, where its
    /// parameters tell none apart); a JDK's or library's class from the Java server, at its type or member by the class's
    /// outline, as Go to Declaration writes it; a Kotlin library's source out of its sources jar. A place in a compiled class
    /// with no source (kotlin-lsp's <c>jrt:</c>) is left out.</summary>
    private async Task<List<(string Path, TextPosition At, int EndLine, int EndColumn)>> ResolveRelatedAsync(IReadOnlyList<JvmLocation> places, string? member,
        IReadOnlyList<string>? parameters, CancellationToken cancel)
    {
        List<(string Path, TextPosition At, int EndLine, int EndColumn)> targets = [];
        HashSet<(string, int, int)> seen = [];
        void Add(string path, TextPosition at, int length)
        {
            if (seen.Add((PathNames.Canonical(path), at.Line, at.Column)))
            {
                targets.Add((path, at, at.Line, at.Column + Math.Max(1, length)));
            }
        }
        foreach (JvmLocation place in places)
        {
            int length = place.EndLine == place.Line && place.EndColumn > place.Column ? place.EndColumn - place.Column : 1;
            try
            {
                if (place.LocalPath is { } local && File.Exists(local))
                {
                    Add(local, new TextPosition(place.Line, place.Column), length);
                }
                else if (place.Uri.StartsWith("jdt://", StringComparison.OrdinalIgnoreCase))
                {
                    (string Package, string Class)? named = KotlinClassOf(place.Uri);
                    if (named is { } compiled && Session?.Snapshot is { } model && LanguageClassBridge.Applies(model)
                        && await KotlinFoundAsync(compiled, member, member is null ? null : parameters, cancel) is { } kotlin)
                    {
                        foreach (TextPosition at in kotlin.Found.At is { } one ? [one] : kotlin.Found.DoubtfulAt ?? [])
                        {
                            Add(kotlin.Path, at, (member ?? compiled.Class).Length);
                        }
                    }
                    else if (LanguageSession.Running("java") is { } java && await LanguageSession.MaterializeJdtClassAsync(java, place.Uri, cancel) is { } source)
                    {
                        // A hierarchy's place in a class is its top: the class's outline says where its type or member is.
                        IReadOnlyList<TextPosition> within = place is { Line: 0, Column: 0 } && named is { } outlined
                            ? await PlacesInClassAsync(java, place.Uri, outlined.Class, member, parameters, cancel) : [];
                        foreach (TextPosition at in within.Count > 0 ? within : [new TextPosition(place.Line, place.Column)])
                        {
                            Add(source, at, (member ?? named?.Class ?? string.Empty).Length);
                        }
                    }
                }
                else if (place.Uri.StartsWith("jar:", StringComparison.OrdinalIgnoreCase) && LanguageSession.MaterializeJarSource(place.Uri) is { } source)
                {
                    Add(source, new TextPosition(place.Line, place.Column), length);
                }
            }
            catch (Exception error) when (error is IOException or InvalidOperationException or JsonException or UnauthorizedAccessException)
            {
                // A class the server cannot read out is left out, as Go to Implementation leaves it.
            }
        }
        return targets;
    }

    /// <summary>Where a JDK's or library's class the Java server reads out declares itself, or its members of
    /// <paramref name="member"/>'s name and parameters, by the server's outline of the class.</summary>
    private static async Task<IReadOnlyList<TextPosition>> PlacesInClassAsync(JvmLanguageClient java, string uri, string className, string? member,
        IReadOnlyList<string>? parameters, CancellationToken cancel)
    {
        JsonElement outline = await java.RequestAsync("textDocument/documentSymbol", new { textDocument = new { uri } }, cancel);
        if (member is null)
        {
            return RelatedSymbols.TypePlace(outline, -1, -1, className) is { } type ? [new TextPosition(type.Line, type.Column)] : [];
        }
        return [.. RelatedSymbols.Overloads(RelatedSymbols.MembersIn(outline, -1, -1, className, member), parameters).Select(m => new TextPosition(m.Line, m.Column))];
    }
}
