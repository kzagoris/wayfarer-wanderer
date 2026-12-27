using Passenger.Core;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>What was made of a build at a known revision, kept in <c>fixtures/jvm/&lt;kind&gt;</c> in lines that name no machine, and compared with what is made of it
/// now. What a test gets is written to <c>artifacts/test-results/&lt;kind&gt;</c> each time, in the very form of a pin.</summary>
internal static class JvmPins
{
    /// <summary>Fails at the first line that is not as it is kept, or where nothing is kept.</summary>
    public static void Same(string kind, string name, string root, IEnumerable<string> lines)
    {
        string maven = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".m2", "repository");
        string[] now = [.. lines.Select(line => ProductionView.Clean(line.Replace(maven, "<maven>", PathNames.Comparison), root))];
        string file = name.Replace('/', '-') + ".txt";
        File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(Repo.Root, "artifacts", "test-results", kind)).FullName, file), string.Join('\n', now) + "\n");
        string pin = Repo.At("tests/fixtures/jvm", kind, file);
        string[] kept = File.ReadAllLines(pin);
        Assert.NotEmpty(kept);
        EffectiveContexts.Same(kept, now);
    }
}
