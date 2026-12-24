using System.Security.AccessControl;
using System.Security.Principal;

namespace WayfarerWanderer.Tests;

/// <summary>A file or folder that nobody may read, nor see what is in it, for as long as this lasts. Its owner may still give it back.</summary>
internal sealed class HiddenFromAll : IDisposable
{
    private readonly string path;
    private readonly bool isFolder;
    private readonly UnixFileMode mode;

    public HiddenFromAll(string path)
    {
        (this.path, isFolder) = (path, Directory.Exists(path));
        if (OperatingSystem.IsWindows())
        {
            Change(add: true);
            return;
        }
        Assert.SkipWhen(Environment.UserName == "root", "Everything may be read by root.");
        mode = File.GetUnixFileMode(path);
        File.SetUnixFileMode(path, UnixFileMode.None);
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private void Change(bool add)
    {
        FileSystemRights rights = FileSystemRights.ReadData | FileSystemRights.ReadAttributes;
        SecurityIdentifier everyone = new(WellKnownSidType.WorldSid, null);
        if (isFolder)
        {
            DirectoryInfo folder = new(path);
            DirectorySecurity held = folder.GetAccessControl(AccessControlSections.Access);
            // What is directly in it alone: folders below are left as they are.
            FileSystemAccessRule rule = new(everyone, rights, InheritanceFlags.ObjectInherit, PropagationFlags.NoPropagateInherit, AccessControlType.Deny);
            if (add) held.AddAccessRule(rule);
            else held.RemoveAccessRule(rule);
            folder.SetAccessControl(held);
            return;
        }
        FileInfo file = new(path);
        FileSecurity its = file.GetAccessControl(AccessControlSections.Access);
        FileSystemAccessRule one = new(everyone, rights, AccessControlType.Deny);
        if (add) its.AddAccessRule(one);
        else its.RemoveAccessRule(one);
        file.SetAccessControl(its);
    }

    public void Dispose()
    {
        if (OperatingSystem.IsWindows()) Change(add: false);
        else File.SetUnixFileMode(path, mode);
    }
}
