using System.Text.Json;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Passenger.Core;
using Passenger.Text;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Shell;
using FileLink = WayfarerWanderer.App.Shell.ToolWindows.FileLink;
using FolderLink = WayfarerWanderer.App.Shell.ToolWindows.FolderLink;
using FoundLink = WayfarerWanderer.App.Shell.ToolWindows.FoundLink;
using LibraryLink = WayfarerWanderer.App.Shell.ToolWindows.LibraryLink;
using ProgramFileLink = WayfarerWanderer.App.Shell.ToolWindows.ProgramFileLink;
using WebLink = WayfarerWanderer.App.Shell.ToolWindows.WebLink;

namespace WayfarerWanderer.Tests;

/// <summary>Console and terminal links in the window (Item 4, step 4b): the Run and Debug consoles and the Terminal
/// have a finder wired to their views, a stack frame or compiler message written there resolves off the window's
/// thread and its click opens the file at its line, a library frame opens as library source through the Java
/// server, a relative path in the Terminal follows the shell's folder after a <c>cd</c> (OSC 7), and web, folder
/// and program links are opened through the window's kept record of them, never a real browser or file manager.</summary>
public sealed class ConsoleLinksUiTests : IDisposable
{
    private readonly string root = TestFolders.Create("wayfarer-console-links-");
    private readonly string main;
    private readonly string sub;

    public ConsoleLinksUiTests()
    {
        Write("pom.xml", "<project />\n");
        main = Write("src/main/java/example/Main.java",
            "package example;\n\nclass Main {\n    void run() {\n        throw new IllegalStateException(\"boom\");\n    }\n\n    public static void main(String[] args) {\n        new Main().run();\n    }\n}\n");
        Write("hello.txt", "hello at the root\n");
        sub = Path.Combine(root, "sub");
        Directory.CreateDirectory(sub);
        Write("sub/only.txt", "only in the subfolder\n");
        Write("sub/hello.txt", "hello in the subfolder\n");
    }

    public void Dispose()
    {
        try
        {
            TestFolders.Delete(root);
        }
        catch (IOException)
        {
            // A watcher still letting go: the temporary folder is the system's to clear.
        }
    }

    [AvaloniaFact]
    public async Task RunAndDebugConsolesLinkFramesAndCompilerMessagesToTheEditor()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            Assert.NotNull(window.RunTool.Console.View.Links);
            Assert.NotNull(window.RunTool.Console.View.LinkTo);
            Assert.NotNull(window.RunTool.Console.Links);
            Assert.False(window.RunTool.Console.Links!.FilePaths);
            Assert.NotNull(window.DebugTool.Console.View.Links);
            Assert.NotNull(window.DebugTool.Console.View.LinkTo);
            Assert.NotNull(window.DebugTool.Console.Links);
            Assert.False(window.DebugTool.Console.Links!.FilePaths);

            // A program's own (OSC 8) links are read through the finder: web and file addresses only.
            Assert.IsType<WebLink>(window.RunTool.Console.View.LinkTo!("https://example.com/docs"));
            Assert.IsType<ProgramFileLink>(window.RunTool.Console.View.LinkTo!($"file://{main}"));
            Assert.Null(window.RunTool.Console.View.LinkTo!("javascript:alert(1)"));

            const string frame = "\tat example.Main.run(Main.java:5)";
            window.RunTool.Console.Say(frame);
            await Wait.UntilAsync(() => window.RunTool.Console.Links!.In(frame.AsSpan()).Count == 1);
            FoundLink link = window.RunTool.Console.Links.In(frame.AsSpan())[0];
            FileLink file = Assert.IsType<FileLink>(link.Target);
            Assert.Equal(main, file.Path);
            Assert.Equal(new TextPosition(4, 0), file.Position);
            Assert.False(link.Hidden);
            // What the view reads for the line is the same link, and the click's target opens it there.
            Assert.Single(window.RunTool.Console.View.Links!(frame.AsSpan()));
            window.OpenConsoleLink(link.Target);
            Assert.Equal(main, window.SourcePath);
            Assert.Equal(new TextPosition(4, 0), window.Editor.CaretPosition);

