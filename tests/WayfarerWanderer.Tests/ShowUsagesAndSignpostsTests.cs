using System.Diagnostics;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Passenger.Core;
using Passenger.Editor;
using Passenger.Text;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Settings;
using WayfarerWanderer.Jvm;
using A = WayfarerWanderer.App.Shell.AppActions;

namespace WayfarerWanderer.Tests;

/// <summary>Item 6 Step 6b: Show Usages (<kbd>Ctrl</kbd>+<kbd>Alt</kbd>+<kbd>F7</kbd>) in a popup at the caret
/// with usages counted without their declaration, the counts over declarations above type and method
/// declarations in the editor (signposts), and Find Usages counting the same way.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed class ShowUsagesAndSignpostsTests
{
    private static readonly string GreeterSource =
        "interface Greeter {\n    String greet();\n}\n"
        + "// padding so the file scrolls\n"
        + string.Concat(Enumerable.Repeat("// filler line\n", 40));
    private const string MainSource =
        "class Main implements Greeter {\n    public String run() {\n        return FormalGreeter.greet() + CasualGreeter.greet();\n    }\n}\n";
    private const string FormalSource =
        "class FormalGreeter implements Greeter {\n    public String greet() { return \"Good day\"; }\n}\n";
    private const string CasualSource =
        "class CasualGreeter implements Greeter {\n    public String greet() { return \"Hi\"; }\n}\n";

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [AvaloniaFact]
    public void ShowUsagesIsRegisteredPlacedFindableBoundAndGreyedWithNoFile()
    {
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Show();
        try
        {
            Assert.NotNull(window.Actions.Registry[A.ShowUsages]);
            Assert.Equal("Show Usages", window.Actions.Registry[A.ShowUsages]!.Title);
            Assert.Contains(MainMenuPlaces.Of(A.ShowUsages), place => place.Path == "Navigate");
            Assert.Contains(window.Actions.Find("Show Usages"), action => action.Id == A.ShowUsages);
            Assert.Equal(Refusals.NoFile, window.Actions.Registry.WhyNot(A.ShowUsages, window.Actions.Registry.Context()));
            Assert.Equal("app.code.showUsages", A.ShowUsages);

            var intellij = A.Keymap(Passenger.Editor.KeymapPreset.IntelliJ, new Dictionary<string, string[]>());
            bool mac = OperatingSystem.IsMacOS();
            Assert.Equal(A.ShowUsages, intellij.ActionFor(Shortcut.Parse(mac ? "meta alt F7" : "control alt F7")));
            Assert.Contains(intellij.ShortcutsFor(A.ShowUsages), s => s.Second is null);

            Assert.True(new AppSettings().ShowUsageCounts);
            Assert.Contains(Declared.Every, setting => setting.Row?.Label == "Show usage counts over declarations");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void ExcludeDeclarationDropsOnlyTheDeclarationPlace()
    {
        JvmLocation Declaration(string path, int line, int column, int end) =>
            new(new Uri(path).AbsoluteUri, path, line, column, line, end);
        string main = TestPaths.Of("/tmp/Main.java");
        string other = TestPaths.Of("/tmp/Other.java");
        JvmLocation[] references =
        [
            Declaration(main, 1, 11, 16),
            Declaration(main, 3, 5, 10),
            Declaration(other, 1, 11, 16),
            Declaration(main, 1, 11, 16),
        ];
        IReadOnlyList<JvmLocation> kept = JvmNavigation.ExcludeDeclaration(references, [Declaration(main, 1, 11, 16)]);
        Assert.Equal(2, kept.Count);
        Assert.Equal((main, other), (kept[0].LocalPath, kept[1].LocalPath));
        Assert.Equal(references, JvmNavigation.ExcludeDeclaration(references, []));
    }

    [AvaloniaFact]
    public void ExcludeDeclarationHandlesZeroWidthAndWholeDeclarationDefinitions()
    {
        JvmLocation At(int line, int column, int endLine, int endColumn, string path = "/tmp/Main.java") =>
            new(TestPaths.AddressOf(path), TestPaths.Of(path), line, column, endLine, endColumn);
        JvmLocation[] references =
        [
            At(1, 11, 1, 16),   // the declaration's name
            At(3, 5, 3, 10),    // an ordinary use
            At(4, 20, 4, 25),   // a recursive call inside a multi-line body
        ];

        // A zero-width definition point inside the name token drops only that token.
        IReadOnlyList<JvmLocation> zeroWidth = JvmNavigation.ExcludeDeclaration(references, [At(1, 11, 1, 11)]);
        Assert.Equal(references[1..], zeroWidth);
        IReadOnlyList<JvmLocation> zeroWidthInside = JvmNavigation.ExcludeDeclaration(references, [At(1, 14, 1, 14)]);
        Assert.Equal(references[1..], zeroWidthInside);

        // A multi-line whole-declaration definition drops the header name on its first line, never the
        // recursive call two lines into its body.
        IReadOnlyList<JvmLocation> multiLine = JvmNavigation.ExcludeDeclaration(references, [At(1, 4, 5, 1)]);
        Assert.Equal(references[1..], multiLine);

        // A single-line whole-method definition drops only the first contained name, keeping the recursive
        // call on the same line.
        JvmLocation[] singleLineReferences =
        [
            At(2, 4, 2, 5),
            At(2, 30, 2, 31),
            At(3, 5, 3, 10),
        ];
        IReadOnlyList<JvmLocation> singleLine = JvmNavigation.ExcludeDeclaration(singleLineReferences, [At(2, 0, 2, 40)]);
        Assert.Equal(singleLineReferences[1..], singleLine);

        // A single-line header range holding the name (the body past it outside the range) likewise keeps
        // the call past the header.
        IReadOnlyList<JvmLocation> header = JvmNavigation.ExcludeDeclaration(singleLineReferences, [At(2, 0, 2, 20)]);
        Assert.Equal(singleLineReferences[1..], header);

        // A server that already honored includeDeclaration:false and returned only the recursive call
        // on a single-line method (`void f() { f(); }`) must keep that recursive call when line text is known.
        IReadOnlyList<JvmLocation> recursiveOnly = JvmNavigation.ExcludeDeclaration(
            [At(2, 11, 2, 12)],
            [At(2, 0, 2, 17)],
            (_, _) => "void f() { f(); }");
        Assert.Single(recursiveOnly);
        Assert.Equal(11, recursiveOnly[0].Column);
    }

    [AvaloniaFact]
    public async Task ShowUsagesPopupListsUsagesWithoutTheDeclarationAndGoesThere()
    {
        await WithFilesAsync(async (window, files, asked) =>
        {
            window.Editor.GoTo(new TextPosition(1, 13));
            Assert.True(window.Actions.TryExecute(A.ShowUsages));
            await Wait.UntilAsync(() => window.ShowUsagesShown is not null);
            ShowUsagesPopup popup = window.ShowUsagesShown!;

            Assert.Equal("2 usages of 'greet'", popup.TitleText);
            Assert.Equal(2, popup.Rows.Count);
            (int firstLine, int firstColumn) = PlaceOf(MainSource, "greet", 0);
            (int secondLine, int secondColumn) = PlaceOf(MainSource, "greet", 1);
            Assert.Equal((files.Main, "Main.java", firstLine, firstColumn),
                (popup.Rows[0].Path, popup.Rows[0].Where, popup.Rows[0].Line, popup.Rows[0].Column));
            Assert.Equal("return FormalGreeter.greet() + CasualGreeter.greet();", popup.Rows[0].LineText);
            Assert.Contains("Main.java:3", popup.Rows[0].Said, StringComparison.Ordinal);
            Assert.Equal((secondLine, secondColumn), (popup.Rows[1].Line, popup.Rows[1].Column));
            // The server was asked for references without the declaration.
            Assert.NotEmpty(asked.IncludeDeclaration);
            Assert.All(asked.IncludeDeclaration, included => Assert.False(included));

            CapturePng(window, "wayfarer-show-usages");

            // Down moves to the second usage, Enter goes there and closes the popup.
            window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
            await Wait.UntilAsync(() => popup.SelectedIndex == 1);
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            await Wait.UntilAsync(() => window.ShowUsagesShown is null && PathNames.Same(window.SourcePath ?? "", files.Main));
            Assert.Equal(new TextPosition(secondLine, secondColumn), window.Editor.CaretPosition);

            // Back on the declaration, Escape closes the popup where it stood.
            window.OpenSource(files.Greeter);
            window.Editor.GoTo(new TextPosition(1, 13));
            Assert.True(window.Actions.TryExecute(A.ShowUsages));
            await Wait.UntilAsync(() => window.ShowUsagesShown is not null);
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            await Wait.UntilAsync(() => window.ShowUsagesShown is null);

            // Open in Find Window puts the same usages in the Find tool window.
            Assert.True(window.Actions.TryExecute(A.ShowUsages));
            await Wait.UntilAsync(() => window.ShowUsagesShown is not null);
            Button openInFind = window.ShowUsagesShown!.GetLogicalDescendants().OfType<Button>()
                .First(button => button.Content as string == "Open in Find Window");
            openInFind.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Wait.UntilAsync(() => window.ShowUsagesShown is null && window.FindTool.Matches.Count == 2);
            Assert.Contains("greet", window.FindTool.Summary, StringComparison.Ordinal);
            Assert.Equal("Found 2 usages of 'greet'", window.StatusText);

            // Find Usages counts the same way: the declaration the server still returns is not counted.
            window.Editor.GoTo(new TextPosition(1, 13));
            await window.FindUsagesAsync();
            Assert.Equal("Found 2 usages of 'greet'", window.StatusText);
            Assert.Equal(2, window.FindTool.Matches.Count);
        });
    }

    [AvaloniaFact]
    public async Task ShowUsagesWithNoUsagesSaysSoInTheStatusBarAndOpensNothing()
    {
        await WithFilesAsync(async (window, files, _) =>
        {
            window.OpenSource(files.Main);
            window.Editor.GoTo(new TextPosition(1, 18));
            ShowUsagesPopup? popup = await window.ShowUsagesAsync();
            Assert.Null(popup);
            Assert.Null(window.ShowUsagesShown);
            Assert.Equal("No usages of 'run' found", window.StatusText);
        });
    }

    [AvaloniaFact]
    public async Task SignpostsCountUsagesAndImplementationsAreCachedClearedAndClickable()
    {
        TimeSpan delay = EditorWindow.SignpostDelay;
        EditorWindow.SignpostDelay = TimeSpan.FromMilliseconds(30);
        try
        {
            await WithFilesAsync(async (window, files, asked) =>
            {
                await Wait.UntilAsync(() => Words(window).Contains("2 usages") && Words(window).Contains("2 implementations")
                    && Words(window).Contains("1 usage"));
                Assert.Contains("1 usage", Words(window));
                // The interface and its method each carry implementations; the declaration itself is not counted.
                Assert.Equal(2, SignpostRow(window, 1).Words.Count(w => w.Text == "2 usages" || w.Text == "2 implementations"));
                CapturePng(window, "wayfarer-signposts");

                int references = asked.References;
                window.Editor.ScrollTo(new Avalonia.Vector(0, 240));
                await Wait.ForAsync(TimeSpan.FromMilliseconds(500), "a count wrongly asked for again would have been asked");
                Pump();
                Assert.Equal(references, asked.References);

                // An edit asks again for the new version of the file.
                window.Editor.Document.Edit([new TextEdit(0, 0, "// note\n")], window.Editor.Selections, window.Editor.Selections);
                await Wait.UntilAsync(() => asked.References > references && Words(window).Contains("2 usages"));
                references = asked.References;

                // Off in Settings: every row gone at once. On again: the kept counts stand without asking.
                window.SettingsKept.Update(s => s with { ShowUsageCounts = false });
                await Wait.UntilAsync(() => window.Editor.RowsAbove.Count == 0);
                window.SettingsKept.Update(s => s with { ShowUsageCounts = true });
                await Wait.UntilAsync(() => Words(window).Contains("2 usages"));
                Assert.Equal(references, asked.References);

                // Clicking the usages word opens Show Usages for that declaration.
                SignpostWord usages = WordOf(window, SignpostKind.Usages, "greet");
                ClickSignpost(window, usages);
                await Wait.UntilAsync(() => window.ShowUsagesShown is not null);
                Assert.Equal("2 usages of 'greet'", window.ShowUsagesShown!.TitleText);
                window.ShowUsagesShown!.GiveUp();
                await Wait.UntilAsync(() => window.ShowUsagesShown is null);

                // Clicking the implementations word goes to the implementations where there are two:
                // listed in the Find window, the first one shown.
                SignpostWord implementations = WordOf(window, SignpostKind.Implementations, "greet");
                ClickSignpost(window, implementations);
                await Wait.UntilAsync(() => PathNames.Same(window.SourcePath ?? "", files.Formal) && window.FindTool.Matches.Count == 2);
                Assert.Contains("implementations of 'greet'", window.FindTool.Summary, StringComparison.Ordinal);
            });
        }
        finally
        {
            EditorWindow.SignpostDelay = delay;
        }
    }

    [AvaloniaFact]
    public async Task SignpostCountsAreDroppedWhenTheTextAdvancesAndWhenTheFileIsReopened()
    {
        TimeSpan delay = EditorWindow.SignpostDelay;
        EditorWindow.SignpostDelay = TimeSpan.FromMilliseconds(30);
        try
        {
            await WithFilesAsync(async (window, files, asked) =>
            {
                await Wait.UntilAsync(() => Words(window).Contains("2 usages"));

                // An edit advances the version: the counts kept for the old text are dropped, and the
                // declaration is counted again (the fake server now names one call site).
                int references = asked.References;
                asked.GreetCallSites = 1;
                window.Editor.Document.Edit([new TextEdit(0, 0, "// note\n")], window.Editor.Selections, window.Editor.Selections);
                await Wait.UntilAsync(() => asked.References > references && Words(window).Contains("1 usage")
                    && !Words(window).Contains("2 usages"));

                // Closing the file lets its counts go with it: reopening it (a fresh text, version 0 again)
                // asks anew rather than reusing the closed file's counts, now naming two call sites.
                asked.GreetCallSites = 2;
                Assert.True(window.CloseTab(window.ShownDocument!));
                references = asked.References;
                window.OpenSource(files.Greeter);
                await Wait.UntilAsync(() => asked.References > references && Words(window).Contains("2 usages"));
            });
        }
        finally
        {
            EditorWindow.SignpostDelay = delay;
        }
    }

    [AvaloniaFact]
    public async Task SignpostCountsAskedBeforeTheServerWasReadyAreReplacedWhenItChanges()
    {
        TimeSpan delay = EditorWindow.SignpostDelay;
        EditorWindow.SignpostDelay = TimeSpan.FromMilliseconds(30);
        try
        {
            await WithFilesAsync(async (window, files, asked) =>
            {
                // While the server is still importing, references come back with only the declaration:
                // the count stands at no usages, provisionally.
                asked.GreetCallSites = 0;
                await Wait.UntilAsync(() => Words(window).Contains("no usages"));

                // The server finishing its import (here: a restarted client, as readiness turning over is
                // reported) lets the provisional counts go, and the declaration is counted again.
                asked.GreetCallSites = 2;
                int references = asked.References;
                TestLanguageSession.Install(window, Path.GetDirectoryName(files.Greeter)!,
                    responder: (method, request, _) => Task.FromResult(Answer(method, request, files, asked)));
                window.SignpostsWhenServerChanged();
                await Wait.UntilAsync(() => asked.References > references && Words(window).Contains("2 usages")
                    && !Words(window).Contains("no usages"));
            });
        }
        finally
        {
            EditorWindow.SignpostDelay = delay;
        }
    }

    /// <summary>The rows a pass sets move the text, which asks for a pass as a scroll does. That one has nothing new to count, so it
    /// leaves the counts on their way alone: a slow server would else begin them again.</summary>
    [AvaloniaFact]
    public async Task APassWithNothingNewInSightLeavesTheCountsOnTheirWay()
    {
        TimeSpan delay = EditorWindow.SignpostDelay;
        EditorWindow.SignpostDelay = TimeSpan.FromMilliseconds(30);
        try
        {
            await WithFilesAsync(async (window, files, asked) =>
            {
                await Wait.UntilAsync(() => Words(window).Contains("2 usages"));
                Assert.True(window.CloseTab(window.ShownDocument!));
                TaskCompletionSource held = new(TaskCreationOptions.RunContinuationsAsynchronously);
                int references = 0;
                TestLanguageSession.Install(window, Path.GetDirectoryName(files.Greeter)!, responder: async (method, request, _) =>
                {
                    if (method == "textDocument/references")
                    {
                        Interlocked.Increment(ref references);
                        await held.Task;
                    }
                    return Answer(method, request, files, asked);
                });
                window.OpenSource(files.Greeter);
                await Wait.UntilAsync(() => Volatile.Read(ref references) == 2 && Words(window).Contains("…"));
                await Wait.ForAsync(TimeSpan.FromMilliseconds(500), "for the pass that the rows themselves ask for");
                Assert.Equal(2, Volatile.Read(ref references));

                // An edit is something new: both are asked for again.
                window.Editor.Document.Edit([new TextEdit(0, 0, "// note\n")], window.Editor.Selections, window.Editor.Selections);
                await Wait.UntilAsync(() => Volatile.Read(ref references) == 4);
                held.SetResult();
                await Wait.UntilAsync(() => Words(window).Contains("2 usages") && !Words(window).Contains("…"));
            });
        }
        finally
        {
            EditorWindow.SignpostDelay = delay;
        }
    }

    /// <summary>An outline asked for before the server was ready may be empty and come after it is: kept, it would leave the file
    /// without signposts until the next edit.</summary>
    [AvaloniaFact]
    public async Task AnOutlineAskedForBeforeTheServerWasReadyIsNotKeptAfterwards()
    {
        TimeSpan delay = EditorWindow.SignpostDelay;
        EditorWindow.SignpostDelay = TimeSpan.FromMilliseconds(500);
        try
        {
            await WithFilesAsync(async (window, files, asked) =>
            {
                await Wait.UntilAsync(() => Words(window).Contains("2 usages"));
                Assert.True(window.CloseTab(window.ShownDocument!));
                string folder = Path.GetDirectoryName(files.Greeter)!;
                TaskCompletionSource held = new(TaskCreationOptions.RunContinuationsAsynchronously);
                int early = 0;
                TestLanguageSession.Install(window, folder, responder: async (method, request, _) =>
                {
                    if (method != "textDocument/documentSymbol") return Answer(method, request, files, asked);
                    Interlocked.Increment(ref early);
                    await held.Task;
                    return JsonSerializer.SerializeToElement(Array.Empty<object>());
                });
                window.OpenSource(files.Greeter);
                await Wait.UntilAsync(() => Volatile.Read(ref early) > 0);

                TestLanguageSession.Install(window, folder, responder: (method, request, _) => Task.FromResult(Answer(method, request, files, asked)));
                window.SignpostsWhenServerChanged();
                held.SetResult();
                await Wait.UntilAsync(() => Words(window).Contains("2 usages"), "the empty outline from before was kept");
            });
        }
        finally
        {
            EditorWindow.SignpostDelay = delay;
        }
    }

    /// <summary>A count the server did not give in time is asked for again: nothing else would, in a file left as it is.</summary>
    [AvaloniaFact]
    public async Task ACountThatTimedOutIsAskedForAgain()
    {
        TimeSpan delay = EditorWindow.SignpostDelay;
        EditorWindow.SignpostDelay = TimeSpan.FromMilliseconds(30);
        try
        {
            await WithFilesAsync(async (window, files, asked) =>
            {
                await Wait.UntilAsync(() => Words(window).Contains("2 usages"));
                Assert.True(window.CloseTab(window.ShownDocument!));
                TaskCompletionSource late = new(TaskCreationOptions.RunContinuationsAsynchronously);
                bool isLate = true;
                TestLanguageSession.Install(window, Path.GetDirectoryName(files.Greeter)!, responder: async (method, request, _) =>
                {
                    if (method == "textDocument/references" && Volatile.Read(ref isLate))
                    {
                        await late.Task;
                        throw new TimeoutException("The language server did not answer in time.");
                    }
                    return Answer(method, request, files, asked);
                });
                window.OpenSource(files.Greeter);
                await Wait.UntilAsync(() => Words(window).Contains("…"));
                // Past the passes that the rows themselves ask for, so only the time that ran out can bring another.
                await Wait.ForAsync(TimeSpan.FromMilliseconds(500), "for the pass that the rows themselves ask for");
                Volatile.Write(ref isLate, false);
                late.SetResult();
                await Wait.UntilAsync(() => Words(window).Contains("2 usages") && !Words(window).Contains("…"), "a count that timed out was not asked for again");
            });
        }
        finally
        {
            EditorWindow.SignpostDelay = delay;
        }
    }

    /// <summary>A server that never answers in time is asked three times for what is in sight, then left alone until something
    /// changes: an edit, the setting turned on again, or the server.</summary>
    [AvaloniaFact]
    public async Task AServerThatNeverAnswersInTimeIsAskedAFewTimesUntilSomethingChanges()
    {
        TimeSpan delay = EditorWindow.SignpostDelay;
        EditorWindow.SignpostDelay = TimeSpan.FromMilliseconds(30);
        try
        {
            await WithFilesAsync(async (window, files, asked) =>
            {
                await Wait.UntilAsync(() => Words(window).Contains("2 usages"));
                Assert.True(window.CloseTab(window.ShownDocument!));
                string folder = Path.GetDirectoryName(files.Greeter)!;
                int references = 0;
                Install();
                window.OpenSource(files.Greeter);
                // The type and its method, three times each.
                await AskedInAllAsync(6, "of the file opened");

                window.Editor.Document.Edit([new TextEdit(0, 0, "// note\n")], window.Editor.Selections, window.Editor.Selections);
                await AskedInAllAsync(12, "after an edit");

                window.SettingsKept.Update(s => s with { ShowUsageCounts = false });
                await Wait.UntilAsync(() => Words(window).Length == 0);
                window.SettingsKept.Update(s => s with { ShowUsageCounts = true });
                await AskedInAllAsync(18, "after the setting was turned on again");

                Install();
                window.SignpostsWhenServerChanged();
                await AskedInAllAsync(24, "after the server changed");

                async Task AskedInAllAsync(int times, string when)
                {
                    await Wait.UntilAsync(() => Volatile.Read(ref references) >= times, $"{when}: fewer than {times} requests");
                    await Wait.ForAsync(TimeSpan.FromMilliseconds(500), "for a request too many");
                    Assert.Equal((when, times), (when, Volatile.Read(ref references)));
                    Assert.Contains("…", Words(window));
                }

                void Install() => TestLanguageSession.Install(window, folder, responder: (method, request, _) =>
                {
                    if (method == "textDocument/references")
                    {
                        Interlocked.Increment(ref references);
                        throw new TimeoutException("The language server did not answer in time.");
                    }
                    return Task.FromResult(Answer(method, request, files, asked));
                });
            });
        }
        finally
        {
            EditorWindow.SignpostDelay = delay;
        }
    }

    /// <summary>Once a server that never answers in time is left alone, a scroll that shows nothing new asks nothing, and one to
    /// declarations not asked for yet asks for them.</summary>
    [AvaloniaFact]
    public async Task AScrollToOtherDeclarationsAsksAServerLeftAloneAgain()
    {
        TimeSpan delay = EditorWindow.SignpostDelay;
        EditorWindow.SignpostDelay = TimeSpan.FromMilliseconds(30);
        try
        {
            await WithFilesAsync(async (window, files, asked) =>
            {
                await Wait.UntilAsync(() => Words(window).Contains("2 usages"));
                string file = Path.Combine(Path.GetDirectoryName(files.Greeter)!, "Deep.java");
                const int Bottom = 202;
                File.WriteAllText(file, string.Join("\n",
                    ["class Deep {", "    int top() { return 1; }", .. Enumerable.Repeat("    // filler", Bottom - 2), "    int bottom() { return 2; }", "}", ""]));
                List<int> lines = [];
                TestLanguageSession.Install(window, Path.GetDirectoryName(files.Greeter)!, responder: (method, request, _) =>
                {
                    if (method == "textDocument/references")
                    {
                        lock (lines)
                        {
                            lines.Add(request.GetProperty("params").GetProperty("position").GetProperty("line").GetInt32());
                        }
                        throw new TimeoutException("The language server did not answer in time.");
                    }
                    return Task.FromResult<JsonElement?>(method == "textDocument/documentSymbol"
                        ? JsonSerializer.SerializeToElement(new[] { Symbol("Deep", 5, 0, 6), Symbol("top", 6, 1, 8), Symbol("bottom", 6, Bottom, 8) }) : null);
                });
                window.OpenSource(file);
                await AskedAsync([0, 0, 0, 1, 1, 1]);

                window.Editor.ScrollTo(new Avalonia.Vector(0, 40));
                await AskedAsync([0, 0, 0, 1, 1, 1]);

                window.Editor.ScrollTo(new Avalonia.Vector(0, 100000));
                await AskedAsync([0, 0, 0, 1, 1, 1, Bottom, Bottom, Bottom]);

                window.Editor.ScrollTo(new Avalonia.Vector(0, 0));
                await AskedAsync([0, 0, 0, 1, 1, 1, Bottom, Bottom, Bottom]);

                async Task AskedAsync(int[] wanted)
                {
                    await Wait.UntilAsync(() => Lines().Length >= wanted.Length, $"fewer than {wanted.Length} requests");
                    await Wait.ForAsync(TimeSpan.FromMilliseconds(500), "for a request too many");
                    Assert.Equal(wanted, Lines());
                }

                int[] Lines()
                {
                    lock (lines)
                    {
                        return [.. lines.Order()];
                    }
                }

                static object Symbol(string name, int kind, int line, int column)
                {
                    var range = new { start = new { line, character = column }, end = new { line, character = column + name.Length } };
                    return new { name, kind, range, selectionRange = range };
                }
            });
        }
        finally
        {
            EditorWindow.SignpostDelay = delay;
        }
    }

    /// <summary>An outline that never comes in time is bounded the same way: the navigation bar asks for it once, the signposts three
    /// times, and again after an edit.</summary>
    [AvaloniaFact]
    [ExpectsIdeError("The language server did not answer in time.")]
    public async Task AnOutlineThatNeverComesInTimeIsAskedForAFewTimesUntilAnEdit()
    {
        TimeSpan delay = EditorWindow.SignpostDelay;
        EditorWindow.SignpostDelay = TimeSpan.FromMilliseconds(30);
        try
        {
            await WithFilesAsync(async (window, files, asked) =>
            {
                await Wait.UntilAsync(() => Words(window).Contains("2 usages"));
                Assert.True(window.CloseTab(window.ShownDocument!));
                int outlines = 0;
                TestLanguageSession.Install(window, Path.GetDirectoryName(files.Greeter)!, responder: (method, request, _) =>
                {
                    if (method == "textDocument/documentSymbol")
                    {
                        Interlocked.Increment(ref outlines);
                        throw new TimeoutException("The language server did not answer in time.");
                    }
                    return Task.FromResult(Answer(method, request, files, asked));
                });
                window.OpenSource(files.Greeter);
                await AskedInAllAsync(4);
                window.Editor.Document.Edit([new TextEdit(0, 0, "// note\n")], window.Editor.Selections, window.Editor.Selections);
                await AskedInAllAsync(8);

                async Task AskedInAllAsync(int times)
                {
                    await Wait.UntilAsync(() => Volatile.Read(ref outlines) >= times, $"fewer than {times} requests");
                    await Wait.ForAsync(TimeSpan.FromMilliseconds(800), "for a request too many");
                    Assert.Equal(times, Volatile.Read(ref outlines));
                }
            });
        }
        finally
        {
            EditorWindow.SignpostDelay = delay;
        }
    }

    [AvaloniaFact]
    public async Task ClickingAShiftedSignpostAsksForTheDeclarationWhereItNowStands()
    {
        TimeSpan delay = EditorWindow.SignpostDelay;
        EditorWindow.SignpostDelay = TimeSpan.FromMilliseconds(30);
        try
        {
            await WithFilesAsync(async (window, files, asked) =>
            {
                await Wait.UntilAsync(() => Words(window).Contains("2 usages"));

                // Two lines typed above the declaration move its signpost row, but until the recount the
                // word still carries the declaration's old place. A press on it (its row's line now)
                // must ask for the declaration where it stands now, line 3.
                RowAboveWord word = window.Editor.RowsAbove.SelectMany(row => row.Words)
                    .Single(w => w.Data is SignpostWord { Kind: SignpostKind.Usages, Name: "greet" });
                int askedBefore;
                lock (asked.ReferencePositions)
                {
                    askedBefore = asked.ReferencePositions.Count;
                }
                window.Editor.Document.Edit([new TextEdit(0, 0, "// note\n// note2\n")], window.Editor.Selections, window.Editor.Selections);
                TextSnapshot snapshot = window.Editor.Document.Snapshot;
                RowAbove row = window.Editor.RowsAbove.First(r => r.Words.Contains(word));
                int rowLine = snapshot.GetLineFromOffset(Math.Clamp(row.Offset, 0, Math.Max(0, snapshot.Length - 1)));
                Assert.Equal(3, rowLine);
                window.ActivateSignpost(word, rowLine);

                await Wait.UntilAsync(() => window.ShowUsagesShown is not null);
                Assert.Equal("2 usages of 'greet'", window.ShowUsagesShown!.TitleText);
                List<(int Line, int Column, string File)> askedAfter;
                lock (asked.ReferencePositions)
                {
                    askedAfter = [.. asked.ReferencePositions.Skip(askedBefore)];
                }
                Assert.Contains((3, 11, "Greeter.java"), askedAfter);
                window.ShowUsagesShown!.GiveUp();
                await Wait.UntilAsync(() => window.ShowUsagesShown is null);
            });
        }
        finally
        {
            EditorWindow.SignpostDelay = delay;
        }
    }

    [AvaloniaFact]
    public async Task SignpostsCountPastOneBatchUntilEveryVisibleDeclarationResolves()
    {
        TimeSpan delay = EditorWindow.SignpostDelay;
        EditorWindow.SignpostDelay = TimeSpan.FromMilliseconds(30);
        string folder = TestFolders.Create("wayfarer-signposts-many-");
        string file = Path.Combine(folder, "Many.java");
        List<string> lines = ["class Many {"];
        for (int i = 0; i < 20; i++)
        {
            lines.Add($"    int m{i}() {{ return {i}; }}");
        }
        lines.Add("}");
        string source = string.Join("\n", lines) + "\n";
        File.WriteAllText(file, source);
        WorkspaceTrust.Trust(folder);
        int references = 0;
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Width = 1200;
        // Keep all 21 declarations visible even after the signpost rows take up space.
        window.Height = 1300;
        window.Show();
        try
        {
            await window.OpenWorkspaceAsync(folder, Cancel);
            TestLanguageSession.Install(window, folder, responder: (method, _, _) =>
            {
                if (method == "textDocument/references")
                {
                    Interlocked.Increment(ref references);
                }
                JsonElement? answer = method switch
                {
                    "textDocument/documentSymbol" => Outline(),
                    "textDocument/references" or "textDocument/definition" or "textDocument/implementation" =>
                        JsonSerializer.SerializeToElement(Array.Empty<object>()),
                    _ => null,
                };
                return Task.FromResult(answer);
            });
            window.OpenSource(file);

            // Twenty visible methods (one batch holds sixteen): every one resolves in the same pass,
            // none left standing on "…" for a later scroll or edit.
            await Wait.UntilAsync(() => window.Editor.RowsAbove.Count == 21
                && window.Editor.RowsAbove.SelectMany(row => row.Words).All(word => word.Text != "…"),
                now: () => $"{window.Editor.RowsAbove.Count} rows, {references} reference requests");
            Assert.All(window.Editor.RowsAbove.SelectMany(row => row.Words.Where(w => w.Text.EndsWith("usage", StringComparison.Ordinal) || w.Text.EndsWith("usages", StringComparison.Ordinal))),
                word => Assert.Equal("no usages", word.Text));
            Assert.True(references >= 20, $"only {references} requests were made");
        }
        finally
        {
            EditorWindow.SignpostDelay = delay;
            window.Close();
            WorkspaceTrust.TakeBack(folder);
            TestFolders.Delete(folder);
        }

        JsonElement Outline()
        {
            JsonElement Symbol(string name, int kind, int line, int column, JsonElement[]? children = null)
            {
                object symbol = children is null ? new
                {
                    name, kind,
                    range = new { start = new { line, character = column }, end = new { line, character = column + name.Length + 2 } },
                    selectionRange = new { start = new { line, character = column }, end = new { line, character = column + name.Length } },
                } : new
                {
                    name, kind,
                    range = new { start = new { line, character = column }, end = new { line, character = column + name.Length + 2 } },
                    selectionRange = new { start = new { line, character = column }, end = new { line, character = column + name.Length } },
                    children,
                };
                return JsonSerializer.SerializeToElement(symbol);
            }
            JsonElement[] methods = [.. Enumerable.Range(0, 20).Select(i =>
                Symbol($"m{i}", 6, i + 1, lines[i + 1].IndexOf($"m{i}(", StringComparison.Ordinal)))];
            return JsonSerializer.SerializeToElement(new[] { Symbol("Many", 5, 0, 6, methods) });
        }
    }

    [AvaloniaFact]
    public async Task SignpostsSeeWhatAnotherSplitShowsOfTheSameFile()
    {
        TimeSpan delay = EditorWindow.SignpostDelay;
        EditorWindow.SignpostDelay = TimeSpan.FromMilliseconds(30);
        string folder = TestFolders.Create("wayfarer-signposts-split-");
        string file = Path.Combine(folder, "Deep.java");
        List<string> lines = ["class Deep {", "    int top() { return 1; }"];
        lines.AddRange(Enumerable.Repeat("    // filler", 88));
        lines.Add("    int bottom() { return 2; }");
        lines.Add("}");
        int bottomLine = lines.Count - 2;
        File.WriteAllText(file, string.Join("\n", lines) + "\n");
        WorkspaceTrust.Trust(folder);
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Width = 1200;
        window.Height = 400;
        window.Show();
        try
        {
            await window.OpenWorkspaceAsync(folder, Cancel);
            TestLanguageSession.Install(window, folder, responder: (method, _, _) =>
            {
                JsonElement? answer = method switch
                {
                    "textDocument/documentSymbol" => JsonSerializer.SerializeToElement(new[]
                    {
                        Symbol("Deep", 5, 0, 6, [Symbol("top", 6, 1, 8), Symbol("bottom", 6, bottomLine, 8)]),
                    }),
                    "textDocument/references" or "textDocument/definition" or "textDocument/implementation" =>
                        JsonSerializer.SerializeToElement(Array.Empty<object>()),
                    _ => null,
                };
                return Task.FromResult(answer);

                static JsonElement Symbol(string name, int kind, int line, int column, JsonElement[]? children = null)
                {
                    object symbol = children is null ? new
                    {
                        name, kind,
                        range = new { start = new { line, character = column }, end = new { line, character = column + name.Length + 2 } },
                        selectionRange = new { start = new { line, character = column }, end = new { line, character = column + name.Length } },
                    } : new
                    {
                        name, kind,
                        range = new { start = new { line, character = column }, end = new { line, character = column + name.Length + 2 } },
                        selectionRange = new { start = new { line, character = column }, end = new { line, character = column + name.Length } },
                        children,
                    };
                    return JsonSerializer.SerializeToElement(symbol);
                }
            });
            window.OpenSource(file);
            await Wait.UntilAsync(() => window.Editor.RowsAbove.Count > 0
                && window.Editor.RowsAbove.SelectMany(row => row.Words).All(word => word.Text != "…"));
            Assert.DoesNotContain(window.Editor.RowsAbove, row =>
                window.Editor.Document.Snapshot.GetLineFromOffset(row.Offset) == bottomLine);

            // The same file beside itself: scrolling the other split to the bottom brings its
            // declaration into sight, and its row is counted with the rest.
            Assert.True(window.RunFromMenu(A.SplitRight));
            CodeEditor other = window.Splits.Groups[0].Editor;
            other.ScrollTo(new Avalonia.Vector(0, 100000));
            await Wait.UntilAsync(() => window.Editor.RowsAbove.Any(row =>
                window.Editor.Document.Snapshot.GetLineFromOffset(row.Offset) == bottomLine
                && row.Words.All(word => word.Text != "…")));
        }
        finally
        {
            EditorWindow.SignpostDelay = delay;
            window.Close();
            WorkspaceTrust.TakeBack(folder);
            TestFolders.Delete(folder);
        }
    }

    /// <summary>Item 6's measurement gate (plan line 291): on the real Maven fixture, with the server
    /// already ready, counting the declarations in sight costs one bounded pass (a documentSymbol where
    /// the outline is not kept, then references, definition and any implementations per declaration) and
    /// lands well under half a second, which is what keeping usage counts on by default rests on. The
    /// numbers are written to <c>signpost-measurement.txt</c> under <c>WAYFARER_TEST_OUTPUT</c> (or the
    /// temp folder) for the record.</summary>
    [AvaloniaFact(SkipUnless = nameof(KotlinClassBridgeTests.RunLanguageAcceptance), SkipType = typeof(KotlinClassBridgeTests),
        Skip = "Set WAYFARER_LANGUAGE_ACCEPTANCE=1 and install JDT LS to measure signposts on the Maven fixture.")]
    public async Task MavenFixtureSignpostCountsAreBoundedAndFastOnceTheServerIsReady()
    {
        string root = WorkspaceImportTests.Copy("maven");
        string main = Path.Combine(root, "app/src/main/java/example/Main.java");
        string greeting = Path.Combine(root, "library/src/main/kotlin/example/Greeting.kt");
        WorkspaceTrust.Trust(root);
        bool starts = EditorWindow.StartsLanguageServersOnOpen;
        EditorWindow.StartsLanguageServersOnOpen = true;
        TimeSpan delay = EditorWindow.SignpostDelay;
        EditorWindow.SignpostDelay = TimeSpan.FromMilliseconds(30);
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Width = 1200;
        window.Height = 800;
        window.Show();
        try
        {
            await window.OpenWorkspaceAsync(root, Cancel);
            window.OpenSource(main);
            await WaitResolvedAsync(window, "Main.java's signposts never resolved");

            // The server is ready and the counts stand: an edit asks for a fresh pass over the same
            // declarations, timed here.
            int mainPassesBefore = window.SignpostPassesCompleted;
            Stopwatch counting = Stopwatch.StartNew();
            window.Editor.Document.Edit([new TextEdit(0, 0, "// measurement\n")], window.Editor.Selections, window.Editor.Selections);
            await WaitRecountedAsync(window, mainPassesBefore, "Main.java's signposts never resolved after the edit");
            counting.Stop();
            // The class and its main, which is counted too but, as the launcher starts it and nothing calls it, has no row.
            Assert.Equal("Main", Assert.IsType<SignpostWord>(Assert.Single(Assert.Single(window.Editor.RowsAbove).Words).Data).Name);
            const int declarations = 2;
            int implementations = window.Editor.RowsAbove.SelectMany(row => row.Words)
                .Count(word => word.Text.EndsWith("implementations", StringComparison.Ordinal));
            int requests = 1 + 2 * declarations + implementations;

            window.OpenSource(greeting);
            // It believes that nothing implements a declaration only once its first look through the project is over, over a minute on a
            // busy machine. It is asked for problems only then, so an answer to that says that it is.
            JvmLanguageClient kotlin = await window.LanguageSession.ClientAsync(greeting, Cancel);
            await kotlin.WaitUntilReadyAsync(Cancel);
            await kotlin.PullDiagnosticsAsync(greeting, Cancel);
            await WaitResolvedAsync(window, "Greeting.kt's signposts never resolved");

            // Likewise timed with its server ready: a fresh pass over the same declaration.
            int greetingPassesBefore = window.SignpostPassesCompleted;
            Stopwatch greetingCounting = Stopwatch.StartNew();
            window.Editor.Document.Edit([new TextEdit(0, 0, "// measurement\n")], window.Editor.Selections, window.Editor.Selections);
            await WaitRecountedAsync(window, greetingPassesBefore, "Greeting.kt's signposts never resolved after the edit");
            greetingCounting.Stop();
            int greetingDeclarations = window.Editor.RowsAbove.Count;

            string folder = Environment.GetEnvironmentVariable("WAYFARER_TEST_OUTPUT") ?? Path.GetTempPath();
            Directory.CreateDirectory(folder);
            await File.WriteAllTextAsync(Path.Combine(folder, "signpost-measurement.txt"),
                $"Main.java: {declarations} declarations in sight, ~{requests} LSP requests " +
                $"(1 documentSymbol + references + definition per declaration + {implementations} implementations), " +
                $"recount after edit {counting.ElapsedMilliseconds} ms\n" +
                $"Greeting.kt: {greetingDeclarations} declarations in sight, recount after edit {greetingCounting.ElapsedMilliseconds} ms\n", Cancel);

            Assert.True(requests <= 1 + 3 * declarations, $"{requests} requests for {declarations} declarations is not bounded");
            Assert.True(counting.ElapsedMilliseconds < 500,
                $"recounting {declarations} declarations took {counting.ElapsedMilliseconds} ms, over the 500 ms gate");
        }
        finally
        {
            window.Close();
            EditorWindow.StartsLanguageServersOnOpen = starts;
            EditorWindow.SignpostDelay = delay;
            await ProjectHosts.ReleaseAsync(root);
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root));
        }

        static bool Resolved(EditorWindow window) => window.Editor.RowsAbove.Count > 0
            && window.Editor.RowsAbove.SelectMany(row => row.Words).All(word => word.Text != "…");

        static Task WaitResolvedAsync(EditorWindow window, string failure) =>
            Wait.UntilAsync(() => Resolved(window), failure, limit: TimeSpan.FromMinutes(1));

        /// <summary>Waits until a fresh signpost pass completes after an edit and every row is resolved.</summary>
        static Task WaitRecountedAsync(EditorWindow window, int passesBefore, string failure) =>
            Wait.UntilAsync(() => window.SignpostPassesCompleted > passesBefore && Resolved(window), failure);
    }

    private sealed record Files(string Greeter, string Main, string Formal, string Casual);

    private sealed class Asked
    {
        public int References;
        public readonly List<bool> IncludeDeclaration = [];

        /// <summary>How many real greeting call sites the fake server names for the declaration (its own place aside).</summary>
        public int GreetCallSites = 2;

        /// <summary>Where references were asked, as (line, column, file name).</summary>
        public readonly List<(int Line, int Column, string File)> ReferencePositions = [];
    }

    private static async Task WithFilesAsync(Func<EditorWindow, Files, Asked, Task> body)
    {
        string folder = TestFolders.Create("wayfarer-show-usages-");
        Files files = new(
            Path.Combine(folder, "Greeter.java"), Path.Combine(folder, "Main.java"),
            Path.Combine(folder, "FormalGreeter.java"), Path.Combine(folder, "CasualGreeter.java"));
        File.WriteAllText(files.Greeter, GreeterSource);
        File.WriteAllText(files.Main, MainSource);
        File.WriteAllText(files.Formal, FormalSource);
        File.WriteAllText(files.Casual, CasualSource);
        WorkspaceTrust.Trust(folder);
        Asked asked = new();
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Width = 1200;
        window.Height = 800;
        window.Show();
        try
        {
            await window.OpenWorkspaceAsync(folder, Cancel);
            TestLanguageSession.Install(window, folder, responder: (method, request, _) =>
                Task.FromResult(Answer(method, request, files, asked)));
            window.OpenSource(files.Greeter);
            Assert.True(window.Editor.IsVisible);
            await body(window, files, asked);
        }
        finally
        {
            window.Close();
            WorkspaceTrust.TakeBack(folder);
            TestFolders.Delete(folder);
        }
    }

    /// <summary>The fake server's answers: references always include the declaration itself (asked
    /// without it), definitions name it, implementations name the two greetings'.</summary>
    private static JsonElement? Answer(string method, JsonElement request, Files files, Asked asked)
    {
        JsonElement Place(string path, int line, int column, int end) => JsonSerializer.SerializeToElement(new
        {
            uri = new Uri(path).AbsoluteUri,
            range = new
            {
                start = new { line, character = column },
                end = new { line, character = end },
            },
        });
        JsonElement Many(params JsonElement[] places) => JsonSerializer.SerializeToElement(places);
        (int Line, int Column, string File) At()
        {
            JsonElement parameters = request.GetProperty("params");
            string uri = parameters.GetProperty("textDocument").GetProperty("uri").GetString() ?? "";
            JsonElement position = parameters.GetProperty("position");
            return (position.GetProperty("line").GetInt32(), position.GetProperty("character").GetInt32(), Path.GetFileName(Uri.UnescapeDataString(new Uri(uri).AbsolutePath)));
        }
        JsonElement Symbol(string name, int kind, int line, int column, int endLine, JsonElement[]? children = null)
        {
            object symbol = children is null ? new
            {
                name, kind,
                range = new { start = new { line, character = column }, end = new { line = endLine, character = column + name.Length + 2 } },
                selectionRange = new { start = new { line, character = column }, end = new { line, character = column + name.Length } },
            } : new
            {
                name, kind,
                range = new { start = new { line, character = column }, end = new { line = endLine, character = column + name.Length + 2 } },
                selectionRange = new { start = new { line, character = column }, end = new { line, character = column + name.Length } },
                children,
            };
            return JsonSerializer.SerializeToElement(symbol);
        }

        (int greetLine, int greetColumn) = PlaceOf(MainSource, "greet", 0);
        (int againLine, int againColumn) = PlaceOf(MainSource, "greet", 1);
        return method switch
        {
            "textDocument/documentSymbol" => JsonSerializer.SerializeToElement(new[]
            {
                Symbol("Greeter", 11, 0, 10, 2, [Symbol("greet", 6, 1, 11, 1)]),
            }),
            "textDocument/references" => References(),
            "textDocument/definition" => Definition(),
            "textDocument/implementation" => Implementation(),
            _ => null,
        };

        JsonElement? References()
        {
            JsonElement context = request.GetProperty("params").GetProperty("context");
            lock (asked.IncludeDeclaration)
            {
                asked.IncludeDeclaration.Add(context.TryGetProperty("includeDeclaration", out JsonElement included) && included.GetBoolean());
            }
            Interlocked.Increment(ref asked.References);
            var where = At();
            lock (asked.ReferencePositions)
            {
                asked.ReferencePositions.Add(where);
            }
            return where switch
            {
                (1, >= 11 and <= 16, "Greeter.java") => GreetPlaces(1),
                (3, >= 11 and <= 16, "Greeter.java") => GreetPlaces(3),
                (0, >= 10 and <= 17, "Greeter.java") => Many(
                    Place(files.Greeter, 0, 10, 17),
                    Place(files.Main, 0, 22, 29)),
                (1, >= 11 and <= 14, "Main.java") => Many(Place(files.Main, 1, 11, 14)),
                _ => Many(),
            };

            JsonElement GreetPlaces(int declarationLine)
            {
                JsonElement[] places =
                [
                    Place(files.Greeter, declarationLine, 11, 16),
                    Place(files.Main, greetLine, greetColumn, greetColumn + 5),
                    Place(files.Main, againLine, againColumn, againColumn + 5),
                    Place(files.Casual, 1, 18, 23),
                ];
                return Many(places.Take(1 + Math.Clamp(asked.GreetCallSites, 0, 3)).ToArray());
            }
        }

        JsonElement? Definition() => At() switch
        {
            (1, >= 11 and <= 16, "Greeter.java") => Many(Place(files.Greeter, 1, 11, 16)),
            (3, >= 11 and <= 16, "Greeter.java") => Many(Place(files.Greeter, 3, 11, 16)),
            (0, >= 10 and <= 17, "Greeter.java") => Many(Place(files.Greeter, 0, 10, 17)),
            (1, >= 11 and <= 14, "Main.java") => Many(Place(files.Main, 1, 11, 14)),
            _ => Many(),
        };

        JsonElement? Implementation() => At() switch
        {
            (1, >= 11 and <= 16, "Greeter.java") => Many(
                Place(files.Formal, 1, 18, 23), Place(files.Casual, 1, 18, 23)),
            (0, >= 10 and <= 17, "Greeter.java") => Many(
                Place(files.Formal, 0, 6, 19), Place(files.Casual, 0, 6, 19)),
            _ => Many(),
        };
    }

    /// <summary>The (line, column) of the <paramref name="nth"/> occurrence of <paramref name="needle"/> in a source.</summary>
    private static (int Line, int Column) PlaceOf(string source, string needle, int nth)
    {
        int at = -1;
        for (int i = 0; i <= nth; i++)
        {
            at = source.IndexOf(needle, at + 1, StringComparison.Ordinal);
        }
        int line = source[..at].Count(c => c == '\n');
        int column = at - (source.LastIndexOf('\n', Math.Max(0, at - 1)) + 1);
        return (line, column);
    }

    private static string[] Words(EditorWindow window) =>
        [.. window.Editor.RowsAbove.SelectMany(row => row.Words).Select(word => word.Text)];

    private static RowAbove SignpostRow(EditorWindow window, int line)
    {
        TextSnapshot snapshot = window.Editor.Document.Snapshot;
        int start = snapshot.GetLine(line).Start;
        int end = snapshot.GetLine(line).End;
        return window.Editor.RowsAbove.First(row => row.Offset >= start && row.Offset < end);
    }

    private static SignpostWord WordOf(EditorWindow window, SignpostKind kind, string name) =>
        (SignpostWord)window.Editor.RowsAbove.SelectMany(row => row.Words)
            .Select(word => word.Data).OfType<SignpostWord>()
            .Single(word => word.Kind == kind && word.Name == name);

    /// <summary>Presses a signpost's word where it is drawn; where no frame has drawn it yet in this
    /// session, presses the word itself, as the editor's press would.</summary>
    private static void ClickSignpost(EditorWindow window, SignpostWord data)
    {
        using (window.CaptureRenderedFrame())
        {
        }
        RowAboveWord word = window.Editor.RowsAbove.SelectMany(row => row.Words).First(w => Equals(w.Data, data));
        int line = window.Editor.RowsAbove.First(row => row.Words.Contains(word)).Offset is var offset
            ? window.Editor.Document.Snapshot.GetLineFromOffset(offset) : data.Line;
        int index = window.Editor.RowsAbove.First(row => row.Words.Contains(word)).Words.ToList().IndexOf(word);
        if (window.Editor.RowAbovePoint(line, 0, index) is { } point
            && window.Editor.TranslatePoint(point, window) is { } at)
        {
            window.MouseDown(at, MouseButton.Left);
            Pump();
        }
        else
        {
            window.ActivateSignpost(word);
        }
    }

    private static void CapturePng(EditorWindow window, string name)
    {
        string png = Path.Combine(Path.GetTempPath(), $"{name}-{Guid.NewGuid():N}.png");
        try
        {
            using var frame = window.CaptureRenderedFrame();
            Assert.NotNull(frame);
            frame!.Save(png, new PngBitmapEncoderOptions());
            Assert.True(File.Exists(png));
            Assert.True(new FileInfo(png).Length > 0);
        }
        finally
        {
            if (File.Exists(png))
            {
                File.Delete(png);
            }
        }
    }

    private static void Pump()
    {
        for (int i = 0; i < 20; i++)
        {
            Dispatcher.UIThread.RunJobs();
        }
    }

}
