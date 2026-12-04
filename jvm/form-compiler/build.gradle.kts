plugins { java }

// The form compiler instruments the classes IntelliJ GUI Designer forms (.form) are bound to, after javac, with JetBrains'
// own forms compiler (AsmCodeGenerator), as IntelliJ's build does for "Generate GUI into: Binary class files". It runs
// on the module's compile JDK, so it is Java 8 bytecode, as the JetBrains jars it runs with are. It is staged as
// form-compiler.jar with its dependencies in lib/ beside it, named by the jar's Class-Path.
val formsVersion = "263.8311.190"

tasks.named<JavaCompile>("compileJava") { options.release = 8 }
tasks.named<JavaCompile>("compileTestJava") { options.release = 21 }

dependencies {
    implementation("com.jetbrains.intellij.java:java-gui-forms-compiler:$formsVersion") {
        // util-jdom's XPath support, which reading a form never uses.
        exclude(group = "jaxen")
    }
    // The form runtime (com.intellij.uiDesigner.core), which the compiler copies into a module's output.
    implementation("com.jetbrains.intellij.java:java-gui-forms-rt:$formsVersion")
    // The platform classes of a JDK 9 or later (jrt:/), for InstrumentationClassFinder.createJDKPlatformUrl.
    implementation("com.jetbrains.intellij.java:java-compiler-instrumentation-util-java8:$formsVersion")
    testImplementation("org.junit.jupiter:junit-jupiter:5.13.4")
    testRuntimeOnly("org.junit.platform:junit-platform-launcher")
}

tasks.test {
    useJUnitPlatform()
    systemProperty("wayfarer.formFixtures", file("src/test/fixtures").absolutePath)
    systemProperty("java.awt.headless", "true")
    // The tests also start the compiler as its own process, as the build does, from its classes and dependencies.
    val main = sourceSets.main.get().output + configurations.runtimeClasspath.get()
    jvmArgumentProviders.add(CommandLineArgumentProvider { listOf("-Dwayfarer.formCompilerClasspath=${main.asPath}") })
}

tasks.jar {
    manifest {
        attributes(
            "Main-Class" to "wayfarer.forms.FormCompilerMain",
            "Class-Path" to provider { configurations.runtimeClasspath.get().files.joinToString(" ") { "lib/" + it.name } },
        )
    }
}
