using System.Diagnostics;
using Passenger.Core;
using WayfarerWanderer.Jvm;
using WayfarerWanderer.Jvm.Profiling;

namespace WayfarerWanderer.Tests.Profiling;

/// <summary>What jcmd lists and answers: the running JVMs with no secret shown, and each refusal in words that say what to
/// do, since jcmd ends with 0 whatever came of it.</summary>
public sealed class JcmdClientTests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ListsEachJvmButItselfWithItsArguments()
    {
        JcmdClient jcmd = Answering(0, "4312 example.app.App --port 8080", "77 jdk.jcmd/sun.tools.jcmd.JCmd -l", "78 sun.tools.jcmd.JCmd -l",
            "900", "901 /opt/my.jar", "", "not a line of it");
        IReadOnlyList<LocalJvmProcess> found = await jcmd.ListLocalJvmsAsync(Cancel);
        Assert.Equal(
        [
            new LocalJvmProcess(4312, "example.app.App", "--port 8080"),
            new LocalJvmProcess(900, "Unknown", ""),
            new LocalJvmProcess(901, "/opt/my.jar", ""),
        ], found);
    }

    [Theory]
    [InlineData("--port 8080 --name orders", "--port 8080 --name orders")]
    [InlineData("-Dapp.home=/srv/app server.yml", "-Dapp.home=/srv/app server.yml")]
    [InlineData("--password=hunter2 --port 1", "--password=*** --port 1")]
    [InlineData("--password hunter2 --port 1", "--password *** --port 1")]
    [InlineData("--password -hunter2 --port 1", "--password *** --port 1")]
    [InlineData("--password hunter2 two words --port 1", "--password *** --port 1")]
    [InlineData("--db.password=hunter2 two words --port 1", "--db.password=*** --port 1")]
    [InlineData("-Dspring.datasource.password=hunter2", "-Dspring.datasource.password=***")]
    [InlineData("-Dclient_SECRET=hunter2", "-Dclient_SECRET=***")]
    [InlineData("-Dgithub.token=hunter2", "-Dgithub.token=***")]
    [InlineData("-Dapi.key=hunter2", "-Dapi.key=***")]
    [InlineData("--apiKey hunter2", "--apiKey ***")]
    [InlineData("--access-token hunter2", "--access-token ***")]
    [InlineData("AWS_SECRET_ACCESS_KEY=hunter2", "AWS_SECRET_ACCESS_KEY=***")]
    [InlineData("password:hunter2", "password:***")]
    [InlineData("--credentials=me,hunter2", "--credentials=***")]
    [InlineData("https://me:hunter2@host/x", "https://***@host/x")]
    [InlineData("https://me:hunter2@more@host/x", "https://***@host/x")]
    [InlineData("jdbc:postgresql://me:hunter2@db:5432/a", "jdbc:postgresql://***@db:5432/a")]
    [InlineData("--url=https://me:hunter2@host", "--url=https://***@host")]
    [InlineData("jdbc:mysql://db/a?user=me&password=hunter2", "jdbc:mysql://db/a?user=me&password=***")]
    [InlineData("jdbc:sqlserver://db;user=me;password=hunter2", "jdbc:sqlserver://db;user=me;password=***")]
    [InlineData("-u me:hunter2 --port 1", "-u me:*** --port 1")]
    [InlineData("--user me:hunter2", "--user me:***")]
    [InlineData("--user=me:hunter2", "--user=me:***")]
    [InlineData("Authorization: Bearer hunter2 --port 1", "Authorization:*** --port 1")]
    [InlineData("Bearer hunter2", "Bearer ***")]
    [InlineData("run ghp_abcdefghijklmnopqrstuvwxyz0123456789", "run ***")]
    [InlineData("run eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxIn0.hunter2", "run ***")]
    [InlineData("run AKIAIOSFODNN7EXAMPLE", "run ***")]
    public void TakesSecretsOutOfACommandLine(string line, string shown)
    {
        string redacted = CommandLineSecrets.Redact(line);
        Assert.Equal(shown, redacted);
        Assert.DoesNotContain("hunter2", redacted, StringComparison.Ordinal);
        LocalJvmProcess listed = Assert.Single(JcmdClient.ParseList(["12 example.App " + line]));
        Assert.Equal(shown, listed.DisplayArgs);
    }

    [Theory]
    [InlineData("--password --sensitive-value --port 1", "--password *** --port 1")]
    [InlineData("--password= --sensitive-value --port 1", "--password=*** --port 1")]
    [InlineData("Authorization: Bearer -sensitive-value --port 1", "Authorization:*** --port 1")]
    [InlineData("Authorization:Bearer -sensitive-value --port 1", "Authorization:*** --port 1")]
    [InlineData("Authorization: Bearer --sensitive-value", "Authorization:***")]
    [InlineData("Bearer --sensitive-value", "Bearer ***")]
    [InlineData("--auth Basic -sensitive-value --port 1", "--auth *** --port 1")]
    [InlineData("--header Authorization: Digest -sensitive-value", "--header Authorization:***")]
    [InlineData("--user -me:-sensitive-value", "--user -me:***")]
    [InlineData("-u me:sensitive -value", "-u me:*** -value")]
    // Cut where the password held a space, so no @ follows.
    [InlineData("https://me:sensitive value@host/x --port 1", "https://me:*** --port 1")]
    [InlineData("https://@:sensitive@host", "https://***@host")]
    [InlineData("jdbc:oracle:thin:scott/sensitive@host:1521:db", "jdbc:oracle:thin:***@host:1521:db")]
    [InlineData("https://host:8443/x http://[::1]:80/y", "https://host:8443/x http://[::1]:80/y")]
    [InlineData("a%3Db token%3Dsensitive", "a%3Db token%3D***")]
    [InlineData("= : @ :// -- -", "= : @ :// -- -")]
    public void ASecretIsHiddenWhateverItBeginsWithAndHoweverItIsCut(string line, string shown)
    {
        string redacted = CommandLineSecrets.Redact(line);
        Assert.Equal(shown, redacted);
        Assert.DoesNotContain("sensitive", redacted, StringComparison.Ordinal);
    }

    [Fact]
    public void AnyLineIsReadInTimeThatGrowsWithItsLengthAloneAndShownInPart()
    {
        // What sends a backtracking expression, or a scan that begins again at each letter, through the word many times.
        string[] parts = ["a", "pass", "pin", "-", "a-", ".", "eyJa-", "sk-", "ghp_", "xoxb-", "a:", "://", "@", "a@", "http://", "%3", "%3D", "pinz", "[", "=", "jdbc:", "a "];
        System.Diagnostics.Stopwatch time = System.Diagnostics.Stopwatch.StartNew();
        foreach (string part in parts)
        {
            foreach (string around in new[] { "", "=", "@" })
            {
                string redacted = CommandLineSecrets.Redact(string.Concat(Enumerable.Repeat(part, 200_000 / part.Length)) + around);
                Assert.True(redacted.Length <= CommandLineSecrets.MostShown + 1);
            }
        }
        // 13 MB in all: quadratic work over any one of them would take minutes. Linear work takes a few seconds beside other test processes.
        Assert.True(time.Elapsed < TimeSpan.FromMinutes(1), time.Elapsed.ToString());

        string cut = CommandLineSecrets.Redact(new string('x', 5000) + " --password hunter2");
        Assert.Equal(new string('x', CommandLineSecrets.MostShown) + "…", cut);
        // A pair of UTF-16 halves is never parted.
        string pairs = CommandLineSecrets.Redact("x" + string.Concat(Enumerable.Repeat("😀", 2000)));
        Assert.False(char.IsHighSurrogate(pairs[^2]));
    }

    [Fact]
    public async Task OnlyOneProcessAndARecordingOfWayfarersAreEverNamedToJcmd()
    {
        Recording runner = new(0, ["Started recording 1."]);
        JcmdClient jcmd = new("jcmd", runner);
        foreach (int pid in new[] { 0, -1, int.MinValue })
        {
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => jcmd.StartRecordingAsync(pid, "wayfarer-a", "/x.jfc", Cancel));
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => jcmd.DumpRecordingAsync(pid, "wayfarer-a", "/x.jfr", Cancel));
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => jcmd.StopRecordingAsync(pid, "wayfarer-a", Cancel));
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => jcmd.HasRecordingAsync(pid, "wayfarer-a", Cancel));
        }
        foreach (string name in new[] { "", "wayfarer-", "other", "wayfarer-a b", "wayfarer-a\nVM.exit", "wayfarer-a,b", "wayfarer-é", "Wayfarer-a" })
        {
            await Assert.ThrowsAsync<ArgumentException>(() => jcmd.StartRecordingAsync(5, name, "/x.jfc", Cancel));
            await Assert.ThrowsAsync<ArgumentException>(() => jcmd.DumpRecordingAsync(5, name, "/x.jfr", Cancel));
            await Assert.ThrowsAsync<ArgumentException>(() => jcmd.StopRecordingAsync(5, name, Cancel));
            await Assert.ThrowsAsync<ArgumentException>(() => jcmd.HasRecordingAsync(5, name, Cancel));
        }
        await Assert.ThrowsAsync<ProfilerFailure>(() => jcmd.StartRecordingAsync(5, "wayfarer-a", "/x\nVM.exit", Cancel));
        await Assert.ThrowsAsync<ProfilerFailure>(() => jcmd.DumpRecordingAsync(5, "wayfarer-a", "/x\r.jfr", Cancel));
        Assert.Empty(runner.Starts);
    }

    [Fact]
    public async Task ARecordingIsFoundByItsWholeName()
    {
        JcmdClient jcmd = Answering(0, "5:", "Recording 1: name=wayfarer-ab maxsize=250.0MB (running)");
        Assert.True(await jcmd.HasRecordingAsync(5, "wayfarer-ab", Cancel));
        Assert.False(await jcmd.HasRecordingAsync(5, "wayfarer-a", Cancel));
        Assert.False(await Answering(0, "5:", "Could not find wayfarer-ab.").HasRecordingAsync(5, "wayfarer-ab", Cancel));
    }

    [Theory]
    [InlineData(1, "java.io.IOException: non existent JVM pid: 5", "Process 5 has ended")]
    [InlineData(1, "com.sun.tools.attach.AttachNotSupportedException: The VM does not support the attach mechanism", "does not let other programs attach")]
    [InlineData(0, "Module jdk.jfr not found.\nFlight Recorder can not be enabled.", "no Flight Recorder")]
    [InlineData(0, "Could not find file '/x.jfc'", "Could not find file")]
    public async Task ARefusalSaysWhyWhateverTheExitCode(int code, string said, string why)
    {
        JcmdClient jcmd = Answering(code, ["5:", .. said.Split('\n')]);
        ProfilerFailure failure = await Assert.ThrowsAsync<ProfilerFailure>(() => jcmd.StartRecordingAsync(5, "wayfarer-a", "/x.jfc", Cancel));
        Assert.Contains(why, failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ASnapshotSaidToBeWrittenButNotThereIsAFailure()
    {
        JcmdClient jcmd = Answering(0, "5:", "Dumped recording \"wayfarer-a\", 1 kB written to:", "/nowhere/a.jfr");
        ProfilerFailure failure = await Assert.ThrowsAsync<ProfilerFailure>(() => jcmd.DumpRecordingAsync(5, "wayfarer-a", "/nowhere/a.jfr", Cancel));
        Assert.Contains("not there", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PathsWithSpacesAndCommasAreQuoted()
    {
        Recording runner = new(0, ["5:", "Started recording 1."]);
        await new JcmdClient("jcmd", runner).StartRecordingAsync(5, "wayfarer-a", "/a b/c,d.jfc", Cancel);
        Assert.Equal(["5", "JFR.start", "name=wayfarer-a", "settings=\"/a b/c,d.jfc\""], Assert.Single(runner.Starts).ArgumentList);
    }

    [Fact]
    public void AJdkWithoutJcmdIsPassedOverAndNoneSaysWhatToInstall()
    {
        string root = TestFolders.Create("wayfarer-jcmd-");
        try
        {
            string jre = Path.Combine(root, "jre");
            string jdk = Path.Combine(root, "jdk");
            Directory.CreateDirectory(Path.Combine(jre, "bin"));
            Directory.CreateDirectory(Path.Combine(jdk, "bin"));
            ProfilerFailure failure = Assert.Throws<ProfilerFailure>(() => JcmdClient.Locate([null, "", jre]));
            Assert.Contains("install a JDK", failure.Message, StringComparison.Ordinal);
            string tool = Path.Combine(jdk, "bin", OperatingSystem.IsWindows() ? "jcmd.exe" : "jcmd");
            File.WriteAllText(tool, "");
            Assert.Equal(tool, JcmdClient.Locate([null, jre, jdk]).Executable);
        }
        finally
        {
            TestFolders.Delete(root);
        }
    }

    [Fact]
    public async Task ListFailureDoesNotForwardRawProcessListOutput()
    {
        JcmdClient jcmd = Answering(1, "4312 com.example.SecretApp --token=topsecret", "9999 /opt/private.jar");
        ProfilerFailure failure = await Assert.ThrowsAsync<ProfilerFailure>(() => jcmd.ListLocalJvmsAsync(Cancel));
        Assert.Contains("could not be listed", failure.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("SecretApp", failure.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("topsecret", failure.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("private.jar", failure.Message, StringComparison.Ordinal);
    }

    private static JcmdClient Answering(int code, params string[] lines) => new("jcmd", new Recording(code, lines));

    private sealed class Recording(int code, string[] lines) : IChildProcessRunner
    {
        public List<ProcessStartInfo> Starts { get; } = [];

        public Task<ProcessResult> RunAsync(ProcessStartInfo start, Action<ProcessOutput>? output = null, CancellationToken cancellationToken = default)
        {
            Starts.Add(start);
            return Task.FromResult(new ProcessResult(code, [.. lines.Select(line => new ProcessOutput(ProcessOutputStream.StandardOutput, line))], TimeSpan.Zero));
        }
    }
}
