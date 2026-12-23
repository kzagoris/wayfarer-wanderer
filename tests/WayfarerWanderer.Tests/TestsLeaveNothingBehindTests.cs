using Avalonia.Headless.XUnit;
using WayfarerWanderer.App.Shell;

namespace WayfarerWanderer.Tests;

/// <summary>A window test's background work lands before its dispatcher goes. The look at the kept themes is one for the
/// process, so one left under way by a test that had ended was waited on forever by the next to ask (a whole run hung on it).
/// Either test may come first: the second finds what the first left.</summary>
public sealed class TestsLeaveNothingBehindTests
{
    [AvaloniaFact]
    public Task AWindowTestsWorkLandsBeforeTheNextBegins() => LookAsync();

    [AvaloniaFact]
    public Task AWindowTestsWorkLandsBeforeTheOneAfterBegins() => LookAsync();

    private static async Task LookAsync()
    {
        Task look = ThemeListing.LookKeptAsync([ThemeSource.Added]);
        await Wait.UntilAsync(() => look.IsCompleted, "a look at the kept themes, which an earlier test may have left under way");
        await look;
        // Left under way as the test ends, with sources enough that it outlasts the test's last frames, and few enough that it lands in the time a test's work has on a
        // machine busy with other test processes: one that does not is never done, and later tests wait for it.
        _ = ThemeListing.LookKeptAsync(Enumerable.Range(0, 4_000)
            .Select(i => new ThemeSource(ThemeSourceKind.Folder, Path.Combine(TestRun.Root, "no-such-themes", i.ToString(System.Globalization.CultureInfo.InvariantCulture)))));
    }
}
