using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Previews;
using WayfarerWanderer.App.Shell.Settings;
using WayfarerWanderer.App.Updates;

namespace WayfarerWanderer.Tests;

/// <summary>Ctrl+wheel (Cmd+wheel on macOS) and pinch over What's New and Markdown previews scale their words,
/// headings, and fenced code proportionally and persist in <see cref="AppSettings.MarkdownFontSize"/>.</summary>
public sealed class MarkdownZoomTests : IDisposable
{
    private readonly string root = TestFolders.Create("wayfarer-mdzoom-");
    private readonly string state = TestFolders.Create("wayfarer-mdzoom-state-");
    private readonly string notesDir = TestFolders.Create("wayfarer-mdzoom-notes-");

    public void Dispose()
    {
        if (Application.Current is { } app)
        {
            MarkdownSizes.UseSize(app, AppSettings.OwnMarkdownSize);
        }
        TestFolders.Delete(root);
        TestFolders.Delete(state);
        TestFolders.Delete(notesDir);
    }

    [AvaloniaFact]
    public async Task WheelZoomOverWhatsNewAndMarkdownPreviewScalesProportionallyAndPersists()
    {
        File.WriteAllText(Path.Combine(root, "Read.md"), "# Read\n\nWords to read.\n\n## Part\n\nMore words.\n\n```java\nclass A {}\n```\n");
        string notesBody = string.Join("\n\n", Enumerable.Range(1, 30).Select(i => $"## Section {i}\n\nParagraph {i} with enough words to fill the page and allow scrolling down."));
        File.WriteAllText(Path.Combine(notesDir, "1.0.0.md"), notesBody);

        RawInputModifiers zoomKey = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
        double expectedSize;

        EditorWindow window = Open();
        try
        {
            await window.OpenWorkspaceAsync(root, TestContext.Current.CancellationToken);
            window.Notes = new ReleaseNotes(notesDir, "1.0.0");
            Assert.Null(await window.ShowWhatsNewAsync());
            await Wait.UntilAsync(() => window.WhatsNewShown is not null);
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            ReleaseNotesView view = window.WhatsNewShown!;
            MarkdownText words = view.Blocks.First(b => b.Classes.Contains("mdText"));
            MarkdownText heading = view.Blocks.First(b => b.Classes.Contains("mdHeading2"));
            TextBlock title = view.GetVisualDescendants().OfType<TextBlock>().First(t => t.Classes.Contains("notesTitle"));
            double beforeWords = words.FontSize;
            double beforeHeading = heading.FontSize;
            double beforeTitle = title.FontSize;
            double beforeCode = window.SettingsKept.Value.CodeSize();
            Assert.Equal(AppSettings.OwnMarkdownSize, beforeWords);

            Point over = view.TranslatePoint(new Point(view.Bounds.Width / 2, view.Bounds.Height / 2), window)!.Value;

            // With wheel zoom off, Ctrl+wheel scrolls instead of changing font size.
            window.MouseWheel(over, new Vector(0, -1), zoomKey);
            Dispatcher.UIThread.RunJobs();
            Assert.True(view.Offset.Y > 0);
            Assert.Equal(beforeWords, words.FontSize);

            // With wheel zoom on, 3 notches up and 1 down grows words by 2 pt, heading proportionally, title & editor unchanged.
            window.SettingsKept.Update(s => s with { WheelZoom = true });
            Dispatcher.UIThread.RunJobs();
            for (int i = 0; i < 3; i++)
            {
                window.MouseWheel(over, new Vector(0, 1), zoomKey);
            }
            window.MouseWheel(over, new Vector(0, -1), zoomKey);
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            expectedSize = beforeWords + 2;
            Assert.Equal(expectedSize, window.SettingsKept.Value.MarkdownFontSize);
            Assert.Equal(expectedSize, words.FontSize);
            Assert.True(Math.Abs((heading.FontSize / words.FontSize) - (beforeHeading / beforeWords)) < 1e-9);
            Assert.Equal(beforeTitle, title.FontSize);
            Assert.Equal(beforeCode, window.SettingsKept.Value.CodeSize());

            // A Markdown preview opened now renders at the same scaled size, and Ctrl+wheel over it zooms too.
            window.OpenSource(Path.Combine(root, "Read.md"));
            await Wait.UntilAsync(() => window.MarkdownPreview.Drawn > 0 && window.MarkdownPreview.Blocks.Any());
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            MarkdownPreview preview = window.MarkdownPreview;
            MarkdownText previewText = preview.Blocks.First(b => b.Classes.Contains("mdText"));
            Assert.Equal(expectedSize, previewText.FontSize);

            Point overPreview = preview.TranslatePoint(new Point(preview.Bounds.Width / 2, preview.Bounds.Height / 2), window)!.Value;
            window.MouseWheel(overPreview, new Vector(0, 1), zoomKey);
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            expectedSize += 1;
            Assert.Equal(expectedSize, window.SettingsKept.Value.MarkdownFontSize);
            Assert.Equal(expectedSize, previewText.FontSize);
        }
        finally
        {
            window.Close();
        }

        // The next window keeps the persisted Markdown font size.
        EditorWindow again = Open();
        try
        {
            again.Notes = new ReleaseNotes(notesDir, "1.0.0");
            Assert.Null(await again.ShowWhatsNewAsync());
            await Wait.UntilAsync(() => again.WhatsNewShown is not null);
            again.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            double kept = again.WhatsNewShown!.Blocks.First(b => b.Classes.Contains("mdText")).FontSize;
            Assert.Equal(expectedSize, kept);
        }
        finally
        {
            again.Close();
        }
    }

    private EditorWindow Open()
    {
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.KeptStateRoot = state;
        window.Width = 1200;
        window.Height = 800;
        window.Show();
        window.UpdateLayout();
        return window;
    }
}
