using System.Diagnostics;
using System.Text.Json;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>Shared language-server completion helpers used by language acceptance tests.</summary>
public sealed class JvmMeasurementTests
{
    internal static async Task<object> CompleteAsync(JvmLanguageClient client, string language, string path,
        int line, int column, string expected, CancellationToken cancel)
    {
        string uri = new Uri(path).AbsoluteUri;
        await client.NotifyAsync("textDocument/didOpen",
            new { textDocument = new { uri, languageId = language, version = 1, text = await File.ReadAllTextAsync(path, cancel) } }, cancel);
        var request = new { textDocument = new { uri }, position = new { line, character = column } };
        var clock = Stopwatch.StartNew();
        int attempts = 0;
        while (true)
        {
            attempts++;
            if (Labels(await client.RequestAsync("textDocument/completion", request, cancel)).Any(l => l.StartsWith(expected, StringComparison.Ordinal)))
                break;
            if (clock.Elapsed > TimeSpan.FromMinutes(5)) throw new TimeoutException($"{language} never completed '{expected}' in {path}.");
            await Wait.ForAsync(TimeSpan.FromMilliseconds(500), "between asks of the language server", cancel);
        }
        TimeSpan first = clock.Elapsed;
        List<long> warm = [];
        for (int i = 0; i < 5; i++)
        {
            clock.Restart();
            await client.RequestAsync("textDocument/completion", request, cancel);
            warm.Add((long)clock.Elapsed.TotalMilliseconds);
        }
        warm.Sort();
        return new { firstUsefulMs = (long)first.TotalMilliseconds, attempts, warmMedianMs = warm[warm.Count / 2], warmMs = warm };
    }

    internal static IEnumerable<string> Labels(JsonElement result)
    {
        JsonElement items = result.ValueKind == JsonValueKind.Object ? result.GetProperty("items") : result;
        return items.ValueKind == JsonValueKind.Array
            ? items.EnumerateArray().Select(item => item.GetProperty("label").GetString() ?? "")
            : [];
    }
}
