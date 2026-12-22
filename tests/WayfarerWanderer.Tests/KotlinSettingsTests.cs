using System.Text.Json;
using System.Text.Json.Nodes;
using Passenger.Core;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>What a host's answer says of a Kotlin compile, read into one of four things for each setting, and its arguments as the
/// compiler reads them: the expected results are those of the parsers of Kotlin 2.2.20 and 2.4.21, given the same lists.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed class KotlinSettingsTests
{
    private const string AllOpen = "org.jetbrains.kotlin.allopen";

    private static readonly string Work = Path.GetFullPath("kotlined");
    private static readonly HostJvm Java = new("/jdk", "24", 24, null);

    public static TheoryData<JvmKotlinOption> Options => [.. Enum.GetValues<JvmKotlinOption>()];

    private static string Name(JvmKotlinOption option) => JsonNamingPolicy.CamelCase.ConvertName(option.ToString());

    private static object? Value(JvmKotlinSettings settings, JvmKotlinOption option) => typeof(JvmKotlinSettings).GetProperty(option.ToString())!.GetValue(settings);

    /// <summary>What the host writes with one option so, and where it says that is from.</summary>
    private static HostKotlinCompiler Said(JvmKotlinOption option, JsonNode? value, string? origin) => new JsonObject
    {
        ["origin"] = "declared", [Name(option)] = value, ["origins"] = origin is null ? null : new JsonObject { [Name(option)] = origin },
    }.Deserialize<HostKotlinCompiler>(HostProtocol.Json)!;

    private static HostKotlinFriend[] Files(params string[] paths) => [.. paths.Select(path => new HostKotlinFriend(path))];

    private static JvmKotlinSettings Read(HostKotlinCompiler said, JvmBuildSystem system = JvmBuildSystem.Gradle) => JvmKotlinSettings.From(said, system, null, out _);

    /// <summary>Not set, set to nothing, not to be had in this plugin and not read are told apart for every option, and none is another.</summary>
    [Theory]
    [MemberData(nameof(Options))]
    public void EachOptionIsOneOfFourThings(JvmKotlinOption option)
    {
        JvmKotlinSettings absent = Read(Said(option, null, null)), unsupported = Read(Said(option, null, "unsupported")), unread = Read(Said(option, null, "unknown"));
        Assert.All([absent, unsupported, unread], settings => Assert.Null(Value(settings, option)));
        Assert.Null(absent.SourceOf(option));
        Assert.Equal(new JvmOptionSource(JvmOptionOrigin.Unsupported), unsupported.SourceOf(option));
        Assert.Equal(new JvmOptionSource(JvmOptionOrigin.Unknown), unread.SourceOf(option));

        Type type = typeof(HostKotlinCompiler).GetProperty(option.ToString())!.PropertyType;
        bool isList = type != typeof(string) && type != typeof(bool?);
        JsonNode empty = isList ? new JsonArray() : type == typeof(string) ? "" : false;
        JsonNode set = !isList ? type == typeof(string) ? "1.8" : true
            : option == JvmKotlinOption.PluginOptions ? new JsonArray(Plugin("b"), Plugin("a"), Plugin("b")) : option == JvmKotlinOption.Friends ? new JsonArray(File("b"), File("a"), File("b")) : new JsonArray("b", "a", "b");
        JvmKotlinSettings nothing = Read(Said(option, empty, null)), something = Read(Said(option, set, "inferred"));
        Assert.Equal((JvmOptionOrigin.Declared, JvmOptionOrigin.Inferred), (nothing.SourceOf(option)!.Origin, something.SourceOf(option)!.Origin));
        // The words as written, the lists in order with what is repeated.
        if (isList) Assert.Equal((0, "b a b"), (((System.Collections.IEnumerable)Value(nothing, option)!).Cast<object>().Count(), string.Join(" ", ((System.Collections.IEnumerable)Value(something, option)!)
            .Cast<object>().Select(one => one switch { JvmKotlinFriend friend => friend.Path, JvmKotlinPluginOption told => told.Value, _ => one }))));
        else Assert.Equal((empty.ToString(), set.ToString()), (Value(nothing, option)!.ToString()!.ToLowerInvariant(), Value(something, option)!.ToString()!.ToLowerInvariant()));
        static JsonObject File(string path) => new() { ["path"] = path };
        static JsonObject Plugin(string value) => new() { ["plugin"] = "x", ["key"] = "k", ["value"] = value };
    }

    [Theory]
    [InlineData("-language-version 2.1", JvmKotlinOption.LanguageVersion, "2.1", "languageVersion set")]
    [InlineData("-api-version=2.1", JvmKotlinOption.ApiVersion, "2.1", "apiVersion set")]
    [InlineData("-jvm-target=11 -jvm-target 21", JvmKotlinOption.JvmTarget, "21", "jvmTarget set")]
    [InlineData("-module-name n", JvmKotlinOption.ModuleName, "n", "moduleName set")]
    [InlineData("-jdk-home /j", JvmKotlinOption.JdkHome, "/j", "jdkHome set")]
    [InlineData("-Xjdk-release=11", JvmKotlinOption.JdkRelease, "11", "jdkRelease set")]
    [InlineData("-jvm-target=", JvmKotlinOption.JvmTarget, "", "jvmTarget set")]
    [InlineData("-jvm-target set", JvmKotlinOption.JvmTarget, "set", null)]
    [InlineData("-jvm-default=enable -Xjvm-default=all", JvmKotlinOption.JvmDefault, "enable", "-Xjvm-default=all")]
    [InlineData("-Xjvm-default=all", JvmKotlinOption.JvmDefault, "set", "-Xjvm-default=all")]
    [InlineData("-no-jdk", JvmKotlinOption.NoJdk, "True", "noJdk false")]
    [InlineData("-no-stdlib", JvmKotlinOption.NoStdlib, "True", "noStdlib false")]
    [InlineData("-no-reflect", JvmKotlinOption.NoReflect, "True", "noReflect false")]
    [InlineData("-java-parameters", JvmKotlinOption.JavaParameters, "True", "javaParameters false")]
    [InlineData("-java-parameters -java-parameters=false", JvmKotlinOption.JavaParameters, "False", null)]
    [InlineData("-progressive", JvmKotlinOption.Progressive, "True", "progressive false")]
    [InlineData("-Werror", JvmKotlinOption.AllWarningsAsErrors, "True", "allWarningsAsErrors false")]
    public void AnArgumentWinsOverTheSettingBesideIt(string arguments, JvmKotlinOption option, string expected, string? over)
    {
        bool isFlag = typeof(HostKotlinCompiler).GetProperty(option.ToString())!.PropertyType == typeof(bool?);
        JvmKotlinSettings settings = Read(Said(option, isFlag ? false : "set", "effective") with { Arguments = arguments.Split(' ') });
        Assert.Equal(expected, Value(settings, option)!.ToString());
        Assert.Equal(over, settings.SourceOf(option)!.Overrides);
        Assert.Empty(settings.OtherArguments);
        // Where the plugin has no such setting, or it could not be read, the argument says it all the same.
        if (expected == "set" && over is not null) return;
        foreach (string origin in new[] { "unsupported", "unknown" })
            Assert.Equal((expected, new JvmOptionSource(JvmOptionOrigin.Declared)), (Value(Read(Said(option, null, origin) with { Arguments = ["-jvm-default=enable", .. arguments.Split(' ')] }), option)!.ToString(),
                Read(Said(option, null, origin) with { Arguments = arguments.Split(' ') }).SourceOf(option)! with { Overrides = null }));
    }

    /// <summary>A list that a setting and arguments both give is both, in the order the build's plugin gives the compiler them; an unread
    /// setting is not known for what an argument adds to it.</summary>
    [Fact]
    public void AListIsWhatBothGive()
    {
        string[] arguments = ["-opt-in", "c.C", "-Xplugin=q.jar,p.jar", "-Xfoo", "-opt-in=a.A,b.B", "-P", "plugin:x:k=w=1:2,plugin:y:z=", "-Xfriend-paths=g", "a.kt"];
        HostKotlinCompiler said = new(PluginVersion: "2.4.21", Arguments: arguments, OptIn: ["a.A"], PluginClasspath: ["p.jar"], PluginOptions: [new("x", "k", "v")], Friends: Files("f"), Origin: "declared");
        static string Told(JvmKotlinSettings settings) => string.Join(" | ", string.Join(" ", settings.OptIn ?? ["-"]), string.Join(" ", settings.PluginClasspath ?? ["-"]),
            string.Join(" ", settings.PluginOptions?.Select(option => $"{option.Plugin}:{option.Key}={option.Value}") ?? ["-"]), string.Join(" ", settings.Friends?.Select(friend => friend.Path) ?? ["-"]));
        JvmKotlinSettings gradle = Read(said), maven = Read(said with { OptIn = null, Origins = new Dictionary<string, string> { ["optIn"] = "unsupported" } }, JvmBuildSystem.Maven);
        Assert.Equal("a.A c.C a.A b.B | p.jar q.jar p.jar | x:k=v x:k=w=1:2 y:z= | f g", Told(gradle));
        Assert.Equal(Told(gradle), Told(Read(said, JvmBuildSystem.Idea)));
        Assert.Equal("c.C a.A b.B | q.jar p.jar | x:k=w=1:2 y:z= x:k=v | g", Told(maven));
        Assert.Equal(new JvmOptionSource(JvmOptionOrigin.Declared, "friends f"), maven.SourceOf(JvmKotlinOption.Friends));
        Assert.Equal(arguments, gradle.Arguments!);
        Assert.Equal(["-Xfoo", "a.kt"], gradle.OtherArguments);

        JvmKotlinSettings unread = Read(said with { OptIn = null, Friends = null, Origins = new Dictionary<string, string> { ["optIn"] = "unknown", ["friends"] = "unknown" } });
        Assert.Equal("- | p.jar q.jar p.jar | x:k=v x:k=w=1:2 y:z= | -", Told(unread));
        Assert.Equal(JvmOptionOrigin.Unknown, unread.SourceOf(JvmKotlinOption.Friends)!.Origin);

        // What is not as the compiler takes it is no setting, and what follows -- is sources.
        JvmKotlinSettings odd = Read(new(Arguments: ["-P", "x=1", "-progressive=yes", "-classpath", "-no-jdk", "-Xcompiler-plugin=c.jar,d.jar=k=v,l=w", "--", "-Werror"], Origin: "declared"));
        Assert.Equal(["-P", "x=1", "-progressive=yes", "-classpath", "-no-jdk", "--", "-Werror"], odd.OtherArguments);
        Assert.Equal((null, null, null), (odd.NoJdk, odd.Progressive, odd.AllWarningsAsErrors));
        Assert.Equal("- | c.jar d.jar | :k=v :l=w | -", Told(odd));
        Assert.Equal("- | c.jar | - | -", Told(Read(new(Arguments: ["-Xcompiler-plugin", "c.jar"], Origin: "declared"))));
    }

    /// <summary>A Maven argument adds to the friends its plugin gives up to Kotlin 2.2.20, takes their place from 2.4 on, and in between is not known to do either.</summary>
    [Fact]
    public void WhatAMavenArgumentDoesToTheFriendsIsByTheVersion()
    {
        string Friends(string? version, out string? unread) => string.Join(" ", JvmKotlinSettings.From(new(PluginVersion: version, Friends: Files("f"), Arguments: ["-Xfriend-paths=g"], Origin: "declared"),
            JvmBuildSystem.Maven, null, out unread).Friends?.Select(friend => friend.Path) ?? ["-"]);
        Assert.Equal(("f g", null), (Friends("2.2.20", out string? why), why));
        Assert.Equal(("g", null), (Friends("2.4.0", out why), why));
        Assert.Equal(("g", null), (Friends("2.5.0-RC", out why), why));
        // Neither is what a version says that is none: it is not an old one.
        foreach (string? version in new[] { "2.3.10", null, "", "next", "2.x" })
        {
            Assert.Equal("-", Friends(version, out why));
            Assert.Equal("its friends are not known, as whether an argument adds to them or takes their place in this version of its plugin is not", why);
        }
    }

    /// <summary>What one argument has of a list is counted as the list is: over what is read of any, with the build's own or without, it is
    /// not read, and says so.</summary>
    [Fact]
    public void AListOfAnArgumentIsNoLongerThanAnother()
    {
        string Many(int count, string one) => string.Join(',', Enumerable.Repeat(one, count));
        JvmKotlinSettings From(HostKotlinCompiler said, out string? why) => JvmKotlinSettings.From(said with { Origin = "declared" }, JvmBuildSystem.Gradle, null, out why);
        Assert.Equal(JvmKotlinSettings.MostEntries, From(new(Arguments: ["-opt-in=" + Many(JvmKotlinSettings.MostEntries, "a")]), out string? unread).OptIn!.Count);
        Assert.Null(unread);
        foreach ((JvmKotlinOption option, HostKotlinCompiler said) in new (JvmKotlinOption, HostKotlinCompiler)[]
        {
            (JvmKotlinOption.OptIn, new(Arguments: ["-opt-in=" + Many(JvmKotlinSettings.MostEntries, "a"), "-opt-in=a"])),
            (JvmKotlinOption.OptIn, new(OptIn: ["b"], Arguments: ["-opt-in=" + Many(JvmKotlinSettings.MostEntries, "a")])),
            (JvmKotlinOption.OptIn, new(Arguments: ["-opt-in=" + new string(',', JvmKotlinSettings.LongestValue - 8)])),
            (JvmKotlinOption.PluginClasspath, new(Arguments: ["-Xplugin", Many(JvmKotlinSettings.MostEntries + 1, "a")])),
            (JvmKotlinOption.PluginOptions, new(Arguments: ["-P", Many(JvmKotlinSettings.MostEntries + 1, "plugin:a:b=c")])),
            (JvmKotlinOption.Friends, new(Arguments: ["-Xfriend-paths=" + Many(JvmKotlinSettings.MostEntries + 1, "a")])),
        })
        {
            JvmKotlinSettings settings = From(said, out unread);
            Assert.Equal((null, new JvmOptionSource(JvmOptionOrigin.Unknown)), (Value(settings, option), settings.SourceOf(option)));
            Assert.Equal($"its {Name(option)} has more than 2000 entries, which is not read", unread);
            Assert.Equal(said.Arguments!, settings.Arguments!);
        }
    }

    /// <summary>A friend is the set the build says it is; else the one whose classes are compiled to it, in whichever module and however the
    /// path is written; and of two modules' neither. A jar and a folder of resources are files alone, and a test set has none for being one.</summary>
    [Fact]
    public void AFriendIsTheSetWhoseClassesAreThere()
    {
        string At(params string[] path) => Path.Combine([Work, .. path]);
        HostSourceSet Set(string id, string name, params string[] outputs) => new($"{id}:{name}", name, name, name == "test", null, outputs, null);
        HostCompilation Compile(string name, string set, HostKotlinCompiler said, params string[] outputs) => new(name, "kotlin", "jvm", set == "test", [set], Outputs: outputs, Kotlin: said);
        HostCompilation Java(string output) => new("compileJava", "java", "jvm", false, ["main"], Outputs: [output], Compiler: new(Origin: "effective"));
        HostBuildTarget Module(string id, HostSourceSet[] sets, HostCompilation[] compilations, string build = ":") => new(id, build, ":" + id.Split(':')[^1], id, At(id.Replace(':', '-')), null, null, null, sets,
            null, null, null, null, null, Compilations: compilations);
        string classes = At("core", "classes"), kotlin = At("core", "kotlin"), jar = At("core.jar"), shared = At("shared"), resources = At("core", "resources"), theirs = At("tools-core", "classes");
        HostKotlinFriend[] said =
        [
            .. Files(classes, kotlin + Path.DirectorySeparatorChar, jar, resources, shared, theirs, Path.Combine("core", "classes"), Path.Combine(".", "gone", "..", "core", "kotlin"), ""),
            new(shared, new(":", ":two", "main", null)), new(shared, new(":", ":two", "gone", null)), new(classes, new(":tools", ":core", "main", null)),
        ];
        WorkspaceSnapshot snapshot = HostModel.ToSnapshot(new(1, Work, "gradle", At("settings.gradle"), null, [new(":", Work), new(":tools", At("tools"))],
            [Module("app", [Set("app", "main"), Set("app", "test")], [Compile("compileKotlin", "main", new(Friends: said, Origin: "effective")), Compile("compileTestKotlin", "test", new(Origin: "effective"))]),
             Module("core", [Set("core", "main", classes, resources)], [Java(classes), Compile("compileKotlin", "main", new(), kotlin)]),
             Module("one", [Set("one", "main", shared)], [Java(shared)]), Module("two", [Set("two", "main", shared)], [Java(shared)]),
             Module("tools:core", [Set("tools:core", "main", theirs)], [Java(theirs)], ":tools")], null, null), new("/jdk", "24", 24, null));
        IReadOnlyList<JvmKotlinFriend> friends = snapshot.Module("app")!.Compilations[0].Kotlin!.Friends!;
        Assert.Equal(said.Select(friend => friend.Path), friends.Select(friend => friend.Path));
        Assert.Equal(["core", "core", "", "", "", "tools:core", "core", "core", "", "two", "", "tools:core"],
            friends.Select(friend => string.Join(" ", friend.Sets.Select(set => snapshot.Modules.Single(module => module.Key == set.Module).Id))));
        Assert.Equal((null, null), (snapshot.Module("app")!.Compilations[1].Kotlin!.Friends, snapshot.Module("app")!.Compilations[1].Kotlin!.SourceOf(JvmKotlinOption.Friends)));
    }

    public static TheoryData<string, string> Malformed => new()
    {
        { "both", "has its jvmTarget, and says it is unknown" },
        { "no origin", "compilation compileKotlin of module app has its jvmTarget, and does not say from where" },
        { "default", "compilation compileKotlin of module app has its settings from hearsay, which is unknown here" },
        { "default none", "compilation compileKotlin of module app has its settings from unknown, which is unknown here" },
        { "nothing from", "compilation compileKotlin of module app has no jvmTarget, and says it is effective" },
        { "no such", "says where target is from, which is no option of Kotlin's" },
        { "origin", "has its jvmTarget from hearsay, which is unknown here" },
        { "no reason", "could not have its jvmTarget read, and does not say why" },
        { "null entry", "an entry of the friends of compilation compileKotlin of module app is null" },
        { "null option", "an entry of the pluginOptions of compilation compileKotlin of module app is null" },
        { "many", "the arguments of compilation compileKotlin of module app is longer than the project host writes" },
        { "long", "the moduleName of compilation compileKotlin of module app is longer than the project host writes" },
        { "in all", "the friends of compilation compileKotlin of module app is longer than the project host writes" },
    };

    /// <summary>An answer that mixes the four, or has more than the host writes, is none of its and is refused whole.</summary>
    [Theory]
    [MemberData(nameof(Malformed))]
    public void AnAnswerThatDoesNotAddUpIsRefused(string what, string said)
    {
        static Dictionary<string, string> From(string option, string origin) => new() { [option] = origin };
        HostKotlinCompiler kotlin = what switch
        {
            "both" => new(JvmTarget: "17", Origins: From("jvmTarget", "unknown")),
            "no origin" => new(JvmTarget: "17"),
            "default" => new(JvmTarget: "17", Origin: "hearsay"),
            "default none" => new(Origin: "unknown"),
            "nothing from" => new(Origins: From("jvmTarget", "effective")),
            "no such" => new(Origins: From("target", "declared")),
            "origin" => new(JvmTarget: "17", Origins: From("jvmTarget", "hearsay")),
            "no reason" => new(Origins: From("jvmTarget", "unknown")),
            "null entry" => new(Friends: [new("a"), null!], Origin: "declared"),
            "null option" => new(PluginOptions: [new("x", null!, "v")], Origin: "declared"),
            "many" => new(Arguments: [.. Enumerable.Repeat("a", JvmKotlinSettings.MostEntries + 1)], Origin: "declared"),
            "long" => new(ModuleName: new string('a', JvmKotlinSettings.LongestValue + 1), Origin: "declared"),
            _ => new(Arguments: [.. Enumerable.Repeat(new string('a', JvmKotlinSettings.LongestValue), JvmKotlinSettings.LongestLists / JvmKotlinSettings.LongestValue)], Friends: Files("a"), Origin: "declared"),
        };
        Assert.Contains(said, Assert.Throws<InvalidDataException>(() => HostModel.ToSnapshot(Answer(Work, kotlin), Java)).Message, StringComparison.Ordinal);
        Assert.Equal("app", HostModel.ToSnapshot(Answer(Work, new(Arguments: [.. Enumerable.Repeat("a", JvmKotlinSettings.MostEntries)], Origin: "declared")), Java).Modules[0].Id);
    }

    private static HostWorkspaceResult Answer(string root, HostKotlinCompiler kotlin) => new(1, root, "gradle", Path.Combine(root, "settings.gradle"), null, [new(":", root)],
        [new("app", ":", ":app", "app", Path.Combine(root, "app"), null, null, null, [new("app:main", "main", "main", false, null, null, null)], null, null, null, null, null,
            Compilations: [new("compileKotlin", "kotlin", "jvm", false, ["main"], Kotlin: kotlin)])], null, null);

    /// <summary>A folder with a cache of its own, whose model is the answer it is given, read back as the next open reads it.</summary>
    private static void WithCache(Action<string, string, Func<HostWorkspaceResult, CachedWorkspaceModel?>> use)
    {
        string root = TestFolders.Create("wayfarer-kotlin-cache-");
        WorkspaceTrust.Trust(root);
        try
        {
            string cache = Path.Combine(root, ".state", WorkspaceModelCache.FileName), settings = Path.Combine(root, "settings.gradle");
            File.WriteAllText(settings, "");
            use(root, cache, answer =>
            {
                WorkspaceModelCache.Write(cache, new(answer with { BuildInputs = [new(settings, new DateTimeOffset(File.GetLastWriteTimeUtc(settings)).ToUnixTimeMilliseconds(), 0)] }, Java, string.Empty, []));
                return WorkspaceModelCache.Read(cache, root);
            });
        }
        finally
        {
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root) ?? root);
            TestFolders.Delete(root);
        }
    }

    private static readonly Dictionary<string, string> ArgumentOf = new()
    {
        ["LanguageVersion"] = "-language-version=", ["ApiVersion"] = "-api-version=", ["JvmTarget"] = "-jvm-target=", ["ModuleName"] = "-module-name=", ["JdkHome"] = "-jdk-home=", ["JdkRelease"] = "-Xjdk-release=",
        ["NoJdk"] = "-no-jdk", ["NoStdlib"] = "-no-stdlib", ["NoReflect"] = "-no-reflect", ["JavaParameters"] = "-java-parameters", ["Progressive"] = "-progressive", ["JvmDefault"] = "-jvm-default=",
        ["AllWarningsAsErrors"] = "-Werror", ["OptIn"] = "-opt-in=", ["PluginClasspath"] = "-Xplugin=", ["Friends"] = "-Xfriend-paths=",
    };

    /// <summary>Every option in every state it can be in, an argument's among them and an argument that says nothing, comes back out of the
    /// file as it went in: what is empty is no path, and no reason to drop the model.</summary>
    [Fact]
    public void EachOptionInEachStateIsKeptAsItIs() => WithCache((root, _, kept) =>
    {
        List<HostKotlinCompiler> cases = [];
        foreach (JvmKotlinOption option in Enum.GetValues<JvmKotlinOption>())
        {
            Type type = typeof(HostKotlinCompiler).GetProperty(option.ToString())!.PropertyType;
            JsonNode[] values = type == typeof(string) ? ["", "1.8"] : type == typeof(bool?) ? [true, false]
                : option == JvmKotlinOption.PluginOptions ? [new JsonArray(), new JsonArray(new JsonObject { ["plugin"] = "", ["key"] = "k", ["value"] = "" })]
                : option == JvmKotlinOption.Friends ? [new JsonArray(), new JsonArray(new JsonObject { ["path"] = "" }, new JsonObject { ["path"] = "a", ["target"] = new JsonObject { ["build"] = ":", ["module"] = ":app", ["sourceSet"] = "main" } })]
                : [new JsonArray(), new JsonArray("", "b", "b")];
            foreach (string origin in new[] { "declared", "effective", "inferred" }) cases.AddRange(values.Select(value => Said(option, value.DeepClone(), origin)));
            cases.AddRange([Said(option, null, null), Said(option, null, "unsupported"), Said(option, null, "unknown")]);
            if (!ArgumentOf.TryGetValue(option.ToString(), out string? argument)) continue;
            foreach (HostKotlinCompiler said in new[] { Said(option, null, null), Said(option, values[^1].DeepClone(), "effective"), Said(option, null, "unsupported") })
                cases.AddRange([said with { Arguments = [argument] }, said with { Arguments = argument.EndsWith('=') ? [argument + "a"] : [argument + "=false"] }, said with { Arguments = argument.EndsWith('=') ? [argument + ",,"] : [argument] }]);
        }
        cases.Add(new(PluginOptions: [], Arguments: ["-P", "plugin:x:k=", "-Xcompiler-plugin=", "-Xcompiler-plugin=a.jar="], Origin: "declared"));
        HostWorkspaceResult answer = Answer(root, cases[0]);
        answer = answer with { Targets = [answer.Targets[0] with { Compilations = [.. cases.Select((said, at) => new HostCompilation($"case{at}", "kotlin", "jvm", false, ["main"], Kotlin: said, Unknown: said.Origins?.Values.Contains("unknown") == true ? "it was not read" : null))] }] };
        IReadOnlyList<JvmCompilation> live = HostModel.ToSnapshot(answer, Java).Modules[0].Compilations;
        CachedWorkspaceModel back = kept(answer)!;
        Assert.NotNull(back);
        Assert.True(back.Current);
        Assert.Equal(cases.Count, back.Snapshot.Modules[0].Compilations.Count);
        foreach ((JvmCompilation before, JvmCompilation after) in live.Zip(back.Snapshot.Modules[0].Compilations))
        {
            Assert.Equal(before.Unknown, after.Unknown);
            foreach (JvmKotlinOption option in Enum.GetValues<JvmKotlinOption>())
                Assert.Equal((before.Key.Name, option, JsonSerializer.Serialize(Value(before.Kotlin!, option)), before.Kotlin!.SourceOf(option)), (after.Key.Name, option, JsonSerializer.Serialize(Value(after.Kotlin!, option)), after.Kotlin!.SourceOf(option)));
            Assert.Equal(before.Kotlin!.OtherArguments, after.Kotlin!.OtherArguments);
        }
    });

    public static TheoryData<string> Secret => new()
    {
        "-Xcompiler-plugin|p.jar=password=hunter2", "-Xcompiler-plugin=p.jar=password=hunter2", "-Xcompiler-plugin=a.jar,b.jar=k=v,password=hunter2", "-Xcompiler-plugin=https://me:hunter2@host/p.jar=k=v",
        "-P|plugin:db:password=hunter2", "-P=plugin:db:password=hunter2", "-P|plugin:db:k=v,plugin:db:password=hunter2", "-P|plugin:db:k=a,password=hunter2", "-P|plugin:db:url=https://me:hunter2@host/",
        "-Xdb.password=hunter2", "-Xdb.password|hunter2", "-Xplugin|https://me:hunter2@host/p.jar", "-Xfriend-paths=https://me:hunter2@host/", "-Xjavac-arguments=-g,-Apassword=hunter2",
        "-Xscript-resolver-environment=password=hunter2", "-Xfoo=a1b2c3d4e5f6a7b8c9d0e1f2hunter2", "--|password=hunter2",
    };

    /// <summary>What is read out of the arguments is what is looked at: one that holds a secret, in whichever form, leaves all of them out of what
    /// is kept and unread there, never fewer; and the live model has them as they are.</summary>
    [Theory]
    [MemberData(nameof(Secret))]
    public void AnArgumentWithASecretLeavesThemAllUnreadInWhatIsKept(string said) => WithCache((root, cache, kept) =>
    {
        string[] arguments = ["-progressive", .. said.Split('|')];
        HostWorkspaceResult answer = Answer(root, new(Arguments: arguments, JvmTarget: "17", Origin: "effective"));
        JvmCompilation live = HostModel.ToSnapshot(answer, Java).Modules[0].Compilations[0];
        Assert.Equal((arguments, null), (live.Kotlin!.Arguments!, live.Unknown));
        CachedWorkspaceModel back = kept(answer)!;
        JvmCompilation left = back.Snapshot.Modules[0].Compilations[0];
        Assert.False(back.Current);
        Assert.Equal((null, JvmOptionOrigin.Unknown, "its arguments withheld from the saved model", "17"), (left.Kotlin!.Arguments, left.Kotlin.SourceOf(JvmKotlinOption.Arguments)!.Origin, left.Unknown, left.Kotlin.JvmTarget));
        Assert.DoesNotContain("hunter2", File.ReadAllText(cache), StringComparison.Ordinal);
        // Nor in a dump, whichever setting it was read into, or in the words of a record.
        Assert.All(EffectiveContexts.Of(HostModel.ToSnapshot(answer, Java)), line => Assert.DoesNotContain("hunter2", line, StringComparison.Ordinal));
        foreach (object record in new object[] { live, live.Kotlin!, answer.Targets[0].Compilations![0], answer.Targets[0].Compilations![0].Kotlin! }.Concat(live.Kotlin!.PluginOptions ?? []).Concat(KotlinArgument.Of(arguments)))
            Assert.DoesNotContain("hunter2", record.ToString()!, StringComparison.Ordinal);
    });

    /// <summary>Any other option is unread in what is kept where it holds one, and the rest stands; paths, names and versions, however they look, are no secrets.</summary>
    [Fact]
    public void ASecretIsLiveAndNotKept() => WithCache((root, cache, kept) =>
    {
        string[] plain = ["-Xfriend-paths=C:\\a1b2c3d4e5f6a7b8c9d0e1f2\\x", "-opt-in=a.b.Token1234567890abcdefgh", "-jvm-target", "17", "-Xplugin=auth-1a2b3c4d5e6f7a8b9c0d1e.jar", "-module-name", "a1b2c3d4e5f6a7b8c9d0e1f2",
            "-P", $"plugin:{AllOpen}:annotation=example.Open,plugin:my.auth.plugin:preset=spring", "-Xcompiler-plugin", "auth-1a2b3c4d5e6f7a8b9c0d1e.jar=k=v", "-Xsuppress-warning", "TOKEN_1a2b3c4d5e6f7a8b9c0d1e"];
        HostPluginOption open = new(AllOpen, "annotation", "example.Open");
        CachedWorkspaceModel whole = kept(Answer(root, new(Arguments: plain, PluginOptions: [open], Origin: "effective")))!;
        Assert.True(whole.Current);
        Assert.Equal(plain, whole.Snapshot.Modules[0].Compilations[0].Kotlin!.Arguments!);

        const string Address = "https://me:hunter2@host/";
        HostWorkspaceResult answer = Answer(root, new(Origin: "effective", JvmTarget: "17", JdkHome: Address, PluginOptions: [open, new("x", "url", Address)], OptIn: ["a.A", Address], PluginClasspath: [Address], Friends: Files("a", Address),
            Generated: [Address], JavaOutputs: [Address], Arguments: ["-Werror"], Origins: new Dictionary<string, string> { ["jdkRelease"] = "unsupported" }));
        Assert.Equal(["example.Open", Address], HostModel.ToSnapshot(answer, Java).Modules[0].Compilations[0].Kotlin!.PluginOptions!.Select(option => option.Value));
        CachedWorkspaceModel back = kept(answer)!;
        JvmCompilation left = back.Snapshot.Modules[0].Compilations[0];
        Assert.False(back.Current);
        JvmKotlinOption[] lost = [JvmKotlinOption.JdkHome, JvmKotlinOption.OptIn, JvmKotlinOption.PluginClasspath, JvmKotlinOption.PluginOptions, JvmKotlinOption.Friends, JvmKotlinOption.Generated, JvmKotlinOption.JavaOutputs];
        Assert.All(lost, option => Assert.Equal((null, JvmOptionOrigin.Unknown), (Value(left.Kotlin!, option), left.Kotlin!.SourceOf(option)!.Origin)));
        Assert.Equal(string.Join("; ", lost.Select(option => $"its {Name(option)} withheld from the saved model")), left.Unknown);
        Assert.Equal(("17", true, JvmOptionOrigin.Unsupported), (left.Kotlin!.JvmTarget, left.Kotlin.AllWarningsAsErrors, left.Kotlin.SourceOf(JvmKotlinOption.JdkRelease)!.Origin));
        Assert.DoesNotContain("hunter2", File.ReadAllText(cache), StringComparison.Ordinal);
    });

    /// <summary>A dump tells what an argument says by a hash, as it does the argument, in each place it may be read into; and what a setting says as it is.</summary>
    [Fact]
    public void ADumpHasNoWordOfAnArgument()
    {
        string[] arguments = ["-language-version=hunter2a", "-api-version=hunter2b", "-jvm-target=hunter2c", "-module-name=hunter2d", "-jdk-home=hunter2e", "-Xjdk-release=hunter2f", "-Xjvm-default=hunter2g",
            "-opt-in=hunter2h", "-Xplugin=hunter2i", "-Xfriend-paths=hunter2j", "-P", "plugin:hunter2k:hunter2l=hunter2m", "-Xcompiler-plugin=x=hunter2n", "hunter2o"];
        IReadOnlyList<string> Dump(HostKotlinCompiler said) => EffectiveContexts.Of(HostModel.ToSnapshot(Answer(Work, said with { Origin = "effective" }), Java));
        IReadOnlyList<string> dump = Dump(new(Arguments: arguments, ModuleName: "own", JvmDefault: "disable", OptIn: ["a.A"]));
        Assert.All(dump, line => Assert.DoesNotContain("hunter2", line, StringComparison.Ordinal));
        Assert.Contains("app compilation compileKotlin origin: ModuleName Effective over moduleName own", dump);
        Assert.Contains("app compilation compileKotlin opt-in[0]: a.A", dump);
        Assert.Contains(Dump(new(ModuleName: "own", JvmTarget: "17")), line => line.Contains(" target 17 module own ", StringComparison.Ordinal));
    }

    /// <summary>Java's arguments are judged by javac's options, as they were before Kotlin's were judged at all: kotlinc's names mean nothing
    /// among them. Each expected list is what the version of 4892e7be answers.</summary>
    [Theory]
    [InlineData("-parameters|-Adb.password=hunter2|-g", "-parameters|-g")]
    [InlineData("--auth-token|hunter2|-g", "--auth-token|-g")]
    [InlineData("--release|21|-d|a1b2c3d4e5f6a7b8c9d0e1f2|-Xmaxerrs|10", "--release|21|-d|a1b2c3d4e5f6a7b8c9d0e1f2|-Xmaxerrs|10")]
    [InlineData("-J-Dapi.key=x|-Akey=a1b2c3d4e5f6a7b8c9d0e1f2|-Aurl=https://me:pw@host/|-Akey=plain", "-Akey=plain")]
    [InlineData("--module-version=a1b2c3d4e5f6a7b8c9d0e1f2|-Xlint:all|-Xplugin:Gen", "--module-version=a1b2c3d4e5f6a7b8c9d0e1f2|-Xlint:all|-Xplugin:Gen")]
    // kotlinc's own.
    [InlineData("-module-name|a1b2c3d4e5f6a7b8c9d0e1f2", "-module-name")]
    [InlineData("-opt-in=a.b.Token1234567890abcdefgh|-Xfriend-paths=a1b2c3d4e5f6a7b8c9d0e1f2", "")]
    [InlineData("-P|plugin:db:password=hunter2", "-P")]
    [InlineData("-P|plugin:my.auth.plugin:preset=spring", "-P")]
    [InlineData("-Xcompiler-plugin=a.jar=password=hunter2|-Xcompiler-plugin=a.jar=k=v", "-Xcompiler-plugin=a.jar=password=hunter2|-Xcompiler-plugin=a.jar=k=v")]
    [InlineData("-Xcompiler-plugin|a.jar=password=hunter2", "-Xcompiler-plugin|a.jar=password=hunter2")]
    [InlineData("--|-Adb.password=hunter2|a.java", "--|a.java")]
    public void JavasArgumentsAreJudgedAsTheyWere(string said, string left) => Assert.Equal(left, string.Join('|', Secrets.WithoutJavacs(said.Split('|'))));
}
