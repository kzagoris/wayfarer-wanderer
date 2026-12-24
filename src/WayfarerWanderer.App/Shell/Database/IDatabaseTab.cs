// From Passenger 32c967849 src/Passenger.App/Database/IDatabaseTab.cs, MIT (notices/Passenger/LICENSE): English
// literals in place of Words.
using Avalonia.Controls;
using WayfarerWanderer.App.Shell.Workspace;
using Passenger.Core;

namespace WayfarerWanderer.App.Shell.Database;

/// <summary>What DB Deck shows among the editors, a tab of no file: a table's rows or a schema's diagram.</summary>
public interface IDatabaseTab : IDisposable
{
    /// <summary>Its tab's document, which holds no text.</summary>
    OpenDocument Document { get; }

    /// <summary>The connection it reads, by id.</summary>
    Guid Connection { get; }

    string Title { get; }

    /// <summary>What it is, for what refuses a file's text to say.</summary>
    string ShownAs { get; }

    /// <summary>Its view, made as its tab is first shown.</summary>
    Control Make();
}
