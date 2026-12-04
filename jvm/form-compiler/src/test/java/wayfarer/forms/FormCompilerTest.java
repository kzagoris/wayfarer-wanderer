package wayfarer.forms;

import static org.junit.jupiter.api.Assertions.assertArrayEquals;
import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertFalse;
import static org.junit.jupiter.api.Assertions.assertNotNull;
import static org.junit.jupiter.api.Assertions.assertTrue;

import java.awt.BorderLayout;
import java.awt.Component;
import java.awt.FlowLayout;
import java.awt.GridBagLayout;
import java.awt.event.MouseEvent;
import java.awt.event.MouseListener;
import java.io.ByteArrayOutputStream;
import java.io.File;
import java.io.IOException;
import java.io.PrintStream;
import java.lang.reflect.Field;
import java.net.URL;
import java.net.URLClassLoader;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.Path;
import java.nio.file.StandardCopyOption;
import java.util.ArrayList;
import java.util.List;
import java.util.concurrent.CompletableFuture;
import java.util.concurrent.TimeUnit;
import java.util.stream.Stream;
import javax.swing.JButton;
import javax.swing.JComboBox;
import javax.swing.JPanel;
import javax.swing.JTextField;
import javax.tools.JavaCompiler;
import javax.tools.ToolProvider;
import org.junit.jupiter.api.Test;
import org.junit.jupiter.api.io.TempDir;

/** The compiler over fixture forms (src/test/fixtures), compiled with javac first as the build does. */
class FormCompilerTest {
    private static final Path FIXTURES = Path.of(System.getProperty("wayfarer.formFixtures"));

    @TempDir
    Path temp;

    /** A fixture copied to {@code src/}, its Java compiled to {@code out/}. */
    private record Project(Path src, Path out) {
        File form(String name) {
            return src.resolve(name).toFile();
        }

        byte[] classBytes(String name) throws IOException {
            return Files.readAllBytes(out.resolve(name + ".class"));
        }
    }

    private record Run(int exitCode, String out, String err) {
        List<String> errLines() {
            return err.lines().toList();
        }
    }

    private Project project(String fixture) throws IOException {
        Path src = temp.resolve(fixture + " project").resolve("src");
        Path out = temp.resolve(fixture + " project").resolve("out");
        Files.createDirectories(out);
        Path from = FIXTURES.resolve(fixture);
        List<String> sources = new ArrayList<>();
        try (Stream<Path> files = Files.walk(from)) {
            for (Path file : files.filter(Files::isRegularFile).toList()) {
                Path target = src.resolve(from.relativize(file).toString());
                Files.createDirectories(target.getParent());
                Files.copy(file, target, StandardCopyOption.REPLACE_EXISTING);
                if (target.toString().endsWith(".java")) {
                    sources.add(target.toString());
                }
            }
        }
        JavaCompiler javac = ToolProvider.getSystemJavaCompiler();
        List<String> arguments = new ArrayList<>(List.of("-g", "-d", out.toString()));
        arguments.addAll(sources);
        assertEquals(0, javac.run(null, null, null, arguments.toArray(String[]::new)), "javac failed on " + fixture);
        return new Project(src, out);
    }

    private static Run compile(Project project, File... forms) {
        List<String> arguments = new ArrayList<>(List.of("--output", project.out.toString(), "--source-root", project.src.toString()));
        for (File form : forms) {
            arguments.add(form.toString());
        }
        ByteArrayOutputStream out = new ByteArrayOutputStream();
        ByteArrayOutputStream err = new ByteArrayOutputStream();
        int code = FormCompilerMain.run(arguments.toArray(String[]::new),
            new PrintStream(out, true, StandardCharsets.UTF_8), new PrintStream(err, true, StandardCharsets.UTF_8));
        return new Run(code, out.toString(StandardCharsets.UTF_8), err.toString(StandardCharsets.UTF_8));
    }

    /** Loads the output's classes on their own, with only the platform's classes beside them, as {@code java -cp out}. */
    private static URLClassLoader loader(Project project) throws IOException {
        return new URLClassLoader(new URL[] {project.out.toUri().toURL()}, ClassLoader.getPlatformClassLoader());
    }

