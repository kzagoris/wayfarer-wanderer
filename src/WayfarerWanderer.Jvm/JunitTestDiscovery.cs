using System.Text.RegularExpressions;

namespace WayfarerWanderer.Jvm;

/// <summary>A JUnit test method found in a module's test source before or alongside a test run.</summary>
public sealed record JunitTestSource(string ModuleId, string ClassName, string MethodName, string Path, int Line)
{
    public string FullName => $"{ClassName}.{MethodName}";

    /// <summary>The source set it was found in, by the build tool's name of it; empty where that is not known.</summary>
    public string SourceSet { get; init; } = string.Empty;

    /// <summary>The 1-based line the declaration range starts on: its leading test annotation when there is one,
    /// else <see cref="Line"/>.</summary>
    public int StartLine { get; init; } = Line;

    /// <summary>The 1-based line the declaration's body closes on (its declaration line for a bodyless one).</summary>
    public int EndLine { get; init; } = Line;
}

/// <summary>A class or object that declares at least one JUnit test method, nested classes included, with the
/// 1-based line it is declared on.</summary>
public sealed record JunitTestClassSource(string ModuleId, string ClassName, string Path, int Line)
{
    /// <summary>The 1-based line the class body closes on.</summary>
    public int EndLine { get; init; } = Line;
}

/// <summary>A <c>main</c> entry point found in Java or Kotlin source: a Java <c>main</c> method (one outside every type
/// is in the implicit class of a compact source file, named after the file), a Kotlin top-level
/// <c>fun main</c> (whose class is the file's <c>…Kt</c> facade), or a Kotlin <c>@JvmStatic fun main</c> in an
/// <c>object</c> or <c>companion object</c>.</summary>
public sealed record JunitMainSource(string ModuleId, string ClassName, string Path, int Line, string MethodName = "main")
{
    public string SimpleClassName => ClassName[(ClassName.LastIndexOf('.') + 1)..];

    /// <summary>The 1-based line the declaration range starts on (its leading annotation when there is one).</summary>
    public int StartLine { get; init; } = Line;

    /// <summary>The 1-based line the declaration's body closes on (its declaration line for a bodyless one).</summary>
    public int EndLine { get; init; } = Line;
}

/// <summary>Finds JUnit test methods (<c>@Test</c>, <c>@ParameterizedTest</c>, <c>@RepeatedTest</c>, <c>@TestFactory</c>)
/// and the classes that declare them in Java and Kotlin source text, beside <see cref="JunitTestModel"/> and without
/// the window that reads the files.</summary>
public static partial class JunitTestDiscovery
{
    /// <summary>The test methods <paramref name="text"/> declares, each with the class it is in and the line it is on.</summary>
    public static IReadOnlyList<JunitTestSource> Scan(string moduleId, string path, string text, bool kotlin) =>
        ScanCore(moduleId, path, text, kotlin).Methods;

    /// <summary>The classes <paramref name="text"/> declares a test in (a nested test class under its outer class,
    /// named <c>Outer$Inner</c> as the JVM and the JUnit reports name it), each with its declaration line.</summary>
    public static IReadOnlyList<JunitTestClassSource> ScanClasses(string moduleId, string path, string text, bool kotlin) =>
        ScanCore(moduleId, path, text, kotlin).Classes;

    /// <summary>Both the test classes and the test methods <paramref name="text"/> declares, classes first by line.</summary>
    public static (IReadOnlyList<JunitTestClassSource> Classes, IReadOnlyList<JunitTestSource> Methods) ScanAll(
        string moduleId, string path, string text, bool kotlin) => ScanCore(moduleId, path, text, kotlin);

    /// <summary>The <c>main</c> entry points <paramref name="text"/> declares.</summary>
    public static IReadOnlyList<JunitMainSource> ScanMains(string moduleId, string path, string text, bool kotlin) =>
        JunitMainDiscovery.Scan(moduleId, path, text, kotlin);

