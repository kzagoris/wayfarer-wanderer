using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Passenger.Core;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App.Shell.Settings;

/// <summary>What the Java Language Server page shows of the window: the JDT LS running, the import's advice where something
/// is wrong, the prompt and log for an agent, and Wayfarer's own copy to download.</summary>
/// <param name="InUse">The JDT LS the window's Java server started, or null with none running.</param>
/// <param name="Download">Downloads Wayfarer's own copy and starts Java's server on it.</param>
/// <param name="OpenLog">Opens the server's log in the editor.</param>
public sealed record JavaServerFacts(JdtlsInstall? InUse, JavaImportAdvice? Advice, string? Prompt, string? LogPath,
    Func<Task>? Download, Action<string>? OpenLog);

/// <summary>The Java Language Server page: which Eclipse JDT LS serves Java (Automatic, Wayfarer's own copy, VS Code's
/// redhat.java, or a folder), the one running and where it came from, Wayfarer's own copy to download, and, while an import
/// failed or is known to fail, what is wrong with a prompt for an agent and the server's log.</summary>
public sealed partial class SettingsDialog
{
    public const string JavaLanguageServerPage = "Java Language Server";

    /// <summary>The words every Java Language Server row is found by.</summary>
    internal const string JavaServerWords = "java language server jdt ls jdtls eclipse redhat vscode buildship gradle maven import libraries classpath";

    /// <summary>The page's Copy Prompt for an Agent, there while the window has advice to give.</summary>
    public CopyButton? JavaPromptButton { get; private set; }

    /// <summary>The page's Download, there while Wayfarer's own copy is not downloaded.</summary>
    public Button? JavaDownloadButton { get; private set; }

    private void AddJavaLanguageServer(JavaServerFacts? facts)
    {
        if (facts?.Advice is { } advice)
        {
            Add(JavaLanguageServerPage, "Problem", Problem(advice, facts), $"{JavaServerWords} problem failed error agent prompt log");
        }

        Add(Declared.JavaLanguageServer);

        TextBox folder = new()
        {
            Text = Working.JavaLanguageServerFolder ?? string.Empty,
            PlaceholderText = "The unpacked JDT LS, holding plugins and config_win",
            MaxWidth = OptionRow.EditorWidth,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        folder.TextChanged += (_, _) => Change(s => s with { JavaLanguageServerFolder = string.IsNullOrWhiteSpace(folder.Text) ? null : folder.Text.Trim() });
        Add(JavaLanguageServerPage, "Folder", folder, $"{JavaServerWords} folder path unpacked custom",
            $"Used when Use is A folder; the same as setting {JdtlsInstalls.Variable}.",
            restores: [nameof(AppSettings.JavaLanguageServerFolder)], again: () => folder.Text = Working.JavaLanguageServerFolder ?? string.Empty);
        SettingWhen whenFolder = new(s => s.JavaLanguageServer == JavaLanguageServerChoice.Folder, "Used when Use is A folder");
        ToolTip.SetShowOnDisabled(folder, true);
        dependents.Add(("Folder", folder, whenFolder));
        Follow(folder, whenFolder);

        var (own, code) = JdtlsInstalls.Candidates();
        string running = facts?.InUse is { } inUse ? $"{inUse.Description}\n{inUse.Home}" : "Java's server is not running in this window.";
        Add(JavaLanguageServerPage, "In use now", Said(running), $"{JavaServerWords} running current version path");

        StackPanel wayfarer = new() { Orientation = Orientation.Horizontal, Spacing = Gaps.Normal };
        wayfarer.Children.Add(Said(own is not null
            ? $"{own.Description}, downloaded"
            : $"JDT LS {LanguageServerCatalogue.JdtlsVersion}, not downloaded · knows Java up to {JavaImportAdvice.WayfarerServerJava}"));
        if (own is null && facts?.Download is { } download)
        {
            JavaDownloadButton = new Button { Content = "Download", VerticalAlignment = VerticalAlignment.Center };
            JavaDownloadButton.Click += (_, _) =>
            {
                JavaDownloadButton.IsEnabled = false;
                JavaDownloadButton.Content = "Downloading…";
                UnawaitedWork.Observe(download());
            };
            wayfarer.Children.Insert(0, JavaDownloadButton);
        }
        Add(JavaLanguageServerPage, "Wayfarer's own copy", wayfarer, $"{JavaServerWords} download wayfarer own copy pinned");
        Add(JavaLanguageServerPage, "VS Code's redhat.java", Said(code is not null ? $"{code.Description}\n{code.Home}" : "Not installed"),
            $"{JavaServerWords} vscode visual studio code extension");
    }

    /// <summary>The advice's box: what is wrong in the theme's error colour, then Copy Prompt for an Agent and Open Log.</summary>
    private Control Problem(JavaImportAdvice advice, JavaServerFacts facts)
    {
        TextBlock title = new() { Text = advice.Title, TextWrapping = TextWrapping.Wrap, FontWeight = FontWeight.SemiBold, Classes = { StyleClasses.Error } };
        StackPanel row = new() { Orientation = Orientation.Horizontal, Spacing = Gaps.Small };
        if (facts.Prompt is { } prompt)
        {
            JavaPromptButton = new CopyButton("Copy Prompt for an Agent") { Text = prompt };
            AutomationProperties.SetHelpText(JavaPromptButton, "Copies a prompt that tells your agent what Wayfarer knows and where to look");
            row.Children.Add(JavaPromptButton);
        }
        if (facts.LogPath is { } log && facts.OpenLog is { } open && File.Exists(log))
        {
            Button openLog = new() { Content = "Open Log" };
            openLog.Click += (_, _) => open(log);
            row.Children.Add(openLog);
        }
        return new StackPanel
        {
            Spacing = Gaps.Small,
            MaxWidth = OptionRow.EditorWidth,
            HorizontalAlignment = HorizontalAlignment.Left,
            Children = { title, Muted(advice.Explanation), row },
        };
    }

    private static TextBlock Said(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 3, 0, 0) };
}
