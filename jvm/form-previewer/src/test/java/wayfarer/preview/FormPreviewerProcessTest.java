package wayfarer.preview;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertFalse;
import static org.junit.jupiter.api.Assertions.assertNotNull;
import static org.junit.jupiter.api.Assertions.assertNull;
import static org.junit.jupiter.api.Assertions.assertTrue;

import java.awt.image.BufferedImage;
import java.io.BufferedReader;
import java.io.ByteArrayInputStream;
import java.io.File;
import java.io.IOException;
import java.io.InputStreamReader;
import java.io.OutputStreamWriter;
import java.io.Writer;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.Path;
import java.util.ArrayList;
import java.util.Base64;
import java.util.List;
import java.util.Map;
import java.util.concurrent.TimeUnit;
import javax.imageio.ImageIO;
import org.junit.jupiter.api.AfterAll;
import org.junit.jupiter.api.BeforeAll;
import org.junit.jupiter.api.Test;
import org.junit.jupiter.api.io.TempDir;

/**
 * The form previewer as the app runs it: its own process, headless with no display, the "module's" classes (this
 * test's {@code fixture} package) on its classpath after its own, the wire on its standard input and output.
 */
class FormPreviewerProcessTest {
    private static final Path FIXTURES = Path.of(System.getProperty("wayfarer.formPreviewFixtures"));
    private static final Path PROTOCOL = Path.of(System.getProperty("wayfarer.formPreviewProtocol"));

    @TempDir
    static Path temp;

    private static Previewer previewer;
    private static Path marker;

    @BeforeAll
    static void start() throws IOException {
        marker = temp.resolve("student-loaded");
        previewer = new Previewer(marker);
    }

    @AfterAll
    static void stop() throws Exception {
        previewer.close();
    }

    /** A reply's members, its PNG decoded. */
    private record Reply(Map<?, ?> members, BufferedImage image) {
        String kind() {
            return (String) members.get("kind");
        }

        List<double[]> boxes() {
            List<double[]> boxes = new ArrayList<>();
            if (members.get("elements") instanceof List<?> elements) {
                for (Object element : elements) {
                    Map<?, ?> box = (Map<?, ?>) element;
                    boxes.add(new double[] {number(box, "line"), number(box, "column"), number(box, "x"), number(box, "y"), number(box, "width"), number(box, "height")});
                }
            }
            return boxes;
        }

        List<String> notes() {
            List<String> notes = new ArrayList<>();
            if (members.get("notes") instanceof List<?> list) {
                for (Object note : list) {
                    Map<?, ?> said = (Map<?, ?>) note;
                    notes.add(said.get("message") + (said.get("line") instanceof Double line ? " @" + line.intValue() : ""));
                }
            }
            return notes;
        }

        /** An element's rows' or columns' cells, each {start, end}; null where the element has none. */
        List<double[]> bands(int element, String name) {
            Map<?, ?> box = (Map<?, ?>) ((List<?>) members.get("elements")).get(element);
            if (!(box.get(name) instanceof List<?> list)) {
                return null;
            }
            List<double[]> bands = new ArrayList<>();
            for (Object band : list) {
                bands.add(new double[] {number((Map<?, ?>) band, "start"), number((Map<?, ?>) band, "end")});
            }
            return bands;
        }

        /** Each band's weight as the reply gives it (null for a band without one), or null for no bands. */
        List<Double> weights(int element, String name) {
            Map<?, ?> box = (Map<?, ?>) ((List<?>) members.get("elements")).get(element);
            if (!(box.get(name) instanceof List<?> list)) {
                return null;
            }
            List<Double> weights = new ArrayList<>();
            for (Object band : list) {
                weights.add((Double) ((Map<?, ?>) band).get("weight"));
            }
            return weights;
        }

        Integer integer(String name) {
            return members.get(name) instanceof Double value ? value.intValue() : null;
        }

        private static double number(Map<?, ?> members, String name) {
            return (Double) members.get(name);
        }
    }

