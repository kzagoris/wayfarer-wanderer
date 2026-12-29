// From Passenger 7894717d5 src/Passenger.App/Editors/ServedPage.cs, MIT (notices/Passenger/LICENSE): served on every
// system by a server of Wayfarer's own on loopback (PageServer.cs), where upstream answers WebView2's requests and gives
// the other systems' web views the page's folder by its file address, which reads any file of the machine; so the address
// is the server's with a secret of the page's own, what is served is the open folder's rather than the page's folder's, and
// .gitignore is asked of git as a file is asked for, by the work tree holding it. English literals.
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Passenger.Core;
using Passenger.Vcs;

namespace WayfarerWanderer.App.Shell.Previews;

/// <summary>An HTML file's page as Wayfarer serves it to the system's web view: the page stands at its place in the open
/// folder with the editor's text as it is now, under a secret made anew each time the page is given
/// (<see cref="Address"/>), so nothing else on the machine can guess it. Every other address is answered only with a file
/// of the open folder (links resolved) that the page's scripts may read: never one whose name or a folder's on its way
/// begins with a dot (.env, .git), nor one .gitignore leaves out, nor one of a folder not trusted, each refused saying why
/// (<see cref="Refused"/>); and nothing at all once the page or the open folder is trusted no more
/// (<see cref="Trusted(string, string?)"/>). A page of a file outside the open folder is given no file
/// beside it.</summary>
public sealed class ServedPage
{
    private readonly string path;
    private readonly string? root;
    private readonly string page;
    private readonly string? folder;
    private readonly byte[] text;
    private readonly Uri server;
    private readonly string secret = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));

    /// <summary>How long what git said is taken for so: a page's files are asked for together, and one made later may be
    /// ignored too.</summary>
    private static readonly TimeSpan Fresh = TimeSpan.FromSeconds(2);

    /// <summary>What .gitignore leaves out by the work tree asked, each asked of git once for the files a page asks for
    /// together; null where git could not say.</summary>
    private readonly ConcurrentDictionary<string, (long Asked, Lazy<Task<IReadOnlyList<string>?>> Said)> leftOut = new(PathNames.Comparer);

    private readonly CancellationTokenSource ended = new();

    /// <summary>The page of the file at <paramref name="path"/>, its text <paramref name="html"/>, on
    /// <paramref name="server"/> (its scheme, host and port), with the files of <paramref name="root"/>, the open folder.
    /// Asks the disk, so off the window's thread.</summary>
    public ServedPage(string path, string html, string? root, Uri server)
    {
        (this.path, this.root) = (path, root);
        page = PathNames.Canonical(path);
        folder = root is not null && PathNames.Canonical(root) is var open && PathNames.IsUnder(page, open) ? open : null;
        text = Encoding.UTF8.GetBytes(html);
        this.server = server;
        string below = folder is null ? Path.GetFileName(page) : Slashed(page, folder);
        Address = new Uri(server, $"/{secret}/{string.Join('/', below.Split('/').Select(Uri.EscapeDataString))}");
    }

    /// <summary>Whether a page is shown with its scripts, the open folder's files served to it: the page's path is trusted, the
    /// place its links lead to, and the open folder, where there is one. Asks the disk, so off the window's thread.</summary>
    internal static bool Trusted(string path, string? root) => WorkspaceTrust.Trusts(path) && WorkspaceTrust.Trusts(PathNames.Canonical(path))
        && (root is null || WorkspaceTrust.Trusts(root) && WorkspaceTrust.Trusts(PathNames.Canonical(root)));

    /// <summary>Whether the page is still trusted, and where its links led as it was given.</summary>
    private bool IsTrusted => WorkspaceTrust.Trusts(page) && (folder is null || WorkspaceTrust.Trusts(folder)) && Trusted(path, root);

    /// <summary>Where the web view is sent for the page.</summary>
    public Uri Address { get; }

    /// <summary>Whether the web view has asked for the page and been given it.</summary>
    public bool Given { get; private set; }

    /// <summary>Ends what the page still waits for, its gits with it: another page is given, or none.</summary>
    public void End() => ended.Cancel();

    /// <summary>A file the page asked for and was refused, with why; raised as the request is answered, on the server's
    /// thread.</summary>
    public event EventHandler<string>? Refused;

    /// <summary>Whether an address is on this page's server.</summary>
    public bool Serves(Uri address) => address.IsAbsoluteUri && address.Scheme == server.Scheme && address.Port == server.Port
        && string.Equals(address.Host, server.Host, StringComparison.OrdinalIgnoreCase);

    /// <summary>The file of the open folder an address of this server names, whether or not it is there: under the page's
    /// secret from the open folder, and from the server's root (<c>/style.css</c>) from the page's own folder; null for an
    /// address elsewhere, or a place outside the open folder. Asks the disk where links lead.</summary>
    public string? FileOf(Uri address) => Serves(address) && Named(address) is { } file && (IsPage(file) || Inside(file)) ? file : null;

    /// <summary>An address of this server as the person is shown it: its path without the page's secret.</summary>
    public string Shown(Uri address) => Uri.UnescapeDataString(address.AbsolutePath).Replace($"/{secret}/", "/", StringComparison.Ordinal);

    private bool IsPage(string file) => PathNames.Same(file, page);

    private bool Inside(string file) => folder is not null && PathNames.IsUnder(file, folder);

    /// <summary>The place an address names, its links resolved, wherever that is; null for none, and for one never asked of the
    /// disk (<see cref="InsidePaths"/>).</summary>
    private string? Named(Uri address)
    {
        string named = Uri.UnescapeDataString(address.AbsolutePath);
        string start = $"/{secret}/";
        bool secretly = named.StartsWith(start, StringComparison.Ordinal);
        string below = secretly ? named[start.Length..] : named.TrimStart('/');
        // A colon on Windows names a file's other stream, which .gitignore's names never say.
        if (below.Length == 0 || below.Contains('\0') || OperatingSystem.IsWindows() && below.Contains(':'))
        {
            return null;
        }
        return Path.GetDirectoryName(page) is { } beside ? InsidePaths.Resolved(Path.Join((secretly ? folder : null) ?? beside, below), folder ?? beside) : null;
    }

    /// <summary>Where an address without the secret, asked for by something this page gave (its referrer has the secret),
    /// stands under it: <c>/style.css</c>, which a page names from its site's root, is the file beside the page. Null for one
    /// that has the secret, or that nothing of this page's asked for.</summary>
    public Uri? Moved(Uri address, Uri? referrer) =>
        address.AbsolutePath.StartsWith($"/{secret}/", StringComparison.Ordinal) || referrer is null || !Serves(referrer)
            || !referrer.AbsolutePath.StartsWith($"/{secret}/", StringComparison.Ordinal)
            ? null
            : new Uri(new Uri(Address, "."), "." + address.PathAndQuery);

    /// <summary>What a request of an address is answered with: the page's own text for the page, a file of the open folder
    /// that is there and may be served, refused for one that may not, and for anything else that nothing is there.</summary>
    public async Task<PageAnswer> AnswerAsync(Uri address, CancellationToken cancel)
    {
        if (!Serves(address) || !address.AbsolutePath.StartsWith($"/{secret}/", StringComparison.Ordinal))
        {
            return PageAnswer.Missing;
        }
        if (!IsTrusted)
        {
            return PageAnswer.Forbidden;
        }
        if (Named(address) is not { } file)
        {
            return PageAnswer.Missing;
        }
        if (IsPage(file))
        {
            Given = true;
            return new PageAnswer(200, null, text, "text/html; charset=utf-8");
        }
        if (await WhyNotServedAsync(file, cancel) is { } why)
        {
            Refused?.Invoke(this, $"{(Inside(file) ? Slashed(file, folder!) : Uri.UnescapeDataString(address.AbsolutePath)[(secret.Length + 2)..])} {why}");
            return PageAnswer.Forbidden;
        }
        // Git may have taken a while.
        if (!IsTrusted || !WorkspaceTrust.Trusts(file))
        {
            return PageAnswer.Forbidden;
        }
        return File.Exists(file) ? new PageAnswer(200, file, null, TypeOf(file)) : PageAnswer.Missing;
    }

    /// <summary>Why a file is never served, as words after its name; null for one that is.</summary>
    public async Task<string?> WhyNotServedAsync(string file, CancellationToken cancel)
    {
        if (folder is null)
        {
            return "as the page is not in the open folder";
        }
        if (!Inside(file))
        {
            return "as it is outside the open folder";
        }
        string[] names = Slashed(file, folder).Split('/');
        for (int i = 0; i < names.Length; i++)
        {
            if (names[i].StartsWith('.'))
            {
                return i == names.Length - 1 ? "as its name begins with a dot" : $"as it is in {string.Join('/', names[..(i + 1)])}, whose name begins with a dot";
            }
        }
        // A folder in a trusted one may be one the person said not to trust; nor is git run in it.
        if (!WorkspaceTrust.Trusts(file))
        {
            return "as its folder is not trusted";
        }
        // A work tree inside another (a submodule, a clone) has its own .gitignore, and may be left out whole by the outer's.
        foreach (string tree in WorkspaceTrust.WorkTreeTops(Path.GetDirectoryName(file)!))
        {
            string asked = PathNames.IsUnder(folder, tree) ? folder : tree;
            IReadOnlyList<string>? without = await leftOut.AddOrUpdate(asked, Ask, (at, had) => Stopwatch.GetElapsedTime(had.Asked) < Fresh ? had : Ask(at)).Said.Value.WaitAsync(cancel);
            if (without is null)
            {
                return "as git could not say what .gitignore leaves out";
            }
            if (without.Any(left => PathNames.Within(file, left)))
            {
                return "as .gitignore leaves it out";
            }
        }
        return null;

        (long, Lazy<Task<IReadOnlyList<string>?>>) Ask(string at) => (Stopwatch.GetTimestamp(), new(() => LeftOutUnderAsync(at, ended.Token)));
    }

    /// <summary>What .gitignore leaves out below a folder of a work tree, as its repository's git says; null where git is not
    /// there or could not say, so nothing of it is served.</summary>
    private static async Task<IReadOnlyList<string>?> LeftOutUnderAsync(string folder, CancellationToken ended)
    {
        try
        {
            GitLookup found = await Git.OpenAsync(folder, ended);
            if (found.Tree is { } git)
            {
                return await git.LeftOutUnderAsync(folder, ended);
            }
            IdeErrors.Write($"The HTML preview serves nothing below {folder}, as git could not open its repository: {found.Refused?.English}");
        }
        catch (Exception error) when (error is InvalidOperationException or IOException)
        {
            IdeErrors.Write($"The HTML preview serves nothing below {folder}, as git could not say what .gitignore leaves out: {error.Message}");
        }
        return null;
    }

    private static string Slashed(string file, string folder) => PathNames.Slashed(PathNames.Below(file, folder).ToString());

    /// <summary>The media type a file is served as, from its extension; plain bytes for one not
    /// known, which the web view is never left to guess.</summary>
    public static string TypeOf(string file) => Path.GetExtension(file).ToLowerInvariant() switch
    {
        ".html" or ".htm" => "text/html",
        ".xhtml" => "application/xhtml+xml",
        ".css" => "text/css",
        ".js" or ".mjs" or ".cjs" => "text/javascript",
        ".json" or ".map" => "application/json",
        ".webmanifest" => "application/manifest+json",
        ".wasm" => "application/wasm",
        ".xml" => "application/xml",
        ".txt" => "text/plain",
        ".csv" => "text/csv",
        ".vtt" => "text/vtt",
        ".svg" => "image/svg+xml",
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".gif" => "image/gif",
        ".webp" => "image/webp",
        ".avif" => "image/avif",
        ".bmp" => "image/bmp",
        ".ico" => "image/x-icon",
        ".woff" => "font/woff",
        ".woff2" => "font/woff2",
        ".ttf" => "font/ttf",
        ".otf" => "font/otf",
        ".mp4" => "video/mp4",
        ".webm" => "video/webm",
        ".ogv" => "video/ogg",
        ".mp3" => "audio/mpeg",
        ".ogg" or ".oga" => "audio/ogg",
        ".wav" => "audio/wav",
        ".pdf" => "application/pdf",
        _ => "application/octet-stream",
    };
}

