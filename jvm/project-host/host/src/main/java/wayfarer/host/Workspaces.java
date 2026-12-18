package wayfarer.host;

import java.nio.file.Files;
import java.nio.file.Path;
import java.util.List;

/**
 * Finds which build tool owns a workspace and asks its evaluator for the model: Maven where there is a pom.xml, else
 * Gradle where there is a settings or build script, else an IntelliJ module where the folder holds its .iml. Each
 * module's JDK requirement is then settled against the IDE's table ({@link ImportJvms#settle}). A Maven or Gradle build that
 * ran on the host's own JVM, nothing choosing another, moves to a JDK of the release it compiles for ({@link ImportJvms#forRelease}).
 */
public final class Workspaces {
    private final MavenEvaluator maven = new MavenEvaluator();
    private final GradleEvaluator gradle = new GradleEvaluator();
    private final IdeaEvaluator idea = new IdeaEvaluator();

    public Protocol.WorkspaceResult importWorkspace(Protocol.ImportParams params, Host.Context context) {
        if (params.folder() == null) {
            throw new Problems.Problem("import was sent no folder");
        }
        Path folder = Path.of(params.folder()).toAbsolutePath().normalize();
        if (!Files.isDirectory(folder)) {
            throw new Problems.Problem(folder + " is not a folder");
        }
        if (Files.isRegularFile(folder.resolve("pom.xml"))) {
            context.partial(new Protocol.StepTaken(new Protocol.ImportStep("Reading the Maven build", null, null)));
            Protocol.WorkspaceResult evaluated = maven.evaluate(folder, params, context);
            if (ImportJvms.nothingChose(folder, params, false)) {
                evaluated = ImportJvms.forRelease(evaluated, params, release -> true);
            }
            return ImportJvms.settle(evaluated, params);
        }
        for (String name : new String[] {"settings.gradle.kts", "settings.gradle", "build.gradle.kts", "build.gradle"}) {
            if (Files.isRegularFile(folder.resolve(name))) {
                Protocol.WorkspaceResult evaluated = gradle.evaluate(folder, params, context);
                if (ImportJvms.nothingChose(folder, params, true)) {
                    evaluated = ImportJvms.forRelease(evaluated, params, GradleEvaluator.wrapperRunsOn(folder));
                }
                return ImportJvms.settle(evaluated, params);
            }
        }
        if (IdeaEvaluator.owns(folder)) {
            context.partial(new Protocol.StepTaken(new Protocol.ImportStep("Reading the IntelliJ module", null, null)));
            return ImportJvms.settle(idea.evaluate(folder, params), params);
        }
        List<String> modules = IdeaEvaluator.moduleFolders(folder);
        if (!modules.isEmpty()) {
            throw new Problems.Problem(folder + " is a folder of IntelliJ projects, and has no .iml of its own. Open one of its modules: "
                    + String.join(", ", modules) + ". An IntelliJ module is a folder that contains its .iml file.");
        }
        throw new Problems.Problem(folder + " has no Maven build (pom.xml), no Gradle build (settings.gradle or build.gradle) and no "
                + "IntelliJ module file (.iml).");
    }
}
