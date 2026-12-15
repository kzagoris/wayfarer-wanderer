using Passenger.Core;
using Velopack.Locators;
using WayfarerWanderer.App.Updates;

namespace WayfarerWanderer.Tests;

/// <summary>Restart to Update starts Wayfarer again whatever became of the update: put in place, gone from where it was
/// made ready, held back by another Wayfarer, refused its place, or with none ready any more. Closing alone starts
/// nothing.</summary>
public sealed class UpdateRestartTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("wayfarer-restart-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    [Theory]
    [InlineData("placed", null)]
    [InlineData("gone", "is gone")]
    [InlineData("held", "another Wayfarer ran from")]
    [InlineData("refused", "the disk is full")]
    [InlineData("none", null)]
    public void RestartToUpdateAlwaysStartsWayfarerAgain(string outcome, string? why)
    {
        foreach (bool restart in (bool[])[true, false])
        {
            string staged = Path.Combine(root, "staged");
            Directory.CreateDirectory(staged);
            if (outcome == "gone")
            {
                Directory.Delete(staged);
            }
            List<string> steps = [];
            FakeUpdater updater = new(root, staged, outcome, steps) { BeforeRestart = () => steps.Add("lock let go") };

            updater.Install(restart);

            Assert.Equal(restart ? ["lock let go", $"started {root}"] : [], steps);
            Assert.Equal(outcome is "placed" or "none" ? null : "2.0.0", updater.Ready);
            if (why is null)
            {
                Assert.Null(updater.NotInstalled);
            }
            else
            {
                Assert.Contains(why, updater.NotInstalled);
            }
        }
    }

    /// <summary>Windows' updater with nothing to hand Update.exe has it start the version installed, for a restart
    /// alone.</summary>
    [Fact]
    public async Task VelopackStartsTheInstalledVersionAgainWhereItHandsNoUpdateOver()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Update.exe is a shell script here");
            return;
        }
        string said = Path.Combine(root, "said");
        string update = Path.Combine(root, "Update.exe");
        await File.WriteAllTextAsync(update, $"#!/bin/sh\necho \"$@\" > '{said}.part'\nmv '{said}.part' '{said}'\n", TestContext.Current.CancellationToken);
        File.SetUnixFileMode(update, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        string packages = Directory.CreateDirectory(Path.Combine(root, "packages")).FullName;
        int letGo = 0;
        VelopackUpdater updater = new(new TestVelopackLocator("WayfarerWanderer", "0.0.0", packages, root, root, update, "win-x64"))
        {
            BeforeRestart = () => letGo++,
        };

        updater.Install(restart: false);
        Assert.Equal(0, letGo);

        updater.Install(restart: true);
        Assert.Equal(1, letGo);
        for (int i = 0; i < 400 && !File.Exists(said); i++)
        {
            await Task.Delay(25, TestContext.Current.CancellationToken);
        }
        Assert.Equal("start", (await File.ReadAllTextAsync(said, TestContext.Current.CancellationToken)).Trim());
    }

    private sealed class FakeUpdater : InPlaceUpdater
    {
        private readonly string staged;
        private readonly string outcome;

        public FakeUpdater(string installed, string staged, string outcome, List<string> steps) : base(path =>
        {
            steps.Add($"started {path}");
            return Task.CompletedTask;
        })
        {
            Installed = installed;
            this.staged = staged;
            this.outcome = outcome;
            Ready = outcome == "none" ? null : "2.0.0";
        }

        public override string Installed { get; }

        protected override string Staged(string version) => staged;

        protected override string? Replace(string release, string version) => outcome == "refused" ? "the disk is full" : null;

        protected override void Placed()
        {
        }

        protected override void Tidy(string version)
        {
        }

        public override IReadOnlyList<int> OtherProcesses() => outcome == "held" ? [Environment.ProcessId] : [];

        public override Task DiscardAsync() => Task.CompletedTask;

        protected override Task<UpdateOutcome> PrepareAsync(LatestRelease release, Action<int> progress, CancellationToken cancel) =>
            throw new NotSupportedException();
    }
}