    @Test
    void theL11FormDrawsAtItsDesignSizeWithItsBoxesInPreOrder() throws Exception {
        Reply reply = draw(fixture("Main.form"), FIXTURES.resolve("Main.form"), 1, 0, 0);
        assertEquals("frame", reply.kind(), String.valueOf(reply.members()));
        assertEquals(500, reply.image().getWidth());
        assertEquals(400, reply.image().getHeight());
        List<double[]> boxes = reply.boxes();
        assertEquals(3, boxes.size());
        // <grid> at line 3, the JTextField at 11, the JButton at 19, each at its element's name (after the "<").
        assertBox(boxes.get(0), 3, 4, 0, 0, 500, 400);
        assertEquals(11, (int) boxes.get(1)[0]);
        assertEquals(8, (int) boxes.get(1)[1]);
        assertEquals(19, (int) boxes.get(2)[0]);
        assertEquals(8, (int) boxes.get(2)[1]);
        // The field and the button span the panel, the button below the field.
        assertEquals(500, boxes.get(1)[4]);
        assertEquals(500, boxes.get(2)[4]);
        assertTrue(boxes.get(2)[3] > boxes.get(1)[3] + boxes.get(1)[5]);
        assertNull(reply.members().get("notes"));
        assertFalse(Files.exists(marker));
    }

    @Test
    void aGridLayoutManagerPanelSendsItsRowsAndColumnsCells() throws Exception {
        Reply reply = draw(fixture("Main.form"), FIXTURES.resolve("Main.form"), 1, 0, 0);
        assertEquals("frame", reply.kind(), String.valueOf(reply.members()));
        List<double[]> boxes = reply.boxes();
        List<double[]> rows = reply.bands(0, "rows");
        List<double[]> columns = reply.bands(0, "columns");
        // The panel's two rows and one column, as GridLayoutManager laid them out: the column the panel's width, each
        // row holding its component, the second under the first.
        assertEquals(2, rows.size());
        assertEquals(1, columns.size());
        assertEquals(0, columns.get(0)[0]);
        assertEquals(500, columns.get(0)[1]);
        for (int i = 0; i < 2; i++) {
            double[] box = boxes.get(i + 1);
            assertTrue(rows.get(i)[0] <= box[3] && rows.get(i)[1] >= box[3] + box[5], "row " + i + " holds its component");
        }
        assertTrue(rows.get(1)[0] >= rows.get(0)[1]);
        // A component that is no container has none.
        assertNull(reply.bands(1, "rows"));
        assertNull(reply.bands(1, "columns"));
    }

    @Test
    void aGridBagLayoutPanelSendsItsRowsAndColumnsCells() throws Exception {
        Reply reply = draw(fixture("GridBag.form"), FIXTURES.resolve("GridBag.form"), 1, 0, 0);
        assertEquals("frame", reply.kind(), String.valueOf(reply.members()));
        List<double[]> boxes = reply.boxes();
        List<double[]> rows = reply.bands(0, "rows");
        List<double[]> columns = reply.bands(0, "columns");
        // Two rows and two columns, as GridBagLayout laid them out: the label's column then the field's, which takes the
        // rest of the width by the weight x of the button spanning both (GridBagLayout gives it to the last column it
        // spans where none weighs anything); the button's row under the first (weight y 1, so the rest of the height).
        assertEquals(2, rows.size());
        assertEquals(2, columns.size());
        assertEquals(0, columns.get(0)[0]);
        assertEquals(columns.get(0)[1], columns.get(1)[0]);
        assertEquals(400, columns.get(1)[1]);
        assertEquals(0, rows.get(0)[0]);
        assertEquals(rows.get(0)[1], rows.get(1)[0]);
        assertEquals(120, rows.get(1)[1]);
        double[] label = boxes.get(1);
        double[] field = boxes.get(2);
        assertTrue(columns.get(0)[0] <= label[2] && columns.get(0)[1] >= label[2] + label[4], "column 0 holds the label");
        assertTrue(columns.get(1)[0] <= field[2] && columns.get(1)[1] >= field[2] + field[4], "column 1 holds the field");
        assertNull(reply.bands(1, "rows"));
        // Each band's weight as the layout gave it: column 1's from the spanning button alone.
        assertEquals(List.of(0.0, 1.0), reply.weights(0, "columns"));
        assertEquals(List.of(0.0, 1.0), reply.weights(0, "rows"));
        // GridLayoutManager's bands have none.
        Reply grid = draw(fixture("Main.form"), FIXTURES.resolve("Main.form"), 1, 0, 0);
        assertEquals(java.util.Arrays.asList(null, null), grid.weights(0, "rows"));
    }

