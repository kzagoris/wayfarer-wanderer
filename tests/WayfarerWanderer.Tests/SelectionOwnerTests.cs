using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Passenger.Core;
using WayfarerWanderer.App;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>Whose a kept or asked for selection is in a folder with linked builds, and what the files say of it. The models are made by hand. The files
/// without an owner (<see cref="Files"/>) were written by the code of commit 4fb74d1c, before a selection had one.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed class SelectionOwnerTests : IDisposable
{
    private static readonly Guid One = Guid.Parse("11111111-1111-1111-1111-111111111111"), Two = Guid.Parse("22222222-2222-2222-2222-222222222222");

    private readonly string above = TestFolders.Create("selection-owner-");
    private readonly string root;

    public SelectionOwnerTests() => Directory.CreateDirectory(root = LinkAdmission.Folder(Path.Combine(above, "desktop")));

    public void Dispose() => TestFolders.Delete(above);

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private string Launches => Path.Combine(root, ".wayfarer", "launches");

    private string Runs => Path.Combine(above, "state", "gradle-runs.json");

    private string LinkedRuns => Path.Combine(above, "state", "linked-gradle-runs.json");

    // Models by hand.

    private static JvmOwnerKey Key(string folder, JvmBuildSystem system) => new(system, folder, system == JvmBuildSystem.Maven ? "pom.xml" : "settings.gradle");

    /// <summary>A build's model; a module is <c>id</c> or <c>id=Main,Other</c> with its main classes in the package demo.</summary>
    private static WorkspaceSnapshot Model(string folder, JvmBuildSystem system, params string[] modules)
    {
        JvmToolchain jdk = new("/jdk", 21, null);
        JvmBuildKey build = new(Key(folder, system), folder);
        return new(1, folder, system, Path.Combine(folder, build.Owner.EntryFile), jdk, [.. modules.Select(said =>
        {
            string[] parts = said.Split('=');
            string at = parts[0] == "." ? folder : Path.Combine(folder, parts[0]);
            return new JvmModule(parts[0], parts[0], at, jdk, jdk, jdk, ["classes", "test"],
                [.. (parts.Length > 1 ? parts[1].Split(',') : []).Select(main => new JvmMainClass("demo." + main, ""))])
            {
                Key = new(build, ":" + parts[0]),
                SourceSets = [new($"{parts[0]}:main", "main", false, [new(Path.Combine(at, "src"), JvmSourceKind.MainJava)], [], [], []) { Key = new(new(build, ":" + parts[0]), "main") }],
            };
        })]) { Builds = [new(build, ":")] };
    }

    private WorkspaceSnapshot Desktop(params string[] modules) => Model(root, JvmBuildSystem.Gradle, modules);

    private WorkspaceSnapshot Server(params string[] modules) => Model(Path.Combine(root, "server"), JvmBuildSystem.Maven, modules);

    private LinkedWorkspace Workspace(params WorkspaceSnapshot[] models)
    {
        LinkedWorkspace workspace = LinkedWorkspace.Of(root);
        for (int at = 0; at < models.Length; at++) workspace = workspace.With(new(at, Key(models[at].Root, models[at].BuildSystem), models[at], new(SliceState.Current)));
        return workspace;
    }

    private LinkedWorkspace Lacking(LinkedWorkspace workspace, SliceState state, string? reason) =>
        workspace.With(new(1, Key(Path.Combine(root, "server"), JvmBuildSystem.Maven), null, new(state, reason)));

    private static JvmLaunchConfiguration Core => new() { Id = "one", Name = "Main", Module = "core", MainClass = "demo.Main" };

    private static void IsOf(WorkspaceSlice expected, OwnerChoice choice)
    {
        Assert.Null(choice.WhyNot);
        Assert.Equal(OwnerAnswer.Found, choice.Answer);
        Assert.Same(expected, choice.Slice);
    }

    private static void IsNot(OwnerAnswer expected, string why, OwnerChoice choice)
    {
        Assert.Equal((expected, why), (choice.Answer, choice.WhyNot));
        Assert.Null(choice.Slice);
    }

    // The files.

    private static JvmLaunchConfiguration Kept(string id) => new()
    {
        Id = id, Name = "Main", Module = "core", MainClass = "demo.Main", WorkingDirectory = "core", VmOptions = ["-Xmx512m"], Arguments = ["ä", "<b>"],
        Environment = new Dictionary<string, string> { ["A"] = "1" }, SourceSet = id == "set" ? "integration" : "", JavaHome = id == "old" ? "/jdk/21" : "",
    };

    [Theory]
    [InlineData("plain")]
    [InlineData("set")]
    [InlineData("old")]
    public async Task WithoutALinkALaunchFileIsWhatItWas(string id)
    {
        string file = Path.Combine(Launches, id + ".json"), expected = Files.Launch(id);
        LaunchConfigurationStore store = new(Launches);
        await store.SaveAsync(Kept(id), Cancel);
        Assert.Equal(expected, File.ReadAllText(file));
        JvmLaunchConfiguration read = (await store.LoadAsync(id, Cancel))!;
        Assert.Null(read.Owner);
        await store.SaveAsync(read, Cancel);
        Assert.Equal(expected, File.ReadAllText(file));
        Assert.Equal([file], Directory.GetFiles(Launches));

        // With a link the same save has the owner, and nothing else that is new.
        LinkedWorkspace workspace = Workspace(Desktop("core=Main"), Server("core=Main"));
        Assert.Null(SelectionOwners.Stated(Workspace(Desktop("core=Main")), workspace.Slices[0]));
        await store.SaveAsync(read with { Owner = SelectionOwners.Stated(workspace, workspace.Slices[0]) }, Cancel);
        Assert.Equal(expected.Replace("  \"workingDirectory\"", Files.Text("""
              "owner": {
                "folder": ".",
                "buildSystem": "gradle"
              },
              "workingDirectory"
            """), StringComparison.Ordinal), File.ReadAllText(file));
        await store.SaveAsync(read with { Owner = SelectionOwners.Stated(workspace, workspace.Slices[1]) }, Cancel);
        Assert.Equal(expected.Replace("\"module\": \"core\"", "\"module\": \"core (linked build //server)\"", StringComparison.Ordinal).Replace("  \"workingDirectory\"", Files.Text("""
              "owner": {
                "folder": "server",
                "buildSystem": "maven",
                "module": "core"
              },
              "workingDirectory"
            """), StringComparison.Ordinal), File.ReadAllText(file));
        JvmLaunchConfiguration linked = Assert.Single(await store.ListAsync(Cancel));
        Assert.Equal(("core", id == "set" ? "integration" : ""), (linked.Module, linked.SourceSet));
        Assert.True(SelectionOwners.Same(workspace.Slices[1].Key, linked.Owner));
        // Found by its owner alone.
        Assert.Null(store.Find("core", "demo.Main"));
        Assert.Null(store.Find("core", "demo.Main", workspace.Slices[0].Key));
        Assert.Equal(id, store.Find("core", "demo.Main", workspace.Slices[1].Key)?.Id);
    }

    [Theory]
    [InlineData("none")]
    [InlineData("one")]
    [InlineData("several")]
    [InlineData("selected")]
    public void WithoutALinkTheGradleRunsAreWhatTheyWere(string name)
    {
        string expected = Files.Gradle(name);
        GradleRunConfigurations runs = new(Runs, root);
        void Make(GradleRunConfigurations into)
        {
            if (name == "none") into.Select(null);
            else into.Save(new(One, "Run ä", ":core:run", ["--info"]));
            if (name is "several" or "selected") into.Save(new(Two, "Run <b>", "run", []));
            if (name is "several") into.Select(null);
            if (name is "selected") into.Select(One);
        }
        Make(runs);
        Assert.Equal(expected, File.ReadAllText(Runs));
        GradleRunConfigurations again = new(Runs, root);
        Assert.All(again.Read().Configurations, run => Assert.Null(run.Owner));
        again.Select(again.Read().Selected);
        Assert.Equal(expected, File.ReadAllText(Runs));
        Assert.False(File.Exists(LinkedRuns));

        // With a link the same save has the owner.
        again.Save(new(One, "Run ä", ":core:run", ["--info"]) { Owner = Key(root, JvmBuildSystem.Gradle) });
        Assert.Contains(Files.Text("""
                  "owner": {
                    "folder": ".",
                    "buildSystem": "gradle"
                  }
            """), File.ReadAllText(Runs), StringComparison.Ordinal);
        Assert.False(File.Exists(LinkedRuns));
    }

    /// <summary>The runs of links lie apart, where an older version, which has none of them, writes over nothing.</summary>
    [Fact]
    public void AnOlderVersionKeepsTheRunsOfLinks()
    {
        string server = Path.Combine(root, "server");
        GradleRunConfigurations runs = new(Runs, root);
        runs.Save(new(One, "Own", ":core:run", ["--info"]));
        runs.Save(new(Two, "Linked", ":core:run", []) { Owner = Key(server, JvmBuildSystem.Gradle) });
        Assert.Equal(Files.Text("""
            {
              "version": 1,
              "configurations": [
                {
                  "id": "22222222-2222-2222-2222-222222222222",
                  "name": "Linked",
                  "task": ":core:run",
                  "arguments": [],
                  "owner": {
                    "folder": "server",
                    "buildSystem": "gradle"
                  }
                }
              ]
            }
            """), File.ReadAllText(LinkedRuns));
        string linked = File.ReadAllText(LinkedRuns);

        BaseGradleRuns old = new(Runs);
        Assert.Equal(("Own", ":core:run"), (Assert.Single(old.Read().Configurations).Name, old.Read().Configurations[0].Task));
        // The selected one is none it knows.
        Assert.Equal(Two, old.Read().Selected);
        Assert.DoesNotContain(old.Read().Configurations, run => run.Id == Two);
        old.Save(new(One, "Own again", "run", []));
        Assert.Equal(linked, File.ReadAllText(LinkedRuns));

        GradleRunConfigurations.Contents now = new GradleRunConfigurations(Runs, root).Read();
        Assert.Equal(["Own again", "Linked"], now.Configurations.Select(run => run.Name));
        Assert.True(SelectionOwners.Same(Key(server, JvmBuildSystem.Gradle), now.Configurations[1].Owner));
        Assert.Null(now.Configurations[0].Owner);

        // With the last the file goes.
        runs.Remove(Two);
        Assert.False(File.Exists(LinkedRuns));
        Assert.Equal("Own again", Assert.Single(runs.Read().Configurations).Name);
    }

    [Theory]
    [InlineData("{ \"version\": 2, \"configurations\": [] }", "was written by another version of Wayfarer")]
    [InlineData("{ \"version\": 1, \"configurations\": 3 }", "is damaged")]
    [InlineData("{ \"version\": 1", "is damaged")]
    [InlineData(null, "is too long")]
    public void AFileOfLinkedRunsThatDoesNotReadIsNotWrittenOver(string? text, string why)
    {
        GradleRunConfigurations runs = new(Runs, root);
        runs.Save(new(One, "Own", "run", []));
        text ??= "{ \"version\": 1, \"configurations\": [] }" + new string(' ', GradleRunConfigurations.LongestLinked);
        File.WriteAllText(LinkedRuns, text);
        Assert.Contains(why, runs.Reload().LinkedProblem, StringComparison.Ordinal);
        Assert.Equal("Own", Assert.Single(runs.Read().Configurations).Name);
        Assert.Contains(why, Assert.Throws<IOException>(() => runs.Save(new(Two, "Linked", "run", []) { Owner = Key(Path.Combine(root, "server"), JvmBuildSystem.Gradle) })).Message, StringComparison.Ordinal);
        // The opened folder's own are kept as ever.
        runs.Save(new(One, "Own again", "run", []));
        Assert.Equal(text, File.ReadAllText(LinkedRuns));
        Assert.Equal("Own again", Assert.Single(new GradleRunConfigurations(Runs, root).Read().Configurations).Name);
    }

    /// <summary>A first file that does not read, where runs of links are kept or builds are linked, is no empty one: what was chosen is not known, and it is not written over.</summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void AFirstFileThatDoesNotReadIsNotTakenForEmpty(bool hasRunsOfLinks, bool isLinked)
    {
        GradleRunConfigurations runs = new(Runs, root, () => isLinked);
        runs.Save(new(One, "Own", "run", []));
        if (hasRunsOfLinks) runs.Save(new(Two, "Linked", "run", []) { Owner = Key(Path.Combine(root, "server"), JvmBuildSystem.Gradle) });
        Assert.Null(runs.WhyNotSelected);
        string? linked = hasRunsOfLinks ? File.ReadAllText(LinkedRuns) : null;
        File.WriteAllText(Runs, "{ \"configurations\": [");
        runs.Reload();
        if (!hasRunsOfLinks && !isLinked)
        {
            // As 4fb74d1c does.
            Assert.Null(runs.WhyNotSelected);
            runs.Select(null);
            Assert.Equal(Files.Gradle("none"), File.ReadAllText(Runs));
            return;
        }
        Assert.Contains("is damaged", runs.WhyNotSelected, StringComparison.Ordinal);
        foreach (Action change in new Action[] { () => runs.Select(null), () => runs.Remove(Two), () => runs.Save(new(One, "Own again", "run", [])) })
            Assert.Contains("is damaged", Assert.Throws<IOException>(change).Message, StringComparison.Ordinal);
        Assert.Equal("{ \"configurations\": [", File.ReadAllText(Runs));
        Assert.Equal(linked, File.Exists(LinkedRuns) ? File.ReadAllText(LinkedRuns) : null);
        // Deleted, it is none, and the runs of links are there.
        File.Delete(Runs);
        runs.Reload();
        Assert.Null(runs.WhyNotSelected);
        Assert.Equal(hasRunsOfLinks ? ["Linked"] : [], runs.Read().Configurations.Select(run => run.Name));
    }

    /// <summary>A run that goes from one file to the other is in one of them whenever that is stopped, once, and stays chosen.</summary>
    [Theory]
    [InlineData(true, 1)]
    [InlineData(true, 2)]
    [InlineData(false, 1)]
    [InlineData(false, 2)]
    public void ARunThatMovesBetweenTheFilesIsNeverLost(bool toLink, int written)
    {
        GradleRunConfiguration own = new(One, "Own", "run", []) { Owner = Key(root, JvmBuildSystem.Gradle) }, linked = new(One, "Linked", "run", []) { Owner = Key(Path.Combine(root, "server"), JvmBuildSystem.Gradle) };
        GradleRunConfigurations runs = new(Runs, root);
        runs.Save(toLink ? own : linked);
        int files = 0;
        runs.FileWritten = _ =>
        {
            if (++files == written) throw new IOException("Stopped.");
        };
        Assert.Throws<IOException>(() => runs.Save(toLink ? linked : own));
        GradleRunConfigurations again = new(Runs, root);
        GradleRunConfiguration kept = Assert.Single(again.Read().Configurations);
        // The first file says whether it was moved: written second on the way to the links' file, and first on the way back.
        Assert.Equal(toLink && written == 2 ? "Linked" : "Own", kept.Name);
        Assert.Equal(One, again.Read().Selected);
        // The next change leaves it in one file alone.
        again.Save(toLink ? linked : own);
        Assert.Equal((!toLink, toLink), (File.ReadAllText(Runs).Contains("\"name\"", StringComparison.Ordinal), File.Exists(LinkedRuns)));
        Assert.Equal(toLink ? "Linked" : "Own", Assert.Single(new GradleRunConfigurations(Runs, root).Read().Configurations).Name);
    }

    /// <summary>A Gradle run is of a Gradle build whatever its file says, and one kept among those of links is of a link.</summary>
    [Fact]
    public void ARunThatNamesABuildItCannotBeOfIsRefused()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Runs)!);
        string Entry(string folder, string system) => $$"""{ "id": "{{Guid.NewGuid()}}", "name": "{{folder}} {{system}}", "task": "run", "arguments": [], "owner": { "folder": "{{folder}}", "buildSystem": "{{system}}" } }""";
        File.WriteAllText(Runs, $$"""{ "configurations": [ {{Entry(".", "maven")}} ] }""");
        File.WriteAllText(LinkedRuns, $$"""{ "version": 1, "configurations": [ {{Entry("server", "maven")}}, {{Entry(".", "gradle")}}, {{Entry("tools", "gradle")}} ] }""");
        GradleRunConfigurations runs = new(Runs, root);
        LinkedWorkspace workspace = Workspace(Model(root, JvmBuildSystem.Maven, "core"), Server("core"), Model(Path.Combine(root, "tools"), JvmBuildSystem.Gradle, "core"));
        Assert.Equal([". maven", "server maven", ". gradle", "tools gradle"], runs.Read().Configurations.Select(run => run.Name));
        GradleRunConfiguration[] read = runs.Read().Configurations;
        Assert.Equal([OwnerAnswer.OtherSystem, OwnerAnswer.OtherSystem, OwnerAnswer.BadOwner, OwnerAnswer.Found], read.Select(run => OfRun(workspace, run).Answer));
        Assert.Equal("'run' is a task of Gradle, and it was chosen of a build of Maven. Choose it again.", OfRun(workspace, read[1]).WhyNot);
        Assert.Contains("the opened folder's own", OfRun(workspace, read[2]).WhyNot, StringComparison.Ordinal);
        // What is refused is kept as it is.
        string kept = File.ReadAllText(LinkedRuns);
        runs.Select(null);
        Assert.Equal(kept, File.ReadAllText(LinkedRuns));
    }

    /// <summary>What is written beside a run by a newer version, and an entry that is no run, stay as others change.</summary>
    [Fact]
    public void EntriesOfTheLinkedRunsThatDoNotReadAreKept()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Runs)!);
        File.WriteAllText(LinkedRuns, $$"""
            { "version": 1, "configurations": [ { "strange": true }, { "id": "{{One}}", "name": "A", "task": "run", "arguments": [], "later": 5, "owner": { "folder": "server", "buildSystem": "gradle" } },
              { "id": "{{Two}}", "name": "No owner", "task": "run", "arguments": [] } ] }
            """);
        GradleRunConfigurations runs = new(Runs, root);
        Assert.Equal(["A", "No owner"], runs.Read().Configurations.Select(run => run.Name));
        // One there that names no owner is not taken for the opened folder's.
        Assert.Equal(OwnerAnswer.BadOwner, OfRun(Workspace(Desktop("core")), runs.Read().Configurations[1]).Answer);
        Guid three = Guid.NewGuid();
        runs.Save(new(three, "B", "run", []) { Owner = Key(Path.Combine(root, "server"), JvmBuildSystem.Gradle) });
        using JsonDocument now = JsonDocument.Parse(File.ReadAllText(LinkedRuns));
        JsonElement[] entries = [.. now.RootElement.GetProperty("configurations").EnumerateArray()];
        Assert.Equal(4, entries.Length);
        Assert.True(entries[0].GetProperty("strange").GetBoolean());
        Assert.Equal(5, entries[1].GetProperty("later").GetInt32());
        Assert.False(entries[2].TryGetProperty("owner", out _));
        Assert.Equal(three, entries[3].GetProperty("id").GetGuid());
    }

    private static OwnerChoice OfRun(LinkedWorkspace workspace, GradleRunConfiguration run) => SelectionOwners.OfTask(workspace, run.Owner, run.OwnerProblem, run.Task);

    // Whose a selection is.

    [Fact]
    public void EachOfTwoModulesOfANameIsItsOwners()
    {
        LinkedWorkspace workspace = Workspace(Desktop("core=Main"), Model(Path.Combine(root, "server"), JvmBuildSystem.Gradle, "core=Main"));
        foreach (WorkspaceSlice slice in workspace.Slices)
        {
            JvmOwnerKey owner = SelectionOwners.Stated(workspace, slice)!;
            IsOf(slice, SelectionOwners.OfLaunch(workspace, Core with { Owner = owner }));
            IsOf(slice, SelectionOwners.OfTests(workspace, TestSelector.ForClass(owner.System, "core", "demo.ATest") with { Owner = owner }));
            IsOf(slice, SelectionOwners.OfTests(workspace, TestSelector.ForModule(owner.System, "") with { Owner = owner }));
            IsOf(slice, SelectionOwners.OfTask(workspace, owner, null, ":core:run"));
            IsOf(slice, SelectionOwners.OfModule(workspace, owner, "core"));
            IsOf(slice, SelectionOwners.OfFile(workspace, Path.Combine(slice.Root, "core", "src", "demo", "Main.java")));
        }
        // What decides inside an owner takes no other owner's for its own.
        JvmLaunchConfiguration other = Core with { Owner = workspace.Slices[1].Key };
        Assert.Contains("chosen of the build in server", JvmTarget.ForLaunch(workspace.Slices[0].Snapshot!, other).WhyNot, StringComparison.Ordinal);
        Assert.Null(JvmTarget.ForLaunch(workspace.Slices[1].Snapshot!, other).WhyNot);
        foreach (string module in new[] { "core", "" })
        {
            TestSelector tests = TestSelector.ForModule(JvmBuildSystem.Gradle, module) with { Owner = workspace.Slices[1].Key };
            Assert.Contains("chosen of the build in server", JvmTarget.ForTests(workspace.Slices[0].Snapshot!, tests).WhyNot, StringComparison.Ordinal);
            Assert.Null(JvmTarget.ForTests(workspace.Slices[1].Snapshot!, tests).WhyNot);
        }
    }

    [Fact]
    public async Task AnOlderFileIsOfTheOneOwnerThatHasItsModuleAndIsNotWrittenAnew()
    {
        Directory.CreateDirectory(Launches);
        string file = Path.Combine(Launches, "plain.json");
        File.WriteAllText(file, Files.Launch("plain"));
        DateTime written = new(2025, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(file, written);
        LaunchConfigurationStore store = new(Launches);
        JvmLaunchConfiguration old = (await store.LoadAsync("plain", Cancel))!;

        LinkedWorkspace one = Workspace(Desktop("app=App"), Server("core=Main"));
        IsOf(one.Slices[1], SelectionOwners.OfLaunch(one, old));
        // The class decides between two modules of the name, and where neither lists it nothing does.
        LinkedWorkspace byClass = Workspace(Desktop("core=Other"), Server("core=Main"));
        IsOf(byClass.Slices[1], SelectionOwners.OfLaunch(byClass, old));
        Assert.Equal(OwnerAnswer.Ambiguous, SelectionOwners.OfLaunch(Workspace(Desktop("core"), Server("core")), old).Answer);
        LinkedWorkspace unlisted = Workspace(Desktop("core"), Server("web"));
        IsOf(unlisted.Slices[0], SelectionOwners.OfLaunch(unlisted, old));
        // Every build has a root module.
        LinkedWorkspace roots = Workspace(Desktop(".=App"), Server(".=Main"));
        IsOf(roots.Slices[1], SelectionOwners.OfLaunch(roots, old with { Module = "." }));

        IsNot(OwnerAnswer.Ambiguous, "Which 'core' is meant cannot be told. 2 builds have it: desktop (Gradle), server (Maven). Choose it again.",
            SelectionOwners.OfLaunch(Workspace(Desktop("core=Main"), Server("core=Main")), old));
        IsNot(OwnerAnswer.None, "Module 'core' is not in this project.", SelectionOwners.OfLaunch(Workspace(Desktop("app=App"), Server("web")), old));
        Assert.Equal((Files.Launch("plain"), written), (File.ReadAllText(file), File.GetLastWriteTimeUtc(file)));
    }

    [Fact]
    public void ABuildWithoutAModelIsNotTakenForOneWithoutTheModule()
    {
        LinkedWorkspace whole = Workspace(Desktop("core=Main"), Server("web"));
        IsOf(whole.Slices[0], SelectionOwners.OfLaunch(whole, Core));
        LinkedWorkspace failed = Lacking(whole, SliceState.Failed, "Maven said no.");
        IsNot(OwnerAnswer.Ambiguous, "Which 'core' is meant cannot be told. desktop (Gradle) has it, but these builds could not be checked: server (Maven) could not be imported: Maven said no. Choose it again.",
            SelectionOwners.OfLaunch(failed, Core));
        IsNot(OwnerAnswer.None, "Module 'gone' is not in this project. It may be in another build: server (Maven) could not be imported: Maven said no.", SelectionOwners.OfModule(failed, null, "gone"));
        // One that states its owner is not in doubt, and Maven has no Gradle task.
        IsOf(failed.Slices[0], SelectionOwners.OfLaunch(failed, Core with { Owner = failed.Slices[0].Key }));
        IsOf(failed.Slices[0], SelectionOwners.OfTask(failed, null, null, "run"));

        // One that is linked, and none of whose imports has ended.
        LinkedWorkspace importing = Workspace(Desktop("core=Main")).Linking([Key(Path.Combine(root, "server"), JvmBuildSystem.Maven)]);
        IsNot(OwnerAnswer.Ambiguous, "Which 'core' is meant cannot be told. desktop (Gradle) has it, but these builds could not be checked: server (Maven) is still being imported. Choose it again.",
            SelectionOwners.OfLaunch(importing, Core));
    }

    [Fact]
    public async Task ALinksConfigurationKeepsItsOwnerWhileItIsNotLinked()
    {
        LinkedWorkspace linked = Workspace(Desktop("core=Main"), Server("core=Main"));
        LaunchConfigurationStore store = new(Launches);
        await store.SaveAsync(Core with { Owner = linked.Slices[1].Key }, Cancel);
        byte[] before = File.ReadAllBytes(Path.Combine(Launches, "one.json"));

        LinkedWorkspace alone = Workspace(Desktop("core=Main"));
        JvmLaunchConfiguration read = (await store.LoadAsync("one", Cancel))!;
        IsNot(OwnerAnswer.Unlinked, "The build in server is not linked now, so 'core' cannot be run. Link it again, or choose another.", SelectionOwners.OfLaunch(alone, read));
        Assert.Contains("chosen of the build in server", JvmTarget.ForLaunch(alone.Slices[0].Snapshot!, read).WhyNot, StringComparison.Ordinal);
        await store.SaveAsync(read, Cancel);
        Assert.Equal(before, File.ReadAllBytes(Path.Combine(Launches, "one.json")));
        read = (await store.LoadAsync("one", Cancel))!;
        IsOf(linked.Slices[1], SelectionOwners.OfLaunch(linked, read));

        // It is not the one saved for the opened folder's own module, linked or not.
        Assert.Null(JvmTarget.Saved([read], alone.Slices[0].Snapshot!, Core with { Id = "new" }, alone));
        Assert.Null(JvmTarget.Saved([read], alone.Slices[0].Snapshot!, Core with { Id = "new" }));
        Assert.Null(JvmTarget.Saved([read], linked.Slices[0].Snapshot!, Core with { Id = "new", Owner = linked.Slices[0].Key }, linked));
        Assert.Equal("one", JvmTarget.Saved([read], linked.Slices[1].Snapshot!, Core with { Id = "new", Owner = linked.Slices[1].Key }, linked)?.Id);
    }

    [Fact]
    public void AnOlderConfigurationIsSavedForWhatItCanMean()
    {
        JvmLaunchConfiguration old = Core with { IsSaved = true }, wanted = Core with { Id = "new" };
        LinkedWorkspace alone = Workspace(Desktop("core=Main")), both = Workspace(Desktop("core=Main"), Server("core=Main")), one = Workspace(Desktop("app=App"), Server("core=Main"));
        // With one owner it is the very configuration.
        Assert.Same(old, JvmTarget.Saved([old], alone.Slices[0].Snapshot!, wanted, alone));
        Assert.Same(old, JvmTarget.Saved([old], alone.Slices[0].Snapshot!, wanted));
        Assert.All(both.Slices, slice => Assert.Null(JvmTarget.Saved([old], slice.Snapshot!, wanted with { Owner = slice.Key }, both)));
        JvmLaunchConfiguration its = JvmTarget.Saved([old], one.Slices[1].Snapshot!, wanted with { Owner = one.Slices[1].Key }, one)!;
        Assert.Equal(("one", one.Slices[1].Key), (its.Id, its.Owner));
        // Wanted of a link that is gone, it is not the opened folder's settings that are taken.
        Assert.Null(JvmTarget.Saved([old], alone.Slices[0].Snapshot!, wanted with { Owner = both.Slices[1].Key }, alone));
    }

    /// <summary>A launch and the Gradle runs as 0.6.3 wrote them (its <c>LaunchConfigurationStore</c> and <c>GradleRunConfigurations</c>, before owners and source sets) read whole, and are saved word for word as they were.</summary>
    [Fact]
    public async Task WhatTheLastReleaseWithoutLinksKeptOpensAndIsSavedAsItWas()
    {
        const string launch = """
            {
              "id": "one",
              "name": "Main",
              "module": ":core",
              "mainClass": "demo.Main",
              "workingDirectory": "core",
              "jdk": "",
              "javaHome": "C:/jdks/old",
              "profile": "dev",
              "vmOptions": [
                "-Xmx64m"
              ],
              "arguments": [
                "a"
              ],
              "environment": {
                "K": "V"
              },
              "buildTask": "classes",
              "buildArguments": [
                "--info"
              ]
            }
            """;
        const string runs = """
            {
              "configurations": [
                {
                  "id": "00000001-0000-0000-0000-000000000000",
                  "name": "Say",
                  "task": ":core:say",
                  "arguments": [
                    "--info"
                  ]
                }
              ],
              "selected": "00000001-0000-0000-0000-000000000000"
            }
            """;
        string file = Path.Combine(Launches, "one.json");
        Directory.CreateDirectory(Launches);
        Directory.CreateDirectory(Path.GetDirectoryName(Runs)!);
        await File.WriteAllTextAsync(file, launch, Cancel);
        await File.WriteAllTextAsync(Runs, runs, Cancel);

        LaunchConfigurationStore store = new(Launches);
        JvmLaunchConfiguration read = Assert.Single(await store.ListAsync(Cancel));
        Assert.Equal((":core", "demo.Main", "", "C:/jdks/old", "core", "dev", "classes"), (read.Module, read.MainClass, read.SourceSet, read.JavaHome, read.WorkingDirectory, read.Profile, read.BuildTask));
        Assert.Equal(["-Xmx64m", "a", "--info", "V"], [.. read.VmOptions, .. read.Arguments, .. read.BuildArguments, read.Environment["K"]]);
        Assert.Equal((null, null), (read.Owner, read.OwnerProblem));
        File.Delete(file);
        await store.SaveAsync(read, Cancel);
        Assert.Equal(launch.ReplaceLineEndings("\n"), (await File.ReadAllTextAsync(file, Cancel)).ReplaceLineEndings("\n"));

        GradleRunConfigurations kept = new(Runs, root);
        GradleRunConfiguration run = Assert.Single(kept.Read().Configurations);
        Assert.Equal(("Say", ":core:say", "--info", run.Id), (run.Name, run.Task, Assert.Single(run.Arguments), kept.Read().Selected));
        Assert.Equal((null, null, null, null), (run.Owner, run.OwnerProblem, kept.WhyNotRead, kept.WhyNotSelected));
        kept.Select(null);
        Assert.NotEqual(runs.ReplaceLineEndings("\n"), (await File.ReadAllTextAsync(Runs, Cancel)).ReplaceLineEndings("\n"));
        kept.Select(run.Id);
        Assert.Equal(runs.ReplaceLineEndings("\n"), (await File.ReadAllTextAsync(Runs, Cancel)).ReplaceLineEndings("\n"));
        Assert.False(File.Exists(LinkedRuns));
    }

    [Fact]
    public async Task TheOpenedFolderMayMove()
    {
        LinkedWorkspace before = Workspace(Desktop("core=Main"), Server("core=Main"));
        await new LaunchConfigurationStore(Launches).SaveAsync(Core with { Owner = before.Slices[1].Key }, Cancel);
        new GradleRunConfigurations(Runs, root).Save(new(One, "Linked", "run", []) { Owner = Key(Path.Combine(root, "server"), JvmBuildSystem.Gradle) });
        string moved = LinkAdmission.Folder(Path.Combine(above, "elsewhere"));
        Directory.Move(root, moved);
        JvmLaunchConfiguration read = Assert.Single(await new LaunchConfigurationStore(Path.Combine(moved, ".wayfarer", "launches")).ListAsync(Cancel));
        LinkedWorkspace after = LinkedWorkspace.Of(moved).With(new(0, Key(moved, JvmBuildSystem.Gradle), Model(moved, JvmBuildSystem.Gradle, "core=Main"), new(SliceState.Current)))
            .With(new(1, Key(Path.Combine(moved, "server"), JvmBuildSystem.Maven), Model(Path.Combine(moved, "server"), JvmBuildSystem.Maven, "core=Main"), new(SliceState.Current)));
        IsOf(after.Slices[1], SelectionOwners.OfLaunch(after, read));
        Assert.Equal(Path.Combine(moved, "server"), Assert.Single(new GradleRunConfigurations(Runs, moved).Read().Configurations).Owner!.Root);
    }

    [Fact]
    public void AnotherBuildSystemInTheFolderIsAnotherBuild()
    {
        JvmLaunchConfiguration maven = Core with { Owner = Key(Path.Combine(root, "server"), JvmBuildSystem.Maven) };
        LinkedWorkspace same = Workspace(Desktop("core=Main"), Server("core=Main"));
        IsOf(same.Slices[1], SelectionOwners.OfLaunch(same, maven));
        IsNot(OwnerAnswer.OtherSystem, "'core' was chosen of a build of Maven. The build in server is of Gradle now. Choose it again.",
            SelectionOwners.OfLaunch(Workspace(Desktop("core=Main"), Model(Path.Combine(root, "server"), JvmBuildSystem.Gradle, "core=Main")), maven));
        IsNot(OwnerAnswer.OtherSystem, "'core' was chosen of a build of Maven. The opened folder's own build is of Gradle now. Choose it again.",
            SelectionOwners.OfLaunch(Workspace(Desktop("core=Main")), Core with { Owner = Key(root, JvmBuildSystem.Maven) }));
    }

    [Fact]
    public void EachOwnerThatCannotBeRunSaysItsOwnReason()
    {
        LinkedWorkspace whole = Workspace(Desktop("core=Main"), Server("core=Main"));
        JvmLaunchConfiguration its = Core with { Owner = whole.Slices[1].Key };
        IsOf(whole.Slices[1], SelectionOwners.OfLaunch(whole, its));
        foreach (SliceState state in new[] { SliceState.Stale, SliceState.Retained })
        {
            LinkedWorkspace older = whole.With(new(1, whole.Slices[1].Key, whole.Slices[1].Snapshot, new(state, "older")));
            IsOf(older.Slices[1], SelectionOwners.OfLaunch(older, its));
        }
        IsNot(OwnerAnswer.Unlinked, "The build in server is not linked now, so 'core' cannot be run. Link it again, or choose another.", SelectionOwners.OfLaunch(whole.Without(1), its));
        IsNot(OwnerAnswer.Unlinked, "The build in server is not linked now, so 'core' cannot be run. Link it again, or choose another. The list is damaged.", SelectionOwners.OfLaunch(whole.Without(1).WithList("The list is damaged."), its));
        IsNot(OwnerAnswer.NoModel, "The build in server is left out: tools has it.", SelectionOwners.OfLaunch(Lacking(whole, SliceState.Conflict, "tools has it."), its));
        IsNot(OwnerAnswer.NoModel, "The build in server is not trusted, so nothing of it is run.", SelectionOwners.OfLaunch(Lacking(whole, SliceState.Untrusted, "no trust"), its));
        IsNot(OwnerAnswer.NoModel, "The build in server could not be imported: Maven said no.", SelectionOwners.OfLaunch(Lacking(whole, SliceState.Failed, "Maven said no."), its));
        IsNot(OwnerAnswer.NoModel, "The build in server is still being imported, so 'core' cannot be run yet.", SelectionOwners.OfLaunch(whole.Without(1).Linking([its.Owner!]), its));
        // A container has no build of its own; a folder with no link and no model says what it did, by its caller.
        IsNot(OwnerAnswer.NoModel, "The opened folder has no model of a build of its own, so 'core' cannot be run.", SelectionOwners.OfLaunch(whole.Without(0), Core with { Owner = whole.Slices[0].Key }));
        Assert.Equal(new OwnerChoice(OwnerAnswer.NoModel, null, null) { Name = "core" }, SelectionOwners.OfLaunch(LinkedWorkspace.Of(root), Core));
    }

    [Theory]
    [InlineData("""{ "folder": "../server", "buildSystem": "maven", "module": "core" }""", "names a build in ../server, which is not a folder inside")]
    [InlineData("""{ "folder": "a/../../server", "buildSystem": "maven", "module": "core" }""", "which is not a folder inside")]
    [InlineData("""{ "folder": "/server", "buildSystem": "maven", "module": "core" }""", "which is not a folder inside")]
    [InlineData("""{ "folder": ".. .", "buildSystem": "maven", "module": "core" }""", "which is not a folder inside")]
    [InlineData("""{ "folder": "a//b", "buildSystem": "maven", "module": "core" }""", "which is not a folder inside")]
    [InlineData("""{ "folder": "server", "buildSystem": "bazel", "module": "core" }""", "of a build system that is not known here")]
    [InlineData("""{ "folder": "server", "buildSystem": "maven" }""", "does not say which module")]
    [InlineData("""{ "folder": 4 }""", "does not say which folder's build")]
    [InlineData("\"server\"", "does not say which folder's build")]
    [InlineData(null, "does not say which folder's build")]
    public async Task WhatNamesNoFolderInsideIsNoOwner(string? owner, string why)
    {
        owner ??= $$"""{ "folder": "{{new string('a', LinkAdmission.LongestPath + 1)}}", "buildSystem": "maven", "module": "core" }""";
        Directory.CreateDirectory(Launches);
        string file = Path.Combine(Launches, "plain.json");
        File.WriteAllText(file, Files.Launch("plain").Replace("  \"workingDirectory\"", $"  \"owner\": {owner},\n  \"workingDirectory\"", StringComparison.Ordinal));
        LaunchConfigurationStore store = new(Launches);
        JvmLaunchConfiguration read = Assert.Single(await store.ListAsync(Cancel));
        Assert.Null(read.Owner);
        LinkedWorkspace workspace = Workspace(Desktop("core=Main"));
        OwnerChoice choice = SelectionOwners.OfLaunch(workspace, read);
        Assert.Equal(OwnerAnswer.BadOwner, choice.Answer);
        Assert.Contains(why, choice.WhyNot, StringComparison.Ordinal);
        Assert.True(choice.WhyNot!.Length < 500);
        Assert.Equal(choice.WhyNot, JvmTarget.ForLaunch(workspace.Slices[0].Snapshot!, read).WhyNot);
        Assert.Null(JvmTarget.Saved([read], workspace.Slices[0].Snapshot!, Core, workspace));
        // Saved again it is what it was, and names none still.
        await store.SaveAsync(read, Cancel);
        using JsonDocument now = JsonDocument.Parse(File.ReadAllText(file)), was = JsonDocument.Parse(owner);
        Assert.True(JsonElement.DeepEquals(was.RootElement, now.RootElement.GetProperty("owner")));
        Assert.Equal("core", now.RootElement.GetProperty("module").GetString());
        // The same configuration without it runs.
        IsOf(workspace.Slices[0], SelectionOwners.OfLaunch(workspace, read with { OwnerProblem = null }));
    }

    [Fact]
    public void AGradleTaskIsOfTheOneBuildWithItsProject()
    {
        WorkspaceSnapshot tools = Model(Path.Combine(root, "tools"), JvmBuildSystem.Gradle, "gui", "core");
        LinkedWorkspace workspace = Workspace(Desktop("app", "core"), Server("gui"), tools);
        IsOf(workspace.Slices[2], SelectionOwners.OfTask(workspace, null, null, ":gui:run"));
        IsOf(workspace.Slices[0], SelectionOwners.OfTask(workspace, null, null, "app:run"));
        foreach (string task in new[] { "run", ":run", ":core:run", ":docs:site" })
        {
            IsNot(OwnerAnswer.Ambiguous, $"Which '{task}' is meant cannot be told. 2 builds have it: desktop (Gradle), tools (Gradle). Choose it again.", SelectionOwners.OfTask(workspace, null, null, task));
        }
        LinkedWorkspace one = Workspace(Desktop("app"), Server("gui"));
        IsOf(one.Slices[0], SelectionOwners.OfTask(one, null, null, ":docs:site"));
    }

    /// <summary>Two modules of one name in one model are one owner's, who is asked as ever.</summary>
    [Fact]
    public void TwoOfANameInOneBuildAreNoTwoOwners()
    {
        WorkspaceSnapshot tools = Desktop("tools=Main", ":x");
        WorkspaceSnapshot both = tools with { Modules = [tools.Modules[0], tools.Modules[0] with { Root = Path.Combine(root, "included"), Key = new(new(Key(root, JvmBuildSystem.Gradle), Path.Combine(root, "included")), ":") }] };
        LinkedWorkspace workspace = Workspace(both, Server("web"));
        JvmLaunchConfiguration launch = Core with { Module = "tools" };
        IsOf(workspace.Slices[0], SelectionOwners.OfLaunch(workspace, launch));
        // By the base's words (4fb74d1c, JvmTarget.Named).
        Assert.Equal($"Which module 'tools' is cannot be told. 2 modules have that name: tools ({Path.Combine(root, "tools")}), tools ({Path.Combine(root, "included")}).", JvmTarget.ForLaunch(both, launch).WhyNot);
    }

    [Fact]
    public void AFileOfTwoOwnersIsRefused()
    {
        string shared = Path.Combine(root, "shared");
        WorkspaceSnapshot Sharing(WorkspaceSnapshot model) => model with { Modules = [model.Modules[0] with { SourceSets = [model.Modules[0].SourceSets[0] with { Roots = [new(shared, JvmSourceKind.MainJava)] }] }, .. model.Modules.Skip(1)] };
        LinkedWorkspace workspace = Workspace(Sharing(Desktop("app", ".")), Sharing(Server("web", "core")));
        string file = Path.Combine(shared, "demo", "Both.java");
        IsNot(OwnerAnswer.Ambiguous, "Which build Both.java is of cannot be told. 2 builds have it: desktop (Gradle), server (Maven). Choose a configuration that names one.", SelectionOwners.OfFile(workspace, file));
        IsOf(workspace.Slices[1], SelectionOwners.OfFile(workspace, Path.Combine(root, "server", "core", "src", "A.java")));
        // In no set of either: the nearest module's, and never the opened folder's for one in a link.
        IsOf(workspace.Slices[1], SelectionOwners.OfFile(workspace, Path.Combine(root, "server", "core", "notes", "A.java")));
        IsOf(workspace.Slices[0], SelectionOwners.OfFile(workspace, Path.Combine(root, "notes", "A.java")));
        IsNot(OwnerAnswer.None, "A.java is in no module of this project.", SelectionOwners.OfFile(workspace, Path.Combine(root, "server", "notes", "A.java")));
        IsNot(OwnerAnswer.NoModel, "The build in server could not be imported: no.", SelectionOwners.OfFile(Lacking(workspace, SliceState.Failed, "no"), Path.Combine(root, "server", "core", "src", "A.java")));
        LinkedWorkspace alone = Workspace(Sharing(Desktop("app", ".")));
        IsOf(alone.Slices[0], SelectionOwners.OfFile(alone, file));
    }

    // Labels.

    [Fact]
    public void AnOwnerIsNamedOnlyWhereTwoReadAlike()
    {
        LinkedWorkspace workspace = Workspace(Desktop("core=Main,Only", "app=Main,App"), Server("core=Main", "web=App"));
        string Of(int place, string module, string main) =>
            SelectionOwners.LaunchLabel(workspace, workspace.Slices[place].Snapshot!, new() { Module = module, MainClass = "demo." + main, Owner = workspace.Slices[place].Key });
        Assert.Equal(["core · Main (desktop)", "core · Main (server)", "app · Main", "Only", "app · App", "web · App"],
            [Of(0, "core", "Main"), Of(1, "core", "Main"), Of(0, "app", "Main"), Of(0, "core", "Only"), Of(0, "app", "App"), Of(1, "web", "App")]);
        Assert.Equal(["core (desktop)", "core (server)", "web"], [.. workspace.Slices.Select(slice => SelectionOwners.Label(workspace, slice, "core")), SelectionOwners.Label(workspace, workspace.Slices[1], "web")]);
        // As labelled it is found again.
        IsOf(workspace.Slices[0], SelectionOwners.OfModule(workspace, null, "core (desktop)"));
        IsOf(workspace.Slices[1], SelectionOwners.OfModule(workspace, null, "core (server)"));
        Assert.Equal("core", SelectionOwners.OfModule(workspace, null, "core (server)").Name);
        IsNot(OwnerAnswer.None, "Module 'app' is not in server (Maven).", SelectionOwners.OfModule(workspace, null, "app (server)"));
        IsNot(OwnerAnswer.None, "Module 'core (else)' is not in this project.", SelectionOwners.OfModule(workspace, null, "core (else)"));
        OwnerChoice plain = SelectionOwners.OfModule(workspace, null, "core");
        IsNot(OwnerAnswer.Ambiguous, "Which 'core' is meant cannot be told. 2 builds have it: desktop (Gradle), server (Maven). Choose it again.", plain);
        Assert.Equal(workspace.Slices, plain.Candidates);

        // With one owner the base's words (4fb74d1c, EditorWindow.FormatLaunchLabel).
        LinkedWorkspace alone = Workspace(Desktop("core=Main,Only", "app=Main,App"));
        foreach ((string module, string main, string label) in new[] { ("core", "Main", "core · Main"), ("app", "Main", "app · Main"), ("core", "Only", "Only"), ("app", "App", "App") })
        {
            Assert.Equal(label, SelectionOwners.LaunchLabel(alone, alone.Slices[0].Snapshot!, new() { Module = module, MainClass = "demo." + main }));
            Assert.Equal(label, EditorWindow.FormatLaunchLabel(alone.Slices[0].Snapshot!, new() { Module = module, MainClass = "demo." + main }));
        }
        Assert.Equal("Module 'core (desktop)' is not in this project.", JvmTarget.Named(alone.Slices[0].Snapshot!, "core (desktop)").WhyNot);
        IsOf(alone.Slices[0], SelectionOwners.OfModule(alone, null, "core (desktop)"));
    }

    [Fact]
    public void ALinkMayBeCalledWhatTheOpenedFolderIs()
    {
        LinkedWorkspace workspace = Workspace(Desktop("core"), Model(Path.Combine(root, "desktop"), JvmBuildSystem.Maven, "core"));
        Assert.Equal(["core (opened folder)", "core (desktop)"], workspace.Slices.Select(slice => SelectionOwners.Label(workspace, slice, "core")));
        Assert.All(workspace.Slices, slice => IsOf(slice, SelectionOwners.OfModule(workspace, null, SelectionOwners.Label(workspace, slice, "core"))));
        IsNot(OwnerAnswer.Ambiguous, "Which 'core' is meant cannot be told. 2 builds have it: opened folder (Gradle), desktop (Maven). Choose it again.", SelectionOwners.OfModule(workspace, null, "core"));
    }

    // An older Wayfarer.

    [Fact]
    public async Task AnOlderVersionRunsNoOtherBuildsModule()
    {
        // One module has the very name that a plain marker would have.
        LinkedWorkspace workspace = Workspace(Desktop("core=Main", "core (linked build server)=Main"), Server("core=Main"));
        LaunchConfigurationStore store = new(Launches);
        await store.SaveAsync(Core with { Id = "a", Owner = workspace.Slices[0].Key }, Cancel);
        await store.SaveAsync(Core with { Id = "b", Owner = workspace.Slices[1].Key }, Cancel);
        BaseLaunch[] read = [.. Directory.GetFiles(Launches).Order(StringComparer.Ordinal).Select(BaseLaunch.Read)];
        Assert.Null(JvmTarget.Named(workspace.Slices[0].Snapshot!, "core (linked build server)").WhyNot);
        // An id is a name without a slash or a relative path, and neither has two slashes together. That 4fb74d1c itself lists and refuses such a file was seen there.
        Assert.Equal(["core", "core (linked build //server)"], read.Select(one => one.Module));
        Assert.Null(JvmTarget.Named(workspace.Slices[0].Snapshot!, read[0].Module).WhyNot);
        Assert.Equal("Module 'core (linked build //server)' is not in this project.", JvmTarget.Named(workspace.Slices[0].Snapshot!, read[1].Module).WhyNot);
    }

    /// <summary>A label comes back to the one it was given for, or is refused: a module may be called as another build's is labelled.</summary>
    [Fact]
    public void ALabelIsOfOneModuleOrRefused()
    {
        LinkedWorkspace workspace = Workspace(Desktop("core"), Server("core"));
        foreach (WorkspaceSlice slice in workspace.Slices) IsOf(slice, SelectionOwners.OfModule(workspace, null, SelectionOwners.Label(workspace, slice, "core")));

        workspace = Workspace(Desktop("core (server)"), Server("core"));
        Assert.Equal(OwnerAnswer.Ambiguous, SelectionOwners.OfModule(workspace, null, "core (server)").Answer);
        string own = SelectionOwners.Label(workspace, workspace.Slices[0], "core (server)");
        Assert.Equal("core (server) (desktop)", own);
        OwnerChoice named = SelectionOwners.OfModule(workspace, null, own);
        IsOf(workspace.Slices[0], named);
        Assert.Equal("core (server)", named.Name);

        // Two folders that are shown alike, as only so much of a path is.
        string longest = new('a', 210);
        workspace = Workspace(Desktop("main"), Model(Path.Combine(root, longest + "1"), JvmBuildSystem.Gradle, "core"), Model(Path.Combine(root, longest + "2"), JvmBuildSystem.Gradle, "core"));
        string label = SelectionOwners.Label(workspace, workspace.Slices[1], "core");
        Assert.Equal(label, SelectionOwners.Label(workspace, workspace.Slices[2], "core"));
        Assert.Equal(OwnerAnswer.Ambiguous, SelectionOwners.OfModule(workspace, null, label).Answer);
    }

    // What is kept of a run.

    [AvaloniaFact]
    public async Task ResultsOfTwoBuildsAreKeptApart()
    {
        BuildToolWindow build = new();
        TestToolWindow tests = new();
        DebugToolWindow debug = new();
        JvmOwnerKey server = Key(Path.Combine(root, "server"), JvmBuildSystem.Maven), own = Key(root, JvmBuildSystem.Gradle);
        await using ProjectSession session = new(root, () => build, () => tests, () => debug);
        JunitCase Ran(JvmOwnerKey? owner, TestOutcome outcome) => new("demo.ATest", "a", outcome, null, Module: "core", MethodName: "a") { Owner = owner };
        session.PublishCombinedTestResult(new(Guid.NewGuid(), root, TestSelector.ForModule(JvmBuildSystem.Gradle, ""), 1, [Ran(null, TestOutcome.Passed), Ran(server, TestOutcome.Failed)], false));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal([TestOutcome.Passed, TestOutcome.Passed, TestOutcome.Failed], new[] { null, own, server }.Select(owner => session.TestOutcomeFor("demo.ATest", "a", "core", owner: owner)));
        Assert.Equal([TestOutcome.Passed, TestOutcome.Failed], new[] { null, server }.Select(owner => session.TestOutcomeForClass("demo.ATest", "core", owner: owner)));
        Assert.Equal(["core (desktop)", "core (server)"], tests.Roots.Select(row => row.Name));
        session.PublishCombinedTestResult(new(Guid.NewGuid(), root, TestSelector.ForModule(JvmBuildSystem.Gradle, ""), 1, [Ran(server, TestOutcome.Failed)], false));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(["core"], tests.Roots.Select(row => row.Name));
    }

    [Fact]
    public void ATestRunsCasesAndRequestAreOfItsOwner()
    {
        JvmOwnerKey server = Key(Path.Combine(root, "server"), JvmBuildSystem.Gradle);
        foreach (JvmOwnerKey? owner in new[] { null, server })
        {
            TestInvocation run = new(Path.Combine(above, "results"), root, TestSelector.ForClass(JvmBuildSystem.Gradle, "core", "demo.ATest") with { Owner = owner });
            Directory.CreateDirectory(Path.Combine(run.ReportDirectory, "core", "test"));
            File.WriteAllText(Path.Combine(run.ReportDirectory, "core", "test", "TEST-demo.ATest.xml"), """<testsuite name="demo.ATest"><testcase name="a" classname="demo.ATest"/></testsuite>""");
            JunitCase read = Assert.Single(run.Complete(0).Cases);
            Assert.Equal((owner, "test"), (read.Owner, read.SourceSet));
            Assert.Same(owner, run.BuildRequest().Owner);
        }
    }

    /// <summary>What failed is run again of the build it ran of, and so is the last run.</summary>
    [AvaloniaFact]
    public async Task WhatIsRunAgainIsOfTheBuildItWasOf()
    {
        await using ModelWindow on = await ModelWindow.OpenAsync(folder => [HandModels.Module("core", folder, [HandModels.Set("core", "main", false)])]);
        ProjectSession session = on.Window.Session!;
        JvmOwnerKey server = Key(Path.Combine(LinkAdmission.Folder(on.Root), "server"), JvmBuildSystem.Maven);
        JunitCase Failed(JvmOwnerKey? owner, string method) => new("demo.ATest", method, TestOutcome.Failed, "no", Module: "core", MethodName: method) { SourceSet = "gone", Owner = owner };
        List<TestSelector> ran = [];
        session.TestsEnded += result => ran.Add(result.Selector);
        session.PublishCombinedTestResult(new(Guid.NewGuid(), on.Root, TestSelector.ForModule(JvmBuildSystem.Gradle, ""), 1, [Failed(null, "a"), Failed(server, "a"), Failed(server, "b")], false));
        Dispatcher.UIThread.RunJobs();
        Assert.True(on.Window.Actions.TryExecute(EditorActions.RerunFailedTests));
        await Wait.UntilAsync(() => ran.Count == 2 && !session.IsRunning, "both runs to be refused", cancel: Cancel);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal([(null, JvmBuildSystem.Gradle, 1), (server, JvmBuildSystem.Maven, 2)], ran.Select(one => (one.Owner, one.BuildSystem, one.Targets!.Count)));
        Assert.Contains("The build in server is not linked now", string.Join('\n', on.Window.BuildTool.Output), StringComparison.Ordinal);
        Assert.Equal(server, session.LastTestSelector!.Owner);
        // The tip says what the run is refused with.
        Assert.False(on.Window.Actions.TryExecute(EditorActions.RerunTests));
        string tip = on.Window.Actions[EditorActions.RerunTests].WhyNot!()!;
        Assert.Contains("The build in server is not linked now", tip, StringComparison.Ordinal);
        Assert.Equal(1, (await session.RunTestsAsync(session.LastTestSelector!, cancellationToken: Cancel)).ExitCode);
        Dispatcher.UIThread.RunJobs();
        Assert.Contains(tip, string.Join('\n', on.Window.BuildTool.Output), StringComparison.Ordinal);
        // Where nothing that failed can be run again, that is said of the failed ones too; where one can, above, they are offered.
        session.PublishCombinedTestResult(new(Guid.NewGuid(), on.Root, session.LastTestSelector!, 1, [Failed(server, "a")], false));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(tip, on.Window.Actions[EditorActions.RerunFailedTests].WhyNot!());
        Assert.Equal(server, ran[2].Owner);
    }

    /// <summary>A launch configuration as 4fb74d1c reads it (JvmLaunchConfiguration and LaunchConfigurationStore.ListAsync), copied.</summary>
    private sealed record BaseLaunch
    {
        public string Id { get; init; } = Guid.NewGuid().ToString("N");
        public string Name { get; init; } = string.Empty;
        public string Module { get; init; } = string.Empty;
        public string MainClass { get; init; } = string.Empty;
        [JsonIgnore]
        public string SourceSet { get; init; } = string.Empty;
        [JsonInclude]
        [JsonPropertyName("sourceSet")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        private string? KeptSourceSet
        {
            get => SourceSet.Length > 0 ? SourceSet : null;
            init => SourceSet = value ?? string.Empty;
        }
        public string WorkingDirectory { get; init; } = string.Empty;
        public string Jdk { get; init; } = string.Empty;
        public string JavaHome { get; init; } = string.Empty;
        public string Profile { get; init; } = string.Empty;
        public IReadOnlyList<string> VmOptions { get; init; } = [];
        public IReadOnlyList<string> Arguments { get; init; } = [];
        public IReadOnlyDictionary<string, string> Environment { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);
        public string BuildTask { get; init; } = string.Empty;
        public IReadOnlyList<string> BuildArguments { get; init; } = [];

        private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };

        public static BaseLaunch Read(string file)
        {
            using FileStream stream = new(file, FileMode.Open, FileAccess.Read, FileShare.Read, 4096);
            BaseLaunch read = JsonSerializer.Deserialize<BaseLaunch>(stream, JsonOptions)!;
            ArgumentException.ThrowIfNullOrWhiteSpace(read.Module);
            return read;
        }
    }

    private sealed record BaseGradleRun(Guid Id, string Name, string Task, string[] Arguments);

    /// <summary>The Gradle runs as 4fb74d1c reads and writes them (GradleRunConfigurations, with the options of StateFile), copied but for the lock.</summary>
    private sealed class BaseGradleRuns(string file)
    {
        internal sealed record Contents(BaseGradleRun[] Configurations, Guid? Selected);

        private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

        public Contents Read()
        {
            using FileStream stream = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            return JsonSerializer.Deserialize<Contents>(stream, Options) is { Configurations: not null } read ? read : new([], null);
        }

        public void Save(BaseGradleRun configuration)
        {
            Contents current = Read();
            File.WriteAllBytes(file, JsonSerializer.SerializeToUtf8Bytes(new Contents([.. current.Configurations.Where(item => item.Id != configuration.Id), configuration], configuration.Id), Options));
        }
    }

    /// <summary>What 4fb74d1c wrote, byte for byte but for the system's line ends.</summary>
    private static class Files
    {
        public static string Text(string text) => text.ReplaceLineEndings(Environment.NewLine);

        public static string Launch(string id) => Text($$"""
            {
              "id": "{{id}}",
              "name": "Main",
              "module": "core",
              "mainClass": "demo.Main",
            {{(id == "set" ? "  \"sourceSet\": \"integration\",\n" : "")}}  "workingDirectory": "core",
              "jdk": "",
              "javaHome": "{{(id == "old" ? "/jdk/21" : "")}}",
              "profile": "",
              "vmOptions": [
                "-Xmx512m"
              ],
              "arguments": [
                "\u00E4",
                "\u003Cb\u003E"
              ],
              "environment": {
                "A": "1"
              },
              "buildTask": "",
              "buildArguments": []
            }
            """);

        private const string First = """
                {
                  "id": "11111111-1111-1111-1111-111111111111",
                  "name": "Run ä",
                  "task": ":core:run",
                  "arguments": [
                    "--info"
                  ]
                }
            """, Second = """
            ,
                {
                  "id": "22222222-2222-2222-2222-222222222222",
                  "name": "Run <b>",
                  "task": "run",
                  "arguments": []
                }
            """;

        public static string Gradle(string name) => Text(name == "none" ? "{\n  \"configurations\": [],\n  \"selected\": null\n}"
            : $"{{\n  \"configurations\": [\n{First}{(name == "one" ? "" : Second)}\n  ],\n  \"selected\": {(name == "several" ? "null" : $"\"{One}\"")}\n}}");
    }
}
