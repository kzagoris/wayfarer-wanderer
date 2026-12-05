using System.ComponentModel;
using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Passenger.Core;

namespace WayfarerWanderer.App.Mcp;

/// <summary>The app_ tools for Wayfarer's own windows (app ide): its windows, their visual trees and pictures of them.
/// Wayfarer runs no Avalonia app of the agent's, so ide is the only app they take.</summary>
public sealed partial class WayfarerTools
{
    /// <summary>What app names: Wayfarer's own windows, and nothing else in this build.</summary>
    internal const string OwnWindows = "ide";
    private const string Ide = OwnWindows;

    [McpServerTool(Name = McpTools.AppWindows, Title = "The app's windows", ReadOnly = true), Description(
        "The windows of the app: each one's @N, type, title, size in units, pixels a unit, whether active and shown, and a " +
        "popup's owner. Every app_ tool's app is ide, for Wayfarer's own windows (the default); its window @N, type or " +
        "\"title\", by default the first.")]
    public Task<IReadOnlyList<AppWindowInfo>> AppWindowsList(string? app = null, CancellationToken cancel = default) => OnUi(cancel, () =>
    {
        IdeAsked(app);
        IReadOnlyList<TopLevel> shown = Windows();
        return Task.FromResult<IReadOnlyList<AppWindowInfo>>([.. shown.Select((top, at) => new AppWindowInfo(
            $"@{at + 1}", top.GetType().Name, top.Name, (top as Window)?.Title, top.ClientSize.Width, top.ClientSize.Height,
            top.RenderScaling, (top as Window)?.IsActive ?? false, top.IsVisible,
            (top as Window)?.Owner is Window owner ? $"@{IndexOf(shown, owner)}" : null))]);
    });

    [McpServerTool(Name = McpTools.AppTree, Title = "The app's visual tree", ReadOnly = true), Description(
        "The app's visual tree, a level a line: each element's type, #name, .classes, \"text\" it shows, box in its window's " +
        "units (x,y widthxheight), and [hidden], [disabled], [focused]. A template's parts are left out (what they hold comes " +
        "up a level) unless templates is true. depth levels deep (12 by default); filter lists only the elements whose type, " +
        "name or text holds it.")]
    public Task<string> AppTree(
        string? app = null,
        string? window = null,
        string? filter = null,
        int? depth = null,
        bool templates = false,
        CancellationToken cancel = default) => OnUi(cancel, () =>
    {
        IdeAsked(app);
        IReadOnlyList<TopLevel> tops = window is null ? Windows() : [WindowNamed(window)];
        List<string> lines = [];
        foreach (TopLevel top in tops)
        {
            lines.Add($"{Described(top, top)} @{IndexOf(Windows(), top)}");
            Walk(top, top, 1);
        }
        int kept = AgentAnswers.LinesWithin(lines, AgentAnswers.MostCharacters - WordsRoom);
        string text = string.Join('\n', lines.Take(kept));
        return Task.FromResult(kept < lines.Count ? $"{text}\n{AgentAnswers.More(lines.Count - kept, "element", "window, filter or a smaller depth narrows them")}" : text);

        void Walk(Visual parent, TopLevel top, int level)
        {
            if (level > (depth ?? 12))
            {
                return;
            }
            foreach (Visual child in parent.GetVisualChildren())
            {
                bool part = !templates && child is StyledElement { TemplatedParent: not null };
                if (!part)
                {
                    string line = Described(child, top);
                    if (filter is null || line.Contains(filter, StringComparison.OrdinalIgnoreCase))
                    {
                        lines.Add(filter is null ? $"{new string(' ', 2 * level)}{line}" : line);
                    }
                }
                if (child.IsVisible || filter is not null)
                {
                    Walk(child, top, part ? level : level + 1);
                }
            }
        }
    });

    /// <summary>An element as app_tree writes it.</summary>
    private static string Described(Visual element, TopLevel top)
    {
        StringBuilder line = new(element.GetType().Name);
        if (element is StyledElement { Name: { Length: > 0 } name })
        {
            line.Append('#').Append(name);
        }
        if (element is StyledElement styled)
        {
            foreach (string named in styled.Classes.Where(c => !c.StartsWith(':')))
            {
                line.Append('.').Append(named);
            }
        }
        if (TextOf(element) is { Length: > 0 } text)
        {
            line.Append(" \"").Append(AgentAnswers.Cut(text.ReplaceLineEndings(" "), 80)).Append('"');
        }
        if (element != top && element.TranslatePoint(new Point(0, 0), top) is Point at)
        {
            line.Append(CultureInfo.InvariantCulture, $" ({at.X:0.#},{at.Y:0.#} {element.Bounds.Width:0.#}x{element.Bounds.Height:0.#})");
        }
        if (!element.IsVisible)
        {
            line.Append(" [hidden]");
        }
        if (element is InputElement { IsEffectivelyEnabled: false })
        {
            line.Append(" [disabled]");
        }
        if (element is InputElement { IsFocused: true })
        {
            line.Append(" [focused]");
        }
        return line.ToString();
    }

