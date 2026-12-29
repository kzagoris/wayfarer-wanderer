// From Passenger 7894717d5 src/Passenger.App/CSharp/ExtractInterfaceDialog.cs, MIT (notices/Passenger/LICENSE): English literals
// in place of Words. No file name, as Java names the file by the interface; whether the class's uses take the interface.
using Avalonia.Controls;
using Avalonia.Layout;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App.Refactoring;

/// <summary>Extract Interface: the interface's name, the class's public methods and constants to give it, each checked to go, all of them at first, and whether what uses the class
/// takes the interface where that will do.</summary>
internal sealed class ExtractInterfaceDialog : RefactoringDialog
{
    private readonly JavaRefactoringSubject subject;
    private readonly JavaRefactoringRequest at;
    private readonly List<RefactoringCheck> members;
    private readonly ListBox memberList;

    public ExtractInterfaceDialog(JavaRefactoringSubject subject, JavaRefactoringRequest at, RefactoringWork work)
        : base("Extract Interface", "Name the interface and choose its members",
            $"Make an interface of the chosen members of {subject.Name}, in the same package, that {subject.Name} implements.", work)
    {
        this.subject = subject;
        this.at = at;
        NameBox = Field(string.Empty);
        NameBox.PlaceholderText = $"What {subject.Name} is to others";
        TypedText.Hear(NameBox, Changed);
        members = [.. (subject.Members ?? []).Select(member => new RefactoringCheck(member.Text, member, member.Chosen))];
        memberList = CheckList(members, out Control listFrame, "Members");
        SelectAllButton = new Button { Content = "Select All" };
        SelectNoneButton = new Button { Content = "Select None" };
        SelectAllButton.Click += (_, _) => Check(true);
        SelectNoneButton.Click += (_, _) => Check(false);
        ReplaceBox = new CheckBox { Content = new WrappingWords { Text = $"Use the interface instead of {subject.Name} where possible" } };
        ReplaceBox.IsCheckedChanged += (_, _) => Changed();

        Options = new StackPanel
        {
            Spacing = FormRows.Between,
            Children =
            {
                Row("Interface name", NameBox),
                Row("Members to form the interface", listFrame, top: true),
                Row(null, new StackPanel { Orientation = Orientation.Horizontal, Spacing = Gaps.Normal, Children = { SelectAllButton, SelectNoneButton } }),
                Row(null, ReplaceBox),
            },
        };
        Changed();
        FirstKeys = NameBox;
    }

    public TextBox NameBox { get; }

    public CheckBox ReplaceBox { get; }

    public Button SelectAllButton { get; }

    public Button SelectNoneButton { get; }

    /// <summary>Each member offered, by how it reads, and whether it is checked to go.</summary>
    public IReadOnlyList<(string Text, bool Chosen)> Members => [.. members.Select(m => (m.Name, m.IsChosen))];

    /// <summary>The check box of the member offered at <paramref name="at"/>, in sight, for a click.</summary>
    public CheckBox? MemberBox(int at) => CheckRows.BoxOf(memberList, at);

    protected override string? Check() => WhyNotName(Written(NameBox), "the interface's name")
        ?? (Written(NameBox) == subject.Name ? $"{subject.Name} is the class's own name" : null)
        ?? (members.Any(m => m.IsChosen) ? null : "Choose at least one member");

    protected override JavaRefactoringRequest Asked() => at with
    {
        Id = subject.Id,
        Name = Written(NameBox),
        Members = [.. members.Where(m => m.IsChosen).Select(m => ((JavaChoice)m.Value).Id)],
        Replace = ReplaceBox.IsChecked == true,
    };

    private void Check(bool on)
    {
        foreach (RefactoringCheck member in members)
        {
            member.IsChosen = on;
        }
    }
}