    private static (IReadOnlyList<JunitTestClassSource> Classes, IReadOnlyList<JunitTestSource> Methods) ScanCore(
        string moduleId, string path, string text, bool kotlin)
    {
        ArgumentNullException.ThrowIfNull(moduleId);
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(text);
        // Comments and literals are masked first, so no token inside one (a fake `@Test`, a `class` in a string, a
        // brace in a char literal) is ever matched or counted; newlines survive, so lines stay where they were.
        string[] lines = MaskCommentsAndLiterals(text, kotlin).Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        string packageName = string.Empty;
        // Each frame is a class-like declaration still open, with the brace depth its body lives at. A frame whose
        // `{` has not arrived yet (Allman style, or a multi-line superclass list) is pending: it is the owner of
        // what follows and is not popped for sitting at the enclosing depth until its body opens.
        List<(string Qualified, int Depth, bool Pending)> stack = [];
        Dictionary<string, int> declared = new(StringComparer.Ordinal);
        Dictionary<string, int> classEnd = new(StringComparer.Ordinal);
        HashSet<string> withTests = new(StringComparer.Ordinal);
        bool pendingTest = false;
        int pendingTestLine = 0;
        List<JunitTestSource> found = [];
        // Test methods still waiting for their body's closing brace: (index into found, body depth, body open).
        List<(int Index, int Depth, bool Open)> openMethods = [];
        int depth = 0;

        void CloseFrame((string Qualified, int Depth, bool Pending) frame, int endLine)
        {
            if (!classEnd.ContainsKey(frame.Qualified))
            {
                classEnd[frame.Qualified] = endLine;
            }
        }

        void AddMethod(string methodName, int line, int depthBefore)
        {
            // A still-pending earlier method never opened a body (an expression body, an abstract declaration):
            // its declaration line stands as its end.
            openMethods.RemoveAll(open => !open.Open);
            string owner = stack.Count > 0
                ? stack[^1].Qualified
                : packageName.Length > 0 ? $"{packageName}.{Path.GetFileNameWithoutExtension(path)}" : Path.GetFileNameWithoutExtension(path);
            int start = pendingTestLine > 0 ? pendingTestLine : line;
            found.Add(new JunitTestSource(moduleId, owner, methodName, path, line) { StartLine = start, EndLine = line });
            openMethods.Add((found.Count - 1, depthBefore + 1, false));
            foreach ((string qualified, _, _) in stack)
            {
                withTests.Add(qualified);
            }
            withTests.Add(owner);
        }

        /// <summary>Notes one line for the newest method still waiting on its body's brace: opened and still open at
        /// the line's end when the depth stands at its body depth, opened and shut again on the line when it does not.</summary>
        void NoteMethodLine(int line, bool hasBrace, int depthAfter)
        {
            if (openMethods.Count == 0 || openMethods[^1].Open || !hasBrace)
            {
                return;
            }
            int top = openMethods.Count - 1;
            if (depthAfter >= openMethods[top].Depth)
            {
                openMethods[top] = (openMethods[top].Index, openMethods[top].Depth, true);
            }
            else
            {
                found[openMethods[top].Index] = found[openMethods[top].Index] with { EndLine = line };
                openMethods.RemoveAt(top);
            }
        }

        for (int i = 0; i < lines.Length; i++)
        {
            string trimmed = lines[i].Trim();
            if (trimmed.Length == 0)
            {
                continue;
            }
            while (stack.Count > 0 && !stack[^1].Pending && depth < stack[^1].Depth)
            {
                CloseFrame(stack[^1], i);
                stack.RemoveAt(stack.Count - 1);
            }
            while (openMethods.Count > 0 && openMethods[^1].Open && depth < openMethods[^1].Depth)
            {
                (int index, _, _) = openMethods[^1];
                found[index] = found[index] with { EndLine = i };
                openMethods.RemoveAt(openMethods.Count - 1);
            }
            int depthBefore = depth;
            int delta = 0;
            foreach (char c in lines[i])
            {
                if (c == '{') delta++;
                else if (c == '}') delta--;
            }
            depth += delta;
            if (stack.Count > 0 && stack[^1].Pending && lines[i].Contains('{') && depth >= stack[^1].Depth)
            {
                stack[^1] = (stack[^1].Qualified, stack[^1].Depth, false);
            }
            NoteMethodLine(i + 1, lines[i].Contains('{'), depth);
            // A body that closes on this line ends here, whatever follows it (blank lines and comments between
            // it and the next declaration must not extend its range).
            while (openMethods.Count > 0 && openMethods[^1].Open && depth < openMethods[^1].Depth)
            {
                (int index, _, _) = openMethods[^1];
                found[index] = found[index] with { EndLine = i + 1 };
                openMethods.RemoveAt(openMethods.Count - 1);
            }
            while (stack.Count > 0 && !stack[^1].Pending && depth < stack[^1].Depth)
            {
                CloseFrame(stack[^1], i + 1);
                stack.RemoveAt(stack.Count - 1);
            }
            if (packageName.Length == 0 && PackagePattern().Match(trimmed) is { Success: true } pkg)
            {
                packageName = pkg.Groups["name"].Value;
                continue;
            }
            if (ClassPattern().Match(trimmed) is { Success: true } cls)
            {
                // A pending class that never opened a body (a bodyless Kotlin class) ends where the next class begins.
                while (stack.Count > 0 && stack[^1].Pending)
                {
                    CloseFrame(stack[^1], i);
                    stack.RemoveAt(stack.Count - 1);
                }
                string simple = cls.Groups["name"].Value;
                string qualified = stack.Count > 0
                    ? $"{stack[^1].Qualified}${simple}"
                    : packageName.Length > 0 ? $"{packageName}.{simple}" : simple;
                stack.Add((qualified, depthBefore + 1, !lines[i].Contains('{')));
                declared.TryAdd(qualified, i + 1);
                pendingTest = false;
                pendingTestLine = 0;
                continue;
            }
            if (TestAnnotationPattern().IsMatch(trimmed))
            {
                if (!pendingTest)
                {
                    pendingTestLine = i + 1;
                }
                pendingTest = true;
                // Annotation and method declaration may share one line (e.g. `@Test void foo()`).
                Match inline = kotlin ? KotlinMethodPattern().Match(trimmed) : JavaMethodPattern().Match(trimmed);
                if (inline.Success)
                {
                    AddMethod(inline.Groups["name"].Value, i + 1, depthBefore);
                    NoteMethodLine(i + 1, lines[i].Contains('{'), depth);
                    pendingTest = false;
                    pendingTestLine = 0;
                }
                continue;
            }
            if (pendingTest)
            {
                if (trimmed.StartsWith('@'))
                {
                    continue;
                }
                Match method = kotlin ? KotlinMethodPattern().Match(trimmed) : JavaMethodPattern().Match(trimmed);
                if (method.Success)
                {
                    AddMethod(method.Groups["name"].Value, i + 1, depthBefore);
                    NoteMethodLine(i + 1, lines[i].Contains('{'), depth);
                    pendingTest = false;
                    pendingTestLine = 0;
                }
                else if (trimmed.Contains(';') || trimmed.Contains('{'))
                {
                    pendingTest = false;
                    pendingTestLine = 0;
                }
            }
        }
        foreach ((string qualified, _, _) in stack)
        {
            CloseFrame((qualified, 0, false), lines.Length);
        }
        foreach ((int index, _, bool open) in openMethods)
        {
            if (open)
            {
                // Still open at the end of the file: it runs to the last line.
                found[index] = found[index] with { EndLine = lines.Length };
            }
        }
        List<JunitTestClassSource> classes = [.. declared
            .Where(pair => withTests.Contains(pair.Key))
            .OrderBy(pair => pair.Value)
            .Select(pair => new JunitTestClassSource(moduleId, pair.Key, path, pair.Value)
            {
                EndLine = classEnd.GetValueOrDefault(pair.Key, pair.Value),
            })];
        return (classes, found);
    }

