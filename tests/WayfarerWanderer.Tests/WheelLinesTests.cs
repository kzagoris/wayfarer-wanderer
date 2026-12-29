using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Passenger.Editor;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Settings;

namespace WayfarerWanderer.Tests;

/// <summary>Settings › Editor's Lines a wheel notch scrolls row: defaults to From the system with its box greyed,
/// previews a custom line count before Apply, overrides system re-reads, and restores system paging when checked again.</summary>
public sealed class WheelLinesTests : IDisposable
{
    private readonly string root = TestFolders.Create("wayfarer-wheel-");
    private readonly string state = TestFolders.Create("wayfarer-wheel-state-");

    public void Dispose()
    {
        SystemWheel.Choose(null);
        SystemWheel.LookAgain();
        TestFolders.Delete(root);
        TestFolders.Delete(state);
    }

    [AvaloniaFact]
    public async Task WheelLinesSettingOverridesSystemPreviewsLiveAndRestoresSystem()
    {
        string javaFile = Path.Combine(root, "Lines.java");
        File.WriteAllText(javaFile, string.Join("\n", Enumerable.Range(1, 300).Select(i => $"// line {i}")));

        WheelAsked system = new(5, 3);
        using IDisposable standing = SystemWheel.StandIn(() => system);

        EditorWindow window = EditorApplication.CreateWindow(null);
        window.KeptStateRoot = state;
        window.Width = 1200;
        window.Height = 800;
        window.Show();
        try
        {
            await window.OpenWorkspaceAsync(root, TestContext.Current.CancellationToken);
            window.OpenSource(javaFile);
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            CodeEditor editor = window.Editor;
            Assert.True(Math.Abs(Notch() - 5) < 0.01, "Initial notch should follow system (5 lines)");

            // System switches to page scroll, picked up on window activation.
            system = new WheelAsked(100, 3, ByPage: true);
            window.Activate();
            SystemWheel.LookAgain();
            Dispatcher.UIThread.RunJobs();
            double page = Math.Floor(editor.Bounds.Height / editor.LineHeight) - 1;
            double movedPage = Notch();
            Assert.True(Math.Abs(movedPage - page) <= 1, $"Expected page scroll (~{page}), got {movedPage}");

            // Open Settings > Editor, verify From the system is checked and NumericUpDown is disabled.
            SettingsDialog dialog = window.ShowSettings(SettingsDialog.EditorPage);
            dialog.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            dialog.Query = "mouse wheel";
            dialog.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(
                ["Lines a wheel notch scrolls", $"Change font size with {KeyWords.Held(Keystroke.Command, "Mouse Wheel")}"],
                dialog.Shown);

            dialog.Query = "";
            dialog.Page = SettingsDialog.EditorPage;
            dialog.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            OptionRow row = dialog.GetVisualDescendants().OfType<OptionRow>()
                .Single(r => r.Label.Text == "Lines a wheel notch scrolls");
            CheckBox fromSystem = row.GetVisualDescendants().OfType<CheckBox>().Single();
            NumericUpDown box = row.GetVisualDescendants().OfType<NumericUpDown>().Single();
            Assert.True(fromSystem.IsChecked == true && !box.IsEnabled);

            // Uncheck From the system and set 7 lines -> takes effect before Apply (live preview).
            fromSystem.IsChecked = false;
            box.Value = 7;
            Dispatcher.UIThread.RunJobs();
            Assert.True(WheelSteps.InForce is { Lines: 7, ByPage: false }, $"Expected live preview 7 lines, got {WheelSteps.InForce}");

            // Apply with OK, re-read system, confirm 7 lines still holds.
            dialog.Ok();
            Dispatcher.UIThread.RunJobs();
            SystemWheel.LookAgain();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(7, window.SettingsKept.Value.WheelLines);
            double own = Notch();
            Assert.True(Math.Abs(own - 7) < 0.01, $"Expected 7 lines, got {own}");

            // Reset to From the system -> returns to page scroll.
            window.SettingsKept.Update(s => s with { WheelLines = null });
            Dispatcher.UIThread.RunJobs();
            double back = Notch();
            Assert.True(Math.Abs(back - page) <= 1, $"Expected page scroll (~{page}) after reset, got {back}");

            double Notch()
            {
                double before = editor.ScrollOffset.Y;
                Point over = editor.TranslatePoint(new Point(editor.Bounds.Width / 2, editor.Bounds.Height / 2), window)!.Value;
                window.MouseWheel(over, new Vector(0, -1));
                Dispatcher.UIThread.RunJobs();
                double delta = (editor.ScrollOffset.Y - before) / editor.LineHeight;
                editor.ScrollTo(default);
                Dispatcher.UIThread.RunJobs();
                return delta;
            }
        }
        finally
        {
            window.Close();
        }
    }
}
