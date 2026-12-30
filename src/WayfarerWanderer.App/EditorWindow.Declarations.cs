// From Passenger 8a1df7e4 src/Passenger.App/CSharp/LinkAssist.cs and MainWindow.Links.cs (WrittenLink), MIT
// (notices/Passenger/LICENSE): Go to Declaration asks the Java or Kotlin server, as upstream's code assist asks its C# one,
// and follows an address written there where the server declares nothing; its hover card and the consoles' links are cut.
using System.Text.Json;
using Passenger.Core;
using Passenger.Editor;
using Passenger.Text;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Database;
using WayfarerWanderer.App.Shell.Navigation;
using WayfarerWanderer.App.Shell.Vcs;
using WayfarerWanderer.App.Shell.Workspace;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App;

/// <summary>A web address written in a file's comment or string, which Go to Declaration opens in the browser.</summary>
public sealed record WebLink(Uri Address);

/// <summary>A file address written in a file's comment or string on this machine: its file opened, its folder shown.</summary>
public sealed record WrittenFileLink(string Path);

/// <summary>Go to Declaration (F12, Ctrl+click, Cmd+click on the Mac): where the Java or Kotlin server says what the caret is
/// on is declared, else, where it declares nothing, an address written in a comment or string at the caret followed (a web
/// address in the browser, a file's opened). While the click's keys are held over a name the server declares, or an
/// address, it is underlined and the pointer takes the hand (<see cref="CodeEditor.ClickReach"/>).</summary>
public sealed partial class EditorWindow
{
    private readonly List<Uri> browsed = [];

    /// <summary>Every address the window opened in the person's browser, in order, kept since the headless platform's
    /// launcher opens nothing.</summary>
    public IReadOnlyList<Uri> Browsed => browsed;

    /// <summary>What an address written in a file's comment or string opens (<see cref="DocumentDecorations.Addresses"/>):
    /// a web address in the browser, a file address on this machine its file or folder once followed, so drawing it asks
    /// nothing of the disk (<see cref="FoundPaths.OfFileAddress"/>); null for any other, which stays text.</summary>
    public static readonly Func<string, object?> WrittenLink = address => WebAddresses.Parse(address) is not { } uri ? null
        : uri.IsFile ? (FoundPaths.OfFileAddress(uri) is { } path ? new WrittenFileLink(path) : null)
        : new WebLink(uri);

    private void AddDeclarations()
    {
        Actions.Registry.Add(new IdeAction(AppActions.GoToDeclaration, "Go to Declaration", NavigateGroup, _ => IdeErrors.Observe(GoToDeclarationAsync()))
        {
            WhyNot = _ => SourcePath is null || !Editor.IsVisible ? "No file is open" : null,
            Words = ["Go to Definition", "Declaration", "Definition"],
        });
        // A mouse gesture's action (Ctrl+click's), which the editor hands the window with its caret where it was clicked.
        splits.ForEachEditor(editor =>
        {
            editor.ActionRequested += (_, action) => Actions.TryExecute(action);
            editor.ClickReach = (action, offset, cancel) =>
                editor == Editor && action == AppActions.GoToDeclaration ? ReachAsync(offset, cancel) : Task.FromResult<TextRange?>(null);
        });
    }

