package wayfarer.preview;

import com.intellij.compiler.instrumentation.InstrumentationClassFinder;
import com.intellij.compiler.instrumentation.InstrumenterClassWriter;
import com.intellij.uiDesigner.compiler.AsmCodeGenerator;
import com.intellij.uiDesigner.compiler.FormErrorInfo;
import com.intellij.uiDesigner.compiler.NestedFormLoader;
import com.intellij.uiDesigner.core.GridConstraints;
import com.intellij.uiDesigner.lw.AsmClassPropertiesProvider;
import com.intellij.uiDesigner.lw.LwComponent;
import com.intellij.uiDesigner.lw.LwContainer;
import com.intellij.uiDesigner.lw.LwNestedForm;
import com.intellij.uiDesigner.lw.LwRootContainer;
import java.io.ByteArrayInputStream;
import java.io.File;
import java.io.IOException;
import java.io.InputStream;
import java.io.StringReader;
import java.net.MalformedURLException;
import java.net.URISyntaxException;
import java.net.URL;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.Path;
import java.util.ArrayList;
import java.util.HashMap;
import java.util.HashSet;
import java.util.LinkedHashMap;
import java.util.LinkedHashSet;
import java.util.List;
import java.util.Map;
import java.util.Set;
import javax.lang.model.SourceVersion;
import org.jdom.Document;
import org.jdom.Element;
import org.jdom.JDOMException;
import org.jdom.input.JDOMParseException;
import org.jdom.input.SAXBuilder;
import org.jetbrains.org.objectweb.asm.ClassReader;
import org.jetbrains.org.objectweb.asm.ClassWriter;
import org.jetbrains.org.objectweb.asm.MethodVisitor;
import org.jetbrains.org.objectweb.asm.Opcodes;
import org.xml.sax.SAXParseException;
import wayfarer.forms.FormCompiler;
import wayfarer.forms.FormElements;

/**
 * Compiles a form's text into the classes its preview is drawn from, never touching the class the form is bound to.
 * Each form (the drawn one, and each form a {@code <nested-form>} names) becomes a <em>stand-in</em> class with one
 * public field per component, the component's own binding where it has a usable one and {@code wayfarer$N} where it
 * has none, and JetBrains' {@link AsmCodeGenerator} adds {@code $$$setupUI$$$()} to it as it does to a bound class, with
 * custom creation ignored, so {@code createUIComponents()} and the bound class's constructor and listeners never run.
 * A component whose class is not on the module's classpath (not built yet, or misspelt), or is not a JComponent, is
 * created as a {@link FormPlaceholder} labelled with its class; so is a nested form that is not found.
 */
final class FormStandIns {
    static final String FORM_NAMESPACE = "http://www.intellij.com/uidesigner/form/";
    /** The stand-ins' package: not one a module's own classes are in. */
    private static final String PACKAGE = "wayfarer/standin/";
    private static final String TOP = PACKAGE + "Form";
    private static final String SYNTHETIC = "wayfarer$";
    private static final String PLACEHOLDER = "wayfarer/preview/FormPlaceholder";
    private static final String JCOMPONENT = "javax.swing.JComponent";
    /** Maximum size in bytes read for a nested form file from disk or the classpath. */
    private static final long MAX_FORM_BYTES = 4L * 1024 * 1024;

    /** The component elements of a form, and the class each container element stands for when it names none. */
    private static final Map<String, String> DEFAULT_CLASSES = Map.of(
        "grid", "javax.swing.JPanel",
        "xy", "javax.swing.JPanel",
        "scrollpane", "javax.swing.JScrollPane",
        "tabbedpane", "javax.swing.JTabbedPane",
        "splitpane", "javax.swing.JSplitPane",
        "toolbar", "javax.swing.JToolBar");
    private static final Set<String> COMPONENTS = Set.of(
        "component", "grid", "xy", "scrollpane", "tabbedpane", "splitpane", "toolbar", "nested-form", "hspacer", "vspacer");

    /** A component of the drawn form, in pre-order: its element in the text (null when not found), the stand-in's
     *  field that holds it, and whether it is a nested form (whose field holds the nested stand-in). */
    record Part(FormElements.Element element, String field, boolean nested) {
    }

