package wayfarer.maven;

import java.io.File;
import java.util.ArrayList;
import java.util.HashMap;
import java.util.List;
import java.util.Map;
import org.apache.maven.project.MavenProject;
import org.eclipse.aether.artifact.Artifact;
import org.eclipse.aether.repository.WorkspaceReader;
import org.eclipse.aether.repository.WorkspaceRepository;

/**
 * Resolves the reactor's own modules to their folders, as Maven's ReactorReader does in a build: a module's main
 * artifact to its output folder, its {@code tests} classifier to its test output folder, and its POM to its file. Of two
 * modules of one group, artifact and version neither is resolved: Maven refuses such a build, and which is meant is not known.
 */
final class Reactor implements WorkspaceReader {
    private final WorkspaceRepository repository = new WorkspaceRepository("reactor", new Object());
    private final Map<String, List<MavenProject>> modules = new HashMap<>();

    Reactor(List<MavenProject> projects) {
        for (MavenProject project : projects) {
            modules.computeIfAbsent(project.getGroupId() + ":" + project.getArtifactId(), name -> new ArrayList<>()).add(project);
        }
    }

    @Override
    public WorkspaceRepository getRepository() {
        return repository;
    }

    @Override
    public File findArtifact(Artifact artifact) {
        List<MavenProject> found = find(artifact.getGroupId(), artifact.getArtifactId(), artifact.getBaseVersion());
        if (found.size() != 1) {
            return null;
        }
        MavenProject project = found.get(0);
        if ("pom".equals(artifact.getExtension())) {
            return project.getFile();
        }
        String set = set(artifact);
        return set == null ? null : new File(set.equals("test") ? project.getBuild().getTestOutputDirectory() : project.getBuild().getOutputDirectory());
    }

    /** The set of a module whose output folder an artifact of it is; null for its POM and any other file it packages. */
    static String set(Artifact artifact) {
        if ("pom".equals(artifact.getExtension())) {
            return null;
        }
        return "tests".equals(artifact.getClassifier()) || "test-jar".equals(artifact.getProperty("type", "")) ? "test"
                : artifact.getClassifier().isEmpty() ? "main" : null;
    }

    @Override
    public List<String> findVersions(Artifact artifact) {
        return find(artifact.getGroupId(), artifact.getArtifactId(), null).stream().map(MavenProject::getVersion).toList();
    }

    /** The modules of a group, artifact and version, or of any version where it is null. */
    List<MavenProject> find(String groupId, String artifactId, String version) {
        return modules.getOrDefault(groupId + ":" + artifactId, List.of()).stream()
                .filter(project -> version == null || project.getVersion().equals(version)).toList();
    }
}
