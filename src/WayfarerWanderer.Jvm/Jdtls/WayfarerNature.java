package wayfarer.jdtls;

import org.eclipse.core.resources.IProject;
import org.eclipse.core.resources.IProjectNature;

/** Marks the projects {@link WorkspaceModel} made, which are Wayfarer's to change and to remove. */
public final class WayfarerNature implements IProjectNature {
    public static final String ID = "wayfarer.jdtls.kotlin.project";

    private IProject project;

    @Override
    public void configure() {
    }

    @Override
    public void deconfigure() {
    }

    @Override
    public IProject getProject() {
        return project;
    }

    @Override
    public void setProject(IProject project) {
        this.project = project;
    }
}
