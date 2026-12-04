using System.Diagnostics;
using System.Text;
using Passenger.Core;

namespace WayfarerWanderer.Jvm;

/// <summary>
/// The GUI form compiler (<c>jvm/form-compiler</c>): after javac, it instruments the classes an IntelliJ module's GUI
/// Designer forms (<c>.form</c>) are bound to, as IntelliJ's build does, and copies the form runtime
/// (<c>com.intellij.uiDesigner.core</c>) into the module's output. It runs on the module's compile JDK
/// (<c>java -Djava.awt.headless=true -cp form-compiler.jar wayfarer.forms.FormCompilerMain @arguments</c>), so the forms
/// see that JDK's platform classes, and reports each problem as javac does: <c>path/Main.form:LINE: error: message</c>.
/// </summary>
public static class FormCompiler
{
    public const string MainClass = "wayfarer.forms.FormCompilerMain";

    /// <summary>The compiler's staged jar beside the app (<c>form-compiler/form-compiler.jar</c>, its libraries in
    /// <c>lib/</c> beside it), else under the repository's <c>artifacts/form-compiler</c>; null when none is found.</summary>
    public static string? Locate() => JvmPreviewers.Locate("form-compiler");

    /// <summary>The <c>.form</c> files of a module's main source roots, in a stable order.</summary>
    public static IReadOnlyList<string> Forms(JvmModule module)
    {
        ArgumentNullException.ThrowIfNull(module);
        List<string> forms = [];
        foreach (JvmSourceRoot root in MainRoots(module))
        {
            forms.AddRange(IdeaJvmBuildAdapter.EnumerateRootFiles(module, root, "*.form"));
        }
        forms.Sort(StringComparer.Ordinal);
        return forms;
    }

    /// <summary>Whether a module has forms to compile after javac.</summary>
    public static bool HasForms(JvmModule module) => Forms(module).Count > 0;

    /// <summary>The compiler's arguments for a module's forms, one per line, as its arguments file holds them: the
    /// module's output, its compile classpath, the source roots of it and of the modules it needs (where nested forms are
    /// found), then the forms.</summary>
    public static IReadOnlyList<string> Arguments(WorkspaceSnapshot snapshot, JvmModule module, IReadOnlyList<string> forms)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(forms);
        string output = module.Classpath.Runtime.FirstOrDefault()
            ?? throw new InvalidDataException($"Module '{module.Name}' has no output directory.");
        List<string> arguments = ["--output", output];
        foreach (string entry in module.Classpath.Compile)
        {
            arguments.Add("--classpath");
            arguments.Add(entry);
        }
        IEnumerable<JvmModule> modules = IdeaJvmBuildAdapter.CompileOrder(snapshot, module).Reverse();
        foreach (string root in modules.SelectMany(MainRoots).Select(root => root.Path).Distinct(StringComparer.Ordinal))
        {
            arguments.Add("--source-root");
            arguments.Add(root);
        }
        arguments.AddRange(forms);
        return arguments;
    }

    /// <summary>The compiler's command for a module, on its compile JDK, reading its arguments from
    /// <paramref name="argumentsFile"/>.</summary>
    public static ProcessStartInfo Command(JvmModule module, string jar, string argumentsFile)
    {
        ArgumentNullException.ThrowIfNull(module);
        string home = module.CompileToolchain.Home is { Length: > 0 } found && Directory.Exists(found)
            ? found
            : throw new InvalidDataException(IdeaJvmBuildAdapter.MissingJdk(module.CompileToolchain.Vendor));
        string java = Path.Combine(home, "bin", OperatingSystem.IsWindows() ? "java.exe" : "java");
        return ChildProcesses.Command(java, ["-Djava.awt.headless=true", "-cp", jar, MainClass, "@" + argumentsFile], module.Root);
    }

    /// <summary>Writes an arguments file, one argument per line in UTF-8, as the compiler reads it.</summary>
    public static void WriteArguments(string path, IReadOnlyList<string> arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        if (arguments.Any(argument => argument.Contains('\n', StringComparison.Ordinal) || argument.Contains('\r', StringComparison.Ordinal)))
        {
            throw new InvalidDataException("A path with a line break cannot be given to the GUI form compiler.");
        }
        File.WriteAllText(path, string.Join('\n', arguments) + "\n", new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    /// <summary>Why a module's forms cannot be compiled: the compiler was not found beside the app.</summary>
    public static string Missing(JvmModule module) =>
        $"Module '{module.Name}' has GUI Designer forms (.form), but Wayfarer's form compiler (form-compiler/form-compiler.jar) was not found.";

    private static IEnumerable<JvmSourceRoot> MainRoots(JvmModule module) =>
        module.SourceRoots.Where(root => root.Kind is JvmSourceKind.MainJava or JvmSourceKind.MainKotlin or JvmSourceKind.MainResources && Directory.Exists(root.Path));
}
