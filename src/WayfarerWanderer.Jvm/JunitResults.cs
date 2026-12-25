using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using System.Text.RegularExpressions;

namespace WayfarerWanderer.Jvm;

public enum TestOutcome { Passed, Failed, Skipped }

public sealed record JunitCase(
    string ClassName,
    string DisplayName,
    TestOutcome Outcome,
    string? Detail,
    string? SourcePath = null,
    int? Line = null,
    string? MethodName = null,
    TimeSpan? Duration = null,
    string? Expected = null,
    string? Actual = null,
    string? Module = null)
{
    /// <summary>The source set it was run of, where that is known: a rerun is of the same.</summary>
    public string? SourceSet { get; init; }

    /// <summary>The build <see cref="Module"/> is of, where the run stated one.</summary>
    public JvmOwnerKey? Owner { get; init; }

    /// <summary>The base method name when <see cref="MethodName"/> was not recorded: the display name without any
    /// parameterized or repeated suffix (<c>method(String)[1]</c> and <c>method[1]</c> both give <c>method</c>).</summary>
    public string BaseMethodName => MethodName ?? JunitResults.BaseMethodNameOf(DisplayName);
}

public static partial class JunitResults
{
    public static IReadOnlyList<JunitCase> Read(TextReader report) => Read(report, null);

    public static IReadOnlyList<JunitCase> Read(TextReader report, string? module)
    {
        using XmlReader reader = XmlReader.Create(report, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit });
        XElement root = XElement.Load(reader);
        if (root.Name.LocalName is not ("testsuite" or "testsuites"))
            throw new InvalidDataException("Expected a JUnit test suite.");

        return root.Descendants().Where(e => e.Name.LocalName == "testcase" &&
            e.Parent?.Name.LocalName == "testsuite").Select(test => ReadCase(test, module)).ToArray();
    }

    /// <summary>The method name a JUnit <c>name</c> reports, without its parameterized or repeated suffix.</summary>
    public static string BaseMethodNameOf(string displayName)
    {
        ArgumentNullException.ThrowIfNull(displayName);
        string name = displayName.Trim();
        int bracket = name.IndexOf('[');
        if (bracket > 0)
        {
            name = name[..bracket].TrimEnd();
        }
        int paren = name.IndexOf('(');
        if (paren > 0)
        {
            name = name[..paren].TrimEnd();
        }
        return name.Length > 0 ? name : displayName;
    }

    private static JunitCase ReadCase(XElement test, string? module)
    {
        XElement? result = test.Elements().FirstOrDefault(e => e.Name.LocalName is "failure" or "error" or "skipped");
        TestOutcome outcome = result?.Name.LocalName switch
        {
            null => TestOutcome.Passed,
            "skipped" => TestOutcome.Skipped,
            _ => TestOutcome.Failed
        };
        string? detail = result == null ? null : string.Join("\n", new[] { (string?)result.Attribute("message"), result.Value }
            .Where(s => !string.IsNullOrWhiteSpace(s)));
        string? file = (string?)test.Attribute("file");
        int? line = int.TryParse((string?)test.Attribute("line"), out int parsedLine) ? parsedLine : null;
        if (line is null && detail is not null)
        {
            Match location = Regex.Match(detail, @"(?<file>[\w.$/\\-]+\.(?:java|kt)):(?<line>\d+)");
            if (location.Success)
            {
                file ??= location.Groups["file"].Value;
                if (int.TryParse(location.Groups["line"].Value, out int detailLine))
                {
                    line = detailLine;
                }
            }
        }
        string displayName = (string?)test.Attribute("name") ?? throw new InvalidDataException("Test case has no name.");
        TimeSpan? duration = double.TryParse((string?)test.Attribute("time"), NumberStyles.Float, CultureInfo.InvariantCulture, out double seconds)
            && seconds >= 0
            ? TimeSpan.FromSeconds(seconds)
            : null;
        (string? expected, string? actual) = ExpectedActual(detail);
        return new JunitCase(
            ReportSuffixPattern().Replace((string?)test.Attribute("classname") ?? string.Empty, string.Empty),
            displayName,
            outcome,
            detail,
            file,
            line,
            BaseMethodNameOf(displayName),
            duration,
            expected,
            actual,
            string.IsNullOrWhiteSpace(module) ? null : module);
    }

    /// <summary>The expected and actual values an assertion failure's message carries, in either of the forms JUnit
    /// writes them (<c>expected: &lt;…&gt; but was: &lt;…&gt;</c> and <c>expected:&lt;…&gt; but was:&lt;…&gt;</c>); either,
    /// both, null when the message carries neither.</summary>
    internal static (string? Expected, string? Actual) ExpectedActual(string? detail)
    {
        if (string.IsNullOrWhiteSpace(detail))
        {
            return (null, null);
        }
        Match angled = ExpectedActualPattern().Match(detail);
        if (angled.Success)
        {
            return (angled.Groups["expected"].Value, angled.Groups["actual"].Value);
        }
        Match plain = ExpectedActualPlainPattern().Match(detail);
        return plain.Success ? (plain.Groups["expected"].Value.Trim(), plain.Groups["actual"].Value.Trim()) : (null, null);
    }

    /// <summary>Maven's surefire appends the invocation's report suffix to a testcase's classname in its reports
    /// (<c>example.AppTest(wayfarer-…)</c>); the class itself is the name before it.</summary>
    [GeneratedRegex(@"\s*\(wayfarer-[0-9a-fA-F]+\)$")]
    private static partial Regex ReportSuffixPattern();

    [GeneratedRegex(@"expected:\s*<(?<expected>.*?)>\s*but was:\s*<(?<actual>.*?)>", RegexOptions.Singleline)]
    private static partial Regex ExpectedActualPattern();

    [GeneratedRegex(@"expected:\s*(?<expected>.*?)\s+but was:\s*(?<actual>.*?)(?:\r?\n|$)", RegexOptions.Singleline)]
    private static partial Regex ExpectedActualPlainPattern();
}
