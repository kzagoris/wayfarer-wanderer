package wayfarer.preview;

import java.io.ByteArrayOutputStream;
import java.io.IOException;
import java.io.UncheckedIOException;
import java.nio.charset.StandardCharsets;
import java.util.zip.CRC32;
import java.util.zip.Deflater;
import java.util.zip.DeflaterOutputStream;

/**
 * Pixels as a PNG, in plain Java: 8-bit RGBA, each row filtered by its left neighbour (PNG's Sub filter), so drawing
 * needs neither javafx.swing nor AWT's image writers on the project's classpath.
 */
final class Png {
    private static final byte[] SIGNATURE = {(byte) 0x89, 'P', 'N', 'G', '\r', '\n', 0x1a, '\n'};

    private Png() {
    }

    /** Non-premultiplied ARGB pixels, row by row from the top left, as a PNG. */
    static byte[] encode(int[] argb, int width, int height) {
        if (width <= 0 || height <= 0 || argb.length < width * height) {
            throw new IllegalArgumentException("A PNG of " + width + " × " + height + " needs that many pixels");
        }
        try {
            ByteArrayOutputStream png = new ByteArrayOutputStream();
            png.write(SIGNATURE);

            ByteArrayOutputStream header = new ByteArrayOutputStream();
            int32(header, width);
            int32(header, height);
            header.write(new byte[] {8, 6, 0, 0, 0});
            chunk(png, "IHDR", header.toByteArray());

            ByteArrayOutputStream pixels = new ByteArrayOutputStream();
            Deflater deflater = new Deflater(Deflater.DEFAULT_COMPRESSION);
            try (DeflaterOutputStream deflated = new DeflaterOutputStream(pixels, deflater, 1 << 16)) {
                byte[] row = new byte[1 + width * 4];
                row[0] = 1;
                for (int y = 0; y < height; y++) {
                    int previous = 0;
                    for (int x = 0; x < width; x++) {
                        int pixel = argb[y * width + x];
                        int at = 1 + x * 4;
                        row[at] = (byte) ((pixel >>> 16) - (previous >>> 16));
                        row[at + 1] = (byte) ((pixel >>> 8) - (previous >>> 8));
                        row[at + 2] = (byte) (pixel - previous);
                        row[at + 3] = (byte) ((pixel >>> 24) - (previous >>> 24));
                        previous = pixel;
                    }
                    deflated.write(row);
                }
            } finally {
                deflater.end();
            }
            chunk(png, "IDAT", pixels.toByteArray());
            chunk(png, "IEND", new byte[0]);
            return png.toByteArray();
        } catch (IOException error) {
            throw new UncheckedIOException(error);
        }
    }

    private static void chunk(ByteArrayOutputStream png, String type, byte[] data) throws IOException {
        byte[] name = type.getBytes(StandardCharsets.US_ASCII);
        int32(png, data.length);
        png.write(name);
        png.write(data);
        CRC32 crc = new CRC32();
        crc.update(name);
        crc.update(data);
        int32(png, (int) crc.getValue());
    }

    private static void int32(ByteArrayOutputStream out, int value) {
        out.write(value >>> 24);
        out.write(value >>> 16);
        out.write(value >>> 8);
        out.write(value);
    }
}
