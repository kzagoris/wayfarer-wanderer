// From Passenger 9f80cef5a src/Passenger.App/Vcs/LinesText.cs, MIT (notices/Passenger/LICENSE): its words English literals.
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Layout;
using Passenger.Core;
using Passenger.Editor;
using Passenger.Vcs;

namespace WayfarerWanderer.App.Shell.Vcs;

/// <summary>How many lines a change adds and removes ("+12 −3"), as every list of changed files, every folder of one and
/// every diff says it: muted, the side of none left out, nothing for a change of no lines, its tip and what a screen reader
/// hears in whole words; shown while Settings says so, in every window at once.</summary>
public sealed class LinesText : TextBlock
{
    /// <summary>The application's resource that hides them all, there only while Settings does.</summary>
    private static readonly object Hidden = new();

    private static readonly AttachedProperty<bool> ShownProperty = AvaloniaProperty.RegisterAttached<LinesText, Control, bool>("Shown");

    private LinesChanged? lines;

    public LinesText()
    {
        Classes.Add(StyleClasses.Muted);
        Classes.Add(StyleClasses.Caption);
        VerticalAlignment = VerticalAlignment.Center;
        Margin = new Thickness(Gaps.Normal, 0, 0, 0);
        IsVisible = false;
        ShrinkingRow.SetKeepsWidth(this, true);
        ShrinkingRow.SetGoesWhole(this, true);
        Follow(this, Lay);
    }

    protected override Type StyleKeyOverride => typeof(TextBlock);

    /// <summary>The lines said, null for none.</summary>
    public LinesChanged? Lines
    {
        get => lines;
        set
        {
            if (value == lines)
            {
                return;
            }
            lines = value;
            bool none = value is not { IsNone: false };
            Text = none ? null : Written(value!.Value);
            string? spoken = none ? null : Spoken(value!.Value);
            ToolTip.SetTip(this, spoken);
            AutomationProperties.SetName(this, spoken);
            Lay();
        }
    }

    private void Lay() => IsVisible = lines is { IsNone: false } && AreShown(this);

    /// <summary>The lines as they are written: "+12 −3", "+12" or "−3".</summary>
    private static string Written(LinesChanged lines) => lines switch
    {
        { Removed: 0 } => $"+{Numbers.Said(lines.Added)}",
        { Added: 0 } => $"−{Numbers.Said(lines.Removed)}",
        _ => $"+{Numbers.Said(lines.Added)} −{Numbers.Said(lines.Removed)}",
    };

    /// <summary>The lines in whole words: "12 lines added, 3 removed".</summary>
    public static string Spoken(LinesChanged lines) => lines switch
    {
        { Removed: 0 } => $"{Plural.Of(lines.Added, "line")} added",
        { Added: 0 } => $"{Plural.Of(lines.Removed, "line")} removed",
        _ => $"{Plural.Of(lines.Added, "line")} added, {Numbers.Said(lines.Removed)} removed",
    };

    /// <summary>Whether they are shown where a control finds its resources, so a list counts none for nothing.</summary>
    public static bool AreShown(IResourceHost host) => !host.TryFindResource(Hidden, out _);

    /// <summary>Shows them in every window, or hides them.</summary>
    public static void Show(Application app, bool shown)
    {
        if (shown)
        {
            app.Resources.Remove(Hidden);
        }
        else
        {
            app.Resources[Hidden] = true;
        }
    }

    /// <summary>Runs <paramref name="turned"/> as Settings shows or hides them, while <paramref name="control"/> is in a window.</summary>
    public static void Follow(Control control, Action turned)
    {
        control.Bind(ShownProperty, control.GetResourceObservable(Hidden, found => found is not true), BindingPriority.Style);
        control.PropertyChanged += (_, e) =>
        {
            if (e.Property == ShownProperty)
            {
                turned();
            }
        };
    }
}
