package wayfarer.gradle;

import java.lang.reflect.InvocationTargetException;
import java.lang.reflect.Method;
import java.lang.reflect.Modifier;
import java.util.ArrayList;
import java.util.List;
import java.util.function.Consumer;
import java.util.function.Supplier;

/** Has something done as a project's own scripts are run, by the project's lock. */
final class StateLock {
    private StateLock() {
    }

    /**
     * Once all projects are evaluated Gradle lets no one resolve what is a project's without its lock, and has no public way to ask for that.
     * Where a Gradle has not even the one that is known here nothing is tried: what came of it would be told as the build's.
     */
    static <T> T holding(Object project, Supplier<T> work) throws Exception {
        Object owner = KotlinCompiles.method(project, "getOwner") == null ? null : KotlinCompiles.get(project, "getOwner");
        if (owner != null) {
            for (Class<?> type : KotlinCompiles.types(owner.getClass())) {
                for (Method method : type.getMethods()) {
                    if (Modifier.isPublic(type.getModifiers()) && method.getName().equals("applyToMutableState") && method.getParameterCount() == 1
                            && method.getParameterTypes()[0] == Consumer.class) {
                        List<T> done = new ArrayList<>();
                        Consumer<Object> action = held -> done.add(work.get());
                        try {
                            method.invoke(owner, action);
                        } catch (InvocationTargetException failure) {
                            throw failure.getCause() instanceof Exception ? (Exception) failure.getCause() : failure;
                        }
                        if (done.isEmpty()) {
                            throw new KotlinCompiles.Unread("this Gradle did not do what it was asked with the project's lock");
                        }
                        return done.get(0);
                    }
                }
            }
        }
        throw new KotlinCompiles.Unread("this Gradle does not give a project's lock");
    }
}
