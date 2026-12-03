using Passenger.Core;
using WayfarerWanderer.App.Previews;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App.Fxml;

/// <summary>A previewer to draw FXML with: requests sent as they come, its answers (<see cref="PreviewReply"/>) and its end
/// told on any thread. The window's own is the FXML previewer's process (<see cref="FxmlPreviewProcess"/>); a test's draws
/// what it is told to.</summary>
public interface IFxmlPreviewTransport : IPreviewTransport<FxmlPreviewRequest>;

/// <summary>What a preview is drawn for: the .fxml file, the open folder and the module holding the file, null where the
/// project has not been read.</summary>
public sealed record FxmlPreviewTarget(string Path, string Root, JvmModule? Module) : PreviewTarget(Path, Root, Module);

/// <summary>The FXML previewer (<c>jvm/fxml-previewer</c>) as a child process on its module's JDK and classpath, speaking
/// the preview wire over its standard input and output; what it writes to standard error is kept, its last line saying
/// why it ended.</summary>
public sealed class FxmlPreviewProcess : PreviewProcess<FxmlPreviewRequest>, IFxmlPreviewTransport
{
    private FxmlPreviewProcess(System.Diagnostics.Process process)
        : base(process)
    {
    }

    /// <summary>The previewer started for a target, or why it cannot be: no module read, no JDK or classpath, no previewer
    /// in this copy of Wayfarer, or a JDK that would not start.</summary>
    public static (IPreviewTransport<FxmlPreviewRequest>? Transport, string? WhyNot) Start(FxmlPreviewTarget target)
    {
        if (target.Module is not { } module)
        {
            return (null, "The preview draws once the project is read");
        }
        if (FxmlPreviewer.Locate() is not { } jar)
        {
            return (null, "The FXML previewer is missing from this copy of Wayfarer");
        }
        (System.Diagnostics.ProcessStartInfo? start, string? whyNot) = FxmlPreviewer.Command(module, jar);
        (System.Diagnostics.Process? process, string? failed) = Start(start, whyNot);
        return process is null ? (null, failed) : (new FxmlPreviewProcess(process), null);
    }
}
