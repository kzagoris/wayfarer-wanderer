// From Passenger fcbf2fbb7 src/Passenger.App/OpenProjectDialog.cs, MIT (notices/Passenger/LICENSE): English
// literals in place of Words. Where a folder opens from a window that has one: This Window (the default), New
// Window and Cancel, in that order, and Don't ask again, which makes the answer Settings' Open project in.
// Escape cancels.
using Avalonia.Controls;
using Passenger.Core;
using WayfarerWanderer.App.Shell;

namespace WayfarerWanderer.App;

/// <summary>Where a folder opened over the one open goes: this window, or a window of its own.</summary>
public enum OpenProjectWhere
{
    ThisWindow,
    NewWindow,
}

/// <summary>The question asked as a folder is opened from a window that has one, naming what it opens: "Where
/// would you like to open the folder 'Name'?", under Open Folder.</summary>
public sealed class OpenProjectDialog : IdeWindow
{
    public const string ThisWindow = "This Window";
    public const string NewWindow = "New Window";

    private readonly CheckBox remember = DialogFooter.DontAskAgain();

    /// <param name="folder">The folder opened, its path canonical.</param>
    public OpenProjectDialog(string folder)
    {
        string name = Path.GetFileName(Path.TrimEndingDirectorySeparator(PathNames.Canonical(folder)));
        Question = $"Where would you like to open the folder '{name}'?";
        ThisWindowButton = DialogFooter.Default(ThisWindow);
        NewWindowButton = new Button { Content = NewWindow };
        CancelButton = DialogFooter.Cancel(Close);
        ThisWindowButton.Click += (_, _) => Choose(OpenProjectWhere.ThisWindow);
        NewWindowButton.Click += (_, _) => Choose(OpenProjectWhere.NewWindow);
        DialogFooter.Question(this, "Open Folder", [DialogFooter.Paragraph(Question)],
            DialogFooter.Answers(ThisWindowButton, NewWindowButton, CancelButton), remember);
    }

    /// <summary>What it asks.</summary>
    public string Question { get; }

    /// <summary>The This Window answer, the default.</summary>
    public Button ThisWindowButton { get; }

    /// <summary>The New Window answer.</summary>
    public Button NewWindowButton { get; }

    /// <summary>The Cancel answer: Escape clicks it too.</summary>
    public Button CancelButton { get; }

    /// <summary>Don't ask again, beside the answers: ticked, the answer chosen is kept as Settings' Open project in.</summary>
    public CheckBox RememberChoice => remember;

    /// <summary>Whether Don't ask again is ticked, which keeps the answer, never a Cancel.</summary>
    public bool Remember => remember.IsChecked == true;

    /// <summary>Where the person chose to open it, or null once cancelled (or while it is still asking).</summary>
    public OpenProjectWhere? Chosen { get; private set; }

    private void Choose(OpenProjectWhere where)
    {
        Chosen = where;
        Close();
    }
}
