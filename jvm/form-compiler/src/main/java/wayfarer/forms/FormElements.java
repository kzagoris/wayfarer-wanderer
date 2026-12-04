package wayfarer.forms;

import java.util.ArrayList;
import java.util.Collections;
import java.util.HashMap;
import java.util.List;
import java.util.Map;

/**
 * The start tags of a .form file's elements, in document order, each with the 1-based line and column of its {@code <}
 * and its {@code id} attribute. The forms compiler names a component by its id ({@code FormErrorInfo.getComponentId()}),
 * so this is how its errors find their line, and how the previewer finds the element a component was drawn from. It
 * reads the text as written, without an XML parser, so it never fails: a file that is not well-formed yields the start
 * tags before the fault.
 */
public final class FormElements {
    /** One start tag: its qualified name, its {@code id} (null without one), where its {@code <} is, and its depth. */
    public static final class Element {
        public final String name;
        public final String id;
        public final int line;
        public final int column;
        public final int depth;

        Element(String name, String id, int line, int column, int depth) {
            this.name = name;
            this.id = id;
            this.line = line;
            this.column = column;
            this.depth = depth;
        }

        @Override
        public String toString() {
            return name + (id == null ? "" : "#" + id) + "@" + line + ":" + column;
        }
    }

    private final List<Element> elements;
    private final Map<String, Element> byId;

    private FormElements(List<Element> elements) {
        this.elements = Collections.unmodifiableList(elements);
        Map<String, Element> ids = new HashMap<>();
        for (Element element : elements) {
            if (element.id != null && !ids.containsKey(element.id)) {
                ids.put(element.id, element);
            }
        }
        this.byId = ids;
    }

    /** Every start tag, in document order. */
    public List<Element> elements() {
        return elements;
    }

    /** The first element with this id, or null. */
    public Element byId(String id) {
        return id == null ? null : byId.get(id);
    }

    /** The document's root element ({@code <form>}), or null for a file without one. */
    public Element root() {
        return elements.isEmpty() ? null : elements.get(0);
    }

    /** The line an id's element starts on, else the root's, else 1. */
    public int lineOf(String id) {
        Element element = byId(id);
        if (element == null) {
            element = root();
        }
        return element == null ? 1 : element.line;
    }

    public static FormElements scan(String text) {
        Lines lines = new Lines(text);
        List<Element> found = new ArrayList<>();
        int depth = 0;
        int length = text.length();
        int at = 0;
        while (at < length) {
            int open = text.indexOf('<', at);
            if (open < 0) {
                break;
            }
            if (text.startsWith("<!--", open)) {
                at = skipPast(text, open + 4, "-->");
            } else if (text.startsWith("<![CDATA[", open)) {
                at = skipPast(text, open + 9, "]]>");
            } else if (text.startsWith("<?", open)) {
                at = skipPast(text, open + 2, "?>");
            } else if (text.startsWith("<!", open)) {
                at = skipPast(text, open + 2, ">");
            } else if (text.startsWith("</", open)) {
                at = skipPast(text, open + 2, ">");
                depth = Math.max(0, depth - 1);
            } else {
                int nameEnd = open + 1;
                while (nameEnd < length && !Character.isWhitespace(text.charAt(nameEnd)) && text.charAt(nameEnd) != '/' && text.charAt(nameEnd) != '>') {
                    nameEnd++;
                }
                String name = text.substring(open + 1, nameEnd);
                Tag tag = attributes(text, nameEnd);
                if (name.isEmpty() || tag == null) {
                    break;
                }
                found.add(new Element(name, tag.id, lines.line(open), lines.column(open), depth));
                if (!tag.empty) {
                    depth++;
                }
                at = tag.end;
            }
            if (at < 0) {
                break;
            }
        }
        return new FormElements(found);
    }

    private static final class Tag {
        final String id;
        final boolean empty;
        final int end;

        Tag(String id, boolean empty, int end) {
            this.id = id;
            this.empty = empty;
            this.end = end;
        }
    }

