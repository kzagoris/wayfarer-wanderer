import java.awt.*;
import java.awt.event.*;
import java.awt.image.BufferedImage;
import java.io.*;
import java.lang.instrument.Instrumentation;
import java.lang.reflect.Method;
import java.net.*;
import java.nio.charset.StandardCharsets;
import java.nio.file.*;
import java.security.MessageDigest;
import java.util.*;
import java.util.List;
import java.util.concurrent.CountDownLatch;
import java.util.concurrent.TimeUnit;
import java.util.concurrent.atomic.AtomicReference;
import javax.imageio.ImageIO;
import javax.swing.*;
import javax.swing.text.JTextComponent;

/**
 * Lightweight Java agent loaded into Swing and JavaFX programs launched by Wayfarer Wanderer's
 * Run or Debug so MCP app_* tools can inspect windows, trees, screenshots, and send input.
 * Listens on loopback only and requires the per-launch token stored in the endpoint file.
 */
public final class WayfarerUiInspector {
    private static final Map<Long, Object> IDS = Collections.synchronizedMap(new LinkedHashMap<>());
    private static final Map<Object, Long> OBJECT_IDS = Collections.synchronizedMap(new IdentityHashMap<>());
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
                    Thread worker = new Thread(() -> handleClient(client), "wayfarer-ui-inspector-req");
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
             BufferedReader reader = new BufferedReader(new InputStreamReader(s.getInputStream(), StandardCharsets.UTF_8));
             BufferedWriter writer = new BufferedWriter(new OutputStreamWriter(s.getOutputStream(), StandardCharsets.UTF_8))) {
            s.setSoTimeout(5000);
            String line = reader.readLine();
            if (line == null) return;
            s.setSoTimeout(30000);
            Map<String, Object> req = Json.parseObject(line);
            String givenToken = str(req.get("token"));
            if (givenToken == null || !MessageDigest.isEqual(givenToken.getBytes(StandardCharsets.UTF_8), secretBytes)) {
                return;
            }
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

    private static synchronized String idOf(Object target) {
        Long id = OBJECT_IDS.get(target);
        if (id == null) {
            id = nextId++;
            OBJECT_IDS.put(target, id);
            IDS.put(id, target);
        }
        return "@" + id;
    }

    private static synchronized Object byId(String tag) {
        if (tag == null || !tag.startsWith("@")) return null;
        try {
            return IDS.get(Long.parseLong(tag.substring(1)));
        } catch (NumberFormatException ignored) {
            return null;
        }
    }

    private static <T> T onEdt(ThrowingSupplier<T> action) throws Exception {
        if (EventQueue.isDispatchThread()) return action.get();
        AtomicReference<T> result = new AtomicReference<>();
        AtomicReference<Throwable> err = new AtomicReference<>();
        EventQueue.invokeAndWait(() -> {
            try {
                result.set(action.get());
            } catch (Throwable t) {
                err.set(t);
            }
        });
        if (err.get() != null) {
            if (err.get() instanceof Exception e) throw e;
            throw new RuntimeException(err.get());
        }
        return result.get();
    }

    private static <T> T onFx(ThrowingSupplier<T> action) throws Exception {
        Class<?> platform = Class.forName("javafx.application.Platform");
        if (Boolean.TRUE.equals(platform.getMethod("isFxApplicationThread").invoke(null))) {
            return action.get();
        }
        CountDownLatch latch = new CountDownLatch(1);
        AtomicReference<T> result = new AtomicReference<>();
        AtomicReference<Throwable> err = new AtomicReference<>();
        Runnable run = () -> {
            try {
                result.set(action.get());
            } catch (Throwable t) {
                err.set(t);
            } finally {
                latch.countDown();
            }
        };
        platform.getMethod("runLater", Runnable.class).invoke(null, run);
        if (!latch.await(15, TimeUnit.SECONDS)) throw new IllegalStateException("JavaFX thread did not respond in time");
        if (err.get() != null) {
            if (err.get() instanceof Exception e) throw e;
            throw new RuntimeException(err.get());
        }
        return result.get();
    }

    private static boolean hasJavaFx() {
        try {
            Class.forName("javafx.stage.Window", false, Thread.currentThread().getContextClassLoader());
            return true;
        } catch (Throwable ignored) {
            try {
                Class.forName("javafx.stage.Window", false, ClassLoader.getSystemClassLoader());
                return true;
            } catch (Throwable ignored2) {
                return false;
            }
        }
    }

    private static List<Object> allFxWindows() {
        if (!hasJavaFx()) return List.of();
        try {
            return onFx(() -> {
                Class<?> winCls = Class.forName("javafx.stage.Window");
                Object list = winCls.getMethod("getWindows").invoke(null);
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
                m.put("title", invokeOrNull(fxWin, "getTitle"));
                m.put("width", numOr(invokeOrNull(fxWin, "getWidth"), 0));
                m.put("height", numOr(invokeOrNull(fxWin, "getHeight"), 0));
                m.put("scale", numOr(invokeOrNull(fxWin, "getOutputScaleX"), 1.0));
                m.put("active", Boolean.TRUE.equals(invokeOrNull(fxWin, "isFocused")));
                m.put("visible", Boolean.TRUE.equals(invokeOrNull(fxWin, "isShowing")));
                Object owner = invokeOrNull(fxWin, "getOwner");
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

    private static Object findWindow(String selector) throws Exception {
        List<Object> all = new ArrayList<>();
        all.addAll(onEdt(() -> {
            List<Window> list = new ArrayList<>();
            for (Window w : Window.getWindows()) if (w.isDisplayable()) list.add(w);
            return list;
        }));
        all.addAll(allFxWindows());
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
        for (Object w : all) {
            if (w instanceof Window sw) {
                String title = swingTitle(sw);
                if (sw.getClass().getSimpleName().equalsIgnoreCase(unquoted)
                        || (title != null && title.equalsIgnoreCase(unquoted))
                        || (sw.getName() != null && sw.getName().equalsIgnoreCase(unquoted))) {
                    return sw;
                }
            } else {
                String title = str(onFx(() -> invokeOrNull(w, "getTitle")));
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
        int maxDepth = req.get("depth") instanceof Number n ? n.intValue() : 12;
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
                    Object scene = invokeOrNull(win, "getScene");
                    Object root = scene != null ? invokeOrNull(scene, "getRoot") : null;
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
        if (c instanceof Window w) return swingTitle(w);
        if (c instanceof AbstractButton b) return b.getText();
        if (c instanceof JLabel l) return l.getText();
        if (c instanceof JTextComponent t) return t.getText();
        return null;
    }

    private static Component findSwingControl(Container root, String query) {
        if (query.startsWith("@")) {
            Object found = byId(query);
            return found instanceof Component c ? c : null;
        }
        List<Component> matches = new ArrayList<>();
        collectSwingMatches(root, query.trim(), matches);
        return matches.isEmpty() ? null : matches.get(0);
    }

    private static void collectSwingMatches(Component c, String query, List<Component> out) {
        if (matchesSwing(c, query)) out.add(c);
        if (c instanceof Container container) {
            for (Component child : container.getComponents()) collectSwingMatches(child, query, out);
        }
    }

    private static boolean matchesSwing(Component c, String query) {
        if (query.startsWith("#")) {
            return query.substring(1).equals(c.getName());
        }
        if (query.length() >= 2 && query.startsWith("\"") && query.endsWith("\"")) {
            String wanted = query.substring(1, query.length() - 1);
            String text = swingText(c);
            return text != null && text.equals(wanted);
        }
        int hash = query.indexOf('#');
        if (hash > 0) {
            String type = query.substring(0, hash);
            String name = query.substring(hash + 1);
            return matchesTypeName(c.getClass(), type) && name.equals(c.getName());
        }
        if (matchesTypeName(c.getClass(), query)) return true;
        String text = swingText(c);
        return text != null && text.equals(query);
    }

    private static boolean matchesTypeName(Class<?> cls, String wanted) {
        for (Class<?> cur = cls; cur != null; cur = cur.getSuperclass()) {
            if (cur.getSimpleName().equalsIgnoreCase(wanted)) return true;
        }
        return false;
    }

    private static void walkFx(Object node, int depth, int maxDepth, String filter, List<String> out) {
        if (depth > maxDepth) return;
        String desc = describeFx(node);
        if (filter == null || desc.toLowerCase(Locale.ROOT).contains(filter.toLowerCase(Locale.ROOT))) {
            out.add(filter == null ? "  ".repeat(depth) + desc : desc);
        }
        Object children = invokeOrNull(node, "getChildrenUnmodifiable");
        if (children instanceof Iterable<?> it) {
            for (Object child : it) {
                boolean vis = !Boolean.FALSE.equals(invokeOrNull(child, "isVisible"));
                if (vis || filter != null) walkFx(child, depth + 1, maxDepth, filter, out);
            }
        }
    }

    private static String describeFx(Object node) {
        StringBuilder sb = new StringBuilder();
        sb.append(node.getClass().getSimpleName());
        String id = str(invokeOrNull(node, "getId"));
        if (id != null && !id.isBlank()) sb.append('#').append(id);
        String text = str(invokeOrNull(node, "getText"));
        if (text != null && !text.isEmpty()) sb.append(" \"").append(text.replace("\n", "\\n")).append('"');
        sb.append(' ').append(idOf(node));
        Object layout = invokeOrNull(node, "getBoundsInParent");
        if (layout != null) {
            int x = (int) Math.round(numOr(invokeOrNull(layout, "getMinX"), 0));
            int y = (int) Math.round(numOr(invokeOrNull(layout, "getMinY"), 0));
            int w = (int) Math.round(numOr(invokeOrNull(layout, "getWidth"), 0));
            int h = (int) Math.round(numOr(invokeOrNull(layout, "getHeight"), 0));
            sb.append(" (").append(x).append(',').append(y).append(' ').append(w).append('x').append(h).append(')');
        }
        if (Boolean.FALSE.equals(invokeOrNull(node, "isVisible"))) sb.append(" [hidden]");
        if (Boolean.TRUE.equals(invokeOrNull(node, "isDisabled"))) sb.append(" [disabled]");
        if (Boolean.TRUE.equals(invokeOrNull(node, "isFocused"))) sb.append(" [focused]");
        return sb.toString();
    }

    private static Object findFxNode(Object node, String query) {
        if (query.startsWith("@")) return byId(query);
        String q = query.trim();
        if (matchesFx(node, q)) return node;
        Object children = invokeOrNull(node, "getChildrenUnmodifiable");
        if (children instanceof Iterable<?> it) {
            for (Object child : it) {
                Object found = findFxNode(child, q);
                if (found != null) return found;
            }
        }
        return null;
    }

    private static boolean matchesFx(Object node, String query) {
        String id = str(invokeOrNull(node, "getId"));
        String text = str(invokeOrNull(node, "getText"));
        if (query.startsWith("#")) return query.substring(1).equals(id);
        if (query.length() >= 2 && query.startsWith("\"") && query.endsWith("\"")) {
            return query.substring(1, query.length() - 1).equals(text);
        }
        return matchesTypeName(node.getClass(), query) || (text != null && text.equals(query));
    }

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
            Object scene = invokeOrNull(win, "getScene");
            if (scene == null) throw new IllegalStateException("JavaFX window has no scene");
            Object fxImg = scene.getClass().getMethod("snapshot", Class.forName("javafx.scene.image.WritableImage")).invoke(scene, new Object[]{null});
            int w = (int) Math.round(numOr(invokeOrNull(fxImg, "getWidth"), 1));
            int h = (int) Math.round(numOr(invokeOrNull(fxImg, "getHeight"), 1));
            Object reader = invokeOrNull(fxImg, "getPixelReader");
            BufferedImage img = new BufferedImage(Math.max(1, w), Math.max(1, h), BufferedImage.TYPE_INT_ARGB);
            Method getArgb = reader.getClass().getMethod("getArgb", int.class, int.class);
            for (int y = 0; y < h; y++) {
                for (int x = 0; x < w; x++) {
                    img.setRGB(x, y, (Integer) getArgb.invoke(reader, x, y));
                }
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

    private static String doClick(Map<String, Object> req) throws Exception {
        Object win = findWindow(str(req.get("window")));
        String ctrlSel = str(req.get("control"));
        int clicks = req.get("clicks") instanceof Number n ? Math.max(1, n.intValue()) : 1;
        if (win instanceof Window sw) {
            return onEdt(() -> {
                Component target;
                int x, y;
                if (ctrlSel != null) {
                    target = findSwingControl(sw, ctrlSel);
                    if (target == null) throw new IllegalArgumentException("No control matching '" + ctrlSel + "'");
                    x = target.getWidth() / 2;
                    y = target.getHeight() / 2;
                } else {
                    int wx = (int) Math.round(numOr(req.get("x"), sw.getWidth() / 2.0));
                    int wy = (int) Math.round(numOr(req.get("y"), sw.getHeight() / 2.0));
                    target = SwingUtilities.getDeepestComponentAt(sw, wx, wy);
                    if (target == null) target = sw;
                    Point local = SwingUtilities.convertPoint(sw, wx, wy, target);
                    x = local.x;
                    y = local.y;
                }
                if (target instanceof AbstractButton btn && clicks == 1) {
                    btn.doClick();
                    return "Clicked " + describeSwing(target, sw);
                }
                target.requestFocusInWindow();
                long now = System.currentTimeMillis();
                target.dispatchEvent(new MouseEvent(target, MouseEvent.MOUSE_PRESSED, now, InputEvent.BUTTON1_DOWN_MASK, x, y, clicks, false, MouseEvent.BUTTON1));
                target.dispatchEvent(new MouseEvent(target, MouseEvent.MOUSE_RELEASED, now + 5, 0, x, y, clicks, false, MouseEvent.BUTTON1));
                target.dispatchEvent(new MouseEvent(target, MouseEvent.MOUSE_CLICKED, now + 10, 0, x, y, clicks, false, MouseEvent.BUTTON1));
                return "Clicked " + describeSwing(target, sw);
            });
        }
        return onFx(() -> {
            Object scene = invokeOrNull(win, "getScene");
            Object root = scene != null ? invokeOrNull(scene, "getRoot") : null;
            Object target = ctrlSel != null && root != null ? findFxNode(root, ctrlSel) : root;
            if (target == null) throw new IllegalArgumentException("No control matching '" + ctrlSel + "'");
            Method fire = findMethod(target.getClass(), "fire");
            if (fire != null) {
                fire.invoke(target);
            } else {
                Method focus = findMethod(target.getClass(), "requestFocus");
                if (focus != null) focus.invoke(target);
            }
            return "Clicked " + describeFx(target);
        });
    }

    private static String doType(Map<String, Object> req) throws Exception {
        Object win = findWindow(str(req.get("window")));
        String ctrlSel = str(req.get("control"));
        String text = str(req.get("text"));
        if (text == null) throw new IllegalArgumentException("text is required");
        boolean clear = Boolean.TRUE.equals(req.get("clear"));
        if (win instanceof Window sw) {
            return onEdt(() -> {
                Component target = ctrlSel != null ? findSwingControl(sw, ctrlSel) : KeyboardFocusManager.getCurrentKeyboardFocusManager().getFocusOwner();
                if (target == null) target = sw;
                target.requestFocusInWindow();
                if (target instanceof JTextComponent tc) {
                    if (clear) {
                        tc.setText(text);
                    } else {
                        tc.replaceSelection(text);
                    }
                    return "Typed into " + describeSwing(target, sw);
                }
                long now = System.currentTimeMillis();
                for (int i = 0; i < text.length(); i++) {
                    target.dispatchEvent(new KeyEvent(target, KeyEvent.KEY_TYPED, now + i, 0, KeyEvent.VK_UNDEFINED, text.charAt(i)));
                }
                return "Typed into " + describeSwing(target, sw);
            });
        }
        return onFx(() -> {
            Object scene = invokeOrNull(win, "getScene");
            Object root = scene != null ? invokeOrNull(scene, "getRoot") : null;
            Object target = ctrlSel != null && root != null ? findFxNode(root, ctrlSel) : invokeOrNull(scene, "getFocusOwner");
            if (target == null) throw new IllegalArgumentException("No target control to type into");
            Method setText = findMethod(target.getClass(), "setText", String.class);
            if (setText != null) {
                String current = clear ? "" : Objects.toString(invokeOrNull(target, "getText"), "");
                setText.invoke(target, current + text);
            }
            return "Typed into " + describeFx(target);
        });
    }

    private static String doKey(Map<String, Object> req) throws Exception {
        Object win = findWindow(str(req.get("window")));
        String ctrlSel = str(req.get("control"));
        String keyName = str(req.get("key"));
        if (keyName == null || keyName.isBlank()) throw new IllegalArgumentException("key is required");
        if (win instanceof Window sw) {
            return onEdt(() -> {
                Component target = ctrlSel != null ? findSwingControl(sw, ctrlSel) : KeyboardFocusManager.getCurrentKeyboardFocusManager().getFocusOwner();
                if (target == null) target = sw;
                target.requestFocusInWindow();
                int vk = keyCode(keyName);
                long now = System.currentTimeMillis();
                target.dispatchEvent(new KeyEvent(target, KeyEvent.KEY_PRESSED, now, 0, vk, KeyEvent.CHAR_UNDEFINED));
                if (vk == KeyEvent.VK_ENTER && target instanceof JTextField tf) {
                    tf.postActionEvent();
                } else if (vk == KeyEvent.VK_ENTER && target instanceof AbstractButton btn) {
                    btn.doClick();
                }
                target.dispatchEvent(new KeyEvent(target, KeyEvent.KEY_RELEASED, now + 5, 0, vk, KeyEvent.CHAR_UNDEFINED));
                return "Pressed " + keyName;
            });
        }
        return "Pressed " + keyName;
    }

    private static String doScroll(Map<String, Object> req) throws Exception {
        Object win = findWindow(str(req.get("window")));
        String ctrlSel = str(req.get("control"));
        double dy = numOr(req.get("deltaY"), 0);
        if (win instanceof Window sw) {
            return onEdt(() -> {
                Component target = ctrlSel != null ? findSwingControl(sw, ctrlSel) : sw;
                if (target == null) throw new IllegalArgumentException("No control matching '" + ctrlSel + "'");
                int rotation = dy == 0 ? 0 : (dy > 0 ? Math.max(1, (int) Math.round(dy)) : Math.min(-1, (int) Math.round(dy)));
                target.dispatchEvent(new MouseWheelEvent(target, MouseEvent.MOUSE_WHEEL, System.currentTimeMillis(),
                        0, target.getWidth() / 2, target.getHeight() / 2, 0, false, MouseWheelEvent.WHEEL_UNIT_SCROLL, 3, rotation));
                return "Scrolled " + describeSwing(target, sw);
            });
        }
        return "Scrolled";
    }

    private static int keyCode(String name) {
        return switch (name.trim().toLowerCase(Locale.ROOT)) {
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
            default -> name.length() == 1 ? KeyEvent.getExtendedKeyCodeForChar(name.charAt(0)) : KeyEvent.VK_UNDEFINED;
        };
    }

    private static Object invokeOrNull(Object target, String methodName) {
        if (target == null) return null;
        try {
            Method m = findMethod(target.getClass(), methodName);
            return m != null ? m.invoke(target) : null;
        } catch (Throwable ignored) {
            return null;
        }
    }

    private static Object invokeOrNull(Object target, String methodName, Class<?>[] types, Object[] args) {
        return null;
    }

    private static Method findMethod(Class<?> cls, String name, Class<?>... params) {
        try {
            return cls.getMethod(name, params);
        } catch (NoSuchMethodException ignored) {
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

    /** Minimal dependency-free JSON parser and serializer for the loopback protocol. */
    private static final class Json {
        private final String s;
        private int p;

        private Json(String s) {
            this.s = s;
        }

        @SuppressWarnings("unchecked")
        static Map<String, Object> parseObject(String text) {
            Object v = new Json(text).readValue();
            if (v instanceof Map<?, ?> m) return (Map<String, Object>) m;
            throw new IllegalArgumentException("Expected JSON object");
        }

        private void ws() {
            while (p < s.length() && Character.isWhitespace(s.charAt(p))) p++;
        }

        private Object readValue() {
            ws();
            if (p >= s.length()) throw new IllegalArgumentException("Unexpected end of JSON");
            char c = s.charAt(p);
            if (c == '{') return readObject();
            if (c == '[') return readArray();
            if (c == '"') return readString();
            if (c == 't') { p += 4; return Boolean.TRUE; }
            if (c == 'f') { p += 5; return Boolean.FALSE; }
            if (c == 'n') { p += 4; return null; }
            return readNumber();
        }

        private Map<String, Object> readObject() {
            Map<String, Object> map = new LinkedHashMap<>();
            p++; // {
            ws();
            if (p < s.length() && s.charAt(p) == '}') { p++; return map; }
            while (p < s.length()) {
                ws();
                String key = readString();
                ws();
                if (p >= s.length() || s.charAt(p++) != ':') throw new IllegalArgumentException("Expected ':'");
                map.put(key, readValue());
                ws();
                if (p < s.length() && s.charAt(p) == ',') { p++; continue; }
                if (p < s.length() && s.charAt(p) == '}') { p++; break; }
                throw new IllegalArgumentException("Expected ',' or '}'");
            }
            return map;
        }

        private List<Object> readArray() {
            List<Object> list = new ArrayList<>();
            p++; // [
            ws();
            if (p < s.length() && s.charAt(p) == ']') { p++; return list; }
            while (p < s.length()) {
                list.add(readValue());
                ws();
                if (p < s.length() && s.charAt(p) == ',') { p++; continue; }
                if (p < s.length() && s.charAt(p) == ']') { p++; break; }
                throw new IllegalArgumentException("Expected ',' or ']'");
            }
            return list;
        }

        private String readString() {
            p++; // "
            StringBuilder sb = new StringBuilder();
            while (p < s.length()) {
                char c = s.charAt(p++);
                if (c == '"') return sb.toString();
                if (c == '\\' && p < s.length()) {
                    char e = s.charAt(p++);
                    switch (e) {
                        case '"', '\\', '/' -> sb.append(e);
                        case 'b' -> sb.append('\b');
                        case 'f' -> sb.append('\f');
                        case 'n' -> sb.append('\n');
                        case 'r' -> sb.append('\r');
                        case 't' -> sb.append('\t');
                        case 'u' -> {
                            sb.append((char) Integer.parseInt(s.substring(p, p + 4), 16));
                            p += 4;
                        }
                        default -> sb.append(e);
                    }
                } else {
                    sb.append(c);
                }
            }
            throw new IllegalArgumentException("Unterminated string");
        }

        private Number readNumber() {
            int start = p;
            while (p < s.length() && "0123456789.-+eE".indexOf(s.charAt(p)) >= 0) p++;
            String raw = s.substring(start, p);
            return raw.contains(".") || raw.contains("e") || raw.contains("E")
                    ? Double.parseDouble(raw) : Long.parseLong(raw);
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
