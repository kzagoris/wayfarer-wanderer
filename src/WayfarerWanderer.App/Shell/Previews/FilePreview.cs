using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Passenger.Core;
using Passenger.Editor;
using Passenger.Text;

namespace WayfarerWanderer.App.Shell.Previews;

/// <summary>A file's preview beside its editor (a Markdown file's, an SVG's, an HTML file's), as 914d39e52's previews follow
/// their file: given the text as the editor has it, drawn at once and again as typing pauses, what it draws read off the
/// window's thread and landing only while it is still the text's latest. What Wayfarer draws itself runs nothing of the
/// file's and fetches nothing: its pictures are files inside the open folder alone (<see cref="ImageFile"/>). An HTML
/// file's page alone runs, in the system's web view, and only in a folder trusted (<see cref="HtmlPreview"/>).</summary>
public abstract class FilePreview : Border
{
    /// <summary>How long typing pauses before the preview is drawn again.</summary>
    public static readonly TimeSpan TypingPause = TimeSpan.FromMilliseconds(250);

    /// <summary>The most a picture's file may be for a preview to read it.</summary>
    private const long PictureLimit = 32 * 1024 * 1024;

    private static readonly string[] PictureTypes = [".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp", ".ico"];

    private readonly Debounce typing;
    private int asked;

    protected FilePreview()
    {
        Focusable = true;
        typing = new Debounce(TypingPause, DrawAsync);
    }

    /// <summary>The text it shows, null for none.</summary>
    public TextDocument? Document { get; private set; }

    /// <summary>The file it shows, null for none.</summary>
    public string? Path { get; private set; }

    /// <summary>The open folder, which the pictures it draws are inside; null for none open.</summary>
    public string? Root { get; private set; }

    /// <summary>How many times it has drawn the text, for a test to wait on.</summary>
    public int Drawn { get; private set; }

    /// <summary>A link to the web clicked: the window opens it in the person's browser.</summary>
    public event EventHandler<Uri>? WebLinkClicked;

    /// <summary>A link to a file clicked (its whole path): the window opens it.</summary>
    public event EventHandler<string>? FileLinkClicked;

    /// <summary>Follows a file's text, or none: drawn at once where it is another, then again as its typing pauses.</summary>
    public void Follow(TextDocument? document, string? path, string? root)
    {
        if (ReferenceEquals(document, Document) && path == Path && root == Root)
        {
            return;
        }
        if (Document is { } before)
        {
            before.Changed -= OnChanged;
        }
        typing.Stop();
        Document = document;
        Path = path;
        Root = root;
        asked++;
        // Another file's page never stays to be clicked with links read from this one's folder: an invalid edit of the same
        // file keeps its last page, another file starts on none.
        Clear();
        if (document is null)
        {
            return;
        }
        document.Changed += OnChanged;
        IdeErrors.Observe(DrawAsync());
    }

    private void OnChanged(object? sender, DocumentChangedEventArgs e) => typing.Restart();

    /// <summary>Draws the text now, as it stands.</summary>
    public Task DrawNowAsync()
    {
        typing.Stop();
        return DrawAsync();
    }

    private async Task DrawAsync()
    {
        if (Document is not { } document || Path is not { } path)
        {
            return;
        }
        int ask = ++asked;
        TextSnapshot text = document.Snapshot;
        await DrawAsync(text, path, () => ask == asked);
        if (ask == asked)
        {
            Drawn++;
        }
    }

    /// <summary>Draws a text of the file, read off the window's thread; <paramref name="current"/> says, back on the window's
    /// thread, whether it is still the text to show.</summary>
    protected abstract Task DrawAsync(TextSnapshot text, string path, Func<bool> current);

    /// <summary>Shows nothing: the preview follows no file.</summary>
    protected abstract void Clear();

    /// <summary>Hands a link clicked to the window: a web address, a file beside the page's (its whole path), or a heading
    /// of the page itself (<paramref name="heading"/>, which scrolls to it).</summary>
    protected void Open(Uri link, Action<string>? heading = null)
    {
        if (link.IsAbsoluteUri)
        {
            WebLinkClicked?.Invoke(this, link);
            return;
        }
        string written = Uri.UnescapeDataString(link.OriginalString);
        if (written.StartsWith('#'))
        {
            heading?.Invoke(written[1..]);
            return;
        }
        int hash = written.IndexOf('#');
        string target = hash >= 0 ? written[..hash] : written;
        string fragment = hash >= 0 ? written[hash..] : string.Empty;
        if (FileOf(target, forClick: true) is { } file)
        {
            FileLinkClicked?.Invoke(this, fragment.Length > 0 && ToolWindows.LinkedLines.OfFragment(fragment) is not null ? $"{file}{fragment}" : file);
        }
    }

    /// <summary>Hands a file to the window to open, by its whole path.</summary>
    protected void OpenFile(string path) => FileLinkClicked?.Invoke(this, path);

    /// <summary>The whole path a target written in the file names, from its folder (or from the open folder's root, a slash
    /// first); null for none, or one outside the open folder.</summary>
    protected string? FileOf(string written, bool forClick = false)
    {
        if (Path is not { } path || written.Length == 0 || written.Contains('\0'))
        {
            return null;
        }
        try
        {
            string from = written.StartsWith('/') && Root is { } root ? root : System.IO.Path.GetDirectoryName(path)!;
            string file = System.IO.Path.GetFullPath(System.IO.Path.Combine(from, written.TrimStart('/').Replace('/', System.IO.Path.DirectorySeparatorChar)));
            // Clicks resolve links and junctions off the UI thread in OpenLinkedFileAsync. Pictures are read here.
            return Root is null || PathNames.Within(file, Root)
                && (forClick || PathNames.Within(PathNames.Canonical(file), PathNames.Canonical(Root))) ? file : null;
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    /// <summary>The picture file an image's target names where the preview draws it: inside the open folder, of a picture
    /// type, and there; else null, the image drawn as its words.</summary>
    protected string? ImageFile(string target) =>
        MarkdownPage.Local(target) is { } written && FileOf(Uri.UnescapeDataString(written.Split('#', '?')[0])) is { } file
        && PictureTypes.Contains(System.IO.Path.GetExtension(file), StringComparer.OrdinalIgnoreCase) && File.Exists(file)
            ? file
            : null;

    /// <summary>A picture's file decoded off the window's thread, null where it could not be read.</summary>
    protected static Task<Bitmap?> LoadPicture(string file) => BackgroundWork.Run<Bitmap?>(() =>
    {
        try
        {
            if (new FileInfo(file).Length > PictureLimit)
            {
                return null;
            }
            using FileStream stream = File.OpenRead(file);
            return new Bitmap(stream);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or NotSupportedException)
        {
            return null;
        }
    });
}