/// <summary>What a request on the page's host is answered with: its status, the file whose bytes are sent or the page's own
/// text, and the media type said; null where nothing is sent.</summary>
public readonly record struct PageAnswer(int Status, string? File, byte[]? Text, string? Type)
{
    /// <summary>The answer for an address with nothing there.</summary>
    public static PageAnswer Missing { get; } = new(404, null, null, null);

    /// <summary>The answer for a file the page may not have.</summary>
    public static PageAnswer Forbidden { get; } = new(403, null, null, null);

    /// <summary>The status's words.</summary>
    public string Reason => Status switch
    {
        200 => "OK",
        403 => "Forbidden",
        _ => "Not Found",
    };

    /// <summary>The headers sent, each read again at every request, so a page given again or a file changed on disk is
    /// never taken from a cache.</summary>
    public string Headers => Type is null ? "Cache-Control: no-store" : $"Content-Type: {Type}\r\nCache-Control: no-store";

    /// <summary>The bytes sent, read from the file as it is now; null for none. A file shares every access, so the person
    /// can write, rename or delete it while it is read.</summary>
    /// <exception cref="IOException">It cannot be read, or is no longer where it was allowed to be read.</exception>
    public Stream? Open() => Text is { } page ? new MemoryStream(page, writable: false) : File is { } file ? Opened(file) : null;

    /// <summary>A file by its canonical path, read only where it is still that file once open: a folder on its way may have
    /// become a link since it was allowed. One of no length is never opened: a pipe is one, and would hold its
    /// reader.</summary>
    internal static Stream Opened(string file)
    {
        if (new FileInfo(file).Length == 0)
        {
            return new MemoryStream();
        }
        FileStream stream = new(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (PathNames.Same(PathNames.Canonical(file), file))
        {
            return stream;
        }
        stream.Dispose();
        throw new IOException($"{file} is a link now");
    }
}