            string message = $"{main}:5:9: error: cannot find symbol";
            window.DebugTool.Console.Say(message);
            await Wait.UntilAsync(() => window.DebugTool.Console.Links!.In(message.AsSpan()).Count == 1);
            FileLink diagnostic = Assert.IsType<FileLink>(window.DebugTool.Console.Links.In(message.AsSpan())[0].Target);
            Assert.Equal(main, diagnostic.Path);
            Assert.Equal(new TextPosition(4, 8), diagnostic.Position);
            window.OpenConsoleLink(diagnostic);
            Assert.Equal(main, window.SourcePath);
            Assert.Equal(new TextPosition(4, 8), window.Editor.CaretPosition);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ALibraryFrameOpensAsLibrarySourceThroughTheJavaServer()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            const string jdt = "jdt://contents/java.base/java/lang/Thread.class?=java.base";
            TestLanguageSession.Install(window, root, responder: (method, request, _) =>
            {
                JsonElement parameters = request.GetProperty("params");
                return Task.FromResult<JsonElement?>(method switch
                {
                    "workspace/symbol" when parameters.GetProperty("query").GetString() == "Thread" =>
                        TestLanguageSession.Json($$"""
                            [ { "name": "Thread", "containerName": "java.lang", "kind": 5,
                                "location": { "uri": "{{jdt}}", "range": { "start": { "line": 0, "character": 0 }, "end": { "line": 0, "character": 6 } } } } ]
                            """),
                    "java/classFileContents" when parameters.GetProperty("uri").GetString() == jdt =>
                        TestLanguageSession.Json("\"package java.lang;\\npublic class Thread {\\n}\\n\""),
                    _ => null,
                });
            });
            Assert.NotNull(window.RunTool.Console.View.Links);

            const string frame = "at java.base/java.lang.Thread.run(Thread.java:2)";
            window.RunTool.Console.Say(frame);
            await Wait.UntilAsync(() => window.RunTool.Console.Links!.In(frame.AsSpan()).Count == 1);
            LibraryLink library = Assert.IsType<LibraryLink>(window.RunTool.Console.Links!.In(frame.AsSpan())[0].Target);
            Assert.Equal("java.lang.Thread", library.ClassName);
            Assert.Equal(2, library.Line);
            Assert.Equal(jdt, library.Uri);

            window.OpenConsoleLink(library);
            await Wait.UntilAsync(() => window.SourcePath is not null && window.SourcePath.EndsWith("Thread.java", StringComparison.Ordinal));
            Assert.Contains("public class Thread", File.ReadAllText(window.SourcePath!));
            Assert.Equal(new TextPosition(1, 0), window.Editor.CaretPosition);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ATerminalPathFollowsTheShellFolderAfterACd()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            window.ToolDock.Show(ToolWindowIds.Terminal);
            window.UpdateLayout();
            await Wait.UntilAsync(() => window.TerminalPanel.Active?.Screen.AtOwnPrompt == true);
            Assert.NotNull(window.TerminalPanel.View.Links);
            Assert.NotNull(window.TerminalPanel.View.LinkTo);
            Assert.NotNull(window.TerminalPanel.Links);
            Assert.True(window.TerminalPanel.Links!.FilePaths);
            var linksFinder = window.TerminalPanel.Links!;
            Func<ReadOnlySpan<char>, IReadOnlyList<(int Start, int Length, object Target, bool Hidden)>> findLinks =
                window.TerminalPanel.View.Links!;

            var shell = window.TerminalPanel.Active!.Screen;
            shell.Feed($"\x1b]7;{new Uri(root).AbsoluteUri}\x07");
            Assert.Equal(root, Path.GetFullPath(shell.WorkingDirectory!));

