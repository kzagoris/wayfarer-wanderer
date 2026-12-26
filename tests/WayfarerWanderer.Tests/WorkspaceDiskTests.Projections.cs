using System.Text.Json;
using Passenger.Core;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

// The look has whatever the servers' projects are made of: each path a projection asks the disk for, or names, is taken away or made, and the look is another.
public sealed partial class WorkspaceDiskTests
{
    [Fact]
    public void FoldersCountAsFilesDo()
    {
        foreach (string name in new[] { "a", "b", "c", "d/e" }) Directory.CreateDirectory(Path.Combine(root, name));
        Assert.Equal((0, null), (Look(6).Files, Look(6).Doubt));
        Assert.NotNull(Look(5).Doubt);
    }

    private string Folder(string path) => Directory.CreateDirectory(Path.Combine(root, path)).FullName;

    /// <summary>A plain module of Java and Kotlin with resources, a plugin and a JDK of Kotlin's own, and an Android one whose sets are its platforms' alone.</summary>
    private WorkspaceSnapshot Everything()
    {
        string Jar(string name) => Write(name, "jar");
        foreach (string jdk in new[] { "jdk", "kotlin-jdk", "platform-jdk" }) Write(jdk + "/release", "JAVA_VERSION=\"21\"\n");
        JvmToolchain java = new(Path.Combine(root, "jdk"), 21, null);
        JvmModuleKey plain = TestKeys.Module("plain"), phone = TestKeys.Module("phone");
        JvmSourceSetKey main = new(plain, "main"), common = new(phone, "commonMain"), android = new(phone, "androidMain");
        Write("plain/java/p/Of.java", "package p;\n\nclass Of { }\n");
        Write("plain/kotlin/Both.kt");
        Write("phone/common/Common.kt");
        Write("phone/android/Phone.kt");
        JvmSourceSet set = new("plain:main", "main", false, [new(Path.Combine(root, "plain", "java"), JvmSourceKind.MainJava), new(Path.Combine(root, "plain", "kotlin"), JvmSourceKind.MainKotlin),
            new(Folder("plain/resources"), JvmSourceKind.MainResources), new(Path.Combine(root, "plain", "later"), JvmSourceKind.MainResources)],
            [Folder("plain/out")], [new(Jar("lib/one.jar"), "g:one:1", null)], []) { Key = main, Jdk = java, Compiler = new() { Release = 21 } };
        JvmCompilation kotlin = new(new(plain, "compileKotlin"), "kotlin", "jvm", false, [main])
        {
            Kotlin = new() { PluginVersion = "2.4.20", JvmTarget = "17", JdkHome = Path.Combine(root, "kotlin-jdk"), PluginClasspath = [Jar("lib/plugin.jar")] },
        };
        JvmCompilationKey compiles = new(phone, "compileDebugKotlinAndroid") { Target = "android", Variant = "debug" };
        JvmPlatforms platforms = new([new("android", "androidJvm")],
            [
                new("commonMain", "commonMain", false, [new(Path.Combine(root, "phone", "common"), JvmSourceKind.MainKotlin)], [], [new(Jar("lib/common.jar"), "g:common:1", null)], [])
                    { Key = common, Kotlin = new() { Settings = new() { PluginVersion = "2.4.20", PluginClasspath = [Jar("lib/common-plugin.jar")] } } },
                new("androidMain", "androidMain", false, [new(Path.Combine(root, "phone", "android"), JvmSourceKind.MainKotlin), new(Path.Combine(root, "phone", "res"), JvmSourceKind.MainResources)], [Folder("phone/out")],
                    [new(Jar("lib/phone.jar"), "g:phone:1", null)], []) { Key = android, Kotlin = new() { DependsOn = [common], Owners = [compiles] } },
            ],
            [new(compiles, "kotlin", "android", false, [android, common]) { Kotlin = new() { PluginVersion = "2.4.20", JdkHome = Path.Combine(root, "platform-jdk"), PluginClasspath = [Jar("lib/phone-plugin.jar")] } }])
            { Android = new(["debug"]) { Selected = "debug", BootClasspath = [Jar("sdk/android.jar")] } };
        JvmModule Module(string name, JvmModuleKey key) => new(name, name, Path.Combine(root, name), [], new JvmClasspath([], [], []), java, java, java, [], []) { Key = key };
        return new(1, root, JvmBuildSystem.Gradle, Path.Combine(root, "settings.gradle"), java,
            [Module("plain", plain) with { SourceSets = [set], Compilations = [kotlin] }, Module("phone", phone) with { Platforms = platforms }]);
    }

