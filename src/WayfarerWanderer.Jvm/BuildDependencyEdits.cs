using System.Text.RegularExpressions;
using System.Xml;

namespace WayfarerWanderer.Jvm;

/// <summary>Edits Maven (<c>pom.xml</c>) and Gradle (<c>build.gradle</c>, <c>build.gradle.kts</c>) build files to add a
/// dependency cleanly while preserving the file's indentation and line endings.</summary>
public static partial class BuildDependencyEdits
{
    public sealed record Coordinates(string Group, string Artifact, string Version)
    {
        public string Full => $"{Group}:{Artifact}:{Version}";
    }

    /// <summary>Validates and parses <c>group:artifact:version</c> coordinates.</summary>
    public static Coordinates ParseCoordinates(string coordinates)
    {
        if (string.IsNullOrWhiteSpace(coordinates))
        {
            throw new ArgumentException("coordinates must be group:artifact:version", nameof(coordinates));
        }
        string[] parts = coordinates.Trim().Split(':');
        if (parts.Length != 3 || parts.Any(p => string.IsNullOrWhiteSpace(p) || p.Any(char.IsWhiteSpace)))
        {
            throw new ArgumentException($"'{coordinates}' is not valid group:artifact:version coordinates", nameof(coordinates));
        }
        if (parts.Any(p => p.Contains('<') || p.Contains('>') || p.Contains('"') || p.Contains('\'') || p.Contains('&') || p.Contains('$')))
        {
            throw new ArgumentException($"'{coordinates}' contains characters not allowed in Maven coordinates", nameof(coordinates));
        }
        return new Coordinates(parts[0], parts[1], parts[2]);
    }

    /// <summary>Maps a Wayfarer/IntelliJ dependency scope (<c>COMPILE</c>, <c>TEST</c>, <c>RUNTIME</c>, <c>PROVIDED</c>)
    /// to Maven's <c>&lt;scope&gt;</c> value (null for default compile scope).</summary>
    public static string? MavenScope(string? scope) => (scope?.Trim().ToUpperInvariant()) switch
    {
        null or "" or "COMPILE" => null,
        "TEST" => "test",
        "RUNTIME" => "runtime",
        "PROVIDED" => "provided",
        _ => throw new ArgumentException($"scope '{scope}' is none of COMPILE, TEST, RUNTIME, PROVIDED", nameof(scope)),
    };

    /// <summary>Maps a scope or Gradle configuration name to a Gradle dependency configuration.</summary>
    public static string GradleConfiguration(string? scope) => (scope?.Trim()) switch
    {
        null or "" => "implementation",
        var s when s.Equals("COMPILE", StringComparison.OrdinalIgnoreCase) => "implementation",
        var s when s.Equals("TEST", StringComparison.OrdinalIgnoreCase) => "testImplementation",
        var s when s.Equals("RUNTIME", StringComparison.OrdinalIgnoreCase) => "runtimeOnly",
        var s when s.Equals("PROVIDED", StringComparison.OrdinalIgnoreCase) => "compileOnly",
        "implementation" or "api" or "testImplementation" or "compileOnly" or "runtimeOnly" or "testCompileOnly" or "testRuntimeOnly" => scope.Trim(),
        _ => throw new ArgumentException($"scope '{scope}' is not a valid scope (COMPILE, TEST, RUNTIME, PROVIDED, or a Gradle configuration such as implementation, api, testImplementation, compileOnly, runtimeOnly)", nameof(scope)),
    };

    /// <summary>Adds <paramref name="coords"/> to a Maven <c>pom.xml</c>'s text, returning the updated text.
    /// Throws <see cref="InvalidOperationException"/> if the same <c>groupId:artifactId</c> is already declared.</summary>
    public static string AddToPom(string pomText, Coordinates coords, string? scope = null)
    {
        string? mavenScope = MavenScope(scope);
        // Validate XML structure and check whether the dependency already exists.
        XmlDocument doc = new() { XmlResolver = null };
        using (StringReader sr = new(pomText))
        using (XmlReader reader = XmlReader.Create(sr, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null }))
        {
            doc.Load(reader);
        }
        XmlElement root = doc.DocumentElement ?? throw new InvalidDataException("pom.xml has no root element");
        foreach (XmlElement deps in root.ChildNodes.OfType<XmlElement>().Where(e => e.LocalName == "dependencies"))
        {
            foreach (XmlElement dep in deps.ChildNodes.OfType<XmlElement>().Where(e => e.LocalName == "dependency"))
            {
                string? g = dep.ChildNodes.OfType<XmlElement>().FirstOrDefault(e => e.LocalName == "groupId")?.InnerText.Trim();
                string? a = dep.ChildNodes.OfType<XmlElement>().FirstOrDefault(e => e.LocalName == "artifactId")?.InnerText.Trim();
                if (string.Equals(g, coords.Group, StringComparison.Ordinal) && string.Equals(a, coords.Artifact, StringComparison.Ordinal))
                {
                    throw new InvalidOperationException($"{coords.Group}:{coords.Artifact} is already declared in pom.xml");
                }
            }
        }

        string nl = pomText.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        string indent = DetectIndent(pomText);
        string scopeLine = mavenScope is null ? string.Empty : $"{nl}{indent}{indent}{indent}<scope>{mavenScope}</scope>";

        // Find top-level </dependencies> outside <dependencyManagement>.
        int insertBeforeClose = FindTopLevelDependenciesClose(pomText);
        if (insertBeforeClose >= 0)
        {
            string entry =
                $"{indent}{indent}<dependency>{nl}"
                + $"{indent}{indent}{indent}<groupId>{coords.Group}</groupId>{nl}"
                + $"{indent}{indent}{indent}<artifactId>{coords.Artifact}</artifactId>{nl}"
                + $"{indent}{indent}{indent}<version>{coords.Version}</version>{scopeLine}{nl}"
                + $"{indent}{indent}</dependency>{nl}";
            int lineStart = LineStartOf(pomText, insertBeforeClose);
            return pomText.Insert(lineStart, entry);
        }

