// After Passenger e08cf5173 src/Passenger.App/CSharp/ParameterInfo.cs, MIT (notices/Passenger/LICENSE)
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Passenger.Editor;
using WayfarerWanderer.App.Shell;

namespace WayfarerWanderer.App;

/// <summary>Parameter Info: the signature of the call the caret is in
/// (<c>textDocument/signatureHelp</c>), in a compact card anchored above the call (below it where the
/// viewport has no room above), the parameter the caret's argument fills in bold, every overload listed
/// with the chosen one highlighted. Up and Down step through the overloads while it shows; Escape (the
/// host's) closes it.</summary>
public sealed class ParameterInfoCard
{
    private readonly CodeEditor editor;
    private readonly StackPanel parts = new() { Spacing = Gaps.Small };
    private readonly Border frame;

    internal sealed record Signature(string Label, int? OwnActive, IReadOnlyList<JsonElement> Parameters);

    private IReadOnlyList<Signature> signatures = [];
    private int chosen;
    private int shownActive = -1;
    private bool manualOverload;
    private int anchorOffset;

    public ParameterInfoCard(CodeEditor editor)
    {
        this.editor = editor;
        frame = new Border
        {
            Classes = { StyleClasses.Popup },
            Padding = PopupFrame.CardInset,
            MaxWidth = PopupFrame.Medium,
            Child = parts,
            IsHitTestVisible = false,
            IsVisible = false,
        };
        AutomationProperties.SetName(frame, "Parameter Info");
    }

    public bool IsOpen => frame.IsVisible && frame.Parent is not null;

    /// <summary>The card's frame: for tests and frame capture.</summary>
    public Border Frame => frame;

    /// <summary>What the card says, a line a part: for tests.</summary>
    public string Text => IsOpen ? string.Join('\n', parts.Children.OfType<TextBlock>().Select(Plain)) : string.Empty;

    /// <summary>Every overload's label the server answered with.</summary>
    public IReadOnlyList<string> Signatures => [.. signatures.Select(s => s.Label)];

    /// <summary>The overload chosen (stepped to, else the server's active one).</summary>
    public int ChosenOverload => chosen;

    /// <summary>The server's active overload in the last answer.</summary>
    public int ActiveSignature { get; private set; }

    /// <summary>The parameter the caret's argument fills in the chosen overload.</summary>
    public int ActiveParameter => signatures.Count > 0
        ? signatures[Math.Clamp(chosen, 0, signatures.Count - 1)].OwnActive ?? shownActive
        : shownActive;

    /// <summary>The active parameter as its label shows it, whether the server gives its words or where
    /// they stand in the signature's label ([start, end]); null where none is at that place.</summary>
    public string? ActiveParameterLabel => ActiveParameterSegment() is { } segment ? segment.Text : null;

    /// <summary>The bold run's words in the chosen overload: the active parameter as it is drawn.</summary>
    public string? BoldParameterText =>
        parts.Children.OfType<TextBlock>().ElementAtOrDefault(Math.Clamp(chosen, 0, Math.Max(0, signatures.Count - 1))) is { } row
        && signatures.Count > 0
            ? row.Inlines?.OfType<Run>().FirstOrDefault(run => run.FontWeight == FontWeight.Bold)?.Text
            : null;

    private static string Plain(TextBlock block) =>
        block.Inlines is { Count: > 0 } ? string.Concat(block.Inlines.OfType<Run>().Select(run => run.Text)) : block.Text ?? string.Empty;

    /// <summary>Shows a <c>textDocument/signatureHelp</c> answer anchored at <paramref name="caretOffset"/>,
    /// the overload stepped to kept chosen while the call's overloads are the same.</summary>
    public void Show(JsonElement help, int caretOffset, bool keepChosen = true)
    {
        List<Signature> parsed = Parse(help, out int activeSignature, out int activeParameter);
        if (parsed.Count == 0)
        {
            Close();
            return;
        }
        bool sameOverloads = signatures.Count > 0
            && signatures.Select(s => s.Label).SequenceEqual(parsed.Select(s => s.Label));
        bool steppedBefore = keepChosen && manualOverload && sameOverloads;
        signatures = parsed;
        ActiveSignature = activeSignature;
        shownActive = activeParameter;
        chosen = steppedBefore ? Math.Clamp(chosen, 0, parsed.Count - 1)
            : Math.Clamp(activeSignature, 0, parsed.Count - 1);
        if (!sameOverloads)
        {
            manualOverload = false;
        }
        anchorOffset = caretOffset;
        Render();
        Place();
    }

