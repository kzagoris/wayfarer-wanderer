using Passenger.Core;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App.Refactoring;

/// <summary>Safe Delete: every place that uses what is to be deleted and the files without it, worked out as it opens. Where anything uses it the person has to say so to have it
/// deleted anyway; nothing else is asked.</summary>
internal sealed class SafeDeleteDialog : RefactoringDialog
{
    private readonly JavaRefactoringRequest at;
    private readonly string note;

    public SafeDeleteDialog(JavaRefactoringSubject subject, JavaRefactoringRequest at, PreparedRefactoring prepared, RefactoringWork work)
        : base("Safe Delete", $"Delete {subject.Text}", subject.Note ?? string.Empty, work, DialogWidths.Workspace)
    {
        this.at = at;
        note = subject.Note is { } said ? $" {said}" : string.Empty;
        Show(prepared);
        FirstKeys = Preview!.AgreeBox ?? (Avalonia.Controls.Control)NextButton;
    }

    protected override string About(PreparedRefactoring prepared) =>
        $"{(prepared.Agree is null ? "Nothing uses it." : "It is still used.")} {Plural.Of(prepared.Files.Count, "file")} will change.{note}";

    protected override string? Check() => null;

    protected override JavaRefactoringRequest Asked() => at;
}
