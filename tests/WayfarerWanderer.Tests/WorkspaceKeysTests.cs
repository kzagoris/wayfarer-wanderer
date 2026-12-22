using System.Text.Json;
using System.Text.Json.Nodes;
using Passenger.Core;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>What tells the parts of a workspace apart, on answers of the project host made by hand: a composite whose root has a
/// project <c>tools</c>, and includes a build <c>tools</c> that has a buildSrc as the root has.</summary>
public sealed class WorkspaceKeysTests
{
    private static readonly string Root = Path.GetFullPath("composite");
    private static readonly HostJvm Java = new("/jdk", "24", 24, null);

    private static HostReference To(string build, string module, string? set = "main") => new(build, module, set, null);

    private static HostDependencyModule Uses(string label, HostReference? target) => new(Path.Combine(Root, label.Replace(':', '-') + ".jar"), null, label, target);

    private static HostBuildTarget Module(string id, string build, string path, params HostDependencyModule[] uses) => new(id, build, path, id, Path.Combine(Root, id.Replace(':', '-')), null, null, null,
        [new HostSourceSet(id + ":main", "main", "main", false, null, null, new Dictionary<string, IReadOnlyList<HostDependencyModule>> { ["compile"] = uses, ["runtime"] = uses })],
        null, null, null, null, null);

    private static HostWorkspaceResult Answer(params HostBuildTarget[] modules) => new(1, Root, "gradle", Path.Combine(Root, "settings.gradle"), null,
        [new(":", Root), new(":buildSrc", Path.Combine(Root, "buildSrc")), new(":tools", Path.Combine(Root, "tools")), new(":tools:buildSrc", Path.Combine(Root, "tools", "buildSrc"))],
        modules, null, null);

    private static HostBuildTarget[] Composite() =>
    [
        Module("app", ":", ":app", Uses("tools:main", To(":tools", ":")), Uses("tools:main", To(":", ":tools"))),
        Module("tools", ":", ":tools"),
        Module("buildSrc", ":buildSrc", ":"),
        Module("tools", ":tools", ":"),
        Module("tools:kit", ":tools", ":kit"),
        Module("tools:buildSrc", ":tools:buildSrc", ":"),
    ];

    private static WorkspaceSnapshot Snapshot(HostWorkspaceResult answer) => HostModel.ToSnapshot(answer, Java);

    private static IReadOnlyList<JvmClasspathEntry> Compile(WorkspaceSnapshot snapshot, string module) => snapshot.Module(module)!.SourceSet("main")!.CompileClasspath;

    [Fact]
    public void ModulesOfOneNameAreToldApartInWhateverOrderTheyCome()
    {
        WorkspaceSnapshot first = Snapshot(Answer(Composite()));
        Assert.Equal(6, first.Modules.Select(module => module.Key).Distinct().Count());
        Assert.Equal([":", ":buildSrc", ":tools", ":tools:buildSrc"], first.Builds.Select(build => build.Path));
        JvmModule[] tools = [.. first.Modules.Where(module => module.Id == "tools")];
        Assert.Equal([":tools", ":"], tools.Select(module => module.Key.Path));
        // Both are shown as tools:main, and each is the one the build uses.
        Assert.Equal([tools[1].SourceSets[0].Key, tools[0].SourceSets[0].Key], Compile(first, "app").Select(entry => entry.Target));

        HostWorkspaceResult answer = Answer([.. Composite().Reverse()]);
        WorkspaceSnapshot reordered = Snapshot(answer with { Generation = 2, Builds = [.. answer.Builds.Reverse()] });
        Assert.Equal(first.Modules.Select(module => module.Key), reordered.Modules.Reverse().Select(module => module.Key));
        Assert.Equal(first.Modules.SelectMany(module => module.SourceSets).Select(set => set.Key), reordered.Modules.Reverse().SelectMany(module => module.SourceSets).Select(set => set.Key));
        Assert.Equal(Compile(first, "app").Select(entry => entry.Target), Compile(reordered, "app").Select(entry => entry.Target));
    }

    [Fact]
    public void ARenamedModuleIsTheOneItWas()
    {
        WorkspaceSnapshot before = Snapshot(Answer(Composite())), after = Snapshot(Answer([.. Composite().Select(module => module with
        {
            Id = "new-" + module.Id, DisplayName = "Renamed", SourceSets = [.. module.SourceSets!.Select(set => set with { Id = "new-" + set.Id })],
        })]));
        Assert.All(after.Modules, module => Assert.StartsWith("new-", module.Id, StringComparison.Ordinal));
        Assert.Equal(before.Modules.Select(module => module.Key), after.Modules.Select(module => module.Key));
        Assert.Equal(Compile(before, "app").Select(entry => entry.Target), Compile(after, "new-app").Select(entry => entry.Target));
    }

