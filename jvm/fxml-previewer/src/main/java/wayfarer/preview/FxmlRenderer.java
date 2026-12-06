package wayfarer.preview;

import java.io.ByteArrayInputStream;
import java.io.IOException;
import java.io.StringReader;
import java.net.MalformedURLException;
import java.net.URL;
import java.net.URLClassLoader;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.InvalidPathException;
import java.nio.file.Path;
import java.util.ArrayList;
import java.util.Collections;
import java.util.Enumeration;
import java.util.HashMap;
import java.util.IdentityHashMap;
import java.util.LinkedHashSet;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.ResourceBundle;
import java.util.Set;
import java.util.concurrent.CompletableFuture;
import java.util.concurrent.CountDownLatch;
import java.util.concurrent.ExecutionException;
import java.util.concurrent.TimeUnit;
import javafx.application.Platform;
import javafx.fxml.FXMLLoader;
import javafx.geometry.Bounds;
import javafx.geometry.Orientation;
import javafx.geometry.Rectangle2D;
import javafx.scene.Group;
import javafx.scene.Node;
import javafx.scene.Parent;
import javafx.scene.Scene;
import javafx.scene.SnapshotParameters;
import javafx.scene.image.PixelFormat;
import javafx.scene.image.WritableImage;
import javafx.scene.layout.StackPane;
import javafx.scene.paint.Color;
import javafx.scene.transform.Transform;
import javafx.stage.Window;
import javax.xml.stream.XMLInputFactory;
import javax.xml.stream.XMLStreamException;
import javax.xml.stream.XMLStreamReader;

/**
 * Draws a request with JavaFX: the design-safe text ({@link LooseFxml}) loaded by the real {@link FXMLLoader} with the
 * project's classes and CSS, laid out in a scene that is never shown, its tracked nodes' boxes found in pre-order
 * (parents before their children), and the whole snapshot at the request's scale. Everything runs on the JavaFX
 * application thread, one request at a time.
 */
final class FxmlRenderer implements Preview.Drawing<Wire.Request> {
    /** A design's size when its root asks for none (an empty pane). */
    static final double DEFAULT_WIDTH = 600;
    static final double DEFAULT_HEIGHT = 400;

    private final Map<List<Path>, ClassLoader> loaders = new HashMap<>();
    private int drawing;

    FxmlRenderer() throws InterruptedException {
        Platform.setImplicitExit(false);
        CountDownLatch started = new CountDownLatch(1);
        Platform.startup(started::countDown);
        if (!started.await(30, TimeUnit.SECONDS)) {
            throw new IllegalStateException("JavaFX did not start within 30 seconds");
        }
    }

    @Override
    public Wire.Reply draw(Wire.Request request) {
        CompletableFuture<Wire.Reply> drawn = new CompletableFuture<>();
        Platform.runLater(() -> {
            try {
                drawn.complete(render(request));
            } catch (Throwable error) {
                error.printStackTrace();
                drawn.complete(Wire.Reply.error(request.sequence(), request.scale(), describe(error), null, null));
            }
        });
        try {
            return drawn.get();
        } catch (InterruptedException error) {
            Thread.currentThread().interrupt();
            return Wire.Reply.nothing(request.sequence(), request.scale(), "The previewer was stopped");
        } catch (ExecutionException error) {
            return Wire.Reply.error(request.sequence(), request.scale(), describe(error.getCause()), null, null);
        }
    }

    @Override
    public void stop() {
        Platform.exit();
    }

