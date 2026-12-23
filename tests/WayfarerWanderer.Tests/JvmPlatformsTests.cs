using System.Text.Json;
using System.Text.Json.Nodes;
using Passenger.Core;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>The platforms of a module by hand (<see cref="JvmPlatforms"/>): what an answer may say of them, what is kept, and what of one import may stand
/// for another's. Real builds are <see cref="KotlinVariantImportTests"/>'.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed class JvmPlatformsTests
{
    private static readonly string Work = Path.Combine(Path.GetTempPath(), "wayfarer-platforms");
    private static readonly HostJvm Java = new("/jdk", "24", 24, null);

    private static HostSourceSet Set(string module, string key, HostKotlinSet? kotlin = null, params HostDependencyModule[] compile) =>
        new($"{module}:{key}", key, key, false, null, null, new Dictionary<string, IReadOnlyList<HostDependencyModule>> { ["compile"] = compile }, Kotlin: kotlin ?? new([], [], [], [], Unknown: "it was not asked for", Made: []));

    private static HostCompilation Compile(string name, string target, string? variant, params string[] sets) =>
        new(name, "kotlin", target, false, sets, Kotlin: new(PluginVersion: "2.4.20", Origin: "effective"), Variant: variant);

    private static HostBuildTarget Module(string id, HostPlatforms? platforms, string? problem = null) =>
        new(id, ":", ":" + id, id, Path.Combine(Work, id), null, null, null, [], null, null, null, null, problem, Platforms: platforms);

    private static HostWorkspaceResult Answer(params HostBuildTarget[] modules) =>
        new(1, Work, "gradle", Path.Combine(Work, "settings.gradle"), null, [new(":", Work)], modules, null, null);

    private static WorkspaceSnapshot Snapshot(HostWorkspaceResult answer) => HostModel.ToSnapshot(answer, Java);

    private static HostPlatforms Shared() => new([new("jvm", "jvm"), new("js", "js")],
        [Set("shared", "commonMain", new([], [], [], [], new(PluginVersion: "2.4.20", Origin: "effective"), Made: [])), Set("shared", "jvmMain", new(["commonMain"], [], [], [new("compileKotlinJvm", "jvm")], Made: []))],
        [Compile("compileKotlinJvm", "jvm", null, "jvmMain", "commonMain"), Compile("compileKotlinJs", "js", null, "commonMain")], null, []);

    private static HostPlatforms Android(string variant = "debug", params HostDependencyModule[] compile) => new([new("android", "androidJvm")],
        [Set("library", variant, new([], [], [], [new($"compile-{variant}", "android", variant)], Made: []), compile)], [Compile($"compile-{variant}", "android", variant, variant)],
        new("9.5.3", ["debug", "release"], variant, "inferred", null, null, false, "/sdk", ["/sdk/android.jar"], null), []);

    /// <summary>The examples the host's own tests write back the same, which <see cref="KotlinVariantImportTests"/> holds against what a build's import has.</summary>
    [Fact]
    public void TheExamplesOfPlatformsReadIntoTheModel()
    {
        JvmModule Read(string example)
        {
            using JsonDocument document = JsonDocument.Parse(File.ReadAllText(ProjectHostTests.Example(example)));
            HostBuildTarget target = document.RootElement.GetProperty("partial").Deserialize<HostTargetEvaluated>(HostProtocol.Json)!.Target;
            return Snapshot(Answer(target)).Modules[0];
        }
        JvmPlatforms shared = Read("partial-target-multiplatform.json").Platforms!, app = Read("partial-target-android.json").Platforms!;
        Assert.Equal(["js", "jvm", "wasmJs"], shared.Targets.Select(target => target.Name).Order(StringComparer.Ordinal));
        JvmSourceSet common = shared.SourceSets.Single(set => set.Name == "commonMain"), jvm = shared.SourceSets.Single(set => set.Name == "jvmMain");
        Assert.Equal([common.Key], jvm.Kotlin!.DependsOn);
        Assert.Equal(new(jvm.Key.Module, "compileKotlinJvm"), jvm.Kotlin.Compile);
        Assert.Equal("2.4.20", common.Kotlin!.Settings!.PluginVersion);
        Assert.Equal([common.Key, jvm.Key], shared.SourceSets.Single(set => set.Name == "jvmTest").Kotlin!.Friends.Select(friend => friend.Target).OrderBy(key => key!.Name, StringComparer.Ordinal));
        Assert.Equal(("freeDebug", JvmOptionOrigin.Inferred, "/sdk"), (app.Android!.Selected, app.Android.SelectedBy, app.Android.Sdk));
        Assert.Equal(["/sdk/platforms/android-36/android.jar", "/sdk/build-tools/36.0.0/core-lambda-stubs.jar"], app.Android.BootClasspath!);
        JvmSourceSet main = app.SourceSets.Single(set => set.Name == "freeDebug");
        Assert.Equal(new(main.Key.Module, "compileFreeDebugKotlin", "android", "freeDebug"), main.Kotlin!.Compile);
        Assert.Equal([":app:processFreeDebugResources"], Assert.Single(main.Kotlin.Made).Producers);
        Assert.Equal([main.Key], app.SourceSets.Single(set => set.Name == "freeDebugUnitTest").Kotlin!.Friends.Select(friend => friend.Target));
        // The library is not in this answer: it is not one of those that are.
        Assert.Contains(main.CompileClasspath, entry => entry.Unresolved is not null && entry.MadeBy is null && entry.Path.EndsWith("full.jar", StringComparison.Ordinal));
    }

    public static TheoryData<string, string> Malformed => new()
    {
        { "fine", "" },
        { "target twice", "has a target with no name, or that of another" },
        { "platform", "has the target js for an unknown platform swift" },
        { "set twice", "has two source sets jvmMain of its platforms" },
        { "no kotlin", "what Kotlin has of the source set jvmMain" },
        { "edge", "has the source set jvmMain of its platforms refine gone" },
        { "itself", "has the source set jvmMain of its platforms refine jvmMain" },
        { "own", "be the own one of compileGone, which does not compile it" },
        { "own of another target", "be the own one of compileKotlinJvm, which does not compile it" },
        { "compilation's target", "has the compilation compileKotlinJvm for the target metadata, which it has not" },
        { "compilation's set", "compilation compileKotlinJvm is of the source set gone" },
        { "compilation twice", "has two compilations compileKotlinJvm for jvm" },
        { "variant", "has the compilation compileKotlinJvm of the variant debug, which is not the selected one" },
        { "java's", "the source set main of module shared is Java's, and has what only a platform's has" },
        { "selected gone", "does not say which of its variants is selected and by what, or why none is" },
        { "selected by nothing", "does not say which of its variants is selected and by what, or why none is" },
        { "none and no reason", "does not say which of its variants is selected and by what, or why none is" },
        { "both", "does not say which of its variants is selected and by what, or why none is" },
        { "sets of none", "has source sets of a variant, and none selected" },
        { "empty boot", "says of its boot classpath neither what it is nor why it is not known, or both" },
        { "boot and reason", "says of its boot classpath neither what it is nor why it is not known, or both" },
        { "other variant's", "has the compilation compile-debug of the variant debug, which is not the selected one" },
    };

    [Theory]
    [MemberData(nameof(Malformed))]
    public void AnAnswerWhosePlatformsDoNotAddUpIsRefused(string what, string said)
    {
        HostPlatforms fine = Shared(), android = Android();
        HostAndroid sdk = android.Android!;
        HostCompilation jvm = fine.Compilations[0];
        HostKotlinSet kotlin = fine.SourceSets[1].Kotlin!;
        HostPlatforms With(HostKotlinSet? of) => fine with { SourceSets = [fine.SourceSets[0], fine.SourceSets[1] with { Kotlin = of }] };
        HostPlatforms platforms = what switch
        {
            "target twice" => fine with { Targets = [.. fine.Targets, new("js", "js")] },
            "platform" => fine with { Targets = [fine.Targets[0], new("js", "swift")] },
            "set twice" => fine with { SourceSets = [.. fine.SourceSets, fine.SourceSets[1]] },
            "no kotlin" => With(null),
            "edge" => With(kotlin with { DependsOn = ["commonMain", "gone"] }),
            "itself" => With(kotlin with { DependsOn = ["jvmMain"] }),
            "own" => With(kotlin with { Owners = [new("compileGone", "jvm")] }),
            "own of another target" => With(kotlin with { Owners = [new("compileKotlinJvm", "js")] }),
            "compilation's target" => fine with { Compilations = [jvm with { Target = "metadata" }] },
            "compilation's set" => fine with { Compilations = [jvm with { SourceSets = ["jvmMain", "gone"] }] },
            "compilation twice" => fine with { Compilations = [.. fine.Compilations, jvm] },
            "variant" => fine with { Compilations = [jvm with { Variant = "debug" }] },
            "selected gone" => android with { Android = sdk with { Selected = "gone" } },
            "selected by nothing" => android with { Android = sdk with { SelectedBy = null } },
            "none and no reason" => new(android.Targets, [], [], sdk with { Selected = null, SelectedBy = null }, []),
            "both" => android with { Android = sdk with { Unselected = "none was asked for" } },
            "sets of none" => android with { Compilations = [], Android = sdk with { Selected = null, SelectedBy = null, Unselected = "none was asked for" } },
            "empty boot" => android with { Android = sdk with { BootClasspath = [] } },
            "boot and reason" => android with { Android = sdk with { Unknown = "no SDK" } },
            "other variant's" => android with { Android = sdk with { Selected = "release" } },
            _ => fine,
        };
        HostBuildTarget module = Module("shared", platforms);
        if (what == "java's") module = module with { SourceSets = [Set("shared", "main")] };
        HostWorkspaceResult answer = Answer(module);
        if (said.Length == 0)
        {
            Assert.Equal(2, Snapshot(answer).Modules[0].Platforms!.Compilations.Count);
            Assert.NotNull(Snapshot(Answer(Module("library", android))).Modules[0].Platforms);
            return;
        }
        Assert.Contains(said, Assert.Throws<InvalidDataException>(() => Snapshot(answer)).Message, StringComparison.Ordinal);
    }

    /// <summary>What the host's own test refuses of the same file (<c>MalformedPlatformsTest</c>): neither end takes what the other would not.</summary>
    [Fact]
    public void WhatTheHostRefusesTheAppDoes()
    {
        JsonNode corpus = JsonNode.Parse(File.ReadAllText(ProjectHostTests.Example("malformed-platforms.json")))!;
        List<string> wrong = [];
        int refused = 0;
        foreach (JsonNode? one in corpus["cases"]!.AsArray())
        {
            JsonNode target = corpus["bases"]![(string)one!["base"]!]!.DeepClone();
            foreach ((string pointer, JsonNode? value) in one["edits"]!.AsObject())
            {
                string[] steps = pointer[1..].Split('/');
                JsonNode at = steps[..^1].Aggregate(target, (node, step) => node is JsonArray list ? list[int.Parse(step, System.Globalization.CultureInfo.InvariantCulture)]! : node[step]!);
                at[steps[^1]] = value?.DeepClone();
            }
            bool isRefused = (bool)one["refused"]!;
            if (isRefused) refused++;
            try
            {
                Snapshot(Answer(target.Deserialize<HostBuildTarget>(HostProtocol.Json)!));
                if (isRefused) wrong.Add($"{one["name"]} is taken");
            }
            catch (InvalidDataException failure)
            {
                if (!isRefused) wrong.Add($"{one["name"]} is refused: {failure.Message}");
            }
        }
        Assert.Empty(wrong);
        Assert.InRange(refused, 50, int.MaxValue);
    }

    /// <summary>Two compilations of one name for two targets are two, and what is used is made by the one the build tool names. One of a variant that is not
    /// read is not the one that is, and a compilation the answer lacks made nothing.</summary>
    [Fact]
    public void WhatIsUsedIsMadeByTheCompilationTheBuildNames()
    {
        HostPlatforms shared = Shared() with { Compilations = [Compile("compile", "jvm", null, "jvmMain", "commonMain"), Compile("compile", "js", null, "commonMain")], SourceSets = [Set("shared", "commonMain"), Set("shared", "jvmMain")] };
        HostDependencyModule Used(string module, string set, HostCompilationName by) => new("/work/same.jar", null, null, new(":", ":" + module, set, null, by));
        JvmModule app = Snapshot(Answer(Module("shared", shared), Module("library", Android()), Module("app", Android("release",
            Used("shared", "commonMain", new("compile", "js")), Used("shared", "jvmMain", new("compile", "jvm")), Used("library", "debug", new("compile-debug", "android", "debug")),
            Used("library", "release", new("compile-release", "android", "release")), Used("shared", "jvmMain", new("gone", "jvm")))))).Modules[2];
        IReadOnlyList<JvmClasspathEntry> entries = Assert.Single(app.Platforms!.SourceSets).CompileClasspath;
        Assert.Equal(["compile js ", "compile jvm ", "compile-debug android debug", "-", "-"], entries.Select(entry => entry.MadeBy is { } made ? $"{made.Name} {made.Target} {made.Variant}" : "-"));
        Assert.Equal(["commonMain", "jvmMain", "debug", null, "jvmMain"], entries.Select(entry => entry.Target?.Name));
        Assert.Equal("it is the variant release of module library, of which debug is read", entries[3].Unresolved);
    }

    /// <summary>All of it is in what is kept, but the secrets that a build's own words and arguments may have; and what version 11 kept had none of it.</summary>
    [Fact]
    public void PlatformsAreKeptWithoutTheirSecrets()
    {
        string root = TestFolders.Create("wayfarer-platforms-cache-");
        WorkspaceTrust.Trust(root);
        try
        {
            string cache = Path.Combine(root, ".state", WorkspaceModelCache.FileName), settings = Path.Combine(root, "settings.gradle");
            File.WriteAllText(settings, "");
            const string Said = "Could not GET 'https://me:hunter2@host/x?token=hunter2' with -Ppassword=hunter2 and api.key: hunter2";
            HostDependencyModule gap = new(null, "g:a:1", null, new(null, null, null, Said));
            HostKotlinCompiler secret = new(PluginVersion: "2.4.20", Arguments: ["-Xdb.password=hunter2", "-Xcontext-parameters"], Origin: "effective");
            HostWorkspaceResult Of(HostPlatforms shared, HostPlatforms library) => Answer(Module("shared", shared), Module("library", library)) with
            {
                Root = root, BuildFile = settings, Builds = [new(":", root)], AndroidVariant = "debug",
                BuildInputs = [new(settings, new DateTimeOffset(File.GetLastWriteTimeUtc(settings)).ToUnixTimeMilliseconds(), 0)],
            };
            CachedWorkspaceModel? Kept(HostWorkspaceResult answer)
            {
                WorkspaceModelCache.Write(cache, new(answer, Java, string.Empty, []));
                return WorkspaceModelCache.Read(cache, root);
            }
            HostWorkspaceResult plain = Of(Shared(), Android());
            CachedWorkspaceModel kept = Kept(plain)!;
            Assert.True(kept.Current);
            Assert.Equal("debug", kept.Snapshot.AndroidVariant);
            EffectiveContexts.Same(EffectiveContexts.Of(Snapshot(plain)), EffectiveContexts.Of(kept.Snapshot));
            Assert.Equal(["/sdk/android.jar"], kept.Snapshot.Modules[1].Platforms!.Android!.BootClasspath!);

            HostPlatforms shared = Shared(), android = Android("debug", gap);
            foreach ((HostPlatforms one, HostPlatforms other) in new[]
            {
                (shared with { SourceSets = [shared.SourceSets[0] with { Kotlin = shared.SourceSets[0].Kotlin! with { Settings = secret } }, shared.SourceSets[1]] }, Android()),
                (shared with { Compilations = [shared.Compilations[0] with { Kotlin = secret }, shared.Compilations[1]] }, Android()),
            })
            {
                HostWorkspaceResult answer = Of(one, other);
                Assert.Contains("hunter2", JsonSerializer.Serialize(answer, HostProtocol.Json), StringComparison.Ordinal);
                kept = Kept(answer)!;
                Assert.False(kept.Current);
                Assert.DoesNotContain("hunter2", File.ReadAllText(cache), StringComparison.Ordinal);
                Assert.Contains("its arguments withheld from the saved model", File.ReadAllText(cache), StringComparison.Ordinal);
                Assert.All(EffectiveContexts.Of(Snapshot(answer)), line => Assert.DoesNotContain("hunter2", line, StringComparison.Ordinal));
            }
            HostKotlinSet told = shared.SourceSets[1].Kotlin! with { Friends = [new(null, null, null, Said)], Uses = [new(null, null, null, Said)], Unknown = Said };
            HostWorkspaceResult words = Of(shared with { SourceSets = [shared.SourceSets[0], shared.SourceSets[1] with { Kotlin = told }], Compilations = [shared.Compilations[0] with { Unknown = Said, Unplaced = Said }, shared.Compilations[1]] }, android with { Android = android.Android! with { BootClasspath = null, Unknown = Said } });
            foreach (WorkspaceSnapshot snapshot in new[] { Snapshot(words), Kept(words)!.Snapshot })
            {
                JvmKotlinSet of = snapshot.Modules[0].Platforms!.SourceSets[1].Kotlin!;
                JvmCompilation compiled = snapshot.Modules[0].Platforms!.Compilations[0];
                string[] reasons = [compiled.Unknown!, compiled.Unplaced!, Assert.Single(of.Friends).Unresolved!, Assert.Single(of.Uses).Unresolved!, of.Unknown!, snapshot.Modules[1].Platforms!.Android!.Unknown!,
                    Assert.Single(snapshot.Modules[1].Platforms!.SourceSets[0].Unresolved).Why];
                Assert.All(reasons, reason => Assert.Equal("Could not GET 'https://host/x' with -Ppassword=(withheld) and api.key: (withheld)", reason));
            }
            Assert.DoesNotContain("hunter2", File.ReadAllText(cache), StringComparison.Ordinal);

            // A path that is none is no model, wherever in a platform it is.
            Assert.Null(Kept(Of(Shared(), Android() with { Android = Android().Android! with { BootClasspath = ["android\0.jar"] } })));
            Assert.Null(Kept(Of(Shared(), Android("debug", new HostDependencyModule("classes\0.jar", null, null, null)))));
            Assert.NotNull(Kept(plain));
            JsonNode old = JsonNode.Parse(File.ReadAllText(cache))!;
            Assert.Equal(13, (int)old["version"]!);
            old["version"] = 11;
            File.WriteAllText(cache, old.ToJsonString());
            Assert.Null(WorkspaceModelCache.Read(cache, root));
        }
        finally
        {
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root) ?? root);
            TestFolders.Delete(root);
        }
    }

    /// <summary>What could not be read of platforms alone makes a kept model none to import again, as nothing that is compiled or run now goes by it; and it is said
    /// by the platforms themselves, from the cache too, as is that they are an earlier import's: so nobody who does go by them has either for a good read.</summary>
    [Fact]
    public void ThePlatformsSayThemselvesThatTheyAreNotAllRead()
    {
        string root = TestFolders.Create("wayfarer-platforms-told-");
        WorkspaceTrust.Trust(root);
        try
        {
            string cache = Path.Combine(root, ".state", WorkspaceModelCache.FileName), settings = Path.Combine(root, "settings.gradle");
            File.WriteAllText(settings, "");
            HostWorkspaceResult Of(HostPlatforms? library, string? problem = null) => Answer(Module("shared", Shared()), Module("library", library, problem)) with
            {
                Root = root, BuildFile = settings, Builds = [new(":", root)], BuildInputs = [new(settings, new DateTimeOffset(File.GetLastWriteTimeUtc(settings)).ToUnixTimeMilliseconds(), 0)],
            };
            WorkspaceModelPayload Payload(HostWorkspaceResult result) => new(result, Java, string.Empty, []);
            (bool Current, bool IsPartlyOld, string Shared, string Library) Kept(WorkspaceModelPayload payload)
            {
                static string Said(JvmModule module) => module.Platforms is { } of ? $"{(of.IsRetained ? "old" : "new")}: {string.Join("; ", of.Problems)}" : "none";
                WorkspaceModelCache.Write(cache, payload);
                CachedWorkspaceModel kept = WorkspaceModelCache.Read(cache, root)!;
                return (kept.Current, kept.Snapshot.IsPartlyOld, Said(kept.Snapshot.Modules[0]), Said(kept.Snapshot.Modules[1]));
            }
            const string Lacking = "the boot classpath of Android is not known: no Android SDK is found";
            HostPlatforms good = Android(), lacking = good with { Android = good.Android! with { BootClasspath = null, Unknown = "no Android SDK is found" }, Problems = [Lacking] };
            Assert.Equal((true, false, "new: ", "new: "), Kept(Payload(Of(good))));
            Assert.Equal((true, false, "new: ", "new: " + Lacking), Kept(Payload(Of(lacking))));
            // The same of the module itself is what makes a model one to import again.
            Assert.False(Kept(Payload(Of(good, "its script is wrong"))).Current);

            HostWorkspaceResult broken = Of(null, "its script is wrong");
            WorkspaceSnapshot now = Snapshot(broken).KeepingWhatFailed(Snapshot(Of(good)));
            Assert.Equal((false, true, "new: ", "old: "), Kept(WorkspaceModelCache.Retaining(Payload(broken), now, Payload(Of(good)))));
        }
        finally
        {
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root) ?? root);
            TestFolders.Delete(root);
        }
    }

    /// <summary>A module whose script is wrong now is as the last import had it, but not in another variant than is asked for now.</summary>
    [Fact]
    public void AModuleIsKeptInTheVariantThatIsAskedForAlone()
    {
        WorkspaceSnapshot Of(string? asked, HostPlatforms? library) => Snapshot(Answer(Module("library", library, library is null ? "its script is wrong" : null), Module("shared", library is null ? null : Shared(), library is null ? "its too" : null)) with { AndroidVariant = asked });
        WorkspaceSnapshot last = Of("debug", Android());
        WorkspaceSnapshot same = Of("debug", null).KeepingWhatFailed(last), other = Of("release", null).KeepingWhatFailed(last), none = Of(null, null).KeepingWhatFailed(last);
        Assert.Equal(("debug", "its script is wrong"), (same.Modules[0].Platforms?.Android!.Selected, same.Modules[0].Problem));
        // Its own view of itself had nothing to keep, and is said to have failed as it would be without platforms.
        Assert.True(same.Modules[0] is { Failed: true, Platforms.IsRetained: true });
        Assert.DoesNotContain(same.Modules[0].Key, same.Retained);
        Assert.All(new[] { other, none }, now =>
        {
            Assert.Null(now.Modules[0].Platforms);
            Assert.True(now.Modules[0].Failed);
            Assert.DoesNotContain(now.Modules[0].Key, now.Retained);
            // What has no variants is as good as it was.
            Assert.NotNull(now.Modules[1].Platforms);
            Assert.True(now.Modules[1].Platforms!.IsRetained);
        });
    }

    /// <summary>The library's script is wrong now. What it was read as stands only where all that its variant follows of is as it was: the whole selection of
    /// each module that is read, what the import went by, and every script but its own. So it is through the cache.</summary>
    [Fact]
    public void AVariantStandsOnlyWhereAllItFollowsOfIsAsItWas()
    {
        HostDependencyModule used = new("/work/library/full.jar", null, "library:debug", new(":", ":library", "debug", null, new("compile-debug", "android", "debug")));
        HostBuildInput Input(string module, long at) => new(Path.Combine(Work, module, "build.gradle"), at, 1);
        HostWorkspaceResult Now(HostPlatforms app, HostPlatforms? library, params HostBuildInput[] inputs) =>
            Answer(Module("app", app), Module("library", library, library is null ? "its script is wrong" : null)) with { BuildInputs = inputs };
        HostPlatforms good = Android("debug", used);
        HostPlatforms By(HostAndroid android) => good with { Android = android };
        HostWorkspaceResult before = Now(good, Android(), Input("app", 1), Input("library", 1)), broken = Now(good, null, Input("app", 1), Input("library", 2));
        WorkspaceSnapshot last = Snapshot(before) with { AndroidSettings = "one" };
        WorkspaceSnapshot Kept(HostWorkspaceResult now, string settings = "one") => (Snapshot(now) with { AndroidSettings = settings }).KeepingWhatFailed(last);
        WorkspaceSnapshot same = Kept(broken);
        Assert.Equal(("debug", true), (same.Modules[1].Platforms?.Android!.Selected, same.Modules[1].Platforms?.IsRetained));
        Assert.False(same.Modules[0].Platforms!.IsRetained);
        foreach ((string what, WorkspaceSnapshot other) in new[]
        {
            ("asked for now", Kept(Now(By(good.Android! with { SelectedBy = "declared", Asked = "environment" }), null, Input("app", 1), Input("library", 2)))),
            ("asked for by no name", Kept(Now(new(good.Targets, [], [], good.Android with { Selected = null, SelectedBy = null, Asked = "request", Unselected = "what is asked for is no variant's name" }, []), null, Input("app", 1), Input("library", 2)))),
            ("a fallback", Kept(Now(good, null, Input("app", 2), Input("library", 2)))),
            ("a script more", Kept(Now(good, null, Input("app", 1), Input("library", 2), Input("other", 1)))),
            ("the environment", Kept(broken, "two")),
        })
        {
            Assert.True(other.Modules[1].Platforms is null, what);
            Assert.True(other.Modules[1].Failed, what);
        }

        WorkspaceModelPayload Payload(HostWorkspaceResult result) => new(result, Java, string.Empty, []);
        WorkspaceModelPayload payload = WorkspaceModelCache.Retaining(Payload(broken), same, Payload(before));
        Assert.Equal([1], payload.RetainedPlatforms);
        Assert.Empty(payload.Retained);
        Assert.Equal(("its script is wrong", "debug"), (payload.Result.Targets[1].Problem, payload.Result.Targets[1].Platforms?.Android!.Selected));

        // A module that failed itself is not kept as it was where what it is compiled with is read in another variant now.
        HostPlatforms shared = Shared();
        HostPlatforms uses = shared with { SourceSets = [shared.SourceSets[0], Set("shared", "jvmMain", shared.SourceSets[1].Kotlin, used)] };
        HostWorkspaceResult With(HostPlatforms? consumer, HostPlatforms library) => Answer(Module("shared", consumer, consumer is null ? "its script is wrong" : null), Module("library", library));
        WorkspaceSnapshot had = Snapshot(With(uses, Android()));
        Assert.True(Snapshot(With(null, Android())).KeepingWhatFailed(had).Modules[0].Platforms!.IsRetained);
        Assert.Null(Snapshot(With(null, Android("release"))).KeepingWhatFailed(had).Modules[0].Platforms);
    }

    private sealed class Counting(HostWorkspaceResult answer) : IWorkspaceImporter
    {
        public int Evaluations;

        public Task<WorkspaceCandidate> EvaluateAsync(string workspaceRoot, long generation, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Evaluations);
            return Task.FromResult(new WorkspaceCandidate(Snapshot(answer), new(answer, Java, string.Empty, [])));
        }
    }

    /// <summary>What version 11 kept is no model of this one's: the next open imports, and leaves one of version 13.</summary>
    [Fact]
    public async Task AWarmOpenOnAnOlderCacheImportsAndLeavesANewOne()
    {
        string root = TestFolders.Create("wayfarer-platforms-warm-"), cache = Path.Combine(root, ".state", WorkspaceModelCache.FileName), settings = Path.Combine(root, "settings.gradle");
        WorkspaceTrust.Trust(root);
        try
        {
            File.WriteAllText(settings, "");
            HostWorkspaceResult answer = Answer(Module("library", Android())) with
            {
                Root = root, BuildFile = settings, Builds = [new(":", root)], BuildInputs = [new(settings, new DateTimeOffset(File.GetLastWriteTimeUtc(settings)).ToUnixTimeMilliseconds(), 0)],
            };
            async Task<int> OpenAsync()
            {
                Counting importer = new(answer);
                using WorkspaceImportSession session = new(importer, cache);
                Assert.NotNull(await session.OpenAsync(root, TestContext.Current.CancellationToken));
                await session.WhenWrittenAsync();
                return importer.Evaluations;
            }
            Assert.Equal(1, await OpenAsync());
            Assert.Equal(0, await OpenAsync());
            JsonNode old = JsonNode.Parse(await File.ReadAllTextAsync(cache, TestContext.Current.CancellationToken))!;
            old["version"] = 11;
            await File.WriteAllTextAsync(cache, old.ToJsonString(), TestContext.Current.CancellationToken);
            Assert.Equal(1, await OpenAsync());
            Assert.Equal(13, (int)JsonNode.Parse(await File.ReadAllTextAsync(cache, TestContext.Current.CancellationToken))!["version"]!);
            Assert.Equal(0, await OpenAsync());
        }
        finally
        {
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root) ?? root);
            TestFolders.Delete(root);
        }
    }
}
