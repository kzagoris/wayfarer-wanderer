package wayfarer.jdtls;

import java.io.File;
import java.lang.reflect.Method;
import java.util.ArrayList;
import java.util.HashMap;
import java.util.HashSet;
import java.util.LinkedHashSet;
import java.util.List;
import java.util.Map;
import java.util.Set;

import org.eclipse.core.resources.IProject;
import org.eclipse.core.resources.ResourcesPlugin;
import org.eclipse.core.runtime.IPath;
import org.eclipse.core.runtime.IProgressMonitor;
import org.eclipse.jdt.core.IAccessRule;
import org.eclipse.jdt.core.IClasspathAttribute;
import org.eclipse.jdt.core.IClasspathContainer;
import org.eclipse.jdt.core.IClasspathEntry;
import org.eclipse.jdt.core.IJavaProject;
import org.eclipse.jdt.core.JavaCore;
import org.eclipse.jdt.ls.core.internal.IDelegateCommandHandler;

/**
 * Gradle's Eclipse model, which Buildship imports, leaves out a project a module only compiles against
 * ({@code compileOnly(project(":core"))}). Wayfarer names the modules each module compiles against here, and those its
 * classpath lacks are added to it. Calling again replaces every entry this handler added before.
 */
public final class ModuleReferences implements IDelegateCommandHandler {
    public static final String COMMAND = "wayfarer.moduleReferences";
    private static final String MARKER = "wayfarer.moduleReference";

    /** Arguments alternate a module's root and the root of one it compiles against; answers the roots no project has yet. */
    @Override
    public Object executeCommand(String commandId, List<Object> arguments, IProgressMonitor monitor) throws Exception {
        if (!COMMAND.equals(commandId)) throw new UnsupportedOperationException(commandId);
        Map<String, IProject> projects = new HashMap<>();
        for (IProject project : ResourcesPlugin.getWorkspace().getRoot().getProjects())
            if (project.isOpen() && project.hasNature(JavaCore.NATURE_ID) && project.getLocation() != null)
                projects.put(canonical(project.getLocation().toOSString()), project);

        Map<IProject, Set<IPath>> wanted = new HashMap<>();
        Set<String> missing = new LinkedHashSet<>();
        for (int i = 0; i + 1 < arguments.size(); i += 2) {
            String from = canonical(text(arguments.get(i)));
            String to = canonical(text(arguments.get(i + 1)));
            if (!projects.containsKey(from)) missing.add(from);
            else if (!projects.containsKey(to)) missing.add(to);
            else wanted.computeIfAbsent(projects.get(from), key -> new LinkedHashSet<>()).add(projects.get(to).getFullPath());
        }

        for (IProject project : projects.values()) {
            IJavaProject java = JavaCore.create(project);
            List<IClasspathEntry> entries = new ArrayList<>();
            Set<IPath> before = new HashSet<>();
            Set<IPath> named = new HashSet<>();
            for (IClasspathEntry entry : java.getRawClasspath()) {
                if (isOurs(entry)) {
                    before.add(entry.getPath());
                    continue;
                }
                entries.add(entry);
                addProjects(named, entry);
                if (entry.getEntryKind() == IClasspathEntry.CPE_CONTAINER) {
                    IClasspathContainer container = JavaCore.getClasspathContainer(entry.getPath(), java);
                    if (container != null)
                        for (IClasspathEntry inside : container.getClasspathEntries()) addProjects(named, inside);
                }
            }
            Set<IPath> added = new LinkedHashSet<>(wanted.getOrDefault(project, Set.of()));
            added.removeAll(named);
            added.remove(project.getFullPath());
            if (added.equals(before)) continue;
            IClasspathAttribute[] attributes = {
                JavaCore.newClasspathAttribute(MARKER, "true"),
                JavaCore.newClasspathAttribute(IClasspathAttribute.WITHOUT_TEST_CODE, "true"),
            };
            for (IPath path : added)
                entries.add(JavaCore.newProjectEntry(path, new IAccessRule[0], true, attributes, false));
            java.setRawClasspath(entries.toArray(IClasspathEntry[]::new), monitor);
        }
        return new ArrayList<>(missing);
    }

    private static void addProjects(Set<IPath> named, IClasspathEntry entry) {
        if (entry.getEntryKind() == IClasspathEntry.CPE_PROJECT) named.add(entry.getPath());
    }

    private static boolean isOurs(IClasspathEntry entry) {
        for (IClasspathAttribute attribute : entry.getExtraAttributes())
            if (MARKER.equals(attribute.getName())) return true;
        return false;
    }

    private static String canonical(String path) throws java.io.IOException {
        return new File(path).getCanonicalPath();
    }

    // JDT LS hands over strings as Gson JSON primitives; read them without a compile-time Gson dependency.
    private static String text(Object value) throws Exception {
        if (value instanceof String s) return s;
        Method read = value.getClass().getMethod("getAsString");
        return (String) read.invoke(value);
    }
}
