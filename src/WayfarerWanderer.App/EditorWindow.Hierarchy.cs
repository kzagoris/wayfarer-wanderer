// From Passenger 72f86ac4 src/Passenger.App/MainWindow.Hierarchy.cs, MIT (notices/Passenger/LICENSE): English literals;
// asked of the JVM language servers (JDT LS, kotlin-lsp) for the Java or Kotlin file shown, as Find Usages asks them, the
// JDK's classes read from the server's jdt:// places as Go to Declaration reads them; without Inspect This (no value
// tracking here) and generated code's copies.
using System.Text.Json;
using Passenger.Core;
using Passenger.Editor;
using Passenger.Text;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Docking;
using WayfarerWanderer.App.Shell.Navigation;
using WayfarerWanderer.App.Shell.ToolWindows;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App;

/// <summary>Call Hierarchy and Type Hierarchy: the symbol at the caret in the Hierarchy window, its callers or callees, its
/// supertypes or subtypes, from the Java or Kotlin language server, which an untrusted folder never starts. What the server
/// finds at the caret, or why it found nothing, the status bar says.</summary>
public sealed partial class EditorWindow
{
    private HierarchyView? hierarchyView;

    /// <summary>The Hierarchy tool window, built as it is first shown or asked for.</summary>
    public HierarchyView HierarchyWindow => hierarchyView ?? (HierarchyView)ToolDock[ToolWindowIds.Hierarchy].Content;

    private void AddHierarchyWindow()
    {
        ToolDock.Add(new ToolWindow(ToolWindowIds.Hierarchy, "Hierarchy", IconKeys.Hierarchy, () =>
        {
            HierarchyView view = hierarchyView = new HierarchyView();
            view.GoToRequested += (_, node) => NavigateTo(node.Path, node.Where);
            view.ActionRequested += (_, action) => Actions.TryExecute(action);
            view.Failed += (_, why) => StatusText = why;
            return view;
        }, ToolAnchor.RightTop)
        {
            ExpandAll = () => IdeErrors.Observe(HierarchyWindow.ExpandAllAsync()),
            CollapseAll = () => HierarchyWindow.CollapseAll(),
        });
        Actions.Registry.Add(new IdeAction(AppActions.CallHierarchy, "Call Hierarchy", NavigateGroup, _ => IdeErrors.Observe(ShowCallHierarchyAsync()))
        {
            WhyNot = WhyNoHierarchy,
            Words = ["Callers", "Callees", "Incoming Calls", "Outgoing Calls"],
        });
        Actions.Registry.Add(new IdeAction(AppActions.TypeHierarchy, "Type Hierarchy", NavigateGroup, _ => IdeErrors.Observe(ShowTypeHierarchyAsync()))
        {
            WhyNot = WhyNoHierarchy,
            Words = ["Supertypes", "Subtypes", "Class Hierarchy"],
        });
    }

    /// <summary>Why no hierarchy can be asked for at the caret: no file shown, or not a Java or Kotlin one.</summary>
    private string? WhyNoHierarchy(ActionContext _) =>
        SourcePath is not { } path || !Editor.IsVisible ? Refusals.NoFile
        : Language(path) is null ? $"{Path.GetFileName(path)} has no hierarchy: only Java and Kotlin files have one"
        : null;

    /// <summary>The window shows no hierarchy: the folder closed or another opened.</summary>
    private void ClearHierarchy() => hierarchyView?.Clear();

    /// <summary>Call Hierarchy: who calls the symbol at the caret, and whom it calls (first with <paramref name="callees"/>);
    /// null when shown, else why not, said in the status bar too.</summary>
    public async Task<string?> ShowCallHierarchyAsync(bool callees = false)
    {
        (HierarchyNode? top, string? origin, string? why, _) = await PrepareHierarchyAsync("call hierarchy", c => c.HasCallHierarchy,
            (client, path, at, cancel) => client.PrepareCallHierarchyAsync(path, at.Line, at.Column, cancel), "No method at the caret to show the calls of");
        if (top is null || origin is null)
        {
            return why;
        }
        ToolDock.Show(ToolWindowIds.Hierarchy);
        await HierarchyWindow.ShowAsync($"Calls of {top.Name}", top,
            new HierarchyDirection("Callers", (of, cancel) => CallersAsync(origin, of, cancel)),
            new HierarchyDirection("Callees", (of, cancel) => CalleesAsync(origin, of, cancel)), first: !callees);
        return null;
    }

