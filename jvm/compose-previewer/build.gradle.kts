plugins { java }

// The Compose previewer draws a Kotlin file's @Preview functions offscreen with the module's own Compose for Desktop, for
// the editor's preview pane. It runs on the module's JDK with the module's runtime classpath, so Compose, Skiko, Kotlin
// and coroutines are compileOnly here and nothing of them is bundled. It is written in Java, calling the Compose
// compiler's form of a composable (a static method taking the composer and its change flags) by reflection, so it needs
// no Compose compiler and draws with whichever Compose the module has. The preview wire is staged in lib/ beside it.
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

dependencies {
    implementation(project(":preview-wire"))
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
    val main = sourceSets.main.get().output + configurations.runtimeClasspath.get()
    val withCompose = main + sourceSets.test.get().output + configurations.testRuntimeClasspath.get()
    jvmArgumentProviders.add(CommandLineArgumentProvider {
        listOf("-Dwayfarer.previewerClasspath=${withCompose.asPath}", "-Dwayfarer.previewerAlone=${main.asPath}")
    })
}

tasks.jar {
    // The preview wire is staged in lib/ beside the jar, named here: a jar's Class-Path is followed from -cp too.
    manifest {
        attributes(
            "Main-Class" to "wayfarer.preview.ComposePreviewMain",
            "Class-Path" to provider { configurations.runtimeClasspath.get().files.joinToString(" ") { "lib/" + it.name } },
        )
    }
}
