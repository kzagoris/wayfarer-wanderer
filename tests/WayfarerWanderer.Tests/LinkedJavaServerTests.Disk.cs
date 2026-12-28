using Passenger.Core;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

// When the server is left alone: it has the very projects, took them without a problem, and would read nothing else on the disk.
public sealed partial class LinkedJavaServerTests
{
    private static readonly byte[] EmptyJar = [0x50, 0x4b, 5, 6, .. new byte[18]];

    /// <summary>Gives the server what a window would: the models of all builds, or the opened folder's own.</summary>
    private Task GiveAsync(Server server) => imports!.JavaModels is { } all ? server.Client.ReloadModelAsync(all, Cancel) : server.Client.ReloadModelAsync(imports.Snapshot!, Cancel);

    /// <summary>One build, or with a link: the module core of the last of them has a library. Answers its folder.</summary>
    private async Task<string> OpenWithLibraryAsync(bool hasLink)
    {
        string of = hasLink ? "server" : ".";
        Directory.CreateDirectory(In(of, "libs"));
        await File.WriteAllBytesAsync(In(of, "libs", "one.jar"), EmptyJar, Cancel);
        if (hasLink) Build(".", new Made("core"));
        Build(of, new Made("core", 17, [In(of, "libs", "one.jar")]));
        await OpenAsync(hasLink ? ["server"] : []);
        return of;
    }

    /// <summary>With nothing linked a model is put before the server, and asked for, only while its folder is trusted, nobody gave it up, and the session has it: looked at again after the disk was, as
    /// the file is put there, and as the server is about to be asked. The one that took its place is given instead.</summary>
    [Theory]
    [InlineData("walk", "kept")]
    [InlineData("walk", "untrusted")]
    [InlineData("walk", "untrusted for a moment")]
    [InlineData("walk", "cancelled")]
    [InlineData("walk", "replaced")]
    [InlineData("put", "kept")]
    [InlineData("put", "untrusted")]
    [InlineData("put", "untrusted for a moment")]
    [InlineData("put", "cancelled")]
    [InlineData("put", "replaced")]
    [InlineData("request", "kept")]
    [InlineData("request", "untrusted")]
    [InlineData("request", "untrusted for a moment")]
    [InlineData("request", "cancelled")]
    public async Task OneBuildIsGivenOnlyWhileItStands(string at, string then)
    {
        string of = await OpenWithLibraryAsync(false);
        WorkspaceSnapshot first = imports!.Snapshot!;
        await using Server server = new(root);
        using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(Cancel);
        int done = 0;
        void Then()
        {
            if (Interlocked.Increment(ref done) > 1) return;
            if (then == "cancelled") stop.Cancel();
            if (then == "replaced") ReplaceNow(of);
            if (then.StartsWith("untrusted", StringComparison.Ordinal)) WorkspaceTrust.TakeBack(root);
            if (then == "untrusted for a moment") WorkspaceTrust.Trust(root);
        }
        if (at == "walk") server.Client.Looked = Then;
        else if (at == "put") server.Client.Giving = Then;
        else server.Client.Asking = Then;
        Exception? ended = await Record.ExceptionAsync(() => server.Client.ReloadModelAsync(first, imports, stop.Token));
        Assert.True(done > 0, "it was never held");
        Assert.Equal(then == "cancelled", ended is OperationCanceledException);
        Assert.Equal(then == "cancelled", ended is not null);
        bool isGiven = then is "kept" or "replaced";
        Assert.Equal((isGiven ? 1 : 0, isGiven || at == "request"), (server.Times, server.HasModel));
        if (!isGiven) return;
        Assert.Equal(then == "replaced", !ReferenceEquals(first, imports.Snapshot));
        Assert.Same(imports.Snapshot, server.Client.Snapshot);
    }

    private void ReplaceNow(string of)
    {
        Build(of, new Made("core", 21, [In(of, "libs", "one.jar")]));
        imports!.ImportAsync(Cancel).Wait(TimeSpan.FromSeconds(30), Cancel);
    }

    private async Task ReadAgainAsync(string of)
    {
        ImportsTaken before = imports!.Taken;
        if (of == ".") await imports.ImportAsync(Cancel);
        else await imports.ReloadAsync(Kept(of), Cancel);
        await Wait.UntilAsync(() => !imports.Taken.IsSame(before) && imports.View.Slices.All(slice => slice.Snapshot is not null), "the build to be read again");
    }

