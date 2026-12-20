using System.Globalization;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Layout;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Passenger.Text;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Settings;

namespace WayfarerWanderer.Tests;

/// <summary>Path labels keep as many of their last folder names as fit after an ellipsis (<see cref="PathTrimming.LastNames"/>),
/// URLs keep their start, trimmed labels expose their full text in a tooltip (<see cref="TrimmedTip"/>), and found code lines
/// that fit their row never end in an ellipsis at fractional or integer display scales (<see cref="FittingWords"/>).</summary>
public sealed partial class PathTrimmingTests
{
    [AvaloniaFact]
    public void LongPathsKeepLastNamesReadApartAndExposeFullTooltip()
    {
        string[] paths =
        [
            "/Users/someone/Projects/themes/first/kept/dark",
            "/Users/someone/Projects/themes/second/kept/dark",
            "/Users/誰か/プロジェクト/themes/third/kept/dark",
        ];
        string[] windowsPaths =
        [
            @"C:\Users\someone\Projects\themes\first\kept\dark",
            @"C:\Users\someone\Projects\themes\second\kept\dark",
        ];
        const string WindowsTrailing = @"C:\Users\someone\Projects\themes\first\kept\";
        const string UnixTrailing = "/Users/someone/Projects/themes/first/kept/";
        const string Url = "https://pkgs.example.com/someone/project/_packaging/feed/v3/index.json";
        const string LongLeaf = "/a/very-long-single-folder-name-that-overflows-narrow-label";
        const string PlainWords = "NotAPathJustALongLabelWithoutAnySlashes";

        TextBlock[] labels = [.. paths.Select(p => MakeLabel(p, 150))];
        TextBlock[] winLabels = [.. windowsPaths.Select(p => MakeLabel(p, 150))];
        TextBlock winTrailing = MakeLabel(WindowsTrailing, 150);
        TextBlock unixTrailing = MakeLabel(UnixTrailing, 150);
        TextBlock whole = new() { Text = paths[0], TextTrimming = PathTrimming.LastNames, HorizontalAlignment = HorizontalAlignment.Left };
        TextBlock address = MakeLabel(Url, 150);
        TextBlock leaf = MakeLabel(LongLeaf, 150);
        TextBlock plain = MakeLabel(PlainWords, 150);

        StackPanel panel = new()
        {
            Margin = new Thickness(12),
            Spacing = 6,
            Children =
            {
                labels[0], labels[1], labels[2],
                winLabels[0], winLabels[1],
                winTrailing, unixTrailing,
                whole, address, leaf, plain,
            },
        };
        Window window = new() { Width = 640, Height = 320, Content = panel };
        window.Show();
        try
        {
            Settle(window);

            string[] shown = [.. labels.Select(Shown)];
            Assert.True(shown.All(s => s.StartsWith("…/", StringComparison.Ordinal)) && shown.Distinct().Count() == paths.Length
                && shown.Zip(paths).All(p => p.Second.EndsWith(p.First[1..], StringComparison.Ordinal)) && labels.All(TrimmedTip.IsCutShort),
                $"Paths differing inside were shown as [{string.Join(", ", shown)}], where each keeps its last names whole after an ellipsis");

            string[] winShown = [.. winLabels.Select(Shown)];
            Assert.True(winShown.All(s => s.StartsWith("…\\", StringComparison.Ordinal)) && winShown.Distinct().Count() == windowsPaths.Length
                && winShown.Zip(windowsPaths).All(p => p.Second.EndsWith(p.First[1..], StringComparison.Ordinal)) && winLabels.All(TrimmedTip.IsCutShort),
                $"Windows paths differing inside were shown as [{string.Join(", ", winShown)}]");

            string winTrailShown = Shown(winTrailing);
            Assert.True(winTrailShown.StartsWith("…\\", StringComparison.Ordinal) && winTrailShown.Length > 3
                && WindowsTrailing.EndsWith(winTrailShown[1..], StringComparison.Ordinal) && TrimmedTip.IsCutShort(winTrailing),
                $"A Windows folder with a trailing separator was shown as '{winTrailShown}'");

            string unixTrailShown = Shown(unixTrailing);
            Assert.True(unixTrailShown.StartsWith("…/", StringComparison.Ordinal) && unixTrailShown.Length > 3
                && UnixTrailing.EndsWith(unixTrailShown[1..], StringComparison.Ordinal) && TrimmedTip.IsCutShort(unixTrailing),
                $"A Unix folder with a trailing separator was shown as '{unixTrailShown}'");

            Assert.True(!TrimmedTip.IsCutShort(whole) && Shown(whole) == paths[0],
                $"A path with room for it was shown as '{Shown(whole)}'");

            string urlShown = Shown(address);
            Assert.True(urlShown.StartsWith("https://pkgs.", StringComparison.Ordinal) && urlShown.EndsWith('…') && TrimmedTip.IsCutShort(address),
                $"A URL was shown as '{urlShown}', where its host at the start tells it apart");

            string leafShown = Shown(leaf);
            Assert.True(leafShown.StartsWith('…') && LongLeaf.EndsWith(leafShown[1..], StringComparison.Ordinal) && TrimmedTip.IsCutShort(leaf),
                $"A single overly long leaf segment was shown as '{leafShown}'");

            string plainShown = Shown(plain);
            Assert.True(plainShown.StartsWith("NotAPath", StringComparison.Ordinal) && plainShown.EndsWith('…') && TrimmedTip.IsCutShort(plain),
                $"Words with no separator were shown as '{plainShown}'");

            if (Environment.GetEnvironmentVariable("WAYFARER_TEST_OUTPUT") is { Length: > 0 } outputDir)
            {
                using var frame = window.CaptureRenderedFrame();
                frame?.Save(Path.Combine(outputDir, "path-trimming.png"), PngBitmapEncoderOptions.Default);
            }

            // Hovering a trimmed path exposes its full text in a tooltip; hovering a fitting path sets none.
            Point overTrimmed = labels[0].TranslatePoint(new Point(labels[0].Bounds.Width / 2, labels[0].Bounds.Height / 2), window)!.Value;
            window.MouseMove(overTrimmed);
            Dispatcher.UIThread.RunJobs();
            string? tip = ToolTip.GetTip(labels[0]) as string;
            Assert.True(tip == TrimmedTip.Parted(paths[0]),
                $"Expected tip on trimmed path at {overTrimmed} (bounds={labels[0].Bounds}, pointerOver={labels[0].IsPointerOver}, isCut={TrimmedTip.IsCutShort(labels[0])}), got: {tip ?? "<null>"}");
            Assert.Equal(paths[0], tip!.Replace(TrimmedTip.PartBreak.ToString(), string.Empty, StringComparison.Ordinal));

            Point overWhole = whole.TranslatePoint(new Point(whole.Bounds.Width / 2, whole.Bounds.Height / 2), window)!.Value;
            window.MouseMove(overWhole);
            Dispatcher.UIThread.RunJobs();
            Assert.Null(ToolTip.GetTip(whole));
        }
        finally
        {
            window.Close();
        }

        // A gone theme folder source is named once, not repeated before its reason.
        ThemeSource gone = new(ThemeSourceKind.Folder, paths[0]);
        string said = ThemePicker.Unread(gone, $"{gone.Name} is no folder here");
        Assert.Equal(2, said.Split(gone.Name).Length);
        string other = ThemePicker.Unread(gone, "access denied");
        Assert.Contains(gone.Shown, other, StringComparison.Ordinal);
        Assert.Contains("access denied", other, StringComparison.Ordinal);
    }

