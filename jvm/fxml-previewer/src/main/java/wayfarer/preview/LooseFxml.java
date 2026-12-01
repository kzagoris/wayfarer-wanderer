package wayfarer.preview;

import java.util.ArrayDeque;
import java.util.ArrayList;
import java.util.Arrays;
import java.util.Comparator;
import java.util.Deque;
import java.util.List;

/**
 * An FXML file's text made safe to load while it is designed, and where each of its elements starts. The controller
 * ({@code fx:controller}), event handlers ({@code onAction="#convert"}) and scripts ({@code <fx:script>},
 * {@code <?language?>}) are blanked out, so loading never runs the project's controller code or needs a controller
 * to resolve a handler against; an {@code fx:root} becomes the element of its type. When elements are tracked, each
 * instance element without an {@code fx:id} is given one of the previewer's own, so the loader's namespace hands back
 * the object each start tag made. Removed text becomes spaces and every line break stays, so the loader's line numbers
 * are the original's.
 */
final class LooseFxml {
    /** The start of the {@code fx:id}s the previewer gives elements: a Java identifier no file uses. */
    static final String ID_PREFIX = "wayfarer$preview$";

    private static final String FX_NAMESPACE = "http://javafx.com/fxml";

    /**
     * A start tag: its name, where the name is (line and column from 1, as XML readers count), the line its {@code >}
     * is on, and the {@code fx:id} its object is found by in the loader's namespace (null for an element not tracked).
     */
    record Element(String name, int line, int column, int endLine, String id, boolean generatedId) {
    }

    /** An end tag's line and the element it ends. */
    record End(int line, Element element) {
    }

    /** The text to load, its elements in document order, and the line of the first script removed (0 for none). */
    record Result(String text, List<Element> elements, List<End> ends, int scriptLine) {

        /** The elements the loader's namespace has an object for. */
        List<Element> tracked() {
            return elements.stream().filter(element -> element.id() != null).toList();
        }

        /**
         * The element a loader's line is about. The loader counts the line its reader is at: a start tag's {@code >},
         * else an end tag's.
         */
        Element near(int line) {
            Element found = null;
            for (Element element : elements) {
                if (element.endLine() == line) {
                    found = element;
                }
            }
            if (found != null) {
                return found;
            }
            for (End end : ends) {
                if (end.line() == line) {
                    found = end.element();
                }
            }
            if (found != null) {
                return found;
            }
            for (Element element : elements) {
                if (element.line() <= line) {
                    found = element;
                }
            }
            return found;
        }
    }

    private record Attribute(String name, String value, int start, int end) {
    }

    private record Edit(int start, int end, String replacement, int order) {
    }

    private record Open(Element element, String rootType, boolean script, int start) {
    }

    private final String text;
    private final int[] lineStarts;
    private final List<Edit> edits = new ArrayList<>();

    private LooseFxml(String text) {
        this.text = text;
        this.lineStarts = lineStarts(text);
    }

    /** The file's text made safe to load; with {@code track}, its instance elements given ids to be found by. */
    static Result rewrite(String text, boolean track) {
        return new LooseFxml(text).run(track);
    }

