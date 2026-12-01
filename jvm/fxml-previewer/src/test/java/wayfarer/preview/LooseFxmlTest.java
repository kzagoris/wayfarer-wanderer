package wayfarer.preview;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertFalse;
import static org.junit.jupiter.api.Assertions.assertNull;
import static org.junit.jupiter.api.Assertions.assertTrue;

import java.util.List;
import org.junit.jupiter.api.Test;

/** The design-safe text: what is blanked out, the ids given, and where each element starts. */
class LooseFxmlTest {
    private static final String CONVERTER = """
            <?xml version="1.0" encoding="UTF-8"?>
            <?import javafx.scene.control.*?>
            <?import javafx.scene.layout.*?>
            <VBox xmlns:fx="http://javafx.com/fxml" fx:controller="cs121.TempConverterController"
                  spacing="10">
                <padding><javafx.geometry.Insets top="8"/></padding>
                <TextField fx:id="input" onAction="#onConvert"
                           onKeyReleased="#onKey"/>
                <Button text="Convert" onAction="#onConvert" GridPane.rowIndex="1"/>
            </VBox>
            """;

    @Test
    void theControllerAndHandlersAreBlankedOutAndEveryLineStays() {
        LooseFxml.Result loose = LooseFxml.rewrite(CONVERTER, true);
        String text = loose.text();
        assertFalse(text.contains("fx:controller"));
        assertFalse(text.contains("onAction"));
        assertFalse(text.contains("onKeyReleased"));
        assertFalse(text.contains("#on"));
        assertTrue(text.contains("GridPane.rowIndex=\"1\""), "static properties stay");
        assertTrue(text.contains("spacing=\"10\""));
        assertEquals(CONVERTER.lines().count(), text.lines().count());
    }

    @Test
    void instanceElementsAreTrackedAtTheirNames() {
        LooseFxml.Result loose = LooseFxml.rewrite(CONVERTER, true);
        List<LooseFxml.Element> tracked = loose.tracked();
        assertEquals(List.of("VBox", "javafx.geometry.Insets", "TextField", "Button"), tracked.stream().map(LooseFxml.Element::name).toList());
        assertEquals(List.of(4, 6, 7, 9), tracked.stream().map(LooseFxml.Element::line).toList());
        assertEquals(List.of(2, 15, 6, 6), tracked.stream().map(LooseFxml.Element::column).toList());
        assertEquals("input", tracked.get(2).id(), "an fx:id of the file's own is kept");
        assertFalse(tracked.get(2).generatedId());
        assertEquals(LooseFxml.ID_PREFIX + "0", tracked.get(0).id());
        assertTrue(loose.text().contains("<VBox fx:id=\"" + LooseFxml.ID_PREFIX + "0\" xmlns:fx="));
        assertEquals(5, tracked.get(0).endLine(), "the root's start tag ends on its second line");
        assertNull(loose.elements().get(1).id(), "a property element is not tracked");
    }

    @Test
    void theLoadersLineFindsTheElementItIsAbout() {
        LooseFxml.Result loose = LooseFxml.rewrite(CONVERTER, true);
        assertEquals("TextField", loose.near(8).name(), "the line a start tag ends on");
        assertEquals("VBox", loose.near(10).name(), "the line of an end tag");
        assertEquals("Button", loose.near(9).name());
    }

    @Test
    void anFxRootBecomesItsTypeAndTheFxNamespaceIsDeclaredWhenIdsNeedIt() {
        String root = "<fx:root type=\"javafx.scene.layout.HBox\" xmlns:fx=\"http://javafx.com/fxml\">\n  <Label/>\n</fx:root>\n";
        String text = LooseFxml.rewrite(root, true).text();
        assertTrue(text.startsWith("<javafx.scene.layout.HBox fx:id="), text);
        assertTrue(text.contains("</javafx.scene.layout.HBox>"));
        assertFalse(text.contains("type="));
        String bare = "<?import javafx.scene.layout.*?>\r\n<Pane>\r\n  <Pane/>\r\n</Pane>";
        LooseFxml.Result loose = LooseFxml.rewrite(bare, true);
        assertTrue(loose.text().contains("<Pane fx:id=\"" + LooseFxml.ID_PREFIX + "0\" xmlns:fx=\"http://javafx.com/fxml\">"));
        assertEquals(List.of(2, 3), loose.tracked().stream().map(LooseFxml.Element::line).toList(), "CR LF ends one line");
        assertEquals(bare, LooseFxml.rewrite(bare, false).text(), "nothing to make safe, nothing tracked: the text as it was");
    }

    @Test
    void scriptsAreBlankedOutAndCommentsAndCdataAreNotElements() {
        String scripted = """
                <?language javascript?>
                <VBox xmlns:fx="http://javafx.com/fxml">
                    <!-- <Button text="commented out"/> -->
                    <fx:script>
                        function go() { print("&lt;Label/&gt;"); }
                    </fx:script>
                    <Label><text><![CDATA[<Button/>]]></text></Label>
                </VBox>
                """;
        LooseFxml.Result loose = LooseFxml.rewrite(scripted, true);
        assertEquals(1, loose.scriptLine());
        assertFalse(loose.text().contains("javascript"));
        assertFalse(loose.text().contains("function"));
        assertFalse(loose.text().contains("fx:script"));
        assertEquals(scripted.lines().count(), loose.text().lines().count());
        assertEquals(List.of("VBox", "Label"), loose.tracked().stream().map(LooseFxml.Element::name).toList());
    }
}
