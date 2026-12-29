using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App.Refactoring;

/// <summary>A file as a refactoring makes it, for the person to look at: where it is and what becomes of it, its text before and after.</summary>
internal sealed record RefactoredFileShown(string Path, string Place, string Action, string Before, string After)
{
    /// <summary>Where it is now, whose <see cref="Path"/> is where it goes for one moved.</summary>
    public string From { get; init; } = Path;

    public bool IsNew => Action == "New";

    public bool IsDeleted => Action == "Deleted";
}

/// <summary>A line over the files' changes: something the person is to know, with where it is.</summary>
internal sealed record RefactoringNote(string Text, string? Place, bool IsProblem);

/// <summary>A refactoring worked out and not made yet: what it changes, what is to be known of it, and what the person has to say they have seen before it is made
/// (<see cref="Agree"/>), null where nothing is.</summary>
internal sealed class PreparedRefactoring
{
    public required string Title { get; init; }

    public required IReadOnlyList<RefactoredFileShown> Files { get; init; }

    public required IReadOnlyList<RefactoringNote> Notes { get; init; }

    public string? Agree { get; init; }

    /// <summary>Whether it comes to the same as <paramref name="other"/>, down to each text and each thing to be known.</summary>
    public bool IsAs(PreparedRefactoring other) => Title == other.Title && Agree == other.Agree && Files.SequenceEqual(other.Files) && Notes.SequenceEqual(other.Notes);

    internal required WorkspaceEditPlan Plan { get; init; }

    internal required string Root { get; init; }

    /// <summary>The Java file it was asked in, whose model it is of.</summary>
    internal required string ContextPath { get; init; }

    internal required WorkspaceSnapshot? Model { get; init; }

    internal required ProjectSession? Session { get; init; }

    internal required long Generation { get; init; }

    internal required JvmAnswerMark Mark { get; init; }
}