    private Result run(boolean track) {
        List<Element> elements = new ArrayList<>();
        List<End> ends = new ArrayList<>();
        Deque<Open> open = new ArrayDeque<>();
        int scriptLine = 0;
        int generated = 0;
        int rootNameEnd = -1;
        boolean declaresFx = false;
        int n = text.length();
        int i = 0;
        while (i < n) {
            int lt = text.indexOf('<', i);
            if (lt < 0) {
                break;
            }
            if (text.startsWith("<!--", lt)) {
                i = after("-->", lt + 4);
            } else if (text.startsWith("<![CDATA[", lt)) {
                i = after("]]>", lt + 9);
            } else if (text.startsWith("<?", lt)) {
                i = after("?>", lt + 2);
                if (text.substring(lt + 2, nameEnd(lt + 2)).equals("language")) {
                    blank(lt, i);
                    scriptLine = scriptLine == 0 ? line(lt) : scriptLine;
                }
            } else if (text.startsWith("<!", lt)) {
                i = declarationEnd(lt + 2);
            } else if (text.startsWith("</", lt)) {
                int nameStart = lt + 2;
                int nameEnd = nameEnd(nameStart);
                int close = after(">", nameEnd);
                Open opened = open.poll();
                if (opened != null) {
                    ends.add(new End(line(lt), opened.element()));
                    if (opened.rootType() != null) {
                        edits.add(new Edit(nameStart, nameEnd, opened.rootType(), edits.size()));
                    }
                    if (opened.script()) {
                        blank(opened.start(), close);
                    }
                }
                i = close;
            } else {
                int nameStart = lt + 1;
                int nameEnd = nameEnd(nameStart);
                String name = text.substring(nameStart, nameEnd);
                List<Attribute> attributes = new ArrayList<>();
                int j = nameEnd;
                boolean selfClosing = false;
                while (true) {
                    j = skipSpace(j);
                    char c = at(j);
                    if (c == '\0') {
                        break;
                    }
                    if (c == '>') {
                        j++;
                        break;
                    }
                    if (c == '/') {
                        selfClosing = true;
                        j = after(">", j);
                        break;
                    }
                    int attributeStart = j;
                    while (at(j) != '\0' && at(j) != '=' && !Character.isWhitespace(at(j))) {
                        j++;
                    }
                    String attributeName = text.substring(attributeStart, j);
                    j = skipSpace(j);
                    if (at(j) == '=') {
                        j = skipSpace(j + 1);
                    }
                    char quote = at(j);
                    if (quote != '"' && quote != '\'') {
                        break;
                    }
                    int valueEnd = text.indexOf(quote, j + 1);
                    if (valueEnd < 0) {
                        j = n;
                        break;
                    }
                    attributes.add(new Attribute(attributeName, text.substring(j + 1, valueEnd), attributeStart, valueEnd + 1));
                    j = valueEnd + 1;
                }
                int close = Math.min(j, n);
                boolean root = open.isEmpty() && elements.isEmpty();
                if (root) {
                    rootNameEnd = nameEnd;
                    declaresFx = attributes.stream().anyMatch(attribute -> attribute.name().equals("xmlns:fx"));
                }

                boolean instance;
                String rootType = null;
                if (name.equals("fx:root")) {
                    Attribute type = find(attributes, "type");
                    if (type != null) {
                        rootType = type.value();
                        edits.add(new Edit(nameStart, nameEnd, rootType, edits.size()));
                        blank(type.start(), type.end());
                    }
                    instance = true;
                } else if (name.startsWith("fx:")) {
                    instance = name.equals("fx:include");
                } else if (name.indexOf(':') >= 0) {
                    instance = false;
                } else {
                    String last = name.substring(name.lastIndexOf('.') + 1);
                    instance = !last.isEmpty() && Character.isUpperCase(last.charAt(0));
                }
                boolean script = name.equals("fx:script");
                if (script) {
                    scriptLine = scriptLine == 0 ? line(lt) : scriptLine;
                    if (selfClosing) {
                        blank(lt, close);
                    }
                }
                if (instance) {
                    for (Attribute attribute : attributes) {
                        if (attribute.name().equals("fx:controller") || handler(attribute.name())) {
                            blank(attribute.start(), attribute.end());
                        }
                    }
                }
                String id = null;
                boolean generatedId = false;
                if (track && instance) {
                    Attribute fxId = find(attributes, "fx:id");
                    if (fxId != null) {
                        id = fxId.value();
                    } else {
                        id = ID_PREFIX + generated++;
                        generatedId = true;
                        edits.add(new Edit(nameEnd, nameEnd, " fx:id=\"" + id + "\"", edits.size()));
                    }
                }
                Element element = new Element(name, line(nameStart), column(nameStart), line(Math.max(close - 1, nameStart)), id, generatedId);
                elements.add(element);
                if (!selfClosing) {
                    open.push(new Open(element, rootType, script, lt));
                }
                i = close;
            }
        }
        if (generated > 0 && !declaresFx && rootNameEnd >= 0) {
            edits.add(new Edit(rootNameEnd, rootNameEnd, " xmlns:fx=\"" + FX_NAMESPACE + "\"", edits.size()));
        }
        return new Result(apply(), List.copyOf(elements), List.copyOf(ends), scriptLine);
    }

