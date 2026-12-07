subprojects {
    apply(plugin = "java")
    dependencyLocking { lockAllConfigurations() }
    tasks.withType<JavaCompile>().configureEach {
        options.encoding = "UTF-8"
        options.compilerArgs.addAll(listOf("-Xlint:all,-options,-processing", "-Werror"))
    }
    tasks.withType<AbstractArchiveTask>().configureEach {
        isPreserveFileTimestamps = false
        isReproducibleFileOrder = true
    }
}

// Stages the host, its runtime dependencies and the two evaluator jars into one folder:
// ./gradlew stage -PstageDir=<folder>
tasks.register<Sync>("stage") {
    val target = providers.gradleProperty("stageDir").orElse(layout.buildDirectory.dir("stage").map { it.asFile.path })
    into(target)
    from(project(":host").tasks.named("jar")) { rename { "host.jar" } }
    from(project(":host").configurations.named("runtimeClasspath")) { into("lib") }
    from(project(":maven-model").tasks.named("jar")) { rename { "maven-model.jar" } }
}

// Stages the FXML previewer's jar with the preview wire in lib/ beside it, as its manifest's Class-Path names it
// (a project's runtime classpath follows it when it runs):
// ./gradlew stagePreviewer -PpreviewerStageDir=<folder>
tasks.register<Sync>("stagePreviewer") {
    val target = providers.gradleProperty("previewerStageDir").orElse(layout.buildDirectory.dir("stage-previewer").map { it.asFile.path })
    into(target)
    from(project(":fxml-previewer").tasks.named("jar")) { rename { "fxml-previewer.jar" } }
    from(project(":fxml-previewer").configurations.named("runtimeClasspath")) { into("lib") }
}

// Stages the Compose previewer's jar with the preview wire in lib/, as stagePreviewer does the FXML previewer's:
// ./gradlew stageComposePreviewer -PcomposePreviewerStageDir=<folder>
tasks.register<Sync>("stageComposePreviewer") {
    val target = providers.gradleProperty("composePreviewerStageDir").orElse(layout.buildDirectory.dir("stage-compose-previewer").map { it.asFile.path })
    into(target)
    from(project(":compose-previewer").tasks.named("jar")) { rename { "compose-previewer.jar" } }
    from(project(":compose-previewer").configurations.named("runtimeClasspath")) { into("lib") }
}

// Stages the form compiler's jar with its dependencies in lib/ beside it, as its manifest's Class-Path names them:
// ./gradlew stageFormCompiler -PformCompilerStageDir=<folder>
tasks.register<Sync>("stageFormCompiler") {
    val target = providers.gradleProperty("formCompilerStageDir").orElse(layout.buildDirectory.dir("stage-form-compiler").map { it.asFile.path })
    into(target)
    from(project(":form-compiler").tasks.named("jar")) { rename { "form-compiler.jar" } }
    from(project(":form-compiler").configurations.named("runtimeClasspath")) { into("lib") }
}

// Stages the form previewer's jar with its dependencies in lib/ beside it, as its manifest's Class-Path names them:
// ./gradlew stageFormPreviewer -PformPreviewerStageDir=<folder>
tasks.register<Sync>("stageFormPreviewer") {
    val target = providers.gradleProperty("formPreviewerStageDir").orElse(layout.buildDirectory.dir("stage-form-previewer").map { it.asFile.path })
    into(target)
    from(project(":form-previewer").tasks.named("jar")) { rename { "form-previewer.jar" } }
    from(project(":form-previewer").configurations.named("runtimeClasspath")) { into("lib") }
}