    /// <summary>A build two others include has the path of the way it was reached first, and may have both: its folder is one.</summary>
    [Fact]
    public void ABuildReachedByTwoRoutesIsOne()
    {
        string logic = Path.Combine(Root, "logic");
        WorkspaceSnapshot Reached(params string[] paths) => Snapshot(Answer(Module("app", ":", ":app", [.. paths.Select(path => Uses(path + ":main", To(path, ":")))]), Module("logic", paths[0], ":")) with
        { Builds = [new(":", Root), .. paths.Select(path => new HostBuild(path, logic))] });
        WorkspaceSnapshot both = Reached(":logic", ":lib:logic"), other = Reached(":lib:logic");
        Assert.Equal(both.Module("logic")!.Key, other.Module("logic")!.Key);
        Assert.All(Compile(both, "app").Concat(Compile(other, "app")), entry => Assert.Equal(new(both.Module("logic")!.Key, "main"), entry.Target));
    }

    /// <summary>A folder is the one it is on the disk, however the person or the build spells it.</summary>
    [Fact]
    public void AFolderInAnotherCaseIsTheSame()
    {
        string root = TestFolders.Create("wayfarer-keys-");
        try
        {
            Assert.SkipUnless(PathNames.CaseIgnoredIn(root), "The volume tells case apart.");
            WorkspaceSnapshot Opened(string folder) => Snapshot(Answer(Module("app", ":", ":app")) with { Root = folder, BuildFile = Path.Combine(folder, "settings.gradle"), Builds = [new(":", folder)] });
            Assert.Equal(Opened(root).Modules[0].Key, Opened(root.ToUpperInvariant()).Modules[0].Key);
        }
        finally
        {
            TestFolders.Delete(root);
        }
    }

    /// <summary>The answers know a set by its key: of two modules called tools, each is used by app as the build says, and each has
    /// app for its dependent, never the other's.</summary>
    [Fact]
    public void TheQueriesTellSetsOfOneNameApartByTheirKeys()
    {
        WorkspaceSnapshot snapshot = Snapshot(Answer(Composite()));
        WorkspaceQueries queries = snapshot.Queries;
        JvmModule[] tools = [.. snapshot.Modules.Where(module => module.Id == "tools")];
        JvmSourceSetKey app = snapshot.Module("app")!.SourceSets[0].Key;
        Assert.Equal([tools[1].SourceSets[0].Key, tools[0].SourceSets[0].Key], queries.References(app, "compile").Select(reference => reference.Set));
        Assert.All(queries.References(app, "compile"), reference => Assert.Equal(JvmReferenceKind.Target, reference.Kind));
        foreach (JvmModule module in tools)
        {
            Assert.Same(module, queries.Set(module.SourceSets[0].Key)!.Value.Module);
            Assert.Equal([app], queries.DependentsOf(module.SourceSets[0].Key).Select(dependent => dependent.Set));
        }
        Assert.Empty(queries.DependentsOf(snapshot.Module("tools:kit")!.SourceSets[0].Key));
        Assert.Null(queries.Set(new(new(tools[0].Key.Build, ":gone"), "main")));
    }

    /// <summary>What the build could not resolve stays unresolved with its reason, and is no set's dependent.</summary>
    [Fact]
    public void AnEntryTheBuildCouldNotResolveStaysSoInTheQueries()
    {
        HostBuildTarget app = Module("app", ":", ":app", Uses("tools:main", To(":", ":gone")), Uses("tools:main", new(null, null, null, "2 modules are named tools")));
        WorkspaceSnapshot snapshot = Snapshot(Answer(app, Module("tools", ":", ":tools"), Module("tools", ":tools", ":")));
        IReadOnlyList<JvmReference> compile = snapshot.Queries.References(snapshot.Modules[0].SourceSets[0].Key, "compile");
        Assert.Equal(["the build : has no module :gone", "2 modules are named tools"], compile.Select(reference => reference.Unresolved));
        Assert.All(compile, reference => Assert.Equal(JvmReferenceKind.Unresolved, reference.Kind));
        Assert.All(snapshot.Modules.Skip(1), module => Assert.Empty(snapshot.Queries.DependentsOf(module.SourceSets[0].Key)));
    }

