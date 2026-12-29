// From Passenger 7894717d5 src/Passenger.App/CSharp/RefactoringDialog.cs, MIT (notices/Passenger/LICENSE): English
// literals in place of Words. Next does not make the refactoring but shows what it would change
// (RefactoringPreview), which Refactor then makes and Back leaves; what is asked is JDT LS's.
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Passenger.Core;
using Passenger.Editor;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App.Refactoring;

/// <summary>A choice of a refactoring's to check, with what it stands for.</summary>
internal sealed class RefactoringCheck(string name, object value, bool chosen) : ICheckChoice, INotifyPropertyChanged
{
    private bool isChosen = chosen;

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Name { get; } = name;

    public string Detail => string.Empty;

    public object Value { get; } = value;

    public bool CanChoose => true;

    public bool IsChosen
    {
        get => isChosen;
        set
        {
            if (isChosen != value)
            {
                isChosen = value;
                PropertyChanged?.Invoke(this, new(nameof(IsChosen)));
            }
        }
    }
}

/// <summary>What a refactoring's dialog asks of the window: the changes worked out for what was chosen, or why there are none; and those changes made, for the same options, or why they
/// were not, or what they come to by now where that is no longer what was looked at.</summary>
internal sealed record RefactoringWork(Func<JavaRefactoringRequest, CancellationToken, Task<(PreparedRefactoring? Prepared, string? WhyNot)>> PrepareAsync,
    Func<PreparedRefactoring, JavaRefactoringRequest, CancellationToken, Task<(PreparedRefactoring? Changed, string? WhyNot)>> MakeAsync);

/// <summary>The frame of the refactoring dialogs: the refactoring's name in the title bar, the page's title and what to do above its options, and Preview and Cancel below, with why the
/// options will not do beside them. Preview has the changes worked out and shows them in place of the options (<see cref="RefactoringPreview"/>); Refactor makes them and closes the
/// dialog with true, and Back goes to the options again. Refused, the dialog stays open saying why. Escape cancels, what is being worked out too.</summary>
internal abstract class RefactoringDialog : IdeWindow
{
    private const string PreviewWords = "Preview", RefactorWords = "Refactor";

