// Adapted from Passenger 91ab762a src/Passenger.App/Mcp/PassengerTools.App.cs and src/Passenger.Inspector/Driver.cs, MIT (notices/Passenger/LICENSE).
using System.Collections;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.VisualTree;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Passenger.Core;
using Passenger.Editor;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App.Mcp;

/// <summary>The app_ tools for Wayfarer's own windows (<c>ide</c>) and launched Swing/JavaFX programs (<c>run</c>,
/// <c>debug</c> via <see cref="JvmUiInspector"/>): windows, visual trees, screenshots, and clicks, typing, keys and
/// scrolling. Wayfarer's own Settings, trust UI, confirmation dialogs and agent permission prompts stay protected
/// (<see cref="EditorWindow.KeptFromAgents"/>).</summary>
public sealed partial class WayfarerTools
{
    /// <summary>What names Wayfarer's own windows.</summary>
    internal const string OwnWindows = "ide";
    private const string Ide = OwnWindows;
    private const string RunApp = "run";
    private const string DebugApp = "debug";

    /// <summary>The window's input root, which raw input names and Avalonia 12 keeps internal (its presentation source).</summary>
    private static readonly PropertyInfo? InputRootProperty = typeof(TopLevel).GetProperty("InputRoot", BindingFlags.NonPublic | BindingFlags.Instance);

    /// <summary>Avalonia's MediaContext instance property and its drawn top-levels table, so open popups are seen too.</summary>
    private static readonly PropertyInfo? MediaContextInstance = typeof(Visual).Assembly.GetType("Avalonia.Media.MediaContext")
        ?.GetProperty("Instance", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
    private static readonly FieldInfo? MediaContextTopLevels = typeof(Visual).Assembly.GetType("Avalonia.Media.MediaContext")
        ?.GetField("_topLevels", BindingFlags.Instance | BindingFlags.NonPublic);

    /// <summary>Each Avalonia key's physical key on a QWERTY keyboard.</summary>
    private static readonly Lazy<Dictionary<Key, PhysicalKey>> PhysicalKeys = new(() =>
    {
        Dictionary<Key, PhysicalKey> keys = [];
        foreach (PhysicalKey physical in Enum.GetValues<PhysicalKey>())
        {
            if (physical != PhysicalKey.None)
            {
                keys.TryAdd(physical.ToQwertyKey(), physical);
            }
        }
        return keys;
    });

    /// <summary>Stable ids handed out to visuals for this connection, so an @id printed by app_windows or app_tree can be
    /// passed straight back to app_click, app_type, app_key or app_scroll.</summary>
    private readonly ConditionalWeakTable<Visual, StrongBox<long>> elementIds = [];
    private readonly Dictionary<long, WeakReference<Visual>> elementsById = [];
    private long nextElementId;

    private readonly IInputDevice agentMouse = RawInputBridge.CreateMouseDevice();
    private readonly Stopwatch inputClock = Stopwatch.StartNew();

    /// <summary>Moved on a second a click, so a click is never the second of a double click with the one before it.</summary>
    private ulong clickApart;

    private ulong InputNow => (ulong)inputClock.ElapsedMilliseconds + clickApart;

    [McpServerTool(Name = McpTools.AppWindows, Title = "The app's windows", ReadOnly = true), Description(
        "The windows of the app: each one's @N, type, title, size in units, pixels a unit, whether active and shown, and a " +
        "popup's owner. Every app_ tool's app is ide (Wayfarer's own windows, the default), run (a Swing/JavaFX program under " +
        "Run) or debug (one under Debug); its window @N, type or \"title\", by default the first.")]
    public async Task<IReadOnlyList<AppWindowInfo>> AppWindowsList(string? app = null, CancellationToken cancel = default)
    {
        if (await ResolveInspectorAsync(app, cancel) is { } inspector)
        {
            JsonElement reply = await inspector.RequestAsync("windows", null, cancel);
            List<AppWindowInfo> infos = [];
            if (reply.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement item in reply.EnumerateArray())
                {
                    infos.Add(new AppWindowInfo(
                        JsonMembers.Text(item, "id") ?? "@1",
                        JsonMembers.Text(item, "type") ?? "Window",
                        JsonMembers.Text(item, "name"),
                        JsonMembers.Text(item, "title"),
                        Math.Round(JsonDouble(item, "width", 0), 2),
                        Math.Round(JsonDouble(item, "height", 0), 2),
                        JsonDouble(item, "scale", 1),
                        JsonBool(item, "active"),
                        JsonBool(item, "visible"),
                        JsonMembers.Text(item, "owner")));
                }
            }
            return infos;
        }
        return await OnUi(cancel, () =>
        {
            IReadOnlyList<TopLevel> shown = Windows();
            return Task.FromResult<IReadOnlyList<AppWindowInfo>>([.. shown.Select(top => new AppWindowInfo(
                IdTag(top), top.GetType().Name, top.Name, (top as Window)?.Title,
                Math.Round(top.ClientSize.Width, 2), Math.Round(top.ClientSize.Height, 2),
                top.RenderScaling, top is WindowBase { IsActive: true }, top.IsVisible,
                OwnerOf(top) is { } owner ? IdTag(owner) : null))]);
        });
    }

