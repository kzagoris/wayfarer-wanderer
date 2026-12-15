package wayfarer.jdtls;

import org.eclipse.core.runtime.IPath;
import org.eclipse.core.runtime.IProgressMonitor;
import org.eclipse.jdt.core.IClasspathEntry;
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
 */
public final class OwnOutput extends AbstractProjectConfigurator implements IJavaProjectConfigurator {
    private static final String FOLDER = ".jdtls";

    @Override
    public void configure(ProjectConfigurationRequest request, IProgressMonitor monitor) {
    }

    @Override
    public void configureClasspath(IMavenProjectFacade facade, IClasspathDescriptor classpath, IProgressMonitor monitor) {
    }

    @Override
    public void configureRawClasspath(ProjectConfigurationRequest request, IClasspathDescriptor classpath, IProgressMonitor monitor) {
        IPath main = request.mavenProjectFacade().getOutputLocation();
        for (IClasspathEntryDescriptor entry : classpath.getEntryDescriptors()) {
            if (entry.getEntryKind() != IClasspathEntry.CPE_SOURCE) continue;
            // None of its own means the module's, which is Maven's main one.
            IPath output = entry.getOutputLocation() != null ? entry.getOutputLocation() : main;
            // At least /project/target/classes, and not moved already.
            if (output == null || output.segmentCount() < 2) continue;
            IPath parent = output.removeLastSegments(1);
            if (FOLDER.equals(parent.lastSegment())) continue;
            entry.setOutputLocation(parent.append(FOLDER).append(output.lastSegment()));
        }
    }
}
