using Passenger.Core;
using WayfarerWanderer.App.Previews;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App.Forms;

/// <summary>A previewer to draw IntelliJ GUI forms with: requests sent as they come, its answers (<see cref="PreviewReply"/>)
/// and its end told on any thread. The window's own is the form previewer's process (<see cref="FormPreviewProcess"/>); a
/// test's draws what it is told to.</summary>
public interface IFormPreviewTransport : IPreviewTransport<FormPreviewRequest>;

/// <summary>What a form's preview is drawn for: the .form file, the open folder and the module holding the file, null where
/// the project has not been read.</summary>
public sealed record FormPreviewTarget(string Path, string Root, JvmModule? Module) : PreviewTarget(Path, Root, Module);

/// <summary>The form previewer (<c>jvm/form-previewer</c>) as a child process, headless on its module's JDK with the module's
/// runtime classpath, speaking the preview wire over its standard input and output; what it writes to standard error is
/// kept, its last line saying why it ended.</summary>
public sealed class FormPreviewProcess : PreviewProcess<FormPreviewRequest>, IFormPreviewTransport
{
    private FormPreviewProcess(System.Diagnostics.Process process)
        : base(process)
    {
    }

    /// <summary>The previewer started for a target, or why it cannot be: no module read, no JDK 17 or classpath, no
    /// previewer in this copy of Wayfarer, or a JDK that would not start.</summary>
    public static (IPreviewTransport<FormPreviewRequest>? Transport, string? WhyNot) Start(FormPreviewTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (target.Module is not { } module)
        {
            return (null, "The preview draws once the project is read");
        }
        if (FormPreviewer.Locate() is not { } jar)
        {
            return (null, "The form previewer is missing from this copy of Wayfarer");
        }
        (System.Diagnostics.ProcessStartInfo? start, string? whyNot) = FormPreviewer.Command(module, jar);
        (System.Diagnostics.Process? process, string? failed) = Start(start, whyNot);
        return process is null ? (null, failed) : (new FormPreviewProcess(process), null);
    }
}

/// <summary>The window's Swing form previewer (<see cref="PreviewHost{TTarget, TRequest}"/>): the form previewer's process
/// for a .form file's module, kept while it is hidden. The module's own components are loaded by the previewer's system
/// class loader, so the window starts it again after every build (<see cref="PreviewHost{TTarget, TRequest}.Restart"/>)
/// to draw the rebuilt classes; one that hangs is started again with the next drawing.</summary>
public sealed class FormPreviewHost() : PreviewHost<FormPreviewTarget, FormPreviewRequest>(
    FormPreviewProcess.Start, "The preview stopped answering: it starts again as you type");
