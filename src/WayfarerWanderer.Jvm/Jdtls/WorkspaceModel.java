package wayfarer.jdtls;

import com.google.gson.Gson;
import com.google.gson.JsonPrimitive;
import java.io.File;
import java.io.IOException;
import java.net.URI;
import java.nio.charset.Charset;
import java.nio.file.Files;
import java.nio.file.Path;
import java.util.ArrayList;
import java.util.Arrays;
import java.util.HashMap;
import java.util.HashSet;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;
import java.util.Objects;
import java.util.Set;
import org.eclipse.core.resources.ICommand;
import org.eclipse.core.resources.IFolder;
import org.eclipse.core.resources.IProject;
import org.eclipse.core.resources.IProjectDescription;
import org.eclipse.core.resources.IResource;
import org.eclipse.core.resources.IWorkspace;
import org.eclipse.core.resources.IWorkspaceRoot;
import org.eclipse.core.resources.ResourcesPlugin;
import org.eclipse.core.runtime.CoreException;
import org.eclipse.core.runtime.IPath;
import org.eclipse.core.runtime.IProgressMonitor;
import org.eclipse.core.runtime.IStatus;
import org.eclipse.core.runtime.Platform;
import org.eclipse.core.runtime.Status;
import org.eclipse.jdt.apt.core.util.AptConfig;
import org.eclipse.jdt.apt.core.util.IFactoryPath;
import org.eclipse.jdt.core.IAccessRule;
import org.eclipse.jdt.core.IClasspathAttribute;
import org.eclipse.jdt.core.IClasspathEntry;
import org.eclipse.jdt.core.IJavaElement;
import org.eclipse.jdt.core.IJavaProject;
import org.eclipse.jdt.core.JavaCore;
import org.eclipse.jdt.launching.IVMInstall;
import org.eclipse.jdt.launching.IVMInstall2;
import org.eclipse.jdt.launching.IVMInstallType;
import org.eclipse.jdt.launching.JavaRuntime;
import org.eclipse.jdt.launching.VMStandin;
import org.eclipse.jdt.ls.core.internal.IDelegateCommandHandler;
import org.eclipse.jdt.ls.core.internal.ProjectUtils;

/**
 * Makes the server's projects what Wayfarer's own import of the build says they are, in place of what m2e and Buildship
 * would make of reading it again. Each source set is a project in the server's workspace, its sources linked folders, so
 * nothing the server writes (metadata, classes, generated sources) is ever in the user's tree.
 *
 * <p>The command's argument is the file the model is in. It answers {@link Applied}. A model older than the one applied is
 * left alone, and one that cannot be read changes nothing.
 */
public final class WorkspaceModel implements IDelegateCommandHandler {
    public static final String COMMAND = "wayfarer.applyWorkspaceModel";

    private static final String VM_TYPE = "org.eclipse.jdt.internal.debug.ui.launcher.StandardVMType";
    private static final String OUTPUT = "bin";
    private static final String GENERATED = "generated";
    private static final IAccessRule[] OPEN = {JavaCore.newAccessRule(IPath.fromPortableString("**/*"), IAccessRule.K_ACCESSIBLE)};
    private static final IAccessRule[] CLOSED = {JavaCore.newAccessRule(IPath.fromPortableString("**/*"), IAccessRule.K_NON_ACCESSIBLE)};

    // Read and written under the workspace's rule.
    private static String session;
    private static long revision;

    record Model(long revision, String session, List<Project> projects) {
    }

    record Project(String name, String set, String module, String moduleRoot, boolean test, List<Root> roots, List<Entry> entries, String jdk,
            Integer level, boolean release, boolean preview, boolean parameters, String encoding, boolean modular, List<String> addExports,
            List<String> addReads, Processing processing) {
    }

    record Root(String path, List<String> includes, List<String> excludes, boolean generated, boolean shared) {
    }

    record Entry(String project, String path, String sources, boolean closed, boolean module) {
    }

    record Processing(List<String> path, List<String> processors, Map<String, String> options) {
    }

    /** What came of it: the revision now applied, the newest Java the server compiles, and each project. */
    record Applied(long revision, String newestJava, int created, int changed, int removed, long milliseconds, List<State> projects) {
    }

    /** A project as it now stands: where it lies, the JDK it resolved, how many of its roots and libraries it has, and what went wrong. */
    record State(String name, String location, String jdk, int roots, int libraries, List<String> problems) {
    }

