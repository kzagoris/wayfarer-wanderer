// From Passenger 914d39e52 src/Passenger.App/Editors/ReleaseNotesView.cs, MIT (notices/Passenger/LICENSE): English alone
// (no language put in force to follow), Wayfarer's mark, and notes the build does not carry given as fetched from
// Wayfarer's GitHub releases, rendered in an editor tab of their own (EditorWindow.WhatsNew.cs).
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Passenger.Core;
using Passenger.Editor;
using WayfarerWanderer.App.Updates;
using EditorKeys = Passenger.Editor.EditorActions;

namespace WayfarerWanderer.App.Shell.Previews;

/// <summary>Release notes (What's New): Wayfarer's mark and the notes' title over their Markdown rendered
/// (<see cref="Markdown"/>), then each earlier version's of a patch release's minor version under its own heading, newest
/// first (<see cref="ReleaseNotes.Earlier"/>), laid as one page on the editor's ground. Its links open in the person's
/// browser through the window.</summary>
public sealed class ReleaseNotesView : ScrollViewer
{
    private readonly StackPanel page;

    protected override Type StyleKeyOverride => typeof(ScrollViewer);

    /// <param name="notes">The version's notes and the folder carrying them.</param>
    /// <param name="text">The version's notes as written: the carried file's, or those fetched from its GitHub release.</param>
    /// <param name="browse">Opens a link in the person's browser.</param>
    public ReleaseNotesView(ReleaseNotes notes, string text, Action<Uri> browse)
    {
        ArgumentNullException.ThrowIfNull(notes);
        Classes.Add(StyleClasses.Notes);
        Focusable = true;
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        page = new StackPanel { Classes = { StyleClasses.NotesPage } };
        List<Markdown.Block> blocks = [.. Markdown.Parse(text)];
        List<string> laid = [notes.Version];
        foreach (ReleaseNotes before in notes.Earlier())
        {
            if (before.Read() is { } earlier)
            {
                laid.Add(before.Version);
                blocks.AddRange([new Markdown.Rule(), new Markdown.Heading(1, ReleaseNotes.HeadingOf(before.Version)), .. Markdown.Parse(earlier)]);
            }
        }
        Versions = laid;
        Title = ReleaseNotes.HeadingOf(notes.Version);
        Image mark = new() { Classes = { StyleClasses.NotesMark }, Source = new Bitmap(AssetLoader.Open(new Uri("avares://WayfarerWanderer.App/Shell/Assets/wayfarer.png"))) };
        RenderOptions.SetBitmapInterpolationMode(mark, BitmapInterpolationMode.HighQuality);
        Grid hero = new() { Classes = { StyleClasses.NotesHero }, ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        hero.Children.Add(mark);
        string followed = laid.Count == 1 ? "Help › What's New shows these notes again."
            : $"{Plural.Listed([.. laid.Skip(1).Select(v => $"{v}'s")])} follow. Help › What's New shows these notes again.";
        hero.Children.Add(new StackPanel
        {
            [Grid.ColumnProperty] = 1,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock { Classes = { StyleClasses.NotesTitle }, Text = Title, TextWrapping = TextWrapping.Wrap },
                new TextBlock { Classes = { StyleClasses.NotesSubtitle }, Text = followed, TextWrapping = TextWrapping.Wrap },
            },
        });
        page.Children.Add(hero);
        Markdown.Render(blocks, page, browse);
        Content = page;
    }

    /// <summary>The page's heading: what the notes are of.</summary>
    public string Title { get; }

    /// <summary>The versions whose notes the page lays, in order: its own, then its minor version's earlier ones.</summary>
    public IReadOnlyList<string> Versions { get; }

    /// <summary>The notes' blocks of words, as drawn, in order.</summary>
    public IEnumerable<MarkdownText> Blocks => page.GetLogicalDescendants().OfType<MarkdownText>();

    /// <summary>Moves through the page by an editor's move, whichever keys the keymap gives it: a line start or the
    /// text's to its top, an end to its bottom, a page or a line up or down. True once taken.</summary>
    public bool Move(string action)
    {
        switch (action)
        {
            case EditorKeys.LineStart or EditorKeys.TextStart:
                ScrollToHome();
                return true;
            case EditorKeys.LineEnd or EditorKeys.TextEnd:
                ScrollToEnd();
                return true;
            case EditorKeys.PageUp:
                PageUp();
                return true;
            case EditorKeys.PageDown:
                PageDown();
                return true;
            case EditorKeys.Up or EditorKeys.ScrollUp:
                LineUp();
                return true;
            case EditorKeys.Down or EditorKeys.ScrollDown:
                LineDown();
                return true;
            default:
                return false;
        }
    }

    /// <summary>What the page says under its heading, a block a line.</summary>
    public string Text => string.Join('\n', Blocks.Select(b => b.Shown));
}
