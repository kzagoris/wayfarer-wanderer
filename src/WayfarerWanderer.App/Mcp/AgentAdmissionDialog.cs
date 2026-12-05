// From Passenger 91ab762a src/Passenger.App/Mcp/AgentAdmissionDialog.cs, MIT (notices/Passenger/LICENSE).
using Avalonia.Controls;
using Passenger.Core;
using WayfarerWanderer.App.Shell;

namespace WayfarerWanderer.App.Mcp;

/// <summary>The question a person's window asks when an agent's call reaches it while Enable MCP server is off: "NAME
/// wants to work in this window", Allow or Don't allow, and Always for this folder at the footer's left, which puts the
/// folder among Settings' folders agents join unasked (never a no). It comes on its own, so no key answers Allow: Enter is
/// no answer, and Escape and closing answer no.</summary>
public sealed class AgentAdmissionDialog : IdeWindow
{
    /// <summary>The answer letting the agent work in the window.</summary>
    public const string Allow = "Allow";

    /// <summary>The answer refusing the agent work in the window.</summary>
    public const string DontAllow = "Don't allow";

    /// <summary>The check box beside the answers keeping Allow for the open folder.</summary>
    public const string AlwaysHere = "Always for this folder";

    private readonly CheckBox always = new() { Content = AlwaysHere };

    public AgentAdmissionDialog(string agent, string? folder)
    {
        Button allow = new() { Content = Allow, Classes = { StyleClasses.Primary } };
        Button dontAllow = DialogFooter.Cancel(() => Answer(Admission.NotAllowed), DontAllow);
        allow.Click += (_, _) => Answer(Admission.Allowed);

        string trimmed = folder?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) ?? string.Empty;
        string where = folder is null ? "this window"
            : Path.GetFileName(trimmed) is { Length: > 0 } name ? name : folder;
        DialogFooter.Question(this, $"{agent} wants to work in this window",
        [
            DialogFooter.Paragraph(
                $"It asked through {Product.Name}'s MCP server. Allowed, it can read and search {where}, see the window, "
                + $"save files, stop what runs and step through what is debugged; {Product.Name} asks you before each other "
                + "kind of change, such as an edit, a build, a run, a breakpoint or code run in the debugged program, which "
                + "you allow once or for its session, or every tool at once when it asks. Enable MCP server in Settings lets "
                + "agents in without asking, and Settings › MCP Server lists the folders allowed always, each to take back."),
        ], DialogFooter.Answers(allow, dontAllow), folder is null ? null : always);
    }

    /// <summary>Whether Always for this folder is ticked, which keeps an Allow.</summary>
    public bool Always => always.IsChecked == true;

    /// <summary>The person's answer, once they gave one: what the window, which shows the question without waiting on it,
    /// reads as it closes.</summary>
    public Admission? Answered { get; private set; }

    private void Answer(Admission said)
    {
        Answered = said;
        Close(said);
    }
}
