package wayfarer.jdtls;

import java.io.File;
import java.lang.reflect.Method;
import java.util.ArrayList;
import java.util.HashMap;
import java.util.HashSet;
import java.util.LinkedHashMap;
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
 * ({@code compileOnly(project(":core"))}), and knows one whose test output a module's tests name only as a folder of
 * classes. Wayfarer names the modules each module uses here: those its classpath lacks are added to it, and those whose
 * tests it uses have their test classes, as JDT LS compiles them, added for its own tests. Calling again replaces every entry this handler added before.
 */
public final class ModuleReferences implements IDelegateCommandHandler {
    public static final String COMMAND = "wayfarer.moduleReferences";
    private static final String MARKER = "wayfarer.moduleReference";

    /** Arguments go by threes, a module's root, the root of one it uses, and "main" or "test" for which code of it;
     * answers the roots no project has yet. */
    @Override
    public Object executeCommand(String commandId, List<Object> arguments, IProgressMonitor monitor) throws Exception {
        if (!COMMAND.equals(commandId)) throw new UnsupportedOperationException(commandId);
        Map<String, IProject> projects = new HashMap<>();
        for (IProject project : ResourcesPlugin.getWorkspace().getRoot().getProjects())
            if (project.isOpen() && project.hasNature(JavaCore.NATURE_ID) && project.getLocation() != null)
                projects.put(canonical(project.getLocation().toOSString()), project);

        Map<IProject, Set<IPath>> wanted = new HashMap<>();
        Map<IProject, Set<IPath>> wantedTests = new HashMap<>();
        Set<String> missing = new LinkedHashSet<>();
        for (int i = 0; i + 2 < arguments.size(); i += 3) {
            String from = canonical(text(arguments.get(i)));
            String to = canonical(text(arguments.get(i + 1)));
            if (!projects.containsKey(from)) missing.add(from);
            else if (!projects.containsKey(to)) missing.add(to);
            else ("test".equals(text(arguments.get(i + 2))) ? wantedTests : wanted).computeIfAbsent(projects.get(from), key -> new LinkedHashSet<>()).add(projects.get(to).getFullPath());
        }

        for (IProject project : projects.values()) {
            IJavaProject java = JavaCore.create(project);
            List<IClasspathEntry> entries = new ArrayList<>();
            Set<IClasspathEntry> before = new HashSet<>();
            Set<IPath> named = new HashSet<>();
            for (IClasspathEntry entry : java.getRawClasspath()) {
                if (isOurs(entry)) {
                    before.add(entry);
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
            Set<IPath> tests = new LinkedHashSet<>(wantedTests.getOrDefault(project, Set.of()));
            tests.remove(project.getFullPath());
            List<IClasspathEntry> ours = new ArrayList<>();
            for (IPath path : added)
                ours.add(project(path, IClasspathAttribute.WITHOUT_TEST_CODE));
            for (IPath path : tests) {
                // JDT keeps one entry a project: one for the tests alone would hide from main code the one it has.
                if (named.contains(path) || added.contains(path)) ours.addAll(testClasses(path));
                else ours.add(project(path, IClasspathAttribute.TEST));
            }
            if (new HashSet<>(ours).equals(before)) continue;
            // First: the container may name Gradle's own test output, as a build left it.
            entries.addAll(0, ours);
            java.setRawClasspath(entries.toArray(IClasspathEntry[]::new), monitor);
        }
        return new ArrayList<>(missing);
    }

    private static IClasspathEntry project(IPath path, String flag) {
        return JavaCore.newProjectEntry(path, new IAccessRule[0], true, attributes(flag), false);
    }

    /** The folders JDT LS compiles a project's test sources into, each with the first of those sources attached. */
    private static List<IClasspathEntry> testClasses(IPath path) throws Exception {
        IJavaProject used = JavaCore.create(ResourcesPlugin.getWorkspace().getRoot().getProject(path.lastSegment()));
        Map<IPath, IPath> sources = new LinkedHashMap<>();
        for (IClasspathEntry entry : used.getRawClasspath()) {
            if (entry.getEntryKind() != IClasspathEntry.CPE_SOURCE || !entry.isTest()) continue;
            IPath output = entry.getOutputLocation() != null ? entry.getOutputLocation() : used.getOutputLocation();
            sources.putIfAbsent(output, entry.getPath());
        }
        List<IClasspathEntry> folders = new ArrayList<>();
        sources.forEach((output, source) -> folders.add(
            JavaCore.newLibraryEntry(output, source, null, new IAccessRule[0], attributes(IClasspathAttribute.TEST), false)));
        return folders;
    }

    private static IClasspathAttribute[] attributes(String flag) {
        return new IClasspathAttribute[] { JavaCore.newClasspathAttribute(MARKER, "true"), JavaCore.newClasspathAttribute(flag, "true") };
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