    @Test
    void theL12TempConverterDrawsEveryComponentWithItsText() throws Exception {
        Reply reply = draw(fixture("TempConverter.form"), FIXTURES.resolve("TempConverter.form"), 1, 0, 0);
        assertEquals("frame", reply.kind(), String.valueOf(reply.members()));
        assertEquals(320, reply.image().getWidth());
        assertEquals(160, reply.image().getHeight());
        List<double[]> boxes = reply.boxes();
        assertEquals(5, boxes.size());
        int[] lines = {3, 11, 19, 30, 38};
        for (int i = 0; i < lines.length; i++) {
            assertEquals(lines[i], (int) boxes.get(i)[0], "box " + i);
            assertEquals(i == 0 ? 4 : 8, (int) boxes.get(i)[1], "box " + i);
        }
        // The margins (10) inset every child, and the rows go down in order.
        for (int i = 1; i < boxes.size(); i++) {
            assertTrue(boxes.get(i)[2] >= 10, "box " + i + " x");
            assertTrue(i == 1 || boxes.get(i)[3] > boxes.get(i - 1)[3], "box " + i + " y");
            assertTrue(boxes.get(i)[4] > 0 && boxes.get(i)[5] > 0, "box " + i + " size");
        }
    }

    @Test
    void anUnboundComponentGetsABoxOfItsOwn() throws Exception {
        Reply reply = draw(fixture("Unbound.form"), FIXTURES.resolve("Unbound.form"), 1, 0, 0);
        assertEquals("frame", reply.kind(), String.valueOf(reply.members()));
        List<double[]> boxes = reply.boxes();
        assertEquals(3, boxes.size());
        assertEquals(3, (int) boxes.get(0)[0]);
        assertEquals(11, (int) boxes.get(1)[0]);
        assertEquals(19, (int) boxes.get(2)[0]);
        assertTrue(boxes.get(2)[4] > 100, "the unbound text field is laid out across the panel");
        assertFalse(Files.exists(marker), "the bound class was loaded");
    }

    @Test
    void aCustomCreateComponentIsBuiltWithoutTheStudentsCode() throws Exception {
        Reply reply = draw(fixture("CustomCreate.form"), FIXTURES.resolve("CustomCreate.form"), 1, 0, 0);
        assertEquals("frame", reply.kind(), String.valueOf(reply.members()));
        assertEquals(3, reply.boxes().size());
        assertEquals(11, (int) reply.boxes().get(1)[0]);
        assertEquals(19, (int) reply.boxes().get(2)[0]);
        assertTrue(reply.boxes().get(1)[5] > 0);
        assertFalse(Files.exists(marker), "createUIComponents() or the bound class's constructor ran");
    }

    @Test
    void textThatIsNotWellFormedIsAnErrorAtItsLineAndColumn() throws Exception {
        String text = fixture("Main.form").replace("    </children>\n", "    </childs>\n");
        Reply reply = draw(text, FIXTURES.resolve("Main.form"), 1, 0, 0);
        assertEquals("error", reply.kind(), String.valueOf(reply.members()));
        assertEquals(27, reply.integer("line"));
        // The parser stops at the end tag's name: "    </childs>".
        assertEquals(7, reply.integer("column"));
        assertTrue(((String) reply.members().get("message")).contains("children"), String.valueOf(reply.members()));
    }

