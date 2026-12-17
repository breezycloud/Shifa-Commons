plugins {
    id("com.android.application")
    // The Flutter Gradle Plugin must be applied after the Android and Kotlin Gradle plugins.
    id("dev.flutter.flutter-gradle-plugin")
}

// Flutter passes -Ptarget=<dart entry>. The application id follows that file so the six apps
// install side by side. Product flavors are not used: they would make `flutter build apk` fail
// unless a flavor is named. An unknown target keeps the original patient id.
val entryName = ((project.findProperty("target") as String?) ?: "lib/main.dart").substringAfterLast('/').substringBeforeLast('.')
val applicationIds = mapOf(
    "main" to "com.healthmarket.healthmarket",
    "main_partner" to "com.healthmarket.partner",
    "main_rider" to "com.healthmarket.rider",
    "main_admin" to "com.healthmarket.admin",
    "main_doctor" to "com.healthmarket.doctor",
    "main_lab" to "com.healthmarket.lab",
)
val appLabels = mapOf(
    "main" to "Shifa",
    "main_partner" to "Shifa Pharmacy",
    "main_rider" to "Shifa Rider",
    "main_admin" to "Shifa Admin",
    "main_doctor" to "Shifa Doctor",
    "main_lab" to "Shifa Lab",
)
// Only the rider app runs a foreground service (location with the screen off). Everyone else gets a
// permission they already hold in its place, which merges away, so the Play listing for the other
// apps does not declare a foreground location service they never start.
val riderBuild = entryName == "main_rider"

android {
    namespace = "com.healthmarket.healthmarket"
    compileSdk = flutter.compileSdkVersion
    ndkVersion = flutter.ndkVersion

    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_17
        targetCompatibility = JavaVersion.VERSION_17
    }

    defaultConfig {
        applicationId = applicationIds[entryName] ?: "com.healthmarket.healthmarket"
        // You can update the following values to match your application needs.
        // For more information, see: https://flutter.dev/to/review-gradle-config.
        manifestPlaceholders["appLabel"] = appLabels[entryName] ?: "Shifa"
        manifestPlaceholders["fgsPermission"] = if (riderBuild) "android.permission.FOREGROUND_SERVICE" else "android.permission.INTERNET"
        manifestPlaceholders["fgsLocationPermission"] =
            if (riderBuild) "android.permission.FOREGROUND_SERVICE_LOCATION" else "android.permission.INTERNET"
        minSdk = flutter.minSdkVersion
        targetSdk = flutter.targetSdkVersion
        // Uses the version code from pubspec.yaml. When using split APKs, 1000 * ABI_VERSION
        // is added automatically by Flutter. (https://developer.android.com/studio/build/configure-apk-splits#configure-APK-versions)
        // You can force using the value of versionCode by specifying the `-P force-version-code-ignoring-abi=true`
        // flag during build.
        versionCode = flutter.versionCode
        versionName = flutter.versionName
    }

    buildTypes {
        release {
            // TODO: Add your own signing config for the release build.
            // Signing with the debug keys for now, so `flutter run --release` works.
            signingConfig = signingConfigs.getByName("debug")
        }
    }
}

kotlin {
    compilerOptions {
        jvmTarget = org.jetbrains.kotlin.gradle.dsl.JvmTarget.JVM_17
    }
}

flutter {
    source = "../.."
}