    private static boolean handler(String attribute) {
        return attribute.length() > 2 && attribute.startsWith("on") && Character.isUpperCase(attribute.charAt(2));
    }

    private static Attribute find(List<Attribute> attributes, String name) {
        for (Attribute attribute : attributes) {
            if (attribute.name().equals(name)) {
                return attribute;
            }
        }
        return null;
    }

    private String apply() {
        StringBuilder out = new StringBuilder(text);
        List<Edit> sorted = new ArrayList<>(edits);
        sorted.sort(Comparator.comparingInt(Edit::start).thenComparingInt(Edit::order).reversed());
        for (Edit edit : sorted) {
            out.replace(edit.start(), edit.end(), edit.replacement());
        }
        return out.toString();
    }

    /** Text removed: every character but a line break becomes a space. */
    private void blank(int start, int end) {
        char[] spaces = text.substring(start, end).toCharArray();
        for (int k = 0; k < spaces.length; k++) {
            if (spaces[k] != '\r' && spaces[k] != '\n') {
                spaces[k] = ' ';
            }
        }
        edits.add(new Edit(start, end, new String(spaces), edits.size()));
    }

    private char at(int index) {
        return index < text.length() ? text.charAt(index) : '\0';
    }

    private int after(String marker, int from) {
        int found = text.indexOf(marker, from);
        return found < 0 ? text.length() : found + marker.length();
    }

    private int nameEnd(int from) {
        int j = from;
        while (j < text.length()) {
            char c = text.charAt(j);
            if (Character.isWhitespace(c) || c == '/' || c == '>' || c == '?') {
                break;
            }
            j++;
        }
        return j;
    }

    private int skipSpace(int from) {
        int j = from;
        while (j < text.length() && Character.isWhitespace(text.charAt(j))) {
            j++;
        }
        return j;
    }

    /** The end of a {@code <!DOCTYPE ...>}, past an internal subset and quoted literals. */
    private int declarationEnd(int from) {
        int depth = 0;
        char quote = 0;
        for (int j = from; j < text.length(); j++) {
            char c = text.charAt(j);
            if (quote != 0) {
                quote = c == quote ? 0 : quote;
            } else if (c == '"' || c == '\'') {
                quote = c;
            } else if (c == '[') {
                depth++;
            } else if (c == ']') {
                depth--;
            } else if (c == '>' && depth <= 0) {
                return j + 1;
            }
        }
        return text.length();
    }

    /** The line (from 1) an index of the text is on; CR LF, CR and LF each end a line, as XML readers count them. */
    int line(int index) {
        int found = Arrays.binarySearch(lineStarts, index);
        return found >= 0 ? found + 1 : -found - 1;
    }

    /** The column (from 1) of an index of the text, on its line. */
    int column(int index) {
        return index - lineStarts[line(index) - 1] + 1;
    }

    private static int[] lineStarts(String text) {
        List<Integer> starts = new ArrayList<>();
        starts.add(0);
        for (int i = 0; i < text.length(); i++) {
            char c = text.charAt(i);
            if (c == '\n' || (c == '\r' && (i + 1 >= text.length() || text.charAt(i + 1) != '\n'))) {
                starts.add(i + 1);
            }
        }
        return starts.stream().mapToInt(Integer::intValue).toArray();
    }
}