    /// <summary>The text an element shows itself, if any.</summary>
    private static string? TextOf(Visual element) => element switch
    {
        TextBlock block => block.Text,
        TextBox box => box.Text,
        Window top => top.Title,
        HeaderedContentControl { Header: string header } => header,
        ContentControl { Content: string content } => content,
        MenuItem { Header: string header } => header,
        _ => null,
    };

    [McpServerTool(Name = McpTools.AppScreenshot, Title = "A picture of the app", ReadOnly = true), Description(
        "A PNG of an app window as the app draws it, hidden, off-screen or headless alike, at the window's scaling. Its text " +
        "maps its pixels to the window's units.")]
    public Task<CallToolResult> AppScreenshot(string? app = null, string? window = null, CancellationToken cancel = default) => OnUi(cancel, () =>
    {
        IdeAsked(app);
        TopLevel top = window is null ? Windows()[0] : WindowNamed(window);
        double scale = top.RenderScaling;
        byte[] png;
        int width;
        int height;
        using MemoryStream written = new();
        if (TryHeadlessFrame(top) is { } frame)
        {
            using (frame)
            {
                frame.Save(written, PngBitmapEncoderOptions.Default);
                (width, height) = (frame.PixelSize.Width, frame.PixelSize.Height);
                scale = width / Math.Max(1, top.ClientSize.Width);
            }
        }
        else
        {
            PixelSize size = PixelSize.FromSize(top.ClientSize, scale);
            using RenderTargetBitmap drawn = new(size, new Vector(96 * scale, 96 * scale));
            drawn.Render(top);
            drawn.Save(written, PngBitmapEncoderOptions.Default);
            (width, height) = (size.Width, size.Height);
        }
        png = written.ToArray();
        string text = string.Create(CultureInfo.InvariantCulture,
            $"{(top as Window)?.Title ?? top.GetType().Name}: {width}x{height} pixels, {scale:0.##} pixels a unit, so the pixel px,py is the window's point px/{scale:0.##}, py/{scale:0.##}");
        return Task.FromResult(new CallToolResult { Content = [ImageContentBlock.FromBytes(png, "image/png"), new TextContentBlock { Text = text }] });
    });

    /// <summary>The frame a headless window last drew, where Avalonia runs headless; null on a real platform, where
    /// <see cref="RenderTargetBitmap"/> draws it.</summary>
    private static WriteableBitmap? TryHeadlessFrame(TopLevel top)
    {
        try
        {
            return top.CaptureRenderedFrame();
        }
        catch (Exception error) when (error is InvalidOperationException or NotSupportedException or InvalidCastException)
        {
            return null;
        }
    }

    /// <summary>Refuses an app other than Wayfarer's own windows.</summary>
    private static void IdeAsked(string? app)
    {
        if (app is not null && !app.Equals(Ide, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"app {app} is not one {Product.Name} looks at: ide, its own windows, is the only one in this build");
        }
    }

    /// <summary>Wayfarer's windows: this one first, then those it owns (dialogs), shown or not.</summary>
    private List<TopLevel> Windows() => [window, .. window.OwnedWindows];

    private static int IndexOf(IReadOnlyList<TopLevel> windows, TopLevel top)
    {
        for (int at = 0; at < windows.Count; at++)
        {
            if (ReferenceEquals(windows[at], top))
            {
                return at + 1;
            }
        }
        return 0;
    }

    /// <summary>A window by @N, type or "title".</summary>
    private TopLevel WindowNamed(string named)
    {
        List<TopLevel> all = Windows();
        string title = named.Trim('"');
        return named.StartsWith('@') && int.TryParse(named[1..], CultureInfo.InvariantCulture, out int at) && at >= 1 && at <= all.Count ? all[at - 1]
            : all.FirstOrDefault(w => w.GetType().Name.Equals(named, StringComparison.OrdinalIgnoreCase))
            ?? all.FirstOrDefault(w => (w as Window)?.Title?.Contains(title, StringComparison.OrdinalIgnoreCase) == true)
            ?? throw new ArgumentException($"No window is {named}: app_windows lists them");
    }
}

/// <summary>A window as app_windows lists it.</summary>
public sealed record AppWindowInfo(string Id, string Type, string? Name, string? Title, double Width, double Height, double Scaling, bool Active, bool Visible, string? Owner);