    /// <summary>The net brace change of one line, string and char literals and comments aside, so a class frame knows
    /// when its body closes.</summary>
    internal static int BraceDelta(string line)
    {
        string bare = MaskCommentsAndLiterals(line, kotlin: false);
        int delta = 0;
        foreach (char c in bare)
        {
            if (c == '{') delta++;
            else if (c == '}') delta--;
        }
        return delta;
    }

    /// <summary><paramref name="fileNameWithoutExtension"/> as Kotlin names the file's facade class: per
    /// <c>PackagePartClassUtils</c>, dashes become underscores, the first letter is capitalized, and <c>Kt</c> is
    /// appended (<c>app</c> → <c>AppKt</c>, <c>my-app</c> → <c>My_appKt</c>).</summary>
    public static string KotlinFacadeClassName(string fileNameWithoutExtension)
    {
        ArgumentNullException.ThrowIfNull(fileNameWithoutExtension);
        string part = fileNameWithoutExtension.Replace('-', '_');
        if (part.Length == 0)
        {
            return "Kt";
        }
        char first = part[0];
        string capitalized = char.IsLetter(first) ? char.ToUpperInvariant(first) + part[1..] : part;
        return capitalized + "Kt";
    }

    /// <summary><paramref name="text"/> with every comment, string literal (single-, double- and triple-quoted) and
    /// char literal blanked to spaces, its newlines kept, so no token inside one is matched and no brace inside one
    /// is counted. Kotlin block comments nest; Java's do not. Backtick identifiers are names, not literals, and stay.</summary>
    internal static string MaskCommentsAndLiterals(string text, bool kotlin)
    {
        ArgumentNullException.ThrowIfNull(text);
        char[] masked = text.ToCharArray();
        void Blank(int index)
        {
            if (masked[index] != '\n')
            {
                masked[index] = ' ';
            }
        }
        int i = 0;
        int n = text.Length;
        while (i < n)
        {
            char c = text[i];
            if (c == '/' && i + 1 < n && text[i + 1] == '/')
            {
                Blank(i); Blank(i + 1); i += 2;
                while (i < n && text[i] != '\n')
                {
                    Blank(i); i++;
                }
            }
            else if (c == '/' && i + 1 < n && text[i + 1] == '*')
            {
                int blockDepth = 1;
                Blank(i); Blank(i + 1); i += 2;
                while (i < n && blockDepth > 0)
                {
                    if (kotlin && text[i] == '/' && i + 1 < n && text[i + 1] == '*')
                    {
                        blockDepth++; Blank(i); Blank(i + 1); i += 2;
                    }
                    else if (text[i] == '*' && i + 1 < n && text[i + 1] == '/')
                    {
                        blockDepth--; Blank(i); Blank(i + 1); i += 2;
                    }
                    else
                    {
                        Blank(i); i++;
                    }
                }
            }
            else if (c == '"' && i + 2 < n && text[i + 1] == '"' && text[i + 2] == '"')
            {
                Blank(i); Blank(i + 1); Blank(i + 2); i += 3;
                while (i < n)
                {
                    if (text[i] == '"' && i + 2 < n && text[i + 1] == '"' && text[i + 2] == '"')
                    {
                        Blank(i); Blank(i + 1); Blank(i + 2); i += 3;
                        break;
                    }
                    if (!kotlin && text[i] == '\\' && i + 1 < n && text[i + 1] != '\n')
                    {
                        Blank(i); Blank(i + 1); i += 2;
                    }
                    else
                    {
                        Blank(i); i++;
                    }
                }
            }
            else if (c == '"')
            {
                Blank(i); i++;
                while (i < n && text[i] != '\n')
                {
                    if (text[i] == '\\' && i + 1 < n && text[i + 1] != '\n')
                    {
                        Blank(i); Blank(i + 1); i += 2;
                    }
                    else if (text[i] == '"')
                    {
                        Blank(i); i++;
                        break;
                    }
                    else
                    {
                        Blank(i); i++;
                    }
                }
            }
            else if (c == '\'')
            {
                Blank(i); i++;
                while (i < n && text[i] != '\n')
                {
                    if (text[i] == '\\' && i + 1 < n && text[i + 1] != '\n')
                    {
                        Blank(i); Blank(i + 1); i += 2;
                    }
                    else if (text[i] == '\'')
                    {
                        Blank(i); i++;
                        break;
                    }
                    else
                    {
                        Blank(i); i++;
                    }
                }
            }
            else
            {
                i++;
            }
        }
        return new string(masked);
    }

