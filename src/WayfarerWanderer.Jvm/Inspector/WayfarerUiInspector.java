import java.awt.*;
import java.awt.event.*;
import java.awt.image.BufferedImage;
import java.io.*;
import java.lang.instrument.Instrumentation;
import java.lang.ref.ReferenceQueue;
import java.lang.ref.WeakReference;
import java.lang.reflect.Constructor;
import java.lang.reflect.Method;
import java.net.*;
import java.nio.charset.StandardCharsets;
import java.nio.file.*;
import java.security.MessageDigest;
import java.util.*;
import java.util.List;
import java.util.concurrent.CountDownLatch;
import java.util.concurrent.Semaphore;
import java.util.concurrent.TimeUnit;
import java.util.concurrent.atomic.AtomicBoolean;
import java.util.concurrent.atomic.AtomicReference;
import javax.crypto.Mac;
import javax.crypto.spec.SecretKeySpec;
import javax.imageio.ImageIO;
import javax.swing.*;
import javax.swing.text.JTextComponent;

/**
 * Lightweight Java agent loaded into Swing and JavaFX programs launched by Wayfarer Wanderer's
 * Run or Debug so MCP app_* tools can inspect windows, trees, screenshots, and send input.
 * Listens on loopback only and uses mutual HMAC-SHA256 authentication derived from the per-launch
 * token stored in the endpoint file.
 */
public final class WayfarerUiInspector {
    private static final int MAX_CONCURRENT_CLIENTS = 4;
    private static final int MAX_LINE_BYTES = 64 * 1024;
    private static final int TOOLKIT_TIMEOUT_SECONDS = 15;
    private static final int MAX_JSON_DEPTH = 32;

    private static final Semaphore CONCURRENCY = new Semaphore(MAX_CONCURRENT_CLIENTS);
    private static final ReferenceQueue<Object> REF_QUEUE = new ReferenceQueue<>();
    private static final Map<Long, WeakIdRef> IDS = new HashMap<>();
    private static final Map<WeakIdentityKey, Long> OBJECT_IDS = new HashMap<>();
    private static long nextId = 1;
    private static volatile byte[] secretBytes;

    public static void premain(String agentArgs, Instrumentation inst) {
        if (agentArgs == null || agentArgs.isBlank()) return;
        Path tokenFile = Path.of(agentArgs.trim());
        Thread t = new Thread(() -> serve(tokenFile), "wayfarer-ui-inspector");
        t.setDaemon(true);
        t.start();
    }

    private static void serve(Path endpointFile) {
        try {
            String token = Files.readString(endpointFile, StandardCharsets.UTF_8).trim();
            if (token.isEmpty()) return;
            secretBytes = token.getBytes(StandardCharsets.UTF_8);
            try (ServerSocket server = new ServerSocket(0, 8, InetAddress.getLoopbackAddress())) {
                Path portFile = Path.of(endpointFile.toString() + ".port");
                Path tmpPort = Path.of(endpointFile.toString() + ".port.tmp");
                Files.writeString(tmpPort, Integer.toString(server.getLocalPort()), StandardCharsets.UTF_8,
                        StandardOpenOption.CREATE, StandardOpenOption.TRUNCATE_EXISTING, StandardOpenOption.WRITE);
                try {
                    Files.move(tmpPort, portFile, StandardCopyOption.ATOMIC_MOVE, StandardCopyOption.REPLACE_EXISTING);
                } catch (AtomicMoveNotSupportedException ignored) {
                    Files.move(tmpPort, portFile, StandardCopyOption.REPLACE_EXISTING);
                }
                while (!Thread.currentThread().isInterrupted()) {
                    Socket client = server.accept();
                    if (!CONCURRENCY.tryAcquire()) {
                        try { client.close(); } catch (IOException ignored) {}
                        continue;
                    }
                    Thread worker = new Thread(() -> {
                        try {
                            handleClient(client);
                        } finally {
                            CONCURRENCY.release();
                        }
                    }, "wayfarer-ui-inspector-req");
                    worker.setDaemon(true);
                    worker.start();
                }
            }
        } catch (Throwable ignored) {
            // Never interfere with the launched application.
        }
    }

    private static void handleClient(Socket client) {
        try (Socket s = client;
             InputStream rawIn = s.getInputStream();
             BufferedWriter writer = new BufferedWriter(new OutputStreamWriter(s.getOutputStream(), StandardCharsets.UTF_8))) {
            s.setSoTimeout(5000);
            String helloLine = readBoundedLine(rawIn, 1024);
            if (helloLine == null) return;
            Map<String, Object> hello = Json.parseObject(helloLine);
            String nonce = str(hello.get("nonce"));
            if (nonce == null || nonce.length() < 16 || nonce.length() > 128 || !isHex(nonce)) {
                return;
            }
            String proof = hmacHex("server:" + nonce);
            writer.write(Json.stringify(Map.of("proof", proof)));
            writer.newLine();
            writer.flush();

            String envelopeLine = readBoundedLine(rawIn, MAX_LINE_BYTES);
            if (envelopeLine == null) return;
            Map<String, Object> envelope = Json.parseObject(envelopeLine);
            String auth = str(envelope.get("auth"));
            String body = str(envelope.get("body"));
            if (auth == null || body == null) return;
            String expectedAuth = hmacHex("client:" + nonce + ":" + body);
            if (!MessageDigest.isEqual(auth.getBytes(StandardCharsets.UTF_8), expectedAuth.getBytes(StandardCharsets.UTF_8))) {
                return;
            }

            s.setSoTimeout(30000);
            Map<String, Object> req = Json.parseObject(body);
            String cmd = str(req.get("command"));
            Map<String, Object> resp = new LinkedHashMap<>();
            try {
                Object result = dispatch(cmd, req);
                resp.put("ok", Boolean.TRUE);
                resp.put("result", result);
            } catch (Throwable error) {
                resp.put("ok", Boolean.FALSE);
                resp.put("error", error.getMessage() != null ? error.getMessage() : error.getClass().getSimpleName());
            }
            writer.write(Json.stringify(resp));
            writer.newLine();
            writer.flush();
        } catch (Throwable ignored) {
        }
    }

    private static String readBoundedLine(InputStream in, int maxBytes) throws IOException {
        ByteArrayOutputStream buf = new ByteArrayOutputStream(Math.min(1024, maxBytes));
        int b;
        while ((b = in.read()) != -1) {
            if (b == '\n') {
                return buf.toString(StandardCharsets.UTF_8);
            }
            if (b != '\r') {
                if (buf.size() >= maxBytes) {
                    throw new IOException("Request line exceeds limit");
                }
                buf.write(b);
            }
        }
        return buf.size() == 0 ? null : buf.toString(StandardCharsets.UTF_8);
    }

