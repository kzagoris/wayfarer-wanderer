// Adapted from Passenger 86da11776 src/Passenger.App/MainWindow.Colours.cs, MIT (notices/Passenger/LICENSE).
using Avalonia;
using Passenger.Core;
using Passenger.Editor;
using Passenger.Text;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Editors;

namespace WayfarerWanderer.App;

/// <summary>Inline colour swatches in the editor: bounded background scanning of common CSS/FXML/JavaFX/Compose/AWT
/// colour literals into <see cref="DocumentDecorations.SetSwatches"/>, clicking a swatch (or choosing Choose Color… in
/// Show Context Actions) to open <see cref="ColourPicker"/>, and writing the chosen colour back over its own text in its
/// original format as one undoable step.</summary>
public sealed partial class EditorWindow
{
    private static readonly TimeSpan SwatchPause = TimeSpan.FromMilliseconds(200);

    private Debounce? swatchesAgain;
    private TextDocument? swatchedText;
    private CancellationTokenSource? swatchScan;

    private CancellationToken NextSwatchScan()
    {
        swatchScan?.Cancel();
        swatchScan?.Dispose();
        swatchScan = new CancellationTokenSource();
        return swatchScan.Token;
    }

    private void CancelSwatchScan()
    {
        swatchScan?.Cancel();
        swatchScan?.Dispose();
        swatchScan = null;
    }

    /// <summary>The colour the open picker currently shows, as hex; null while no picker is open.</summary>
    public string? PickingColour => (SearchShown as ColourPicker)?.Colour.Hex;

    private void AddColours()
    {
        swatchesAgain = new Debounce(SwatchPause, ScanSwatchesAsync);
        splits.ForEachEditor(editor => editor.SwatchClicked += (_, click) =>
        {
            if (splits.Groups.FirstOrDefault(g => g.Editor == editor) is { } group && group != splits.Active)
            {
                WorkIn(group);
            }
            PickColour(editor, click.Swatch, click.Box);
        });
        Closed += (_, _) =>
        {
            if (swatchedText is not null) swatchedText.Changed -= OnSwatchedTextChanged;
            swatchesAgain?.Stop();
            CancelSwatchScan();
        };
    }

    private void ColoursFollowFile()
    {
        TextDocument? text = Editor.IsVisible && SourcePath is not null ? Editor.Document : null;
        if (ReferenceEquals(text, swatchedText))
        {
            return;
        }
        if (swatchedText is not null)
        {
            swatchedText.Changed -= OnSwatchedTextChanged;
        }
        swatchedText = text;
        swatchesAgain?.Stop();
        CancelSwatchScan();
        if (text is not null)
        {
            text.Changed += OnSwatchedTextChanged;
            if (ColourSwatches.Supports(SourcePath))
            {
                IdeErrors.Observe(ScanSwatchesAsync());
            }
            else
            {
                Decorated(text)?.SetSwatches([]);
            }
        }
    }

    private void OnSwatchedTextChanged(object? sender, DocumentChangedEventArgs e)
    {
        if (SourcePath is { } path && ColourSwatches.Supports(path))
        {
            swatchesAgain?.Restart();
        }
    }

    private async Task ScanSwatchesAsync()
    {
        if (SourcePath is not { } path || !Editor.IsVisible || !ColourSwatches.Supports(path))
        {
            return;
        }
        TextDocument document = Editor.Document;
        TextSnapshot snapshot = document.Snapshot;
        CancellationToken cancel = NextSwatchScan();
        IReadOnlyList<InlayHint> swatches = await BackgroundWork.Run(() => ColourSwatches.Scan(path, snapshot, cancel), cancel);
        if (cancel.IsCancellationRequested || !ReferenceEquals(document.Snapshot, snapshot) || Decorated(document) is not { } decorations)
        {
            return;
        }
        decorations.SetSwatches(swatches);
    }

    /// <summary>Opens the colour picker for a clicked swatch chip in <paramref name="editor"/>.</summary>
    private void PickColour(CodeEditor editor, InlayHint clicked, Rect box)
    {
        if (Decorated(editor.Document) is not { } decorations)
        {
            return;
        }
        if (decorations.Swatches.FirstOrDefault(s => s.Offset == clicked.Offset) is { Data: ColourAt found } swatch)
        {
            PickColour(editor, found.Moved(swatch.Offset - found.Range.Start), new Point(box.X, box.Y));
        }
    }

    /// <summary>Opens the colour picker for <paramref name="colour"/> positioned under <paramref name="at"/> in
    /// <paramref name="editor"/>.</summary>
    private void PickColour(CodeEditor editor, ColourAt colour, Point at)
    {
        TextDocument document = editor.Document;
        TextSnapshot snapshot = document.Snapshot;
        if (colour.Range.End > snapshot.Length)
        {
            return;
        }
        string original = snapshot.GetText(colour.Range);
        string? unchangeable = editor.IsReadOnly ? editor.ReadOnlyWhy?.Shown ?? "The file is read-only" : null;
        ColourPicker picker = new(colour.Colour, unchangeable);
        Point? under = editor.TranslatePoint(new Point(at.X, at.Y + editor.LineHeight + 2), this);
        ShowSearch(picker, picker, chosen =>
        {
            editor.Focus();
            if (chosen is { } made)
            {
                ApplyColour(editor, document, colour, original, made);
            }
        }, under);
    }

    /// <summary>Interactive-only Choose Color… context action at <paramref name="offset"/> (never offered to MCP agents).</summary>
    private QuickFix? ColourQuickFixAt(string path, TextDocument document, int offset)
    {
        if (Decorated(document) is not { } decorations)
        {
            return null;
        }
        if (ColourSwatches.At(decorations.Swatches, offset) is not ({ } swatch, { } colour))
        {
            return null;
        }
        return new QuickFix("Choose Color…", "color", Preferred: false, path, document.Snapshot, [])
        {
            InteractiveAction = () =>
            {
                CodeEditor editor = Editor;
                if (!Shows(editor, document))
                {
                    return;
                }
                Rect? box = editor.SwatchBox(swatch.Offset);
                PickColour(editor, colour, box is { } chip ? new Point(chip.X, chip.Y) : editor.PointOf(swatch.Offset));
            },
        };
    }

    private void ApplyColour(CodeEditor editor, TextDocument document, ColourAt colour, string original, Argb chosen)
    {
        if (!Shows(editor, document) || !editor.IsVisible)
        {
            return;
        }
        if (editor.IsReadOnly)
        {
            StatusText = editor.ReadOnlyWhy?.Shown ?? "The file is read-only";
            return;
        }
        TextSnapshot now = document.Snapshot;
        TextRange range = colour.Range;
        if (range.End > now.Length || now.GetText(range) != original)
        {
            StatusText = "Colour was not changed because the text changed while the picker was open";
            return;
        }
        string replacement = colour.FormatReplacement(chosen);
        if (replacement == original)
        {
            return;
        }
        editor.ApplyEdits([new TextEdit(range.Start, range.Length, replacement)]);
        StatusText = $"Set colour to {chosen.Hex}";
    }
}