    /**
     * The drawn form compiled: its stand-in's class name, every class the drawing loads (the stand-ins, the
     * placeholders), its components in pre-order, what it is drawn without, its design size (the root's
     * {@code <xy width height>}, 0 where it has none), and the module's own component classes it creates.
     */
    record Compiled(String className, Map<String, byte[]> classes, List<Part> parts, List<Wire.Note> notes,
                    int width, int height, Set<String> projectClasses) {
    }

    /** Why a form was not compiled: an error at a place in its text, or nothing to draw. */
    static final class Failure extends Exception {
        private static final long serialVersionUID = 1L;
        final boolean nothing;
        final Integer line;
        final Integer column;

        Failure(String message, boolean nothing, Integer line, Integer column) {
            super(message);
            this.nothing = nothing;
            this.line = line;
            this.column = column;
        }
    }

    private final Finder finder;

    FormStandIns() {
        finder = new Finder(platform(), searchPath());
    }

    /**
     * Compiles a form's text. {@code openPath} is the open form's real path on disk (or null when unsaved/virtual),
     * seeded into cycle detection so a form referencing itself cannot read stale disk content; {@code roots} are the
     * folders nested forms are looked for in (then the classpath); {@code failed} names the module's component classes
     * that failed while drawn, each with why, to draw as placeholders.
     */
    Compiled compile(String text, Path openPath, List<Path> roots, Map<String, String> failed) throws Failure {
        Document document = parse(text);
        FormElements elements = FormElements.scan(text);
        Element form = document.getRootElement();
        if (!"form".equals(form.getName()) || !FORM_NAMESPACE.equals(form.getNamespaceURI())) {
            throw new Failure("This is not an IntelliJ GUI Designer form (its root is not <form xmlns=\"" + FORM_NAMESPACE + "\">), so there is nothing to draw.", true, null, null);
        }
        Run run = new Run(elements, openPath, roots, failed);
        try {
            Unit top = run.unit(document, TOP, null);
            if (top.root.getComponentCount() == 0) {
                throw new Failure("The form has no components: there is nothing to draw.", true, null, null);
            }
            List<Part> parts = new ArrayList<>();
            int width;
            int height;
            if (top.forwardedId != null) {
                parts.add(new Part(elements.byId(top.forwardedId), null, false));
                width = top.width;
                height = top.height;
            } else {
                LwComponent rootComponent = (LwComponent) top.root.getComponent(0);
                collect(rootComponent, elements, parts);
                width = rootComponent.getBounds().width;
                height = rootComponent.getBounds().height;
            }
            return new Compiled(top.className.replace('/', '.'), Map.copyOf(run.memory), List.copyOf(parts), List.copyOf(run.notes),
                width, height, Set.copyOf(run.projectClasses));
        } catch (UnitFailure error) {
            FormElements.Element at = error.componentId != null ? elements.byId(error.componentId) : null;
            at = at != null ? at : elements.root();
            throw new Failure(error.getMessage(), false, at != null ? at.line : null, at != null ? at.column + 1 : null);
        }
    }

    /** Lets the classpath's jars go and forgets the classes read, so a rebuilt module is read again next time. */
    void release() {
        finder.memory = Map.of();
        finder.releaseClasspathResources();
    }

    private static void collect(LwComponent component, FormElements elements, List<Part> parts) {
        parts.add(new Part(elements.byId(component.getId()), component.getBinding(), component instanceof LwNestedForm));
        if (component instanceof LwContainer container) {
            for (int i = 0; i < container.getComponentCount(); i++) {
                collect((LwComponent) container.getComponent(i), elements, parts);
            }
        }
    }

