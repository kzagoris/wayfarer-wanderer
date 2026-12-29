using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using Passenger.Core;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>What the one import has of a multiplatform module and of an Android one (<see cref="JvmPlatforms"/>), of real builds: each
/// "does not see" beside what the same answer does see.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed class KotlinVariantImportTests
{
    private const string Multiplatform = "kotlin-multiplatform", Android = "kotlin-android";

    private sealed record Imported(WorkspaceSnapshot Snapshot, CachedWorkspaceModel Kept, string Cache, IReadOnlyList<string> Said);

    // ---- multiplatform

    [Fact]
    public async Task AMultiplatformModuleIsReadBySourceSetAndTarget() => await ImportedAsync(WorkspaceImportTests.Copy(Multiplatform), imported =>
    {
        WorkspaceSnapshot snapshot = imported.Snapshot;
        Assert.All(snapshot.Modules, module => Assert.Null(module.Problem));
        JvmPlatforms shared = snapshot.Module("shared")!.Platforms!;
        Assert.Null(shared.Android);
        // The metadata of what targets share is no target.
        Assert.Equal([new("js", "js"), new("jvm", "jvm"), new("wasmJs", "wasm", "js")], shared.Targets.OrderBy(target => target.Name, StringComparer.Ordinal));
        Assert.Equal(["commonMain", "commonTest", "jsMain", "jsTest", "jvmMain", "jvmTest", "wasmJsMain", "wasmJsTest", "webMain", "webTest"],
            shared.SourceSets.Select(set => set.Name).Order(StringComparer.Ordinal));

        Assert.Equal("js jvm wasmJs", Targets(shared, "commonMain"));
        Assert.Equal("js wasmJs", Targets(shared, "webMain"));
        Assert.Equal("js", Targets(shared, "jsMain"));
        Assert.Equal("wasmJs", Targets(shared, "wasmJsMain"));
        Assert.Equal("jvm", Targets(shared, "jvmMain"));
        Assert.Equal("js jvm wasmJs", Targets(shared, "commonTest"));

        Assert.Equal("", Refined(shared, "commonMain"));
        Assert.Equal("commonMain", Refined(shared, "webMain"));
        Assert.Equal("webMain commonMain", Refined(shared, "jsMain"));
        Assert.Equal("webMain commonMain", Refined(shared, "wasmJsMain"));
        Assert.Equal("commonMain", Refined(shared, "jvmMain"));
        // The edges a set names itself are those alone.
        Assert.Equal(["webMain"], Set(shared, "jsMain").Kotlin!.DependsOn.Select(key => key.Name));

        IReadOnlyList<string> common = Libraries(shared, "commonMain"), web = Libraries(shared, "webMain"), js = Libraries(shared, "jsMain"), wasm = Libraries(shared, "wasmJsMain"),
            jvm = Libraries(shared, "jvmMain");
        Assert.Contains("org.jetbrains.kotlinx:atomicfu:0.28.0:commonMain", common);
        Assert.Contains("org.jetbrains.kotlin:kotlin-stdlib:2.4.20:commonMain", common);
        Assert.Contains("org.jetbrains.kotlinx:kotlinx-browser:0.5.0:webMain", web);
        Assert.Contains("org.jetbrains.kotlinx:kotlinx-browser-js:0.5.0", js);
        Assert.Contains("org.jetbrains.kotlinx:kotlinx-browser-wasm-js:0.5.0", wasm);
        Assert.Contains("commons-io:commons-io:2.16.1", jvm);
        Assert.Contains("org.jetbrains.kotlin:kotlin-stdlib:2.4.20", jvm);
        Assert.All(new[] { common, web, js, wasm }, libraries => Assert.DoesNotContain(libraries, library => library.Contains("commons-io", StringComparison.Ordinal)));
        Assert.DoesNotContain(js, library => library.Contains("wasm", StringComparison.Ordinal));
        Assert.DoesNotContain(wasm, library => library.Contains("-js:", StringComparison.Ordinal) && !library.Contains("wasm-js:", StringComparison.Ordinal));
        // Klibs for all but the JVM, whose are jars; and each is on the disk.
        Assert.All(new[] { "commonMain", "webMain", "jsMain", "wasmJsMain" }, name => Assert.All(Set(shared, name).CompileClasspath, entry => Assert.EndsWith(".klib", entry.Path, StringComparison.Ordinal)));
        Assert.All(Set(shared, "jvmMain").CompileClasspath, entry => Assert.EndsWith(".jar", entry.Path, StringComparison.Ordinal));
        Assert.All(shared.SourceSets.SelectMany(set => set.CompileClasspath), entry => Assert.True(File.Exists(entry.Path), entry.Path));
        Assert.All(shared.SourceSets, set => Assert.Empty(set.Unresolved));

        Assert.Equal([("src/jvmMain/java", JvmSourceKind.MainJava), ("src/jvmMain/kotlin", JvmSourceKind.MainKotlin), ("src/jvmMain/resources", JvmSourceKind.MainResources)],
            Roots(snapshot, "shared", "jvmMain"));
        Assert.Equal([("src/webMain/kotlin", JvmSourceKind.MainKotlin), ("src/webMain/resources", JvmSourceKind.MainResources)], Roots(snapshot, "shared", "webMain"));
        Assert.Equal([("src/commonTest/kotlin", JvmSourceKind.TestKotlin), ("src/commonTest/resources", JvmSourceKind.TestResources)], Roots(snapshot, "shared", "commonTest"));

        Assert.Equal("commonMain", Friends(shared, "commonTest"));
        Assert.Equal("commonMain jvmMain", Friends(shared, "jvmTest"));
        Assert.Equal("commonMain jsMain webMain", Friends(shared, "jsTest"));
        Assert.All(shared.SourceSets, set => Assert.Equal(set.Name.EndsWith("Test", StringComparison.Ordinal), set.IsTest));
        Assert.All(shared.SourceSets.Where(set => !set.IsTest), set => Assert.Empty(set.Kotlin!.Friends));

        // A compilation is known by its target too, and a set is in as many as have it.
        Assert.Equal(["compileJvmMainJava jvm java", "compileKotlinJs js kotlin", "compileKotlinJvm jvm kotlin", "compileKotlinWasmJs wasmJs kotlin"],
            shared.Compilations.Where(one => !one.IsTest).Select(one => $"{one.Key.Name} {one.Target} {one.Language}").Order(StringComparer.Ordinal));
        Assert.Equal(["compileKotlinJs", "compileKotlinJvm", "compileKotlinWasmJs"], shared.Compilations.Where(one => !one.IsTest && one.Sets.Contains(Set(shared, "commonMain").Key)).Select(one => one.Key.Name).Order(StringComparer.Ordinal));
        JvmCompilation own = Assert.Single(shared.Compilations, one => one.Key == Set(shared, "jvmMain").Kotlin!.Compile);
        Assert.Equal(("compileKotlinJvm", "jvm", "17"), (own.Key.Name, own.Key.Target, own.Kotlin!.JvmTarget));
        Assert.Contains("-Xexpect-actual-classes", own.Kotlin.Arguments!);
        // What is shared has no compile of its own, and says itself how it is read.
        Assert.Null(Set(shared, "webMain").Kotlin!.Compile);
        Assert.Equal((null, "2.4.20"), (Set(shared, "webMain").Kotlin!.Unknown, Set(shared, "webMain").Kotlin!.Settings!.PluginVersion));
        Assert.Contains("kotlin.js.ExperimentalWasmJsInterop", shared.Compilations.Single(one => one.Key == Set(shared, "wasmJsMain").Kotlin!.Compile).Kotlin!.OptIn!);

        // The consumer is given the JVM's, by what Gradle chose, and nothing of the others.
        JvmModule consumer = snapshot.Module("consumer")!;
        Assert.Null(consumer.Platforms);
        JvmSourceSet main = consumer.SourceSet("main")!;
        JvmClasspathEntry used = Assert.Single(main.CompileClasspath, entry => entry.MadeBy is not null);
        Assert.Equal((own.Key, "shared-jvm.jar"), (used.MadeBy, Path.GetFileName(used.Path)));
        Assert.Contains("org.jetbrains.kotlin:kotlin-stdlib:2.4.20", main.CompileClasspath.Select(entry => entry.Coordinates));
        Assert.DoesNotContain(main.CompileClasspath, entry => entry.Path.EndsWith(".klib", StringComparison.Ordinal) || entry.Path.Contains("metadata", StringComparison.OrdinalIgnoreCase));

        Assert.True(imported.Kept.Current);
        EffectiveContexts.Same(EffectiveContexts.Of(snapshot), EffectiveContexts.Of(imported.Kept.Snapshot));
    }, async root =>
    {
        await WrittenAsTheExampleAsync(root, "shared", "partial-target-multiplatform.json");
        await AsBeforeAsync(root, "multiplatform");
    });

    /// <summary>A dependency that cannot be had offline is a gap with a reason, beside all the rest; and of two targets for the JVM the consumer has
    /// the one Gradle chose by its attributes, whatever the jars are called.</summary>
    [Fact]
    public async Task OfflineAMultiplatformModuleSaysWhatItLacks()
    {
        string root = WorkspaceImportTests.Copy(Multiplatform), build = Path.Combine(root, "shared", "build.gradle.kts"), settings = Path.Combine(root, "settings.gradle.kts");
        Edit(build, "    js { nodejs() }", """
                val kind = Attribute.of("example.kind", String::class.java)
                jvm("desktop") { attributes { attribute(kind, "desktop") } }
                targets.named("jvm") { attributes { attribute(kind, "server") } }
                js { nodejs() }
            """);
        File.AppendAllText(build, "\ntasks.named<Jar>(\"jvmJar\") { archiveFileName = \"shared-desktop.jar\" }\ntasks.named<Jar>(\"desktopJar\") { archiveFileName = \"shared-jvm.jar\" }\n");
        Edit(Path.Combine(root, "consumer", "build.gradle.kts"), "implementation(project(\":shared\"))",
            "implementation(project(\":shared\")) { attributes { attribute(Attribute.of(\"example.kind\", String::class.java), \"desktop\") } }");
        using KotlinImportTests.Repository repository = new KotlinImportTests.Repository("500 Internal Server Error");
        string address = repository.Url;
        await InSessionAsync(root, async (session, cancel) =>
        {
            WorkspaceSnapshot online = (await session.OpenAsync(root, cancel))!;
            Assert.All(online.Modules, module => Assert.Null(module.Problem));
            JvmClasspathEntry used = Assert.Single(online.Module("consumer")!.SourceSet("main")!.CompileClasspath, entry => entry.MadeBy is not null);
            Assert.Equal(("compileKotlinDesktop", "desktop", "shared-jvm.jar"), (used.MadeBy!.Name, used.MadeBy.Target, Path.GetFileName(used.Path)));
            JvmPlatforms before = online.Module("shared")!.Platforms!;
            Assert.Equal("desktop js jvm wasmJs", Targets(before, "commonMain"));
            Assert.Contains("shared-desktop.jar", File.ReadAllText(build), StringComparison.Ordinal);

            Edit(settings, "mavenCentral() } }\nrootProject", $"mavenCentral(); maven(\"{address.Replace("//", "//someone:hunter2@")}kept\") {{ isAllowInsecureProtocol = true }} }} }}\ngradle.startParameter.isOffline = true\nrootProject");
            Edit(build, "jvmMain.dependencies { ", "jvmMain.dependencies { implementation(\"example.none:absent:1.0\"); ");
            WorkspaceSnapshot offline = (await session.RefreshAsync(root, cancel))!;
            JvmModule module = offline.Module("shared")!;
            JvmPlatforms shared = module.Platforms!;
            JvmUnresolvedEntry gap = Assert.Single(Set(shared, "jvmMain").Unresolved);
            Assert.Equal("example.none:absent:1.0", gap.Coordinates);
            Assert.Contains("offline", gap.Why, StringComparison.Ordinal);
            Assert.Contains("example.none:absent:1.0", module.Problem, StringComparison.Ordinal);
            // The rest is as it was, and a set of another target lacks nothing.
            Assert.Equal(Libraries(before, "jvmMain"), Libraries(shared, "jvmMain"));
            Assert.Contains("commons-io:commons-io:2.16.1", Libraries(shared, "jvmMain"));
            Assert.Equal(Libraries(before, "jsMain"), Libraries(shared, "jsMain"));
            Assert.Empty(Set(shared, "jsMain").Unresolved);
            Assert.False(offline.IsPartlyOld);

            // Online again, its repository is one that fails and has a password in its address, which Gradle's words have too.
            Edit(settings, "gradle.startParameter.isOffline = true\n", "");
            JvmPlatforms unreachable = (await session.RefreshAsync(root, cancel))!.Module("shared")!.Platforms!;
            gap = Assert.Single(Set(unreachable, "jvmMain").Unresolved);
            Assert.Contains($"{address}kept/example/none/absent/1.0/absent-1.0.pom", gap.Why, StringComparison.Ordinal);
            Assert.Contains("500", gap.Why, StringComparison.Ordinal);
            Assert.Equal(Libraries(before, "jvmMain"), Libraries(unreachable, "jvmMain"));

            // A plugin there is no such version of: the import fails by its name, and what was good stands, and is said to be old.
            WorkspaceSnapshot good = session.State.Current!;
            Edit(Path.Combine(root, "build.gradle.kts"), "kotlin(\"multiplatform\") version \"2.4.20\"", "kotlin(\"multiplatform\") version \"2.4.9999\"");
            ProjectHostFailed failed = await Assert.ThrowsAsync<ProjectHostFailed>(() => session.RefreshAsync(root, cancel));
            Assert.Contains("org.jetbrains.kotlin.multiplatform", failed.Reason, StringComparison.Ordinal);
            Assert.Contains("2.4.9999", failed.Reason, StringComparison.Ordinal);
            Assert.Same(good, session.State.Current);
            Assert.True(session.State.IsStale);
        }, secret: ("hunter2", address));
    }

    // ---- Android

    [Fact]
    public async Task AnAndroidModuleIsReadInTheVariantTheServerWouldTake()
    {
        string root = Copy(Android), sdk = Sdk();
        await ImportedAsync(root, imported =>
        {
            WorkspaceSnapshot snapshot = imported.Snapshot;
            Assert.All(snapshot.Modules, module => Assert.Null(module.Problem));
            JvmPlatforms app = snapshot.Module("app")!.Platforms!, library = snapshot.Module("library")!.Platforms!;
            Assert.Null(snapshot.AndroidVariant);
            Assert.Equal(["freeDebug", "freeRelease", "paidDebug", "paidRelease"], app.Android!.Variants.Order(StringComparer.Ordinal));
            Assert.Equal(("freeDebug", JvmOptionOrigin.Inferred, "9.5.3"), (app.Android.Selected, app.Android.SelectedBy, app.Android.PluginVersion));
            Assert.Equal(("debug", JvmOptionOrigin.Effective), (library.Android!.Selected, library.Android.SelectedBy));
            Assert.Equal([new("android", "androidJvm")], app.Targets);
            Assert.Equal(["freeDebug", "freeDebugAndroidTest", "freeDebugUnitTest"], app.SourceSets.Select(set => set.Name).Order(StringComparer.Ordinal));
            Assert.All(app.Compilations, one => Assert.Equal(("android", "freeDebug"), (one.Key.Target, one.Key.Variant)));
            SamePath(sdk, app.Android.Sdk);
            SamePath(Path.Combine(sdk, "platforms", "android-36", "android.jar"), app.Android.BootClasspath![0]);
            Assert.All(app.Android.BootClasspath, path => Assert.True(File.Exists(path), path));

            IReadOnlyList<string> libraries = Libraries(app, "freeDebug");
            Assert.Contains("commons-io:commons-io:2.16.1", libraries);
            Assert.Contains("androidx.tracing:tracing:1.2.0", libraries);
            Assert.DoesNotContain(libraries, one => one.Contains("commons-lang3", StringComparison.Ordinal) || one.Contains("commons-codec", StringComparison.Ordinal));
            JvmSourceSet main = Set(app, "freeDebug");
            Assert.Equal((library.SourceSet(new(snapshot.Module("library")!.Key, "debug"))!.Key, new(snapshot.Module("library")!.Key, "compileDebugKotlin", "android", "debug")), Of(main, "library"));
            // Written by a task, there yet or not, and known by it.
            JvmGenerator made = Assert.Single(main.Generators, generator => generator.Producers.Contains(":app:generateFreeDebugMade"));
            Assert.Contains(main.Roots, folder => folder.Kind == JvmSourceKind.Generated && PathNames.Same(folder.Path, made.Path));
            Assert.False(Directory.Exists(made.Path));
            JvmGenerator resources = Assert.Single(main.Kotlin!.Made);
            Assert.Equal(("R.jar", ":app:processFreeDebugResources"), (Path.GetFileName(resources.Path), Assert.Single(resources.Producers)));
            Assert.Contains(main.CompileClasspath, entry => PathNames.Same(entry.Path, resources.Path));
            // A library has the classes of its own resources too, by another task.
            JvmSourceSet mainOfLibrary = Set(library, "debug");
            JvmGenerator listed = Assert.Single(mainOfLibrary.Kotlin!.Made);
            Assert.Equal(("R.jar", ":library:generateDebugRFile"), (Path.GetFileName(listed.Path), Assert.Single(listed.Producers)));
            Assert.Contains(mainOfLibrary.CompileClasspath, entry => PathNames.Same(entry.Path, listed.Path));
            Assert.Contains(main.Generators, generator => generator.Producers.Contains(":app:generateFreeDebugBuildConfig"));
            foreach (string folder in new[] { "main", "free", "debug", "freeDebug" })
                Assert.Contains(main.Roots, at => at.Kind == JvmSourceKind.MainKotlin && PathNames.Same(at.Path, Path.Combine(root, "app", "src", folder, "kotlin")));
            NothingOf("paid", "freeDebug", app);
            NothingOf("release", "debug", app, library);

            // A test sees what the same variant's main keeps to itself, in an application and in a library.
            Assert.Equal("freeDebug", Friends(app, "freeDebugUnitTest"));
            Assert.Equal("freeDebug", Friends(app, "freeDebugAndroidTest"));
            Assert.Equal("debug", Friends(library, "debugUnitTest"));
            Assert.Equal("debug", Friends(library, "debugAndroidTest"));
            Assert.Equal("", Friends(app, "freeDebug"));
            Assert.Equal("", Friends(library, "debug"));
            Assert.All(app.Compilations.Concat(library.Compilations).Where(one => one.IsTest && one.Language == "kotlin"), one => Assert.NotEmpty(Assert.Single(one.Kotlin!.Friends!).Sets));
            Assert.Contains("junit:junit:4.13.2", Libraries(app, "freeDebugUnitTest"));
            Assert.DoesNotContain("junit:junit:4.13.2", libraries);
            JvmCompilation own = Assert.Single(app.Compilations, one => one.Key == main.Kotlin.Compile);
            Assert.Equal(("compileFreeDebugKotlin", "11", "2.2.10"), (own.Key.Name, own.Kotlin!.JvmTarget, own.Kotlin.PluginVersion));

            Assert.True(imported.Kept.Current);
            EffectiveContexts.Same(EffectiveContexts.Of(snapshot), EffectiveContexts.Of(imported.Kept.Snapshot));
        }, async _ =>
        {
            await WrittenAsTheExampleAsync(root, "app", "partial-target-android.json");
            await AsBeforeAsync(root, "android");
        });
    }

    /// <summary>The variant is asked for in the project's own file: it is read in place of the rule's, a change to it is an import, by the cache and by the
    /// watcher, and nothing of the one before is left; what is no variant is said, with those there are, and none is read in its place.</summary>
    [Fact]
    public async Task TheVariantAskedForIsReadAndNothingOfTheOneBefore()
    {
        string root = Copy(Android), library = Path.Combine(root, "library", "build.gradle.kts"), good = File.ReadAllText(library);
        void Ask(string value) => Write(root, ".wayfarer/project.json", $$"""{ "schema": 2, "androidVariant": {{value}}, "custom": { "kept": true } }""");
        Ask("\"paidRelease\"");
        await InSessionAsync(root, async (session, cancel) =>
        {
            void Paid(WorkspaceSnapshot snapshot, JvmOptionOrigin of = JvmOptionOrigin.Declared)
            {
                JvmPlatforms app = snapshot.Module("app")!.Platforms!, used = snapshot.Module("library")!.Platforms!;
                Assert.Equal(("paidRelease", "paidRelease", of), (snapshot.AndroidVariant, app.Android!.Selected, app.Android.SelectedBy));
                Assert.Equal(("release", JvmOptionOrigin.Effective), (used.Android!.Selected, used.Android.SelectedBy));
                Assert.Contains("org.apache.commons:commons-lang3:3.17.0", Libraries(app, "paidRelease"));
                Assert.Contains("commons-codec:commons-codec:1.17.1", Libraries(app, "paidRelease"));
                Assert.DoesNotContain("commons-io:commons-io:2.16.1", Libraries(app, "paidRelease"));
                Assert.Contains(Set(app, "paidRelease").Generators, generator => generator.Producers.Contains(":app:generatePaidReleaseMade"));
                Assert.Equal("release", Of(Set(app, "paidRelease"), "library").Set?.Name);
                NothingOf("free", "paidRelease", app);
                NothingOf("debug", "release", app, used);
            }
            WorkspaceSnapshot paid = (await session.OpenAsync(root, cancel))!;
            Assert.All(paid.Modules, module => Assert.Null(module.Problem));
            Paid(paid);
            await session.WhenWrittenAsync();
            string cache = Path.Combine(root, ".state", WorkspaceModelCache.FileName);
            ProjectHostImporter importer = new();
            CachedWorkspaceModel Kept() => WorkspaceModelCache.Read(cache, root, system => importer.SettingsOf(root, system))!;
            Assert.True(Kept().Current);
            Paid(Kept().Snapshot);

            // Another variant, asked for in the file: the watcher says so, and what is kept is no longer the project's.
            TaskCompletionSource changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
            using (BuildInputWatcher watcher = new(paid, TimeSpan.FromMilliseconds(20)))
            {
                watcher.Changed += () => changed.TrySetResult();
                Ask("\"freeDebug\"");
                await changed.Task.WaitAsync(TimeSpan.FromSeconds(30) * TestRun.TimeScale, cancel);
            }
            Assert.False(Kept().Current);
            // The library cannot be configured as it is asked for: what is kept of the one before is not this variant's.
            File.WriteAllText(library, good + "\nerror(\"broken\")\n");
            WorkspaceSnapshot broken = (await session.RefreshAsync(root, cancel))!;
            Assert.NotNull(broken.Module("library")!.Problem);
            Assert.Null(broken.Module("library")!.Platforms);
            Assert.Equal("freeDebug", broken.Module("app")!.Platforms?.Android!.Selected);
            NothingOf("paid", "freeDebug", broken.Module("app")!.Platforms!);
            File.WriteAllText(library, good);
            WorkspaceSnapshot free = (await session.RefreshAsync(root, cancel))!;
            await session.WhenWrittenAsync();
            Assert.True(Kept().Current);
            foreach (WorkspaceSnapshot snapshot in new[] { free, Kept().Snapshot })
            {
                JvmPlatforms app = snapshot.Module("app")!.Platforms!, used = snapshot.Module("library")!.Platforms!;
                Assert.Equal(("freeDebug", JvmOptionOrigin.Declared, "debug"), (app.Android!.Selected, app.Android.SelectedBy, used.Android!.Selected));
                Assert.Contains("commons-io:commons-io:2.16.1", Libraries(app, "freeDebug"));
                Assert.DoesNotContain("commons-codec:commons-codec:1.17.1", Libraries(app, "freeDebug"));
                NothingOf("paid", "freeDebug", app);
                NothingOf("release", "debug", app, used);
            }
            // The same variant asked for and the library broken: what was good of it is kept, and said to be old.
            File.WriteAllText(library, good + "\nerror(\"broken\")\n");
            broken = (await session.RefreshAsync(root, cancel))!;
            Assert.True(broken.IsPartlyOld);
            Assert.Equal("debug", broken.Module("library")!.Platforms?.Android!.Selected);
            Assert.NotNull(broken.Module("library")!.Problem);
            File.WriteAllText(library, good);

            foreach ((string value, string said) in new[]
            {
                ("\"paidReleese\"", "no variant is called paidReleese: there are freeDebug, paidDebug, freeRelease, paidRelease"),
                ("[\"paidRelease\"]", "androidVariant in .wayfarer/project.json is not the name of a variant, but a list"),
            })
            {
                Ask(value);
                WorkspaceSnapshot none = (await session.RefreshAsync(root, cancel))!;
                JvmModule app = none.Module("app")!;
                Assert.Equal(said, app.Platforms!.Android!.Unselected);
                Assert.Contains(said, app.Platforms.Problems);
                Assert.Null(app.Problem);
                Assert.Equal((null, null, 4), (app.Platforms.Android.Selected, app.Platforms.Android.SelectedBy, app.Platforms.Android.Variants.Count));
                Assert.Empty(app.Platforms.SourceSets);
                Assert.Empty(app.Platforms.Compilations);
                Assert.Empty(none.Module("library")!.Platforms!.SourceSets);
                Assert.NotNull(app.Platforms.Android.BootClasspath);
            }

            // Android's plugin of a version there is none of.
            Ask("\"freeDebug\"");
            WorkspaceSnapshot last = (await session.RefreshAsync(root, cancel))!;
            Assert.Null(last.Module("app")!.Problem);
            Edit(Path.Combine(root, "build.gradle.kts"), "id(\"com.android.application\") version \"9.5.3\"", "id(\"com.android.application\") version \"9.5.9999\"");
            ProjectHostFailed failed = await Assert.ThrowsAsync<ProjectHostFailed>(() => session.RefreshAsync(root, cancel));
            Assert.Contains("com.android.application", failed.Reason, StringComparison.Ordinal);
            Assert.Contains("9.5.9999", failed.Reason, StringComparison.Ordinal);
            Assert.Same(last, session.State.Current);
            Assert.True(session.State.IsStale);
        });
    }

    /// <summary>Without an SDK the variants, folders and libraries are read all the same, and the boot classpath is not known, for that reason. It is
    /// so too where the libraries of one are not to be had, which is a gap with its reason.</summary>
    [Fact]
    public async Task WithoutAnSdkAllElseOfAnAndroidModuleIsRead()
    {
        string root = WorkspaceImportTests.Copy(Android), empty = TestFolders.Create("wayfarer-no-sdk-");
        string[] names = ["ANDROID_HOME", "ANDROID_SDK_ROOT"];
        string?[] before = [.. names.Select(Environment.GetEnvironmentVariable)];
        await WorkspaceImportTests.EndAllHostsAsync();
        try
        {
            foreach (string name in names) Environment.SetEnvironmentVariable(name, null);
            Edit(Path.Combine(root, "settings.gradle.kts"), "rootProject.name", "gradle.startParameter.isOffline = true\nrootProject.name");
            Edit(Path.Combine(root, "app", "build.gradle.kts"), "    debugImplementation(", "    implementation(\"example.none:absent:1.0\")\n    debugImplementation(");
            ConcurrentQueue<string> said = [];
            await InSessionAsync(root, async (session, cancel) =>
            {
                JvmModule module = (await session.OpenAsync(root, cancel))!.Module("app")!;
                JvmPlatforms app = module.Platforms!;
                Assert.Equal((null, null, "no Android SDK is found: set ANDROID_HOME, or sdk.dir in local.properties"), (app.Android!.Sdk, app.Android.BootClasspath, app.Android.Unknown));
                // Android's plugin says so to the first that asks alone.
                Assert.Equal((null, app.Android.Unknown), (session.State.Current!.Module("library")!.Platforms!.Android!.Sdk, session.State.Current.Module("library")!.Platforms!.Android!.Unknown));
                Assert.Contains(app.Problems, words => words.Contains("the boot classpath of Android is not known: no Android SDK is found", StringComparison.Ordinal));
                Assert.Null(module.Problem);
                Assert.Equal(("freeDebug", 4), (app.Android.Selected, app.Android.Variants.Count));
                JvmSourceSet main = Set(app, "freeDebug");
                Assert.Contains(main.Generators, generator => generator.Producers.Contains(":app:generateFreeDebugMade"));
                Assert.Contains(main.Roots, folder => folder.Kind == JvmSourceKind.MainKotlin && PathNames.Same(folder.Path, Path.Combine(root, "app", "src", "free", "kotlin")));
                Assert.Contains("commons-io:commons-io:2.16.1", Libraries(app, "freeDebug"));
                Assert.Equal("debug", Of(main, "library").Set?.Name);
                JvmUnresolvedEntry gap = Assert.Single(main.Unresolved);
                Assert.Equal("example.none:absent:1.0", gap.Coordinates);
                Assert.Contains("offline", gap.Why, StringComparison.Ordinal);
                Assert.Contains(app.Problems, words => words.Contains("example.none:absent:1.0", StringComparison.Ordinal));
                Assert.Empty(Set(session.State.Current!.Module("library")!.Platforms!, "debug").Unresolved);

                // An SDK that lacks the platform is told from none.
                Write(root, "local.properties", $"sdk.dir={empty.Replace('\\', '/')}\n");
                // Neither the build nor a lack of a network keeps the plugin from fetching what is lacking: it is not asked.
                Edit(Path.Combine(root, "settings.gradle.kts"), "gradle.startParameter.isOffline = true\n", "");
                Edit(Path.Combine(root, "app", "build.gradle.kts"), "    implementation(\"example.none:absent:1.0\")\n", "");
                Edit(Path.Combine(root, "gradle.properties"), "android.builder.sdkDownload=false", "");
                JvmAndroid lacking = (await session.RefreshAsync(root, cancel))!.Module("app")!.Platforms!.Android!;
                Assert.Null(lacking.BootClasspath);
                Assert.Contains("lacks the platform android-36", lacking.Unknown, StringComparison.Ordinal);
                Assert.Empty(Directory.EnumerateFileSystemEntries(empty));
                Assert.NotEmpty(session.State.Current!.Module("app")!.Platforms!.SourceSets);
                // What Gradle writes may come after the import has ended.
                await Wait.UntilAsync(() => said.Any(line => line.Contains("lacks the platform android-36", StringComparison.Ordinal)), "the lack to be said", () => string.Join('\n', said));
                // The plugin looks for its SDK as each Java compile's arguments are asked for, which Java's view of a module did before there were platforms. These add nothing to
                // that: of each look there are two lines here, the import's and the host's own.
                Assert.Equal(2 * session.State.Current.Modules.Sum(one => one.Compilations.Count), said.Count(line => line.StartsWith("Checking the license for package Android SDK Platform 36", StringComparison.Ordinal)));
            }, heard: said);
        }
        finally
        {
            for (int at = 0; at < names.Length; at++) Environment.SetEnvironmentVariable(names[at], before[at]);
            TestFolders.Delete(empty);
        }
    }

    /// <summary>Each of what may ask for a variant, as the Kotlin server has them, before the next; a name that no variant has is a problem and no guess
    /// is made in its place, nor where a library alone has it; and a word that is no name is nowhere.</summary>
    [Fact]
    public async Task TheFirstThatAsksForAVariantHasIt()
    {
        string root = Copy(Android), properties = Path.Combine(root, "gradle.properties"), own = File.ReadAllText(properties), asks = Path.Combine(root, ".wayfarer", "project.json");
        const string Preferred = "LSP_ANDROID_VARIANT", There = ": there are freeDebug, paidDebug, freeRelease, paidRelease";
        string? before = Environment.GetEnvironmentVariable(Preferred);
        void Ask(string name) => Write(root, ".wayfarer/project.json", $$"""{ "schema": 2, "androidVariant": "{{name}}" }""");
        void Say(params string[] lines) => File.WriteAllText(properties, own + string.Join("\n", lines) + "\n");
        await WorkspaceImportTests.EndAllHostsAsync();
        try
        {
            Environment.SetEnvironmentVariable(Preferred, "freeDebug");
            Ask("paidRelease");
            Say("lsp.android.variant=paidDebug", "systemProp.lsp.android.variant=freeRelease");
            await InSessionAsync(root, async (session, cancel) =>
            {
                static void Is(WorkspaceSnapshot snapshot, string variant, string by)
                {
                    JvmPlatforms app = snapshot.Module("app")!.Platforms!, library = snapshot.Module("library")!.Platforms!;
                    Assert.Equal((variant, JvmOptionOrigin.Declared, by, null), (app.Android!.Selected, app.Android.SelectedBy, app.Android.Asked, app.Android.Unselected));
                    Assert.Empty(app.Problems);
                    Assert.Contains(app.SourceSets, set => set.Name == variant);
                    Assert.Equal((variant[4..].ToLowerInvariant(), JvmOptionOrigin.Effective, null), (library.Android!.Selected, library.Android.SelectedBy, library.Android.Asked));
                }
                static void None(WorkspaceSnapshot snapshot, string said, string by, bool isAbsent = true)
                {
                    foreach (JvmModule module in snapshot.Modules.Where(module => module.Platforms is not null))
                    {
                        JvmPlatforms platforms = module.Platforms!;
                        Assert.Equal((null, null, by, said), (platforms.Android!.Selected, platforms.Android.SelectedBy, platforms.Android.Asked, platforms.Android.Unselected));
                        Assert.Equal(isAbsent, platforms.Android.IsAbsent);
                        Assert.Contains(said, platforms.Problems);
                        Assert.Empty(platforms.SourceSets);
                        Assert.Empty(platforms.Compilations);
                        Assert.NotEmpty(platforms.Android.Variants);
                        Assert.Null(module.Problem);
                    }
                    Assert.Equal(2, snapshot.Modules.Count(module => module.Platforms is not null));
                }
                async Task<WorkspaceSnapshot> AgainAsync() => (await session.RefreshAsync(root, cancel))!;

                Is((await session.OpenAsync(root, cancel))!, "paidRelease", "request");
                // A name of the library's alone: the application has no such, and what it has is not guessed.
                Ask("release");
                None(await AgainAsync(), "no variant is called release" + There, "request");
                File.Delete(asks);
                Is(await AgainAsync(), "paidDebug", "gradleProperty");
                Say("systemProp.lsp.android.variant=freeRelease");
                Is(await AgainAsync(), "freeRelease", "systemProperty");
                Say();
                Is(await AgainAsync(), "freeDebug", "environment");
                Say("lsp.android.variant=paidReleese");
                None(await AgainAsync(), "no variant is called paidReleese, which the Gradle property lsp.android.variant asks for" + There, "gradleProperty");
                Say("systemProp.lsp.android.variant=paid?token\\=hunter2");
                None(await AgainAsync(), "what is asked for is no variant's name, which the system property lsp.android.variant asks for", "systemProperty", isAbsent: false);
            }, secret: ("hunter2", "which the system property lsp.android.variant asks for"));
        }
        finally
        {
            Environment.SetEnvironmentVariable(Preferred, before);
            await WorkspaceImportTests.EndAllHostsAsync();
        }
    }

    /// <summary>No configuration of a variant that is not read is resolved, by what Gradle itself says it resolves. Two applications that are compiled with
    /// different variants of a library leave it with none. What cannot be asked, for a failure of the build's or for want of the project's lock, leaves it so
    /// too, with the reason and without the secrets in the build's words.</summary>
    [Fact]
    public async Task ALibraryHasTheVariantItsUsersAgreeOnOrNone()
    {
        const string Words = "the catalog https://host.invalid/catalog?token=hunter2 is not read with -Ppassword=hunter2, api.key: hunter2";
        ConcurrentQueue<string> said = [];
        string root = Copy(Android), build = Path.Combine(root, "build.gradle.kts"), app = Path.Combine(root, "app", "build.gradle.kts"), own = File.ReadAllText(app), resolved = Path.Combine(root, "resolved.txt");
        File.AppendAllText(build, """

            gradle.addListener(object : org.gradle.api.artifacts.DependencyResolutionListener {
                override fun beforeResolve(dependencies: ResolvableDependencies) { synchronized(this) { file("resolved.txt").appendText(dependencies.path + "\n") } }
                override fun afterResolve(dependencies: ResolvableDependencies) { }
            })
            """);
        await InSessionAsync(root, async (session, cancel) =>
        {
            WorkspaceSnapshot one = (await session.OpenAsync(root, cancel))!;
            Assert.Equal(("freeDebug", "debug"), (one.Module("app")!.Platforms!.Android!.Selected, one.Module("library")!.Platforms!.Android!.Selected));
            Told(one, isRead: true);
            string[] asked = [.. File.ReadAllLines(resolved).Distinct()];
            foreach (string there in new[] { ":app:freeDebugCompileClasspath", ":app:freeDebugUnitTestCompileClasspath", ":library:debugCompileClasspath" })
                Assert.Contains(asked, path => path.StartsWith(there, StringComparison.Ordinal));
            // The processor path of every Java compile is one of its settings, and was read of each before there were variants here.
            Assert.All(asked.Where(path => !path.EndsWith("AnnotationProcessorClasspath", StringComparison.Ordinal)), path => Assert.False(path.Contains("paid", StringComparison.OrdinalIgnoreCase) || path.Contains("release", StringComparison.OrdinalIgnoreCase), string.Join(" ", asked)));

            // The application's script is wrong: which library it uses is not known, and what was good stands, all of it and said to be old. Nothing of it is guessed.
            const string Broken = "whether what could not be configured is compiled with a variant of it is not known: :app";
            File.WriteAllText(app, own + $"\nerror(\"{Words}\")\n");
            JvmAndroid alone = (await new ProjectHostImporter().EvaluateAsync(root, 1, cancel)).Snapshot.Module("library")!.Platforms!.Android!;
            Assert.Equal((null, null, Broken), (alone.Selected, alone.SelectedBy, alone.Unselected));
            WorkspaceSnapshot wrong = (await session.RefreshAsync(root, cancel))!;
            Assert.True(wrong.Module("app")!.Failed && wrong.IsPartlyOld);
            foreach ((string module, string variant) in new[] { ("app", "freeDebug"), ("library", "debug") })
            {
                JvmPlatforms kept = wrong.Module(module)!.Platforms!;
                Assert.Equal((variant, true), (kept.Android!.Selected, kept.IsRetained));
                Assert.NotEmpty(Set(kept, variant).CompileClasspath);
            }
            // The build's own words are the module's problem, and are shown and kept without what may be a secret.
            await session.WhenWrittenAsync();
            foreach (string text in new[] { wrong.Module("app")!.Problem!, File.ReadAllText(Path.Combine(root, ".state", WorkspaceModelCache.FileName)) })
            {
                Assert.Contains("the catalog https://host.invalid/catalog is not read with -Ppassword=(withheld), api.key: (withheld)", text, StringComparison.Ordinal);
                Assert.DoesNotContain("hunter2", text, StringComparison.Ordinal);
            }
            File.WriteAllText(app, own);

            void Unselected(WorkspaceSnapshot snapshot, params string[] reasons)
            {
                Assert.All(snapshot.Modules, module => Assert.Null(module.Problem));
                JvmPlatforms library = snapshot.Module("library")!.Platforms!, used = snapshot.Module("app")!.Platforms!;
                Assert.Equal((null, null), (library.Android!.Selected, library.Android.SelectedBy));
                Assert.All(reasons, words => Assert.Contains(words, library.Android.Unselected, StringComparison.Ordinal));
                Assert.Contains(library.Android.Unselected!, library.Problems);
                Assert.Empty(library.SourceSets);
                Assert.Equal(["debug", "release"], library.Android.Variants);
                // What uses it is read all the same, and names no compilation of it that there is none of.
                Assert.Equal("freeDebug", used.Android!.Selected);
                Assert.Contains("commons-io:commons-io:2.16.1", Libraries(used, "freeDebug"));
                Assert.All(Set(used, "freeDebug").CompileClasspath, entry => Assert.Null(entry.MadeBy));
                Told(snapshot, isRead: false);
            }

            // Nor is the Kotlin server told of any variant of it: a gap has the reason and who uses it. Where one is selected there is its module, and no such gap.
            void Told(WorkspaceSnapshot snapshot, bool isRead)
            {
                KotlinProjection made = KotlinWorkspaceModels.Of(snapshot.Queries);
                string text = System.Text.Json.JsonSerializer.Serialize(made.Workspace, KotlinWorkspace.Json);
                Assert.Contains(made.Workspace!.Modules, module => module.Name == "app.freeDebug");
                Assert.Equal(isRead, made.Workspace.Modules.Any(module => module.Name.StartsWith("library.", StringComparison.Ordinal)));
                Assert.Equal(isRead, text.Contains("/library/", StringComparison.Ordinal));
                Assert.Equal(isRead ? 0 : 1, made.Gaps.Count(gap => gap.Module.Path == ":library" && gap.Why.StartsWith("no variant of it is selected", StringComparison.Ordinal) && gap.Why.Contains(":app", StringComparison.Ordinal)));
                Assert.Equal(isRead ? 0 : 1, made.Gaps.Count(gap => gap.Of == "app:freeDebug" && gap.Why.StartsWith("full.jar on its classpath is not known", StringComparison.Ordinal)));
            }

            Edit(Path.Combine(root, "settings.gradle.kts"), "include(\"app\", \"library\")", "include(\"app\", \"library\", \"other\")");
            Write(root, "other/build.gradle.kts", """
                plugins { id("com.android.application") }
                android { namespace = "example.other"; compileSdk = 36; buildToolsVersion = "36.0.0"; defaultConfig { minSdk = 26 } }
                androidComponents { beforeVariants(selector().withBuildType("debug")) { it.enable = false } }
                dependencies { implementation(project(":library")) }
                """);
            WorkspaceSnapshot two = (await session.RefreshAsync(root, cancel))!;
            Assert.Equal("release", two.Module("other")!.Platforms!.Android!.Selected);
            Unselected(two, ":app", "debug", ":other", "release");
            // Those that agree: it is theirs.
            Edit(Path.Combine(root, "other", "build.gradle.kts"), "withBuildType(\"debug\")", "withBuildType(\"release\")");
            two = (await session.RefreshAsync(root, cancel))!;
            Assert.Equal(("debug", "debug", JvmOptionOrigin.Effective), (two.Module("other")!.Platforms!.Android!.Selected, two.Module("library")!.Platforms!.Android!.Selected, two.Module("library")!.Platforms!.Android!.SelectedBy));
            Edit(Path.Combine(root, "settings.gradle.kts"), ", \"other\"", "");

            File.WriteAllText(app, own + $$"""

                System.err.println("signed in: {{Words}}")
                configurations.matching { it.name == "freeDebugCompileClasspath" }.configureEach {
                    withDependencies { error("{{Words}}") }
                }
                """);
            // Of a failure the kind alone is said: the build's words may have anything in them. What cannot be asked is lost by itself.
            WorkspaceSnapshot failed = (await session.RefreshAsync(root, cancel))!;
            JvmPlatforms of = failed.Module("library")!.Platforms!, used = failed.Module("app")!.Platforms!;
            Assert.Equal((null, null, "which variant of it :app is compiled with is not known: it could not be asked (IllegalStateException)"), (of.Android!.Selected, of.Android.SelectedBy, of.Android.Unselected));
            Assert.Equal("freeDebug", used.Android!.Selected);
            Assert.StartsWith("its libraries could not be resolved", Assert.Single(Set(used, "freeDebug").Unresolved).Why, StringComparison.Ordinal);
            Assert.Contains(Set(used, "freeDebug").Roots, at => PathNames.Same(at.Path, Path.Combine(root, "app", "src", "free", "kotlin")));

            // The project's lock is refused to Wayfarer alone: nothing is tried without it.
            File.WriteAllText(app, "import java.lang.reflect.InvocationTargetException\nimport java.lang.reflect.Proxy\n" + own + """

                run {
                    var type: Class<*>? = project.javaClass
                    while (type != null && type.declaredFields.none { it.name == "owner" }) type = type.superclass
                    val field = type!!.getDeclaredField("owner").apply { isAccessible = true }
                    val owner = field.get(project)
                    val every = generateSequence<Class<*>>(owner.javaClass) { it.superclass }.flatMap { it.interfaces.asSequence() }.toList().toTypedArray()
                    field.set(project, Proxy.newProxyInstance(owner.javaClass.classLoader, every) { _, method, arguments ->
                        if (method.name == "applyToMutableState" && Throwable().stackTrace.any { it.className == "wayfarer.gradle.StateLock" }) throw UnsupportedOperationException("no lock")
                        try { method.isAccessible = true; method.invoke(owner, *(arguments ?: arrayOf())) } catch (failure: InvocationTargetException) { throw failure.targetException }
                    })
                }
                """);
            File.Delete(resolved);
            Unselected((await session.RefreshAsync(root, cancel))!, ":app", "could not be asked (UnsupportedOperationException)");
        }, secret: ("hunter2", "UnsupportedOperationException"), heard: said);
        Assert.Contains(said, line => line.Contains("signed in: the catalog https://host.invalid/catalog is not read with -Ppassword=(withheld), api.key: (withheld)", StringComparison.Ordinal));
    }

    /// <summary>What an import has is the same with the configuration cache on, which an import leaves alone, and with projects configured at the same time.</summary>
    [Theory]
    [InlineData(Android, "app")]
    [InlineData(Multiplatform, "shared")]
    public async Task TheConfigurationCacheAndParallelProjectsChangeNothing(string fixture, string module)
    {
        string root = fixture == Android ? Copy(fixture) : WorkspaceImportTests.Copy(fixture), properties = Path.Combine(root, "gradle.properties"), own = File.Exists(properties) ? File.ReadAllText(properties) : "";
        File.WriteAllText(properties, own);
        await InSessionAsync(root, async (session, cancel) =>
        {
            WorkspaceSnapshot plain = (await session.OpenAsync(root, cancel))!;
            Assert.Empty(plain.Module(module)!.Platforms!.Problems);
            Assert.NotEmpty(plain.Module(module)!.Platforms!.SourceSets);
            foreach (string with in new[] { "org.gradle.configuration-cache=true", "org.gradle.parallel=true" })
            {
                File.WriteAllText(properties, $"{own}{with}\n");
                WorkspaceSnapshot again = (await session.RefreshAsync(root, cancel))!;
                Assert.All(again.Modules, one => Assert.Null(one.Problem));
                EffectiveContexts.Same(EffectiveContexts.Of(plain), EffectiveContexts.Of(again));
            }
        });
    }

    /// <summary>The Kotlin plugin writes the metadata of shared sets' libraries below <c>.kotlin</c>. Where that is a link to outside the build, nothing is written
    /// there, the shared sets say what they lack and why, and a set of one target has all it had.</summary>
    [Fact]
    public async Task NothingIsWrittenWhereAKotlinFolderThatIsALinkLeads()
    {
        string root = WorkspaceImportTests.Copy(Multiplatform), outside = TestFolders.Create("wayfarer-outside-"), folder = Path.Combine(root, ".kotlin");
        await InSessionAsync(root, async (session, cancel) =>
        {
            JvmPlatforms plain = (await session.OpenAsync(root, cancel))!.Module("shared")!.Platforms!;
            // It is there that an import writes, where it may.
            Assert.NotEmpty(Directory.EnumerateFiles(folder, "*.klib", SearchOption.AllDirectories));
            Assert.NotEmpty(Set(plain, "webMain").CompileClasspath);
            Directory.Delete(folder, recursive: true);
            KotlinExportWritingTests.MakeLink(folder, outside);
            JvmPlatforms linked = (await session.RefreshAsync(root, cancel))!.Module("shared")!.Platforms!;
            Assert.Empty(Directory.EnumerateFileSystemEntries(outside));
            foreach (string shared in new[] { "commonMain", "webMain" })
            {
                Assert.Empty(Set(linked, shared).CompileClasspath);
                Assert.Contains(Set(linked, shared).Unresolved, gap => gap.Why.Contains("the build's .kotlin folder is outside it, where an import writes nothing", StringComparison.Ordinal));
            }
            Assert.Contains(linked.Problems, said => said.Contains(".kotlin folder is outside it", StringComparison.Ordinal));
            foreach (string own in new[] { "jvmMain", "jsMain", "wasmJsMain" }) Assert.Equal(Libraries(plain, own), Libraries(linked, own));
            Directory.Delete(folder);
        });
        TestFolders.Delete(outside);
    }

    // ----

    /// <summary>What every consumer there is gets of the model, but the Kotlin server's projection, which is to have the platforms (<see cref="KotlinVariantTests"/>)
    /// and is an experiment of the tests': line by line what the commit before the import read them got of the same fixture (<see cref="ProductionView"/>).</summary>
    private static async Task AsBeforeAsync(string root, string name)
    {
        WorkspaceSnapshot snapshot = (await new ProjectHostImporter().EvaluateAsync(root, 1, TestContext.Current.CancellationToken)).Snapshot;
        Assert.Contains(snapshot.Modules, module => module.Platforms is { SourceSets.Count: > 0 });
        // What only the platforms are read by is counted apart, and is no input of anything that was.
        string[] platforms = [.. snapshot.BuildInputs.Where(input => input.IsPlatforms).Select(input => Path.GetRelativePath(root, input.Path).Replace('\\', '/'))];
        Assert.Equal(name == "android" ? [".wayfarer/project.json", "local.properties"] : [], platforms.Order(StringComparer.Ordinal));
        string[] before = await File.ReadAllLinesAsync(Repo.At("tests/fixtures/jvm/production", name + ".txt"), TestContext.Current.CancellationToken);
        Assert.Contains(before, line => line.StartsWith("server kotlin start: ", StringComparison.Ordinal) && line.Contains("initializationOptions", StringComparison.Ordinal));
        Assert.Contains(before, line => line.StartsWith("server java reload: ", StringComparison.Ordinal));
        Assert.Contains(before, line => line.StartsWith("tree <root>", StringComparison.Ordinal));
        EffectiveContexts.Same(before, await ProductionView.OfAsync(snapshot, snapshot.BuildInputs.Where(input => !input.IsPlatforms).Select(input => input.Path), TestContext.Current.CancellationToken));
    }

    /// <summary>The golden example is a target as the host writes it now: field by field what it has of an import that is made here.</summary>
    private static async Task WrittenAsTheExampleAsync(string root, string id, string example)
    {
        JvmProjectHost host = await ProjectHosts.ForAsync(root, TestContext.Current.CancellationToken);
        ConcurrentQueue<JsonElement> targets = [];
        JsonElement whole = await host.RequestAsync(HostProtocol.Import, new HostImportParams(root, 2, null, null, [], null, []), partial =>
        {
            if (partial.TryGetProperty("target", out JsonElement target)) targets.Enqueue(target.Clone());
        }, TestContext.Current.CancellationToken);
        JsonElement written = Assert.Single(targets, target => target.GetProperty("id").GetString() == id);
        if (Environment.GetEnvironmentVariable("WAYFARER_WRITE_EXAMPLE") is { Length: > 0 } to) await File.WriteAllTextAsync(Path.Combine(to, example), written.GetRawText());
        using JsonDocument golden = JsonDocument.Parse(await File.ReadAllTextAsync(ProjectHostTests.Example(example)));
        Dictionary<string, SortedSet<string>> expected = Fields(golden.RootElement.GetProperty("partial").GetProperty("target")), actual = Fields(written);
        foreach (string at in new[] { "", "/platforms", "/platforms/targets", "/platforms/sourceSets", "/platforms/sourceSets/kotlin", "/platforms/sourceSets/kotlin/friends", "/platforms/sourceSets/kotlin/owners",
            "/platforms/sourceSets/dependencyModules/compile", "/platforms/compilations", "/platforms/compilations/kotlin" })
        {
            Assert.True(actual.ContainsKey(at) && expected.ContainsKey(at), $"{at} is not in both");
        }
        foreach ((string at, SortedSet<string> fields) in actual)
            Assert.True(expected.TryGetValue(at, out SortedSet<string>? said) && said.SetEquals(fields), $"{example} has at '{at}' [{string.Join(" ", said ?? [])}], and the host writes [{string.Join(" ", fields)}]");
        // The whole answer's too, wherever it and its example both have something.
        using JsonDocument answer = JsonDocument.Parse(await File.ReadAllTextAsync(ProjectHostTests.Example("result-import.json")));
        expected = Fields(answer.RootElement.GetProperty("result"));
        actual = Fields(whole);
        Assert.Superset(new HashSet<string>(["", "/builds", "/importJvm", "/buildInputs", "/targets", "/targets/compilations"]), expected.Keys.Intersect(actual.Keys).ToHashSet());
        foreach ((string at, SortedSet<string> fields) in actual)
            Assert.True(!expected.TryGetValue(at, out SortedSet<string>? said) || said.SetEquals(fields), $"result-import.json has at '{at}' [{string.Join(" ", said ?? [])}], and the host writes [{string.Join(" ", fields)}]");
    }

    /// <summary>The fields of every object of a value by where it is, those of a list's as one.</summary>
    private static Dictionary<string, SortedSet<string>> Fields(JsonElement value)
    {
        Dictionary<string, SortedSet<string>> found = [];
        void Of(JsonElement one, string at)
        {
            if (one.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement item in one.EnumerateArray()) Of(item, at);
            }
            else if (one.ValueKind == JsonValueKind.Object)
            {
                SortedSet<string> fields = found.TryGetValue(at, out SortedSet<string>? known) ? known : found[at] = [];
                foreach (JsonProperty field in one.EnumerateObject())
                {
                    fields.Add(field.Name);
                    // Keyed by the option it is of.
                    if (field.Name != "origins") Of(field.Value, $"{at}/{field.Name}");
                }
            }
        }
        Of(value, "");
        return found;
    }

    private static JvmSourceSet Set(JvmPlatforms platforms, string name) => Assert.Single(platforms.SourceSets, set => set.Name == name);

    private static string Targets(JvmPlatforms platforms, string set) => string.Join(" ", platforms.TargetsOf(Set(platforms, set).Key).Select(target => target.Name).Order(StringComparer.Ordinal));

    private static string Refined(JvmPlatforms platforms, string set) => string.Join(" ", platforms.RefinedBy(Set(platforms, set).Key).Select(key => key.Name));

    /// <summary>The sets a set sees the internals of; one that is not known fails.</summary>
    private static string Friends(JvmPlatforms platforms, string set) => string.Join(" ", Set(platforms, set).Kotlin!.Friends.Select(friend => friend.Target!.Name).Order(StringComparer.Ordinal));

    private static IReadOnlyList<string> Libraries(JvmPlatforms platforms, string set)
    {
        string[] libraries = [.. Set(platforms, set).CompileClasspath.Select(entry => entry.Coordinates).OfType<string>()];
        Assert.NotEmpty(libraries);
        return libraries;
    }

    private static (JvmSourceSetKey? Set, JvmCompilationKey? MadeBy) Of(JvmSourceSet set, string module) =>
        Assert.Single(set.CompileClasspath, entry => entry.MadeBy?.Module.Path == ":" + module) is var entry ? (entry.Target, entry.MadeBy) : default;

    private static (string, JvmSourceKind)[] Roots(WorkspaceSnapshot snapshot, string module, string set) =>
        [.. Set(snapshot.Module(module)!.Platforms!, set).Roots.Select(root => (Path.GetRelativePath(snapshot.Module(module)!.Root, root.Path).Replace('\\', '/'), root.Kind)).OrderBy(root => root.Item1, StringComparer.Ordinal)];

    /// <summary>No path of a module's sets and compilations has a word in it, and some have another. The names of the variants there are do.</summary>
    private static void NothingOf(string word, string there, params JvmPlatforms[] of)
    {
        List<string> paths = [];
        void Walk(JsonNode? node)
        {
            if (node is JsonObject one) foreach ((_, JsonNode? value) in one) Walk(value);
            else if (node is JsonArray list) foreach (JsonNode? value in list) Walk(value);
            else if (node?.GetValueKind() == JsonValueKind.String && node.GetValue<string>() is var text && (text.Contains('/') || text.Contains('\\') || text.Contains(':'))) paths.Add(text);
        }
        foreach (JvmPlatforms platforms in of) Walk(JsonSerializer.SerializeToNode(new { platforms.SourceSets, platforms.Compilations }));
        Assert.Contains(paths, path => path.Contains(there, StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(paths, path => path.Contains(word, StringComparison.OrdinalIgnoreCase));
    }

    private static void SamePath(string expected, string? actual) => Assert.True(actual is not null && PathNames.Same(Path.GetFullPath(expected), Path.GetFullPath(actual)), $"{actual} is not {expected}");

    /// <summary>The SDK of the machine, by the variable or where Android Studio puts it; a test that needs it is skipped without. Nothing is installed.</summary>
    internal static string Sdk()
    {
        string?[] places = [Environment.GetEnvironmentVariable("ANDROID_HOME"), Environment.GetEnvironmentVariable("ANDROID_SDK_ROOT"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Android", "Sdk"), Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Android", "Sdk")];
        string? sdk = places.FirstOrDefault(place => !string.IsNullOrEmpty(place) && File.Exists(Path.Combine(place, "platforms", "android-36", "android.jar")));
        Assert.SkipWhen(sdk is null, "No Android SDK with platform android-36 is here: neither ANDROID_HOME nor Android Studio's folder has one.");
        return sdk!;
    }

    /// <summary>A copy that names the SDK in its own <c>local.properties</c>, so that no variable of the machine's matters.</summary>
    internal static string Copy(string fixture)
    {
        string sdk = Sdk(), root = WorkspaceImportTests.Copy(fixture);
        Write(root, "local.properties", $"sdk.dir={sdk.Replace('\\', '/')}\n");
        return root;
    }

    internal static void Edit(string file, string from, string to)
    {
        string text = File.ReadAllText(file).Replace("\r\n", "\n", StringComparison.Ordinal);
        Assert.Contains(from, text, StringComparison.Ordinal);
        File.WriteAllText(file, text.Replace(from, to, StringComparison.Ordinal));
    }

    internal static void Write(string root, string path, string text)
    {
        string full = Path.Combine(root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
    }

    private static async Task ImportedAsync(string root, Action<Imported> check, Func<string, Task> after)
    {
        string state = TestFolders.Create("wayfarer-variants-state-");
        await TrustedAsync(root, async said =>
        {
            ProjectHostImporter importer = new();
            WorkspaceCandidate candidate = await importer.EvaluateAsync(root, 1, TestContext.Current.CancellationToken);
            string cache = Path.Combine(state, WorkspaceModelCache.FileName);
            WorkspaceModelCache.Write(cache, candidate.Payload!);
            check(new(candidate.Snapshot, WorkspaceModelCache.Read(cache, root, system => importer.SettingsOf(root, system))!, File.ReadAllText(cache), [.. said]));
            await after(root);
        });
        TestFolders.Delete(state);
    }

    /// <summary>A folder open as the window has it, its model kept below <c>.state</c>; a secret of its build is in nothing that was said, shown or kept.</summary>
    private static Task InSessionAsync(string root, Func<WorkspaceImportSession, CancellationToken, Task> check, (string Secret, string Beside)? secret = null, ConcurrentQueue<string>? heard = null) => TrustedAsync(root, async said =>
    {
        string cache = Path.Combine(root, ".state", WorkspaceModelCache.FileName);
        using WorkspaceImportSession session = new(new ProjectHostImporter(), cache);
        session.Printed += output => said.Enqueue(output.Line);
        session.Stepped += step => said.Enqueue(step.Text);
        session.Prepared += snapshot =>
        {
            foreach (string line in EffectiveContexts.Of(snapshot).Concat(snapshot.Modules.Select(module => module.Problem ?? ""))) said.Enqueue(line);
        };
        await check(session, TestContext.Current.CancellationToken);
        await session.WhenWrittenAsync();
        if (secret is not var (password, beside)) return;
        // The cache write can finish before the Prepared callback publishes the final diagnostics.
        await Wait.UntilAsync(() => said.Any(line => line.Contains(beside, StringComparison.Ordinal)), "the variant diagnostic to be published");
        Assert.All(said, line => Assert.DoesNotContain(password, line, StringComparison.Ordinal));
        string kept = File.ReadAllText(cache);
        Assert.Contains(beside, kept, StringComparison.Ordinal);
        Assert.DoesNotContain(password, kept, StringComparison.Ordinal);
    }, heard);

    private static async Task TrustedAsync(string root, Func<ConcurrentQueue<string>, Task> run, ConcurrentQueue<string>? heard = null)
    {
        WorkspaceTrust.Trust(root);
        ConcurrentQueue<string> said = heard ?? [];
        void Log(int process, string line) => said.Enqueue(line);
        JvmProjectHost.ErrorLine += Log;
        try
        {
            await run(said);
        }
        finally
        {
            JvmProjectHost.ErrorLine -= Log;
            await ProjectHosts.ReleaseAsync(root);
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root) ?? root);
            TestFolders.Delete(root);
        }
    }
}
