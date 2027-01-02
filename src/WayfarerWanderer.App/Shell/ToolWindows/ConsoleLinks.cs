// From Passenger e08cf5173 src/Passenger.App/ToolWindows/ConsoleLinks.cs, MIT (notices/Passenger/LICENSE)
// Adapted for JVM output: Java and Kotlin stack frames, javac/kotlinc/Maven compiler
// messages, terminal paths and web addresses; the .NET frame, container port mapping
// and .NET build/restore links of the original are dropped.
using System.Text.RegularExpressions;
using Passenger.Core;
using Passenger.Editor;
using Passenger.Text;

namespace WayfarerWanderer.App.Shell.ToolWindows;

/// <summary>What a link in a console or the terminal opens: a file at a line and column (from zero) in the editor, a
/// folder in the file manager, or an address in the person's browser.</summary>
public abstract record LinkTarget;

/// <summary>A file on this machine, opened in the editor at a zero-based position.</summary>
public sealed record FileLink(string Path, TextPosition Position) : LinkTarget
{
    /// <summary>The last line of the range it names (File.java:240-263), from zero; null for one place.</summary>
    public int? Last { get; init; }
}

/// <summary>A class in the JDK or a dependency jar, opened as library source: its qualified class name, the file the
/// frame named, the frame's one-based line, and where known the <c>jdt://</c> address the language server gave
/// for it (null where the host resolves it from the class name).</summary>
public sealed record LibraryLink(string ClassName, string FileName, int Line, string? Uri = null) : LinkTarget;

/// <summary>A folder a click shows in the person's file manager.</summary>
public sealed record FolderLink(string Path) : LinkTarget;

/// <summary>An address a click opens in the person's browser.</summary>
public sealed record WebLink(Uri Address) : LinkTarget;

/// <summary>A path on this machine a program linked in the terminal (OSC 8), as it named it: its file opens in the
/// editor, or its folder in the file manager, whichever the disk has once it is clicked, at the lines its address names, if any.</summary>
public sealed record ProgramFileLink(string Path, LinkedLines? Lines = null) : LinkTarget;

/// <summary>A class that several of the builds in the folder have, and nothing tells which of them wrote its name: the file of each, at one place.</summary>
public sealed record SeveralFilesLink(string ClassName, IReadOnlyList<string> Files, TextPosition Position) : LinkTarget;

/// <summary>A link in a line of text: where it starts in the line, how long it is, and what it opens. A hidden one
/// (the terminal's file paths) is drawn as plain text until Cmd or Ctrl is held over it.</summary>
public readonly record struct FoundLink(int Start, int Length, LinkTarget Target, bool Hidden = false);

/// <summary>The links in a console's or terminal's lines: Java and Kotlin stack frames (plain, classloader- and
/// module-prefixed, inner classes, Kotlin file facades, constructors and lambdas), compiler messages as
/// <see cref="OutputDiagnostics"/> reads them (javac, Maven's <c>[line,column]</c>, kotlinc's <c>e: file://…</c>),
/// a <c>Caused by:</c> exception class, web addresses, and — for the terminal (<see cref="FilePaths"/>) — any path
/// to a file or folder, with a line and column after it or not. A path is a link only to one there is, a relative
/// one found under the folders or source roots given, in order. The disk and the class resolver are asked off the
/// window's thread, each answer (a missing one included) remembered, and <see cref="Changed"/> raised on the UI
/// thread when answers land so waiting lines are read again. A line's links are kept while its text is the same,
/// found again by its characters, so drawing a line again finds nothing new. As a highlighter it colours them, for
/// a view with no colours of its own (the tests window's failure detail, say).</summary>
public sealed partial class ConsoleLinks : IHighlighter
{
    /// <summary>Lines longer than this have no links: output written without line breaks costs nothing more to draw.</summary>
    private const int LongestLine = 4096;

    /// <summary>How many lines' links, and files' answers, are kept before they are forgotten all at once.</summary>
    private const int Kept = 2048;

    private static readonly FoundLink[] Empty = [];

    private readonly object gate = new();

    private readonly Dictionary<string, FoundLink[]> lines = new(StringComparer.Ordinal);

    /// <summary><see cref="lines"/> read by a line's characters, so a line kept is found with no string made of it.</summary>
    private readonly Dictionary<string, FoundLink[]>.AlternateLookup<ReadOnlySpan<char>> kept;

    /// <summary>What the disk answered for a candidate path: the file or folder it is, as the disk names it; a null
    /// value is a known miss, kept so a path asked for once is asked once. Absence is "not asked yet".</summary>
    private readonly Dictionary<string, PathAnswer?> paths = new(PathNames.Comparer);

    /// <summary>The class resolver's answer for a (class, file), as given: a <see cref="FileLink"/> or
    /// <see cref="LibraryLink"/> prototype whose line a frame replaces with its own, or a known null.</summary>
    private readonly Dictionary<(string Class, string File), LinkTarget?> classes = [];

    /// <summary>The candidate paths being asked of the disk, off the window's thread: each asked once at a time.</summary>
    private readonly HashSet<string> askingPaths = new(PathNames.Comparer);

    /// <summary>The classes being asked of the resolver, off the window's thread: each asked once at a time.</summary>
    private readonly HashSet<(string Class, string File)> askingClasses = [];

    /// <summary>Lines whose links wait on an answer being asked, read again once it lands.</summary>
    private readonly HashSet<string> waiting = new(StringComparer.Ordinal);

    /// <summary>Waiting lines by the pending candidate path they wait on, so one answer re-reads only its lines.</summary>
    private readonly Dictionary<string, HashSet<string>> waitingByPath = new(PathNames.Comparer);

