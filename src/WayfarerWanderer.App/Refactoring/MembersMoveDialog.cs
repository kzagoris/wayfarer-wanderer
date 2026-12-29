// From Passenger 7894717d5 src/Passenger.App/CSharp/MembersMoveDialog.cs, MIT (notices/Passenger/LICENSE): English literals in
// place of Words. JDT pushes members down to every direct subclass, so those are said and not chosen.
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Passenger.Editor;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App.Refactoring;

/// <summary>The Pull Members Up and Push Members Down dialogs: the class or interface to pull up to, or the subclasses that are pushed down to, and the class's members in a table of which
/// go and which are left abstract (in the class pulled up to, or the one pushed down from), the one the caret is in chosen at first.</summary>
internal sealed class MembersMoveDialog : RefactoringDialog
{
    private const string Columns = "*,120";

    private readonly bool up;
    private readonly JavaRefactoringSubject subject;
    private readonly JavaRefactoringRequest at;
    private readonly IReadOnlyList<JavaChoice> types;
    private readonly List<(JavaChoice Member, CheckBox Moved, CheckBox Abstract)> members = [];

    private MembersMoveDialog(JavaRefactoringSubject subject, JavaRefactoringRequest at, bool up, RefactoringWork work)
        : base(up ? "Pull Members Up" : "Push Members Down", up ? "Choose where to and the members" : "Choose the members",
            up ? $"Move members of {subject.Name} to a class it extends or an interface it implements." : $"Move members of {subject.Name} to the classes that extend it.", work)
    {
        this.up = up;
        this.subject = subject;
        this.at = at;
        types = subject.Types ?? [];
        BaseBox = new FormDropDown { ItemsSource = DropDown.Choices(types.Select(type => type.Text)), SelectedIndex = types.Count > 0 ? 0 : -1 };
        BaseBox.SelectionChanged += (_, _) => Changed();

        StackPanel options = new() { Spacing = FormRows.Between };
        if (up)
        {
            options.Children.Add(Row("Pull up to", BaseBox));
        }
        else
        {
            options.Children.Add(Row("Push down to", new WrappingWords { Text = string.Join(", ", types.Select(type => type.Text)) }));
        }

        ColumnTitles titles = ColumnTitles.Of(Columns, ["Members", up ? "Only declare" : "Keep abstract"]);
        StackPanel rows = new() { Margin = new Thickness(0, Gaps.Tight), Spacing = Gaps.Hair };
        foreach (JavaChoice member in subject.Members ?? [])
        {
            CheckBox moved = new() { Content = member.Text, Margin = new Thickness(Gaps.Normal, 0, 0, 0), IsChecked = member.Chosen };
            CheckBox made = new() { Margin = new Thickness(Gaps.Normal, 0, 0, 0) };
            AutomationProperties.SetName(made, up ? $"Only declare {member.Text} there" : $"Keep {member.Text} abstract here");
            moved.IsCheckedChanged += (_, _) => Changed();
            made.IsCheckedChanged += (_, _) => Changed();
            Grid.SetColumn(made, 1);
            Grid row = new() { ColumnDefinitions = new ColumnDefinitions(Columns) };
            row.Children.Add(moved);
            row.Children.Add(made);
            members.Add((member, moved, made));
            rows.Children.Add(row);
        }
        Border tableFrame = new()
        {
            Classes = { StyleClasses.Framed },
            ClipToBounds = true,
            Child = new DockPanel { Children = { titles, new ScrollViewer { Content = rows, MaxHeight = 260, MinHeight = 100 } } },
        };
        options.Children.Add(Row(up ? "Members to pull up" : "Members to push down", tableFrame, top: true));
        Options = options;
        Changed();
        FirstKeys = up ? BaseBox : members.Count > 0 ? members[0].Moved : NextButton;
    }

    public static MembersMoveDialog PullUp(JavaRefactoringSubject subject, JavaRefactoringRequest at, RefactoringWork work) => new(subject, at, up: true, work);

    public static MembersMoveDialog PushDown(JavaRefactoringSubject subject, JavaRefactoringRequest at, RefactoringWork work) => new(subject, at, up: false, work);

    /// <summary>The class or interface pulled up to, for Pull Members Up.</summary>
    public ComboBox BaseBox { get; }

    /// <summary>Each member offered, by how it reads, with its check boxes: whether it goes, and whether it is left abstract.</summary>
    public IReadOnlyList<(string Text, CheckBox Moved, CheckBox Abstract)> Members => [.. members.Select(m => (m.Member.Text, m.Moved, m.Abstract))];

    protected override string? Check()
    {
        bool intoInterface = up && BaseBox.SelectedIndex >= 0 && types[BaseBox.SelectedIndex].Kind == "interface";
        foreach ((JavaChoice member, CheckBox moved, CheckBox made) in members)
        {
            // An interface declares whatever is pulled up; a field has no abstract form.
            made.IsEnabled = moved.IsChecked == true && !intoInterface && member.CanBeAbstract;
            if (!made.IsEnabled && made.IsChecked == true)
            {
                made.IsChecked = false;
            }
        }
        return members.Any(m => m.Moved.IsChecked == true) ? null : up ? "Choose at least one member to pull up" : "Choose at least one member to push down";
    }

    protected override JavaRefactoringRequest Asked() => at with
    {
        Id = subject.Id,
        Target = up && types.Count > 0 ? types[Math.Max(0, BaseBox.SelectedIndex)].Id : null,
        Members = [.. members.Where(m => m.Moved.IsChecked == true).Select(m => m.Member.Id)],
        Made = [.. members.Where(m => m.Moved.IsChecked == true && m.Abstract.IsChecked == true).Select(m => m.Member.Id)],
    };
}