    /** The text read as XML, as the forms compiler reads it (its SAXBuilder): no DTD, no external entities. */
    @SuppressWarnings("deprecation")
    private static Document parse(String text) throws Failure {
        SAXBuilder builder = new SAXBuilder();
        builder.setFeature("http://apache.org/xml/features/disallow-doctype-decl", true);
        builder.setFeature("http://xml.org/sax/features/external-general-entities", false);
        builder.setFeature("http://xml.org/sax/features/external-parameter-entities", false);
        try {
            return builder.build(new StringReader(text));
        } catch (JDOMParseException error) {
            SAXParseException cause = cause(error, SAXParseException.class);
            String message = cause != null && cause.getMessage() != null ? cause.getMessage() : error.getMessage();
            int line = error.getLineNumber();
            int column = error.getColumnNumber();
            throw new Failure(message, false, line > 0 ? line : null, line > 0 && column > 0 ? column : null);
        } catch (JDOMException | IOException error) {
            throw new Failure("The form is not well-formed XML: " + describe(error), false, null, null);
        }
    }

    /** One form's stand-in: its class, the form as the compiler reads it, and optional root-nested forwarding. */
    private static final class Unit {
        final String className;
        final LwRootContainer root;
        final String forwardedId;
        final int width;
        final int height;

        Unit(String className, LwRootContainer root) {
            this(className, root, null, 0, 0);
        }

        Unit(String className, LwRootContainer root, String forwardedId, int width, int height) {
            this.className = className;
            this.root = root;
            this.forwardedId = forwardedId;
            this.width = width;
            this.height = height;
        }
    }

    /** A form the forms compiler or its reader would not take, with the id of the component it is about. */
    private static final class UnitFailure extends Exception {
        private static final long serialVersionUID = 1L;
        final String componentId;

        UnitFailure(String message, String componentId) {
            super(message);
            this.componentId = componentId;
        }
    }

    /** One compilation: the classes made, the notes said, and the nested forms read so far. */
    private final class Run implements NestedFormLoader {
        final FormElements elements;
        final List<Path> roots;
        final Map<String, String> failed;
        final Map<String, byte[]> memory = new LinkedHashMap<>();
        final List<Wire.Note> notes = new ArrayList<>();
        final Set<String> projectClasses = new LinkedHashSet<>();
        final Map<String, Unit> nested = new HashMap<>();
        final Map<String, String> nestedAliases = new HashMap<>();
        final Set<String> reading = new HashSet<>();
        final Map<String, String> placeholders = new HashMap<>();
        final AsmClassPropertiesProvider properties;
        int nestedCount;

        Run(FormElements elements, Path openPath, List<Path> roots, Map<String, String> failed) {
            this.elements = elements;
            this.roots = roots;
            this.failed = failed;
            this.properties = new AsmClassPropertiesProvider(finder);
            finder.memory = memory;
            if (openPath != null) {
                reading.add("file:" + openPath);
            }
        }

        /** A form's document made into its stand-in. {@code noteLine} is the line its notes are said at: null for the
         *  drawn form (each element's own), else that of the drawn form's {@code <nested-form>} it is drawn for. */
        Unit unit(Document document, String className, Integer noteLine) throws UnitFailure {
            Element form = document.getRootElement();
            Element rootChild = null;
            for (Element child : form.getChildren()) {
                if (COMPONENTS.contains(child.getName())) {
                    rootChild = child;
                    break;
                }
            }
            if (rootChild != null && "nested-form".equals(rootChild.getName())) {
                Integer line = noteLine != null ? noteLine : lineOf(rootChild);
                String file = rootChild.getAttributeValue("form-file");
                String why = nestedForm(file, line);
                if (why == null) {
                    Unit target = nested.get(nestedAliases.get(file.replace('\\', '/')));
                    int[] xy = xySize(rootChild);
                    LwComponent targetRoot = (LwComponent) target.root.getComponent(0);
                    int width = xy[0] > 0 ? xy[0] : targetRoot.getBounds().width;
                    int height = xy[1] > 0 ? xy[1] : targetRoot.getBounds().height;
                    return new Unit(target.className, target.root, rootChild.getAttributeValue("id"), width, height);
                }
            }
            form.setAttribute("bind-to-class", className.replace('/', '.'));
            Map<String, String> fields = new LinkedHashMap<>();
            boolean first = true;
            for (Element child : form.getChildren()) {
                if (COMPONENTS.contains(child.getName())) {
                    prepare(child, first, fields, noteLine);
                    first = false;
                }
            }
            memory.put(className, standIn(className, fields));
            LwRootContainer root = new LwRootContainer();
            try {
                root.read(form, properties);
            } catch (Exception error) {
                throw new UnitFailure("The form could not be read: " + describe(error), null);
            }
            if (root.getComponentCount() == 0) {
                return new Unit(className, root);
            }
            byte[] patched;
            AsmCodeGenerator generator;
            try {
                ClassReader reader = new ClassReader(memory.get(className));
                int flags = InstrumenterClassWriter.getAsmClassWriterFlags(InstrumenterClassWriter.getClassFileVersion(reader));
                InstrumenterClassWriter writer = new InstrumenterClassWriter(reader, flags, finder);
                generator = new AsmCodeGenerator(root, finder, this, true, false, writer);
                patched = generator.patchClass(reader);
            } catch (RuntimeException error) {
                throw new UnitFailure("The form could not be compiled: " + describe(error), null);
            }
            FormErrorInfo[] errors = generator.getErrors();
            if (errors.length > 0) {
                throw new UnitFailure(errors[0].getErrorMessage(), errors[0].getComponentId());
            }
            if (patched == null) {
                FormErrorInfo[] warnings = generator.getWarnings();
                throw new UnitFailure(warnings.length > 0 ? warnings[0].getErrorMessage() : "The form could not be compiled", null);
            }
            memory.put(className, patched);
            return new Unit(className, root);
        }