    [Fact]
    public void EveryPathLabelInAppUsesPathTrimmingLastNames()
    {
        List<string> segmentEllipsis = [];
        foreach ((string relative, string file) in AppCSharpFiles())
        {
            string[] lines = File.ReadAllLines(file);
            for (int i = 0; i < lines.Length; i++)
            {
                if (PathSegmentEllipsisRegex().IsMatch(lines[i]))
                {
                    segmentEllipsis.Add($"{relative}:{i + 1}: {lines[i].Trim()}");
                }
            }
        }
        Assert.True(segmentEllipsis.Count == 0,
            $"A path's label is cut by PathTrimming.LastNames, not Avalonia's PathSegmentEllipsis:\n{string.Join("\n", segmentEllipsis)}");

        List<string> atTheirEnd = PathLabelsCutAtTheirEnd();
        Assert.True(atTheirEnd.Count == 0,
            "A label showing a path is cut to its last names (ListRow.BesideText(path: true), DetailText(path: true), "
            + $"PathTrimming.LastNames), not at its end:\n{string.Join("\n", atTheirEnd)}");
    }

    [AvaloniaFact]
    public void FoundCodeLinesThatFitAreNotCutAtAnyScale()
    {
        List<string> cut = [];
        foreach (double scale in (double[])[1, 1.5, 2])
        {
            StackPanel rows = new();
            List<(int Length, MarkedCode Code)> made = [];
            for (int length = 60; length <= 170; length++)
            {
                MarkedCode code = new();
                code.Show("marker " + string.Concat(Enumerable.Range(0, length - 7).Select(i => "abcdefghij klmnopqrstuvwxyz.()"[i % 30])), [new TextRange(0, 6)]);
                TextBlock where = ListRow.DetailText();
                where.Text = "Main.java:12";
                ShrinkingRow.SetKeepsWidth(where, true);
                rows.Children.Add(new ShrinkingRow { Height = ListRow.Height, Margin = ListRow.Inset, HorizontalAlignment = HorizontalAlignment.Left, Children = { code.Words, where } });
                made.Add((length, code));
            }
            Window window = new() { Width = 2400, Height = 800, Content = new ScrollViewer { Content = rows } };
            window.SetRenderScaling(scale);
            window.Show();
            try
            {
                Settle(window);
                cut.AddRange(made.Where(m => m.Code.Words.TextLayout.TextLines.Any(l => l.HasCollapsed))
                    .Select(m => string.Create(CultureInfo.InvariantCulture, $"{m.Length} at {scale}")));
            }
            finally
            {
                window.Close();
            }
        }
        Assert.True(cut.Count == 0, $"Lines that fit their rows ended in an ellipsis: {string.Join(", ", cut)}");
    }