    /// <summary>Waiting lines by the pending (class, file) they wait on, so one answer re-reads only its lines.</summary>
    private readonly Dictionary<(string Class, string File), HashSet<string>> waitingByClass = [];

    /// <summary>Each waiting line's pending candidate keys, so detaching it touches only its own index entries.</summary>
    private readonly Dictionary<string, (HashSet<string> Paths, HashSet<(string Class, string File)> Classes)> pendingByLine =
        new(StringComparer.Ordinal);

    /// <summary>The pending candidate keys one line's scan gathered, registered for it when it waits.</summary>
    private sealed class Pending
    {
        public HashSet<string> Paths { get; } = new(PathNames.Comparer);

        public HashSet<(string Class, string File)> Classes { get; } = [];

        public int Count => Paths.Count + Classes.Count;
    }

    /// <summary>How many times what was found has been forgotten, so answers asked before are passed over.</summary>
    private int forgotten;

    public ConsoleLinks() => kept = lines.GetAlternateLookup<ReadOnlySpan<char>>();

    /// <summary>Off-thread answers have landed and waiting lines were read again: raised on the UI thread, so a view
    /// repaints. Also raised by <see cref="Forget"/> and <see cref="FoldersChanged"/>.</summary>
    public event EventHandler? Changed;

    /// <summary>Whether any path to a file is a link (hidden, until Cmd or Ctrl is held): true for the terminal, so
    /// general paths with an optional <c>:line[:column]</c> are found; false for the run and debug consoles, which
    /// link only frames and compiler messages (and web addresses).</summary>
    public bool FilePaths { get; init; }

    /// <summary>A remote terminal may name web addresses but never files or classes on this machine.</summary>
    internal Func<bool>? Remote { get; init; }

    /// <summary>Where a relative path is looked for, in order: the shell's current folder first, then the open
    /// workspace's root and its modules. Null looks nowhere.</summary>
    public Func<IReadOnlyList<string>>? Folders { get; set; }

    /// <summary>The workspace snapshot's module source roots, under which a stack frame's file is found from its
    /// class's package (<c>com.example.Main</c> is <c>com/example/Main.java</c> there). Null looks nowhere.</summary>
    public Func<IReadOnlyList<string>>? SourceRoots { get; set; }

    /// <summary>Asks where a frame's class lives when no source root has it (a Kotlin file elsewhere, a JDK or
    /// library class): the qualified class name and the frame's file name in, a <see cref="FileLink"/> or
    /// <see cref="LibraryLink"/> prototype out — its line is replaced with the frame's — or null where the class is
    /// unknown, and the frame stays plain text. Asked off the window's thread; null asks nothing.</summary>
    public Func<string, string, CancellationToken, Task<LinkTarget?>>? ResolveClass { get; set; }

    /// <summary>Of the files that a class was found in, the first of each build; null where one build is known to have written what is read, or there is only one, so
    /// that the first file is taken.</summary>
    public Func<IReadOnlyList<string>, IReadOnlyList<string>?>? OfEachBuild { get; set; }

    /// <summary>Posts work onto the UI thread: answers are landed through it, so <see cref="Changed"/> is raised
    /// there. Defaults to <see cref="UiThread.Post"/>; a test gives an immediate one, and null takes the default.</summary>
    public Action<Action>? PostToUi { get; set; } = DefaultPostToUi;

    private static readonly Action<Action> DefaultPostToUi = work => UiThread.Post(work);

    private void PostUi(Action work) => (PostToUi ?? DefaultPostToUi)(work);

    /// <summary>Whether a candidate path is a file there. Asked off the window's thread only; defaults to
    /// <see cref="File.Exists(string)"/>.</summary>
    public Func<string, bool>? FileExists { get; set; }

    /// <summary>Whether a candidate path is a folder there. Asked off the window's thread only; defaults to
    /// <see cref="Directory.Exists(string)"/>.</summary>
    public Func<string, bool>? DirectoryExists { get; set; }

    /// <summary>How many lines' characters have been made a string to find their links: once for each line not kept.</summary>
    public long LinesCopied { get; private set; }

    /// <summary>Whether file or class lookups are in flight: their lines' links come once they are answered.</summary>
    public bool Looking
    {
        get
        {
            lock (gate)
            {
                return askingPaths.Count > 0 || askingClasses.Count > 0;
            }
        }
    }