    public static TheoryData<string, bool> OnDisk
    {
        get
        {
            TheoryData<string, bool> rows = [];
            foreach (string what in new[] { "jar length", "jar time", "sources jar", "generated", "source added", "source gone", "source folder gone" })
                foreach (bool hasLink in new[] { false, true }) rows.Add(what, hasLink);
            return rows;
        }
    }

    /// <summary>The same model is given again where the disk is another, once, and not where it is as it was: a jar rewritten in place would be read as it was for as long as the server runs.</summary>
    [Theory]
    [MemberData(nameof(OnDisk))]
    public async Task TheSameModelIsGivenAgainOnlyWhereTheDiskIsAnother(string what, bool hasLink)
    {
        string of = await OpenWithLibraryAsync(hasLink), jar = In(of, "libs", "one.jar");
        Write(Path.Combine(of, "core", "src", "p", "More.java"), "package p;\n\nclass More { }\n");
        await using Server server = new(root);
        int made = 0, looked = 0;
        (server.Client.Projected, server.Client.Looked) = (() => made++, () => looked++);
        await GiveAsync(server);
        Assert.Equal((1, 1, 1), (looked, made, server.Times));
        await GiveAsync(server);
        await ReadAgainAsync(of);
        await GiveAsync(server);
        Assert.Equal((3, 1, 1), (looked, made, server.Times));

        DateTime time = File.GetLastWriteTimeUtc(jar);
        if (what == "jar length")
        {
            await File.WriteAllBytesAsync(jar, [.. EmptyJar, 0], Cancel);
            File.SetLastWriteTimeUtc(jar, time);
        }
        else if (what == "jar time") File.SetLastWriteTimeUtc(jar, time.AddSeconds(1));
        else if (what == "sources jar") await File.WriteAllBytesAsync(In(of, "libs", "one-sources.jar"), EmptyJar, Cancel);
        else if (what == "generated") Write(Path.Combine(of, "core", "target", "generated-sources", "gen", "p", "Gen.java"), "package p;\n\nclass Gen { }\n");
        else if (what == "source added") Write(Path.Combine(of, "core", "src", "p", "Behind.java"), "package p;\n\nclass Behind { }\n");
        else if (what == "source gone") File.Delete(In(of, "core", "src", "p", "More.java"));
        else Directory.Delete(In(of, "core", "src"), recursive: true);
        await GiveAsync(server);
        Assert.Equal((4, 2, 2), (looked, made, server.Times));
        await GiveAsync(server);
        Assert.Equal((5, 2, 2), (looked, made, server.Times));
    }

    /// <summary>What cannot be read may be another: the server is given its model each time, and is left alone once it was given it with all of the disk known.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AFolderThatCannotBeReadLeavesNothingOut(bool hasLink)
    {
        string of = await OpenWithLibraryAsync(hasLink);
        await using Server server = new(root);
        await GiveAsync(server);
        await GiveAsync(server);
        Assert.Equal(1, server.Times);
        using (new HiddenFromAll(In(of, "core", "src", "p")))
        {
            await GiveAsync(server);
            await GiveAsync(server);
            Assert.Equal(3, server.Times);
        }
        await GiveAsync(server);
        await GiveAsync(server);
        Assert.Equal(4, server.Times);
    }

    /// <summary>A file written as the projects are made is one the server may not have read.</summary>
    [Fact]
    public async Task WhatIsWrittenAsTheProjectsAreMadeIsAnotherDiskTheNextTime()
    {
        string of = await OpenWithLibraryAsync(hasLink: true);
        await using Server server = new(root);
        server.Client.Projected = () => Write(Path.Combine(of, "core", "src", "p", "Meanwhile.java"), "package p;\n\nclass Meanwhile { }\n");
        await GiveAsync(server);
        server.Client.Projected = null;
        await GiveAsync(server);
        Assert.Equal(2, server.Times);
        await GiveAsync(server);
        Assert.Equal(2, server.Times);
    }

