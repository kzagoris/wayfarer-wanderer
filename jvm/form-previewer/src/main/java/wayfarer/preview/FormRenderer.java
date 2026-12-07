package wayfarer.preview;

import java.awt.Color;
import java.awt.Component;
import java.awt.Container;
import java.awt.Dimension;
import java.awt.Graphics2D;
import java.awt.Rectangle;
import java.awt.RenderingHints;
import java.awt.image.BufferedImage;
import java.awt.image.DataBufferInt;
import java.io.IOException;
import java.lang.reflect.InvocationTargetException;
import java.net.MalformedURLException;
import java.net.URL;
import java.net.URLClassLoader;
import java.nio.file.Files;
import java.nio.file.InvalidPathException;
import java.nio.file.Path;
import java.util.ArrayList;
import java.util.LinkedHashMap;
import java.util.LinkedHashSet;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.Set;
import java.util.concurrent.atomic.AtomicReference;
import javax.swing.JComponent;
import javax.swing.RepaintManager;
import javax.swing.SwingUtilities;
import javax.swing.UIManager;
import javax.swing.plaf.metal.MetalLookAndFeel;
import wayfarer.forms.FormElements;

/**
 * Draws a form: compiles it into its stand-in ({@link FormStandIns}), loads that in a class loader of its own (dropped
 * after the frame, so drawing again and again keeps no classes), creates it, which builds the components as the
 * program does, lays the root out at the design size and paints it into an image at the request's scale, on Swing's
 * thread, headless, in Metal. Each component's box is in the design's units, in pre-order, at its element's start tag.
 * A module's own component that fails while it is created, laid out or painted is drawn again as a placeholder.
 */
final class FormRenderer implements Preview.Drawing<Wire.Request> {
    /** How many of a module's own component classes may fail in one drawing before it gives up. */
    private static final int ATTEMPTS = 6;
    /** Maximum pixels in one rendered PNG (4096 × 4096 = 16 MP, ~64 MiB ARGB) so a large request cannot OOM the JVM. */
    private static final long MAX_PIXELS = 16_777_216L;
    private static final String GET_ROOT = "$$$getRootComponent$$$";
    private static final String GRID_LAYOUT_MANAGER = "com.intellij.uiDesigner.core.GridLayoutManager";

    private final FormStandIns standIns = new FormStandIns();

    FormRenderer() {
        try {
            SwingUtilities.invokeAndWait(() -> {
                try {
                    UIManager.setLookAndFeel(new MetalLookAndFeel());
                } catch (Exception error) {
                    System.err.println("Metal could not be set: " + error);
                }
            });
        } catch (InterruptedException error) {
            Thread.currentThread().interrupt();
        } catch (InvocationTargetException error) {
            System.err.println("Metal could not be set: " + error.getCause());
        }
    }

    @Override
    public Wire.Reply draw(Wire.Request request) {
        int sequence = request.sequence();
        double scale = request.scale();
        String text = FormStandIns.strip(request.xaml());
        if (text.isBlank()) {
            return Wire.Reply.nothing(sequence, scale, "The file is empty: there is nothing to draw.");
        }
        List<Path> roots = roots(request);
        List<Path> formRoots = new ArrayList<>(roots);
        Path openPath = openPath(request);
        Path formFolder = formFolder(request);
        if (formFolder != null && !formRoots.contains(formFolder)) {
            formRoots.add(formFolder);
        }
        Map<String, String> failed = new LinkedHashMap<>();
        try {
            for (int attempt = 0; ; attempt++) {
                FormStandIns.Compiled compiled;
                try {
                    compiled = standIns.compile(text, openPath, formRoots, failed);
                } catch (FormStandIns.Failure failure) {
                    return failure.nothing
                        ? Wire.Reply.nothing(sequence, scale, failure.getMessage())
                        : Wire.Reply.error(sequence, scale, failure.getMessage(), failure.line, failure.column);
                }
                try (Loader loader = new Loader(compiled.classes(), roots)) {
                    return onSwing(() -> render(request, compiled, loader));
                } catch (Throwable error) {
                    Set<String> culprits = culprits(error, compiled.projectClasses(), failed.keySet());
                    if (culprits.isEmpty() || attempt + 1 >= ATTEMPTS) {
                        error.printStackTrace();
                        FormElements.Element root = FormElements.scan(text).root();
                        return Wire.Reply.error(sequence, scale, "The form could not be drawn: " + describe(root(error)),
                            root != null ? root.line : null, root != null ? root.column + 1 : null);
                    }
                    System.err.println("Drawn again without " + culprits + ":");
                    error.printStackTrace();
                    for (String culprit : culprits) {
                        failed.put(culprit, describe(root(error)));
                    }
                }
            }
        } finally {
            standIns.release();
        }
    }

