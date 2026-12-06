using System.Diagnostics;
using System.Threading.Channels;
using Avalonia.Headless.XUnit;
using Passenger.Core;
using Passenger.Dap;
using WayfarerWanderer.App;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>Debugging and running a plain IntelliJ module: a breakpoint stops with the frame's variables (javac -g),
/// objects and arrays open, expressions evaluate, Pause stops a running program, and a program run in the console reads
/// what is typed there.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed class JvmConsoleDebugTests
{
    private const string Program = """
        package com.example.console;

        import java.util.Scanner;

        public class App {
            private final String greeting = "Hello";

            public static void main(String[] args) throws Exception {
                int answer = 42;
                int[] primes = {2, 3, 5};
                App app = new App();
                System.out.println(app.greet("Wayfarer") + " " + answer + " " + primes.length);
                if (args.length > 0 && args[0].equals("spin")) {
                    while (true) Thread.sleep(50);
                }
                if (args.length > 0 && args[0].equals("ask")) {
                    Scanner in = new Scanner(System.in);
                    System.out.println("Name?");
                    String name = in.nextLine();
                    System.out.println("Typed " + name);
                }
            }

            String greet(String name) {
                return greeting + ", " + name;
            }
        }
        """;

    [Fact]
    public async Task PauseStopsARunningProgramAndResumeLetsItGo()
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        await using Module module = await Module.CreateAsync(cancel);
        await using var debug = new JvmInteractiveDebugger();
        var stops = Channel.CreateUnbounded<JvmDebugPause>();
        debug.Paused += pause => stops.Writer.TryWrite(pause);
        TaskCompletionSource spinning = new(TaskCreationOptions.RunContinuationsAsynchronously);
        debug.Output += line => { if (line.Contains("Hello, Wayfarer", StringComparison.Ordinal)) spinning.TrySetResult(); };
        await debug.StartAsync(module.Snapshot, module.Launch("spin"), new Dictionary<string, int[]>(), cancel);
        await spinning.Task.WaitAsync(TimeSpan.FromSeconds(60), cancel);

        await debug.PauseAsync();
        JvmDebugPause paused = await NextAsync(stops, cancel);
        Assert.Equal("pause", paused.Reason);
        Assert.Contains(paused.Frames, frame => frame.Path == module.Source && frame.Method == "main");
        Assert.All(paused.Threads, thread => Assert.True(thread.Suspended, thread.Display));
        await debug.ContinueAsync();
        Assert.Contains(await debug.ThreadsAsync(), thread => thread.Name == "main" && !thread.Suspended);
    }

    private static async Task<JvmDebugPause> NextAsync(Channel<JvmDebugPause> stops, CancellationToken cancel)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        return await stops.Reader.ReadAsync(timeout.Token);
    }

    internal sealed class Module : IAsyncDisposable
    {
        private Module(string root, WorkspaceSnapshot snapshot, JvmModule module)
        {
            Root = root;
            Snapshot = snapshot;
            Jvm = module;
            Source = module.MainClasses[0].SourcePath;
        }

        public string Root { get; }
        public WorkspaceSnapshot Snapshot { get; }
        public JvmModule Jvm { get; }
        public string Source { get; }

        public JvmLaunchConfiguration Launch(params string[] arguments) => new()
        {
            Module = Jvm.Id, MainClass = Jvm.MainClasses[0].ClassName, WorkingDirectory = Jvm.Root, Arguments = arguments,
        };

        public static async Task<Module> CreateAsync(CancellationToken cancel, string program = Program)
        {
            string parent = Directory.CreateTempSubdirectory("wayfarer console ").FullName;
            ProjectGenerationResult generated = await ProjectGenerator.GenerateAsync(new ProjectGenerationOptions
            {
                ProjectName = "Console", Destination = Path.Combine(parent, "console"), GroupId = "com.example",
                ArtifactId = "console", PackageName = "com.example.console", JdkHome = NewProjectTests.JdkHome(),
                Kind = NewProjectKind.Application, Language = NewProjectLanguage.Java, Build = NewProjectBuild.IntelliJ,
                LaunchName = "Run",
            }, cancel);
            WorkspaceTrust.Trust(generated.Destination);
            WorkspaceSnapshot snapshot = await new ProjectHostImporter().ImportAsync(generated.Destination, 1, cancel);
            JvmModule module = Assert.Single(snapshot.Modules);
            string source = module.MainClasses[0].SourcePath;
            // The program declares com.example.console, so it goes in that folder whatever form the starter's App took.
            string app = Path.Combine(generated.Destination, "src", "com", "example", "console", "App.java");
            Directory.CreateDirectory(Path.GetDirectoryName(app)!);
            if (!PathNames.Same(app, source)) File.Delete(source);
            File.WriteAllText(app, program);
            snapshot = await new ProjectHostImporter().ImportAsync(generated.Destination, 2, cancel);
            return new Module(parent, snapshot, Assert.Single(snapshot.Modules));
        }

        public ValueTask DisposeAsync()
        {
            WorkspaceTrust.TakeBack(Snapshot.Root);
            try { Directory.Delete(Root, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return ValueTask.CompletedTask;
        }
    }
}
