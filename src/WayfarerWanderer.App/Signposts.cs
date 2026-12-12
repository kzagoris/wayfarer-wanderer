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