    /** The frame: the stand-in created, laid out at the design size and painted at the scale, with the boxes. */
    private static Wire.Reply render(Wire.Request request, FormStandIns.Compiled compiled, ClassLoader loader) throws Exception {
        int sequence = request.sequence();
        double scale = request.scale();
        Class<?> type = Class.forName(compiled.className(), true, loader);
        Object form = construct(type);
        Object rootValue = type.getMethod(GET_ROOT).invoke(form);
        if (!(rootValue instanceof JComponent root)) {
            return Wire.Reply.nothing(sequence, scale, "The form's root is not a component, so there is nothing to draw.");
        }
        RepaintManager.currentManager(root).setDoubleBufferingEnabled(false);

        // The design size: the size asked for, else the root's <xy width height>, else what the root prefers.
        Dimension preferred = root.getPreferredSize();
        double width = request.width() > 0 ? request.width() : compiled.width() > 0 ? compiled.width() : preferred.width;
        double height = request.height() > 0 ? request.height() : compiled.height() > 0 ? compiled.height() : preferred.height;
        width = width > 0 ? width : 1;
        height = height > 0 ? height : 1;
        if (width * scale > Wire.LARGEST || height * scale > Wire.LARGEST) {
            return Wire.Reply.nothing(sequence, scale, String.format(Locale.ROOT, "The design is too large to draw: %.0f × %.0f", width, height));
        }
        root.setBounds(0, 0, (int) Math.ceil(width), (int) Math.ceil(height));
        layout(root);
        layout(root);

        int pixelsWide = Math.max(1, (int) Math.ceil(width * scale));
        int pixelsHigh = Math.max(1, (int) Math.ceil(height * scale));
        if ((long) pixelsWide * pixelsHigh > MAX_PIXELS) {
            return Wire.Reply.nothing(sequence, scale, String.format(Locale.ROOT, "The design is too large to draw: %.0f × %.0f", width, height));
        }
        BufferedImage image = new BufferedImage(pixelsWide, pixelsHigh, BufferedImage.TYPE_INT_ARGB);
        Graphics2D graphics = image.createGraphics();
        try {
            graphics.setColor(Color.WHITE);
            graphics.fillRect(0, 0, pixelsWide, pixelsHigh);
            graphics.setRenderingHint(RenderingHints.KEY_RENDERING, RenderingHints.VALUE_RENDER_QUALITY);
            graphics.setRenderingHint(RenderingHints.KEY_STROKE_CONTROL, RenderingHints.VALUE_STROKE_PURE);
            graphics.scale(scale, scale);
            root.paint(graphics);
        } finally {
            graphics.dispose();
        }
        int[] pixels = ((DataBufferInt) image.getRaster().getDataBuffer()).getData();

        List<Wire.Box> boxes = new ArrayList<>();
        for (FormStandIns.Part part : compiled.parts()) {
            if (part.element() == null) {
                continue;
            }
            Component component = component(type, form, part, root);
            Rectangle box = component == null ? null : visibleBox(component, root);
            if (box == null) {
                continue;
            }
            List<Wire.Band> rows = component instanceof Container container ? cells(container, root, true) : null;
            List<Wire.Band> columns = rows == null ? null : cells((Container) component, root, false);
            boxes.add(new Wire.Box(part.element().line, part.element().column + 1, box.x, box.y, box.width, box.height,
                columns == null ? null : rows, columns));
        }
        return Wire.Reply.frame(sequence, Png.encode(pixels, pixelsWide, pixelsHigh), scale, boxes, compiled.notes());
    }

