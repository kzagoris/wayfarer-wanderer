package wayfarer.host;

import wayfarer.gradle.Redaction;

/** A failure in words the window can show: the outermost message that says something, without exception class names. */
public final class Problems {
    private Problems() {
    }

    public static String say(Throwable error) {
        String said = null;
        for (Throwable cause = error; cause != null; cause = cause.getCause() == cause ? null : cause.getCause()) {
            if (cause instanceof Problem problem) {
                // The window's words, but a wrapper's last lines may be in them.
                return Redaction.sure(problem.getMessage());
            }
            String message = cause.getMessage();
            if (said == null && message != null && !message.isBlank()) {
                said = message.strip();
            }
        }
        // The build's own words, which may have a secret of its.
        return said != null ? Redaction.of(said) : error.getClass().getSimpleName();
    }

    /** What the window can do something about in {@code error}; null for nothing. */
    static Protocol.Failure failure(Throwable error) {
        for (Throwable cause = error; cause != null; cause = cause.getCause() == cause ? null : cause.getCause()) {
            if (cause instanceof Problem problem) {
                return problem.failure;
            }
        }
        return null;
    }

    /** A failure whose message is already what the window should show. */
    public static class Problem extends RuntimeException {
        private static final long serialVersionUID = 1L;

        private final transient Protocol.Failure failure;

        public Problem(String message) {
            this(message, (Protocol.Failure) null);
        }

        Problem(String message, Protocol.Failure failure) {
            super(message);
            this.failure = failure;
        }

        public Problem(String message, Throwable cause) {
            super(message, cause);
            this.failure = Problems.failure(cause);
        }
    }
}
