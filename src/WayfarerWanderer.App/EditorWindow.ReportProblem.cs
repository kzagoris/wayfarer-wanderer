// After Passenger 018932bc src/Passenger.App/MainWindow.Errors.cs and MainWindow.Links.cs (Help › Report a Problem…), MIT
// (notices/Passenger/LICENSE).
using Avalonia;
using Avalonia.Styling;
using Passenger.Core;
using WayfarerWanderer.App.Shell;

namespace WayfarerWanderer.App;

/// <summary>Help › Report a Problem…: GitHub's new issue page for Wayfarer's repository opened in the person's browser,
/// filled in (<see cref="ProblemReport"/>) for them to read, change and submit there; Wayfarer sends nothing.</summary>
public sealed partial class EditorWindow
{
    private void AddReportProblem() =>
        Actions.Registry.Add(new IdeAction(AppActions.ReportProblem, "Report a Problem…", "Help", _ => IdeErrors.Observe(ReportProblemAsync()))
        {
            Words = ["Bug", "Issue", "Feedback", "GitHub"],
        });

    /// <summary>The address Report a Problem opens: this Wayfarer's facts, masked, read off the window's thread.</summary>
    public async Task<Uri> ProblemReportAddressAsync()
    {
        string theme = ReportFacts.ThemeOf(SettingsKept.Effective.Look, SettingsKept.Effective.ColourScheme,
            Application.Current?.ActualThemeVariant == ThemeVariant.Dark,
            SettingsKept.Effective.FollowSystemContrast && SystemContrast.InForce.High);
        ReportPrivacy privacy = ReportPrivacy.OfThisMachine([.. Windows.Select(w => w.Session?.Root).OfType<string>()]);
        ReportFacts facts = await BackgroundWork.Run(() => ReportFacts.Of(theme));
        return ProblemReport.Address(facts, privacy);
    }

    private async Task ReportProblemAsync()
    {
        Uri address = await ProblemReportAddressAsync();
        if (!await Launcher.LaunchUriAsync(address))
        {
            StatusText = $"Could not open the browser on {ProblemReport.NewIssue}";
        }
    }
}
