using Passenger.Editor;
using Passenger.Text;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Languages;
using WayfarerWanderer.App.Shell.Settings;
using WayfarerWanderer.App.Shell.Workspace;
using SyntaxLanguage = WayfarerWanderer.App.Shell.Languages.Language;

namespace WayfarerWanderer.App;

/// <summary>What each open file has from its language before any language server answers: the colours of its TextMate
/// grammar and the folds of XML's or JSON's scan, made once per open text and kept with the text's own decorations while
/// it stays open, so switching between files shows their colours at once and keeps what was folded.</summary>
public sealed partial class EditorWindow
{
    private readonly Dictionary<TextDocument, Shown> shown = [];

    /// <summary>Shows a file's text in an editor with what the language its path says gives it: a renamed file (Notes.txt to
    /// Notes.md) takes its new language's.</summary>
    private void ShowDocument(CodeEditor editor, string path, TextDocument document, SelectionSet selections, Avalonia.Vector scroll)
    {
        Shown held = Hold(path, document);
        editor.Show(document, selections, scroll, wrapped: held.SoftWrap, decorated: held.Decorations);
        editor.ShowWhitespaces = held.ShowWhitespaces;
        Speak(editor, held);
        // Its server folds are asked once SourcePath stands for this file (OpenSource, after the showing): asking
        // here would bind this document to the file shown before it.
    }

    /// <summary>An editor takes the colours, the markup and the comments of its file's language.</summary>
    private void Speak(CodeEditor editor, Shown held)
    {
        editor.Highlighter = held.Colours;
        editor.Markup = MarkupOf(held.Language);
        editor.LineCommentPrefix = held.Language?.LineComment;
        editor.BlockComment = held.Language?.BlockComment;
        editor.ReindentsPaste = PastedStringLines.Reindents(held.Language);
        // Looked up as a paste asks, so an editor left without a file keeps nothing of the one it showed last.
        editor.StringsOfPaste = (start, end) => shown.GetValueOrDefault(editor.Document) is { } now
            ? PastedStringLines.Of(now.Language, now.Colours, editor.Document.Snapshot, start, end)
            : null;
    }

    /// <summary>The markup whose tags Enter indents by and typing closes (Settings' Close tags): XML's for XML.</summary>
    private static MarkupKind MarkupOf(SyntaxLanguage? language) => language == SyntaxLanguage.Xml ? MarkupKind.Xml : MarkupKind.None;

    /// <summary>The shown file's own view of it, while a file is shown.</summary>
    private Shown? ShownView => Editor.IsVisible && SourcePath is not null ? shown.GetValueOrDefault(Editor.Document) : null;

    /// <summary>The decorations an open text is drawn with, which hold its change bars.</summary>
    private DocumentDecorations? Decorated(TextDocument document) => shown.GetValueOrDefault(document)?.Decorations;

    /// <summary>A renamed file's colours and folds by its new name, in every split showing it: the old ones are let go of.</summary>
    private void FollowLanguage(string path, TextDocument document)
    {
        Shown held = Hold(path, document);
        foreach (Shell.Editors.EditorGroup group in splits.Groups.Where(g => ReferenceEquals(g.Editor.Document, document)))
        {
            Speak(group.Editor, held);
        }
    }

    /// <summary>Lets go of a closed file's colours and folds, which then stop following its text.</summary>
    private void ForgetLanguage(TextDocument document)
    {
        if (shown.Remove(document, out Shown? held))
        {
            foreach (Shell.Editors.EditorGroup group in splits.Groups.Where(g => ReferenceEquals(g.Editor.Highlighter, held.Colours)))
            {
                group.Editor.Highlighter = null;
            }
            held.Release();
        }
    }

    /// <summary>Lets go of every split's editor and every file's colours and folds, as the window closes.</summary>
    private void ForgetAllLanguages()
    {
        designersGone = true;
        foreach (Shell.Editors.EditorGroup group in splits.Groups)
        {
            group.Release();
        }
        foreach (Shown held in shown.Values)
        {
            held.Release();
        }
        shown.Clear();
    }