    /// <summary>Go to Declaration at the caret: the server's declaration, else the address there followed, else the status
    /// line says there is nothing to go to.</summary>
    private async Task GoToDeclarationAsync()
    {
        if (SourcePath is not { } path)
        {
            return;
        }
        CodeEditor editor = Editor;
        TextDocument text = editor.Document;
        int offset = editor.Selections.Primary.Caret;
        if (IsFxml(path) && FxmlReferenceAt(path, text.Snapshot.ToString(), offset) is { } reference)
        {
            // A view's fx:controller, fx:id or #handler: the controller's class, field or method.
            if (reference.Target is { } target)
            {
                NavigateTo(target.Path, target.At);
            }
            else
            {
                StatusText = reference.Why;
            }
            return;
        }
        if (IsForm(path) && FormReferenceAt(path, text.Snapshot.ToString(), offset) is { } bound)
        {
            // A form's bind-to-class or binding: the bound class, or its field.
            if (bound.Target is { } target)
            {
                NavigateTo(target.Path, target.At);
            }
            else
            {
                StatusText = bound.Why;
            }
            return;
        }
        TextSnapshot asked = text.Snapshot;
        if (ShownFile is { } sql && SqlSource(sql) is { } source)
        {
            // A console's or definition's table, view or routine: its definition, as its database gives it.
            SqlChecks.ObjectName? named = await SqlObjectAtAsync(asked, offset, source, semanticLifetime.Token);
            if (ShownFile != sql || !Shows(editor, text) || !ReferenceEquals(text.Snapshot, asked) || Editor.Selections.Primary.Caret != offset
                || SqlSource(sql)?.OpensAs(source) != true)
            {
                return;
            }
            if (named is not null)
            {
                await ShowSqlDefinitionAsync(sql, source, named, asked);
            }
            else if (Editor.LinkOn(offset) is { } address)
            {
                FollowLink(address.Target);
            }
            else
            {
                StatusText = "No table, view or routine is named at the caret";
            }
            return;
        }
        if (AssistFor(path) is { } assist && await assist.DeclaredAsync(path, asked, offset, semanticLifetime.Token) is { } files)
        {
            // Dropped where the person moved on meanwhile: another file, an edit, or the caret moved.
            if (SourcePath == path && Shows(editor, text) && ReferenceEquals(text.Snapshot, asked)
                && Editor.Selections.Primary.Caret == offset)
            {
                GoToDeclaredFiles(path, asked.ToString(), offset, files);
            }
            return;
        }
        (bool answered, (string Path, TextPosition At)? found) = await AnsweredAsync(DeclarationAsync(path, Editor.CaretPosition, startServer: true, semanticLifetime.Token),
            () => SourcePath == path && Shows(editor, text) && Editor.Selections.Primary.Caret == offset);
        if (!answered || SourcePath != path || !Shows(editor, text) || Editor.Selections.Primary.Caret != offset)
        {
            // The person moved on while the server answered.
            return;
        }
        if (found is { } declared)
        {
            NavigateTo(declared.Path, declared.At);
        }
        else if (Editor.LinkOn(offset) is { } link)
        {
            FollowLink(link.Target);
        }
        else
        {
            StatusText = Language(path) is null ? $"Nothing to go to: {Path.GetFileName(path)} has no declarations Wayfarer can find"
                : SemanticAvailable() ? "No declaration found at the caret"
                : "Declarations are found once the folder is trusted and its project read";
        }
    }

    /// <summary>The files a file's own help declares at the caret (an .editorconfig section's glob): one opened, several
    /// listed in the Find window, none said.</summary>
    private void GoToDeclaredFiles(string path, string text, int offset, AssistDeclared declared)
    {
        IReadOnlyList<string> files = declared.Files;
        string glob = $"[{EditorConfigAssist.GlobAt(text, offset)}]";
        string partial = declared.Partial is { } note ? $" ({note})" : "";
        if (files.Count == 0)
        {
            StatusText = $"{glob} matches no file under {Path.GetFileName(Path.GetDirectoryName(path))}{partial}";
            return;
        }
        if (files.Count == 1)
        {
            NavigateTo(files[0], new TextPosition(0, 0));
            if (declared.Partial is not null)
            {
                StatusText = $"{glob} matches 1 file{partial}";
            }
            return;
        }
        string folder = Path.GetDirectoryName(path)!;
        FindTool.ShowUsages($"files {glob} matches", [.. files.Select(f => new SearchMatch(f, 0, 0, 0, Path.GetRelativePath(folder, f).Replace('\\', '/')))], Session?.Root);
        ToolDock.Show(ToolWindowIds.Find);
        StatusText = $"{glob} matches {Plural.Of(files.Count, "file")}{partial}";
    }

    /// <summary>The longest SQL text read as the pointer moves over it with Ctrl held; the key follows a name in any.</summary>
    private const int LongestSqlPointedAt = 500_000;

    /// <summary>What Ctrl+click reaches at an offset: an address there, else the name there where a running server declares
    /// it; null for neither. Starts no server.</summary>
    private async Task<TextRange?> ReachAsync(int offset, CancellationToken cancel)
    {
        if (Editor.LinkOn(offset) is { } link)
        {
            return link.Range;
        }
        if (SourcePath is { } view && IsFxml(view))
        {
            return FxmlReferenceAt(view, Editor.Document.Snapshot.ToString(), offset) is { Target: not null } reference ? reference.Range : null;
        }
        if (SourcePath is { } form && IsForm(form))
        {
            return FormReferenceAt(form, Editor.Document.Snapshot.ToString(), offset) is { Target: not null } bound ? bound.Range : null;
        }
        if (ShownFile is { } sql && SqlSource(sql) is { } source)
        {
            // Read from the text alone: pointing at a name never connects. A dump's text is not read again at each move.
            return Editor.Document.Snapshot.Length <= LongestSqlPointedAt && Editor.TokenAt(offset) is { } word && await SqlObjectAtAsync(Editor.Document.Snapshot, offset, source, cancel) is not null ? word : null;
        }
        if (SourcePath is not { } path || Editor.TokenAt(offset) is not { } token)
        {
            return null;
        }
        TextPosition at = Editor.Document.Snapshot.GetPosition(offset);
        return await DeclarationAsync(path, at, startServer: false, cancel) is not null ? token : null;
    }

