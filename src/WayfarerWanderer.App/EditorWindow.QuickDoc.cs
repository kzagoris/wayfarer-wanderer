using System.Globalization;
using System.Text.Json;
using Avalonia;
using Passenger.Core;
using Passenger.Editor;
using Passenger.Text;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App;

/// <summary>IntelliJ IDEA-style symbol hover and Quick Documentation (<c>Ctrl+Q</c>, <c>View &gt; Quick Documentation</c>):
/// resting the pointer on a symbol asks its running language server for <c>textDocument/hover</c> and opens
/// <see cref="QuickDocCard"/> under the line; pressing Quick Documentation asks at the caret (starting the server when the
/// workspace is trusted) and pins the card until Escape or a click outside. Yields to the debugger's value card while paused
/// and to the completion popup while completing. Over a squiggle, or a problem's message after a line, the card shows the
/// problems there above the documentation (<see cref="ProblemsAt"/>).</summary>
public sealed partial class EditorWindow
{
    private QuickDocCard? quickDocCard
    {
        get => Cards.Documentation;
        set => Cards.Documentation = value;
    }

    private CancellationTokenSource? quickDocAsk;
    private (string Path, TextPosition Position)? quickDocTarget;

    /// <summary>The word Quick Documentation showed the sticky card at the caret for, in the text then: the card goes
    /// once the caret leaves it or the text changes under it; null for a card the pointer brought.</summary>
    private (TextSnapshot Text, TextRange Word)? quickDocOfCaret;

    /// <summary>The Quick Documentation card over the editor: for tests.</summary>
    public QuickDocCard QuickDocCard => quickDocCard ??= NewQuickDocCard();

    private QuickDocCard NewQuickDocCard()
    {
        QuickDocCard card = new(Editor);
        card.LinkClicked += FollowQuickDocLink;
        card.GoToDeclarationRequested += () => IdeErrors.Observe(GoToQuickDocDeclarationAsync());
        card.FixChosen += fix => IdeErrors.Observe(ApplyQuickFixAsync(fix));
        card.MoreFixesRequested += fixes =>
        {
            int at = card.Problems.Count > 0 ? card.Problems[0].Range.Start : Editor.Selections.Primary.Caret;
            ShowQuickFixList(fixes, at);
        };
        return card;
    }

    private void AddQuickDocumentation()
    {
        Actions.Registry.Add(new IdeAction(AppActions.QuickDocumentation, "Quick Documentation", "View", _ => IdeErrors.Observe(QuickDocumentationAsync()))
        {
            WhyNot = _ => SourcePath is null || !Editor.IsVisible ? "No file is open" : null,
            Words = ["Quick Info", "Documentation", "Hover", "Javadoc", "KDoc"],
        });

        splits.ForEachEditor(editor =>
        {
            editor.Hovered += (_, e) =>
            {
                if (editor != Editor)
                {
                    return;
                }
                if (e.Hint is not null)
                {
                    CloseQuickDoc();
                    return;
                }
                if (e.Annotation is { } annotation)
                {
                    if (annotation.Look is LineAnnotationLook.Error or LineAnnotationLook.Warning && !(quickDocCard is { IsOpen: true, IsSticky: true }))
                    {
                        ShowLineProblems(annotation.Line, e.Point);
                    }
                    return;
                }
                if (Session?.IsPaused == true && FrameShown() is not null)
                {
                    return;
                }
                if (completing is not null || completionPopup?.IsOpen == true)
                {
                    return;
                }
                if (quickDocCard is { IsOpen: true, IsSticky: true })
                {
                    return;
                }
                IdeErrors.Observe(ShowQuickDocAtAsync(e.Offset, e.Point, sticky: false, startServer: false));
            };
            editor.HoverEnded += (_, _) =>
            {
                if (editor == Editor && quickDocCard is not { IsSticky: true })
                {
                    quickDocAsk?.Cancel();
                    quickDocAsk = null;
                    quickDocCard?.ScheduleClose(TimeSpan.FromMilliseconds(300));
                }
            };
        });

        CaretsMoved += () =>
        {
            if (quickDocCard is { IsOpen: true, IsSticky: true } && quickDocOfCaret is { } of
                && (!ReferenceEquals(Editor.Document.Snapshot, of.Text)
                    || Editor.Selections.Primary.Caret < of.Word.Start || Editor.Selections.Primary.Caret > of.Word.End))
            {
                quickDocOfCaret = null;
                CloseQuickDoc();
            }
        };

        Deactivated += (_, _) => CloseQuickDoc();
    }

