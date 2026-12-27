using System.Globalization;
using System.Text.RegularExpressions;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>The fixture gradle-layouts, whose app asks for Java 22 and whose core for Java 8. Gradle resolves what uses a project only where that project's JDK is, so what its import holds goes by
/// the machine: whole, and as the fixture's expected-model.json says; or without what the missing JDKs keep back, and the import says which they are. A copy that asks for a JDK that is here is whole everywhere.</summary>
internal static class GradleLayouts
{
    public const string Fixture = "gradle-layouts";

    /// <summary>The pin of an import that lacks what Java 8 keeps back, and nothing else.</summary>
    public const string WithoutJava8 = Fixture + "-without-java-8";

    /// <summary>The pin of the copy that asks for a JDK that is here.</summary>
    public const string Whole = Fixture + "-whole";

    /// <summary>A copy of the fixture, and of what is expected of it, that asks for the JDK Wayfarer runs the build with.</summary>
    public static (string Root, int Java) CopyForAJdkThatIsHere()
    {
        string root = WorkspaceImportTests.Copy(Fixture);
        int java = JdkEnvironment.Current.FindTooling().Feature;
        void Ask(string file, string pattern, int times)
        {
            string path = Path.Combine(root, file), text = File.ReadAllText(path);
            Assert.Equal(times, Regex.Count(text, pattern));
            File.WriteAllText(path, Regex.Replace(text, pattern, java.ToString(CultureInfo.InvariantCulture)));
        }
        Ask("app/build.gradle.kts", @"(?<=JavaLanguageVersion\.of\()\d+", 1);
        Ask("core/build.gradle", @"(?<=JavaLanguageVersion\.of\()\d+", 1);
        Ask("expected-model.json", "(?<=\"(compile|runtime)Jdk\": )\\d+", 4);
        return (root, java);
    }

    /// <summary>Fails unless the import has all that is expected of it.</summary>
    public static void IsWhole(string root, WorkspaceSnapshot snapshot)
    {
        ExpectedModel.Compare(Path.Combine(root, "expected-model.json"), root, snapshot);
        Assert.All(snapshot.Modules, module => Assert.Null(module.Problem));
        Assert.All(snapshot.Modules.SelectMany(module => module.SourceSets), set => Assert.Empty(set.Unresolved));
    }

    /// <summary>Whether this import of the fixture is the one that <see cref="WithoutJava8"/> is kept of. One that has both JDKs is shown to be whole; one that lacks a JDK is shown to say which.</summary>
    public static bool LacksJava8Alone(string root, WorkspaceSnapshot snapshot)
    {
        (string Module, int Java)[] asked = [("app", 22), ("core", 8)];
        int[] missing = [.. asked.Where(one => !Directory.Exists(snapshot.Modules.Single(module => module.Id == one.Module).CompileToolchain.Home)).Select(one => one.Java)];
        if (missing.Length == 0)
        {
            IsWhole(root, snapshot);
            return false;
        }
        foreach ((string name, int java) in asked.Where(one => missing.Contains(one.Java)))
        {
            JvmModule module = snapshot.Modules.Single(one => one.Id == name);
            Assert.True(module.CompileToolchain.Missing);
            Assert.Equal(java, module.CompileToolchain.Requirement?.Feature);
            Assert.StartsWith($"no JDK {java} for :{name}: ", module.Problem, StringComparison.Ordinal);
        }
        if (missing.Contains(8)) Assert.Contains("Could not resolve project ':core'", snapshot.Modules.Single(module => module.Id == "app").Problem, StringComparison.Ordinal);
        return missing is [8];
    }
}
