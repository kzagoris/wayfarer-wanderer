using System.Threading.Channels;
using Passenger;
using Passenger.Core;
using WayfarerWanderer.App;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>IntelliJ GUI Designer forms in IntelliJ projects: the build compiles them after javac with the form compiler
/// (<c>jvm/form-compiler</c>), so a CS121 L11 project made in IntelliJ runs and debugs with its fields set.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed class FormCompilerTests
{
    public static bool RunDebugAcceptance => Environment.GetEnvironmentVariable("WAYFARER_DEBUG_ACCEPTANCE") == "1";

    [Fact]
    public async Task TheLectureFormIsCompiledIntoItsClassAndItsRuntimeIsCopied()
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        (string root, WorkspaceSnapshot snapshot, Jdk jdk) = await ImportAsync("idea/forms", cancel);
        try
        {
            JvmModule module = Assert.Single(snapshot.Modules);
            Assert.Equal([Path.Combine(root, "src", "Main.form")], FormCompiler.Forms(module));

            List<string> lines = [];
            ProcessResult built = await new JvmBuild().RunAsync(snapshot, new JvmBuildRequest(root, module.Id, "classes", []),
                line => lines.Add(line.Line), cancel);
            Assert.True(built.ExitCode == 0, string.Join(Environment.NewLine, lines));

            string output = Path.Combine(root, "out", "production", "Forms");
            byte[] main = await File.ReadAllBytesAsync(Path.Combine(output, "Main.class"), cancel);
            Assert.True(Contains(main, "$$$setupUI$$$"u8), "Main.class has no $$$setupUI$$$");
            Assert.True(File.Exists(Path.Combine(output, "com", "intellij", "uiDesigner", "core", "GridLayoutManager.class")));

            // The program as `java -cp out/production/Forms` runs it: the constructor's listener sees the form's fields.
            string java = Path.Combine(jdk.Home, "bin", OperatingSystem.IsWindows() ? "java.exe" : "java");
            ProcessResult probe = await new ChildProcessRunner().RunAsync(
                ChildProcesses.Command(java, ["-Djava.awt.headless=true", "-cp", output, "FormProbe"], root), cancellationToken: cancel);
            string said = string.Join("\n", probe.Output.Select(line => line.Line));
            Assert.True(probe.ExitCode == 0, said);
            Assert.DoesNotContain("NullPointerException", said, StringComparison.Ordinal);
            Assert.Contains("panel1 com.intellij.uiDesigner.core.GridLayoutManager", said, StringComparison.Ordinal);
            Assert.Contains("runMe Run Me", said, StringComparison.Ordinal);
            Assert.Contains("results Hello World", said, StringComparison.Ordinal);

            // Build Project builds it the same way, and building twice over the same output is harmless.
            ProcessResult again = await new JvmBuild().RunAsync(snapshot, new JvmBuildRequest(root, ".", "classes", []), cancellationToken: cancel);
            Assert.True(again.ExitCode == 0, string.Join(Environment.NewLine, again.Output.Select(line => line.Line)));
            Assert.True(Contains(await File.ReadAllBytesAsync(Path.Combine(output, "Main.class"), cancel), "$$$setupUI$$$"u8));
        }
        finally
        {
            Close(root);
        }
    }

    [Fact]
    public async Task AFormErrorFailsTheBuildAtTheElementsLine()
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        (string root, WorkspaceSnapshot snapshot, _) = await ImportAsync("idea/forms", cancel);
        try
        {
            // The student renamed the field in the class but not in the form.
            string source = Path.Combine(root, "src", "Main.java");
            await File.WriteAllTextAsync(source, (await File.ReadAllTextAsync(source, cancel))
                .Replace("private JTextField results;", "private JTextField output;", StringComparison.Ordinal)
                .Replace("results.setText", "output.setText", StringComparison.Ordinal), cancel);
            await File.WriteAllTextAsync(Path.Combine(root, "src", "FormProbe.java"), "public class FormProbe {}\n", cancel);
            string form = Path.Combine(root, "src", "Main.form");
            int line = Array.FindIndex(await File.ReadAllLinesAsync(form, cancel), text => text.Contains("binding=\"results\"", StringComparison.Ordinal)) + 1;

            ProcessResult built = await new JvmBuild().RunAsync(snapshot, new JvmBuildRequest(root, ".", "classes", []), cancellationToken: cancel);
            Assert.NotEqual(0, built.ExitCode);
            string error = Assert.Single(built.Output, output => output.Line.StartsWith(form + ":", StringComparison.Ordinal)).Line;
            Assert.StartsWith($"{form}:{line}: error: ", error, StringComparison.Ordinal);
            Assert.Contains("results", error, StringComparison.Ordinal);
            Assert.Equal(TokenKeys.Syntax_BuildError, OutputDiagnostics.Colour(error));
            Assert.False(Contains(await File.ReadAllBytesAsync(Path.Combine(root, "out", "production", "Forms", "Main.class"), cancel), "$$$setupUI$$$"u8));
        }
        finally
        {
            Close(root);
        }
    }

    [Fact]
    public async Task AModulesFormsCompileWhenAModuleThatNeedsItIsBuilt()
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        string root = Copy("idea/multi");
        string banner = Path.Combine(root, "core", "src", "example", "core");
        await File.WriteAllTextAsync(Path.Combine(banner, "Banner.java"), """
            package example.core;

            import javax.swing.*;

            public class Banner {
                public JPanel root;
                public JLabel caption;
            }
            """, cancel);
        await File.WriteAllTextAsync(Path.Combine(banner, "Banner.form"), """
            <?xml version="1.0" encoding="UTF-8"?>
            <form xmlns="http://www.intellij.com/uidesigner/form/" version="1" bind-to-class="example.core.Banner">
              <grid id="b0001" binding="root" layout-manager="GridLayoutManager" row-count="1" column-count="1" same-size-horizontally="false" same-size-vertically="false" hgap="-1" vgap="-1">
                <margin top="0" left="0" bottom="0" right="0"/>
                <constraints>
                  <xy x="20" y="20" width="200" height="40"/>
                </constraints>
                <properties/>
                <border type="none"/>
                <children>
                  <component id="b0002" class="javax.swing.JLabel" binding="caption">
                    <constraints>
                      <grid row="0" column="0" row-span="1" col-span="1" vsize-policy="0" hsize-policy="0" anchor="8" fill="0" indent="0" use-parent-layout="false"/>
                    </constraints>
                    <properties>
                      <text value="Wayfarer — ×"/>
                    </properties>
                  </component>
                </children>
              </grid>
            </form>
            """, cancel);
        WorkspaceTrust.Trust(root);
        try
        {
            Jdk jdk = await NameJdkAsync(root, cancel);
            WorkspaceSnapshot snapshot = await new ProjectHostImporter().ImportAsync(root, 1, cancel);
            ProcessResult built = await new JvmBuild().RunAsync(snapshot, new JvmBuildRequest(root, "app", "classes", []), cancellationToken: cancel);
            Assert.True(built.ExitCode == 0, string.Join(Environment.NewLine, built.Output.Select(line => line.Line)));
            string core = Path.Combine(root, "out", "production", "core");
            Assert.True(Contains(await File.ReadAllBytesAsync(Path.Combine(core, "example", "core", "Banner.class"), cancel), "$$$setupUI$$$"u8));
            Assert.True(File.Exists(Path.Combine(core, "com", "intellij", "uiDesigner", "core", "GridLayoutManager.class")));
            Assert.False(Directory.Exists(Path.Combine(root, "out", "production", "app", "com")), "a module without forms gets no runtime");
            Assert.NotNull(jdk);
        }
        finally
        {
            await ProjectHosts.ReleaseAsync(root);
            Close(root);
        }
    }

    [Fact]
    public void TheCompilersArgumentsNameTheOutputClasspathAndEveryRootNestedFormsAreFoundIn()
    {
        string root = Directory.CreateTempSubdirectory("wayfarer forms ").FullName;
        try
        {
            string coreSource = Directory.CreateDirectory(Path.Combine(root, "core", "src")).FullName;
            string appSource = Directory.CreateDirectory(Path.Combine(root, "app", "src")).FullName;
            File.WriteAllText(Path.Combine(appSource, "Main.form"), "<form/>");
            string coreOutput = Path.Combine(root, "out", "production", "core");
            string appOutput = Path.Combine(root, "out", "production", "app");
            JvmToolchain toolchain = new(Path.Combine(root, "jdk"), 17, null);
            JvmModule core = new("core", "core", Path.Combine(root, "core"), [new JvmSourceRoot(coreSource, JvmSourceKind.MainJava)],
                new JvmClasspath([], [], [coreOutput]), toolchain, toolchain, toolchain, ["classes"], []);
            JvmModule app = new("app", "app", Path.Combine(root, "app"), [new JvmSourceRoot(appSource, JvmSourceKind.MainJava)],
                new JvmClasspath([coreOutput], [], [appOutput, coreOutput]), toolchain, toolchain, toolchain, ["classes"], [])
            {
                SourceSets = [new JvmSourceSet("app:main", "main", false, [], [appOutput], [new JvmClasspathEntry(coreOutput, null, "core:main")], [])],
            };
            WorkspaceSnapshot snapshot = new(1, root, JvmBuildSystem.Idea, Path.Combine(root, "app", "app.iml"), toolchain, [app, core]);

            IReadOnlyList<string> forms = FormCompiler.Forms(app);
            Assert.Equal([Path.Combine(appSource, "Main.form")], forms);
            Assert.Empty(FormCompiler.Forms(core));
            Assert.Equal(
                ["--output", appOutput, "--classpath", coreOutput, "--source-root", appSource, "--source-root", coreSource, Path.Combine(appSource, "Main.form")],
                FormCompiler.Arguments(snapshot, app, forms));

            string file = Path.Combine(root, "arguments.txt");
            FormCompiler.WriteArguments(file, ["--output", "a folder"]);
            Assert.Equal("--output\na folder\n", File.ReadAllText(file));
            Directory.CreateDirectory(toolchain.Home!);
            var start = FormCompiler.Command(app, "form-compiler.jar", file);
            Assert.Equal(["-Djava.awt.headless=true", "-cp", "form-compiler.jar", FormCompiler.MainClass, "@" + file], start.ArgumentList);
            Assert.StartsWith(toolchain.Home!, start.FileName, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task RenamingTheBoundClassFailsTheNextBuildInsteadOfKeepingStaleBytecode()
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        (string root, WorkspaceSnapshot snapshot, _) = await ImportAsync("idea/forms", cancel);
        try
        {
            ProcessResult first = await new JvmBuild().RunAsync(snapshot, new JvmBuildRequest(root, ".", "classes", []), cancellationToken: cancel);
            Assert.True(first.ExitCode == 0, string.Join(Environment.NewLine, first.Output.Select(line => line.Line)));

            // Rename Main to RenamedMain while Main.form still binds to Main.
            string src = Path.Combine(root, "src");
            File.Delete(Path.Combine(src, "Main.java"));
            await File.WriteAllTextAsync(Path.Combine(src, "RenamedMain.java"), "public class RenamedMain {}\n", cancel);
            await File.WriteAllTextAsync(Path.Combine(src, "FormProbe.java"), "public class FormProbe {}\n", cancel);

            ProcessResult second = await new JvmBuild().RunAsync(snapshot, new JvmBuildRequest(root, ".", "classes", []), cancellationToken: cancel);
            Assert.NotEqual(0, second.ExitCode);
            Assert.Contains(second.Output, line => line.Line.Contains("Class to bind does not exist: Main", StringComparison.Ordinal));
        }
        finally
        {
            Close(root);
        }
    }

    [Fact]
    public async Task FormsInResourceRootsAndSidecarResourcesInSourceRootsAreBuiltAndCopied()
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        (string root, WorkspaceSnapshot snapshot, Jdk jdk) = await ImportAsync("idea/forms", cancel);
        try
        {
            // Move Main.form into a MainResources root and place a sidecar resource in src/ beside the Java source.
            string resources = Directory.CreateDirectory(Path.Combine(root, "resources")).FullName;
            File.Move(Path.Combine(root, "src", "Main.form"), Path.Combine(resources, "Main.form"));
            await File.WriteAllTextAsync(Path.Combine(root, "src", "labels.properties"), "title=Hello\n", cancel);
            // A nested test root under src/ must not be treated as production forms.
            string nestedTest = Directory.CreateDirectory(Path.Combine(root, "src", "nested-test")).FullName;
            await File.WriteAllTextAsync(Path.Combine(nestedTest, "Broken.form"),
                "<?xml version=\"1.0\" encoding=\"UTF-8\"?><form xmlns=\"http://www.intellij.com/uidesigner/form/\" version=\"1\" bind-to-class=\"DoesNotExist\"/>\n", cancel);

            JvmModule original = Assert.Single(snapshot.Modules);
            JvmModule updated = original with
            {
                SourceRoots =
                [
                    .. original.SourceRoots,
                    new JvmSourceRoot(resources, JvmSourceKind.MainResources),
                    new JvmSourceRoot(nestedTest, JvmSourceKind.TestJava),
                ],
            };
            WorkspaceSnapshot withResources = snapshot with { Modules = [updated] };

            Assert.Equal([Path.Combine(resources, "Main.form")], FormCompiler.Forms(updated));
            ProcessResult built = await new JvmBuild().RunAsync(withResources, new JvmBuildRequest(root, ".", "classes", []), cancellationToken: cancel);
            Assert.True(built.ExitCode == 0, string.Join(Environment.NewLine, built.Output.Select(line => line.Line)));

            string output = Path.Combine(root, "out", "production", "Forms");
            Assert.True(Contains(await File.ReadAllBytesAsync(Path.Combine(output, "Main.class"), cancel), "$$$setupUI$$$"u8));
            Assert.True(File.Exists(Path.Combine(output, "labels.properties")));
            Assert.False(File.Exists(Path.Combine(output, "Main.java")));

            string java = Path.Combine(jdk.Home, "bin", OperatingSystem.IsWindows() ? "java.exe" : "java");
            ProcessResult probe = await new ChildProcessRunner().RunAsync(
                ChildProcesses.Command(java, ["-Djava.awt.headless=true", "-cp", output, "FormProbe"], root), cancellationToken: cancel);
            Assert.True(probe.ExitCode == 0, string.Join("\n", probe.Output.Select(line => line.Line)));
        }
        finally
        {
            Close(root);
        }
    }

    [Fact]
    public async Task AFormOnlyModuleWithNoJavaSourcesIsStillCheckedByBuildProject()
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        (string root, WorkspaceSnapshot snapshot, _) = await ImportAsync("idea/forms", cancel);
        try
        {
            // Delete every Java source in the module, leaving only Main.form bound to Main.
            foreach (string javaFile in Directory.EnumerateFiles(Path.Combine(root, "src"), "*.java"))
            {
                File.Delete(javaFile);
            }
            ProcessResult built = await new JvmBuild().RunAsync(snapshot, new JvmBuildRequest(root, ".", "classes", []), cancellationToken: cancel);
            Assert.NotEqual(0, built.ExitCode);
            Assert.Contains(built.Output, line => line.Line.Contains("Class to bind does not exist: Main", StringComparison.Ordinal));
        }
        finally
        {
            Close(root);
        }
    }

    [Fact]
    public void Jdk8UsesSourceAndTargetInsteadOfReleaseAndDiagnosticsParseFormLocations()
    {
        string root = Directory.CreateTempSubdirectory("wayfarer-jdk8-").FullName;
        try
        {
            string src = Directory.CreateDirectory(Path.Combine(root, "src")).FullName;
            File.WriteAllText(Path.Combine(src, "Main.java"), "public class Main {}\n");
            string jdk8 = Directory.CreateDirectory(Path.Combine(root, "jdk8")).FullName;
            JvmToolchain toolchain = new(jdk8, 8, "1.8");
            string output = Path.Combine(root, "out");
            JvmModule module = new("app", "app", root, [new JvmSourceRoot(src, JvmSourceKind.MainJava)],
                new JvmClasspath([], [], [output]), toolchain, toolchain, toolchain, ["classes"], []);
            WorkspaceSnapshot snapshot = new(1, root, JvmBuildSystem.Idea, Path.Combine(root, "app.iml"), toolchain, [module]);

            var command = new IdeaJvmBuildAdapter().Command(snapshot, new JvmBuildRequest(root, "app", "classes", []));
            Assert.DoesNotContain("--release", command.ArgumentList);
            Assert.Contains("-source", command.ArgumentList);
            Assert.Contains("-target", command.ArgumentList);

            Assert.Equal(new OutputDiagnostics.SourceLocation("/tmp/my app/src/Main.form", 11, 1),
                OutputDiagnostics.Location("/tmp/my app/src/Main.form:11: error: Cannot bind: field does not exist: Main.results"));
            Assert.Equal(new OutputDiagnostics.SourceLocation(@"C:\Users\Student Name\Main.form", 14, 3),
                OutputDiagnostics.Location(@"C:\Users\Student Name\Main.form:14:3: warning: Duplicate binding"));
            Assert.Null(OutputDiagnostics.Location("1 error"));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact(SkipUnless = nameof(RunDebugAcceptance), Skip = "Set WAYFARER_DEBUG_ACCEPTANCE=1 to build the IntelliJ form project and debug it.")]
    public async Task DebuggingStopsInTheConstructorWithTheFormsFieldsSet()
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        (string root, WorkspaceSnapshot snapshot, _) = await ImportAsync("idea/forms", cancel);
        try
        {
            string source = Path.Combine(root, "src", "Main.java");
            string[] lines = await File.ReadAllLinesAsync(source, cancel);
            // The constructor's closing brace, after runMe.addMouseListener(…) has run.
            int added = Array.FindIndex(lines, text => text.Contains("runMe.addMouseListener", StringComparison.Ordinal));
            int line = Array.FindIndex(lines, added, text => text == "    }") + 1;
            JvmLaunchConfiguration configuration = new()
            {
                Module = snapshot.Modules[0].Id,
                MainClass = "FormProbe",
                VmOptions = ["-Djava.awt.headless=true"],
            };
            await using var debug = new JvmInteractiveDebugger();
            var stops = Channel.CreateUnbounded<JvmDebugPause>();
            debug.Paused += pause => stops.Writer.TryWrite(pause);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            timeout.CancelAfter(TimeSpan.FromMinutes(3));
            await debug.StartAsync(snapshot, configuration, new Dictionary<string, int[]> { [source] = [line] }, timeout.Token);
            JvmDebugPause paused = await stops.Reader.ReadAsync(timeout.Token);
            Assert.Equal((source, line), (paused.Frames[0].Path, paused.Frames[0].Line));
            int frame = paused.Frames[0].Id;
            Assert.Equal("false", (await debug.EvaluateAsync("runMe == null", frame)).Value);
            Assert.Equal("\"Run Me\"", (await debug.EvaluateAsync("runMe.getText()", frame)).Value);
            Assert.Equal("false", (await debug.EvaluateAsync("results == null", frame)).Value);
            await debug.ContinueAsync();
        }
        finally
        {
            Close(root);
        }
    }

    private static async Task<(string Root, WorkspaceSnapshot Snapshot, Jdk Jdk)> ImportAsync(string fixture, CancellationToken cancel)
    {
        string root = Copy(fixture);
        WorkspaceTrust.Trust(root);
        try
        {
            Jdk jdk = await NameJdkAsync(root, cancel);
            WorkspaceSnapshot snapshot = await new ProjectHostImporter().ImportAsync(root, 1, cancel);
            await ProjectHosts.ReleaseAsync(root);
            return (root, snapshot, jdk);
        }
        catch
        {
            Close(root);
            throw;
        }
    }

    /// <summary>Has the fixture's <c>.idea/misc.xml</c> name a JDK of this machine that compiles release 17.</summary>
    private static async Task<Jdk> NameJdkAsync(string root, CancellationToken cancel)
    {
        Jdk? jdk = JdkRegistry.Current.All().Where(candidate => candidate.Feature >= 17).OrderBy(candidate => candidate.Feature).FirstOrDefault();
        Assert.SkipWhen(jdk is null, "No JDK 17 or later here to compile with.");
        string misc = Path.Combine(root, ".idea", "misc.xml");
        await File.WriteAllTextAsync(misc, (await File.ReadAllTextAsync(misc, cancel))
            .Replace("project-jdk-name=\"17\"", $"project-jdk-name=\"{jdk!.Name}\"", StringComparison.Ordinal), cancel);
        return jdk;
    }

    private static bool Contains(byte[] bytes, ReadOnlySpan<byte> text) => bytes.AsSpan().IndexOf(text) >= 0;

    private static string Copy(string fixture)
    {
        string from = Repo.At("tests/fixtures/jvm", fixture);
        string root = Directory.CreateTempSubdirectory("wayfarer forms ").FullName;
        foreach (string file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            string target = Path.Combine(root, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
        return root;
    }

    private static void Close(string root)
    {
        WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root) ?? root);
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
