// From Passenger d2808f43 src/Passenger.App/CSharp/RelatedSymbols.cs, MIT (notices/Passenger/LICENSE): its walk of a type
// hierarchy (nearest first, each type once, at most 200), and its test of the hierarchy's type against the caret's name,
// asked of JDT LS and kotlin-lsp in place of the C# server. A member's bases and derived members come from JDT LS's method
// hierarchy, or from kotlin-lsp's types and each one's outline, in place of Roslyn's references and the override keyword.
using System.Text.Json;
using Passenger.Core;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App;

/// <summary>A Java or Kotlin symbol's base and derived symbols through its server's type hierarchy, which Base and Derived
/// Symbols go to.</summary>
internal static class RelatedSymbols
{
    /// <summary>A type hierarchy walked one way from a type, nearest first, each type once (so a cycle a server gives ends),
    /// each with its level (1 for the type's own bases or subtypes): at most <see cref="MostTypes"/>, so an interface the
    /// whole project implements stays quick.</summary>
    public static async Task<IReadOnlyList<(JvmHierarchyItem Item, int Level)>> WalkAsync(JvmHierarchyItem from,
        Func<JvmHierarchyItem, CancellationToken, Task<IReadOnlyList<JvmHierarchyItem>>> next, CancellationToken cancel)
    {
        List<(JvmHierarchyItem Item, int Level)> found = [];
        HashSet<(string, int, int)> seen = [Key(from)];
        Queue<(JvmHierarchyItem Item, int Level)> waiting = new([(from, 0)]);
        while (waiting.Count > 0 && found.Count < MostTypes)
        {
            (JvmHierarchyItem type, int level) = waiting.Dequeue();
            foreach (JvmHierarchyItem related in (await next(type, cancel)).OrderBy(t => t.Name, StringComparer.Ordinal))
            {
                if (found.Count < MostTypes && seen.Add(Key(related)))
                {
                    found.Add((related, level + 1));
                    waiting.Enqueue((related, level + 1));
                }
            }
        }
        return found;
    }

    public const int MostTypes = 200;

    /// <summary>A type told from another by its file (its address where it is in none) and place.</summary>
    private static (string, int, int) Key(JvmHierarchyItem item) =>
        (item.LocalPath is { } local ? PathNames.Canonical(local) : item.Uri, item.Line, item.Column);

    /// <summary>Whether the type hierarchy's type is the symbol named at the caret rather than the type its member is in: a
    /// method's hierarchy is never a type's, however its method is named (a Java method named as its class).</summary>
    public static bool IsType(JvmHierarchyItem type, string name) => name.Length > 0 && Bare(type.Name) == name && !IsMethods(type);

    /// <summary>A name without its type parameters or parameters, as the caret's word is.</summary>
    public static string Bare(string name) => name.Split('<', '(')[0].Trim();

    /// <summary>Whether a type is java.lang.Object (kotlin.Any), every class's base, which Base Symbols lists only for a type
    /// that has it as its own.</summary>
    public static bool IsRoot(JvmHierarchyItem type) => (Bare(type.Name), type.Detail) is ("Object", "java.lang" or "java.lang.Object") or ("Any", "kotlin" or "kotlin.Any");

    /// <summary>Whether the hierarchy is a method's, as JDT LS gives it for a method (its item's data names the method): each
    /// type in it at the method where it declares one.</summary>
    public static bool IsMethods(JvmHierarchyItem type) =>
        type.Raw.ValueKind == JsonValueKind.Object && type.Raw.TryGetProperty("data", out JsonElement data)
        && data.ValueKind == JsonValueKind.Object && data.TryGetProperty("method_name", out _);

    /// <summary>Whether a type of a method's hierarchy declares the method: JDT LS gives one that only passes it on as of
    /// symbol kind Null (21), at the type's name.</summary>
    public static bool Declares(JvmHierarchyItem type) => type.Kind != 21;

    /// <summary>The members named <paramref name="name"/> an outline (<c>textDocument/documentSymbol</c>, as a tree) declares
    /// in the type <paramref name="typeName"/>, the one at <paramref name="line"/>:<paramref name="column"/> or else the one of
    /// its name, each with its parameters' types where the outline says them (JDT LS in the name, <c>describe(String)</c>;
    /// kotlin-lsp in the detail, <c>(String): String</c>).</summary>
    public static IReadOnlyList<Member> MembersIn(JsonElement outline, int line, int column, string typeName, string name) =>
        TypeIn(outline, line, column, typeName) is { } found && found.TryGetProperty("children", out JsonElement children) && children.ValueKind == JsonValueKind.Array
            ? [.. children.EnumerateArray()
                .Where(c => Kind(c) is MethodKind or FunctionKind or PropertyKind && Bare(Text(c, "name")) == name)
                .Select(c => MemberOf(c, At(c).Line, At(c).Column))]
            : [];

    /// <summary>Where an outline names the type <paramref name="typeName"/>: the one at <paramref name="line"/>:
    /// <paramref name="column"/>, else the only one of its name; null for none.</summary>
    public static (int Line, int Column)? TypePlace(JsonElement outline, int line, int column, string typeName) =>
        TypeIn(outline, line, column, typeName) is { } found ? At(found) : null;

    private static JsonElement? TypeIn(JsonElement outline, int line, int column, string typeName)
    {
        List<JsonElement> types = [];
        Collect(outline, types);
        return types.FirstOrDefault(t => At(t) == (line, column)) is { ValueKind: JsonValueKind.Object } placed ? placed
            : types.Where(t => Bare(Text(t, "name")) == Bare(typeName)).ToList() is [var only] ? only : null;
    }