    @Override
    public Object executeCommand(String command, List<Object> arguments, IProgressMonitor monitor) throws Exception {
        if (!COMMAND.equals(command)) {
            throw new UnsupportedOperationException(command);
        }
        Path file = Path.of(text(arguments.get(0)));
        IWorkspace workspace = ResourcesPlugin.getWorkspace();
        Applied[] applied = new Applied[1];
        workspace.run(inside -> applied[0] = apply(file, inside), workspace.getRoot(), IWorkspace.AVOID_UPDATE, monitor);
        // A file open in the editor keeps the problems it had until it is looked at again.
        ProjectUtils.refreshDiagnostics(monitor);
        return applied[0];
    }

    private static Applied apply(Path file, IProgressMonitor monitor) throws CoreException {
        long began = System.currentTimeMillis();
        Model model = read(file);
        IWorkspaceRoot root = ResourcesPlugin.getWorkspace().getRoot();
        if (model.session().equals(session) && model.revision() <= revision) {
            return new Applied(revision, JavaCore.latestSupportedJavaVersion(), 0, 0, 0, 0, states(root, model, Map.of()));
        }
        Map<String, List<String>> problems = new HashMap<>();
        Map<String, IVMInstall> jdks = jdks(model, problems);
        int created = 0;
        int changed = 0;
        for (Project project : model.projects()) {
            created += create(root.getProject(project.name()), monitor) ? 1 : 0;
        }
        List<IJavaElement> stands = new ArrayList<>();
        for (Project project : model.projects()) {
            IJavaProject java = JavaCore.create(root.getProject(project.name()));
            try {
                changed += configure(java, project, jdks.get(project.jdk()), problems, monitor) ? 1 : 0;
            } catch (CoreException failure) {
                // The others stand; this one keeps the classpath it had.
                say(problems, project.name(), failure.getStatus().getMessage());
                Platform.getLog(WorkspaceModel.class).log(failure.getStatus());
            }
            stands.add(java);
        }
        // Only now: until here every project an earlier model made could still answer.
        Set<String> wanted = new HashSet<>(model.projects().stream().map(Project::name).toList());
        int removed = 0;
        for (IProject old : root.getProjects()) {
            if (!wanted.contains(old.getName()) && (!old.isOpen() || old.hasNature(WayfarerNature.ID) || !ownsFolder(old))) {
                drop(old, monitor);
                removed++;
            }
        }
        // A jar rewritten where it was (a snapshot version, a module's own) is read again.
        JavaCore.create(root).refreshExternalArchives(stands.toArray(IJavaElement[]::new), monitor);
        session = model.session();
        revision = model.revision();
        return new Applied(revision, JavaCore.latestSupportedJavaVersion(), created, changed, removed, System.currentTimeMillis() - began,
                states(root, model, problems));
    }

    private static Model read(Path file) throws CoreException {
        try {
            Model model = new Gson().fromJson(Files.readString(file), Model.class);
            if (model == null || model.session() == null || model.projects() == null
                    || model.projects().stream().anyMatch(p -> p == null || p.name() == null || p.roots() == null || p.entries() == null)) {
                throw new IOException("the workspace model in " + file + " is not whole");
            }
            return model;
        } catch (IOException | RuntimeException unreadable) {
            throw new CoreException(new Status(IStatus.ERROR, WorkspaceModel.class, "Wayfarer's workspace model does not read: " + unreadable.getMessage(), unreadable));
        }
    }

    private static boolean create(IProject project, IProgressMonitor monitor) throws CoreException {
        if (project.exists()) {
            if (!project.isOpen()) {
                project.open(monitor);
            }
            if (project.hasNature(WayfarerNature.ID) && project.hasNature(JavaCore.NATURE_ID)) {
                return false;
            }
            drop(project, monitor);
        }
        IProjectDescription description = project.getWorkspace().newProjectDescription(project.getName());
        description.setNatureIds(new String[] {JavaCore.NATURE_ID, WayfarerNature.ID});
        ICommand builder = description.newCommand();
        builder.setBuilderName(JavaCore.BUILDER_ID);
        description.setBuildSpec(new ICommand[] {builder});
        project.create(description, monitor);
        project.open(monitor);
        return true;
    }

    /** Takes a project out, and its folder only where the server made it: one another importer left here lies in the user's
     * tree, with the sources it is of. */
    private static void drop(IProject project, IProgressMonitor monitor) throws CoreException {
        project.delete(ownsFolder(project), true, monitor);
    }

    private static boolean ownsFolder(IProject project) {
        IPath location = project.getLocation();
        return location != null && project.getWorkspace().getRoot().getLocation().isPrefixOf(location);
    }