    [GeneratedRegex(@"^package\s+(?<name>[\w.]+)\s*;?")]
    private static partial Regex PackagePattern();

    [GeneratedRegex(@"\b(?:enum\s+class|class|object|interface|enum)\s+(?<name>[A-Za-z_][\w$]*)")]
    private static partial Regex ClassPattern();

    [GeneratedRegex(@"@(?:org\.junit\.jupiter\.api\.|org\.junit\.)?(?:Test|ParameterizedTest|RepeatedTest|TestFactory)\b")]
    private static partial Regex TestAnnotationPattern();

    [GeneratedRegex(@"\bfun\s+(?:`(?<name>[^`]+)`|(?<name>[A-Za-z_][\w$]*))\s*\(")]
    private static partial Regex KotlinMethodPattern();

    [GeneratedRegex(@"\b(?:void|[A-Za-z_][\w$<>, ?\[\]]*)\s+(?<name>[A-Za-z_][\w$]*)\s*\(")]
    private static partial Regex JavaMethodPattern();

}

/// <summary>Finds <c>main</c> entry points in Java and Kotlin source text: Java <c>static void main</c> (and the
/// no-argument instance <c>void main()</c> a modern JDK launches, in a class or in a compact source file), Kotlin
/// top-level <c>fun main</c>, and Kotlin <c>@JvmStatic fun main</c> in an <c>object</c> or <c>companion object</c>.
/// The project host's <c>MainScan</c> finds the mains of the run configurations by the same rules.</summary>
public static partial class JunitMainDiscovery
{
    public static IReadOnlyList<JunitMainSource> Scan(string moduleId, string path, string text, bool kotlin)
    {
        ArgumentNullException.ThrowIfNull(moduleId);
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(text);
        string[] lines = JunitTestDiscovery.MaskCommentsAndLiterals(text, kotlin).Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        string packageName = string.Empty;
        // A frame whose `{` has not arrived yet is pending (next-line style, a multi-line superclass list): it is
        // not popped for sitting at the enclosing depth until its body opens, as in JunitTestDiscovery.
        List<(string Qualified, int Depth, bool ObjectLike, bool Pending)> stack = [];
        List<JunitMainSource> found = [];
        List<(int Index, int Depth, bool Open)> openMains = [];
        bool jvmStatic = false;
        int pendingAnnotationLine = 0;
        int depth = 0;

        void NoteMainLine(int line, bool hasBrace, int depthAfter)
        {
            if (openMains.Count == 0 || openMains[^1].Open || !hasBrace)
            {
                return;
            }
            int top = openMains.Count - 1;
            if (depthAfter >= openMains[top].Depth)
            {
                openMains[top] = (openMains[top].Index, openMains[top].Depth, true);
            }
            else
            {
                found[openMains[top].Index] = found[openMains[top].Index] with { EndLine = line };
                openMains.RemoveAt(top);
            }
        }

        void AddMain(string qualified, int line, int depthBefore)
        {
            openMains.RemoveAll(open => !open.Open);
            int start = pendingAnnotationLine > 0 ? pendingAnnotationLine : line;
            found.Add(new JunitMainSource(moduleId, qualified, path, line) { StartLine = start, EndLine = line });
            openMains.Add((found.Count - 1, depthBefore + 1, false));
            NoteMainLine(line, lines[line - 1].Contains('{'), depth);
        }

        for (int i = 0; i < lines.Length; i++)
        {
            string trimmed = lines[i].Trim();
            if (trimmed.Length == 0)
            {
                continue;
            }
            while (stack.Count > 0 && !stack[^1].Pending && depth < stack[^1].Depth)
            {
                stack.RemoveAt(stack.Count - 1);
            }
            while (openMains.Count > 0 && openMains[^1].Open && depth < openMains[^1].Depth)
            {
                (int index, _, _) = openMains[^1];
                found[index] = found[index] with { EndLine = i };
                openMains.RemoveAt(openMains.Count - 1);
            }
            int depthBefore = depth;
            depth += JunitTestDiscovery.BraceDelta(lines[i]);
            if (stack.Count > 0 && stack[^1].Pending && lines[i].Contains('{') && depth >= stack[^1].Depth)
            {
                stack[^1] = (stack[^1].Qualified, stack[^1].Depth, stack[^1].ObjectLike, false);
            }
            NoteMainLine(i + 1, lines[i].Contains('{'), depth);
            while (openMains.Count > 0 && openMains[^1].Open && depth < openMains[^1].Depth)
            {
                (int index, _, _) = openMains[^1];
                found[index] = found[index] with { EndLine = i + 1 };
                openMains.RemoveAt(openMains.Count - 1);
            }
            while (stack.Count > 0 && !stack[^1].Pending && depth < stack[^1].Depth)
            {
                stack.RemoveAt(stack.Count - 1);
            }
            if (packageName.Length == 0 && PackagePattern().Match(trimmed) is { Success: true } pkg)
            {
                packageName = pkg.Groups["name"].Value;
                continue;
            }
            if (CompanionPattern().IsMatch(trimmed))
            {
                // An unnamed companion object: its mains belong to the enclosing class.
                string owner = stack.Count > 0 ? stack[^1].Qualified : Qualified(packageName, Path.GetFileNameWithoutExtension(path));
                stack.Add((owner, depthBefore + 1, true, !lines[i].Contains('{')));
                jvmStatic = false;
                pendingAnnotationLine = 0;
                continue;
            }
            if (ClassPattern().Match(trimmed) is { Success: true } cls)
            {
                while (stack.Count > 0 && stack[^1].Pending)
                {
                    stack.RemoveAt(stack.Count - 1);
                }
                string simple = cls.Groups["name"].Value;
                bool objectLike = trimmed.Contains("object " + simple, StringComparison.Ordinal)
                    || ObjectPattern().IsMatch(trimmed);
                string qualified = stack.Count > 0
                    ? $"{stack[^1].Qualified}${simple}"
                    : Qualified(packageName, simple);
                stack.Add((qualified, depthBefore + 1, objectLike, !lines[i].Contains('{')));
                jvmStatic = false;
                pendingAnnotationLine = 0;
                continue;
            }
            if (trimmed.StartsWith('@'))
            {
                if (pendingAnnotationLine == 0)
                {
                    pendingAnnotationLine = i + 1;
                }
                if (JvmStaticPattern().IsMatch(trimmed))
                {
                    jvmStatic = true;
                }
                // An annotation on its own line marks the next declaration; one sharing its line with the
                // fun falls through to be read now.
                if (!trimmed.Contains("fun ", StringComparison.Ordinal) && !trimmed.Contains("void main", StringComparison.Ordinal))
                {
                    continue;
                }
            }
            if (kotlin)
            {
                if (KotlinMainPattern().Match(trimmed) is { Success: true })
                {
                    if (stack.Count == 0)
                    {
                        string facade = JunitTestDiscovery.KotlinFacadeClassName(Path.GetFileNameWithoutExtension(path));
                        AddMain(Qualified(packageName, facade), i + 1, depthBefore);
                    }
                    else if (jvmStatic && stack[^1].ObjectLike)
                    {
                        AddMain(stack[^1].Qualified, i + 1, depthBefore);
                    }
                }
            }
            else if (depthBefore == stack.Count && JavaMainPattern().IsMatch(trimmed))
            {
                // Every brace open here is a type's body: a main in any other block is local, and nothing launches it.
                if (stack.Count > 0)
                {
                    AddMain(stack[^1].Qualified, i + 1, depthBefore);
                }
                else if (CompactMainPattern().IsMatch(string.Join('\n', lines[i..])))
                {
                    // A compact source file (JEP 512): the implicit class is named after the file, in the unnamed package.
                    AddMain(Path.GetFileNameWithoutExtension(path), i + 1, depthBefore);
                }
            }
            jvmStatic = false;
            pendingAnnotationLine = 0;
        }
        foreach ((int index, _, bool open) in openMains)
        {
            if (open)
            {
                found[index] = found[index] with { EndLine = lines.Length };
            }
        }
        return found;

        static string Qualified(string packageName, string simple) =>
            packageName.Length > 0 ? $"{packageName}.{simple}" : simple;
    }

