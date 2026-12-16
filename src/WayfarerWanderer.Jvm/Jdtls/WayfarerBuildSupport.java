package wayfarer.jdtls;

import java.util.ArrayList;
import java.util.Collection;
import org.eclipse.core.resources.IProject;
import org.eclipse.core.resources.IResource;
import org.eclipse.core.runtime.CoreException;
import org.eclipse.core.runtime.IProgressMonitor;
import org.eclipse.jdt.core.IClassFile;
import org.eclipse.jdt.ls.core.internal.JavaLanguageServerPlugin;
import org.eclipse.jdt.ls.core.internal.ProjectUtils;
import org.eclipse.jdt.ls.core.internal.managers.IBuildSupport;

/**
 * Stands for the build of the projects {@link WorkspaceModel} made. Wayfarer says what they are, so there is nothing here
 * to read again when a build file changes; a source changed outside the editor is read by what {@link IBuildSupport} does.
 */
public final class WayfarerBuildSupport implements IBuildSupport {
    @Override
    public boolean applies(IProject project) {
        return ProjectUtils.hasNature(project, WayfarerNature.ID);
    }

    @Override
    public boolean isBuildFile(IResource resource) {
        return false;
    }

    @Override
    public String buildToolName() {
        return "Wayfarer";
    }

    @Override
    public String unsupportedOperationMessage() {
        return "The project's build decides its source folders. Change them in its build file.";
    }

    /** The server removes a project that lies outside the folder it was opened on, as these all do, unless its own build
     * support says which to. */
    @Override
    public boolean hasSpecificDeleteProjectLogic() {
        return true;
    }

    @Override
    @SuppressWarnings("rawtypes")
    public void deleteInvalidProjects(Collection roots, ArrayList candidates, IProgressMonitor monitor) {
    }

    @Override
    public void discoverSource(IClassFile classFile, IProgressMonitor monitor) throws CoreException {
        JavaLanguageServerPlugin.getDefaultSourceDownloader().discoverSource(classFile, monitor);
    }
}
