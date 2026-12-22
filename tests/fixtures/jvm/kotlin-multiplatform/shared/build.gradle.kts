plugins { kotlin("multiplatform") }
kotlin {
    compilerOptions { freeCompilerArgs.add("-Xexpect-actual-classes") }
    jvm { compilerOptions { jvmTarget = org.jetbrains.kotlin.gradle.dsl.JvmTarget.JVM_17 } }
    js { nodejs() }
    @OptIn(org.jetbrains.kotlin.gradle.ExperimentalWasmDsl::class)
    wasmJs { nodejs() }
    // The default hierarchy puts webMain between commonMain and the two that run on JavaScript.
    sourceSets {
        commonMain.dependencies { implementation("org.jetbrains.kotlinx:atomicfu:0.28.0") }
        commonTest.dependencies { implementation(kotlin("test")) }
        jvmMain.dependencies { implementation("commons-io:commons-io:2.16.1") }
        wasmJsMain { languageSettings.optIn("kotlin.js.ExperimentalWasmJsInterop") }
        webMain.dependencies { implementation("org.jetbrains.kotlinx:kotlinx-browser:0.5.0") }
    }
}
tasks.withType<JavaCompile>().configureEach { options.release = 17 }
