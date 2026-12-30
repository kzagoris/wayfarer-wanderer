using Avalonia;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Input.Platform;
using Passenger.Text;
using WayfarerWanderer.App;

[assembly: AvaloniaTestApplication(typeof(WayfarerWanderer.Tests.TestApp))]

namespace WayfarerWanderer.Tests;

public class TestApp
{
    /// <summary>As the app's Main does first, before any test reads the program's path, so what the windows say and the
    /// shared libraries' messages are Wayfarer's.</summary>
    [System.Runtime.CompilerServices.ModuleInitializer]
    internal static void Identify()
    {
        EditorApplication.Identify();
        TestRun.Begin();
        // Work for the UI thread that comes before the first window test (a local history's, in a test with no window) goes to a
        // dispatcher nothing runs. Without one, Avalonia takes the thread that asks as the UI thread, and the first window
        // test's application, being set up then, fails: "a different thread owns it". No lambda: it would wait for this method.
        // Not in a Wayfarer that loaded this assembly as a startup hook (LoudStartupHook): its UI thread is its own.
        if (System.Reflection.Assembly.GetEntryAssembly() == typeof(TestApp).Assembly)
        {
            Thread owner = new(WayfarerWanderer.App.Shell.UiThread.Own);
            owner.Start();
            owner.Join();
        }
        // Opening a fixture folder starts no language server; a test that wants one asks for it.
        EditorWindow.StartsLanguageServersOnOpen = false;
        // A desktop that blurs behind popups gives them plain frames; the tests' popups are the same on every computer.
        Environment.SetEnvironmentVariable(WayfarerWanderer.App.Shell.BlurredPopups.HyprlandVariable, null);
        // Nor does a test ask this computer's container engine; one that wants an engine gives its window a stand-in.
        WayfarerWanderer.App.Shell.Containers.ContainerEngine.Shared = new(search: false);
    }

    public static AppBuilder BuildAvaloniaApp()
    {
        return AppBuilder.Configure<EditorApplication>()
        .UseSkia().UseHarfBuzz().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
        // Before the application's own start, which checks it: the thread the windows' tests run on takes over from Identify's.
        .AfterPlatformServicesSetup(_ => WayfarerWanderer.App.Shell.UiThread.Own())
        .AfterSetup(built => TakeWindowsMenuKeys(built.Instance!));
    }

    /// <summary>Gives the platform, on every system, the keys Avalonia opens and closes a control's menu by on Windows as they
    /// are let go: Shift+F10 beside the menu key, where the headless platform has the menu key alone. So a key pressed in a
    /// test is let go as a person's is on Windows, which has the most of them.</summary>
    private static void TakeWindowsMenuKeys(Application app)
    {
        KeyGesture shiftF10 = new(Key.F10, KeyModifiers.Shift);
        List<KeyGesture> keys = app.PlatformSettings!.HotkeyConfiguration.OpenContextMenu;
        if (!keys.Contains(shiftF10))
        {
            keys.Add(shiftF10);
        }
    }
}

public class EditorHostTests
{
    [AvaloniaFact]
    public void TypingThenUndoRestoresTextAndCaret()
    {
        var document = new TextDocument("class Main");
        var window = EditorApplication.CreateWindow(document);
        window.Show();
        try
        {
            var editor = window.Editor;
            Assert.True(editor.Focus());
            window.KeyPress(Key.End, RawInputModifiers.None, PhysicalKey.End, null);
            var before = editor.CaretPosition;
            Assert.Equal(new TextPosition(0, 10), before);
            window.KeyTextInput(" {}");
            Assert.Equal("class Main {}", document.Snapshot.ToString());
            Assert.Equal(new TextPosition(0, 13), editor.CaretPosition);
            window.KeyPress(Key.Z, OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control,
                PhysicalKey.Z, "z");
            Assert.Equal("class Main", document.Snapshot.ToString());
            Assert.Equal(before, editor.CaretPosition);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task PasteShortcutUsesWindowClipboard()
    {
        var document = new TextDocument();
        var window = EditorApplication.CreateWindow(document);
        window.Show();
        try
        {
            Assert.True(window.Editor.Focus());
            await window.Clipboard!.SetTextAsync("pasted");
            window.KeyPress(Key.V, OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control,
                PhysicalKey.V, "v");
            Assert.Equal("pasted", document.Snapshot.ToString());
        }
        finally
        {
            window.Close();
        }
    }
}
