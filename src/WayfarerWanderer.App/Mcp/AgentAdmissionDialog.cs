// From Passenger 91ab762a src/Passenger.App/Mcp/AgentAdmissionDialog.cs, MIT (notices/Passenger/LICENSE).
using Avalonia.Controls;
using Passenger.Core;
using WayfarerWanderer.App.Shell;

namespace WayfarerWanderer.App.Mcp;

/// <summary>The question a person's window asks when an agent's call reaches it while Enable MCP server is off: "NAME
/// wants to work in this window", Allow or Don't allow, and Always for this folder at the footer's left, which puts the
/// folder among Settings' folders agents join unasked (never a no). It comes on its own, so Enter never answers Allow
/// (even when Allow has keyboard focus; Space still activates it intentionally), and Escape and closing answer no.</summary>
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
        AgentToolDialog.IgnoreEnter(allow);
        allow.Click += (_, _) => Answer(Admission.Allowed);

        string trimmed = folder?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) ?? string.Empty;
        string where = folder is null ? "this window"
            : Path.GetFileName(trimmed) is { Length: > 0 } name ? name : folder;
        DialogFooter.Question(this, $"{agent} wants to work in this window",
        [
            DialogFooter.Paragraph(
                $"It asked through {Product.Name}'s MCP server. Allowed, it can read and search {where}, inspect symbols, "
                + $"diagnostics and Git history, read settings and see the window without asking again; {Product.Name} asks "
                + "you before it edits or formats files, refactors, builds, runs, tests, debugs, uses Git or the terminal, "
                + "changes settings, runs actions, clicks or types in the window, or opens another folder here, and a tool you may "
                + "allow once, until the window closes or always. Enable MCP "
                + "server in Settings lets agents in without asking, and Settings › Agents lists the folders and tools allowed "
                + "always, each to take back."),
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