        /** A component element and those inside it made ready for the stand-in: each bound to a field of its own, a
         *  class that is not there swapped for a placeholder, a nested form read (or swapped too). */
        private void prepare(Element element, boolean root, Map<String, String> fields, Integer noteLine) throws UnitFailure {
            String kind = element.getName();
            Integer line = noteLine != null ? noteLine : lineOf(element);
            String descriptor = root ? "Ljavax/swing/JComponent;" : "Ljava/awt/Component;";
            if (kind.equals("nested-form")) {
                String file = element.getAttributeValue("form-file");
                String why = nestedForm(file, line);
                if (why == null) {
                    // JetBrains assigns the nested stand-in instance to this field even when <nested-form> is the root.
                    descriptor = "Ljava/lang/Object;";
                } else {
                    element.setName("component");
                    element.removeAttribute("form-file");
                    String name = file == null ? "nested form" : new File(file).getName();
                    element.setAttribute("class", placeholder(name));
                    notes.add(new Wire.Note(why, line));
                }
            } else if (!kind.equals("hspacer") && !kind.equals("vspacer")) {
                String declared = element.getAttributeValue("class");
                String className = declared != null ? declared : DEFAULT_CLASSES.get(kind);
                if (className != null) {
                    String why = failed.containsKey(className)
                        ? className + " failed while it was drawn (" + failed.get(className) + "), so it is drawn as a placeholder."
                        : missing(className);
                    if (why != null) {
                        // A scroll pane, tabbed pane, split pane or tool bar is filled in by the compiler as one: the
                        // standard class stands in for it. Any other component is a placeholder.
                        String standard = DEFAULT_CLASSES.get(kind);
                        boolean panel = kind.equals("component") || kind.equals("grid") || kind.equals("xy");
                        if (!panel && standard != null && !standard.equals(className)) {
                            element.setAttribute("class", standard);
                            notes.add(new Wire.Note(why.replace("as a placeholder", "as a " + standard.substring(standard.lastIndexOf('.') + 1)), line));
                        } else {
                            element.setAttribute("class", placeholder(simpleName(className)));
                            notes.add(new Wire.Note(why, line));
                        }
                    } else if (!className.startsWith("java.") && !className.startsWith("javax.")
                            && !className.startsWith("com.intellij.uiDesigner.")) {
                        projectClasses.add(className);
                    }
                }
            }
            String field = field(element.getAttributeValue("binding"), fields);
            element.setAttribute("binding", field);
            fields.put(field, descriptor);
            Element children = element.getChild("children", element.getNamespace());
            if (children != null) {
                for (Element child : children.getChildren()) {
                    if (COMPONENTS.contains(child.getName())) {
                        prepare(child, false, fields, noteLine);
                    }
                }
            }
        }

