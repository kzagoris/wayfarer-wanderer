// From Passenger 32c967849 src/Passenger.App/Containers/ComposeCheck.cs, MIT (notices/Passenger/LICENSE): Compose's errors
// alone. Left out: the hints of what each ${VAR} comes to and of an override's values, .NET connection strings, and fixes.
using System.Text.RegularExpressions;
using Passenger.Core;
using Passenger.Text;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App.Shell.Containers;

/// <summary>A compose file as Compose itself reads it, for the files it reads unasked in a folder (the first base, and the
/// first override beside it): the file's text as typed, the other's from disk, the folder's .env as Compose reads it.
/// <c>docker compose config</c>'s error is the file's problem where its message names a place, else on the first line; an
/// error of the other file's is that file's to show. A file Compose reads only with -f is given nothing.</summary>
internal static partial class ComposeCheck
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(20);

    /// <summary>What Compose finds wrong with a file's text, off the UI thread; nothing with no engine or Compose.</summary>
    public static async Task<IReadOnlyList<JvmDiagnostic>> CheckAsync(ContainerEngine engine, string path, TextSnapshot snapshot, CancellationToken cancel)
    {
        EngineState state = await engine.StateAsync(cancel: cancel);
        if (!state.IsReady || ReadWith(path) is not { } readWith)
        {
            return [];
        }
        string text = snapshot.ToString();
        string folder = Path.GetDirectoryName(path)!;
        (bool isBase, string? partner) = readWith;
        string[] files = partner is null ? ["-"] : isBase ? ["-", partner] : [partner, "-"];
        ChildResult model = await ConfigAsync(engine, folder, files, text, cancel);
        if (model.Succeeded)
        {
            return [];
        }
        string said = Error(model, folder);
        if (said.Contains(RemoteRefused, StringComparison.Ordinal))
        {
            return [];
        }
        (string? named, string message) = Named(said);
        if (named is not null and not "-" && !PathNames.Same(PathNames.Canonical(Path.IsPathRooted(named) ? named : Path.Combine(folder, named)), path))
        {
            return [];
        }
        if (named is null && partner is not null)
        {
            // Named by neither: the file's own when the file alone fails the same way, else its partner's.
            ChildResult alone = await ConfigAsync(engine, folder, ["-"], text, cancel);
            if (alone.Succeeded || Error(alone, folder) != said)
            {
                return [];
            }
        }
        return [ContainerFileChecks.Found(path, snapshot, Place(snapshot, message), JvmDiagnosticSeverity.Error, message, null, "Compose")];
    }

    /// <summary>Whether Compose reads a file unasked in its folder (the first base there, or the first override beside it),
    /// and the other file it reads with it (canonical); null for a file it reads only when named with -f.</summary>
    internal static (bool IsBase, string? Partner)? ReadWith(string path)
    {
        string folder = Path.GetDirectoryName(path)!;
        string? first = Canonical(ComposeFiles.In(folder));
        string? second = first is null ? null : Canonical(ComposeFiles.OverrideIn(folder));
        bool isBase = first is not null && PathNames.Same(first, path);
        return isBase || (second is not null && PathNames.Same(second, path)) ? (isBase, isBase ? second : first) : null;
    }

    private static string? Canonical(string? path) => path is null ? null : PathNames.Canonical(path);

    /// <summary><c>docker compose config</c> on the files given, <c>-</c> the text typed, in the file's folder as the project's.</summary>
    private static Task<ChildResult> ConfigAsync(ContainerEngine engine, string folder, string[] files, string text, CancellationToken cancel)
    {
        List<string> words = ["compose", "--project-directory", folder];
        foreach (string file in files)
        {
            words.AddRange(["-f", file]);
        }
        words.AddRange(["config", "--format", "json", "--no-path-resolution"]);
        return Offline(engine, words, folder, files.Contains("-") ? text : null, cancel);
    }

    /// <summary>A Compose command that reaches no network: an <c>include</c> of a Git repository or an OCI artifact, which
    /// Compose fetches by default, is refused (<see cref="RemoteRefused"/>), so a file is checked on this computer alone.</summary>
    private static Task<ChildResult> Offline(ContainerEngine engine, IEnumerable<string> words, string folder, string? input, CancellationToken cancel)
    {
        System.Diagnostics.ProcessStartInfo start = engine.Command(words, folder);
        start.Environment["COMPOSE_EXPERIMENTAL_GIT_REMOTE"] = "false";
        start.Environment["COMPOSE_EXPERIMENTAL_OCI_REMOTE"] = "false";
        return ChildProcesses.RunAsync(start, input, Limit, cancel, answers: [1], mostOutput: ContainerEngine.MostOutput);
    }

    /// <summary>What Compose says of a remote include it was told not to fetch: no problem of the file's, so nothing is marked.</summary>
    private const string RemoteRefused = "remote resource is disabled";

    /// <summary>What Compose said of the failure: its last line that is not one of its log's warnings, its secrets masked
    /// (what it interpolated from the folder's .env among them).</summary>
    private static string Error(ChildResult result, string folder) =>
        result.Error.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .LastOrDefault(l => !l.StartsWith("time=", StringComparison.Ordinal) && !ContainerEngine.ProviderFailed(l)) is { } last
            ? ContainerSecrets.InSaid(last, folder) : ContainerEngine.Said(result, folder);

    /// <summary>The file a message names (its schema's check, its parse), "-" for the text typed, and the message after it.</summary>
    private static (string? File, string Message) Named(string said)
    {
        foreach (string lead in (string[])["validating ", "failed to parse "])
        {
            if (said.StartsWith(lead, StringComparison.Ordinal) && said.IndexOf(": ", lead.Length, StringComparison.Ordinal) is int colon and > 0)
            {
                return (said[lead.Length..colon], said[(colon + 2)..]);
            }
        }
        return (null, said);
    }

    /// <summary>A file's text from disk, for a place in it; null when it cannot be read.</summary>
    private static TextSnapshot? Disk(string path)
    {
        try
        {
            return TextSnapshot.From(File.ReadAllText(path));
        }
        catch (Exception unread) when (unread is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Where Compose's message puts a problem in the text: a parser's line and column, a line, or a path of its
    /// model found there (a key, or the scalar a path to a value names); else the first line.</summary>
    internal static TextRange Place(TextSnapshot text, string said)
    {
        if (ParserPlace().Match(said) is { Success: true } parsed && Number(parsed.Groups[1]) is { } at && Number(parsed.Groups[2]) is { } column)
        {
            int line = Math.Clamp(at - 1, 0, text.LineCount - 1);
            TextRange whole = ContainerFileChecks.Lines(text, line, line);
            int offset = text.GetOffset(new TextPosition(line, Math.Clamp(column - 1, 0, text.GetLine(line).Length)));
            return offset < whole.End ? TextRange.FromBounds(Math.Max(offset, whole.Start), whole.End) : whole;
        }
        if (LinePlace().Matches(said) is { Count: > 0 } lines && Number(lines[^1].Groups[1]) is { } last)
        {
            return ContainerFileChecks.Lines(text, last - 1, last - 1);
        }
        if (ModelPath(said) is { } path && Deepest(ComposeText.Of(text.ToString()), path) is { } entry)
        {
            return entry.Path.Count == path.Count && entry.ValueStart >= 0
                ? TextRange.FromBounds(entry.ValueStart, entry.ValueEnd) : TextRange.FromBounds(entry.KeyStart, entry.KeyEnd);
        }
        return ContainerFileChecks.Lines(text, 0, 0);

        static int? Number(Group digits) =>
            int.TryParse(digits.ValueSpan, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int number) ? number : null;
    }

    /// <summary>The entry of the longest part of a path the text has.</summary>
    private static ComposeEntry? Deepest(ComposeText read, IReadOnlyList<string> path)
    {
        for (int length = path.Count; length > 0; length--)
        {
            if (read.At([.. path.Take(length)]) is { } entry)
            {
                return entry;
            }
        }
        return null;
    }

    /// <summary>The path of Compose's model a message names: a property the schema has not (after the path it is under), a
    /// value it could not interpolate, a path it begins with, or a service and what of it refers to nothing.</summary>
    private static IReadOnlyList<string>? ModelPath(string said)
    {
        if (Interpolating().Match(said) is { Success: true } interpolating)
        {
            return Steps(interpolating.Groups[1].Value);
        }
        if (Leading().Match(said) is { Success: true } leading)
        {
            List<string> path = [.. Steps(leading.Groups[1].Value)];
            if (Additional().Match(said) is { Success: true } additional)
            {
                path.Add(additional.Groups[1].Value);
            }
            return path;
        }
        if (Service().Match(said) is { Success: true } service)
        {
            string name = service.Groups[1].Value;
            string? what = said.Contains("depends on", StringComparison.Ordinal) ? "depends_on"
                : said.Contains("undefined network", StringComparison.Ordinal) ? "networks"
                : said.Contains("undefined volume", StringComparison.Ordinal) ? "volumes"
                : said.Contains("undefined secret", StringComparison.Ordinal) ? "secrets"
                : said.Contains("undefined config", StringComparison.Ordinal) ? "configs" : null;
            return what is null ? ["services", name] : ["services", name, what];
        }
        return null;

        static string[] Steps(string dotted) => [.. dotted.Split('.').Where(s => s.Length > 0 && s != "[]")];
    }

    [GeneratedRegex(@"\bL(\d+)\.C(\d+)")]
    private static partial Regex ParserPlace();

    [GeneratedRegex(@"(?<![\w.])line (\d+):")]
    private static partial Regex LinePlace();

    [GeneratedRegex(@"^error while interpolating ([^\s:]+):")]
    private static partial Regex Interpolating();

    [GeneratedRegex(@"^((?:services|networks|volumes|configs|secrets|include|models)(?:\.[^\s.:]+)+)\b")]
    private static partial Regex Leading();

    [GeneratedRegex(@"additional propert(?:y|ies) '([^']+)'")]
    private static partial Regex Additional();

    [GeneratedRegex(@"\bservice ""([^""]+)""")]
    private static partial Regex Service();
}
