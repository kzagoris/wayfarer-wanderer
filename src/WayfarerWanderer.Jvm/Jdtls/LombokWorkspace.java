package wayfarer.jdtls;

import java.util.List;
import org.osgi.framework.Bundle;
import org.osgi.framework.BundleActivator;
import org.osgi.framework.BundleContext;
import org.osgi.framework.ServiceRegistration;
import org.osgi.framework.hooks.weaving.WeavingHook;

/**
 * Lets Lombok find a project's lombok.config. It looks for one upward from the source file, whose place on disk it asks
 * Eclipse's workspace for; but it runs with the classes of the compiler's own bundle, which has neither the workspace's nor
 * the paths it takes, and after one failure it never asks again. Every log field a lombok.config renames was then an error.
 * Lombok may ask as soon as a file is compiled, so the bundle is given both packages as this one starts, before there is a
 * project: a hook can add them only to a class being loaded, so one the server has no other use for is loaded.
 */
public final class LombokWorkspace implements BundleActivator {
    private static final String COMPILER = "org.eclipse.jdt.core.compiler.batch";
    private static final String UNUSED = "org.eclipse.jdt.internal.compiler.batch.Main";
    /** IPath is in the part of its package that org.eclipse.equinox.common has, which only the attribute names. */
    private static final List<String> PACKAGES = List.of("org.eclipse.core.resources", "org.eclipse.core.runtime;common=split");

    @Override
    public void start(BundleContext context) {
        WeavingHook hook = loaded -> {
            if (COMPILER.equals(loaded.getBundleWiring().getBundle().getSymbolicName()) && UNUSED.equals(loaded.getClassName())) {
                loaded.getDynamicImports().addAll(PACKAGES);
            }
        };
        ServiceRegistration<WeavingHook> registered = context.registerService(WeavingHook.class, hook, null);
        try {
            for (Bundle bundle : context.getBundles()) {
                if (COMPILER.equals(bundle.getSymbolicName())) {
                    bundle.loadClass(UNUSED);
                }
            }
        } catch (ClassNotFoundException | LinkageError other) {
            // A server whose compiler is put together otherwise: Lombok is as it was, and the projects do not need this.
        } finally {
            registered.unregister();
        }
    }

    @Override
    public void stop(BundleContext context) {
    }
}
