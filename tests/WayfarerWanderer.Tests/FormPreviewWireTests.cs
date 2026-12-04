using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Passenger.Core;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>The form previewer's wire as the app speaks it: the golden request under <c>jvm/form-previewer/protocol</c>,
/// which the previewer's own tests prove it reads, written by <see cref="FormPreviewRequest"/>; and the real staged
/// previewer (<c>form-previewer/form-previewer.jar</c>) drawing it, headless with no display, its answers read by
/// Passenger's <see cref="PreviewWire.Reply"/> with nothing lost.</summary>
public sealed class FormPreviewWireTests
{
    [Fact]
    public void TheRequestIsWrittenAsThePreviewerReadsIt()
    {
        AssertSameJson(Example("request.json"), JsonSerializer.Serialize(GoldenRequest(), PeerJson.Of<FormPreviewRequest>()));
    }

    [Fact]
    public async Task TheStagedPreviewerDrawsTheL11FormWithItsBoxes()
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        await using Previewer previewer = Previewer.Start();

        (string line, PreviewReply reply) = await previewer.DrawAsync(GoldenRequest(), cancel);
        Assert.True(reply.Kind == PreviewKinds.Frame, line[..Math.Min(line.Length, 400)]);
        Assert.Equal(7, reply.Sequence);
        Assert.Equal(1.5, reply.Scale);
        // The panel at its <xy> size, then the text field and the button across it, each at its element's name.
        IReadOnlyList<PreviewBox> boxes = reply.Elements!;
        Assert.Equal(3, boxes.Count);
        Assert.Equal(new PreviewBox(3, 4, 0, 0, 500, 400), boxes[0]);
        Assert.Equal((11, 8, 0, 500.0), (boxes[1].Line, boxes[1].Column, boxes[1].X, boxes[1].Width));
        Assert.Equal((19, 8, 0, 500.0), (boxes[2].Line, boxes[2].Column, boxes[2].X, boxes[2].Width));
        Assert.True(boxes[2].Y > boxes[1].Y + boxes[1].Height);
        Assert.Null(reply.Notes);

