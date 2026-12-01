plugins { java; application }
group = "{{GROUP}}"
version = "1.0.0"
repositories { mavenCentral() }
java { toolchain { languageVersion = JavaLanguageVersion.of({{JDK_VERSION}}) } }

// JavaFX ships its jars per platform: this build takes the ones made for the machine it runs on.
val javafxVersion = "{{JAVAFX_VERSION}}"
val javafxPlatform = System.getProperty("os.name").lowercase().let { os ->
    val arm = System.getProperty("os.arch") in setOf("aarch64", "arm64")
    when {
        os.contains("win") -> "win"
        os.contains("mac") -> if (arm) "mac-aarch64" else "mac"
        else -> if (arm) "linux-aarch64" else "linux"
    }
}

dependencies {
    for (module in listOf("base", "graphics", "controls", "fxml")) {
        implementation("org.openjfx:javafx-$module:$javafxVersion:$javafxPlatform") { isTransitive = false }
    }
    testImplementation("org.junit.jupiter:junit-jupiter:5.12.2")
    testRuntimeOnly("org.junit.platform:junit-platform-launcher")
}
application { mainClass = "{{PACKAGE}}.Launcher" }
tasks.test { useJUnitPlatform() }
