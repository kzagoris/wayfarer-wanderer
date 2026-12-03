using WayfarerWanderer.App.Previews;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App.Fxml;

/// <summary>The window's FXML previewer (<see cref="PreviewHost{TTarget, TRequest}"/>): the FXML previewer's process for a
/// .fxml file's module, kept while it is hidden, started again after a build.</summary>
public sealed class FxmlPreviewHost() : PreviewHost<FxmlPreviewTarget, FxmlPreviewRequest>(
    FxmlPreviewProcess.Start, "The preview stopped answering: it starts again as you type");
