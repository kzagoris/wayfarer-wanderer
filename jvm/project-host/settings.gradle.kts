// Wayfarer Wanderer's JVM project host: asks Gradle and Maven for a workspace's model in a process of its own.
// host              - the process: protocol on stdio, the evaluators' drivers, IntelliJ modules
// gradle-model      - loaded into the build under evaluation by an init script; Java 8 bytecode
// maven-model       - loaded beside the wrapper-selected Maven's own jars, in a class loader of its own
// fxml-previewer    - draws .fxml files with a project's own JavaFX for the preview pane (jvm/fxml-previewer)
// compose-previewer - draws a Kotlin file's @Preview functions with a module's own Compose (jvm/compose-previewer)
// form-compiler     - instruments the classes IntelliJ GUI Designer forms are bound to, after javac (jvm/form-compiler)
// form-previewer    - draws IntelliJ GUI Designer forms headless, in Metal, for the preview pane (jvm/form-previewer)
// preview-wire      - the JSON/PNG wire, stdio loop and request queue every previewer shares (jvm/preview-wire)
pluginManagement {
    repositories { gradlePluginPortal() }
}
dependencyResolutionManagement {
    repositoriesMode = RepositoriesMode.FAIL_ON_PROJECT_REPOS
    repositories {
        mavenCentral()
        maven("https://repo.gradle.org/gradle/libs-releases") {
            content { includeGroup("org.gradle") }
        }
        // Compose for Desktop's androidx libraries, for the Compose previewer's tests only.
        google {
            content { includeGroupByRegex("androidx\\..*") }
        }
        // JetBrains' forms compiler and the IntelliJ platform jars it needs, for the form compiler; its repackaged ASM
        // (org.jetbrains.intellij.deps) is published to IntelliJ's dependencies repository instead.
        exclusiveContent {
            forRepository { maven("https://cache-redirector.jetbrains.com/intellij-repository/releases") }
            filter { includeGroupByRegex("com\\.jetbrains\\.intellij\\..*") }
        }
        exclusiveContent {
            forRepository { maven("https://cache-redirector.jetbrains.com/intellij-dependencies") }
            filter { includeGroup("org.jetbrains.intellij.deps") }
        }
    }
}
rootProject.name = "wayfarer-project-host"
include("host", "gradle-model", "maven-model", "fxml-previewer", "compose-previewer", "form-compiler", "form-previewer", "preview-wire")
project(":fxml-previewer").projectDir = file("../fxml-previewer")
project(":compose-previewer").projectDir = file("../compose-previewer")
project(":form-compiler").projectDir = file("../form-compiler")
project(":form-previewer").projectDir = file("../form-previewer")
project(":preview-wire").projectDir = file("../preview-wire")