    private Wire.Reply render(Wire.Request request) throws MalformedURLException {
        int sequence = request.sequence();
        double scale = request.scale();
        String text = request.xaml();
        if (text.isBlank()) {
            return Wire.Reply.nothing(sequence, scale, "The file is empty: there is nothing to draw.");
        }
        try {
            check(text);
        } catch (XMLStreamException error) {
            Integer line = error.getLocation() != null && error.getLocation().getLineNumber() > 0 ? error.getLocation().getLineNumber() : null;
            Integer column = line != null && error.getLocation().getColumnNumber() > 0 ? error.getLocation().getColumnNumber() : null;
            return Wire.Reply.error(sequence, scale, parseMessage(error), line, column);
        }

        LooseFxml.Result loose = LooseFxml.rewrite(text, true);
        Path file = file(request.path());
        List<Path> roots = roots(file, request.resourceRoots());
        PreviewUrls.roots(roots);
        ClassLoader classes = loaders.computeIfAbsent(roots, FxmlRenderer::loader);
        Thread.currentThread().setContextClassLoader(classes);
        URL location = file != null ? PreviewUrls.location(file, ++drawing) : null;

        FXMLLoader loader = new FXMLLoader(StandardCharsets.UTF_8);
        loader.setLocation(location);
        loader.setClassLoader(classes);
        loader.setResources(new Keys());
        // No controller is ever made: fx:controller is blanked out, and one an included file still names is a plain object.
        loader.setControllerFactory(type -> new Object());
        Object loaded;
        try {
            loaded = loader.load(new ByteArrayInputStream(loose.text().getBytes(StandardCharsets.UTF_8)));
        } catch (IOException | RuntimeException error) {
            return loadError(sequence, scale, error, loose, location);
        }
        Parent root = parentOf(loaded);
        if (root == null) {
            String what = loaded == null ? "nothing" : "a " + loaded.getClass().getSimpleName();
            return Wire.Reply.nothing(sequence, scale, "The file's root is " + what + ", not a node, so there is nothing to draw.");
        }

        Map<Node, LooseFxml.Element> elements = new IdentityHashMap<>();
        Map<String, Object> namespace = loader.getNamespace();
        for (LooseFxml.Element element : loose.tracked()) {
            if (namespace.get(element.id()) instanceof Node node) {
                elements.putIfAbsent(node, element);
                if (element.generatedId() && element.id().equals(node.getId())) {
                    node.setId(null);
                }
            }
        }

        // The size the root asks for, as a scene that is not given one sizes itself.
        Scene probe = new Scene(root);
        root.applyCss();
        double width;
        double height;
        Orientation bias = root.getContentBias();
        if (bias == Orientation.VERTICAL) {
            height = root.prefHeight(-1);
            width = root.prefWidth(height);
        } else {
            width = root.prefWidth(-1);
            height = root.prefHeight(bias == Orientation.HORIZONTAL ? width : -1);
        }
        width = width > 0 ? width : DEFAULT_WIDTH;
        height = height > 0 ? height : DEFAULT_HEIGHT;
        // A design size the pane asks for lays the root out at it, as a window of that size would.
        width = request.width() > 0 ? request.width() : width;
        height = request.height() > 0 ? request.height() : height;
        if (width * scale > Wire.LARGEST || height * scale > Wire.LARGEST) {
            return Wire.Reply.nothing(sequence, scale, String.format(Locale.ROOT, "The design is too large to draw: %.0f × %.0f", width, height));
        }
        probe.setRoot(new Group());
        new Scene(root, width, height, Color.WHITE);
        if (root.isResizable()) {
            root.resize(width, height);
        }
        root.applyCss();
        root.layout();
        root.applyCss();
        root.layout();

        int pixelsWide = Math.max(1, (int) Math.ceil(width * scale));
        int pixelsHigh = Math.max(1, (int) Math.ceil(height * scale));
        SnapshotParameters parameters = new SnapshotParameters();
        parameters.setFill(Color.WHITE);
        parameters.setTransform(Transform.scale(scale, scale));
        parameters.setViewport(new Rectangle2D(0, 0, pixelsWide, pixelsHigh));
        WritableImage image = root.snapshot(parameters, new WritableImage(pixelsWide, pixelsHigh));
        int[] pixels = new int[pixelsWide * pixelsHigh];
        image.getPixelReader().getPixels(0, 0, pixelsWide, pixelsHigh, PixelFormat.getIntArgbInstance(), pixels, 0, pixelsWide);

        List<Wire.Box> boxes = new ArrayList<>();
        walk(root, elements, boxes);
        List<Wire.Note> notes = new ArrayList<>();
        if (loose.scriptLine() > 0) {
            notes.add(new Wire.Note("Scripts are not run in the preview.", loose.scriptLine()));
        }
        return Wire.Reply.frame(sequence, Png.encode(pixels, pixelsWide, pixelsHigh), scale, boxes, notes);
    }

