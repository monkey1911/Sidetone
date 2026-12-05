import org.jetbrains.kotlin.gradle.dsl.JvmTarget
import org.jetbrains.kotlin.gradle.dsl.KotlinVersion

plugins {
    id("com.android.application") version "8.13.0"
    id("org.jetbrains.kotlin.android") version "2.3.0"
}

// One APK per ATAK version: flavor name -> ATAK version.
val atakVersions = mapOf("atak451" to "4.5.1", "atak590" to "5.9.0")
// The ATAK SDKs (tak.gov's license: never in the repository): <sdk>/<version>/main.jar, sdk/ by default
val sdkDir = providers.gradleProperty("atakSdkDir").orNull ?: "sdk"

android {
    namespace = "com.sidetone.atak"
    compileSdk = 35

    defaultConfig {
        applicationId = "com.sidetone.atak"
        minSdk = 24 // the native libraries (OpenSSL, libsidetone) are built for API 24
        targetSdk = 34
        versionCode = 1
        versionName = "0.1.0"
        ndk { abiFilters += "arm64-v8a" } // libsidetone exists for arm64 only
    }

    flavorDimensions += "atak"
    productFlavors {
        atakVersions.forEach { (flavor, version) ->
            create(flavor) {
                dimension = "atak"
                versionNameSuffix = "-$version"
                manifestPlaceholders["atakApiVersion"] = "com.atakmap.app@$version.CIV"
            }
        }
    }

    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_17
        targetCompatibility = JavaVersion.VERSION_17
    }

    // Extract the .so files to nativeLibraryDir: the plugin loads them by path from inside ATAK's process.
    packaging { jniLibs { useLegacyPackaging = true } }
}

kotlin {
    compilerOptions {
        jvmTarget.set(JvmTarget.JVM_17)
        apiVersion.set(KotlinVersion.KOTLIN_2_0) // ATAK 5.9 ships its own Kotlin runtime (>= 2.0)
    }
}

dependencies {
    atakVersions.forEach { (flavor, version) -> add("${flavor}CompileOnly", files("$sdkDir/$version/main.jar")) }
    testImplementation("junit:junit:4.13.2")
}
