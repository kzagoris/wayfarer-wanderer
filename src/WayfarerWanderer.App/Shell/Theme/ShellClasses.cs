namespace WayfarerWanderer.App.Shell;

/// <summary>Style classes Wayfarer's own Theme/Shell.axaml still takes that Passenger's StyleClasses no longer names:
/// StyleClasses is generated from Passenger's theme XAML, which no longer has a popup's title or a tab's pin, and
/// Wayfarer's theme keeps both. And those of screens Passenger's theme has no copy of: About's, the status bar's
/// update ready to install, and the stripe's open button joined to its window and the right edge's stripe.</summary>
public static class ShellClasses
{
    public const string PopupTitle = "popupTitle";
    public const string TabPin = "tabPin";
    public const string UpdateReady = "updateReady";
    public const string AboutMark = "aboutMark";
    public const string AboutName = "aboutName";
    public const string AboutVersion = "aboutVersion";
    public const string AboutVersionText = "aboutVersionText";
    public const string AboutTagline = "aboutTagline";
    public const string AboutLink = "aboutLink";
    public const string AboutLinkIcon = "aboutLinkIcon";
    public const string AboutLinkArrow = "aboutLinkArrow";
    public const string AboutLinkAddress = "aboutLinkAddress";
    public const string Joined = "joined";
    public const string AtRight = "atRight";
}