    private static boolean configure(IJavaProject java, Project model, IVMInstall jdk, Map<String, List<String>> problems, IProgressMonitor monitor)
            throws CoreException {
        IProject project = java.getProject();
        List<IClasspathEntry> classpath = new ArrayList<>();
        Set<IFolder> links = new HashSet<>();
        Map<String, Integer> numbered = new HashMap<>();
        for (Root root : model.roots()) {
            IFolder link = link(project, root, numbered, monitor);
            links.add(link);
            List<IClasspathAttribute> attributes = new ArrayList<>(List.of(attribute(IClasspathAttribute.OPTIONAL, "true")));
            if (root.generated()) {
                attributes.add(attribute(IClasspathAttribute.IGNORE_OPTIONAL_PROBLEMS, "true"));
            }
            classpath.add(JavaCore.newSourceEntry(link.getFullPath(), patterns(root.includes()), patterns(root.excludes()), null,
                    attributes.toArray(IClasspathAttribute[]::new)));
        }
        for (Entry entry : model.entries()) {
            IClasspathAttribute[] module = entry.module() ? new IClasspathAttribute[] {attribute(IClasspathAttribute.MODULE, "true")} : new IClasspathAttribute[0];
            IAccessRule[] rules = entry.closed() ? CLOSED : new IAccessRule[0];
            if (entry.project() != null) {
                classpath.add(JavaCore.newProjectEntry(project.getWorkspace().getRoot().getProject(entry.project()).getFullPath(), rules, false, module, false));
            } else {
                classpath.add(JavaCore.newLibraryEntry(IPath.fromOSString(entry.path()), entry.sources() == null ? null : IPath.fromOSString(entry.sources()),
                        null, rules, module, false));
            }
        }
        classpath.add(jre(model, jdk));

        boolean changed = options(java, model, jdk);
        changed |= encoding(project, model, problems, monitor);
        changed |= processing(java, model, classpath);
        IClasspathEntry[] entries = classpath.toArray(IClasspathEntry[]::new);
        IPath output = project.getFullPath().append(OUTPUT);
        if (!Arrays.equals(entries, java.getRawClasspath()) || !output.equals(java.getOutputLocation())) {
            java.setRawClasspath(entries, output, monitor);
            changed = true;
        }
        unlink(project, project.members(), links, monitor);
        return changed;
    }

    /**
     * A source root's folder in the project. One whose files another project owns lies deeper: the server gives a file found
     * in two projects to the one that has it at the shorter path. What changed on disk since is read either way.
     */
    private static IFolder link(IProject project, Root root, Map<String, Integer> numbered, IProgressMonitor monitor) throws CoreException {
        File folder = new File(root.path());
        String name = folder.getName().isEmpty() ? "src" : folder.getName();
        String parent = root.shared() ? "shared/of" : "src";
        int number = numbered.merge(parent, 1, Integer::sum);
        // Every one at the same depth, whose name says which it is; its number keeps two src/main/java apart.
        IFolder link = project.getFolder(parent + "-" + number + "-" + name);
        if (root.shared()) {
            IFolder shared = project.getFolder("shared");
            if (!shared.exists()) {
                shared.create(IResource.FORCE | IResource.DERIVED, true, monitor);
            }
        }
        URI location = folder.toURI();
        if (link.isLinked() && folder.equals(link.getLocation() == null ? null : link.getLocation().toFile())) {
            link.refreshLocal(IResource.DEPTH_INFINITE, monitor);
        } else {
            link.createLink(location, IResource.REPLACE | IResource.ALLOW_MISSING_LOCAL, monitor);
        }
        return link;
    }

    /** Takes out the links of roots the set no longer has, which would go on claiming their files. */
    private static void unlink(IProject project, IResource[] members, Set<IFolder> links, IProgressMonitor monitor) throws CoreException {
        for (IResource member : members) {
            if (member instanceof IFolder folder) {
                if (folder.isLinked()) {
                    if (!links.contains(folder)) {
                        folder.delete(IResource.FORCE, monitor);
                    }
                } else if (folder.getName().equals("shared")) {
                    unlink(project, folder.members(), links, monitor);
                }
            }
        }
    }

