using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Passenger.Core;
using Passenger.Text;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Refactoring;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.Jvm;
using A = WayfarerWanderer.App.Shell.AppActions;

namespace WayfarerWanderer.Tests;

/// <summary>The refactorings that ask their options in a dialog, over a server that answers by the test: what each asks for, what its options refuse, the changes shown before they are
/// made, and those made as one step of Undo or refused where something changed since.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed class RefactoringDialogTests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private const string Main = "class Main {\n    int add(int a) { return a; }\n    int run() { return add(1); }\n}\n";
    private const string Other = "class Other {\n    int use(Main main) { return main.add(2); }\n}\n";

    private static readonly (string Id, string Title)[] All =
    [
        (A.ChangeSignature, "Change Signature…"), (A.Move, "Move…"), (A.SafeDelete, "Safe Delete…"),
        (A.ExtractInterface, "Extract Interface…"), (A.PullMembersUp, "Pull Members Up…"), (A.PushMembersDown, "Push Members Down…"),
    ];

    [AvaloniaFact]
    public async Task EachIsRegisteredPlacedFindableAndGreyedWithWhy()
    {
        await WithWindowAsync(new() { ["Main.java"] = Main, ["Greet.kt"] = "class Greet\n", ["notes.txt"] = "notes\n" }, (window, root) =>
        {
            ActionContext Now() => window.Actions.Registry.Context();
            foreach ((string id, string title) in All)
            {
                Assert.Equal(title, window.Actions.Registry[id]!.Title);
                Assert.Contains(MainMenuPlaces.Of(id), place => place.Path == "Refactor");
                Assert.Contains(window.Actions.Find(title.TrimEnd('…')), action => action.Id == id);
                Assert.Contains("running Java language server", window.Actions.Registry.WhyNot(id, Now()), StringComparison.Ordinal);
            }
            TestLanguageSession.Install(window, root);
            window.Editor.Focus();
            Assert.All(All, each => Assert.Null(window.Actions.Registry.WhyNot(each.Id, Now())));
            Assert.True(window.RunFromMenu(A.ShowContextMenu));
            List<string> headers = [];
            void Collect(object? items)
            {
                foreach (MenuItem item in (items as System.Collections.IEnumerable)?.OfType<MenuItem>() ?? [])
                {
                    if (item.Header is string header) headers.Add(header);
                    Collect(item.Items);
                }
            }
            Collect(window.OpenContextMenu!.ItemsSource);
            Assert.All(All, each => Assert.Contains(each.Title, headers));
            window.OpenContextMenu.Close();
            window.OpenSource(Path.Combine(root, "Greet.kt"));
            Dispatcher.UIThread.RunJobs();
            Assert.All(All, each => Assert.Equal($"{each.Title.TrimEnd('…')} works on Java files: the Kotlin language server has no such refactoring", window.Actions.Registry.WhyNot(each.Id, Now())));
            window.OpenSource(Path.Combine(root, "notes.txt"));
            Dispatcher.UIThread.RunJobs();
            Assert.All(All, each => Assert.Equal($"{each.Title.TrimEnd('…')} works on Java files", window.Actions.Registry.WhyNot(each.Id, Now())));
            return Task.CompletedTask;
        });
    }

    /// <summary>The unsaved text is what is changed, with another file on disk, and one Undo takes both back.</summary>
    [AvaloniaFact]
    public async Task ChangeSignatureAsksForWhatTheTableSaysShowsItAndIsOneUndo()
    {
        await WithWindowAsync(new() { ["Main.java"] = Main, ["Other.java"] = Other }, async (window, root) =>
        {
            string main = Path.Combine(root, "Main.java"), other = Path.Combine(root, "Other.java");
            string typed = "// typed\n" + Main;
            window.Editor.Document.Edit([new TextEdit(0, 0, "// typed\n")], window.Editor.Selections, window.Editor.Selections);
            string after = typed.Replace("int add(int a)", "int plus(int by, int a)", StringComparison.Ordinal).Replace("add(1)", "plus(0, 1)", StringComparison.Ordinal);
            Server server = new(new() { ["changeSignature"] = Subject },
                _ => Result("Change signature of add(int): int", [File_(main, typed, after), File_(other, Other, Other.Replace("add(2)", "plus(0, 2)", StringComparison.Ordinal))]));
            TestLanguageSession.Install(window, root, responder: server.Answer);
            Task running = window.RunDialogRefactoringAsync("changeSignature");
            ChangeSignatureDialog dialog = await ShownAsync<ChangeSignatureDialog>(window);
            Assert.Equal("int add(int a)", dialog.Signature);
            Type(dialog.NameBox, "2x");
            Click(dialog.NextButton);
            Assert.Equal("2x is not a name in Java", dialog.Problem);
            Assert.False(dialog.NextButton.IsEnabled);
            Type(dialog.NameBox, "class");
            Assert.Equal("class is a word of Java's own", dialog.Problem);
            Type(dialog.NameBox, "plus");
            Click(dialog.AddButton);
            Assert.Equal("Type the type of each parameter", dialog.Problem);
            Type(dialog.Parameters[1].TypeBox, "int");
            Type(dialog.Parameters[1].NameBox, "a");
            Assert.Equal("Two parameters are called a", dialog.Problem);
            Type(dialog.Parameters[1].NameBox, "by");
            Assert.Equal("Type the default value of by: every call passes it", dialog.Problem);
            Type(dialog.Parameters[1].DefaultBox, "0");
            Click(dialog.UpButton);
            Assert.Equal("int plus(int by, int a)", dialog.Signature);
            Assert.Empty(dialog.Problem);

            RefactoringPreview preview = await PreviewAsync(dialog);
            JsonElement asked = server.Asked.Last();
            Assert.Equal("plus", asked.GetProperty("name").GetString());
            Assert.Equal("""[{"from":-1,"type":"int","name":"by","value":"0"},{"from":0,"type":"int","name":"a"}]""", asked.GetProperty("parameters").GetRawText());
            Assert.Equal(["Changed", "Changed"], preview.Prepared.Files.Select(file => file.Action));
            Assert.Equal(after, preview.Diff!.Right.Document.Snapshot.ToString());
            Assert.Null(preview.AgreeBox);
            // Nothing is changed by looking, and Back keeps what was typed.
            Assert.Equal(typed, window.Editor.Document.Snapshot.ToString());
            Click(dialog.BackButton);
            Assert.Null(dialog.Preview);
            Assert.Equal("int plus(int by, int a)", dialog.Signature);
            await PreviewAsync(dialog);
            Click(dialog.NextButton);
            await running;
            Assert.Equal(after, window.Editor.Document.Snapshot.ToString());
            Assert.Contains("plus(0, 2)", File.ReadAllText(other), StringComparison.Ordinal);
            await UndoCommandAsync(window);
            await Wait.UntilAsync(() => window.Editor.Document.Snapshot.ToString() == typed && Wait.TextOf(other) == Other);
        });
    }

    [AvaloniaFact]
    public async Task WhatChangedSinceIsNeverWrittenOver()
    {
        await WithWindowAsync(new() { ["Main.java"] = Main, ["Other.java"] = Other }, async (window, root) =>
        {
            string main = Path.Combine(root, "Main.java"), other = Path.Combine(root, "Other.java");
            string before = Other;
            Server server = new(new() { ["changeSignature"] = Subject },
                _ => Result("Change signature", [File_(main, Main, Main + "// main\n"), File_(other, before, before + "// other\n")]));
            TestLanguageSession.Install(window, root, responder: server.Answer);
            Task running = window.RunDialogRefactoringAsync("changeSignature");
            ChangeSignatureDialog dialog = await ShownAsync<ChangeSignatureDialog>(window);
            // The disk has another text than the server read.
            File.WriteAllText(other, "class Other { }\n");
            Click(dialog.NextButton);
            await Wait.UntilAsync(() => dialog.Problem.Length > 0);
            Assert.Equal("Other.java is not as the Java language server read it: it changed since. Try again.", dialog.Problem);
            Assert.True(dialog.NextButton.IsEnabled);
            File.WriteAllText(other, before);
            await PreviewAsync(dialog);
            // And once it was looked at.
            File.WriteAllText(other, before + "// someone's\n");
            await dialog.NextAsync();
            Assert.StartsWith("'Other.java' changed since the edit was previewed.", dialog.Problem, StringComparison.Ordinal);
            Assert.NotNull(dialog.Preview);
            Assert.Equal(Main, window.Editor.Document.Snapshot.ToString());
            Assert.Equal(before + "// someone's\n", File.ReadAllText(other));
            dialog.Close(false);
            await running;
        });
    }

    /// <summary>A use written since it was looked at is in a file that the change leaves alone: it is worked out again and shown, not made.</summary>
    [AvaloniaFact]
    public async Task AUseWrittenSinceItWasLookedAtIsShownBeforeAnythingIsDeleted()
    {
        await WithWindowAsync(new() { ["Main.java"] = Main, ["Other.java"] = Other }, async (window, root) =>
        {
            string main = Path.Combine(root, "Main.java"), other = Path.Combine(root, "Other.java");
            string after = Main.Replace("    int add(int a) { return a; }\n", string.Empty, StringComparison.Ordinal);
            List<object> usages = [];
            Server server = new(new() { ["safeDelete"] = """{"id":"=m","kind":"method","name":"add","qualified":"add","text":"add(int): int"}""" },
                _ => JsonSerializer.SerializeToElement(new { title = "Delete add(int): int", files = new[] { File_(main, Main, after) }, usages }));
            TestLanguageSession.Install(window, root, responder: server.Answer);
            Task running = window.RunDialogRefactoringAsync("safeDelete");
            SafeDeleteDialog dialog = await ShownAsync<SafeDeleteDialog>(window);
            Assert.Null(dialog.Preview!.AgreeBox);
            usages.Add(new { path = other, line = 2, text = "return main.add(2);", kind = "use" });
            await dialog.NextAsync();
            Assert.Equal("The code changed since, and this is what it comes to now: look at it again", dialog.Problem);
            Assert.Equal(Main, window.Editor.Document.Snapshot.ToString());
            Assert.Equal("Other.java:2", Assert.Single(dialog.Preview!.Prepared.Notes).Place);
            Assert.False(dialog.NextButton.IsEnabled);
            dialog.Preview.AgreeBox!.IsChecked = true;
            await dialog.NextAsync();
            await running;
            Assert.Equal(after, window.Editor.Document.Snapshot.ToString());
        });
    }

    /// <summary>What is on disk is not what the editor read, and no sign of it is there but the text itself.</summary>
    [AvaloniaFact]
    public async Task AFileChangedOnDiskUnderItsOpenTextIsNeitherDeletedNorWritten()
    {
        await WithWindowAsync(new() { ["Main.java"] = Main }, async (window, root) =>
        {
            string main = Path.Combine(root, "Main.java");
            const string others = "class Main { /* someone's */ }\n";
            bool deletes = true;
            Server server = new(new() { ["changeSignature"] = Subject }, _ => deletes
                ? JsonSerializer.SerializeToElement(new { title = "Delete", files = new[] { new { uri = Uri_(main), before = RefactoredFiles.HashOf(Main), deleted = true } } })
                : Result("Change signature", [File_(main, Main, Main + "// main\n")]));
            TestLanguageSession.Install(window, root, responder: server.Answer);
            Task running = window.RunDialogRefactoringAsync("changeSignature");
            ChangeSignatureDialog dialog = await ShownAsync<ChangeSignatureDialog>(window);
            foreach (bool each in (bool[])[true, false])
            {
                deletes = each;
                await PreviewAsync(dialog);
                DateTime at = File.GetLastWriteTimeUtc(main);
                File.WriteAllText(main, others);
                File.SetLastWriteTimeUtc(main, at);
                await dialog.NextAsync();
                Assert.StartsWith("'Main.java' is not on disk as it was read into the editor", dialog.Problem, StringComparison.Ordinal);
                Assert.Equal(others, File.ReadAllText(main));
                File.WriteAllText(main, Main);
                File.SetLastWriteTimeUtc(main, at);
                Click(dialog.BackButton);
            }
            dialog.Close(false);
            await running;
        });
    }

    [AvaloniaFact(Skip = "Making a link needs a right that Windows does not give everyone", SkipWhen = nameof(IsWindows))]
    public async Task ALinkIsNotMovedAsWhatItLeadsTo()
    {
        await WithWindowAsync(new() { ["a/Main.java"] = "package a;\n\nclass Main { }\n", ["kept/important.txt"] = "kept\n" }, async (window, root) =>
        {
            string link = Path.Combine(root, "a", "config.txt"), kept = Path.Combine(root, "kept", "important.txt");
            File.CreateSymbolicLink(link, kept);
            Server server = new(new() { ["move"] = """{"id":"=a","kind":"package","name":"a","text":"a","ways":[{"id":"package","text":"To another name","name":"a"}]}""" },
                _ => JsonSerializer.SerializeToElement(new { title = "Move package a to b", files = new[] { new { uri = Uri_(link), to = Uri_(Path.Combine(root, "b", "config.txt")) } } }));
            TestLanguageSession.Install(window, root, responder: server.Answer);
            Task running = window.RunDialogRefactoringAsync("move");
            MoveDialog dialog = await ShownAsync<MoveDialog>(window);
            Type(dialog.NameBox, "b");
            await dialog.NextAsync();
            Assert.Null(dialog.Preview);
            Assert.StartsWith("config.txt is a link to another place", dialog.Problem, StringComparison.Ordinal);
            Assert.Equal("kept\n", File.ReadAllText(kept));
            dialog.Close(false);
            await running;
        });
    }

    public static bool IsWindows => OperatingSystem.IsWindows();

    [AvaloniaFact]
    public async Task AFileOutsideTheFolderAndARefusalOfTheServersChangeNothing()
    {
        string outside = TestFolders.Create("wayfarer-outside-");
        try
        {
            string away = Path.Combine(outside, "Away.java");
            File.WriteAllText(away, Other);
            await WithWindowAsync(new() { ["Main.java"] = Main }, async (window, root) =>
            {
                int asked = 0;
                Server server = new(new() { ["changeSignature"] = Subject }, _ => asked++ == 0 ? Result("Change signature", [File_(away, Other, Other + "//\n")])
                    : JsonSerializer.SerializeToElement(new { refused = "The method f(int) is there already" }));
                TestLanguageSession.Install(window, root, responder: server.Answer);
                Task running = window.RunDialogRefactoringAsync("changeSignature");
                ChangeSignatureDialog dialog = await ShownAsync<ChangeSignatureDialog>(window);
                Click(dialog.NextButton);
                await Wait.UntilAsync(() => dialog.Problem.Length > 0);
                Assert.Equal("The edit changes a file outside this folder.", dialog.Problem);
                Click(dialog.NextButton);
                await Wait.UntilAsync(() => dialog.Problem == "The method f(int) is there already");
                Assert.Null(dialog.Preview);
                dialog.Close(false);
                await running;
                Assert.Equal(Other, File.ReadAllText(away));
            });
        }
        finally
        {
            TestFolders.Delete(outside);
        }
    }

    [AvaloniaFact]
    public async Task ClosingTheDialogGivesUpWhatTheServerWorksAt()
    {
        await WithWindowAsync(new() { ["Main.java"] = Main }, async (window, root) =>
        {
            Server server = new(new() { ["changeSignature"] = Subject }, _ => null);
            InMemoryLanguageTransport transport = TestLanguageSession.Install(window, root, responder: server.Answer);
            Task running = window.RunDialogRefactoringAsync("changeSignature");
            ChangeSignatureDialog dialog = await ShownAsync<ChangeSignatureDialog>(window);
            transport.Unanswered = method => method == "workspace/executeCommand";
            Click(dialog.NextButton);
            await Wait.UntilAsync(() => transport.Sent.Count(message => Says(message, JavaRefactorings.ChangeCommand)) == 1);
            Assert.False(dialog.NextButton.IsEnabled);
            dialog.Close(false);
            await running;
            await Wait.UntilAsync(() => transport.Sent.Any(message => message.TryGetProperty("method", out JsonElement method) && method.GetString() == "$/cancelRequest"));
            Assert.Null(window.RefactoringDialogShown);
        });
    }

    /// <summary>What uses it is listed, in the files the server reads and those it does not, and it is deleted only once the person says so.</summary>
    [AvaloniaFact]
    public async Task SafeDeleteListsWhatUsesItAndDeletesOverThatOnlyWhenTold()
    {
        await WithWindowAsync(new() { ["Main.java"] = Main, ["Other.java"] = Other, ["Greet.kt"] = "class Greet { fun g(m: Main) = m.add(3) }\n", ["view.fxml"] = "<Button onAction=\"#adder\"/>\n" }, async (window, root) =>
        {
            string main = Path.Combine(root, "Main.java"), other = Path.Combine(root, "Other.java");
            string after = Main.Replace("    int add(int a) { return a; }\n", string.Empty, StringComparison.Ordinal);
            Server server = new(new() { ["safeDelete"] = """{"id":"=m","kind":"method","name":"add","qualified":"add","text":"add(int): int"}""" },
                _ => JsonSerializer.SerializeToElement(new { title = "Delete add(int): int", files = new[] { File_(main, Main, after) },
                    usages = new[] { new { path = other, line = 2, text = "return main.add(2);", kind = "use" } } }));
            TestLanguageSession.Install(window, root, responder: server.Answer);
            Task running = window.RunDialogRefactoringAsync("safeDelete");
            SafeDeleteDialog dialog = await ShownAsync<SafeDeleteDialog>(window);
            RefactoringPreview preview = dialog.Preview!;
            Assert.Equal(["Other.java:2", "Greet.kt:1"], preview.Prepared.Notes.Select(note => note.Place));
            Assert.Equal("Delete it anyway, though 2 places above still name it", preview.AgreeBox!.Content is WrappingWords words ? words.Text : null);
            Assert.False(dialog.NextButton.IsEnabled);
            Assert.False(dialog.BackButton.IsVisible);
            await dialog.NextAsync();
            Assert.Equal(Main, window.Editor.Document.Snapshot.ToString());
            preview.AgreeBox.IsChecked = true;
            Assert.True(dialog.NextButton.IsEnabled);
            Click(dialog.NextButton);
            await running;
            Assert.Equal(after, window.Editor.Document.Snapshot.ToString());
        });
    }

    [AvaloniaFact]
    public async Task MoveNarrowsItsListAndTheEditorGoesWithTheFile()
    {
        await WithWindowAsync(new() { ["a/Main.java"] = "package a;\n\nclass Main { }\n", ["conf.xml"] = "<main class=\"a.Main\"/>\n" }, async (window, root) =>
        {
            string main = Path.Combine(root, "a", "Main.java"), moved = Path.Combine(root, "b", "c", "Main.java");
            const string text = "package a;\n\nclass Main { }\n", after = "package b.c;\n\nclass Main { }\n";
            Server server = new(new() { ["move"] = """
                {"id":"=M","kind":"class","name":"Main","qualified":"a.Main","text":"Main","ways":[
                  {"id":"folder","text":"To another package","targets":[{"id":"1","text":"b","kind":"package"},{"id":"2","text":"b.c","kind":"package"}]},
                  {"id":"file","text":"To a file of its own","name":"outer"}]}
                """ }, _ => JsonSerializer.SerializeToElement(new { title = "Move Main to b.c", files = new[] { new { uri = Uri_(main), to = Uri_(moved), before = RefactoredFiles.HashOf(text), text = after } } }));
            TestLanguageSession.Install(window, root, responder: server.Answer);
            Task running = window.RunDialogRefactoringAsync("move");
            MoveDialog dialog = await ShownAsync<MoveDialog>(window);
            Click(dialog.NextButton);
            Assert.Equal("Choose where to", dialog.Problem);
            dialog.WayBox.SelectedIndex = 1;
            Assert.Equal("outer", dialog.NameBox.Text);
            Type(dialog.NameBox, "");
            Assert.Equal("Type what the class calls the outer object", dialog.Problem);
            dialog.WayBox.SelectedIndex = 0;
            Type(dialog.FilterBox, "b.c");
            Assert.Equal(1, dialog.TargetList.ItemCount);
            RefactoringPreview preview = await PreviewAsync(dialog);
            Assert.Equal("2", server.Asked.Last().GetProperty("target").GetString());
            Assert.Equal("folder", server.Asked.Last().GetProperty("to").GetString());
            Assert.Equal("a/Main.java → b/c/Main.java", Assert.Single(preview.Prepared.Files).Place);
            Assert.Equal("conf.xml:1", Assert.Single(preview.Prepared.Notes).Place);
            preview.AgreeBox!.IsChecked = true;
            Click(dialog.NextButton);
            await running;
            Assert.Equal(after, File.ReadAllText(moved));
            Assert.False(Directory.Exists(Path.Combine(root, "a")));
            Assert.Equal(moved, window.SourcePath);
            await UndoCommandAsync(window);
            await Wait.UntilAsync(() => Wait.TextOf(main) == text && !File.Exists(moved));
        });
    }

    [AvaloniaFact]
    public async Task ExtractInterfaceAsksForTheMembersLeftChecked()
    {
        await WithWindowAsync(new() { ["Main.java"] = Main }, async (window, root) =>
        {
            string made = Path.Combine(root, "Adds.java");
            Server server = new(new() { ["extractInterface"] = """
                {"id":"=M","kind":"class","name":"Main","text":"Main","members":[{"id":"add","text":"add(int): int","kind":"method","chosen":true},{"id":"run","text":"run(): int","kind":"method","chosen":true}]}
                """ }, _ => JsonSerializer.SerializeToElement(new { title = "Extract interface Adds from Main", files = new[] { new { uri = Uri_(made), created = true, text = "interface Adds { }\n" } } }));
            TestLanguageSession.Install(window, root, responder: server.Answer);
            Task running = window.RunDialogRefactoringAsync("extractInterface");
            ExtractInterfaceDialog dialog = await ShownAsync<ExtractInterfaceDialog>(window);
            Assert.False(dialog.NextButton.IsEnabled);
            Type(dialog.NameBox, "Main");
            Assert.Equal("Main is the class's own name", dialog.Problem);
            Type(dialog.NameBox, "Adds");
            Click(dialog.SelectNoneButton);
            Assert.Equal("Choose at least one member", dialog.Problem);
            dialog.MemberBox(0)!.IsChecked = true;
            dialog.ReplaceBox.IsChecked = true;
            RefactoringPreview preview = await PreviewAsync(dialog);
            Assert.Equal("""["add"]""", server.Asked.Last().GetProperty("members").GetRawText());
            Assert.True(server.Asked.Last().GetProperty("replace").GetBoolean());
            Assert.Equal("New", Assert.Single(preview.Prepared.Files).Action);
            Click(dialog.NextButton);
            await running;
            Assert.Equal("interface Adds { }\n", File.ReadAllText(made));
        });
    }

    [AvaloniaFact]
    public async Task PullingUpToAnInterfaceOnlyDeclaresAndPushingDownNamesTheClasses()
    {
        await WithWindowAsync(new() { ["Main.java"] = Main, ["Uses.kt"] = "val r = Main().run()\n" }, async (window, root) =>
        {
            const string members = """
                "members":[{"id":"add","text":"add(int): int","kind":"method","chosen":false,"canBeAbstract":true},{"id":"n","text":"n: int","kind":"field","chosen":true,"canBeAbstract":false},{"id":"run","text":"run(): int","kind":"method","canBeAbstract":true}]
                """;
            string main = Path.Combine(root, "Main.java");
            Server server = new(new()
            {
                ["pullMembersUp"] = """{"id":"=M","kind":"class","name":"Main","text":"Main","types":[{"id":"B","text":"a.Base","kind":"class"},{"id":"I","text":"a.Runs","kind":"interface"}],""" + members + "}",
                ["pushMembersDown"] = """{"id":"=M","kind":"class","name":"Main","text":"Main","types":[{"id":"S","text":"a.Sub","kind":"class"}],""" + members + "}",
            }, _ => Result("Moved", [File_(main, Main, Main + "//\n")]));
            TestLanguageSession.Install(window, root, responder: server.Answer);
            Task running = window.RunDialogRefactoringAsync("pullMembersUp");
            MembersMoveDialog up = await ShownAsync<MembersMoveDialog>(window);
            Assert.True(up.Members[1].Moved.IsChecked);
            Assert.False(up.Members[1].Abstract.IsEnabled);
            up.Members[0].Moved.IsChecked = true;
            up.Members[0].Abstract.IsChecked = true;
            Assert.Null((await PreviewAsync(up)).Prepared.Agree);
            Assert.Equal("""["add"]""", server.Asked.Last().GetProperty("made").GetRawText());
            Click(up.BackButton);
            up.BaseBox.SelectedIndex = 1;
            Assert.False(up.Members[0].Abstract.IsEnabled);
            Assert.False(up.Members[0].Abstract.IsChecked);
            await PreviewAsync(up);
            Assert.Equal("I", server.Asked.Last().GetProperty("target").GetString());
            Assert.Equal("[]", server.Asked.Last().GetProperty("made").GetRawText());
            up.Close(false);
            await running;

            running = window.RunDialogRefactoringAsync("pushMembersDown");
            MembersMoveDialog down = await ShownAsync<MembersMoveDialog>(window);
            down.Members[1].Moved.IsChecked = false;
            Click(down.NextButton);
            Assert.Equal("Choose at least one member to push down", down.Problem);
            down.Members[2].Moved.IsChecked = true;
            // Kotlin calls it of the class it leaves.
            RefactoringPreview preview = await PreviewAsync(down);
            Assert.Equal("Uses.kt:1", Assert.Single(preview.Prepared.Notes).Place);
            Assert.NotNull(preview.AgreeBox);
            down.Close(false);
            await running;
        });
    }

    [AvaloniaFact]
    public async Task RefactorThisOffersThoseThatFitAndTheOthersSayWhy()
    {
        await WithWindowAsync(new() { ["Main.java"] = Main }, async (window, root) =>
        {
            Server server = new(new() { ["move"] = """{"problem":"Put the caret on the name of the class"}""" }, _ => null)
            {
                Fitting = """{"changeSignature":"","move":"Put the caret on the name of the class","safeDelete":""}""",
            };
            TestLanguageSession.Install(window, root, responder: server.Answer);
            await window.ShowRefactorThisAsync();
            List<string> titles = [.. window.RefactorThisShown!.GetLogicalDescendants().OfType<ListBox>().First().ItemsSource!.Cast<RefactorChoice>().Select(choice => choice.Title)];
            Assert.Contains("Change Signature…", titles);
            Assert.Contains("Safe Delete…", titles);
            Assert.DoesNotContain("Move…", titles);
            await window.RunDialogRefactoringAsync("move");
            Assert.Equal("Move: Put the caret on the name of the class", window.StatusText);
            Assert.Null(window.RefactoringDialogShown);
        });
    }

    [Fact]
    public void NamesAreFoundWhereTheServerDoesNotLook()
    {
        string root = TestFolders.Create("wayfarer-mentions-");
        try
        {
            void Write(string path, string text)
            {
                string full = Path.Combine(root, path);
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                File.WriteAllText(full, text);
            }
            Write("src/main/kotlin/K.kt", "val a = thing.name\nval b = thing.names\n");
            Write("src/main/java/a/build/B.kt", "x.getName()\n");
            Write("build/Out.kt", "x.getName()\n");
            Write("src/main/java/J.java", "Class.forName(\"a.Thing$Part\"); a.Thing.Part x;\n");
            Write("src/main/java/module-info.java", "module m { exports a.b; exports a.bc; }\n");
            Write("src/main/resources/META-INF/services/x.Y", "a.b.Thing\n");
            Write("src/main/resources/app.properties", "main=a.Thing.Part\nother=xa.Thing.Part\n");
            string[] Found(ChangedNames names, Dictionary<string, string>? open = null) =>
                [.. RefactoringMentions.Find(root, names, open ?? [], Cancel).Found.Select(mention => $"{Path.GetFileName(mention.Path)}:{mention.Line}").Order(StringComparer.Ordinal)];
            Assert.Equal(["B.kt:1", "K.kt:1"], Found(new([.. ChangedNames.OfMember("getName")], [])));
            Assert.Equal(["J.java:1", "app.properties:1"], Found(new([], ["a.Thing.Part"])));
            Assert.Equal(["module-info.java:1", "x.Y:1"], Found(new([], []) { Package = "a.b" }));
            Assert.Equal(["B.kt:1", "K.kt:3"], Found(new([.. ChangedNames.OfMember("getName")], []), new(PathNames.Comparer) { [Path.Combine(root, "src", "main", "kotlin", "K.kt")] = "\n\nit.name\n" }));
        }
        finally
        {
            TestFolders.Delete(root);
        }
    }

    // ---- The rig -----------------------------------------------------------------------------------

    private const string Subject = """
        {"id":"=m","kind":"method","name":"add","qualified":"add","text":"add(int): int","returnType":"int","visibility":"package-private","visibilities":["public","package-private"],
         "parameters":[{"from":0,"type":"int","name":"a"}]}
        """;

    /// <summary>Answers the extension's commands: what each refactoring is of, and what a change comes to.</summary>
    private sealed class Server(Dictionary<string, string> subjects, Func<JsonElement, JsonElement?> change)
    {
        public List<JsonElement> Asked { get; } = [];

        public string? Fitting { get; init; }

        public Task<JsonElement?> Answer(string method, JsonElement request, CancellationToken cancel)
        {
            if (method != "workspace/executeCommand") return Task.FromResult<JsonElement?>(null);
            JsonElement asked = request.GetProperty("params").GetProperty("arguments")[0];
            switch (request.GetProperty("params").GetProperty("command").GetString())
            {
                case JavaRefactorings.DescribeCommand:
                    return Task.FromResult<JsonElement?>(TestLanguageSession.Json(subjects[asked.GetProperty("kind").GetString()!]));
                case JavaRefactorings.ChangeCommand:
                    Asked.Add(asked.Clone());
                    return Task.FromResult(change(asked));
                default:
                    return Task.FromResult<JsonElement?>(Fitting is null ? null : TestLanguageSession.Json(Fitting));
            }
        }
    }

    private static bool Says(JsonElement message, string command) => message.TryGetProperty("params", out JsonElement given) && given.ValueKind == JsonValueKind.Object
        && given.TryGetProperty("command", out JsonElement named) && named.GetString() == command;

    private static string Uri_(string path) => new Uri(path).AbsoluteUri;

    private static object File_(string path, string before, string after) => new { uri = Uri_(path), before = RefactoredFiles.HashOf(before), text = after };

    private static JsonElement Result(string title, object[] files) => JsonSerializer.SerializeToElement(new { title, files });

    /// <summary>Types in a box, which is heard once what is waiting has run.</summary>
    private static void Type(TextBox box, string text)
    {
        box.Text = text;
        Dispatcher.UIThread.RunJobs();
    }

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static async Task<T> ShownAsync<T>(EditorWindow window) where T : RefactoringDialog
    {
        await Wait.UntilAsync(() => window.RefactoringDialogShown is T { IsVisible: true }, typeof(T).Name, () => window.StatusText ?? string.Empty);
        return (T)window.RefactoringDialogShown!;
    }

    private static async Task<RefactoringPreview> PreviewAsync(RefactoringDialog dialog)
    {
        await dialog.NextAsync();
        Assert.True(dialog.Preview is not null, dialog.Problem);
        return dialog.Preview!;
    }

    private static async Task UndoCommandAsync(EditorWindow window)
    {
        window.Editor.Focus();
        Assert.True(window.UndoThere(redo: false), window.StatusText);
        await Wait.UntilAsync(() => window.Asking is not null);
        Click(window.Asking!.GetLogicalDescendants().OfType<Button>().First(button => Equals(button.Content, "Undo")));
    }

    /// <summary>A window over a folder of the files, the first open, its caret on <c>add</c> where it has one.</summary>
    private static async Task WithWindowAsync(Dictionary<string, string> files, Func<EditorWindow, string, Task> body)
    {
        string root = TestFolders.Create("wayfarer-refactoring-dialog-");
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.Width = 1000;
        window.Height = 700;
        window.Show();
        try
        {
            foreach ((string path, string text) in files)
            {
                string full = Path.Combine(root, path);
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                File.WriteAllText(full, text);
            }
            window.OpenSource(Path.Combine(root, files.Keys.First()));
            Dispatcher.UIThread.RunJobs();
            int at = window.Editor.Document.Snapshot.ToString().IndexOf("add", StringComparison.Ordinal);
            window.Editor.Select(new TextRange(Math.Max(0, at), 0));
            await body(window, root);
        }
        finally
        {
            window.Close();
            TestFolders.Delete(root);
        }
    }
}
