using System.Text.Json;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Passenger.Core;
using Passenger.Text;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.Jvm;
using FileLink = WayfarerWanderer.App.Shell.ToolWindows.FileLink;
using FolderLink = WayfarerWanderer.App.Shell.ToolWindows.FolderLink;
using LibraryLink = WayfarerWanderer.App.Shell.ToolWindows.LibraryLink;
using LinkTarget = WayfarerWanderer.App.Shell.ToolWindows.LinkTarget;
using ProgramFileLink = WayfarerWanderer.App.Shell.ToolWindows.ProgramFileLink;
using ConsoleWebLink = WayfarerWanderer.App.Shell.ToolWindows.WebLink;
using TerminalPanel = WayfarerWanderer.App.Shell.Terminal.TerminalPanel;

namespace WayfarerWanderer.App;

/// <summary>Links in the Run and Debug consoles and in the Terminal: each console's <see cref="Shell.ToolWindows.ConsoleLinks"/>
/// finder is attached to its view as the window makes it, a frame's class no source root holds is asked of a running
/// language server, and a click on a link opens what it names through the one handler here (the Tests window's failure
/// detail will ask the same of it). The <c>TerminalView</c> itself decides the click: Ctrl+click (Cmd+click on the Mac)
/// on any link, header or hidden, and a plain click on a link that is not hidden (a stack frame, a compiler message, a
/// web address); no setting of Wayfarer's changes that.</summary>
public sealed partial class EditorWindow
{
    private readonly List<WayfarerWanderer.App.Shell.ToolWindows.ConsoleLinks> consoleLinksAttached = [];

    private readonly List<string> shownInFileManager = [];

    /// <summary>For tests: when set, a background <see cref="ProgramFileLink"/> probe signals it has begun
    /// (<see cref="ProgramFileLinkProbeEnteredForTests"/>) and waits on this gate before asking the disk, so
    /// a test can close or switch the workspace while the probe is outstanding.</summary>
    internal ManualResetEventSlim? ProgramFileLinkProbeGateForTests;

    /// <summary>For tests: signalled by a background <see cref="ProgramFileLink"/> probe that began.</summary>
    internal ManualResetEventSlim? ProgramFileLinkProbeEnteredForTests;

    /// <summary>Every folder or file's folder the window showed in the person's file manager for a console or terminal
    /// link, in order, kept since the headless platform opens none.</summary>
    public IReadOnlyList<string> ShownInFileManager => shownInFileManager;

    /// <summary>The links finders attached to the Run console, the Debug console and the Terminal, as they were made.</summary>
    internal IReadOnlyList<WayfarerWanderer.App.Shell.ToolWindows.ConsoleLinks> AttachedConsoleLinks => consoleLinksAttached;

    /// <summary>Makes a links finder for a console or the terminal: frames are found under the open folder's source
    /// roots (the snapshot's modules once it is read, the customary layouts before), relative paths under the folders
    /// <see cref="ConsoleFolders"/> names, and a class neither holds is resolved through <see cref="ResolveConsoleClassAsync"/>.</summary>
    private WayfarerWanderer.App.Shell.ToolWindows.ConsoleLinks MakeConsoleLinks(bool filePaths, TerminalPanel? panel = null)
    {
        WayfarerWanderer.App.Shell.ToolWindows.ConsoleLinks links = new()
        {
            FilePaths = filePaths,
            Remote = () => panel?.ActiveTab?.Elsewhere == true,
            SourceRoots = ConsoleSourceRoots,
            Folders = () => panel?.ActiveTab?.Elsewhere == true ? [] : ConsoleFolders(panel),
            TrustedFolders = WorkspaceFolders,
            ResolveClass = (name, file, cancel) => ResolveConsoleClassAsync(name, file, cancel),
        };
        consoleLinksAttached.Add(links);
        return links;
    }

    /// <summary>Attaches a links finder to a Run or Debug console and routes its clicks to <see cref="OpenConsoleLink"/>.</summary>
    private void AttachConsoleLinks(ProgramConsole console)
    {
        console.AttachLinks(MakeConsoleLinks(filePaths: false));
        console.View.LinkClicked += (_, target) => OpenConsoleLink(target);
    }

