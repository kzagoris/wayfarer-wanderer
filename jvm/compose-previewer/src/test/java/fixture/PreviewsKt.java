package fixture;

import androidx.compose.foundation.BackgroundKt;
import androidx.compose.foundation.layout.SizeKt;
import androidx.compose.foundation.layout.SpacerKt;
import androidx.compose.runtime.Composer;
import androidx.compose.ui.Modifier;
import androidx.compose.ui.graphics.ColorKt;
import androidx.compose.ui.graphics.RectangleShapeKt;
import androidx.compose.ui.graphics.Shape;
import java.lang.reflect.InvocationTargetException;
import java.lang.reflect.Method;

/**
 * Previews as the Compose compiler leaves them on a Kotlin file's facade ({@code Previews.kt}): static methods taking the
 * composer and its change flags. Written in Java, so the tests need no Kotlin compiler; the modifiers whose names Kotlin
 * mangles (inline-class parameters) are called by those names.
 */
public final class PreviewsKt {
    private static final Method SIZE;
    private static final Method BACKGROUND;

    static {
        try {
            SIZE = SizeKt.class.getMethod("size-VpY3zN4", Modifier.class, float.class, float.class);
            BACKGROUND = BackgroundKt.class.getMethod("background-bw27NRU", Modifier.class, long.class, Shape.class);
        } catch (NoSuchMethodException missing) {
            throw new ExceptionInInitializerError(missing);
        }
    }

    private PreviewsKt() {
    }

    /** A red box of 40 × 20 dp. */
    public static void RedBox(Composer composer, int changed) {
        box(composer, 40, 20, 0xFFFF0000);
    }

    /** A blue box of 10 × 10 dp; private, as {@code private fun} previews are. */
    @SuppressWarnings("unused")
    private static void PrivateBox(Composer composer, int changed) {
        box(composer, 10, 10, 0xFF0000FF);
    }

    /** A box of 30 × 30 dp with nothing drawn in it. */
    public static void Clear(Composer composer, int changed) {
        try {
            SpacerKt.Spacer((Modifier) SIZE.invoke(null, Modifier.Companion, 30f, 30f), composer, 0);
        } catch (IllegalAccessException | InvocationTargetException error) {
            throw new IllegalStateException(error);
        }
    }

    /** A preview that fails as it composes. */
    public static void Broken(Composer composer, int changed) {
        throw new IllegalStateException("No workspaces to show");
    }

    /** A preview with a parameter (a {@code @PreviewParameter}), which is not drawn. */
    public static void Named(String name, Composer composer, int changed) {
        box(composer, 10, 10, 0xFF00FF00);
    }

    private static void box(Composer composer, float width, float height, int argb) {
        try {
            Modifier sized = (Modifier) SIZE.invoke(null, Modifier.Companion, width, height);
            Modifier filled = (Modifier) BACKGROUND.invoke(null, sized, ColorKt.Color(argb), RectangleShapeKt.getRectangleShape());
            SpacerKt.Spacer(filled, composer, 0);
        } catch (IllegalAccessException | InvocationTargetException error) {
            throw new IllegalStateException(error);
        }
    }
}
