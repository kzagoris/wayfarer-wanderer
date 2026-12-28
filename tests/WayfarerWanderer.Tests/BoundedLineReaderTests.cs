using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>Lines of a child process read with a bound on each, without the process.</summary>
public sealed class BoundedLineReaderTests
{
    private static async Task<List<BoundedLine>> AllAsync(string text, int limit)
    {
        BoundedLineReader reader = new(new StringReader(text));
        List<BoundedLine> lines = [];
        while (await reader.ReadAsync(limit, TestContext.Current.CancellationToken) is { } line) lines.Add(line);
        return lines;
    }

    [Fact]
    public async Task LinesAreAsATextReaderHasThem()
    {
        // Across the reader's own chunk of 8192, an end split in two by it among them.
        foreach (string text in new[] { "", "\n", "a", "a\n", "a\r\nb\rc\n\nd", "\r\r\n\n", new string('x', 8191) + "\r\ny", new string('x', 8192) + "\nz\n", new string('x', 20_000) })
        {
            List<string> expected = [];
            using StringReader plain = new(text);
            while (plain.ReadLine() is { } line) expected.Add(line);
            List<BoundedLine> read = await AllAsync(text, 20_000);
            Assert.Equal(expected, read.Select(line => line.Text));
            Assert.All(read, line => Assert.False(line.Cut));
            // What a stream closed upon is told apart: an answer cut off by the host's end is not one that does not read.
            Assert.Equal(text.Length > 0 && text[^1] is not ('\n' or '\r'), read.Any(line => line.Unended));
        }
    }

    [Fact]
    public async Task ALineOverTheLimitIsToldByItsStartAndTheNextIsWhole()
    {
        Assert.Equal([new("12345"), new("12345", Cut: true), new(""), new("ok", Unended: true)],
            await AllAsync("12345\n" + string.Concat(Enumerable.Repeat("1234567890", 3_000)) + "\r\n\nok", 5));
        Assert.Equal([new("12345", Cut: true)], await AllAsync("123456", 5));
    }

    /// <summary>Told once the limit is passed: a line without end is not waited for, nor held.</summary>
    [Fact]
    public async Task ALineWithoutEndIsToldAtOnce()
    {
        Endless endless = new(int.MaxValue);
        BoundedLine line = (await new BoundedLineReader(endless).ReadAsync(100_000, TestContext.Current.CancellationToken))!.Value;
        Assert.True(line.Cut);
        Assert.Equal(BoundedLineReader.Head, line.Text.Length);
        Assert.InRange(endless.Given, 100_000, 120_000);
    }

    [Fact]
    public async Task ALineWaitedForCanBeCancelled()
    {
        using CancellationTokenSource cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        Endless silent = new(8192);
        Task<BoundedLine?> read = new BoundedLineReader(silent).ReadAsync(100_000, cancel.Token).AsTask();
        await silent.Waiting.Task.WaitAsync(TimeSpan.FromSeconds(30) * TestRun.TimeScale, TestContext.Current.CancellationToken);
        Assert.False(read.IsCompleted);
        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => read);
    }

    /// <summary>Gives a line that never ends, and nothing more after so much of it.</summary>
    private sealed class Endless(int most) : TextReader
    {
        public int Given { get; private set; }

        public TaskCompletionSource Waiting { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask<int> ReadAsync(Memory<char> buffer, CancellationToken cancellationToken = default)
        {
            if (Given >= most)
            {
                Waiting.TrySetResult();
                await new TaskCompletionSource().Task.WaitAsync(cancellationToken);
            }
            buffer.Span.Fill('x');
            Given += buffer.Length;
            return buffer.Length;
        }
    }
}