    /// <summary>What is not there is said, never taken for another of its name, and the rest is imported.</summary>
    [Fact]
    public void WhatASetUsesAndTheModelHasNotIsKeptWithTheReason()
    {
        HostBuildTarget broken = Module("broken", ":", ":broken") with { SourceSets = [], Problem = "its script is wrong" };
        HostBuildTarget app = Module("app", ":", ":app",
            Uses("tools:main", To(":", ":gone")), Uses("tools:main", To(":elsewhere", ":")), Uses("tools:extra", To(":tools", ":", "extra")), Uses("broken:main", To(":", ":broken")),
            Uses("tools:main", new(null, null, null, "2 modules are named tools")), Uses("tools:main", null), new HostDependencyModule("library.jar", "a:b:1", null, null)) with
        { Siblings = [new("tools", "jar", "", "compile", To(":", ":tools", null)), new("tools", "jar", "", "compile", To(":", ":gone", null))] };
        WorkspaceSnapshot snapshot = Snapshot(Answer(app, Module("tools", ":", ":tools"), Module("tools", ":tools", ":"), broken));
        IReadOnlyList<JvmClasspathEntry> entries = Compile(snapshot, "app");
        Assert.All(entries, entry => Assert.Null(entry.Target));
        Assert.Equal(["the build : has no module :gone", "the build :elsewhere is not imported", "module tools has no source set extra", "module broken could not be read",
            "2 modules are named tools", "the import does not say which module it is", null], entries.Select(entry => entry.Unresolved));
        Assert.Equal("tools:main", entries[0].ModuleRef);
        Assert.Equal([(snapshot.Modules[1].Key, null), (null, "the build : has no module :gone")], snapshot.Modules[0].Siblings.Select(sibling => (sibling.Target, sibling.Unresolved)));
    }

    /// <summary>What no file is known for is on no classpath, where a file that stood in for it would be taken for it.</summary>
    [Fact]
    public void WhatHasNoFileIsKeptApartFromTheClasspath()
    {
        const string Why = "2 modules of the build are g:same:1: one/pom.xml, two/pom.xml";
        JvmSourceSet main = Snapshot(Answer(Module("app", ":", ":app", new(null, "g:same:1", null, new(null, null, null, Why)), new("library.jar", "a:b:1", null, null)))).Modules[0].SourceSets[0];
        Assert.Equal(["library.jar"], main.CompileClasspath.Select(entry => entry.Path));
        Assert.Equal([new JvmUnresolvedEntry("compile", "g:same:1", Why), new JvmUnresolvedEntry("runtime", "g:same:1", Why)], main.Unresolved);
        Assert.Throws<InvalidDataException>(() => Snapshot(Answer(Module("app", ":", ":app", new HostDependencyModule(null, "g:same:1", null, null)))));
    }

    /// <summary>Two sets a person sees by one name, as a Maven execution may be called main, are two by their keys.</summary>
    [Fact]
    public void SetsOfOneNameAreToldApart()
    {
        HostBuildTarget app = Module("app", ":", ":app", Uses("app:main", To(":", ":app", "execution:main")));
        JvmModule module = Snapshot(Answer(app with { SourceSets = [app.SourceSets![0], app.SourceSets[0] with { Key = "execution:main" }] })).Modules[0];
        Assert.Equal(["app:main", "app:main"], module.SourceSets.Select(set => set.Id));
        Assert.Equal(module.SourceSets[1].Key, module.SourceSets[0].CompileClasspath[0].Target);
        Assert.NotEqual(module.SourceSets[0].Key, module.SourceSets[1].Key);
        // Classes a bridge compiled for "app:main" are neither's: which one it is cannot be told.
        WorkspaceSnapshot snapshot = Snapshot(Answer(app with { SourceSets = [app.SourceSets![0], app.SourceSets[0] with { Key = "execution:main" }] }));
        Assert.Empty(JvmObserved.ByKey(snapshot, new Dictionary<string, string> { ["app:main"] = "classes" }));
        WorkspaceSnapshot composite = Snapshot(Answer(Composite()));
        Assert.Equal([composite.Module("tools:kit")!.SourceSets[0].Key],
            JvmObserved.ByKey(composite, new Dictionary<string, string> { ["tools:kit:main"] = "classes", ["tools:main"] = "other" }).Keys);
    }

    public static TheoryData<string, string> Malformed => new()
    {
        { "builds", "the answer lacks its builds" },
        { "same module", "modules app and other are both :app of the build :" },
        { "same set", "module app has two source sets main" },
        { "no path", "the answer lacks the path of module app" },
        { "unknown build", "module app is of the build :none, which it does not list" },
        { "two roots", "two builds are :" },
        { "null module", "the answer lacks a module's id" },
        { "null pattern", "a source pattern of the compiler of the source set main of module app is null" },
    };