        int closeProject = pomText.LastIndexOf("</project>", StringComparison.Ordinal);
        if (closeProject < 0)
        {
            throw new InvalidDataException("pom.xml has no closing </project> tag");
        }
        string block =
            $"{indent}<dependencies>{nl}"
            + $"{indent}{indent}<dependency>{nl}"
            + $"{indent}{indent}{indent}<groupId>{coords.Group}</groupId>{nl}"
            + $"{indent}{indent}{indent}<artifactId>{coords.Artifact}</artifactId>{nl}"
            + $"{indent}{indent}{indent}<version>{coords.Version}</version>{scopeLine}{nl}"
            + $"{indent}{indent}</dependency>{nl}"
            + $"{indent}</dependencies>{nl}";
        int projectLineStart = LineStartOf(pomText, closeProject);
        return pomText.Insert(projectLineStart, block);
    }

    /// <summary>Adds <paramref name="coords"/> to a Gradle <c>build.gradle</c> or <c>build.gradle.kts</c> file's text.
    /// Throws <see cref="InvalidOperationException"/> if the same <c>group:artifact</c> is already present.</summary>
    public static string AddToGradle(string gradleText, bool kotlinDsl, Coordinates coords, string? scope = null)
    {
        string config = GradleConfiguration(scope);
        string needle = $"{coords.Group}:{coords.Artifact}:";
        if (gradleText.Contains(needle, StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"{coords.Group}:{coords.Artifact} is already declared in the Gradle build file");
        }

        string nl = gradleText.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        string indent = DetectIndent(gradleText);
        string statement = kotlinDsl
            ? $"{config}(\"{coords.Full}\")"
            : $"{config} '{coords.Full}'";

        // Locate top-level `dependencies { ... }` block.
        int blockEnd = FindDependenciesBlockClose(gradleText);
        if (blockEnd >= 0)
        {
            int lineStart = LineStartOf(gradleText, blockEnd);
            return gradleText.Insert(lineStart, $"{indent}{statement}{nl}");
        }

        string separator = gradleText.Length == 0 || gradleText.EndsWith('\n') ? string.Empty : nl;
        return $"{gradleText}{separator}{nl}dependencies {{{nl}{indent}{statement}{nl}}}{nl}";
    }

    private static int FindTopLevelDependenciesClose(string text)
    {
        // Strip ranges inside <dependencyManagement>...</dependencyManagement> so we never insert there.
        List<(int Start, int End)> excluded = [];
        foreach (Match dm in DependencyManagementRegex().Matches(text))
        {
            excluded.Add((dm.Index, dm.Index + dm.Length));
        }
        int searchFrom = 0;
        while (searchFrom < text.Length)
        {
            int close = text.IndexOf("</dependencies>", searchFrom, StringComparison.Ordinal);
            if (close < 0)
            {
                return -1;
            }
            if (!excluded.Any(r => close >= r.Start && close < r.End))
            {
                return close;
            }
            searchFrom = close + "</dependencies>".Length;
        }
        return -1;
    }

    private static int FindDependenciesBlockClose(string text)
    {
        foreach (Match match in DependenciesBlockRegex().Matches(text))
        {
            int openBrace = match.Index + match.Length - 1;
            int depth = 1;
            bool inSingle = false;
            bool inDouble = false;
            bool inLineComment = false;
            bool inBlockComment = false;
            for (int i = openBrace + 1; i < text.Length; i++)
            {
                char c = text[i];
                char next = i + 1 < text.Length ? text[i + 1] : '\0';
                if (inLineComment)
                {
                    if (c == '\n') inLineComment = false;
                    continue;
                }
                if (inBlockComment)
                {
                    if (c == '*' && next == '/') { inBlockComment = false; i++; }
                    continue;
                }
                if (inSingle)
                {
                    if (c == '\\') { i++; continue; }
                    if (c == '\'') inSingle = false;
                    continue;
                }
                if (inDouble)
                {
                    if (c == '\\') { i++; continue; }
                    if (c == '"') inDouble = false;
                    continue;
                }
                if (c == '/' && next == '/') { inLineComment = true; i++; continue; }
                if (c == '/' && next == '*') { inBlockComment = true; i++; continue; }
                if (c == '\'') { inSingle = true; continue; }
                if (c == '"') { inDouble = true; continue; }
                if (c == '{') depth++;
                else if (c == '}')
                {
                    depth--;
                    if (depth == 0)
                    {
                        return i;
                    }
                }
            }
        }
        return -1;
    }

    private static int LineStartOf(string text, int index)
    {
        int prev = text.LastIndexOf('\n', Math.Max(0, index - 1));
        return prev < 0 ? 0 : prev + 1;
    }

    private static string DetectIndent(string text)
    {
        foreach (string line in text.Split('\n'))
        {
            if (line.StartsWith('\t')) return "\t";
            if (line.StartsWith("    ", StringComparison.Ordinal)) return "    ";
            if (line.StartsWith("  ", StringComparison.Ordinal)) return "  ";
        }
        return "    ";
    }

    [GeneratedRegex(@"<dependencyManagement\b[^>]*>.*?</dependencyManagement>", RegexOptions.Singleline)]
    private static partial Regex DependencyManagementRegex();

    [GeneratedRegex(@"(?m)^[ \t]*dependencies\s*\{")]
    private static partial Regex DependenciesBlockRegex();
}