    /** Every tracked node shown, parents before their children, with its layout box in the scene (the design's units). */
    private static void walk(Node node, Map<Node, LooseFxml.Element> elements, List<Wire.Box> boxes) {
        if (!node.isVisible()) {
            return;
        }
        LooseFxml.Element element = elements.get(node);
        if (element != null) {
            Bounds box = node.localToScene(node.getLayoutBounds());
            boxes.add(new Wire.Box(element.line(), element.column(), box.getMinX(), box.getMinY(), box.getWidth(), box.getHeight()));
        }
        if (node instanceof Parent parent) {
            for (Node child : parent.getChildrenUnmodifiable()) {
                walk(child, elements, boxes);
            }
        }
    }

    /** What a loaded root is drawn as: a parent itself, another node in a pane, a scene's or window's root. */
    private static Parent parentOf(Object loaded) {
        if (loaded instanceof Parent parent) {
            return parent;
        }
        if (loaded instanceof Node node) {
            return new StackPane(node);
        }
        Scene scene = loaded instanceof Scene own ? own : loaded instanceof Window window ? window.getScene() : null;
        if (scene == null || scene.getRoot() == null) {
            return null;
        }
        Parent root = scene.getRoot();
        scene.setRoot(new Group());
        return root;
    }

    /** The text read as XML alone, so a file that is not well-formed says where. */
    private static void check(String text) throws XMLStreamException {
        XMLInputFactory factory = XMLInputFactory.newFactory();
        factory.setProperty(XMLInputFactory.SUPPORT_DTD, false);
        factory.setProperty(XMLInputFactory.IS_SUPPORTING_EXTERNAL_ENTITIES, false);
        XMLStreamReader reader = factory.createXMLStreamReader(new StringReader(text));
        try {
            while (reader.hasNext()) {
                reader.next();
            }
        } finally {
            reader.close();
        }
    }

    private static String parseMessage(XMLStreamException error) {
        String message = error.getMessage() != null ? error.getMessage() : "The file is not well-formed XML";
        int said = message.indexOf("Message: ");
        return (said >= 0 ? message.substring(said + "Message: ".length()) : message).strip();
    }

    /**
     * A load that failed, with the line of the element it failed at. The loader's message ends with where each loader
     * was (an included file's first, then the file that includes it), its own text before; the line is the drawn file's,
     * moved to the start of the element the loader was reading there.
     */
    private static Wire.Reply loadError(int sequence, double scale, Exception error, LooseFxml.Result loose, URL location) {
        String mainPath = location != null ? location.getPath() : null;
        List<String> said = new ArrayList<>();
        List<String> trace = new ArrayList<>();
        Integer line = null;
        String text = error.getMessage() != null ? error.getMessage() : "";
        for (String part : text.split("\\R")) {
            String stripped = part.strip();
            if (stripped.isEmpty()) {
                continue;
            }
            int colon = stripped.lastIndexOf(':');
            String place = colon > 0 && stripped.substring(colon + 1).chars().allMatch(Character::isDigit) && colon < stripped.length() - 1
                    ? stripped.substring(0, colon) : stripped;
            boolean isTrace = place.equals("unknown path") || place.equals(mainPath) || place.toLowerCase(Locale.ROOT).endsWith(".fxml");
            if (!isTrace) {
                said.add(stripped);
                continue;
            }
            trace.add(place);
            if (line == null && place.equals(mainPath) && !place.equals(stripped)) {
                line = Integer.valueOf(stripped.substring(colon + 1));
            }
        }
        String message = said.isEmpty() ? describe(error) : String.join(" ", said);
        if (!trace.isEmpty() && mainPath != null && !trace.get(0).equals(mainPath) && !trace.get(0).equals("unknown path")) {
            String included = trace.get(0);
            message = "In " + included.substring(included.lastIndexOf('/') + 1) + ": " + message;
        }
        Integer column = null;
        if (line != null) {
            LooseFxml.Element element = loose.near(line);
            if (element != null) {
                line = element.line();
                column = element.column();
            }
        }
        return Wire.Reply.error(sequence, scale, message, line, column);
    }