    private readonly TextBlock problem = new WrappingWords { Name = "RefactoringProblem", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, Gaps.Wide, 0) };
    private readonly TextBlock about = new WrappingWords { Classes = { StyleClasses.Muted } };
    private readonly Decorator body = new();
    private readonly RefactoringWork work;
    private readonly string description;
    private readonly double width;
    private readonly CancellationTokenSource closed = new();
    private Control? options;
    private bool running;

    protected RefactoringDialog(string title, string page, string description, RefactoringWork work, double width = DialogWidths.Form)
    {
        ArgumentNullException.ThrowIfNull(work);
        this.work = work;
        this.description = description;
        this.width = width;
        FormRows.Scope(this);
        Title = title;
        DialogWidths.Fix(this, width);

        NextButton = DialogFooter.Default(PreviewWords);
        NextButton.Name = "RefactoringNext";
        NextButton.Click += (_, _) => IdeErrors.Observe(NextAsync());
        BackButton = new Button { Name = "RefactoringBack", Content = "Back", IsVisible = false };
        BackButton.Click += (_, _) => ShowOptions();
        problem.Classes.Add(StyleClasses.Error);
        about.Text = description;
        Content = DialogFooter.Headed(page, about, body, DialogFooter.OkCancel(NextButton, () => Close(false), problem, BackButton));
        Closed += (_, _) => closed.Cancel();
    }

    /// <summary>Shows what the options would change, and then makes it.</summary>
    public Button NextButton { get; }

    /// <summary>Goes from the changes to the options again.</summary>
    public Button BackButton { get; }

    /// <summary>Why the options will not do, or why the refactoring was refused; empty when neither.</summary>
    public string Problem => problem.Text ?? string.Empty;

    /// <summary>The changes while they are shown; null over the options.</summary>
    public RefactoringPreview? Preview => body.Child as RefactoringPreview;

    /// <summary>The page's options, between its title and its buttons.</summary>
    protected Control? Options
    {
        get => options;
        set => body.Child = options = value;
    }

    /// <summary>Why the options as they stand will not do, checked as they change; null when they will.</summary>
    protected abstract string? Check();

    /// <summary>What is asked of the server by the options as they stand.</summary>
    protected abstract JavaRefactoringRequest Asked();

    /// <summary>Checks the options again, for a dialog whose options just changed: Preview refuses them while they will not do, saying why once the person has had a hand in them (the
    /// options it opens with say nothing yet).</summary>
    protected void Changed()
    {
        string? why = Check();
        Refuse(IsVisible ? why : null);
        GreyNext(why);
    }

    /// <summary>Shows changes worked out already.</summary>
    protected void Show(PreparedRefactoring prepared)
    {
        ArgumentNullException.ThrowIfNull(prepared);
        body.Child = new RefactoringPreview(prepared, () => GreyNext(Preview?.WhyNot));
        about.Text = About(prepared);
        NextButton.Content = RefactorWords;
        BackButton.IsVisible = options is not null;
        problem.Text = null;
        Widen(DialogWidths.Workspace);
        GreyNext(Preview!.WhyNot);
    }

    /// <summary>What is said over changes.</summary>
    protected virtual string About(PreparedRefactoring prepared) => $"{prepared.Title}. {Plural.Of(prepared.Files.Count, "file")} will change.";

    private void ShowOptions()
    {
        body.Child = options;
        about.Text = description;
        NextButton.Content = PreviewWords;
        BackButton.IsVisible = false;
        Widen(width);
        Changed();
    }

    /// <summary>Takes another width over the same middle.</summary>
    private void Widen(double to)
    {
        if (IsVisible && Width != to)
        {
            Position = Position.WithX(Position.X - (int)((to - Width) / 2 * RenderScaling));
        }
        Width = to;
        if (IsVisible)
        {
            FitToScreen(keepPlace: true);
        }
    }

    private void Refuse(string? why)
    {
        problem.Text = why;
        GreyNext(why);
    }

    /// <summary>The default button greyed, saying why, while the options will not do or what they come to is being worked out.</summary>
    private void GreyNext(string? why) => ToolButtons.Grey(NextButton, why ?? (running ? Refusals.UnderWay : null));

    internal async Task NextAsync()
    {
        if (running)
        {
            return;
        }
        RefactoringPreview? looked = Preview;
        if (looked is not null ? looked.WhyNot is not null : Check() is not null)
        {
            if (looked is null)
            {
                Refuse(Check());
            }
            return;
        }
        running = true;
        problem.Text = null;
        GreyNext(null);
        // The options are what the changes are worked out for, and those are what was looked at: they stand still until then.
        body.IsEnabled = BackButton.IsEnabled = false;
        BackgroundWork.Begin();
        PreparedRefactoring? prepared;
        string? refused;
        try
        {
            (prepared, refused) = looked is null ? await work.PrepareAsync(Asked(), closed.Token) : await work.MakeAsync(looked.Prepared, Asked(), closed.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        finally
        {
            running = false;
            body.IsEnabled = BackButton.IsEnabled = true;
            BackgroundWork.End();
        }
        if (closed.IsCancellationRequested)
        {
            return;
        }
        if (prepared is not null)
        {
            Show(prepared);
            problem.Text = looked is null ? null : "The code changed since, and this is what it comes to now: look at it again";
            return;
        }
        if (looked is not null && refused is null)
        {
            Close(true);
            return;
        }
        // Not a fault of the options to grey the button by: what the server found may be put right in the files.
        problem.Text = refused;
        GreyNext(null);
    }

    /// <summary>A list of choices to check, as every list of check rows is (<see cref="CheckRows.List"/>): one stop of Tab, arrows within it, Space checking the chosen row and Enter
    /// going on; the options checked again as a choice changes, the list framed and scrolling past <paramref name="highest"/>, under its column's title where given.</summary>
    protected ListBox CheckList(IReadOnlyList<RefactoringCheck> choices, out Control framed, string? title = null, double highest = 240)
    {
        ArgumentNullException.ThrowIfNull(choices);
        ListBox list = CheckRows.List(choices, () => IdeErrors.Observe(NextAsync()));
        list.SelectedIndex = choices.Count > 0 ? 0 : -1;
        foreach (RefactoringCheck choice in choices)
        {
            choice.PropertyChanged += (_, _) => Changed();
        }
        Control rows = title is null ? list : new DockPanel { Children = { ColumnTitles.Of("*", [title]), list } };
        framed = new Border { Classes = { StyleClasses.Framed }, ClipToBounds = true, Child = rows, MaxHeight = highest };
        return list;
    }

    /// <summary>A label and what it names, a form's row (<see cref="FormRows"/>), the label at the top of a tall field.</summary>
    protected static Control Row(string? label, Control editor, bool top = false) => FormRows.Of(label, editor, top);

    protected static TextBox Field(string? text) => new() { Text = text ?? string.Empty };

    protected static string Written(TextBox box) => box?.Text?.Trim() ?? string.Empty;

    /// <summary>Why a name is none of Java's; null where it is one.</summary>
    internal static string? WhyNotName(string name, string what) =>
        name.Length == 0 ? $"Type {what}"
        : JavaWords.IsName(name) ? null
        : JavaWords.IsReserved(name) ? $"{name} is a word of Java's own" : $"{name} is not a name in Java";
}

/// <summary>What Java takes for a name.</summary>
internal static class JavaWords
{
    private static readonly HashSet<string> Reserved = new(StringComparer.Ordinal)
    {
        "abstract", "assert", "boolean", "break", "byte", "case", "catch", "char", "class", "const", "continue", "default", "do", "double", "else", "enum", "extends", "final",
        "finally", "float", "for", "goto", "if", "implements", "import", "instanceof", "int", "interface", "long", "native", "new", "package", "private", "protected", "public",
        "return", "short", "static", "strictfp", "super", "switch", "synchronized", "this", "throw", "throws", "transient", "try", "void", "volatile", "while", "true", "false", "null", "_",
    };

    public static bool IsReserved(string name) => Reserved.Contains(name);

    public static bool IsName(string name) => name.Length > 0 && !IsReserved(name) && (char.IsLetter(name[0]) || name[0] is '_' or '$') && name.All(c => char.IsLetterOrDigit(c) || c is '_' or '$');
}