            const string line = "only.txt:1";
            // Start the lookup before waiting for settlement, so the negative assertion below cannot
            // pass before the async probe has even run.
            _ = findLinks(line.AsSpan());
            Assert.True(linksFinder.Looking);
            await Wait.UntilAsync(() => !linksFinder.Looking);
            Assert.Empty(findLinks(line.AsSpan()));
            Assert.Empty(linksFinder.In(line.AsSpan()));

            // The shell cd's into the subfolder (OSC 7): the same relative line is found again there, not at the root.
            shell.Feed($"\x1b]7;{new Uri(sub).AbsoluteUri}\x07");
            Assert.Equal(sub, Path.GetFullPath(shell.WorkingDirectory!));
            window.TerminalPanel.Active!.Say("only.txt:1\r\n");
            await Wait.UntilAsync(() => findLinks(line.AsSpan()).Count == 1);
            var found = findLinks(line.AsSpan());
            FileLink file = Assert.IsType<FileLink>(found[0].Target);
            Assert.Equal(Path.Combine(sub, "only.txt"), Path.GetFullPath(file.Path));
            Assert.Equal(new TextPosition(0, 0), file.Position);
            Assert.True(found[0].Hidden);

            // The same text from a remote host must not fall back to the local workspace or initial folder.
            shell.Feed("\x1b]7;file://other.invalid/project\x07");
            Assert.Null(window.TerminalPanel.ActiveFolder);
            Assert.Empty(findLinks("sub/only.txt:1".AsSpan()));
            Assert.Empty(linksFinder.Folders!());
            Assert.Empty(findLinks(Path.Combine(sub, "only.txt").AsSpan()));
            Assert.Empty(findLinks("~/only.txt:1".AsSpan()));
            Assert.Empty(findLinks("    at demo.Main.main(Main.java:3)".AsSpan()));
            Assert.False(linksFinder.Looking);
            Assert.Null(window.TerminalPanel.View.LinkTo!(new Uri(Path.Combine(sub, "only.txt")).AbsoluteUri));
            Assert.IsType<WebLink>(window.TerminalPanel.View.LinkTo!("https://example.com/"));
            Assert.Empty(findLinks(line.AsSpan()));
            shell.Feed($"\x1b]7;{new Uri(sub).AbsoluteUri}\x07");
            await Wait.UntilAsync(() => findLinks(line.AsSpan()).Count == 1);

            // A program's own link in the terminal is read through the same finder.
            Assert.IsType<ProgramFileLink>(window.TerminalPanel.View.LinkTo!(new Uri(Path.Combine(sub, "only.txt")).AbsoluteUri));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task WebFolderAndProgramLinksOpenThroughTheRecordedHandlers()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            window.OpenConsoleLink(new WebLink(new Uri("https://example.com/docs")));
            Assert.Contains(new Uri("https://example.com/docs"), window.Browsed);
            Assert.Equal("Opened https://example.com/docs in the browser", window.StatusText);

            window.OpenConsoleLink(new FolderLink(root));
            Assert.Contains(root, window.ShownInFileManager);

            // A relative program path is read against the open folder (no terminal shell is showing).
            window.OpenConsoleLink(new ProgramFileLink("src/main/java/example/Main.java"));
            await Wait.UntilAsync(() => window.SourcePath == main);
            Assert.Equal(new TextPosition(0, 0), window.Editor.CaretPosition);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task AnInnerClassFrameResolvesThroughItsOuterSymbolQuery()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            TestLanguageSession.Install(window, root, responder: (method, request, _) =>
            {
                JsonElement parameters = request.GetProperty("params");
                string? query = parameters.TryGetProperty("query", out JsonElement asked) ? asked.GetString() : null;
                return Task.FromResult<JsonElement?>(method switch
                {
                    "workspace/symbol" when query == "Outer" =>
                        TestLanguageSession.Json($$"""
                            [ { "name": "Outer", "containerName": "example", "kind": 5,
                                "location": { "uri": "{{new Uri(main).AbsoluteUri}}", "range": { "start": { "line": 0, "character": 0 }, "end": { "line": 0, "character": 5 } } } } ]
                            """),
                    "workspace/symbol" when query == "Outer$Inner" => TestLanguageSession.Json("[]"),
                    _ => null,
                });
            });