    /// <summary>Attaches a links finder (paths included) to the Terminal and routes its clicks to <see cref="OpenConsoleLink"/>.</summary>
    private void AttachTerminalLinks(TerminalPanel panel)
    {
        panel.AttachLinks(MakeConsoleLinks(filePaths: true, panel));
        panel.View.LinkClicked += (_, target) => OpenConsoleLink(target);
    }

    /// <summary>Forgets every attached links finder's answers, for a folder opened or switched or its model read
    /// again: source roots and folders are read afresh the next time a line is drawn.</summary>
    internal void ForgetConsoleLinks()
    {
        foreach (WayfarerWanderer.App.Shell.ToolWindows.ConsoleLinks links in consoleLinksAttached)
        {
            links.Forget();
        }
    }

    /// <summary>The snapshot's module source roots; before a model is read, the customary Maven and Gradle layouts
    /// under the open folder, so a frame in terminal output links while the import is still running.</summary>
    private IReadOnlyList<string> ConsoleSourceRoots()
    {
        if (Session?.Snapshot is { } snapshot)
        {
            return [.. snapshot.Modules.SelectMany(m => m.SourceRoots).Select(r => r.Path)
                .Where(p => !string.IsNullOrEmpty(p)).Distinct(PathNames.Comparer)];
        }
        if (Session?.Root is not { } root)
        {
            return [];
        }
        return
        [
            Path.Combine(root, "src", "main", "java"),
            Path.Combine(root, "src", "main", "kotlin"),
            Path.Combine(root, "src", "test", "java"),
            Path.Combine(root, "src", "test", "kotlin"),
        ];
    }

    /// <summary>Trusted workspace folders (the open folder and its module roots), excluding output-derived
    /// terminal directories such as OSC 7.</summary>
    private IReadOnlyList<string> WorkspaceFolders()
    {
        List<string> folders = [];
        void Add(string? folder)
        {
            if (!string.IsNullOrEmpty(folder) && !folders.Contains(folder, PathNames.Comparer))
            {
                folders.Add(folder);
            }
        }
        Add(Session?.Root);
        if (Session?.Snapshot is { } snapshot)
        {
            Add(snapshot.Root);
            foreach (JvmModule module in snapshot.Modules)
            {
                Add(module.Root);
            }
        }
        return folders;
    }

    /// <summary>Where a relative path is looked for, in order: the Terminal's active folder first (the folder
    /// its shell reported by OSC 7, else the tab's starting folder), then the open folder and each module's
    /// folder. Null and empty folders are skipped, each once.</summary>
    private IReadOnlyList<string> ConsoleFolders(TerminalPanel? panel)
    {
        List<string> folders = [];
        void Add(string? folder)
        {
            if (!string.IsNullOrEmpty(folder) && !folders.Contains(folder, PathNames.Comparer))
            {
                folders.Add(folder);
            }
        }
        Add(panel?.ActiveFolder);
        foreach (string folder in WorkspaceFolders())
        {
            Add(folder);
        }
        return folders;
    }

    /// <summary>Where a class no source root holds lives, asked of the language servers running now (none is started
    /// for the ask): <c>workspace/symbol</c> on the class's simple name, matched against the qualified name, a file
    /// answer as a file link and a <c>jdt://</c> (or other library) answer as a library link whose line the frame
    /// replaces. Bounded to three seconds over all, so a dead or absent server leaves the frame plain text rather
    /// than stalling the lines that wait on it.</summary>
    /// <summary>Captures, on the UI thread, the language clients running now and the current semantic
    /// lifetime's token: the session, its client map and the lifetime are UI-thread state the window can
    /// replace or dispose, so background resolution works only from this snapshot and its token.</summary>
    private (List<JvmLanguageClient> Clients, JvmLanguageClient? Java, CancellationToken Lifetime) CaptureConsoleClients()
    {
        List<JvmLanguageClient> clients = [];
        JvmLanguageClient? java = null;
        foreach (string language in new[] { "java", "kotlin" })
        {
            JvmLanguageClient? client = LanguageSession.Running(language);
            if (client is { HasExited: false })
            {
                if (language == "java")
                {
                    java = client;
                }
                if (!clients.Contains(client))
                {
                    clients.Add(client);
                }
            }
        }
        return (clients, java, semanticLifetime.Token);
    }