    private void CloseQuickDoc()
    {
        quickDocAsk?.Cancel();
        quickDocAsk = null;
        quickFixAsk?.Cancel();
        quickFixAsk = null;
        quickDocTarget = null;
        quickDocOfCaret = null;
        quickDocCard?.Close();
    }

    /// <summary>Why the documentation asked for last has no answer yet.</summary>
    private string? quickDocNotYet;

    /// <summary>Quick Documentation (<c>Ctrl+Q</c>): shows the IDEA-style documentation card at the caret in sticky mode.</summary>
    public async Task QuickDocumentationAsync()
    {
        if (SourcePath is not { } path || !Editor.IsVisible)
        {
            return;
        }
        CloseCompletion();
        CloseHintCard();
        int caret = Editor.Selections.Primary.Caret;
        TextPosition position = Editor.Document.Snapshot.GetPosition(caret);
        if (quickDocCard is { IsOpen: true } && quickDocTarget == (path, position))
        {
            // Pressed again while its card shows: the card takes the keys.
            if (!quickDocCard.IsSticky)
            {
                quickDocCard.MakeSticky();
            }
            quickDocCard.TakeKeys();
            return;
        }
        quickDocNotYet = null;
        bool shown = await ShowQuickDocAtAsync(caret, Editor.PointOf(caret), sticky: true, startServer: true);
        if (!shown && SourcePath == path)
        {
            StatusText = quickDocNotYet is { } notYet ? notYet : Language(path) is null && AssistFor(path) is null
                ? $"No documentation available for {Path.GetFileName(path)}"
                : AssistFor(path) is null && !SemanticAvailable()
                    ? "Documentation is available once the folder is trusted and its project read"
                    : "No documentation found at the caret";
        }
    }