    /// <summary>Chooses the next (or, for a negative step, previous) overload, going round past either
    /// end; the server is not asked again.</summary>
    public void Step(int by)
    {
        if (!IsOpen || signatures.Count <= 1)
        {
            return;
        }
        chosen = ((chosen + by) % signatures.Count + signatures.Count) % signatures.Count;
        manualOverload = true;
        Render();
        Place();
    }

    /// <summary>Re-anchors the open card at <paramref name="caretOffset"/> (the caret moved).</summary>
    public void PlaceAt(int caretOffset)
    {
        anchorOffset = caretOffset;
        if (IsOpen)
        {
            Place();
        }
    }

    public void Close()
    {
        frame.IsVisible = false;
        parts.Children.Clear();
        signatures = [];
        chosen = 0;
        shownActive = -1;
        manualOverload = false;
        (frame.Parent as Panel)?.Children.Remove(frame);
    }

    private void Render()
    {
        parts.Children.Clear();
        for (int i = 0; i < signatures.Count; i++)
        {
            Signature signature = signatures[i];
            int active = signature.OwnActive ?? shownActive;
            TextBlock row = new()
            {
                FontFamily = editor.FontFamily,
                FontSize = editor.FontSize,
                TextWrapping = TextWrapping.NoWrap,
            };
            if (ParameterSegment(signature, active) is { } segment && segment.Start >= 0 && segment.End <= signature.Label.Length && segment.Start < segment.End)
            {
                row.Inlines = new InlineCollection
                {
                    new Run(signature.Label[..segment.Start]),
                    new Run(signature.Label[segment.Start..segment.End]) { FontWeight = FontWeight.Bold },
                    new Run(signature.Label[segment.End..]),
                };
            }
            else
            {
                row.Text = signature.Label;
            }
            if (i == chosen && Tokens.Find(row, TokenKeys.RowSelected) is { } brush)
            {
                row.Background = brush;
            }
            parts.Children.Add(row);
        }
        if (signatures.Count > 1)
        {
            parts.Children.Add(new TextBlock
            {
                Classes = { StyleClasses.Muted },
                Text = $"Overload {chosen + 1} of {signatures.Count}",
            });
        }
    }

    /// <summary>Puts the open card above the caret's line, or below it where there is no room above,
    /// inside the editor.</summary>
    private void Place()
    {
        if (parts.Children.Count == 0 || OverlayLayer.GetOverlayLayer(editor) is not { } layer)
        {
            return;
        }
        if (frame.Parent != layer)
        {
            (frame.Parent as Panel)?.Children.Remove(frame);
            layer.Children.Add(frame);
        }
        frame.IsVisible = true;
        Point caret = editor.PointOf(Math.Clamp(anchorOffset, 0, editor.Document.Snapshot.Length));
        double lineTop = caret.Y;
        double lineBottom = caret.Y + editor.LineHeight + 2;
        if (editor.TranslatePoint(new Point(caret.X, lineTop), layer) is not { } top
            || editor.TranslatePoint(new Point(caret.X, lineBottom), layer) is not { } below)
        {
            return;
        }
        double scale = InterfaceScale.Overlaid(frame);
        frame.Measure(Size.Infinity);
        Size size = frame.DesiredSize * scale;
        Size room = TopLevel.GetTopLevel(editor)?.ClientSize ?? layer.Bounds.Size;
        Canvas.SetLeft(frame, Math.Max(0, Math.Min(below.X, Math.Max(0, room.Width - size.Width))));
        double aboveY = top.Y - size.Height - Gaps.Hair;
        Canvas.SetTop(frame, aboveY < 0 ? Math.Min(below.Y, Math.Max(0, room.Height - size.Height)) : aboveY);
    }

