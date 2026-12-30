// After Passenger 38af4b6eb tests/Passenger.Tests/SettingsTests.cs, MIT (notices/Passenger/LICENSE).
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Settings;

namespace WayfarerWanderer.Tests;

/// <summary>Each Settings page's Restore Defaults: the settings its rows show back as a fresh Wayfarer has them, unapplied until
/// OK or Apply, greyed with its reason while none differs; folders trusted or let in unasked stay.</summary>
public sealed class RestoreDefaultsTests : IDisposable
{
    private readonly EditorWindow window = EditorApplication.CreateWindow(null);
    private readonly AppSettings saved;
    private readonly SettingsDialog dialog;

    public RestoreDefaultsTests()
    {
        window.Show();
        saved = window.SettingsKept.Value;
        window.SettingsKept.Update(_ => new AppSettings { AgentFolders = ["/work/let-in"] });
        dialog = window.ShowSettings();
    }

    public void Dispose()
    {
        dialog.Close();
        window.SettingsKept.Update(_ => saved);
        window.Close();
    }

    private Button Restore => dialog.RestoreDefaultsButton;

    [AvaloniaFact]
    public void APagePutsBackWhatItsRowsShowAsOneChangeLeftUnapplied()
    {
        AppSettings fresh = new(), before = window.SettingsKept.Value;
        Show(SettingsDialog.EditorPage);
        Assert.True(Restore.IsVisible && !Restore.IsEnabled);
        Assert.Equal(SettingsDialog.NothingToRestore, ToolButtons.WhyGreyed(Restore));

        CheckBox ruler = Row<CheckBox>("Show line length guide", dialog);
        ruler.IsChecked = !fresh.ShowRuler;
        dialog.Change(s => s with { EditorFontSize = 19, SoftWrap = false, SoftWrapFiles = "*.txt", TerminalFontSize = 20 });
        Assert.True(Restore.IsEnabled);
        Assert.Null(ToolButtons.WhyGreyed(Restore));
        Press();

        Assert.Equal((fresh.ShowRuler, fresh.EditorFontSize, fresh.SoftWrap, fresh.SoftWrapFiles),
            (dialog.Working.ShowRuler, dialog.Working.EditorFontSize, dialog.Working.SoftWrap, dialog.Working.SoftWrapFiles));
        Assert.Equal(fresh.ShowRuler, Row<CheckBox>("Show line length guide", dialog).IsChecked);
        Assert.Equal(fresh.SoftWrapFiles, Row<TextBox>("Soft-wrap these files", dialog).Text);
        Assert.Equal(fresh.SoftWrap, Row<CheckBox>("Soft-wrap these files", dialog).IsChecked);
        Assert.False(Restore.IsEnabled);
        // Another page's setting stays as changed, and nothing is in force before Apply.
        Assert.Equal(20, dialog.Working.TerminalFontSize);
        Assert.Equal(before, window.SettingsKept.Value);

        // A row made again still edits its setting.
        Row<CheckBox>("Show line length guide", dialog).IsChecked = !fresh.ShowRuler;
        Assert.Equal(!fresh.ShowRuler, dialog.Working.ShowRuler);
        Assert.True(Restore.IsEnabled);
    }

    /// <summary>A row another greys is greyed again, or not, as the setting restored has it, by the row made again.</summary>
    [AvaloniaFact]
    public void ARowAnotherGreysFollowsItOnceRestored()
    {
        Setting greyed = Declared.StickyLineCount;
        Assert.NotNull(greyed.Row!.When);
        Show(greyed.Row.Page);
        dialog.Change(s => s with { StickyLines = false });
        Assert.NotNull(dialog.WhyGreyed(greyed.Row.Label));
        Press();
        Assert.Null(dialog.WhyGreyed(greyed.Row.Label));
        Row<CheckBox>(Declared.StickyLines.Row!.Label, dialog).IsChecked = false;
        Assert.NotNull(dialog.WhyGreyed(greyed.Row.Label));
        Assert.False(Row<NumericUpDown>(greyed.Row.Label, dialog).IsEffectivelyEnabled);
    }

    /// <summary>While a search keeps some of a page's rows, only their settings go back.</summary>
    [AvaloniaFact]
    public void WhileSearchingOnlyTheRowsKeptAreRestored()
    {
        Show(SettingsDialog.EditorPage);
        dialog.Change(s => s with { ShowRuler = !new AppSettings().ShowRuler, Ligatures = true });
        dialog.Query = "ligatures";
        Show(SettingsDialog.EditorPage);
        Press();
        Assert.False(dialog.Working.Ligatures);
        Assert.Equal(!new AppSettings().ShowRuler, dialog.Working.ShowRuler);
        Assert.False(Restore.IsEnabled);
    }

    [AvaloniaFact]
    public void TheKeymapPagePutsBackItsKeymapAndShortcutsButNotWhileNarrowed()
    {
        Show(SettingsDialog.KeymapPage);
        Assert.False(Restore.IsEnabled);
        dialog.Rebind(AppActions.SplitRight, "meta shift F12");
        dialog.KeymapChoice.SelectedIndex = 2;
        dialog.Rebind(AppActions.SplitRight, "meta shift F11");
        Assert.True(Restore.IsEnabled);
        dialog.Query = "split";
        Show(SettingsDialog.KeymapPage);
        Assert.Equal(SettingsDialog.KeymapNarrowed, ToolButtons.WhyGreyed(Restore));
        dialog.Query = string.Empty;
        Settle();
        Press();
        AppSettings now = dialog.Working;
        Assert.Equal(new AppSettings().Keymap, now.Keymap);
        Assert.Equal(0, now.Shortcuts.Count + now.VSCodeShortcuts.Count + now.IntelliJShortcuts.Count + now.EmacsShortcuts.Count);
        Assert.Equal(0, dialog.KeymapChoice.SelectedIndex);
        Assert.False(dialog.ShowsChanged(AppActions.SplitRight));
        Assert.False(Restore.IsEnabled);
    }

