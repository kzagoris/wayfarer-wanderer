package wayfarer.preview;

import androidx.compose.runtime.Composer;
import androidx.compose.ui.ImageComposeScene;
import androidx.compose.ui.unit.Density;
import androidx.compose.ui.unit.DensityKt;
import java.lang.reflect.InvocationTargetException;
import java.lang.reflect.Method;
import java.lang.reflect.Modifier;
import java.util.List;
import kotlin.Unit;
import kotlin.jvm.functions.Function2;
import kotlinx.coroutines.Dispatchers;
import org.jetbrains.skia.Data;
import org.jetbrains.skia.EncodedImageFormat;
import org.jetbrains.skia.Image;
import org.jetbrains.skia.Surface;

/**
 * Draws one {@code @Preview} function with the module's own Compose, offscreen, in an {@link ImageComposeScene}. The
 * function is the static method the Compose compiler made of it on its file's facade, taking the composer and its
 * change flags ({@code RowsDark(Composer, int)}); it is called from a composable content lambda written here in Java, so
 * the previewer needs no Compose compiler of its own. Its size is the content's own, measured without bounds first,
 * unless the preview names one (widthDp, heightDp); a side whose content cannot be measured without bounds (a lazy list)
 * takes the largest default. What is only in Kotlin's signatures (an inline class's mangled name, a default argument) is
 * looked up by reflection, so one jar draws with every Compose version from 1.6 on.
 */
final class ComposeRenderer implements Preview.Drawing<ComposeRequests.Request> {
    /** The largest side, in dp, of a preview that names none. */
    static final int DEFAULT_LARGEST_DP = 2000;

    /** How many frames are drawn while the content still changes (a resource loaded, an effect settling). */
    private static final int SETTLE_FRAMES = 8;

    private final ClassLoader classes = ComposeRenderer.class.getClassLoader();

    ComposeRenderer() {
        // Fonts and resources are read through AWT's toolkit where Compose looks for one: never a window here.
        System.setProperty("java.awt.headless", "true");
    }

    @Override
    public Wire.Reply draw(ComposeRequests.Request request) {
        double scale = request.scale();
        Method preview;
        try {
            preview = preview(request);
        } catch (ClassNotFoundException | NoSuchMethodException missing) {
            return Wire.Reply.error(request.sequence(), scale, missing.getMessage(), null, null);
        } catch (LinkageError | SecurityException | IllegalArgumentException error) {
            return Wire.Reply.error(request.sequence(), scale, request.className() + " did not load: " + message(error), null, null);
        }
        int largest = (int) Math.min(Wire.LARGEST, Math.ceil(DEFAULT_LARGEST_DP * scale));
        int width = request.widthDp() > 0 ? pixels(request.widthDp(), scale) : largest;
        int height = request.heightDp() > 0 ? pixels(request.heightDp(), scale) : largest;
        Density density = DensityKt.Density((float) scale, 1f);
        Function2<Composer, Integer, Unit> content = (composer, changed) -> {
            call(preview, composer);
            return Unit.INSTANCE;
        };
        try {
            if (request.widthDp() <= 0 || request.heightDp() <= 0) {
                ImageComposeScene measuring = new ImageComposeScene(width, height, density, Dispatchers.getUnconfined(), content);
                try {
                    long size = contentSize(measuring);
                    if (size != -1) {
                        width = request.widthDp() > 0 ? width : Math.max(1, Math.min(width, (int) (size >> 32)));
                        height = request.heightDp() > 0 ? height : Math.max(1, Math.min(height, (int) size));
                    }
                } finally {
                    measuring.close();
                }
            }
            ImageComposeScene scene = new ImageComposeScene(width, height, density, Dispatchers.getUnconfined(), content);
            try {
                Image image = scene.render(0);
                for (int frame = 1; frame < SETTLE_FRAMES && scene.hasInvalidations(); frame++) {
                    Thread.sleep(15);
                    image = scene.render(frame * 16_000_000L);
                }
                if (request.background() != null) {
                    image = behind(image, request.background().intValue());
                }
                return Wire.Reply.frame(request.sequence(), png(image), scale, List.of(), List.of());
            } finally {
                scene.close();
            }
        } catch (InterruptedException stopped) {
            Thread.currentThread().interrupt();
            return Wire.Reply.nothing(request.sequence(), scale, "The previewer was stopped");
        } catch (RuntimeException | LinkageError | StackOverflowError | ReflectiveOperationException error) {
            Throwable cause = thrown(error);
            cause.printStackTrace();
            return Wire.Reply.error(request.sequence(), scale, request.function() + " threw " + message(cause), null, null);
        }
    }

