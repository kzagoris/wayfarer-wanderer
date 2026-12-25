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
    /// <summary>How long one of these actions waits for its servers in all, from its first ask to its last: a large
    /// hierarchy takes some seconds to walk, and JDT LS gives no answer at all for some places.</summary>
    internal static TimeSpan RelatedLimit { get; set; } = TimeSpan.FromSeconds(30);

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
    /// for types) with what it is (a property, or a function and its parameters' types), which tell it in a class that has
    /// no source of its own; or why there are none.</summary>
    private sealed record Related(IReadOnlyList<JvmLocation> Places, string? Member = null, RelatedSymbols.Member? Signature = null, string? Why = null);

    private static Related Refused(string? why) => new([], Why: why);

    /// <summary>One action's deadline: the token each of its asks is given, cancelled (and the asks with it) once the
    /// deadline passes; what the status line then says, set before each ask; and the servers its answer came from, each
    /// with a file of its language.</summary>
    private sealed class RelatedAsk(CancellationToken cancel)
    {
        public string Late { get; private set; } = string.Empty;

        public List<(JvmLanguageClient Client, string Path)> Asked { get; } = [];

        /// <summary>The deadline's token, for an ask that is said as <paramref name="late"/> if the deadline passes during it.</summary>
        public CancellationToken For(string late)
        {
            Late = late;
            return cancel;
        }

        public void Answered(JvmLanguageClient client, string path)
        {
            if (!Asked.Any(a => ReferenceEquals(a.Client, client)))
            {
                Asked.Add((client, path));
            }
        }
    }

    /// <summary>What the status line says of a server that did not answer before the deadline.</summary>
    private static string Late(string path, string what) => $"The {ServerName(path)} language server did not {what} in time";

    /// <summary>Goes to what <paramref name="find"/> finds from the caret, as Go to Implementation goes: one place, else
    /// several listed; dropped if the caret, the text or the file changed meanwhile. What a server cannot answer, a server
    /// still starting, or one that does not answer before the action's deadline (<see cref="RelatedLimit"/>, for every ask
    /// it makes) is said in the status line rather than nothing found.</summary>
    private async Task GoToRelatedAsync(string action, string one, Func<string, TextPosition, string, RelatedAsk, Task<Related>> find)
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
        CancellationTokenSource? deadline = null;
        RelatedAsk? ask = null;
        List<string> notes = [];
        try
        {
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
                    deadline = CancellationTokenSource.CreateLinkedTokenSource(cancel);
                    deadline.CancelAfter(RelatedLimit);
                    ask = new RelatedAsk(deadline.Token);
                    try
                    {
                        found = await find(path, at, label, ask);
                    }
                    catch (OperationCanceledException) when (deadline.IsCancellationRequested && !cancel.IsCancellationRequested)
                    {
                        found = Refused(ask.Late);
                        return null;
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
                async (places, cancel) =>
                {
                    try
                    {
                        return await ResolveRelatedAsync(path, places, found?.Member, found?.Signature, ask!, notes);
                    }
                    catch (OperationCanceledException) when (deadline!.IsCancellationRequested && !cancel.IsCancellationRequested)
                    {
                        notes.Insert(0, ask!.Late);
                        return [];
                    }
                },
                () => found?.Why ?? $"No {many} found for '{label}'",
                () => notes.Count > 0 ? $"No {one} of '{label}' to go to: {notes[0]}"
                    : $"The {many} of '{label}' are only in compiled classes, which have no source to show",
                $"{many} of '{label}'",
                count => $"Found {Plural.Of(count, one)} of '{label}'"));
        }
        finally
        {
            deadline?.Dispose();
        }
    }

    /// <summary>Where the server says the type of what is at a place is declared. JDT LS answers nothing at all for a
    /// method or a primitive, so a method is told first by its type hierarchy (a method's names the method) and a primitive
    /// by the hover card, and neither is asked.</summary>
    private async Task<Related> TypeDeclarationsAsync(string path, TextPosition at, string label, RelatedAsk ask)
    {
        JvmLanguageClient client = await LanguageSession.ClientAsync(path, ask.For(Late(path, "start")));
        ask.Answered(client, path);
        if (!client.HasTypeDefinition)
        {
            return Refused($"The {ServerName(path)} language server does not offer Go to Type Declaration");
        }
        if (Language(path) == "java" && client.HasTypeHierarchy
            && (await client.PrepareTypeHierarchyAsync(path, at.Line, at.Column, ask.For(Late(path, $"give the type hierarchy of '{label}'")))).Any(RelatedSymbols.IsMethods))
        {
            return Refused($"The Java language server gives no type declaration for the method '{label}': Go to Type Declaration takes a variable, parameter, field or expression");
        }
        // JDT LS leaves a primitive's type unanswered as well, so its hover card is read first.
        if (await PrimitiveAtAsync(client, path, at, ask.For(Late(path, $"give the hover card of '{label}'"))) is { } primitive)
        {
            return Refused($"'{label}' is a {primitive}, a primitive type, which has no declaration");
        }
        IReadOnlyList<JvmLocation> places = await LanguageSession.TypeDefinitionsAsync(path, at.Line, at.Column,
            ask.For($"The {ServerName(path)} language server did not say where the type of '{label}' is declared"));
        if (places.Count > 0)
        {
            return new(places);
        }
        return Refused(StillStarting(ask, "Go to Type Declaration"));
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
    /// members of its name and kind each base type's outline declares, functions told apart by their parameters.</summary>
    private async Task<Related> BaseSymbolsAsync(string path, TextPosition at, string label, RelatedAsk ask)
    {
        Anchor anchor = await AnchorAsync(path, at, ask);
        (string anchorPath, TextPosition from, string name, JvmLanguageClient client) = (anchor.Path, anchor.At, anchor.Name, anchor.Client);
        if (!client.HasTypeHierarchy)
        {
            return Refused($"The {ServerName(anchorPath)} language server gives no type hierarchy, which Base Symbols reads");
        }
        if ((await client.PrepareTypeHierarchyAsync(anchorPath, from.Line, from.Column, ask.For(Late(anchorPath, $"give the type hierarchy of '{name}'")))) is not [var root, ..])
        {
            return Refused(StillStarting(ask, "Base Symbols") ?? NotAnchored("Base Symbols", anchor) ?? $"No type or method at '{label}' to find the bases of");
        }
        // Asked from a place that is not the declaration, a server may answer with the type the place is in (kotlin-lsp at a
        // call): only an answer that names the symbol itself is taken.
        if (!anchor.Declared && !RelatedSymbols.IsType(root, name) && !RelatedSymbols.IsMethods(root))
        {
            return Refused(NotAnchored("Base Symbols", anchor));
        }
        IReadOnlyList<(JvmHierarchyItem Item, int Level)> bases = await RelatedSymbols.WalkAsync(root, client.SupertypesAsync,
            ask.For(Late(anchorPath, $"give the bases of '{name}'")));
        if (RelatedSymbols.IsType(root, name))
        {
            return Found(ask, [.. bases.Where(b => !RelatedSymbols.IsRoot(b.Item) || b.Level == 1).Select(b => Place(b.Item))]);
        }
        RelatedSymbols.Member? signature = await SignatureAtAsync(client, anchorPath, from, ask);
        if (RelatedSymbols.IsMethods(root))
        {
            return Found(ask, [.. bases.Where(b => RelatedSymbols.Declares(b.Item)).Select(b => Place(b.Item))], name, signature);
        }
        List<JvmLocation> places = [];
        Dictionary<string, JsonElement?> outlines = new(StringComparer.Ordinal);
        foreach ((JvmHierarchyItem type, _) in bases)
        {
            if (!outlines.TryGetValue(type.Uri, out JsonElement? outline))
            {
                outlines[type.Uri] = outline = await OutlineOfAsync(client, anchorPath, type, ask);
            }
            if (outline is { } read)
            {
                places.AddRange(RelatedSymbols.Overloads(RelatedSymbols.MembersIn(read, type.Line, type.Column, type.Name, name), signature)
                    .Select(m => new JvmLocation(type.Uri, type.LocalPath, m.Line, m.Column, m.Line, m.Column + name.Length)));
            }
        }
        return Found(ask, places, name, signature);
    }

    /// <summary>Derived Symbols from a place: the types deriving from a type through every level; the methods overriding a
    /// method, from JDT LS's method hierarchy, else the server's implementations of it without the method itself.</summary>
    private async Task<Related> DerivedSymbolsAsync(string path, TextPosition at, string label, RelatedAsk ask)
    {
        Anchor anchor = await AnchorAsync(path, at, ask);
        (string anchorPath, TextPosition from, string name, JvmLanguageClient client) = (anchor.Path, anchor.At, anchor.Name, anchor.Client);
        IReadOnlyList<JvmHierarchyItem> roots = client.HasTypeHierarchy
            ? await client.PrepareTypeHierarchyAsync(anchorPath, from.Line, from.Column, ask.For(Late(anchorPath, $"give the type hierarchy of '{name}'"))) : [];
        if (roots is [var root, ..] && (RelatedSymbols.IsType(root, name) || RelatedSymbols.IsMethods(root)))
        {
            IReadOnlyList<(JvmHierarchyItem Item, int Level)> derived = await RelatedSymbols.WalkAsync(root, client.SubtypesAsync,
                ask.For(Late(anchorPath, $"give what derives from '{name}'")));
            return RelatedSymbols.IsType(root, name)
                ? Found(ask, [.. derived.Select(d => Place(d.Item))])
                : Found(ask, [.. derived.Where(d => RelatedSymbols.Declares(d.Item)).Select(d => Place(d.Item))], name,
                    await SignatureAtAsync(client, anchorPath, from, ask));
        }
        if (!anchor.Declared)
        {
            return Refused(NotAnchored("Derived Symbols", anchor));
        }
        if (!client.HasImplementation)
        {
            return Refused($"The {ServerName(anchorPath)} language server finds no implementations, which Derived Symbols reads");
        }
        // The server's implementations of a method with a body may hold the method itself, which is not derived from it.
        IReadOnlyList<JvmLocation> own = await client.DefinitionLocationsAsync(anchorPath, from.Line, from.Column, ask.For(Late(anchorPath, $"say where '{name}' is declared")));
        IReadOnlyList<JvmLocation> found = await client.ImplementationAsync(anchorPath, from.Line, from.Column, ask.For(Late(anchorPath, $"give the implementations of '{name}'")));
        return Found(ask, [.. found.Where(f => !own.Any(o => SamePlace(o, f))
            && !(f.LocalPath is { } local && PathNames.Same(local, anchorPath) && f.Line == from.Line && f.Column == from.Column))], name);
    }

    /// <summary>The places found, or, where there are none and a server the answer came from is still starting, why.</summary>
    private static Related Found(RelatedAsk ask, IReadOnlyList<JvmLocation> places, string? member = null, RelatedSymbols.Member? signature = null) =>
        new(places, member, signature, places.Count == 0 ? StillStarting(ask, "this") : null);

    /// <summary>What the status line says of a server the answer came from that is still starting or reading the project,
    /// whose answers are not yet whole; null where each is ready.</summary>
    private static string? StillStarting(RelatedAsk ask, string action) => ask.Asked.FirstOrDefault(a => !a.Client.IsReady) is { Client: not null } starting
        ? $"The {ServerName(starting.Path)} language server is still starting or reading the project: {(action == "this" ? "try again" : action + " works")} once it is ready"
        : null;

    /// <summary>Whether two places are one: the same file (or address) and start.</summary>
    private static bool SamePlace(JvmLocation one, JvmLocation other) => one.Line == other.Line && one.Column == other.Column
        && (one.LocalPath is { } mine && other.LocalPath is { } theirs ? PathNames.Same(mine, theirs) : one.Uri == other.Uri);

    private static JvmLocation Place(JvmHierarchyItem item) => new(item.Uri, item.LocalPath, item.Line, item.Column, item.EndLine, item.EndColumn);

    /// <summary>Where an action asks from (<see cref="AnchorAsync"/>): a file, the name's start and the name, its server,
    /// whether the place is a declaration, and where the server said it is declared when that is no file of the project.</summary>
    private sealed record Anchor(string Path, TextPosition At, string Name, JvmLanguageClient Client, bool Declared, string? DeclaredIn);

    /// <summary>Why an action cannot start from a place that is no declaration: the symbol there is declared in a library's
    /// class or sources jar, which no server is asked from, or nowhere the server says; null at a declaration.</summary>
    private static string? NotAnchored(string action, Anchor anchor) => anchor.Declared ? null
        : anchor.DeclaredIn is { } elsewhere
            ? $"{action} cannot start from '{anchor.Name}' here: it is declared in {elsewhere}, outside the project's sources, which the {ServerName(anchor.Path)} language server is not asked from"
            : $"{action} cannot start from '{anchor.Name}': the {ServerName(anchor.Path)} language server finds no declaration of it";

    /// <summary>Where to ask from: the declaration of what is at a place, where the server declares it in a Java or Kotlin
    /// file (kotlin-lsp answers a hierarchy at a call with the type the call is in, not the one called), else the place
    /// itself; with the name there, from its start, the server of its file's language, and whether that place is a
    /// declaration (its own outline names it there) rather than a use of one declared elsewhere.</summary>
    private async Task<Anchor> AnchorAsync(string path, TextPosition at, RelatedAsk ask)
    {
        IReadOnlyList<JvmLocation> declared = await LanguageSession.DefinitionsAsync(path, at.Line, at.Column, ask.For(Late(path, "say where what is at the caret is declared")));
        bool itself = declared.Any(place => place.LocalPath is { } mine && PathNames.Same(mine, path)
            && place.Line == at.Line && place.Column <= at.Column && at.Column <= Math.Max(place.Column, place.EndColumn));
        bool moved = false;
        if (!itself && declared is [{ LocalPath: { } local } place] && Language(local) is not null && File.Exists(local))
        {
            (path, at, moved) = (local, new TextPosition(place.Line, place.Column), true);
        }
        string text = OpenText(path)?.ToString() ?? await File.ReadAllTextAsync(path, ask.For("Reading the declaration's file took too long"));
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
        TextPosition from = name.Length > 0 ? snapshot.GetPosition(start) : at;
        JvmLanguageClient client = await LanguageSession.ClientAsync(path, ask.For(Late(path, "start")));
        ask.Answered(client, path);
        bool declaration = itself || moved;
        if (!declaration && name.Length > 0)
        {
            // A server may say nothing at a declaration's own name: the file's outline names what is declared there.
            JsonElement outline = await client.RequestAsync("textDocument/documentSymbol", new { textDocument = DocumentId(path) },
                ask.For(Late(path, $"give the outline of {Path.GetFileName(path)}")));
            declaration = RelatedSymbols.Declares(outline, from.Line, from.Column);
        }
        string? declaredIn = declaration ? null : declared.Select(d => d.LocalPath is { } file ? Path.GetFileName(file) : AddressName(d.Uri)).FirstOrDefault();
        return new(path, from, name, client, declaration, declaredIn);
    }

    /// <summary>The file an address names, without its query: <c>String.class</c> of a <c>jdt://</c> class, <c>String.kt</c>
    /// of a <c>jar:</c> entry.</summary>
    private static string AddressName(string uri)
    {
        string bare = Uri.UnescapeDataString(uri.Split('?')[0]);
        return bare[(bare.LastIndexOf('/') + 1)..];
    }

    /// <summary>What the member at a place is, as its server's outline gives it: a property, or a function with its
    /// parameters' types; for a Java call the outline does not hold, as the Java server's hover card gives it; null where
    /// neither says.</summary>
    private static async Task<RelatedSymbols.Member?> SignatureAtAsync(JvmLanguageClient client, string path, TextPosition at, RelatedAsk ask)
    {
        JsonElement outline = await client.RequestAsync("textDocument/documentSymbol", new { textDocument = DocumentId(path) },
            ask.For(Late(path, $"give the outline of {Path.GetFileName(path)}")));
        if (RelatedSymbols.MemberAt(outline, at.Line, at.Column) is { } member)
        {
            return member;
        }
        if (Language(path) != "java" || !client.HasHover)
        {
            return null;
        }
        string card = JvmInlayHints.Hover(await client.RequestAsync("textDocument/hover", new { textDocument = DocumentId(path), position = Point(at) },
            ask.For(Late(path, $"give the hover card at {Path.GetFileName(path)}:{at.Line + 1}"))));
        return KotlinDeclarations.MemberInCard(card) is { } named
            ? new RelatedSymbols.Member(at.Line, at.Column, named.Parameters, Property: named.Parameters is null) : null;
    }

    /// <summary>The outline of the file a type of a hierarchy is in, asked of the server of the file's language (kotlin-lsp
    /// outlines no Java file), or for a place in no file of the server that gave it; null where it has none.</summary>
    private async Task<JsonElement?> OutlineOfAsync(JvmLanguageClient gave, string gavePath, JvmHierarchyItem type, RelatedAsk ask)
    {
        try
        {
            string serverPath = type.LocalPath is { } local && Language(local) is not null ? local : gavePath;
            JvmLanguageClient server = serverPath == gavePath ? gave : await LanguageSession.ClientAsync(serverPath, ask.For(Late(serverPath, "start")));
            JsonElement outline = await server.RequestAsync("textDocument/documentSymbol", new { textDocument = new { uri = type.Uri } },
                ask.For(Late(serverPath, $"give the outline of {type.Name}")));
            // Its answer is one the result depends on: a server still reading the project outlines nothing yet.
            ask.Answered(server, serverPath);
            return outline.ValueKind == JsonValueKind.Array ? outline : null;
        }
        catch (KotlinAnswerNotCurrentException) { throw; }
        catch (InvalidOperationException)
        {
            // A place the server keeps no outline of (a JDK's compiled class): its members are not found there.
            return null;
        }
    }

    /// <summary><see cref="KotlinFoundAsync"/>, with none where several builds have it: the compiled class is shown then.</summary>
    private async Task<(string Path, KotlinDeclarations.Found Found)?> KotlinForRelatedAsync(string from, (string Package, string Class) named, string? member, IReadOnlyList<string>? parameters, CancellationToken cancel)
    {
        try
        {
            return await KotlinFoundAsync(from, named, member, parameters, cancel);
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>The places of related symbols in files on disk, each once: a project's file as it is; a class the Kotlin
    /// class bridge made, at the Kotlin declaration of the class or <paramref name="member"/> (every one in doubt, where its
    /// parameters tell none apart); a JDK's or library's class from the Java server, at its type or member by the class's
    /// outline, as Go to Declaration writes it; a Kotlin library's source out of its sources jar. A place in a compiled class
    /// with no source (kotlin-lsp's <c>jrt:</c>), or one in a class whose outline does not show it, is left out, and why
    /// is added to <paramref name="notes"/>.</summary>
    private async Task<List<(string Path, TextPosition At, int EndLine, int EndColumn)>> ResolveRelatedAsync(string from, IReadOnlyList<JvmLocation> places, string? member,
        RelatedSymbols.Member? signature, RelatedAsk ask, List<string> notes)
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
                    string? className = named?.Class.Split('$')[^1];
                    if (named is { } compiled && HasLanguageClasses
                        && await KotlinForRelatedAsync(from, compiled, member, member is null ? null : signature?.Parameters,
                            ask.For($"Finding the Kotlin declaration of {className} took too long")) is { } kotlin)
                    {
                        foreach (TextPosition at in kotlin.Found.At is { } one ? [one] : kotlin.Found.DoubtfulAt ?? [])
                        {
                            Add(kotlin.Path, at, (member ?? className!).Length);
                        }
                    }
                    else if (LanguageSession.Running("java") is { } java
                        && await LanguageSession.MaterializeJdtClassAsync(java, place.Uri, ask.For($"The Java language server did not give the source of {className} in time")) is { } source)
                    {
                        if (place is not { Line: 0, Column: 0 } || className is null)
                        {
                            Add(source, new TextPosition(place.Line, place.Column), (member ?? className ?? string.Empty).Length);
                            continue;
                        }
                        // A hierarchy's place in a class is its top: the class's outline says where its type or member is.
                        IReadOnlyList<TextPosition> within = await PlacesInClassAsync(java, place.Uri, className, member, signature,
                            ask.For($"The Java language server did not give the outline of {className} in time"));
                        if (within.Count == 0)
                        {
                            notes.Add($"the outline of {className}'s source does not show {member ?? className}");
                        }
                        foreach (TextPosition at in within)
                        {
                            Add(source, at, (member ?? className).Length);
                        }
                    }
                }
                else if (place.Uri.StartsWith("jar:", StringComparison.OrdinalIgnoreCase)
                    && await LanguageSession.MaterializeJarSourceAsync(place.Uri, ask.For($"Reading {AddressName(place.Uri)} out of its sources jar took too long")) is { } source)
                {
                    Add(source, new TextPosition(place.Line, place.Column), length);
                }
            }
            catch (Exception error) when (error is IOException or InvalidOperationException or JsonException or UnauthorizedAccessException)
            {
                // A class the server cannot read out is left out, as Go to Implementation leaves it, and said where it was the only one.
                notes.Add(error.Message);
            }
        }
        return targets;
    }

    /// <summary>Where a JDK's or library's class the Java server reads out declares itself, or its members of
    /// <paramref name="member"/>'s name and kind, by the server's outline of the class.</summary>
    private static async Task<IReadOnlyList<TextPosition>> PlacesInClassAsync(JvmLanguageClient java, string uri, string className, string? member,
        RelatedSymbols.Member? signature, CancellationToken cancel)
    {
        JsonElement outline = await java.RequestAsync("textDocument/documentSymbol", new { textDocument = new { uri } }, cancel);
        if (member is null)
        {
            return RelatedSymbols.TypePlace(outline, -1, -1, className) is { } type ? [new TextPosition(type.Line, type.Column)] : [];
        }
        return [.. RelatedSymbols.Overloads(RelatedSymbols.MembersIn(outline, -1, -1, className, member), signature).Select(m => new TextPosition(m.Line, m.Column))];
    }
}