    private Shown Hold(string path, TextDocument document)
    {
        SyntaxLanguage language = SyntaxLanguage.ForPath(path);
        if (!shown.TryGetValue(document, out Shown? held))
        {
            // A file opens wrapped where Settings' masks match its name, its whitespace shown where Settings shows it.
            AppSettings settings = SettingsKept.Effective;
            FoldMemory memory = KeptFolds;
            Func<int, int, string?> slice = SliceOf(document);
            shown[document] = held = new Shown(new DocumentDecorations(document), kind => SettingsKept.Value.FoldsByDefault(kind),
                memory.Of(path, slice), memory.OwnOf(path, slice))
            {
                SoftWrap = settings.WrapsFile(path),
                ShowWhitespaces = settings.ShowWhitespaces,
            };
            // An address written in a comment or string is underlined, and Go to Declaration follows it.
            held.Decorations.SetAddresses(WrittenLink);
            // Its bookmarks' ribbons, which every editor showing it draws.
            held.Decorations.SetBookmarks(Bookmarks.LinesIn(path), Bookmarks.MnemonicsIn(path));
            // Every change of its folds is its folds to keep after the pause, once they have been found: at once
            // would hash every folded stretch on each folds change typing brings.
            held.Decorations.Changed += (_, kind) =>
            {
                if (kind == DecorationKind.Folds)
                {
                    ScheduleFoldCapture(held);
                }
            };
        }
        held.Path = path;
        if (held.Language != language)
        {
            held.Speak(language, Highlighters.For(language, document), Highlighters.FoldsFor(language, document));
        }
        return held;
    }