    [GeneratedRegex(@"^package\s+(?<name>[\w.]+)\s*;?")]
    private static partial Regex PackagePattern();

    [GeneratedRegex(@"\b(?:enum\s+class|class|object|interface|enum)\s+(?<name>[A-Za-z_][\w$]*)")]
    private static partial Regex ClassPattern();

    [GeneratedRegex(@"\bcompanion\s+object\b")]
    private static partial Regex CompanionPattern();

    [GeneratedRegex(@"^\s*object\s+[A-Za-z_][\w$]*")]
    private static partial Regex ObjectPattern();

    [GeneratedRegex(@"@JvmStatic\b")]
    private static partial Regex JvmStaticPattern();

    [GeneratedRegex(@"\b(?:suspend\s+)?fun\s+main\s*\(\s*(?:args\s*:\s*Array\s*<\s*String\s*>)?\s*\)")]
    private static partial Regex KotlinMainPattern();

    /// <summary>A Java <c>main</c>'s declaration line; a <c>private</c> one does not match, as the launcher refuses it.</summary>
    [GeneratedRegex(@"^\s*(?:public\s+|protected\s+|final\s+|static\s+|synchronized\s+)*?(?:static\s+)?void\s+main\s*\(")]
    private static partial Regex JavaMainPattern();

    /// <summary>The parameters the launcher takes, none or one array of strings, after the text's first <c>main</c>.</summary>
    [GeneratedRegex(@"^[^(]*\bmain\s*\(\s*(?:(?:final\s+)?(?:java\.lang\.)?String\s*(?:(?:\[\s*\]|\.\.\.)\s*[A-Za-z_$][\w$]*|\s[A-Za-z_$][\w$]*\s*\[\s*\])\s*)?\)")]
    private static partial Regex CompactMainPattern();
}
