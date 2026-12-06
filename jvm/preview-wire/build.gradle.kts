plugins { java }

// The preview wire every previewer under jvm/ speaks (Passenger's PreviewWire.cs): one JSON object a line each way, a
// reply as JSON with its PNG, and the stdio loop and request queue the previewers' mains share. It carries no library
// onto a project's classpath, so nothing of it is bundled into a previewer's jar: each previewer depends on it, and its
// jar is staged in lib/ beside the previewer's own where the manifest's Class-Path names it.

tasks.named<JavaCompile>("compileJava") { options.release = 17 }

dependencies {
    testImplementation("org.junit.jupiter:junit-jupiter:5.13.4")
    testRuntimeOnly("org.junit.platform:junit-platform-launcher")
}

tasks.test {
    useJUnitPlatform()
}
