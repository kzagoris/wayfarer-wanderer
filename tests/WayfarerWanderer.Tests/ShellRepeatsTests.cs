using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Logging;
using WayfarerWanderer.App.Shell;

namespace WayfarerWanderer.Tests;

// Closing a window or cleaning up a test folder flushes the process-wide repeat counter.
[CollectionDefinition(DisableParallelization = true)]
public sealed class RenderLogCollection;

/// <summary>What the shell does over and over: the working ring turns again once put back in a window, and a render error
/// said at every tick is in the log once, then counted.</summary>
[Collection<RenderLogCollection>]
public sealed class ShellRepeatsTests
{
    [AvaloniaFact]
    public void AWorkingRingPutBackInItsWindowTurnsAgain()
    {
        WorkingRing ring = new() { Width = 16, Height = 16 };
        Window window = new() { Width = 100, Height = 100, Content = ring };
        window.Show();
        try
        {
            window.UpdateLayout();
            Assert.True(ring.Turning);

            // As a tool window's tab left and shown again takes its buttons' rings out and puts them back at their size.
            window.Content = null;
            window.UpdateLayout();
            Assert.False(ring.Turning);

            window.Content = ring;
            window.UpdateLayout();
            Assert.True(ring.Turning);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void ARenderErrorSaidAtEveryTickIsLoggedOnceThenCounted()
    {
        string mark = $"lost-{Guid.NewGuid():N}";
        Exception lost = Assert.ThrowsAny<Exception>(() => Lose(mark));
        IdeErrors.Flush();
        // The log outlives a run: what this one writes starts here.
        long start = File.Exists(IdeErrors.LogPath) ? new FileInfo(IdeErrors.LogPath).Length : 0;
        IdeErrors.Sink sink = new();
        for (int i = 0; i < 500; i++)
        {
            sink.Log(LogEventLevel.Error, LogArea.Visual, null, "Exception in render loop: {Error}", lost);
        }
        // Another area's error is written each time it comes.
        sink.Log(LogEventLevel.Error, LogArea.Binding, null, $"{mark} binding", lost.Message);
        sink.Log(LogEventLevel.Error, LogArea.Binding, null, $"{mark} binding", lost.Message);

        IdeErrors.Flush();

        string[] lines = ReadLog(start).Split('\n');
        Assert.Single(lines, line => line.Contains(mark) && line.Contains("render loop"));
        Assert.Single(lines, line => line.Contains("render loop") && line.Contains(nameof(Lose)) && line.Contains("499 times more"));
        Assert.Equal(2, lines.Count(line => line.Contains($"{mark} binding")));
    }

    private static void Lose(string mark) => throw new InvalidOperationException(mark);

    private static string ReadLog(long start)
    {
        using FileStream read = new(IdeErrors.LogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        read.Seek(read.Length >= start ? start : 0, SeekOrigin.Begin);
        using StreamReader reader = new(read);
        return reader.ReadToEnd();
    }
}
