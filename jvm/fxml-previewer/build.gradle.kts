plugins { java }

// The FXML previewer draws a .fxml file offscreen with the project's own JavaFX, for the editor's preview pane. It runs
// on the project's JDK with the project's runtime classpath, so JavaFX is compileOnly here and nothing is bundled.
// JavaFX ships its jars per platform; its API is the same in each, so the previewer compiles against one platform's jars
// of the oldest JavaFX the starters use (17), and its tests run on this machine's jars of the newest (21).
val javafxApi = "17.0.14"
val javafxTest = "21.0.7"
val javafxPlatform: String = providers.gradleProperty("javafxPlatform").orNull ?: System.getProperty("os.name").lowercase().let { os ->
    val arm = System.getProperty("os.arch") in setOf("aarch64", "arm64")
    when {
        os.contains("win") -> "win"
        os.contains("mac") -> if (arm) "mac-aarch64" else "mac"
        else -> if (arm) "linux-aarch64" else "linux"
    }
}

tasks.named<JavaCompile>("compileJava") { options.release = 17 }

dependencies {
    implementation(project(":preview-wire"))
    for (module in listOf("base", "graphics", "controls", "fxml")) {
        compileOnly("org.openjfx:javafx-$module:$javafxApi:linux") { isTransitive = false }
        testImplementation("org.openjfx:javafx-$module:$javafxTest:$javafxPlatform") { isTransitive = false }
    }
    testImplementation("org.junit.jupiter:junit-jupiter:5.13.4")
    testRuntimeOnly("org.junit.platform:junit-platform-launcher")
}

tasks.test {
    useJUnitPlatform()
    // The wire's golden examples, shared with the C# tests.
    systemProperty("wayfarer.previewProtocol", file("protocol").absolutePath)
    // The tests start the previewer as its own process: with JavaFX (as a project's classpath has it) and without.
    val main = sourceSets.main.get().output + configurations.runtimeClasspath.get()
    val withJavaFx = main + sourceSets.test.get().output + configurations.testRuntimeClasspath.get()
    jvmArgumentProviders.add(CommandLineArgumentProvider {
        listOf("-Dwayfarer.previewerClasspath=${withJavaFx.asPath}", "-Dwayfarer.previewerAlone=${main.asPath}")
    })
}

tasks.jar {
    // The preview wire is staged in lib/ beside the jar, named here: a jar's Class-Path is followed from -cp too.
    manifest {
        attributes(
            "Main-Class" to "wayfarer.preview.FxmlPreviewMain",
            "Class-Path" to provider { configurations.runtimeClasspath.get().files.joinToString(" ") { "lib/" + it.name } },
        )
    }
}