        /** Why a component class cannot be created here; null for one that can. */
        private String missing(String className) {
            try {
                InstrumentationClassFinder.PseudoClass type = finder.loadClass(className);
                if (!finder.loadClass(JCOMPONENT).isAssignableFrom(type)) {
                    return className + " is not a JComponent, so it is drawn as a placeholder.";
                }
                return null;
            } catch (ClassNotFoundException | IOException | RuntimeException error) {
                return className + " is not on the module's classpath, so it is drawn as a placeholder. Build the module, or check the class name.";
            }
        }

        /** The field a component is bound to: its own binding when that is a Java name no other component took, else
         *  the next {@code wayfarer$N}. */
        private String field(String binding, Map<String, String> fields) {
            if (binding != null && SourceVersion.isIdentifier(binding) && !SourceVersion.isKeyword(binding)
                    && !binding.startsWith(SYNTHETIC) && !fields.containsKey(binding)) {
                return binding;
            }
            for (int n = 0; ; n++) {
                if (!fields.containsKey(SYNTHETIC + n)) {
                    return SYNTHETIC + n;
                }
            }
        }

        /** A placeholder class labelled so, made once per label. */
        private String placeholder(String label) {
            String existing = placeholders.get(label);
            if (existing != null) {
                return existing;
            }
            String name = PACKAGE + "Placeholder" + placeholders.size();
            memory.put(name, placeholderClass(name, label));
            placeholders.put(label, name.replace('/', '.'));
            return name.replace('/', '.');
        }

        /** A resolved nested form: its canonical identity (for cycle detection and deduplication) and its text. */
        private record ResolvedForm(String identity, String text) {
        }

        /** Reads and compiles a form a {@code <nested-form>} names; null when it can be drawn, else why not. */
        private String nestedForm(String file, Integer line) throws UnitFailure {
            if (file == null || file.isBlank()) {
                return "A nested form names no form file, so it is drawn as a placeholder.";
            }
            String refKey = file.replace('\\', '/');
            if (nestedAliases.containsKey(refKey)) {
                return null;
            }
            String relative = safeRelativePath(refKey);
            if (relative == null) {
                return "The nested form " + file + " is outside the project's source roots, so it is drawn as a placeholder.";
            }
            ResolvedForm resolved = resolve(relative);
            if (resolved == null) {
                return "The nested form " + file + " was not found, so it is drawn as a placeholder.";
            }
            String identity = resolved.identity();
            if (nested.containsKey(identity)) {
                nestedAliases.put(refKey, identity);
                return null;
            }
            if (reading.contains(identity)) {
                return "The nested form " + file + " nests itself, so it is drawn as a placeholder.";
            }
            if (resolved.text() == null) {
                return "The nested form " + file + " is too large to draw, so it is drawn as a placeholder.";
            }
            reading.add(identity);
            try {
                Document document;
                try {
                    document = parse(resolved.text());
                } catch (Failure error) {
                    return "The nested form " + file + " is not well-formed XML (" + error.getMessage() + "), so it is drawn as a placeholder.";
                }
                Element form = document.getRootElement();
                if (!"form".equals(form.getName()) || !FORM_NAMESPACE.equals(form.getNamespaceURI())) {
                    return "The nested form " + file + " is not an IntelliJ GUI Designer form, so it is drawn as a placeholder.";
                }
                String className = PACKAGE + "Nested" + nestedCount++;
                Unit unit;
                try {
                    unit = unit(document, className, line);
                } catch (UnitFailure error) {
                    memory.remove(className);
                    return "The nested form " + file + " could not be drawn (" + error.getMessage() + "), so it is drawn as a placeholder.";
                }
                if (unit.root.getComponentCount() == 0) {
                    memory.remove(className);
                    return "The nested form " + file + " has no components, so it is drawn as a placeholder.";
                }
                nested.put(identity, unit);
                nestedAliases.put(refKey, identity);
                return null;
            } finally {
                reading.remove(identity);
            }
        }