    /// <summary>Where the server of a file's language says what is at a place of it is declared, in a file on disk (a
    /// library's class written to one, a Kotlin declaration Java uses in its own); null where it declares nothing, or no
    /// server can answer: one started for the ask only where <paramref name="startServer"/>.</summary>
    private async Task<(string Path, TextPosition At)?> DeclarationAsync(string path, TextPosition at, bool startServer, CancellationToken cancel)
    {
        if (Language(path) is null || (startServer ? !SemanticAvailable() : RunningServerFor(path) is null))
        {
            return null;
        }
        try
        {
            return await LanguageSession.DeclarationAsync(path, at.Line, at.Column, cancel,
                address => UiThread.InvokeAsync(() => KotlinSourceAsync(path, at, address, cancel))) is { } declared
                ? (declared.Path, new TextPosition(declared.Line, declared.Column)) : null;
        }
        // One asked for by hovering shows no link and is asked again as the pointer moves.
        catch (KotlinAnswerNotCurrentException) when (startServer) { throw; }
        catch (Exception error) when (error is IOException or InvalidOperationException or JsonException or KeyNotFoundException)
        {
            return null;
        }
    }

    /// <summary>The Kotlin declaration the class at <paramref name="address"/> was compiled from, where it is the project's
    /// (<see cref="KotlinDeclarationAsync"/>); null for any other, or where which declaration it is stays in doubt.</summary>
    private async Task<(string Path, int Line, int Column)?> KotlinSourceAsync(string path, TextPosition at, string address, CancellationToken cancel)
    {
        if (KotlinClassOf(address) is not { } compiled || !HasLanguageClasses
            || RunningServerFor(path) is not { } server)
        {
            return null;
        }
        string card = JvmInlayHints.Hover(await server.RequestAsync("textDocument/hover", new { textDocument = DocumentId(path), position = Point(at) }, cancel));
        try
        {
            return await KotlinDeclarationAsync(path, compiled, card, cancel) is { } kotlin ? (kotlin.Path, kotlin.At.Line, kotlin.At.Column) : null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>The first non-file URI declaration target (such as JDT LS's <c>jdt://</c> for JDK and library classes).</summary>
    public static (string Uri, TextPosition At)? FirstVirtualDeclaration(JsonElement answer) =>
        JvmLanguageSession.FirstVirtualDeclaration(answer) is { } virtualTarget
            ? (virtualTarget.Uri, new TextPosition(virtualTarget.Line, virtualTarget.Column)) : null;

    /// <summary>The folder JDK and library classes Go to Declaration reaches are written to, read-only, one folder each: the
    /// state's own in the user's temporary folder (<see cref="UserTemporary.Of"/>), made the user's alone before anything is
    /// written there (<see cref="OwnJdtSources"/>).</summary>
    public static string JdtSources => UserTemporary.Of(Shell.State.StateStore.DefaultRoot, "jdt-sources");

    /// <summary><see cref="JdtSources"/> made the user's alone and canonical, or an <see cref="IOException"/> where it is a
    /// link or another user's (a shared /tmp), whose files are never written nor read as a class's source.</summary>
    public static string OwnJdtSources() => PathNames.Canonical(UserTemporary.Own(JdtSources));

    /// <summary>The first place a definition answer names in a file on disk: a Location, a list of them, or LocationLinks.</summary>
    public static (string Path, TextPosition At)? FirstDeclaration(JsonElement answer) =>
        JvmLanguageSession.FirstDeclaration(answer) is { } declared
            ? (declared.Path, new TextPosition(declared.Line, declared.Column)) : null;

    /// <summary>Opens what a link written in a file names: a web address in the browser, a file in the editor, a folder in
    /// the file manager; one gone is said in the status line.</summary>
    private void FollowLink(object target)
    {
        switch (target)
        {
            case WebLink web:
                browsed.Add(web.Address);
                IdeErrors.Observe(Launcher.LaunchUriAsync(web.Address));
                StatusText = $"Opened {web.Address.AbsoluteUri} in the browser";
                break;
            case WrittenFileLink { Path: var file } when File.Exists(file):
                GoToFile(file, null);
                break;
            case WrittenFileLink { Path: var folder } when Directory.Exists(folder):
                FileManager.Show(this, folder);
                break;
            case WrittenFileLink { Path: var gone }:
                StatusText = $"{gone} is not there";
                break;
        }
    }
}