    /// <summary><see cref="CaptureConsoleClients"/> from any thread: taken on the UI thread itself where the
    /// caller already is there, else crossed to it and awaited.</summary>
    private async Task<(List<JvmLanguageClient> Clients, JvmLanguageClient? Java, CancellationToken Lifetime)>
        CaptureConsoleClientsAsync() =>
        Dispatcher.UIThread.CheckAccess()
            ? CaptureConsoleClients()
            : await UiThread.InvokeAsync(CaptureConsoleClients).ConfigureAwait(false);

    /// <summary>A linked token over <paramref name="cancel"/>, a three-second limit and a captured lifetime
    /// token; null where that lifetime has already been disposed out from under the capture, which the
    /// caller reads as cancelled.</summary>
    private static (CancellationTokenSource Limit, CancellationTokenSource Linked)? LinkedLimit(
        CancellationToken cancel, CancellationToken lifetime)
    {
        CancellationTokenSource limit = new(TimeSpan.FromSeconds(3));
        try
        {
            return (limit, CancellationTokenSource.CreateLinkedTokenSource(cancel, limit.Token, lifetime));
        }
        catch (ObjectDisposedException)
        {
            limit.Dispose();
            return null;
        }
    }

    /// <summary>The source of a class a console names, as the running servers know it; null where none does. One a person <paramref name="isAsked"/> for throws instead where the Kotlin
    /// server has no answer yet.</summary>
    private async Task<LinkTarget?> ResolveConsoleClassAsync(string className, string file, CancellationToken cancel, bool isAsked = false)
    {
        (List<JvmLanguageClient> clients, _, CancellationToken lifetime) = await CaptureConsoleClientsAsync();
        if (clients.Count == 0 || lifetime.IsCancellationRequested || cancel.IsCancellationRequested)
        {
            return null;
        }
        string simple = SimpleNameOf(className);
        List<string> queries = [];
        void AddQuery(string query)
        {
            if (query.Length > 0 && !queries.Contains(query, StringComparer.Ordinal))
            {
                queries.Add(query);
            }
        }
        AddQuery(simple);
        // An inner class's outer queries too: workspace/symbol for Outer$Inner (or A$B$C) often answers
        // nothing, where Outer (then A$B, A) is found, and the finder puts the frame's line in the outer's file.
        string[] parts = simple.Split('$');
        for (int partsCount = parts.Length - 1; partsCount >= 1; partsCount--)
        {
            AddQuery(string.Join('$', parts[..partsCount]));
        }
        AddQuery(WithoutKotlinFacade(simple));
        AddQuery(WithoutKotlinFacade(parts[0]));
        if (LinkedLimit(cancel, lifetime) is not { } both)
        {
            return null;
        }
        using CancellationTokenSource limit = both.Limit;
        using CancellationTokenSource linked = both.Linked;
        LibraryLink? library = null;
        KotlinAnswerNotCurrentException? notYet = null;
        foreach (string query in queries)
        {
            foreach (JvmLanguageClient client in clients)
            {
                JsonElement answer;
                try
                {
                    answer = await client.RequestAsync("workspace/symbol", new { query }, linked.Token)
                        .WaitAsync(linked.Token).ConfigureAwait(false);
                }
                catch (Exception error) when (error is OperationCanceledException or TimeoutException
                    or IOException or InvalidOperationException or JsonException or ObjectDisposedException)
                {
                    if (linked.IsCancellationRequested)
                    {
                        return library;
                    }
                    notYet ??= error as KotlinAnswerNotCurrentException;
                    continue;
                }
                LinkTarget? found = ConsoleClassTarget(answer, className, file);
                if (found is FileLink)
                {
                    return found;
                }
                library ??= found as LibraryLink;
            }
            if (library is not null)
            {
                return library;
            }
        }
        return isAsked && notYet is not null ? throw notYet : library;
    }