    /// <summary>Another model that comes to the same projects is the server's without a word to it, and what is said of its modules is the new model's.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnotherModelOfTheSameProjectsIsNotWritten(bool hasLink)
    {
        string of = await OpenWithLibraryAsync(hasLink), jar = In(of, "libs", "one.jar");
        // Newer than the server's Java, so that something is said of the module.
        Made core = new("core", 26, [jar]);
        Answer(of, core);
        await ReadAgainAsync(of);
        await using Server server = new(root);
        int made = 0, put = 0;
        (server.Client.Projected, server.Client.Giving) = (() => made++, () => put++);
        await GiveAsync(server);
        Assert.StartsWith("core", Assert.Single(server.Client.JavaImportProblems).Summary, StringComparison.Ordinal);

        async Task CallAsync(string label)
        {
            // Its files stay as they are.
            builds.Modules[In(of)] = [core with { Label = label }];
            WorkspaceSnapshot before = Slice(of)!.Snapshot!;
            await ReadAgainAsync(of);
            Assert.NotSame(before, Slice(of)!.Snapshot);
            await GiveAsync(server);
            Assert.Contains(label, Assert.Single(server.Client.JavaImportProblems).Summary, StringComparison.Ordinal);
        }

        await CallAsync("Called otherwise");
        Assert.Equal((2, 1, 1), (made, put, server.Times));
        Assert.False(server.HasStaged);
        if (hasLink) Assert.True(server.Client.Has(Models));
        else Assert.Same(imports!.Snapshot, server.Client.Snapshot);
        await GiveAsync(server);
        Assert.Equal((2, 1, 1), (made, put, server.Times));

        // With another jar in its place the same is written.
        File.SetLastWriteTimeUtc(jar, File.GetLastWriteTimeUtc(jar).AddSeconds(1));
        await CallAsync("Called so again");
        Assert.Equal((3, 2, 2), (made, put, server.Times));
    }

    /// <summary>A server that did not take the model whole is asked again, though model and disk are the same, and is left alone once it did.</summary>
    [Theory]
    [InlineData("refuses", false)]
    [InlineData("refuses", true)]
    [InlineData("has a problem", false)]
    [InlineData("has a problem", true)]
    [InlineData("keeps what it had", false)]
    [InlineData("keeps what it had", true)]
    public async Task AServerThatDidNotTakeTheModelIsAskedAgain(string how, bool hasLink)
    {
        await OpenWithLibraryAsync(hasLink);
        await using Server server = new(root);
        int put = 0;
        server.Client.Giving = () => put++;
        if (how == "refuses") server.Refuses = true;
        else if (how == "has a problem") server.Wrong = "core.main";
        else server.Keeps = "core.main";
        await GiveAsync(server);
        await GiveAsync(server);
        Assert.Equal(2, put);
        (server.Refuses, server.Wrong, server.Keeps) = (false, null, null);
        await GiveAsync(server);
        Assert.Equal(3, put);
        Assert.Empty(server.Client.JavaImportProblems);
        await GiveAsync(server);
        Assert.Equal(3, put);
        // One started anew has nothing.
        await using Server another = new(root);
        await GiveAsync(another);
        Assert.Equal(1, another.Times);
    }

    /// <summary>A model is given anew each time its folder's trust went and came back between two that are equal: nothing of an untrusted folder stays as it was left.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TrustTakenBackAndGivenAgainHasTheModelGivenAnew(bool hasLink)
    {
        string of = await OpenWithLibraryAsync(hasLink);
        await using Server server = new(root);
        await GiveAsync(server);
        await GiveAsync(server);
        Assert.Equal(1, server.Times);
        for (int time = 2; time < 4; time++)
        {
            JavaModels? before = imports!.JavaModels;
            if (hasLink)
            {
                WorkspaceTrust.Decline(In(of));
                Assert.DoesNotContain("core.main@server", (await NamesAsync(server)));
                WorkspaceTrust.Forget(In(of));
                await Wait.UntilAsync(() => imports.JavaModels is { Snapshots.Count: 2 } now && !now.IsSame(before!), "the link to be read again");
            }
            else
            {
                WorkspaceTrust.TakeBack(root);
                WorkspaceTrust.Trust(root);
                await Wait.UntilAsync(() => imports.Snapshot is not null, "the folder's model");
            }
            int had = server.Times;
            await GiveAsync(server);
            Assert.Equal(had + 1, server.Times);
            await GiveAsync(server);
            Assert.Equal(had + 1, server.Times);
        }
        Assert.Contains(hasLink ? "core.main@server" : "core.main", server.Names);
    }

    private async Task<string[]> NamesAsync(Server server)
    {
        await Wait.UntilAsync(() => Slice("server")?.Snapshot is null, "the link to go");
        await GiveAsync(server);
        return server.Names;
    }

