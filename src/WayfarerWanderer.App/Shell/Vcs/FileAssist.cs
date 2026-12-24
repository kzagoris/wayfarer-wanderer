using Passenger.Editor;
using Passenger.Text;

namespace WayfarerWanderer.App.Shell.Vcs;

/// <summary>One suggestion a file's own help offers: what is put in, its kind as the protocol numbers one (17 a file, 19 a
/// folder, 10 a property, 20 a value), the few words beside it, and what its card says.</summary>
public sealed record AssistItem(string Label, int Kind, string? Detail, string Said)
{
    /// <summary>What is put in where it is not the label (a name in its database's quotes); null for the label.</summary>
    public string? Insert { get; init; }
}

/// <summary>The files Go to Declaration goes to from a file of its own help, as full paths, and why they may not be all of
/// them (a walk cut short, folders passed over), or null where they are.</summary>
public sealed record AssistDeclared(IReadOnlyList<string> Files, string? Partial);

/// <summary>The editor's help for a kind of file no language server reads, which Wayfarer answers for itself (after
/// Passenger's <c>LanguageAssist</c>): what completion offers and where it goes, what the hover card says of a line, and
/// the marks its text gets. Every answer is of the text given, so a caller checks the text has not moved on since.</summary>
public interface IFileAssist
{
    /// <summary>Whether the file at <paramref name="path"/> is one this helps with.</summary>
    bool Owns(string path);

    /// <summary>The characters beyond a name's that narrow the list rather than close it.</summary>
    string WordCharacters { get; }

    /// <summary>Where an item put at <paramref name="caret"/> goes, from its start to the end of what it replaces; null
    /// where nothing goes.</summary>
    (int Start, int End)? Spot(string text, int caret);

    /// <summary>Whether <paramref name="typed"/>, just typed with the caret now after it, opens the list.</summary>
    bool Opens(string text, int caret, char typed);

    /// <summary>The suggestions at <paramref name="caret"/>, in the order they are listed; empty for none.</summary>
    Task<IReadOnlyList<AssistItem>> ItemsAsync(string path, string text, int caret, CancellationToken cancel);

    /// <summary>The hover card at <paramref name="offset"/> as Markdown; null for none. <paramref name="modified"/> says
    /// the text differs from the file saved.</summary>
    Task<string?> HoverAsync(string path, TextSnapshot text, bool modified, int offset, CancellationToken cancel);

    /// <summary>The marks the text gets.</summary>
    Task<IReadOnlyList<Marker>> MarksAsync(string path, TextSnapshot text, CancellationToken cancel);

    /// <summary>The files Go to Declaration goes to from <paramref name="offset"/> (an .editorconfig section's glob: the
    /// files it matches), as full paths; null where the help declares nothing there.</summary>
    Task<AssistDeclared?> DeclaredAsync(string path, TextSnapshot text, int offset, CancellationToken cancel) =>
        Task.FromResult<AssistDeclared?>(null);
}