    private static Object construct(Class<?> type) throws Exception {
        try {
            return type.getConstructor().newInstance();
        } catch (InvocationTargetException error) {
            Throwable cause = error.getCause() != null ? error.getCause() : error;
            if (cause instanceof Exception exception) {
                throw exception;
            }
            throw new IllegalStateException(cause);
        }
    }

    /** A component as its field holds it; a nested form's, the root of its stand-in; null field means the root itself. */
    private static Component component(Class<?> type, Object form, FormStandIns.Part part, Component root) throws ReflectiveOperationException {
        if (part.field() == null) {
            return root;
        }
        Object value = type.getField(part.field()).get(form);
        if (part.nested() && value != null && !(value instanceof Component)) {
            value = value.getClass().getMethod(GET_ROOT).invoke(value);
        }
        return value instanceof Component component ? component : null;
    }

    /** A GridLayoutManager or GridBagLayout container's rows' (or columns') cells as its last layout placed them, in
     *  {@code root} coordinates, gaps left out; null for a container with another layout, or one not laid out yet.
     *  GridLayoutManager's are read by name, as IntelliJ's own designer reads them ({@code getYs}, {@code getHeights}),
     *  whichever loader the runtime came from; GridBagLayout's from {@code getLayoutOrigin} and
     *  {@code getLayoutDimensions}, as IntelliJ's {@code RadGridBagLayoutManager} does. */
    private static List<Wire.Band> cells(Container container, Component root, boolean rows) {
        Object layout = container.getLayout();
        if (layout instanceof java.awt.GridBagLayout gridBag) {
            return gridBagCells(container, gridBag, root, rows);
        }
        if (layout == null || !GRID_LAYOUT_MANAGER.equals(layout.getClass().getName())) {
            return null;
        }
        try {
            int[] starts = (int[]) layout.getClass().getMethod(rows ? "getYs" : "getXs").invoke(layout);
            int[] sizes = (int[]) layout.getClass().getMethod(rows ? "getHeights" : "getWidths").invoke(layout);
            if (starts == null || sizes == null || starts.length != sizes.length || starts.length == 0) {
                return null;
            }
            java.awt.Point origin = container == root ? new java.awt.Point() : SwingUtilities.convertPoint(container, 0, 0, root);
            double offset = rows ? origin.y : origin.x;
            List<Wire.Band> bands = new ArrayList<>(starts.length);
            for (int i = 0; i < starts.length; i++) {
                bands.add(new Wire.Band(offset + starts[i], offset + starts[i] + sizes[i]));
            }
            return bands;
        } catch (ReflectiveOperationException | ClassCastException error) {
            return null;
        }
    }

    /** A GridBagLayout container's rows' (or columns') cells, in {@code root} coordinates: from its layout origin, each
     *  as wide (or high) as its last layout made it, with the weight the layout gave it ({@code getLayoutWeights}, which
     *  counts a spanning child's weight in the cells it spans). Null where it has no cells (no children, or not laid
     *  out). */
    private static List<Wire.Band> gridBagCells(Container container, java.awt.GridBagLayout layout, Component root, boolean rows) {
        int[][] dimensions = layout.getLayoutDimensions();
        int[] sizes = dimensions == null || dimensions.length < 2 ? null : dimensions[rows ? 1 : 0];
        if (sizes == null || sizes.length == 0) {
            return null;
        }
        java.awt.Point start = layout.getLayoutOrigin();
        java.awt.Point origin = container == root ? new java.awt.Point() : SwingUtilities.convertPoint(container, 0, 0, root);
        double at = (rows ? origin.y + start.y : origin.x + start.x);
        double[][] allWeights = layout.getLayoutWeights();
        double[] weights = allWeights == null || allWeights.length < 2 ? null : allWeights[rows ? 1 : 0];
        List<Wire.Band> bands = new ArrayList<>(sizes.length);
        for (int i = 0; i < sizes.length; i++) {
            Double weight = weights != null && weights.length == sizes.length ? weights[i] : null;
            bands.add(new Wire.Band(at, at + sizes[i], weight));
            at += sizes[i];
        }
        return bands;
    }

