// After Passenger 32c967849 src/Passenger.App/CSharp/SqlAssist.cs and Database/SqlConsoleChecks.cs, MIT
// (notices/Passenger/LICENSE): their completion, formatting and marks as one of Wayfarer's IFileAssist helps, one for each
// language a console is written in, as a help is asked of a text alone.
using Passenger.Core;
using Passenger.Editor;
using Passenger.Text;
using WayfarerWanderer.App.Shell.Languages;
using WayfarerWanderer.App.Shell.Vcs;

namespace WayfarerWanderer.App.Shell.Database;

/// <summary>A SQL, CQL, MongoDB or Redis file's help, from its console's connection as it stands: the columns of the tables
/// its statement names, after a table's name or alias and a dot its columns, every table and view, the schemas and the
/// database's words (<see cref="SqlCompletions"/>, <see cref="ShellCompletions"/>, <see cref="RedisCompletions"/>); a file of
/// no connection, or one not opened yet this session, the words alone. A SQL console is marked where it names a table or
/// column its connection's schema does not hold (<see cref="SqlChecks"/>). No connection is ever opened for it.</summary>
/// <param name="language">The language whose files it helps with.</param>
/// <param name="live">A file's database and what its connection holds, by its path; null for a file of no connection.</param>
internal sealed class SqlAssist(Language language, Func<string, (DatabaseKind Kind, Task<SqlCatalog?> Catalog)?> live) : IFileAssist
{
    private bool IsShell => language == Language.MongoDb;

    private bool IsRedis => language == Language.Redis;

    public bool Owns(string path) => Language.ForPath(path) == language;

    /// <summary>A Redis key holds the punctuation its naming takes (user:42, cart.items).</summary>
    public string WordCharacters => IsRedis ? "_$:.-{}*@#/" : "_$";

    public (int Start, int End)? Spot(string text, int caret)
    {
        if (InLiteral(text, caret))
        {
            return null;
        }
        if (IsRedis)
        {
            return RedisCommands.WordAt(text, caret);
        }
        int start = caret;
        while (start > 0 && SqlNames.Continues(text[start - 1]))
        {
            start--;
        }
        int end = caret;
        while (end < text.Length && SqlNames.Continues(text[end]))
        {
            end++;
        }
        return (start, end);
    }

    /// <summary>A name typed as a word's first letter, or a dot after a name, opens the list; in MongoDB's shell a $ too.</summary>
    public bool Opens(string text, int caret, char typed)
    {
        bool startsName = (SqlNames.Starts(typed) || IsShell && typed == '$')
            && (caret < 2 || (IsRedis ? char.IsWhiteSpace(text[caret - 2]) : !SqlNames.Continues(text[caret - 2])));
        bool afterDot = !IsRedis && typed == '.' && caret >= 2
            && (SqlNames.Continues(text[caret - 2]) || text[caret - 2] is '"' or ']' or '`' || IsShell && text[caret - 2] == ')');
        return (startsName || afterDot) && !InLiteral(text, caret);
    }

    public async Task<IReadOnlyList<AssistItem>> ItemsAsync(string path, string text, int caret, CancellationToken cancel)
    {
        (DatabaseKind Kind, Task<SqlCatalog?> Catalog)? known = live(path);
        SqlCatalog? catalog = known is { } connected ? await connected.Catalog.WaitAsync(cancel) : null;
        return await BackgroundWork.Run<IReadOnlyList<AssistItem>>(() =>
        {
            IReadOnlyList<SqlCompletions.Candidate> candidates = IsShell ? ShellCompletions.At(text, caret, catalog).Items
                : IsRedis ? RedisCompletions.At(text, caret, catalog).Items
                : SqlCompletions.At(text, caret, known?.Kind ?? (language == Language.Cql ? DatabaseKind.Cassandra : DatabaseKind.Sqlite), catalog).Items;
            // As the language server's protocol numbers a field, a class, a module and a keyword.
            return [.. candidates.OrderBy(c => c.Kind).Select(c => new AssistItem(c.Label, c.Kind switch
            {
                SqlCompletions.Kind.Column => 5,
                SqlCompletions.Kind.Table => 7,
                SqlCompletions.Kind.Schema => 9,
                _ => 14,
            }, c.Detail, $"{c.Label}: {c.Detail}") { Insert = c.Insert })];
        }, cancel);
    }

    public Task<string?> HoverAsync(string path, TextSnapshot text, bool modified, int offset, CancellationToken cancel) => Task.FromResult<string?>(null);

    public async Task<IReadOnlyList<Marker>> MarksAsync(string path, TextSnapshot text, CancellationToken cancel)
    {
        if (language != Language.Sql || live(path) is not { } known)
        {
            return [];
        }
        SqlCatalog? catalog = await known.Catalog.WaitAsync(cancel);
        string written = text.ToString();
        return await BackgroundWork.Run<IReadOnlyList<Marker>>(() =>
        [
            .. (catalog is null ? [] : SqlChecks.Of(written, known.Kind, catalog)).Select(p => new Marker(TextRange.FromBounds(p.Start, p.End), MarkerKind.Error, p.Message)),
            .. SqlWholeTables.Of(written, known.Kind).Select(w => new Marker(TextRange.FromBounds(w.Start, w.End), MarkerKind.Info, w.Said(rows: null))),
        ], cancel);
    }

    /// <summary>The edit that lays out a file's statements, those <paramref name="within"/> touches alone where it is given,
    /// indented and broken as the file is; null where they are laid out already, or it touches none.</summary>
    public static TextEdit? Format(string text, string lineEnding, TextRange? within, DatabaseKind kind, SqlFormatOptions options)
    {
        (int start, int end) = (0, text.Length);
        if (within is { } range)
        {
            List<(int Start, int End)> touched = [.. SqlText.Statements(text, kind).Where(s => s.End >= range.Start && s.Start <= range.End)];
            if (touched.Count == 0)
            {
                return null;
            }
            (start, end) = (touched[0].Start, touched[^1].End);
        }
        string part = text[start..end].ReplaceLineEndings("\n");
        string laid = SqlFormatter.Format(part, kind, options);
        return laid == part ? null : new TextEdit(start, end - start, laid.ReplaceLineEndings(lineEnding));
    }

    /// <summary>Whether the caret stands in a string or a comment, where nothing is offered.</summary>
    private bool InLiteral(string text, int caret)
    {
        int at = 0;
        while (at < caret)
        {
            int? skipped = IsShell ? DocumentShell.Skipped(text, at) : IsRedis ? RedisCommands.Skipped(text, at)
                : text[at] is '\'' or '-' or '/' ? SqlText.Skipped(text, at, DatabaseKind.Postgres) : null;
            if (skipped is not { } past)
            {
                at++;
                continue;
            }
            // A line comment that runs to the caret holds it.
            bool line = !IsShell && !IsRedis && text[at] == '-' || IsRedis && text[at] == '#' || IsShell && text[at] == '/' && at + 1 < text.Length && text[at + 1] == '/';
            if (past > caret || past == caret && line)
            {
                return true;
            }
            at = past;
        }
        return false;
    }
}
