using System.Text.RegularExpressions;

namespace WayfarerWanderer.Jvm;

/// <summary>A JUnit test method found in a module's test source before or alongside a test run.</summary>
public sealed record JunitTestSource(string ModuleId, string ClassName, string MethodName, string Path, int Line)
{
    public string FullName => $"{ClassName}.{MethodName}";
}

/// <summary>Finds JUnit test methods (<c>@Test</c>, <c>@ParameterizedTest</c>, <c>@RepeatedTest</c>, <c>@TestFactory</c>) in
/// Java and Kotlin source text, beside <see cref="JunitTestModel"/> and without the window that reads the files.</summary>
public static partial class JunitTestDiscovery
{
    /// <summary>The test methods <paramref name="text"/> declares, each with the class it is in and the line it is on.</summary>
    public static IReadOnlyList<JunitTestSource> Scan(string moduleId, string path, string text, bool kotlin)
    {
        ArgumentNullException.ThrowIfNull(moduleId);
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(text);
        string[] lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        string packageName = string.Empty;
        string? className = null;
        bool pendingTest = false;
        List<JunitTestSource> found = [];

        for (int i = 0; i < lines.Length; i++)
        {
            string trimmed = lines[i].Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith("//", StringComparison.Ordinal) || trimmed.StartsWith("/*", StringComparison.Ordinal) || trimmed.StartsWith('*'))
            {
                continue;
            }
            if (packageName.Length == 0 && PackagePattern().Match(trimmed) is { Success: true } pkg)
            {
                packageName = pkg.Groups["name"].Value;
                continue;
            }
            if (ClassPattern().Match(trimmed) is { Success: true } cls)
            {
                string simple = cls.Groups["name"].Value;
                className = packageName.Length > 0 ? $"{packageName}.{simple}" : simple;
                pendingTest = false;
                continue;
            }
            if (TestAnnotationPattern().IsMatch(trimmed))
            {
                pendingTest = true;
                // Annotation and method declaration may share one line (e.g. `@Test void foo()`).
                Match inline = kotlin ? KotlinMethodPattern().Match(trimmed) : JavaMethodPattern().Match(trimmed);
                if (inline.Success && className is not null)
                {
                    found.Add(new JunitTestSource(moduleId, className, inline.Groups["name"].Value, path, i + 1));
                    pendingTest = false;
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
                    string owner = className ?? (packageName.Length > 0 ? $"{packageName}.{Path.GetFileNameWithoutExtension(path)}" : Path.GetFileNameWithoutExtension(path));
                    found.Add(new JunitTestSource(moduleId, owner, method.Groups["name"].Value, path, i + 1));
                    pendingTest = false;
                }
                else if (trimmed.Contains(';') || trimmed.Contains('{'))
                {
                    pendingTest = false;
                }
            }
        }
        return found;
    }

    [GeneratedRegex(@"^package\s+(?<name>[\w.]+)\s*;?")]
    private static partial Regex PackagePattern();

    [GeneratedRegex(@"\b(?:class|object)\s+(?<name>[A-Za-z_][\w$]*)")]
    private static partial Regex ClassPattern();

    [GeneratedRegex(@"@(?:org\.junit\.jupiter\.api\.|org\.junit\.)?(?:Test|ParameterizedTest|RepeatedTest|TestFactory)\b")]
    private static partial Regex TestAnnotationPattern();

    [GeneratedRegex(@"\bfun\s+(?:`(?<name>[^`]+)`|(?<name>[A-Za-z_][\w$]*))\s*\(")]
    private static partial Regex KotlinMethodPattern();

    [GeneratedRegex(@"\b(?:void|[A-Za-z_][\w$<>, ?\[\]]*)\s+(?<name>[A-Za-z_][\w$]*)\s*\(")]
    private static partial Regex JavaMethodPattern();
}
