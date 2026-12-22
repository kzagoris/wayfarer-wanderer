plugins { id("com.android.library") }
android {
    namespace = "example.library"
    compileSdk = 36
    buildToolsVersion = "36.0.0"
    defaultConfig { minSdk = 26 }
}