    private static TextBlock MakeLabel(string text, double width) =>
        new() { Text = text, TextTrimming = PathTrimming.LastNames, Width = width, HorizontalAlignment = HorizontalAlignment.Left };

    private static string Shown(TextBlock label) =>
        string.Concat(label.TextLayout.TextLines.SelectMany(l => l.TextRuns).Select(r => r.Text.ToString()));

    private static void Settle(Window window)
    {
        for (int i = 0; i < 4; i++)
        {
            window.CaptureRenderedFrame()?.Dispose();
            Dispatcher.UIThread.RunJobs();
        }
    }

    private static IEnumerable<(string Relative, string FullPath)> AppCSharpFiles()
    {
        string appDir = Repo.At("src", "WayfarerWanderer.App");
        foreach (string file in Directory.EnumerateFiles(appDir, "*.cs", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(Repo.Root, file).Replace('\\', '/');
            if (!relative.Contains("/bin/", StringComparison.Ordinal) && !relative.Contains("/obj/", StringComparison.Ordinal))
            {
                yield return (relative, file);
            }
        }
    }

    /// <summary>Lines in src/WayfarerWanderer.App giving a label cut at its end (ListRow's beside or detail text without
    /// path: true, or CharacterEllipsis/WordEllipsis) a value that looks like a path.</summary>
    private static List<string> PathLabelsCutAtTheirEnd()
    {
        const string AtEnd = @"TextTrimming = (?:Avalonia\.Media\.)?TextTrimming\.(?:Character|Word)Ellipsis";
        Regex cut = new($@"\b(\w+) = (?:ListRow\.(?:BesideText|DetailText)\(\)|new(?: TextBlock)?\(\)\s*\{{.*{AtEnd})|\b(\w+)\.{AtEnd}");
        Regex path = new(@"RecentRow\.Home\(|PathNames\.(?:Shown|FromHome|Relative)\(|Path\.GetDirectoryName\(|\.Folder\b(?!\s*\()");
        List<string> found = [];
        foreach ((string relative, string file) in AppCSharpFiles())
        {
            string[] lines = File.ReadAllLines(file);
            string labels = string.Join("|", lines.SelectMany(l => cut.Matches(l)).Select(m => m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value).Distinct());
            Regex? giving = labels.Length == 0 ? null : new($@"\b(?:{labels})\.Text = (.*)");
            for (int at = 0; at < lines.Length; at++)
            {
                string line = lines[at];
                bool given = giving?.Match(line) is { Success: true } words && path.IsMatch(words.Groups[1].Value);
                bool made = Regex.IsMatch(line, AtEnd) && Regex.Match(line, @"\bText = ([^,}]*)") is { Success: true } text && path.IsMatch(text.Value);
                if (!line.TrimStart().StartsWith("//", StringComparison.Ordinal) && (given || made))
                {
                    found.Add($"{relative}:{at + 1}: {line.Trim()}");
                }
            }
        }
        return found;
    }

    [GeneratedRegex(@"\bPathSegmentEllipsis\b")]
    private static partial Regex PathSegmentEllipsisRegex();
}
