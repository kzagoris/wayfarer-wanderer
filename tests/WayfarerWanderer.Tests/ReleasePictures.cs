using Avalonia;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Shell.Navigation;

namespace WayfarerWanderer.Tests;

internal static class ReleasePictures
{
    public static bool Recording => Environment.GetEnvironmentVariable("WAYFARER_RELEASE_VIDEO") == "1"
        && Environment.GetEnvironmentVariable("WAYFARER_RELEASE_PICTURES") is not null;

    public static async Task ChooseAsync(string name, EditorWindow window, string id, string prefix)
    {
        await CaptureAsync(name + "-1", window, window.Editor);
        ActionPopup popup = window.ShowFindAction(prefix);
        await CaptureAsync(name + "-2", window, popup);
        popup.Query = popup.Rows.Single(action => action.Id == id).Title.TrimEnd('…');
        await Wait.UntilAsync(() => popup.Rows.Count == 1 && popup.Rows[0].Id == id);
        await CaptureAsync(name + "-3", window, popup);
        popup.Choose();
    }

    public static async Task CaptureAsync(string name, EditorWindow window, Visual subject)
    {
        if (Environment.GetEnvironmentVariable("WAYFARER_RELEASE_PICTURES") is not { } folder)
        {
            return;
        }
        // Keep the focus on the gutter and avoid cutting through long diagnostic messages.
        window.Editor.LineEndMessages = Passenger.Editor.LineEndMessages.Off;
        await SitePicturesTests.SettleAsync(window, 3);
        Point origin = subject.TranslatePoint(default, window)!.Value;
        File.WriteAllText(Path.Combine(folder, name + ".txt"), $"{(int)origin.X} {(int)origin.Y}");
        SitePicturesTests.SaveFrame(window, Path.Combine(folder, name + ".png"));
    }
}