    /// <summary>Type Hierarchy: the type at the caret's supertypes, and the types that derive from it, first with
    /// <paramref name="subtypes"/> or where it has no base but Object (an interface, a class deriving from nothing).</summary>
    public async Task<string?> ShowTypeHierarchyAsync(bool subtypes = false)
    {
        (HierarchyNode? top, string? origin, string? why, Func<bool> stillAsked) = await PrepareHierarchyAsync("type hierarchy", c => c.HasTypeHierarchy,
            (client, path, at, cancel) => client.PrepareTypeHierarchyAsync(path, at.Line, at.Column, cancel), "No type at the caret to show the hierarchy of");
        if (top is null || origin is null)
        {
            return why;
        }
        IReadOnlyList<JvmHierarchyItem>? above;
        try
        {
            above = await (await LanguageClientAsync(origin, semanticLifetime.Token)).SupertypesAsync(Item(top), semanticLifetime.Token);
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or JsonException or KeyNotFoundException or TimeoutException)
        {
            return stillAsked() ? Said($"The type hierarchy could not be read: {error.Message}") : null;
        }
        // Asked again after the supertypes: a slow answer must not open the hierarchy of a symbol the caret has left.
        if (!stillAsked())
        {
            return null;
        }
        bool aboveObject = above is { Count: > 0 };
        ToolDock.Show(ToolWindowIds.Hierarchy);
        await HierarchyWindow.ShowAsync($"Hierarchy of {top.Name}", top,
            new HierarchyDirection("Supertypes", async (of, cancel) =>
            {
                // The root's are those just asked for, once; any other level's, and the root's again, asked as it opens.
                IReadOnlyList<JvmHierarchyItem> types = ReferenceEquals(of, top) && above is { } askedTop ? askedTop
                    : await (await LanguageClientAsync(origin, cancel)).SupertypesAsync(Item(of), cancel);
                above = null;
                return await NodesAsync(types, cancel);
            }),
            new HierarchyDirection("Subtypes", async (of, cancel) =>
                await NodesAsync(await (await LanguageClientAsync(origin, cancel)).SubtypesAsync(Item(of), cancel), cancel)),
            first: !subtypes && aboveObject);
        return null;
    }

    /// <summary>A method's callers, one row at each of its calls, in the one order (<see cref="CallerOrder"/>): by file, line
    /// and column, where the server gives them in an order of its own.</summary>
    private async Task<IReadOnlyList<HierarchyNode>> CallersAsync(string origin, HierarchyNode of, CancellationToken cancel)
    {
        IReadOnlyList<JvmCallItem> calls = await (await LanguageClientAsync(origin, cancel)).IncomingCallsAsync(Item(of), cancel);
        List<HierarchyNode> found = [];
        foreach (JvmCallItem call in calls)
        {
            if (await HierarchyPathAsync(call.Item, cancel) is not { } path)
            {
                continue;
            }
            IEnumerable<(int Line, int Column)> sites = call.Ranges.Count > 0 ? call.Ranges : [(call.Item.Line, call.Item.Column)];
            found.AddRange(sites.Select(site => Node(call.Item, path, new TextPosition(site.Line, site.Column))));
        }
        return CallerOrder.Of(found.DistinctBy(n => (n.Path, n.Where, n.Name)), n => n.Path, n => n.Where.Line, n => n.Where.Column);
    }

    /// <summary>The methods a method calls, each at its name, in the order the server gives them (the order of the calls).</summary>
    private async Task<IReadOnlyList<HierarchyNode>> CalleesAsync(string origin, HierarchyNode of, CancellationToken cancel) =>
        await NodesAsync([.. (await (await LanguageClientAsync(origin, cancel)).OutgoingCallsAsync(Item(of), cancel)).Select(call => call.Item)], cancel);

    private static JvmHierarchyItem Item(HierarchyNode node) => (JvmHierarchyItem)node.Item!;