    /// <summary>A <c>workspace/symbol</c> answer's place for <paramref name="className"/>: a file on disk as a
    /// <see cref="FileLink"/> at the origin (the frame's line is put in by the finder), a <c>jdt://</c> or other
    /// library address as a <see cref="LibraryLink"/>, or null where no symbol names that class. An inner class
    /// (<c>Outer$Inner</c>) matches its container's member, and a Kotlin facade (<c>GreetingKt</c>) the name without
    /// its <c>Kt</c> in the same package.</summary>
    internal static LinkTarget? ConsoleClassTarget(JsonElement answer, string className, string file)
    {
        if (answer.ValueKind != JsonValueKind.Array)
        {
            return null;
        }
        FileLink? bestFile = null;
        int bestFileScore = 0;
        LibraryLink? library = null;
        int libraryScore = 0;
        foreach (JsonElement symbol in answer.EnumerateArray())
        {
            if (!symbol.TryGetProperty("name", out JsonElement nameElement) || nameElement.ValueKind != JsonValueKind.String
                || !symbol.TryGetProperty("location", out JsonElement location)
                || !location.TryGetProperty("uri", out JsonElement uriElement) || uriElement.ValueKind != JsonValueKind.String
                || !Uri.TryCreate(uriElement.GetString(), UriKind.Absolute, out Uri? uri))
            {
                continue;
            }
            string name = nameElement.GetString() ?? "";
            string? container = symbol.TryGetProperty("containerName", out JsonElement held) && held.ValueKind == JsonValueKind.String
                ? held.GetString() : null;
            int score = ClassMatchScore(name, container, uri, className, file);
            if (score == 0)
            {
                continue;
            }
            if (uri.IsFile)
            {
                // A file address a share's, device's or automounted path names is not a target at all:
                // <see cref="FoundPaths.OfFileAddress"/> refuses it, and it is not reconstructed here.
                if (FoundPaths.OfFileAddress(uri) is { } path && score > bestFileScore)
                {
                    bestFile = new FileLink(path, default);
                    bestFileScore = score;
                }
            }
            else if (score > libraryScore)
            {
                library = new LibraryLink(className, file, 0, uri.AbsoluteUri);
                libraryScore = score;
            }
        }
        // An exact qualified match beats a looser one in either kind; a file beats a library at the same score.
        if (bestFile is not null && (library is null || bestFileScore >= libraryScore))
        {
            return bestFile;
        }
        return library ?? (LinkTarget?)bestFile;
    }

    /// <summary>How well a symbol named <paramref name="name"/> in <paramref name="container"/> at
    /// <paramref name="uri"/> is the class <paramref name="className"/> (its frame's file
    /// <paramref name="file"/>): 3 for an exact qualified match, 2 for its outer class or a same-package
    /// name match (an inner class's outer symbol, a Kotlin facade without its <c>Kt</c>), 1 for a matching
    /// file name with no conflicting container, 0 for no match — a container naming a different package
    /// than the class's own (where it is neither that package nor an enclosing class of it) conflicts and
    /// never matches, filename or no.</summary>
    private static int ClassMatchScore(string name, string? container, Uri uri, string className, string file)
    {
        static string Plain(string value) => value.Replace('$', '.');
        int dot = className.LastIndexOf('.');
        string packageName = dot > 0 ? className[..dot] : "";
        string simple = SimpleNameOf(className);
        string outer = simple.Split('$')[0];
        string withoutFacade = WithoutKotlinFacade(outer);
        string qualified = string.IsNullOrEmpty(container) ? name : container + "." + name;
        string plainClass = Plain(className);
        string plainOuterQualified = Plain(packageName.Length == 0 ? outer : packageName + "." + outer);
        if (Plain(qualified) == plainClass)
        {
            return 3;
        }
        if (Plain(qualified) == plainOuterQualified)
        {
            return 2;
        }
        string plainContainer = Plain(container ?? "");
        string plainPackage = Plain(packageName);
        bool containerKnown = plainContainer.Length > 0;
        bool containerIsEnclosingClass = plainContainer.Length > plainPackage.Length
            && (plainPackage.Length == 0 || plainContainer.StartsWith(plainPackage + ".", StringComparison.Ordinal))
            && plainClass.StartsWith(plainContainer + ".", StringComparison.Ordinal);
        bool containerIsPackageOrEnclosing = !containerKnown
            || plainContainer == plainPackage
            || containerIsEnclosingClass;
        if (containerKnown && !containerIsPackageOrEnclosing)
        {
            return 0;
        }
        bool inPackage = plainContainer == Plain(packageName)
            || (!containerKnown && packageName.Length == 0);
        bool nameMatches = Plain(name) == Plain(simple) || Plain(name) == Plain(outer)
            || Plain(name) == Plain(withoutFacade) || Plain(name) == Plain(WithoutKotlinFacade(simple));
        if (inPackage && nameMatches)
        {
            return 2;
        }
        string? placed = uri.IsFile ? Path.GetFileName(FoundPaths.OfFileAddress(uri) ?? uri.LocalPath) : null;
        return placed is not null && string.Equals(placed, file, StringComparison.OrdinalIgnoreCase) && nameMatches
            ? 1
            : 0;
    }

