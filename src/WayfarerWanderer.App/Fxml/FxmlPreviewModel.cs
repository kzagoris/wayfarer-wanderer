using WayfarerWanderer.App.Designer;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App.Fxml;

/// <summary>The design sizes an FXML preview offers (<see cref="DesignSize"/>, shared with the Swing form designer).</summary>
public static class FxmlDesignSize
{
    /// <summary>The root's own size.</summary>
    public static DesignSize Own => DesignSize.Own;

    /// <summary>The sizes the pane's chooser offers, the root's own first.</summary>
    public static IReadOnlyList<DesignSize> Offered => DesignSize.Offered;
}

/// <summary>What a .fxml file's preview shows (<see cref="DesignerPreviewModel"/>): its elements are those of the XML
/// (<see cref="FxmlElements"/>), each labelled by its name and <c>fx:id</c> (<c>Button #convertBtn</c>), and each drawing
/// goes to the FXML previewer as an <see cref="FxmlPreviewRequest"/>.</summary>
/// <param name="send">Sends a request to the previewer: null once sent, else why it could not be.</param>
public sealed class FxmlPreviewModel(Func<FxmlPreviewRequest, string?> send)
    : DesignerPreviewModel(drawing => send(Request(drawing)), Scan, "The FXML did not load")
{
    /// <summary>A drawing as the FXML previewer reads it.</summary>
    private static FxmlPreviewRequest Request(DesignerDrawing drawing) => new()
    {
        Sequence = drawing.Sequence,
        Path = drawing.Path,
        Xaml = drawing.Text,
        Scale = drawing.Scale,
        Width = drawing.Width,
        Height = drawing.Height,
    };

    /// <summary>A text's elements, each labelled by its name and <c>fx:id</c>, its namespace declarations left out.</summary>
    private static IReadOnlyList<DesignerScanned> Scan(string text) =>
    [
        .. FxmlElements.Scan(text).Select(e => new DesignerScanned(
            e.Start, e.NameStart, e.End, e.Name, e.Id, e.Id is { Length: > 0 } id ? $"{e.Name} #{id}" : e.Name,
            [.. e.Attributes.Where(a => !a.Name.StartsWith("xmlns", StringComparison.Ordinal)).Select(a => (a.Name, a.Value))])),
    ];
}