            const string frame = "at example.Outer$Inner.run(Outer.java:5)";
            window.RunTool.Console.Say(frame);
            await Wait.UntilAsync(() => window.RunTool.Console.Links!.In(frame.AsSpan()).Count == 1);
            FileLink file = Assert.IsType<FileLink>(window.RunTool.Console.Links!.In(frame.AsSpan())[0].Target);
            Assert.Equal(main, file.Path);
            // The outer class's file at the frame's own line.
            Assert.Equal(new TextPosition(4, 0), file.Position);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ATerminalTabWithoutOsc7FoldsToItsStartingFolder()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            window.ToolDock.Show(ToolWindowIds.Terminal);
            window.UpdateLayout();
            await Wait.UntilAsync(() => window.TerminalPanel.Active is not null);
            _ = await window.OpenTerminalAt(sub);

            var tab = window.TerminalPanel.ActiveTab;
            Assert.NotNull(tab);
            Assert.Equal(sub, tab!.InitialDirectory);
            // No OSC 7 has been fed here: the active folder is the tab's starting folder.
            Assert.Equal(sub, window.TerminalPanel.ActiveFolder);

            Func<ReadOnlySpan<char>, IReadOnlyList<(int Start, int Length, object Target, bool Hidden)>> findLinks =
                window.TerminalPanel.View.Links!;
            const string line = "only.txt:1";
            _ = findLinks(line.AsSpan());
            await Wait.UntilAsync(() => findLinks(line.AsSpan()).Count == 1);
            FileLink file = Assert.IsType<FileLink>(findLinks(line.AsSpan())[0].Target);
            Assert.Equal(Path.Combine(sub, "only.txt"), Path.GetFullPath(file.Path));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task AProgramFileLinkLandingAfterWorkspaceCloseDoesNothing()
    {
        EditorWindow window = await OpenAsync();
        using ManualResetEventSlim gate = new(false);
        using ManualResetEventSlim entered = new(false);
        try
        {
            window.ProgramFileLinkProbeGateForTests = gate;
            window.ProgramFileLinkProbeEnteredForTests = entered;
            Task navigating = window.OpenProgramFileLinkAsync("src/main/java/example/Main.java");
            await Wait.UntilAsync(() => entered.IsSet);

            await window.CloseProjectAsync();
            window.StatusText = "closed sentinel";
            gate.Set();

            await Wait.UntilAsync(() => navigating.IsCompleted);
            await navigating;
            Assert.Null(window.SourcePath);
            Assert.Equal("closed sentinel", window.StatusText);
        }
        finally
        {
            gate.Set();
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ANonAskableProgramFileLinkIsSaidNotThereWithoutOpening()
    {
        EditorWindow window = await OpenAsync();
        try
        {
            window.OpenConsoleLink(new ProgramFileLink("//host/share/File.java"));
            await Wait.UntilAsync(() => window.StatusText == "//host/share/File.java is not there");
            Assert.Null(window.SourcePath);
        }
        finally
        {
            window.Close();
        }
    }

    private async Task<EditorWindow> OpenAsync()
    {
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Width = 1000;
        window.Height = 700;
        window.Show();
        await window.OpenWorkspaceAsync(root, TestContext.Current.CancellationToken);
        window.UpdateLayout();
        return window;
    }

    private string Write(string relative, string text)
    {
        string path = Path.Combine(root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return Path.GetFullPath(path);
    }
}