    private static Object field(Object target, String name) throws ReflectiveOperationException {
        Field field = target.getClass().getDeclaredField(name);
        field.setAccessible(true);
        return field.get(target);
    }

    private static int lineOf(File form, String text) throws IOException {
        List<String> lines = Files.readAllLines(form.toPath(), StandardCharsets.UTF_8);
        for (int i = 0; i < lines.size(); i++) {
            if (lines.get(i).contains(text)) {
                return i + 1;
            }
        }
        throw new AssertionError(text + " is not in " + form);
    }

    @Test
    void theLectureFormRunsItsConstructorWithItsFieldsSet() throws Exception {
        Project project = project("grid");
        Run run = compile(project, project.form("Main.form"));
        assertEquals(0, run.exitCode(), run.err());
        assertEquals("", run.err());
        assertTrue(FormCompiler.hasMethod(project.classBytes("Main"), "$$$setupUI$$$"));
        assertTrue(FormCompiler.hasMethod(project.classBytes("Main"), "$$$getRootComponent$$$"));
        assertTrue(Files.isRegularFile(project.out.resolve("com/intellij/uiDesigner/core/GridLayoutManager.class")));
        assertTrue(Files.isRegularFile(project.out.resolve("com/intellij/uiDesigner/core/GridConstraints.class")));
        assertTrue(Files.isRegularFile(project.out.resolve("com/intellij/uiDesigner/core/Spacer.class")));

        try (URLClassLoader loader = loader(project)) {
            Object main = loader.loadClass("Main").getConstructor().newInstance();
            JPanel panel = (JPanel) field(main, "panel1");
            JTextField results = (JTextField) field(main, "results");
            JButton runMe = (JButton) field(main, "runMe");
            assertEquals("com.intellij.uiDesigner.core.GridLayoutManager", panel.getLayout().getClass().getName());
            assertEquals(loader, panel.getLayout().getClass().getClassLoader(), "the copied runtime, not the compiler's");
            assertEquals("Run Me", runMe.getText());
            assertEquals(List.of(results, runMe), List.of(panel.getComponents()));
            for (MouseListener listener : runMe.getMouseListeners()) {
                listener.mouseClicked(new MouseEvent(runMe, MouseEvent.MOUSE_CLICKED, 0, 0, 1, 1, 1, false));
            }
            assertEquals("Hello World", results.getText(), "the constructor's listener runs on the form's fields");
        }
    }

    @Test
    void instrumentingTwiceChangesNothing() throws Exception {
        Project project = project("grid");
        assertEquals(0, compile(project, project.form("Main.form")).exitCode());
        byte[] once = project.classBytes("Main");
        Run again = compile(project, project.form("Main.form"));
        assertEquals(0, again.exitCode(), again.err());
        assertArrayEquals(once, project.classBytes("Main"));
        try (URLClassLoader loader = loader(project)) {
            assertNotNull(field(loader.loadClass("Main").getConstructor().newInstance(), "results"));
        }
    }

    @Test
    void borderFlowAndGridBagLayouts() throws Exception {
        Project border = project("border");
        assertEquals(0, compile(border, border.form("BorderForm.form")).exitCode());
        try (URLClassLoader loader = loader(border)) {
            Object form = loader.loadClass("shapes.BorderForm").getConstructor().newInstance();
            JPanel panel = (JPanel) field(form, "contentPane");
            BorderLayout layout = (BorderLayout) panel.getLayout();
            assertEquals(4, layout.getHgap());
            assertEquals(field(form, "body"), layout.getLayoutComponent(BorderLayout.CENTER));
            assertEquals(field(form, "ok"), layout.getLayoutComponent(BorderLayout.SOUTH));
            assertEquals("Title — ×", ((javax.swing.JLabel) field(form, "title")).getText());
        }

        Project flow = project("flow");
        assertEquals(0, compile(flow, flow.form("FlowForm.form")).exitCode());
        try (URLClassLoader loader = loader(flow)) {
            Object form = loader.loadClass("FlowForm").getConstructor().newInstance();
            JPanel panel = (JPanel) field(form, "contentPane");
            assertTrue(panel.getLayout() instanceof FlowLayout);
            assertEquals(List.of(field(form, "first"), field(form, "second")), List.of(panel.getComponents()));
        }

        Project gridBag = project("gridbag");
        assertEquals(0, compile(gridBag, gridBag.form("GridBagForm.form")).exitCode());
        try (URLClassLoader loader = loader(gridBag)) {
            Object form = loader.loadClass("GridBagForm").getConstructor().newInstance();
            JPanel panel = (JPanel) field(form, "contentPane");
            GridBagLayout layout = (GridBagLayout) panel.getLayout();
            assertEquals(1.0, layout.getConstraints((Component) field(form, "nameField")).weightx);
            assertEquals(1, layout.getConstraints((Component) field(form, "nameField")).gridx);
        }
    }

