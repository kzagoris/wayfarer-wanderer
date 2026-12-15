package wayfarer.jdtls;

import java.io.BufferedReader;
import java.io.File;
import java.io.IOException;
import java.nio.charset.StandardCharsets;
import java.nio.file.FileVisitResult;
import java.nio.file.Files;
import java.nio.file.Path;
import java.nio.file.SimpleFileVisitor;
import java.nio.file.attribute.BasicFileAttributes;
import java.util.ArrayList;
import java.util.List;
import java.util.regex.Matcher;
import java.util.regex.Pattern;

import org.eclipse.core.resources.IFolder;
import org.eclipse.core.resources.IProject;
import org.eclipse.core.resources.IResource;
import org.eclipse.core.resources.ResourcesPlugin;
import org.eclipse.core.runtime.CoreException;
import org.eclipse.core.runtime.IPath;
import org.eclipse.core.runtime.IProgressMonitor;
import org.eclipse.jdt.core.IClasspathAttribute;
import org.eclipse.jdt.core.IClasspathEntry;
import org.eclipse.jdt.core.IJavaProject;
import org.eclipse.jdt.core.JavaCore;
import org.eclipse.jdt.ls.core.internal.IDelegateCommandHandler;

/**
 * A Maven plugin m2e does not run (Dubbo's own, for its .proto files) writes sources under target/generated-sources and
 * names their folder only to the Maven that runs it, so every class of them is missing. The folders Maven has compiled
 * are source folders here too: as a project is imported ({@link OwnOutput}), and after each build, which is when Wayfarer
 * sends this command. Calling again drops those this handler added that are gone.
 */
public final class GeneratedSources implements IDelegateCommandHandler {
    public static final String COMMAND = "wayfarer.generatedSources";
    private static final String MARKER = "wayfarer.generatedSources";
    private static final String MAVEN_NATURE = "org.eclipse.m2e.core.maven2Nature";
    private static final Pattern PACKAGE = Pattern.compile("^\\s*package\\s+([\\w.]+)\\s*;");

    /** Takes no arguments; answers the names of the projects whose source folders changed. */
    @Override
    public Object executeCommand(String commandId, List<Object> arguments, IProgressMonitor monitor) throws Exception {
        if (!COMMAND.equals(commandId)) throw new UnsupportedOperationException(commandId);
        List<String> changed = new ArrayList<>();
        for (IProject project : ResourcesPlugin.getWorkspace().getRoot().getProjects()) {
            if (!project.isOpen() || !project.hasNature(JavaCore.NATURE_ID) || !project.hasNature(MAVEN_NATURE) || project.getLocation() == null) continue;
            IJavaProject java = JavaCore.create(project);
            IPath main = java.getOutputLocation();
            if (main.segmentCount() < 3) continue;
            // What a build wrote is new to the server, in the folders it has already too.
            for (String folder : List.of("generated-sources", "generated-test-sources")) {
                IFolder generated = project.getFolder(main.removeFirstSegments(1).removeLastSegments(1).append(folder));
                if (generated.getLocation().toFile().isDirectory() || generated.exists()) generated.refreshLocal(IResource.DEPTH_INFINITE, monitor);
            }
            List<IClasspathEntry> entries = new ArrayList<>();
            List<IPath> taken = new ArrayList<>();
            List<IPath> before = new ArrayList<>();
            for (IClasspathEntry entry : java.getRawClasspath()) {
                if (isOurs(entry)) {
                    before.add(entry.getPath());
                    continue;
                }
                entries.add(entry);
                if (entry.getEntryKind() == IClasspathEntry.CPE_SOURCE) taken.add(entry.getPath());
            }
            List<IPath> now = new ArrayList<>();
            for (boolean test : new boolean[] { false, true }) {
                for (IPath root : roots(project, main, test, taken)) {
                    now.add(root);
                    entries.add(JavaCore.newSourceEntry(root, null, null, OwnOutput.own(test ? testOutput(main) : main), attributes(test)));
                }
            }
            if (now.equals(before)) continue;
            java.setRawClasspath(entries.toArray(IClasspathEntry[]::new), monitor);
            changed.add(project.getName());
        }
        return changed;
    }

