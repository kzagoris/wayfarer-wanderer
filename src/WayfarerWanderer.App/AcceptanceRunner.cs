using System.Diagnostics;
using System.Text.Json;
using Avalonia;
using Avalonia.Headless;
using Passenger.Text;

namespace WayfarerWanderer.App;

public static class AcceptanceRunner
{
    public static int Run(AcceptanceOptions options)
    {
        long started = Stopwatch.GetTimestamp();
        try
        {
            Directory.CreateDirectory(options.Results);
            using JsonDocument source = JsonDocument.Parse(File.ReadAllText(options.CaseFile));
            string name = source.RootElement.TryGetProperty("name", out JsonElement named)
                ? named.GetString() ?? "unnamed"
                : "unnamed";
            string[] selectors = source.RootElement.TryGetProperty("selectors", out JsonElement sel) && sel.ValueKind == JsonValueKind.Array
                ? [.. sel.EnumerateArray().Select(e => e.GetString()).Where(s => !string.IsNullOrEmpty(s)).Cast<string>()]
                : [];

            Program.BuildAvaloniaApp()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();

            TextDocument document = new("class Main {\n    int count;\n}");
            EditorWindow window = EditorApplication.CreateWindow(document);
            window.Show();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
            bool actionRan = window.Actions.TryExecute(EditorActions.ToggleBreakpoint);
            bool trustGated = true;
            if (selectors.Length == 0 || selectors.Contains("import") || selectors.Contains("recovery"))
            {
                string sample = Path.Combine(options.Results, "smoke-workspace");
                Directory.CreateDirectory(sample);
                File.WriteAllText(Path.Combine(sample, "pom.xml"), "<project />\n");
                window.OpenWorkspaceAsync(sample).GetAwaiter().GetResult();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
                trustGated = window.TrustBanner.IsVisible && window.Session?.IsTrusted == false;
            }
            Avalonia.Media.Imaging.WriteableBitmap? frame = window.CaptureRenderedFrame();
            if (frame is null)
            {
                throw new InvalidOperationException("The acceptance window rendered no frame.");
            }
            string image = Path.Combine(options.Results, "editor.png");
            using (frame)
            {
                frame.Save(image, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
            }
            window.Close();

            string json = JsonSerializer.Serialize(new
            {
                name,
                selectors,
                exited = 0,
                actionRan,
                trustGated,
                breakpoint = window.Breakpoints.IsMarked(0),
                image,
                elapsedMilliseconds = Stopwatch.GetElapsedTime(started).TotalMilliseconds,
                os = System.Runtime.InteropServices.RuntimeInformation.OSDescription,
                architecture = System.Runtime.InteropServices.RuntimeInformation.OSArchitecture.ToString(),
                peakWorkingSet = Process.GetCurrentProcess().PeakWorkingSet64
            }, new JsonSerializerOptions { WriteIndented = true }) + "\n";
            File.WriteAllText(Path.Combine(options.Results, "observations.json"), json);
            return actionRan && trustGated ? 0 : 1;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or FormatException)
        {
            Console.Error.WriteLine($"acceptance: {error.Message}");
            return 2;
        }
    }
}