    /// <summary>Requests hover documentation at <paramref name="offset"/> and shows <see cref="QuickDocCard"/> if the
    /// server returns documentation while the document and request remain current.</summary>
    public async Task<bool> ShowQuickDocAtAsync(int offset, Point point, bool sticky, bool startServer)
    {
        quickDocAsk?.Cancel();
        CancellationTokenSource ask = CancellationTokenSource.CreateLinkedTokenSource(semanticLifetime.Token);
        quickDocAsk = ask;
        CodeEditor editor = Editor;
        TextDocument document = editor.Document;
        try
        {
            if (SourcePath is not { } path || !Editor.IsVisible)
            {
                return false;
            }
            TextSnapshot snapshot = document.Snapshot;
            int clamped = Math.Clamp(offset, 0, snapshot.Length);
            TextPosition position = snapshot.GetPosition(clamped);
            TextRange word = sticky ? TextNavigation.WordAt(snapshot, clamped) : default;
            IReadOnlyList<Marker> problems = ProblemsAt(clamped);
            string? markdown;
            try
            {
                markdown = await HoverMarkdownAtAsync(path, document, position, startServer, ask.Token);
            }
            catch (Exception error) when (problems.Count > 0 && error is IOException or InvalidOperationException or JsonException or TimeoutException)
            {
                // The server could not say what is there; what is wrong there still shows.
                markdown = null;
            }
            if (ask.IsCancellationRequested || SourcePath != path || !Shows(editor, document)
                || !ReferenceEquals(document.Snapshot, snapshot)
                // The caret at which documentation was asked may have left its word while the server answered.
                || CaretLeftWord(sticky, word)
                || (string.IsNullOrWhiteSpace(markdown) && problems.Count == 0))
            {
                if (!sticky && !ask.IsCancellationRequested)
                {
                    quickDocCard?.ScheduleClose(TimeSpan.FromMilliseconds(200));
                }
                return false;
            }
            if (!sticky && (completing is not null || completionPopup?.IsOpen == true || (Session?.IsPaused == true && FrameShown() is not null)))
            {
                return false;
            }

            string language = Language(path) ?? string.Empty;
            // A file of Wayfarer's own help belongs to no module.
            QuickDoc doc;
            string? footer;
            int tries = 0;
            while (true)
            {
                JvmFileOwners? owners = AssistFor(path) is null ? OwnersOf(path) : null;
                (doc, footer) = await Task.Run(() =>
                {
                    QuickDoc parsed = QuickDocParser.Parse(markdown ?? string.Empty, language);
                    return (parsed, parsed.IsEmpty ? null : QuickDocFooter(parsed, owners));
                }, ask.Token);
                // Of the model there is as it is shown: one that came meanwhile is asked, and where they keep coming nothing is said of the file.
                if (owners is null || ReferenceEquals(OwnersOf(path), owners))
                {
                    break;
                }
                if (++tries == 3)
                {
                    footer = null;
                    break;
                }
            }
            if (ask.IsCancellationRequested || SourcePath != path || !Shows(editor, document)
                || !ReferenceEquals(document.Snapshot, snapshot) || CaretLeftWord(sticky, word)
                || (doc.IsEmpty && problems.Count == 0))
            {
                return false;
            }

            CloseHintCard();
            quickDocTarget = (path, position);
            quickDocOfCaret = sticky ? (snapshot, word) : null;
            double lineTop = Editor.PointOf(clamped).Y;
            Point anchor = new(point.X, lineTop + Editor.LineHeight + 4);
            bool canGo = Language(path) is not null && (SemanticAvailable() || languageSessionInjected);
            QuickDocCard.Show(doc, anchor, lineTop, footer, sticky, canGo, problems);
            OfferFixesInCard();
            return QuickDocCard.IsOpen;
        }
        catch (Exception error) when (error is OperationCanceledException or IOException or InvalidOperationException or JsonException or TimeoutException)
        {
            if (sticky) quickDocNotYet = NotYet(error);
            return false;
        }
        finally
        {
            if (ReferenceEquals(quickDocAsk, ask))
            {
                quickDocAsk = null;
            }
            ask.Dispose();
        }
    }

    /// <summary>Whether a sticky (caret-asked) documentation's caret has left the word it was asked at since the ask
    /// began: its result must not open over another word.</summary>
    private bool CaretLeftWord(bool sticky, TextRange word)
    {
        if (!sticky)
        {
            return false;
        }
        int caret = Editor.Selections.Primary.Caret;
        return caret < word.Start || caret > word.End;
    }

    private async Task<string?> HoverMarkdownAtAsync(string path, TextDocument document, TextPosition position, bool startServer, CancellationToken cancel)
    {
        if (AssistFor(path) is { } assist)
        {
            TextSnapshot text = document.Snapshot;
            return await assist.HoverAsync(path, text, document.IsModified, text.GetOffset(position), cancel);
        }
        if (Language(path) is null || (startServer ? !SemanticAvailable() : RunningServerFor(path) is null))
        {
            return null;
        }
        await LanguageClientAsync(path, cancel);
        if (LanguageSession.SentText(path) is not { } sent || sent.Text != document.Snapshot.ToString())
        {
            return null;
        }
        JsonElement answer = await LanguageSession.HoverAsync(path, position.Line, position.Column, cancel);
        string markdown = JvmInlayHints.Hover(answer);
        return markdown.Length > 0 ? markdown : null;
    }

    /// <summary>The open card's footer said again, as the model's answers were made or the model is another.</summary>
    private async Task SayQuickDocFooterAgainAsync()
    {
        if (quickDocCard is not { IsOpen: true, Shown: { } doc } card || quickDocTarget is not { } target || AssistFor(target.Path) is not null || OwnersOf(target.Path) is not { } owners)
        {
            return;
        }
        string? footer = await Task.Run(() => QuickDocFooter(doc, owners));
        if (!closing && card.IsOpen && ReferenceEquals(card.Shown, doc) && ReferenceEquals(OwnersOf(target.Path), owners))
        {
            card.SayFooter(footer);
        }
    }

