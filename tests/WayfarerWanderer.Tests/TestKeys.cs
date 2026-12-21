using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>Keys for models made by hand, whose modules are all of one build and called what they are.</summary>
internal static class TestKeys
{
    public static JvmBuildKey Build { get; } = new(new JvmOwnerKey(JvmBuildSystem.Gradle, "/work", "settings.gradle"), "/work");

    public static JvmModuleKey Module(string id) => new(Build, id == "." ? ":" : ":" + id);

    public static JvmSourceSetKey Set(string id) => new(Module(id[..id.LastIndexOf(':')]), id[(id.LastIndexOf(':') + 1)..]);
}
