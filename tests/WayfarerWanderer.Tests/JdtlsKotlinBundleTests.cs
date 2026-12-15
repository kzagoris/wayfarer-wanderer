using System.Text.Json;
using Passenger.Core;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>
/// The Kotlin class extension compiles against the installed JDT LS and uses its internal
/// <c>IDelegateCommandHandler</c>. A Java extension update can break either step, so this runs in the
/// default suite whenever JDT LS is installed and fails loudly instead of letting Maven quietly lose Kotlin.
/// </summary>
[Collection(JvmTrustCollection.Name)]
public sealed class JdtlsKotlinBundleTests
{
    public static bool JdtInstalled
    {
        get
        {
            try { return Directory.Exists(Path.Combine(JvmLanguageServers.JdtHome(), "plugins")); }
            catch (InvalidOperationException) { return false; }
        }
    }

    [Fact(SkipUnless = nameof(JdtInstalled), Skip = "JDT LS is not installed (VS Code redhat.java or WAYFARER_JDTLS_HOME).")]
    public async Task ExtensionBuildsAndRegistersItsCommandInTheInstalledJavaServer()
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        string root = Directory.CreateTempSubdirectory("wayfarer jdtls bundle ").FullName;
        try
        {
            WorkspaceTrust.Trust(root);
            await using JvmLanguageClient java = await JvmLanguageClient.StartAsync(root, "java", cancel);
            Assert.True(java.BundleProblem is null, java.BundleProblem);

            // An unregistered command is an error reply; the loaded handler answers with the modules it attached.
            JsonElement reply = await java.RequestAsync("workspace/executeCommand",
                new { command = KotlinClassBridge.Command, arguments = Array.Empty<string>() }, cancel);
            Assert.Equal(JsonValueKind.Array, reply.ValueKind);
            Assert.Equal(0, reply.GetArrayLength());
        }
        finally
        {
            WorkspaceTrust.TakeBack(root);
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>JDT LS compiles a Maven module into a folder of its own, so a class it finds an error in (Main.java calls
    /// Kotlin it cannot see here) never lands on the one Maven compiled into target/classes.</summary>
    [Fact(SkipUnless = nameof(JdtInstalled), Skip = "JDT LS is not installed (VS Code redhat.java or WAYFARER_JDTLS_HOME).")]
    public async Task TheJavaServerCompilesAMavenModuleBesideMavensClassesNotOverThem()
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        string root = Directory.CreateTempSubdirectory("wayfarer jdtls output ").FullName;
        try
        {
            JvmFixtures.Copy("maven", root);
            string mavens = Path.Combine(root, "app", "target", "classes", "example", "Main.class");
            Directory.CreateDirectory(Path.GetDirectoryName(mavens)!);
            await File.WriteAllTextAsync(mavens, "Maven's", cancel);
            WorkspaceTrust.Trust(root);
            await using JvmLanguageClient java = await JvmLanguageClient.StartAsync(root, "java", cancel);
            Assert.True(java.BundleProblem is null, java.BundleProblem);

            string own = Path.Combine(root, "app", "target", ".jdtls", "classes", "example", "Main.class");
            for (int i = 0; i < 600 && !File.Exists(own); i++)
            {
                await Task.Delay(200, cancel);
            }
            Assert.True(File.Exists(own), "JDT LS compiled nothing into its own folder");
            Assert.Equal("Maven's", await File.ReadAllTextAsync(mavens, cancel));
        }
        finally
        {
            WorkspaceTrust.TakeBack(root);
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>A server workspace kept from before the output folder was its own is imported again, once.</summary>
    [Fact]
    public void AKeptWorkspaceIsImportedAgainOnce()
    {
        string state = Directory.CreateTempSubdirectory("wayfarer-jdtls-state-").FullName;
        try
        {
            string workspace = Path.Combine(state, "workspace");
            Directory.CreateDirectory(workspace);
            JvmLanguageClient.ImportAgainForOwnOutput(state);
            Assert.False(Directory.Exists(workspace));
            Directory.CreateDirectory(workspace);
            JvmLanguageClient.ImportAgainForOwnOutput(state);
            Assert.True(Directory.Exists(workspace));
        }
        finally
        {
            Directory.Delete(state, recursive: true);
        }
    }
}
