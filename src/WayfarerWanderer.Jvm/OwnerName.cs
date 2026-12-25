using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Passenger.Core;

namespace WayfarerWanderer.Jvm;

/// <summary>What an owner is called beside others, for a server's projects and for a person. It is the owner's own, whichever others there are, so no
/// link renames another owner's project.</summary>
/// <param name="Folder">Its folder from the opened one, with forward slashes; null for the opened folder's own build.</param>
/// <param name="Called">What a person knows it by (<see cref="SelectionOwners.Called(LinkedWorkspace, string)"/>).</param>
internal sealed partial record OwnerName(string? Folder, string Called)
{
    /// <summary>The most bytes a linked project has in its name: a server makes a folder of it, whose name may have 255 on Linux, and adds to it.</summary>
    internal const int Longest = 200;

    private const int LongestFolder = 90;

    /// <summary>One build with no other beside it.</summary>
    public static OwnerName Alone { get; } = new(null, string.Empty);

    public static OwnerName Of(LinkedWorkspace workspace, WorkspaceSlice slice) =>
        new(slice.Place == LinkedWorkspace.OwnPlace ? null : PathNames.Route(slice.Root, workspace.Opened), SelectionOwners.Called(workspace, slice.Root));

    /// <summary>What a project of this owner is called in a server: its plain name for the opened folder's, and <c>plain@folder</c> for a link's, as no
    /// plain name has an <c>@</c>. A folder that cannot stand in a name as it is written has a hash of it after what is left: one with other letters than a
    /// name's, one too long, and one with a capital, which another folder's name could differ from by that alone and be the same to a server.</summary>
    /// <param name="plain">The name the build alone would give it, told apart from the build's others whatever the case.</param>
    public string Project(string plain)
    {
        if (Folder is null) return plain;
        string text = Cut(NotInAName().Replace(Folder, ".").Trim('.'), LongestFolder);
        string whose = "@" + (text == Folder && text == Folded(text) ? text : $"{text}~{Hash(Folder)}");
        int left = Longest - Encoding.UTF8.GetByteCount(whose);
        return Encoding.UTF8.GetByteCount(plain) <= left ? plain + whose : $"{Cut(plain, left - 9)}~{Hash(plain)}{whose}";
    }

    /// <summary>The one spelling all have that are the same but for the case.</summary>
    private static string Folded(string text) => text.ToUpperInvariant().ToLowerInvariant();

    private static string Hash(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..8];

    /// <summary>The start of a text that has at most so many bytes, no letter cut in two.</summary>
    private static string Cut(string text, int most)
    {
        int length = 0, bytes = 0;
        foreach (Rune rune in text.EnumerateRunes())
        {
            bytes += rune.Utf8SequenceLength;
            if (bytes > most) return text[..length];
            length += rune.Utf16SequenceLength;
        }
        return text;
    }

    [GeneratedRegex(@"[^\w\-.]+")]
    private static partial Regex NotInAName();
}
