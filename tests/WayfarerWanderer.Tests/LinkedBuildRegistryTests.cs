using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Passenger.Core;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>Which folders may be linked as builds of their own, and how the links are kept. No build tool runs: models are the project
/// host's answers made by hand. Each refusal has beside it, in the same workspace, a link that is taken.</summary>
public sealed class LinkedBuildRegistryTests
{
    private static readonly HostJvm Java = new("/jdk", "24", 24, null);

    private readonly string root = TestFolders.Create("linked-");

    private string RegistryFile => Path.Combine(root, "state", LinkedBuildRegistry.FileName);

    private string Opened => Path.Combine(root, "w");

    private static void Put(string folder, params string[] files)
    {
        Directory.CreateDirectory(folder);
        foreach (string file in files)
        {
            string path = Path.Combine(folder, file);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, string.Empty);
        }
    }

    private string In(params string[] parts) => Path.Combine([Opened, .. parts]);

    private LinkScope Scope(params WorkspaceSnapshot[] accepted) => new(Opened, _ => true, () => accepted);

    private static LinkDecision Admit(LinkScope scope, string folder, JvmBuildSystem? stated = null, params LinkedBuild[] existing) => LinkAdmission.Admit(scope, folder, stated, existing);

    private static LinkDecision Add(LinkedBuildRegistry registry, LinkScope scope, string folder) => registry.Add(scope, folder, null, TestContext.Current.CancellationToken);

    private static string? Remove(LinkedBuildRegistry registry, KeptLink link) => registry.Remove(link, TestContext.Current.CancellationToken);

    private static LinkedBuild Taken(LinkDecision decision)
    {
        Assert.Null(decision.Refusal?.Reason);
        return Assert.IsType<LinkedBuild>(decision.Link);
    }

    private static LinkRefusal Refused(LinkRefusalKind kind, LinkDecision decision)
    {
        Assert.Null(decision.Link);
        LinkRefusal refusal = Assert.IsType<LinkRefusal>(decision.Refusal);
        Assert.Equal(kind, refusal.Kind);
        Assert.EndsWith(".", refusal.Reason, StringComparison.Ordinal);
        return refusal;
    }

    private static HostBuildTarget Module(string id, string build, string path, string folder) => new(id, build, path, id, folder, null, null, null, [], null, null, null, null, null);

    private static WorkspaceSnapshot Model(string folder, string system, string file, HostBuild[] builds, params HostBuildTarget[] modules) =>
        HostModel.ToSnapshot(new HostWorkspaceResult(1, folder, system, Path.Combine(folder, file), null, builds, modules, null, null), Java);

    [Fact]
    public void AFoldersBuildIsTheFirstOfItsFilesInTheHostsOrder()
    {
        string folder = In("all");
        Put(folder, "pom.xml", "settings.gradle.kts", "settings.gradle", "build.gradle.kts", "build.gradle", "All.iml", "core/core.iml");
        Directory.CreateDirectory(Path.Combine(folder, ".idea"));
        File.WriteAllText(Path.Combine(folder, ".idea", "modules.xml"), """<project><component><modules><module fileurl="file://$PROJECT_DIR$/core/core.iml" /></modules></component></project>""");
        foreach ((string file, JvmBuildSystem system) in new[]
        {
            ("pom.xml", JvmBuildSystem.Maven), ("settings.gradle.kts", JvmBuildSystem.Gradle), ("settings.gradle", JvmBuildSystem.Gradle), ("build.gradle.kts", JvmBuildSystem.Gradle),
            ("build.gradle", JvmBuildSystem.Gradle), (".idea/modules.xml", JvmBuildSystem.Idea), ("All.iml", JvmBuildSystem.Idea),
        })
        {
            Assert.Equal(new(system, file, null), FolderBuild.Of(folder));
            File.Delete(Path.Combine(folder, file));
        }
        Assert.Equal(FolderBuild.None, FolderBuild.Of(folder));
    }

    /// <summary>The order here is the one of the host's own source, and Gradle's evaluator names its build file in it too.</summary>
    [Fact]
    public void TheOrderIsTheOneTheProjectHostHas()
    {
        string sources = Repo.At("jvm/project-host/host/src/main/java/wayfarer/host"), workspaces = File.ReadAllText(Path.Combine(sources, "Workspaces.java"));
        int maven = workspaces.IndexOf("folder.resolve(\"pom.xml\")", StringComparison.Ordinal), idea = workspaces.IndexOf("IdeaEvaluator.owns(folder)", StringComparison.Ordinal);
        Match gradle = Regex.Match(workspaces, @"new String\[\] \{(?<names>[^}]*)\}");
        Assert.True(maven > 0 && maven < gradle.Index && gradle.Index < idea);
        string[] names = [.. Regex.Matches(gradle.Groups["names"].Value, "\"([^\"]+)\"").Select(name => name.Groups[1].Value)];
        Assert.Equal(["settings.gradle.kts", "settings.gradle", "build.gradle.kts", "build.gradle"], names);
        Assert.Equal(["pom.xml", .. names], FolderBuild.Files.Select(file => file.Name));

        string evaluator = File.ReadAllText(Path.Combine(sources, "GradleEvaluator.java"));
        string named = evaluator[evaluator.IndexOf("String settings = ", StringComparison.Ordinal)..];
        Assert.Equal(names, Regex.Matches(named[..named.IndexOf(';', StringComparison.Ordinal)], "\"([^\"]+)\"").Select(name => name.Groups[1].Value).Distinct());
    }

    [Fact]
    public void AnIntelliJProjectIsTakenAsItsEvaluatorTakesIt()
    {
        Assert.Equal(new(JvmBuildSystem.Idea, ".idea/modules.xml", null), FolderBuild.Of(Repo.At("tests/fixtures/jvm/idea/multi")));
        Assert.Equal(new(JvmBuildSystem.Idea, "Course.iml", null), FolderBuild.Of(Repo.At("tests/fixtures/jvm/idea/course")));

        void Lists(string folder, string xml)
        {
            Directory.CreateDirectory(In(folder, ".idea"));
            File.WriteAllText(In(folder, ".idea", "modules.xml"), xml);
        }

        Put(In("two"), "a.iml", "b.iml");
        Assert.Equal(FolderBuild.None, FolderBuild.Of(In("two")));
        // A list whose modules are gone leaves the folder's one module.
        Put(In("gone"), "Gone.iml");
        Lists("gone", """<project><module filepath="$PROJECT_DIR$/old/old.iml" /></project>""");
        Assert.Equal(new(JvmBuildSystem.Idea, "Gone.iml", null), FolderBuild.Of(In("gone")));
        // A folder called as a build file is none.
        Directory.CreateDirectory(In("gone", "pom.xml"));
        Assert.Equal("Gone.iml", FolderBuild.Of(In("gone")).EntryFile);
        // What only the host knows is not guessed, unless another module settles it.
        Put(In("home"), "Home.iml");
        Lists("home", """<project><module filepath="$USER_HOME$/x/x.iml" /></project>""");
        Assert.Null(FolderBuild.Of(In("home")).System);
        Assert.Contains("only an import can find", FolderBuild.Of(In("home")).Problem, StringComparison.Ordinal);
        Lists("home", """<project><module filepath="$USER_HOME$/x/x.iml" /><module filepath="$PROJECT_DIR$/Home.iml" /></project>""");
        Assert.Equal(new(JvmBuildSystem.Idea, ".idea/modules.xml", null), FolderBuild.Of(In("home")));
        // The host refuses a damaged list though the folder has a module, and the reason says nothing of what it holds.
        Lists("home", """<project><module filepath="$PROJECT_DIR$/Home.iml" /><secret-token</project>""");
        LinkRefusal damaged = Refused(LinkRefusalKind.Unreadable, Admit(Scope(), "home"));
        Assert.DoesNotContain("secret", damaged.Reason, StringComparison.Ordinal);
        Assert.Equal("Gone.iml", Taken(Admit(Scope(), "gone")).EntryFile);
    }

    [Theory]
    [InlineData("maven", "pom.xml")]
    [InlineData("gradle", "settings.gradle")]
    [InlineData("gradle", "build.gradle.kts")]
    [InlineData("idea", "Server.iml")]
    public void ALinksKeyIsTheOneItsModelHas(string system, string file)
    {
        Put(In("server"), file);
        ModelWindow.LinkFolder(In("alias"), In("server"));
        LinkedBuild link = Taken(Admit(Scope(), "alias"));
        Assert.Equal(new JvmOwnerKey(link.System, In("server"), file), link.Key);
        Assert.Equal(Model(In("server"), system, file, [new(":", In("server"))]).Builds[0].Key.Owner, link.Key);
        Assert.Equal(Model(In("alias"), system, file, [new(":", In("alias"))]).Builds[0].Key.Owner, link.Key);
    }

    [Fact]
    public void AFolderIsLinkedOnceByWhateverName()
    {
        Put(In("server"), "pom.xml");
        Put(In("client"), "pom.xml");
        Put(Opened, "settings.gradle");
        ModelWindow.LinkFolder(In("alias"), In("server"));
        ModelWindow.LinkFolder(In("self"), Opened);
        LinkedBuild server = Taken(Admit(Scope(), "server"));
        Assert.Equal(new(In("server"), "server", JvmBuildSystem.Maven, "pom.xml"), server);

        List<string> names = ["server", "server/", "client/../server", In("server"), "alias", "self/server"];
        if (PathNames.CaseIgnoredIn(Opened))
        {
            names.Add("SERVER");
            Assert.Equal(server, Taken(Admit(Scope(), "SERVER")));
        }
        foreach (string name in names)
        {
            // The folder is one whatever it was linked as.
            Refused(LinkRefusalKind.Duplicate, Admit(Scope(), name, null, server with { System = JvmBuildSystem.Gradle, EntryFile = "settings.gradle" }));
            Assert.Equal("client", Taken(Admit(Scope(), "client", null, server)).Path);
        }
        foreach (string name in new[] { ".", "server/..", "self", Opened })
        {
            Assert.Contains("is the folder that is open", Refused(LinkRefusalKind.Duplicate, Admit(Scope(), name)).Reason, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void AFolderThatIsNotInsideTheOpenedOneIsRefusedByWhereItLeads()
    {
        Put(In("server"), "pom.xml");
        Put(Path.Combine(root, "w-other"), "pom.xml");
        Put(Path.Combine(root, "w-other", "deep"), "pom.xml");
        ModelWindow.LinkFolder(In("escape"), Path.Combine(root, "w-other"));
        ModelWindow.LinkFolder(In("alias"), In("server"));
        List<string> outside = ["..", "../w-other", Path.Combine(root, "w-other"), "escape", "escape/deep", "server/../../w-other"];
        if (OperatingSystem.IsWindows())
        {
            outside.AddRange([@"\\127.0.0.1\none\server", "//127.0.0.1/none/server", @"\\.\pipe\server", (Opened[0] is 'Q' or 'q' ? "R" : "Q") + @":\server"]);
        }
        foreach (string folder in outside)
        {
            Refused(LinkRefusalKind.Outside, Admit(Scope(), folder));
        }
        // One that a link inside leads to inside is that folder, kept by the way it was asked for.
        Assert.Equal(new(In("server"), "alias", JvmBuildSystem.Maven, "pom.xml"), Taken(Admit(Scope(), "alias")));
    }

    [Fact]
    public void AnOpenedFolderReachedByALinkIsTheFolderItLeadsTo()
    {
        Put(In("server"), "pom.xml");
        string by = Path.Combine(root, "by");
        ModelWindow.LinkFolder(by, Opened);
        LinkScope scope = Scope() with { Opened = by };
        LinkedBuild expected = new(In("server"), "server", JvmBuildSystem.Maven, "pom.xml");
        Assert.All(new[] { "server", Path.Combine(by, "server"), In("server") }, name => Assert.Equal(expected, Taken(Admit(scope, name))));
        Assert.All(new[] { by, Opened }, name => Refused(LinkRefusalKind.Duplicate, Admit(scope, name)));
        Refused(LinkRefusalKind.Outside, Admit(scope, root));
    }

    [Fact]
    public void AFolderWithNothingToLinkSaysWhat()
    {
        Put(In("server"), "pom.xml", "settings.gradle");
        Put(In("empty"), "readme.txt");
        Put(In("away"), "pom.xml");
        ModelWindow.LinkFolder(In("dangling"), In("away"));
        Directory.Delete(In("away"), recursive: true);
        Assert.All(new[] { "nowhere", "empty/readme.txt", "dangling" }, name => Refused(LinkRefusalKind.Missing, Admit(Scope(), name)));
        Refused(LinkRefusalKind.NoBuild, Admit(Scope(), "empty"));
        Refused(LinkRefusalKind.OtherSystem, Admit(Scope(), "server", JvmBuildSystem.Gradle));
        Assert.All(new[] { "", " ", "a\0b", new string('a', LinkAdmission.LongestPath + 1) }, name => Refused(LinkRefusalKind.BadPath, Admit(Scope(), name)));
        Assert.Equal(JvmBuildSystem.Maven, Taken(Admit(Scope(), "server", JvmBuildSystem.Maven)).System);
    }

    [Fact]
    public void AFolderThatIsNotTrustedIsRefusedAndStaysSo()
    {
        Put(In("server"), "pom.xml");
        Put(In("client"), "pom.xml");
        // Damaged, which would be said had it been read.
        Put(In("project"), ".idea/modules.xml");
        LinkScope scope = Scope() with { Trusts = folder => !PathNames.Same(folder, In("server")) && !PathNames.Same(folder, In("project")) };
        Refused(LinkRefusalKind.Untrusted, Admit(scope, "server"));
        Refused(LinkRefusalKind.Untrusted, Admit(scope, "project"));
        Refused(LinkRefusalKind.Unreadable, Admit(Scope(), "project"));
        Taken(Admit(scope, "client"));
        // A folder trusted by itself is no link of a folder that is not.
        Refused(LinkRefusalKind.Untrusted, Admit(Scope() with { Trusts = folder => !PathNames.Same(folder, Opened) }, "client"));

        // By the trust the IDE has: neither refusal nor link gives any, and a kept link has none once it is taken back.
        LinkScope real = Scope() with { Trusts = WorkspaceTrust.Trusts };
        LinkedBuildRegistry registry = new(RegistryFile);
        Refused(LinkRefusalKind.Untrusted, Add(registry, real, "server"));
        Assert.False(WorkspaceTrust.Trusts(In("server")));
        WorkspaceTrust.Trust(Opened);
        try
        {
            Taken(Add(registry, real, "server"));
        }
        finally
        {
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(Opened));
        }
        Assert.False(WorkspaceTrust.Trusts(In("server")));
        RestoredLink kept = Assert.Single(LinkAdmission.Restore(real, registry.Read().Links));
        Refused(LinkRefusalKind.Untrusted, new(kept.Link, kept.Refusal));
    }

    [Fact]
    public void ABuildThatAnAcceptedModelHasIsRefusedAndOneBelowItIsNot()
    {
        string[] own = ["app", "buildSrc", "tools", "tools/kit", "tools/buildSrc", "tools/nested"];
        Put(Opened, "settings.gradle");
        foreach (string folder in (string[])[.. own, "app/samples/demo", "tools/other"])
        {
            Put(In(folder), "build.gradle");
        }
        // No id or name here is its folder's, and what is outside the model has the name of what is in it.
        WorkspaceSnapshot model = Model(Opened, "gradle", "settings.gradle",
            [new(":", Opened), new(":buildSrc", In("buildSrc")), new(":x", In("tools")), new(":x:buildSrc", In("tools", "buildSrc")), new(":x:y", In("tools", "nested"))],
            Module("demo", ":", ":app", In("app")), Module("x", ":x", ":", In("tools")), Module("other", ":x", ":kit", In("tools", "kit")));
        LinkScope scope = Scope(model);
        foreach (string folder in own)
        {
            LinkRefusal refusal = Refused(LinkRefusalKind.Covered, Admit(scope, folder));
            Assert.Equal(new JvmOwnerKey(JvmBuildSystem.Gradle, Opened, "settings.gradle"), refusal.By!.Build.Owner);
            Assert.Contains("the Gradle build in the opened folder", refusal.Reason, StringComparison.Ordinal);
            // The same folder is taken where no model has it.
            Taken(Admit(Scope(), folder));
        }
        Assert.Equal(In("tools", "nested"), LinkAdmission.HolderIn(model, In("tools", "nested"))!.Build.Root);
        Assert.Equal(":kit", LinkAdmission.HolderIn(model, In("tools", "kit"))!.Module!.Path);
        Assert.Null(LinkAdmission.HolderIn(model, In("tools", "other")));
        Assert.Equal("app/samples/demo", Taken(Admit(scope, "app/samples/demo")).Path);
        Assert.Equal("tools/other", Taken(Admit(scope, "tools/other")).Path);
    }

    /// <summary>Two builds with a module <c>core</c> each: one's own is refused by its own folder, and a third core is nobody's.</summary>
    [Fact]
    public void ModulesOfOneNameInTwoBuildsAreTwo()
    {
        Assert.All(new[] { "desktop", "desktop/core", "server", "server/core", "core" }, folder => Put(In(folder), "pom.xml"));
        WorkspaceSnapshot desktop = Model(In("desktop"), "gradle", "settings.gradle", [new(":", In("desktop"))], Module("core", ":", ":core", In("desktop", "core")));
        WorkspaceSnapshot server = Model(In("server"), "maven", "pom.xml", [new(":", In("server"))], Module("core", ":", "core/pom.xml", In("server", "core")));
        LinkScope scope = Scope(desktop, server);
        LinkRefusal of = Refused(LinkRefusalKind.Covered, Admit(scope, "server/core"));
        Assert.Equal(server.Modules[0].Key, of.By!.Module);
        Assert.Contains("module core/pom.xml of the Maven build in server", of.Reason, StringComparison.Ordinal);
        Assert.Equal(desktop.Modules[0].Key, Refused(LinkRefusalKind.Covered, Admit(scope, "desktop/core")).By!.Module);
        Taken(Admit(scope, "core"));
        // With the server's model gone, its core is a build as any other.
        Taken(Admit(Scope(desktop), "server/core"));
        // A link's own model holds nothing against it.
        Taken(Admit(scope, "server"));
    }

    [Fact]
    public void LinksComeBackInTheirOrderInANewInstance()
    {
        Assert.All(new[] { "zeta", "alpha", "mid/ünï" }, folder => Put(In(folder), "pom.xml"));
        LinkedBuildRegistry registry = new(RegistryFile);
        Assert.Equal(KeptLinks.None, registry.Read());
        Refused(LinkRefusalKind.Missing, Add(registry, Scope(), "nowhere"));
        Assert.False(Directory.Exists(Path.GetDirectoryName(RegistryFile)));

        LinkedBuild[] added = [.. new[] { "zeta", "alpha", "mid/ünï" }.Select(folder => Taken(Add(registry, Scope(), folder)))];
        Refused(LinkRefusalKind.Duplicate, Add(registry, Scope(), "alpha"));
        KeptLinks kept = new LinkedBuildRegistry(RegistryFile).Read();
        Assert.Null(kept.Problem);
        Assert.Equal(added, kept.Links.Select(link => link.Build));
        Assert.Equal(["zeta", "alpha", "mid/ünï"], LinkAdmission.Restore(Scope(), kept.Links).Select(link => Taken(new(link.Link, link.Refusal)).Path));
        using (JsonDocument file = JsonDocument.Parse(File.ReadAllBytes(RegistryFile)))
        {
            Assert.Equal(1, file.RootElement.GetProperty("version").GetInt32());
            Assert.Equal(["root", "path", "buildSystem", "entryFile"], file.RootElement.GetProperty("links")[0].EnumerateObject().Select(property => property.Name));
        }

        Assert.Null(Remove(registry, kept.Links[1]));
        Assert.Null(Remove(registry, kept.Links[1]));
        Assert.Equal(["zeta", "mid/ünï"], new LinkedBuildRegistry(RegistryFile).Read().Links.Select(link => link.Name));
        Assert.All(registry.Read().Links, link => Assert.Null(Remove(registry, link)));
        Assert.False(File.Exists(RegistryFile));
        Assert.True(File.Exists(In("zeta", "pom.xml")));
    }

    [Theory]
    [InlineData("""{ "version": 2, "links": [], "note": "hunter2" }""", "another version")]
    [InlineData("""{ "version": 1.5, "links": [] }""", "another version")]
    [InlineData("""{ "version": "hunter2", "links": [] }""", "damaged")]
    [InlineData("""{ "links": [] }""", "damaged")]
    [InlineData("""{ "version": 1, "links": { "hunter2": 1 } }""", "damaged")]
    [InlineData("""{ "version": 1, "version": 1, "links": [] }""", "damaged")]
    [InlineData("""{ "version": 1, "links": [ hunter2""", "damaged")]
    [InlineData("[]", "damaged")]
    [InlineData("", "damaged")]
    public void AFileThatDoesNotReadSaysWhyAndIsNeverWrittenOver(string content, string why)
    {
        Put(In("server"), "pom.xml");
        Directory.CreateDirectory(Path.GetDirectoryName(RegistryFile)!);
        byte[] bytes = Encoding.UTF8.GetBytes(content);
        File.WriteAllBytes(RegistryFile, bytes);
        LinkedBuildRegistry registry = new(RegistryFile);
        KeptLinks kept = registry.Read();
        Assert.Empty(kept.Links);
        Assert.Contains(why, kept.Problem, StringComparison.Ordinal);
        Assert.DoesNotContain("hunter2", kept.Problem, StringComparison.Ordinal);
        Assert.Equal(kept.Problem, Refused(LinkRefusalKind.Registry, Add(registry, Scope(), "server")).Reason);
        Assert.Equal(kept.Problem, Remove(registry, new(null, "x", null, JsonSerializer.SerializeToElement("x"))));
        Assert.Equal(bytes, File.ReadAllBytes(RegistryFile));
        // The same link is taken once the file is gone.
        File.Delete(RegistryFile);
        Taken(Add(registry, Scope(), "server"));
    }

    [Fact]
    public void WhatIsReadAndWrittenIsBounded()
    {
        Put(In("server"), "pom.xml");
        Directory.CreateDirectory(Path.GetDirectoryName(RegistryFile)!);
        LinkedBuildRegistry registry = new(RegistryFile);
        const string empty = """{"version":1,"links":[]}""";
        File.WriteAllText(RegistryFile, empty.PadRight(LinkedBuildRegistry.Longest));
        Assert.Null(registry.Read().Problem);
        File.WriteAllText(RegistryFile, empty.PadRight(LinkedBuildRegistry.Longest + 1));
        Assert.Contains("too long", registry.Read().Problem, StringComparison.Ordinal);
        Refused(LinkRefusalKind.Registry, Add(registry, Scope(), "server"));
        Assert.Equal(LinkedBuildRegistry.Longest + 1, new FileInfo(RegistryFile).Length);

        string Links(int count) => $$"""{"version":1,"links":[{{string.Join(',', Enumerable.Range(0, count).Select(at => $$"""{"path":"p{{at}}"}"""))}}]}""";
        File.WriteAllText(RegistryFile, Links(LinkedBuildRegistry.Most + 1));
        Assert.NotNull(registry.Read().Problem);
        File.WriteAllText(RegistryFile, Links(LinkedBuildRegistry.Most));
        Assert.Equal(LinkedBuildRegistry.Most, registry.Read().Links.Count);
        Refused(LinkRefusalKind.TooMany, Add(registry, Scope(), "server"));
        File.WriteAllText(RegistryFile, Links(LinkedBuildRegistry.Most - 1));
        Taken(Add(registry, Scope(), "server"));

        // A folder where the file should be cannot be opened, which is not that there is none.
        File.Delete(RegistryFile);
        Directory.CreateDirectory(RegistryFile);
        Assert.Contains("cannot be opened", registry.Read().Problem, StringComparison.Ordinal);
        Refused(LinkRefusalKind.Registry, Add(registry, Scope(), "server"));
    }

    [Fact]
    public void AnEntryThatDoesNotReadIsKeptAndTheOthersStand()
    {
        Assert.All(new[] { "server", "client", "more" }, folder => Put(In(folder), "pom.xml"));
        LinkedBuildRegistry registry = new(RegistryFile);
        Taken(Add(registry, Scope(), "server"));
        Taken(Add(registry, Scope(), "client"));
        string good = File.ReadAllText(RegistryFile), at = JsonSerializer.Serialize(In("tool"));
        string[] bad =
        [
            $$"""{ "root": {{at}}, "path": "tool", "buildSystem": "bazel-hunter2", "entryFile": "BUILD" }""",
            $$"""{ "root": {{at}}, "path": {{at}}, "buildSystem": "maven", "entryFile": "pom.xml" }""",
            """{ "root": "tool", "path": "tool", "buildSystem": "maven", "entryFile": "pom.xml" }""",
            """{ "path": "\ud800", "future": [ 1, 2 ] }""",
            "17",
        ];
        File.WriteAllText(RegistryFile, good.Insert(good.LastIndexOf('{'), string.Join(',', bad) + ","));

        KeptLinks kept = registry.Read();
        Assert.Null(kept.Problem);
        Assert.Equal(["server", "tool", LinkAdmission.Shown(In("tool")), "tool", "number 5", "number 6", "client"], kept.Links.Select(link => link.Name));
        IReadOnlyList<RestoredLink> restored = LinkAdmission.Restore(Scope(), kept.Links);
        Assert.Equal([0, 6], restored.Index().Where(link => link.Item.Link is not null).Select(link => link.Index));
        Assert.All(restored.Skip(1).Take(5), link =>
        {
            LinkRefusal refusal = Refused(LinkRefusalKind.BadEntry, new(link.Link, link.Refusal));
            Assert.Contains(link.Kept.Name, refusal.Reason, StringComparison.Ordinal);
            Assert.DoesNotContain("hunter2", refusal.Reason, StringComparison.Ordinal);
        });

        Taken(Add(registry, Scope(), "more"));
        KeptLinks after = registry.Read();
        Assert.Equal([.. kept.Links.Select(link => link.Name), "more"], after.Links.Select(link => link.Name));
        Assert.Equal(kept.Links.Select(link => link.Entry.GetRawText()), after.Links.Take(7).Select(link => link.Entry.GetRawText()));
        Assert.Null(Remove(registry, after.Links[1]));
        Assert.Equal(7, registry.Read().Links.Count);
    }

    [Fact]
    public void AKeptLinkIsJudgedAnewAndNotFollowedElsewhere()
    {
        Assert.All(new[] { "server", "client", "typed", "other" }, folder => Put(In(folder), "pom.xml"));
        Put(In("grown"), "build.gradle");
        ModelWindow.LinkFolder(In("alias"), In("server"));
        LinkedBuildRegistry registry = new(RegistryFile);
        Assert.All(new[] { "alias", "client", "typed", "grown" }, folder => Taken(Add(registry, Scope(), folder)));
        byte[] bytes = File.ReadAllBytes(RegistryFile);
        LinkDecision[] Restored(params WorkspaceSnapshot[] accepted) => [.. LinkAdmission.Restore(Scope(accepted), registry.Read().Links).Select(link => new LinkDecision(link.Link, link.Refusal))];
        Assert.All(Restored(), link => Taken(link));

        Directory.Delete(In("alias"));
        ModelWindow.LinkFolder(In("alias"), In("other"));
        File.Delete(In("typed", "pom.xml"));
        Put(In("typed"), "settings.gradle");
        Put(In("grown"), "settings.gradle");
        LinkDecision[] now = Restored();
        Refused(LinkRefusalKind.Moved, now[0]);
        Taken(now[1]);
        Refused(LinkRefusalKind.OtherSystem, now[2]);
        // A Gradle build that got a settings file is the one it was, and starts at another file.
        Assert.Equal("settings.gradle", Taken(now[3]).EntryFile);

        Directory.Delete(In("alias"));
        ModelWindow.LinkFolder(In("alias"), root);
        Refused(LinkRefusalKind.Outside, Restored()[0]);
        Directory.Delete(In("alias"));
        Refused(LinkRefusalKind.Missing, Restored()[0]);
        ModelWindow.LinkFolder(In("alias"), In("server"));
        Taken(Restored()[0]);
        Assert.Equal(bytes, File.ReadAllBytes(RegistryFile));
    }

    /// <summary>The opened folder's model comes before every link, and a link's before those linked later only.</summary>
    [Fact]
    public void BetweenTwoLinksTheEarlierHasTheFolder()
    {
        Assert.All(new[] { "first", "second" }, folder => Put(In(folder), "settings.gradle"));
        LinkedBuildRegistry registry = new(RegistryFile);
        Assert.All(new[] { "first", "second" }, folder => Taken(Add(registry, Scope(), folder)));
        WorkspaceSnapshot Including(string folder, string other) => Model(folder, "gradle", "settings.gradle", [new(":", folder), new(":it", other)]);
        LinkDecision[] Restored(WorkspaceSnapshot accepted) => [.. LinkAdmission.Restore(Scope(accepted), registry.Read().Links).Select(link => new LinkDecision(link.Link, link.Refusal))];

        LinkDecision[] later = Restored(Including(In("second"), In("first")));
        Taken(later[0]);
        Taken(later[1]);
        LinkDecision[] earlier = Restored(Including(In("first"), In("second")));
        Taken(earlier[0]);
        Refused(LinkRefusalKind.Covered, earlier[1]);
        LinkDecision[] opened = Restored(Including(Opened, In("first")));
        Refused(LinkRefusalKind.Covered, opened[0]);
        Taken(opened[1]);
    }

    /// <summary>What changes between the first look and the write is seen before the write.</summary>
    [Fact]
    public void TrustModelsAndLinksAreLookedAtAgainBeforeTheWrite()
    {
        Assert.All(new[] { "server", "client" }, folder => Put(In(folder), "pom.xml"));
        LinkedBuildRegistry registry = new(RegistryFile), other = new(RegistryFile);
        int looks = 0;
        // The opened folder and the link are asked about at each look, so the third question is the second look's.
        Refused(LinkRefusalKind.Untrusted, Add(registry, Scope() with { Trusts = _ => ++looks <= 2 }, "server"));
        Assert.Equal(3, looks);
        int asked = 0;
        WorkspaceSnapshot has = Model(Opened, "gradle", "settings.gradle", [new(":", Opened), new(":s", In("server"))]);
        Refused(LinkRefusalKind.Covered, Add(registry, Scope() with { Accepted = () => ++asked == 1 ? [] : [has] }, "server"));
        Assert.False(File.Exists(RegistryFile));
        bool linked = false;
        Refused(LinkRefusalKind.Duplicate, Add(registry, Scope() with
        {
            Trusts = _ =>
            {
                if (!linked)
                {
                    linked = true;
                    Taken(Add(other, Scope(), "server"));
                }
                return true;
            },
        }, "server"));
        Taken(Add(registry, Scope(), "client"));
        Assert.Equal(["server", "client"], registry.Read().Links.Select(link => link.Name));
    }

    [Fact]
    public async Task LinksAddedAtOnceAreAllKept()
    {
        string[] folders = [.. Enumerable.Range(0, 12).Select(at => $"b{at}")];
        Assert.All(folders, folder => Put(In(folder), "pom.xml"));
        await Task.WhenAll(folders.Select(folder => Task.Run(() => Taken(Add(new LinkedBuildRegistry(RegistryFile), Scope(), folder)), TestContext.Current.CancellationToken)));
        Assert.Equal(folders.Order(StringComparer.Ordinal), new LinkedBuildRegistry(RegistryFile).Read().Links.Select(link => link.Name).Order(StringComparer.Ordinal));
    }

    /// <summary>A wrapper that a junction leads out of the trusted folder is run by nobody, though the build itself is in it. One led elsewhere within it is.</summary>
    [Theory]
    [InlineData("pom.xml", ".mvn/wrapper", "maven-wrapper.properties")]
    [InlineData("settings.gradle", "gradle/wrapper", "gradle-wrapper.properties")]
    public void ABuildWhoseWrapperLiesOutsideIsRefused(string entry, string wrapper, string file)
    {
        foreach (string held in new[] { Path.Combine(root, "outside"), In("tools"), In("closed") }) Put(held, file);
        foreach ((string name, string target) in new[] { ("out", Path.Combine(root, "outside")), ("within", In("tools")), ("untrusted", In("closed")) })
        {
            Put(In(name), entry);
            Directory.CreateDirectory(Path.GetDirectoryName(In(name, wrapper))!);
            ModelWindow.LinkFolder(Path.GetFullPath(In(name, wrapper)), target);
        }
        LinkScope scope = Scope() with { Trusts = folder => !PathNames.Within(folder, In("closed")) };
        LinkRefusal refusal = Refused(LinkRefusalKind.WrapperOutside, Admit(scope, "out"));
        Assert.Equal($"{wrapper}/{file} of out leads outside the trusted folder, so its build is not run.", refusal.Reason);
        Refused(LinkRefusalKind.WrapperOutside, Admit(scope, "untrusted"));
        Taken(Admit(Scope(), "untrusted"));
        Taken(Admit(scope, "within"));
    }

    /// <summary>What may not be looked at is neither a build nor none, wherever it lies; the same folders are what they are once it may.</summary>
    [Fact]
    public void WhatCannotBeReadIsNotTakenForNothing()
    {
        Put(In("empty"), "readme.txt");
        Put(In("module"), "Module.iml");
        foreach (string folder in new[] { "list", "hidden" })
        {
            Put(In(folder), "readme.txt");
            Directory.CreateDirectory(In(folder, ".idea"));
            File.WriteAllText(In(folder, ".idea", "modules.xml"), """<project><module filepath="$PROJECT_DIR$/far/Far.iml" /></project>""");
        }
        Put(In("hidden", "far"), "Far.iml");
        (string Folder, string Hidden, FolderBuild Else)[] all =
        [
            ("empty", In("empty"), FolderBuild.None), ("module", In("module"), new(JvmBuildSystem.Idea, "Module.iml", null)),
            ("list", In("list", ".idea", "modules.xml"), FolderBuild.None), ("list", In("list", ".idea"), FolderBuild.None),
            ("hidden", In("hidden", "far"), new(JvmBuildSystem.Idea, ".idea/modules.xml", null)),
        ];
        foreach ((string folder, string hidden, FolderBuild otherwise) in all)
        {
            Assert.Equal(otherwise, FolderBuild.Of(In(folder)));
            using (new HiddenFromAll(hidden))
            {
                FolderBuild found = FolderBuild.Of(In(folder));
                Assert.True(found is { IsUnreadable: true, System: null, EntryFile: null, Problem: not null }, $"{hidden}: {found}");
                Refused(LinkRefusalKind.Unreadable, Admit(Scope(), folder));
            }
            Assert.Equal(otherwise, FolderBuild.Of(In(folder)));
        }
    }

    /// <summary>Nothing is looked at below a folder that is not trusted, and the search says that it passed something over.</summary>
    [Fact]
    public void ASearchLooksAtNothingBelowAnUntrustedFolder()
    {
        Assert.All(new[] { "closed/inner", "open/inner" }, folder => Put(In(folder), "pom.xml"));
        System.Collections.Concurrent.ConcurrentBag<string> asked = [];
        LinkScope scope = Scope() with { Trusts = folder => { asked.Add(folder); return !PathNames.Same(folder, In("closed")); } };
        LinkCandidates found = LinkDiscovery.Find(scope, [], null, TestContext.Current.CancellationToken);
        Assert.Equal(["open/inner"], found.Found.Select(link => link.Path));
        Assert.True(found.CutShort);
        Assert.Contains(asked, folder => PathNames.Same(folder, In("open", "inner")));
        Assert.DoesNotContain(asked, folder => PathNames.IsUnder(folder, In("closed")));
        found = LinkDiscovery.Find(Scope(), [], null, TestContext.Current.CancellationToken);
        Assert.Equal(["closed/inner", "open/inner"], found.Found.Select(link => link.Path));
        Assert.False(found.CutShort);
    }

    [Fact]
    public void ASearchProposesWhatCouldBeLinkedAndSaysWhereItStopped()
    {
        Put(Opened, "settings.gradle");
        Assert.All(new[] { "a", "a/inner", "b/c", "app", "app/demo", "linked", "target/x", "node_modules/x", ".git/x", "build/x", ".gradle/x" }, folder => Put(In(folder), "pom.xml"));
        Put(Path.Combine(root, "outside"), "pom.xml");
        ModelWindow.LinkFolder(In("out"), Path.Combine(root, "outside"));
        ModelWindow.LinkFolder(In("alias"), In("b"));
        LinkScope scope = Scope(Model(Opened, "gradle", "settings.gradle", [new(":", Opened)], Module("app", ":", ":app", In("app"))));
        LinkedBuild linked = Taken(Admit(scope, "linked"));
        (string[] Found, bool CutShort) Search(LinkSearchLimits? limits = null, LinkScope? by = null) =>
            LinkDiscovery.Find(by ?? scope, [linked], limits, TestContext.Current.CancellationToken) is var search ? ([.. search.Found.Select(link => link.Path)], search.CutShort) : default;

        (string[] found, bool cut) = Search();
        Assert.Equal(["a", "app/demo", "b/c"], found);
        Assert.False(cut);
        (found, cut) = Search(new(Depth: 1));
        Assert.Equal(["a"], found);
        Assert.True(cut);
        (found, cut) = Search(new(Results: 2));
        Assert.Equal(["a", "app/demo"], found);
        Assert.True(cut);
        Assert.False(Search(new(Results: 3)).CutShort);
        Assert.True(Search(new(Folders: 3)).CutShort);
        Assert.Empty(Search(by: scope with { Trusts = _ => false }).Found);
        // It links nothing.
        Assert.False(File.Exists(RegistryFile));
        using CancellationTokenSource cancelled = new();
        cancelled.Cancel();
        Assert.Throws<OperationCanceledException>(() => LinkDiscovery.Find(scope, [], null, cancelled.Token));
    }
}