    private (int Start, int End, string Text)? ActiveParameterSegment() =>
        signatures.Count == 0 ? null : ParameterSegment(signatures[Math.Clamp(chosen, 0, signatures.Count - 1)], ActiveParameter);

    /// <summary>A signature's parameter as its label shows it: its words, or where they stand in the
    /// label ([start, end] integers), per the LSP spec.</summary>
    internal static (int Start, int End, string Text)? ParameterSegment(string label, IReadOnlyList<JsonElement> parameters, int at) =>
        ParameterSegment(new Signature(label, null, parameters), at);

    private static (int Start, int End, string Text)? ParameterSegment(Signature signature, int at)
    {
        if (at < 0 || at >= signature.Parameters.Count)
        {
            return null;
        }
        int searchFrom = signature.Label.IndexOf('(');
        searchFrom = searchFrom >= 0 ? searchFrom + 1 : 0;
        (int Start, int End, string Text)? segment = null;
        for (int i = 0; i <= at; i++)
        {
            JsonElement label = signature.Parameters[i];
            segment = label.ValueKind switch
            {
                JsonValueKind.String when label.GetString() is { Length: > 0 } text
                    && searchFrom <= signature.Label.Length
                    && signature.Label.IndexOf(text, searchFrom, StringComparison.Ordinal) is { } found && found >= 0
                    => (found, found + text.Length, text),
                JsonValueKind.Array when label.GetArrayLength() == 2
                    && label[0].ValueKind == JsonValueKind.Number && label[1].ValueKind == JsonValueKind.Number
                    && label[0].TryGetInt32(out int start) && label[1].TryGetInt32(out int end)
                    && 0 <= start && start <= end && end <= signature.Label.Length && start < end
                    => (start, end, signature.Label[start..end]),
                _ => null,
            };
            if (segment is { } placed)
            {
                searchFrom = placed.End;
            }
        }
        return segment is { Start: >= 0, Text.Length: > 0 } foundSegment ? foundSegment : null;
    }

    /// <summary>Parses a signatureHelp answer: its signatures (each with its parameters' labels and its
    /// own active parameter where the server gives one), its active signature and parameter.</summary>
    internal static List<Signature> Parse(JsonElement help, out int activeSignature, out int activeParameter)
    {
        activeSignature = 0;
        activeParameter = 0;
        List<Signature> parsed = [];
        if (help.ValueKind != JsonValueKind.Object
            || !help.TryGetProperty("signatures", out JsonElement all) || all.ValueKind != JsonValueKind.Array)
        {
            return parsed;
        }
        if (help.TryGetProperty("activeSignature", out JsonElement active) && active.ValueKind == JsonValueKind.Number && active.TryGetInt32(out int picked))
        {
            activeSignature = picked;
        }
        if (help.TryGetProperty("activeParameter", out JsonElement parameter) && parameter.ValueKind == JsonValueKind.Number && parameter.TryGetInt32(out int at))
        {
            activeParameter = at;
        }
        foreach (JsonElement each in all.EnumerateArray())
        {
            if (each.ValueKind != JsonValueKind.Object
                || !each.TryGetProperty("label", out JsonElement labelProp) || labelProp.ValueKind != JsonValueKind.String
                || labelProp.GetString() is not { Length: > 0 } label)
            {
                continue;
            }
            List<JsonElement> parameters = [];
            if (each.TryGetProperty("parameters", out JsonElement given) && given.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement item in given.EnumerateArray())
                {
                    parameters.Add(item.ValueKind == JsonValueKind.Object && item.TryGetProperty("label", out JsonElement words)
                        ? words.Clone()
                        : JsonDocument.Parse("null").RootElement.Clone());
                }
            }
            int? own = each.TryGetProperty("activeParameter", out JsonElement ownActive) && ownActive.ValueKind == JsonValueKind.Number && ownActive.TryGetInt32(out int ownAt) ? ownAt : null;
            parsed.Add(new Signature(label, own, parameters));
        }
        return parsed;
    }
}