    /** The component's visible rectangle in {@code root} coordinates, clipped to every ancestor container up to
     *  {@code root} (so a child inside a {@code JScrollPane} viewport never extends beyond the painted viewport).
     *  Returns null when the component or any ancestor is hidden, detached, or clipped to empty. */
    private static Rectangle visibleBox(Component component, Component root) {
        Rectangle box = component == root
            ? new Rectangle(0, 0, root.getWidth(), root.getHeight())
            : component.getParent() == null
                ? null
                : SwingUtilities.convertRectangle(component.getParent(), component.getBounds(), root);
        if (box == null || box.width <= 0 || box.height <= 0) {
            return null;
        }
        boolean reachedRoot = false;
        for (Component at = component; at != null; at = at.getParent()) {
            if (!at.isVisible()) {
                return null;
            }
            Rectangle clip = at == root
                ? new Rectangle(0, 0, root.getWidth(), root.getHeight())
                : SwingUtilities.convertRectangle(at.getParent(), at.getBounds(), root);
            box = box.intersection(clip);
            if (box.width <= 0 || box.height <= 0) {
                return null;
            }
            if (at == root) {
                reachedRoot = true;
                break;
            }
        }
        return reachedRoot ? box : null;
    }

    /** Lays a tree of components out from the top, as a window's validation does, without a window. */
    private static void layout(Component component) {
        if (component instanceof Container container) {
            container.doLayout();
            for (Component child : container.getComponents()) {
                layout(child);
            }
        }
    }

    /** The module's own component classes a failure came from: those in its stack traces (directly or via an inherited
     *  project superclass/interface), else all of them for a failure that names none (a class that does not link); empty
     *  when none is left to swap for a placeholder. */
    static Set<String> culprits(Throwable error, Set<String> projectClasses, Set<String> failed) {
        Set<String> traceClasses = new LinkedHashSet<>();
        for (Throwable at = error; at != null; at = at.getCause() == at ? null : at.getCause()) {
            for (StackTraceElement frame : at.getStackTrace()) {
                traceClasses.add(frame.getClassName());
            }
        }
        Set<String> found = new LinkedHashSet<>();
        for (String className : traceClasses) {
            if (projectClasses.contains(className) && !failed.contains(className)) {
                found.add(className);
            }
        }
        if (found.isEmpty()) {
            ClassLoader system = ClassLoader.getSystemClassLoader();
            for (String candidate : projectClasses) {
                if (!failed.contains(candidate) && inheritsAny(candidate, traceClasses, system)) {
                    found.add(candidate);
                }
            }
        }
        if (found.isEmpty() && root(error) instanceof LinkageError) {
            for (String className : projectClasses) {
                if (!failed.contains(className)) {
                    found.add(className);
                }
            }
        }
        return found;
    }

    private static boolean inheritsAny(String projectClass, Set<String> traceClasses, ClassLoader loader) {
        try {
            Class<?> type = Class.forName(projectClass, false, loader);
            for (Class<?> at = type; at != null; at = at.getSuperclass()) {
                String name = at.getName();
                if (name.startsWith("java.") || name.startsWith("javax.") || name.startsWith("wayfarer.")) {
                    break;
                }
                if (traceClasses.contains(name)) {
                    return true;
                }
                for (Class<?> iface : at.getInterfaces()) {
                    String ifaceName = iface.getName();
                    if (!ifaceName.startsWith("java.") && !ifaceName.startsWith("javax.") && traceClasses.contains(ifaceName)) {
                        return true;
                    }
                }
            }
        } catch (Throwable ignored) {
            // cannot inspect hierarchy without initializing
        }
        return false;
    }

    private static Throwable root(Throwable error) {
        Throwable at = error;
        while (at.getCause() != null && at.getCause() != at) {
            at = at.getCause();
        }
        return at;
    }