    /** What went wrong, as its innermost cause says it; named by its type unless it is JavaFX's own. */
    private static String describe(Throwable error) {
        Throwable innermost = error;
        while (innermost.getCause() != null && innermost.getCause() != innermost) {
            innermost = innermost.getCause();
        }
        String message = innermost.getMessage() != null ? innermost.getMessage().strip() : "";
        if (innermost instanceof ClassNotFoundException || innermost instanceof NoClassDefFoundError) {
            return "Cannot find the class " + message;
        }
        if (message.isEmpty()) {
            return innermost.getClass().getSimpleName();
        }
        String type = innermost.getClass().getName();
        return type.startsWith("javafx.") || type.startsWith("com.sun.javafx.") ? message : innermost.getClass().getSimpleName() + ": " + message;
    }

    private static Path file(String path) {
        if (path == null || path.isBlank()) {
            return null;
        }
        try {
            return Path.of(path).toAbsolutePath().normalize();
        } catch (InvalidPathException error) {
            return null;
        }
    }

    /**
     * Where the file's project keeps resources besides the classpath: the folders the request names, then, for a file
     * under a Maven or Gradle source folder ({@code src/main/resources}, {@code src/main/java}), that folder and its
     * module's build output ({@code target/classes}, {@code build/resources/main}). Only folders that are there.
     */
    static List<Path> roots(Path file, List<String> named) {
        Set<Path> roots = new LinkedHashSet<>();
        for (String folder : named) {
            Path root = file(folder);
            if (root != null) {
                roots.add(root);
            }
        }
        for (Path at = file != null ? file.getParent() : null; at != null; at = at.getParent()) {
            Path main = at.getParent();
            Path src = main != null ? main.getParent() : null;
            if (src == null || !name(main).equals("main") || !name(src).equals("src")
                    || !(name(at).equals("resources") || name(at).equals("java"))) {
                continue;
            }
            Path module = src.getParent();
            roots.add(at);
            if (module != null) {
                roots.add(module.resolve("target").resolve("classes"));
                roots.add(module.resolve("build").resolve("resources").resolve("main"));
            }
            break;
        }
        roots.removeIf(root -> !Files.isDirectory(root));
        return List.copyOf(roots);
    }

    private static String name(Path path) {
        return path.getFileName() != null ? path.getFileName().toString() : "";
    }

    private static ClassLoader loader(List<Path> roots) {
        ClassLoader parent = FxmlRenderer.class.getClassLoader();
        if (roots.isEmpty()) {
            return parent;
        }
        URL[] urls = new URL[roots.size()];
        for (int i = 0; i < urls.length; i++) {
            try {
                urls[i] = roots.get(i).toUri().toURL();
            } catch (MalformedURLException error) {
                throw new IllegalArgumentException(error);
            }
        }
        return new URLClassLoader("preview resources", urls, parent);
    }

    /** Resource keys ({@code text="%greeting"}) drawn as their own names: the preview has no bundle to read. */
    private static final class Keys extends ResourceBundle {
        @Override
        protected Object handleGetObject(String key) {
            return key;
        }

        @Override
        public Enumeration<String> getKeys() {
            return Collections.emptyEnumeration();
        }
    }
}
