// From Passenger 8a1df7e4 src/Passenger.App/ConfirmDialog.cs, MIT (notices/Passenger/LICENSE): the agents' input cut.
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace WayfarerWanderer.App.Shell;

/// <summary>Asks before something that cannot be undone: what happens, what it happens to when there is a list of it
/// (Rollback's files), the button that does it and the one that does not (Cancel, or a choice of its own, as the Android
/// licences' Decline), and, where it offers one, Don't ask again; closing with whether the person agreed. Escape answers
/// no.</summary>
public sealed class ConfirmDialog : IdeWindow
{
    private readonly Button confirm;
    private readonly CheckBox? notAgain;

    public ConfirmDialog(string title, string text, string yes, string no = "Cancel", Control? detail = null, bool offersNotAgain = false)
    {
        Text = text;
        confirm = DialogFooter.Default(yes);
        confirm.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (!EnterAgrees && e.Key == Key.Enter)
            {
                e.Handled = true;
            }
        }, RoutingStrategies.Tunnel);
        confirm.Click += (_, _) => Answer(true);
        notAgain = offersNotAgain ? DialogFooter.DontAskAgain() : null;
        TextBlock words = DialogFooter.Paragraph(text);
        if (detail is TextBox box)
        {
            // A box the question asks a value in (a migration's name, an AppHost parameter's) is heard by the question.
            AutomationProperties.SetLabeledBy(box, words);
        }
        DialogFooter.Question(this, title, [words, .. detail is null ? [] : new[] { detail }],
            DialogFooter.Of(confirm, DialogFooter.Cancel(() => Answer(false), no)), notAgain);
    }

    /// <summary>What it asks, as its words say it.</summary>
    public string Text { get; }

    /// <summary>Whether Don't ask again is ticked, which the asker keeps only as the person agrees, never on a Cancel.</summary>
    public bool NotAgain => notAgain?.IsChecked == true;

    /// <summary>Whether Enter agrees, as it does to a question the person's own action asked; never to one that came on
    /// its own (an agent's), which a key meant for something else must not answer.</summary>
    public bool EnterAgrees
    {
        get => confirm.IsDefault;
        init => confirm.IsDefault = value;
    }

    /// <summary>Why an agent's input may not answer this question, or null when nothing beyond the dialog's own guard applies.</summary>
    public string? PersonsAlone { get; init; }

    /// <summary>Whether the person agreed, once they answered: what a question shown without waiting on it reads as it
    /// closes.</summary>
    public bool? Answered { get; private set; }

    /// <summary>The answer, and the dialog closed.</summary>
    private void Answer(bool agreed)
    {
        Answered = agreed;
        Close(agreed);
    }
}
