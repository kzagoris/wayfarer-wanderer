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
    private double? completionTop;
    private TextBlock? chosenRow;

    // Limit both visual creation and the distance between the signature being read and the caret.
    private const int MostRows = 7;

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
    public string Text => IsOpen ? string.Join('\n', parts.Children.OfType<Border>().Select(b => Plain((TextBlock)b.Child!)).Concat(parts.Children.OfType<TextBlock>().Select(Plain))) : string.Empty;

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
        chosenRow is { } row
        && signatures.Count > 0
            ? row.Inlines?.OfType<Run>().FirstOrDefault(run => run.FontWeight == FontWeight.Bold)?.Text
            : null;

    private static string Plain(TextBlock block) =>
        block.Inlines is { Count: > 0 } ? string.Concat(block.Inlines.OfType<Run>().Select(run => run.Text)) : block.Text ?? string.Empty;

    /// <summary>Shows a <c>textDocument/signatureHelp</c> answer anchored at <paramref name="caretOffset"/>,
    /// the overload stepped to kept chosen while the call's overloads are the same.</summary>
    public void Show(JsonElement help, int caretOffset, bool keepChosen = true, double? completionTop = null)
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
        this.completionTop = completionTop;
        anchorOffset = caretOffset;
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
        Place();
    }

    /// <summary>Re-anchors the open card at <paramref name="caretOffset"/> (the caret moved).</summary>
    public void PlaceAt(int caretOffset)
    {
        anchorOffset = caretOffset;
        if (signatures.Count > 0)
        {
            Place();
        }
    }

    public void Close()
    {
        frame.IsVisible = false;
        parts.Children.Clear();
        chosenRow = null;
        signatures = [];
        chosen = 0;
        shownActive = -1;
        manualOverload = false;
        (frame.Parent as Panel)?.Children.Remove(frame);
    }

    internal void FollowCompletion(double? top)
    {
        completionTop = top;
        if (signatures.Count > 0)
        {
            Place();
        }
    }

    private void Render(int count, bool showCount)
    {
        parts.Children.Clear();
        int first = Math.Clamp(chosen - count / 2, 0, signatures.Count - count);
        for (int i = first; i < first + count; i++)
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
            row.TextTrimming = TextTrimming.CharacterEllipsis;
            Border item = new() { Child = row, BorderThickness = new Thickness(3, 0, 0, 0), Padding = new Thickness(Gaps.Small, 1) };
            if (i == chosen)
            {
                chosenRow = row;
                item.Bind(Border.BorderBrushProperty, item.GetResourceObservable(TokenKeys.ChosenMark));
                item.Bind(Border.BackgroundProperty, item.GetResourceObservable(TokenKeys.RowSelected));
                row.Bind(TextBlock.ForegroundProperty, row.GetResourceObservable(TokenKeys.Text));
            }
            parts.Children.Add(item);
        }
        if (showCount && signatures.Count > 1)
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
        if (signatures.Count == 0 || OverlayLayer.GetOverlayLayer(editor) is not { } layer)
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
        Size room = TopLevel.GetTopLevel(editor)?.ClientSize ?? layer.Bounds.Size;
        double above = top.Y - Gaps.Hair;
        double under = room.Height - below.Y;
        // Never occupy the list's side of the line. Reduce to the selected signature before waiting.
        bool? useAbove = completionTop is double y ? y >= top.Y : null;
        frame.MaxWidth = Math.Min(PopupFrame.ForCode(PopupFrame.Medium, editor.FontSize), room.Width / scale);
        for (int count = Math.Min(signatures.Count, MostRows); count >= 0; count--)
        {
            Render(Math.Max(1, count), showCount: count > 0);
            // The overlay has not run another layout pass since the previous row count.
            frame.InvalidateMeasure();
            frame.Measure(Size.Infinity);
            Size size = frame.DesiredSize * scale;
            bool over = useAbove ?? size.Height <= above;
            if (size.Height <= (over ? above : under))
            {
                Canvas.SetLeft(frame, Math.Clamp(below.X, 0, Math.Max(0, room.Width - size.Width)));
                Canvas.SetTop(frame, over ? above - size.Height : below.Y);
                return;
            }
        }
        frame.IsVisible = false;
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
