using System.Text;
using Avalonia.Media;
using Passenger.Core;
using Passenger.Editor;
using Passenger.Text;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Containers;
using WayfarerWanderer.App.Shell.Editors;
using WayfarerWanderer.App.Shell.Http;
using WayfarerWanderer.App.Shell.ToolWindows;
using WayfarerWanderer.App.Shell.Workspace;

namespace WayfarerWanderer.Tests;

/// <summary>Focused regressions for the Passenger 1.0.0 HTTP Client, Containers, Editor, Diff, Links, and CommandHistory fixes ported in Pack 2B.</summary>
public sealed class Passenger100EditorAndHttpTests : IDisposable
{
    private readonly string root = PathNames.Canonical(TestFolders.Create("wayfarer-p100-edhttp-"));

    public void Dispose()
    {
        try
        {
            TestFolders.Delete(root);
        }
        catch (IOException)
        {
            // A handle still releasing.
        }
    }

    private string Write(string name, string text)
    {
        string path = Path.Combine(root, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    [Fact]
    public async Task HttpSenderSendsRawBinaryFileBytesUntouched()
    {
        byte[] payload = [0xFF, 0xFE, 0xEF, 0xBB, 0xBF, .. Enumerable.Range(0, 256).Select(i => (byte)i)];
        string bodyPath = Path.Combine(root, "body.bin");
        File.WriteAllBytes(bodyPath, payload);
        await using LoopbackHttp server = new(_ => LoopbackHttp.Answer("ok"));
        string httpPath = Write("upload.http", $"POST {server.Url}/upload\nContent-Type: application/octet-stream\n\n< ./body.bin\n");
        HttpFile file = HttpFile.Parse(httpPath, File.ReadAllText(httpPath));
        (HttpCall? call, string? why) = HttpCall.Prepare(file.Requests[0], new Dictionary<string, HttpVariable>(), root, FileRequests.None);
        Assert.Null(why);
        Assert.NotNull(call);

        HttpAnswer answer = await HttpSender.SendAsync(call, (_, _) => false, CancellationToken.None);
        Assert.Null(answer.Error);
        Assert.Equal(200, answer.Status);
        LoopbackRequest received = Assert.Single(server.Requests);
        Assert.Equal(payload, received.Body);
    }

    [Fact]
    public void HttpVariablesWhyUnreadRefusesOnlyWhenExternalValuesNeeded()
    {
        string httpPath = Write("api.http", "@own = ok\n### NeedsEnv\nGET {{base}}/items\n\n### OwnOnly\nGET http://example.invalid/{{own}}\n");
        Write("http-client.env.json", """{ "dev": { "base": "http://public.invalid" } }""");
        Write("http-client.env.json.user", """{ "dev": { "base": """);
        HttpFile file = HttpFile.Parse(httpPath, File.ReadAllText(httpPath));

        string? needsEnv = HttpVariables.WhyUnread(file, root, FileRequests.None, [file.Requests[0].Url]);
        Assert.NotNull(needsEnv);
        Assert.Contains("http-client.env.json.user", needsEnv, StringComparison.Ordinal);

        string? ownOnly = HttpVariables.WhyUnread(file, root, FileRequests.None, [file.Requests[1].Url]);
        Assert.Null(ownOnly);
    }

    [Fact]
    public void ContainerSecretsDotEnvParsingMatchesComposeAndCapturesReadings()
    {
        (string Written, string Read)[] cases =
        [
            ("\"a\\qb\"", "a\\qb"),
            ("\"a\\\\qb\"", "a\\qb"),
            ("\"a\\nb\\tc\\vd\"", "a\nb\tc\vd"),
            ("\"a\\$b\"", "a$b"),
            ("\"a\\x41\"", "a\\x41"),
            ("'a\\nb'", "a\\nb"),
            ("'a\\'b'", "a'b"),
            ("\"l1\n\nl3\" # kept", "l1\n\nl3"),
            ("'l1\r\nl2'", "l1\r\nl2"),
            ("\"a\nNAME=2\nb\"", "a\nNAME=2\nb"),
            ("a\\nb", "a\\nb"),
            ("a#b", "a#b"),
        ];
        foreach ((string written, string read) in cases)
        {
            Assert.Equal([read, "last"], ContainerSecrets.DotEnvValues($"NAME={written}\nLAST=last\n").Select(v => v.Value));
        }

        string[] readings = [.. ContainerSecrets.DotEnvReadings("API_SECRET=\"begin\\qone\n  second line\n\"\n").Select(r => r.Value)];
        Assert.All(["begin\\qone\n  second line\n", "begin\\qone", "beginqone", "second line"], known => Assert.Contains(known, readings));
    }

    [Fact]
    public void ContainerCommandsLimitOfIsInfiniteForPullAndScale()
    {
        Assert.Equal(Timeout.InfiniteTimeSpan, ContainerCommands.LimitOf("pull"));
        Assert.Equal(Timeout.InfiniteTimeSpan, ContainerCommands.LimitOf("scale"));
        Assert.Equal(TimeSpan.FromMinutes(5), ContainerCommands.LimitOf("start"));
        Assert.Equal(TimeSpan.FromMinutes(5), ContainerCommands.LimitOf("stop"));
    }

    [Fact]
    public void SeenThroughOfProducesMostTransparentEquivalentAndPreservesSpecialCases()
    {
        Color ground = Color.FromRgb(0x1E, 0x1E, 0x1E);
        Color shown = Color.FromRgb(0x50, 0x50, 0x50);
        Color result = SeenThrough.Of(shown, ground);
        Assert.True(result.A < byte.MaxValue);
        Assert.InRange(Blend(result.R, ground.R, result.A), shown.R - 1, shown.R + 1);
        Assert.InRange(Blend(result.G, ground.G, result.A), shown.G - 1, shown.G + 1);
        Assert.InRange(Blend(result.B, ground.B, result.A), shown.B - 1, shown.B + 1);

        Color translucent = Color.FromArgb(128, 0x40, 0x40, 0x40);
        Assert.Equal(translucent, SeenThrough.Of(translucent, ground));
        Assert.Equal(ground, SeenThrough.Of(ground, ground));

        static int Blend(byte fg, byte bg, byte alpha) => (int)Math.Round(((fg * alpha) + (bg * (255 - alpha))) / 255.0);
    }

    [Fact]
    public void PastedBlockTreatsNonBreakingSpaceLinesAsBlank()
    {
        TextDocument doc = new("class A {\n\u00A0\u00A0\n}");
        TextSnapshot before = doc.Snapshot;
        TextEdit put = new(12, 0, "  if (x) {\n\u00A0\u00A0\n    y();\n  }");
        doc.Edit([put], SelectionSet.Single(12), SelectionSet.Single(put.Start + put.Text.Length));
        List<TextEdit> moves = PastedBlock.Moves(
            before,
            [put],
            doc.Snapshot,
            wholeLines: false,
            new IndentOptions(4, UseTabs: false),
            LevelReading.Brackets,
            MarkupKind.None,
            strings: null);
        Assert.NotNull(moves);
    }

    [Fact]
    public void PopupFrameForCodeScalesOnlyUpwardWithCodeFontSize()
    {
        Assert.Equal(PopupFrame.Medium, PopupFrame.ForCode(PopupFrame.Medium, PopupFrame.OwnCodeSize));
        Assert.Equal(PopupFrame.Medium, PopupFrame.ForCode(PopupFrame.Medium, 10));
        Assert.Equal(PopupFrame.Medium * 2, PopupFrame.ForCode(PopupFrame.Medium, PopupFrame.OwnCodeSize * 2));
        Assert.Equal(PopupFrame.Medium - PopupFrame.CardInset.Left - PopupFrame.CardInset.Right, PopupFrame.CardWords);
    }

    [Fact]
    public async Task LinkedLinesParsesFragmentsAndEndings()
    {
        Assert.Equal(new LinkedLines(new TextPosition(239, 0), null), LinkedLines.OfFragment("#L240"));
        Assert.Equal(new LinkedLines(new TextPosition(239, 4), null), LinkedLines.OfFragment("#L240C5"));
        Assert.Equal(new LinkedLines(new TextPosition(239, 0), 262), LinkedLines.OfFragment("#L240-L263"));
        Assert.Equal(new LinkedLines(new TextPosition(239, 0), null), LinkedLines.OfFragment("#L240-L100"));
        Assert.Null(LinkedLines.OfFragment("#section-heading"));

        (string path, LinkedLines? lines) = LinkedLines.After("/src/Main.java:240-263");
        Assert.Equal("/src/Main.java", path);
        Assert.Equal(new LinkedLines(new TextPosition(239, 0), 262), lines);

        (string path2, LinkedLines? lines2) = LinkedLines.After("/src/Main.java#L10-L20");
        Assert.Equal("/src/Main.java", path2);
        Assert.Equal(new LinkedLines(new TextPosition(9, 0), 19), lines2);

        ConsoleLinks links = new();
        ProgramFileLink osc = Assert.IsType<ProgramFileLink>(links.LinkForOsc8($"file://{Path.Combine(root, "Main.java")}#L12-L18"));
        Assert.Equal(new LinkedLines(new TextPosition(11, 0), 17), osc.Lines);

        string sample = Write("Main.java", "class Main {}\n");
        ConsoleLinks terminalLinks = new() { FilePaths = true, FileExists = File.Exists, Folders = () => [root] };
        _ = terminalLinks.In($"See {sample}:3-7");
        await Wait.UntilAsync(() => !terminalLinks.Looking, "the terminal path lookup to settle");
        FoundLink found = Assert.Single(terminalLinks.In($"See {sample}:3-7"));
        FileLink fileLink = Assert.IsType<FileLink>(found.Target);
        Assert.Equal(new TextPosition(2, 0), fileLink.Position);
        Assert.Equal(6, fileLink.Last);

        _ = terminalLinks.In($"See {sample}#L4-L9");
        await Wait.UntilAsync(() => !terminalLinks.Looking, "the #L terminal path lookup to settle");
        FoundLink foundHash = Assert.Single(terminalLinks.In($"See {sample}#L4-L9"));
        FileLink hashLink = Assert.IsType<FileLink>(foundHash.Target);
        Assert.Equal(new TextPosition(3, 0), hashLink.Position);
        Assert.Equal(8, hashLink.Last);
    }

    [Fact]
    public async Task CommandHistoryTracksUnderWayAndRefusesOpenedModifiedClosedFile()
    {
        CommandHistory history = new();
        Assert.Null(history.UnderWay);
        string targetPath = Write("Target.java", "after");
        string otherPath = Write("Other.java", "other before");
        TextDocument otherDoc = new("other before");
        OpenDocument otherOpen = new(otherPath, otherDoc, new FileText("other before", Encoding.UTF8, HasBom: false));
        Task rested;
        using (CommandHistory.Recording rec = history.Record("Replace in Files"))
        {
            Assert.Equal("Replace in Files", history.UnderWay);
            rested = history.RestedAsync();
            Assert.False(rested.IsCompleted);
            rec.WroteClosed(targetPath, new FileText("before", Encoding.UTF8, HasBom: false), "after");
            rec.Watch(otherOpen);
            otherDoc.Edit([new TextEdit(0, otherDoc.Snapshot.Length, "other after")], SelectionSet.Single(0), SelectionSet.Single(11));
            rec.AfterApplying(otherOpen);
        }
        Assert.Null(history.UnderWay);
        await rested;

        TextDocument targetDoc = new("after");
        OpenDocument targetOpen = new(targetPath, targetDoc, new FileText("after", Encoding.UTF8, HasBom: false));
        targetDoc.Edit([new TextEdit(5, 0, " + unsaved typing")], SelectionSet.Single(5), SelectionSet.Single(22));
        Assert.True(targetOpen.IsModified);
        CommandHistory.Command cmd = Assert.IsType<CommandHistory.Command>(history.Reaching(otherOpen, redo: false));
        string? blocked = history.Blocked(cmd, redo: false, part => PathNames.Same(part.Path, targetPath) ? targetOpen : otherOpen);
        Assert.Equal("Target.java has edits not saved", blocked);
    }
}