    /// <summary>One open text's decorations, which every showing of it draws, what its language gives it, and whether it is
    /// shown wrapped and with its whitespace (View, Active Editor). Its first folds fold as it last closed where its
    /// folds are kept, else as Settings' Code Folding says.</summary>
    private sealed class Shown(DocumentDecorations decorations, Func<FoldKind, bool> foldsByDefault,
        Func<FoldRegion, bool>? keptFolded, IReadOnlyList<(int Start, int End)> keptOwn)
    {
        public DocumentDecorations Decorations { get; } = decorations;

        public bool SoftWrap { get; set; }

        public bool ShowWhitespaces { get; set; }

        /// <summary>The file's path, which follows a move.</summary>
        public string Path { get; set; } = string.Empty;

        /// <summary>Whether the text's first folds came, which alone fold by default or as kept: a region made later
        /// stays open, and until then the file's folds are not settled enough to keep.</summary>
        public bool FoldsFound { get; private set; }

        /// <summary>The folds it closed with, kept with its folder, applied when its regions are first found and no
        /// longer after: null where it has none kept, where Settings' Code Folding decides instead.</summary>
        private Func<FoldRegion, bool>? keptFolded = keptFolded;

        /// <summary>The person's own folds it closed with, laid at once when it opens (their text's fingerprint
        /// already checked where they were read) and consumed as they are laid: afterwards only the current
        /// decorations say which own folds stand, so one unfolded or moved meanwhile is not resurrected.</summary>
        private IReadOnlyList<(int Start, int End)> keptOwn = keptOwn;

        /// <summary>The regions Settings folded as the first ones came, in a file with no folds kept and none the
        /// person had made: null for any other file.</summary>
        private HashSet<(int Start, int End)>? foldedByDefault;

        /// <summary>Whether its folds are still just those Settings gave it, which is nothing to keep: kept, they
        /// would replace what another window kept for the same file.</summary>
        public bool FoldsAreDefault => foldedByDefault is not null
            && foldedByDefault.SetEquals(Decorations.FoldRegions.Where(r => r.Folded).Select(r => (r.Start, r.End)));

        /// <summary>Bumped by every folds capture asked for and by every synchronous keeping of this file's
        /// folds: a background capture whose generation is no longer this was made obsolete by a newer one,
        /// the file's closing, or the folder's change, and is dropped.</summary>
        internal long FoldCaptureGeneration;

        public SyntaxLanguage? Language { get; private set; }

        public IHighlighter? Colours { get; private set; }

        private IFoldFinder? folds;

        /// <summary>What finds this text's folds: its language's scan, or its server's answers.</summary>
        public IFoldFinder? Finder => folds;

        /// <summary>Takes a language's colours and fold scan in place of the last language's, whose folds go with it.
        /// The person's own kept folds are laid at once, finder or none: a text no finder answers for (plain text)
        /// would never lay them, and one whose server is slow shows them without waiting - and closing before the
        /// server answers then keeps them, as they stand in the regions already, rather than overwriting them with
        /// nothing folded.</summary>
        public void Speak(SyntaxLanguage language, IHighlighter? colours, IFoldFinder? finder)
        {
            // The own folds standing now, where a later language's laying would otherwise wipe them with the
            // regions: at a first laying there are none yet, and the kept ones below stand instead.
            List<(int Start, int End)> standingOwn =
                [.. Decorations.FoldRegions.Where(r => r is { Kind: FoldKind.Own, Folded: true } && r.End > r.Start)
                    .Select(r => (r.Start, r.End))];
            Release();
            Language = language;
            Colours = colours;
            folds = finder;
            Decorations.SetFoldRegions(FoldList.Empty);
            IReadOnlyList<(int Start, int End)> laid = keptOwn.Count > 0 ? keptOwn : standingOwn;
            keptOwn = [];
            if (laid.Count > 0)
            {
                int length = Decorations.Text.Snapshot.Length;
                List<FoldRegion> own = [.. laid.Where(o => o.Start >= 0 && o.End <= length && o.End > o.Start)
                    .Select(o => new FoldRegion(o.Start, o.End, FoldPlaceholder.Hidden, Folded: true, Kind: FoldKind.Own))];
                own.Sort(static (a, b) => a.Start != b.Start ? a.Start.CompareTo(b.Start) : b.End.CompareTo(a.End));
                if (own.Count > 0)
                {
                    Decorations.SetFoldRegions(FoldList.Of(own));
                }
            }
            if (finder is not null)
            {
                finder.FoldsChanged += OnFoldsChanged;
            }
        }

        public void Release()
        {
            (Colours as IDisposable)?.Dispose();
            if (folds is not null)
            {
                folds.FoldsChanged -= OnFoldsChanged;
                (folds as IDisposable)?.Dispose();
            }
            Colours = null;
            folds = null;
        }

        /// <summary>Regions found for the text as it stands, keeping the folds of the ones they replace, matched by where they
        /// start. The first regions fold as the file closed with (kept folds, matched by where they start and end)
        /// where it has any kept, else as Settings' Code Folding says; a region the person opened or closed meanwhile,
        /// and their own folds, stand as they left them. After, they keep the folds of the ones they replace, and the
        /// person's own folds are laid over them again, those unfolded or emptied let go.</summary>
        private void OnFoldsChanged(object? sender, EventArgs e)
        {
            if (!ReferenceEquals(sender, folds) || folds is null)
            {
                return;
            }
            IReadOnlyList<FoldRegion> found = folds.Folds;
            List<FoldRegion> own = [.. Decorations.FoldRegions.Where(r => r is { Kind: FoldKind.Own, Folded: true } && r.End > r.Start)];
            if (!FoldsFound)
            {
                FoldsFound = true;
                Dictionary<(int Start, int End), bool> meanwhile = [];
                foreach (FoldRegion region in Decorations.FoldRegions)
                {
                    if (region.Kind != FoldKind.Own)
                    {
                        meanwhile[(region.Start, region.End)] = region.Folded;
                    }
                }
                List<FoldRegion> first = [];
                foreach (FoldRegion region in found)
                {
                    bool isFolded = meanwhile.TryGetValue((region.Start, region.End), out bool toggled) ? toggled
                        : keptFolded is not null ? keptFolded(region)
                        : foldsByDefault(region.Kind);
                    first.Add(region with { Folded = isFolded });
                }
                if (keptFolded is null && own.Count == 0 && meanwhile.Count == 0)
                {
                    foldedByDefault = [.. first.Where(r => r.Folded).Select(r => (r.Start, r.End))];
                }
                // Only the own folds standing in the decorations now: the kept ones were consumed as they
                // were laid at opening, so one unfolded or moved since stays as the person left it.
                keptFolded = null;
                first.AddRange(own);
                first.Sort(static (a, b) => a.Start != b.Start ? a.Start.CompareTo(b.Start) : b.End.CompareTo(a.End));
                Decorations.SetFoldRegions(FoldList.Of(first));
                return;
            }
            List<int>? folded = null;
            foreach (FoldRegion region in Decorations.FoldRegions)
            {
                if (region.Folded && region.Kind != FoldKind.Own)
                {
                    (folded ??= []).Add(region.Start);
                }
            }
            FoldList regions = folded is null ? FoldList.Of(found) : FoldList.Of(found).FoldedAt(folded);
            if (own.Count == 0)
            {
                Decorations.SetFoldRegions(regions);
                return;
            }
            List<FoldRegion> withOwn = [.. regions, .. own];
            withOwn.Sort(static (a, b) => a.Start != b.Start ? a.Start.CompareTo(b.Start) : b.End.CompareTo(a.End));
            Decorations.SetFoldRegions(FoldList.Of(withOwn));
        }
    }
}
