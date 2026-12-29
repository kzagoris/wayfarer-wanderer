// From Passenger 7894717d5 src/Passenger.App/CSharp/MoveTypeDialog.cs, MIT (notices/Passenger/LICENSE): English literals in place
// of Words. Java's ways to move: a class to a package, a file of its own or another class, a static member to a class, a
// method to a parameter's or field's, a package to another name.
using Avalonia.Automation;
using Avalonia.Controls;
using Passenger.Editor;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App.Refactoring;

/// <summary>Move: how a class, member or package moves, and where to: a class or package chosen from a list that typing narrows, or a package's new name. What uses it follows.</summary>
internal sealed class MoveDialog : RefactoringDialog
{
    private readonly JavaRefactoringSubject subject;
    private readonly JavaRefactoringRequest at;
    private readonly IReadOnlyList<JavaMoveWay> ways;
    private readonly Control wayRow, targetRow, nameRow, belowRow;
    private readonly TextBlock nameLabel;

    public MoveDialog(JavaRefactoringSubject subject, JavaRefactoringRequest at, RefactoringWork work)
        : base("Move", "Choose where to", $"Move {subject.Text} and change what uses it." + (subject.Note is { } note ? " " + note : string.Empty), work)
    {
        this.subject = subject;
        this.at = at;
        ways = subject.Ways ?? [];
        WayBox = new FormDropDown { ItemsSource = DropDown.Choices(ways.Select(way => way.Text)), SelectedIndex = ways.Count > 0 ? 0 : -1 };
        FilterBox = Field(string.Empty);
        FilterBox.PlaceholderText = "Type to narrow";
        AutomationProperties.SetName(FilterBox, "Narrow the list");
        TargetList = new ListBox { Name = "MoveTargets", Classes = { StyleClasses.Tree }, Height = 200 };
        AutomationProperties.SetName(TargetList, "Where to");
        NameBox = Field(string.Empty);
        BelowBox = new CheckBox { Content = "Move its subpackages too", IsChecked = true };
        TypedText.Hear(FilterBox, Narrow);
        TypedText.Hear(NameBox, Changed);
        TargetList.SelectionChanged += (_, _) => Changed();
        BelowBox.IsCheckedChanged += (_, _) => Changed();
        WayBox.SelectionChanged += (_, _) => ShowWay();
        wayRow = Row("Move", WayBox);
        targetRow = Row("Where to", new StackPanel
        {
            Spacing = Gaps.Tight,
            Children = { FilterBox, new Border { Classes = { StyleClasses.Framed }, ClipToBounds = true, Child = TargetList } },
        }, top: true);
        nameRow = FormRows.Of("Package name", NameBox, out nameLabel);
        belowRow = Row(null, BelowBox);
        wayRow.IsVisible = ways.Count > 1;
        Options = new StackPanel { Spacing = FormRows.Between, Children = { wayRow, targetRow, nameRow, belowRow } };
        ShowWay();
        FirstKeys = ways.Count > 1 ? WayBox : targetRow.IsVisible ? FilterBox : nameRow.IsVisible ? NameBox : NextButton;
    }

    /// <summary>How it moves, where there is more than one way.</summary>
    public ComboBox WayBox { get; }

    /// <summary>Narrows the list.</summary>
    public TextBox FilterBox { get; }

    /// <summary>Where it can go.</summary>
    public ListBox TargetList { get; }

    /// <summary>The package's new name, or what the class calls its outer object.</summary>
    public TextBox NameBox { get; }

    public CheckBox BelowBox { get; }

    private JavaMoveWay? Way => WayBox.SelectedIndex is >= 0 and int at && at < ways.Count ? ways[at] : null;

    protected override string? Check()
    {
        if (Way is not { } way)
        {
            return "There is nowhere to move it";
        }
        if (way.Id == "package")
        {
            string name = Written(NameBox);
            return name.Length == 0 ? "Type the package's name"
                : name.Split('.').Any(part => !JavaWords.IsName(part)) ? $"{name} is not a package's name"
                : name == way.Name ? "The package is called that already" : null;
        }
        if (way.Id == "file")
        {
            return way.Name is null ? null : WhyNotName(Written(NameBox), "what the class calls the outer object");
        }
        return way.Targets is not { Count: > 0 } ? way.Id == "folder" ? "There is no other package in its source folder: make one first" : "There is no other class to move it to"
            : TargetList.SelectedItem is JavaTarget ? null : "Choose where to";
    }

    protected override JavaRefactoringRequest Asked() => at with
    {
        Id = subject.Id,
        To = Way!.Id,
        Target = targetRow.IsVisible ? (TargetList.SelectedItem as JavaTarget)?.Choice.Id : null,
        Name = nameRow.IsVisible ? Written(NameBox) : null,
        Below = Way.Id == "package" && BelowBox.IsChecked == true,
    };

    private void ShowWay()
    {
        JavaMoveWay? way = Way;
        targetRow.IsVisible = way?.Targets is not null || way?.Id is "folder" or "class" or "target";
        nameRow.IsVisible = way?.Name is not null;
        nameLabel.Text = way?.Id == "file" ? "Call the outer object" : "Package name";
        belowRow.IsVisible = way?.Id == "package";
        TypedText.Set(NameBox, way?.Name ?? string.Empty);
        TypedText.Set(FilterBox, string.Empty);
        Narrow();
    }

    private void Narrow()
    {
        string typed = Written(FilterBox);
        JavaTarget[] shown = [.. (Way?.Targets ?? []).Where(target => target.Text.Contains(typed, StringComparison.OrdinalIgnoreCase)).Select(target => new JavaTarget(target))];
        TargetList.ItemsSource = shown;
        TargetList.SelectedIndex = shown.Length == 1 || typed.Length > 0 && shown.Length > 0 ? 0 : -1;
        Changed();
    }
}

/// <summary>A place to move to, as its row reads.</summary>
internal sealed record JavaTarget(JavaChoice Choice)
{
    public override string ToString() => Choice.Text;
}
