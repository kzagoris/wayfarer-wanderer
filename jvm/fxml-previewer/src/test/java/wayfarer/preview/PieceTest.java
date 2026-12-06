package wayfarer.preview;

import static org.junit.jupiter.api.Assertions.assertArrayEquals;
import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertFalse;
import static org.junit.jupiter.api.Assertions.assertNull;
import static org.junit.jupiter.api.Assertions.assertTrue;

import java.awt.image.BufferedImage;
import java.io.ByteArrayInputStream;
import java.io.IOException;
import java.io.StringReader;
import java.util.List;
import javax.imageio.ImageIO;
import org.junit.jupiter.api.Test;

/** The previewer's parts that need no JavaFX: the PNG encoder and the request queue. */
class PieceTest {
    @Test
    void pngsReadBackAsTheirPixels() throws IOException {
        int width = 37;
        int height = 5;
        int[] argb = new int[width * height];
        for (int i = 0; i < argb.length; i++) {
            argb[i] = (i * 7919) ^ (i << 13) | (i % 3 == 0 ? 0xFF000000 : 0x40000000);
        }
        byte[] png = Png.encode(argb, width, height);
        assertArrayEquals(new byte[] {(byte) 0x89, 'P', 'N', 'G', '\r', '\n', 0x1a, '\n'}, java.util.Arrays.copyOf(png, 8));
        BufferedImage read = ImageIO.read(new ByteArrayInputStream(png));
        assertEquals(width, read.getWidth());
        assertEquals(height, read.getHeight());
        for (int y = 0; y < height; y++) {
            for (int x = 0; x < width; x++) {
                assertEquals(argb[y * width + x], read.getRGB(x, y), "pixel " + x + "," + y);
            }
        }
    }

    @Test
    void onlyTheNewestRequestWaits() throws InterruptedException {
        Requests<Wire.Request> requests = new Requests<>(Wire::request, new Requests.Latest<>());
        requests.offer(new Wire.Request(1, "a.fxml", "<A/>", 1, List.of()));
        requests.offer(new Wire.Request(2, "a.fxml", "<B/>", 1, List.of()));
        requests.offer(new Wire.Request(3, "a.fxml", "<C/>", 1, List.of()));
        assertEquals(3, requests.next().sequence());
        requests.read(new StringReader("{\"sequence\":4,\"xaml\":\"<D/>\"}\nnot json\n\n{\"sequence\":5,\"xaml\":\"<E/>\"}\n"));
        assertEquals(5, requests.next().sequence());
        assertNull(requests.next(), "the requests ended with the input");
    }

    @Test
    void jsonReadsWhatItWrites() {
        StringBuilder out = new StringBuilder();
        Json.string(out, "quote \" back \\ tab \t bell \u0007 dash —");
        assertEquals("quote \" back \\ tab \t bell \u0007 dash —", Json.read(out.toString()));
        StringBuilder numbers = new StringBuilder();
        Json.number(numbers, 12);
        numbers.append(' ');
        Json.number(numbers, -0.25);
        numbers.append(' ');
        Json.number(numbers, Double.NaN);
        assertEquals("12 -0.25 0", numbers.toString());
        assertEquals(List.of(1.0, true, false), Json.read(" [1, true, false] "));
        assertTrue(Json.read("{\"a\":null}") instanceof java.util.Map<?, ?> map && map.containsKey("a"));
        assertFalse(Json.read("{}") instanceof List<?>);
    }
}
