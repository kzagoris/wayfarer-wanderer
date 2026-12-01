using System.Buffers.Binary;
using System.Text.Json;
using System.Text.Json.Nodes;
using Passenger.Core;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>The FXML previewer's wire as the app reads it: the golden lines under <c>jvm/fxml-previewer/protocol</c>,
/// which the previewer's own tests prove it writes (replies) and reads (the request), read by Passenger's
/// <see cref="PreviewWire.Reply"/> with nothing lost.</summary>
public sealed class FxmlPreviewWireTests
{
    [Fact]
    public void AFrameReadsWithItsPngBoxesAndNotes()
    {
        string line = Example("reply-frame.json");
        PreviewReply reply = JsonSerializer.Deserialize(line, PreviewWire.Reply)!;

        Assert.Equal(PreviewKinds.Frame, reply.Kind);
        Assert.Equal(7, reply.Sequence);
        Assert.Equal(1.5, reply.Scale);
        Assert.Equal([new PreviewBox(12, 2, 0, 0, 320, 180.5), new PreviewBox(18, 10, 16, 16, 148.25, 25)], reply.Elements!);
        Assert.Equal([new PreviewNote("Scripts are not run in the preview.", 3)], reply.Notes!);
        Assert.Null(reply.Message);
        Assert.Null(reply.Line);
        Assert.Null(reply.Column);

        byte[] png = reply.Png!;
        Assert.Equal([0x89, (byte)'P', (byte)'N', (byte)'G', (byte)'\r', (byte)'\n', 0x1a, (byte)'\n'], png[..8]);
        Assert.Equal("IHDR"u8.ToArray(), png[12..16]);
        Assert.Equal(2, BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16)));
        Assert.Equal(1, BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20)));

        AssertSameJson(line, JsonSerializer.Serialize(reply, PreviewWire.Reply));
    }

    [Fact]
    public void AnErrorAndNothingReadWithTheirMessages()
    {
        string errorLine = Example("reply-error.json");
        PreviewReply error = JsonSerializer.Deserialize(errorLine, PreviewWire.Reply)!;
        Assert.Equal(PreviewKinds.Error, error.Kind);
        Assert.Equal(8, error.Sequence);
        Assert.Equal("The element type \"VBox\" must be terminated by the matching end-tag \"</VBox>\".", error.Message);
        Assert.Equal(4, error.Line);
        Assert.Equal(3, error.Column);
        Assert.Null(error.Png);
        Assert.Null(error.Elements);
        AssertSameJson(errorLine, JsonSerializer.Serialize(error, PreviewWire.Reply));

        string nothingLine = Example("reply-nothing.json");
        PreviewReply nothing = JsonSerializer.Deserialize(nothingLine, PreviewWire.Reply)!;
        Assert.Equal(PreviewKinds.Nothing, nothing.Kind);
        Assert.Equal(2, nothing.Scale);
        Assert.Equal(PreviewWire.TooLarge(9000, 10, 2), nothing.Message);
        AssertSameJson(nothingLine, JsonSerializer.Serialize(nothing, PreviewWire.Reply));
    }

    [Fact]
    public void TheRequestIsWrittenAsThePreviewerReadsIt()
    {
        FxmlPreviewRequest request = new()
        {
            Sequence = 7,
            Path = "/work/app/src/main/resources/app/main-view.fxml",
            Xaml = "<VBox xmlns:fx=\"http://javafx.com/fxml\">\n  <Label text=\"Wayfarer — preview\"/>\n</VBox>\n",
            Scale = 1.5,
            ResourceRoots = ["/work/app/target/classes", "/work/app/src/main/resources"],
        };
        AssertSameJson(Example("request.json"), JsonSerializer.Serialize(request, PeerJson.Of<FxmlPreviewRequest>()));
    }

    private static void AssertSameJson(string expected, string actual) =>
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(expected), JsonNode.Parse(actual)), $"expected {expected}\nactual   {actual}");

    private static string Example(string file) =>
        File.ReadAllText(Repo.At("jvm", "fxml-previewer", "protocol", file)).Trim();
}