    @Test
    void aCompilerErrorIsAtItsComponentsElement() throws Exception {
        // A panel in XY layout with children, which the forms compiler refuses: the error names that panel's id.
        String text = fixture("Main.form").replace("layout-manager=\"GridLayoutManager\" row-count=\"2\" column-count=\"1\" same-size-horizontally=\"false\" same-size-vertically=\"false\" hgap=\"-1\" vgap=\"-1\"", "")
            .replace("<grid id=\"27dc6\"", "<xy id=\"27dc6\"").replace("  </grid>\n</form>", "  </xy>\n</form>");
        Reply reply = draw(text, FIXTURES.resolve("Main.form"), 1, 0, 0);
        assertEquals("error", reply.kind(), String.valueOf(reply.members()));
        assertEquals(3, reply.integer("line"));
        assertEquals(4, reply.integer("column"));
    }

    @Test
    void unknownAndFailingComponentsAreLabelledPlaceholdersAndBuiltOnesDraw() throws Exception {
        Reply reply = draw(fixture("Components.form"), FIXTURES.resolve("Components.form"), 1, 0, 0);
        assertEquals("frame", reply.kind(), String.valueOf(reply.members()));
        List<double[]> boxes = reply.boxes();
        assertEquals(4, boxes.size());
        assertEquals(List.of(3, 11, 19, 27), boxes.stream().map(box -> (int) box[0]).toList());
        // The module's own Dial draws itself red, in its box.
        double[] dial = boxes.get(1);
        int pixel = reply.image().getRGB((int) (dial[2] + dial[4] / 2), (int) (dial[3] + dial[5] / 2));
        assertEquals(0xFFFF0000, pixel, Integer.toHexString(pixel));
        // The class that is not built and the one whose constructor fails are placeholders with boxes, and notes say so.
        assertTrue(boxes.get(2)[5] > 0 && boxes.get(3)[5] > 0);
        List<String> notes = reply.notes();
        assertTrue(notes.stream().anyMatch(note -> note.startsWith("com.example.NotBuilt is not on the module's classpath") && note.endsWith("@19")), notes.toString());
        assertTrue(notes.stream().anyMatch(note -> note.startsWith("fixture.Exploding failed while it was drawn") && note.contains("not calibrated") && note.endsWith("@27")), notes.toString());
    }

    @Test
    void nestedFormsDrawFromTheSourceRootsAndAMissingOneIsAPlaceholder() throws Exception {
        Reply reply = draw(fixture("Outer.form"), FIXTURES.resolve("Outer.form"), 1, 0, 0, FIXTURES.toString());
        assertEquals("frame", reply.kind(), String.valueOf(reply.members()));
        List<double[]> boxes = reply.boxes();
        // The outer form's own elements only: the panel, both nested forms and the button.
        assertEquals(List.of(3, 11, 16, 21), boxes.stream().map(box -> (int) box[0]).toList());
        assertTrue(boxes.get(1)[5] > 0);
        assertEquals(List.of("The nested form inner/Gone.form was not found, so it is drawn as a placeholder. @16"), reply.notes());
        assertFalse(Files.exists(marker), "the nested form's bound class was loaded");
    }

    @Test
    void aScaleDrawsMorePixelsAndTheSameBoxes() throws Exception {
        Reply once = draw(fixture("TempConverter.form"), FIXTURES.resolve("TempConverter.form"), 1, 0, 0);
        Reply twice = draw(fixture("TempConverter.form"), FIXTURES.resolve("TempConverter.form"), 2, 0, 0);
        assertEquals("frame", twice.kind(), String.valueOf(twice.members()));
        assertEquals(640, twice.image().getWidth());
        assertEquals(320, twice.image().getHeight());
        assertEquals(2.0, twice.members().get("scale"));
        assertEquals(once.boxes().size(), twice.boxes().size());
        for (int i = 0; i < once.boxes().size(); i++) {
            assertBox(twice.boxes().get(i), once.boxes().get(i));
        }
    }

    @Test
    void aDesignSizeAskedForLaysTheRootOutAtIt() throws Exception {
        Reply reply = draw(fixture("Main.form"), FIXTURES.resolve("Main.form"), 1, 300, 100);
        assertEquals("frame", reply.kind(), String.valueOf(reply.members()));
        assertEquals(300, reply.image().getWidth());
        assertEquals(100, reply.image().getHeight());
        assertBox(reply.boxes().get(0), 3, 4, 0, 0, 300, 100);
        assertEquals(300, reply.boxes().get(1)[4]);
    }

