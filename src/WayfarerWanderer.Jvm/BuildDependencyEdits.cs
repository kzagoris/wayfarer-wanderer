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

    /// <summary>Validates and parses <c>group:artifact:version</c> coordinates, rejecting path separators, traversal
    /// segments, whitespace and markup characters.</summary>
    public static Coordinates ParseCoordinates(string coordinates)
    {
        if (string.IsNullOrWhiteSpace(coordinates))
        {
            throw new ArgumentException("coordinates must be group:artifact:version", nameof(coordinates));
        }
        string[] parts = coordinates.Trim().Split(':');
        if (parts.Length != 3)
        {
            throw new ArgumentException($"'{coordinates}' is not valid group:artifact:version coordinates", nameof(coordinates));
        }
        foreach (string part in parts)
        {
            if (part.Length == 0 || part is "." or ".." || part.StartsWith('.') || part.EndsWith('.')
                || part.Contains("..", StringComparison.Ordinal) || !SafeCoordinateSegment().IsMatch(part))
            {
                throw new ArgumentException($"'{coordinates}' contains invalid Maven coordinate characters or path segments", nameof(coordinates));
            }
        }
        return new Coordinates(parts[0], parts[1], parts[2]);
    }

    /// <summary>Validates a Maven artifact classifier (such as <c>sources</c> or <c>javadoc</c>).</summary>
    public static string ValidateClassifier(string classifier)
    {
        string trimmed = classifier?.Trim() ?? string.Empty;
        if (trimmed.Length == 0 || trimmed is "." or ".." || trimmed.Contains("..", StringComparison.Ordinal) || !SafeCoordinateSegment().IsMatch(trimmed))
        {
            throw new ArgumentException($"'{classifier}' is not a valid Maven classifier", nameof(classifier));
        }
        return trimmed;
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
    public static string AddToPom(string pomText, Coordinates coords, string? scope = null, bool transitive = true)
    {
        string? mavenScope = MavenScope(scope);
        ValidatePomXml(pomText, coords);

        string nl = pomText.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        string indent = DetectIndent(pomText);
        string scopeLine = mavenScope is null ? string.Empty : $"{nl}{indent}{indent}{indent}<scope>{mavenScope}</scope>";
        string exclusionsBlock = transitive ? string.Empty
            : $"{nl}{indent}{indent}{indent}<exclusions>"
            + $"{nl}{indent}{indent}{indent}{indent}<exclusion>"
            + $"{nl}{indent}{indent}{indent}{indent}{indent}<groupId>*</groupId>"
            + $"{nl}{indent}{indent}{indent}{indent}{indent}<artifactId>*</artifactId>"
            + $"{nl}{indent}{indent}{indent}{indent}</exclusion>"
            + $"{nl}{indent}{indent}{indent}</exclusions>";

        string dependencyElement =
            $"{indent}{indent}<dependency>{nl}"
            + $"{indent}{indent}{indent}<groupId>{coords.Group}</groupId>{nl}"
            + $"{indent}{indent}{indent}<artifactId>{coords.Artifact}</artifactId>{nl}"
            + $"{indent}{indent}{indent}<version>{coords.Version}</version>{scopeLine}{exclusionsBlock}{nl}"
            + $"{indent}{indent}</dependency>";

        string result;
        (int Kind, int Start, int End) location = FindTopLevelDependenciesElement(pomText);
        if (location.Kind == 1)
        {
            // Self-closing <dependencies/> -> expand into a full element.
            string expanded = $"<dependencies>{nl}{dependencyElement}{nl}{indent}</dependencies>";
            result = pomText[..location.Start] + expanded + pomText[location.End..];
        }
        else if (location.Kind == 2)
        {
            // Matched closing </dependencies> tag at location.Start.
            int lineStart = LineStartOf(pomText, location.Start);
            bool aloneOnLine = pomText[lineStart..location.Start].All(c => c is ' ' or '\t');
            result = aloneOnLine
                ? pomText.Insert(lineStart, $"{dependencyElement}{nl}")
                : pomText.Insert(location.Start, $"{nl}{dependencyElement}{nl}{indent}");
        }
        else
        {
            int closeProject = pomText.LastIndexOf("</project>", StringComparison.Ordinal);
            if (closeProject < 0)
            {
                throw new InvalidDataException("pom.xml has no closing </project> tag");
            }
            string block = $"{indent}<dependencies>{nl}{dependencyElement}{nl}{indent}</dependencies>{nl}";
            int projectLineStart = LineStartOf(pomText, closeProject);
            bool aloneOnLine = pomText[projectLineStart..closeProject].All(c => c is ' ' or '\t');
            result = aloneOnLine
                ? pomText.Insert(projectLineStart, block)
                : pomText.Insert(closeProject, $"{nl}{block}");
        }

        // Verify the resulting POM is well-formed XML before returning it.
        ValidateWellFormedXml(result);
        return result;
    }

    /// <summary>Adds <paramref name="coords"/> to a Gradle <c>build.gradle</c> or <c>build.gradle.kts</c> file's text.
    /// Throws <see cref="InvalidOperationException"/> if the same <c>group:artifact</c> is already present.</summary>
    public static string AddToGradle(string gradleText, bool kotlinDsl, Coordinates coords, string? scope = null, bool transitive = true)
    {
        string config = GradleConfiguration(scope);
        string needle = $"{coords.Group}:{coords.Artifact}:";
        if (gradleText.Contains(needle, StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"{coords.Group}:{coords.Artifact} is already declared in the Gradle build file");
        }

        string nl = gradleText.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        string indent = DetectIndent(gradleText);
        string statement = (kotlinDsl, transitive) switch
        {
            (true, true) => $"{config}(\"{coords.Full}\")",
            (true, false) => $"{config}(\"{coords.Full}\") {{ isTransitive = false }}",
            (false, true) => $"{config} '{coords.Full}'",
            (false, false) => $"{config}('{coords.Full}') {{ transitive = false }}",
        };

        (int OpenBrace, int CloseBrace) block = FindTopLevelGradleDependenciesBlock(gradleText);
        if (block.OpenBrace >= 0 && block.CloseBrace > block.OpenBrace)
        {
            int closeLineStart = LineStartOf(gradleText, block.CloseBrace);
            bool closeAloneOnLine = gradleText[closeLineStart..block.CloseBrace].All(c => c is ' ' or '\t');
            if (closeAloneOnLine)
            {
                return gradleText.Insert(closeLineStart, $"{indent}{statement}{nl}");
            }
            // Inline `dependencies { }` or `dependencies { implementation(...) }`: preserve existing content cleanly.
            string inner = gradleText[(block.OpenBrace + 1)..block.CloseBrace].Trim();
            string body = inner.Length == 0
                ? $"{nl}{indent}{statement}{nl}"
                : $"{nl}{indent}{inner}{nl}{indent}{statement}{nl}";
            return gradleText[..(block.OpenBrace + 1)] + body + gradleText[block.CloseBrace..];
        }

        string separator = gradleText.Length == 0 || gradleText.EndsWith('\n') ? string.Empty : nl;
        return $"{gradleText}{separator}{nl}dependencies {{{nl}{indent}{statement}{nl}}}{nl}";
    }

    private static void ValidatePomXml(string pomText, Coordinates coords)
    {
        XmlDocument doc = ValidateWellFormedXml(pomText);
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
    }

    private static XmlDocument ValidateWellFormedXml(string xml)
    {
        XmlDocument doc = new() { XmlResolver = null };
        using StringReader sr = new(xml);
        using XmlReader reader = XmlReader.Create(sr, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        doc.Load(reader);
        return doc;
    }

    /// <summary>Finds a direct child <c>&lt;dependencies&gt;</c> element of <c>&lt;project&gt;</c> (outside comments,
    /// CDATA, and <c>&lt;dependencyManagement&gt;</c>): Kind 1 = self-closing <c>[Start, End)</c>, Kind 2 = closing
    /// <c>&lt;/dependencies&gt;</c> tag at <c>Start</c>, Kind 0 = none.</summary>
    private static (int Kind, int Start, int End) FindTopLevelDependenciesElement(string xml)
    {
        int i = 0;
        int depth = 0;
        int inProjectDependenciesDepth = -1;
        while (i < xml.Length)
        {
            if (xml[i] != '<')
            {
                i++;
                continue;
            }
            if (StartsWithAt(xml, i, "<!--"))
            {
                int end = xml.IndexOf("-->", i + 4, StringComparison.Ordinal);
                i = end < 0 ? xml.Length : end + 3;
                continue;
            }
            if (StartsWithAt(xml, i, "<![CDATA["))
            {
                int end = xml.IndexOf("]]>", i + 9, StringComparison.Ordinal);
                i = end < 0 ? xml.Length : end + 3;
                continue;
            }
            if (StartsWithAt(xml, i, "<?") || StartsWithAt(xml, i, "<!"))
            {
                int end = xml.IndexOf('>', i + 2);
                i = end < 0 ? xml.Length : end + 1;
                continue;
            }
            int tagEnd = FindXmlTagEnd(xml, i + 1);
            if (tagEnd < 0)
            {
                break;
            }
            string rawTag = xml[(i + 1)..tagEnd].Trim();
            if (rawTag.StartsWith('/'))
            {
                string name = LocalTagName(rawTag[1..]);
                if (inProjectDependenciesDepth == depth && name == "dependencies")
                {
                    return (2, i, tagEnd + 1);
                }
                depth = Math.Max(0, depth - 1);
            }
            else
            {
                bool selfClosing = rawTag.EndsWith('/');
                string name = LocalTagName(selfClosing ? rawTag[..^1] : rawTag);
                if (!selfClosing)
                {
                    depth++;
                    if (depth == 2 && name == "dependencies")
                    {
                        inProjectDependenciesDepth = depth;
                    }
                }
                else if (depth == 1 && name == "dependencies")
                {
                    return (1, i, tagEnd + 1);
                }
            }
            i = tagEnd + 1;
        }
        return (0, -1, -1);
    }

    private static int FindXmlTagEnd(string xml, int start)
    {
        char quote = '\0';
        for (int i = start; i < xml.Length; i++)
        {
            char c = xml[i];
            if (quote != '\0')
            {
                if (c == quote) quote = '\0';
                continue;
            }
            if (c is '"' or '\'') { quote = c; continue; }
            if (c == '>') return i;
        }
        return -1;
    }

    private static string LocalTagName(string inner)
    {
        int end = 0;
        while (end < inner.Length && !char.IsWhiteSpace(inner[end]) && inner[end] != '/')
        {
            end++;
        }
        string full = inner[..end];
        int colon = full.IndexOf(':');
        return colon >= 0 ? full[(colon + 1)..] : full;
    }

    private static bool StartsWithAt(string text, int index, string prefix) =>
        index + prefix.Length <= text.Length && text.AsSpan(index, prefix.Length).SequenceEqual(prefix);

    /// <summary>Scans a Gradle build script with comment/string awareness and locates the top-level (brace depth 0)
    /// <c>dependencies { ... }</c> block, skipping <c>buildscript { dependencies { ... } }</c> and comments.</summary>
    private static (int OpenBrace, int CloseBrace) FindTopLevelGradleDependenciesBlock(string text)
    {
        int depth = 0;
        int targetDepth = -1;
        int targetOpen = -1;
        int i = 0;
        while (i < text.Length)
        {
            char c = text[i];
            char next = i + 1 < text.Length ? text[i + 1] : '\0';
            if (c == '/' && next == '/')
            {
                int nl = text.IndexOf('\n', i + 2);
                i = nl < 0 ? text.Length : nl + 1;
                continue;
            }
            if (c == '/' && next == '*')
            {
                int end = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                i = end < 0 ? text.Length : end + 2;
                continue;
            }
            if (StartsWithAt(text, i, "\"\"\"") || StartsWithAt(text, i, "'''"))
            {
                string delim = text.Substring(i, 3);
                int end = text.IndexOf(delim, i + 3, StringComparison.Ordinal);
                i = end < 0 ? text.Length : end + 3;
                continue;
            }
            if (c is '"' or '\'')
            {
                char q = c;
                i++;
                while (i < text.Length && text[i] != q)
                {
                    if (text[i] == '\\') i++;
                    i++;
                }
                i++;
                continue;
            }
            if (depth == 0 && targetOpen < 0 && StartsWithAt(text, i, "dependencies")
                && (i == 0 || (!char.IsLetterOrDigit(text[i - 1]) && text[i - 1] != '_' && text[i - 1] != '.'))
                && (i + 12 >= text.Length || (!char.IsLetterOrDigit(text[i + 12]) && text[i + 12] != '_')))
            {
                int j = i + 12;
                while (j < text.Length && char.IsWhiteSpace(text[j])) j++;
                if (j < text.Length && text[j] == '{')
                {
                    targetOpen = j;
                    targetDepth = 1;
                    depth = 1;
                    i = j + 1;
                    continue;
                }
            }
            if (c == '{')
            {
                depth++;
            }
            else if (c == '}')
            {
                if (targetOpen >= 0 && depth == targetDepth)
                {
                    return (targetOpen, i);
                }
                depth = Math.Max(0, depth - 1);
            }
            i++;
        }
        return (-1, -1);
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

    [GeneratedRegex(@"^[A-Za-z0-9._-]+$")]
    private static partial Regex SafeCoordinateSegment();
}