        /** Rejects absolute paths, drive prefixes, and parent-directory traversal; returns a normalized relative path. */
        private static String safeRelativePath(String raw) {
            if (raw.startsWith("/") || (raw.length() >= 2 && raw.charAt(1) == ':')) {
                return null;
            }
            List<String> segments = new ArrayList<>();
            for (String segment : raw.split("/")) {
                if (segment.isEmpty() || segment.equals(".")) {
                    continue;
                }
                if (segment.equals("..")) {
                    return null;
                }
                segments.add(segment);
            }
            return segments.isEmpty() ? null : String.join("/", segments);
        }

        /** A nested form's canonical identity and bounded text: from allowed roots (verifying real-path containment),
         *  else from the classpath. Returns a record with null text when the file exceeds {@link #MAX_FORM_BYTES}. */
        private ResolvedForm resolve(String relative) {
            for (Path root : roots) {
                try {
                    Path realRoot = root.toRealPath();
                    Path candidate = realRoot.resolve(relative).normalize();
                    if (!candidate.startsWith(realRoot) || !Files.isRegularFile(candidate)) {
                        continue;
                    }
                    Path realCandidate = candidate.toRealPath();
                    if (!realCandidate.startsWith(realRoot)) {
                        continue;
                    }
                    String identity = "file:" + realCandidate;
                    if (reading.contains(identity) || nested.containsKey(identity)) {
                        return new ResolvedForm(identity, "");
                    }
                    if (Files.size(realCandidate) > MAX_FORM_BYTES) {
                        return new ResolvedForm(identity, null);
                    }
                    return new ResolvedForm(identity, strip(new String(Files.readAllBytes(realCandidate), StandardCharsets.UTF_8)));
                } catch (IOException | RuntimeException ignored) {
                    // not readable or invalid path under this root: try next root
                }
            }
            try (InputStream in = ClassLoader.getSystemResourceAsStream(relative)) {
                if (in == null) {
                    return null;
                }
                String identity = "classpath:" + relative;
                if (reading.contains(identity) || nested.containsKey(identity)) {
                    return new ResolvedForm(identity, "");
                }
                byte[] bytes = readBounded(in);
                return new ResolvedForm(identity, bytes == null ? null : strip(new String(bytes, StandardCharsets.UTF_8)));
            } catch (IOException error) {
                return null;
            }
        }

        private static byte[] readBounded(InputStream in) throws IOException {
            byte[] data = in.readNBytes((int) MAX_FORM_BYTES + 1);
            return data.length > MAX_FORM_BYTES ? null : data;
        }

        private Integer lineOf(Element element) {
            FormElements.Element found = elements.byId(element.getAttributeValue("id"));
            return found != null ? found.line : null;
        }

        private static int[] xySize(Element element) {
            Element constraints = element.getChild("constraints", element.getNamespace());
            Element xy = constraints == null ? null : constraints.getChild("xy", element.getNamespace());
            if (xy == null) {
                return new int[] {0, 0};
            }
            return new int[] {parseInt(xy.getAttributeValue("width")), parseInt(xy.getAttributeValue("height"))};
        }

        private static int parseInt(String value) {
            if (value == null) {
                return 0;
            }
            try {
                return Math.max(0, Integer.parseInt(value.trim()));
            } catch (NumberFormatException ignored) {
                return 0;
            }
        }

        @Override
        public LwRootContainer loadForm(String formFileName) throws Exception {
            String identity = nestedAliases.get(formFileName.replace('\\', '/'));
            Unit unit = identity == null ? null : nested.get(identity);
            if (unit == null) {
                throw new Exception("Cannot find nested form file " + formFileName);
            }
            return unit.root;
        }

        @Override
        public String getClassToBindName(LwRootContainer container) {
            return container.getClassToBind();
        }
    }

    /** A stand-in class: public, with a public field of each descriptor and a constructor the compiler fills in. */
    private static byte[] standIn(String className, Map<String, String> fields) {
        ClassWriter writer = new ClassWriter(0);
        writer.visit(Opcodes.V1_8, Opcodes.ACC_PUBLIC | Opcodes.ACC_SUPER, className, null, "java/lang/Object", null);
        for (Map.Entry<String, String> field : fields.entrySet()) {
            writer.visitField(Opcodes.ACC_PUBLIC, field.getKey(), field.getValue(), null, null).visitEnd();
        }
        MethodVisitor constructor = writer.visitMethod(Opcodes.ACC_PUBLIC, "<init>", "()V", null, null);
        constructor.visitCode();
        constructor.visitVarInsn(Opcodes.ALOAD, 0);
        constructor.visitMethodInsn(Opcodes.INVOKESPECIAL, "java/lang/Object", "<init>", "()V", false);
        constructor.visitInsn(Opcodes.RETURN);
        constructor.visitMaxs(1, 1);
        constructor.visitEnd();
        writer.visitEnd();
        return writer.toByteArray();
    }

