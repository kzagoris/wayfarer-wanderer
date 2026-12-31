package wayfarer.gradle;

import java.util.ArrayList;
import java.util.Collections;
import java.util.HashSet;
import java.util.List;
import java.util.Set;
import org.gradle.tooling.BuildAction;
import org.gradle.tooling.BuildController;
import org.gradle.tooling.model.UnsupportedMethodException;
import org.gradle.tooling.model.gradle.BasicGradleProject;
import org.gradle.tooling.model.gradle.GradleBuild;

/**
 * Runs in the daemon: asks Wayfarer's builder for every project of the build, of the builds it includes and of their
 * buildSrc, and returns their models as JSON, in the build's own order.
 */
public final class WorkspaceAction implements BuildAction<List<String>> {
    private static final long serialVersionUID = 1L;

    @Override
    public List<String> execute(BuildController controller) {
        List<String> models = new ArrayList<>();
        visit(controller.getBuildModel(), controller, models, new HashSet<>());
        return models;
    }

    private static void visit(GradleBuild build, BuildController controller, List<String> models, Set<String> seen) {
        if (!seen.add(build.getBuildIdentifier().getRootDir().getAbsolutePath())) {
            return;
        }
        // The root by itself, before the others: a task of its own may, as it is made, make those of every other project (the
        // Kotlin plugin's rootPackageJson does), and one that is being made for that project's own model fails.
        List<BuildAction<String>> root = new ArrayList<>();
        List<BuildAction<String>> others = new ArrayList<>();
        for (BasicGradleProject project : build.getProjects()) {
            (project.getParent() == null ? root : others).add(new OneProject(project));
        }
        add(controller.run(root), models);
        // At the same time where the build allows parallel work (org.gradle.parallel), else one after another; the answers
        // come in the order asked. Spring Boot's 467 projects take 36 s so, in place of 86.
        add(controller.run(others), models);
        for (GradleBuild included : build.getIncludedBuilds()) {
            visit(included, controller, models, seen);
        }
        for (GradleBuild editable : editable(build)) {
            visit(editable, controller, models, seen);
        }
    }

    private static void add(List<String> answers, List<String> models) {
        for (String json : answers) {
            if (json != null) {
                models.add(json);
            }
        }
    }

    /** Every build of the composite whose files are the project's: the included ones, however deep, and each buildSrc. */
    private static Iterable<? extends GradleBuild> editable(GradleBuild build) {
        try {
            return build.getEditableBuilds();
        } catch (UnsupportedMethodException older) {
            return Collections.emptyList();
        }
    }

    private static final class OneProject implements BuildAction<String> {
        private static final long serialVersionUID = 1L;

        // The Tooling API hands its models to nested actions as they are.
        @SuppressWarnings("serial")
        private final BasicGradleProject project;

        OneProject(BasicGradleProject project) {
            this.project = project;
        }

        @Override
        public String execute(BuildController controller) {
            WayfarerModel model = controller.findModel(project, WayfarerModel.class);
            return model == null ? null : model.getJson();
        }
    }
}
