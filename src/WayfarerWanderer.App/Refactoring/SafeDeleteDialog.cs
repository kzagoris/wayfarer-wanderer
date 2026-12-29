using WayfarerWanderer.App.Shell;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App.Refactoring;

/// <summary>Safe Delete: every place that uses what is to be deleted and the files without it, worked out as it opens. Where anything uses it the person has to say so to have it
/// deleted anyway; nothing else is asked.</summary>
internal sealed class SafeDeleteDialog : RefactoringDialog
{
    private readonly JavaRefactoringRequest at;

    public SafeDeleteDialog(JavaRefactoringSubject subject, JavaRefactoringRequest at, PreparedRefactoring prepared, RefactoringWork work)
        : base("Safe Delete", prepared.Agree is null ? $"Nothing uses {subject.Text}" : $"{subject.Text} is used", subject.Note ?? string.Empty, work, DialogWidths.Workspace)
    {
        this.at = at;
        Show(prepared);
        FirstKeys = Preview!.AgreeBox ?? (Avalonia.Controls.Control)NextButton;
    }

    protected override string? Check() => null;

    protected override JavaRefactoringRequest Asked() => at;
}
