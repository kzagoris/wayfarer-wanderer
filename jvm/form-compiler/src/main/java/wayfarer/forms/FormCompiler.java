package wayfarer.forms;

import com.intellij.compiler.instrumentation.FailSafeClassReader;
import com.intellij.compiler.instrumentation.InstrumentationClassFinder;
import com.intellij.compiler.instrumentation.InstrumenterClassWriter;
import com.intellij.uiDesigner.compiler.AlienFormFileException;
import com.intellij.uiDesigner.compiler.AsmCodeGenerator;
import com.intellij.uiDesigner.compiler.FormErrorInfo;
import com.intellij.uiDesigner.compiler.NestedFormLoader;
import com.intellij.uiDesigner.compiler.UIDesignerException;
import com.intellij.uiDesigner.compiler.UnexpectedFormElementException;
import com.intellij.uiDesigner.compiler.Utils;
import com.intellij.uiDesigner.core.GridConstraints;
import com.intellij.uiDesigner.lw.AsmClassPropertiesProvider;
import com.intellij.uiDesigner.lw.LwRootContainer;
import java.io.ByteArrayOutputStream;
import java.io.File;
import java.io.FileInputStream;
import java.io.IOException;
import java.io.InputStream;
import java.net.MalformedURLException;
import java.net.URISyntaxException;
import java.net.URL;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.util.ArrayList;
import java.util.Arrays;
import java.util.Enumeration;
import java.util.HashMap;
import java.util.LinkedHashSet;
import java.util.List;
import java.util.Map;
import java.util.Set;
import java.util.jar.JarEntry;
import java.util.jar.JarFile;
import org.jetbrains.org.objectweb.asm.ClassReader;
import org.jetbrains.org.objectweb.asm.ClassVisitor;
import org.jetbrains.org.objectweb.asm.MethodVisitor;
import org.jetbrains.org.objectweb.asm.Opcodes;
import org.xml.sax.SAXParseException;

/**
 * Instruments the classes a module's IntelliJ GUI Designer forms are bound to, in the module's output folder, after
 * javac, as IntelliJ's build does (its {@code FormsInstrumenter}): each bound class gets {@code $$$setupUI$$$()} and
 * {@code $$$getRootComponent$$$()}, called from its constructors, made by JetBrains' {@link AsmCodeGenerator}. A form
 * without {@code bind-to-class} is left alone, and so is a class that already has {@code $$$setupUI$$$}, so running it
 * twice over the same output is harmless. When any form is bound, the form runtime ({@code com.intellij.uiDesigner.core})
 * is copied into the output, as IntelliJ's "Automatically copy form runtime classes to the output directory" does.
 * The form previewer ({@code jvm/form-previewer}) shares its {@link #platform()} and {@link #runtimeLocation()}.
 */
public final class FormCompiler {
    static final String SETUP_METHOD = AsmCodeGenerator.SETUP_METHOD_NAME;
    static final String RUNTIME_PACKAGE = "com/intellij/uiDesigner/core/";

    enum Kind {
        ERROR("error"),
        WARNING("warning");

        final String label;

        Kind(String label) {
            this.label = label;
        }
    }

    /** One message about a form, at the line of the element it is about (the root's, else). */
    static final class Diagnostic {
        final File form;
        final int line;
        final Kind kind;
        final String message;

        Diagnostic(File form, int line, Kind kind, String message) {
            this.form = form;
            this.line = line;
            this.kind = kind;
            this.message = message == null ? "" : message.replace("\r\n", "\n").replace('\n', ' ').trim();
        }

        /** As javac writes its own: {@code path/Main.form:12: error: message}. */
        @Override
        public String toString() {
            return form.getPath() + ":" + line + ": " + kind.label + ": " + message;
        }
    }

    /** What a run did: its messages, the classes it instrumented and those it found instrumented already. */
    static final class Result {
        final List<Diagnostic> diagnostics = new ArrayList<>();
        final List<String> instrumented = new ArrayList<>();
        final List<String> alreadyInstrumented = new ArrayList<>();
        boolean runtimeCopied;