    /// <summary>A link that went and is there again by the next model is given anew, though its projects are the ones the server has.</summary>
    [Fact]
    public async Task ALinkUnlinkedAndLinkedAgainIsGivenAnew()
    {
        await OpenWithLibraryAsync(hasLink: true);
        await using Server server = new(root);
        await GiveAsync(server);
        string had = server.Project("core.main@server");
        Assert.Null(await imports!.UnlinkAsync(Kept("server"), Cancel));
        await LinkAsync("server");
        await GiveAsync(server);
        Assert.Equal((2, had), (server.Times, server.Project("core.main@server")));
        await GiveAsync(server);
        Assert.Equal(2, server.Times);
    }

    /// <summary>The base's own failure, made to happen each time: the watcher imports a build once more, and finds the same. Its model is still the one the server has, unless the import is
    /// taken for another as it was.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AModelFoundAgainIsStillTheServers(bool isKept)
    {
        await OpenWithLibraryAsync(hasLink: true);
        await using Server server = new(root);
        await GiveAsync(server);
        imports!.Hold()!.Owners[1].Session.IsEqual = isKept ? imports.Hold()!.Owners[1].Session.IsEqual : static (_, _) => false;
        await ReadAgainAsync("server");
        Assert.Equal(isKept, server.Client.Has(Models));
        // Either way it has nothing to read.
        await GiveAsync(server);
        Assert.Equal((1, true), (server.Times, server.Client.Has(Models)));
    }

    public static TheoryData<string, string, bool> BuiltOutside
    {
        get
        {
            TheoryData<string, string, bool> rows = [];
            foreach (string what in new[] { "nothing", "made the same", "changed", "another made", "gone", "Java's own" })
                foreach ((string of, bool hasLink) in new[] { (".", false), (".", true), ("server", true) }) rows.Add(what, of, hasLink);
            return rows;
        }
    }

    /// <summary>A build outside the IDE leaves the model as it was. As it is read again, the classes Kotlin was compiled to reach Java where they are others than it has, by one compile of that build
    /// alone, and where they are not nothing is compiled.</summary>
    [Theory]
    [MemberData(nameof(BuiltOutside))]
    public async Task ClassesBuiltOutsideReachJavaAsTheBuildIsReadAgain(string what, string of, bool hasLink)
    {
        foreach (string folder in hasLink ? new[] { ".", "server" } : ["."]) BuildKotlin(folder);
        await OpenAsync(hasLink ? ["server"] : []);
        runs.Answer = (start, _) => Task.FromResult(Compiled(start));
        await using Server server = new(root);
        await using JvmLanguageSession session = Classes(server.Client);
        // As a window does it: the opened folder's own is asked to compile as it is read again, a link is not.
        async Task<(int Compiled, int Given)> AgainAsync()
        {
            (int compiled, int given) = (Compiles.Length, server.Times);
            WorkspaceSnapshot had = Slice(of)!.Snapshot!;
            await ReadAgainAsync(of);
            Assert.Same(had, Slice(of)!.Snapshot);
            await GiveAsync(server);
            if (imports!.JavaModels is { } all) session.RefreshLanguageClasses(all, server.Client, of == ".", false, Cancel, error => reported.Add(error.Message), isReload: of == ".");
            else session.RefreshLanguageClasses(imports.Snapshot, server.Client, true, Cancel, error => reported.Add(error.Message), isReload: true);
            await session.KotlinRefresh.WaitAsync(TimeSpan.FromSeconds(30) * TestRun.TimeScale, Cancel);
            Assert.Empty(reported);
            return (Compiles.Length - compiled, server.Times - given);
        }
        await GiveAsync(server);
        Refresh(session, server.Client);
        await session.KotlinRefresh.WaitAsync(TimeSpan.FromSeconds(30) * TestRun.TimeScale, Cancel);
        Assert.Equal(hasLink ? [".", "server"] : ["."], Compiles);
        Assert.Equal((0, 0), await AgainAsync());

        string classes = In(of, "core", "target", "classes", "p"), both = Path.Combine(classes, "Both.class"), project = of == "." ? "core.main" : "core.main@server";
        string? others = hasLink ? ClassesOf(server, of == "." ? "core.main@server" : "core.main") : null;
        if (what == "made the same") File.SetLastWriteTimeUtc(both, File.GetLastWriteTimeUtc(both).AddSeconds(5));
        else if (what == "changed") File.WriteAllText(both, "Lkotlin/Metadata; of outside");
        else if (what == "another made") File.WriteAllText(Path.Combine(classes, "More.class"), "Lkotlin/Metadata; more");
        else if (what == "gone") File.Delete(both);
        else if (what == "Java's own") File.WriteAllText(Path.Combine(classes, "Of.class"), "compiled of Java");
        // The wrapper finds all up to date, but for what is gone.
        if (what != "gone") runs.Answer = (_, _) => Task.FromResult(new ProcessResult(0, [], TimeSpan.Zero));
        bool isOther = what is "changed" or "another made" or "gone";
        // Once for what the disk has, and once for the classes.
        Assert.Equal((isOther ? 1 : 0, what == "nothing" ? 0 : isOther ? 2 : 1), await AgainAsync());
        if (isOther) Assert.Equal(of, Compiles.Except(hasLink && of == "." ? ["server"] : hasLink ? ["."] : []).Single());
        string now = ClassesOf(server, project)!;
        Assert.Equal(what == "changed" ? "outside" : Path.GetFileName(In(of)), Whose(now));
        Assert.Equal(what == "another made", File.Exists(Path.Combine(now, "p", "More.class")));
        Assert.False(File.Exists(Path.Combine(now, "p", "Of.class")));
        if (hasLink) Assert.Equal(others, ClassesOf(server, of == "." ? "core.main@server" : "core.main"));
        Assert.Equal((0, 0), await AgainAsync());
    }