    /**
     * The JDK's own classes, all of them open: an execution environment's rules close some that javac takes
     * (com.sun.net.httpserver at --release 8), and --release hides by itself those it does not (sun.misc.Unsafe there).
     */
    private static IClasspathEntry jre(Project model, IVMInstall jdk) {
        List<IClasspathAttribute> attributes = new ArrayList<>();
        if (model.modular() || !list(model.addExports()).isEmpty() || !list(model.addReads()).isEmpty()) {
            attributes.add(attribute(IClasspathAttribute.MODULE, "true"));
        }
        if (!list(model.addExports()).isEmpty()) {
            attributes.add(attribute(IClasspathAttribute.ADD_EXPORTS, String.join(":", model.addExports())));
        }
        if (!list(model.addReads()).isEmpty()) {
            attributes.add(attribute(IClasspathAttribute.ADD_READS, String.join(":", model.addReads())));
        }
        IPath path = jdk == null ? JavaRuntime.newDefaultJREContainerPath() : JavaRuntime.newJREContainerPath(jdk);
        return JavaCore.newContainerEntry(path, OPEN, attributes.toArray(IClasspathAttribute[]::new), false);
    }

    private static boolean options(IJavaProject java, Project model, IVMInstall jdk) {
        Map<String, String> wanted = new LinkedHashMap<>();
        int newest = feature(JavaCore.latestSupportedJavaVersion());
        // Wayfarer says it where the build's Java is newer than this server's, from the answer's newestJava.
        int level = model.level() == null ? newest : Math.min(model.level(), newest);
        String version = level <= 8 ? JavaCore.VERSION_1_8 : String.valueOf(level);
        JavaCore.setComplianceOptions(version, wanted);
        // A JDK older than the release has no record of it, and the project would then not be compiled at all, nor anything
        // said in its files: its own classes serve until the build's JDK is there.
        boolean known = jdk instanceof IVMInstall2 vm && vm.getJavaVersion() != null && feature(vm.getJavaVersion()) >= level;
        wanted.put(JavaCore.COMPILER_RELEASE, model.release() && known ? JavaCore.ENABLED : JavaCore.DISABLED);
        boolean preview = model.preview() && level == newest;
        wanted.put(JavaCore.COMPILER_PB_ENABLE_PREVIEW_FEATURES, preview ? JavaCore.ENABLED : JavaCore.DISABLED);
        wanted.put(JavaCore.COMPILER_PB_REPORT_PREVIEW_FEATURES, preview ? JavaCore.IGNORE : JavaCore.WARNING);
        wanted.put(JavaCore.COMPILER_CODEGEN_METHOD_PARAMETERS_ATTR, model.parameters() ? JavaCore.GENERATE : JavaCore.DO_NOT_GENERATE);
        // What a set only runs with is closed to its code, as it is to javac's.
        wanted.put(JavaCore.COMPILER_PB_FORBIDDEN_REFERENCE, JavaCore.ERROR);
        wanted.put(JavaCore.CORE_INCOMPATIBLE_JDK_LEVEL, JavaCore.IGNORE);
        // The classes here are read by the server alone: no resource is wanted beside them.
        wanted.put(JavaCore.CORE_JAVA_BUILD_RESOURCE_COPY_FILTER, "*");
        if (wanted.entrySet().stream().allMatch(option -> option.getValue().equals(java.getOption(option.getKey(), false)))) {
            return false;
        }
        Map<String, String> options = java.getOptions(false);
        options.putAll(wanted);
        java.setOptions(options);
        return true;
    }

    private static boolean encoding(IProject project, Project model, Map<String, List<String>> problems, IProgressMonitor monitor) throws CoreException {
        String encoding = model.encoding();
        if (encoding != null) {
            try {
                encoding = Charset.forName(encoding).name();
            } catch (IllegalArgumentException unknown) {
                say(problems, model.name(), "unknown encoding " + model.encoding());
                encoding = null;
            }
        }
        if (Objects.equals(encoding, project.getDefaultCharset(false))) {
            return false;
        }
        project.setDefaultCharset(encoding, monitor);
        return true;
    }

    /** Has the server run the build's annotation processors, into a folder of the project's own. */
    private static boolean processing(IJavaProject java, Project model, List<IClasspathEntry> classpath) throws CoreException {
        Processing processing = model.processing();
        if (processing == null) {
            if (!AptConfig.isEnabled(java)) {
                return false;
            }
            AptConfig.setEnabled(java, false);
            return true;
        }
        IProject project = java.getProject();
        boolean changed = false;
        if (!GENERATED.equals(AptConfig.getGenSrcDir(java))) {
            AptConfig.setGenSrcDir(java, GENERATED);
            changed = true;
        }
        IFolder generated = project.getFolder(GENERATED);
        if (!generated.exists()) {
            generated.create(IResource.FORCE, true, null);
        }
        classpath.add(list(model.roots()).size(), JavaCore.newSourceEntry(generated.getFullPath(), new IPath[0], new IPath[0], null, new IClasspathAttribute[] {
            attribute(IClasspathAttribute.OPTIONAL, "true"), attribute(IClasspathAttribute.IGNORE_OPTIONAL_PROBLEMS, "true")}));
        Map<String, String> options = processing.options() == null ? Map.of() : processing.options();
        if (!options.equals(AptConfig.getRawProcessorOptions(java))) {
            AptConfig.setProcessorOptions(options, java);
            changed = true;
        }
        IFactoryPath path = AptConfig.getDefaultFactoryPath(java);
        // The last added is looked in first.
        for (String jar : list(processing.path()).reversed()) {
            path.addExternalJar(new File(jar));
        }
        if (!path.equals(AptConfig.getFactoryPath(java))) {
            AptConfig.setFactoryPath(java, path);
            changed = true;
        }
        if (!AptConfig.isEnabled(java)) {
            AptConfig.setEnabled(java, true);
            changed = true;
        }
        return changed;
    }