    /// <summary>What the card says below: the JDK of what compiles the file, for a class of Java's own, else the module the file is of, with the others that
    /// have it; null for a file of no module.</summary>
    private static string? QuickDocFooter(QuickDoc doc, JvmFileOwners? owners)
    {
        JvmModule? module = owners?.Module;
        if (IsJdkOwner(doc.Owner))
        {
            if (ModuleJdkName(module, owners?.Set) is { Length: > 0 } jdk)
            {
                return $"< {jdk} >";
            }
        }
        if (module is { Name.Length: > 0 })
        {
            return owners!.Others is { } others ? $"{module.Name} (also in {others})" : module.Name;
        }
        if (ModuleJdkName(module, owners?.Set) is { Length: > 0 } fallbackJdk)
        {
            return $"< {fallbackJdk} >";
        }
        return null;
    }

    private static bool IsJdkOwner(string? owner) => owner is not null && (
        owner.StartsWith("java.", StringComparison.Ordinal)
        || owner.StartsWith("javax.", StringComparison.Ordinal)
        || owner.StartsWith("jdk.", StringComparison.Ordinal)
        || owner.StartsWith("sun.", StringComparison.Ordinal)
        || owner.StartsWith("org.w3c.", StringComparison.Ordinal)
        || owner.StartsWith("org.xml.", StringComparison.Ordinal)
        || owner.StartsWith("org.ietf.", StringComparison.Ordinal));

    private static string? ModuleJdkName(JvmModule? module, JvmSourceSet? set)
    {
        JvmToolchain? toolchain = set?.Jdk?.Home is not null ? set.Jdk : module?.CompileToolchain.Home is not null ? module.CompileToolchain
            : module?.RuntimeToolchain.Home is not null ? module.RuntimeToolchain
            : null;
        if (toolchain?.Home is { Length: > 0 } home)
        {
            if (JdkEnvironment.Current.Registry.All().FirstOrDefault(j => PathNames.Same(j.Home, home)) is { } registered)
            {
                return registered.Name;
            }
            string folder = Path.GetFileName(Path.TrimEndingDirectorySeparator(home));
            if (folder.Length > 0)
            {
                return folder;
            }
        }
        if (toolchain is { Vendor.Length: > 0, LanguageVersion: int version })
        {
            return $"{toolchain.Vendor.ToLowerInvariant()}-{version}";
        }
        if (toolchain?.LanguageVersion is int major)
        {
            return $"jdk-{major}";
        }
        return null;
    }

    private void FollowQuickDocLink(Uri uri)
    {
        if (ServerAddress.PathOf(uri) is { } localPath)
        {
            if (!File.Exists(localPath))
            {
                StatusText = $"{localPath} is not there";
                return;
            }
            int line = 0;
            if (uri.Fragment is { Length: > 1 } fragment
                && int.TryParse(fragment.TrimStart('#', 'L', 'l'), NumberStyles.None, CultureInfo.InvariantCulture, out int oneBased)
                && oneBased > 0)
            {
                line = oneBased - 1;
            }
            CloseQuickDoc();
            NavigateTo(localPath, new TextPosition(line, 0));
            return;
        }
        FollowLink(new WebLink(uri));
    }

    private async Task GoToQuickDocDeclarationAsync()
    {
        if (quickDocTarget is not { } target)
        {
            await GoToDeclarationAsync();
            return;
        }
        (bool answered, (string Path, TextPosition At)? found) = await AnsweredAsync(DeclarationAsync(target.Path, target.Position, startServer: true, semanticLifetime.Token), () => true);
        if (!answered) return;
        if (found is { } declared)
        {
            NavigateTo(declared.Path, declared.At);
        }
        else
        {
            StatusText = "No declaration found";
        }
    }
}