    [Theory]
    [InlineData("kotlin")]
    [InlineData("java")]
    public void WhatAProjectionIsMadeOfIsLookedAt(string language)
    {
        WorkspaceSnapshot snapshot = Everything();
        // By path, whether it would be a folder.
        SortedDictionary<string, bool> asked = new(StringComparer.OrdinalIgnoreCase);
        string[] named;
        if (language == "kotlin")
        {
            KotlinDisk real = KotlinDisk.Real;
            T Asked<T>(string path, bool isFolder, T answer)
            {
                asked[Path.GetFullPath(path)] = isFolder;
                return answer;
            }
            KotlinDisk disk = new(path => Asked(path, true, real.HasFolder(path)), path => asked.TryGetValue(path, out bool isFolder) ? real.HasFile(path) : Asked(path, isFolder, real.HasFile(path)),
                path => Asked(Path.ChangeExtension(path, null) + "-sources.jar", false, real.SourcesOf(path))) { FeatureOf = home => Asked(Path.Combine(home, "release"), false, real.FeatureOf(home)) };
            KotlinProjection made = KotlinWorkspaceModels.Of(snapshot.Queries, disk, TestContext.Current.CancellationToken);
            Assert.NotNull(made.Workspace);
            named = ["plain/kotlin", "plain/resources", "plain/later", "phone/common", "phone/android", "phone/res", "kotlin-jdk", "platform-jdk", "lib/one.jar", "lib/common.jar", "lib/phone.jar", "sdk/android.jar", "sdk/android-sources.jar"];
            Assert.Empty(named.Select(path => Path.GetFullPath(Path.Combine(root, path))).Except(asked.Keys, StringComparer.OrdinalIgnoreCase));
            // Told to the server, which reads them itself.
            foreach (string plugin in new[] { "plugin", "common-plugin", "phone-plugin" }) asked[Path.GetFullPath(Path.Combine(root, "lib", plugin + ".jar"))] = false;
        }
        else
        {
            foreach (string text in Strings(JsonSerializer.SerializeToElement(JdtWorkspaceModels.Of(snapshot.Queries).Projects, JsonSerializerOptions.Web)))
                if (Path.IsPathFullyQualified(text) && Path.Exists(text)) asked[Path.GetFullPath(text)] = Directory.Exists(text);
            named = ["plain/java", "lib/one.jar"];
            Assert.Empty(named.Select(path => Path.GetFullPath(Path.Combine(root, path))).Except(asked.Keys, StringComparer.OrdinalIgnoreCase));
        }

        WorkspaceDisk Now(bool? forKotlin = null) => WorkspaceDisk.Read([snapshot], null, TestContext.Current.CancellationToken, forKotlin: forKotlin ?? language == "kotlin");
        WorkspaceDisk had = Now();
        Assert.Null(had.Doubt);
        List<string> unseen = [];
        foreach ((string path, bool isFolder) in asked)
        {
            if (!PathNames.IsUnder(path, root)) continue;
            string aside = path + ".aside";
            bool isThere = Path.Exists(path);
            if (isThere) Directory.Move(path, aside);
            else if (isFolder) Directory.CreateDirectory(path);
            else File.WriteAllText(path, "");
            if (had.IsSame(Now())) unseen.Add((isThere ? "gone: " : "came: ") + Path.GetRelativePath(root, path));
            if (isThere) Directory.Move(aside, path);
            else if (isFolder) Directory.Delete(path);
            else File.Delete(path);
            Assert.True(had.IsSame(Now()), path);
        }
        Assert.Equal([], unseen);
        // What only a platform's set has is nothing to Java.
        File.WriteAllText(Path.Combine(root, "phone", "common", "More.kt"), "");
        Assert.Equal(language == "java", had.IsSame(Now()));
    }

    private static IEnumerable<string> Strings(JsonElement of) => of.ValueKind switch
    {
        JsonValueKind.String => [of.GetString()!],
        JsonValueKind.Array => of.EnumerateArray().SelectMany(Strings),
        JsonValueKind.Object => of.EnumerateObject().SelectMany(property => Strings(property.Value)),
        _ => [],
    };
}
