using System.Diagnostics;

namespace WayfarerWanderer.Tests;

/// <summary>git run in a folder by the tests that build repositories, whole or damaged: what it wrote, failing the test
/// where git fails.</summary>
internal static class TestGit
{
    public static string Run(string folder, params string[] args) => Feed(folder, null, args);

    public static async Task<string> RunAsync(string folder, params string[] args) => await Task.Run(() => Run(folder, args));

    /// <summary>git that may fail, as a merge that stops for a conflict does.</summary>
    public static void MayFail(string folder, params string[] args) => Feed(folder, null, args, mayFail: true);

    /// <summary>git with this on its standard input.</summary>
    public static string Feed(string folder, string? input, params string[] args) => Feed(folder, input, args, mayFail: false);

    private static string Feed(string folder, string? input, string[] args, bool mayFail)
    {
        ProcessStartInfo start = new("git") { WorkingDirectory = folder, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (string arg in args)
        {
            start.ArgumentList.Add(arg);
        }
        using Process git = Process.Start(start)!;
        git.StandardInput.Write(input);
        git.StandardInput.Close();
        Task<string> error = git.StandardError.ReadToEndAsync();
        string output = git.StandardOutput.ReadToEnd();
        git.WaitForExit();
        Assert.True(mayFail || git.ExitCode == 0, $"git {string.Join(' ', args)} exited {git.ExitCode}: {error.Result}");
        return output;
    }

    /// <summary>A repository on main, everything in the folder committed.</summary>
    public static void Init(string folder)
    {
        Run(folder, "init", "-q", "-b", "main");
        Author(folder);
        Run(folder, "add", ".");
        Run(folder, "commit", "-q", "-m", "First");
    }

    public static Task InitAsync(string folder) => Task.Run(() => Init(folder));

    /// <summary>Who commits there, the same whatever this computer's own git says.</summary>
    public static void Author(string folder)
    {
        Run(folder, "config", "user.name", "Test");
        Run(folder, "config", "user.email", "test@example.invalid");
        Run(folder, "config", "core.autocrlf", "false");
        Run(folder, "config", "commit.gpgsign", "false");
    }

    /// <summary>A file of git's own (refs/heads/main, index) overwritten with what git cannot read.</summary>
    public static void Damage(string folder, string file) => File.WriteAllText(Path.Combine([folder, ".git", .. file.Split('/')]), "junk\n");

    /// <summary>The file git keeps an object of its own in, writable.</summary>
    public static string ObjectFile(string folder, string revision)
    {
        string id = Run(folder, "rev-parse", revision).Trim();
        string file = Path.Combine(folder, ".git", "objects", id[..2], id[2..]);
        File.SetAttributes(file, FileAttributes.Normal);
        return file;
    }
}
