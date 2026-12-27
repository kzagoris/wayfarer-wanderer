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
        Assert.Equal(new PreviewBox(3, 4, 0, 0, 320, 120), frame.Elements![0] with { Rows = null, Columns = null });
        // The GridLayoutManager panel's cells: two rows and one column, as its layout placed them.
        Assert.Equal(2, frame.Elements[0].Rows!.Count);
        Assert.Equal(new PreviewBand(0, 320), Assert.Single(frame.Elements[0].Columns!));
        Assert.Null(frame.Elements[2].Rows);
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

        string root = TestFolders.Create("wayfarer-form-preview-cmd-");
        try
        {
            string jdk17 = Directory.CreateDirectory(Path.Combine(root, "jdk17")).FullName;
            File.WriteAllText(Path.Combine(jdk17, "release"), "JAVA_VERSION=\"17.0.10\"\n");
            FakeJava(jdk17);
            string jdk8 = Directory.CreateDirectory(Path.Combine(root, "jdk8")).FullName;
            File.WriteAllText(Path.Combine(jdk8, "release"), "JAVA_VERSION=\"1.8.0_402\"\n");
            FakeJava(jdk8);
            string outDir = Directory.CreateDirectory(Path.Combine(root, "out")).FullName;

            JvmToolchain modern = new(jdk17, 17, null);
            JvmModule module = new("app", "app", root, modern, modern, modern, ["classes"], []) { Key = TestKeys.Module("app"), SourceSets = [HandModels.MainSet("app", runtime: [outDir], output: outDir)] };
            (ProcessStartInfo? start, string? whyNot) = FormPreviewer.Command(module, jar!);
            Assert.Null(whyNot);
            Assert.NotNull(start);
            Assert.StartsWith(jdk17, start!.FileName, StringComparison.Ordinal);
            // The helpers' own temporary folder first (HelperFolders), then the previewer's options.
            List<string> arguments = [.. start.ArgumentList.Skip(HelperFolders.JvmOptions().Count)];
            Assert.Equal(HelperFolders.JvmOptions(), start.ArgumentList.Take(HelperFolders.JvmOptions().Count));
            Assert.Equal("-Djava.awt.headless=true", arguments[0]);
            Assert.Equal("-cp", arguments[1]);
            Assert.Contains(jar!, arguments[2], StringComparison.Ordinal);
            Assert.Contains(outDir, arguments[2], StringComparison.Ordinal);
            Assert.Equal(FormPreviewer.MainClass, arguments[3]);

            JvmToolchain old = new(jdk8, 8, null);
            JvmModule legacy = module with { RuntimeToolchain = old, CompileToolchain = old, ImportToolchain = old };
            (ProcessStartInfo? rejected, string? reason) = FormPreviewer.Command(legacy, jar!);
            Assert.Null(rejected);
            Assert.Contains("JDK 17", reason, StringComparison.Ordinal);
        }
        finally
        {
            TestFolders.Delete(root);
        }
    }

    private static void FakeJava(string home)
    {
        string bin = Directory.CreateDirectory(Path.Combine(home, "bin")).FullName;
        File.WriteAllText(Path.Combine(bin, OperatingSystem.IsWindows() ? "java.exe" : "java"), "");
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
            Jdk? jdk = JdkEnvironment.Current.Registry.All().Where(candidate => candidate.Feature >= 17).OrderBy(candidate => candidate.Feature).FirstOrDefault();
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
