package wayfarer.preview;

import java.io.ByteArrayInputStream;
import java.io.FileNotFoundException;
import java.io.IOException;
import java.io.InputStream;
import java.net.MalformedURLException;
import java.net.URL;
import java.net.URLConnection;
import java.net.URLStreamHandler;
import java.net.spi.URLStreamHandlerProvider;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.Path;
import java.util.List;

/**
 * The {@code fxpreview:} URLs a drawn file is loaded at, so what it refers to relatively ({@code @styles.css},
 * {@code <fx:include source="row.fxml"/>}, {@code url(icon.png)} in its CSS) is read from disk through the previewer:
 * an included FXML file is made as safe as the file itself ({@link LooseFxml}), and a name not found beside the file
 * is looked for under the project's other resource folders (the build output for one not saved there, the sources for
 * one not built yet). Each drawing gets URLs of its own ({@code fxpreview://g12/D:/app/main-view.fxml}), so JavaFX's
 * caches of stylesheets and images never hand back a file as it was saved before. Registered as a service, so URLs made
 * from strings (as CSS and {@code Image} make them) find it too.
 */
public final class PreviewUrls extends URLStreamHandlerProvider {
    static final String SCHEME = "fxpreview";

    private static final Handler HANDLER = new Handler();
    private static volatile List<Path> roots = List.of();

    @Override
    public URLStreamHandler createURLStreamHandler(String protocol) {
        return SCHEME.equals(protocol) ? HANDLER : null;
    }

    /** The folders a name not found beside its file is looked for under, in order. */
    static void roots(List<Path> folders) {
        roots = List.copyOf(folders);
    }

    /** The URL a file is loaded at in one drawing. */
    static URL location(Path file, int drawing) throws MalformedURLException {
        return new URL(SCHEME, "g" + drawing, -1, file.toAbsolutePath().toUri().getRawPath(), HANDLER);
    }

    /** The file a URL of this scheme names. */
    static Path file(URL url) {
        String path = decode(url.getPath());
        if (path.length() > 2 && path.charAt(0) == '/' && path.charAt(2) == ':' && Character.isLetter(path.charAt(1))) {
            path = path.substring(1);
        }
        return Path.of(path);
    }

    /** The file itself when it is there, else the same name under another resource folder that has it. */
    static Path find(Path file) {
        if (Files.exists(file)) {
            return file;
        }
        List<Path> folders = roots;
        for (Path root : folders) {
            if (!file.startsWith(root)) {
                continue;
            }
            Path name = root.relativize(file);
            for (Path other : folders) {
                Path candidate = other.resolve(name);
                if (Files.exists(candidate)) {
                    return candidate;
                }
            }
        }
        return file;
    }

    private static String decode(String raw) {
        if (raw.indexOf('%') < 0) {
            return raw;
        }
        byte[] bytes = new byte[raw.length()];
        int length = 0;
        for (int i = 0; i < raw.length(); i++) {
            char c = raw.charAt(i);
            if (c == '%' && i + 2 < raw.length() && Character.digit(raw.charAt(i + 1), 16) >= 0 && Character.digit(raw.charAt(i + 2), 16) >= 0) {
                bytes[length++] = (byte) Integer.parseInt(raw.substring(i + 1, i + 3), 16);
                i += 2;
            } else {
                byte[] encoded = String.valueOf(c).getBytes(StandardCharsets.UTF_8);
                if (length + encoded.length > bytes.length) {
                    bytes = java.util.Arrays.copyOf(bytes, bytes.length * 2 + encoded.length);
                }
                System.arraycopy(encoded, 0, bytes, length, encoded.length);
                length += encoded.length;
            }
        }
        return new String(bytes, 0, length, StandardCharsets.UTF_8);
    }

    private static final class Handler extends URLStreamHandler {
        @Override
        protected URLConnection openConnection(URL url) {
            return new Connection(url);
        }
    }

    private static final class Connection extends URLConnection {
        private Connection(URL url) {
            super(url);
        }

        @Override
        public void connect() {
            connected = true;
        }

        @Override
        public InputStream getInputStream() throws IOException {
            Path file = find(file(url));
            if (!Files.isRegularFile(file)) {
                throw new FileNotFoundException(file.toString());
            }
            if (file.getFileName().toString().toLowerCase(java.util.Locale.ROOT).endsWith(".fxml")) {
                String text = Files.readString(file, StandardCharsets.UTF_8);
                return new ByteArrayInputStream(LooseFxml.rewrite(text, false).text().getBytes(StandardCharsets.UTF_8));
            }
            return Files.newInputStream(file);
        }

        @Override
        public String getContentType() {
            String guessed = guessContentTypeFromName(url.getPath());
            return guessed != null ? guessed : "application/octet-stream";
        }
    }
}
