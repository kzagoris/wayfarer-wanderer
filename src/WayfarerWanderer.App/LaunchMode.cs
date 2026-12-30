namespace WayfarerWanderer.App;

/// <summary>How a program or a test is started: Rerun starts the last program as it was.</summary>
public enum LaunchMode
{
    Run,
    Debug,
    Profile,

    /// <summary>Tests alone: what they run of the project's code is recorded.</summary>
    Coverage,
}