    /** The JDKs the projects compile with, each known to the server by its home. */
    private static Map<String, IVMInstall> jdks(Model model, Map<String, List<String>> problems) throws CoreException {
        Map<String, IVMInstall> found = new HashMap<>();
        IVMInstallType type = JavaRuntime.getVMInstallType(VM_TYPE);
        boolean added = false;
        for (Project project : model.projects()) {
            String home = project.jdk();
            // With none on this machine the server's own serves; the window says which JDK is missing.
            if (home == null || found.containsKey(home)) {
                continue;
            }
            File folder = new File(home);
            IVMInstall known = Arrays.stream(type.getVMInstalls()).filter(vm -> folder.equals(vm.getInstallLocation())).findFirst().orElse(null);
            if (known == null) {
                IStatus valid = type.validateInstallLocation(folder);
                if (!valid.isOK()) {
                    say(problems, project.name(), home + ": " + valid.getMessage());
                    continue;
                }
                VMStandin standin = new VMStandin(type, "wayfarer-" + Integer.toHexString(home.hashCode()));
                // A container is found by its name, so no two may share one.
                standin.setName("Wayfarer " + folder.getName() + " " + Integer.toHexString(home.hashCode()));
                standin.setInstallLocation(folder);
                known = standin.convertToRealVM();
                added = true;
            }
            found.put(home, known);
        }
        if (added) {
            JavaRuntime.saveVMConfiguration();
        }
        return found;
    }

    private static List<State> states(IWorkspaceRoot root, Model model, Map<String, List<String>> problems) {
        List<State> states = new ArrayList<>();
        for (Project project : model.projects()) {
            IProject eclipse = root.getProject(project.name());
            List<String> said = new ArrayList<>(problems.getOrDefault(project.name(), List.of()));
            int roots = 0;
            int libraries = 0;
            String jdk = null;
            try {
                IJavaProject java = JavaCore.create(eclipse);
                for (IClasspathEntry entry : java.getRawClasspath()) {
                    switch (entry.getEntryKind()) {
                        case IClasspathEntry.CPE_SOURCE -> roots++;
                        case IClasspathEntry.CPE_LIBRARY -> libraries++;
                        default -> { }
                    }
                }
                IVMInstall vm = JavaRuntime.getVMInstall(java);
                jdk = vm == null || vm.getInstallLocation() == null ? null : vm.getInstallLocation().getPath();
            } catch (CoreException unreadable) {
                said.add(unreadable.getStatus().getMessage());
            }
            states.add(new State(project.name(), eclipse.getLocation() == null ? null : eclipse.getLocation().toOSString(), jdk, roots, libraries, said));
        }
        return states;
    }

    private static void say(Map<String, List<String>> problems, String project, String problem) {
        problems.computeIfAbsent(project, name -> new ArrayList<>()).add(problem);
    }

    /** The Java a version names: 8 for 1.8 and 1.8.0_402, 25 for 25, 25.0.1 and 25-ea. */
    private static int feature(String version) {
        String[] parts = (version.startsWith("1.") ? version.substring(2) : version).split("\\D", 2);
        return parts[0].isEmpty() ? 0 : Integer.parseInt(parts[0]);
    }

    private static IPath[] patterns(List<String> patterns) {
        return list(patterns).stream().map(IPath::fromPortableString).toArray(IPath[]::new);
    }

    private static <T> List<T> list(List<T> list) {
        return list == null ? List.of() : list;
    }

    private static IClasspathAttribute attribute(String name, String value) {
        return JavaCore.newClasspathAttribute(name, value);
    }

    private static String text(Object argument) {
        return argument instanceof JsonPrimitive json ? json.getAsString() : String.valueOf(argument);
    }
}
