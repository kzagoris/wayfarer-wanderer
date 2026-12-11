using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Passenger.Editor;
using Passenger.Text;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Languages;
using WayfarerWanderer.App.Shell.Explorer;

namespace WayfarerWanderer.Tests;

public sealed class PassengerTailTests
{
    [Fact]
    public async Task GraphQLFilesColourFieldsAndReadConfigAsYaml()
    {
        Assert.Same(Language.Yaml, Language.ForPath("project/.graphqlrc"));
        foreach (string path in new[] { "query.gql", "query.graphql", "schema.graphqls" })
        {
            Assert.Same(Language.GraphQL, Language.ForPath(path));
        }
        Assert.Equal("GraphQL", FileIconSet.ForFile(".graphqlrc").Shape);
        Assert.Equal("GraphQL", FileIconSet.ForFile("graphql.config.js").Shape);
        Assert.Equal(new FileIconLook("GraphQL", "Red"), FileIconSet.ForFile("schema.graphqls"));
        const string query = "query Viewer { viewer { name } }";
        TextDocument document = new(query);
        using var highlighter = Assert.IsType<TextMateHighlighter>(Highlighters.ForPath("query.gql", document));
        await SyntaxColourTests.WaitForColours(highlighter, document.Snapshot);
        int start = query.IndexOf("name", StringComparison.Ordinal);
        Assert.Contains(highlighter.GetSpans(document.Snapshot, 0, query.Length),
            span => span.Kind == TokenKind.Field && span.Start <= start && span.End >= start + 4);
    }

