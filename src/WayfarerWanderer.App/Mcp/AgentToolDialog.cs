// From Passenger 91ab762a src/Passenger.App/Mcp/AgentToolDialog.cs, MIT (notices/Passenger/LICENSE).
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Passenger.Core;
using WayfarerWanderer.App.Shell;

namespace WayfarerWanderer.App.Mcp;

/// <summary>The question a person's window asks before an agent's call of a tool that changes something goes on: what the
/// tool would do and what the call asked with, Allow Once for that call alone, Allow for This Session for every call of the
/// tool until the agent goes or the window leaves the folder, or Deny; or, at the agent's request, Allow for This Session
/// or Deny for every such tool at once. Allow Once, the safer answer, wears the accent where it is offered, Allow for This
/// Session where it is the one Allow, but the question comes on its own, so Enter never answers either Allow (even when
/// focused; Space still activates it intentionally), and Escape and closing answer Deny.</summary>
public sealed class AgentToolDialog : IdeWindow
{
    /// <summary>The answer letting this one call alone go on.</summary>
    public const string AllowOnce = "Allow Once";

    /// <summary>The answer letting the tool, or every tool, go on unasked until disconnect or folder change.</summary>
    public const string AllowForSession = "Allow for This Session";

    /// <summary>The answer refusing the call or request.</summary>
    public const string Deny = "Deny";

    /// <summary>The title of the question asking to allow every tool that changes something.</summary>
    public const string AllowEveryTool = "Allow every tool?";

    /// <param name="ownWindows">Whether the call gives input to Wayfarer's own windows (an app_ tool's app ide), which the
    /// question names, as there the agent's input does what the person's would.</param>
    public AgentToolDialog(string agent, string tool, string what, bool ownWindows, Control? arguments)
    {
        Button once = new() { Content = AllowOnce, Classes = { StyleClasses.Primary } };
        Button session = new() { Content = AllowForSession };
        IgnoreEnter(once);
        IgnoreEnter(session);
        once.Click += (_, _) => Answer(Admission.AllowedOnce);
        session.Click += (_, _) => Answer(Admission.Allowed);

        DialogFooter.Question(this, ownWindows ? $"Allow {tool} in {Product.Name}'s windows?" : $"Allow {tool}?",
        [
            DialogFooter.Paragraph(ownWindows
                ? $"{agent}, connected through {Product.Name}'s MCP server, wants to {what} (its {tool} tool), the app being {Product.Name}'s own windows, where its input does what yours would."
                : $"{agent}, connected through {Product.Name}'s MCP server, wants to {what} (its {tool} tool)."),
            DialogFooter.Paragraph(ownWindows
                ? $"Allow Once lets this call alone go on, asking again at the agent's next. Allow for This Session lets it use {tool} in {Product.Name}'s windows without asking in this folder until it disconnects."
                : $"Allow Once lets this call alone go on, asking again at the agent's next. Allow for This Session lets it use {tool} without asking in this folder until it disconnects."),
            .. arguments is null ? [] : new[] { arguments },
        ], DialogFooter.Answers(once, session, Denial()));
    }

    /// <summary>The question for every tool that changes something at once (the agent's request_full_access), naming what
    /// they do in the person's words over <paramref name="tools"/>, the list of them.</summary>
    public AgentToolDialog(string agent, Control tools)
    {
        Button session = new() { Content = AllowForSession, Classes = { StyleClasses.Primary } };
        IgnoreEnter(session);
        session.Click += (_, _) => Answer(Admission.Allowed);
        DialogFooter.Question(this, AllowEveryTool,
        [
            DialogFooter.Paragraph(
                $"{agent}, connected through {Product.Name}'s MCP server, asks to use the tools below without your leave at each call, "
                + $"including any that change files, run commands or interact with {Product.Name}'s own windows."),
            DialogFooter.Paragraph("Allow for This Session lets it use them all in this folder until it disconnects. Deny keeps each asking at its call, and refuses the agent's later requests for every tool until then."),
            tools,
        ], DialogFooter.Answers(session, Denial()));
    }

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

    /// <summary>Code shown in an agent's question (a call's arguments, the tools it would allow), scrolling past a height.</summary>
    internal static Control ScrollableCode(string text)
    {
        Border frame = CodeBlock(text);
        frame.MaxHeight = 200;
        Control shown = frame.Child!;
        frame.Child = null;
        frame.Child = new ScrollViewer { Content = shown, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        return frame;
    }

    private Button Denial() => DialogFooter.Cancel(() => Answer(Admission.NotAllowed), Deny);

    private void Answer(Admission said)
    {
        Answered = said;
        Close(said);
    }
}