    /// <summary>What is written while the server is being given its projects is given to it the next time, once; the twin with no such write is left alone.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task OfTwoWritesTheLastIsGiven(bool hasLink, bool isWrittenAgain)
    {
        string of = await OpenWithLibraryAsync(hasLink), source = Path.Combine(of, "core", "src", "p", "Of.java");
        await using Server server = new(root);
        await GiveAsync(server);
        Write(source, "package p;\n\nclass Of { int first; }\n");
        server.Client.Giving = () =>
        {
            server.Client.Giving = null;
            if (isWrittenAgain) Write(source, "package p;\n\nclass Of { int first, last; }\n");
        };
        await ReadAgainAsync(of);
        await GiveAsync(server);
        Assert.Null(server.Client.Giving);
        Assert.Equal(2, server.Times);
        for (int time = 0; time < 2; time++)
        {
            await ReadAgainAsync(of);
            await GiveAsync(server);
            Assert.Equal(isWrittenAgain ? 3 : 2, server.Times);
        }
    }

    /// <summary>An answer that leaves a project out is no word that it was taken.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnAnswerThatLeavesAProjectOutIsNotTaken(bool hasLink)
    {
        await OpenWithLibraryAsync(hasLink);
        await using Server server = new(root) { Omits = "core.main" };
        await GiveAsync(server);
        Assert.Contains("core.main", server.Names);
        await GiveAsync(server);
        Assert.Equal(2, server.Times);
        server.Omits = null;
        await GiveAsync(server);
        await GiveAsync(server);
        Assert.Equal(3, server.Times);
    }

    public static TheoryData<string, string> ReadByTheCompile
    {
        get
        {
            TheoryData<string, string> rows = [];
            foreach (string what in new[] { "nothing", "jar", "jar while it compiles", "a sibling's classes", "a sibling's source", "a link to a folder", "a class too large" })
                foreach (string of in new[] { ".", "server" }) rows.Add(what, of);
            return rows;
        }
    }

