using Passenger.Text;
using WayfarerWanderer.App.Shell.Navigation;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App;

/// <summary>What a signpost's word says, which a press on it lists.</summary>
public enum SignpostKind
{
    Usages,
    Implementations,
}

/// <summary>A signpost's word as its row holds it: what it says and the declaration under it, by its file and
/// where its name stands there (0-based), which a press on the word goes back to. It holds no offset in the
/// text beyond that place, so a row an edit only moved is kept as it was.</summary>
public sealed record SignpostWord(SignpostKind Kind, string Path, int Line, int Column, int EndColumn, string Name);

/// <summary>A signpost's words, as the counts say them.</summary>
public static class SignpostText
{
    /// <summary>How many places use a declaration, its declaration not counted.</summary>
    public static string Usages(int count) => count switch
    {
        0 => "no usages",
        1 => "1 usage",
        _ => $"{count} usages",
    };

    /// <summary>How many implementations a declaration has.</summary>
    public static string Implementations(int count) => count switch
    {
        0 => "no implementations",
        1 => "1 implementation",
        _ => $"{count} implementations",
    };
}

/// <summary>Which of a file's declarations a signpost heads, and what it may say of each, as the file's outline and
/// its text at that version have them.</summary>
internal sealed class SignpostRules
{
    private readonly IReadOnlyList<SymbolRow> outline;
    private readonly TextSnapshot snapshot;
    private readonly bool kotlin;
    private readonly SymbolRow? unwritten;
    private readonly HashSet<SymbolRow> launched = new(ReferenceEqualityComparer.Instance);

    public SignpostRules(IReadOnlyList<SymbolRow> outline, TextSnapshot snapshot, string path)
    {
        this.outline = outline;
        this.snapshot = snapshot;
        kotlin = System.IO.Path.GetExtension(path) == ".kt";
        unwritten = kotlin ? null : outline.FirstOrDefault(row => row is { Depth: 0, Kind: SymbolKind.Class } && !IsWritten(row));
        List<(int Index, SymbolRow Row)> mains = [.. outline.Select((row, index) => (index, row))
            .Where(at => at.row.Kind is SymbolKind.Method or SymbolKind.Function && SimpleName(at.row) == "main")];
        if (mains.Count == 0)
        {
            return;
        }
        HashSet<int> kotlinMains = kotlin
            ? [.. JunitMainDiscovery.Scan(string.Empty, path, snapshot.ToString(), kotlin: true).Select(main => main.Line - 1)]
            : [];
        launched.UnionWith(mains.Where(at => kotlin ? kotlinMains.Contains(at.Row.Position.Line) : IsJavaMain(at.Index, at.Row))
            .Select(at => at.Row));
    }

    /// <summary>Whether a signpost heads a declaration: a type, a method, a constructor or a function, not a field,
    /// variable or package, and not the class a compact source file (JEP 512) leaves unwritten, which the server
    /// lists at the top of the file.</summary>
    public bool Heads(SymbolRow row) => !ReferenceEquals(row, unwritten)
        && row.Kind is SymbolKind.Class or SymbolKind.Interface or SymbolKind.Enum
            or SymbolKind.Struct or SymbolKind.Method or SymbolKind.Function or SymbolKind.Constructor;

    /// <summary>Whether a declaration carries an implementations word beside its usages: an interface, an abstract
    /// type, or a method or function an override may answer. A static, private or final one has none, nor has a
    /// compact source file's own (its class is final).</summary>
    public bool CanBeImplemented(SymbolRow row) => row.Kind switch
    {
        SymbolKind.Interface => true,
        SymbolKind.Constructor => false,
        SymbolKind.Method or SymbolKind.Function =>
            !(unwritten is not null && row.Depth == 1) && !DeclarationText.RulesOutOverride(Header(row), kotlin),
        _ => snapshot.GetLineText(Math.Clamp(row.Position.Line, 0, snapshot.LineCount - 1))
            .Contains("abstract", StringComparison.OrdinalIgnoreCase),
    };

    /// <summary>Whether a declaration is a main the Java launcher starts, so one nothing calls is still used.</summary>
    public bool IsLaunched(SymbolRow row) => launched.Contains(row);

    private bool IsJavaMain(int index, SymbolRow row)
    {
        SymbolRow? holder = null;
        for (int at = index - 1, depth = row.Depth; at >= 0 && depth > 0; at--)
        {
            if (outline[at].Depth < depth)
            {
                // One in a local class the launcher cannot name.
                if (!outline[at].IsType)
                {
                    return false;
                }
                holder ??= outline[at];
                depth = outline[at].Depth;
            }
        }
        int after = Math.Min(snapshot.GetOffset(row.Position) + "main".Length, snapshot.Length);
        return DeclarationText.IsJavaMain(Header(row), snapshot.GetText(after, Math.Min(400, snapshot.Length - after)),
            holder?.Kind == SymbolKind.Class);
    }

    /// <summary>A declaration's text before its name: its annotations, modifiers and type.</summary>
    private string Header(SymbolRow row)
    {
        int name = snapshot.GetOffset(row.Position);
        int start = row.Start is { } from ? snapshot.GetOffset(from) : name;
        return start < name ? snapshot.GetText(start, name - start) : string.Empty;
    }

    /// <summary>Whether a type's name stands where its outline says it does.</summary>
    private bool IsWritten(SymbolRow row)
    {
        string name = SimpleName(row);
        int at = snapshot.GetOffset(row.Position);
        int end = at + name.Length;
        return end <= snapshot.Length && snapshot.GetText(at, name.Length) == name
            && (end == snapshot.Length || !IsNamePart(snapshot.GetText(end, 1)[0]));
    }

    /// <summary>A symbol's name without the parameters or type parameters a server writes after it.</summary>
    private static string SimpleName(SymbolRow row) => new([.. row.Name.TakeWhile(IsNamePart)]);

    private static bool IsNamePart(char c) => char.IsLetterOrDigit(c) || c is '_' or '$';
}
