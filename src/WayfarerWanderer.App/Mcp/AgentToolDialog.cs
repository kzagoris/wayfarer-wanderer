// From Passenger 39b01f6a5 src/Passenger.App/Mcp/AgentToolDialog.cs, MIT (notices/Passenger/LICENSE).
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Passenger.Core;
using WayfarerWanderer.App.Shell;

namespace WayfarerWanderer.App.Mcp;

/// <summary>The question a person's window asks before an agent's call of a tool that changes something goes on: what the
/// tool would do and what the call asked with, then Allow Once (this call alone), Allow until Close (any agent in the window
/// until it closes or leaves the folder), Allow Always (any agent in the folder for good, where offered) and Deny; or, at the
/// agent's request, the same for every such tool at once, Allow Once then for that agent's connection. Allow Once, the safer
/// answer, wears the accent, but the question comes on its own, so Enter never answers an Allow (even when focused; Space
/// still activates it intentionally), and Escape and closing answer Deny.</summary>
public sealed class AgentToolDialog : IdeWindow
{
    /// <summary>The answer letting this one call alone go on, or every tool until the agent disconnects.</summary>
    public const string AllowOnce = "Allow Once";

    /// <summary>The answer letting any agent use the tool, or every tool, unasked until the window closes or leaves its folder.</summary>
    public const string AllowUntilClose = "Allow until Close";

    /// <summary>The answer letting any agent use the tool, or every tool, unasked in the folder until Settings takes it back.</summary>
    public const string AllowAlways = "Allow Always";

    /// <summary>The answer refusing the call or request.</summary>
    public const string Deny = "Deny";

    /// <summary>The title of the question asking to allow every tool that changes something.</summary>
    public const string AllowEveryTool = "Allow every tool?";

    /// <param name="does">What the tool would do, in the person's words (<see cref="ToolsInWords.Does"/>).</param>
    /// <param name="ownWindows">Whether the call gives input to Wayfarer's own windows (an app_ tool's app ide), which the
    /// question names, as there the agent's input does what the person's would.</param>
    /// <param name="arguments">The call's arguments, each named as the person reads it.</param>
    /// <param name="always">Whether Allow Always is offered; never for input to Wayfarer's own windows.</param>
    public AgentToolDialog(string agent, string does, bool ownWindows, IReadOnlyList<AskedRow> arguments, bool always)
    {
        always &= !ownWindows;
        DialogFooter.Question(this, $"{agent} wants to {does}",
        [
            .. ownWindows ? new[] { DialogFooter.Paragraph($"The app is {Product.Name}'s own windows, where its input does what yours would.") } : [],
            .. arguments.Count == 0 ? [] : new Control[] { FormRows.Asked(arguments) },
            DialogFooter.Paragraph(ownWindows
                ? $"Allow Once lets this call alone go on. Allow until Close lets any agent do this in {Product.Name}'s windows unasked until this window closes or leaves the folder."
                : always
                    ? "Allow Once lets this call alone go on. Allow until Close lets any agent use this tool here unasked until this window closes or leaves the folder, and Allow Always in this folder for good."
                    : "Allow Once lets this call alone go on. Allow until Close lets any agent use this tool here unasked until this window closes or opens a folder."),
        ], Answers(always), width: QuestionWidth(always));
    }

    /// <summary>The question for every tool that changes something at once (the agent's request_full_access), naming what
    /// they do in the person's words over <paramref name="tools"/>, what each does, Allow Always offered as
    /// <paramref name="always"/> says.</summary>
    public AgentToolDialog(string agent, string tools, bool always)
    {
        DialogFooter.Question(this, AllowEveryTool,
        [
            DialogFooter.Paragraph(
                $"{agent}, connected through {Product.Name}'s MCP server, asks to use the tools below without your leave at each call, "
                + $"including any that change files, run commands or click and type in {Product.Name}'s own windows, where its input does what yours would."),
            DialogFooter.Paragraph(always
                ? "Allow Once lets this agent use them all until it disconnects, Allow until Close any agent until this window closes or leaves the folder, and Allow Always any agent in this folder for good, "
                    + $"except in {Product.Name}'s own windows, which still ask. Deny refuses this agent's later requests until it disconnects."
                : "Allow Once lets this agent use them all until it disconnects, and Allow until Close any agent until this window closes or opens a folder. Deny refuses this agent's later requests until it disconnects."),
            DialogFooter.Paragraph(tools),
        ], Answers(always), width: QuestionWidth(always));
    }

    /// <summary>The question's width: a wider one where it offers Allow Always, so its four answers stand in one row.</summary>
    private static double QuestionWidth(bool always) => always ? DialogWidths.Form : DialogWidths.Question;

    /// <summary>Prevents Enter from clicking a consent button even when keyboard focus reaches it; Space still activates it
    /// intentionally.</summary>
    internal static void IgnoreEnter(Button button) =>
        button.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
            }
        }, RoutingStrategies.Tunnel);

    /// <summary>The person's answer, once they gave one: what the window, which shows the question without waiting on it,
    /// reads as it closes.</summary>
    public Admission? Answered { get; private set; }

    /// <summary>Plain selectable code framed as a field is, on the editor's ground (<see cref="StyleClasses.Code"/>).</summary>
    internal static Border CodeBlock(string text)
    {
        SelectableTextBlock shown = new()
        {
            TextWrapping = TextWrapping.Wrap,
            Text = text,
        };
        shown.Bind(TextElement.ForegroundProperty, shown.GetResourceObservable(TokenKeys.Editor_Text));
        return new Border { Classes = { StyleClasses.Code }, Child = shown };
    }

    /// <summary>The answers, the briefest allowance first and wearing the accent: Allow Once, Allow until Close, Allow Always
    /// where offered, and Deny.</summary>
    private StackPanel Answers(bool always)
    {
        Button once = Allowing(AllowOnce, Admission.AllowedOnce);
        once.Classes.Add(StyleClasses.Primary);
        Button untilClose = Allowing(AllowUntilClose, Admission.AllowedUntilClose);
        Button deny = DialogFooter.Cancel(() => Answer(Admission.NotAllowed), Deny);
        return always
            ? DialogFooter.Answers(once, untilClose, Allowing(AllowAlways, Admission.AllowedAlways), deny)
            : DialogFooter.Answers(once, untilClose, deny);
    }

    private Button Allowing(string words, Admission said)
    {
        Button button = new() { Content = words };
        IgnoreEnter(button);
        button.Click += (_, _) => Answer(said);
        return button;
    }

    private void Answer(Admission said)
    {
        Answered = said;
        Close(said);
    }
}