        int count(Kind kind) {
            int count = 0;
            for (Diagnostic diagnostic : diagnostics) {
                if (diagnostic.kind == kind) {
                    count++;
                }
            }
            return count;
        }
    }

    private final File output;
    private final List<File> classpath;
    private final List<File> sourceRoots;

    /**
     * @param output      the module's output folder, where javac wrote the bound classes
     * @param classpath   the module's compile classpath (its libraries, the outputs of the modules it needs)
     * @param sourceRoots the module's source roots and those of the modules it needs, where nested forms are found
     */
    FormCompiler(File output, List<File> classpath, List<File> sourceRoots) {
        this.output = output;
        this.classpath = classpath;
        this.sourceRoots = sourceRoots;
    }

    Result compile(List<File> forms) throws IOException {
        Result result = new Result();
        InstrumentationClassFinder finder = new InstrumentationClassFinder(platform(), urls(searchPath()));
        try {
            NestedForms nested = new NestedForms(finder);
            Map<String, File> boundBy = new HashMap<>();
            boolean anyBound = false;
            for (File form : forms) {
                anyBound |= compile(form, finder, nested, boundBy, result);
            }
            if (anyBound) {
                result.runtimeCopied = copyRuntime(output);
            }
        } finally {
            finder.releaseResources();
        }
        return result;
    }

    /** Instruments one form's bound class; true when the form names one. */
    private boolean compile(File form, InstrumentationClassFinder finder, NestedForms nested, Map<String, File> boundBy, Result result) {
        String text;
        try {
            text = new String(Files.readAllBytes(form.toPath()), StandardCharsets.UTF_8);
        } catch (IOException e) {
            result.diagnostics.add(new Diagnostic(form, 1, Kind.ERROR, "Cannot read form file: " + e.getMessage()));
            return false;
        }
        if (text.startsWith("﻿")) {
            text = text.substring(1);
        }
        FormElements elements = FormElements.scan(text);
        int rootLine = elements.lineOf(null);
        LwRootContainer root;
        try {
            root = Utils.getRootContainer(text, new AsmClassPropertiesProvider(finder));
        } catch (AlienFormFileException e) {
            return false; // not an IntelliJ form
        } catch (UnexpectedFormElementException | UIDesignerException e) {
            result.diagnostics.add(new Diagnostic(form, rootLine, Kind.ERROR, e.getMessage()));
            return false;
        } catch (Exception e) {
            SAXParseException parse = cause(e, SAXParseException.class);
            int line = parse != null && parse.getLineNumber() > 0 ? parse.getLineNumber() : rootLine;
            String reason = parse != null ? parse.getMessage() : describe(e);
            result.diagnostics.add(new Diagnostic(form, line, Kind.ERROR, "Cannot process form file: " + reason));
            return false;
        }

        String classToBind = root.getClassToBind();
        if (classToBind == null || classToBind.isEmpty()) {
            return false; // IntelliJ compiles only bound forms
        }
        File classFile = classFile(output, classToBind);
        if (classFile == null) {
            result.diagnostics.add(new Diagnostic(form, rootLine, Kind.ERROR, "Class to bind does not exist: " + classToBind));
            return true;
        }
        File other = boundBy.get(classToBind);
        if (other != null) {
            result.diagnostics.add(new Diagnostic(form, rootLine, Kind.WARNING,
                "The form is bound to the class " + classToBind + ". Another form " + other.getPath() + " is also bound to this class"));
            return true;
        }
        boundBy.put(classToBind, form);

        try {
            byte[] original = Files.readAllBytes(classFile.toPath());
            if (hasMethod(original, SETUP_METHOD)) {
                result.alreadyInstrumented.add(classToBind);
                return true;
            }
            ClassReader reader = new FailSafeClassReader(original);
            int flags = InstrumenterClassWriter.getAsmClassWriterFlags(InstrumenterClassWriter.getClassFileVersion(reader));
            InstrumenterClassWriter writer = new InstrumenterClassWriter(reader, flags, finder);
            AsmCodeGenerator generator = new AsmCodeGenerator(root, finder, nested, false, false, writer);
            byte[] patched = generator.patchClass(reader);
            for (FormErrorInfo warning : generator.getWarnings()) {
                result.diagnostics.add(new Diagnostic(form, elements.lineOf(warning.getComponentId()), Kind.WARNING, warning.getErrorMessage()));
            }
            FormErrorInfo[] errors = generator.getErrors();
            for (FormErrorInfo error : errors) {
                result.diagnostics.add(new Diagnostic(form, elements.lineOf(error.getComponentId()), Kind.ERROR, error.getErrorMessage()));
            }
            if (patched != null && errors.length == 0) {
                Files.write(classFile.toPath(), patched);
                result.instrumented.add(classToBind);
            }
        } catch (Exception e) {
            result.diagnostics.add(new Diagnostic(form, rootLine, Kind.ERROR, "Forms instrumentation failed: " + describe(e)));
        }
        return true;
    }