    /// <summary>Forgets what was found — lines, file answers and class answers — for a new program's output, a
    /// changed folder or workspace, or a file made or deleted since: everything is found again as lines are drawn.</summary>
    public void Forget()
    {
        lock (gate)
        {
            lines.Clear();
            paths.Clear();
            classes.Clear();
            askingPaths.Clear();
            askingClasses.Clear();
            waiting.Clear();
            waitingByPath.Clear();
            waitingByClass.Clear();
            pendingByLine.Clear();
            forgotten++;
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Forgets what was found because where relative paths are looked for changed (the terminal's shell
    /// <c>cd</c>'d, the workspace reloaded or switched): a line's relative path is found again under the new folders.</summary>
    public void FoldersChanged() => Forget();

    /// <summary>The links in one line of text given by its characters (a terminal's row), as <see cref="In(string)"/>
    /// finds them; a string is made of the line only when it is not kept.</summary>
    public IReadOnlyList<FoundLink> In(ReadOnlySpan<char> line)
    {
        if (line.Length == 0 || line.Length > LongestLine)
        {
            return Empty;
        }
        lock (gate)
        {
            if (kept.TryGetValue(line, out FoundLink[]? links))
            {
                return links;
            }
            LinesCopied++;
        }
        return In(line.ToString());
    }

    /// <summary>The links in one line of text, in order and apart. The first drawing of a line that names a file or
    /// class not yet asked after holds only what is already known (web addresses, and answers already landed);
    /// the rest come with <see cref="Changed"/> once the disk and the resolver have answered off this thread.</summary>
    public IReadOnlyList<FoundLink> In(string line)
    {
        if (line.Length == 0 || line.Length > LongestLine)
        {
            return Empty;
        }
        // Held for the whole scan: an answer landing meanwhile (posted straight back in a test, or queued to this
        // thread) waits for the line to be kept, waiting, before it is read again — never lost between the two.
        lock (gate)
        {
            if (lines.TryGetValue(line, out FoundLink[]? keptLinks))
            {
                return keptLinks;
            }
            Pending pending = new();
            FoundLink[] foundLinks = Found(line, pending);
            if (lines.Count >= Kept)
            {
                EvictLinesLocked();
            }
            lines[line] = foundLinks;
            if (pending.Count > 0)
            {
                RegisterWaitingLocked(line, pending);
            }
            return foundLinks;
        }
    }

    /// <summary>The links a terminal draws for a line, in the shape its <c>Links</c> hook takes: where each starts,
    /// how long it is, what it opens (which only the host reads), and whether it is hidden until Cmd or Ctrl held.</summary>
    public IReadOnlyList<(int Start, int Length, object Target, bool Hidden)> ForTerminal(ReadOnlySpan<char> line)
    {
        IReadOnlyList<FoundLink> foundLinks = In(line);
        if (foundLinks.Count == 0)
        {
            return [];
        }
        (int Start, int Length, object Target, bool Hidden)[] converted = new (int, int, object, bool)[foundLinks.Count];
        for (int i = 0; i < foundLinks.Count; i++)
        {
            FoundLink link = foundLinks[i];
            converted[i] = (link.Start, link.Length, link.Target, link.Hidden);
        }
        return converted;
    }

    /// <summary>What a link a program made (OSC 8) opens, for the terminal's <c>LinkTo</c> hook: an <c>http://</c> or
    /// <c>https://</c> address is a <see cref="WebLink"/>, a <c>file://</c> address a <see cref="ProgramFileLink"/> at
    /// its decoded local path; any other scheme (<c>javascript:</c> included) opens nothing and stays text.</summary>
    public object? LinkForOsc8(string uri)
    {
        if (string.IsNullOrWhiteSpace(uri) || !Uri.TryCreate(uri.Trim(), UriKind.Absolute, out Uri? address))
        {
            return null;
        }
        return address.Scheme switch
        {
            "http" or "https" => new WebLink(address),
            "file" when Remote?.Invoke() != true => FilePathOf(address) is { } path ? new ProgramFileLink(path, LinkedLines.OfFragment(address.Fragment)) : null,
            _ => null,
        };
    }

    /// <summary>The links over a stretch of a text, in the link colour: each line's links, as <see cref="In(string)"/>
    /// finds them, so a plain view (a test failure's detail) colours what a console would link.</summary>
    public IReadOnlyList<SyntaxSpan> GetSpans(TextSnapshot text, int start, int length)
    {
        if (length <= 0 || text.LineCount == 0 || start > text.Length)
        {
            return [];
        }
        List<SyntaxSpan>? spans = null;
        int end = Math.Min(text.Length, start + length);
        for (int line = text.GetLineFromOffset(Math.Clamp(start, 0, text.Length)); line < text.LineCount; line++)
        {
            LineSpan span = text.GetLine(line);
            if (span.Start >= end)
            {
                break;
            }
            foreach (FoundLink link in In(text.GetLineText(line)))
            {
                int at = span.Start + link.Start;
                if (at + link.Length > start && at < end)
                {
                    (spans ??= []).Add(new SyntaxSpan(at, link.Length, TokenKind.Link));
                }
            }
        }
        return spans ?? (IReadOnlyList<SyntaxSpan>)[];
    }

    /// <summary>The links a line's own words name, in order and apart, gathering into <paramref name="pending"/>
    /// the file or class candidates still being asked that the line waits on. Specific links are claimed first
    /// (a stack frame, then a compiler message, then an exception class, then a terminal path) and a web
    /// address only where nothing claimed covers it, so a <c>file://</c> diagnostic is a file link, not a
    /// plain address.</summary>
    private FoundLink[] Found(string line, Pending pending)
    {
        List<FoundLink> found = [];
        if (Remote?.Invoke() != true)
        {
            ClaimStackFrame(line, found, pending);
            ClaimCompilerMessage(line, found, pending);
            ClaimExceptionClass(line, found, pending);
            if (FilePaths)
            {
                ClaimTerminalPaths(line, found, pending);
            }
        }
        ClaimWebAddresses(line, found);
        found.Sort(static (one, other) => one.Start.CompareTo(other.Start));
        return found.Count == 0 ? Empty : [.. found];
    }

    /// <summary>Adds a link unless one claimed before (more specific) already covers any of it.</summary>
    private static void Claim(List<FoundLink> found, FoundLink link)
    {
        foreach (FoundLink other in found)
        {
            if (link.Start < other.Start + other.Length && other.Start < link.Start + link.Length)
            {
                return;
            }
        }
        found.Add(link);
    }

    /// <summary>A Java or Kotlin stack frame: "at com.example.Main.run(Main.java:12)", with a classloader prefix
    /// ("at app//com.example.Foo.bar(Foo.kt:7)"), a module prefix and version ("at java.base@21/java.lang.Thread.run
    /// (Thread.java:1583)"), an inner class, a Kotlin facade (<c>GreetingKt</c>), a constructor or a lambda. The link
    /// covers the file and line inside the parentheses. A frame of unknown or native source names no place, so the
    /// pattern (which wants a file and a line) cannot match it and it stays plain text.</summary>
    private void ClaimStackFrame(string line, List<FoundLink> found, Pending pending)
    {
        Match frame = StackFrame().Match(line);
        if (!frame.Success)
        {
            return;
        }
        string declaration = frame.Groups["decl"].Value;
        int slash = declaration.LastIndexOf('/');
        string qualified = slash >= 0 ? declaration[(slash + 1)..] : declaration;
        int dot = qualified.LastIndexOf('.');
        if (dot <= 0 || dot == qualified.Length - 1)
        {
            return;
        }
        string className = qualified[..dot];
        string file = frame.Groups["file"].Value;
        if (!int.TryParse(frame.Groups["line"].ValueSpan, out int lineNumber) || lineNumber < 1)
        {
            return;
        }
        TextPosition position = new(lineNumber - 1, 0);
        if (TryClassTarget(className, file, position, lineNumber, pending, out LinkTarget? target) && target is not null)
        {
            Group fileGroup = frame.Groups["file"];
            int end = frame.Groups["line"].Index + frame.Groups["line"].Length;
            Claim(found, new FoundLink(fileGroup.Index, end - fileGroup.Index, target));
        }
    }

    /// <summary>A compiler's message, at the line's start as <see cref="OutputDiagnostics"/> reads it: javac's
    /// "path:12:5: error: …" (a Windows path's drive colon included), Maven's "[ERROR] path:[12,5] …", kotlinc's
    /// "e: file:///…:12:5 …" and "e: path: (12, 5): …", and the form compiler's "path.form:12: error: …". The link
    /// covers the path and its place as written (the <c>file://</c> included), opening the file there.</summary>
    private void ClaimCompilerMessage(string line, List<FoundLink> found, Pending pending)
    {
        Match message = CompilerMessage().Match(line);
        if (!message.Success)
        {
            return;
        }
        Group path = message.Groups["path"];
        Group lineGroup = FirstGroup(message, "line", "line2", "line3");
        Group columnGroup = FirstGroup(message, "column", "column2", "column3");
        if (!int.TryParse(lineGroup.ValueSpan, out int lineNumber) || lineNumber < 1)
        {
            return;
        }
        int column = columnGroup.Success && int.TryParse(columnGroup.ValueSpan, out int parsed) && parsed > 0 ? parsed - 1 : 0;
        IReadOnlyList<string> candidates = CompilerCandidates(path.Value);
        if (ResolveFileCandidates(candidates, pending, out string? resolved) && resolved is not null)
        {
            Group place = message.Groups["loc"];
            Claim(found, new FoundLink(path.Index, place.Index + place.Length - path.Index,
                new FileLink(resolved, new TextPosition(lineNumber - 1, column))));
        }
    }

    /// <summary>The exception class a "Caused by:" (or "Exception in thread …") line names, linked where it resolves
    /// to a workspace or library type: under the source roots as <c>pkg/Class.java</c> first, else through the class
    /// resolver. The link covers the class name.</summary>
    private void ClaimExceptionClass(string line, List<FoundLink> found, Pending pending)
    {
        Match caused = ExceptionClass().Match(line);
        if (!caused.Success)
        {
            return;
        }
        Group named = caused.Groups["cls"];
        string className = named.Value.TrimEnd('.');
        if (className.Length == 0 || className.LastIndexOf('.') == className.Length - 1)
        {
            return;
        }
        string simple = className[(className.LastIndexOf('.') + 1)..];
        int inner = simple.IndexOf('$');
        string file = (inner >= 0 ? simple[..inner] : simple) + ".java";
        if (TryClassTarget(className, file, default, null, pending, out LinkTarget? target) && target is not null)
        {
            Claim(found, new FoundLink(named.Index, className.Length, target));
        }
    }

    /// <summary>Any path in a terminal line — absolute or relative, a file or a folder, with a <c>:line[:column]</c>
    /// or a <c>(line, column)</c> after it or not — found under the folders given, hidden until Cmd or Ctrl is held.
    /// A sentence's full stop after a name is not the name's.</summary>
    private void ClaimTerminalPaths(string line, List<FoundLink> found, Pending pending)
    {
        foreach (Match place in AnyPath().Matches(line))
        {
            Group pathGroup = place.Groups["path"];
            Group lineGroup = FirstGroup(place, "line", "line2");
            Group columnGroup = FirstGroup(place, "column", "column2");
            Group lastGroup = place.Groups["last"];
            string named = pathGroup.Value;
            int pathLength = named.Length;
            if (!lineGroup.Success)
            {
                named = named.TrimEnd('.');
                pathLength = named.Length;
                if (pathLength == 0)
                {
                    continue;
                }
            }
            if (named is "." or ".." || named.AsSpan().IndexOfAny("/\\.") < 0)
            {
                continue;
            }
            TextPosition position = default;
            int? last = null;
            if (lineGroup.Success && int.TryParse(lineGroup.ValueSpan, out int lineNumber) && lineNumber >= 1)
            {
                int column = columnGroup.Success && int.TryParse(columnGroup.ValueSpan, out int parsed) && parsed > 0 ? parsed - 1 : 0;
                position = new TextPosition(lineNumber - 1, column);
                if (lastGroup.Success && int.TryParse(lastGroup.ValueSpan, out int lastNumber) && lastNumber > lineNumber)
                {
                    last = lastNumber - 1;
                }
            }
            if (ResolvePathCandidates(PathsOf(named), position, pending, out LinkTarget? target) && target is not null)
            {
                if (last is { } endLine && target is FileLink fileLink)
                {
                    target = fileLink with { Last = endLine };
                }
                int length = lineGroup.Success ? place.Length : pathGroup.Index + pathLength - place.Index;
                Claim(found, new FoundLink(place.Index, length, target, Hidden: true));
            }
        }
    }

    /// <summary>A web address in the line (http or https, <c>www.</c> taken as http), to its last character that
    /// cannot end a sentence — a wrapping <c>)</c>, a trailing <c>.</c>, <c>,</c>, <c>;</c>, <c>]</c> or <c>'</c> is
    /// left out, as <see cref="WebAddresses"/> reads them. Drawn as a link, not hidden.</summary>
    private static void ClaimWebAddresses(string line, List<FoundLink> found)
    {
        foreach (ValueMatch url in WebAddresses.In(line.AsSpan()))
        {
            string text = line.Substring(url.Index, url.Length);
            Uri? address = WebAddresses.Parse(text);
            if (address is null || address.Scheme is not ("http" or "https"))
            {
                continue;
            }
            Claim(found, new FoundLink(url.Index, url.Length, new WebLink(address)));
        }
    }

    /// <summary>Where a frame's or exception's class is: under <see cref="SourceRoots"/> first (the package in the
    /// class name, the frame's file name under it), then — once every source-root candidate is a known miss — the
    /// resolver, asked once per (class, file). True where a target was found, already known; false where none is
    /// (pending while an answer is still being asked, so the line waits and is read again when it lands).</summary>
    private bool TryClassTarget(string className, string file, TextPosition position, int? libraryLine,
        Pending pending, out LinkTarget? target)
    {
        target = null;
        IReadOnlyList<string> candidates = SourceCandidates(className, file);
        int pathsBefore = pending.Paths.Count;
        if (candidates.Count > 1 && OfEachBuild?.Invoke([]) is not null)
        {
            List<string> there = [];
            foreach (string candidate in candidates)
            {
                if (Known(candidate, pending, out PathAnswer? answer) && answer is { IsDirectory: false } known) there.Add(known.Path);
            }
            if (pending.Paths.Count > pathsBefore)
            {
                return false;
            }
            if (there.Count > 1 && OfEachBuild(there) is { Count: > 1 } several)
            {
                target = new SeveralFilesLink(className, several, position);
                return true;
            }
        }
        if (ResolveFileCandidates(candidates, pending, out string? resolved) && resolved is not null)
        {
            target = new FileLink(resolved, position);
            return true;
        }
        if (pending.Paths.Count > pathsBefore)
        {
            return false;
        }
        lock (gate)
        {
            if (classes.TryGetValue((className, file), out LinkTarget? prototype))
            {
                target = prototype switch
                {
                    FileLink fileLink => new FileLink(fileLink.Path, position),
                    SeveralFilesLink several => several with { Position = position },
                    LibraryLink library => new LibraryLink(library.ClassName, library.FileName, libraryLine ?? library.Line, library.Uri),
                    null => null,
                    LinkTarget other => other,
                };
                return target is not null;
            }
        }
        if (ResolveClass is null)
        {
            return false;
        }
        pending.Classes.Add((className, file));
        ScheduleClass(className, file);
        return false;
    }

    /// <summary>The files a frame's class may be found as, under each source root in order: its package (from the
    /// class name, an inner class's package being its outer's) and the frame's file name under it.</summary>
    private IReadOnlyList<string> SourceCandidates(string className, string file)
    {
        IReadOnlyList<string> roots = SourceRootsSafe();
        if (roots.Count == 0)
        {
            return [];
        }
        int dot = className.LastIndexOf('.');
        string packageFolder = dot > 0 ? className[..dot].Replace('.', Path.DirectorySeparatorChar) : "";
        List<string> candidates = [];
        foreach (string root in roots)
        {
            if (root.Length == 0)
            {
                continue;
            }
            string candidate = packageFolder.Length == 0 ? Path.Combine(root, file) : Path.Combine(root, packageFolder, file);
            AddCandidate(candidates, candidate);
        }
        return candidates;
    }

    /// <summary>The files a compiler path may name: as given when absolute (a <c>file://</c> decoded, a Windows
    /// drive kept as written), else under each of <see cref="Folders"/> in order.</summary>
    private IReadOnlyList<string> CompilerCandidates(string path)
    {
        if (path.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
        {
            return FilePathOfText(path) is { } decoded ? [decoded] : [];
        }
        if (IsAbsoluteAny(path))
        {
            return [path];
        }
        return PathsOf(path);
    }

    /// <summary>The places a written path may be, under each of <see cref="Folders"/> in order (an absolute path,
    /// or a <c>~/</c> path from the home folder, as given).</summary>
    private IReadOnlyList<string> PathsOf(string path)
    {
        if (path == "~" || path.StartsWith("~/", StringComparison.Ordinal) || path.StartsWith("~\\", StringComparison.Ordinal))
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return [Path.Combine(home, path[2..])];
        }
        if (IsAbsoluteAny(path))
        {
            return [path];
        }
        List<string> candidates = [];
        foreach (string folder in FoldersSafe())
        {
            if (folder.Length == 0)
            {
                continue;
            }
            AddCandidate(candidates, Path.Combine(folder, path));
        }
        return candidates;
    }

    private static void AddCandidate(List<string> candidates, string candidate)
    {
        if (!candidates.Contains(candidate, PathNames.Comparer))
        {
            candidates.Add(candidate);
        }
    }

    private static bool IsAbsoluteAny(string path) =>
        Path.IsPathFullyQualified(path) || Path.IsPathRooted(path) || IsWindowsDrive(path)
        || path.StartsWith('/') || path.StartsWith('\\');

    private static bool IsWindowsDrive(string path) =>
        path.Length >= 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && (path[2] == '\\' || path[2] == '/');

    /// <summary>The first candidate that is a file there, in order; none while an earlier candidate's answer has
    /// not come (the line waiting on it), so folder order is kept. Every candidate is asked at once, off this
    /// thread, each once until forgotten.</summary>
    private bool ResolveFileCandidates(IReadOnlyList<string> candidates, Pending pending, out string? resolved)
    {
        resolved = null;
        bool blocked = false;
        bool found = false;
        foreach (string candidate in candidates)
        {
            if (!Known(candidate, pending, out PathAnswer? answer))
            {
                blocked = true;
                continue;
            }
            if (answer is { IsDirectory: false } file && !blocked && !found)
            {
                resolved = file.Path;
                found = true;
                break;
            }
        }
        return found;
    }

    /// <summary>The first candidate there is, in order, as a file link at <paramref name="position"/> or a folder
    /// link; none while an earlier candidate's answer has not come.</summary>
    private bool ResolvePathCandidates(IReadOnlyList<string> candidates, TextPosition position,
        Pending pending, out LinkTarget? target)
    {
        target = null;
        bool blocked = false;
        bool found = false;
        foreach (string candidate in candidates)
        {
            if (!Known(candidate, pending, out PathAnswer? answer))
            {
                blocked = true;
                continue;
            }
            if (answer is { } there && !blocked && !found)
            {
                target = there.IsDirectory ? new FolderLink(there.Path) : new FileLink(there.Path, position);
                found = true;
                break;
            }
        }
        return found;
    }

    /// <summary>Whether the disk's answer for a candidate is known, the file or folder it names in
    /// <paramref name="answer"/> (null where there is none, asked and missed): each candidate asked once, off the
    /// window's thread, the line being read waiting on it.</summary>
    private bool Known(string candidate, Pending pending, out PathAnswer? answer)
    {
        lock (gate)
        {
            if (paths.TryGetValue(candidate, out answer))
            {
                return true;
            }
        }
        if (!IsAskable(candidate))
        {
            // A share's, a device's or an automounted path named by output is never asked of the disk:
            // a known miss, and the line does not wait on it.
            answer = null;
            return true;
        }
        pending.Paths.Add(candidate);
        SchedulePath(candidate);
        answer = null;
        return false;
    }

    /// <summary>Trusted workspace/module folders (never output-derived OSC 7 directories) that may override
    /// <see cref="FoundPaths.Askable(string)"/> when a workspace itself lives under an automount or share.</summary>
    public Func<IReadOnlyList<string>>? TrustedFolders { get; set; }

    private IReadOnlyList<string> TrustedFoldersSafe() => TrustedFolders?.Invoke() ?? [];

    /// <summary>Whether an output-derived candidate may be asked of the disk at all
    /// (<see cref="FoundPaths.Askable(string)"/>), or only because it lies at or inside a trusted workspace
    /// folder or source root (<see cref="FoundPaths.Askable(string, IEnumerable{string})"/>). Output-derived
    /// directories such as a terminal's OSC 7 folder are excluded so terminal output cannot widen disk probing.</summary>
    private bool IsAskable(string candidate) =>
        FoundPaths.Askable(candidate)
        || FoundPaths.Askable(candidate, TrustedFoldersSafe().Concat(SourceRootsSafe()));

    /// <summary>Asks the disk about one candidate, off the window's thread; as its answer lands (a miss included)
    /// the lines that waited on it are read again and the views told, on the UI thread.</summary>
    private void SchedulePath(string candidate)
    {
        int asked;
        lock (gate)
        {
            if (paths.ContainsKey(candidate) || !askingPaths.Add(candidate))
            {
                return;
            }
            asked = forgotten;
        }
        Task<PathAnswer?> work = Task.Run(() => Lookup(candidate));
        // Queued (never inline): the asking line is kept, waiting, before its answer can land.
        _ = work.ContinueWith(done =>
        {
            PathAnswer? answer = done.Status == TaskStatus.RanToCompletion ? done.Result : null;
            PostUi(() => CompletePath(candidate, answer, asked));
        }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
    }

    /// <summary>Asks the class resolver about one (class, file), off the window's thread; as its answer lands (an
    /// unknown class included) the lines that waited on it are read again and the views told, on the UI thread.</summary>
    private void ScheduleClass(string className, string file)
    {
        Func<string, string, CancellationToken, Task<LinkTarget?>> resolver = ResolveClass!;
        int asked;
        (string, string) key = (className, file);
        lock (gate)
        {
            if (classes.ContainsKey(key) || !askingClasses.Add(key))
            {
                return;
            }
            asked = forgotten;
        }
        Task<LinkTarget?> work = Task.Run(() => resolver(className, file, CancellationToken.None));
        _ = work.ContinueWith(done =>
        {
            LinkTarget? answer = done.Status == TaskStatus.RanToCompletion ? done.Result : null;
            PostUi(() => CompleteClass(key, answer, asked));
        }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
    }

    /// <summary>Lands a disk answer remembered, then reads again only the lines that waited on this candidate.</summary>
    private void CompletePath(string candidate, PathAnswer? answer, int asked)
    {
        List<string> again;
        lock (gate)
        {
            if (asked != forgotten)
            {
                return;
            }
            askingPaths.Remove(candidate);
            MakeRoomPathsLocked(candidate);
            paths[candidate] = answer;
            again = DetachWaitingLocked(waitingByPath, candidate);
        }
        Reread(again);
    }

    /// <summary>Lands a class answer remembered (a null where the class is unknown), then reads again only
    /// the lines that waited on this (class, file).</summary>
    private void CompleteClass((string Class, string File) key, LinkTarget? answer, int asked)
    {
        List<string> again;
        lock (gate)
        {
            if (asked != forgotten)
            {
                return;
            }
            askingClasses.Remove(key);
            MakeRoomClassesLocked(key);
            classes[key] = answer;
            again = DetachWaitingLocked(waitingByClass, key);
        }
        Reread(again);
    }

    /// <summary>Under <see cref="gate"/>: registers a waiting line under each pending candidate it waits on.</summary>
    private void RegisterWaitingLocked(string line, Pending pending)
    {
        waiting.Add(line);
        pendingByLine[line] = (pending.Paths, pending.Classes);
        foreach (string path in pending.Paths)
        {
            if (!waitingByPath.TryGetValue(path, out HashSet<string>? linesWaiting))
            {
                waitingByPath[path] = linesWaiting = new HashSet<string>(StringComparer.Ordinal);
            }
            linesWaiting.Add(line);
        }
        foreach ((string Class, string File) key in pending.Classes)
        {
            if (!waitingByClass.TryGetValue(key, out HashSet<string>? linesWaiting))
            {
                waitingByClass[key] = linesWaiting = new HashSet<string>(StringComparer.Ordinal);
            }
            linesWaiting.Add(line);
        }
    }

    /// <summary>Under <see cref="gate"/>: detaches one waiting line from every index it is in (by its own
    /// pending keys, not by scanning them) and drops its kept links, to be found again.</summary>
    private void DetachLineLocked(string line)
    {
        waiting.Remove(line);
        lines.Remove(line);
        if (!pendingByLine.Remove(line, out (HashSet<string> Paths, HashSet<(string Class, string File)> Classes) pending))
        {
            return;
        }
        foreach (string path in pending.Paths)
        {
            if (waitingByPath.TryGetValue(path, out HashSet<string>? linesWaiting) && linesWaiting.Remove(line)
                && linesWaiting.Count == 0)
            {
                waitingByPath.Remove(path);
            }
        }
        foreach ((string Class, string File) key in pending.Classes)
        {
            if (waitingByClass.TryGetValue(key, out HashSet<string>? linesWaiting) && linesWaiting.Remove(line)
                && linesWaiting.Count == 0)
            {
                waitingByClass.Remove(key);
            }
        }
    }

    /// <summary>Under <see cref="gate"/>: takes the lines waiting on one candidate key and detaches each, to
    /// be found again — however many other candidates other lines wait on, those lines are untouched.</summary>
    private List<string> DetachWaitingLocked<TKey>(Dictionary<TKey, HashSet<string>> byKey,
        TKey key) where TKey : notnull
    {
        if (!byKey.TryGetValue(key, out HashSet<string>? linesWaiting))
        {
            return [];
        }
        List<string> again = [.. linesWaiting];
        foreach (string line in again)
        {
            DetachLineLocked(line);
        }
        return again;
    }

    /// <summary>Under <see cref="gate"/>: makes room in the path answers by forgetting answers no waiting
    /// line still waits on (and none being asked). Answers still referenced are retained — forgetting them
    /// wholesale would make their lines ask again, and again as the cache fills, in a loop. Where every kept
    /// answer is still referenced the cache simply grows past <see cref="Kept"/> until they land.</summary>
    private void MakeRoomPathsLocked(string candidate)
    {
        if (paths.Count < Kept || paths.ContainsKey(candidate) || waiting.Count > 0)
        {
            return;
        }
        foreach (string key in paths.Keys.ToArray())
        {
            if (paths.Count < Kept)
            {
                return;
            }
            if (!string.Equals(key, candidate, PathNames.Comparison)
                && !askingPaths.Contains(key) && !waitingByPath.ContainsKey(key))
            {
                paths.Remove(key);
            }
        }
    }

    /// <summary>Under <see cref="gate"/>: makes room in the class answers as <see cref="MakeRoomPathsLocked"/>
    /// does for paths.</summary>
    private void MakeRoomClassesLocked((string Class, string File) key)
    {
        if (classes.Count < Kept || classes.ContainsKey(key) || waiting.Count > 0)
        {
            return;
        }
        foreach ((string Class, string File) each in classes.Keys.ToArray())
        {
            if (classes.Count < Kept)
            {
                return;
            }
            if (each != key && !askingClasses.Contains(each) && !waitingByClass.ContainsKey(each))
            {
                classes.Remove(each);
            }
        }
    }

    /// <summary>Under <see cref="gate"/>: makes room among kept lines by forgetting lines no answer is waited
    /// on first; where every kept line waits, waiting is cleared cleanly (each line detached from its indexes)
    /// and the kept lines forgotten — landed answers stay cached, so a line found again asks nothing new of
    /// an answer already landed.</summary>
    private void EvictLinesLocked()
    {
        foreach (string line in lines.Keys.ToArray())
        {
            if (lines.Count < Kept)
            {
                return;
            }
            if (!waiting.Contains(line))
            {
                lines.Remove(line);
            }
        }
        if (lines.Count >= Kept)
        {
            foreach (string line in lines.Keys.ToArray())
            {
                DetachLineLocked(line);
            }
            lines.Clear();
        }
    }

    /// <summary>Reads again the lines that waited on an answer now landed, then tells the views: one <see cref="Changed"/>
    /// for every line re-read, however many were read.</summary>
    private void Reread(List<string> again)
    {
        foreach (string line in again)
        {
            In(line);
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The file or folder a candidate path is, as the disk names it, or null when no file is there; asked
    /// off the window's thread only, so a line drawn never waits on the disk.</summary>
    private PathAnswer? Lookup(string candidate)
    {
        if (!IsAskable(candidate))
        {
            return null;
        }
        try
        {
            if (FileExistsSafe(candidate))
            {
                return new PathAnswer(Canonical(candidate), IsDirectory: false);
            }
            if (DirectoryExistsSafe(candidate))
            {
                return new PathAnswer(Canonical(candidate), IsDirectory: true);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
        }
        return null;
    }

    /// <summary>A candidate path as the disk names it; a Windows drive path kept as written where this machine's
    /// paths are not Windows ones (a build log's, asked of a test's disk).</summary>
    private static string Canonical(string path)
    {
        if (IsWindowsDrive(path))
        {
            return path;
        }
        try
        {
            return PathNames.Canonical(path);
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return path;
        }
    }

    private bool FileExistsSafe(string path)
    {
        try
        {
            return (FileExists ?? File.Exists)(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    private bool DirectoryExistsSafe(string path)
    {
        try
        {
            return (DirectoryExists ?? Directory.Exists)(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    private IReadOnlyList<string> FoldersSafe()
    {
        try
        {
            return Folders?.Invoke() ?? [];
        }
        catch (Exception error) when (error is InvalidOperationException or IOException or ArgumentException)
        {
            return [];
        }
    }

    private IReadOnlyList<string> SourceRootsSafe()
    {
        try
        {
            return SourceRoots?.Invoke() ?? [];
        }
        catch (Exception error) when (error is InvalidOperationException or IOException or ArgumentException)
        {
            return [];
        }
    }

    private static Group FirstGroup(Match match, params string[] names)
    {
        foreach (string name in names)
        {
            Group group = match.Groups[name];
            if (group.Success)
            {
                return group;
            }
        }
        return match.Groups[names[0]];
    }

    /// <summary>The local path a <c>file:</c> address names (no host, or localhost), decoded, as
    /// <see cref="FoundPaths.OfFileAddress"/> gives it; null for any other address, another host's file
    /// included, and for a share's, a device's or an automounted path however escaped — never reconstructed
    /// past that refusal.</summary>
    private static string? FilePathOf(Uri address) => FoundPaths.OfFileAddress(address);

    private static string? FilePathOfText(string text) =>
        Uri.TryCreate(text, UriKind.Absolute, out Uri? address) ? FilePathOf(address) : null;

    /// <summary>What the disk answered for a candidate: the path as it names it, and whether it is a folder.</summary>
    private readonly record struct PathAnswer(string Path, bool IsDirectory);

    /// <summary>A Java or Kotlin stack frame: "at " and a declaration (its classloader and module prefixes, with a
    /// version, before the class) and a file and line in parentheses. Unknown and native sources name no file and
    /// line, so they cannot match.</summary>
    [GeneratedRegex(@"^\s*at\s+(?<decl>[^\s(]+)\((?<file>[^\s():]+):(?<line>\d{1,9})\)")]
    private static partial Regex StackFrame();

    /// <summary>A compiler's message at a line's start: an optional "[ERROR]" or kotlinc "e:"/"w:" before the path,
    /// javac's ":line:col" after it, Maven's ":[line,column]", kotlinc's ": (line, column)", a <c>file://</c> path
    /// or a Windows drive path among them. The path is read up to its recognized source extension and the
    /// location suffix, so spaces and parentheses in it (<c>/my project (1)/src/Main.java:12:</c>,
    /// <c>C:\My Projects\App (v2)\Main.java:12:5:</c>) are part of the path, as <see cref="OutputDiagnostics"/>
    /// reads them.</summary>
    [GeneratedRegex(@"^\s*(?:\[(?:ERROR|WARNING|WARN|INFO)\]\s*)?(?:[ew]:\s+)?(?<path>file://.+?\.(?:java|kts?|form)|[A-Za-z]:[\\/].+?\.(?:java|kts?|form)|.+?\.(?:java|kts?|form))(?<loc>:\s*\(\s*(?<line2>\d{1,9})\s*,\s*(?<column2>\d{1,9})\s*\)|:\[(?<line3>\d{1,9})\s*,\s*(?<column3>\d{1,9})\]|\:(?<line>\d{1,9})(?::(?<column>\d{1,9}))?)", RegexOptions.IgnoreCase)]
    private static partial Regex CompilerMessage();

    /// <summary>The exception class a "Caused by:" line, or an "Exception in thread" or "Suppressed:" line, names.</summary>
    [GeneratedRegex(@"^\s*(?:Caused by:|Exception in thread\s+""[^""]*""|Suppressed:)\s+(?<cls>[A-Za-z_$][\w.$]*)")]
    private static partial Regex ExceptionClass();

    /// <summary>A path, absolute or relative, and what may follow it: ":12", ":12:5", ":12-14", "#L12-L14" or "(12,5)".</summary>
    [GeneratedRegex(@"(?<![\w.~/\\@+\-$])(?<path>(?:[A-Za-z]:[\\/]|~?[\\/]|\.{1,2}[\\/])?[\w.@+\-$]+(?:[\\/][\w.@+\-$]+)*[\\/]?)(?:(?::(?<line>\d{1,9})(?::(?<column>\d{1,9}))?(?:-(?<last>\d{1,9}))?)|#L(?<line>\d{1,9})(?:C(?<column>\d{1,9}))?(?:-L?(?<last>\d{1,9})(?:C\d{1,9})?)?|\s?\((?<line2>\d{1,9})(?:,\s?(?<column2>\d{1,9}))?\))?(?![\w\\/])")]
    private static partial Regex AnyPath();
}
