plugins { java }

// The form previewer draws an IntelliJ GUI Designer form (.form) headless, in Metal, for the editor's preview pane. It
// compiles the form's text into a stand-in class with JetBrains' own forms compiler (AsmCodeGenerator, as the form
// compiler does), so the form is built by the code that builds it when the program runs, and the bound class's own code
// never runs. It runs on the module's runtime JDK with the module's runtime classpath after its jar, and is staged as
// form-previewer.jar with the JetBrains jars in lib/ beside it, named by the jar's Class-Path. The wire's JSON, requests,
// replies and PNG writer are the FXML previewer's (same package), carried into this jar as the Compose previewer carries
// them.
val formsVersion = "263.8311.190"

tasks.named<JavaCompile>("compileJava") { options.release = 17 }

val fxmlPreviewer = project(":fxml-previewer")

dependencies {
    compileOnly(fxmlPreviewer)
    // FormElements (each element's line, column and id) and the platform and form runtime locations.
    implementation(project(":form-compiler"))
    implementation("com.jetbrains.intellij.java:java-gui-forms-compiler:$formsVersion") {
        // util-jdom's XPath support, which reading a form never uses.
        exclude(group = "jaxen")
    }
    implementation("com.jetbrains.intellij.java:java-gui-forms-rt:$formsVersion")
    implementation("com.jetbrains.intellij.java:java-compiler-instrumentation-util-java8:$formsVersion")
    // The form is read into a document first (org.jdom), so its elements can be rebound before the compiler reads it.
    implementation("com.jetbrains.intellij.platform:util-jdom:$formsVersion") { exclude(group = "jaxen") }
    testImplementation(fxmlPreviewer)
    testImplementation("org.junit.jupiter:junit-jupiter:5.13.4")
    testRuntimeOnly("org.junit.platform:junit-platform-launcher")
}

tasks.test {
    useJUnitPlatform()
    // The wire's golden examples, shared with the C# tests, and the forms the tests draw.
    systemProperty("wayfarer.formPreviewProtocol", file("protocol").absolutePath)
    systemProperty("wayfarer.formPreviewFixtures", file("src/test/fixtures").absolutePath)
    // One test draws in the test's own process, as the previewer does: headless.
    systemProperty("java.awt.headless", "true")
    // The tests start the previewer as its own process, from its classes and dependencies, as a module's runtime
    // classpath follows its jar.
    val main = sourceSets.main.get().output + fxmlPreviewer.sourceSets.main.get().output + configurations.runtimeClasspath.get()
    jvmArgumentProviders.add(CommandLineArgumentProvider { listOf("-Dwayfarer.previewerClasspath=${main.asPath}") })
}

tasks.jar {
    manifest {
        attributes(
            "Main-Class" to "wayfarer.preview.FormPreviewMain",
            "Class-Path" to provider { configurations.runtimeClasspath.get().files.joinToString(" ") { "lib/" + it.name } },
        )
    }
    from(fxmlPreviewer.sourceSets.main.get().output) {
        include("wayfarer/preview/Json*.class", "wayfarer/preview/Wire*.class", "wayfarer/preview/Png*.class", "wayfarer/preview/Requests*.class")
    }
}