    [AvaloniaFact]
    public void KeyHintsFollowTheRoomLeftForThePlaceholder()
    {
        TextBox filter = SearchBox.Finding("Filter files");
        TextBox search = SearchBox.Searching("Search changes");
        ToolTip.SetTip(search, "Search file contents");
        StackPanel panel = new() { Width = 400, Children = { filter, search } };
        Window window = new() { Content = panel, Width = 500, Height = 200 };
        window.Show();
        try
        {
            Settle(window);
            string? full = filter.PlaceholderText;
            string? named = search.PlaceholderText;
            Assert.Contains("to filter", full);
            Assert.Contains("Search changes (", named);
            panel.Width = 98;
            Settle(window);
            Assert.Equal("Filter", filter.PlaceholderText);
            Assert.Equal(full, ToolTip.GetTip(filter));
            Assert.Equal("Search changes", search.PlaceholderText);
            Assert.Equal($"{named}\n\nSearch file contents", ToolTip.GetTip(search));
            panel.Width = 400;
            Settle(window);
            Assert.Equal(full, filter.PlaceholderText);
            Assert.Null(ToolTip.GetTip(filter));
            Assert.Equal("Search file contents", ToolTip.GetTip(search));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void EvaluateKeepsTheWatchShortcutInItsTipWhenNarrow()
    {
        DebugToolWindow debug = new() { Width = 480 };
        Window window = new() { Content = debug, Width = 1200, Height = 400 };
        window.Show();
        try
        {
            Settle(window);
            Assert.Equal("Evaluate expression (Enter)", debug.EvaluateBox.PlaceholderText);
            Assert.Contains("Ctrl+Shift+Enter", Assert.IsType<string>(ToolTip.GetTip(debug.EvaluateBox)));
            debug.Width = 1180;
            Settle(window);
            Assert.Contains("Ctrl+Shift+Enter", debug.EvaluateBox.PlaceholderText);
            Assert.Null(ToolTip.GetTip(debug.EvaluateBox));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void CutLabelTipFollowsNewWordsAndGoesWhenTheyFit()
    {
        TextBlock label = new() { Text = "First long label", Width = 50, TextTrimming = TextTrimming.CharacterEllipsis };
        Window window = new() { Content = label, Width = 300, Height = 100 };
        window.Show();
        try
        {
            Settle(window);
            window.MouseMove(label.TranslatePoint(new Point(5, 5), window)!.Value);
            Assert.Equal(label.Text, ToolTip.GetTip(label));
            label.Text = "Second long label";
            Assert.Equal(label.Text, ToolTip.GetTip(label));
            label.Text = "Fit";
            Assert.Null(ToolTip.GetTip(label));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void OpenWidgetTipFollowsItsLabelAndDescription()
    {
        TextBlock label = new() { Text = "First long label", Width = 50, TextTrimming = TextTrimming.CharacterEllipsis };
        Border host = new() { Child = label };
        TrimmedTip.Set(host, "First description");
        Window window = new() { Content = host, Width = 300, Height = 100 };
        window.Show();
        try
        {
            Settle(window);
            ToolTip.SetIsOpen(host, true);
            Assert.Equal("First long label\n\nFirst description", ToolTip.GetTip(host));
            label.Text = "Second long label";
            TrimmedTip.Set(host, "Second description");
            Assert.Equal("Second long label\n\nSecond description", ToolTip.GetTip(host));
            ToolTip.SetIsOpen(host, false);
            Assert.Equal("Second description", ToolTip.GetTip(host));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void ToolbarWidgetsShareTheirLimits()
    {
        EditorWindow window = EditorApplication.CreateWindow(new TextDocument("class Main {}"));
        window.Show();
        try
        {
            foreach (Button widget in new[] { window.ProjectWidget, window.VcsWidget, window.RunConfigWidget })
            {
                Assert.Equal(104, ShrinkingRow.GetLeast(widget));
                TextBlock label = Assert.Single(widget.GetVisualDescendants().OfType<TextBlock>(), block => block.MaxWidth == 260);
                label.Text = new string('W', 60);
            }
            ToolbarRow row = Assert.IsType<ToolbarRow>(window.ProjectWidget.FindAncestorOfType<ToolbarRow>());
            Assert.Single(row.GetVisualDescendants().OfType<MainMenuPlace>()).ShowsBar = false;
            window.UpdateLayout();
            Size whole = new(double.PositiveInfinity, 48);
            row.Measure(whole);
            double width = row.DesiredSize.Width;
            Layout(width);
            double project = window.ProjectWidget.Bounds.Width;
            double branch = window.VcsWidget.Bounds.Width;
            double run = window.RunConfigWidget.Bounds.Width;

            Layout(width - 50);
            Assert.InRange(window.VcsWidget.Bounds.Width, 105, branch - 1);
            Assert.Equal(project, window.ProjectWidget.Bounds.Width);
            Assert.Equal(run, window.RunConfigWidget.Bounds.Width);
            Layout(width - (branch - 104) - 50);
            Assert.Equal(104, window.VcsWidget.Bounds.Width);
            Assert.InRange(window.ProjectWidget.Bounds.Width, 105, project - 1);
            Assert.Equal(run, window.RunConfigWidget.Bounds.Width);
            Layout(width - (branch - 104) - (project - 104) - (run - 120));
            Assert.Equal(104, window.VcsWidget.Bounds.Width);
            Assert.Equal(104, window.ProjectWidget.Bounds.Width);
            Assert.InRange(window.RunConfigWidget.Bounds.Width, 104, run - 1);

            void Layout(double room)
            {
                row.Measure(new Size(room, 48));
                row.Arrange(new Rect(0, 0, room, 48));
            }
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void CardStepsThroughLongMessageFixesLinksAndFooterInBothDirections()
    {
        TextDocument document = new("class Main {}");
        EditorWindow window = EditorApplication.CreateWindow(document);
        window.Show();
        try
        {
            Settle(window);
            QuickDocCard card = new(window.Editor);
            QuickDoc doc = QuickDocParser.Parse("See [docs](https://example.com/docs).", "java")
                with { SourceLabel = "Source", SourceTarget = "https://example.com/source" };
            Marker problem = new(new TextRange(0, 5), MarkerKind.Error, "one\ntwo\nthree\nfour\nfive\nsix");
            card.Show(doc, new Point(50, 80), 50, sticky: true, canGoToDeclaration: true, problems: [problem]);
            QuickFix fix = new("Fix", "quickfix", true, "Main.java", document.Snapshot, []);
            card.ShowFixes([fix, fix with { Title = "Other" }], "Alt+Enter");
            bool more = false;
            card.MoreFixesRequested += _ => more = true;
            Settle(window);
            Button source = card.Frame.GetVisualDescendants().OfType<Button>().Single(b => b.Content is "Source");
            Assert.True(source.Focus(NavigationMethod.Pointer));
            Tab(RawInputModifiers.Shift);
            Assert.Equal(new Uri("https://example.com/docs"), card.SteppedLinkTarget);
            Assert.True(source.Focus(NavigationMethod.Pointer));
            Tab();
            Assert.Equal("Go to Declaration", ToolTip.GetTip(Focused()));
            Tab();
            Tab();
            Assert.Equal("Show Whole Message", Focused().Content);
            Enter();
            Settle(window);
            Assert.Equal("Show First Lines", Focused().Content);
            Tab();
            Assert.Equal("Fix", AutomationProperties.GetName(Focused()));
            Tab();
            Assert.Equal("More actions…", AutomationProperties.GetName(Focused()));
            Enter();
            Assert.True(more);
            Tab();
            Assert.Equal(new Uri("https://example.com/docs"), card.SteppedLinkTarget);
            Tab();
            Assert.Equal("Source", Focused().Content);
            Tab();
            Assert.Equal("Go to Declaration", ToolTip.GetTip(Focused()));
            Tab();
            Assert.Equal("Copy Documentation", ToolTip.GetTip(Focused()));
            Tab();
            Assert.Equal("Show First Lines", Focused().Content);
            Tab(RawInputModifiers.Shift);
            Assert.Equal("Copy Documentation", ToolTip.GetTip(Focused()));
            card.Close();

            Button Focused() => Assert.IsAssignableFrom<Button>(window.FocusManager?.GetFocusedElement());
            void Tab(RawInputModifiers modifiers = RawInputModifiers.None) => window.KeyPress(Key.Tab, modifiers, PhysicalKey.Tab, null);
            void Enter() => window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        }
        finally
        {
            window.Close();
        }
    }

    private static void Settle(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }
}