    /** Where the generator looks for classes, as IntelliJ's build has it: the output, the compile classpath, the form
     *  runtime, then the source roots (for resources such as bundles and icons). */
    private List<File> searchPath() {
        Set<File> path = new LinkedHashSet<>();
        path.add(output);
        path.addAll(classpath);
        File runtime = runtimeLocation();
        if (runtime != null) {
            path.add(runtime);
        }
        path.addAll(sourceRoots);
        return new ArrayList<>(path);
    }

    /** The platform classes of the JDK this runs on: its jrt image (9 and later), else its boot classpath (8). */
    public static URL[] platform() throws MalformedURLException {
        String version = System.getProperty("java.specification.version", "");
        if (!version.startsWith("1.")) {
            return new URL[] {InstrumentationClassFinder.createJDKPlatformUrl(System.getProperty("java.home"))};
        }
        List<File> boot = new ArrayList<>();
        for (String entry : System.getProperty("sun.boot.class.path", "").split(File.pathSeparator)) {
            if (!entry.isEmpty() && new File(entry).exists()) {
                boot.add(new File(entry));
            }
        }
        return urls(boot);
    }

    private static URL[] urls(List<File> files) throws MalformedURLException {
        List<URL> urls = new ArrayList<>();
        for (File file : files) {
            urls.add(file.toURI().toURL());
        }
        return urls.toArray(new URL[0]);
    }

    /** A bound class's file in the output, trying {@code a.b.Outer.Inner} as {@code a/b/Outer$Inner} in turn. */
    static File classFile(File root, String className) {
        String name = className.replace('.', '/');
        while (true) {
            File candidate = new File(root, name + ".class");
            if (candidate.isFile()) {
                return candidate;
            }
            int slash = name.lastIndexOf('/');
            if (slash <= 0) {
                return null;
            }
            name = name.substring(0, slash) + '$' + name.substring(slash + 1);
        }
    }

    static boolean hasMethod(byte[] classBytes, final String method) {
        final boolean[] found = {false};
        new ClassReader(classBytes).accept(new ClassVisitor(Opcodes.API_VERSION) {
            @Override
            public MethodVisitor visitMethod(int access, String name, String descriptor, String signature, String[] exceptions) {
                if (name.equals(method)) {
                    found[0] = true;
                }
                return null;
            }
        }, ClassReader.SKIP_CODE | ClassReader.SKIP_DEBUG | ClassReader.SKIP_FRAMES);
        return found[0];
    }

    /** The jar (or folder) the form runtime is loaded from here. */
    public static File runtimeLocation() {
        try {
            URL location = GridConstraints.class.getProtectionDomain().getCodeSource().getLocation();
            return new File(location.toURI());
        } catch (URISyntaxException | RuntimeException e) {
            return null;
        }
    }