    [McpServerTool(Name = McpTools.AppTree, Title = "The app's visual tree", ReadOnly = true), Description(
        "The app's visual tree, a level a line: each element's type, #name, .classes, \"text\" it shows, @id, box in its " +
        "window's units (x,y widthxheight), and [hidden], [disabled], [focused]. A template's parts are left out (what they " +
        "hold comes up a level) unless templates is true. control starts the tree at an element, depth levels deep (12 by " +
        "default); filter lists only the elements whose type, name, classes, id or text holds it.")]
    public async Task<string> AppTree(
        string? app = null,
        string? window = null,
        string? control = null,
        string? filter = null,
        int? depth = null,
        bool templates = false,
        CancellationToken cancel = default)
    {
        if (await ResolveInspectorAsync(app, cancel) is { } inspector)
        {
            JsonElement reply = await inspector.RequestAsync("tree", new Dictionary<string, object?>
            {
                ["window"] = window,
                ["control"] = control,
                ["filter"] = filter,
                ["depth"] = depth ?? 12,
            }, cancel);
            string raw = reply.ValueKind == JsonValueKind.String ? reply.GetString() ?? string.Empty : string.Empty;
            string[] lines = raw.Length == 0 ? [] : raw.Split('\n');
            int kept = AgentAnswers.LinesWithin(lines, AgentAnswers.MostCharacters - WordsRoom);
            string text = string.Join('\n', lines.Take(kept));
            return kept < lines.Length ? $"{text}\n{AgentAnswers.More(lines.Length - kept, "element", "window, filter or a smaller depth narrows them")}" : text;
        }
        return await OnUi(cancel, () =>
        {
            IReadOnlyList<TopLevel> tops = window is null ? Windows() : [WindowNamed(window)];
            List<string> lines = [];
            if (control is { Length: > 0 } query)
            {
                (TopLevel owner, Visual chosen) = FindControl(tops, query, templates);
                lines.Add(Described(chosen, owner));
                Walk(chosen, owner, 1);
            }
            else
            {
                foreach (TopLevel top in tops)
                {
                    lines.Add(Described(top, top));
                    Walk(top, top, 1);
                }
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
    }

    [McpServerTool(Name = McpTools.AppScreenshot, Title = "A picture of the app", ReadOnly = true), Description(
        "A PNG of an app window as the app draws it, hidden, off-screen or headless alike, at the window's scaling. Its text " +
        "maps its pixels to the window's units.")]
    public async Task<CallToolResult> AppScreenshot(string? app = null, string? window = null, CancellationToken cancel = default)
    {
        if (await ResolveInspectorAsync(app, cancel) is { } inspector)
        {
            JsonElement reply = await inspector.RequestAsync("screenshot", new Dictionary<string, object?> { ["window"] = window }, cancel);
            string b64 = JsonMembers.Text(reply, "png") ?? throw new InvalidOperationException("The launched JVM's UI inspector returned no PNG image.");
            byte[] png = Convert.FromBase64String(b64);
            int width = (int)Math.Round(JsonDouble(reply, "width", 1));
            int height = (int)Math.Round(JsonDouble(reply, "height", 1));
            double scale = JsonDouble(reply, "scale", 1);
            string label = window ?? app!;
            string text = string.Create(CultureInfo.InvariantCulture,
                $"{label}: {width}x{height} pixels, {scale:0.##} pixels a unit, so the pixel px,py is the window's point px/{scale:0.##}, py/{scale:0.##}");
            return new CallToolResult { Content = [ImageContentBlock.FromBytes(png, "image/png"), new TextContentBlock { Text = text }] };
        }
        return await OnUi(cancel, () =>
        {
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
    }

    [McpServerTool(Name = McpTools.AppClick, Title = "Click in the app", Destructive = true), Description(
        "Clicks as a mouse would (button left, right or middle; count 2 a double click), through the window's own input, " +
        "handlers, commands and focus all running: at control's centre (or x,y from its top left), or x,y in the window, " +
        "neither bringing it forward nor moving the real pointer, holding modifiers. Hidden, disabled, out-of-view, covered " +
        "or protected elements (Settings, trust UI, confirmation dialogs and agent prompts) are refused.")]
    public async Task<string> AppClick(
        string? app = null,
        string? control = null,
        double? x = null,
        double? y = null,
        string? window = null,
        string button = "left",
        int count = 1,
        IReadOnlyList<string>? modifiers = null,
        CancellationToken cancel = default)
    {
        if (await ResolveInspectorAsync(app, cancel) is { } inspector)
        {
            JsonElement reply = await inspector.RequestAsync("click", new Dictionary<string, object?>
            {
                ["control"] = control,
                ["x"] = x,
                ["y"] = y,
                ["window"] = window,
                ["button"] = button,
                ["count"] = count,
                ["modifiers"] = modifiers,
            }, cancel);
            return reply.ValueKind == JsonValueKind.String ? reply.GetString() ?? "Clicked" : "Clicked";
        }
        return await OnUi(cancel, () =>
        {
            (TopLevel top, Visual? element) = ResolveTarget(control, window, needsPoint: true, x, y);
            GuardTop(top, keys: false);
            GuardVisual(element);
            Point at = AimPoint(top, element, x, y, "click");
            RawInputModifiers held = HeldModifiers(modifiers);
            (RawPointerEventType down, RawPointerEventType up) = button.ToLowerInvariant() switch
            {
                "left" => (RawPointerEventType.LeftButtonDown, RawPointerEventType.LeftButtonUp),
                "right" => (RawPointerEventType.RightButtonDown, RawPointerEventType.RightButtonUp),
                "middle" => (RawPointerEventType.MiddleButtonDown, RawPointerEventType.MiddleButtonUp),
                _ => throw new ArgumentException($"A button is left, right or middle, not '{button}'"),
            };
            Visual? hit = top.InputHitTest(at, enabledElementsOnly: false) as Visual;
            GuardVisual(hit);
            if (element is not null && hit is not null && !Within(hit, element) && !Within(element, hit))
            {
                throw new InvalidOperationException($"{Called(element)} is covered at ({at.X:0.#},{at.Y:0.#}) by {Called(hit)}");
            }
            IInputRoot root = InputRootOf(top);
            clickApart += 1000;
            SendRaw(top, RawInputBridge.Pointer(agentMouse, InputNow, root, RawPointerEventType.Move, at, held));
            for (int i = 0; i < Math.Clamp(count, 1, 3) && top.PlatformImpl is not null; i++)
            {
                SendRaw(top, RawInputBridge.Pointer(agentMouse, InputNow, root, down, at, held));
                if (top.PlatformImpl is not null)
                {
                    SendRaw(top, RawInputBridge.Pointer(agentMouse, InputNow, root, up, at, held));
                }
            }
            Visual? took = element ?? hit;
            string verb = ClickedVerb(button, count);
            string what = element is not null ? Called(element) : string.Create(CultureInfo.InvariantCulture, $"({at.X:0.#},{at.Y:0.#})");
            string shows = TextOf(took ?? top) is { Length: > 0 } shown ? $", showing \"{AgentAnswers.Cut(shown.ReplaceLineEndings(" "), 80)}\"" : string.Empty;
            string focused = FocusedVisual(top) is { } focus ? $"; focus: {Called(focus)}" : string.Empty;
            return Task.FromResult($"{verb} {what}{shows}{focused}");
        });
    }

    [McpServerTool(Name = McpTools.AppType, Title = "Type into the app", Destructive = true), Description(
        "Types text as a keyboard would, a key at a time (a newline Enter, a tab Tab): into control, given the focus first " +
        "(a text box at its end), else into what has the focus; with replace, Select All first. Refused on Settings, trust " +
        "UI, confirmation dialogs and agent prompts.")]
    public async Task<string> AppType(
        string text,
        string? app = null,
        string? control = null,
        bool replace = false,
        string? window = null,
        CancellationToken cancel = default)
    {
        if (await ResolveInspectorAsync(app, cancel) is { } inspector)
        {
            JsonElement reply = await inspector.RequestAsync("type", new Dictionary<string, object?>
            {
                ["text"] = text ?? string.Empty,
                ["control"] = control,
                ["replace"] = replace,
                ["window"] = window,
            }, cancel);
            return reply.ValueKind == JsonValueKind.String ? reply.GetString() ?? "Typed" : "Typed";
        }
        return await OnUi(cancel, () =>
        {
            (TopLevel top, Visual? element) = ResolveTarget(control, window, needsPoint: false, null, null);
            GuardTop(top, keys: true);
            GuardVisual(element);
            (Visual? focused, bool gave) = FocusElement(top, element);
            GuardVisual(focused);
            if (replace)
            {
                PressKey(top, SelectAllChord());
            }
            else if (gave && focused is TextBox)
            {
                PressKey(top, EndChord());
            }
            TextElementEnumerator characters = StringInfo.GetTextElementEnumerator(text ?? string.Empty);
            while (characters.MoveNext())
            {
                string character = characters.GetTextElement();
                switch (character)
                {
                    case "\n" or "\r\n" or "\r":
                        PressKey(top, (Key.Enter, RawInputModifiers.None));
                        break;
                    case "\t":
                        PressKey(top, (Key.Tab, RawInputModifiers.None));
                        break;
                    default:
                        if (KeyOfChar(character) is { } key)
                        {
                            PressKey(top, key, character);
                        }
                        else if (top.PlatformImpl is not null)
                        {
                            SendRaw(top, RawInputBridge.Text(KeyboardDevice(), InputNow, InputRootOf(top), character));
                        }
                        break;
                }
            }
            Visual? nowFocused = FocusedVisual(top) ?? focused;
            string targetName = nowFocused is not null ? Called(nowFocused) : "the window, nothing having the focus";
            string shows = nowFocused is not null && TextOf(nowFocused) is { Length: > 0 } shown ? $", showing \"{AgentAnswers.Cut(shown.ReplaceLineEndings(" "), 80)}\"" : string.Empty;
            return Task.FromResult($"Typed {Plural.Of((text ?? string.Empty).Length, "character")} into {targetName}{shows}");
        });
    }

    [McpServerTool(Name = McpTools.AppKey, Title = "Press keys in the app", Destructive = true), Description(
        "Presses keys as a keyboard would, chords split by spaces, a chord's keys joined by + (\"Enter\", \"Tab Tab Space\", " +
        "\"ctrl+A Delete\", \"primary+S\"), into control, given the focus first, else what has it. Keys by Avalonia's names " +
        "(Escape, Back, PageDown, F5, A, D1 or 1) or as a US keyboard types them (/, ?); modifiers ctrl, shift, alt, cmd " +
        "(meta), primary (Cmd on macOS, Ctrl elsewhere). Refused on Settings, trust UI, confirmation dialogs and agent prompts.")]
    public async Task<string> AppKey(
        string keys,
        string? app = null,
        string? control = null,
        string? window = null,
        CancellationToken cancel = default)
    {
        if (await ResolveInspectorAsync(app, cancel) is { } inspector)
        {
            JsonElement reply = await inspector.RequestAsync("key", new Dictionary<string, object?>
            {
                ["keys"] = keys,
                ["control"] = control,
                ["window"] = window,
            }, cancel);
            return reply.ValueKind == JsonValueKind.String ? reply.GetString() ?? "Pressed keys" : "Pressed keys";
        }
        return await OnUi(cancel, () =>
        {
            List<(Key Key, RawInputModifiers Held, string? Text)> chords = ParseChords(keys);
            (TopLevel top, Visual? element) = ResolveTarget(control, window, needsPoint: false, null, null);
            GuardTop(top, keys: true);
            GuardVisual(element);
            (Visual? focused, _) = FocusElement(top, element);
            GuardVisual(focused);
            foreach ((Key key, RawInputModifiers held, string? text) in chords)
            {
                PressKey(top, (key, held), text);
            }
            Visual? nowFocused = FocusedVisual(top) ?? focused;
            string targetName = nowFocused is not null ? Called(nowFocused) : "the window, nothing having the focus";
            string shows = nowFocused is not null && TextOf(nowFocused) is { Length: > 0 } shown ? $", showing \"{AgentAnswers.Cut(shown.ReplaceLineEndings(" "), 80)}\"" : string.Empty;
            return Task.FromResult($"Pressed {keys.Trim()} in {targetName}{shows}");
        });
    }

    [McpServerTool(Name = McpTools.AppScroll, Title = "Scroll in the app", Destructive = true), Description(
        "Turns the mouse wheel over control's centre or at x,y in the window, as a person scrolls: dy notches down, dx right, " +
        "negative up or left (3 down by default), holding modifiers. Says where the scroll viewer under it is now. Refused " +
        "on Settings, trust UI, confirmation dialogs and agent prompts.")]
    public async Task<string> AppScroll(
        string? app = null,
        string? control = null,
        double? dy = null,
        double? dx = null,
        double? x = null,
        double? y = null,
        string? window = null,
        IReadOnlyList<string>? modifiers = null,
        CancellationToken cancel = default)
    {
        if (await ResolveInspectorAsync(app, cancel) is { } inspector)
        {
            JsonElement reply = await inspector.RequestAsync("scroll", new Dictionary<string, object?>
            {
                ["control"] = control,
                ["dy"] = dy ?? (dx is null ? 3 : 0),
                ["dx"] = dx ?? 0,
                ["x"] = x,
                ["y"] = y,
                ["window"] = window,
                ["modifiers"] = modifiers,
            }, cancel);
            return reply.ValueKind == JsonValueKind.String ? reply.GetString() ?? "Scrolled" : "Scrolled";
        }
        return await OnUi(cancel, () =>
        {
            double down = dy ?? (dx is null ? 3 : 0);
            double across = dx ?? 0;
            (TopLevel top, Visual? element) = ResolveTarget(control, window, needsPoint: true, x, y);
            GuardTop(top, keys: false);
            GuardVisual(element);
            Point at = AimPoint(top, element, x, y, "scroll");
            Visual? hit = top.InputHitTest(at, enabledElementsOnly: false) as Visual;
            GuardVisual(hit);
            IInputRoot root = InputRootOf(top);
            RawInputModifiers held = HeldModifiers(modifiers);
            SendRaw(top, RawInputBridge.Pointer(agentMouse, InputNow, root, RawPointerEventType.Move, at, held));
            SendRaw(top, RawInputBridge.Wheel(agentMouse, InputNow, root, at, new Vector(-across, -down), held));
            string turned = Plural.Listed([.. ((string[])[Notches(down, "down", "up"), Notches(across, "right", "left")]).Where(n => n.Length > 0)]);
            string where = element is not null ? Called(element) : string.Create(CultureInfo.InvariantCulture, $"({at.X:0.#},{at.Y:0.#})");
            ScrollViewer? scroller = (hit ?? element)?.FindAncestorOfType<ScrollViewer>(includeSelf: true);
            string state = scroller is not null
                ? string.Create(CultureInfo.InvariantCulture, $": offset ({scroller.Offset.X:0.#},{scroller.Offset.Y:0.#}) of {scroller.Extent.Width:0.#}x{scroller.Extent.Height:0.#} (viewport {scroller.Viewport.Width:0.#}x{scroller.Viewport.Height:0.#})")
                : ", which no scroll viewer holds";
            return Task.FromResult($"Scrolled {turned} over {where}{state}");
        });
    }

    /// <summary>An element as app_tree writes it.</summary>
    private string Described(Visual element, TopLevel top)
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
        line.Append(' ').Append(IdTag(element));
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

    private string Called(Visual element)
    {
        StringBuilder name = new(element.GetType().Name);
        if (element is StyledElement { Name: { Length: > 0 } id })
        {
            name.Append('#').Append(id);
        }
        if (TextOf(element) is { Length: > 0 } text)
        {
            name.Append(" \"").Append(AgentAnswers.Cut(text.ReplaceLineEndings(" "), 40)).Append('"');
        }
        name.Append(' ').Append(IdTag(element));
        return name.ToString();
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

    private string IdTag(Visual element)
    {
        if (!elementIds.TryGetValue(element, out StrongBox<long>? box))
        {
            long id = ++nextElementId;
            box = new StrongBox<long>(id);
            elementIds.Add(element, box);
            elementsById[id] = new WeakReference<Visual>(element);
        }
        return "@" + box.Value.ToString(CultureInfo.InvariantCulture);
    }

    private Visual? FindById(long id) => elementsById.TryGetValue(id, out WeakReference<Visual>? weak) && weak.TryGetTarget(out Visual? found) ? found : null;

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

    internal enum AppTarget
    {
        Ide,
        Run,
        Debug,
    }

    /// <summary>Single parser shared by consent (<see cref="AgentConnection.OnOwnWindows"/>) and execution so blank or
    /// invalid <c>app</c> values can never be classified differently between prompting and dispatch.</summary>
    internal static bool TryParseAppTarget(string? app, out AppTarget target)
    {
        if (app is null || app.Equals(Ide, StringComparison.OrdinalIgnoreCase))
        {
            target = AppTarget.Ide;
            return true;
        }
        if (app.Equals(RunApp, StringComparison.OrdinalIgnoreCase))
        {
            target = AppTarget.Run;
            return true;
        }
        if (app.Equals(DebugApp, StringComparison.OrdinalIgnoreCase))
        {
            target = AppTarget.Debug;
            return true;
        }
        target = AppTarget.Ide;
        return false;
    }

    internal static string InvalidAppMessage(string? app) =>
        $"app '{app}' is not one {Product.Name} looks at: use ide, run or debug";

    /// <summary>Resolves an <c>app</c> parameter to a launched JVM's UI inspector (<c>run</c> or <c>debug</c>), or null
    /// for Wayfarer's own windows (<c>ide</c>, or omitted).</summary>
    private Task<JvmUiInspector?> ResolveInspectorAsync(string? app, CancellationToken cancel) => OnUi(cancel, () =>
    {
        if (!TryParseAppTarget(app, out AppTarget target))
        {
            throw new InvalidOperationException(InvalidAppMessage(app));
        }
        return target switch
        {
            AppTarget.Ide => Task.FromResult<JvmUiInspector?>(null),
            AppTarget.Run => Task.FromResult<JvmUiInspector?>(window.Session?.ActiveRunInspector
                ?? throw new InvalidOperationException("No inspected Swing or JavaFX program is running under Run; start one with run first, or use app ide")),
            AppTarget.Debug => Task.FromResult<JvmUiInspector?>(window.Session?.ActiveDebugInspector
                ?? throw new InvalidOperationException("No inspected Swing or JavaFX program is running under Debug; start one with debug_start first, or use app ide")),
            _ => throw new InvalidOperationException(InvalidAppMessage(app)),
        };
    });

    private static double JsonDouble(JsonElement item, string name, double fallback) =>
        item.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Number ? value.GetDouble() : fallback;

    private static bool JsonBool(JsonElement item, string name) =>
        item.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.True;

    /// <summary>Wayfarer's windows: this one first, then those it owns (recursively), then any open popups over them.</summary>
    private List<TopLevel> Windows()
    {
        List<TopLevel> found = [];
        HashSet<TopLevel> seen = [];
        void AddWindow(TopLevel top)
        {
            if (!seen.Add(top))
            {
                return;
            }
            found.Add(top);
            if (top is Window owned)
            {
                foreach (Window child in owned.OwnedWindows)
                {
                    AddWindow(child);
                }
            }
        }
        AddWindow(window);
        if (MediaContextInstance?.GetValue(null) is { } media && MediaContextTopLevels?.GetValue(media) is IDictionary drawn)
        {
            foreach (TopLevel top in drawn.Keys.OfType<TopLevel>())
            {
                if (!seen.Contains(top) && BelongsToWindow(top, seen))
                {
                    AddWindow(top);
                }
            }
        }
        return found;
    }

    private static bool BelongsToWindow(TopLevel top, HashSet<TopLevel> known)
    {
        for (TopLevel? at = top; at is not null; at = OwnerOf(at))
        {
            if (known.Contains(at))
            {
                return true;
            }
        }
        return false;
    }

    private static TopLevel? OwnerOf(TopLevel top) => top switch
    {
        PopupRoot { ParentTopLevel: { } parent } => parent,
        Window { Owner: { } owner } => owner,
        _ => null,
    };

    /// <summary>A window by @N, type or "title".</summary>
    private TopLevel WindowNamed(string named)
    {
        List<TopLevel> all = Windows();
        if (named.StartsWith('@') && long.TryParse(named[1..], CultureInfo.InvariantCulture, out long id))
        {
            if (FindById(id) is TopLevel byId && all.Contains(byId))
            {
                return byId;
            }
            if (id >= 1 && id <= all.Count)
            {
                return all[(int)id - 1];
            }
        }
        string title = named.Trim('"');
        return all.FirstOrDefault(w => w.GetType().Name.Equals(named, StringComparison.OrdinalIgnoreCase))
            ?? all.FirstOrDefault(w => (w as Window)?.Title?.Contains(title, StringComparison.OrdinalIgnoreCase) == true)
            ?? throw new ArgumentException($"No window is {named}: app_windows lists them");
    }

    private (TopLevel Top, Visual? Element) ResolveTarget(string? control, string? windowNamed, bool needsPoint, double? x, double? y)
    {
        IReadOnlyList<TopLevel> tops = windowNamed is { Length: > 0 } ? [WindowNamed(windowNamed)] : Windows();
        if (control is { Length: > 0 } query)
        {
            (TopLevel owner, Visual element) = FindControl(tops, query, templates: false);
            return (owner, element);
        }
        if (needsPoint && (x is null || y is null))
        {
            throw new ArgumentException("Name a control, or give x and y in the window");
        }
        return (tops[0], null);
    }

    /// <summary>Finds one control across <paramref name="tops"/> matching <paramref name="query"/> (@id, #name, .class,
    /// "text", Type, or space/dot/hash combinations thereof).</summary>
    private (TopLevel Owner, Visual Element) FindControl(IReadOnlyList<TopLevel> tops, string query, bool templates)
    {
        string trimmed = query.Trim();
        if (trimmed.StartsWith('@') && long.TryParse(trimmed[1..], CultureInfo.InvariantCulture, out long id))
        {
            Visual? found = FindById(id);
            TopLevel? owner = found as TopLevel ?? (found is not null ? TopLevel.GetTopLevel(found) : null);
            if (found is null || owner is null || !tops.Contains(owner))
            {
                throw new ArgumentException($"No control is {trimmed}: app_tree lists current ids");
            }
            return (owner, found);
        }
        ControlFilter parsed = ParseControlFilter(trimmed);
        List<(TopLevel Owner, Visual Element, bool Part)> matches = [];
        foreach (TopLevel top in tops)
        {
            Collect(top, top);
        }
        if (matches.Count == 0)
        {
            throw new ArgumentException($"No control matches {query}");
        }
        List<(TopLevel Owner, Visual Element, bool Part)> visible = [.. matches.Where(m => m.Element.IsEffectivelyVisible)];
        List<(TopLevel Owner, Visual Element, bool Part)> pool = visible.Count > 0 ? visible : matches;
        if (!templates && pool.Any(m => !m.Part))
        {
            pool = [.. pool.Where(m => !m.Part)];
        }
        if (pool.Count > 1 && parsed.Text is { Length: > 0 } exact)
        {
            List<(TopLevel Owner, Visual Element, bool Part)> exactText = [.. pool.Where(m => string.Equals(TextOf(m.Element)?.Trim(), exact, StringComparison.OrdinalIgnoreCase))];
            if (exactText.Count > 0)
            {
                pool = exactText;
            }
        }
        if (pool.Count > 1)
        {
            string listed = string.Join("; ", pool.Take(5).Select(m => Called(m.Element)));
            throw new ArgumentException($"{pool.Count} controls match {query}: {listed}{(pool.Count > 5 ? " …" : string.Empty)} — name one by @id or #name");
        }
        return (pool[0].Owner, pool[0].Element);

        void Collect(Visual current, TopLevel owner)
        {
            bool part = current is StyledElement { TemplatedParent: not null };
            if (parsed.Matches(current))
            {
                matches.Add((owner, current, part));
            }
            foreach (Visual child in current.GetVisualChildren())
            {
                Collect(child, owner);
            }
        }
    }

    private sealed record ControlFilter(string? Type, string? Name, IReadOnlyList<string> Classes, string? Text)
    {
        public bool Matches(Visual element)
        {
            if (Type is not null && !element.GetType().Name.Equals(Type, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            if (Name is not null && !string.Equals((element as StyledElement)?.Name, Name, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            if (Classes.Count > 0 && (element is not StyledElement styled || Classes.Any(c => !styled.Classes.Contains(c))))
            {
                return false;
            }
            if (Text is not null && (TextOf(element) is not { } shown || !shown.Contains(Text, StringComparison.OrdinalIgnoreCase)))
            {
                return false;
            }
            return true;
        }
    }

    private static ControlFilter ParseControlFilter(string query)
    {
        string? type = null;
        string? name = null;
        List<string> classes = [];
        string? text = null;
        int at = 0;
        while (at < query.Length)
        {
            while (at < query.Length && char.IsWhiteSpace(query[at]))
            {
                at++;
            }
            if (at >= query.Length)
            {
                break;
            }
            if (query[at] == '"')
            {
                int end = query.IndexOf('"', at + 1);
                text = end < 0 ? query[(at + 1)..] : query[(at + 1)..end];
                at = end < 0 ? query.Length : end + 1;
                continue;
            }
            int start = at;
            while (at < query.Length && !char.IsWhiteSpace(query[at]) && query[at] != '"')
            {
                at++;
            }
            string token = query[start..at];
            ParseSelectorToken(token, ref type, ref name, classes);
        }
        return new ControlFilter(type, name, classes, text);
    }

    private static void ParseSelectorToken(string token, ref string? type, ref string? name, List<string> classes)
    {
        int i = 0;
        while (i < token.Length)
        {
            char kind = token[i] is '#' or '.' ? token[i++] : '\0';
            int start = i;
            while (i < token.Length && token[i] is not '#' and not '.')
            {
                i++;
            }
            string part = token[start..i];
            if (part.Length == 0)
            {
                continue;
            }
            switch (kind)
            {
                case '#':
                    name = part;
                    break;
                case '.':
                    classes.Add(part);
                    break;
                default:
                    type = part;
                    break;
            }
        }
    }

    private Point AimPoint(TopLevel top, Visual? element, double? x, double? y, string doing)
    {
        if (element is null)
        {
            Point point = new(x!.Value, y!.Value);
            if (point.X < 0 || point.Y < 0 || point.X > top.ClientSize.Width || point.Y > top.ClientSize.Height)
            {
                throw new ArgumentException(string.Create(CultureInfo.InvariantCulture,
                    $"({point.X:0.#},{point.Y:0.#}) is outside the window ({top.ClientSize.Width:0.#}x{top.ClientSize.Height:0.#})"));
            }
            return point;
        }
        if (!element.IsEffectivelyVisible)
        {
            throw new InvalidOperationException($"{Called(element)} is hidden: cannot {doing} it");
        }
        if (element is InputElement { IsEffectivelyEnabled: false })
        {
            throw new InvalidOperationException($"{Called(element)} is disabled: cannot {doing} it");
        }
        if (element.TranslatePoint(new Point(0, 0), top) is not Point origin || element.Bounds.Width <= 0 || element.Bounds.Height <= 0)
        {
            throw new InvalidOperationException($"{Called(element)} has no layout box in its window");
        }
        double px = origin.X + (x ?? element.Bounds.Width / 2);
        double py = origin.Y + (y ?? element.Bounds.Height / 2);
        if (px < 0 || py < 0 || px > top.ClientSize.Width || py > top.ClientSize.Height)
        {
            throw new InvalidOperationException($"{Called(element)} is out of view in its window");
        }
        return new Point(px, py);
    }

    private (Visual? Focused, bool Gave) FocusElement(TopLevel top, Visual? element)
    {
        if (element is null or TopLevel)
        {
            return (FocusedVisual(top), false);
        }
        if (element is not InputElement input)
        {
            throw new InvalidOperationException($"{Called(element)} takes no keys");
        }
        if (input.IsKeyboardFocusWithin)
        {
            return (FocusedVisual(top), false);
        }
        if (!input.IsEffectivelyVisible)
        {
            throw new InvalidOperationException($"{Called(element)} is hidden: it takes no keys");
        }
        InputElement? taking = input.Focusable && input.IsEffectivelyEnabled
            ? input
            : input.GetVisualDescendants().OfType<InputElement>().FirstOrDefault(d => d.Focusable && d.IsEffectivelyEnabled && d.IsEffectivelyVisible);
        if (taking is null || !taking.Focus(NavigationMethod.Pointer))
        {
            throw new InvalidOperationException(input.IsEffectivelyEnabled
                ? $"{Called(element)} cannot take the keyboard focus"
                : $"{Called(element)} is disabled: it takes no keys");
        }
        return (taking, true);
    }

    private void PressKey(TopLevel top, (Key Key, RawInputModifiers Held) key, string? text = null)
    {
        if (top.PlatformImpl is null)
        {
            return;
        }
        IKeyboardDevice keyboard = KeyboardDevice();
        IInputRoot root = InputRootOf(top);
        PhysicalKey physical = PhysicalKeys.Value.GetValueOrDefault(key.Key);
        RawInputEventArgs down = RawInputBridge.Key(keyboard, InputNow, root, RawKeyEventType.KeyDown, key.Key, key.Held, physical, text);
        SendRaw(top, down);
        if (text is not null && !RawInputBridge.IsHandled(down) && top.PlatformImpl is not null)
        {
            SendRaw(top, RawInputBridge.Text(keyboard, InputNow, root, text));
        }
        if (top.PlatformImpl is not null)
        {
            SendRaw(top, RawInputBridge.Key(keyboard, InputNow, root, RawKeyEventType.KeyUp, key.Key, key.Held, physical, text));
        }
    }

    private void SendRaw(TopLevel top, RawInputEventArgs input)
    {
        if (RawInputBridge.DeliverOf(top) is not { } deliver)
        {
            throw new InvalidOperationException("That window has closed");
        }
        bool keys = input is RawKeyEventArgs or RawTextInputEventArgs;
        GuardTop(top, keys);
        deliver(input);
    }

    /// <summary>Refuses input into any window, popup or focus target kept from agents (<see cref="EditorWindow.KeptFromAgents"/>).</summary>
    private void GuardTop(TopLevel top, bool keys)
    {
        if (top.PlatformImpl is null)
        {
            throw new InvalidOperationException("That window has closed");
        }
        if (window.KeptFromAgents(top) is { } why)
        {
            throw new InvalidOperationException(why);
        }
        if (keys && FocusedVisual(top) is { } focused)
        {
            GuardVisual(focused);
        }
    }

    private void GuardVisual(Visual? visual)
    {
        if (visual is not null && window.KeptFromAgents(visual) is { } why)
        {
            throw new InvalidOperationException(why);
        }
    }

    private Visual? FocusedVisual(TopLevel top)
    {
        foreach (TopLevel candidate in Windows())
        {
            if (candidate.FocusManager?.GetFocusedElement() is Visual focused)
            {
                return focused;
            }
        }
        return top.FocusManager?.GetFocusedElement() as Visual;
    }

    private static IInputRoot InputRootOf(TopLevel top) =>
        InputRootProperty?.GetValue(top) as IInputRoot ?? throw new InvalidOperationException("Cannot reach this window's input in this Avalonia build");

    private static IKeyboardDevice KeyboardDevice() => RawInputBridge.KeyboardDevice();

    private static bool Within(Visual element, Visual ancestor) => ReferenceEquals(element, ancestor) || ancestor.IsVisualAncestorOf(element);

    private static string ClickedVerb(string button, int count) => count switch
    {
        2 => "Double-clicked",
        >= 3 => "Triple-clicked",
        _ => button.Equals("left", StringComparison.OrdinalIgnoreCase) ? "Clicked" : $"{char.ToUpperInvariant(button[0])}{button[1..].ToLowerInvariant()}-clicked",
    };

    private static string Notches(double notches, string ahead, string back) => notches == 0
        ? string.Empty
        : string.Create(CultureInfo.InvariantCulture, $"{Math.Abs(notches):0.#} {Plural.Noun(Math.Abs(notches), "notch", "notches")} {(notches < 0 ? back : ahead)}");

    private static (Key, RawInputModifiers)? KeyOfChar(string character) => character switch
    {
        [char c] when c is >= 'a' and <= 'z' => (Key.A + (c - 'a'), RawInputModifiers.None),
        [char c] when c is >= 'A' and <= 'Z' => (Key.A + (c - 'A'), RawInputModifiers.Shift),
        [char c] when c is >= '0' and <= '9' => (Key.D0 + (c - '0'), RawInputModifiers.None),
        " " => (Key.Space, RawInputModifiers.None),
        _ => null,
    };

    private static RawInputModifiers HeldModifiers(IReadOnlyList<string>? names)
    {
        if (names is null)
        {
            return RawInputModifiers.None;
        }
        RawInputModifiers held = RawInputModifiers.None;
        foreach (string name in names)
        {
            held |= ToRawModifiers(ModifierNamed(name));
        }
        return held;
    }

    private static KeyModifiers ModifierNamed(string name) => name.Trim() switch
    {
        string word when word.Equals("primary", StringComparison.OrdinalIgnoreCase) || word.Equals("cmdorctrl", StringComparison.OrdinalIgnoreCase)
            => Keystroke.Command,
        string word => Keystroke.ModifierOf(word)
            ?? throw new ArgumentException($"No modifier '{name}': there are ctrl, shift, alt, cmd (meta) and primary"),
    };

    private static RawInputModifiers ToRawModifiers(KeyModifiers modifiers) =>
        (modifiers.HasFlag(KeyModifiers.Control) ? RawInputModifiers.Control : 0)
        | (modifiers.HasFlag(KeyModifiers.Shift) ? RawInputModifiers.Shift : 0)
        | (modifiers.HasFlag(KeyModifiers.Alt) ? RawInputModifiers.Alt : 0)
        | (modifiers.HasFlag(KeyModifiers.Meta) ? RawInputModifiers.Meta : 0);

    private static List<(Key Key, RawInputModifiers Held, string? Text)> ParseChords(string keys)
    {
        List<(Key, RawInputModifiers, string?)> chords = [];
        foreach (string written in keys.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string[] parts = Keystroke.JoinedParts(written);
            KeyModifiers modifiers = KeyModifiers.None;
            for (int i = 0; i < parts.Length - 1; i++)
            {
                modifiers |= ModifierNamed(parts[i]);
            }
            Keystroke key;
            try
            {
                key = Keystroke.Parse(parts[^1]);
            }
            catch (FormatException)
            {
                throw new ArgumentException($"No key '{parts[^1]}': keys are Avalonia's names (Enter, Escape, Back, Delete, Left, PageDown, F5, A, 1) or the character a US keyboard types (/, ?, [)");
            }
            KeyModifiers all = modifiers | key.Modifiers;
            chords.Add((key.Key, ToRawModifiers(all), new Keystroke(key.Key, all).Types));
        }
        return chords.Count > 0 ? chords : throw new ArgumentException("Name the keys to press");
    }

    private static (Key, RawInputModifiers) SelectAllChord()
    {
        PlatformHotkeyConfiguration? config = Application.Current?.PlatformSettings?.HotkeyConfiguration;
        KeyGesture chosen = config?.SelectAll.FirstOrDefault() ?? new KeyGesture(Key.A, config?.CommandModifiers ?? KeyModifiers.Control);
        return (chosen.Key, ToRawModifiers(chosen.KeyModifiers));
    }

    private static (Key, RawInputModifiers) EndChord()
    {
        PlatformHotkeyConfiguration? config = Application.Current?.PlatformSettings?.HotkeyConfiguration;
        KeyGesture chosen = config?.MoveCursorToTheEndOfDocument.FirstOrDefault() ?? new KeyGesture(Key.End, KeyModifiers.Control);
        return (chosen.Key, ToRawModifiers(chosen.KeyModifiers));
    }

    /// <summary>Reaches Avalonia 12's raw input constructors and <c>ITopLevelImpl.Input</c> at runtime, which Avalonia marks
    /// <c>[PrivateApi]</c> in its reference assemblies, so the same raw-input path works on headless and desktop windows alike.</summary>
    private static class RawInputBridge
    {
        private static readonly ConstructorInfo? MouseDeviceCtor = typeof(MouseDevice).GetConstructor(
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance, [typeof(Avalonia.Input.Pointer)])
            ?? typeof(MouseDevice).GetConstructor(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance, Type.EmptyTypes);

        private static readonly ConstructorInfo? PointerArgsCtor = typeof(RawPointerEventArgs).GetConstructor(
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance,
            [typeof(IInputDevice), typeof(ulong), typeof(IInputRoot), typeof(RawPointerEventType), typeof(Point), typeof(RawInputModifiers)]);

        private static readonly ConstructorInfo? WheelArgsCtor = typeof(RawMouseWheelEventArgs).GetConstructor(
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance,
            [typeof(IInputDevice), typeof(ulong), typeof(IInputRoot), typeof(Point), typeof(Vector), typeof(RawInputModifiers)]);

        private static readonly ConstructorInfo? KeyArgsCtor = typeof(RawKeyEventArgs).GetConstructor(
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance,
            [typeof(IInputDevice), typeof(ulong), typeof(IInputRoot), typeof(RawKeyEventType), typeof(Key), typeof(RawInputModifiers), typeof(PhysicalKey), typeof(string), typeof(KeyDeviceType)])
            ?? typeof(RawKeyEventArgs).GetConstructor(
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance,
                [typeof(IKeyboardDevice), typeof(ulong), typeof(IInputRoot), typeof(RawKeyEventType), typeof(Key), typeof(RawInputModifiers), typeof(PhysicalKey), typeof(string)]);

        private static readonly ConstructorInfo? TextArgsCtor = typeof(RawTextInputEventArgs).GetConstructor(
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance,
            [typeof(IKeyboardDevice), typeof(ulong), typeof(IInputRoot), typeof(string)]);

        private static readonly PropertyInfo? HandledProperty = typeof(RawInputEventArgs).GetProperty(
            "Handled", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);

        private static readonly PropertyInfo? TopLevelInputProperty = typeof(ITopLevelImpl).GetProperty(
            "Input", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);

        private static readonly PropertyInfo? LocatorCurrentProperty = typeof(AvaloniaLocator).GetProperty(
            "Current", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);

        public static IInputDevice CreateMouseDevice()
        {
            if (MouseDeviceCtor is null)
            {
                throw new InvalidOperationException("Avalonia's MouseDevice constructor is unavailable in this build");
            }
            if (MouseDeviceCtor.GetParameters().Length == 1)
            {
                Avalonia.Input.Pointer pointer = new(Avalonia.Input.Pointer.GetNextFreeId(), PointerType.Mouse, true);
                return (IInputDevice)MouseDeviceCtor.Invoke([pointer]);
            }
            return (IInputDevice)MouseDeviceCtor.Invoke([]);
        }

        public static RawPointerEventArgs Pointer(IInputDevice device, ulong timestamp, IInputRoot root, RawPointerEventType type, Point position, RawInputModifiers modifiers) =>
            (RawPointerEventArgs)(PointerArgsCtor ?? throw new InvalidOperationException("Avalonia's RawPointerEventArgs constructor is unavailable"))
                .Invoke([device, timestamp, root, type, position, modifiers]);

        public static RawMouseWheelEventArgs Wheel(IInputDevice device, ulong timestamp, IInputRoot root, Point position, Vector delta, RawInputModifiers modifiers) =>
            (RawMouseWheelEventArgs)(WheelArgsCtor ?? throw new InvalidOperationException("Avalonia's RawMouseWheelEventArgs constructor is unavailable"))
                .Invoke([device, timestamp, root, position, delta, modifiers]);

        public static RawKeyEventArgs Key(IKeyboardDevice device, ulong timestamp, IInputRoot root, RawKeyEventType type, Key key, RawInputModifiers modifiers, PhysicalKey physical, string? text)
        {
            ConstructorInfo ctor = KeyArgsCtor ?? throw new InvalidOperationException("Avalonia's RawKeyEventArgs constructor is unavailable");
            return ctor.GetParameters().Length == 9
                ? (RawKeyEventArgs)ctor.Invoke([device, timestamp, root, type, key, modifiers, physical, text, KeyDeviceType.Keyboard])
                : (RawKeyEventArgs)ctor.Invoke([device, timestamp, root, type, key, modifiers, physical, text]);
        }

        public static RawTextInputEventArgs Text(IKeyboardDevice device, ulong timestamp, IInputRoot root, string text) =>
            (RawTextInputEventArgs)(TextArgsCtor ?? throw new InvalidOperationException("Avalonia's RawTextInputEventArgs constructor is unavailable"))
                .Invoke([device, timestamp, root, text]);

        public static bool IsHandled(RawInputEventArgs args) => HandledProperty?.GetValue(args) is true;

        public static Action<RawInputEventArgs>? DeliverOf(TopLevel top) =>
            top.PlatformImpl is { } impl ? TopLevelInputProperty?.GetValue(impl) as Action<RawInputEventArgs> : null;

        public static IKeyboardDevice KeyboardDevice()
        {
            object? locator = LocatorCurrentProperty?.GetValue(null);
            MethodInfo? getService = locator?.GetType().GetMethod("GetService", [typeof(Type)]);
            return getService?.Invoke(locator, [typeof(IKeyboardDevice)]) as IKeyboardDevice
                ?? throw new InvalidOperationException("The app has no keyboard device");
        }
    }
}

/// <summary>A window as app_windows lists it.</summary>
public sealed record AppWindowInfo(string Id, string Type, string? Name, string? Title, double Width, double Height, double Scaling, bool Active, bool Visible, string? Owner);