    @Test
    void aComboBoxGetsItsItems() throws Exception {
        Project project = project("combo");
        assertEquals(0, compile(project, project.form("TempConverter.form")).exitCode());
        try (URLClassLoader loader = loader(project)) {
            JComboBox<?> direction = (JComboBox<?>) field(loader.loadClass("TempConverter").getConstructor().newInstance(), "direction");
            assertEquals(2, direction.getItemCount());
            assertEquals("Celsius → Fahrenheit", direction.getItemAt(0));
            assertEquals("Fahrenheit → Celsius", direction.getItemAt(1));
        }
    }

    @Test
    void aNestedFormIsFoundInTheSourceRoots() throws Exception {
        Project project = project("nested");
        Run run = compile(project, project.form("inner/Inner.form"), project.form("Outer.form"));
        assertEquals(0, run.exitCode(), run.err());
        try (URLClassLoader loader = loader(project)) {
            Object outer = loader.loadClass("Outer").getConstructor().newInstance();
            Object inner = field(outer, "inner");
            assertNotNull(inner);
            JPanel panel = (JPanel) field(outer, "contentPane");
            assertEquals(field(inner, "root"), panel.getComponent(0));
            assertEquals("Inside", ((javax.swing.JLabel) field(inner, "caption")).getText());
        }
    }

    @Test
    void aMissingFieldIsAnErrorAtItsElementsLine() throws Exception {
        Project project = project("missing-field");
        File form = project.form("Main.form");
        byte[] before = project.classBytes("Main");
        Run run = compile(project, form);
        assertEquals(1, run.exitCode());
        int line = lineOf(form, "binding=\"results\"");
        String first = run.errLines().get(0);
        assertTrue(first.startsWith(form.getPath() + ":" + line + ": error: "), first);
        assertTrue(first.contains("results"), first);
        assertEquals("1 error", run.errLines().get(run.errLines().size() - 1));
        assertArrayEquals(before, project.classBytes("Main"), "a form with errors leaves its class as javac wrote it");
    }

    @Test
    void aMissingBoundClassIsAnErrorAtTheFormsLine() throws Exception {
        Project project = project("missing-class");
        File form = project.form("Main.form");
        Run run = compile(project, form);
        assertEquals(1, run.exitCode());
        assertEquals(form.getPath() + ":2: error: Class to bind does not exist: Nowhere", run.errLines().get(0));
    }

    @Test
    void aFormWithoutABoundClassIsLeftAlone() throws Exception {
        Project project = project("unbound");
        Run run = compile(project, project.form("Loose.form"));
        assertEquals(0, run.exitCode(), run.err());
        assertEquals("", run.err());
        assertFalse(Files.exists(project.out.resolve("com/intellij/uiDesigner/core")), "no bound form, no runtime");
        assertFalse(FormCompiler.hasMethod(project.classBytes("Main"), "$$$setupUI$$$"));
    }

    @Test
    void withoutNamedFormsEveryFormUnderTheSourceRootsIsCompiled() throws Exception {
        Project project = project("nested");
        Run run = compile(project);
        assertEquals(0, run.exitCode(), run.err());
        assertTrue(FormCompiler.hasMethod(project.classBytes("Outer"), "$$$setupUI$$$"));
        assertTrue(FormCompiler.hasMethod(project.classBytes("inner/Inner"), "$$$setupUI$$$"));
    }

