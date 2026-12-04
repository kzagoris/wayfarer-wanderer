package wayfarer.forms;

import java.io.File;
import java.io.IOException;
import java.io.PrintStream;
import java.io.UnsupportedEncodingException;
import java.nio.charset.StandardCharsets;
import java.nio.file.FileVisitResult;
import java.nio.file.Files;
import java.nio.file.Path;
import java.nio.file.SimpleFileVisitor;
import java.nio.file.attribute.BasicFileAttributes;
import java.util.ArrayList;
import java.util.Collections;
import java.util.List;

/**
 * Compiles a module's IntelliJ GUI Designer forms into the classes they are bound to, after javac. Run it on the module's
 * compile JDK, so the forms see that JDK's platform classes:
 *
 * <pre>
 * java -Djava.awt.headless=true -jar form-compiler.jar [@arguments-file] --output DIR [--classpath PATH]...
 *      [--source-root DIR]... [FORM]...
 * </pre>
 *
 * {@code --output} is the module's output folder, {@code --classpath} its compile classpath (path-separator list, may be
 * repeated), {@code --source-root} a source root of the module or of a module it needs, where nested forms are found.
 * The forms are those named, else every {@code .form} under the source roots. An {@code @file} argument is replaced by
 * the file's lines (UTF-8), one argument per line, so a long classpath and paths with spaces pass on every JDK and system.
 * <p>
 * Each problem is written to standard error as javac writes its own ({@code path/Main.form:LINE: error: message}), at the
 * line of the element it is about. The exit code is 0, 1 when a form has an error, and 2 for a wrong command line.
 */
public final class FormCompilerMain {
    private FormCompilerMain() {
    }

    public static void main(String[] args) {
        PrintStream out = utf8(System.out);
        PrintStream err = utf8(System.err);
        System.exit(run(args, out, err));
    }

    private static PrintStream utf8(PrintStream stream) {
        try {
            return new PrintStream(stream, true, StandardCharsets.UTF_8.name());
        } catch (UnsupportedEncodingException e) {
            return stream;
        }
    }

    static int run(String[] args, PrintStream out, PrintStream err) {
        File output = null;
        List<File> classpath = new ArrayList<>();
        List<File> sourceRoots = new ArrayList<>();
        List<File> forms = new ArrayList<>();
        List<String> arguments;
        try {
            arguments = expand(args);
        } catch (IOException e) {
            err.println("error: cannot read an arguments file: " + e.getMessage());
            return 2;
        }
        for (int i = 0; i < arguments.size(); i++) {
            String argument = arguments.get(i);
            boolean option = argument.equals("--output") || argument.equals("--classpath") || argument.equals("--source-root");
            if (option && i + 1 >= arguments.size()) {
                err.println("error: " + argument + " needs a value");
                return 2;
            }
            if (argument.equals("--output")) {
                output = new File(arguments.get(++i));
            } else if (argument.equals("--classpath")) {
                for (String entry : arguments.get(++i).split(File.pathSeparator)) {
                    if (!entry.isEmpty()) {
                        classpath.add(new File(entry));
                    }
                }
            } else if (argument.equals("--source-root")) {
                sourceRoots.add(new File(arguments.get(++i)));
            } else if (argument.startsWith("--")) {
                err.println("error: unknown option " + argument);
                return 2;
            } else if (!argument.isEmpty()) {
                forms.add(new File(argument));
            }
        }
        if (output == null) {
            err.println("usage: FormCompilerMain [@file] --output DIR [--classpath PATH]... [--source-root DIR]... [FORM]...");
            return 2;
        }
        if (!output.isDirectory()) {
            err.println("error: the output folder " + output + " does not exist");
            return 2;
        }
        try {
            if (forms.isEmpty()) {
                forms = formsUnder(sourceRoots);
            }
            FormCompiler.Result result = new FormCompiler(output, classpath, sourceRoots).compile(forms);
            for (FormCompiler.Diagnostic diagnostic : result.diagnostics) {
                err.println(diagnostic);
            }
            int errors = result.count(FormCompiler.Kind.ERROR);
            int warnings = result.count(FormCompiler.Kind.WARNING);
            if (errors > 0) {
                err.println(errors + (errors == 1 ? " error" : " errors"));
            }
            if (warnings > 0) {
                err.println(warnings + (warnings == 1 ? " warning" : " warnings"));
            }
            out.flush();
            err.flush();
            return errors > 0 ? 1 : 0;
        } catch (IOException | RuntimeException e) {
            err.println("error: compiling the forms failed: " + e);
            return 1;
        }
    }

    /** The arguments with each {@code @file} replaced by its lines (an empty line is an empty argument). */
    static List<String> expand(String[] args) throws IOException {
        List<String> expanded = new ArrayList<>();
        for (String argument : args) {
            if (argument.startsWith("@") && argument.length() > 1) {
                for (String line : Files.readAllLines(new File(argument.substring(1)).toPath(), StandardCharsets.UTF_8)) {
                    expanded.add(line.endsWith("\r") ? line.substring(0, line.length() - 1) : line);
                }
            } else {
                expanded.add(argument);
            }
        }
        return expanded;
    }

    static List<File> formsUnder(List<File> roots) throws IOException {
        final List<File> found = new ArrayList<>();
        for (File root : roots) {
            if (!root.isDirectory()) {
                continue;
            }
            Files.walkFileTree(root.toPath(), new SimpleFileVisitor<Path>() {
                @Override
                public FileVisitResult visitFile(Path file, BasicFileAttributes attributes) {
                    if (file.getFileName().toString().endsWith(".form")) {
                        found.add(file.toFile());
                    }
                    return FileVisitResult.CONTINUE;
                }
            });
        }
        Collections.sort(found);
        return found;
    }
}
