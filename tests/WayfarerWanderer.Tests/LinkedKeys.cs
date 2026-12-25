using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Navigation;

namespace WayfarerWanderer.Tests;

/// <summary>What a person does with linked builds without a pointer: Find Action, the dialogs it opens, and their buttons by the keys.</summary>
internal static class LinkedKeys
{
    /// <summary>Chooses an action in Find Action as a person does: its keys, its title, Enter.</summary>
    public static void Find(EditorWindow window, string title)
    {
        window.KeyPress(Key.A, (OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control) | RawInputModifiers.Shift, PhysicalKey.A, null);
        window.KeyTextInput(title);
        ActionPopup popup = Assert.IsType<ActionPopup>(window.SearchShown);
        Assert.Equal(title, popup.Rows[0].Title);
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
    }

    public static void Press(Window window, Key key)
    {
        PhysicalKey physical = key == Key.Enter ? PhysicalKey.Enter : Enum.Parse<PhysicalKey>(key.ToString());
        window.KeyPress(key, RawInputModifiers.None, physical, null);
        if (window.IsVisible) window.KeyRelease(key, RawInputModifiers.None, physical, null);
        Settle(window);
    }

    private static void Settle(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        if (window.IsVisible) window.UpdateLayout();
    }

    /// <summary>The dialog of a kind that a window has opened, once it is there.</summary>
    public static async Task<T> DialogAsync<T>(Window of)
        where T : Window
    {
        await Wait.UntilAsync(() => of.OwnedWindows.OfType<T>().Any(dialog => dialog.IsVisible), typeof(T).Name + " to open");
        T shown = of.OwnedWindows.OfType<T>().Single(dialog => dialog.IsVisible);
        Settle(shown);
        return shown;
    }

    private static string? Called(Control? control) => control is null ? null : AutomationProperties.GetName(control) ?? (control as Button)?.Content as string;

    /// <summary>What has the keys, by the name a screen reader says, else its words.</summary>
    public static string? HasKeys(Window window) => Called(window.FocusManager?.GetFocusedElement() as Control);

    public static Button ButtonOf(Visual of, string name) => of.GetVisualDescendants().OfType<Button>().Single(button => button.IsEffectivelyVisible && Called(button) == name);

    /// <summary>Goes by Tab to a button and presses it with Space. Enter is the safe answer's in a question, wherever the keys are.</summary>
    public static void TabTo(Window window, string name)
    {
        for (int press = 0; press < 40 && HasKeys(window) != name; press++) Press(window, Key.Tab);
        Assert.Equal(name, HasKeys(window));
        Press(window, Key.Space);
    }

    /// <summary>A question whose safe answer has the keys: Enter gives that one, which this returns with the question closed.</summary>
    public static async Task SafelyAsync(Window of, string safe)
    {
        ConfirmDialog question = await DialogAsync<ConfirmDialog>(of);
        Assert.Equal(safe, HasKeys(question));
        Press(question, Key.Enter);
        Assert.False(question.IsVisible);
    }

    public static async Task AnswerAsync(Window of, string answer) => TabTo(await DialogAsync<ConfirmDialog>(of), answer);

    /// <summary>Links a folder by Link Build…, typed as a person types it, and Enter.</summary>
    public static async Task LinkAsync(EditorWindow window, string folder, string found)
    {
        Find(window, "Link Build…");
        LinkBuildDialog dialog = await DialogAsync<LinkBuildDialog>(window);
        Assert.False(dialog.Link.IsEnabled);
        dialog.KeyTextInput(folder);
        await Wait.UntilAsync(() => dialog.Link.IsEnabled, "the build to be found", () => dialog.Found.Text ?? string.Empty);
        Assert.Equal(found, dialog.Found.Text);
        Press(dialog, Key.Enter);
        Assert.False(dialog.IsVisible);
    }

    /// <summary>Every file under a folder with what is in it.</summary>
    public static Dictionary<string, string> Files(string folder) =>
        Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal).ToDictionary(path => path, path => Convert.ToHexString(File.ReadAllBytes(path)));
}
