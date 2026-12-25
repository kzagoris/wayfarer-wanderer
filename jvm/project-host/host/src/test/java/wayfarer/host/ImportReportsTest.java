package wayfarer.host;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertFalse;
import static org.junit.jupiter.api.Assertions.assertTrue;

import java.io.ByteArrayOutputStream;
import java.io.IOException;
import java.net.URI;
import java.nio.charset.StandardCharsets;
import java.util.ArrayList;
import java.util.List;
import java.util.concurrent.atomic.AtomicLong;
import org.junit.jupiter.api.Test;

/** What an import tells the app while it runs: the build's lines whole and in order, and steps no faster than the interval. */
class ImportReportsTest {
    @Test
    void outputIsHandedOnLineByLineAndCopiedWhole() throws IOException {
        ByteArrayOutputStream copy = new ByteArrayOutputStream();
        List<String> lines = new ArrayList<>();
        ImportReports.Lines stream = new ImportReports.Lines(copy, lines::add);
        byte[] text = "> Task :a\r\nCONFIGURE SUCCESSFUL in 4s\nΔ partial".getBytes(StandardCharsets.UTF_8);
        stream.write(text, 0, 5);
        stream.write(text, 5, text.length - 5);
        assertEquals(List.of("> Task :a", "CONFIGURE SUCCESSFUL in 4s"), lines);
        stream.close();
        assertEquals(List.of("> Task :a", "CONFIGURE SUCCESSFUL in 4s", "Δ partial"), lines);
        assertEquals(new String(text, StandardCharsets.UTF_8), copy.toString(StandardCharsets.UTF_8));
    }

    @Test
    void stepsComeNoFasterThanTheIntervalAndTheHostsOwnAtOnce() {
        AtomicLong now = new AtomicLong(1_000);
        List<Object> sent = new ArrayList<>();
        ImportReports reports = new ImportReports(sent::add, now::get);
        reports.step("Starting Gradle");
        reports.status("Configure project :a");
        now.addAndGet(ImportReports.STEP_INTERVAL_MS);
        reports.status("Configure project :b");
        reports.status("  ");
        reports.step("Evaluating the build with Gradle 9.7.1");
        assertEquals(List.of("Starting Gradle", "Configure project :b", "Evaluating the build with Gradle 9.7.1"),
                sent.stream().map(step -> ((Protocol.StepTaken) step).step().text()).toList());
    }

    @Test
    void aStepInGradlesOwnWordsKeepsNoPassword() {
        List<Object> sent = new ArrayList<>();
        new ImportReports(sent::add, () -> 0).status("Download http://someone:hunter2@127.0.0.1:59403/kept/a.pom");
        String said = ((Protocol.StepTaken) sent.get(0)).step().text();
        assertFalse(said.contains("hunter2"), said);
        assertTrue(said.startsWith("Download http://") && said.contains("127.0.0.1:59403/kept/a.pom"), said);
    }

    @Test
    void aDownloadIsNamedByItsFileAndWhereItComesFrom() {
        assertEquals("gradle-9.7.1-bin.zip from services.gradle.org",
                ImportReports.fileOf(URI.create("https://services.gradle.org/distributions/gradle-9.7.1-bin.zip")));
        assertEquals("from api.foojay.io", ImportReports.fileOf(URI.create("https://api.foojay.io/disco/v3.0/ids/abc/redirect")));
    }
}