    /** The preview's method: static, on its class, taking only the composer and its change flags. */
    private Method preview(ComposeRequests.Request request) throws ClassNotFoundException, NoSuchMethodException {
        Class<?> holder;
        try {
            holder = Class.forName(request.className(), true, classes);
        } catch (ClassNotFoundException missing) {
            throw new ClassNotFoundException(request.className() + " is not among the module's built classes: build it, or save the file");
        }
        boolean named = false;
        for (Method method : holder.getDeclaredMethods()) {
            if (!method.getName().equals(request.function())) {
                continue;
            }
            named = true;
            Class<?>[] parameters = method.getParameterTypes();
            if (Modifier.isStatic(method.getModifiers()) && parameters.length == 2
                    && parameters[0] == Composer.class && parameters[1] == int.class) {
                method.setAccessible(true);
                return method;
            }
        }
        throw new NoSuchMethodException(named
                ? request.function() + " takes parameters or is not @Composable: only previews without parameters are drawn"
                : request.function() + " is not in " + request.className() + ": build the module, or save the file");
    }

    /** Calls the preview inside the composition; what it throws goes out unwrapped. */
    private static void call(Method preview, Composer composer) {
        try {
            preview.invoke(null, composer, 0);
        } catch (InvocationTargetException thrown) {
            Throwable cause = thrown.getCause();
            if (cause instanceof RuntimeException runtime) {
                throw runtime;
            }
            if (cause instanceof Error error) {
                throw error;
            }
            throw new IllegalStateException(cause);
        } catch (IllegalAccessException refused) {
            throw new IllegalStateException(refused);
        }
    }

    /** The content's size measured without bounds, packed as Compose's IntSize (width high, height low); -1 where a
     * lazy layout cannot be measured so or this Compose has no such measure. */
    private static long contentSize(ImageComposeScene scene) throws IllegalAccessException {
        for (Method method : ImageComposeScene.class.getMethods()) {
            if (method.getName().startsWith("calculateContentSize") && method.getParameterCount() == 0
                    && method.getReturnType() == long.class) {
                try {
                    return (long) method.invoke(scene);
                } catch (InvocationTargetException unbounded) {
                    return -1;
                }
            }
        }
        return -1;
    }

    /** The image drawn over a colour (ARGB). */
    private static Image behind(Image image, int argb) {
        Surface surface = Surface.Companion.makeRasterN32Premul(image.getWidth(), image.getHeight());
        try {
            surface.getCanvas().clear(argb);
            surface.getCanvas().drawImage(image, 0f, 0f);
            return surface.makeImageSnapshot();
        } finally {
            surface.close();
        }
    }

    /** The image as a PNG, through whichever of Skia's encodeToData this Skiko has (format, quality, compression). */
    private static byte[] png(Image image) throws ReflectiveOperationException {
        for (Method method : Image.class.getMethods()) {
            Class<?>[] parameters = method.getParameterTypes();
            if (!method.getName().equals("encodeToData") || Modifier.isStatic(method.getModifiers()) || parameters.length == 0
                    || parameters[0] != EncodedImageFormat.class) {
                continue;
            }
            Object[] arguments = new Object[parameters.length];
            arguments[0] = EncodedImageFormat.PNG;
            boolean ints = true;
            for (int i = 1; i < parameters.length; i++) {
                ints &= parameters[i] == int.class;
                arguments[i] = i == 1 ? 100 : 6;
            }
            if (!ints) {
                continue;
            }
            if (method.invoke(image, arguments) instanceof Data data) {
                return data.getBytes();
            }
            throw new IllegalStateException("Skia could not encode the preview as a PNG");
        }
        throw new NoSuchMethodException("This Skiko has no Image.encodeToData");
    }

    private static int pixels(double dp, double scale) {
        return (int) Math.max(1, Math.min(Wire.LARGEST, Math.ceil(dp * scale)));
    }

    /** What was really thrown under reflection's and Compose's wrappers. */
    private static Throwable thrown(Throwable error) {
        Throwable cause = error;
        while ((cause instanceof InvocationTargetException || cause.getClass() == IllegalStateException.class && cause.getMessage() == null)
                && cause.getCause() != null && cause.getCause() != cause) {
            cause = cause.getCause();
        }
        return cause;
    }

    private static String message(Throwable error) {
        String words = error.getMessage();
        return words == null || words.isBlank() ? error.getClass().getSimpleName() : error.getClass().getSimpleName() + ": " + words;
    }
}
