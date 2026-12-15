package wayfarer.jdtls;

import java.util.Set;

import org.apache.maven.plugin.MojoExecution;
import org.eclipse.core.resources.IProject;
import org.eclipse.core.runtime.IProgressMonitor;
import org.eclipse.core.runtime.OperationCanceledException;
import org.eclipse.core.runtime.Platform;
import org.eclipse.m2e.core.lifecyclemapping.model.IPluginExecutionMetadata;
import org.eclipse.m2e.core.project.IMavenProjectFacade;
import org.eclipse.m2e.core.project.configurator.AbstractBuildParticipant;
import org.eclipse.m2e.core.project.configurator.AbstractProjectConfigurator;
import org.eclipse.m2e.core.project.configurator.MojoExecutionBuildParticipant;
import org.eclipse.m2e.core.project.configurator.ProjectConfigurationRequest;

/**
 * m2e runs the dependency plugin's copy and unpack goals, as sources may come of them. Where they take another
 * module's jar (its sources, its tests), there is none until Maven packages it, and each goal became an error on the
 * pom. They still run; one that fails is only logged, as Maven's own build says what is wrong with it.
 */
public final class DependencyFiles extends AbstractProjectConfigurator {
    @Override
    public void configure(ProjectConfigurationRequest request, IProgressMonitor monitor) {
    }

    @Override
    public AbstractBuildParticipant getBuildParticipant(IMavenProjectFacade facade, MojoExecution execution, IPluginExecutionMetadata metadata) {
        return new MojoExecutionBuildParticipant(execution, true) {
            @Override
            public Set<IProject> build(int kind, IProgressMonitor monitor) throws Exception {
                try {
                    return super.build(kind, monitor);
                } catch (OperationCanceledException stopped) {
                    throw stopped;
                } catch (Exception failed) {
                    Platform.getLog(DependencyFiles.class).info("Left to Maven: " + execution + ": " + failed.getMessage());
                    return null;
                }
            }
        };
    }
}
