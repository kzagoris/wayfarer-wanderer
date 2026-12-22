plugins { kotlin("jvm") }
kotlin { compilerOptions { jvmTarget = org.jetbrains.kotlin.gradle.dsl.JvmTarget.JVM_17 } }
tasks.withType<JavaCompile>().configureEach { options.release = 17 }
dependencies { implementation(project(":shared")) }
