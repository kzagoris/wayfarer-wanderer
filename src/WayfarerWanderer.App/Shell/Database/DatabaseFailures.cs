// From Passenger 32c967849 src/Passenger.App/Database/DatabaseFailures.cs and RefusedException.cs, MIT
// (notices/Passenger/LICENSE): messages in English in place of Words kept beside them.
using Passenger.Core;

namespace WayfarerWanderer.App.Shell.Database;

/// <summary>A failure that says why in the IDE's own words, said as written wherever it surfaces.</summary>
internal interface ISaidFailure
{
    string Why { get; }
}

/// <summary>A database client's failure, said as an <see cref="IOException"/> as a relational driver's is.</summary>
public sealed class DatabaseClientException(string why, Exception? inner = null) : IOException(why, inner), ISaidFailure
{
    public string Why => Message;
}

/// <summary>Text refused as written (a console's statement, command or value, a sign-in's answer).</summary>
public sealed class StatementRefusedException(string why, Exception? inner = null) : FormatException(why, inner), ISaidFailure
{
    public string Why => Message;
}

/// <summary>A refusal thrown, its message what the person and an agent read; the failure it was refused for within, where
/// one was.</summary>
public sealed class RefusedException(string why, Exception? inner = null) : InvalidOperationException(why, inner), ISaidFailure
{
    public string Why => Message;
}

internal static class Failures
{
    /// <summary>What a failure says to the person: a common failure of the system's in the IDE's words
    /// (<see cref="SystemFailures"/>), else its message as written.</summary>
    public static string Of(Exception failure) => failure is ISaidFailure said ? said.Why : SystemFailures.Of(failure).Shown;
}
