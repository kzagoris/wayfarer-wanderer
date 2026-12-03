using System.Diagnostics;
using WayfarerWanderer.App.Previews;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App.Compose;

/// <summary>The window's Compose previewer (<see cref="PreviewHost{TTarget, TRequest}"/>): the Compose previewer's process
/// for a Kotlin file's module, kept while it is hidden, started again after a build.</summary>
public sealed class ComposePreviewHost() : PreviewHost<PreviewTarget, ComposePreviewRequest>(
    ComposePreviewProcess.Start, "The preview stopped answering: it starts again with the next build");

/// <summary>The Compose previewer (<c>jvm/compose-previewer</c>) as a child process on its module's JDK and classpath.</summary>
public sealed class ComposePreviewProcess : PreviewProcess<ComposePreviewRequest>
{
    private ComposePreviewProcess(Process process)
        : base(process)
    {
    }

    /// <summary>The previewer started for a target, or why it cannot be: no module read, no JDK or classpath, no previewer
    /// in this copy of Wayfarer, or a JDK that would not start.</summary>
    public static (IPreviewTransport<ComposePreviewRequest>? Transport, string? WhyNot) Start(PreviewTarget target)
    {
        if (target.Module is not { } module)
        {
            return (null, "The preview draws once the project is read");
        }
        if (ComposePreviewer.Locate() is not { } jar)
        {
            return (null, "The Compose previewer is missing from this copy of Wayfarer");
        }
        (ProcessStartInfo? start, string? whyNot) = ComposePreviewer.Command(module, jar);
        (Process? process, string? failed) = Start(start, whyNot);
        return process is null ? (null, failed) : (new ComposePreviewProcess(process), null);
    }
}
