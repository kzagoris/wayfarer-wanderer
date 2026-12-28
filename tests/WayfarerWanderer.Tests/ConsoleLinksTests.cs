using Passenger.Text;
using WayfarerWanderer.App.Shell.ToolWindows;

namespace WayfarerWanderer.Tests;

/// <summary>ConsoleLinks (Step 4a): Java and Kotlin stack frames, compiler messages, terminal paths, web
/// addresses and OSC 8 links, each found off the UI thread and kept per line. Sources are the real Maven
/// fixture's roots where the fixture has the file, and a fake disk / class resolver where it does not.</summary>
public class ConsoleLinksTests
{
    private static readonly string Maven = Repo.At("tests/fixtures/jvm/maven");
    private static readonly string AppSources = Path.Combine(Maven, "app", "src", "main", "java");
    private static readonly string ServiceSources = Path.Combine(Maven, "service", "src", "main", "java");
    private static readonly string LibraryJava = Path.Combine(Maven, "library", "src", "main", "java");
    private static readonly string LibraryKotlin = Path.Combine(Maven, "library", "src", "main", "kotlin");
    private static readonly string MainJava = Path.Combine(AppSources, "example", "Main.java");
    private static readonly string GreetingKt = Path.Combine(LibraryKotlin, "example", "Greeting.kt");

    private static string[] FixtureRoots() => [AppSources, ServiceSources, LibraryJava, LibraryKotlin];

    /// <summary>A links engine whose answers land at once on the answering thread, so a test waits on
    /// <see cref="ConsoleLinks.Looking"/> clearing rather than on a dispatcher it does not own.</summary>
    private static ConsoleLinks Links(bool filePaths = false) => new()
    {
        FilePaths = filePaths,
        PostToUi = work => work(),
        SourceRoots = FixtureRoots,
        Folders = () => [Maven],
    };

    private static async Task<IReadOnlyList<FoundLink>> UntilAsync(ConsoleLinks links, string line,
        Func<IReadOnlyList<FoundLink>, bool>? done = null)
    {
        done ??= found => found.Count > 0;
        long deadline = Environment.TickCount64 + 10_000;
        while (true)
        {
            IReadOnlyList<FoundLink> found = links.In(line.AsSpan());
            if (done(found))
            {
                return found;
            }
            Assert.True(Environment.TickCount64 < deadline,
                $"no link settled for '{line}' (looking={links.Looking}, found={found.Count})");
            await Wait.ForAsync(TimeSpan.FromMilliseconds(5), "between looks at the links found");
        }
    }

    /// <summary>Waits until every lookup the line raised has landed (a known miss settled, a frame left plain).</summary>
    private static async Task<IReadOnlyList<FoundLink>> SettledAsync(ConsoleLinks links, string line)
    {
        _ = links.In(line.AsSpan());
        await Wait.UntilAsync(() => !links.Looking, $"the lookups for '{line}' to settle");
        return links.In(line.AsSpan());
    }

    private static void AssertSpan(FoundLink link, string line, string expected)
    {
        Assert.Equal(expected, line.Substring(link.Start, link.Length));
    }

    [Fact]
    public async Task PlainJavaFrameResolvesUnderSourceRoots()
    {
        int resolved = 0;
        ConsoleLinks links = Links();
        links.ResolveClass = (_, _, _) =>
        {
            Interlocked.Increment(ref resolved);
            return Task.FromResult<LinkTarget?>(null);
        };
        const string line = "\tat example.Main.main(Main.java:4)";
        IReadOnlyList<FoundLink> found = await UntilAsync(links, line);
        FileLink file = Assert.IsType<FileLink>(Assert.Single(found).Target);
        Assert.Equal(MainJava, file.Path);
        Assert.Equal(new TextPosition(3, 0), file.Position);
        AssertSpan(found[0], line, "Main.java:4");
        Assert.False(found[0].Hidden);
        // Found under a source root, so the class resolver was never needed.
        Assert.Equal(0, Volatile.Read(ref resolved));
    }

