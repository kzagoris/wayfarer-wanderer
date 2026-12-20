// From Passenger 914d39e52 src/Passenger.App/Editors/ReleaseNotesView.cs, MIT (notices/Passenger/LICENSE): English alone
// (no language put in force to follow), Wayfarer's mark, and notes the build does not carry given as fetched from
// Wayfarer's GitHub releases, rendered in an editor tab of their own (EditorWindow.WhatsNew.cs).
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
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
        : this(notes, text, browse, ReleaseVideo.Source) { }

    internal ReleaseNotesView(ReleaseNotes notes, string text, Action<Uri> browse,
        Func<string, string?, string?, Func<CancellationToken, Task<byte[]>>?> videoSource)
    {
        ArgumentNullException.ThrowIfNull(notes);
        Classes.Add(StyleClasses.Notes);
        Focusable = true;
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        page = new StackPanel { Classes = { StyleClasses.NotesPage } };
        List<Markdown.Block> blocks = [.. Markdown.Parse(text)];
        List<Markdown.Block> previous = [];
        List<string> laid = [notes.Version];
        foreach (ReleaseNotes before in notes.Earlier())
        {
            if (before.Read() is { } earlier)
            {
                laid.Add(before.Version);
                previous.AddRange([new Markdown.Rule(), new Markdown.Heading(1, ReleaseNotes.HeadingOf(before.Version)), .. Markdown.Parse(earlier)]);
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
        StackPanel heading = new()
        {
            [Grid.ColumnProperty] = 1,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock { Classes = { StyleClasses.NotesTitle }, Text = Title, TextWrapping = TextWrapping.Wrap },
            },
        };
        hero.Children.Add(heading);
        page.Children.Add(hero);
        bool highlights = AddHighlights(notes.Version, videoSource);
        if (!highlights)
        {
            heading.Children.Add(new TextBlock { Classes = { StyleClasses.NotesSubtitle }, Text = followed, TextWrapping = TextWrapping.Wrap });
            blocks.AddRange(previous);
        }
        Markdown.Render(blocks, page, browse);
        if (highlights && previous.Count > 0)
        {
            StackPanel older = new() { Spacing = 12 };
            Markdown.Render(previous, older, browse);
            page.Children.Add(new Expander { Header = "Previous releases", Content = older, HorizontalAlignment = HorizontalAlignment.Stretch });
        }
        Content = page;
    }

    private sealed record Manifest(string Version, Highlight[] Highlights);
    private sealed record Highlight(string Title, string Description, string Image, string? Video, string? FramesSha256);

    private static Stream? Resource(string name) =>
        typeof(ReleaseNotesView).Assembly.GetManifestResourceStream("Highlights/" + name);

    private bool AddHighlights(string version, Func<string, string?, string?, Func<CancellationToken, Task<byte[]>>?> videoSource)
    {
        using Stream? source = Resource("highlights.json");
        if (source is null)
        {
            return false;
        }
        Manifest? manifest;
        try
        {
            manifest = JsonSerializer.Deserialize<Manifest>(source, JsonSerializerOptions.Web);
        }
        catch (JsonException)
        {
            return false;
        }
        if (manifest?.Version != version || manifest.Highlights is not { Length: >= 1 and <= 3 })
        {
            return false;
        }
        StackPanel rows = new() { Spacing = 8 };
        foreach (Highlight item in manifest.Highlights)
        {
            if (item is null || string.IsNullOrWhiteSpace(item.Title) || string.IsNullOrWhiteSpace(item.Description))
            {
                continue;
            }
            using Stream? picture = Resource(item.Image);
            if (picture is null)
            {
                continue;
            }
            Bitmap bitmap;
            try
            {
                bitmap = new Bitmap(picture);
            }
            catch (Exception error) when (error is IOException or ArgumentException or InvalidOperationException or NotSupportedException)
            {
                continue;
            }
            Image image = new() { Source = bitmap, Stretch = Stretch.Uniform, MaxWidth = 340 };
            AutomationProperties.SetName(image, item.Title);
            RenderOptions.SetBitmapInterpolationMode(image, BitmapInterpolationMode.HighQuality);
            Border frame = new() { Child = image, CornerRadius = new CornerRadius(5), ClipToBounds = true };
            DockPanel row = new()
            {
                Children =
                {
                    frame,
                    new StackPanel
                    {
                        VerticalAlignment = VerticalAlignment.Center, Spacing = 6,
                        Children =
                        {
                            new TextBlock { Text = item.Title, FontSize = 17, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap },
                            new TextBlock { Text = item.Description, FontSize = 14, LineHeight = 21, TextWrapping = TextWrapping.Wrap },
                        },
                    },
                },
            };
            bool enlarged = false;
            if (item.Video is not null && videoSource(version, item.Video, item.FramesSha256) is { } load)
            {
                frame.Child = null;
                ScrollViewer viewport = new()
                {
                    Content = image,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                };
                frame.Child = viewport;
                StackPanel copy = (StackPanel)row.Children[1];
                copy.Children.Add(new ReleasePlayer(image, item.Title, load, large =>
                {
                    enlarged = large;
                    image.MaxWidth = large ? 720 : 340;
                    image.Width = large ? 720 : double.NaN;
                    viewport.HorizontalScrollBarVisibility = large ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
                    ArrangeRow(row.Bounds.Width);
                }));
            }
            row.SizeChanged += (_, e) => ArrangeRow(e.NewSize.Width);
            void ArrangeRow(double width)
            {
                bool narrow = enlarged || width < 550;
                DockPanel.SetDock(frame, narrow ? Dock.Top : Dock.Left);
                frame.Width = narrow ? double.NaN : Math.Min(340, width * 0.46);
                frame.Margin = narrow ? new Thickness(0, 0, 0, 10) : new Thickness(0, 0, 24, 0);
                frame.HorizontalAlignment = HorizontalAlignment.Left;
            }
            rows.Children.Add(row);
            rows.Children.Add(new Border { Classes = { StyleClasses.MdRule } });
        }
        if (rows.Children.Count == 0)
        {
            return false;
        }
        TextBlock full = Section("Full release notes");
        Button jump = new() { Classes = { StyleClasses.Link }, Content = "Full release notes ↓", HorizontalAlignment = HorizontalAlignment.Right };
        jump.Click += (_, _) => Offset = new Vector(0, full.Bounds.Y + page.Margin.Top);
        page.Children.Add(new DockPanel { Children = { Section("Highlights"), jump } });
        page.Children.Add(rows);
        page.Children.Add(full);
        return true;

        static TextBlock Section(string title) => new() { Text = title, FontSize = 20, FontWeight = FontWeight.Bold };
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
