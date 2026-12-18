using WayfarerWanderer.Jvm;
using WayfarerWanderer.Jvm.Profiling;

namespace WayfarerWanderer.Tests.Profiling;

public sealed class JvmMethodSourceResolverTests
{
    [Fact]
    public void SourceFileAndPackageFindTheFileUnderASourceRoot()
    {
        string root = TestFolders.Create("wayfarer-profile-source-");
        try
        {
            string file = Path.Combine(root, "src", "main", "java", "app", "Widget.java");
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, "package app; class Widget { void run() {} }\n");
            JvmMethodSourceResolver resolver = new(JvmMethodSourceResolver.CustomaryRoots(root), []);
            JvmSourceHit? hit = resolver.TryResolve(Location("app/Widget", "run", "Widget.java"));
            Assert.NotNull(hit);
            Assert.Equal(Path.GetFullPath(file), hit.Path);
            Assert.False(hit.Ambiguous);
        }
        finally
        {
            TestFolders.Delete(root);
        }
    }

    [Fact]
    public void AnInnerClassAndAKotlinFacadeUseTheSourceName()
    {
        string root = TestFolders.Create("wayfarer-profile-names-");
        try
        {
            string javaRoot = Path.Combine(root, "src", "main", "java");
            string kotlinRoot = Path.Combine(root, "src", "main", "kotlin");
            Directory.CreateDirectory(Path.Combine(javaRoot, "app"));
            Directory.CreateDirectory(Path.Combine(kotlinRoot, "app"));
            string outer = Path.Combine(javaRoot, "app", "Outer.java");
            string sample = Path.Combine(kotlinRoot, "app", "Sample.kt");
            File.WriteAllText(outer, "package app; class Outer { class Inner {} }\n");
            File.WriteAllText(sample, "package app\nfun compute(n: Int) = n\n");
            JvmMethodSourceResolver resolver = new(JvmMethodSourceResolver.CustomaryRoots(root), []);
            JvmSourceHit? inner = resolver.TryResolve(Location("app/Outer$Inner", "run", null));
            JvmSourceHit? facade = resolver.TryResolve(Location("app/SampleKt", "compute", null));
            Assert.Equal(Path.GetFullPath(outer), inner?.Path);
            Assert.Equal(Path.GetFullPath(sample), facade?.Path);
        }
        finally
        {
            TestFolders.Delete(root);
        }
    }

    [Fact]
    public void MainWinsWhenTheSameFileIsInTwoRoots()
    {
        string root = TestFolders.Create("wayfarer-profile-ambiguous-");
        try
        {
            string main = Path.Combine(root, "src", "main", "java", "app", "Widget.java");
            string test = Path.Combine(root, "src", "test", "java", "app", "Widget.java");
            Directory.CreateDirectory(Path.GetDirectoryName(main)!);
            Directory.CreateDirectory(Path.GetDirectoryName(test)!);
            File.WriteAllText(main, "class Widget {}\n");
            File.WriteAllText(test, "class Widget {}\n");
            JvmMethodSourceResolver resolver = new(JvmMethodSourceResolver.CustomaryRoots(root), []);
            JvmSourceHit hit = resolver.TryResolve(Location("app/Widget", "run", "Widget.java"))!;
            Assert.True(hit.Ambiguous);
            Assert.Equal(Path.GetFullPath(main), hit.Path);
        }
        finally
        {
            TestFolders.Delete(root);
        }
    }

    [Fact]
    public async Task AClassFileNamesTheSource()
    {
        ToolingJvm jdk = JdkEnvironment.Current.FindTooling();
        string work = TestFolders.Create("wayfarer-profile-class-");
        try
        {
            string sources = Path.Combine(work, "src");
            string classes = Path.Combine(work, "classes");
            Directory.CreateDirectory(Path.Combine(sources, "app"));
            Directory.CreateDirectory(classes);
            string java = Path.Combine(sources, "app", "Outer.java");
            await File.WriteAllTextAsync(java, "package app; public class Outer { public static class Inner {} }\n", TestContext.Current.CancellationToken);
            string javac = Path.Combine(jdk.Home, "bin", OperatingSystem.IsWindows() ? "javac.exe" : "javac");
            ProcessResult compiled = await new ChildProcessRunner().RunAsync(
                Passenger.Core.ChildProcesses.Command(javac, ["-d", classes, java], work),
                cancellationToken: TestContext.Current.CancellationToken);
            Assert.Equal(0, compiled.ExitCode);
            byte[] inner = await File.ReadAllBytesAsync(Path.Combine(classes, "app", "Outer$Inner.class"), TestContext.Current.CancellationToken);
            Assert.Equal("Outer.java", ClassFiles.SourceFile(inner));
            JvmMethodSourceResolver resolver = new([sources], [classes]);
            JvmSourceHit? hit = resolver.TryResolve(Location("app/Outer$Inner", "run", null));
            Assert.Equal(Path.GetFullPath(java), hit?.Path);
        }
        finally
        {
            TestFolders.Delete(work);
        }
    }

    [Fact]
    public async Task SymbolLookupPrefersThePackageAndIsStable()
    {
        string root = TestFolders.Create("wayfarer-profile-symbols-");
        try
        {
            string main = Path.Combine(root, "src", "main", "java", "app", "Widget.java");
            string test = Path.Combine(root, "src", "test", "java", "app", "Widget.java");
            string other = Path.Combine(root, "other", "Widget.java");
            Directory.CreateDirectory(Path.GetDirectoryName(main)!);
            Directory.CreateDirectory(Path.GetDirectoryName(test)!);
            Directory.CreateDirectory(Path.GetDirectoryName(other)!);
            await File.WriteAllTextAsync(main, "class Widget {}\n", TestContext.Current.CancellationToken);
            await File.WriteAllTextAsync(test, "class Widget {}\n", TestContext.Current.CancellationToken);
            await File.WriteAllTextAsync(other, "class Widget {}\n", TestContext.Current.CancellationToken);
            JvmSymbolHit[] hits =
            [
                new("run", "other.Widget", other, 4),
                new("run", "app.Widget", main, 12),
                new("run", "app.Widget", test, 2),
            ];
            JvmMethodSourceResolver resolver = new([root], [], (_, _) => Task.FromResult<IReadOnlyList<JvmSymbolHit>>(hits));
            JvmSourceHit? hit = await resolver.ResolveAsync(Location("app/Widget", "run", "Widget.java"), TestContext.Current.CancellationToken);
            Assert.NotNull(hit);
            Assert.True(hit.Ambiguous);
            Assert.Equal(Path.GetFullPath(main), hit.Path);
            Assert.Equal(12, hit.Line);
            JvmSourceHit? again = await resolver.ResolveAsync(Location("app/Widget", "run", "Widget.java"), TestContext.Current.CancellationToken);
            Assert.Equal(hit, again);
            Assert.Equal([new(main, 12), new(test, 2)], hit.Candidates);
        }
        finally
        {
            TestFolders.Delete(root);
        }
    }

    [Theory]
    [InlineData("/etc/Passwd", "Passwd.java")]
    [InlineData("C:/Windows/Widget", "Widget.java")]
    [InlineData("C:Widget", "Widget.java")]
    [InlineData("//server/share/Widget", "Widget.java")]
    [InlineData("\\\\server\\share\\Widget", "Widget.java")]
    [InlineData("../../outside/Widget", "Widget.java")]
    [InlineData("app/../../outside/Widget", "Widget.java")]
    [InlineData("app/./Widget", "Widget.java")]
    [InlineData("app//Widget", "Widget.java")]
    [InlineData("app/Wid\0get", "Widget.java")]
    [InlineData("app/Widget", "../../outside/Widget.java")]
    [InlineData("app/Widget", "/etc/passwd")]
    [InlineData("app/Widget", "C:\\Windows\\win.ini")]
    [InlineData("app/Widget", "\\\\server\\share\\Widget.java")]
    [InlineData("app/Widget", "Widget.java\0.txt")]
    [InlineData("app/Widget", "..")]
    public async Task ANameThatLeadsOutOfTheRootsFindsNothing(string cls, string source)
    {
        string work = TestFolders.Create("wayfarer-profile-escape-");
        try
        {
            string root = Path.Combine(work, "project", "src");
            Write(Path.Combine(root, "app", "Widget.java"));
            string outside = Write(Path.Combine(work, "outside", "Widget.java"));
            JvmMethodSourceResolver resolver = new([root], [root], (_, _) => Task.FromResult<IReadOnlyList<JvmSymbolHit>>([new("Widget", null, outside, 1)]));
            Assert.Null(resolver.TryResolve(Location(cls, "run", source)));
            Assert.Null(await resolver.ResolveAsync(Location(cls, "run", source), TestContext.Current.CancellationToken));
        }
        finally
        {
            TestFolders.Delete(work);
        }
    }

    [Fact]
    public async Task ALinkOutOfTheRootsIsNotFollowed()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Making a link needs a right on Windows.");
        string work = TestFolders.Create("wayfarer-profile-link-");
        try
        {
            string root = Path.Combine(work, "project", "src");
            string classes = Path.Combine(work, "project", "classes");
            string outside = Write(Path.Combine(work, "outside", "Widget.java"));
            Write(Path.Combine(root, "inside", "Real.java"));
            Directory.CreateDirectory(classes);
            Directory.CreateSymbolicLink(Path.Combine(root, "app"), Path.Combine(work, "outside"));
            Directory.CreateSymbolicLink(Path.Combine(classes, "app"), Path.Combine(work, "outside"));
            Directory.CreateSymbolicLink(Path.Combine(root, "near"), Path.Combine(root, "inside"));
            File.CreateSymbolicLink(Path.Combine(root, "inside", "Widget.java"), outside);
            JvmMethodSourceResolver resolver = new([root], [classes], (_, _) =>
                Task.FromResult<IReadOnlyList<JvmSymbolHit>>([new("Widget", "app", Path.Combine(root, "app", "Widget.java"), 1)]));

            Assert.Null(await resolver.ResolveAsync(Location("app/Widget", "run", "Widget.java"), TestContext.Current.CancellationToken));
            Assert.Null(resolver.TryResolve(Location("inside/Widget", "run", "Widget.java")));
            Assert.NotNull(resolver.TryResolve(Location("near/Real", "run", "Real.java")));
        }
        finally
        {
            TestFolders.Delete(work);
        }
    }

    [Fact]
    public void TheSourceFileRecordedBeatsOneGuessedFromTheClass()
    {
        string root = TestFolders.Create("wayfarer-profile-named-");
        try
        {
            Write(Path.Combine(root, "app", "Widget.java"));
            string named = Write(Path.Combine(root, "app", "Shapes.kt"));
            JvmMethodSourceResolver resolver = new([root], []);
            JvmSourceHit hit = resolver.TryResolve(Location("app/Widget", "run", "Shapes.kt"))!;
            Assert.Equal((named, false), (hit.Path, hit.Ambiguous));
            Assert.Null(resolver.TryResolve(Location("app/Widget", "run", "Gone.java")));
        }
        finally
        {
            TestFolders.Delete(root);
        }
    }

    [Fact]
    public async Task SymbolsOfOtherClassesAreNoAnswer()
    {
        string root = TestFolders.Create("wayfarer-profile-unrelated-");
        try
        {
            string other = Write(Path.Combine(root, "src", "app", "Runner.java"));
            string elsewhere = Write(Path.Combine(root, "src", "lib", "Widget.java"));
            JvmSymbolHit[] hits = [new("run", "app.Runner", other, 3), new("run", null, other, 9), new("Widget", "lib", elsewhere, 1)];
            JvmMethodSourceResolver resolver = new([Path.Combine(root, "src", "none"), root], [], (_, _) => Task.FromResult<IReadOnlyList<JvmSymbolHit>>(hits));
            Assert.Null(await resolver.ResolveAsync(Location("app/Widget", "run", null), TestContext.Current.CancellationToken));
        }
        finally
        {
            TestFolders.Delete(root);
        }
    }

    [Fact]
    public void ModulesAreFoundWhileTheWorkspaceIsStillBeingRead()
    {
        string root = TestFolders.Create("wayfarer-profile-loading-");
        try
        {
            string file = Write(Path.Combine(root, "server", "src", "main", "kotlin", "app", "Widget.kt"));
            JvmMethodSourceResolver resolver = new(null, root);
            Assert.Equal(file, resolver.TryResolve(Location("app/Widget", "run", "Widget.kt"))?.Path);
        }
        finally
        {
            TestFolders.Delete(root);
        }
    }

    private static string Write(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "class C {}\n");
        return path;
    }

    private static JvmExecutionLocation Location(string cls, string method, string? source) =>
        new(new JvmMethodId(0, cls, method, "()V"), JvmExecutionLocation.UnknownLine, JvmExecutionLocation.UnknownBytecode, source);
}