    /// <summary>An answer that gives no identity, or one to two, is the host's fault, and said as that rather than as the build's.</summary>
    [Theory]
    [MemberData(nameof(Malformed))]
    public void AnAnswerThatTellsNothingApartIsRefused(string what, string said)
    {
        HostBuildTarget app = Module("app", ":", ":app");
        HostWorkspaceResult answer = what switch
        {
            "builds" => Answer(app) with { Builds = null! },
            "same module" => Answer(app, Module("other", ":", ":app")),
            "same set" => Answer(app with { SourceSets = [app.SourceSets![0], app.SourceSets[0]] }),
            "no path" => Answer(app with { Path = null! }),
            "unknown build" => Answer(app with { Build = ":none" }),
            "two roots" => Answer(app) with { Builds = [new(":", Root), new(":", Path.Combine(Root, "other"))] },
            "null pattern" => Answer(app with { SourceSets = [app.SourceSets![0] with { Compiler = new HostCompiler(Excludes: ["**/A.java", null!]) }] }),
            _ => Answer(app, null!),
        };
        ProjectHostFailed failed = Assert.Throws<ProjectHostFailed>(() => ProjectHostImporter.Understood(() => Snapshot(answer)));
        Assert.StartsWith("The JVM project host's answer does not read: " + said, failed.Reason, StringComparison.Ordinal);
        Assert.False(failed.HostEnded);
    }

    /// <summary>The module that failed is found in the last model by what it is: another of its name keeps to itself.</summary>
    [Fact]
    public void AFailedModuleKeepsItsOwnLastPartAndNotItsNamesakes()
    {
        HostBuildTarget Broken(HostBuildTarget module) => module with { SourceSets = [], Problem = "its script is wrong" };
        HostBuildTarget namesake = Module("tools", ":tools", ":"), tools = Module("tools", ":", ":tools", Uses("kit:main", To(":", ":kit"))), kit = Module("kit", ":", ":kit"),
            app = Module("app", ":", ":app", Uses("tools:main", To(":", ":tools"))), other = Module("other", ":", ":other", Uses("tools:main", To(":tools", ":")));
        WorkspaceSnapshot last = Snapshot(Answer(namesake, tools, kit, app, other));
        WorkspaceSnapshot now = Snapshot(Answer(namesake, Broken(tools), kit, app with { SourceSets = Module("app", ":", ":app").SourceSets, Problem = "could not resolve :tools" },
            other with { SourceSets = Module("other", ":", ":other").SourceSets, Problem = "could not resolve a library" })).KeepingWhatFailed(last);
        Assert.True(now.IsPartlyOld);
        Assert.Equal(last.Modules.Select(module => module.Key), now.Modules.Select(module => module.Key));
        Assert.Equal("kit:main", Assert.Single(now.Modules[1].SourceSets[0].CompileClasspath).ModuleRef);
        // One could not be resolved for want of the module that failed, and one for a reason of its own.
        Assert.Equal(["tools:main"], now.Modules[3].SourceSets[0].CompileClasspath.Select(entry => entry.ModuleRef));
        Assert.Empty(now.Modules[4].SourceSets[0].CompileClasspath);
    }

    /// <summary>A model kept by the version before, or one kept wrong, is as none: the project is imported.</summary>
    [Fact]
    public void AnOldOrMalformedCacheIsNoCache()
    {
        string root = TestFolders.Create("wayfarer-keys-cache-");
        WorkspaceTrust.Trust(root);
        try
        {
            string cache = Path.Combine(root, ".state", WorkspaceModelCache.FileName);
            WorkspaceModelCache.Write(cache, new(Answer(Module("app", ":", ":app")) with { Root = root, BuildFile = Path.Combine(root, "settings.gradle"), Builds = [new(":", root)] }, Java, string.Empty, []));
            Assert.Equal(":app", Assert.Single(WorkspaceModelCache.Read(cache, root)!.Snapshot.Modules).Key.Path);
            string kept = File.ReadAllText(cache);
            foreach (Action<JsonNode> change in new Action<JsonNode>[]
            {
                node => { node["version"] = 7; node["result"]!.AsObject().Remove("builds"); foreach (string added in new[] { "build", "path" }) node["result"]!["targets"]![0]!.AsObject().Remove(added); },
                node => node["version"] = 7,
                node => node["result"]!.AsObject().Remove("builds"),
                node => node["result"]!["targets"]![0]!["build"] = ":none",
            })
            {
                JsonNode node = JsonNode.Parse(kept)!;
                change(node);
                File.WriteAllText(cache, node.ToJsonString());
                Assert.Null(WorkspaceModelCache.Read(cache, root));
            }
        }
        finally
        {
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root) ?? root);
            TestFolders.Delete(root);
        }
    }
}
