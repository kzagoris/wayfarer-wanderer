package wayfarer.jdtls;

import java.util.ArrayList;
import java.util.Arrays;
import java.util.List;

import org.apache.maven.plugin.MojoExecution;
import org.eclipse.core.resources.IProject;
import org.eclipse.core.runtime.CoreException;
import org.eclipse.core.runtime.IPath;
import org.eclipse.core.runtime.IProgressMonitor;
import org.eclipse.core.runtime.Path;
import org.eclipse.jdt.core.IClasspathAttribute;
import org.eclipse.jdt.core.IClasspathEntry;
import org.eclipse.jdt.core.IJavaProject;
import org.eclipse.jdt.core.JavaCore;
import org.eclipse.m2e.core.project.IMavenProjectFacade;
import org.eclipse.m2e.core.project.configurator.AbstractProjectConfigurator;
import org.eclipse.m2e.core.project.configurator.ProjectConfigurationRequest;
import org.eclipse.m2e.jdt.IClasspathDescriptor;
import org.eclipse.m2e.jdt.IClasspathEntryDescriptor;
import org.eclipse.m2e.jdt.IJavaProjectConfigurator;

/**
 * m2e has JDT LS compile a Maven module into target/classes, where Maven compiles it too. A class JDT LS
 * finds an error in (a Kotlin declaration it cannot see yet, say) is written there as one that throws
 * "Unresolved compilation problem", over the good one Maven wrote and newer than its source, so Maven
 * keeps it and the program or its tests run it. Each module's output goes to target/.jdtls instead.
 *
 * It also puts right two things m2e makes of the compiler plugin that javac does not: see {@link #configure}
 * and {@link #compileOnceForTheOldestJava}.
 */
public final class OwnOutput extends AbstractProjectConfigurator implements IJavaProjectConfigurator {
    private static final String FOLDER = ".jdtls";
    private static final String RELEASE = "release";

    /**
     * m2e makes a JDK class outside the Java version's standard API (sun.misc.Unsafe, com.sun.net.httpserver) an error,
     * where javac warns at most. One that --release hides from javac is not found here either, so it stays an error.
     */
    @Override
    public void configure(ProjectConfigurationRequest request, IProgressMonitor monitor) {
        IJavaProject java = JavaCore.create(request.mavenProjectFacade().getProject());
        if (java == null || !java.exists()) return;
        java.setOption(JavaCore.COMPILER_PB_FORBIDDEN_REFERENCE, JavaCore.WARNING);
    }

    @Override
    public void configureClasspath(IMavenProjectFacade facade, IClasspathDescriptor classpath, IProgressMonitor monitor) {
    }

    @Override
    public void configureRawClasspath(ProjectConfigurationRequest request, IClasspathDescriptor classpath, IProgressMonitor monitor)
            throws CoreException {
        compileOnceForTheOldestJava(request, classpath, monitor);
        IPath main = request.mavenProjectFacade().getOutputLocation();
        addGeneratedSources(request.mavenProjectFacade().getProject(), main, classpath);
        for (IClasspathEntryDescriptor entry : classpath.getEntryDescriptors()) {
            if (entry.getEntryKind() != IClasspathEntry.CPE_SOURCE) continue;
            // None of its own means the module's, which is Maven's main one.
            IPath output = entry.getOutputLocation() != null ? entry.getOutputLocation() : main;
            if (output != null) entry.setOutputLocation(own(output));
        }
    }

    /** The Java server's own folder for what Maven compiles into {@code output}. */
    static IPath own(IPath output) {
        // At least /project/target/classes, and not moved already.
        if (output.segmentCount() < 2) return output;
        IPath parent = output.removeLastSegments(1);
        return FOLDER.equals(parent.lastSegment()) ? output : parent.append(FOLDER).append(output.lastSegment());
    }

    /** The folders of generated sources an earlier build left, which m2e has not. */
    private static void addGeneratedSources(IProject project, IPath main, IClasspathDescriptor classpath) throws CoreException {
        if (main == null || main.segmentCount() < 3 || project.getLocation() == null) return;
        List<IPath> taken = new ArrayList<>();
        for (IClasspathEntryDescriptor entry : classpath.getEntryDescriptors())
            if (entry.getEntryKind() == IClasspathEntry.CPE_SOURCE) taken.add(entry.getPath());
        for (boolean test : new boolean[] { false, true }) {
            for (IPath root : GeneratedSources.roots(project, main, test, taken)) {
                IClasspathEntryDescriptor entry = classpath.addSourceEntry(root, test ? GeneratedSources.testOutput(main) : main, true);
                entry.setClasspathAttribute(IClasspathAttribute.OPTIONAL, "true");
                entry.setClasspathAttribute(IClasspathAttribute.IGNORE_OPTIONAL_PROBLEMS, "true");
                if (test) entry.setClasspathAttribute(IClasspathAttribute.TEST, "true");
            }
        }
    }

    /**
     * A multi-release jar can compile the module's own sources a second time, for a newer Java and with module-info.java
     * (Guava's test library does). m2e then has the one source folder hold only that second compile: the module's Java
     * version does not fit it, and not even java.lang resolves. The folder is put back as the first compile has it. A
     * folder with sources for the newer Java alone (src/main/java9) is left as m2e made it.
     */
    private void compileOnceForTheOldestJava(ProjectConfigurationRequest request, IClasspathDescriptor classpath, IProgressMonitor monitor)
            throws CoreException {
        IMavenProjectFacade facade = request.mavenProjectFacade();
        List<IPath> roots = facade.getCompileSourceLocations();
        for (IClasspathEntryDescriptor entry : classpath.getEntryDescriptors()) {
            if (entry.getEntryKind() != IClasspathEntry.CPE_SOURCE || !entry.getClasspathAttributes().containsKey(RELEASE)) continue;
            if (!roots.contains(entry.getPath().makeRelativeTo(facade.getFullPath()))) continue;
            entry.setClasspathAttribute(RELEASE, null);
            for (MojoExecution compile : facade.getMojoExecutions("org.apache.maven.plugins", "maven-compiler-plugin", monitor, "compile")) {
                if (!"default-compile".equals(compile.getExecutionId())) continue;
                entry.setInclusionPatterns(paths(facade.getMojoParameterValue(compile, "includes", String[].class, monitor)));
                entry.setExclusionPatterns(paths(facade.getMojoParameterValue(compile, "excludes", String[].class, monitor)));
            }
        }
    }

    private static IPath[] paths(String[] patterns) {
        return patterns == null ? new IPath[0]
            : Arrays.stream(patterns).filter(pattern -> pattern != null && !pattern.isBlank()).map(Path::new).toArray(IPath[]::new);
    }
}
