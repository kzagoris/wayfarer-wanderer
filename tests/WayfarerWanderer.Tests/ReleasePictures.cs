using Avalonia;
using WayfarerWanderer.App;

namespace WayfarerWanderer.Tests;

internal static class ReleasePictures
{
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