    /// <summary>A qualified class name's last segment.</summary>
    private static string SimpleNameOf(string className)
    {
        int dot = className.LastIndexOf('.');
        return dot >= 0 && dot < className.Length - 1 ? className[(dot + 1)..] : className;
    }

    /// <summary>A Kotlin file facade's class name without its <c>Kt</c> (<c>GreetingKt</c> to <c>Greeting</c>).</summary>
    private static string WithoutKotlinFacade(string simple) =>
        simple.Length > 2 && simple.EndsWith("Kt", StringComparison.Ordinal) ? simple[..^2] : simple;

    /// <summary>Opens what a console or terminal link names, the one handler every such view's clicks come to: a file
    /// in the editor at its line, a library class as library source, a folder in the file manager, an address in the
    /// browser, and a program's own path its file or folder as the disk has it. Reused by the Tests window's failure
    /// detail, which links the same way.</summary>
    internal void OpenConsoleLink(object target)
    {
        switch (target)
        {
            case FileLink file:
                NavigateTo(file.Path, file.Position);
                break;
            case LibraryLink library:
                IdeErrors.Observe(OpenLibraryLinkAsync(library));
                break;
            case FolderLink folder:
                ShowInFileManager(folder.Path);
                break;
            case ConsoleWebLink web:
                Browse(web.Address);
                break;
            case WebLink web:
                FollowLink(web);
                break;
            case ProgramFileLink program:
                IdeErrors.Observe(OpenProgramFileLinkAsync(program.Path));
                break;
            case WrittenFileLink:
                FollowLink(target);
                break;
        }
    }

    /// <summary>Opens an address in the person's browser, through the system's launcher as every link the IDE opens
    /// is: the address is kept in <see cref="Browsed"/> whether or not a platform with no launcher (the headless one
    /// tests use) opens anything.</summary>
    internal void Browse(Uri address)
    {
        browsed.Add(address);
        IdeErrors.Observe(Launcher.LaunchUriAsync(address));
        StatusText = $"Opened {address.AbsoluteUri} in the browser";
    }

    /// <summary>Shows a folder (or a file's folder) in the person's file manager, the one way the IDE opens it; the
    /// path is kept in <see cref="ShownInFileManager"/> whether or not a platform with no launcher opens anything.</summary>
    internal void ShowInFileManager(string path)
    {
        shownInFileManager.Add(path);
        FileManager.Show(this, path);
    }