    [AvaloniaFact]
    public void LiveTemplatesAndPostfixGoBackToWhatShipped()
    {
        Show(SettingsDialog.LiveTemplatesPage);
        IReadOnlyList<string> shipped = Listed();
        Assert.True(shipped.Count > 10);
        Assert.False(Restore.IsEnabled);
        dialog.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "New Template").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Settle();
        Assert.Single(dialog.Working.LiveTemplates);
        Assert.Equal(shipped.Count + 1, Listed().Count);
        Press();
        Assert.Empty(dialog.Working.LiveTemplates);
        Assert.Equal(shipped, Listed());

        // One built-in template changed goes back by its own button, greyed until then.
        Button one = dialog.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "Restore Default");
        Assert.Equal("The template is as it shipped", ToolButtons.WhyGreyed(one));
        CheckBox enabled = dialog.GetVisualDescendants().OfType<CheckBox>().Single(b => b.Content as string == "Enabled");
        enabled.IsChecked = !enabled.IsChecked;
        Settle();
        Assert.Single(dialog.Working.LiveTemplates);
        Assert.True(one.IsEnabled);
        one.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Settle();
        Assert.Empty(dialog.Working.LiveTemplates);
        Assert.False(one.IsEnabled || Restore.IsEnabled);

        Show(SettingsDialog.PostfixCompletionPage);
        dialog.Change(s => s with { PostfixCompletion = false, PostfixTemplates = new() { ["java:var"] = false } });
        Press();
        Assert.True(dialog.Working.PostfixCompletion);
        Assert.Empty(dialog.Working.PostfixTemplates);

        IReadOnlyList<string> Listed() => [.. dialog.GetVisualDescendants().OfType<ListBox>().Single(l => l.ItemCount > 0 && l.Items[0] is not SettingsDialog.PageRow).Items.Select(i => i!.ToString()!)];
    }

    /// <summary>Every declared setting moved, then each page's Restore Defaults: none its page shows is left moved, and the
    /// folders the person let agents into and trusts are never touched.</summary>
    [AvaloniaFact]
    public void EveryPageRestoredLeavesNoSettingApartAndTheFoldersLetInAlone()
    {
        AppSettings fresh = new();
        string[] onScreen = [SettingsDialog.Appearance, SettingsDialog.AccessibilityPage];
        Setting[] moved = [.. Declared.Every.Where(s => s.Row is { } row && !onScreen.Contains(row.Page))];
        dialog.Change(s => moved.Aggregate(s, (away, setting) => setting.Other(away)) with { JavaLanguageServerFolder = "/opt/jdtls", SaveWhenIdle = true, IdleSeconds = 40 });
        foreach (string page in SettingsDialog.EveryPage)
        {
            Show(page);
            if (Restore.IsVisible && Restore.IsEnabled)
            {
                Press();
                Assert.False(Restore.IsEnabled, $"{page}'s Restore Defaults stays lit");
            }
        }
        Assert.Equal(["agentFolders"], SettingMembers.Changed(fresh, dialog.Working));
        Assert.Equal(["/work/let-in"], dialog.Working.AgentFolders);

        // A page of no settings has no such button: the folders trusted, a group of pages.
        Show(SettingsDialog.TrustPage);
        Assert.False(Restore.IsVisible);
        Show(SettingsDialog.BuildRunDebugPage);
        Assert.False(Restore.IsVisible);
    }

    [AvaloniaFact]
    public void AMemberIsPutBackByItsPathAndOneAFreshWayfarerHasNotTakenOut()
    {
        AppSettings mine = new() { EditorFontSize = 20, Shortcuts = new() { ["app.a"] = ["ctrl A"], ["app.b"] = ["ctrl B"] } };
        AppSettings restored = SettingMembers.Restored(mine, [["shortcuts", "app.a"], ["nothing", "here"]]);
        Assert.Equal(["app.b"], restored.Shortcuts.Keys);
        Assert.Equal(20, restored.EditorFontSize);
        Assert.True(SettingMembers.FromDefaults(mine, [["shortcuts", "app.b"]]));
        Assert.False(SettingMembers.FromDefaults(mine, [["shortcuts", "app.c"], ["softWrap"]]));
    }

    private void Show(string page)
    {
        dialog.Page = page;
        Settle();
    }

    private void Press()
    {
        Assert.True(Restore.IsEffectivelyEnabled, $"Restore Defaults is greyed on {dialog.Page}: {ToolButtons.WhyGreyed(Restore)}");
        Restore.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Settle();
    }

    private void Settle() => StickyLinesTests.Settle(dialog);

    private static T Row<T>(string label, SettingsDialog dialog)
        where T : Control => dialog.GetVisualDescendants().OfType<OptionRow>().Single(r => r.Label.Text == label).Editor is T own ? own
            : dialog.GetVisualDescendants().OfType<OptionRow>().Single(r => r.Label.Text == label).GetVisualDescendants().OfType<T>().First();
}