    /// <summary>What the Kotlin was compiled against is another by now, with its sources, the build files and its classes as they were: an inlined constant is an old one. It is compiled again as the build
    /// is read again, once; where all is as it was, or it is only what the compile itself wrote, nothing is.</summary>
    [Theory]
    [MemberData(nameof(ReadByTheCompile))]
    public async Task WhatTheCompileReadIsCompiledAgainstAgain(string what, string of)
    {
        string jar = In(of, "libs", "one.jar"), sibling = In(of, "lib", "target", "classes", "p", "Const.class"), elsewhere = Path.Combine(state, "elsewhere");
        BuildKotlin(".");
        if (of != ".") BuildKotlin(of);
        Directory.CreateDirectory(Path.GetDirectoryName(jar)!);
        Directory.CreateDirectory(elsewhere);
        await File.WriteAllBytesAsync(jar, EmptyJar, Cancel);
        Build(of, new Made("core", 17, [jar, In(of, "lib", "target", "classes")]) { Kotlin = true }, new Made("lib"));
        string source = Path.Combine(of, "lib", "src", "p", "Const.java");
        Write(source, "package p;\n\nclass Const { }\n");
        await OpenAsync(of == "." ? [] : [of]);
        bool isRewritten = what == "jar while it compiles";
        runs.Answer = (start, _) =>
        {
            ProcessResult made = Compiled(start);
            if (PathNames.Same(start.WorkingDirectory, In(of)))
            {
                // It compiles what it is compiled against too, once.
                Directory.CreateDirectory(Path.GetDirectoryName(sibling)!);
                if (!File.Exists(sibling)) File.WriteAllText(sibling, "compiled of Java");
                if (isRewritten) File.WriteAllBytes(jar, [.. EmptyJar, 0]);
                isRewritten = false;
            }
            return Task.FromResult(made);
        };
        await using Server server = new(root);
        await using JvmLanguageSession session = Classes(server.Client);
        async Task<int> AgainAsync()
        {
            int compiled = Compiles.Length;
            await ReadAgainAsync(of);
            await GiveAsync(server);
            if (imports!.JavaModels is { } all) session.RefreshLanguageClasses(all, server.Client, of == ".", false, Cancel, error => reported.Add(error.Message), isReload: of == ".");
            else session.RefreshLanguageClasses(imports.Snapshot, server.Client, true, Cancel, error => reported.Add(error.Message), isReload: true);
            await session.KotlinRefresh.WaitAsync(TimeSpan.FromSeconds(30) * TestRun.TimeScale, Cancel);
            Assert.Empty(reported);
            return Compiles.Length - compiled;
        }
        await GiveAsync(server);
        Refresh(session, server.Client);
        await session.KotlinRefresh.WaitAsync(TimeSpan.FromSeconds(30) * TestRun.TimeScale, Cancel);
        Assert.Equal(of == "." ? 1 : 2, Compiles.Length);
        if (what != "jar while it compiles") Assert.Equal(0, await AgainAsync());

        if (what == "jar") await File.WriteAllBytesAsync(jar, [.. EmptyJar, 0], Cancel);
        else if (what == "a sibling's classes") await File.WriteAllTextAsync(sibling, "compiled of Java outside", Cancel);
        else if (what == "a sibling's source") Write(source, "package p;\n\nclass Const { int more; }\n");
        else if (what == "a link to a folder") WorkspaceDiskTests.LinkFolder(In(of, "core", "target", "classes", "away"), elsewhere, isJunction: OperatingSystem.IsWindows());
        else if (what == "a class too large")
        {
            await using FileStream large = File.Create(In(of, "core", "target", "classes", "Large.class"));
            large.SetLength(17 * 1024 * 1024);
        }
        bool isDoubt = what is "a link to a folder" or "a class too large";
        Assert.Equal(what == "nothing" ? 0 : 1, await AgainAsync());
        // What stays in doubt is compiled each time; the rest is known again.
        Assert.Equal(isDoubt ? 1 : 0, await AgainAsync());
        if (what == "a link to a folder") Directory.Delete(In(of, "core", "target", "classes", "away"));
    }

    /// <summary>What is remembered of class files is of those there are, not of all there ever were.</summary>
    [Fact]
    public async Task ClassesThatWentAreForgotten()
    {
        BuildKotlin(".");
        await OpenAsync();
        runs.Answer = (start, _) => Task.FromResult(Compiled(start));
        await using Server server = new(root);
        await GiveAsync(server);
        using LanguageClassBridge bridge = new(new JvmBuild(runs), Cache);
        Task RefreshAsync() => bridge.RefreshAsync(server.Client, imports!.Snapshot!, cancel: Cancel, forceCompile: true, isReload: true);
        await RefreshAsync();
        string[] more = [.. Enumerable.Range(0, 3).Select(at => In(".", "core", "target", "classes", $"Java{at}.class"))];
        foreach (string file in more) await File.WriteAllTextAsync(file, "compiled of Java", Cancel);
        await RefreshAsync();
        Assert.Equal(4, bridge.Known);
        foreach (string file in more) File.Delete(file);
        await RefreshAsync();
        Assert.Equal(1, bridge.Known);
        Assert.Single(Compiles);
    }
}