    [Fact]
    public async Task ClassloaderAndModulePrefixedFramesResolve()
    {
        ConsoleLinks links = Links();
        const string classloader = "at app//example.Main.main(Main.java:5)";
        IReadOnlyList<FoundLink> found = await UntilAsync(links, classloader);
        FileLink file = Assert.IsType<FileLink>(found[0].Target);
        Assert.Equal(MainJava, file.Path);
        Assert.Equal(new TextPosition(4, 0), file.Position);
        AssertSpan(found[0], classloader, "Main.java:5");

        const string module = "at my.loader/my.mod@1.0/example.Main.<init>(Main.java:3)";
        found = await UntilAsync(links, module);
        file = Assert.IsType<FileLink>(found[0].Target);
        Assert.Equal(MainJava, file.Path);
        Assert.Equal(new TextPosition(2, 0), file.Position);
        AssertSpan(found[0], module, "Main.java:3");
    }

    [Fact]
    public async Task InnerClassLambdaAndInitFramesUseTheOuterFile()
    {
        string root = TestFolders.Create("wayfarer-consolelinks-");
        string file = Path.Combine(root, "com", "example", "Outer.java");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, "package com.example;\nclass Outer { static class Inner { void run() {} } }\n");
        try
        {
            ConsoleLinks links = Links();
            links.SourceRoots = () => [root];

            const string inner = "at com.example.Outer$Inner.run(Outer.java:42)";
            IReadOnlyList<FoundLink> found = await UntilAsync(links, inner);
            FileLink link = Assert.IsType<FileLink>(found[0].Target);
            Assert.Equal(file, link.Path);
            Assert.Equal(new TextPosition(41, 0), link.Position);
            AssertSpan(found[0], inner, "Outer.java:42");

            const string lambda = "at com.example.Outer.lambda$main$0(Outer.java:7)";
            found = await UntilAsync(links, lambda);
            link = Assert.IsType<FileLink>(found[0].Target);
            Assert.Equal(file, link.Path);
            Assert.Equal(new TextPosition(6, 0), link.Position);
        }
        finally
        {
            TestFolders.Delete(root);
        }
    }

    [Fact]
    public async Task KotlinFacadeFrameResolvesUnderSourceRoots()
    {
        ConsoleLinks links = Links();
        const string line = "at example.GreetingKt.message(Greeting.kt:3)";
        IReadOnlyList<FoundLink> found = await UntilAsync(links, line);
        FileLink file = Assert.IsType<FileLink>(found[0].Target);
        Assert.Equal(GreetingKt, file.Path);
        Assert.Equal(new TextPosition(2, 0), file.Position);
        AssertSpan(found[0], line, "Greeting.kt:3");
    }

    [Fact]
    public async Task LibraryFrameResolvesThroughResolveClass()
    {
        int calls = 0;
        ConsoleLinks links = Links();
        links.ResolveClass = (className, file, _) =>
        {
            Interlocked.Increment(ref calls);
            return Task.FromResult<LinkTarget?>(className == "java.lang.Thread"
                ? new LibraryLink(className, file, 0, "jdt://java.base/java.lang.Thread")
                : null);
        };
        const string line = "at java.base/java.lang.Thread.run(Thread.java:1583)";
        IReadOnlyList<FoundLink> found = await UntilAsync(links, line);
        FoundLink link = Assert.Single(found);
        LibraryLink library = Assert.IsType<LibraryLink>(link.Target);
        Assert.Equal("java.lang.Thread", library.ClassName);
        Assert.Equal("Thread.java", library.FileName);
        // The frame's own line, not the resolver prototype's.
        Assert.Equal(1583, library.Line);
        Assert.Equal("jdt://java.base/java.lang.Thread", library.Uri);
        AssertSpan(link, line, "Thread.java:1583");
        Assert.Equal(1, Volatile.Read(ref calls));
    }

    [Fact]
    public async Task ClassResolvedToAFileUsesTheFrameLine()
    {
        ConsoleLinks links = Links();
        links.SourceRoots = () => [];
        links.ResolveClass = (_, _, _) =>
            Task.FromResult<LinkTarget?>(new FileLink("/elsewhere/Ghost.kt", default));
        const string line = "at com.example.Ghost.run(Ghost.kt:9)";
        IReadOnlyList<FoundLink> found = await UntilAsync(links, line);
        FileLink file = Assert.IsType<FileLink>(Assert.Single(found).Target);
        Assert.Equal("/elsewhere/Ghost.kt", file.Path);
        Assert.Equal(new TextPosition(8, 0), file.Position);
        AssertSpan(found[0], line, "Ghost.kt:9");
    }

    [Fact]
    public async Task UnresolvableFrameStaysPlainText()
    {
        int calls = 0;
        ConsoleLinks links = Links();
        links.ResolveClass = (_, _, _) =>
        {
            Interlocked.Increment(ref calls);
            return Task.FromResult<LinkTarget?>(null);
        };
        const string line = "at com.example.Ghost.run(Ghost.java:9)";
        _ = links.In(line.AsSpan());
        await Wait.UntilAsync(() => Volatile.Read(ref calls) >= 1 && !links.Looking);
        IReadOnlyList<FoundLink> found = links.In(line.AsSpan());
        Assert.Empty(found);
        // The negative answer is kept: drawing the line again asks nothing new.
        Assert.Empty(links.In(line.AsSpan()));
        Assert.Equal(1, Volatile.Read(ref calls));
    }

    [Fact]
    public void UnknownSourceAndNativeFramesHaveNoLink()
    {
        ConsoleLinks links = Links();
        Assert.Empty(links.In("\tat example.Main.nativeThing(Native Method)".AsSpan()));
        Assert.Empty(links.In("\tat example.Main.mystery(Unknown Source)".AsSpan()));
        Assert.False(links.Looking);
    }

    [Fact]
    public async Task CausedByLinksTheExceptionClassWhenItResolves()
    {
        HashSet<string> files = new(StringComparer.Ordinal)
        {
            TestPaths.Of("/work/src/com/example/MyException.java"),
        };
        ConsoleLinks links = Links();
        links.SourceRoots = () => [TestPaths.Of("/work/src")];
        links.FileExists = files.Contains;
        links.DirectoryExists = _ => false;

        const string line = "Caused by: com.example.MyException: boom";
        IReadOnlyList<FoundLink> found = await UntilAsync(links, line);
        FoundLink link = Assert.Single(found);
        FileLink file = Assert.IsType<FileLink>(link.Target);
        Assert.Equal(TestPaths.Of("/work/src/com/example/MyException.java"), file.Path);
        Assert.Equal(new TextPosition(0, 0), file.Position);
        AssertSpan(link, line, "com.example.MyException");

        const string thread = "Exception in thread \"main\" com.example.MyException: boom";
        found = await UntilAsync(links, thread);
        AssertSpan(found[0], thread, "com.example.MyException");
    }

    [Fact]
    public async Task JavacMessagesResolveAbsoluteAndRelative()
    {
        ConsoleLinks links = Links();
        links.Folders = () => [Path.Combine(Maven, "app")];

        string absolute = $"{MainJava}:4:9: error: cannot find symbol";
        IReadOnlyList<FoundLink> found = await UntilAsync(links, absolute);
        FileLink file = Assert.IsType<FileLink>(found[0].Target);
        Assert.Equal(MainJava, file.Path);
        Assert.Equal(new TextPosition(3, 8), file.Position);
        AssertSpan(found[0], absolute, $"{MainJava}:4:9");
        Assert.False(found[0].Hidden);

        const string relative = "src/main/java/example/Main.java:4: warning: unchecked";
        found = await UntilAsync(links, relative);
        file = Assert.IsType<FileLink>(found[0].Target);
        Assert.Equal(MainJava, Path.GetFullPath(file.Path));
        Assert.Equal(new TextPosition(3, 0), file.Position);
        AssertSpan(found[0], relative, "src/main/java/example/Main.java:4");
    }

    [Fact]
    public async Task MavenCompilerMessageWithBracketedPlaceResolves()
    {
        ConsoleLinks links = Links();
        string line = $"[ERROR] {MainJava}:[4,2] cannot find symbol";
        IReadOnlyList<FoundLink> found = await UntilAsync(links, line);
        FileLink file = Assert.IsType<FileLink>(found[0].Target);
        Assert.Equal(MainJava, file.Path);
        Assert.Equal(new TextPosition(3, 1), file.Position);
        AssertSpan(found[0], line, $"{MainJava}:[4,2]");
    }

    [Fact]
    public async Task KotlincMessagesResolveFileAndParenthesisedForms()
    {
        ConsoleLinks links = Links();

        string uri = $"e: file://{GreetingKt}:3:1 unresolved reference";
        IReadOnlyList<FoundLink> found = await UntilAsync(links, uri);
        FileLink file = Assert.IsType<FileLink>(found[0].Target);
        Assert.Equal(GreetingKt, file.Path);
        Assert.Equal(new TextPosition(2, 0), file.Position);
        AssertSpan(found[0], uri, $"file://{GreetingKt}:3:1");

        string parenthesised = $"w: {GreetingKt}: (3, 1): parameter never used";
        found = await UntilAsync(links, parenthesised);
        file = Assert.IsType<FileLink>(found[0].Target);
        Assert.Equal(GreetingKt, file.Path);
        Assert.Equal(new TextPosition(2, 0), file.Position);
        AssertSpan(found[0], parenthesised, $"{GreetingKt}: (3, 1)");
    }

    [Fact]
    public async Task FormCompilerMessageResolves()
    {
        HashSet<string> files = new(StringComparer.Ordinal) { "/work/forms/Main.form", TestPaths.Of("/work/forms/Main.form") };
        ConsoleLinks links = Links();
        links.FileExists = files.Contains;
        links.DirectoryExists = _ => false;
        const string line = "/work/forms/Main.form:12: error: class not found";
        IReadOnlyList<FoundLink> found = await UntilAsync(links, line);
        FileLink file = Assert.IsType<FileLink>(found[0].Target);
        Assert.Equal(TestPaths.Of("/work/forms/Main.form"), file.Path);
        Assert.Equal(new TextPosition(11, 0), file.Position);
        AssertSpan(found[0], line, "/work/forms/Main.form:12");
    }

    [Fact]
    public async Task WindowsCompilerPathResolves()
    {
        ConsoleLinks links = Links();
        links.FileExists = path => path == @"C:\dir\File.java";
        links.DirectoryExists = _ => false;
        const string line = @"C:\dir\File.java:12:5: error: bad";
        IReadOnlyList<FoundLink> found = await UntilAsync(links, line);
        FileLink file = Assert.IsType<FileLink>(found[0].Target);
        Assert.Equal(@"C:\dir\File.java", file.Path);
        Assert.Equal(new TextPosition(11, 4), file.Position);
        AssertSpan(found[0], line, @"C:\dir\File.java:12:5");
    }

    [Fact]
    public async Task CompilerPathsWithSpacesAndParenthesesResolve()
    {
        ConsoleLinks links = Links();
        HashSet<string> files = new(StringComparer.Ordinal)
        {
            "/my project (1)/src/Main.java",
            TestPaths.Of("/my project (1)/src/Main.java"),
            @"C:\My Projects\App (v2)\Main.java",
            TestPaths.Of("/my project/Foo.kt"),
        };
        links.FileExists = files.Contains;
        links.DirectoryExists = _ => false;

        const string unix = "/my project (1)/src/Main.java:12: error: bad";
        IReadOnlyList<FoundLink> found = await UntilAsync(links, unix);
        FileLink file = Assert.IsType<FileLink>(found[0].Target);
        Assert.Equal(TestPaths.Of("/my project (1)/src/Main.java"), file.Path);
        Assert.Equal(new TextPosition(11, 0), file.Position);
        AssertSpan(found[0], unix, "/my project (1)/src/Main.java:12");

        const string windows = @"C:\My Projects\App (v2)\Main.java:12:5: error: bad";
        found = await UntilAsync(links, windows);
        file = Assert.IsType<FileLink>(found[0].Target);
        Assert.Equal(@"C:\My Projects\App (v2)\Main.java", file.Path);
        Assert.Equal(new TextPosition(11, 4), file.Position);
        AssertSpan(found[0], windows, @"C:\My Projects\App (v2)\Main.java:12:5");

        string address = TestPaths.AddressOf("/my project/Foo.kt");
        string uri = $"e: {address}:12:5 unresolved reference";
        found = await UntilAsync(links, uri);
        file = Assert.IsType<FileLink>(found[0].Target);
        Assert.Equal(TestPaths.Of("/my project/Foo.kt"), file.Path);
        Assert.Equal(new TextPosition(11, 4), file.Position);
        AssertSpan(found[0], uri, $"{address}:12:5");
    }

    [Fact]
    public void NonAskablePathsAreNeverAskedOfTheDisk()
    {
        int fileChecks = 0, directoryChecks = 0;
        ConsoleLinks links = Links();
        links.FileExists = _ =>
        {
            Interlocked.Increment(ref fileChecks);
            return true;
        };
        links.DirectoryExists = _ =>
        {
            Interlocked.Increment(ref directoryChecks);
            return true;
        };

        string[] lines =
        [
            "//host/share/File.java:12: error: bad",
            @"\\?\C:\dir\File.java:12: error: bad",
        ];
        foreach (string line in lines)
        {
            Assert.Empty(links.In(line.AsSpan()));
            Assert.False(links.Looking);
        }

        // The same gate on a terminal path: an automounted absolute path is never asked either.
        ConsoleLinks terminalLinks = Links(filePaths: true);
        terminalLinks.FileExists = links.FileExists;
        terminalLinks.DirectoryExists = links.DirectoryExists;
        if (!OperatingSystem.IsWindows())
        {
            Assert.Empty(terminalLinks.In("/net/host/share/File.java:12: error: bad".AsSpan()));
            Assert.False(terminalLinks.Looking);
        }

        Assert.Equal(0, Volatile.Read(ref fileChecks));
        Assert.Equal(0, Volatile.Read(ref directoryChecks));
    }

    [Fact]
    public Task OutstandingLookupCompletingAfterForgetIsDiscarded() => OutstandingLookupDiscardedAsync(foldersChanged: false);

    [Fact]
    public Task OutstandingLookupCompletingAfterFoldersChangedIsDiscarded() => OutstandingLookupDiscardedAsync(foldersChanged: true);

    /// <summary>A lookup outstanding when the finder forgets (directly, or because the folders changed)
    /// lands stale: it populates nothing, and the line is found again by a fresh lookup asked after.</summary>
    private static async Task OutstandingLookupDiscardedAsync(bool foldersChanged)
    {
        using ManualResetEventSlim firstGate = new(false);
        using ManualResetEventSlim secondGate = new(false);
        using ManualResetEventSlim entered = new(false);
        int calls = 0;
        ConsoleLinks links = Links();
        links.FileExists = _ =>
        {
            if (Interlocked.Increment(ref calls) == 1)
            {
                entered.Set();
                firstGate.Wait(TimeSpan.FromSeconds(10));
            }
            else
            {
                secondGate.Wait(TimeSpan.FromSeconds(10));
            }
            return true;
        };
        links.DirectoryExists = _ => false;

        using ManualResetEventSlim firstCallbackLanded = new(false);
        int posted = 0;
        Action<Action> basePost = links.PostToUi!;
        links.PostToUi = work => basePost(() =>
        {
            work();
            if (Interlocked.Increment(ref posted) == 1)
            {
                firstCallbackLanded.Set();
            }
        });

        const string line = "/work/File.java:12: error: bad";
        Assert.Empty(links.In(line.AsSpan()));
        await Wait.UntilAsync(() => entered.IsSet);

        if (foldersChanged)
        {
            links.FoldersChanged();
        }
        else
        {
            links.Forget();
        }
        firstGate.Set();
        await Wait.UntilAsync(() => firstCallbackLanded.IsSet);

        // The stale answer populated nothing: the line is read again and asks afresh (still gated).
        Assert.Empty(links.In(line.AsSpan()));
        Assert.True(links.Looking);
        await Wait.UntilAsync(() => Volatile.Read(ref calls) >= 2);
        Assert.Equal(2, Volatile.Read(ref calls));

        secondGate.Set();
        IReadOnlyList<FoundLink> found = await UntilAsync(links, line);
        FileLink file = Assert.IsType<FileLink>(Assert.Single(found).Target);
        Assert.Equal(TestPaths.Of("/work/File.java"), file.Path);
    }

    [Fact]
    public async Task CacheSaturationBeyondKeptDoesNotRescheduleInALoop()
    {
        int calls = 0;
        ConsoleLinks links = Links();
        links.FileExists = _ =>
        {
            Interlocked.Increment(ref calls);
            return true;
        };
        links.DirectoryExists = _ => false;

        // Each line needs at most one disk answer. Deliver it as a UI callback so we can
        // check for rescheduling immediately, without polling once per line.
        async Task DrawAsync(string line)
        {
            TaskCompletionSource<Action> posted = new(TaskCreationOptions.RunContinuationsAsynchronously);
            links.PostToUi = action => posted.TrySetResult(action);
            _ = links.In(line.AsSpan());
            if (links.Looking)
            {
                Action land = await posted.Task.WaitAsync(TimeSpan.FromSeconds(10) * TestRun.TimeScale,
                    TestContext.Current.CancellationToken);
                land();
            }
            Assert.Single(links.In(line.AsSpan()));
            Assert.False(links.Looking, $"Another lookup started for '{line}'");
        }

        const int total = 2100;
        string[] lines = [.. Enumerable.Range(0, total).Select(i => $"/work/File{i}.java:12: error: bad")];
        foreach (string line in lines)
        {
            await DrawAsync(line);
        }
        // Each distinct candidate was asked exactly once to saturate both caches.
        Assert.Equal(total, Volatile.Read(ref calls));

        // Drawing every line again, one at a time: kept lines answer at once, evicted ones ask once more
        // and settle — each candidate at most once more, no rescheduling loop, and every line still links.
        int afterSaturation = Volatile.Read(ref calls);
        foreach (string line in lines)
        {
            await DrawAsync(line);
        }
        int extra = Volatile.Read(ref calls) - afterSaturation;
        Assert.True(extra <= total, $"redrawing re-asked {extra} candidates, as if answers were forgotten in a loop");
    }

    [Fact]
    public void ClassTargetRejectsConflictingPackageAndUnaskableFile()
    {
        const string conflictingFile = """[{"name":"Main","containerName":"org.other","location":{"uri":"file:///work/org/other/Main.java"}}]""";
        Assert.Null(WayfarerWanderer.App.EditorWindow.ConsoleClassTarget(
            TestLanguageSession.Json(conflictingFile), "example.Main", "Main.java"));

        const string conflictingLibrary = """[{"name":"Main","containerName":"org.other","location":{"uri":"jdt://contents/org.other/Main.class"}}]""";
        Assert.Null(WayfarerWanderer.App.EditorWindow.ConsoleClassTarget(
            TestLanguageSession.Json(conflictingLibrary), "example.Main", "Main.java"));

        const string shareFile = """[{"name":"Main","containerName":"example","location":{"uri":"file://host/share/Main.java"}}]""";
        Assert.Null(WayfarerWanderer.App.EditorWindow.ConsoleClassTarget(
            TestLanguageSession.Json(shareFile), "example.Main", "Main.java"));
    }

    [Fact]
    public void ClassTargetPrefersExactQualifiedMatchOverFilenameFallback()
    {
        string answer = $$"""
            [
              { "name": "Main", "containerName": "", "location": { "uri": "{{TestPaths.AddressOf("/work/other/Main.java")}}" } },
              { "name": "Main", "containerName": "example", "location": { "uri": "{{TestPaths.AddressOf("/work/example/Main.java")}}" } }
            ]
            """;
        LinkTarget? target = WayfarerWanderer.App.EditorWindow.ConsoleClassTarget(
            TestLanguageSession.Json(answer), "example.Main", "Main.java");
        Assert.Equal(TestPaths.Of("/work/example/Main.java"), Assert.IsType<FileLink>(target).Path);
    }

    [Fact]
    public void ClassTargetMatchesInnerClassByItsOuterAndByItsContainerMember()
    {
        string outer = $$$"""[{"name":"Outer","containerName":"example","location":{"uri":"{{{TestPaths.AddressOf("/work/example/Outer.java")}}}"}}]""";
        LinkTarget? target = WayfarerWanderer.App.EditorWindow.ConsoleClassTarget(
            TestLanguageSession.Json(outer), "example.Outer$Inner", "Outer.java");
        Assert.Equal(TestPaths.Of("/work/example/Outer.java"), Assert.IsType<FileLink>(target).Path);

        string nestedOuter = $$$"""[{"name":"A","containerName":"example","location":{"uri":"{{{TestPaths.AddressOf("/work/example/A.java")}}}"}}]""";
        target = WayfarerWanderer.App.EditorWindow.ConsoleClassTarget(
            TestLanguageSession.Json(nestedOuter), "example.A$B$C", "A.java");
        Assert.Equal(TestPaths.Of("/work/example/A.java"), Assert.IsType<FileLink>(target).Path);

        string member = $$$"""[{"name":"Inner","containerName":"example.Outer","location":{"uri":"{{{TestPaths.AddressOf("/work/example/Outer.java")}}}"}}]""";
        target = WayfarerWanderer.App.EditorWindow.ConsoleClassTarget(
            TestLanguageSession.Json(member), "example.Outer$Inner", "Outer.java");
        Assert.Equal(TestPaths.Of("/work/example/Outer.java"), Assert.IsType<FileLink>(target).Path);
    }

    [Fact]
    public async Task TerminalPathsResolveHiddenWithLineAndColumn()
    {
        ConsoleLinks links = Links(filePaths: true);
        string folder = Path.Combine(Maven, "app");
        links.Folders = () => [folder];

        string line = $"see {MainJava}:4:2 and src/main/java/example/Main.java:4 or {folder} and ./pom.xml";
        IReadOnlyList<FoundLink> found = await UntilAsync(links, line, f => f.Count == 4);
        Assert.Equal(4, found.Count);

        FileLink first = Assert.IsType<FileLink>(found[0].Target);
        Assert.Equal(MainJava, first.Path);
        Assert.Equal(new TextPosition(3, 1), first.Position);
        AssertSpan(found[0], line, $"{MainJava}:4:2");
        Assert.True(found[0].Hidden);

        FileLink second = Assert.IsType<FileLink>(found[1].Target);
        Assert.Equal(MainJava, Path.GetFullPath(second.Path));
        Assert.Equal(new TextPosition(3, 0), second.Position);
        AssertSpan(found[1], line, "src/main/java/example/Main.java:4");
        Assert.True(found[1].Hidden);

        FolderLink third = Assert.IsType<FolderLink>(found[2].Target);
        Assert.Equal(folder, third.Path);
        Assert.True(found[2].Hidden);

        FileLink fourth = Assert.IsType<FileLink>(found[3].Target);
        Assert.Equal(Path.Combine(folder, "pom.xml"), Path.GetFullPath(fourth.Path));
        AssertSpan(found[3], line, "./pom.xml");

        // The terminal hook sees the same links, in its own shape.
        IReadOnlyList<(int Start, int Length, object Target, bool Hidden)> terminal = links.ForTerminal(line.AsSpan());
        Assert.Equal(4, terminal.Count);
        Assert.All(terminal, t => Assert.True(t.Hidden));
        Assert.IsType<FileLink>(terminal[0].Target);
        Assert.IsType<FolderLink>(terminal[2].Target);
    }

    [Fact]
    public async Task RelativeTerminalPathFollowsFoldersChanged()
    {
        IReadOnlyList<string> folders = [Path.Combine(Maven, "app")];
        ConsoleLinks links = Links(filePaths: true);
        links.Folders = () => folders;

        const string line = "src/main/java/example/Main.java:4";
        IReadOnlyList<FoundLink> found = await UntilAsync(links, line);
        Assert.Equal(MainJava, Path.GetFullPath(Assert.IsType<FileLink>(found[0].Target).Path));

        // The shell cd'd elsewhere: the same line now resolves under the new folder, or not at all.
        folders = [Path.Combine(Maven, "library")];
        links.FoldersChanged();
        Assert.Empty(await SettledAsync(links, line));

        const string kotlin = "src/main/kotlin/example/Greeting.kt:3";
        found = await UntilAsync(links, kotlin);
        FileLink file = Assert.IsType<FileLink>(found[0].Target);
        Assert.Equal(GreetingKt, Path.GetFullPath(file.Path));
        Assert.Equal(new TextPosition(2, 0), file.Position);
    }

    [Fact]
    public void WebAddressesTrimTrailingPunctuation()
    {
        ConsoleLinks links = Links(filePaths: true);
        const string line = "See https://example.com/a/b_(c), then http://example.org/x.";
        IReadOnlyList<FoundLink> found = links.In(line.AsSpan());
        Assert.Equal(2, found.Count);
        AssertSpan(found[0], line, "https://example.com/a/b_(c)");
        WayfarerWanderer.App.Shell.ToolWindows.WebLink first =
            Assert.IsType<WayfarerWanderer.App.Shell.ToolWindows.WebLink>(found[0].Target);
        Assert.Equal("https://example.com/a/b_(c)", first.Address.AbsoluteUri);
        Assert.False(found[0].Hidden);
        AssertSpan(found[1], line, "http://example.org/x");
        Assert.False(links.Looking);
    }

    [Fact]
    public void Osc8LinksCoverHttpHttpsAndFileOnly()
    {
        ConsoleLinks links = Links();
        WayfarerWanderer.App.Shell.ToolWindows.WebLink? web =
            Assert.IsType<WayfarerWanderer.App.Shell.ToolWindows.WebLink>(links.LinkForOsc8("https://example.com/x?q=1"));
        Assert.Equal("https", web.Address.Scheme);
        web = Assert.IsType<WayfarerWanderer.App.Shell.ToolWindows.WebLink>(links.LinkForOsc8("http://example.org/"));
        Assert.Equal("http", web.Address.Scheme);

        ProgramFileLink file = Assert.IsType<ProgramFileLink>(links.LinkForOsc8(TestPaths.AddressOf("/tmp/my file.kt")));
        Assert.Equal(TestPaths.Of("/tmp/my file.kt"), file.Path);

        // Addresses <see cref="Passenger.Core.FoundPaths.OfFileAddress"/> refuses — another host's file, an
        // automount's, an escaped share's or device's — are never reconstructed into a path to probe.
        Assert.Null(links.LinkForOsc8("file://host/share/File.java"));
        Assert.Null(links.LinkForOsc8("file:///net/host/share/File.java"));
        Assert.Null(links.LinkForOsc8("file:///%5C%5Chost%5Cshare/File.java"));
        Assert.Null(links.LinkForOsc8(@"file:///%5C%3F%5CC%3A%5Cdir%5CFile.java"));

        Assert.Null(links.LinkForOsc8("javascript:alert(1)"));
        Assert.Null(links.LinkForOsc8("data:text/plain,hi"));
        Assert.Null(links.LinkForOsc8("ftp://example.com/x"));
        Assert.Null(links.LinkForOsc8("not a uri"));
    }

    [Fact]
    public async Task LineDrawnAgainFindsNothingNew()
    {
        int fileChecks = 0;
        int resolveCalls = 0;
        ConsoleLinks links = Links();
        links.FileExists = path =>
        {
            Interlocked.Increment(ref fileChecks);
            return File.Exists(path);
        };
        links.ResolveClass = (className, file, _) =>
        {
            Interlocked.Increment(ref resolveCalls);
            return Task.FromResult<LinkTarget?>(new LibraryLink(className, file, 0, "jdt://java.base/java.lang.Thread"));
        };
        const string line = "at java.base/java.lang.Thread.run(Thread.java:1583)";
        IReadOnlyList<FoundLink> found = await UntilAsync(links, line);
        Assert.Single(found);

        int filesAfter = Volatile.Read(ref fileChecks);
        int resolvesAfter = Volatile.Read(ref resolveCalls);
        long copiedAfter = links.LinesCopied;
        Assert.True(filesAfter > 0);
        Assert.Equal(1, resolvesAfter);

        // A line drawn again (and a terminal reading of it) hits the cache: no disk, no resolver, no new copy.
        Assert.Single(links.In(line.AsSpan()));
        Assert.Single(links.In(line.AsSpan()));
        Assert.Single(links.ForTerminal(line.AsSpan()));
        Assert.Equal(filesAfter, Volatile.Read(ref fileChecks));
        Assert.Equal(resolvesAfter, Volatile.Read(ref resolveCalls));
        Assert.Equal(copiedAfter, links.LinesCopied);
    }

    [Fact]
    public async Task ChangedIsRaisedWhenAnAnswerLands()
    {
        ConsoleLinks links = Links();
        TaskCompletionSource changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        links.Changed += (_, _) => changed.TrySetResult();
        const string line = "\tat example.Main.main(Main.java:4)";
        Assert.Empty(links.In(line.AsSpan()));
        await changed.Task.WaitAsync(TimeSpan.FromSeconds(10) * TestRun.TimeScale, TestContext.Current.CancellationToken);
        IReadOnlyList<FoundLink> found = await UntilAsync(links, line);
        FileLink file = Assert.IsType<FileLink>(Assert.Single(found).Target);
        Assert.Equal(MainJava, file.Path);
    }
}
