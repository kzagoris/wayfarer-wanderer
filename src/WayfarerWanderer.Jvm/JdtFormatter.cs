using System.Security.Cryptography;
using System.Text;

namespace WayfarerWanderer.Jvm;

/// <summary>How JDT LS lays Java out for Reformat Code: by Wayfarer's IntelliJ-style Eclipse formatter profile
/// (<c>Formatter/intellij-java.xml</c>) rather than Eclipse's own defaults, part of every settings document sent it (it
/// takes each document whole, so one without it would turn it back to its defaults). The profile is written once per
/// content to Wayfarer's local data folder, since JDT LS reads it by URL; where it cannot be, JDT LS keeps its own
/// defaults. The file's indentation is not the profile's to say: each format request sends it.</summary>
public static class JdtFormatter
{
    public const string Profile = "Wayfarer IntelliJ IDEA";

    private const string Resource = "Formatter/intellij-java.xml";

    private static readonly Lazy<string?> Written = new(Write);

    /// <summary>The written profile's <c>file:</c> URL, or null where it could not be written.</summary>
    public static string? ProfileUrl => Written.Value;

    /// <summary>The folder the profile is written under.</summary>
    public static string Cache =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "wayfarer", "formatter");

    /// <summary>The <c>java.format</c> section: formatting on, and the profile where it was written.</summary>
    public static object Settings => ProfileUrl is { } url
        ? new { enabled = true, settings = new { url, profile = Profile } }
        : new { enabled = true };

    public static object? Value(string? section) => section switch
    {
        "java.format.enabled" => true,
        "java.format.settings.url" => ProfileUrl,
        "java.format.settings.profile" => ProfileUrl is null ? null : Profile,
        _ => null,
    };

    /// <summary>The profile as Wayfarer carries it.</summary>
    public static string Text()
    {
        using Stream stream = typeof(JdtFormatter).Assembly.GetManifestResourceStream(Resource)
            ?? throw new InvalidOperationException($"The {Resource} resource is missing.");
        using StreamReader reader = new(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    /// <summary>Writes the profile under a folder named for its content, so a changed profile is a new file and a running
    /// server's is never written over; the file's URL, or null.</summary>
    private static string? Write()
    {
        try
        {
            string text = Text();
            string key = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..16];
            string path = Path.Combine(Cache, key, "intellij-java.xml");
            if (!File.Exists(path) || File.ReadAllText(path) != text)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                string staged = path + "." + Environment.ProcessId + ".tmp";
                File.WriteAllText(staged, text, new UTF8Encoding(false));
                File.Move(staged, path, overwrite: true);
            }
            return new Uri(path).AbsoluteUri;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return null;
        }
    }
}
