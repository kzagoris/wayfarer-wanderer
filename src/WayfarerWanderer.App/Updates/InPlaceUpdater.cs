// From Passenger 494009d7 src/Passenger.App/Updates/InPlaceUpdater.cs, MIT (notices/Passenger/LICENSE), with a873147fd's start
// again whatever keeps the release out.
using Passenger.Core;

namespace WayfarerWanderer.App.Updates;
using WayfarerWanderer.App.Shell;

/// <summary>An updater that puts the release made ready in place itself as Wayfarer ends, before the process has gone:
/// macOS's app bundle and Linux's folder. Its install is one sequence over each system's own steps: the release made
/// ready found (<see cref="Staged"/>), held back while another Wayfarer runs from the install, the release put in place
/// (<see cref="Replace"/>) and the system told (<see cref="Placed"/>), what is left removed (<see cref="Tidy"/>), then
/// Restart to Update's start. Whatever keeps the release out, Restart to Update starts Wayfarer again, why it did not
/// install kept (<see cref="Updater.NotInstalled"/>) and logged.</summary>
/// <param name="start">How Restart to Update starts the install, given its path.</param>
public abstract class InPlaceUpdater(Func<string, Task> start) : Updater
{
    /// <summary>Runs as each rename of <see cref="InTwoRenames"/> begins, given where from and where to: nothing but in a
    /// test, which takes the install's place there as another program may.</summary>
    public Action<string, string>? Renaming { get; init; }

    /// <summary>Where the release <paramref name="version"/> was made ready: a folder, or a file, which may have gone since.</summary>
    protected abstract string Staged(string version);

    /// <summary>Puts the release made ready at <paramref name="staged"/> in place of the install, which stays as it was
    /// where it cannot: why not, or null.</summary>
    protected abstract string? Replace(string staged, string version);

    /// <summary>Tells the system of the release put in place, before it starts; a failure is logged.</summary>
    protected abstract void Placed();

    /// <summary>Removes what installing <paramref name="version"/> left that nothing needs.</summary>
    protected abstract void Tidy(string version);

    public sealed override void Install(bool restart)
    {
        NotInstalled = null;
        try
        {
            if (Ready is not { } version)
            {
                Restart(restart);
                return;
            }
            if (Placing(version))
            {
                IdeErrors.Write($"Updates: Wayfarer Wanderer {version} installed in {Installed}{(restart ? ", and started" : string.Empty)}");
                Ready = null;
                Tidy(version);
            }
            Restart(restart);
            IdeErrors.Flush();
        }
        finally
        {
            LetRelaysGo();
        }
    }

    /// <summary>The release <paramref name="version"/> put in place of the install and the system told: whether it was.
    /// Where it was not (gone, held back by another Wayfarer, its place refused), why is kept and logged, the install as
    /// it was.</summary>
    private bool Placing(string version)
    {
        string staged = Staged(version);
        if (!Path.Exists(staged))
        {
            NotInstalled = $"{staged} is gone";
            IdeErrors.Write($"Updates: Wayfarer Wanderer {version} was not installed: {NotInstalled}");
            return false;
        }
        IReadOnlyList<int> others = FollowRelays(Others(), version);
        if (HeldBack(others, version, Installed))
        {
            return false;
        }
        if (Replace(staged, version) is { } why)
        {
            NotInstalled = why;
            IdeErrors.Write($"Updates: Wayfarer Wanderer {version} was not installed in {Installed}: {why}");
            return false;
        }
        Placed();
        return true;
    }

    /// <summary>The release <paramref name="version"/> at <paramref name="release"/> takes the install's place in two
    /// renames, where the file system cannot exchange two folders in one: the install moved to <paramref name="aside"/>,
    /// then the release into its place, the install put back should that fail. Why not, or null; and whether the install
    /// was left aside, which why not then says, with where the release was left.</summary>
    protected (string? Why, bool LeftAside) InTwoRenames(string release, string aside, string version)
    {
        try
        {
            Rename(Installed, aside);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return (error.Message, false);
        }
        try
        {
            Rename(release, Installed);
            return (null, false);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            try
            {
                Rename(aside, Installed);
                return (error.Message, false);
            }
            catch (Exception back) when (back is IOException or UnauthorizedAccessException)
            {
                return ($"{Clause(error.Message)}, and the Wayfarer installed could not be put back ({Clause(back.Message)}): it is in {aside}, "
                    + $"and Wayfarer Wanderer {version} in {release}", true);
            }
        }
    }

    /// <summary>A failure's words as a clause of a longer sentence: without their full stop.</summary>
    private static string Clause(string said) => said.TrimEnd().TrimEnd('.');

    private void Rename(string from, string to)
    {
        Renaming?.Invoke(from, to);
        Directory.Move(from, to);
    }

    /// <summary>Starts the install again for Restart to Update, a failure logged.</summary>
    private void Restart(bool restart)
    {
        if (!restart)
        {
            return;
        }
        try
        {
            // As the process ends, after its last window: nothing is left to await it.
            BeforeRestart?.Invoke();
            Task.Run(() => start(Installed)).GetAwaiter().GetResult();
        }
        catch (Exception error) when (ChildFailures.Of(error))
        {
            IdeErrors.Write($"Updates: {Installed} could not be started again: {error.Message}");
        }
    }
}
