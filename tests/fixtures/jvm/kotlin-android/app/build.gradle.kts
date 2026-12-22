plugins { id("com.android.application") }

abstract class Generate : DefaultTask() {
    @get:Input abstract val variant: Property<String>
    @get:Input abstract val value: Property<String>
    @get:OutputDirectory abstract val folder: DirectoryProperty

    @TaskAction
    fun write() {
        val name = variant.get().replaceFirstChar(Char::uppercase)
        folder.file("example/Made.kt").get().asFile.apply { parentFile.mkdirs() }
            .writeText("package example\n\n/** Of another type in each variant. */\nobject Made { val value = ${value.get()} }\n\nclass Made$name\n")
    }
}

// A dependency of one variant alone: its configuration is made before the plugin would.
configurations.create("paidReleaseImplementation")

android {
    namespace = "example.app"
    compileSdk = 36
    buildToolsVersion = "36.0.0"
    defaultConfig { applicationId = "example.app"; minSdk = 26; targetSdk = 36 }
    buildFeatures { buildConfig = true }
    flavorDimensions += "price"
    productFlavors {
        create("free") { dimension = "price" }
        create("paid") { dimension = "price" }
    }
}

androidComponents {
    val values = mapOf("freeDebug" to "\"text\"", "freeRelease" to "1", "paidDebug" to "true", "paidRelease" to "2L")
    onVariants { variant ->
        val generate = tasks.register<Generate>("generate${variant.name.replaceFirstChar(Char::uppercase)}Made") {
            this.variant = variant.name
            value = values.getValue(variant.name)
        }
        variant.sources.kotlin!!.addGeneratedSourceDirectory(generate, Generate::folder)
    }
}

dependencies {
    implementation(project(":library"))
    implementation("androidx.tracing:tracing:1.2.0")
    debugImplementation("commons-io:commons-io:2.16.1")
    "paidImplementation"("org.apache.commons:commons-lang3:3.17.0")
    "paidReleaseImplementation"("commons-codec:commons-codec:1.17.1")
    testImplementation("junit:junit:4.13.2")
}
