using WayfarerWanderer.App.Shell;

namespace WayfarerWanderer.Tests;

/// <summary>A report masks an open folder and the home folder however macOS names them: macOS keeps /tmp, /var and /etc
/// under /private, each reached by a link of the system's, so a folder open at /private/tmp/shop and written /tmp/shop
/// (and the other way round) is masked either way, the longer spelling first, with a folder inside another masked whole
/// and a look-alike name left alone. Asked as macOS wherever the tests run, with the system's own links answered for.</summary>
public sealed class ReportPrivacyTests
{
    /// <summary>An open folder is masked by either of macOS's names for it, open at the canonical one or at the link's.</summary>
    [Fact]
    public void AnOpenFolderIsMaskedByEitherOfMacOsNamesForIt()
    {
        ReportPrivacy openAtCanonical = new("/home/ann", "ann", "anns-laptop", ["/private/tmp/shop"]);
        Assert.Equal($"{ReportPrivacy.FolderShown}/A.java, {ReportPrivacy.FolderShown}/A.java, {ReportPrivacy.FolderShown}/UP.java",
            AsMacOs(openAtCanonical, "/private/tmp/shop/A.java, /tmp/shop/A.java, /TMP/SHOP/UP.java"));

        ReportPrivacy openAtLink = new("/home/ann", "ann", "anns-laptop", ["/tmp/shop"]);
        Assert.Equal($"{ReportPrivacy.FolderShown}/A.java, {ReportPrivacy.FolderShown}/A.java",
            AsMacOs(openAtLink, "/private/tmp/shop/A.java, /tmp/shop/A.java"));
    }

    /// <summary>The home folder under /private/var is masked by either name, the longer first, so no /private is left
    /// before the ~, given at either name (at the link's, the shorter spelling stands first as given); a home folder
    /// whose name only begins alike is another's, left as it is.</summary>
    [Fact]
    public void AHomeFolderUnderPrivateVarIsMaskedByEitherNameWithoutLeavingPrivate()
    {
        const string said = "/private/var/ann/.config, /var/ann/.config and /private/var/anna/.config";
        const string expected = "~/.config, ~/.config and /private/var/anna/.config";
        Assert.Equal(expected, AsMacOs(new("/private/var/ann", "ann", "anns-laptop", []), said));
        Assert.Equal(expected, AsMacOs(new("/var/ann", "ann", "anns-laptop", []), said));
    }

    /// <summary>An open folder inside another is masked whole by either name, not leaving the inner folder's name.</summary>
    [Fact]
    public void NestedOpenFoldersAreMaskedWholeByEitherName()
    {
        ReportPrivacy privacy = new("/home/ann", "ann", "anns-laptop", ["/private/tmp/shop", "/private/tmp/shop/sub"]);
        Assert.Equal($"{ReportPrivacy.FolderShown}/A.java, {ReportPrivacy.FolderShown}/A.java, "
                + $"{ReportPrivacy.FolderShown}/B.java, {ReportPrivacy.FolderShown}/B.java",
            AsMacOs(privacy, "/private/tmp/shop/sub/A.java, /tmp/shop/sub/A.java, /private/tmp/shop/B.java, /tmp/shop/B.java"));
    }

    /// <summary>A folder whose name merely begins alike (/tmp/shopping beside /tmp/shop) is another's, left as it is by
    /// either of macOS's names for the open folder.</summary>
    [Fact]
    public void AFolderWhoseNameMerelyBeginsAlikeIsLeftAlone()
    {
        ReportPrivacy privacy = new("/home/ann", "ann", "anns-laptop", ["/private/tmp/shop"]);
        Assert.Equal($"/tmp/shopping/B.java, /private/tmp/shopping/B.java, {ReportPrivacy.FolderShown}/C.java",
            AsMacOs(privacy, "/tmp/shopping/B.java, /private/tmp/shopping/B.java, /tmp/shop/C.java"));
    }

    /// <summary>A /private folder no link of the system's leads to is masked only by its own name: /somewhere/shop is
    /// not its link's name, so it is left as it is.</summary>
    [Fact]
    public void APrivateFolderWhoseLinkDoesNotLeadThereIsMaskedOnlyByItsOwnName()
    {
        ReportPrivacy privacy = new("/home/ann", "ann", "anns-laptop", ["/private/somewhere/shop"]);
        Assert.Equal($"{ReportPrivacy.FolderShown}/A.java, /somewhere/shop/A.java",
            AsMacOs(privacy, "/private/somewhere/shop/A.java, /somewhere/shop/A.java"));
    }

    /// <summary>On macOS itself the public <see cref="ReportPrivacy.Masked(string)"/> masks an open folder by either
    /// name, through the wiring the tests above stand in for (the system and the file system's own canonical paths).</summary>
    [Fact]
    public void ThePublicMaskedMasksAnOpenFolderByEitherMacOsNameOnMacOs()
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS(), "Only macOS links /tmp under /private.");
        ReportPrivacy privacy = new("/home/ann", "ann", "anns-laptop", ["/private/tmp/shop"]);
        Assert.Equal($"{ReportPrivacy.FolderShown}/A.java, {ReportPrivacy.FolderShown}/A.java",
            privacy.Masked("/private/tmp/shop/A.java, /tmp/shop/A.java"));
    }

    /// <summary>Windows paths are masked with either separator, as before, and a disk's root among the open folders
    /// masks nothing, as every path starts with it.</summary>
    [Fact]
    public void WindowsPathsAreMaskedEitherSeparatorWayAndARootNeverIs()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows spells paths this way.");
        ReportPrivacy privacy = new(@"C:\Users\ann", "ann", "anns-laptop", [@"C:\work\shop", @"C:\"]);
        Assert.Equal($"{ReportPrivacy.FolderShown}\\A.java, {ReportPrivacy.FolderShown}/A.java, ~\\.config, ~/.config, D:/elsewhere/B.java",
            privacy.Masked(@"C:\work\shop\A.java, C:/work/shop/A.java, C:\Users\ann\.config, C:/Users/ann/.config, D:/elsewhere/B.java"));
    }

    /// <summary>Words masked as macOS asks them, with <see cref="MacCanonical"/> answering for the system's links.</summary>
    private static string AsMacOs(ReportPrivacy privacy, string said) =>
        privacy.Masked(said, onMacOS: true, canonical: MacCanonical);

    /// <summary>A path as macOS's file system names it: /tmp, /var and /etc reached by the system's links, any other
    /// as it is.</summary>
    private static string MacCanonical(string path) =>
        path == "/tmp" || path.StartsWith("/tmp/", StringComparison.Ordinal)
            || path == "/var" || path.StartsWith("/var/", StringComparison.Ordinal)
            || path == "/etc" || path.StartsWith("/etc/", StringComparison.Ordinal)
            ? "/private" + path : path;
}