    /**
     * The source folders under the project's generated sources that Maven has compiled, as workspace paths: each the
     * folder its files' packages start from. One that overlaps a folder in {@code taken} is left out, and the annotation
     * processors' own, which m2e knows.
     */
    static List<IPath> roots(IProject project, IPath main, boolean test, List<IPath> taken) throws CoreException {
        IPath target = main.removeLastSegments(1).removeFirstSegments(1);
        Path home = project.getLocation().toFile().toPath();
        Path generated = home.resolve(target.append(test ? "generated-test-sources" : "generated-sources").toOSString());
        Path classes = home.resolve((test ? testOutput(main) : main).removeFirstSegments(1).toOSString());
        List<IPath> roots = new ArrayList<>();
        File[] folders = generated.toFile().listFiles(File::isDirectory);
        if (folders == null) return roots;
        for (File folder : folders) {
            if (folder.getName().equals("annotations") || folder.getName().equals("test-annotations")) continue;
            List<Path> found = new ArrayList<>();
            try {
                Files.walkFileTree(folder.toPath(), new SimpleFileVisitor<>() {
                    @Override
                    public FileVisitResult preVisitDirectory(Path at, BasicFileAttributes attributes) {
                        return found.contains(at) ? FileVisitResult.SKIP_SUBTREE : FileVisitResult.CONTINUE;
                    }

                    @Override
                    public FileVisitResult visitFile(Path file, BasicFileAttributes attributes) throws IOException {
                        Path root = compiledFrom(file, classes);
                        if (root == null || !root.startsWith(folder.toPath())) return FileVisitResult.CONTINUE;
                        found.removeIf(inner -> inner.startsWith(root));
                        if (found.stream().noneMatch(root::startsWith)) found.add(root);
                        return FileVisitResult.CONTINUE;
                    }

                    @Override
                    public FileVisitResult visitFileFailed(Path file, IOException unreadable) {
                        return FileVisitResult.CONTINUE;
                    }
                });
            } catch (IOException unreadable) {
                continue;
            }
            for (Path root : found) {
                IPath path = project.getFullPath().append(org.eclipse.core.runtime.Path.fromOSString(home.relativize(root).toString()));
                if (taken.stream().noneMatch(other -> other.isPrefixOf(path) || path.isPrefixOf(other))) roots.add(path);
            }
        }
        roots.sort((a, b) -> a.toString().compareTo(b.toString()));
        return roots;
    }

    /** The folder a Java file's package starts from, where the class Maven compiled of it is there; else null. */
    private static Path compiledFrom(Path file, Path classes) {
        String name = file.getFileName().toString();
        if (!name.endsWith(".java") || name.equals("module-info.java") || name.equals("package-info.java")) return null;
        Path inPackage = Path.of("");
        try (BufferedReader lines = Files.newBufferedReader(file, StandardCharsets.ISO_8859_1)) {
            for (String line = lines.readLine(); line != null; line = lines.readLine()) {
                Matcher declared = PACKAGE.matcher(line);
                if (declared.find()) {
                    inPackage = Path.of(declared.group(1).replace('.', File.separatorChar));
                    break;
                }
            }
        } catch (IOException unreadable) {
            return null;
        }
        if (!Files.isRegularFile(classes.resolve(inPackage).resolve(name.substring(0, name.length() - 5) + ".class"))) return null;
        Path folder = file.getParent();
        if (inPackage.toString().isEmpty()) return folder;
        if (!folder.endsWith(inPackage)) return null;
        for (int i = 0; i < inPackage.getNameCount(); i++) folder = folder.getParent();
        return folder;
    }

    /** Maven's test output, beside its main one. */
    static IPath testOutput(IPath main) {
        return main.removeLastSegments(1).append("test-classes");
    }

    private static IClasspathAttribute[] attributes(boolean test) {
        List<IClasspathAttribute> attributes = new ArrayList<>(List.of(
            JavaCore.newClasspathAttribute(MARKER, "true"),
            JavaCore.newClasspathAttribute(IClasspathAttribute.OPTIONAL, "true"),
            JavaCore.newClasspathAttribute(IClasspathAttribute.IGNORE_OPTIONAL_PROBLEMS, "true")));
        if (test) attributes.add(JavaCore.newClasspathAttribute(IClasspathAttribute.TEST, "true"));
        return attributes.toArray(IClasspathAttribute[]::new);
    }

    private static boolean isOurs(IClasspathEntry entry) {
        for (IClasspathAttribute attribute : entry.getExtraAttributes())
            if (MARKER.equals(attribute.getName())) return true;
        return false;
    }
}
