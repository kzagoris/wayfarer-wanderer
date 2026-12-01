package wayfarer.preview.samples;

/** A controller the preview must never make: making it fails the drawing. */
public final class ExplodingController {
    public ExplodingController() {
        throw new IllegalStateException("the preview made a controller");
    }

    public void boom() {
    }
}