    @Test
    void anEmptyFileOrOneTooLargeIsNothingToDraw() throws Exception {
        Reply empty = draw("  \n", FIXTURES.resolve("Main.form"), 1, 0, 0);
        assertEquals("nothing", empty.kind());
        Reply large = draw(fixture("Main.form"), FIXTURES.resolve("Main.form"), 2, 5000, 100);
        assertEquals("nothing", large.kind());
        assertEquals("The design is too large to draw: 5000 × 100", large.members().get("message"));
        Reply hugeWidth = draw(fixture("Main.form"), FIXTURES.resolve("Main.form"), 1, 9000, 100);
        assertEquals("nothing", hugeWidth.kind());
        assertEquals("The design is too large to draw: 9000 × 100", hugeWidth.members().get("message"));
        Reply hugeArea = draw(fixture("Main.form"), FIXTURES.resolve("Main.form"), 1, 8000, 8000);
        assertEquals("nothing", hugeArea.kind());
        assertEquals("The design is too large to draw: 8000 × 8000", hugeArea.members().get("message"));
        Reply alien = draw("<?xml version=\"1.0\"?>\n<form/>\n", FIXTURES.resolve("Main.form"), 1, 0, 0);
        assertEquals("nothing", alien.kind());
    }

    @Test
    void rootNestedFormSelfCycleAndPathTraversalAreHandledSafely() throws Exception {
        // Root <nested-form> compiles and renders its nested form cleanly.
        String rootNested = """
            <?xml version="1.0" encoding="UTF-8"?>
            <form xmlns="http://www.intellij.com/uidesigner/form/" version="1">
              <nested-form id="rn001" form-file="inner/Inner.form">
                <constraints>
                  <xy x="0" y="0" width="200" height="80"/>
                </constraints>
              </nested-form>
            </form>
            """;
        Reply rootReply = draw(rootNested, FIXTURES.resolve("RootNested.form"), 1, 200, 80, FIXTURES.toString());
        assertEquals("frame", rootReply.kind(), String.valueOf(rootReply.members()));
        assertEquals(1, rootReply.boxes().size());
        assertBox(rootReply.boxes().get(0), 3, 4, 0, 0, 200, 80);

        // Open form referencing itself is caught as a cycle without reading stale disk content.
        String selfNested = fixture("Outer.form").replace("inner/Inner.form", "Outer.form");
        Reply cycleReply = draw(selfNested, FIXTURES.resolve("Outer.form"), 1, 0, 0, FIXTURES.toString());
        assertEquals("frame", cycleReply.kind(), String.valueOf(cycleReply.members()));
        assertTrue(cycleReply.notes().stream().anyMatch(note -> note.contains("nests itself")), cycleReply.notes().toString());

        // Path traversal outside source roots is rejected and turned into a placeholder.
        String escaped = fixture("Outer.form").replace("inner/Inner.form", "../build.gradle.kts");
        Reply escapedReply = draw(escaped, FIXTURES.resolve("Outer.form"), 1, 0, 0, FIXTURES.toString());
        assertEquals("frame", escapedReply.kind(), String.valueOf(escapedReply.members()));
        assertTrue(escapedReply.notes().stream().anyMatch(note -> note.contains("outside the project's source roots")), escapedReply.notes().toString());

        // Even with a project class named wayfarer.standin.Form on the classpath, it must never be loaded.
        assertFalse(Files.exists(marker), "colliding project class wayfarer.standin.Form was loaded");
    }