    /** Copies the form runtime's classes into an output folder, writing only those that differ; true when any was. */
    static boolean copyRuntime(File output) throws IOException {
        File runtime = runtimeLocation();
        if (runtime == null) {
            throw new IOException("The form runtime (" + RUNTIME_PACKAGE + ") was not found");
        }
        boolean wrote = false;
        if (runtime.isDirectory()) {
            File[] classes = new File(runtime, RUNTIME_PACKAGE).listFiles();
            for (File file : classes == null ? new File[0] : classes) {
                if (file.getName().endsWith(".class")) {
                    wrote |= write(new File(output, RUNTIME_PACKAGE + file.getName()), Files.readAllBytes(file.toPath()));
                }
            }
            return wrote;
        }
        try (JarFile jar = new JarFile(runtime)) {
            Enumeration<JarEntry> entries = jar.entries();
            while (entries.hasMoreElements()) {
                JarEntry entry = entries.nextElement();
                String name = entry.getName();
                if (!entry.isDirectory() && name.startsWith(RUNTIME_PACKAGE) && name.endsWith(".class") && name.indexOf('/', RUNTIME_PACKAGE.length()) < 0) {
                    try (InputStream in = jar.getInputStream(entry)) {
                        wrote |= write(new File(output, name), readAll(in));
                    }
                }
            }
        }
        return wrote;
    }

    private static boolean write(File target, byte[] bytes) throws IOException {
        if (target.isFile() && Arrays.equals(Files.readAllBytes(target.toPath()), bytes)) {
            return false;
        }
        File parent = target.getParentFile();
        if (parent != null) {
            Files.createDirectories(parent.toPath());
        }
        Files.write(target.toPath(), bytes);
        return true;
    }

    private static byte[] readAll(InputStream in) throws IOException {
        ByteArrayOutputStream bytes = new ByteArrayOutputStream();
        byte[] buffer = new byte[8192];
        for (int read; (read = in.read(buffer)) > 0; ) {
            bytes.write(buffer, 0, read);
        }
        return bytes.toByteArray();
    }

    private static <T extends Throwable> T cause(Throwable error, Class<T> type) {
        for (Throwable at = error; at != null; at = at.getCause()) {
            if (type.isInstance(at)) {
                return type.cast(at);
            }
        }
        return null;
    }

    private static String describe(Throwable error) {
        String message = error.getMessage();
        return message == null || message.isEmpty() ? error.getClass().getName() : message;
    }

    /** The forms a form nests ({@code <nested-form form-file="pkg/Inner.form"/>}): from the source roots, else from
     *  the classpath, as IntelliJ's build finds them. */
    private final class NestedForms implements NestedFormLoader {
        private final InstrumentationClassFinder finder;
        private final Map<String, LwRootContainer> cache = new HashMap<>();

        NestedForms(InstrumentationClassFinder finder) {
            this.finder = finder;
        }

        @Override
        public LwRootContainer loadForm(String formFileName) throws Exception {
            LwRootContainer cached = cache.get(formFileName);
            if (cached != null) {
                return cached;
            }
            String relative = formFileName.replace('\\', '/');
            for (File root : sourceRoots) {
                File file = new File(root, relative);
                if (file.isFile()) {
                    try (InputStream in = new FileInputStream(file)) {
                        return load(formFileName, in);
                    }
                }
            }
            InputStream fromClasspath = null;
            try {
                fromClasspath = finder.getResourceAsStream(relative);
            } catch (IOException ignored) {
                // not on the classpath either
            }
            if (fromClasspath != null) {
                try (InputStream in = fromClasspath) {
                    return load(formFileName, in);
                }
            }
            throw new Exception("Cannot find nested form file " + formFileName);
        }

        private LwRootContainer load(String name, InputStream in) throws Exception {
            LwRootContainer container = Utils.getRootContainer(in, null);
            cache.put(name, container);
            return container;
        }

        @Override
        public String getClassToBindName(LwRootContainer container) {
            String className = container.getClassToBind();
            List<File> outputs = new ArrayList<>();
            outputs.add(output);
            outputs.addAll(classpath);
            for (File root : outputs) {
                if (root.isDirectory()) {
                    File found = classFile(root, className);
                    if (found != null) {
                        String relative = root.toURI().relativize(found.toURI()).getPath();
                        return relative.substring(0, relative.length() - ".class".length()).replace('/', '.');
                    }
                }
            }
            return className;
        }
    }
}