    /// <summary>The symbol at the caret as a hierarchy's root, with the file it was asked from (whose language's server, the
    /// one that made its items, each next level is asked of, whatever file an item is in or a JDK class it reads out); or why
    /// there is none, said in the status bar: not a Java or Kotlin file, the folder untrusted (no server is started), a server
    /// that does not offer it, nothing there, or its failure. The editor moved on meanwhile, nothing is shown.</summary>
    private async Task<(HierarchyNode? Top, string? Origin, string? Why, Func<bool> StillAsked)> PrepareHierarchyAsync(string what, Func<JvmLanguageClient, bool> offers,
        Func<JvmLanguageClient, string, TextPosition, CancellationToken, Task<IReadOnlyList<JvmHierarchyItem>>> prepare, string none)
    {
        if (WhyNoHierarchy(Actions.Registry.Context()) is { } refused)
        {
            return (null, null, Said(refused), () => false);
        }
        string path = SourcePath!;
        if (!SemanticAvailable())
        {
            return (null, null, Said(!languageSessionInjected && Session is not { IsTrusted: true }
                ? $"No {what} for an untrusted folder: no language server is started until it is trusted"
                : $"The {what} is read once the project is read"), () => false);
        }
        long generation = WorkspaceGeneration;
        CodeEditor editor = Editor;
        TextDocument text = editor.Document;
        int caret = Editor.Selections.Primary.Caret;
        TextPosition at = Editor.CaretPosition;
        CancellationToken cancel = semanticLifetime.Token;
        string server = Language(path) == "kotlin" ? "Kotlin" : "Java";
        try
        {
            JvmLanguageClient client = await LanguageClientAsync(path, cancel);
            if (!offers(client))
            {
                return (null, null, Said($"The {server} language server does not offer a {what}"), StillAsked);
            }
            IReadOnlyList<JvmHierarchyItem> roots = await prepare(client, path, at, cancel);
            if (!StillAsked())
            {
                return (null, null, null, StillAsked);
            }
            if (roots.Count == 0 || (await NodesAsync([roots[0]], cancel)) is not [{ } top])
            {
                return (null, null, StillAsked() ? Said(none) : null, StillAsked);
            }
            // Reading a JDK class out for the root may have taken a while: the editor may have moved on since.
            return StillAsked() ? (top, path, null, StillAsked) : (null, null, null, StillAsked);
        }
        catch (OperationCanceledException)
        {
            return (null, null, null, StillAsked);
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or JsonException or KeyNotFoundException or TimeoutException)
        {
            return (null, null, Said($"The {what} could not be read: {error.Message}"), StillAsked);
        }

        bool StillAsked() => WorkspaceGeneration == generation && SourcePath == path && Shows(editor, text)
            && Editor.Selections.Primary.Caret == caret;
    }

    private string Said(string why)
    {
        StatusText = why;
        return why;
    }

    /// <summary>A level's rows, each at its item's name, in a file on disk or a JDK class the Java server reads out; an item
    /// in neither is left out.</summary>
    private async Task<IReadOnlyList<HierarchyNode>> NodesAsync(IReadOnlyList<JvmHierarchyItem> items, CancellationToken cancel)
    {
        List<HierarchyNode> nodes = [];
        foreach (JvmHierarchyItem item in items)
        {
            if (await HierarchyPathAsync(item, cancel) is { } path)
            {
                nodes.Add(Node(item, path, new TextPosition(item.Line, item.Column)));
            }
        }
        return [.. nodes.DistinctBy(n => (n.Path, n.Where, n.Name))];
    }

    private static HierarchyNode Node(JvmHierarchyItem item, string path, TextPosition where) =>
        new(item.Name, Enum.IsDefined(typeof(SymbolKind), item.Kind) ? (SymbolKind)item.Kind : SymbolKind.Object, item.Detail, path, where, item);

    /// <summary>Where an item's file is: on disk, or a JDK class the running Java server reads out (jdt://); null for neither.</summary>
    private async Task<string?> HierarchyPathAsync(JvmHierarchyItem item, CancellationToken cancel)
    {
        if (item.LocalPath is { } local)
        {
            return local;
        }
        if (item.Uri.StartsWith("jdt://", StringComparison.OrdinalIgnoreCase) && LanguageSession.Running("java") is { } java)
        {
            return await LanguageSession.MaterializeJdtClassAsync(java, item.Uri, cancel);
        }
        return null;
    }
}