    /** The attributes of a start tag from just after its name: its id, whether it is empty ({@code />}), and where it
     *  ends; null for a tag that never ends. */
    private static Tag attributes(String text, int at) {
        String id = null;
        int length = text.length();
        while (at < length) {
            char c = text.charAt(at);
            if (c == '>') {
                return new Tag(id, false, at + 1);
            }
            if (c == '/' && at + 1 < length && text.charAt(at + 1) == '>') {
                return new Tag(id, true, at + 2);
            }
            if (Character.isWhitespace(c) || c == '/') {
                at++;
                continue;
            }
            int nameStart = at;
            while (at < length && !Character.isWhitespace(text.charAt(at)) && "=/>".indexOf(text.charAt(at)) < 0) {
                at++;
            }
            String attribute = text.substring(nameStart, at);
            while (at < length && Character.isWhitespace(text.charAt(at))) {
                at++;
            }
            if (at >= length || text.charAt(at) != '=') {
                continue;
            }
            at++;
            while (at < length && Character.isWhitespace(text.charAt(at))) {
                at++;
            }
            if (at >= length) {
                return null;
            }
            char quote = text.charAt(at);
            if (quote != '"' && quote != '\'') {
                continue;
            }
            int close = text.indexOf(quote, at + 1);
            if (close < 0) {
                return null;
            }
            if (attribute.equals("id")) {
                id = unescape(text.substring(at + 1, close));
            }
            at = close + 1;
        }
        return null;
    }

    /** Decodes XML character references and predefined entities in an attribute value so {@code id} lookups match what
     *  the XML parser gives the form compiler. */
    static String unescape(String value) {
        if (value.indexOf('&') < 0) {
            return value;
        }
        StringBuilder out = new StringBuilder(value.length());
        int length = value.length();
        for (int i = 0; i < length; ) {
            char c = value.charAt(i);
            if (c == '&') {
                int semi = value.indexOf(';', i + 1);
                if (semi > i + 1) {
                    String ref = value.substring(i + 1, semi);
                    int codePoint = decodeReference(ref);
                    if (codePoint >= 0) {
                        out.appendCodePoint(codePoint);
                        i = semi + 1;
                        continue;
                    }
                }
            }
            out.append(c);
            i++;
        }
        return out.toString();
    }

    private static int decodeReference(String ref) {
        if (ref.equals("amp")) {
            return '&';
        }
        if (ref.equals("lt")) {
            return '<';
        }
        if (ref.equals("gt")) {
            return '>';
        }
        if (ref.equals("quot")) {
            return '"';
        }
        if (ref.equals("apos")) {
            return '\'';
        }
        if (ref.startsWith("#")) {
            try {
                int code = ref.length() > 1 && (ref.charAt(1) == 'x' || ref.charAt(1) == 'X')
                    ? Integer.parseInt(ref.substring(2), 16)
                    : Integer.parseInt(ref.substring(1), 10);
                if (Character.isValidCodePoint(code)) {
                    return code;
                }
            } catch (NumberFormatException ignored) {
                return -1;
            }
        }
        return -1;
    }

    private static int skipPast(String text, int from, String end) {
        int found = text.indexOf(end, from);
        return found < 0 ? -1 : found + end.length();
    }

    /** Line and column of an offset, counting a line break as {@code \n}, {@code \r\n} or a lone {@code \r}. */
    private static final class Lines {
        private final int[] starts;

        Lines(String text) {
            List<Integer> found = new ArrayList<>();
            found.add(0);
            for (int i = 0; i < text.length(); i++) {
                char c = text.charAt(i);
                if (c == '\n' || (c == '\r' && (i + 1 >= text.length() || text.charAt(i + 1) != '\n'))) {
                    found.add(i + 1);
                }
            }
            starts = new int[found.size()];
            for (int i = 0; i < starts.length; i++) {
                starts[i] = found.get(i);
            }
        }

        int line(int offset) {
            int low = 0;
            int high = starts.length - 1;
            while (low < high) {
                int middle = (low + high + 1) >>> 1;
                if (starts[middle] <= offset) {
                    low = middle;
                } else {
                    high = middle - 1;
                }
            }
            return low + 1;
        }

        int column(int offset) {
            return offset - starts[line(offset) - 1] + 1;
        }
    }
}
