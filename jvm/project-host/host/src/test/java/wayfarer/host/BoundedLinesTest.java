package wayfarer.host;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertNull;
import static org.junit.jupiter.api.Assertions.assertThrows;
import static org.junit.jupiter.api.Assertions.assertTrue;

import java.io.ByteArrayOutputStream;
import java.io.IOException;
import java.io.Reader;
import java.io.StringReader;
import java.nio.charset.StandardCharsets;
import java.util.ArrayList;
import java.util.List;
import org.junit.jupiter.api.Test;

class BoundedLinesTest {
    @Test
    void linesAreAsABufferedReaderHasThem() throws IOException {
        // Across the reader's own chunk of 8192, an end split in two by it among them.
        for (String text : List.of("", "\n", "a", "a\n", "a\r\nb\rc\n\nd", "\r\r\n\n", "x".repeat(8191) + "\r\ny", "x".repeat(8192) + "\nz\n")) {
            List<BoundedLines.Line> expected = new java.io.BufferedReader(new StringReader(text)).lines().map(line -> new BoundedLines.Line(line, false)).toList();
            assertEquals(expected, all(new StringReader(text), 10_000));
        }
    }

    @Test
    void aLineOverTheLimitIsToldByItsStartAndPassedOver() throws IOException {
        assertEquals(List.of(new BoundedLines.Line("12345", false), new BoundedLines.Line("12345", true), new BoundedLines.Line("", false), new BoundedLines.Line("ok", false)),
                all(new StringReader("12345\n" + "1234567890".repeat(3_000) + "\r\n\nok"), 5));
        assertEquals(List.of(new BoundedLines.Line("12345", true)), all(new StringReader("123456"), 5));
    }

    /** Told once the limit is passed: a line without end is not waited for, nor held. */
    @Test
    void aLineWithoutEndIsToldAtOnce() throws IOException {
        long[] given = {0};
        Reader endless = new Reader() {
            @Override
            public int read(char[] into, int offset, int length) {
                java.util.Arrays.fill(into, offset, offset + length, 'x');
                given[0] += length;
                return length;
            }

            @Override
            public void close() {
            }
        };
        BoundedLines.Line line = new BoundedLines(endless, 100_000).next();
        assertTrue(line.cut());
        assertEquals(BoundedLines.HEAD, line.text().length());
        assertTrue(given[0] < 120_000, given[0] + " characters were read");
    }

    /** A wrapper that writes one line without end is let go of as the import is cancelled, though that line is only passed over. */
    @Test
    void aLinePassedOverIsCancelled() {
        Cancellation cancellation = new Cancellation();
        int[] pieces = {0};
        Reader endless = new Reader() {
            @Override
            public int read(char[] into, int offset, int length) {
                java.util.Arrays.fill(into, offset, offset + length, 'x');
                if (++pieces[0] == 50) {
                    cancellation.cancel();
                }
                assertTrue(pieces[0] <= 50, "read on after the cancel");
                return length;
            }

            @Override
            public void close() {
            }
        };
        assertThrows(Cancellation.Cancelled.class, () -> MavenEvaluator.Said.of(endless, cancellation));
        assertEquals(50, pieces[0]);
    }

    @Test
    void theWrapperNamesItsMavenHoweverMuchItSays() throws IOException {
        MavenEvaluator.Said said = MavenEvaluator.Said.of(new StringReader("Downloading " + ".".repeat(300_000) + "\nApache Maven 3.9.11\nMaven home: /opt/maven  \nJava version: 24\n\n1\n2\n3\n"), new Cancellation());
        assertEquals("/opt/maven", said.home());
        assertEquals(List.of("Maven home: /opt/maven", "Java version: 24", "1", "2", "3"), said.last());
        assertNull(MavenEvaluator.Said.of(new StringReader("no Maven here"), new Cancellation()).home());
    }

    @Test
    void ofAnEndlessLineOfTheBuildsTheStartIsTold() throws IOException {
        List<String> told = new ArrayList<>();
        try (ImportReports.Lines lines = new ImportReports.Lines(new ByteArrayOutputStream(), told::add)) {
            lines.write(("y".repeat(ImportReports.Lines.LONGEST) + "zz").getBytes(StandardCharsets.UTF_8));
            lines.write('z');
            lines.write("z\nnext\n".getBytes(StandardCharsets.UTF_8));
        }
        assertEquals(List.of("y".repeat(ImportReports.Lines.LONGEST), "next"), told);
    }

    private static List<BoundedLines.Line> all(Reader in, int limit) throws IOException {
        List<BoundedLines.Line> found = new ArrayList<>();
        BoundedLines lines = new BoundedLines(in, limit);
        BoundedLines.Line line;
        while ((line = lines.next()) != null) {
            found.add(line);
        }
        return found;
    }
}
