using WayfarerWanderer.App.Designer;

namespace WayfarerWanderer.App.Fxml;

/// <summary>A .fxml file's live preview beside the editor (Split) and the designer's canvas (Design): the shared designer
/// pane (<see cref="DesignerPreviewPane"/>) over the real JavaFX's drawing of the text.</summary>
public sealed class FxmlPreviewPane(FxmlPreviewModel model) : DesignerPreviewPane(model);
