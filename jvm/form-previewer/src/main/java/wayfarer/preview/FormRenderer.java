package wayfarer.preview;

import java.awt.Color;
import java.awt.Component;
import java.awt.Container;
import java.awt.Dimension;
import java.awt.Graphics2D;
import java.awt.Rectangle;
import java.awt.RenderingHints;
import java.awt.image.BufferedImage;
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
final class FormRenderer {
    /** How many of a module's own component classes may fail in one drawing before it gives up. */
    private static final int ATTEMPTS = 6;
    private static final String GET_ROOT = "$$$getRootComponent$$$";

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

    Wire.Reply draw(Wire.Request request) {
        int sequence = request.sequence();
        double scale = request.scale();
        String text = FormStandIns.strip(request.xaml());
        if (text.isBlank()) {
            return Wire.Reply.nothing(sequence, scale, "The file is empty: there is nothing to draw.");
        }
        List<Path> roots = roots(request);
        List<Path> formRoots = new ArrayList<>(roots);
        formRoots.addAll(folders(request));
        Map<String, String> failed = new LinkedHashMap<>();
        try {
            for (int attempt = 0; ; attempt++) {
                FormStandIns.Compiled compiled;
                try {
                    compiled = standIns.compile(text, formRoots, failed);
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
        int[] pixels = image.getRGB(0, 0, pixelsWide, pixelsHigh, null, 0, pixelsWide);

        List<Wire.Box> boxes = new ArrayList<>();
        for (FormStandIns.Part part : compiled.parts()) {
            if (part.element() == null) {
                continue;
            }
            Component component = component(type, form, part);
            if (component == null || !shown(component, root)) {
                continue;
            }
            Rectangle box = component == root
                ? new Rectangle(0, 0, root.getWidth(), root.getHeight())
                : SwingUtilities.convertRectangle(component.getParent(), component.getBounds(), root);
            boxes.add(new Wire.Box(part.element().line, part.element().column + 1, box.x, box.y, box.width, box.height));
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

    /** A component as its field holds it; a nested form's, the root of its stand-in. */
    private static Component component(Class<?> type, Object form, FormStandIns.Part part) throws ReflectiveOperationException {
        Object value = type.getField(part.field()).get(form);
        if (part.nested() && value != null && !(value instanceof Component)) {
            value = value.getClass().getMethod(GET_ROOT).invoke(value);
        }
        return value instanceof Component component ? component : null;
    }

    /** Whether a component is shown in the root: it and every parent up to the root visible (a hidden tab's or card's
     *  components are not). */
    private static boolean shown(Component component, Component root) {
        for (Component at = component; at != null; at = at.getParent()) {
            if (!at.isVisible()) {
                return false;
            }
            if (at == root) {
                return true;
            }
        }
        return false;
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

    /** The module's own component classes a failure came from: those in its stack traces, else all of them for a
     *  failure that names none (a class that does not link); empty when none is left to swap for a placeholder. */
    static Set<String> culprits(Throwable error, Set<String> projectClasses, Set<String> failed) {
        Set<String> found = new LinkedHashSet<>();
        for (Throwable at = error; at != null; at = at.getCause() == at ? null : at.getCause()) {
            for (StackTraceElement frame : at.getStackTrace()) {
                String className = frame.getClassName();
                if (projectClasses.contains(className) && !failed.contains(className)) {
                    found.add(className);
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

    /** The form's own folder and the folders above it, where its nested forms are looked for after the request's
     *  roots: a form in a source root's package names them from that root. */
    private static List<Path> folders(Wire.Request request) {
        List<Path> roots = new ArrayList<>();
        try {
            if (!request.path().isBlank()) {
                for (Path folder = Path.of(request.path()).toAbsolutePath().getParent(); folder != null; folder = folder.getParent()) {
                    if (Files.isDirectory(folder)) {
                        roots.add(folder);
                    }
                }
            }
        } catch (InvalidPathException ignored) {
            // a path that is not one of this system's: only the request's roots
        }
        return List.copyOf(roots);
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
