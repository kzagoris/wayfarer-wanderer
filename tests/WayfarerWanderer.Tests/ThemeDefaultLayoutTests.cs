using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Headless.XUnit;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Docking;
using WayfarerWanderer.App.Shell.Settings;
using WayfarerWanderer.App.Shell.State;

namespace WayfarerWanderer.Tests;

// The desktop state and chosen theme are process-wide.
[Collection(JvmTrustCollection.Name)]
public sealed class ThemeDefaultLayoutTests
{
    private static readonly SourcedTheme Cubicle = SourcedTheme.BuiltIn("Cubicle");

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void ManualChoicesSurviveRestartAndThemeRoundTrip(bool legacy)
    {
        string root = TestFolders.Create("wayfarer-theme-layout-");
        try
        {
            InWindow(window =>
            {
                DockHost dock = window.ToolDock;
                window.SettingsKept.Update(s => s with { Look = Cubicle });
                Assert.Equal(ToolAnchor.RightTop, dock[ToolWindowIds.Explorer].Anchor);
                dock.Move(dock[ToolWindowIds.Explorer], ToolAnchor.LeftTop, 0);
                dock.Hide(ToolWindowIds.Build);
                dock.SetOnStripe(ToolWindowIds.Problems, false);
                dock.Show(ToolWindowIds.Bookmarks);
            });

            string path = Path.Combine(root, "layout.json");
            JsonNode saved = JsonNode.Parse(File.ReadAllText(path))!;
            JsonObject windows = saved["windows"]!.AsObject();
            Assert.True(windows[ToolWindowIds.Explorer]!["placedByHand"]!.GetValue<bool>());
            Assert.True(windows[ToolWindowIds.Build]!["openedByHand"]!.GetValue<bool>());
            Assert.True(windows[ToolWindowIds.Problems]!["closedByHand"]!.GetValue<bool>());
            if (legacy)
            {
                foreach (JsonObject item in windows.Select(w => w.Value!.AsObject()))
                {
                    item.Remove("placedByHand");
                    item.Remove("openedByHand");
                    item.Remove("closedByHand");
                }
                File.WriteAllText(path, saved.ToJsonString());
            }

            InWindow(window =>
            {
                DockHost dock = window.ToolDock;
                CheckChoices(ToolAnchor.RightBottom);
                window.SettingsKept.Update(s => s with { Look = null });
                CheckChoices(ToolAnchor.LeftBottom);
                window.SettingsKept.Update(s => s with { Look = Cubicle });
                CheckChoices(ToolAnchor.RightBottom);

                Assert.Null(window.Actions.Registry.Run(AppActions.RestoreDefaultLayout));
                Assert.Equal(ToolAnchor.RightTop, dock[ToolWindowIds.Explorer].Anchor);
                Assert.True(dock.IsShown(ToolWindowIds.Build));
                Assert.True(dock.IsShown(ToolWindowIds.Problems));
                Assert.False(dock.IsShown(ToolWindowIds.Bookmarks));
                window.SettingsKept.Update(s => s with { Look = null });
                Assert.Equal(ToolAnchor.LeftTop, dock[ToolWindowIds.Explorer].Anchor);

                void CheckChoices(ToolAnchor structure)
                {
                    Assert.Equal(ToolAnchor.LeftTop, dock[ToolWindowIds.Explorer].Anchor);
                    Assert.Equal(structure, dock[ToolWindowIds.Structure].Anchor);
                    Assert.False(dock.IsShown(ToolWindowIds.Build));
                    Assert.True(dock[ToolWindowIds.Problems].IsClosed);
                    Assert.True(dock.IsShown(ToolWindowIds.Bookmarks));
                }
            });
        }
        finally
        {
            TestFolders.Delete(root);
        }

        void InWindow(Action<EditorWindow> check)
        {
            StateStore state = StateStore.Open(root);
            var property = typeof(EditorApplication).GetProperty(nameof(EditorApplication.State))!;
            EditorWindow? window = null;
            try
            {
                property.SetValue(null, state);
                state.Settings.PutInForce();
                state.Settings.Update(s => s with { ConfirmBeforeClosing = ConfirmClosing.Never });
                window = EditorApplication.CreateWindow(null);
                window.Show();
                check(window);
            }
            finally
            {
                window?.Close();
                property.SetValue(null, null);
                state.Release();
                Themes.Apply(Application.Current!, null, null);
            }
        }
    }

    [AvaloniaFact]
    public void UnavailableThemeKeepsThePreviousLayoutAndChangesMadeWhileWaiting()
    {
        Application app = Application.Current!;
        EditorWindow window = EditorApplication.CreateWindow(null);
        try
        {
            window.Show();
            Themes.Apply(app, Cubicle, null);
            DockHost dock = window.ToolDock;
            ThemeLayout? previous = Themes.Layout;
            using (SystemContrast.StandIn(new ContrastAsked(true, true)))
            {
                Assert.Same(previous, Themes.Layout);
                Assert.Equal(ToolAnchor.RightTop, dock[ToolWindowIds.Explorer].Anchor);
            }
            Themes.Apply(app, new SourcedTheme("", "Unavailable"), null);
            Assert.False(Themes.LaysChosen);
            Assert.Same(previous, Themes.Layout);
            Assert.Equal(ToolAnchor.RightTop, dock[ToolWindowIds.Explorer].Anchor);
            // Even choices matching the previous default count while the selected theme is unknown.
            dock.Move(dock[ToolWindowIds.Explorer], ToolAnchor.RightTop, 0);
            dock.Move(dock[ToolWindowIds.Tests], ToolAnchor.BottomLeft, 0);
            dock.SetMode(dock[ToolWindowIds.Find], ToolMode.Editor);
            Themes.Apply(app, null, null);
            Assert.True(Themes.LaysChosen);
            Assert.Equal(ToolAnchor.RightTop, dock[ToolWindowIds.Explorer].Anchor);
            Assert.Equal(ToolAnchor.LeftBottom, dock[ToolWindowIds.Structure].Anchor);
            Assert.Equal(0, dock[ToolWindowIds.Tests].Order);
            Assert.Equal(ToolMode.Editor, dock[ToolWindowIds.Find].Mode);
        }
        finally
        {
            window.Close();
            Themes.Apply(app, null, null);
        }
    }
}
