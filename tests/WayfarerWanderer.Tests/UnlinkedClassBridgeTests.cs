using System.Text;
using System.Text.Json;
using Passenger.Core;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>With nothing linked Java is given other languages' classes as at 4fb74d1c, whose own code wrote the value here: the same compiles, folders and models, over first use, a second
/// one, a save, a forced one and a failure. The wrapper is a script that says what it was asked.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed class UnlinkedClassBridgeTests
{
    // One model fewer than the base from the second line on: the same classes on the same disk are not given to a server that has them.
    private const string Base = """
        first: calls=[--global-toolchains <toolchains> -pl core -am compile --fail-at-end] models=1 kept=1 given=<cache>/kotlin-classes/1/0 said=
        again: calls=[] models=1 kept=1 given=<cache>/kotlin-classes/1/0 said=
        saved: calls=[--global-toolchains <toolchains> -pl core -am compile --fail-at-end] models=2 kept=2 given=<cache>/kotlin-classes/2/0 said=
        forced: calls=[--global-toolchains <toolchains> -pl core -am compile --fail-at-end] models=3 kept=3 given=<cache>/kotlin-classes/3/0 said=
        failed: calls=[--global-toolchains <toolchains> -pl core -am compile --fail-at-end] models=4 kept=4 given=<cache>/kotlin-classes/4/0 said=Some classes of Kotlin, AspectJ, Groovy or Scala that Java uses may be missing or old; the wrapper build failed.
        next session: calls=[--global-toolchains <toolchains> -pl core -am compile --fail-at-end] models=5 kept=5 given=<cache>/kotlin-classes/5/0 said=

        """;

    [Fact(SkipUnless = nameof(IsWindows), Skip = "The wrapper is a Windows script.")]
    public async Task WithNothingLinkedTheClassesAreCompiledAndGivenAsTheyWere()
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        string root = PathNames.Canonical(TestFolders.Create("unlinked-classes-")), cache = TestFolders.Create("unlinked-classes-cache-"), state = TestFolders.Create("unlinked-classes-state-");
        WorkspaceTrust.Trust(root);
        try
        {
            string core = Path.Combine(root, "core"), source = Path.Combine(core, "src", "main", "kotlin", "Both.kt"), calls = Path.Combine(root, "calls.txt");
            Directory.CreateDirectory(Path.GetDirectoryName(source)!);
            Directory.CreateDirectory(Path.Combine(core, "target", "classes"));
            File.WriteAllText(source, "class Both\n");
            File.WriteAllText(Path.Combine(root, "pom.xml"), "<project/>");
            File.WriteAllText(Path.Combine(root, "Both.bin"), "Lkotlin/Metadata;");
            File.WriteAllText(Path.Combine(root, "mvnw.cmd"), "@echo off\r\necho %*>>\"%~dp0calls.txt\"\r\ncopy /y \"%~dp0Both.bin\" \"%~dp0core\\target\\classes\\Both.class\" >nul\r\nif exist \"%~dp0fail\" exit /b 1\r\nexit /b 0\r\n");
            JvmToolchain jdk = new(JdkEnvironment.Current.FindTooling().Home, 21, null);
            JvmModuleKey key = TestKeys.Module("core");
            JvmSourceRoot kotlin = new(Path.GetDirectoryName(source)!, JvmSourceKind.MainKotlin), java = new(Path.Combine(core, "src", "main", "java"), JvmSourceKind.MainJava);
            Directory.CreateDirectory(java.Path);
            JvmSourceSet set = new("core:main", "main", false, [java, kotlin], [Path.Combine(core, "target", "classes")], [], []) { Key = new(key, "main") };
            JvmModule module = new("core", "core", core, [java, kotlin], new JvmClasspath([], [], []), jdk, jdk, jdk, [], []) { Key = key, SourceSets = [set] };
            WorkspaceSnapshot snapshot = new(1, root, JvmBuildSystem.Maven, Path.Combine(root, "pom.xml"), jdk, [module]);

            int models = 0;
            string given = "";
            InMemoryLanguageTransport transport = new()
            {
                Responder = (method, message, _) =>
                {
                    if (method != "workspace/executeCommand" || message.GetProperty("params").GetProperty("command").GetString() != "wayfarer.applyWorkspaceModel") return Task.FromResult<JsonElement?>(null);
                    using JsonDocument model = JsonDocument.Parse(File.ReadAllText(message.GetProperty("params").GetProperty("arguments")[0].GetString()!));
                    models++;
                    given = string.Join(' ', Strings(model.RootElement).Where(text => text.Contains("kotlin-classes", StringComparison.Ordinal)).Distinct()).Replace(cache, "<cache>", StringComparison.OrdinalIgnoreCase).Replace('\\', '/');
                    return Task.FromResult<JsonElement?>(JsonSerializer.SerializeToElement(new JavaModelApplied(model.RootElement.GetProperty("revision").GetInt64(), "25", 0, 0, 0, 1,
                        [.. model.RootElement.GetProperty("projects").EnumerateArray().Select(project => new JavaProjectState(project.GetProperty("name").GetString()!, null, null, 1, 0, [], false))]), JsonSerializerOptions.Web));
                },
            };
            await using JvmLanguageClient client = JvmLanguageClient.Attach(transport, "java", root, snapshot, state: state);
            StringBuilder told = new();
            async Task<int> SayAsync(JvmLanguageSession session, string what, bool force, bool isReload = false, WorkspaceSnapshot? of = null)
            {
                File.Delete(calls);
                string said = "";
                session.RefreshLanguageClasses(of ?? snapshot, client, force, cancel, error => said = error.Message.Split('\n')[0].Trim(), isReload);
                await session.KotlinRefresh;
                string[] asked = File.Exists(calls) ? File.ReadAllLines(calls) : [];
                int kept = Directory.EnumerateDirectories(Path.Combine(cache, "kotlin-classes")).Max(folder => int.Parse(Path.GetFileName(folder), System.Globalization.CultureInfo.InvariantCulture));
                Assert.Single(Directory.EnumerateDirectories(Path.Combine(cache, "kotlin-classes")));
                told.Append(what).Append(": calls=[").AppendJoin(" | ", asked.Select(line => System.Text.RegularExpressions.Regex.Replace(line.Trim(), "(?<=--global-toolchains )\"?[^\"]*?toolchains\\.xml\"?", "<toolchains>"))).Append("] models=").Append(models).Append(" kept=").Append(kept).Append(" given=").Append(given).Append(" said=").Append(said).Append('\n');
                return asked.Length;
            }
            JvmLanguageSession Open() => new(root, "", cache, (_, _) => Task.FromResult(client), _ => null, _ => null);
            await using (JvmLanguageSession session = Open())
            {
                await SayAsync(session, "first", force: false);
                await SayAsync(session, "again", force: false);
                File.WriteAllText(source, "class Both { }\n");
                await SayAsync(session, "saved", force: false);
                await SayAsync(session, "forced", force: true);
                File.WriteAllText(Path.Combine(root, "fail"), "");
                await SayAsync(session, "failed", force: true);
                File.Delete(Path.Combine(root, "fail"));
            }
            await using (JvmLanguageSession session = Open()) await SayAsync(session, "next session", force: true);
            if (Environment.GetEnvironmentVariable("WAYFARER_CLASSES_DUMP") is { Length: > 0 } dump) File.WriteAllText(dump, told.ToString());
            Assert.Equal(Base.ReplaceLineEndings("\n"), told.ToString());

            // A reload compiles as at the base, but where the model, the sources and the build files are those of the last compile, which made what it was to.
            await using (JvmLanguageSession session = Open())
            {
                Task<int> ReloadAsync(WorkspaceSnapshot? of = null) => SayAsync(session, "reload", force: true, isReload: true, of);
                Assert.Equal(1, await ReloadAsync());
                int had = models;
                Assert.Equal((0, had), (await ReloadAsync(), models));
                Assert.Equal(1, await SayAsync(session, "forced", force: true));
                Assert.Equal(0, await ReloadAsync());
                WorkspaceSnapshot another = snapshot with { };
                Assert.Equal(1, await ReloadAsync(another));
                Assert.Equal(0, await ReloadAsync(another));
                File.WriteAllText(source, "class Both { val more = 1 }\n");
                Assert.Equal(1, await ReloadAsync(another));
                Assert.Equal(0, await ReloadAsync(another));
                // One that failed left nothing to go by.
                File.WriteAllText(Path.Combine(root, "fail"), "");
                Assert.Equal(1, await SayAsync(session, "failed", force: true, of: another));
                Assert.Equal(1, await ReloadAsync(another));
                File.Delete(Path.Combine(root, "fail"));
                Assert.Equal(1, await ReloadAsync(another));
                Assert.Equal(0, await ReloadAsync(another));
            }
        }
        finally
        {
            WorkspaceTrust.TakeBack(root);
            foreach (string folder in new[] { root, cache, state }) TestFolders.Delete(folder);
        }
    }

    public static bool IsWindows => OperatingSystem.IsWindows();

    private static IEnumerable<string> Strings(JsonElement of) => of.ValueKind switch
    {
        JsonValueKind.String => [of.GetString()!],
        JsonValueKind.Array => of.EnumerateArray().SelectMany(Strings),
        JsonValueKind.Object => of.EnumerateObject().SelectMany(property => Strings(property.Value)),
        _ => [],
    };
}