    @Test
    void theElementsAreFoundAtTheirLinesAndColumns() {
        String text = "<?xml version=\"1.0\"?>\r\n<form bind-to-class=\"A\">\n  <!-- <component id=\"x\"/> -->\n"
            + "  <grid id=\"1\"\n    binding=\"p\">\n    <component class='a' id='2'/>\n    <component class='b' id=\"a&#49;b&#x32;c\"/>\n  </grid>\n</form>\n";
        FormElements elements = FormElements.scan(text);
        assertEquals(List.of("form", "grid", "component", "component"), elements.elements().stream().map(e -> e.name).toList());
        assertEquals(2, elements.lineOf(null));
        assertEquals(4, elements.lineOf("1"));
        assertEquals(3, elements.byId("1").column);
        assertEquals(6, elements.lineOf("2"));
        assertEquals(5, elements.byId("2").column);
        assertEquals(2, elements.byId("2").depth);
        assertEquals(7, elements.lineOf("a1b2c"), "XML character references in id are decoded");
        assertEquals(2, elements.lineOf("x"), "a commented-out element is not one");
    }

    /** As the build runs it: its own process, the arguments in a file, paths with spaces and non-ASCII names. */
    @Test
    void theProcessReadsItsArgumentsFromAFile() throws Exception {
        Project project = project("grid");
        Path arguments = temp.resolve("form arguments.txt");
        Files.write(arguments, List.of("--output", project.out.toString(), "--classpath", "", "--source-root", project.src.toString(),
            project.form("Main.form").toString()), StandardCharsets.UTF_8);
        ProcessOutput run = runProcess(arguments);
        assertEquals(0, run.exitCode, run.output);
        assertTrue(FormCompiler.hasMethod(project.classBytes("Main"), "$$$setupUI$$$"));

        // Non-ASCII diagnostic paths stay UTF-8 even if the JVM's default file.encoding is ASCII.
        Path missing = Files.writeString(project.src.resolve("Φόρμα — Main.form"),
            "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n"
                + "<form xmlns=\"http://www.intellij.com/uidesigner/form/\" version=\"1\" bind-to-class=\"MissingClass\"/>\n",
            StandardCharsets.UTF_8);
        Path missingArgs = temp.resolve("missing arguments.txt");
        Files.write(missingArgs, List.of("--output", project.out.toString(), "--source-root", project.src.toString(), missing.toString()), StandardCharsets.UTF_8);
        ProcessOutput error = runProcess(missingArgs, "-Dfile.encoding=US-ASCII");
        assertEquals(1, error.exitCode, error.output);
        assertTrue(error.output.contains(missing + ":2: error: Class to bind does not exist: MissingClass"), error.output);
    }

    private static final class ProcessOutput {
        final int exitCode;
        final String output;

        ProcessOutput(int exitCode, String output) {
            this.exitCode = exitCode;
            this.output = output;
        }
    }

    private static ProcessOutput runProcess(Path arguments, String... extraVmOptions) throws Exception {
        String java = Path.of(System.getProperty("java.home"), "bin", "java").toString();
        List<String> command = new ArrayList<>();
        command.add(java);
        command.add("-Djava.awt.headless=true");
        for (String option : extraVmOptions) {
            command.add(option);
        }
        command.add("-cp");
        command.add(System.getProperty("wayfarer.formCompilerClasspath"));
        command.add("wayfarer.forms.FormCompilerMain");
        command.add("@" + arguments);
        Process process = new ProcessBuilder(command).redirectErrorStream(true).start();
        CompletableFuture<String> drained = CompletableFuture.supplyAsync(() -> {
            try {
                return new String(process.getInputStream().readAllBytes(), StandardCharsets.UTF_8);
            } catch (IOException e) {
                return e.toString();
            }
        });
        boolean finished = process.waitFor(60, TimeUnit.SECONDS);
        if (!finished) {
            process.destroyForcibly();
            process.waitFor(5, TimeUnit.SECONDS);
        }
        String output = drained.get(10, TimeUnit.SECONDS);
        assertTrue(finished, "form-compiler timed out:\n" + output);
        return new ProcessOutput(process.exitValue(), output);
    }
}