    private static String describe(Throwable error) {
        String message = error.getMessage();
        return error.getClass().getSimpleName() + (message == null || message.isBlank() ? "" : ": " + message);
    }

    /** The folders nested forms, icons and bundles are found in: the request's (the module's source roots). */
    private static List<Path> roots(Wire.Request request) {
        Set<Path> roots = new LinkedHashSet<>();
        for (String root : request.resourceRoots()) {
            try {
                Path folder = Path.of(root);
                if (Files.isDirectory(folder)) {
                    roots.add(folder);
                }
            } catch (InvalidPathException ignored) {
                // not a folder of this system
            }
        }
        return List.copyOf(roots);
    }

    /** The open form's real path on disk, if it exists, for canonical cycle detection. */
    private static Path openPath(Wire.Request request) {
        try {
            if (!request.path().isBlank()) {
                Path file = Path.of(request.path());
                if (Files.isRegularFile(file)) {
                    return file.toRealPath();
                }
            }
        } catch (IOException | InvalidPathException ignored) {
            // unsaved or virtual path
        }
        return null;
    }

    /** The open form's own folder (never its ancestors above it), allowed as a fallback root for sibling nested forms. */
    private static Path formFolder(Wire.Request request) {
        try {
            if (!request.path().isBlank()) {
                Path folder = Path.of(request.path()).toAbsolutePath().getParent();
                if (folder != null && Files.isDirectory(folder)) {
                    return folder;
                }
            }
        } catch (InvalidPathException ignored) {
            // a path that is not one of this system's: only the request's roots
        }
        return null;
    }

    /** Runs on Swing's thread and returns what it made, or throws what it threw. */
    private static Wire.Reply onSwing(Drawing drawing) throws Throwable {
        AtomicReference<Wire.Reply> made = new AtomicReference<>();
        AtomicReference<Throwable> thrown = new AtomicReference<>();
        SwingUtilities.invokeAndWait(() -> {
            try {
                made.set(drawing.draw());
            } catch (Throwable error) {
                thrown.set(error);
            }
        });
        if (thrown.get() != null) {
            throw thrown.get();
        }
        return made.get();
    }

    @FunctionalInterface
    private interface Drawing {
        Wire.Reply draw() throws Exception;
    }

    /**
     * One drawing's classes: the stand-ins and placeholders from memory, everything else from the module's classpath
     * (the system class loader), then the roots for the resources a form names (icons, bundles) that are not built yet.
     */
    private static final class Loader extends URLClassLoader {
        private final Map<String, byte[]> classes;

        Loader(Map<String, byte[]> classes, List<Path> roots) {
            super(urls(roots), ClassLoader.getSystemClassLoader());
            this.classes = classes;
        }

        @Override
        protected Class<?> loadClass(String name, boolean resolve) throws ClassNotFoundException {
            // Generated stand-ins and placeholders always take precedence over any project class on the system loader.
            if (classes.containsKey(name.replace('.', '/'))) {
                synchronized (getClassLoadingLock(name)) {
                    Class<?> loaded = findLoadedClass(name);
                    if (loaded == null) {
                        loaded = findClass(name);
                    }
                    if (resolve) {
                        resolveClass(loaded);
                    }
                    return loaded;
                }
            }
            return super.loadClass(name, resolve);
        }

        @Override
        protected Class<?> findClass(String name) throws ClassNotFoundException {
            byte[] bytes = classes.get(name.replace('.', '/'));
            if (bytes != null) {
                return defineClass(name, bytes, 0, bytes.length);
            }
            return super.findClass(name);
        }

        private static URL[] urls(List<Path> roots) {
            List<URL> urls = new ArrayList<>();
            for (Path root : roots) {
                try {
                    urls.add(root.toUri().toURL());
                } catch (MalformedURLException ignored) {
                    // a folder that is not a URL is not searched
                }
            }
            return urls.toArray(new URL[0]);
        }

        static {
            registerAsParallelCapable();
        }
    }
}