    @Test
    void scrollPaneClipsChildBoxesAndInheritedPaintFailureOnlyReplacesCulprit() throws Exception {
        String scrollForm = """
            <?xml version="1.0" encoding="UTF-8"?>
            <form xmlns="http://www.intellij.com/uidesigner/form/" version="1">
              <grid id="sc001" layout-manager="GridLayoutManager" row-count="1" column-count="1" same-size-horizontally="false" same-size-vertically="false" hgap="-1" vgap="-1">
                <margin top="0" left="0" bottom="0" right="0"/>
                <constraints><xy x="0" y="0" width="120" height="80"/></constraints>
                <properties/>
                <border type="none"/>
                <children>
                  <scrollpane id="sc002">
                    <constraints><grid row="0" column="0" row-span="1" col-span="1" vsize-policy="7" hsize-policy="7" anchor="0" fill="3" indent="0" use-parent-layout="false"/></constraints>
                    <properties/>
                    <border type="none"/>
                    <children>
                      <component id="sc003" class="javax.swing.JTextArea">
                        <constraints/>
                        <properties>
                          <columns value="40"/>
                          <rows value="20"/>
                        </properties>
                      </component>
                    </children>
                  </scrollpane>
                </children>
              </grid>
            </form>
            """;
        Reply scrollReply = draw(scrollForm, FIXTURES.resolve("Scroll.form"), 1, 120, 80);
        assertEquals("frame", scrollReply.kind(), String.valueOf(scrollReply.members()));
        assertEquals(3, scrollReply.boxes().size());
        double[] area = scrollReply.boxes().get(2);
        assertTrue(area[4] <= 120 && area[5] <= 80, "text area box escaped scrollpane: " + java.util.Arrays.toString(area));

        String inherited = """
            <?xml version="1.0" encoding="UTF-8"?>
            <form xmlns="http://www.intellij.com/uidesigner/form/" version="1">
              <grid id="ip001" layout-manager="GridLayoutManager" row-count="2" column-count="1" same-size-horizontally="false" same-size-vertically="false" hgap="-1" vgap="-1">
                <margin top="0" left="0" bottom="0" right="0"/>
                <constraints><xy x="0" y="0" width="200" height="120"/></constraints>
                <properties/>
                <border type="none"/>
                <children>
                  <component id="ip002" class="fixture.Dial">
                    <constraints><grid row="0" column="0" row-span="1" col-span="1" vsize-policy="3" hsize-policy="3" anchor="0" fill="3" indent="0" use-parent-layout="false"/></constraints>
                    <properties/>
                  </component>
                  <component id="ip003" class="fixture.ChildExploding">
                    <constraints><grid row="1" column="0" row-span="1" col-span="1" vsize-policy="3" hsize-policy="3" anchor="0" fill="3" indent="0" use-parent-layout="false"/></constraints>
                    <properties/>
                  </component>
                </children>
              </grid>
            </form>
            """;
        Reply inheritedReply = draw(inherited, FIXTURES.resolve("Inherited.form"), 1, 200, 120);
        assertEquals("frame", inheritedReply.kind(), String.valueOf(inheritedReply.members()));
        double[] dial = inheritedReply.boxes().get(1);
        int pixel = inheritedReply.image().getRGB((int) (dial[2] + dial[4] / 2), (int) (dial[3] + dial[5] / 2));
        assertEquals(0xFFFF0000, pixel, "healthy Dial should still paint red");
        assertTrue(inheritedReply.notes().stream().anyMatch(note -> note.startsWith("fixture.ChildExploding failed while it was drawn")), inheritedReply.notes().toString());
    }

    @Test
    void theGoldenRequestReadsAndDraws() throws Exception {
        String line = Files.readString(PROTOCOL.resolve("request.json"), StandardCharsets.UTF_8).trim();
        Wire.Request request = Wire.request(line);
        assertEquals(7, request.sequence());
        assertEquals("/work/forms/src/Main.form", request.path());
        assertEquals(1.5, request.scale());
        assertEquals(List.of("/work/forms/src"), request.resourceRoots());
        assertEquals(fixture("Main.form"), request.xaml());
        Reply reply = previewer.send(line);
        assertEquals("frame", reply.kind());
        assertEquals(7, reply.integer("sequence"));
        assertEquals(750, reply.image().getWidth());
        assertEquals(600, reply.image().getHeight());
        assertBox(reply.boxes().get(0), 3, 4, 0, 0, 500, 400);
    }