        // The PNG is the design at the scale: 500 × 400 at 1.5.
        byte[] png = reply.Png!;
        Assert.Equal("IHDR"u8.ToArray(), png[12..16]);
        Assert.Equal(750, BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16)));
        Assert.Equal(600, BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20)));

        AssertSameJson(line, JsonSerializer.Serialize(reply, PreviewWire.Reply));
    }

    [Fact]
    public async Task TheStagedPreviewerSaysWhereTheXmlBreaksAndNotesAnUnbuiltComponent()
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        await using Previewer previewer = Previewer.Start();

        FormPreviewRequest broken = GoldenRequest() with
        {
            Sequence = 8,
            Xaml = GoldenRequest().Xaml.Replace("    </children>\n", "    </childs>\n", StringComparison.Ordinal),
        };
        (string errorLine, PreviewReply error) = await previewer.DrawAsync(broken, cancel);
        Assert.True(error.Kind == PreviewKinds.Error, errorLine);
        Assert.Equal((27, 7), (error.Line, error.Column));
        Assert.Contains("children", error.Message, StringComparison.Ordinal);
        AssertSameJson(errorLine, JsonSerializer.Serialize(error, PreviewWire.Reply));

        FormPreviewRequest unbuilt = GoldenRequest() with
        {
            Sequence = 9,
            Scale = 1,
            Width = 320,
            Height = 120,
            Xaml = GoldenRequest().Xaml.Replace("class=\"javax.swing.JButton\"", "class=\"lab.RoundButton\"", StringComparison.Ordinal),
        };
        (string frameLine, PreviewReply frame) = await previewer.DrawAsync(unbuilt, cancel);
        Assert.True(frame.Kind == PreviewKinds.Frame, frameLine[..Math.Min(frameLine.Length, 400)]);
        Assert.Equal(new PreviewBox(3, 4, 0, 0, 320, 120), frame.Elements![0]);
        Assert.Equal(19, frame.Elements[2].Line);
        PreviewNote note = Assert.Single(frame.Notes!);
        Assert.StartsWith("lab.RoundButton is not on the module's classpath", note.Message, StringComparison.Ordinal);
        Assert.Equal(19, note.Line);
    }

    [Fact]
    public void ItsCommandIsHeadlessOnTheModulesClasspath()
    {
        Assert.Equal("wayfarer.preview.FormPreviewMain", FormPreviewer.MainClass);
        string? jar = FormPreviewer.Locate();
        Assert.SkipWhen(jar is null, "The form previewer is not staged (build with the JVM host).");
        string lib = Path.Combine(Path.GetDirectoryName(jar)!, "lib");
        Assert.True(File.Exists(Path.Combine(lib, "java-gui-forms-compiler-263.8311.190.jar")),
            "the previewer's JetBrains jars are not beside it");
        Assert.True(File.Exists(Path.Combine(lib, "form-compiler.jar")),
            "the shared form-compiler jar is not beside the previewer");

        string root = Directory.CreateTempSubdirectory("wayfarer-form-preview-cmd-").FullName;
        try
        {
            string jdk17 = Directory.CreateDirectory(Path.Combine(root, "jdk17")).FullName;
            File.WriteAllText(Path.Combine(jdk17, "release"), "JAVA_VERSION=\"17.0.10\"\n");
            string jdk8 = Directory.CreateDirectory(Path.Combine(root, "jdk8")).FullName;
            File.WriteAllText(Path.Combine(jdk8, "release"), "JAVA_VERSION=\"1.8.0_402\"\n");
            string outDir = Directory.CreateDirectory(Path.Combine(root, "out")).FullName;

            JvmToolchain modern = new(jdk17, 17, null);
            JvmModule module = new("app", "app", root, [], new JvmClasspath([], [], [outDir]), modern, modern, modern, ["classes"], []);
            (ProcessStartInfo? start, string? whyNot) = FormPreviewer.Command(module, jar!);
            Assert.Null(whyNot);
            Assert.NotNull(start);
            Assert.StartsWith(jdk17, start!.FileName, StringComparison.Ordinal);
            Assert.Equal("-Djava.awt.headless=true", start.ArgumentList[0]);
            Assert.Equal("-cp", start.ArgumentList[1]);
            Assert.Contains(jar!, start.ArgumentList[2], StringComparison.Ordinal);
            Assert.Contains(outDir, start.ArgumentList[2], StringComparison.Ordinal);
            Assert.Equal(FormPreviewer.MainClass, start.ArgumentList[3]);

            JvmToolchain old = new(jdk8, 8, null);
            JvmModule legacy = module with { RuntimeToolchain = old, CompileToolchain = old, ImportToolchain = old };
            (ProcessStartInfo? rejected, string? reason) = FormPreviewer.Command(legacy, jar!);
            Assert.Null(rejected);
            Assert.Contains("JDK 17", reason, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static FormPreviewRequest GoldenRequest() => new()
    {
        Sequence = 7,
        Path = "/work/forms/src/Main.form",
        Xaml = File.ReadAllText(Repo.At("jvm", "form-previewer", "src", "test", "fixtures", "Main.form")),
        Scale = 1.5,
        ResourceRoots = ["/work/forms/src"],
    };

    private static void AssertSameJson(string expected, string actual) =>
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(expected), JsonNode.Parse(actual)), $"expected {expected}\nactual   {actual}");

    private static string Example(string file) =>
        File.ReadAllText(Repo.At("jvm", "form-previewer", "protocol", file)).Trim();

    /// <summary>The staged previewer in a process of its own, on a JDK of this machine, with no display.</summary>
    private sealed class Previewer : IAsyncDisposable
    {
        private readonly Process process;

        private Previewer(Process process) => this.process = process;

        public static Previewer Start()
        {
            string? jar = FormPreviewer.Locate();
            Assert.SkipWhen(jar is null, "The form previewer is not staged (build with the JVM host).");
            Jdk? jdk = JdkRegistry.Current.All().Where(candidate => candidate.Feature >= 17).OrderBy(candidate => candidate.Feature).FirstOrDefault();
            Assert.SkipWhen(jdk is null, "No JDK 17 or later here to draw with.");
            ProcessStartInfo start = new(Path.Combine(jdk!.Home, "bin", OperatingSystem.IsWindows() ? "java.exe" : "java"))
            {
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardInputEncoding = new UTF8Encoding(false),
                StandardOutputEncoding = Encoding.UTF8,
                UseShellExecute = false,
            };
            foreach (string argument in new[] { "-Djava.awt.headless=true", "-cp", jar!, FormPreviewer.MainClass })
            {
                start.ArgumentList.Add(argument);
            }
            start.Environment.Remove("DISPLAY");
            start.Environment.Remove("WAYLAND_DISPLAY");
            Process process = Process.Start(start)!;
            process.ErrorDataReceived += (_, _) => { };
            process.BeginErrorReadLine();
            return new Previewer(process);
        }

        /// <summary>One request written, its answer read: the line as it came, and as Passenger reads it.</summary>
        public async Task<(string Line, PreviewReply Reply)> DrawAsync(FormPreviewRequest request, CancellationToken cancel)
        {
            await process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(request, PeerJson.Of<FormPreviewRequest>()).AsMemory(), cancel);
            await process.StandardInput.FlushAsync(cancel);
            using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            timeout.CancelAfter(TimeSpan.FromSeconds(60));
            string? line = await process.StandardOutput.ReadLineAsync(timeout.Token);
            Assert.NotNull(line);
            return (line, JsonSerializer.Deserialize(line, PreviewWire.Reply)!);
        }

        public async ValueTask DisposeAsync()
        {
            process.StandardInput.Close();
            using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(20));
            try
            {
                await process.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                process.Kill(entireProcessTree: true);
            }
            process.Dispose();
        }
    }
}