    private static boolean isHex(String s) {
        for (int i = 0; i < s.length(); i++) {
            char c = s.charAt(i);
            if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F'))) {
                return false;
            }
        }
        return true;
    }

    private static String hmacHex(String message) throws Exception {
        Mac mac = Mac.getInstance("HmacSHA256");
        mac.init(new SecretKeySpec(secretBytes, "HmacSHA256"));
        byte[] digest = mac.doFinal(message.getBytes(StandardCharsets.UTF_8));
        StringBuilder sb = new StringBuilder(digest.length * 2);
        for (byte b : digest) {
            sb.append(Character.forDigit((b >>> 4) & 0xF, 16));
            sb.append(Character.forDigit(b & 0xF, 16));
        }
        return sb.toString();
    }

    private static Object dispatch(String cmd, Map<String, Object> req) throws Exception {
        if (cmd == null) throw new IllegalArgumentException("Missing command");
        return switch (cmd) {
            case "windows" -> listWindows();
            case "tree" -> getTree(req);
            case "screenshot" -> takeScreenshot(req);
            case "click" -> doClick(req);
            case "type" -> doType(req);
            case "key" -> doKey(req);
            case "scroll" -> doScroll(req);
            default -> throw new IllegalArgumentException("Unknown inspector command: " + cmd);
        };
    }

    // --- Weak identity-based IDs so disposed Swing/JavaFX components are never leaked ---

    private static final class WeakIdentityKey extends WeakReference<Object> {
        final int hash;
        final Long id;

        WeakIdentityKey(Object referent, Long id) {
            super(referent, REF_QUEUE);
            this.hash = System.identityHashCode(referent);
            this.id = id;
        }

        @Override
        public int hashCode() {
            return hash;
        }

        @Override
        public boolean equals(Object o) {
            if (this == o) return true;
            if (!(o instanceof WeakIdentityKey other)) return false;
            Object mine = get();
            return mine != null && mine == other.get();
        }
    }

    private static final class WeakIdRef extends WeakReference<Object> {
        final long id;

        WeakIdRef(long id, Object referent) {
            super(referent, REF_QUEUE);
            this.id = id;
        }
    }

    private static void purgeStaleIds() {
        Object ref;
        while ((ref = REF_QUEUE.poll()) != null) {
            if (ref instanceof WeakIdentityKey key) {
                OBJECT_IDS.remove(key);
                if (key.id != null) IDS.remove(key.id);
            } else if (ref instanceof WeakIdRef idRef) {
                IDS.remove(idRef.id);
            }
        }
    }

    private static synchronized String idOf(Object target) {
        purgeStaleIds();
        WeakIdentityKey probe = new WeakIdentityKey(target, null);
        Long id = OBJECT_IDS.get(probe);
        if (id == null) {
            id = nextId++;
            OBJECT_IDS.put(new WeakIdentityKey(target, id), id);
            IDS.put(id, new WeakIdRef(id, target));
        }
        return "@" + id;
    }

    private static synchronized Object byId(String tag) {
        purgeStaleIds();
        if (tag == null || !tag.startsWith("@")) return null;
        try {
            WeakIdRef ref = IDS.get(Long.parseLong(tag.substring(1)));
            return ref != null ? ref.get() : null;
        } catch (NumberFormatException ignored) {
            return null;
        }
    }

    // --- Toolkit thread runners with timeout & expiry guards ---

    private static <T> T onEdt(ThrowingSupplier<T> action) throws Exception {
        if (SwingUtilities.isEventDispatchThread()) {
            return action.get();
        }
        CountDownLatch latch = new CountDownLatch(1);
        AtomicBoolean expired = new AtomicBoolean(false);
        AtomicReference<T> result = new AtomicReference<>();
        AtomicReference<Throwable> failure = new AtomicReference<>();
        SwingUtilities.invokeLater(() -> {
            if (expired.get()) return;
            try {
                result.set(action.get());
            } catch (Throwable t) {
                failure.set(t);
            } finally {
                latch.countDown();
            }
        });
        if (!latch.await(TOOLKIT_TIMEOUT_SECONDS, TimeUnit.SECONDS)) {
            expired.set(true);
            throw new IllegalStateException("Timed out waiting for the Swing EDT");
        }
        if (failure.get() != null) {
            Throwable t = failure.get();
            if (t instanceof Exception e) throw e;
            throw new RuntimeException(t);
        }
        return result.get();
    }

    private static <T> T onFx(ThrowingSupplier<T> action) throws Exception {
        Class<?> platform = Class.forName("javafx.application.Platform");
        Method isFx = platform.getMethod("isFxApplicationThread");
        if (Boolean.TRUE.equals(isFx.invoke(null))) {
            return action.get();
        }
        CountDownLatch latch = new CountDownLatch(1);
        AtomicBoolean expired = new AtomicBoolean(false);
        AtomicReference<T> result = new AtomicReference<>();
        AtomicReference<Throwable> failure = new AtomicReference<>();
        Method runLater = platform.getMethod("runLater", Runnable.class);
        runLater.invoke(null, (Runnable) () -> {
            if (expired.get()) return;
            try {
                result.set(action.get());
            } catch (Throwable t) {
                failure.set(t);
            } finally {
                latch.countDown();
            }
        });
        if (!latch.await(TOOLKIT_TIMEOUT_SECONDS, TimeUnit.SECONDS)) {
            expired.set(true);
            throw new IllegalStateException("Timed out waiting for the JavaFX Application Thread");
        }
        if (failure.get() != null) {
            Throwable t = failure.get();
            if (t instanceof Exception e) throw e;
            throw new RuntimeException(t);
        }
        return result.get();
    }

    private static List<Object> allFxWindows() {
        try {
            Class<?> winClass = Class.forName("javafx.stage.Window");
            Method getWindows = winClass.getMethod("getWindows");
            return onFx(() -> {
                Object list = getWindows.invoke(null);
                List<Object> out = new ArrayList<>();
                if (list instanceof Iterable<?> it) {
                    for (Object w : it) out.add(w);
                }
                return out;
            });
        } catch (Throwable ignored) {
            return List.of();
        }
    }

    // --- Public API reflection helpers for JavaFX (avoids package-private implementation classes) ---

    private static Class<?> fxClass(String name) throws ClassNotFoundException {
        return Class.forName(name);
    }

    private static Object invokePublic(String className, Object target, String methodName, Class<?>[] types, Object... args) {
        if (target == null) return null;
        try {
            Class<?> api = fxClass(className);
            if (!api.isInstance(target)) return null;
            Method m = api.getMethod(methodName, types);
            return m.invoke(target, args);
        } catch (Throwable ignored) {
            return null;
        }
    }

    private static Object invokePublic(String className, Object target, String methodName) {
        return invokePublic(className, target, methodName, new Class<?>[0]);
    }

    // --- Windows & tree inspection ---

    private static List<Map<String, Object>> listWindows() throws Exception {
        List<Map<String, Object>> out = new ArrayList<>();
        List<Map<String, Object>> swing = onEdt(() -> {
            List<Map<String, Object>> list = new ArrayList<>();
            for (Window w : Window.getWindows()) {
                if (!w.isDisplayable()) continue;
                Map<String, Object> info = new LinkedHashMap<>();
                info.put("id", idOf(w));
                info.put("type", w.getClass().getSimpleName());
                info.put("name", w.getName());
                info.put("title", swingTitle(w));
                info.put("width", (double) w.getWidth());
                info.put("height", (double) w.getHeight());
                GraphicsConfiguration gc = w.getGraphicsConfiguration();
                double scale = gc != null ? gc.getDefaultTransform().getScaleX() : 1.0;
                info.put("scale", scale);
                info.put("active", w.isActive());
                info.put("visible", w.isVisible());
                info.put("owner", w.getOwner() != null ? idOf(w.getOwner()) : null);
                list.add(info);
            }
            return list;
        });
        out.addAll(swing);

        for (Object fxWin : allFxWindows()) {
            Map<String, Object> info = onFx(() -> {
                Map<String, Object> m = new LinkedHashMap<>();
                m.put("id", idOf(fxWin));
                m.put("type", fxWin.getClass().getSimpleName());
                m.put("name", null);
                m.put("title", invokePublic("javafx.stage.Stage", fxWin, "getTitle"));
                Object scene = invokePublic("javafx.stage.Window", fxWin, "getScene");
                double w = scene != null ? numOr(invokePublic("javafx.scene.Scene", scene, "getWidth"), 0)
                        : numOr(invokePublic("javafx.stage.Window", fxWin, "getWidth"), 0);
                double h = scene != null ? numOr(invokePublic("javafx.scene.Scene", scene, "getHeight"), 0)
                        : numOr(invokePublic("javafx.stage.Window", fxWin, "getHeight"), 0);
                m.put("width", w);
                m.put("height", h);
                m.put("scale", numOr(invokePublic("javafx.stage.Window", fxWin, "getOutputScaleX"), 1.0));
                m.put("active", Boolean.TRUE.equals(invokePublic("javafx.stage.Window", fxWin, "isFocused")));
                m.put("visible", Boolean.TRUE.equals(invokePublic("javafx.stage.Window", fxWin, "isShowing")));
                Object owner = invokePublic("javafx.stage.Stage", fxWin, "getOwner");
                if (owner == null) owner = invokePublic("javafx.stage.PopupWindow", fxWin, "getOwnerWindow");
                m.put("owner", owner != null ? idOf(owner) : null);
                return m;
            });
            out.add(info);
        }
        return out;
    }

    private static String swingTitle(Window w) {
        if (w instanceof Frame f) return f.getTitle();
        if (w instanceof Dialog d) return d.getTitle();
        return null;
    }

    private static List<Object> allOpenWindows() throws Exception {
        List<Object> all = new ArrayList<>();
        all.addAll(onEdt(() -> {
            List<Window> list = new ArrayList<>();
            for (Window w : Window.getWindows()) if (w.isDisplayable()) list.add(w);
            return list;
        }));
        all.addAll(allFxWindows());
        return all;
    }

    private static Object findWindow(String selector) throws Exception {
        List<Object> all = allOpenWindows();
        if (all.isEmpty()) throw new IllegalStateException("The launched JVM has no open Swing or JavaFX windows");
        if (selector == null || selector.isBlank()) return all.get(0);
        String trimmed = selector.trim();
        if (trimmed.startsWith("@")) {
            Object found = byId(trimmed);
            if (found != null && all.contains(found)) return found;
            throw new IllegalArgumentException("No window with id " + trimmed);
        }
        String unquoted = trimmed.length() >= 2 && trimmed.startsWith("\"") && trimmed.endsWith("\"")
                ? trimmed.substring(1, trimmed.length() - 1) : trimmed;
        Window swingMatch = onEdt(() -> {
            for (Object w : all) {
                if (w instanceof Window sw) {
                    String title = swingTitle(sw);
                    if (sw.getClass().getSimpleName().equalsIgnoreCase(unquoted)
                            || (title != null && title.equalsIgnoreCase(unquoted))
                            || (sw.getName() != null && sw.getName().equalsIgnoreCase(unquoted))) {
                        return sw;
                    }
                }
            }
            return null;
        });
        if (swingMatch != null) return swingMatch;
        for (Object w : all) {
            if (!(w instanceof Window)) {
                String title = str(onFx(() -> invokePublic("javafx.stage.Stage", w, "getTitle")));
                if (w.getClass().getSimpleName().equalsIgnoreCase(unquoted)
                        || (title != null && title.equalsIgnoreCase(unquoted))) {
                    return w;
                }
            }
        }
        throw new IllegalArgumentException("No window matching '" + selector + "'");
    }

    private static String getTree(Map<String, Object> req) throws Exception {
        String winSel = str(req.get("window"));
        String ctrlSel = str(req.get("control"));
        String filter = str(req.get("filter"));
        int maxDepth = req.get("depth") instanceof Number n ? Math.max(0, Math.min(64, n.intValue())) : 12;
        List<Object> windows = winSel != null ? List.of(findWindow(winSel)) : allOpenWindows();
        if (windows.isEmpty()) return "No open Swing or JavaFX windows";
        List<String> lines = new ArrayList<>();
        for (Object win : windows) {
            if (win instanceof Window sw) {
                onEdt(() -> {
                    Component root = ctrlSel != null ? findSwingControl(sw, ctrlSel) : sw;
                    if (root == null) throw new IllegalArgumentException("No control matching '" + ctrlSel + "'");
                    walkSwing(root, sw, 0, maxDepth, filter, lines);
                    return null;
                });
            } else {
                onFx(() -> {
                    Object scene = invokePublic("javafx.stage.Window", win, "getScene");
                    Object root = scene != null ? invokePublic("javafx.scene.Scene", scene, "getRoot") : null;
                    if (ctrlSel != null) {
                        root = root != null ? findFxNode(root, ctrlSel) : null;
                        if (root == null) throw new IllegalArgumentException("No control matching '" + ctrlSel + "'");
                    }
                    if (root != null) walkFx(root, 0, maxDepth, filter, lines);
                    return null;
                });
            }
        }
        return String.join("\n", lines);
    }

    // --- Swing helpers ---

    private static boolean isSwingPassword(Component c) {
        return c instanceof JPasswordField;
    }

    private static void walkSwing(Component c, Window root, int depth, int maxDepth, String filter, List<String> out) {
        if (depth > maxDepth) return;
        String desc = describeSwing(c, root);
        if (filter == null || desc.toLowerCase(Locale.ROOT).contains(filter.toLowerCase(Locale.ROOT))) {
            out.add(filter == null ? "  ".repeat(depth) + desc : desc);
        }
        if (c instanceof Container container) {
            for (Component child : container.getComponents()) {
                if (child.isVisible() || filter != null) {
                    walkSwing(child, root, depth + 1, maxDepth, filter, out);
                }
            }
        }
    }

    private static String describeSwing(Component c, Window root) {
        StringBuilder sb = new StringBuilder();
        sb.append(c.getClass().getSimpleName());
        if (c.getName() != null && !c.getName().isBlank()) sb.append('#').append(c.getName());
        String text = swingText(c);
        if (text != null && !text.isEmpty()) sb.append(" \"").append(text.replace("\n", "\\n")).append('"');
        sb.append(' ').append(idOf(c));
        Point p = SwingUtilities.convertPoint(c, 0, 0, root);
        sb.append(" (").append(p.x).append(',').append(p.y).append(' ').append(c.getWidth()).append('x').append(c.getHeight()).append(')');
        if (!c.isVisible()) sb.append(" [hidden]");
        if (!c.isEnabled()) sb.append(" [disabled]");
        if (c.isFocusOwner()) sb.append(" [focused]");
        return sb.toString();
    }

    private static String swingText(Component c) {
        if (isSwingPassword(c)) return null;
        if (c instanceof Window w) return swingTitle(w);
        if (c instanceof AbstractButton b) return b.getText();
        if (c instanceof JLabel l) return l.getText();
        if (c instanceof JTextComponent t) return t.getText();
        return null;
    }

    private static Component findSwingControl(Window root, String query) {
        String q = query.trim();
        if (q.startsWith("@")) {
            Object found = byId(q);
            if (found instanceof Component c && SwingUtilities.isDescendingFrom(c, root)) {
                return c;
            }
            return null;
        }
        return findSwingRecursive(root, q);
    }

    private static Component findSwingRecursive(Component current, String query) {
        if (matchesSwing(current, query)) return current;
        if (current instanceof Container container) {
            for (Component child : container.getComponents()) {
                Component found = findSwingRecursive(child, query);
                if (found != null) return found;
            }
        }
        return null;
    }

    private static boolean matchesSwing(Component c, String query) {
        if (query.startsWith("#")) return query.substring(1).equals(c.getName());
        String text = swingText(c);
        if (query.length() >= 2 && query.startsWith("\"") && query.endsWith("\"")) {
            String wanted = query.substring(1, query.length() - 1);
            return text != null && text.equals(wanted);
        }
        return matchesTypeName(c.getClass(), query) || (text != null && text.equals(query));
    }

    private static boolean matchesTypeName(Class<?> cls, String query) {
        for (Class<?> cur = cls; cur != null; cur = cur.getSuperclass()) {
            if (cur.getSimpleName().equalsIgnoreCase(query)) return true;
        }
        return false;
    }

    private static void guardSwingInteractable(Component c, Window root, boolean requireEnabled) {
        if (!SwingUtilities.isDescendingFrom(c, root)) {
            throw new IllegalArgumentException("Control does not belong to the chosen window");
        }
        if (!c.isVisible() || !c.isShowing()) {
            throw new IllegalStateException(describeSwing(c, root) + " is hidden");
        }
        if (requireEnabled && !c.isEnabled()) {
            throw new IllegalStateException(describeSwing(c, root) + " is disabled");
        }
    }

    // --- JavaFX helpers ---

    private static boolean isFxPassword(Object node) {
        if (node == null) return false;
        try {
            Class<?> pw = Class.forName("javafx.scene.control.PasswordField", false, node.getClass().getClassLoader());
            if (pw.isInstance(node)) return true;
        } catch (Throwable ignored) {
        }
        return matchesTypeName(node.getClass(), "PasswordField");
    }

    private static String fxText(Object node) {
        if (isFxPassword(node)) return null;
        Object labeled = invokePublic("javafx.scene.control.Labeled", node, "getText");
        if (labeled instanceof String s) return s;
        Object input = invokePublic("javafx.scene.control.TextInputControl", node, "getText");
        if (input instanceof String s) return s;
        Object textNode = invokePublic("javafx.scene.text.Text", node, "getText");
        if (textNode instanceof String s) return s;
        return null;
    }

    private static double[] fxSceneBounds(Object node) {
        try {
            Object local = invokePublic("javafx.scene.Node", node, "getBoundsInLocal");
            if (local == null) return null;
            Class<?> boundsClass = fxClass("javafx.geometry.Bounds");
            Object sceneBounds = invokePublic("javafx.scene.Node", node, "localToScene", new Class<?>[]{boundsClass}, local);
            if (sceneBounds == null) return null;
            double x = numOr(invokePublic("javafx.geometry.Bounds", sceneBounds, "getMinX"), 0);
            double y = numOr(invokePublic("javafx.geometry.Bounds", sceneBounds, "getMinY"), 0);
            double w = numOr(invokePublic("javafx.geometry.Bounds", sceneBounds, "getWidth"), 0);
            double h = numOr(invokePublic("javafx.geometry.Bounds", sceneBounds, "getHeight"), 0);
            return new double[]{x, y, w, h};
        } catch (Throwable ignored) {
            return null;
        }
    }

    private static void walkFx(Object node, int depth, int maxDepth, String filter, List<String> out) {
        if (depth > maxDepth) return;
        String desc = describeFx(node);
        if (filter == null || desc.toLowerCase(Locale.ROOT).contains(filter.toLowerCase(Locale.ROOT))) {
            out.add(filter == null ? "  ".repeat(depth) + desc : desc);
        }
        Object children = invokePublic("javafx.scene.Parent", node, "getChildrenUnmodifiable");
        if (children instanceof Iterable<?> it) {
            for (Object child : it) {
                boolean vis = !Boolean.FALSE.equals(invokePublic("javafx.scene.Node", child, "isVisible"));
                if (vis || filter != null) {
                    walkFx(child, depth + 1, maxDepth, filter, out);
                }
            }
        }
    }

    private static String describeFx(Object node) {
        StringBuilder sb = new StringBuilder();
        sb.append(node.getClass().getSimpleName());
        String id = str(invokePublic("javafx.scene.Node", node, "getId"));
        if (id != null && !id.isBlank()) sb.append('#').append(id);
        String text = fxText(node);
        if (text != null && !text.isEmpty()) sb.append(" \"").append(text.replace("\n", "\\n")).append('"');
        sb.append(' ').append(idOf(node));
        double[] bounds = fxSceneBounds(node);
        if (bounds != null) {
            sb.append(" (").append((int) Math.round(bounds[0])).append(',').append((int) Math.round(bounds[1]))
                    .append(' ').append((int) Math.round(bounds[2])).append('x').append((int) Math.round(bounds[3])).append(')');
        }
        if (Boolean.FALSE.equals(invokePublic("javafx.scene.Node", node, "isVisible"))) sb.append(" [hidden]");
        if (Boolean.TRUE.equals(invokePublic("javafx.scene.Node", node, "isDisabled"))) sb.append(" [disabled]");
        if (Boolean.TRUE.equals(invokePublic("javafx.scene.Node", node, "isFocused"))) sb.append(" [focused]");
        return sb.toString();
    }

    private static boolean isDescendantFx(Object root, Object candidate) {
        if (root == candidate) return true;
        Object cur = candidate;
        for (int guard = 0; cur != null && guard < 256; guard++) {
            if (cur == root) return true;
            cur = invokePublic("javafx.scene.Node", cur, "getParent");
        }
        return false;
    }

    private static Object findFxNode(Object root, String query) {
        String q = query.trim();
        if (q.startsWith("@")) {
            Object found = byId(q);
            return (found != null && isDescendantFx(root, found)) ? found : null;
        }
        return findFxRecursive(root, q);
    }

    private static Object findFxRecursive(Object node, String query) {
        if (matchesFx(node, query)) return node;
        Object children = invokePublic("javafx.scene.Parent", node, "getChildrenUnmodifiable");
        if (children instanceof Iterable<?> it) {
            for (Object child : it) {
                Object found = findFxRecursive(child, query);
                if (found != null) return found;
            }
        }
        return null;
    }

    private static boolean matchesFx(Object node, String query) {
        String id = str(invokePublic("javafx.scene.Node", node, "getId"));
        if (query.startsWith("#")) return query.substring(1).equals(id);
        String text = fxText(node);
        if (query.length() >= 2 && query.startsWith("\"") && query.endsWith("\"")) {
            return text != null && text.equals(query.substring(1, query.length() - 1));
        }
        return matchesTypeName(node.getClass(), query) || (text != null && text.equals(query));
    }

    private static Object hitTestFx(Object node, double sceneX, double sceneY) {
        if (Boolean.FALSE.equals(invokePublic("javafx.scene.Node", node, "isVisible"))) return null;
        if (Boolean.TRUE.equals(invokePublic("javafx.scene.Node", node, "isMouseTransparent"))) return null;
        double[] bounds = fxSceneBounds(node);
        boolean inside = bounds != null && sceneX >= bounds[0] && sceneX <= bounds[0] + bounds[2]
                && sceneY >= bounds[1] && sceneY <= bounds[1] + bounds[3];
        Object children = invokePublic("javafx.scene.Parent", node, "getChildrenUnmodifiable");
        if (children instanceof List<?> list) {
            for (int i = list.size() - 1; i >= 0; i--) {
                Object hit = hitTestFx(list.get(i), sceneX, sceneY);
                if (hit != null) return hit;
            }
        }
        return inside ? node : null;
    }

    private static void guardFxInteractable(Object node, Object root, boolean requireEnabled) {
        if (!isDescendantFx(root, node)) {
            throw new IllegalArgumentException("Control does not belong to the chosen window");
        }
        if (Boolean.FALSE.equals(invokePublic("javafx.scene.Node", node, "isVisible"))) {
            throw new IllegalStateException(describeFx(node) + " is hidden");
        }
        if (requireEnabled && Boolean.TRUE.equals(invokePublic("javafx.scene.Node", node, "isDisabled"))) {
            throw new IllegalStateException(describeFx(node) + " is disabled");
        }
    }

    // --- Screenshot ---

    private static Map<String, Object> takeScreenshot(Map<String, Object> req) throws Exception {
        Object win = findWindow(str(req.get("window")));
        if (win instanceof Window sw) {
            return onEdt(() -> {
                int w = Math.max(1, sw.getWidth());
                int h = Math.max(1, sw.getHeight());
                BufferedImage img = new BufferedImage(w, h, BufferedImage.TYPE_INT_ARGB);
                Graphics2D g = img.createGraphics();
                try {
                    sw.printAll(g);
                } finally {
                    g.dispose();
                }
                ByteArrayOutputStream bytes = new ByteArrayOutputStream();
                ImageIO.write(img, "png", bytes);
                Map<String, Object> res = new LinkedHashMap<>();
                res.put("png", Base64.getEncoder().encodeToString(bytes.toByteArray()));
                res.put("width", w);
                res.put("height", h);
                res.put("scale", 1.0);
                return res;
            });
        }
        return onFx(() -> {
            Object scene = invokePublic("javafx.stage.Window", win, "getScene");
            if (scene == null) throw new IllegalStateException("JavaFX window has no scene");
            Class<?> sceneClass = fxClass("javafx.scene.Scene");
            Class<?> writableClass = fxClass("javafx.scene.image.WritableImage");
            Object fxImg = sceneClass.getMethod("snapshot", writableClass).invoke(scene, new Object[]{null});
            Class<?> imageClass = fxClass("javafx.scene.image.Image");
            int w = Math.max(1, (int) Math.round(numOr(imageClass.getMethod("getWidth").invoke(fxImg), 1)));
            int h = Math.max(1, (int) Math.round(numOr(imageClass.getMethod("getHeight").invoke(fxImg), 1)));
            Object reader = imageClass.getMethod("getPixelReader").invoke(fxImg);
            Class<?> readerApi = fxClass("javafx.scene.image.PixelReader");
            Method getArgb = readerApi.getMethod("getArgb", int.class, int.class);
            BufferedImage img = new BufferedImage(w, h, BufferedImage.TYPE_INT_ARGB);
            for (int y = 0; y < h; y++) {
                for (int x = 0; x < w; x++) {
                    img.setRGB(x, y, (Integer) getArgb.invoke(reader, x, y));
                }
            }
            double sceneW = numOr(invokePublic("javafx.scene.Scene", scene, "getWidth"), w);
            double scale = sceneW > 0 ? w / sceneW : 1.0;
            ByteArrayOutputStream bytes = new ByteArrayOutputStream();
            ImageIO.write(img, "png", bytes);
            Map<String, Object> res = new LinkedHashMap<>();
            res.put("png", Base64.getEncoder().encodeToString(bytes.toByteArray()));
            res.put("width", w);
            res.put("height", h);
            res.put("scale", scale);
            return res;
        });
    }

    // --- Input parsing & dispatch ---

    private record Modifiers(boolean shift, boolean ctrl, boolean alt, boolean meta) {
        int awtMask() {
            int m = 0;
            if (shift) m |= InputEvent.SHIFT_DOWN_MASK;
            if (ctrl) m |= InputEvent.CTRL_DOWN_MASK;
            if (alt) m |= InputEvent.ALT_DOWN_MASK;
            if (meta) m |= InputEvent.META_DOWN_MASK;
            return m;
        }

        boolean any() {
            return shift || ctrl || alt || meta;
        }
    }

    private static Modifiers parseModifiers(Object raw) {
        boolean shift = false, ctrl = false, alt = false, meta = false;
        boolean mac = System.getProperty("os.name", "").toLowerCase(Locale.ROOT).contains("mac");
        if (raw instanceof Iterable<?> list) {
            for (Object item : list) {
                String name = str(item);
                if (name == null) throw new IllegalArgumentException("Modifier must be a string");
                switch (name.trim().toLowerCase(Locale.ROOT)) {
                    case "shift" -> shift = true;
                    case "ctrl", "control" -> ctrl = true;
                    case "alt", "option" -> alt = true;
                    case "cmd", "meta", "command" -> meta = true;
                    case "primary" -> { if (mac) meta = true; else ctrl = true; }
                    default -> throw new IllegalArgumentException("Unknown modifier '" + name + "'");
                }
            }
        }
        return new Modifiers(shift, ctrl, alt, meta);
    }

    private static String doClick(Map<String, Object> req) throws Exception {
        Object win = findWindow(str(req.get("window")));
        String ctrlSel = str(req.get("control"));
        Double reqX = req.get("x") instanceof Number n ? n.doubleValue() : null;
        Double reqY = req.get("y") instanceof Number n ? n.doubleValue() : null;
        if (ctrlSel == null && (reqX == null || reqY == null)) {
            throw new IllegalArgumentException("Name a control, or give x and y in the window");
        }
        String button = str(req.get("button"));
        String btnLower = button == null ? "left" : button.trim().toLowerCase(Locale.ROOT);
        if (!btnLower.equals("left") && !btnLower.equals("right") && !btnLower.equals("middle")) {
            throw new IllegalArgumentException("A button is left, right or middle, not '" + button + "'");
        }
        int count = req.get("count") instanceof Number n ? n.intValue() : 1;
        if (count < 1 || count > 3) {
            throw new IllegalArgumentException("Click count must be between 1 and 3");
        }
        Modifiers mods = parseModifiers(req.get("modifiers"));

        if (win instanceof Window sw) {
            int awtButton = switch (btnLower) {
                case "left" -> MouseEvent.BUTTON1;
                case "middle" -> MouseEvent.BUTTON2;
                case "right" -> MouseEvent.BUTTON3;
                default -> MouseEvent.BUTTON1;
            };
            int downMask = mods.awtMask() | switch (btnLower) {
                case "left" -> InputEvent.BUTTON1_DOWN_MASK;
                case "middle" -> InputEvent.BUTTON2_DOWN_MASK;
                case "right" -> InputEvent.BUTTON3_DOWN_MASK;
                default -> InputEvent.BUTTON1_DOWN_MASK;
            };
            return onEdt(() -> {
                Component target;
                int lx, ly;
                if (ctrlSel != null) {
                    target = findSwingControl(sw, ctrlSel);
                    if (target == null) throw new IllegalArgumentException("No control matching '" + ctrlSel + "'");
                    guardSwingInteractable(target, sw, true);
                    lx = reqX != null ? (int) Math.round(reqX) : target.getWidth() / 2;
                    ly = reqY != null ? (int) Math.round(reqY) : target.getHeight() / 2;
                } else {
                    int wx = (int) Math.round(reqX);
                    int wy = (int) Math.round(reqY);
                    target = SwingUtilities.getDeepestComponentAt(sw, wx, wy);
                    if (target == null) throw new IllegalArgumentException("No visible control at (" + wx + "," + wy + ")");
                    guardSwingInteractable(target, sw, true);
                    Point local = SwingUtilities.convertPoint(sw, wx, wy, target);
                    lx = local.x;
                    ly = local.y;
                }
                if (target instanceof AbstractButton btn && btnLower.equals("left") && count == 1 && !mods.any()) {
                    btn.doClick();
                    return "Clicked " + describeSwing(target, sw);
                }
                target.requestFocusInWindow();
                long now = System.currentTimeMillis();
                boolean popupTrigger = btnLower.equals("right");
                for (int click = 1; click <= count; click++) {
                    long base = now + (click - 1) * 15L;
                    target.dispatchEvent(new MouseEvent(target, MouseEvent.MOUSE_PRESSED, base, downMask, lx, ly, click, popupTrigger, awtButton));
                    target.dispatchEvent(new MouseEvent(target, MouseEvent.MOUSE_RELEASED, base + 5, mods.awtMask(), lx, ly, click, popupTrigger, awtButton));
                    target.dispatchEvent(new MouseEvent(target, MouseEvent.MOUSE_CLICKED, base + 10, mods.awtMask(), lx, ly, click, false, awtButton));
                }
                return "Clicked " + describeSwing(target, sw);
            });
        }

        return onFx(() -> {
            Object scene = invokePublic("javafx.stage.Window", win, "getScene");
            Object root = scene != null ? invokePublic("javafx.scene.Scene", scene, "getRoot") : null;
            if (root == null) throw new IllegalStateException("JavaFX window has no scene root");
            Object target;
            double sx, sy;
            if (ctrlSel != null) {
                target = findFxNode(root, ctrlSel);
                if (target == null) throw new IllegalArgumentException("No control matching '" + ctrlSel + "'");
                guardFxInteractable(target, root, true);
                double[] b = fxSceneBounds(target);
                sx = b != null ? (reqX != null ? b[0] + reqX : b[0] + b[2] / 2.0) : (reqX != null ? reqX : 0);
                sy = b != null ? (reqY != null ? b[1] + reqY : b[1] + b[3] / 2.0) : (reqY != null ? reqY : 0);
            } else {
                sx = reqX;
                sy = reqY;
                target = hitTestFx(root, sx, sy);
                if (target == null) throw new IllegalArgumentException("No visible control at (" + sx + "," + sy + ")");
                guardFxInteractable(target, root, true);
            }
            invokePublic("javafx.scene.Node", target, "requestFocus");
            Class<?> mouseEventClass = fxClass("javafx.scene.input.MouseEvent");
            Class<?> eventTypeClass = fxClass("javafx.event.EventType");
            Class<?> mouseButtonClass = fxClass("javafx.scene.input.MouseButton");
            Class<?> pickResultClass = fxClass("javafx.scene.input.PickResult");
            Class<?> eventClass = fxClass("javafx.event.Event");
            Class<?> eventTargetClass = fxClass("javafx.event.EventTarget");
            Method fireEvent = eventClass.getMethod("fireEvent", eventTargetClass, eventClass);
            Object fxButton = Enum.valueOf(mouseButtonClass.asSubclass(Enum.class), switch (btnLower) {
                case "left" -> "PRIMARY";
                case "middle" -> "MIDDLE";
                case "right" -> "SECONDARY";
                default -> "PRIMARY";
            });
            Object pick = pickResultClass.getConstructor(fxClass("javafx.scene.Node"), double.class, double.class)
                    .newInstance(target, sx, sy);
            Constructor<?> mouseCtor = mouseEventClass.getConstructor(
                    eventTypeClass, double.class, double.class, double.class, double.class,
                    mouseButtonClass, int.class,
                    boolean.class, boolean.class, boolean.class, boolean.class,
                    boolean.class, boolean.class, boolean.class,
                    boolean.class, boolean.class, boolean.class, pickResultClass);
            Object pressedType = mouseEventClass.getField("MOUSE_PRESSED").get(null);
            Object releasedType = mouseEventClass.getField("MOUSE_RELEASED").get(null);
            Object clickedType = mouseEventClass.getField("MOUSE_CLICKED").get(null);
            boolean primary = btnLower.equals("left");
            boolean middle = btnLower.equals("middle");
            boolean secondary = btnLower.equals("right");
            for (int click = 1; click <= count; click++) {
                fireEvent.invoke(null, target, mouseCtor.newInstance(
                        pressedType, sx, sy, sx, sy, fxButton, click,
                        mods.shift(), mods.ctrl(), mods.alt(), mods.meta(),
                        primary, middle, secondary, false, secondary, true, pick));
                fireEvent.invoke(null, target, mouseCtor.newInstance(
                        releasedType, sx, sy, sx, sy, fxButton, click,
                        mods.shift(), mods.ctrl(), mods.alt(), mods.meta(),
                        false, false, false, false, secondary, true, pick));
                fireEvent.invoke(null, target, mouseCtor.newInstance(
                        clickedType, sx, sy, sx, sy, fxButton, click,
                        mods.shift(), mods.ctrl(), mods.alt(), mods.meta(),
                        false, false, false, false, false, true, pick));
            }
            if (primary && count == 1 && !mods.any()) {
                invokePublic("javafx.scene.control.ButtonBase", target, "fire");
            }
            return "Clicked " + describeFx(target);
        });
    }

    private static String doType(Map<String, Object> req) throws Exception {
        Object win = findWindow(str(req.get("window")));
        String ctrlSel = str(req.get("control"));
        String text = str(req.get("text"));
        if (text == null) throw new IllegalArgumentException("text is required");
        boolean replace = Boolean.TRUE.equals(req.get("replace"));
        if (win instanceof Window sw) {
            return onEdt(() -> {
                Component target;
                if (ctrlSel != null) {
                    target = findSwingControl(sw, ctrlSel);
                    if (target == null) throw new IllegalArgumentException("No control matching '" + ctrlSel + "'");
                } else {
                    Component focused = KeyboardFocusManager.getCurrentKeyboardFocusManager().getFocusOwner();
                    target = (focused != null && SwingUtilities.isDescendingFrom(focused, sw)) ? focused : null;
                    if (target == null) throw new IllegalStateException("No focused control in the chosen window");
                }
                guardSwingInteractable(target, sw, true);
                target.requestFocusInWindow();
                if (target instanceof JTextComponent tc) {
                    if (replace) {
                        tc.setText(text);
                    } else {
                        tc.replaceSelection(text);
                    }
                    return "Typed " + text.length() + " characters into " + describeSwing(target, sw);
                }
                long now = System.currentTimeMillis();
                for (int i = 0; i < text.length(); i++) {
                    target.dispatchEvent(new KeyEvent(target, KeyEvent.KEY_TYPED, now + i, 0, KeyEvent.VK_UNDEFINED, text.charAt(i)));
                }
                return "Typed " + text.length() + " characters into " + describeSwing(target, sw);
            });
        }
        return onFx(() -> {
            Object scene = invokePublic("javafx.stage.Window", win, "getScene");
            Object root = scene != null ? invokePublic("javafx.scene.Scene", scene, "getRoot") : null;
            if (root == null) throw new IllegalStateException("JavaFX window has no scene root");
            Object target = ctrlSel != null ? findFxNode(root, ctrlSel) : invokePublic("javafx.scene.Scene", scene, "getFocusOwner");
            if (target == null) throw new IllegalArgumentException(ctrlSel != null ? "No control matching '" + ctrlSel + "'" : "No focused control in the chosen window");
            guardFxInteractable(target, root, true);
            invokePublic("javafx.scene.Node", target, "requestFocus");
            Class<?> ticClass = fxClass("javafx.scene.control.TextInputControl");
            if (ticClass.isInstance(target)) {
                if (replace) {
                    ticClass.getMethod("setText", String.class).invoke(target, text);
                } else {
                    ticClass.getMethod("replaceSelection", String.class).invoke(target, text);
                }
                return "Typed " + text.length() + " characters into " + describeFx(target);
            }
            for (int i = 0; i < text.length(); i++) {
                fireFxKeyTyped(target, String.valueOf(text.charAt(i)));
            }
            return "Typed " + text.length() + " characters into " + describeFx(target);
        });
    }

    private record KeyChord(String rawKey, Modifiers mods) {}

    private static List<KeyChord> parseKeyChords(String keys) {
        if (keys == null || keys.isBlank()) throw new IllegalArgumentException("keys is required");
        boolean mac = System.getProperty("os.name", "").toLowerCase(Locale.ROOT).contains("mac");
        List<KeyChord> out = new ArrayList<>();
        for (String token : keys.trim().split("\\s+")) {
            String[] parts = token.split("\\+");
            if (parts.length == 0) continue;
            boolean shift = false, ctrl = false, alt = false, meta = false;
            for (int i = 0; i < parts.length - 1; i++) {
                switch (parts[i].trim().toLowerCase(Locale.ROOT)) {
                    case "shift" -> shift = true;
                    case "ctrl", "control" -> ctrl = true;
                    case "alt", "option" -> alt = true;
                    case "cmd", "meta", "command" -> meta = true;
                    case "primary" -> { if (mac) meta = true; else ctrl = true; }
                    default -> throw new IllegalArgumentException("Unknown modifier '" + parts[i] + "' in '" + token + "'");
                }
            }
            String keyPart = parts[parts.length - 1].trim();
            if (keyPart.isEmpty()) throw new IllegalArgumentException("Missing key in chord '" + token + "'");
            out.add(new KeyChord(keyPart, new Modifiers(shift, ctrl, alt, meta)));
        }
        if (out.isEmpty()) throw new IllegalArgumentException("keys is required");
        return out;
    }

    private static String doKey(Map<String, Object> req) throws Exception {
        Object win = findWindow(str(req.get("window")));
        String ctrlSel = str(req.get("control"));
        String keys = str(req.get("keys"));
        List<KeyChord> chords = parseKeyChords(keys);
        if (win instanceof Window sw) {
            // Validate all key codes before dispatching anything.
            int[] vks = new int[chords.size()];
            for (int i = 0; i < chords.size(); i++) {
                vks[i] = swingKeyCode(chords.get(i).rawKey());
                if (vks[i] == KeyEvent.VK_UNDEFINED) {
                    throw new IllegalArgumentException("Unknown key '" + chords.get(i).rawKey() + "'");
                }
            }
            return onEdt(() -> {
                Component target;
                if (ctrlSel != null) {
                    target = findSwingControl(sw, ctrlSel);
                    if (target == null) throw new IllegalArgumentException("No control matching '" + ctrlSel + "'");
                } else {
                    Component focused = KeyboardFocusManager.getCurrentKeyboardFocusManager().getFocusOwner();
                    target = (focused != null && SwingUtilities.isDescendingFrom(focused, sw)) ? focused : null;
                    if (target == null) throw new IllegalStateException("No focused control in the chosen window");
                }
                guardSwingInteractable(target, sw, true);
                target.requestFocusInWindow();
                long now = System.currentTimeMillis();
                for (int i = 0; i < chords.size(); i++) {
                    KeyChord chord = chords.get(i);
                    int vk = vks[i];
                    int mask = chord.mods().awtMask();
                    long base = now + i * 15L;
                    target.dispatchEvent(new KeyEvent(target, KeyEvent.KEY_PRESSED, base, mask, vk, KeyEvent.CHAR_UNDEFINED));
                    if (target instanceof JTextComponent tc) {
                        if (vk == KeyEvent.VK_A && (chord.mods().ctrl() || chord.mods().meta()) && !chord.mods().alt()) {
                            tc.selectAll();
                        } else if (vk == KeyEvent.VK_BACK_SPACE && !chord.mods().any()) {
                            int dot = tc.getCaretPosition();
                            int mark = tc.getCaret().getMark();
                            if (dot != mark) tc.replaceSelection("");
                            else if (dot > 0) {
                                tc.select(dot - 1, dot);
                                tc.replaceSelection("");
                            }
                        } else if (vk == KeyEvent.VK_DELETE && !chord.mods().any()) {
                            int dot = tc.getCaretPosition();
                            int mark = tc.getCaret().getMark();
                            if (dot != mark) tc.replaceSelection("");
                            else if (dot < tc.getDocument().getLength()) {
                                tc.select(dot, dot + 1);
                                tc.replaceSelection("");
                            }
                        }
                    }
                    if (vk == KeyEvent.VK_ENTER && !chord.mods().any()) {
                        if (target instanceof JTextField tf) tf.postActionEvent();
                        else if (target instanceof AbstractButton btn) btn.doClick();
                    } else if (vk == KeyEvent.VK_SPACE && !chord.mods().any() && target instanceof AbstractButton btn) {
                        btn.doClick();
                    }
                    target.dispatchEvent(new KeyEvent(target, KeyEvent.KEY_RELEASED, base + 5, mask, vk, KeyEvent.CHAR_UNDEFINED));
                }
                return "Pressed " + keys.trim() + " in " + describeSwing(target, sw);
            });
        }

        return onFx(() -> {
            Object scene = invokePublic("javafx.stage.Window", win, "getScene");
            Object root = scene != null ? invokePublic("javafx.scene.Scene", scene, "getRoot") : null;
            if (root == null) throw new IllegalStateException("JavaFX window has no scene root");
            Object target = ctrlSel != null ? findFxNode(root, ctrlSel) : invokePublic("javafx.scene.Scene", scene, "getFocusOwner");
            if (target == null) throw new IllegalArgumentException(ctrlSel != null ? "No control matching '" + ctrlSel + "'" : "No focused control in the chosen window");
            guardFxInteractable(target, root, true);
            invokePublic("javafx.scene.Node", target, "requestFocus");

            Class<?> keyCodeClass = fxClass("javafx.scene.input.KeyCode");
            Object[] fxCodes = new Object[chords.size()];
            for (int i = 0; i < chords.size(); i++) {
                fxCodes[i] = resolveFxKeyCode(keyCodeClass, chords.get(i).rawKey());
                if (fxCodes[i] == null) {
                    throw new IllegalArgumentException("Unknown key '" + chords.get(i).rawKey() + "'");
                }
            }
            Class<?> keyEventClass = fxClass("javafx.scene.input.KeyEvent");
            Class<?> eventTypeClass = fxClass("javafx.event.EventType");
            Class<?> eventClass = fxClass("javafx.event.Event");
            Class<?> eventTargetClass = fxClass("javafx.event.EventTarget");
            Method fireEvent = eventClass.getMethod("fireEvent", eventTargetClass, eventClass);
            Constructor<?> keyCtor = keyEventClass.getConstructor(
                    eventTypeClass, String.class, String.class, keyCodeClass,
                    boolean.class, boolean.class, boolean.class, boolean.class);
            Object pressedType = keyEventClass.getField("KEY_PRESSED").get(null);
            Object releasedType = keyEventClass.getField("KEY_RELEASED").get(null);
            Class<?> ticClass = fxClass("javafx.scene.control.TextInputControl");

            for (int i = 0; i < chords.size(); i++) {
                KeyChord chord = chords.get(i);
                Object code = fxCodes[i];
                String codeName = ((Enum<?>) code).name();
                Modifiers m = chord.mods();
                fireEvent.invoke(null, target, keyCtor.newInstance(
                        pressedType, "", chord.rawKey(), code, m.shift(), m.ctrl(), m.alt(), m.meta()));
                if (ticClass.isInstance(target)) {
                    if (codeName.equals("A") && (m.ctrl() || m.meta()) && !m.alt()) {
                        ticClass.getMethod("selectAll").invoke(target);
                    } else if (codeName.equals("BACK_SPACE") && !m.any()) {
                        ticClass.getMethod("deletePreviousChar").invoke(target);
                    } else if (codeName.equals("DELETE") && !m.any()) {
                        ticClass.getMethod("deleteNextChar").invoke(target);
                    }
                }
                if ((codeName.equals("ENTER") || codeName.equals("SPACE")) && !m.any()) {
                    invokePublic("javafx.scene.control.ButtonBase", target, "fire");
                }
                if (codeName.equals("ENTER") && !m.any()) {
                    invokePublic("javafx.scene.control.TextField", target, "fireEvent",
                            new Class<?>[]{eventClass}, fxClass("javafx.event.ActionEvent").getConstructor().newInstance());
                }
                fireEvent.invoke(null, target, keyCtor.newInstance(
                        releasedType, "", chord.rawKey(), code, m.shift(), m.ctrl(), m.alt(), m.meta()));
            }
            return "Pressed " + keys.trim() + " in " + describeFx(target);
        });
    }

    private static void fireFxKeyTyped(Object target, String ch) throws Exception {
        Class<?> keyEventClass = fxClass("javafx.scene.input.KeyEvent");
        Class<?> keyCodeClass = fxClass("javafx.scene.input.KeyCode");
        Class<?> eventTypeClass = fxClass("javafx.event.EventType");
        Class<?> eventClass = fxClass("javafx.event.Event");
        Class<?> eventTargetClass = fxClass("javafx.event.EventTarget");
        Object typedType = keyEventClass.getField("KEY_TYPED").get(null);
        Object undefined = Enum.valueOf(keyCodeClass.asSubclass(Enum.class), "UNDEFINED");
        Constructor<?> keyCtor = keyEventClass.getConstructor(
                eventTypeClass, String.class, String.class, keyCodeClass,
                boolean.class, boolean.class, boolean.class, boolean.class);
        eventClass.getMethod("fireEvent", eventTargetClass, eventClass)
                .invoke(null, target, keyCtor.newInstance(typedType, ch, "", undefined, false, false, false, false));
    }

    private static String doScroll(Map<String, Object> req) throws Exception {
        Object win = findWindow(str(req.get("window")));
        String ctrlSel = str(req.get("control"));
        Double reqX = req.get("x") instanceof Number n ? n.doubleValue() : null;
        Double reqY = req.get("y") instanceof Number n ? n.doubleValue() : null;
        double dx = numOr(req.get("dx"), 0);
        double dy = req.get("dy") instanceof Number n ? n.doubleValue() : (req.get("dx") == null ? 3.0 : 0.0);
        Modifiers mods = parseModifiers(req.get("modifiers"));

        if (win instanceof Window sw) {
            return onEdt(() -> {
                Component target;
                int lx, ly;
                if (ctrlSel != null) {
                    target = findSwingControl(sw, ctrlSel);
                    if (target == null) throw new IllegalArgumentException("No control matching '" + ctrlSel + "'");
                    guardSwingInteractable(target, sw, false);
                    lx = reqX != null ? (int) Math.round(reqX) : target.getWidth() / 2;
                    ly = reqY != null ? (int) Math.round(reqY) : target.getHeight() / 2;
                } else if (reqX != null && reqY != null) {
                    int wx = (int) Math.round(reqX);
                    int wy = (int) Math.round(reqY);
                    target = SwingUtilities.getDeepestComponentAt(sw, wx, wy);
                    if (target == null) target = sw;
                    guardSwingInteractable(target, sw, false);
                    Point local = SwingUtilities.convertPoint(sw, wx, wy, target);
                    lx = local.x;
                    ly = local.y;
                } else {
                    target = sw;
                    lx = sw.getWidth() / 2;
                    ly = sw.getHeight() / 2;
                }
                long now = System.currentTimeMillis();
                if (dy != 0) {
                    int rotY = dy > 0 ? Math.max(1, (int) Math.round(dy)) : Math.min(-1, (int) Math.round(dy));
                    target.dispatchEvent(new MouseWheelEvent(target, MouseEvent.MOUSE_WHEEL, now,
                            mods.awtMask(), lx, ly, 0, false, MouseWheelEvent.WHEEL_UNIT_SCROLL, 3, rotY));
                }
                if (dx != 0) {
                    int rotX = dx > 0 ? Math.max(1, (int) Math.round(dx)) : Math.min(-1, (int) Math.round(dx));
                    target.dispatchEvent(new MouseWheelEvent(target, MouseEvent.MOUSE_WHEEL, now + 5,
                            mods.awtMask() | InputEvent.SHIFT_DOWN_MASK, lx, ly, 0, false, MouseWheelEvent.WHEEL_UNIT_SCROLL, 3, rotX));
                }
                return "Scrolled over " + describeSwing(target, sw);
            });
        }

        return onFx(() -> {
            Object scene = invokePublic("javafx.stage.Window", win, "getScene");
            Object root = scene != null ? invokePublic("javafx.scene.Scene", scene, "getRoot") : null;
            if (root == null) throw new IllegalStateException("JavaFX window has no scene root");
            Object target;
            double sx, sy;
            if (ctrlSel != null) {
                target = findFxNode(root, ctrlSel);
                if (target == null) throw new IllegalArgumentException("No control matching '" + ctrlSel + "'");
                guardFxInteractable(target, root, false);
                double[] b = fxSceneBounds(target);
                sx = b != null ? (reqX != null ? b[0] + reqX : b[0] + b[2] / 2.0) : 0;
                sy = b != null ? (reqY != null ? b[1] + reqY : b[1] + b[3] / 2.0) : 0;
            } else if (reqX != null && reqY != null) {
                sx = reqX;
                sy = reqY;
                target = hitTestFx(root, sx, sy);
                if (target == null) target = root;
                guardFxInteractable(target, root, false);
            } else {
                target = root;
                double[] b = fxSceneBounds(root);
                sx = b != null ? b[0] + b[2] / 2.0 : 0;
                sy = b != null ? b[1] + b[3] / 2.0 : 0;
            }
            Class<?> scrollEventClass = fxClass("javafx.scene.input.ScrollEvent");
            Class<?> eventTypeClass = fxClass("javafx.event.EventType");
            Class<?> horizUnitsClass = fxClass("javafx.scene.input.ScrollEvent$HorizontalTextScrollUnits");
            Class<?> vertUnitsClass = fxClass("javafx.scene.input.ScrollEvent$VerticalTextScrollUnits");
            Class<?> pickResultClass = fxClass("javafx.scene.input.PickResult");
            Class<?> eventClass = fxClass("javafx.event.Event");
            Class<?> eventTargetClass = fxClass("javafx.event.EventTarget");
            Object scrollType = scrollEventClass.getField("SCROLL").get(null);
            Object hNone = Enum.valueOf(horizUnitsClass.asSubclass(Enum.class), "NONE");
            Object vLines = Enum.valueOf(vertUnitsClass.asSubclass(Enum.class), "LINES");
            Object pick = pickResultClass.getConstructor(fxClass("javafx.scene.Node"), double.class, double.class)
                    .newInstance(target, sx, sy);
            Constructor<?> scrollCtor = scrollEventClass.getConstructor(
                    eventTypeClass, double.class, double.class, double.class, double.class,
                    boolean.class, boolean.class, boolean.class, boolean.class,
                    boolean.class, boolean.class,
                    double.class, double.class, double.class, double.class,
                    horizUnitsClass, double.class, vertUnitsClass, double.class,
                    int.class, pickResultClass);
            double deltaX = -dx * 40.0;
            double deltaY = -dy * 40.0;
            Object event = scrollCtor.newInstance(
                    scrollType, sx, sy, sx, sy,
                    mods.shift(), mods.ctrl(), mods.alt(), mods.meta(),
                    false, false,
                    deltaX, deltaY, deltaX, deltaY,
                    hNone, 0.0, vLines, -dy * 3.0,
                    0, pick);
            eventClass.getMethod("fireEvent", eventTargetClass, eventClass).invoke(null, target, event);
            return "Scrolled over " + describeFx(target);
        });
    }

    private static int swingKeyCode(String name) {
        String lower = name.trim().toLowerCase(Locale.ROOT);
        return switch (lower) {
            case "enter", "return" -> KeyEvent.VK_ENTER;
            case "escape", "esc" -> KeyEvent.VK_ESCAPE;
            case "tab" -> KeyEvent.VK_TAB;
            case "backspace", "back" -> KeyEvent.VK_BACK_SPACE;
            case "delete", "del" -> KeyEvent.VK_DELETE;
            case "space" -> KeyEvent.VK_SPACE;
            case "up" -> KeyEvent.VK_UP;
            case "down" -> KeyEvent.VK_DOWN;
            case "left" -> KeyEvent.VK_LEFT;
            case "right" -> KeyEvent.VK_RIGHT;
            case "home" -> KeyEvent.VK_HOME;
            case "end" -> KeyEvent.VK_END;
            case "pageup", "page_up" -> KeyEvent.VK_PAGE_UP;
            case "pagedown", "page_down" -> KeyEvent.VK_PAGE_DOWN;
            default -> {
                if (lower.startsWith("f") && lower.length() >= 2 && lower.length() <= 3) {
                    try {
                        int fn = Integer.parseInt(lower.substring(1));
                        if (fn >= 1 && fn <= 12) yield KeyEvent.VK_F1 + (fn - 1);
                    } catch (NumberFormatException ignored) {}
                }
                if (lower.length() == 2 && lower.charAt(0) == 'd' && Character.isDigit(lower.charAt(1))) {
                    yield KeyEvent.VK_0 + (lower.charAt(1) - '0');
                }
                if (name.length() == 1) {
                    char ch = name.charAt(0);
                    if (ch >= 'a' && ch <= 'z') yield KeyEvent.VK_A + (ch - 'a');
                    if (ch >= 'A' && ch <= 'Z') yield KeyEvent.VK_A + (ch - 'A');
                    if (ch >= '0' && ch <= '9') yield KeyEvent.VK_0 + (ch - '0');
                    yield KeyEvent.getExtendedKeyCodeForChar(ch);
                }
                yield KeyEvent.VK_UNDEFINED;
            }
        };
    }

    private static Object resolveFxKeyCode(Class<?> keyCodeClass, String name) {
        String lower = name.trim().toLowerCase(Locale.ROOT);
        String enumName = switch (lower) {
            case "enter", "return" -> "ENTER";
            case "escape", "esc" -> "ESCAPE";
            case "tab" -> "TAB";
            case "backspace", "back" -> "BACK_SPACE";
            case "delete", "del" -> "DELETE";
            case "space" -> "SPACE";
            case "up" -> "UP";
            case "down" -> "DOWN";
            case "left" -> "LEFT";
            case "right" -> "RIGHT";
            case "home" -> "HOME";
            case "end" -> "END";
            case "pageup", "page_up" -> "PAGE_UP";
            case "pagedown", "page_down" -> "PAGE_DOWN";
            default -> {
                if (lower.length() == 2 && lower.charAt(0) == 'd' && Character.isDigit(lower.charAt(1))) {
                    yield "DIGIT" + lower.charAt(1);
                }
                if (name.length() == 1 && Character.isDigit(name.charAt(0))) {
                    yield "DIGIT" + name.charAt(0);
                }
                yield name.trim().toUpperCase(Locale.ROOT);
            }
        };
        try {
            return Enum.valueOf(keyCodeClass.asSubclass(Enum.class), enumName);
        } catch (IllegalArgumentException ignored) {
            return null;
        }
    }

    private static String str(Object o) {
        return o instanceof String s ? s : null;
    }

    private static double numOr(Object o, double fallback) {
        return o instanceof Number n ? n.doubleValue() : fallback;
    }

    @FunctionalInterface
    private interface ThrowingSupplier<T> {
        T get() throws Exception;
    }

    /** Strict, bounded, dependency-free JSON parser and serializer for the loopback protocol. */
    private static final class Json {
        private final String s;
        private int p;

        private Json(String s) {
            this.s = s;
        }

        @SuppressWarnings("unchecked")
        static Map<String, Object> parseObject(String text) {
            Json parser = new Json(text);
            Object v = parser.readValue(0);
            parser.ws();
            if (parser.p != parser.s.length()) {
                throw new IllegalArgumentException("Unexpected trailing content in JSON");
            }
            if (v instanceof Map<?, ?> m) return (Map<String, Object>) m;
            throw new IllegalArgumentException("Expected JSON object");
        }

        private void ws() {
            while (p < s.length()) {
                char c = s.charAt(p);
                if (c == ' ' || c == '\t' || c == '\r' || c == '\n') p++;
                else break;
            }
        }

        private Object readValue(int depth) {
            if (depth > MAX_JSON_DEPTH) throw new IllegalArgumentException("JSON nesting too deep");
            ws();
            if (p >= s.length()) throw new IllegalArgumentException("Unexpected end of JSON");
            char c = s.charAt(p);
            if (c == '{') return readObject(depth + 1);
            if (c == '[') return readArray(depth + 1);
            if (c == '"') return readString();
            if (c == 't') { expectLiteral("true"); return Boolean.TRUE; }
            if (c == 'f') { expectLiteral("false"); return Boolean.FALSE; }
            if (c == 'n') { expectLiteral("null"); return null; }
            return readNumber();
        }

        private void expectLiteral(String literal) {
            if (!s.startsWith(literal, p)) {
                throw new IllegalArgumentException("Invalid JSON literal");
            }
            p += literal.length();
        }

        private Map<String, Object> readObject(int depth) {
            Map<String, Object> map = new LinkedHashMap<>();
            p++; // {
            ws();
            if (p < s.length() && s.charAt(p) == '}') { p++; return map; }
            while (p < s.length()) {
                ws();
                if (p >= s.length() || s.charAt(p) != '"') throw new IllegalArgumentException("Expected object key string");
                String key = readString();
                ws();
                if (p >= s.length() || s.charAt(p++) != ':') throw new IllegalArgumentException("Expected ':'");
                map.put(key, readValue(depth));
                ws();
                if (p < s.length() && s.charAt(p) == ',') { p++; continue; }
                if (p < s.length() && s.charAt(p) == '}') { p++; return map; }
                throw new IllegalArgumentException("Expected ',' or '}'");
            }
            throw new IllegalArgumentException("Unterminated JSON object");
        }

        private List<Object> readArray(int depth) {
            List<Object> list = new ArrayList<>();
            p++; // [
            ws();
            if (p < s.length() && s.charAt(p) == ']') { p++; return list; }
            while (p < s.length()) {
                list.add(readValue(depth));
                ws();
                if (p < s.length() && s.charAt(p) == ',') { p++; continue; }
                if (p < s.length() && s.charAt(p) == ']') { p++; return list; }
                throw new IllegalArgumentException("Expected ',' or ']'");
            }
            throw new IllegalArgumentException("Unterminated JSON array");
        }

        private String readString() {
            if (p >= s.length() || s.charAt(p) != '"') throw new IllegalArgumentException("Expected '\"'");
            p++;
            StringBuilder sb = new StringBuilder();
            while (p < s.length()) {
                char c = s.charAt(p++);
                if (c == '"') return sb.toString();
                if (c < 0x20) throw new IllegalArgumentException("Unescaped control character in JSON string");
                if (c == '\\') {
                    if (p >= s.length()) throw new IllegalArgumentException("Unterminated escape");
                    char e = s.charAt(p++);
                    switch (e) {
                        case '"', '\\', '/' -> sb.append(e);
                        case 'b' -> sb.append('\b');
                        case 'f' -> sb.append('\f');
                        case 'n' -> sb.append('\n');
                        case 'r' -> sb.append('\r');
                        case 't' -> sb.append('\t');
                        case 'u' -> {
                            if (p + 4 > s.length()) throw new IllegalArgumentException("Incomplete unicode escape");
                            String hex = s.substring(p, p + 4);
                            if (!isHex(hex)) throw new IllegalArgumentException("Invalid unicode escape");
                            sb.append((char) Integer.parseInt(hex, 16));
                            p += 4;
                        }
                        default -> throw new IllegalArgumentException("Invalid escape '\\" + e + "'");
                    }
                } else {
                    sb.append(c);
                }
            }
            throw new IllegalArgumentException("Unterminated string");
        }

        private Number readNumber() {
            int start = p;
            if (p < s.length() && s.charAt(p) == '-') p++;
            int digitsStart = p;
            while (p < s.length() && s.charAt(p) >= '0' && s.charAt(p) <= '9') p++;
            if (p == digitsStart) throw new IllegalArgumentException("Invalid JSON number");
            boolean isFloat = false;
            if (p < s.length() && s.charAt(p) == '.') {
                isFloat = true;
                p++;
                int fracStart = p;
                while (p < s.length() && s.charAt(p) >= '0' && s.charAt(p) <= '9') p++;
                if (p == fracStart) throw new IllegalArgumentException("Invalid JSON fraction");
            }
            if (p < s.length() && (s.charAt(p) == 'e' || s.charAt(p) == 'E')) {
                isFloat = true;
                p++;
                if (p < s.length() && (s.charAt(p) == '+' || s.charAt(p) == '-')) p++;
                int expStart = p;
                while (p < s.length() && s.charAt(p) >= '0' && s.charAt(p) <= '9') p++;
                if (p == expStart) throw new IllegalArgumentException("Invalid JSON exponent");
            }
            String raw = s.substring(start, p);
            return isFloat ? Double.parseDouble(raw) : Long.parseLong(raw);
        }

        static String stringify(Object value) {
            StringBuilder sb = new StringBuilder();
            write(sb, value);
            return sb.toString();
        }

        private static void write(StringBuilder sb, Object value) {
            if (value == null) { sb.append("null"); return; }
            if (value instanceof Boolean b) { sb.append(b ? "true" : "false"); return; }
            if (value instanceof Number n) { sb.append(n); return; }
            if (value instanceof String str) {
                sb.append('"');
                for (int i = 0; i < str.length(); i++) {
                    char c = str.charAt(i);
                    switch (c) {
                        case '"' -> sb.append("\\\"");
                        case '\\' -> sb.append("\\\\");
                        case '\n' -> sb.append("\\n");
                        case '\r' -> sb.append("\\r");
                        case '\t' -> sb.append("\\t");
                        default -> {
                            if (c < 0x20) sb.append(String.format("\\u%04x", (int) c));
                            else sb.append(c);
                        }
                    }
                }
                sb.append('"');
                return;
            }
            if (value instanceof Map<?, ?> map) {
                sb.append('{');
                boolean first = true;
                for (var entry : map.entrySet()) {
                    if (!first) sb.append(',');
                    first = false;
                    write(sb, String.valueOf(entry.getKey()));
                    sb.append(':');
                    write(sb, entry.getValue());
                }
                sb.append('}');
                return;
            }
            if (value instanceof Iterable<?> list) {
                sb.append('[');
                boolean first = true;
                for (Object item : list) {
                    if (!first) sb.append(',');
                    first = false;
                    write(sb, item);
                }
                sb.append(']');
                return;
            }
            write(sb, value.toString());
        }
    }
}
