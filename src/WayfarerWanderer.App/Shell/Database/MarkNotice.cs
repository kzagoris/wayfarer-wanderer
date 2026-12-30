// From Passenger 697df6069 src/Passenger.App/Database/MarkNotice.cs, MIT (notices/Passenger/LICENSE): English literals in
// place of Words, each new notice told to a screen reader as every banner is.
using Passenger.Editor;

namespace WayfarerWanderer.App.Shell.Database;

/// <summary>That a connection is no longer marked read-only or production, as the project's shared connections took it off,
/// said in a line where the connection is worked with (DB Deck's tree, a console, a table), with a way to mark it again:
/// one notice, closed or answered in any of its places for all (<see cref="DatabaseController.MarkGone"/>).</summary>
public sealed class MarkNotice
{
    private readonly DatabaseController controller;
    private DatabaseSource? shown;

    public MarkNotice(DatabaseController controller, string name)
    {
        this.controller = controller;
        Banner = Banner.Wrapping();
        Banner.Name = name;
        Banner.Link("Close", () => Act(controller.CloseMarkGone));
        Banner.Link("Mark It Again", () => Act(controller.MarkAgain));
    }

    /// <summary>The line itself, hidden while no mark is gone.</summary>
    public Banner Banner { get; }

    /// <summary>Says it of a connection as it stands, hidden for null and for one whose mark is not gone.</summary>
    public void Show(DatabaseSource? source)
    {
        shown = source;
        Banner.Say(source is null ? null : Said(source, controller.MarkGone(source)));
    }

    /// <summary>What is said of a mark gone from a connection, null for none.</summary>
    public static string? Said(DatabaseSource source, DatabaseMark gone) => gone switch
    {
        DatabaseMark.ReadOnly => $"{source.Named} is no longer read-only: {SharedConnections.Said} no longer marks it",
        DatabaseMark.Production => $"{source.Named} is no longer marked production: {SharedConnections.Said} no longer marks it",
        _ => null,
    };

    private void Act(Action<DatabaseSource> act)
    {
        if (shown is { } source)
        {
            act(source);
        }
    }
}