    /** A {@link FormPlaceholder} with its label, made with no arguments as the compiler makes components. */
    private static byte[] placeholderClass(String className, String label) {
        ClassWriter writer = new ClassWriter(0);
        writer.visit(Opcodes.V1_8, Opcodes.ACC_PUBLIC | Opcodes.ACC_SUPER, className, null, PLACEHOLDER, null);
        MethodVisitor constructor = writer.visitMethod(Opcodes.ACC_PUBLIC, "<init>", "()V", null, null);
        constructor.visitCode();
        constructor.visitVarInsn(Opcodes.ALOAD, 0);
        constructor.visitLdcInsn(label);
        constructor.visitMethodInsn(Opcodes.INVOKESPECIAL, PLACEHOLDER, "<init>", "(Ljava/lang/String;)V", false);
        constructor.visitInsn(Opcodes.RETURN);
        constructor.visitMaxs(2, 1);
        constructor.visitEnd();
        writer.visitEnd();
        return writer.toByteArray();
    }

    static String simpleName(String className) {
        int cut = Math.max(className.lastIndexOf('.'), className.lastIndexOf('$'));
        return cut >= 0 && cut + 1 < className.length() ? className.substring(cut + 1) : className;
    }

    static String strip(String text) {
        return text.startsWith("﻿") ? text.substring(1) : text;
    }

    static String describe(Throwable error) {
        String message = error.getMessage();
        return message == null || message.isBlank() ? error.getClass().getSimpleName() : message;
    }

    private static <T extends Throwable> T cause(Throwable error, Class<T> type) {
        for (Throwable at = error; at != null; at = at.getCause()) {
            if (type.isInstance(at)) {
                return type.cast(at);
            }
        }
        return null;
    }

    private static URL[] platform() {
        try {
            return FormCompiler.platform();
        } catch (MalformedURLException error) {
            throw new IllegalStateException("The JDK's platform classes were not found", error);
        }
    }

    /** Where the compiler finds classes: this process's classpath (the previewer, then the module's runtime classpath
     *  and built classes), the form runtime and the placeholder's own jar. */
    private static URL[] searchPath() {
        Set<File> path = new LinkedHashSet<>();
        for (String entry : System.getProperty("java.class.path", "").split(File.pathSeparator)) {
            if (!entry.isEmpty()) {
                path.add(new File(entry).getAbsoluteFile());
            }
        }
        File runtime = FormCompiler.runtimeLocation();
        if (runtime != null) {
            path.add(runtime);
        }
        path.add(location(FormPlaceholder.class));
        path.add(location(GridConstraints.class));
        List<URL> urls = new ArrayList<>();
        for (File file : path) {
            if (file != null && file.exists()) {
                try {
                    urls.add(file.toURI().toURL());
                } catch (MalformedURLException ignored) {
                    // a path that is not a URL is not searched
                }
            }
        }
        return urls.toArray(new URL[0]);
    }

    private static File location(Class<?> type) {
        try {
            return new File(type.getProtectionDomain().getCodeSource().getLocation().toURI());
        } catch (URISyntaxException | RuntimeException error) {
            return null;
        }
    }

    /** The class finder, with the classes this compilation made in memory before the classpath. */
    private static final class Finder extends InstrumentationClassFinder {
        volatile Map<String, byte[]> memory = Map.of();

        Finder(URL[] platform, URL[] classpath) {
            super(platform, classpath);
        }

        @Override
        protected InputStream lookupClassBeforeClasspath(String internalClassName) {
            byte[] bytes = memory.get(internalClassName);
            return bytes == null ? null : new ByteArrayInputStream(bytes);
        }
    }
}