    /// <summary>Opens a class in the JDK or a dependency jar as library source, as Go to Declaration does: a
    /// <c>jdt://</c> address is read out by the running Java server (<c>java/classFileContents</c>) into a read-only
    /// file and opened there at the frame's line; a file address is opened at that line; an address not yet known is
    /// resolved once through <see cref="ResolveConsoleClassAsync"/>. Where no source is found, the status line says so.</summary>
    private async Task OpenLibraryLinkAsync(LibraryLink link)
    {
        int line = Math.Max(0, link.Line - 1);
        string? uri = link.Uri;
        // Captured on the UI thread at the click: the clients and lifetime token background work below
        // uses, never the session or lifetime fields themselves off that thread.
        (_, JvmLanguageClient? java, CancellationToken lifetime) = await CaptureConsoleClientsAsync();
        try
        {
            if (uri is null)
            {
                if (LinkedLimit(CancellationToken.None, lifetime) is not { } limitBoth)
                {
                    StatusText = $"No source found for {link.ClassName}";
                    return;
                }
                using CancellationTokenSource limit = limitBoth.Limit;
                using CancellationTokenSource linked = limitBoth.Linked;
                switch (await ResolveConsoleClassAsync(link.ClassName, link.FileName, linked.Token, isAsked: true))
                {
                    case FileLink file:
                        if (!lifetime.IsCancellationRequested)
                        {
                            NavigateTo(file.Path, new TextPosition(line, 0));
                        }
                        return;
                    case LibraryLink resolved:
                        uri = resolved.Uri;
                        break;
                    default:
                        if (!lifetime.IsCancellationRequested)
                        {
                            StatusText = $"No source found for {link.ClassName}";
                        }
                        return;
                }
            }
            if (uri is not null && uri.StartsWith("jdt://", StringComparison.OrdinalIgnoreCase))
            {
                if (java is null || LinkedLimit(CancellationToken.None, lifetime) is not { } jdtBoth)
                {
                    StatusText = $"No source found for {link.ClassName}";
                    return;
                }
                using CancellationTokenSource limit = jdtBoth.Limit;
                using CancellationTokenSource linked = jdtBoth.Linked;
                string? materialized = await LanguageSession.MaterializeJdtClassAsync(java, uri, linked.Token)
                    .WaitAsync(linked.Token);
                if (materialized is not null)
                {
                    if (!lifetime.IsCancellationRequested)
                    {
                        NavigateTo(materialized, new TextPosition(line, 0));
                    }
                }
                else if (!lifetime.IsCancellationRequested)
                {
                    StatusText = $"No source found for {link.ClassName}";
                }
                return;
            }
            if (uri is not null && Uri.TryCreate(uri, UriKind.Absolute, out Uri? address) && address.IsFile
                && FoundPaths.OfFileAddress(address) is { } localPath && FoundPaths.Askable(localPath)
                && File.Exists(localPath))
            {
                NavigateTo(localPath, new TextPosition(line, 0));
                return;
            }
            StatusText = $"No source found for {link.ClassName}";
        }
        catch (Exception error) when (error is OperationCanceledException or TimeoutException
            or IOException or InvalidOperationException or JsonException or UnauthorizedAccessException
            or ObjectDisposedException)
        {
            if (!lifetime.IsCancellationRequested)
            {
                StatusText = NotYet(error) ?? $"No source found for {link.ClassName}";
            }
        }
    }

    /// <summary>Opens a path a program linked in the terminal (OSC 8), once clicked: a relative one is read against
    /// the active shell's folder, then the open folder; its file opens in the editor, else its folder in the file
    /// manager, as the disk has them, asked off the window's thread; one that is neither is said in the status line.
    /// The workspace session, its request number, the semantic lifetime and the folders it may be asked under
    /// are captured on the UI thread before the off-thread probe: a callback landing after the workspace was
    /// closed or switched does nothing — neither opens a file nor overwrites the status line. A path a share's,
    /// a device's or an automount's is never asked of the disk at all.</summary>
    internal async Task OpenProgramFileLinkAsync(string path)
    {
        CancellationToken lifetime = semanticLifetime.Token;
        int request = workspaceRequest;
        string? root = Session?.Root;
        IReadOnlyList<string> trusted = WorkspaceFolders();
        string full = path;
        if (!Path.IsPathFullyQualified(path) && !Path.IsPathRooted(path))
        {
            string? start = terminal?.ActiveFolder ?? root ?? TerminalFolder;
            if (!string.IsNullOrEmpty(start))
            {
                full = Path.Combine(start, path);
            }
        }
        ManualResetEventSlim? gate = ProgramFileLinkProbeGateForTests;
        ManualResetEventSlim? entered = ProgramFileLinkProbeEnteredForTests;
        (string? file, bool folder) = await BackgroundWork.Run(() =>
        {
            entered?.Set();
            gate?.Wait(TimeSpan.FromSeconds(30));
            if (!FoundPaths.Askable(full) && !FoundPaths.Askable(full, trusted))
            {
                return ((string?)null, false);
            }
            return File.Exists(full)
                ? (PathNames.Canonical(full), false)
                : ((string?)null, Directory.Exists(full));
        });
        if (lifetime.IsCancellationRequested || request != workspaceRequest || closing
            || !string.Equals(Session?.Root, root, StringComparison.Ordinal))
        {
            return;
        }
        if (file is not null)
        {
            NavigateTo(file, new TextPosition(0, 0));
        }
        else if (folder)
        {
            ShowInFileManager(full);
        }
        else
        {
            StatusText = $"{path} is not there";
        }
    }
}
