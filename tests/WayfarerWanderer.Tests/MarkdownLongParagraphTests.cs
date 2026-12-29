using System.Text;
using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Passenger.Editor;
using Passenger.Text;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Previews;

namespace WayfarerWanderer.Tests;

/// <summary>Long Markdown paragraphs drawn in parts of whole lines (<see cref="LongMarkdownText"/>, <see cref="MarkdownLines"/>):
/// only parts in sight are laid out, an edit retakes the block in place, drag/Shift-click/Select All copy across parts,
/// and a screen reader reads the paragraph whole while each part stays raw.</summary>
public sealed class MarkdownLongParagraphTests : IDisposable
{
    private readonly string root = TestFolders.Create("wayfarer-mdlong-");
    private readonly string state = TestFolders.Create("wayfarer-mdlong-state-");

    public void Dispose()
    {
        TestFolders.Delete(root);
        TestFolders.Delete(state);
    }

    [AvaloniaFact]
    public async Task LongParagraphDrawsInPartsRetakesOnEditSelectsAcrossPartsAndReadsWhole()
    {
        string mdPath = Path.Combine(root, "LONG.md");
        File.WriteAllText(mdPath, Rules(15_000, 40_000));

        EditorWindow window = EditorApplication.CreateWindow(null);
        window.KeptStateRoot = state;
        window.Width = 1400;
        window.Height = 1200;
        window.Show();
        try
        {
            await window.OpenWorkspaceAsync(root, TestContext.Current.CancellationToken);
            window.OpenSource(mdPath);
            await Wait.UntilAsync(() => window.MarkdownPreview.Drawn > 0 && window.MarkdownPreview.Page.Children.Count > 0);
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            MarkdownPreview preview = window.MarkdownPreview;
            LongMarkdownText? rule = null;
            await Wait.UntilAsync(() =>
            {
                window.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                Rect sight = new(preview.TranslatePoint(default, window)!.Value, preview.Bounds.Size);
                bool InSight(Control part) => part.Bounds.Height > 0 && part.TranslatePoint(default, window) is { } pt
                    && sight.Contains(new Rect(pt, part.Bounds.Size));
                rule = preview.Page.GetLogicalDescendants().OfType<LongMarkdownText>()
                    .FirstOrDefault(r => r.Parts.Count >= 2 && InSight(r.Parts[0]) && InSight(r.Parts[1]));
                return rule is not null;
            },
            now: () =>
            {
                LongMarkdownText? firstLong = preview.Page.GetLogicalDescendants().OfType<LongMarkdownText>().FirstOrDefault();
                return $"preview={preview.Bounds}, children={preview.Page.Children.Count}, long={(firstLong is null ? "none" : $"parts={firstLong.Parts.Count} bounds={firstLong.Bounds} p0={(firstLong.Parts.Count > 0 ? firstLong.Parts[0].Bounds.ToString() : "n/a")}")}";
            });

            Assert.NotNull(rule);
            Assert.True(rule!.Parts.Sum(p => p.Shown.Length) < rule.Shown.Length,
                $"Expected only visible parts laid out, got {rule.Parts.Sum(p => p.Shown.Length)} of {rule.Shown.Length} chars");

            MarkdownLines first = rule.Parts[0], second = rule.Parts[1];
            Point middleOfFirst = OnWord(first);
            Point middleOfSecond = OnWord(second);

            // Drag across parts and copy.
            Point from = first.TranslatePoint(new Point(1, first.Bounds.Height / 2), window)!.Value;
            Point to = second.TranslatePoint(middleOfSecond, window)!.Value;
            window.MouseDown(from, MouseButton.Left);
            window.MouseMove(to, RawInputModifiers.LeftMouseButton);
            window.MouseUp(to, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            Assert.True(first.IsKeyboardFocusWithin, "A press on a long paragraph's lines left the keys elsewhere");

            string dragged = await CopyAsync();
            Assert.True(Across(dragged), $"Drag across parts copied '{dragged[..Math.Min(80, dragged.Length)]}'");

            // Shift-click from first part into second part and copy.
            Point firstPt = first.TranslatePoint(middleOfFirst, window)!.Value;
            Point secondPt = second.TranslatePoint(middleOfSecond, window)!.Value;
            window.MouseDown(firstPt, MouseButton.Left);
            window.MouseUp(firstPt, MouseButton.Left);
            window.MouseDown(secondPt, MouseButton.Left, RawInputModifiers.Shift);
            window.MouseUp(secondPt, MouseButton.Left, RawInputModifiers.Shift);
            Dispatcher.UIThread.RunJobs();
            string extended = await CopyAsync();
            Assert.True(Across(extended), $"Shift-click across parts copied '{extended[..Math.Min(80, extended.Length)]}'");

            // Select All via Edit menu action selects the entire paragraph including parts not laid out.
            first.Focus();
            Dispatcher.UIThread.RunJobs();
            Assert.Null(window.Actions.Registry.Run(Passenger.Editor.EditorActions.SelectAll));
            Dispatcher.UIThread.RunJobs();
            string whole = await CopyAsync();
            Assert.True(rule.Parts.Sum(p => p.Shown.Length) < rule.Shown.Length && whole == rule.Shown,
                $"Select All copied {whole.Length} of {rule.Shown.Length} chars");

            // Screen reader reads the whole paragraph while each part stays Raw.
            AutomationPeer peer = ControlAutomationPeer.CreatePeerForElement(rule);
            AccessibleText read = rule.AccessibleText;
            int far = rule.Shown.LastIndexOf("Rule ", StringComparison.Ordinal);
            Assert.Equal(AutomationControlType.Document, peer.GetAutomationControlType());
            Assert.Equal(rule.Shown, read.Read(0, read.Length));
            Assert.Equal(1, read.LineCount);
            Assert.Equal(rule.Shown.Length, read.Line(0).Length);
            Assert.Equal("Rule ", read.Read(read.WordAt(far)));
            Assert.All(rule.Parts, p =>
            {
                AutomationPeer? partPeer = ControlAutomationPeer.CreatePeerForElement(p);
                Assert.NotNull(partPeer);
                Assert.False(partPeer!.IsControlElement());
                Assert.False(partPeer.IsContentElement());
            });

            // Editing in the middle of the paragraph retakes the same LongMarkdownText control in place.
            int drawnBefore = preview.Drawn;
            TextDocument doc = window.Editor.Document;
            int editAt = doc.Snapshot.ToString().IndexOf("Rule 1 ", StringComparison.Ordinal);
            Assert.True(editAt > 0);
            doc.Edit([new TextEdit(editAt, 0, "EDITED ")], SelectionSet.Single(editAt), SelectionSet.Single(editAt));
            await Wait.UntilAsync(() => preview.Drawn > drawnBefore);
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            LongMarkdownText? afterEdit = preview.Page.GetLogicalDescendants().OfType<LongMarkdownText>().FirstOrDefault();
            Assert.Same(rule, afterEdit);
            Assert.Contains("EDITED Rule 1", rule.Shown, StringComparison.Ordinal);

            async Task<string> CopyAsync()
            {
                Assert.Null(window.Actions.Registry.Run(Passenger.Editor.EditorActions.Copy));
                Dispatcher.UIThread.RunJobs();
                string? text = null;
                await Wait.UntilAsync(() =>
                {
                    Task<string?> reading = ClipboardText.ReadAsync(window);
                    Dispatcher.UIThread.RunJobs();
                    if (reading.IsCompletedSuccessfully && !string.IsNullOrEmpty(reading.Result))
                    {
                        text = reading.Result;
                        return true;
                    }
                    return false;
                });
                return text ?? "";
            }

            bool Across(string copied) => rule!.Shown.Contains(copied, StringComparison.Ordinal)
                && copied.Contains(first.Shown[^30..], StringComparison.Ordinal)
                && copied.Contains(second.Shown[..30], StringComparison.Ordinal);
        }
        finally
        {
            window.Close();
        }

        static Point OnWord(MarkdownLines lines) =>
            lines.TextLayout.HitTestTextPosition(lines.Shown.IndexOf("holds", lines.Shown.Length / 2, StringComparison.Ordinal) + 2).Center;
    }

    private static string Rules(int length, int size)
    {
        StringBuilder text = new("# Rules\n\n");
        int sentence = 0;
        for (int part = 1; text.Length < size; part++)
        {
            text.Append($"## Part {part}\n\n");
            Words("");
            Words("- ");
            Words("- ");
        }
        return text.ToString();

        void Words(string mark)
        {
            int line = 0;
            text.Append(mark);
            for (int written = 0; written < length; sentence++)
            {
                string said = $"Rule {sentence} holds **every program** the IDE starts to `ChildProcesses`, as [the rules](https://example.com/{sentence}) say. ";
                if (line + said.Length > 100)
                {
                    text.Append('\n').Append(' ', mark.Length);
                    line = 0;
                }
                text.Append(said);
                line += said.Length;
                written += said.Length;
            }
            text.Append("\n\n");
        }
    }
}
