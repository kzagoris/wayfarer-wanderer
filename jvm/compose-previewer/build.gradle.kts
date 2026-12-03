plugins { java }

// The Compose previewer draws a Kotlin file's @Preview functions offscreen with the module's own Compose for Desktop, for
// the editor's preview pane. It runs on the module's JDK with the module's runtime classpath, so Compose, Skiko, Kotlin
// and coroutines are compileOnly here and nothing of them is bundled. It is written in Java, calling the Compose
// compiler's form of a composable (a static method taking the composer and its change flags) by reflection, so it needs
// no Compose compiler and draws with whichever Compose the module has. The wire's JSON, replies and PNG writer are the
// FXML previewer's (same package), carried into this jar.
val composeApi = "1.12.1"
val skikoApi = "0.150.1"
val composeTest = "1.12.1"
val composePlatform: String = providers.gradleProperty("composePlatform").orNull ?: System.getProperty("os.name").lowercase().let { os ->
    val arm = System.getProperty("os.arch") in setOf("aarch64", "arm64")
    when {
        os.contains("win") -> if (arm) "windows-arm64" else "windows-x64"
        os.contains("mac") -> if (arm) "macos-arm64" else "macos-x64"
        else -> if (arm) "linux-arm64" else "linux-x64"
    }
}

tasks.named<JavaCompile>("compileJava") {
    options.release = 17
    // Kotlin's class files name annotations (org.jetbrains.annotations) that are not on this compile classpath.
    options.compilerArgs.add("-Xlint:-classfile")
}
tasks.named<JavaCompile>("compileTestJava") { options.compilerArgs.add("-Xlint:-classfile") }

val fxmlPreviewer = project(":fxml-previewer")

dependencies {
    implementation(fxmlPreviewer)
    for (module in listOf(
        "org.jetbrains.compose.ui:ui-desktop:$composeApi",
        "org.jetbrains.compose.ui:ui-unit-desktop:$composeApi",
        // Compose Multiplatform's runtime is Google's own from 1.10 on (org.jetbrains.compose.runtime is a redirect).
        "androidx.compose.runtime:runtime-desktop:$composeApi",
        "org.jetbrains.skiko:skiko-awt:$skikoApi",
        "org.jetbrains.kotlin:kotlin-stdlib:2.4.21",
        "org.jetbrains.kotlinx:kotlinx-coroutines-core-jvm:1.10.2",
    )) {
        compileOnly(module) { isTransitive = false }
    }
    testImplementation("org.jetbrains.compose.desktop:desktop-jvm-$composePlatform:$composeTest")
    testImplementation("org.junit.jupiter:junit-jupiter:5.13.4")
    testRuntimeOnly("org.junit.platform:junit-platform-launcher")
}

tasks.test {
    useJUnitPlatform()
    // The wire's golden examples, shared with the C# tests.
    systemProperty("wayfarer.composePreviewProtocol", file("protocol").absolutePath)
    // The tests start the previewer as its own process: with Compose (as a module's classpath has it) and without.
    val main = sourceSets.main.get().output + fxmlPreviewer.sourceSets.main.get().output
    val withCompose = main + sourceSets.test.get().output + configurations.testRuntimeClasspath.get()
    jvmArgumentProviders.add(CommandLineArgumentProvider {
        listOf("-Dwayfarer.previewerClasspath=${withCompose.asPath}", "-Dwayfarer.previewerAlone=${main.asPath}")
    })
}

tasks.jar {
    manifest { attributes("Main-Class" to "wayfarer.preview.ComposePreviewMain") }
    from(fxmlPreviewer.sourceSets.main.get().output) {
        include("wayfarer/preview/Json*.class", "wayfarer/preview/Wire*.class", "wayfarer/preview/Png*.class")
    }
}