    @Test
    void drawingAgainAndAgainLetsItsClassesGo() throws Exception {
        // The same form drawn many times in this process, as the pane redraws on each edit: each drawing's stand-in
        // class loader is dropped, so its classes are unloaded.
        FormRenderer renderer = new FormRenderer();
        java.lang.management.ClassLoadingMXBean classes = java.lang.management.ManagementFactory.getClassLoadingMXBean();
        long before = classes.getUnloadedClassCount();
        String text = fixture("TempConverter.form");
        for (int i = 0; i < 25; i++) {
            Wire.Reply reply = renderer.draw(new Wire.Request(i, FIXTURES.resolve("TempConverter.form").toString(), text, 1, List.of()));
            assertEquals("frame", reply.kind(), reply.message());
        }
        for (int i = 0; i < 20 && classes.getUnloadedClassCount() - before < 20; i++) {
            System.gc();
            Thread.sleep(50);
        }
        assertTrue(classes.getUnloadedClassCount() - before >= 20, "unloaded " + (classes.getUnloadedClassCount() - before));
    }

    private static void assertBox(double[] box, double... expected) {
        for (int i = 0; i < expected.length; i++) {
            assertEquals(expected[i], box[i], "box member " + i + " of " + java.util.Arrays.toString(box));
        }
    }

    private static String fixture(String name) throws IOException {
        return Files.readString(FIXTURES.resolve(name), StandardCharsets.UTF_8);
    }

    private static int sequence;

    private static Reply draw(String text, Path path, double scale, double width, double height, String... roots) throws Exception {
        StringBuilder line = new StringBuilder("{\"sequence\":").append(++sequence).append(",\"path\":");
        Json.string(line, path.toString());
        line.append(",\"xaml\":");
        Json.string(line, text);
        line.append(",\"scale\":");
        Json.number(line, scale);
        if (width > 0) {
            line.append(",\"width\":");
            Json.number(line, width);
        }
        if (height > 0) {
            line.append(",\"height\":");
            Json.number(line, height);
        }
        line.append(",\"resourceRoots\":[");
        for (int i = 0; i < roots.length; i++) {
            line.append(i == 0 ? "" : ",");
            Json.string(line, roots[i]);
        }
        line.append("]}");
        return previewer.send(line.toString());
    }

    /** The previewer's process, one request at a time. */
    private static final class Previewer {
        final Process process;
        private final Writer input;
        private final BufferedReader output;

        Previewer(Path marker) throws IOException {
            Path classes;
            try {
                classes = Path.of(FormPreviewerProcessTest.class.getProtectionDomain().getCodeSource().getLocation().toURI());
            } catch (java.net.URISyntaxException e) {
                throw new IOException(e);
            }
            String classpath = System.getProperty("wayfarer.previewerClasspath") + File.pathSeparator + classes;
            String java = Path.of(System.getProperty("java.home"), "bin", "java").toString();
            ProcessBuilder builder = new ProcessBuilder(java, "-Djava.awt.headless=true", "-Dwayfarer.studentMarker=" + marker,
                "-cp", classpath, "wayfarer.preview.FormPreviewMain");
            builder.environment().remove("DISPLAY");
            builder.environment().remove("WAYLAND_DISPLAY");
            builder.redirectError(ProcessBuilder.Redirect.INHERIT);
            process = builder.start();
            input = new OutputStreamWriter(process.getOutputStream(), StandardCharsets.UTF_8);
            output = new BufferedReader(new InputStreamReader(process.getInputStream(), StandardCharsets.UTF_8));
        }

        Reply send(String line) throws IOException {
            input.write(line);
            input.write('\n');
            input.flush();
            String answer = output.readLine();
            assertNotNull(answer, "the previewer ended");
            Map<?, ?> members = (Map<?, ?>) Json.read(answer);
            BufferedImage image = members.get("png") instanceof String png
                ? ImageIO.read(new ByteArrayInputStream(Base64.getDecoder().decode(png)))
                : null;
            return new Reply(members, image);
        }

        void close() throws IOException, InterruptedException {
            input.close();
            if (!process.waitFor(20, TimeUnit.SECONDS)) {
                process.destroyForcibly();
            }
            assertEquals(0, process.exitValue());
        }
    }
}
