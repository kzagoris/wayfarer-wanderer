using System.Text.RegularExpressions;

namespace WayfarerWanderer.Jvm;

/// <summary>Reads exact task paths from Gradle's plain-text tasks --all report.</summary>
public static partial class GradleTaskDiscovery
{
    public static IReadOnlyList<string> Parse(IReadOnlyList<string> lines)
    {
        SortedSet<string> tasks = new(StringComparer.Ordinal);
        bool inTasks = false;
        for (int i = 0; i < lines.Count; i++)
        {
            string line = lines[i].Trim();
            if (i + 1 < lines.Count && lines[i + 1].Trim() is { Length: > 2 } underline && underline.All(c => c == '-'))
            {
                inTasks = line.EndsWith(" tasks", StringComparison.OrdinalIgnoreCase);
                i++;
                continue;
            }

            if (line.Length == 0)
            {
                inTasks = false;
            }
            else if (inTasks && TaskLine().Match(line) is { Success: true } match)
            {
                tasks.Add(":" + match.Groups["path"].Value.TrimStart(':'));
            }
        }
        return [.. tasks];
    }

    [GeneratedRegex(@"^(?<path>:?[^\s:]+(?::[^\s:]+)*)(?: - .*)?$", RegexOptions.CultureInvariant)]
    private static partial Regex TaskLine();
}