    /// <summary>The member an outline declares at <paramref name="line"/>:<paramref name="column"/>, at any depth.</summary>
    public static Member? MemberAt(JsonElement outline, int line, int column)
    {
        List<JsonElement> all = [];
        Collect(outline, all, members: true);
        return all.FirstOrDefault(m => Kind(m) is MethodKind or FunctionKind or PropertyKind && At(m) == (line, column)) is { ValueKind: JsonValueKind.Object } found
            ? MemberOf(found, line, column) : null;
    }

    /// <summary>Whether an outline declares any symbol, a type's or a member's, whose name starts at
    /// <paramref name="line"/>:<paramref name="column"/>.</summary>
    public static bool Declares(JsonElement outline, int line, int column)
    {
        List<JsonElement> all = [];
        Collect(outline, all, members: true);
        return all.Any(s => At(s) == (line, column));
    }

    private static Member MemberOf(JsonElement symbol, int line, int column) =>
        Kind(symbol) == PropertyKind ? new Member(line, column, null, Property: true) : new Member(line, column, ParametersOf(symbol));

    /// <summary>A member of a type at its name's place: a function with its parameters' types (null where unsaid), or a
    /// property.</summary>
    public sealed record Member(int Line, int Column, IReadOnlyList<string>? Parameters, bool Property = false);

    /// <summary>The candidates that <paramref name="sought"/> overrides or is overridden by: a property's properties, and a
    /// function's functions of as many parameters whose types are its own (a Java type matched with its Kotlin one, a type
    /// parameter with any, an array never with one value). Where the types leave more than one, each stays: they are listed,
    /// not chosen among; and so are those whose parameters are unsaid. Where nothing is known of it, every one of its name.</summary>
    public static IReadOnlyList<Member> Overloads(IReadOnlyList<Member> candidates, Member? sought) =>
        sought is null ? candidates
        : [.. candidates.Where(c => c.Property == sought.Property && (sought.Parameters is null || c.Parameters is null
            || (c.Parameters.Count == sought.Parameters.Count && c.Parameters.Zip(sought.Parameters).All(pair => SameType(pair.First, pair.Second)))))];

    /// <summary>Whether two parameters' types are one, each in Java or in Kotlin.</summary>
    private static bool SameType(string one, string other) =>
        KotlinDeclarations.Bare(one) == KotlinDeclarations.Bare(other) || KotlinDeclarations.SameType(one, other) || KotlinDeclarations.SameType(other, one);

    /// <summary>The parameters' types a symbol of an outline says: in its name's brackets, else its detail's.</summary>
    private static IReadOnlyList<string>? ParametersOf(JsonElement symbol)
    {
        string name = Text(symbol, "name");
        string detail = Text(symbol, "detail").TrimStart();
        string? listed = name.IndexOf('(') is int open and >= 0 ? name[open..] : detail.StartsWith('(') ? detail : null;
        if (listed is null)
        {
            return null;
        }
        int depth = 0;
        int start = 1;
        List<string> types = [];
        for (int at = 0; at < listed.Length; at++)
        {
            char c = listed[at];
            // The arrow of a function type ((String) -> Unit) closes nothing.
            if (c == '>' && at > 0 && listed[at - 1] == '-')
            {
                continue;
            }
            if (c is '(' or '<' or '[')
            {
                depth++;
            }
            else if (c is ')' or '>' or ']')
            {
                depth--;
                if (depth == 0)
                {
                    types.Add(listed[start..at]);
                    break;
                }
            }
            else if (c == ',' && depth == 1)
            {
                types.Add(listed[start..at]);
                start = at + 1;
            }
        }
        return [.. types.Select(t => t.Trim()).Where(t => t.Length > 0)];
    }

    private const int ClassKind = 5;
    private const int MethodKind = 6;
    private const int PropertyKind = 7;
    private const int EnumKind = 10;
    private const int InterfaceKind = 11;
    private const int FunctionKind = 12;
    private const int ObjectKind = 19;
    private const int StructKind = 23;

    /// <summary>The types of an outline, at any depth, or with <paramref name="members"/> every symbol.</summary>
    private static void Collect(JsonElement symbols, List<JsonElement> into, bool members = false)
    {
        if (symbols.ValueKind != JsonValueKind.Array)
        {
            return;
        }
        foreach (JsonElement symbol in symbols.EnumerateArray().Where(s => s.ValueKind == JsonValueKind.Object))
        {
            if (members || Kind(symbol) is ClassKind or EnumKind or InterfaceKind or ObjectKind or StructKind)
            {
                into.Add(symbol);
            }
            if (symbol.TryGetProperty("children", out JsonElement children))
            {
                Collect(children, into, members);
            }
        }
    }

    private static int Kind(JsonElement symbol) => symbol.TryGetProperty("kind", out JsonElement kind) && kind.TryGetInt32(out int value) ? value : 0;

    private static string Text(JsonElement symbol, string property) =>
        symbol.TryGetProperty(property, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : string.Empty;

    /// <summary>Where a symbol's name starts, from its selection range (its whole range where it gives none).</summary>
    private static (int Line, int Column) At(JsonElement symbol)
    {
        JsonElement range = symbol.TryGetProperty("selectionRange", out JsonElement named) ? named
            : symbol.TryGetProperty("range", out JsonElement whole) ? whole : default;
        return range.ValueKind == JsonValueKind.Object && range.TryGetProperty("start", out JsonElement start)
            && start.TryGetProperty("line", out JsonElement line) && start.TryGetProperty("character", out JsonElement character)
            ? (line.GetInt32(), character.GetInt32()) : (-1, -1);
    }
}
