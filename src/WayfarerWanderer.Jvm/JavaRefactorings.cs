using System.Text.Json;
using System.Text.Json.Serialization;

namespace WayfarerWanderer.Jvm;

/// <summary>A parameter of a signature: which it was of the old ones (-1 for a new one), its type and name, and what every call passes for a new one.</summary>
public sealed record JavaParameter(int From, string Type, string Name, string? Value = null);

/// <summary>A member, class or package to choose: whether it is chosen at first, and whether it can be left abstract.</summary>
public sealed record JavaChoice(string Id, string Text, string Kind, bool Chosen, bool CanBeAbstract)
{
    /// <summary>Its name alone: <c>add</c> of <c>add(int): void</c>, <c>LIMIT</c> of <c>LIMIT: int</c>.</summary>
    [JsonIgnore]
    public string Name => Text.IndexOfAny(['(', ':']) is >= 0 and int end ? Text[..end] : Text;
}

/// <summary>One way to move something: to another package (<c>folder</c>), a package's new name (<c>package</c>), a file of its own (<c>file</c>), another class
/// (<c>class</c>), or the class of a parameter or field (<c>target</c>). <see cref="Name"/> is the package's name now, or what the outer object is to be called.</summary>
public sealed record JavaMoveWay(string Id, string Text, IReadOnlyList<JavaChoice>? Targets = null, string? Name = null);

/// <summary>What a refactoring is of, with what it can be given; or why it is none of this (<see cref="Problem"/>).</summary>
public sealed record JavaRefactoringSubject
{
    /// <summary>Why the refactoring is not to be had there; null where it is.</summary>
    public string? Problem { get; init; }

    /// <summary>The server's own name of it, by which it is asked for again.</summary>
    public string? Id { get; init; }

    public string? Kind { get; init; }

    public string? Name { get; init; }

    /// <summary>A class's or package's whole name; a member's own.</summary>
    public string? Qualified { get; init; }

    /// <summary>How it reads: a method with its parameters and what it returns.</summary>
    public string? Text { get; init; }

    /// <summary>What else changes with it, for the person.</summary>
    public string? Note { get; init; }

    public bool IsConstructor { get; init; }

    public string? ReturnType { get; init; }

    public string? Visibility { get; init; }

    public IReadOnlyList<string>? Visibilities { get; init; }

    public IReadOnlyList<JavaParameter>? Parameters { get; init; }

    public IReadOnlyList<JavaChoice>? Members { get; init; }

    public IReadOnlyList<JavaChoice>? Types { get; init; }

    public IReadOnlyList<JavaMoveWay>? Ways { get; init; }
}

/// <summary>What is asked of the server: the refactoring, where, and what was chosen.</summary>
public sealed record JavaRefactoringRequest(string Kind, string Uri, int Offset)
{
    public string? Id { get; init; }

    /// <summary>The new name: the method's, the interface's, the package's, or that of the outer object.</summary>
    public string? Name { get; init; }

    public string? ReturnType { get; init; }

    public string? Visibility { get; init; }

    public IReadOnlyList<JavaParameter>? Parameters { get; init; }

    /// <summary>The members that move, by their ids.</summary>
    public IReadOnlyList<string>? Members { get; init; }

    /// <summary>Those of them left abstract where they were, or declared where they go.</summary>
    public IReadOnlyList<string>? Made { get; init; }

    /// <summary>The class or package moved to, by its id.</summary>
    public string? Target { get; init; }

    /// <summary>The way it moves (<see cref="JavaMoveWay.Id"/>).</summary>
    public string? To { get; init; }

    /// <summary>Whether the class is replaced by its new interface where that will do.</summary>
    public bool Replace { get; init; }

    /// <summary>Whether a package's subpackages move with it.</summary>
    public bool Below { get; init; }
}

/// <summary>What the server found: how serious (<c>info</c>, <c>warning</c>, <c>error</c>) and where, its line from 1 and 0 for none.</summary>
public sealed record JavaRefactoringProblem(string Severity, string Text, string? Path = null, int Line = 0);

/// <summary>A place that uses what is to be deleted, or that would not compile without it; its line from 1.</summary>
public sealed record JavaUsage(string Path, int Line, string Text, string Kind);

/// <summary>A file as it is to be: where it moves, whether it is made or deleted, the SHA-256 of the text the server had of it, and the text it is to have (null
/// where that stays).</summary>
public sealed record JavaRefactoredFile(string Uri, string? To, bool Created, bool Deleted, string? Before, string? Text);

/// <summary>What a refactoring would change, or why it is refused.</summary>
public sealed record JavaRefactoringResult
{
    public string? Refused { get; init; }

    public string? Title { get; init; }

    public IReadOnlyList<JavaRefactoringProblem>? Problems { get; init; }

    public IReadOnlyList<JavaUsage>? Usages { get; init; }

    public IReadOnlyList<JavaRefactoredFile>? Files { get; init; }
}

/// <summary>The refactorings with choices to make, as Wayfarer's extension of JDT LS (<c>Jdtls/Refactorings.java</c>) works them out with JDT's own: what one is of
/// (<see cref="DescribeAsync"/>), and every file it changes as it is to be (<see cref="ChangeAsync"/>). Neither changes anything.</summary>
public static class JavaRefactorings
{
    public const string ChangeSignature = "changeSignature";
    public const string Move = "move";
    public const string SafeDelete = "safeDelete";
    public const string ExtractInterface = "extractInterface";
    public const string PullMembersUp = "pullMembersUp";
    public const string PushMembersDown = "pushMembersDown";

    /// <summary>The commands of the extension.</summary>
    public const string DescribeCommand = "wayfarer.refactor.describe", ChangeCommand = "wayfarer.refactor.change", FittingCommand = "wayfarer.refactor.fitting";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    /// <summary>What a refactoring at a place is of, or why there is none.</summary>
    public static Task<JavaRefactoringSubject> DescribeAsync(JvmLanguageClient java, JavaRefactoringRequest asked, JvmAnswerMark mark, CancellationToken cancel) =>
        AskAsync<JavaRefactoringSubject>(java, DescribeCommand, asked, mark, cancel);

    /// <summary>What the refactoring would change.</summary>
    public static Task<JavaRefactoringResult> ChangeAsync(JvmLanguageClient java, JavaRefactoringRequest asked, JvmAnswerMark mark, CancellationToken cancel) =>
        AskAsync<JavaRefactoringResult>(java, ChangeCommand, asked, mark, cancel);

    /// <summary>Of each refactoring why it is not to be had at a place, empty where it is.</summary>
    public static Task<Dictionary<string, string>> FittingAsync(JvmLanguageClient java, string path, int offset, JvmAnswerMark mark, CancellationToken cancel) =>
        AskAsync<Dictionary<string, string>>(java, FittingCommand, new JavaRefactoringRequest(ChangeSignature, new Uri(path).AbsoluteUri, offset), mark, cancel);

    private static async Task<T> AskAsync<T>(JvmLanguageClient java, string command, JavaRefactoringRequest asked, JvmAnswerMark mark, CancellationToken cancel)
    {
        ArgumentNullException.ThrowIfNull(java);
        JsonElement answer = await java.ExecuteCommandAsync(command, JsonSerializer.SerializeToElement(new[] { asked }, Json), _ => Task.FromResult(false), cancel, mark).ConfigureAwait(false);
        return mark?.WhyNot is { } since ? throw new KotlinAnswerNotCurrentException(since)
            : answer.Deserialize<T>(Json) ?? throw new InvalidDataException("The Java language server gave no answer.");
    }
}
